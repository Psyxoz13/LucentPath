using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine.Experimental.Rendering;
using Dispatcher = UnityEngine.InternalBridge.ObjectDispatcher;

namespace UnityEngine.Rendering.Universal
{
    public sealed class LucentPathInstanceBatches : IDisposable
    {
        private static readonly int _baseMap = Shader.PropertyToID("_BaseMap");
        private static readonly int _skipBaseAlpha = Shader.PropertyToID("_LucentSkipBaseAlpha");
        private const float _foliageErrorScale = 0.5f;

        private struct Instance
        {
            public Matrix4x4 objectToWorld;
            public Matrix4x4 prevObjectToWorld;
        }

        private sealed class Batch
        {
            public readonly List<MeshRenderer> Renderers = new();
            public readonly List<Instance> Instances = new();
            public RayTracingMeshInstanceConfig Config;
            public bool IsFoliage;
        }

        private readonly List<Instance> _range = new();
        private readonly List<(float Ratio, MeshRenderer Renderer)> _order = new();
        private readonly Dispatcher _changes = new();
        private readonly Dictionary<EntityId, MeshFilter> _filters = new();
        private readonly Dictionary<EntityId, MeshRenderer> _renderers = new();
        private readonly Dictionary<EntityId, EntityId> _owners = new();
        private readonly Dictionary<(Mesh, Material, int, uint, RayTracingMode), Batch> _groups = new();
        private readonly List<Batch> _active = new();
        private readonly List<Material> _materials = new();
        private readonly Dictionary<Material, Material> _variants = new();
        private readonly Stack<Batch> _pool = new();
        private readonly Dictionary<MeshRenderer, Instance> _history = new();
        private readonly HashSet<Material> _used = new();
        private int _revision = -1;
        private int _frame = -1;

        public LucentPathInstanceBatches()
        {
            _changes.maxDispatchHistoryFramesCount = int.MaxValue;
            _changes.EnableTypeTracking<MeshFilter>(Dispatcher.TypeTrackingFlags.SceneObjects);
            _changes.EnableTypeTracking<MeshRenderer>(Dispatcher.TypeTrackingFlags.SceneObjects);
        }

        private bool UpdateIndex<T>(Dictionary<EntityId, T> index) where T : Component
        {
            using var changes = _changes.GetTypeChangesAndClear<T>(Allocator.Temp);
            foreach (var id in changes.destroyedID)
            {
                if (_owners.Remove(id, out var owner))
                    index.Remove(owner);
            }

            foreach (var item in changes.changed)
            {
                if (item is not T component || !component)
                    continue;

                var owner = component.gameObject.GetEntityId();
                _owners[component.GetEntityId()] = owner;
                index[owner] = component;
            }

            return changes.destroyedID.Length != 0 || changes.changed.Length != 0;
        }

