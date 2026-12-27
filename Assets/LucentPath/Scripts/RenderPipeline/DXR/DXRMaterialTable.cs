using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    internal class DXRMaterialTable
    {
        private ComputeBuffer _tableBuffer;
        private readonly AtlasSet _baseAtlas = new("_LucentBaseAtlas", true);
        private readonly AtlasSet _materialMapAtlas = new("_LucentMaterialMapAtlas", false);
        private readonly AtlasSet _emissionAtlas = new("_LucentEmissionAtlas", true);
        private GpuMaterialRow[] _rows = { BuildDefaultRow() };

        public int Revision { get; private set; }
        public bool HasAnimatedMaterials { get; private set; }

        private const int AtlasMaxSize = 4096;
        private const int AtlasMinSize = 4;
        private const uint RowFlagOpenPbr = 1u;
        private const uint RowFlagExplicitConductor = 2u;
        private const uint RowFlagThinWalled = 4u;
        private const uint RowFlagRoughnessFloor = 8u;
        private const uint RowFlagComplex = 16u;
        private const uint RowFlagSubsurfaceUseBaseMap = 32u;
        private const uint RowFlagCoverageResolved = 64u;

        private static readonly int _lucentMaterialIndexProperty = Shader.PropertyToID("_LucentMaterialIndex");
        private static readonly int _lucentMaterialTableProperty = Shader.PropertyToID("_LucentMaterialTable");
        private static readonly int _lucentMaterialTableCountProperty = Shader.PropertyToID("_LucentMaterialTableCount");

        private const string _baseMapProperty = "_BaseMap";
        private const string _emissionMapProperty = "_EmissionMap";
        private const string _subsurfaceMapProperty = "_OpenPbrSubsurfaceMap";
        private const string _metallicRoughnessMapProperty = "_MetallicRoughnessMap";

        private sealed class Slot
        {
            public Material Material;
            public Shader Shader;
            public int Queue;
            public int Crc;
            public bool Animated;
            public Texture Base, Map, Emission, Subsurface;
        }

        private readonly Dictionary<EntityId, int> _indices = new();
        private readonly List<Slot> _slots = new();
        private readonly List<EntityId> _removed = new();
        private readonly Stack<int> _free = new();
        private readonly HashSet<EntityId> _active = new();
        private readonly List<int> _dirty = new();
        private int _animatedCount;
        private bool _layersChanged;

        public bool CanRefresh(Material material)
        {
            if (!_indices.TryGetValue(material.GetEntityId(), out int index)) return false;
            var slot = _slots[index];
            return slot.Material == material && slot.Shader == material.shader && slot.Queue == material.renderQueue;
        }

        public void Update(RayTracingInstanceMaterialCRC[] materialsCrc)
        {
            _active.Clear();
            if (materialsCrc != null)
                foreach (var entry in materialsCrc)
                    _active.Add(entry.entityId);
            _animatedCount = 0;
            foreach (var pair in _indices)
                if (!_active.Contains(pair.Key) || !_slots[pair.Value].Material)
                    _removed.Add(pair.Key);
            foreach (var id in _removed)
            {
                int index = _indices[id];
                _indices.Remove(id);
                _slots[index] = null;
                _rows[index] = BuildDefaultRow();
                _free.Push(index);
                _layersChanged = true;
                _dirty.Add(index);
            }
            _removed.Clear();

            if (materialsCrc != null)
            {
                foreach (var entry in materialsCrc)
                {
                    if (!_active.Remove(entry.entityId)) continue;
                    if (!_indices.TryGetValue(entry.entityId, out int index))
                    {
                        if (Resources.EntityIdToObject(entry.entityId) is not Material material) continue;
                        index = _free.Count > 0 ? _free.Pop() : _slots.Count;
                        if (index >= 4096)
                            throw new System.InvalidOperationException("LucentPath DXR supports 4096 material slots.");
                        if (index == _slots.Count) _slots.Add(null);
                        _slots[index] = new Slot { Material = material };
                        _indices.Add(entry.entityId, index);
                        if (_rows.Length <= index)
                            System.Array.Resize(ref _rows, Mathf.NextPowerOfTwo(index + 1));
                    }
                    var slot = _slots[index];
                    if (!slot.Shader || slot.Crc != slot.Material.ComputeCRC() || slot.Shader != slot.Material.shader ||
                        slot.Queue != slot.Material.renderQueue)
                        UpdateRow(index);
                    if (slot.Animated) ++_animatedCount;
                }
            }
            Flush();
        }

        public void Refresh(IReadOnlyList<Material> changes)
        {
            foreach (var material in changes)
            {
                int index = _indices[material.GetEntityId()];
                var slot = _slots[index];
                if (slot.Crc == material.ComputeCRC()) continue;
                if (slot.Animated) --_animatedCount;
                UpdateRow(index);
                if (slot.Animated) ++_animatedCount;
            }
            Flush();
        }

        private static Texture Source(Material material, string name)
        {
            var property = ResolveProperty(material, name);
            return property == null ? null : material.GetTexture(property);
        }

        private void UpdateRow(int index)
        {
            var slot = _slots[index];
            var material = slot.Material;
            if (material.GetInteger(_lucentMaterialIndexProperty) != index)
                material.SetInteger(_lucentMaterialIndexProperty, index);
            slot.Shader = material.shader;
            slot.Queue = material.renderQueue;
            slot.Crc = material.ComputeCRC();
            slot.Animated = string.Equals(material.GetTag("LucentAnimated", false), "True", System.StringComparison.OrdinalIgnoreCase);
            var previous = _rows[index];
            var row = BuildRow(material, previous.LayerBase, previous.LayerMaterialMap, previous.LayerEmission);
            row.LayerSubsurface = previous.LayerSubsurface;
            var albedo = Source(material, _baseMapProperty);
            var map = Source(material, _metallicRoughnessMapProperty);
            var emission = Source(material, _emissionMapProperty);
            var subsurface = row.SubsurfaceColorWeight.w > 0f ? Source(material, _subsurfaceMapProperty) : null;
            _layersChanged |= !ReferenceEquals(slot.Base, albedo) || !ReferenceEquals(slot.Map, map) ||
                              !ReferenceEquals(slot.Emission, emission) || !ReferenceEquals(slot.Subsurface, subsurface);
            slot.Base = albedo;
            slot.Map = map;
            slot.Emission = emission;
            slot.Subsurface = subsurface;
            _rows[index] = row;
            _dirty.Add(index);
        }

        private void AssignLayers()
        {
            _baseAtlas.Begin();
            _materialMapAtlas.Begin();
            _emissionAtlas.Begin();
            foreach (var slot in _slots)
            {
                if (slot == null) continue;
                _baseAtlas.Register(slot.Base);
                _baseAtlas.Register(slot.Subsurface);
                _materialMapAtlas.Register(slot.Map);
                _emissionAtlas.Register(slot.Emission);
            }
            _baseAtlas.PreserveLayers();
            _materialMapAtlas.PreserveLayers();
            _emissionAtlas.PreserveLayers();
            for (int i = 0; i < _slots.Count; ++i)
            {
                var slot = _slots[i];
                if (slot == null) continue;
                ref var row = ref _rows[i];
                uint albedo = _baseAtlas.ResolveLayer(slot.Base);
                uint map = _materialMapAtlas.ResolveLayer(slot.Map);
                uint emission = _emissionAtlas.ResolveLayer(slot.Emission);
                uint subsurface = _baseAtlas.ResolveLayer(slot.Subsurface);
                if (row.LayerBase == albedo && row.LayerMaterialMap == map &&
                    row.LayerEmission == emission && row.LayerSubsurface == subsurface) continue;
                row.LayerBase = albedo;
                row.LayerMaterialMap = map;
                row.LayerEmission = emission;
                row.LayerSubsurface = subsurface;
                _dirty.Add(i);
            }
            _layersChanged = false;
        }

        private void Flush()
        {
            HasAnimatedMaterials = _animatedCount > 0;
            if (_layersChanged) AssignLayers();
            bool texturesChanged = _baseAtlas.Build() | _materialMapAtlas.Build() | _emissionAtlas.Build();
            int count = Mathf.Max(1, _slots.Count);
            if (_tableBuffer == null || !_tableBuffer.IsValid() || _tableBuffer.count < count)
            {
                _tableBuffer?.Release();
                _tableBuffer = new ComputeBuffer(_rows.Length, System.Runtime.InteropServices.Marshal.SizeOf<GpuMaterialRow>(),
                    ComputeBufferType.Structured);
                _tableBuffer.SetData(_rows, 0, 0, count);
            }
            else if (_dirty.Count > 0)
            {
                _dirty.Sort();
                int start = _dirty[0], end = start;
                for (int i = 1; i < _dirty.Count; ++i)
                {
                    int next = _dirty[i];
                    if (next > end + 1)
                    {
                        _tableBuffer.SetData(_rows, start, start, end - start + 1);
                        start = next;
                    }
                    end = next;
                }
                _tableBuffer.SetData(_rows, start, start, end - start + 1);
            }
            if (_dirty.Count > 0 || texturesChanged) Revision = unchecked(Revision + 1);
            _dirty.Clear();
            Bind();
        }

        public void Dispose()
        {
            _tableBuffer?.Release();
            _tableBuffer = null;
            _baseAtlas.Dispose();
            _materialMapAtlas.Dispose();
            _emissionAtlas.Dispose();
            _indices.Clear();
            _slots.Clear();
            _active.Clear();
            _free.Clear();
        }

        private sealed class AtlasSet
        {
            private sealed class Bucket
            {
                public readonly int Property;
                public readonly List<Texture> Textures = new();
                public readonly List<(Texture, uint)> Sources = new();
                public RenderTexture Atlas;

                public Bucket(string name)
                {
                    Property = Shader.PropertyToID(name);
                }
            }

            private readonly Dictionary<Texture, uint> _layers = new();
            private readonly Bucket[] _buckets;
            private readonly int _logSizesProperty;
            private readonly bool _srgb;
            private Vector4 _logSizes;

            public AtlasSet(string name, bool srgb)
            {
                _srgb = srgb;
                _logSizesProperty = Shader.PropertyToID(name + "LogSizes");
                _buckets = new[] { new Bucket(name), new Bucket(name + "Medium"),
                    new Bucket(name + "Large"), new Bucket(name + "Max") };
            }

            public bool IsReady
            {
                get
                {
                    foreach (var bucket in _buckets)
                        if (bucket.Atlas == null || !bucket.Atlas.IsCreated())
                            return false;
                    return true;
                }
            }

            public void Begin()
            {
                _layers.Clear();
                foreach (var bucket in _buckets)
                    bucket.Textures.Clear();
            }

            public uint ResolveLayer(Texture texture) => texture ? _layers[texture] : 0u;

            public void Register(Texture texture)
            {
                if (!texture || _layers.ContainsKey(texture)) return;

                var size = Mathf.Max(texture.width, texture.height);
                var index = size <= 512 ? 0 : size <= 1024 ? 1 : size <= 2048 ? 2 : 3;
                var textures = _buckets[index].Textures;
                uint layer = ((uint)textures.Count << 2 | (uint)index) + 1u;
                textures.Add(texture);
                _layers.Add(texture, layer);
            }

            public void PreserveLayers()
            {
                for (int bucketIndex = 0; bucketIndex < _buckets.Length; ++bucketIndex)
                {
                    var bucket = _buckets[bucketIndex];
                    int count = Mathf.Min(bucket.Sources.Count, bucket.Textures.Count);
                    for (int i = 0; i < count; ++i)
                    {
                        var texture = bucket.Sources[i].Item1;
                        if (!texture || !_layers.TryGetValue(texture, out uint layer)) continue;
                        if (((layer - 1) & 3u) != (uint)bucketIndex) continue;
                        int position = (int)((layer - 1) >> 2);
                        if (position == i) continue;
                        var displaced = bucket.Textures[i];
                        bucket.Textures[position] = displaced;
                        bucket.Textures[i] = texture;
                        _layers[displaced] = layer;
                        _layers[texture] = ((uint)i << 2 | (uint)bucketIndex) + 1u;
                    }
                }
            }

            public bool Build()
            {
                bool changed = false;
                for (var i = 0; i < _buckets.Length; ++i)
                {
                    var bucket = _buckets[i];
                    changed |= BuildAtlas(ref bucket.Atlas, bucket.Textures, _srgb, bucket.Sources);
                    _logSizes[i] = Mathf.Log(bucket.Atlas.width, 2f);
                }
                return changed;
            }

            public void Bind()
            {
                Shader.SetGlobalVector(_logSizesProperty, _logSizes);
                foreach (var bucket in _buckets)
                    Shader.SetGlobalTexture(bucket.Property, bucket.Atlas);
            }

            public void Dispose()
            {
                Begin();
                foreach (var bucket in _buckets)
                {
                    ReleaseAtlas(ref bucket.Atlas);
                    bucket.Sources.Clear();
                }
            }
        }

        private static string ResolveProperty(Material material, string name)
        {
            if (material.HasProperty(name))
                return name;

            var source = material.GetTag(name, false);
            return !string.IsNullOrEmpty(source) && material.HasProperty(source) ? source : null;
        }

        private static float GetFloat(Material material, string name, float fallback)
        {
            if (material.HasProperty(name))
                return material.GetFloat(name);

            var binding = material.GetTag(name, false);
            if (string.IsNullOrEmpty(binding))
                return fallback;

            var separator = binding.IndexOf(':');
            var source = separator < 0 ? binding : binding.Substring(separator + 1);
            if (!material.HasProperty(source))
                return fallback;

            var value = material.GetFloat(source);
            if (separator < 0)
                return value;

            return binding.Substring(0, separator) switch
            {
                "OneMinus" => 1f - Mathf.Clamp01(value),
                "Signed" => 2f * Mathf.Clamp01(value) - 1f,
                _ => fallback
            };
        }

        private static Vector4 GetTextureTransform(Material material, string name)
        {
            name = ResolveProperty(material, name);
            if (name == null)
                return new Vector4(1f, 1f, 0f, 0f);

            var scale = material.GetTextureScale(name);
            var offset = material.GetTextureOffset(name);
            return new Vector4(scale.x, scale.y, offset.x, offset.y);
        }

        private static Vector4 GetVector(Material material, string name, Vector4 fallback)
        {
            name = ResolveProperty(material, name);
            return name != null ? material.GetVector(name) : fallback;
        }

        private static Color GetColor(Material material, string name, Color fallback)
        {
            name = ResolveProperty(material, name);
            return (name != null ? material.GetColor(name) : fallback).linear;
        }

        private GpuMaterialRow BuildRow(Material material, uint baseLayer, uint materialMapLayer, uint emissionLayer)
        {
            var row = new GpuMaterialRow();
            var openPbr = ResolveProperty(material, "_OpenPbrBaseWeight") != null;

            row.BaseColorFactor = GetColor(material, "_BaseColor", Color.white);
            row.BaseMapST = GetTextureTransform(material, "_BaseMap");
            row.EmissionMapST = GetTextureTransform(material, "_EmissionMap");
            row.BaseLogScale = .5f * Mathf.Log(Mathf.Max(Mathf.Abs(row.BaseMapST.x * row.BaseMapST.y), 1e-12f), 2f);
            row.EmissionLogScale = .5f * Mathf.Log(Mathf.Max(Mathf.Abs(row.EmissionMapST.x * row.EmissionMapST.y), 1e-12f), 2f);
            row.LayerBase = baseLayer;
            row.LayerMaterialMap = materialMapLayer;
            row.LayerEmission = emissionLayer;

            uint flags = 0u;
            uint model;
            float metalFactor;
            float transmissionWeight;
            float coatWeight;
            float fuzzWeight;
            float thinTranslucencyWeight;

            if (openPbr)
            {
                model = 5u;

                flags |= RowFlagOpenPbr;
                if (string.Equals(material.GetTag("LucentCoverageResolved", false), "True", System.StringComparison.OrdinalIgnoreCase))
                    flags |= RowFlagCoverageResolved;

                if (GetFloat(material, "_OpenPbrSubsurfaceUseBaseMap", 0f) > .5f)
                {
                    flags |= RowFlagSubsurfaceUseBaseMap;
                }

                if (GetFloat(material, "_OpenPbrGeometryThinWalled", 0f) > .5f)
                {
                    flags |= RowFlagThinWalled;
                }

                var emissionColor = GetColor(material, "_OpenPbrEmissionColor", Color.white);
                var emissionLuminance = GetFloat(material, "_OpenPbrEmissionLuminance", 0f);

                metalFactor = GetFloat(material, "_OpenPbrBaseMetalness", 0f);
                transmissionWeight = GetFloat(material, "_OpenPbrTransmissionWeight", 0f);
                coatWeight = GetFloat(material, "_OpenPbrCoatWeight", 0f);
                fuzzWeight = GetFloat(material, "_OpenPbrFuzzWeight", 0f);
                thinTranslucencyWeight = (flags & RowFlagThinWalled) != 0u ? GetFloat(material, "_OpenPbrSubsurfaceWeight", 0f) : 0f;

                var specularColor = GetColor(material, "_OpenPbrSpecularColor", Color.white);

                row.SpecularColorWeight = new Vector4(
                    specularColor.r,
                    specularColor.g,
                    specularColor.b,
                    GetFloat(material, "_OpenPbrSpecularWeight", 1f));

                var transmissionColor = GetColor(material, "_OpenPbrTransmissionColor", Color.white);

                row.TransmissionColorWeight = new Vector4(transmissionColor.r, transmissionColor.g, transmissionColor.b, transmissionWeight);

                var coatColor = GetColor(material, "_OpenPbrCoatColor", Color.white);

                row.CoatColorWeight = new Vector4(coatColor.r, coatColor.g, coatColor.b, coatWeight);

                row.EmissionFactorMetalness = new Vector4(
                    emissionColor.r * emissionLuminance,
                    emissionColor.g * emissionLuminance,
                    emissionColor.b * emissionLuminance,
                    metalFactor);

                var fuzzColor = GetColor(material, "_OpenPbrFuzzColor", Color.white);

                row.FuzzColorWeight = new Vector4(fuzzColor.r, fuzzColor.g, fuzzColor.b, fuzzWeight);

                var subsurfaceColor = GetColor(material, "_OpenPbrSubsurfaceColor", new Color(.8f, .8f, .8f, 1f));

                row.SubsurfaceColorWeight = new Vector4(
                    subsurfaceColor.r,
                    subsurfaceColor.g,
                    subsurfaceColor.b,
                    GetFloat(material, "_OpenPbrSubsurfaceWeight", 0f));

                row.CoatExtrasOpacity = new Vector4(
                    GetFloat(material, "_OpenPbrCoatDarkening", 1f),
                    GetFloat(material, "_OpenPbrCoatAffectColor", 0f),
                    GetFloat(material, "_OpenPbrCoatAffectRoughness", 0f),
                    GetFloat(material, "_OpenPbrGeometryOpacity", 1f));

                row.ScalarsA = new Vector4(
                    GetFloat(material, "_OpenPbrBaseWeight", 1f),
                    GetFloat(material, "_OpenPbrBaseDiffuseRoughness", 0f),
                    GetFloat(material, "_OpenPbrSpecularRoughness", .3f),
                    GetFloat(material, "_OpenPbrSpecularRoughnessAnisotropy", 0f));

                row.ScalarsB = new Vector4(
                    GetFloat(material, "_OpenPbrCoatRoughness", 0f),
                    GetFloat(material, "_OpenPbrCoatRoughnessAnisotropy", 0f),
                    GetFloat(material, "_OpenPbrThinFilmWeight", 0f),
                    GetFloat(material, "_OpenPbrFuzzRoughness", .5f));

                row.Iors = new Vector4(
                    GetFloat(material, "_OpenPbrSpecularIOR", 1.5f),
                    GetFloat(material, "_OpenPbrCoatIOR", 1.6f),
                    GetFloat(material, "_OpenPbrThinFilmIOR", 1.4f),
                    GetFloat(material, "_OpenPbrSubsurfaceScatterAnisotropy", 0f));

                row.ConductorEtaThinFilmThickness = new Vector4(1f, 1f, 1f, GetFloat(material, "_OpenPbrThinFilmThickness", .5f));
                row.ConductorKTransmissionDepth = new Vector4(0f, 0f, 0f, GetFloat(material, "_OpenPbrTransmissionDepth", 1f));
                row.ConductorEdgeTintReserved = new Vector4(specularColor.r, specularColor.g, specularColor.b, 0f);

                var subsurfaceRadius = GetVector(material, "_OpenPbrSubsurfaceRadius", new Vector4(1f, .5f, .25f, 0f));

                row.SubsurfaceRadiusScale = new Vector4(
                    subsurfaceRadius.x,
                    subsurfaceRadius.y,
                    subsurfaceRadius.z,
                    GetFloat(material, "_OpenPbrSubsurfaceRadiusScale", 1f));
            }
            else
            {
                model = (uint)Mathf.Max(0f, GetFloat(material, "_MaterialModel", 0f) + .5f);

                flags |= RowFlagRoughnessFloor;

                var conductorK = GetVector(material, "_K", Vector4.zero);

                if (Mathf.Max(Mathf.Abs(conductorK.x), Mathf.Max(Mathf.Abs(conductorK.y), Mathf.Abs(conductorK.z))) > 1e-5f)
                {
                    flags |= RowFlagExplicitConductor;
                }

                metalFactor = GetFloat(material, "_Metallic", 0f);
                transmissionWeight = GetFloat(material, "_Transparency", 0f);
                coatWeight = GetFloat(material, "_Clearcoat", 0f);
                fuzzWeight = 0f;
                thinTranslucencyWeight = 0f;

                var emissionColor = GetColor(material, "_EmissionColor", Color.black);

                row.SpecularColorWeight = new Vector4(1f, 1f, 1f, 1f);
                row.TransmissionColorWeight = new Vector4(1f, 1f, 1f, transmissionWeight);
                row.CoatColorWeight = new Vector4(1f, 1f, 1f, coatWeight);
                row.EmissionFactorMetalness = new Vector4(emissionColor.r, emissionColor.g, emissionColor.b, metalFactor);
                row.FuzzColorWeight = new Vector4(1f, 1f, 1f, 0f);

                var subsurfaceColor = GetColor(material, "_SubsurfaceColor", Color.black);

                row.SubsurfaceColorWeight = new Vector4(
                    subsurfaceColor.r,
                    subsurfaceColor.g,
                    subsurfaceColor.b,
                    GetFloat(material, "_SubsurfaceWeight", 0f));

                row.CoatExtrasOpacity = new Vector4(1f, 0f, 0f, 1f);
                row.ScalarsA = new Vector4(1f, 0f, GetFloat(material, "_Roughness", .3f), GetFloat(material, "_Anisotropy", 0f));
                row.ScalarsB = new Vector4(GetFloat(material, "_ClearcoatRoughness", 0f), 0f, 0f, .3f);

                row.Iors = new Vector4(
                    GetFloat(material, "_IOR", 1.5f),
                    GetFloat(material, "_ClearcoatIOR", 1.5f),
                    1.5f,
                    GetFloat(material, "_SubsurfaceAnisotropy", 0f));

                var conductorEta = GetVector(material, "_Eta", Vector4.one);

                row.ConductorEtaThinFilmThickness = new Vector4(conductorEta.x, conductorEta.y, conductorEta.z, .5f);
                row.ConductorKTransmissionDepth = new Vector4(conductorK.x, conductorK.y, conductorK.z, 1f);

                var edgeTint = GetColor(material, "_ConductorEdgeTint", Color.white);

                row.ConductorEdgeTintReserved = new Vector4(edgeTint.r, edgeTint.g, edgeTint.b, 0f);

                var subsurfaceRadius = GetVector(material, "_SubsurfaceRadius", new Vector4(1f, .5f, .25f, 0f));

                row.SubsurfaceRadiusScale = new Vector4(
                    subsurfaceRadius.x,
                    subsurfaceRadius.y,
                    subsurfaceRadius.z,
                    GetFloat(material, "_SubsurfaceScale", 1f));
            }

            var complex =
                model == 2u || model == 3u || model == 4u ||
                metalFactor > 1e-4f ||
                transmissionWeight > 1e-4f ||
                coatWeight > 1e-4f ||
                fuzzWeight > 1e-4f ||
                thinTranslucencyWeight > 1e-4f;

            if (complex)
            {
                flags |= RowFlagComplex;
            }

            row.RowFlags = flags;
            row.MaterialModel = model;

            return row;
        }

        private static GpuMaterialRow BuildDefaultRow()
        {
            var row = new GpuMaterialRow()
            {
                BaseColorFactor = Color.white,
                SpecularColorWeight = new Vector4(
                1f,
                1f,
                1f,
                1f),
                TransmissionColorWeight = new Vector4(
                1f,
                1f,
                1f,
                0f),
                CoatColorWeight = new Vector4(
                1f,
                1f,
                1f,
                0f),
                EmissionFactorMetalness = Vector4.zero,
                FuzzColorWeight = new Vector4(
                1f,
                1f,
                1f,
                0f),
                SubsurfaceColorWeight = Vector4.zero,
                CoatExtrasOpacity = new Vector4(
                1f,
                0f,
                0f,
                1f),
                ScalarsA = new Vector4(
                1f,
                0f,
                .3f,
                0f),
                ScalarsB = new Vector4(
                0f,
                0f,
                0f,
                .3f),
                Iors = new Vector4(
                1.5f,
                1.5f,
                1.5f,
                0f),
                ConductorEtaThinFilmThickness = new Vector4(
                1f,
                1f,
                1f,
                .5f),
                ConductorKTransmissionDepth = new Vector4(
                0f,
                0f,
                0f,
                1f),
                ConductorEdgeTintReserved = new Vector4(
                1f,
                1f,
                1f,
                0f),
                SubsurfaceRadiusScale = new Vector4(
                1f,
                .5f,
                .25f,
                1f),
                BaseMapST = new Vector4(
                1f,
                1f,
                0f,
                0f),
                EmissionMapST = new Vector4(
                1f,
                1f,
                0f,
                0f),
                RowFlags = RowFlagRoughnessFloor,
                MaterialModel = 0u
            };

            return row;
        }

        private static bool BuildAtlas(ref RenderTexture atlas, List<Texture> textures, bool srgb, List<(Texture, uint)> sources)
        {
            bool changed = sources.Count != textures.Count;
            for (var j = 0; !changed && j < textures.Count; j++)
            {
                var texture = textures[j];
                if (!texture) texture = Texture2D.whiteTexture;
                changed = !ReferenceEquals(sources[j].Item1, texture) || sources[j].Item2 != texture.updateCount;
            }
            if (!changed && atlas && atlas.IsCreated()) return false;
            var size = AtlasMinSize;
            foreach (var texture in textures)
                if (texture) size = Mathf.Max(size, Mathf.Max(texture.width, texture.height));
            size = Mathf.Min(size, AtlasMaxSize);

            var depth = Mathf.Max(1, textures.Count);

            if (atlas != null && (atlas.width != size || atlas.volumeDepth != depth))
            {
                atlas.Release();
                Object.DestroyImmediate(atlas);

                atlas = null;
            }

            bool recreate = atlas == null || !atlas.IsCreated();

            if (atlas == null)
            {
                var format = !srgb && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RG16)
                    ? RenderTextureFormat.RG16 : RenderTextureFormat.ARGB32;
                var descriptor = new RenderTextureDescriptor(size, size, format, 0)
                {
                    dimension = TextureDimension.Tex2DArray,
                    volumeDepth = depth,
                    sRGB = srgb,
                    useMipMap = true,
                    autoGenerateMips = false
                };

                atlas = new RenderTexture(descriptor)
                {
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Trilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            if (!atlas.IsCreated())
                atlas.Create();

            if (recreate || sources.Count != textures.Count) sources.Clear();
            var cmd = CommandBufferPool.Get("LucentPath Material Atlas");

            if (textures.Count == 0)
                cmd.Blit(Texture2D.whiteTexture, atlas, Vector2.one, Vector2.zero, 0, 0);

            for (var i = 0; i < textures.Count; i++)
            {
                var texture = textures[i] ? textures[i] : Texture2D.whiteTexture;
                var source = (texture, texture.updateCount);
                if (i == sources.Count) sources.Add(source);
                else
                {
                    if (sources[i].Item1 == texture && sources[i].Item2 == source.updateCount) continue;
                    sources[i] = source;
                }
                cmd.Blit(texture, atlas, Vector2.one, Vector2.zero, 0, i);
            }

            cmd.GenerateMips(atlas);
            Graphics.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
            return true;
        }

        public bool IsReady => _tableBuffer != null && _tableBuffer.IsValid() &&
            _baseAtlas.IsReady && _materialMapAtlas.IsReady && _emissionAtlas.IsReady;

        private void Bind()
        {
            Shader.SetGlobalBuffer(_lucentMaterialTableProperty, _tableBuffer);
            Shader.SetGlobalInt(_lucentMaterialTableCountProperty, Mathf.Max(_slots.Count, 1));

            _baseAtlas.Bind();
            _materialMapAtlas.Bind();
            _emissionAtlas.Bind();
        }

        private static void ReleaseAtlas(ref RenderTexture atlas)
        {
            if (atlas == null)
            {
                return;
            }

            atlas.Release();
            Object.DestroyImmediate(atlas);

            atlas = null;
        }
    }
}
