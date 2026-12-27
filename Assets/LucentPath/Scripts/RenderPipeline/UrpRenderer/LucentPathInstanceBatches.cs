using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine.Experimental.Rendering;
using Dispatcher = UnityEngine.InternalBridge.ObjectDispatcher;

namespace UnityEngine.Rendering.Universal
{
    public sealed class LucentPathInstanceBatches : IDisposable
    {
        private const float _alphaTestErrorScale = 0.5f;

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
            public bool IsAlphaTested;
            public readonly List<uint> Ids = new();
        }

        private readonly List<(Renderer Renderer, uint Id)> _individual = new();
        private readonly Dictionary<EntityId, uint> _instanceIds = new();
        private readonly Stack<uint> _freeIds = new();
        private uint _nextId;
        private readonly HashSet<MeshRenderer> _batched = new();
        private readonly Dictionary<EntityId, SkinnedMeshRenderer> _skinned = new();
        private uint _batchCount;
        private readonly List<(uint Id, MeshRenderer Renderer)> _idOrder = new();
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
            _changes.EnableTypeTracking<SkinnedMeshRenderer>(Dispatcher.TypeTrackingFlags.SceneObjects);
            _changes.EnableTypeTracking<MeshRenderer>(Dispatcher.TypeTrackingFlags.SceneObjects);
        }

        private bool UpdateIndex<T>(Dictionary<EntityId, T> index) where T : Component
        {
            using var changes = _changes.GetTypeChangesAndClear<T>(Allocator.Temp);
            foreach (var id in changes.destroyedID)
            {
                if (_instanceIds.Remove(id, out var released))
                    _freeIds.Push(released);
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

        private uint GetStableId(Renderer renderer)
        {
            var key = renderer.GetEntityId();
            if (_instanceIds.TryGetValue(key, out var id))
                return id;

            id = _freeIds.Count > 0 ? _freeIds.Pop() : _nextId++;
            _instanceIds.Add(key, id);
            return id;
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
                batch.Ids.Clear();
                batch.Config = default;
                _pool.Push(batch);
            }

            _used.Clear();
            _individual.Clear();
            _batched.Clear();
            _batchCount = 0;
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
                if (!string.Equals(source.GetTag("LucentInstancing", false), "True", StringComparison.OrdinalIgnoreCase))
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
                }

                var queue = source.renderQueue;
                var flags = culling.subMeshFlagsConfig;
                batch.IsAlphaTested = queue >= culling.alphaTestedMaterialConfig.renderQueueLowerBound &&
                    queue <= culling.alphaTestedMaterialConfig.renderQueueUpperBound;
                batch.Config = new RayTracingMeshInstanceConfig(mesh, 0, material)
                {
                    subMeshFlags = batch.IsAlphaTested ? flags.alphaTestedMaterials :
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

                _idOrder.Clear();
                foreach (var renderer in batch.Renderers)
                    _idOrder.Add((GetStableId(renderer), renderer));
                _idOrder.Sort(static (a, b) => a.Id.CompareTo(b.Id));
                for (int i = 0; i < _idOrder.Count; ++i)
                {
                    batch.Renderers[i] = _idOrder[i].Renderer;
                    batch.Ids.Add(_idOrder[i].Id);
                }
                _idOrder.Clear();

                _batchCount += (uint)batch.Renderers.Count;
                foreach (var renderer in batch.Renderers)
                {
                    _batched.Add(renderer);
                    if (!_history.TryGetValue(renderer, out var instance))
                    {
                        var matrix = renderer.localToWorldMatrix;
                        instance = new Instance { objectToWorld = matrix, prevObjectToWorld = matrix };
                    }
                    batch.Instances.Add(instance);
                }

                _active.Add(batch);
            }

            foreach (var pair in _renderers)
            {
                if (IsTraceable(pair.Value) && !_batched.Contains(pair.Value) &&
                    _filters.TryGetValue(pair.Key, out var filter) && filter && filter.sharedMesh)
                    _individual.Add((pair.Value, GetStableId(pair.Value)));
            }

            foreach (var renderer in _skinned.Values)
                if (IsTraceable(renderer) && renderer.sharedMesh)
                    _individual.Add((renderer, GetStableId(renderer)));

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

        private static bool IsTraceable(Renderer renderer)
        {
            return renderer && renderer.enabled && !renderer.forceRenderingOff && renderer.gameObject.activeInHierarchy &&
                renderer.rayTracingMode != RayTracingMode.Off && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly;
        }

        private static int SelectLevel(MeshRenderer renderer, Mesh.LodSelectionCurve curve, int maxLevel,
            in LODParameters camera, float pixelScaleSquared)
        {
            if (maxLevel <= 0)
                return 0;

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

        private void AddRange(RayTracingAccelerationStructure rtas, Batch batch, int level, int start, int end, bool stableIds)
        {
            var config = batch.Config;
            config.meshLod = level;
            var instances = batch.Instances;
            if (start != 0 || end != instances.Count)
            {
                _range.Clear();
                for (var i = start; i < end; ++i)
                    _range.Add(instances[i]);
                instances = _range;
            }

            if (stableIds)
                rtas.AddInstances(config, instances, id: batch.Ids[start]);
            else
                rtas.AddInstances(config, instances);
        }

        private void AddBatch(RayTracingAccelerationStructure rtas, Batch batch,
            in LODParameters camera, float pixelScaleSquared, bool stableIds)
        {
            var mesh = batch.Config.mesh;
            var maxLevel = mesh.lodCount - 1;
            if (maxLevel <= 0 && (!stableIds || batch.Ids[^1] - batch.Ids[0] == batch.Ids.Count - 1))
            {
                AddRange(rtas, batch, 0, 0, batch.Instances.Count, stableIds);
                return;
            }

            var curve = mesh.lodSelectionCurve;
            if (batch.IsAlphaTested)
                pixelScaleSquared *= _alphaTestErrorScale * _alphaTestErrorScale;

            var start = 0;
            var level = SelectLevel(batch.Renderers[0], curve, maxLevel, camera, pixelScaleSquared);
            for (var i = 1; i < batch.Renderers.Count; ++i)
            {
                var next = SelectLevel(batch.Renderers[i], curve, maxLevel, camera, pixelScaleSquared);
                if (level == next && (!stableIds || batch.Ids[i] == batch.Ids[i - 1] + 1))
                    continue;

                AddRange(rtas, batch, level, start, i, stableIds);
                start = i;
                level = next;
            }

            AddRange(rtas, batch, level, start, batch.Instances.Count, stableIds);
        }

        public void Apply(RayTracingAccelerationStructure rtas, ref RayTracingInstanceCullingConfig culling, int revision)
        {
            var dirty = UpdateIndex(_filters) | UpdateIndex(_renderers) | UpdateIndex(_skinned);
            if (dirty || _revision != revision)
            {
                Regroup(culling);
                _revision = revision;
            }

            var count = rtas.GetInstanceCount();
            bool stableIds = count == _batchCount + _individual.Count && _nextId <= (1u << 20);
            if (stableIds)
            {
                foreach (var (renderer, id) in _individual)
                {
                    if (!IsTraceable(renderer))
                    {
                        RestoreCulling(rtas, ref culling);
                        return;
                    }
                    rtas.UpdateInstanceID(renderer, id);
                }
            }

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
                AddBatch(rtas, batch, camera, pixelScale * pixelScale, stableIds);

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
