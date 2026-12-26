using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    internal class DXRMaterialTable
    {
        private readonly Dictionary<EntityId, uint> _materialCrcs = new();
        private readonly List<Material> _materials = new();
        private ComputeBuffer _tableBuffer;
        private readonly AtlasSet _baseAtlas = new("_LucentBaseAtlas", true);
        private readonly AtlasSet _materialMapAtlas = new("_LucentMaterialMapAtlas", false);
        private readonly AtlasSet _emissionAtlas = new("_LucentEmissionAtlas", true);
        private GpuMaterialRow[] _rows;

        private bool _isDirty;
        public int Revision { get; private set; }

        private const int AtlasMaxSize = 4096;
        private const int AtlasMinSize = 4;
        private const uint RowFlagOpenPbr = 1u;
        private const uint RowFlagExplicitConductor = 2u;
        private const uint RowFlagThinWalled = 4u;
        private const uint RowFlagRoughnessFloor = 8u;
        private const uint RowFlagComplex = 16u;
        private const uint RowFlagSubsurfaceUseBaseMap = 32u;
        private const uint RowFlagEnvironment = 64u;

        private static readonly int _lucentMaterialIndexProperty = Shader.PropertyToID("_LucentMaterialIndex");
        private static readonly int _lucentMaterialTableProperty = Shader.PropertyToID("_LucentMaterialTable");
        private static readonly int _lucentMaterialTableCountProperty = Shader.PropertyToID("_LucentMaterialTableCount");

        private static readonly int _baseMapProperty = Shader.PropertyToID("_BaseMap");
        private static readonly int _emissionMapProperty = Shader.PropertyToID("_EmissionMap");
        private static readonly int _subsurfaceMapProperty = Shader.PropertyToID("_OpenPbrSubsurfaceMap");
        private static readonly int _metallicRoughnessMapProperty = Shader.PropertyToID("_MetallicRoughnessMap");

        public void Update(RayTracingInstanceMaterialCRC[] materialsCrc)
        {
            _isDirty = _materials.Count == 0 || !_baseAtlas.IsReady || !_materialMapAtlas.IsReady || !_emissionAtlas.IsReady;

            if (materialsCrc != null)
            {
                for (var i = 0; i < materialsCrc.Length; i++)
                {
                    var entry = materialsCrc[i];

                    if (_materialCrcs.TryGetValue(entry.entityId, out uint crc) && crc == (uint)entry.crc)
                    {
                        continue;
                    }

                    _materialCrcs[entry.entityId] = (uint)entry.crc;

                    var material = Resources.EntityIdToObject(entry.entityId) as Material;

                    if (material == null)
                    {
                        continue;
                    }

                    if (_materials.Contains(material) == false)
                    {
                        _materials.Add(material);
                    }

                    _isDirty = true;
                }
            }

            if (_isDirty)
            {
                Rebuild();
                Revision = unchecked(Revision + 1);
            }

            Bind();
        }

        public void Dispose()
        {
            _tableBuffer?.Release();

            _tableBuffer = null;

            _baseAtlas.Dispose();
            _materialMapAtlas.Dispose();
            _emissionAtlas.Dispose();
            _materialCrcs.Clear();
            _materials.Clear();
        }

        private void Rebuild()
        {
            _materials.RemoveAll(m => m == null);

            var count = Mathf.Max(_materials.Count, 1);

            _rows = new GpuMaterialRow[count];

            _baseAtlas.Begin();
            _materialMapAtlas.Begin();
            _emissionAtlas.Begin();

            for (var i = 0; i < _materials.Count; i++)
            {
                var material = _materials[i];

                material.SetInteger(_lucentMaterialIndexProperty, i);

                _rows[i] = BuildRow(
                    material,
                    _baseAtlas.ResolveLayer(material, _baseMapProperty),
                    _materialMapAtlas.ResolveLayer(material, _metallicRoughnessMapProperty),
                    _emissionAtlas.ResolveLayer(material, _emissionMapProperty));
                if (_rows[i].SubsurfaceColorWeight.w > 0f)
                    _rows[i].LayerSubsurface = _baseAtlas.ResolveLayer(material, _subsurfaceMapProperty);
            }

            if (_materials.Count == 0)
            {
                _rows[0] = BuildDefaultRow();
            }

            if (_tableBuffer == null || _tableBuffer.count < count)
            {
                _tableBuffer?.Release();

                _tableBuffer = new ComputeBuffer(
                    count,
                    System.Runtime.InteropServices.Marshal.SizeOf<GpuMaterialRow>(),
                    ComputeBufferType.Structured);
            }

            _tableBuffer.SetData(_rows, 0, 0, count);

            _baseAtlas.Build();
            _materialMapAtlas.Build();
            _emissionAtlas.Build();

            _isDirty = false;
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

            public uint ResolveLayer(Material material, int property)
            {
                if (!material.HasProperty(property))
                    return 0u;

                var texture = material.GetTexture(property);
                if (texture == null)
                    return 0u;
                if (_layers.TryGetValue(texture, out var layer))
                    return layer;

                var size = Mathf.Max(texture.width, texture.height);
                var index = size <= 512 ? 0 : size <= 1024 ? 1 : size <= 2048 ? 2 : 3;
                var textures = _buckets[index].Textures;
                layer = ((uint)textures.Count << 2 | (uint)index) + 1u;
                textures.Add(texture);
                _layers.Add(texture, layer);
                return layer;
            }

            public void Build()
            {
                for (var i = 0; i < _buckets.Length; ++i)
                {
                    var bucket = _buckets[i];
                    BuildAtlas(ref bucket.Atlas, bucket.Textures, _srgb, bucket.Sources);
                    _logSizes[i] = Mathf.Log(bucket.Atlas.width, 2f);
                }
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

        private static float GetFloat(Material material, string name, float fallback)
        {
            return material.HasProperty(name) ? material.GetFloat(name) : fallback;
        }

        private static Vector4 GetTextureTransform(Material material, string name)
        {
            if (!material.HasProperty(name))
                return new Vector4(1f, 1f, 0f, 0f);

            var scale = material.GetTextureScale(name);
            var offset = material.GetTextureOffset(name);
            return new Vector4(scale.x, scale.y, offset.x, offset.y);
        }

        private static Vector4 GetVector(Material material, string name, Vector4 fallback)
        {
            return material.HasProperty(name) ? material.GetVector(name) : fallback;
        }

        private static Color GetColor(Material material, string name, Color fallback)
        {
            return (material.HasProperty(name) ? material.GetColor(name) : fallback).linear;
        }

        private static GpuMaterialRow BuildEnvironmentRow(Material material, uint baseLayer, bool water)
        {
            var row = BuildDefaultRow();
            row.MaterialModel = 5u;
            row.RowFlags = RowFlagOpenPbr | RowFlagComplex | RowFlagEnvironment;
            row.ScalarsA.z = material.GetFloat("_OpenPbrSpecularRoughness");

            if (water)
            {
                var tint = GetColor(material, "_WaterColor", Color.white);
                row.BaseColorFactor = GetColor(material, "_WaterBodyColor", Color.white);
                row.TransmissionColorWeight = new Vector4(tint.r, tint.g, tint.b,
                    1f - Mathf.Clamp01(material.GetFloat("_WaterTurbidity")));
                row.ConductorKTransmissionDepth.w = Mathf.Max(.01f, material.GetFloat("_WaterDepth"));
                row.Iors.x = material.GetFloat("_OpenPbrSpecularIOR");
                return row;
            }

            row.RowFlags |= RowFlagThinWalled | RowFlagSubsurfaceUseBaseMap;
            row.BaseColorFactor = GetColor(material, "_BaseColor", Color.white);
            row.LayerBase = baseLayer;
            row.BaseMapST = GetTextureTransform(material, "_BaseMap");
            row.BaseLogScale = .5f * Mathf.Log(Mathf.Max(Mathf.Abs(row.BaseMapST.x * row.BaseMapST.y), 1e-12f), 2f);
            row.SpecularColorWeight.w = material.GetFloat("_OpenPbrSpecularWeight");
            row.Iors.w = 2f * Mathf.Clamp01(material.GetFloat("_LeafForwardFraction")) - 1f;
            var scatter = GetColor(material, "_LeafScatterColor", Color.white);
            row.SubsurfaceColorWeight = new Vector4(scatter.r, scatter.g, scatter.b,
                Mathf.Clamp01(material.GetFloat("_LeafScatterWeight")));
            return row;
        }

        private GpuMaterialRow BuildRow(Material material, uint baseLayer, uint materialMapLayer, uint emissionLayer)
        {
            bool water = material.HasProperty("_WaterDepth");
            if (water || material.HasProperty("_LeafScatterWeight"))
                return BuildEnvironmentRow(material, baseLayer, water);

            var row = new GpuMaterialRow();
            var openPbr = material.HasProperty("_OpenPbrBaseWeight");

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

        private static void BuildAtlas(ref RenderTexture atlas, List<Texture> textures, bool srgb, List<(Texture, uint)> sources)
        {
            bool changed = sources.Count != textures.Count;
            var size = AtlasMinSize;

            for (var j = 0; j < textures.Count; j++)
            {
                var texture = textures[j];
                if (!changed && (sources[j].Item1 != texture || sources[j].Item2 != texture.updateCount))
                    changed = true;

                size = Mathf.Max(size, Mathf.Max(texture.width, texture.height));
            }

            size = Mathf.Min(size, AtlasMaxSize);

            var depth = Mathf.Max(1, textures.Count);

            if (atlas != null && (atlas.width != size || atlas.volumeDepth != depth))
            {
                atlas.Release();
                Object.DestroyImmediate(atlas);

                atlas = null;
            }

            if (!changed && atlas != null && atlas.IsCreated())
                return;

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

            sources.Clear();
            var cmd = CommandBufferPool.Get("LucentPath Material Atlas");

            if (textures.Count == 0)
                cmd.Blit(Texture2D.whiteTexture, atlas, Vector2.one, Vector2.zero, 0, 0);

            for (var i = 0; i < textures.Count; i++)
            {
                sources.Add((textures[i], textures[i].updateCount));
                cmd.Blit(textures[i], atlas, Vector2.one, Vector2.zero, 0, i);
            }

            cmd.GenerateMips(atlas);
            Graphics.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }

        private void Bind()
        {
            if (_tableBuffer == null)
            {
                Rebuild();
            }

            Shader.SetGlobalBuffer(_lucentMaterialTableProperty, _tableBuffer);
            Shader.SetGlobalInt(_lucentMaterialTableCountProperty, Mathf.Max(_materials.Count, 1));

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
