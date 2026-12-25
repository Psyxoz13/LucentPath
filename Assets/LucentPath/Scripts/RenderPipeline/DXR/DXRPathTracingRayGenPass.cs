using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using static LucentPath.Rendering.PipelineShaderProperties;

namespace LucentPath.Rendering
{
    internal class DXRPathTracingRayGenPass
    {
        private readonly DXRPipelineResources _resources;
        private readonly DXRKernelLibrary _kernels;

        private static readonly int _shadowReplayPaths = Shader.PropertyToID("_ShadowReplayPaths");
        private static readonly int _shadowReplayArgs = Shader.PropertyToID("_ShadowReplayArgs");
        private const int DefaultThreadGroupSize = 8;
        private const int SurvivingPathArgsOffset = 5 * sizeof(uint);
        private const int PathReusePairDistance = 2;
        private const int PathReuseCellGroups = DXRCameraResourceCache.PathReuseCellCount / 64;
        private const int PathPlaneUnsplit = 0;
        private const int PathPlaneMain = 1;
        private const int PathPlaneDeltaReflection = 2;
        private const int PathPlaneSecondDeltaReflection = 3;
        private static readonly CustomSampler _marker = CustomSampler.Create("LucentPath.DXR.PathTracingRayGen", true);
        private static readonly CustomSampler _primarySampleMarker = CustomSampler.Create("LucentPath.DXR.PrimarySample", true);
        private static readonly CustomSampler _taaCoverageMarker = CustomSampler.Create("LucentPath.DXR.TaaCoverage", true);
        private static readonly CustomSampler _coverageMarker = CustomSampler.Create("LucentPath.DXR.CoverageLighting", true);
        private static readonly CustomSampler _intersectMarker = CustomSampler.Create("LucentPath.DXR.RTASIntersectResolve", true);
        private static readonly CustomSampler _resolveSecondaryGuidesMarker = CustomSampler.Create("LucentPath.DXR.ResolveSecondaryGuides", true);
        private static readonly CustomSampler _accumulateMarker = CustomSampler.Create("LucentPath.DXR.AccumulateFrame", true);
        private static readonly CustomSampler _primaryShadeMarker = CustomSampler.Create("LucentPath.DXR.Shade.Primary", true);
        private static readonly CustomSampler _bounceShadeMarker = CustomSampler.Create("LucentPath.DXR.Shade.Bounce", true);
        private static readonly CustomSampler _deltaReflectionPlaneMarker = CustomSampler.Create("LucentPath.DXR.DeltaReflectionPlane", true);
        private static readonly CustomSampler _pathReuseMarker = CustomSampler.Create("LucentPath.DXR.SpatialPathReuse", true);
        private static readonly CustomSampler _adaptiveGuidesMarker = CustomSampler.Create("LucentPath.DXR.Adaptive.Guides", true);
        private static readonly CustomSampler _adaptiveAllocationMarker = CustomSampler.Create("LucentPath.DXR.Adaptive.Allocation", true);
        private static readonly uint[] _adaptiveReset = new uint[10];
        private static readonly uint[] _emptyRayDispatch = { 0u, 1u, 1u };

        public DXRPathTracingRayGenPass(DXRPipelineResources context, DXRKernelLibrary kernels)
        {
            _resources = context;
            _kernels = kernels;
        }

        public void DispatchTaaCoverage(CommandBuffer cmd, CameraState state)
        {
            var shader = _resources.PathTracingRayGenShader;
            cmd.SetRayTracingTextureParam(shader, TaaCoverageCenterGuideProperty, state.StableTaaGuide.nameID);
            cmd.SetRayTracingTextureParam(shader, TaaCoverageShadingGuideProperty, state.SurfaceSignal.Guide1.nameID);
            cmd.SetRayTracingTextureParam(shader, TaaSubpixelOwnersWriteProperty, state.TaaSubpixelOwners.nameID);
            cmd.BeginSample(_taaCoverageMarker);
            cmd.DispatchRays(shader, "RayGenTaaCoverage", (uint)state.Width, (uint)state.Height, 1);
            cmd.EndSample(_taaCoverageMarker);
        }