        private void Regroup(in RayTracingInstanceCullingConfig culling)
        {
            foreach (var batch in _active)
            {
                for (var i = 0; i < batch.Renderers.Count; ++i)
                    _history[batch.Renderers[i]] = batch.Instances[i];
            }

            foreach (var batch in _groups.Values)
            {
                batch.Renderers.Clear();
                batch.Instances.Clear();
                batch.Config = default;
                _pool.Push(batch);
            }

            _used.Clear();
            _active.Clear();
            _groups.Clear();
            foreach (var pair in _renderers)
            {
                var renderer = pair.Value;
                if (!renderer || !renderer.enabled || renderer.forceRenderingOff ||
                    !renderer.gameObject.activeInHierarchy || renderer.isPartOfStaticBatch ||
                    renderer.rayTracingMode is not (RayTracingMode.Static or RayTracingMode.DynamicTransform) ||
                    renderer.motionVectorGenerationMode != MotionVectorGenerationMode.Object ||
                    renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly ||
                    renderer.additionalVertexStreams || renderer.HasPropertyBlock() ||
                    renderer.rayTracingAccelerationStructureBuildFlagsOverride ||
                    !_filters.TryGetValue(pair.Key, out var filter) || !filter)
                    continue;

                var mesh = filter.sharedMesh;
                if (!mesh || mesh.subMeshCount != 1 || mesh.GetTopology(0) != MeshTopology.Triangles)
                    continue;

                renderer.GetSharedMaterials(_materials);
                if (_materials.Count != 1 || !_materials[0])
                    continue;

                var source = _materials[0];
                if (source.shader.name is not ("Path Tracing RP/Default" or "Path Tracing RP/Foliage"))
                    continue;

                var key = (mesh, source, renderer.gameObject.layer, renderer.renderingLayerMask, renderer.rayTracingMode);
                if (!_groups.TryGetValue(key, out var batch))
                {
                    batch = _pool.Count > 0 ? _pool.Pop() : new Batch();
                    _groups.Add(key, batch);
                }

                batch.Renderers.Add(renderer);
            }

            foreach (var pair in _groups)
            {
                var batch = pair.Value;
                if (batch.Renderers.Count < 2)
                    continue;

                var (mesh, source, layer, renderingLayer, mode) = pair.Key;
                if (!_variants.TryGetValue(source, out var material))
                {
                    material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                    _variants.Add(source, material);
                }

                if (_used.Add(source))
                {
                    if (material.shader != source.shader)
                        material.shader = source.shader;
                    material.CopyPropertiesFromMaterial(source);
                    material.enableInstancing = true;
                    if (source.shader.name == "Path Tracing RP/Foliage")
                    {
                        var texture = material.GetTexture(_baseMap);
                        var skipAlpha = texture && !GraphicsFormatUtility.HasAlphaChannel(texture.graphicsFormat);
                        material.SetFloat(_skipBaseAlpha, skipAlpha ? 1f : 0f);
                    }
                }

                batch.IsFoliage = source.shader.name == "Path Tracing RP/Foliage";
                var queue = source.renderQueue;
                var flags = culling.subMeshFlagsConfig;
                batch.Config = new RayTracingMeshInstanceConfig(mesh, 0, material)
                {
                    subMeshFlags = queue >= culling.alphaTestedMaterialConfig.renderQueueLowerBound &&
                        queue <= culling.alphaTestedMaterialConfig.renderQueueUpperBound ? flags.alphaTestedMaterials :
                        queue >= culling.transparentMaterialConfig.renderQueueLowerBound &&
                        queue <= culling.transparentMaterialConfig.renderQueueUpperBound ? flags.transparentMaterials : flags.opaqueMaterials,
                    enableTriangleCulling = true,
                    frontTriangleCounterClockwise = culling.triangleCullingConfig.frontTriangleCounterClockwise,
                    layer = layer,
                    renderingLayerMask = renderingLayer,
                    rayTracingMode = mode,
                    mask = 0xff,
                    motionVectorMode = MotionVectorGenerationMode.Object,
                    lightProbeUsage = LightProbeUsage.Off
                };

                if (mesh.lodCount > 1)
                    OrderByProjectedSize(batch, culling.lodParameters);

                foreach (var renderer in batch.Renderers)
                {
                    if (!_history.TryGetValue(renderer, out var instance))
                    {
                        var matrix = renderer.localToWorldMatrix;
                        instance = new Instance { objectToWorld = matrix, prevObjectToWorld = matrix };
                    }
                    batch.Instances.Add(instance);
                }

                _active.Add(batch);
            }

            _history.Clear();
            _materials.Clear();
            foreach (var source in _variants.Keys)
            {
                if (!_used.Contains(source))
                    _materials.Add(source);
            }

            foreach (var source in _materials)
            {
                CoreUtils.Destroy(_variants[source]);
                _variants.Remove(source);
            }
            _materials.Clear();
        }

        private static int SelectLevel(MeshRenderer renderer, Mesh.LodSelectionCurve curve, int maxLevel,
            in LODParameters camera, float pixelScaleSquared)
        {
            var forced = renderer.forceMeshLod;
            if (forced >= 0)
                return Mathf.Min(forced, maxLevel);

            if (!curve.IsValid() || pixelScaleSquared <= 0f)
                return 0;

            var bounds = renderer.bounds;
            var diameterSquared = 4f * Mathf.Max(bounds.extents.sqrMagnitude, 1e-5f);
            var errorSquared = camera.isOrthographic
                ? pixelScaleSquared
                : pixelScaleSquared * (bounds.center - camera.cameraPosition).sqrMagnitude;
            if (errorSquared <= 0f)
                return 0;

            var index = 0.5f * Mathf.Log(errorSquared / diameterSquared, 2f) * curve.lodSlope + curve.lodBias;
            var biased = Mathf.Max(0f, index) + renderer.meshLodSelectionBias;
            return Mathf.FloorToInt(Mathf.Clamp(biased, 0f, maxLevel));
        }

