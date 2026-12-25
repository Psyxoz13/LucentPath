using LucentPath.Rendering.Settings;
using LucentPath.Upscale.DLSS;
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Rendering
{
    public abstract class LucentPathRendererSettings : LucentPathUrpRendererData
    {
        public Action OnValidated;

        [Header("Shaders")]
        public RayTracingShader PathTracingRayGenShader;

        public ComputeShader ResolveSecondaryGuidesCompute;
        public ComputeShader AccumulateFrameCompute;
        public ComputeShader PrepareBuffersCompute;
        public ComputeShader AtrousFilterCompute;
        public ComputeShader ShadeCompute;
        public ComputeShader CompactPathsCompute;
        public ComputeShader TaaCompute;
        public ComputeShader EnvBuildCdfCompute;
        public ComputeShader BsdfMultiScatterBakeCompute;
        public Shader CompositeShader;
        public Shader FxaaShader;
        public Shader BloomShader;
        public Shader WaterShader;
        public Shader FoliageShader;

        public DlssSettings DlssSettings = new();
        public StreamlineSettings StreamlineSettings = new();
        public PathTracingSettings PathTracingSettings = new();
        public PathReuseSettings PathReuseSettings = new();
        public TemporalHistorySettings TemporalHistorySettings = new();
        public TemporalHistoryRejectionSettings TemporalHistoryRejectionSettings = new();
        public TemporalHistoryConfidenceSettings TemporalHistoryConfidenceSettings = new();
        public DisocclusionRecoverySettings DisocclusionRecoverySettings = new();
        public ATrousSettings ATrousSettings = new();
        public FireflySuppressionSettings FireflySuppressionSettings = new();
        public RadianceCacheSettings RadianceCacheSettings = new();
        public CheckerboardSettings CheckerboardSettings = new();
        public TaaSettings TaaSettings = new();
        public SamplerSettings SamplerSettings = new();
        public SubsurfaceSettings SubsurfaceSettings = new();

#if UNITY_EDITOR
        public void ValidateForEditor()
        {
            DlssSettings.Validate();
            StreamlineSettings.SetUnityProjectId(UnityEditor.PlayerSettings.productGUID.ToString());
            StreamlineSettings.Validate();
            OnValidated?.Invoke();
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
        }

#endif

        protected override void OnValidate()
        {
            base.OnValidate();
            OnValidated?.Invoke();
        }
    }
}