        public void Dispatch(
            CommandBuffer cmd,
            Camera camera,
            CameraState state,
            int lightCount,
            int analyticAreaLightCount,
            Matrix4x4 viewMatrix,
            Matrix4x4 viewProj,
            Matrix4x4 nonJitteredViewProj,
            Matrix4x4 invViewProj,
            Matrix4x4 prevViewMatrix,
            Matrix4x4 prevViewProj,
            Vector3 prevCameraWorldPos,
            float nearClipNdc,
            float farClipNdc,
            bool isOrthographic,
            CameraLensState lensState,
            Vector3 cameraWorldPos,
            int frameIndex,
            bool hasValidHistory,
            bool useFrameCameraJitter,
            Matrix4x4 invNonJitteredViewProj,
            bool useWaveNee,
            bool usePresampledEnvironment,
            bool useCheckerboard,
            bool captureReblurDistances)
        {
            cmd.BeginSample(_marker);

            {
                cmd.SetGlobalInt(UseFrameCameraJitterProperty, useFrameCameraJitter ? 1 : 0);
                var samplesPerPixel = state.FrameSettings.SamplesPerPixel;
                var surfaceBounces = state.FrameSettings.SurfaceBounces;
                var reflectionBounces = state.FrameSettings.ReflectionBounces;
                var transmissionBounces = state.FrameSettings.TransmissionBounces;
                var groupsX = Mathf.CeilToInt(state.Width / (float)DefaultThreadGroupSize);
                var groupsY = Mathf.CeilToInt(state.Height / (float)DefaultThreadGroupSize);
                var shadeNeededGroups = Mathf.CeilToInt(state.Width * state.Height / 64f);
                var shadeGroupsX = Mathf.Min(shadeNeededGroups, 65535);
                var shadeGroupsY = Mathf.CeilToInt(shadeNeededGroups / (float)shadeGroupsX);
                var shadeDispatchStride = shadeGroupsX * 64;
                var shader = _resources.PathTracingRayGenShader;

                cmd.SetRayTracingIntParam(shader, WriteStableTaaGuideProperty, state.StableTaaGuide != null ? 1 : 0);
                cmd.SetRayTracingMatrixParam(shader, InvNonJitteredViewProjMatrixProperty, invNonJitteredViewProj);
                cmd.SetRayTracingTextureParam(shader, StableTaaGuideProperty, (state.StableTaaGuide ?? state.FilterPing).nameID);
                cmd.SetRayTracingTextureParam(shader, TaaExpectedPreviousDepthProperty,
                    (state.TaaExpectedPreviousDepth ?? state.PrimaryHitDistance).nameID);
                cmd.SetRayTracingIntParam(shader, "_CaptureReblurDistances", captureReblurDistances ? 1 : 0);
                cmd.SetRayTracingTextureParam(shader, "_ReblurFirstHitDistance",
                    captureReblurDistances ? state.Reblur.FirstHitDistance.nameID : state.ReblurFirstHitDistance.nameID);
                if (captureReblurDistances)
                    CoreUtils.SetRenderTarget(cmd, state.Reblur.FirstHitDistance, ClearFlag.Color, Color.clear);

                for (var i = 0; i < _resources.FrameComputes.Length; i++)
                {
                    var frameCompute = _resources.FrameComputes[i];

                    _kernels.SetFrameComputeParameters(
                        cmd,
                        frameCompute.Compute,
                        state,
                        lightCount,
                        analyticAreaLightCount,
                        viewMatrix,
                        viewProj,
                        nonJitteredViewProj,
                        invViewProj,
                        prevViewMatrix,
                        prevViewProj,
                        prevCameraWorldPos,
                        cameraWorldPos,
                        nearClipNdc,
                        farClipNdc,
                        isOrthographic,
                        lensState,
                        frameIndex,
                        hasValidHistory, useCheckerboard);
                }

                cmd.SetRenderTarget(state.FrameSurfaceSignalSum.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);

                cmd.SetRenderTarget(state.FrameReflectionSignalSum.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);

                cmd.SetRenderTarget(state.FrameTransmissionSignalSum.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.FrameShadowSum.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.FrameEmissionSum.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.PrimaryDiffuseAlbedo.nameID);
                cmd.ClearRenderTarget(false, true, Color.white);
                cmd.SetRenderTarget(state.PrimarySpecularF0.nameID);
                cmd.ClearRenderTarget(false, true, Color.white);
                cmd.SetRenderTarget(state.PrimaryTransmissionTint.nameID);
                cmd.ClearRenderTarget(false, true, Color.white);
                cmd.SetRenderTarget(state.ReflectionHitDistance.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.TransmissionHitDistance.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.ReflectionGuideEvent.Event0.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.ReflectionGuideEvent.Event1.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.ReflectionGuideEvent.Event2.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.ReflectionGuideEvent.Event3.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.TransmissionGuideEvent.Event0.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.TransmissionGuideEvent.Event1.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.TransmissionGuideEvent.Event2.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(state.TransmissionGuideEvent.Event3.nameID);
                cmd.ClearRenderTarget(false, true, Color.clear);

                _kernels.BindResolveSecondaryGuideResources(cmd, state, lightCount);

                _kernels.SetFrameRayTracingParameters(
                    cmd,
                    shader,
                    state,
                    lightCount,
                    analyticAreaLightCount,
                    viewMatrix,
                    viewProj,
                    nonJitteredViewProj,
                    invViewProj,
                    prevViewMatrix,
                    prevViewProj,
                    prevCameraWorldPos,
                    cameraWorldPos,
                    nearClipNdc,
                    farClipNdc,
                    isOrthographic,
                    lensState,
                    frameIndex,
                    hasValidHistory, useCheckerboard);

                cmd.SetRayTracingAccelerationStructure(shader, "_RayTracingAccelerationStructure", _resources.RTAS);
                cmd.SetRayTracingBufferParam(shader, "_Lights", _resources.LightBuffer);
                cmd.SetRayTracingBufferParam(shader, "_SobolMatricesBuffer", _resources.SobolMatricesBuffer);
                cmd.SetRayTracingBufferParam(shader, "_PathStates", state.PathStateBuffer);
                cmd.SetRayTracingBufferParam(shader, PathFlagsProperty, state.PathFlagsBuffer);
                cmd.SetRayTracingBufferParam(shader, HitGBufferProperty, state.HitGBuffer);
                cmd.SetRayTracingBufferParam(shader, ActivePathIndicesProperty, state.ActivePathIndicesBuffer);
                cmd.SetRayTracingBufferParam(shader, DeltaReflectionPrimaryHitsProperty, state.DeltaReflectionPrimaryHitsBuffer);
                cmd.SetRayTracingBufferParam(shader, DeltaReflectionArgsProperty, state.DeltaReflectionArgsBuffer);

                if (_resources.MaterialCache != null)
                {
                    cmd.SetRayTracingBufferParam(shader, MaterialCacheProperty, _resources.MaterialCache);
                    cmd.SetRayTracingIntParam(shader, MaterialCacheCapacityProperty, _resources.MaterialCache.count);
                }

                if (_resources.EmissiveSurfelBuffer != null && _resources.EmissiveSurfelCounter != null && _resources.EmissiveSurfelOccupancy != null)
                {
                    cmd.SetRayTracingBufferParam(shader, "_EmissiveSurfels", _resources.EmissiveSurfelBuffer);
                    cmd.SetRayTracingBufferParam(shader, "_EmissiveSurfelCounter", _resources.EmissiveSurfelCounter);
                    cmd.SetRayTracingBufferParam(shader, "_EmissiveSurfelOccupancy", _resources.EmissiveSurfelOccupancy);
                    cmd.SetRayTracingIntParam(shader, "_EmissiveSurfelCapacity", _resources.EmissiveSurfelBuffer.count);
                }

                cmd.SetRayTracingBufferParam(shader, "_PathDistances", state.PathDistanceBuffer);

                if (state.RadianceCacheBuffer != null)
                {
                    var guidingSettings = _resources.Asset.RadianceCacheSettings;

                    cmd.SetRayTracingBufferParam(shader, "_RadianceCache", state.RadianceCacheBuffer);

                    cmd.SetRayTracingIntParam(
                        shader,
                        "_RadianceCacheCapacity",
                        state.RadianceCacheCapacity);

                    cmd.SetRayTracingIntParam(shader, "_RadianceCacheEnabled", guidingSettings != null && guidingSettings.IsEnabled ? 1 : 0);

                    cmd.SetRayTracingIntParam(
                        shader,
                        "_RadianceCacheMinSamples",
                        guidingSettings != null ? Mathf.Max(1, guidingSettings.MinSamples) : 16);

                    cmd.SetRayTracingIntParam(shader, "_RadianceCacheMinDepth", guidingSettings != null ? Mathf.Max(0, guidingSettings.MinDepth) : 1);

                    cmd.SetRayTracingFloatParam(
                        shader,
                        "_RadianceCacheBaseCellSize",
                        guidingSettings != null ? Mathf.Max(1e-4f, guidingSettings.BaseCellSize) : .05f);

                    cmd.SetRayTracingFloatParam(
                        shader,
                        "_RadianceCacheLodScale",
                        guidingSettings != null ? Mathf.Max(1e-4f, guidingSettings.LodScale) : 1f);

                    cmd.SetRayTracingFloatParam(
                        shader,
                        "_RadianceCacheCorrectionProbability",
                        guidingSettings != null ? Mathf.Clamp(guidingSettings.CorrectionProbability, .05f, 1f) : .5f);
                }

                cmd.SetRayTracingTextureParam(shader, "_FrameSurfaceSignalSum", state.FrameSurfaceSignalSum.nameID);
                cmd.SetRayTracingTextureParam(shader, "_FrameReflectionSignalSum", state.FrameReflectionSignalSum.nameID);
                cmd.SetRayTracingTextureParam(shader, "_FrameTransmissionSignalSum", state.FrameTransmissionSignalSum.nameID);
                cmd.SetRayTracingTextureParam(shader, "_FrameShadowSum", state.FrameShadowSum.nameID);
                cmd.SetRayTracingTextureParam(shader, "_FrameEmissionSum", state.FrameEmissionSum.nameID);

                var fireflySettings = _resources.Asset.FireflySuppressionSettings;

                cmd.SetRayTracingFloatParam(
                    shader,
                    "_IndirectClampHistoryScale",
                    state.IndirectClampHistoryScale);

                cmd.SetRayTracingTextureParam(
                    shader,
                    "_IndirectClampHistoryLutSurface",
                    fireflySettings != null && fireflySettings.IndirectClampHistoryLutSurface != null ? (Texture)fireflySettings.IndirectClampHistoryLutSurface : Texture2D.whiteTexture);

                cmd.SetRayTracingTextureParam(
                    shader,
                    "_IndirectClampHistoryLutReflection",
                    fireflySettings != null && fireflySettings.IndirectClampHistoryLutReflection != null ? (Texture)fireflySettings.IndirectClampHistoryLutReflection : Texture2D.whiteTexture);

                cmd.SetRayTracingTextureParam(
                    shader,
                    "_IndirectClampHistoryLutTransmission",
                    fireflySettings != null && fireflySettings.IndirectClampHistoryLutTransmission != null ? (Texture)fireflySettings.IndirectClampHistoryLutTransmission : Texture2D.whiteTexture);

                cmd.SetRayTracingTextureParam(shader, "_IndirectClampHistoryMomentsSurface", state.SurfaceSignal.PrevMoments.nameID);
                cmd.SetRayTracingTextureParam(shader, "_IndirectClampHistoryMomentsReflection", state.ReflectionSignal.PrevMoments.nameID);
                cmd.SetRayTracingTextureParam(shader, "_IndirectClampHistoryMomentsTransmission", state.TransmissionSignal.PrevMoments.nameID);
                cmd.SetRayTracingTextureParam(shader, "_PrimaryDiffuseAlbedo", state.PrimaryDiffuseAlbedo.nameID);
                cmd.SetRayTracingTextureParam(shader, "_PrimarySpecularF0", state.PrimarySpecularF0.nameID);
                cmd.SetRayTracingTextureParam(shader, "_PrimaryTransmissionTint", state.PrimaryTransmissionTint.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ReflectionHitDistance", state.ReflectionHitDistance.nameID);
                cmd.SetRayTracingTextureParam(shader, "_TransmissionHitDistance", state.TransmissionHitDistance.nameID);
                cmd.SetRayTracingTextureParam(shader, "_Guide0", state.SurfaceSignal.Guide0.nameID);
                cmd.SetRayTracingTextureParam(shader, "_Guide1", state.SurfaceSignal.Guide1.nameID);
                cmd.SetRayTracingTextureParam(shader, "_Guide2", state.SurfaceSignal.Guide2.nameID);
                cmd.SetRayTracingTextureParam(shader, PrevGuide0Property, state.SurfaceSignal.PrevGuide0.nameID);
                cmd.SetRayTracingTextureParam(shader, PrevGuide1Property, state.SurfaceSignal.PrevGuide1.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ShadowGuide0", state.ShadowSignal.Guide0.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ShadowGuide1", state.ShadowSignal.Guide1.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ShadowGuide2", state.ShadowSignal.Guide2.nameID);
                cmd.SetRayTracingTextureParam(shader, "_PrimaryHitDistance", state.PrimaryHitDistance.nameID);
                cmd.SetRayTracingTextureParam(shader, "_PrimaryRoughness", state.PrimaryRoughness.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ReflectionGuideEvent0", state.ReflectionGuideEvent.Event0.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ReflectionGuideEvent1", state.ReflectionGuideEvent.Event1.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ReflectionGuideEvent2", state.ReflectionGuideEvent.Event2.nameID);
                cmd.SetRayTracingTextureParam(shader, "_ReflectionGuideEvent3", state.ReflectionGuideEvent.Event3.nameID);
                cmd.SetRayTracingTextureParam(shader, "_TransmissionGuideEvent0", state.TransmissionGuideEvent.Event0.nameID);
                cmd.SetRayTracingTextureParam(shader, "_TransmissionGuideEvent1", state.TransmissionGuideEvent.Event1.nameID);
                cmd.SetRayTracingTextureParam(shader, "_TransmissionGuideEvent2", state.TransmissionGuideEvent.Event2.nameID);
                cmd.SetRayTracingTextureParam(shader, "_TransmissionGuideEvent3", state.TransmissionGuideEvent.Event3.nameID);
                cmd.SetRayTracingIntParam(shader, "_Width", state.Width);
                cmd.SetRayTracingIntParam(shader, "_Height", state.Height);
                cmd.SetRayTracingIntParam(shader, "_IsOrthographic", isOrthographic ? 1 : 0);
                cmd.SetRayTracingFloatParam(shader, "_NearClipNdc", nearClipNdc);
                cmd.SetRayTracingFloatParam(shader, "_FarClipNdc", farClipNdc);
                lensState.BindRayTracing(cmd, shader);
                cmd.SetRayTracingFloatParam(shader, "_DirectIntensity", Mathf.Max(0f, _resources.Asset.PathTracingSettings.DirectIntensity));
                cmd.SetRayTracingFloatParam(shader, "_BounceMaxDistance", Mathf.Max(.001f, _resources.Asset.PathTracingSettings.MaxBounceDistance));
                cmd.SetRayTracingFloatParam(shader, "_SurfaceBias", Mathf.Max(.00001f, _resources.Asset.PathTracingSettings.SurfaceBias));

                cmd.SetRayTracingFloatParam(
                    shader,
                    "_IndirectClampMultiplierSurface",
                    Mathf.Max(0f, _resources.Asset.FireflySuppressionSettings.IndirectClampMultiplierSurface));

                cmd.SetRayTracingFloatParam(
                    shader,
                    "_IndirectClampMultiplierReflection",
                    Mathf.Max(0f, _resources.Asset.FireflySuppressionSettings.IndirectClampMultiplierReflection));

                cmd.SetRayTracingFloatParam(
                    shader,
                    "_IndirectClampMultiplierTransmission",
                    Mathf.Max(0f, _resources.Asset.FireflySuppressionSettings.IndirectClampMultiplierTransmission));

                cmd.SetRayTracingIntParam(shader, "_SurfaceBounces", surfaceBounces);
                cmd.SetRayTracingIntParam(shader, "_ReflectionBounces", reflectionBounces);
                cmd.SetRayTracingIntParam(shader, "_TransmissionBounces", transmissionBounces);
                cmd.SetRayTracingIntParam(shader, "_LightCount", lightCount);
                cmd.SetRayTracingIntParam(shader, "_AnalyticAreaLightCount", analyticAreaLightCount);
                cmd.SetRayTracingVectorParam(shader, "_CameraWorldPos", cameraWorldPos);
                cmd.SetRayTracingVectorParam(shader, "_PrevCameraWorldPos", prevCameraWorldPos);
                cmd.SetRayTracingMatrixParam(shader, "_InvViewProjMatrix", invViewProj);
                cmd.SetRayTracingMatrixParam(shader, "_PrevViewProjMatrix", prevViewProj);
                cmd.SetRayTracingMatrixParam(shader, "_ViewMatrix", viewMatrix);
                cmd.SetRayTracingMatrixParam(shader, "_PrevViewMatrix", prevViewMatrix);
                cmd.SetRayTracingShaderPass(shader, "RayTracing");

                var shadeActive = _resources.ShadeAdvance.Compute != null;
                var compactActive = shadeActive && _resources.CompactPaths.Compute != null && _resources.ClearPathArgs.Compute != null;
                bool pathReuseActive = compactActive && surfaceBounces >= 2 && state.PathReuseScratch != null && state.PathReuseCells != null &&
                    _resources.ClearPathReuse.Compute != null && _resources.BeginPathReuse.Compute != null &&
                    _resources.FinishPathReuse.Compute != null && _resources.ResolvePathReuse.Compute != null &&
                    _resources.Asset.PathReuseSettings?.IsEnabled == true;
                if (pathReuseActive)
                    BindPathReuse(cmd, state);
                state.WasPathReuseActive = pathReuseActive;

                if (shadeActive)
                {
                    var replay = _resources.Asset.PathTracingSettings.IsAlphaTestedShadowTracing && compactActive;
                    var nee = _resources.ShadeNee;
                    cmd.SetKeyword(nee.Compute, new LocalKeyword(nee.Compute, "LUCENT_SHADOW_REPLAY"), replay);
                    if (replay)
                    {
                        useWaveNee = false;
                        usePresampledEnvironment = false;
                        var clear = _resources.ClearShadowKeys;
                        var cache = _resources.MaterialCache;
                        cmd.SetComputeBufferParam(clear.Compute, clear.Kernel, MaterialCacheProperty, cache);
                        cmd.SetComputeIntParam(clear.Compute, MaterialCacheCapacityProperty, cache.count);
                        DXRKernelLibrary.DispatchCompute(cmd, clear, Mathf.Min(65535, (cache.count - 1) / 256 + 1), 1);
                        cmd.SetComputeBufferParam(nee.Compute, nee.Kernel, _shadowReplayPaths, state.BootstrapActiveIndicesBuffer);
                        cmd.SetComputeBufferParam(nee.Compute, nee.Kernel, _shadowReplayArgs, state.ShadowReplayArgsBuffer);
                    }
                    var waveNee = new LocalKeyword(_resources.ShadeNee.Compute, "LUCENT_NEE_WAVE_ENVIRONMENT");
                    cmd.SetKeyword(_resources.ShadeNee.Compute, waveNee, useWaveNee);
                    var singleAnalyticCandidate = new LocalKeyword(_resources.ShadeNee.Compute, "LUCENT_NEE_SINGLE_ANALYTIC");
                    cmd.SetKeyword(_resources.ShadeNee.Compute, singleAnalyticCandidate,
                        _resources.Asset.PathTracingSettings.LightNeeRisCandidates <= 1);
                    _kernels.BindPathTracingResources(cmd, state, _resources.ShadeNee);
                    _kernels.BindPathTracingResources(cmd, state, _resources.ShadeAdvance);
                    cmd.SetComputeIntParam(_resources.ShadeAdvance.Compute, PathReusePairDistanceProperty, pathReuseActive ? PathReusePairDistance : 0);
                    cmd.SetComputeIntParam(_resources.ShadeNee.Compute, ShadeDispatchStrideProperty, shadeDispatchStride);
                    cmd.SetComputeBufferParam(_resources.ShadeNee.Compute, _resources.ShadeNee.Kernel, HitGBufferProperty, state.HitGBuffer);
                    cmd.SetComputeBufferParam(_resources.ShadeAdvance.Compute, _resources.ShadeAdvance.Kernel, HitGBufferProperty, state.HitGBuffer);

                    if (_resources.MaterialCache != null)
                    {
                        cmd.SetComputeBufferParam(
                            _resources.ShadeNee.Compute,
                            _resources.ShadeNee.Kernel,
                            MaterialCacheProperty,
                            _resources.MaterialCache);

                        cmd.SetComputeBufferParam(
                            _resources.ShadeAdvance.Compute,
                            _resources.ShadeAdvance.Kernel,
                            MaterialCacheProperty,
                            _resources.MaterialCache);

                        cmd.SetComputeIntParam(_resources.ShadeAdvance.Compute, MaterialCacheCapacityProperty, _resources.MaterialCache.count);
                    }
                }

                if (compactActive)
                {
                    cmd.SetComputeBufferParam(
                        _resources.ClearPathArgs.Compute,
                        _resources.ClearPathArgs.Kernel,
                        DispatchArgsProperty,
                        state.DispatchArgsBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.CompactPaths.Compute,
                        _resources.CompactPaths.Kernel,
                        PathFlagsProperty,
                        state.PathFlagsBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.CompactPaths.Compute,
                        _resources.CompactPaths.Kernel,
                        ActivePathIndicesProperty,
                        state.ActivePathIndicesBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.CompactPaths.Compute,
                        _resources.CompactPaths.Kernel,
                        SimplePathIndicesProperty,
                        state.SimplePathIndicesBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.CompactPaths.Compute,
                        _resources.CompactPaths.Kernel,
                        ComplexPathIndicesProperty,
                        state.ComplexPathIndicesBuffer);

                    cmd.SetComputeBufferParam(_resources.CompactPaths.Compute, _resources.CompactPaths.Kernel, HitGBufferProperty, state.HitGBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.CompactPaths.Compute,
                        _resources.CompactPaths.Kernel,
                        DispatchArgsProperty,
                        state.DispatchArgsBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.BuildShadeArgs.Compute,
                        _resources.BuildShadeArgs.Kernel,
                        DispatchArgsProperty,
                        state.DispatchArgsBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.ShadeNee.Compute,
                        _resources.ShadeNee.Kernel,
                        ActivePathIndicesProperty,
                        state.ActivePathIndicesBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.ShadeNee.Compute,
                        _resources.ShadeNee.Kernel,
                        DispatchArgsProperty,
                        state.DispatchArgsBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.ShadeAdvance.Compute,
                        _resources.ShadeAdvance.Kernel,
                        ActivePathIndicesProperty,
                        state.ActivePathIndicesBuffer);

                    cmd.SetComputeBufferParam(
                        _resources.ShadeAdvance.Compute,
                        _resources.ShadeAdvance.Kernel,
                        DispatchArgsProperty,
                        state.DispatchArgsBuffer);
                }

                bool adaptive = state.UsesAdaptiveMask;
                bool fullRate = !adaptive && state.AdaptiveBudget > 0;
                cmd.SetGlobalInt(AdaptiveFullRateProperty, fullRate ? 1 : 0);
                cmd.SetGlobalInt(AdaptiveWidthProperty, adaptive ? state.Width : 0);
                cmd.SetGlobalBuffer(AdaptiveReadProperty, state.AdaptiveSamples);
                cmd.SetRayTracingBufferParam(shader, AdaptiveWriteProperty, state.AdaptiveSamples);
                if (adaptive)
                {
                    cmd.SetRayTracingIntParam(shader, AdaptiveBudgetProperty, state.AdaptiveBudget);
                    cmd.SetRayTracingIntParam(shader, AdaptiveBaseBudgetProperty, state.AdaptiveBaseBudget);
                    cmd.SetRayTracingIntParam(shader, AdaptiveRotationProperty, useCheckerboard ? state.SampleCount >> 1 : state.SampleCount);
                }
                if (state.UsesAdaptiveCoverage)
                {
                    cmd.SetBufferData(state.AdaptiveSamples, _adaptiveReset, 0, 0, _adaptiveReset.Length);
                    var rejection = _resources.Asset.TemporalHistoryRejectionSettings;
                    cmd.SetRayTracingFloatParam(shader, TemporalDepthRejectThresholdProperty, Mathf.Max(.001f, rejection.DepthRejectThreshold));
                    cmd.SetRayTracingFloatParam(shader, TemporalNormalRejectThresholdProperty, Mathf.Clamp01(rejection.NormalRejectThreshold));
                    var sampling = state.FrameSettings.Adaptive;
                    cmd.SetRayTracingVectorParam(shader, AdaptiveWeightsProperty, sampling.Weights);
                    cmd.SetRayTracingIntParam(shader, AdaptiveThinCoverageProperty, Mathf.Clamp(sampling.ThinCoverage, 0, 3));
                    cmd.SetGlobalInt(PathPlaneProperty, PathPlaneMain);
                    cmd.SetRayTracingIntParam(shader, CurrentSampleIndexProperty, state.NextPathSampleIndex);
                    cmd.SetRayTracingIntParam(shader, WritePrimaryGuidesProperty, 1);
                    cmd.BeginSample(_adaptiveGuidesMarker);
                    cmd.DispatchRays(shader, "RayGenAdaptiveGuides", (uint)state.Width, (uint)state.Height, 1);
                    cmd.EndSample(_adaptiveGuidesMarker);
                    cmd.BeginSample(_adaptiveAllocationMarker);
                    if (state.TaaSubpixelOwners != null)
                        DispatchTaaCoverage(cmd, state);
                    else
                    {
                        cmd.SetRayTracingTextureParam(shader, TaaCoverageCenterGuideProperty,
                            (state.StableTaaGuide ?? state.SurfaceSignal.Guide1).nameID);
                        cmd.SetRayTracingTextureParam(shader, TaaCoverageShadingGuideProperty, state.SurfaceSignal.Guide1.nameID);
                        cmd.DispatchRays(shader, "RayGenAdaptiveCoverage", (uint)state.Width, (uint)state.Height, 1);
                    }
                    cmd.DispatchRays(shader, "RayGenAdaptiveBudget", 1, 1, 1);
                    cmd.EndSample(_adaptiveAllocationMarker);
                }

                var sampleIndexBase = state.NextPathSampleIndex;
                var dispatchBounces = Mathf.Max(surfaceBounces, Mathf.Max(reflectionBounces, transmissionBounces));

                var environmentKeyword = usePresampledEnvironment
                    ? new LocalKeyword(_resources.ShadeNee.Compute, "LUCENT_ENVIRONMENT_PRESAMPLED")
                    : default;
                for (var sample = 0; sample < samplesPerPixel; sample++)
                {
                    var currentSampleIndex = unchecked(sampleIndexBase + sample);
                    var writePrimaryGuides = sample == 0 ? 1 : 0;

                    cmd.SetGlobalInt(PathPlaneProperty, PathPlaneMain);
                    if (usePresampledEnvironment)
                        cmd.SetKeyword(_resources.ShadeNee.Compute, environmentKeyword, true);
                    cmd.SetBufferData(state.DeltaReflectionArgsBuffer, _emptyRayDispatch);
                    if (shadeActive)
                        cmd.SetComputeIntParam(_resources.ShadeAdvance.Compute, CurrentSampleIndexProperty, currentSampleIndex);
                    cmd.SetRayTracingIntParam(shader, CurrentSampleIndexProperty, currentSampleIndex);
                    cmd.SetRayTracingIntParam(shader, UseCompactPathsProperty, 0);
                    cmd.SetRayTracingIntParam(shader, WritePrimaryGuidesProperty, writePrimaryGuides);

                    cmd.BeginSample(_primarySampleMarker);
                    cmd.DispatchRays(shader, "RayGenPrimarySample", (uint)state.Width, (uint)state.Height, 1);
                    cmd.EndSample(_primarySampleMarker);

                    DispatchPathPlane(
                        cmd,
                        state,
                        shader,
                        currentSampleIndex,
                        1,
                        dispatchBounces,
                        shadeActive,
                        compactActive,
                        groupsX,
                        groupsY,
                        shadeGroupsX,
                        shadeGroupsY,
                        pathReuseActive);

                    if (usePresampledEnvironment)
                        cmd.SetKeyword(_resources.ShadeNee.Compute, environmentKeyword, false);
                    cmd.SetGlobalInt(PathPlaneProperty, PathPlaneDeltaReflection);
                    cmd.SetRayTracingIntParam(shader, UseCompactPathsProperty, 0);

                    cmd.BeginSample(_deltaReflectionPlaneMarker);
                    cmd.DispatchRays(shader, "RayGenDeltaReflectionPlane", state.DeltaReflectionArgsBuffer, 0);
                    cmd.EndSample(_deltaReflectionPlaneMarker);

                    DispatchPathPlane(
                        cmd,
                        state,
                        shader,
                        currentSampleIndex,
                        2,
                        dispatchBounces,
                        shadeActive,
                        compactActive,
                        groupsX,
                        groupsY,
                        shadeGroupsX,
                        shadeGroupsY);

                    cmd.SetGlobalInt(PathPlaneProperty, PathPlaneSecondDeltaReflection);
                    cmd.SetRayTracingIntParam(shader, UseCompactPathsProperty, 0);

                    cmd.BeginSample(_deltaReflectionPlaneMarker);
                    cmd.DispatchRays(shader, "RayGenSecondDeltaReflectionPlane", state.DeltaReflectionArgsBuffer, 0);
                    cmd.EndSample(_deltaReflectionPlaneMarker);

                    DispatchPathPlane(
                        cmd,
                        state,
                        shader,
                        currentSampleIndex,
                        2,
                        dispatchBounces,
                        shadeActive,
                        compactActive,
                        groupsX,
                        groupsY,
                        shadeGroupsX,
                        shadeGroupsY);
                }

                cmd.SetGlobalInt(PathPlaneProperty, PathPlaneUnsplit);

                cmd.BeginSample(_resolveSecondaryGuidesMarker);

                DXRKernelLibrary.DispatchCompute(
                    cmd,
                    _resources.ResolveSecondaryGuides,
                    Mathf.CeilToInt(state.Width / 8f),
                    Mathf.CeilToInt(state.Height / 4f));

                cmd.EndSample(_resolveSecondaryGuidesMarker);

                if (adaptive || (useCheckerboard && !fullRate))
                    _kernels.DispatchCheckerboardResolve(cmd, state, groupsX, groupsY);
            }

            cmd.EndSample(_marker);
        }

        public void DispatchAccumulation(CommandBuffer cmd, CameraState state, int groupsX, int groupsY, bool resetHistory)
        {
            if (resetHistory)
            {
                var compute = _resources.AccumulateFrame.Compute;
                cmd.SetComputeIntParam(compute, HasValidHistoryProperty, 0);
                cmd.SetComputeIntParam(compute, AccumulationSampleCountProperty, 0);
            }

            _kernels.BindTemporalAccumulationResources(cmd, state);
            cmd.BeginSample(_accumulateMarker);
            _kernels.DispatchAccumulateFrame(cmd, state, groupsX, groupsY);
            cmd.EndSample(_accumulateMarker);
        }

        public void Dispose()
        { }

        private void BindPathReuse(CommandBuffer cmd, CameraState state)
        {
            var clear = _resources.ClearPathReuse;
            var begin = _resources.BeginPathReuse;
            var finish = _resources.FinishPathReuse;
            var resolve = _resources.ResolvePathReuse;
            cmd.SetComputeIntParam(begin.Compute, WidthProperty, state.Width);
            cmd.SetComputeIntParam(begin.Compute, HeightProperty, state.Height);
            cmd.SetComputeIntParam(begin.Compute, PathReusePairDistanceProperty, PathReusePairDistance);
            cmd.SetComputeIntParam(finish.Compute, WidthProperty, state.Width);
            cmd.SetComputeIntParam(finish.Compute, HeightProperty, state.Height);
            cmd.SetComputeIntParam(finish.Compute, PathReusePairDistanceProperty, PathReusePairDistance);

            if (!state.WasPathReuseActive || state.NextPathSampleIndex == 0)
            {
                cmd.SetComputeBufferParam(clear.Compute, clear.Kernel, PathReuseCellsProperty, state.PathReuseCells);
                DXRKernelLibrary.DispatchCompute(cmd, clear, PathReuseCellGroups, 1);
            }

            cmd.SetComputeBufferParam(begin.Compute, begin.Kernel, PathReuseScratchProperty, state.PathReuseScratch);
            cmd.SetComputeBufferParam(begin.Compute, begin.Kernel, PathReuseCellsProperty, state.PathReuseCells);
            cmd.SetComputeBufferParam(begin.Compute, begin.Kernel, PathFlagsProperty, state.PathFlagsBuffer);
            cmd.SetComputeBufferParam(begin.Compute, begin.Kernel, HitGBufferProperty, state.HitGBuffer);
            cmd.SetComputeTextureParam(begin.Compute, begin.Kernel, PathReuseSurfaceSumProperty, state.FrameSurfaceSignalSum.nameID);
            cmd.SetComputeBufferParam(begin.Compute, begin.Kernel, ActivePathIndicesProperty, state.ActivePathIndicesBuffer);
            cmd.SetComputeBufferParam(begin.Compute, begin.Kernel, DispatchArgsProperty, state.DispatchArgsBuffer);
            cmd.SetComputeBufferParam(finish.Compute, finish.Kernel, PathReuseScratchProperty, state.PathReuseScratch);
            cmd.SetComputeBufferParam(finish.Compute, finish.Kernel, PathReuseCellsProperty, state.PathReuseCells);
            cmd.SetComputeBufferParam(finish.Compute, finish.Kernel, PathFlagsProperty, state.PathFlagsBuffer);
            cmd.SetComputeTextureParam(finish.Compute, finish.Kernel, PathReuseSurfaceSumProperty, state.FrameSurfaceSignalSum.nameID);
            cmd.SetComputeBufferParam(resolve.Compute, resolve.Kernel, PathReuseScratchProperty, state.PathReuseScratch);
            cmd.SetComputeBufferParam(resolve.Compute, resolve.Kernel, PathReuseCellsProperty, state.PathReuseCells);
        }

        private void DispatchPathPlane(
            CommandBuffer cmd,
            CameraState state,
            RayTracingShader shader,
            int currentSampleIndex,
            int firstBounce,
            int dispatchBounces,
            bool shadeActive,
            bool compactActive,
            int groupsX,
            int groupsY,
            int shadeGroupsX,
            int shadeGroupsY,
            bool pathReuseActive = false)
        {
            if (compactActive)
                cmd.SetRayTracingIntParam(shader, UseCompactPathsProperty, 1);

            if (shadeActive)
            {
                cmd.BeginSample(_primaryShadeMarker);

                if (compactActive)
                {
                    DispatchPathCompaction(cmd, groupsX, groupsY);
                }

                DispatchShadeBuckets(cmd, state, compactActive, shadeGroupsX, shadeGroupsY);
                cmd.EndSample(_primaryShadeMarker);
            }

            int reuseGroupsX = 0;
            int reuseGroupsY = 0;
            if (pathReuseActive)
            {
                bool vertical = (currentSampleIndex & 2) != 0;
                int axis = vertical ? state.Height : state.Width;
                const int span = PathReusePairDistance * 2;
                int pairThreads = axis / span * PathReusePairDistance + Mathf.Min(axis % span, PathReusePairDistance);
                reuseGroupsX = vertical ? groupsX : Mathf.CeilToInt(pairThreads / (float)DefaultThreadGroupSize);
                reuseGroupsY = vertical ? Mathf.CeilToInt(pairThreads / (float)DefaultThreadGroupSize) : groupsY;
                cmd.BeginSample(_pathReuseMarker);
                DXRKernelLibrary.DispatchCompute(cmd, _resources.ClearPathArgs, 1, 1);
                cmd.SetComputeIntParam(_resources.BeginPathReuse.Compute, CurrentSampleIndexProperty, currentSampleIndex);
                DXRKernelLibrary.DispatchCompute(cmd, _resources.BeginPathReuse, reuseGroupsX, reuseGroupsY);
                cmd.EndSample(_pathReuseMarker);
            }

            var rouletteStart = Mathf.Max(1, _resources.Asset.PathTracingSettings.RussianRouletteStart);
            for (var bounce = firstBounce; bounce <= dispatchBounces; bounce++)
            {
                cmd.BeginSample(_intersectMarker);

                if (compactActive)
                {
                    if (bounce - 1 == rouletteStart && _resources.CompactSurvivingPaths.Compute != null)
                        DispatchSurvivingPaths(cmd, state, shader, shadeGroupsX, shadeGroupsY);
                    else
                        cmd.DispatchRays(shader, "RayGenMain", state.DispatchArgsBuffer, 0);
                }
                else
                {
                    cmd.DispatchRays(shader, "RayGenMain", (uint)state.Width, (uint)state.Height, 1);
                }

                cmd.EndSample(_intersectMarker);

                if (shadeActive == false || bounce == dispatchBounces)
                {
                    continue;
                }

                cmd.BeginSample(_bounceShadeMarker);

                if (compactActive)
                {
                    // Classify the hit produced by this intersection.
                    DispatchPathCompaction(cmd, groupsX, groupsY);
                }

                DispatchShadeBuckets(cmd, state, compactActive, shadeGroupsX, shadeGroupsY);
                cmd.EndSample(_bounceShadeMarker);
            }

            if (reuseGroupsX > 0)
            {
                cmd.BeginSample(_pathReuseMarker);
                cmd.SetComputeIntParam(_resources.FinishPathReuse.Compute, CurrentSampleIndexProperty, currentSampleIndex);
                DXRKernelLibrary.DispatchCompute(cmd, _resources.FinishPathReuse, reuseGroupsX, reuseGroupsY);
                DXRKernelLibrary.DispatchCompute(cmd, _resources.ResolvePathReuse, PathReuseCellGroups, 1);
                cmd.EndSample(_pathReuseMarker);
            }
        }

        private void DispatchSurvivingPaths(
            CommandBuffer cmd, CameraState state, RayTracingShader shader, int groupsX, int groupsY)
        {
            var survivors = _resources.CompactSurvivingPaths;
            cmd.SetComputeIntParam(survivors.Compute, ShadeDispatchStrideProperty, groupsX * 64);
            cmd.SetComputeBufferParam(survivors.Compute, survivors.Kernel, PathFlagsProperty, state.PathFlagsBuffer);
            cmd.SetComputeBufferParam(survivors.Compute, survivors.Kernel, DispatchArgsProperty, state.DispatchArgsBuffer);
            cmd.SetComputeBufferParam(survivors.Compute, survivors.Kernel, ActivePathIndicesProperty, state.ActivePathIndicesBuffer);
            cmd.SetComputeBufferParam(survivors.Compute, survivors.Kernel, SimplePathIndicesProperty, state.SimplePathIndicesBuffer);
            DXRKernelLibrary.DispatchCompute(cmd, survivors, groupsX, groupsY);

            cmd.SetRayTracingBufferParam(shader, ActivePathIndicesProperty, state.SimplePathIndicesBuffer);
            cmd.DispatchRays(shader, "RayGenMain", state.DispatchArgsBuffer, SurvivingPathArgsOffset);
            cmd.SetRayTracingBufferParam(shader, ActivePathIndicesProperty, state.ActivePathIndicesBuffer);
        }

        private void DispatchPathCompaction(CommandBuffer cmd, int groupsX, int groupsY)
        {
            DXRKernelLibrary.DispatchCompute(cmd, _resources.ClearPathArgs, 1, 1);
            DXRKernelLibrary.DispatchCompute(cmd, _resources.CompactPaths, groupsX, groupsY);
            DXRKernelLibrary.DispatchCompute(cmd, _resources.BuildShadeArgs, 1, 1);
        }

        private void DispatchShadeBuckets(CommandBuffer cmd, CameraState state, bool compactActive, int shadeGroupsX, int shadeGroupsY)
        {
            bool coverage = _resources.Asset.PathTracingSettings.IsAlphaTestedShadowTracing;
            var nee = _resources.ShadeNee;
            var advance = _resources.ShadeAdvance;
            cmd.SetComputeIntParam(nee.Compute, UseCompactPathsProperty, compactActive ? 1 : 0);
            if (!compactActive)
            {
                cmd.DisableShaderKeyword("LUCENT_SHADE_SIMPLE");
                if (coverage)
                    cmd.DispatchRays(_resources.PathTracingRayGenShader, "RayGenCoverageLighting", (uint)state.Width, (uint)state.Height, 1);
                else
                    DXRKernelLibrary.DispatchCompute(cmd, nee, shadeGroupsX, shadeGroupsY);
                DXRKernelLibrary.DispatchCompute(cmd, advance, shadeGroupsX, shadeGroupsY);
                return;
            }

            if (coverage)
            {
                cmd.SetBufferData(state.ShadowReplayArgsBuffer, _emptyRayDispatch);
                cmd.EnableShaderKeyword("LUCENT_SHADE_SIMPLE");
                DispatchShadeBucket(cmd, state, nee, state.SimplePathIndicesBuffer, 3, 11, 32);
                cmd.DisableShaderKeyword("LUCENT_SHADE_SIMPLE");
                DispatchShadeBucket(cmd, state, nee, state.ComplexPathIndicesBuffer, 4, 15, 48);

                var shader = _resources.PathTracingRayGenShader;
                cmd.BeginSample(_coverageMarker);
                cmd.SetRayTracingBufferParam(shader, ActivePathIndicesProperty, state.BootstrapActiveIndicesBuffer);
                cmd.DispatchRays(shader, "RayGenCoverageLighting", state.ShadowReplayArgsBuffer, 0);
                cmd.SetRayTracingBufferParam(shader, ActivePathIndicesProperty, state.ActivePathIndicesBuffer);
                cmd.EndSample(_coverageMarker);
            }

            cmd.EnableShaderKeyword("LUCENT_SHADE_SIMPLE");
            if (!coverage)
                DispatchShadeBucket(cmd, state, nee, state.SimplePathIndicesBuffer, 3, 11, 32);
            DispatchShadeBucket(cmd, state, advance, state.SimplePathIndicesBuffer, 3, 11, 32);
            cmd.DisableShaderKeyword("LUCENT_SHADE_SIMPLE");
            if (!coverage)
                DispatchShadeBucket(cmd, state, nee, state.ComplexPathIndicesBuffer, 4, 15, 48);
            DispatchShadeBucket(cmd, state, advance, state.ComplexPathIndicesBuffer, 4, 15, 48);
        }

        private static void DispatchShadeBucket(CommandBuffer cmd, CameraState state, ComputeKernel kernel, ComputeBuffer pathIndices, int countIndex, int strideIndex, uint argsOffset)
        {
            cmd.SetComputeIntParam(kernel.Compute, ShadeCountIndexProperty, countIndex);
            cmd.SetComputeIntParam(kernel.Compute, ShadeStrideIndexProperty, strideIndex);
            cmd.SetComputeBufferParam(kernel.Compute, kernel.Kernel, ActivePathIndicesProperty, pathIndices);
            cmd.DispatchCompute(kernel.Compute, kernel.Kernel, state.DispatchArgsBuffer, argsOffset);
        }
    }
}
