using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Dispatcher = UnityEngine.InternalBridge.ObjectDispatcher;

namespace LucentPath.Rendering
{
    public sealed class LucentPathInstanceBatches : IDisposable
    {
        private const int _maxInstancesPerCall = 1023;
        private const float _alphaTestErrorScale = 0.5f;

        private struct Instance
        {
            public Matrix4x4 objectToWorld;
            public Matrix4x4 prevObjectToWorld;
        }

        private sealed class ManualMesh
        {
            public MeshRenderer Renderer;
            public Mesh.LodSelectionCurve Curve;
            public int MaxLevel;
            public int Level;
            public uint Id;
            public Instance Matrices;
            public bool Dirty;
            public bool Moving;
            public readonly List<RayTracingMeshInstanceConfig> Parts = new();
            public readonly List<int> Handles = new();

            public void Publish(RayTracingAccelerationStructure rtas)
            {
                foreach (int handle in Handles)
                    rtas.RemoveInstance(handle);
                Handles.Clear();
                for (int i = 0; i < Parts.Count; ++i)
                {
                    var config = Parts[i];
                    config.meshLod = Level;
                    Handles.Add(rtas.AddInstance(config, Matrices.objectToWorld, Matrices.prevObjectToWorld,
                        Id | ((uint)i << _rendererIdBits)));
                }
            }

            public bool Update(int previousFrame, int frame, in LODParameters camera, float scaleSquared, bool lodChanged)
            {
                bool update = Dirty || (Moving && frame != previousFrame);
                if (update)
                {
                    var matrix = Renderer.localToWorldMatrix;
                    if (frame != previousFrame)
                        Matrices.prevObjectToWorld = frame == previousFrame + 1 ? Matrices.objectToWorld : matrix;
                    Matrices.objectToWorld = matrix;
                    Moving = !matrix.Equals(Matrices.prevObjectToWorld);
                    Dirty = false;
                }

                if (update || lodChanged)
                {
                    int level = SelectLevel(Renderer, Curve, MaxLevel, camera, scaleSquared);
                    update |= level != Level;
                    Level = level;
                }
                return update;
            }
        }

        private const int _rendererIdBits = 20;
        private const int _maxParts = 1 << (24 - _rendererIdBits);
        private readonly Dictionary<EntityId, ManualMesh> _manual = new();
        private readonly Stack<ManualMesh> _manualPool = new();
        private uint _extraParts;
        public int SplitGeometryMask => _extraParts == 0 ? 0 : (_maxParts - 1) << _rendererIdBits;

        private readonly struct LodInput
        {
            public readonly Vector3 Center;
            public readonly float DiameterSquared;
            public readonly float Bias;
            public readonly int Forced;

            public LodInput(MeshRenderer renderer)
            {
                var bounds = renderer.bounds;
                Center = bounds.center;
                DiameterSquared = 4f * Mathf.Max(bounds.extents.sqrMagnitude, 1e-5f);
                Bias = renderer.meshLodSelectionBias;
                Forced = renderer.forceMeshLod;
            }
        }

        private sealed class Batch
        {
            public readonly List<MeshRenderer> Renderers = new();
            public readonly List<Instance> Instances = new();
            public RayTracingMeshInstanceConfig Config;
            public bool IsAlphaTested;
            public readonly List<uint> Ids = new();
            public List<(int Start, int End, int Level, int Handle)> Ranges = new();
            public List<(int Start, int End, int Level, int Handle)> NextRanges = new();
            public readonly List<int> MatrixChanges = new();
            public readonly List<int> Levels = new();
            public readonly List<LodInput> LodInputs = new();
            public bool TransformDirty;
            public bool HasMotion;
        }