        private void OrderByProjectedSize(Batch batch, in LODParameters camera)
        {
            foreach (var renderer in batch.Renderers)
            {
                var bounds = renderer.bounds;
                var distanceSquared = camera.isOrthographic ? 1f : (bounds.center - camera.cameraPosition).sqrMagnitude;
                _order.Add((distanceSquared / Mathf.Max(bounds.extents.sqrMagnitude, 1e-5f), renderer));
            }

            _order.Sort(static (a, b) => a.Ratio.CompareTo(b.Ratio));
            for (var i = 0; i < _order.Count; ++i)
                batch.Renderers[i] = _order[i].Renderer;
            _order.Clear();
        }

        private void AddRange(RayTracingAccelerationStructure rtas, Batch batch, int level, int start, int end)
        {
            var config = batch.Config;
            config.meshLod = level;
            if (start == 0 && end == batch.Instances.Count)
            {
                rtas.AddInstances(config, batch.Instances);
                return;
            }

            _range.Clear();
            for (var i = start; i < end; ++i)
                _range.Add(batch.Instances[i]);
            rtas.AddInstances(config, _range);
        }

        private void AddBatch(RayTracingAccelerationStructure rtas, Batch batch,
            in LODParameters camera, float pixelScaleSquared)
        {
            var mesh = batch.Config.mesh;
            var maxLevel = mesh.lodCount - 1;
            if (maxLevel <= 0)
            {
                rtas.AddInstances(batch.Config, batch.Instances);
                return;
            }

            var curve = mesh.lodSelectionCurve;
            if (batch.IsFoliage)
                pixelScaleSquared *= _foliageErrorScale * _foliageErrorScale;

            var start = 0;
            var level = SelectLevel(batch.Renderers[0], curve, maxLevel, camera, pixelScaleSquared);
            for (var i = 1; i < batch.Renderers.Count; ++i)
            {
                var next = SelectLevel(batch.Renderers[i], curve, maxLevel, camera, pixelScaleSquared);
                if (level == next)
                    continue;

                AddRange(rtas, batch, level, start, i);
                start = i;
                level = next;
            }

            AddRange(rtas, batch, level, start, batch.Instances.Count);
        }

        public void Apply(RayTracingAccelerationStructure rtas, ref RayTracingInstanceCullingConfig culling, int revision)
        {
            var dirty = UpdateIndex(_filters) | UpdateIndex(_renderers);
            if (dirty || _revision != revision)
            {
                Regroup(culling);
                _revision = revision;
            }

            if (_active.Count == 0)
                return;

            var count = rtas.GetInstanceCount();
            var frame = Time.frameCount;
            foreach (var batch in _active)
            {
                for (var i = 0; i < batch.Renderers.Count; ++i)
                {
                    var renderer = batch.Renderers[i];
                    if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                        renderer.forceRenderingOff || renderer.HasPropertyBlock())
                    {
                        RestoreCulling(rtas, ref culling);
                        return;
                    }

                    rtas.RemoveInstance(renderer);
                    var instance = batch.Instances[i];
                    var matrix = renderer.localToWorldMatrix;
                    if (_frame != frame)
                        instance.prevObjectToWorld = frame == _frame + 1 ? instance.objectToWorld : matrix;
                    instance.objectToWorld = matrix;
                    batch.Instances[i] = instance;
                }
            }

            _frame = frame;
            var camera = culling.lodParameters;
            var metric = camera.isOrthographic
                ? 2f * camera.orthoSize
                : 2f * Mathf.Tan(0.5f * Mathf.Deg2Rad * camera.fieldOfView);
            var pixelScale = camera.cameraPixelHeight > 0
                ? QualitySettings.meshLodThreshold * metric / camera.cameraPixelHeight
                : 0f;
            foreach (var batch in _active)
                AddBatch(rtas, batch, camera, pixelScale * pixelScale);

            if (rtas.GetInstanceCount() != count)
                RestoreCulling(rtas, ref culling);
        }

        private void RestoreCulling(RayTracingAccelerationStructure rtas, ref RayTracingInstanceCullingConfig culling)
        {
            _revision = -1;
            rtas.ClearInstances();
            rtas.CullInstances(ref culling);
        }

        public void Dispose()
        {
            _changes.Dispose();
            foreach (var material in _variants.Values)
                CoreUtils.Destroy(material);
            _variants.Clear();
        }
    }
}
