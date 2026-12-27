using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
#if UNITY_EDITOR
using UnityEditor.ShaderKeywordFilter;
#endif

namespace LucentPath.Rendering
{
    [CreateAssetMenu(menuName = "Rendering/LucentPath Pipeline", fileName = "LucentPath_Pipeline")]
    public sealed class LucentPathPipelineAsset : RenderPipelineAsset<LucentPathRenderPipeline>, IRenderGraphEnabledRenderPipeline
    {
#if UNITY_EDITOR
        [ApplyRulesIfTagsEqual("RenderPipeline", "UniversalPipeline")]
        [RemoveIf(true, keywordNames: new[]
        {
            "_MAIN_LIGHT_SHADOWS", "_MAIN_LIGHT_SHADOWS_CASCADE", "_MAIN_LIGHT_SHADOWS_SCREEN",
            "_ADDITIONAL_LIGHTS_VERTEX", "_ADDITIONAL_LIGHTS", "_ADDITIONAL_LIGHT_SHADOWS",
            "_SHADOWS_SOFT", "_SHADOWS_SOFT_LOW", "_SHADOWS_SOFT_MEDIUM", "_SHADOWS_SOFT_HIGH",
            "_REFLECTION_PROBE_BOX_PROJECTION", "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_ATLAS",
            "REFLECTION_PROBE_ROTATION", "_SCREEN_SPACE_REFLECTION", "_SCREEN_SPACE_OCCLUSION",
            "_SCREEN_SPACE_IRRADIANCE", "_CLUSTER_LIGHT_LOOP", "_LIGHT_COOKIES", "_LIGHT_LAYERS",
            "_DBUFFER_MRT1", "_DBUFFER_MRT2", "_DBUFFER_MRT3", "_WRITE_RENDERING_LAYERS",
            "PROBE_VOLUMES_L1", "PROBE_VOLUMES_L2", "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON",
            "DIRLIGHTMAP_COMBINED", "LIGHTMAP_SHADOW_MIXING", "SHADOWS_SHADOWMASK",
            "LIGHTMAP_BICUBIC_SAMPLING", "USE_LEGACY_LIGHTMAPS", "_RENDER_PASS_ENABLED",
            "_FOG_ANALYTIC", "_FOG_VOLUMETRIC", "_VOLUMETRIC_FOG", "DEBUG_DISPLAY"
        })]
        private const bool _excludeUniversalLighting = true;
#endif
        public LucentPathRendererData Renderer;
        public VolumeProfile DefaultProfile;
        public Shader PresentationShader;

        public bool isImmediateModeSupported => false;

        protected override RenderPipeline CreatePipeline()
        {
            if (!Renderer || !DefaultProfile || !PresentationShader)
                throw new System.InvalidOperationException("LucentPath requires renderer settings, a default volume profile and a presentation shader.");
            return new LucentPathRenderPipeline(this);
        }
    }
}