        private readonly List<(Renderer Renderer, uint Id)> _individual = new();
        private readonly Dictionary<EntityId, uint> _instanceIds = new();
        private readonly Stack<uint> _freeIds = new();
        private uint _nextId;
        private readonly HashSet<MeshRenderer> _batched = new();
        private readonly Dictionary<EntityId, SkinnedMeshRenderer> _skinned = new();
        private uint _batchCount;
        private readonly List<(uint Id, MeshRenderer Renderer)> _idOrder = new();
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
        private readonly HashSet<EntityId> _trackedAssets = new();
        private readonly Dictionary<EntityId, Batch> _batchByRenderer = new();
        private readonly Dictionary<EntityId, Renderer> _native = new();
        private readonly Dictionary<EntityId, (MeshRenderer Renderer, Mesh.LodSelectionCurve Curve, int MaxLevel, int Level)> _nativeLods = new();
        private readonly List<Renderer> _deforming = new();
        private HashSet<Renderer> _settling = new();
        private HashSet<Renderer> _moved = new();
        private LODParameters _lastCamera;
        private float _lastScaleSquared;
        private int _motionFrame = -1;
        private bool _resident;
        public int SceneRevision { get; private set; }
        private int _revision = -1;
        private int _frame = -1;

        public LucentPathInstanceBatches()
        {
            _changes.maxDispatchHistoryFramesCount = int.MaxValue;
            _changes.EnableTypeTracking<Mesh>();
            _changes.EnableTypeTracking<Material>();
            _changes.EnableTransformTracking<MeshRenderer>(Dispatcher.TransformTrackingType.GlobalTRS);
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

        private void ResetManualMeshes()
        {
            foreach (var mesh in _manual.Values)
            {
                mesh.Handles.Clear();
                mesh.Parts.Clear();
                mesh.Renderer = null;
                _manualPool.Push(mesh);
            }
            _manual.Clear();
            _extraParts = 0;
        }

        private bool TryRegisterMesh(MeshRenderer renderer, Mesh mesh, uint id,
            in RayTracingInstanceCullingConfig culling, int frame, float scaleSquared)
        {
            if (renderer.isPartOfStaticBatch || renderer.additionalVertexStreams || renderer.HasPropertyBlock() ||
                renderer.rayTracingAccelerationStructureBuildFlagsOverride ||
                renderer.rayTracingMode is not (RayTracingMode.Static or RayTracingMode.DynamicTransform) ||
                renderer.motionVectorGenerationMode != MotionVectorGenerationMode.Object ||
                mesh.subMeshCount is < 1 or > _maxParts || !mesh.lodSelectionCurve.IsValid())
                return false;

            renderer.GetSharedMaterials(_materials);
            if (_materials.Count != mesh.subMeshCount) return false;
            for (int i = 0; i < _materials.Count; ++i)
            {
                if (!_materials[i] || mesh.GetTopology(i) != MeshTopology.Triangles ||
                    (_materials.Count > 1 && !string.Equals(_materials[i].GetTag("LucentInstancing", false),
                        "True", StringComparison.OrdinalIgnoreCase)))
                    return false;
            }

            var entry = _manualPool.Count > 0 ? _manualPool.Pop() : new ManualMesh();
            entry.Renderer = renderer;
            entry.Curve = mesh.lodSelectionCurve;
            entry.MaxLevel = mesh.lodCount - 1;
            entry.Id = id;
            entry.Dirty = true;
            if (!_history.TryGetValue(renderer, out entry.Matrices))
            {
                var matrix = renderer.localToWorldMatrix;
                entry.Matrices = new Instance { objectToWorld = matrix, prevObjectToWorld = matrix };
            }
            entry.Update(_frame, frame, culling.lodParameters, scaleSquared, true);
            for (int i = 0; i < _materials.Count; ++i)
            {
                var material = _materials[i];
                var queue = material.renderQueue;
                var flags = culling.subMeshFlagsConfig;
                bool alpha = queue >= culling.alphaTestedMaterialConfig.renderQueueLowerBound &&
                    queue <= culling.alphaTestedMaterialConfig.renderQueueUpperBound;
                bool transparent = queue >= culling.transparentMaterialConfig.renderQueueLowerBound &&
                    queue <= culling.transparentMaterialConfig.renderQueueUpperBound;
                entry.Parts.Add(new RayTracingMeshInstanceConfig(mesh, (uint)i, material)
                {
                    subMeshFlags = alpha ? flags.alphaTestedMaterials : transparent ? flags.transparentMaterials : flags.opaqueMaterials,
                    enableTriangleCulling = true,
                    frontTriangleCounterClockwise = culling.triangleCullingConfig.frontTriangleCounterClockwise,
                    layer = renderer.gameObject.layer,
                    renderingLayerMask = renderer.renderingLayerMask,
                    rayTracingMode = renderer.rayTracingMode,
                    mask = 0xff,
                    motionVectorMode = renderer.motionVectorGenerationMode,
                    lightProbeUsage = LightProbeUsage.Off
                });
            }

            _extraParts += (uint)(entry.Parts.Count - 1);
            _manual.Add(renderer.GetEntityId(), entry);
            return true;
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
                batch.Ranges.Clear();
                batch.NextRanges.Clear();
                batch.MatrixChanges.Clear();
                batch.Levels.Clear();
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
            return SelectLevel(new LodInput(renderer), curve, maxLevel, camera, pixelScaleSquared);
        }

        private static int SelectLevel(in LodInput input, Mesh.LodSelectionCurve curve, int maxLevel,
            in LODParameters camera, float pixelScaleSquared)
        {
            if (maxLevel <= 0) return 0;
            var forced = input.Forced;
            if (forced >= 0)
                return Mathf.Min(forced, maxLevel);

            if (!curve.IsValid() || pixelScaleSquared <= 0f)
                return 0;

            var diameterSquared = input.DiameterSquared;
            var errorSquared = camera.isOrthographic
                ? pixelScaleSquared
                : pixelScaleSquared * (input.Center - camera.cameraPosition).sqrMagnitude;
            if (errorSquared <= 0f)
                return 0;

            var index = (float)(Math.Log(Math.Sqrt(errorSquared / diameterSquared), 2.0) * curve.lodSlope + curve.lodBias);
            var biased = Mathf.Max(0f, index) + input.Bias;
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

        private static float PixelScaleSquared(in LODParameters camera)
        {
            if (camera.cameraPixelHeight <= 0) return 0f;
            float metric = camera.isOrthographic
                ? 2f * camera.orthoSize
                : 2f * Mathf.Tan(0.5f * Mathf.Deg2Rad * camera.fieldOfView);
            float scale = QualitySettings.meshLodThreshold * metric / camera.cameraPixelHeight;
            return scale * scale;
        }

        private bool LodChanged(in LODParameters camera, float scaleSquared)
        {
            return _lastScaleSquared != scaleSquared || camera.isOrthographic != _lastCamera.isOrthographic ||
                camera.cameraPixelHeight != _lastCamera.cameraPixelHeight || camera.fieldOfView != _lastCamera.fieldOfView ||
                camera.orthoSize != _lastCamera.orthoSize || !camera.cameraPosition.Equals(_lastCamera.cameraPosition);
        }

        private bool NativeLevelChanged(in LODParameters camera, float scaleSquared)
        {
            foreach (var entry in _nativeLods.Values)
                if (!entry.Renderer || entry.Level != SelectLevel(entry.Renderer, entry.Curve, entry.MaxLevel, camera, scaleSquared))
                    return true;
            return false;
        }

        private static bool UpdateLevels(Batch batch, in LODParameters camera, float scaleSquared, bool refresh)
        {
            if (refresh) batch.LodInputs.Clear();
            var mesh = batch.Config.mesh;
            int maxLevel = mesh.lodCount - 1;
            if (maxLevel <= 0) return false;

            var curve = mesh.lodSelectionCurve;
            if (batch.IsAlphaTested)
                scaleSquared *= _alphaTestErrorScale * _alphaTestErrorScale;

            bool changed = false;
            for (int i = 0; i < batch.Renderers.Count; ++i)
            {
                if (refresh) batch.LodInputs.Add(new LodInput(batch.Renderers[i]));
                int level = SelectLevel(batch.LodInputs[i], curve, maxLevel, camera, scaleSquared);
                if (batch.Levels.Count <= i)
                    batch.Levels.Add(level);
                else if (batch.Levels[i] != level)
                {
                    batch.Levels[i] = level;
                    changed = true;
                }
            }
            return changed;
        }

        private static void AddBatch(RayTracingAccelerationStructure rtas, Batch batch, bool stableIds)
        {
            int start = 0;
            int previous = 0;
            int change = 0;
            var ranges = batch.Ranges;
            var next = batch.NextRanges;
            next.Clear();
            while (start < batch.Instances.Count)
            {
                int end = Math.Min(batch.Instances.Count, start + _maxInstancesPerCall);
                int level = batch.Levels.Count == 0 ? 0 : batch.Levels[start];
                if (batch.Levels.Count != 0 || (stableIds && batch.Ids[end - 1] - batch.Ids[start] != end - start - 1))
                {
                    for (int i = start + 1; i < end; ++i)
                    {
                        if ((batch.Levels.Count != 0 && batch.Levels[i] != level) ||
                            (stableIds && batch.Ids[i] != batch.Ids[i - 1] + 1))
                        {
                            end = i;
                            break;
                        }
                    }
                }

                while (change < batch.MatrixChanges.Count && batch.MatrixChanges[change] < start)
                    ++change;
                bool unchanged = change == batch.MatrixChanges.Count || batch.MatrixChanges[change] >= end;
                if (unchanged && previous < ranges.Count && ranges[previous].Start == start &&
                    ranges[previous].End == end && ranges[previous].Level == level)
                    next.Add(ranges[previous++]);
                else
                {
                    while (previous < ranges.Count && ranges[previous].Start < end)
                        rtas.RemoveInstance(ranges[previous++].Handle);
                    var config = batch.Config;
                    config.meshLod = level;
                    int handle = stableIds
                        ? rtas.AddInstances(config, batch.Instances, instanceCount: end - start, startInstance: start, id: batch.Ids[start])
                        : rtas.AddInstances(config, batch.Instances, instanceCount: end - start, startInstance: start);
                    next.Add((start, end, level, handle));
                }
                start = end;
            }
            batch.Ranges = next;
            batch.NextRanges = ranges;
            batch.MatrixChanges.Clear();
        }

        private readonly List<Material> _changedMaterials = new();
        public IReadOnlyList<Material> ChangedMaterials => _changedMaterials;

        public bool CollectMaterials()
        {
            _changedMaterials.Clear();
            using var changes = _changes.GetTypeChangesAndClear<Material>(Allocator.Temp, noScriptingArray: true);
            foreach (var id in changes.destroyedID)
                if (_trackedAssets.Contains(id)) return false;
            foreach (var id in changes.changedID)
            {
                if (!_trackedAssets.Contains(id)) continue;
                if (Resources.EntityIdToObject(id) is not Material material) return false;
                _changedMaterials.Add(material);
            }
            return true;
        }

        public void RefreshVariants()
        {
            foreach (var source in _changedMaterials)
            {
                if (!_variants.TryGetValue(source, out var variant)) continue;
                variant.CopyPropertiesFromMaterial(source);
                variant.enableInstancing = true;
            }
        }

        private bool AssetsChanged<T>() where T : UnityEngine.Object
        {
            using var changes = _changes.GetTypeChangesAndClear<T>(Allocator.Temp, noScriptingArray: true);
            foreach (var id in changes.changedID)
                if (_trackedAssets.Contains(id)) return true;
            foreach (var id in changes.destroyedID)
                if (_trackedAssets.Contains(id)) return true;
            return false;
        }

        private bool RefreshMatrices(Batch batch, int frame)
        {
            bool motion = false;
            for (int i = 0; i < batch.Renderers.Count; ++i)
            {
                var matrix = batch.Renderers[i].localToWorldMatrix;
                var instance = batch.Instances[i];
                var previous = instance.prevObjectToWorld;
                if (_frame != frame)
                    instance.prevObjectToWorld = frame == _frame + 1 ? instance.objectToWorld : matrix;
                if (!matrix.Equals(instance.objectToWorld) || !previous.Equals(instance.prevObjectToWorld))
                    batch.MatrixChanges.Add(i);
                instance.objectToWorld = matrix;
                motion |= !matrix.Equals(instance.prevObjectToWorld);
                batch.Instances[i] = instance;
            }
            batch.HasMotion = motion;
            batch.TransformDirty = false;
            return motion;
        }

        private void RecordMotion(int frame)
        {
            if (_motionFrame != frame)
                SceneRevision = unchecked(SceneRevision + 1);
            _motionFrame = frame;
        }

        public bool TryUpdate(RayTracingAccelerationStructure rtas, in LODParameters camera, bool resourcesReady,
            out bool build, out bool motion)
        {
            int frame = Time.frameCount;
            build = false;
            motion = _motionFrame == frame;
            bool structural = UpdateIndex(_filters) | UpdateIndex(_renderers) | UpdateIndex(_skinned) |
                AssetsChanged<Mesh>() | !resourcesReady;
            using var transforms = _changes.GetTransformChangesAndClear<MeshRenderer>(
                Dispatcher.TransformTrackingType.GlobalTRS, Allocator.Temp);
            if (structural)
            {
                _revision = -1;
                SceneRevision = unchecked(SceneRevision + 1);
            }

            float scaleSquared = PixelScaleSquared(camera);
            bool lodChanged = LodChanged(camera, scaleSquared);
            if (!resourcesReady || _revision < 0 || !_resident || (lodChanged && NativeLevelChanged(camera, scaleSquared)) ||
                rtas.GetInstanceCount() != _batchCount + _individual.Count + _extraParts)
                return false;

            _resident = false;
            if (_frame != frame)
            {
                (_settling, _moved) = (_moved, _settling);
                _moved.Clear();
            }
            foreach (var id in transforms.transformedID)
            {
                if (_batchByRenderer.TryGetValue(id, out var batch))
                {
                    batch.TransformDirty = true;
                    motion = true;
                }
                else if (_manual.TryGetValue(id, out var mesh))
                {
                    mesh.Dirty = true;
                    motion = true;
                }
                else if (_native.TryGetValue(id, out var renderer))
                {
                    if (!IsTraceable(renderer) || renderer.rayTracingMode == RayTracingMode.Static)
                        return false;
                    if (_nativeLods.TryGetValue(id, out var entry) &&
                        entry.Level != SelectLevel(entry.Renderer, entry.Curve, entry.MaxLevel, camera, scaleSquared))
                        return false;
                    _moved.Add(renderer);
                    rtas.UpdateInstanceTransform(renderer);
                    motion = build = true;
                }
            }

            foreach (var renderer in _settling)
            {
                if (_moved.Contains(renderer)) continue;
                if (!IsTraceable(renderer)) return false;
                rtas.UpdateInstanceTransform(renderer);
                build = true;
            }
            _settling.Clear();

            foreach (var renderer in _deforming)
            {
                if (!IsTraceable(renderer)) return false;
                if (renderer.rayTracingMode == RayTracingMode.DynamicGeometryManualUpdate)
                    rtas.UpdateInstanceGeometry(renderer);
                if (renderer is SkinnedMeshRenderer)
                    rtas.UpdateInstanceTransform(renderer);
                build = motion = true;
            }

            foreach (var mesh in _manual.Values)
            {
                if (!mesh.Update(_frame, frame, camera, scaleSquared, lodChanged)) continue;
                mesh.Publish(rtas);
                build = true;
                motion |= mesh.Moving;
            }

            foreach (var batch in _active)
            {
                bool update = batch.TransformDirty || (batch.HasMotion && _frame != frame);
                if (update)
                    motion |= RefreshMatrices(batch, frame);
                if ((update || lodChanged) && batch.Levels.Count != 0)
                    update |= UpdateLevels(batch, camera, scaleSquared, update);
                if (!update) continue;

                AddBatch(rtas, batch, true);
                build = true;
            }

            if (build && rtas.GetInstanceCount() != _batchCount + _individual.Count + _extraParts)
                return false;

            if (motion) RecordMotion(frame);
            _frame = frame;
            _lastCamera = camera;
            _lastScaleSquared = scaleSquared;
            _resident = true;
            return true;
        }

        public void Apply(RayTracingAccelerationStructure rtas, ref RayTracingInstanceCullingConfig culling,
            int revision, RayTracingInstanceMaterialCRC[] materials, ref bool motion)
        {
            _resident = false;
            _history.Clear();
            foreach (var mesh in _manual.Values)
                _history[mesh.Renderer] = mesh.Matrices;
            ResetManualMeshes();
            if (_revision != revision)
            {
                Regroup(culling);
                _revision = revision;
            }

            _trackedAssets.Clear();
            if (materials != null)
                foreach (var material in materials)
                    _trackedAssets.Add(material.entityId);

            _native.Clear();
            _nativeLods.Clear();
            _moved.Clear();
            _deforming.Clear();
            _settling.Clear();
            _batchByRenderer.Clear();
            var count = rtas.GetInstanceCount();
            bool stableIds = count == _batchCount + _individual.Count && _nextId <= (1u << _rendererIdBits);
            int frame = Time.frameCount;
            var camera = culling.lodParameters;
            float scaleSquared = PixelScaleSquared(camera);
            bool reusable = stableIds;
            if (stableIds)
            {
                foreach (var (renderer, id) in _individual)
                {
                    if (!IsTraceable(renderer))
                    {
                        RestoreCulling(rtas, ref culling);
                        return;
                    }

                    Mesh mesh = renderer is SkinnedMeshRenderer skin
                        ? skin.sharedMesh : _filters[renderer.gameObject.GetEntityId()].sharedMesh;
                    if (!mesh)
                    {
                        RestoreCulling(rtas, ref culling);
                        return;
                    }
                    _trackedAssets.Add(mesh.GetEntityId());
                    if (mesh.lodCount > 1 && renderer is MeshRenderer candidate &&
                        TryRegisterMesh(candidate, mesh, id, culling, frame, scaleSquared))
                    {
                        rtas.RemoveInstance(renderer);
                        continue;
                    }
                    rtas.UpdateInstanceID(renderer, id);
                    var key = renderer.GetEntityId();
                    _native.Add(key, renderer);
                    if (motion && renderer.rayTracingMode == RayTracingMode.DynamicTransform)
                        _moved.Add(renderer);
                    if (mesh.lodCount > 1 && renderer is MeshRenderer meshRenderer)
                    {
                        var curve = mesh.lodSelectionCurve;
                        int maxLevel = mesh.lodCount - 1;
                        if (!curve.IsValid() || renderer.isPartOfStaticBatch)
                            reusable = false;
                        else
                            _nativeLods.Add(key, (meshRenderer, curve, maxLevel,
                                SelectLevel(meshRenderer, curve, maxLevel, camera, scaleSquared)));
                    }
                    if (renderer is SkinnedMeshRenderer ||
                        renderer.rayTracingMode is RayTracingMode.DynamicGeometry or RayTracingMode.DynamicGeometryManualUpdate)
                    {
                        _deforming.Add(renderer);
                        if (mesh.lodCount > 1 || renderer.rayTracingMode == RayTracingMode.Static)
                            reusable = false;
                    }
                }
            }

            foreach (var batch in _active)
            {
                batch.Ranges.Clear();
                batch.MatrixChanges.Clear();
                batch.Levels.Clear();
                _trackedAssets.Add(batch.Config.mesh.GetEntityId());
                foreach (var renderer in batch.Renderers)
                {
                    if (!IsTraceable(renderer) || renderer.HasPropertyBlock())
                    {
                        RestoreCulling(rtas, ref culling);
                        return;
                    }
                    _batchByRenderer.Add(renderer.GetEntityId(), batch);
                    rtas.RemoveInstance(renderer);
                }

                motion |= RefreshMatrices(batch, frame);
                UpdateLevels(batch, camera, scaleSquared, true);
            }

            _materials.Clear();
            _history.Clear();
            foreach (var mesh in _manual.Values)
            {
                mesh.Publish(rtas);
                motion |= mesh.Moving;
            }
            foreach (var batch in _active)
                AddBatch(rtas, batch, stableIds);

            _lastCamera = camera;
            _lastScaleSquared = scaleSquared;
            _frame = frame;
            motion |= _deforming.Count > 0;
            if (motion) RecordMotion(frame);
            if (rtas.GetInstanceCount() != count + _extraParts)
                RestoreCulling(rtas, ref culling);
            else
                _resident = reusable;
        }

        private void RestoreCulling(RayTracingAccelerationStructure rtas, ref RayTracingInstanceCullingConfig culling)
        {
            _revision = -1;
            ResetManualMeshes();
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
