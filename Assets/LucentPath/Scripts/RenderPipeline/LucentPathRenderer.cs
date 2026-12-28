using LucentPath.Rendering.Settings;
using LucentPath.Streamline;
using LucentPath.Tools;
using LucentPath.Upscale.DLSS;
using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    public class LucentPathRenderer : IDisposable
    {
        private static readonly CustomSampler _blitMarker = CustomSampler.Create("LucentPath.DXR.Blit", true);
        private static readonly CustomSampler _rayReconstructionMarker = CustomSampler.Create("LucentPath.DXR.DLSS.RayReconstruction", true);
        private static readonly CustomSampler _dlssSuperResolutionMarker = CustomSampler.Create("LucentPath.DXR.DLSS.SuperResolution", true);
        private static readonly int _splitGeometryMask = Shader.PropertyToID("_LucentSplitGeometryMask");
        private static readonly ProfilerMarker _rtasUpdate = new("LucentPath.RTAS.Update");
        private static readonly ProfilerMarker _rtasCull = new("LucentPath.RTAS.CullInstances");
        private static readonly CustomSampler _rtasBuild = CustomSampler.Create("LucentPath.RTAS.Build", true);
        private const int SobolDimensionCount = 256;
        private const int SobolMatrixSize = 52;
        private const int TaaReferenceInterval = 8;
        private static uint[] _sobolMatrices;

        private readonly DXRPipelineResources _resources;
        private readonly DXRKernelLibrary _kernels;
        private readonly DXRCameraResourceCache _cameraResources;
        private readonly DXRDlssPass _dlss;
        private readonly DXRStreamlineDlssRayReconstructionPass _streamlineDlssRR;
        private readonly DXRPrepareBuffersPass _prepareBuffers;
        private readonly DXRPathTracingRayGenPass _pathTracingRayGen;
        private readonly DXRDenoisePass _denoise;
        private readonly DXRSceneGpuUploader _sceneUploader;
        private readonly DXRBloomPass _bloom;
        private readonly SkyboxCubemapBaker _skyboxBaker = new();
        private readonly EnvironmentImportanceSampler _envImportance = new();
        private readonly MultiScatterLut _msLut = new();
        private readonly DXRMaterialTable _materialTable = new();
        private readonly LucentPathInstanceBatches _batches = new();
        private RayTracingAccelerationStructure _rtas;

        private RayTracingInstanceCullingConfig _rtasCullingConfig;
#if UNITY_EDITOR
        private bool _isEditorWarmupRequested;

#endif

        public LucentPathRenderer(LucentPathRendererSettings asset)
        {
            _resources = new DXRPipelineResources(asset);

            _kernels = new DXRKernelLibrary(_resources);
            _cameraResources = new DXRCameraResourceCache(_resources);
            _dlss = new DXRDlssPass(_resources);
            _streamlineDlssRR = new DXRStreamlineDlssRayReconstructionPass(_resources);
            _prepareBuffers = new DXRPrepareBuffersPass(_resources);
            _pathTracingRayGen = new DXRPathTracingRayGenPass(_resources, _kernels);
            _denoise = new DXRDenoisePass(_resources, _kernels);
            _sceneUploader = new DXRSceneGpuUploader(_resources);
            _bloom = new DXRBloomPass(_resources);

            CreateMaterials(asset);

            var rtasSettings = new RayTracingAccelerationStructure.Settings
            {
                rayTracingModeMask = RayTracingAccelerationStructure.RayTracingModeMask.Everything,
                managementMode = RayTracingAccelerationStructure.ManagementMode.Manual,
                layerMask = ~0
            };

            _rtas = new RayTracingAccelerationStructure(rtasSettings);
            _resources.RTAS = _rtas;
            _rtasCullingConfig = CreateRtasCullingConfig();

            _kernels.Refresh();
            EnsureSobolMatricesBuffer();

            _envImportance.SetBuildShader(_resources.Asset.EnvBuildCdfCompute);
            _kernels.SetEnvironmentImportanceSampler(_envImportance);
            _msLut.SetBakerShader(_resources.Asset.BsdfMultiScatterBakeCompute);
            _kernels.SetMultiScatterLut(_msLut);
            LucentPathRenderingDebugger.Register();
        }

        public static bool IsSupported => SystemInfo.supportsComputeShaders && SystemInfo.supportsRayTracing && SystemInfo.supportsInlineRayTracing;

        public void BeginFrame()
        {
            _cameraResources.ReleaseDestroyedCameras();
            _kernels.Refresh();
            EnsureSobolMatricesBuffer();
        }

        public void EndFrame()
        {
            _resources.FrameIndex++;

#if UNITY_EDITOR
            if (_isEditorWarmupRequested)
            {
                _isEditorWarmupRequested = false;

                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            }
#endif
        }

        internal LucentCameraRenderSettings ResolveCameraSettings(Camera camera, VolumeStack stack) =>
            new(_resources.Asset, stack, LucentPathRenderingDebugger.ResolveDebugView(camera, _resources.Asset.PathTracingSettings.DebugVisualizationMode));

        public void RenderCamera(
            CommandBuffer cmd,
            Camera camera,
            CullingResults cullingResults,
            RTHandle target,
            bool isTargetYFlipped,
            int outputWidth,
            int outputHeight)
        {
            var settings = ResolveCameraSettings(camera, VolumeManager.instance.stack);
            var plan = Plan(camera, outputWidth, outputHeight, settings, out bool rr);
            int pixels = checked(plan.InputWidth * plan.InputHeight);
            if (_standalone.SimplePathIndicesBuffer == null || _standalone.SimplePathIndicesBuffer.count != pixels ||
                _standalone.MaterialCache.count != CacheCapacity)
            {
                _standalone.Release();
                _standalone.SimplePathIndicesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pixels, 4);
                _standalone.ComplexPathIndicesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pixels, 4);
                _standalone.DeltaReflectionPrimaryHitsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Raw,
                    checked(pixels * DXRCameraResourceCache.DeltaReflectionRecordWordCount), 4);
                _standalone.MaterialCache = new GraphicsBuffer(GraphicsBuffer.Target.Structured, CacheCapacity, 4);
            }
            RenderCamera(cmd, camera, cullingResults, target, isTargetYFlipped, settings, false, plan, rr, _standalone, null);
        }

        private DXRPipelineResources.WavefrontScratch _standalone;
        internal int CacheCapacity => Mathf.Max(1, _resources.Asset.PathTracingSettings.MaxInstanceCount);
        internal ComputeKernel ShadowClear => _resources.ClearShadowKeys;

        internal DlssRenderPlan Plan(Camera camera, int width, int height, LucentCameraRenderSettings settings, out bool rr)
        {
            bool debug = settings.DebugVisualization != LucentPathDebugVisualizationMode.None;
            rr = _streamlineDlssRR.TryResolveRenderPlan(camera, width, height, debug, out var plan);
            if (rr) return plan;
            var streamline = _resources.Asset.StreamlineSettings;
            return streamline?.IsRuntimeActive == true && !streamline.IsFallbackToUnityDlssOrNative
                ? DlssRenderPlan.Native(width, height)
                : _dlss.ResolveRenderPlan(camera, width, height, debug);
        }

        internal void RenderCamera(CommandBuffer cmd, Camera camera, CullingResults cullingResults, RTHandle target,
            bool isTargetYFlipped, LucentCameraRenderSettings settings, bool presentation, DlssRenderPlan plan,
            bool rr, DXRPipelineResources.WavefrontScratch scratch, bool? preparedMotion)
        {
            if (_resources.SobolMatricesBuffer == null) return;
            _resources.Scratch = scratch;
            try
            {
#if UNITY_EDITOR
                presentation = false;
#endif
                bool warmup = TryRenderCamera(cmd, camera, cullingResults, target, isTargetYFlipped,
                    settings, presentation, plan, rr, preparedMotion);
#if UNITY_EDITOR
                _isEditorWarmupRequested |= warmup;
#endif
            }
            finally
            {
                _resources.Scratch = default;
            }
        }

        private bool TryRenderCamera(CommandBuffer cmd, Camera camera, CullingResults cullingResults, RTHandle target,
            bool isTargetYFlipped, LucentCameraRenderSettings settings, bool isFrameGenerationCamera,
            DlssRenderPlan dlssPlan, bool useRayReconstruction, bool? preparedMotion)
        {
            bool debugView = settings.DebugVisualization != LucentPathDebugVisualizationMode.None;
            var denoiserMode = useRayReconstruction ? NativeDenoiserMode.Native : _resources.Asset.ATrousSettings.Mode;
            bool nativeFullRate = denoiserMode != NativeDenoiserMode.Native;
            bool allowSparseShading = !nativeFullRate && !useRayReconstruction &&
                _resources.CheckerboardResolve.Compute != null;
            bool useCheckerboard = allowSparseShading && _resources.Asset.CheckerboardSettings.IsEnabled;

            var state = _cameraResources.GetCameraState(camera);
            bool useFrameGeneration = isFrameGenerationCamera && !debugView &&
                LucentPathFrameGeneration.IsActive(_resources.Asset.StreamlineSettings);
            var previousSettings = state.FrameSettings;
            state.FrameSettings = settings;
            state.IndirectClampHistoryScale = denoiserMode == NativeDenoiserMode.Native
                ? 0f
                : 1f / Mathf.Max(1, _resources.Asset.TemporalHistorySettings.MaxHistoryLength);

            _cameraResources.EnsureTextures(
                state,
                dlssPlan.InputWidth,
                dlssPlan.InputHeight,
                dlssPlan.OutputWidth,
                dlssPlan.OutputHeight,
                dlssPlan.IsIntegration,
                useFrameGeneration);

            state.ReblurFirstHitDistance ??= ReblurFrameResources.Allocate(1, 1,
                UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16_SFloat, "REBLUR Inactive Hit Distance");
            bool useReblur = denoiserMode == NativeDenoiserMode.Reblur && !debugView && settings.SamplesPerPixel == 1 &&
                _resources.AccumulateTransmission.Compute != null && _resources.PrepareReblur.Compute != null && _resources.ResolveReblur.Compute != null && ReblurFrameResources.IsAvailable();
            if (useReblur)
            {
                state.Reblur ??= new ReblurFrameResources(state.Width, state.Height);
                useReblur = state.Reblur.CanDispatch();
                if (useReblur)
                    state.IndirectClampHistoryScale = 0f;
            }
            else if (state.Reblur != null)
            {
                state.Reblur.Dispose();
                state.Reblur = null;
            }

            if (!dlssPlan.IsIntegration || useRayReconstruction)
                state.DlssUpscaler.ReleaseResources(cmd);

            var dlssSettings = _resources.Asset.DlssSettings;
            var taaSettings = _resources.Asset.TaaSettings;
            bool canRunTaa = taaSettings?.IsEnabled == true && _resources.TaaResolve.Compute != null &&
                state.FilterPing != null && state.FilterPong != null;
            var view = camera.worldToCameraMatrix;
            var nonJitteredProj = camera.nonJitteredProjectionMatrix;
            var nonJitteredGpuProj = GL.GetGPUProjectionMatrix(nonJitteredProj, false);
            var nonJitteredViewProj = nonJitteredGpuProj * view;
            bool useDlssJitter = dlssPlan.IsIntegration && dlssSettings.IsDlssJitterEnabled;
            bool useNativeTaaJitter = !dlssPlan.IsIntegration && !debugView &&
                settings.SamplesPerPixel == 1 &&
                canRunTaa && taaSettings.IsProjectionJitterEnabled;
            var lensState = CameraLensState.Resolve(camera);
            _cameraResources.EnsureStableTaaGuides(state, useNativeTaaJitter, useNativeTaaJitter && lensState.ApertureRadius == 0f);
            var sampling = settings.Adaptive;
            bool adaptive = sampling.IsEnabled && allowSparseShading;
            int percent = adaptive ? Mathf.Clamp(sampling.ShadedPixels, 25, 100) : 0;
            int pixels = state.Width * state.Height;
            int budget = adaptive ? Mathf.Max(1, (int)(((long)pixels * percent + 50) / 100)) : 0;
            state.AdaptiveBaseBudget = adaptive ? (int)(((long)pixels * sampling.BasePercent + 50) / 100) : 0;
            bool plainCheckerboard = adaptive && useCheckerboard && budget == pixels;
            _cameraResources.EnsureAdaptiveSamples(state, plainCheckerboard ? 0 : budget);
            int jitterPhaseCount = useDlssJitter || useNativeTaaJitter
                ? DlssJitter.GetPhaseCount(state.Width, state.Height, dlssPlan.OutputWidth, dlssPlan.OutputHeight)
                : 0;
            var invNonJitteredViewProj = nonJitteredViewProj.inverse;
            int prepareBuffersMotionVectorSpace = _prepareBuffers.ResolveMotionVectorSpace(dlssPlan.IsIntegration);

            DXRPresentationPass.GetClipSpaceZRange(out float nearClipNdc, out float farClipNdc);

            var renderSettingsHash = lensState.AppendHash(GetRenderSettingsHash(_resources.Asset, settings, useRayReconstruction));
            renderSettingsHash = HashHelper.AppendHash(renderSettingsHash, useReblur ? 2 : (nativeFullRate ? 1 : 0));
            renderSettingsHash = HashHelper.AppendHash(renderSettingsHash, useNativeTaaJitter ? 1 : 0);
            renderSettingsHash = HashHelper.AppendHash(renderSettingsHash, useCheckerboard ? 1 : 0);
            if (allowSparseShading)
            {
                var reconstruction = _resources.Asset.CheckerboardSettings;
                renderSettingsHash = HashHelper.AppendHash(renderSettingsHash, reconstruction.FullRateHistoryFrames);
                renderSettingsHash = HashHelper.AppendHash(renderSettingsHash, reconstruction.ReconstructionRadius);
                renderSettingsHash = HashHelper.AppendHash(renderSettingsHash, reconstruction.NeighborNormalThreshold.GetHashCode());
                renderSettingsHash = HashHelper.AppendHash(renderSettingsHash, reconstruction.NeighborDepthThreshold.GetHashCode());
            }
#if UNITY_EDITOR
            int editorCameraHash = GetEditorCameraHash(camera, dlssPlan, lensState);
            int editorInvalidationVersion = EditorRenderInvalidation.Version;
            bool editModeGameCamera = IsEditModeGameCamera(camera);
            int editorWarmupFrameCount = Mathf.Max(GetEditorWarmupFrameCount(_resources.Asset),
                useCheckerboard ? 2 * jitterPhaseCount : jitterPhaseCount);

#endif

            bool reconstructionChanged = state.IsLastPresentationUsedDlss != dlssPlan.IsIntegration ||
                state.IsLastRayReconstructionActive != useRayReconstruction ||
                state.LastDlssQuality != (int)dlssPlan.Quality ||
                state.LastDlssSettingsHash != dlssPlan.SettingsHash;
            string resetReason = null;
            if (!state.IsValid)
                resetReason = "Camera or render targets initialized";
            else if (state.LastOrthographic != (camera.orthographic ? 1 : 0))
                resetReason = "Camera projection type changed";
            else if (reconstructionChanged)
                resetReason = "Reconstruction changed";
            else if (previousSettings.SurfaceBounces != settings.SurfaceBounces ||
                previousSettings.ReflectionBounces != settings.ReflectionBounces ||
                previousSettings.TransmissionBounces != settings.TransmissionBounces)
                resetReason = "Light path depth changed";
            else if (state.LastRenderSettingsHash != renderSettingsHash)
                resetReason = "Integrator, history settings or camera lens changed";

#if UNITY_EDITOR
            if (editModeGameCamera)
            {
                if (state.LastEditorCameraHash != editorCameraHash ||
                    state.LastEditorInvalidationVersion != editorInvalidationVersion)
                    resetReason ??= "Editor camera or scene changed";

                bool workBudgetChanged = previousSettings.SamplesPerPixel != settings.SamplesPerPixel ||
                    (allowSparseShading && !previousSettings.Adaptive.Equals(settings.Adaptive)) ||
                    (!useRayReconstruction &&
                        (previousSettings.SurfaceAtrousIterations != settings.SurfaceAtrousIterations ||
                         previousSettings.ReflectionAtrousIterations != settings.ReflectionAtrousIterations ||
                         previousSettings.TransmissionAtrousIterations != settings.TransmissionAtrousIterations));

                if (resetReason == null && !workBudgetChanged && state.LastEditorPresentationSource != null &&
                    state.SampleCount >= editorWarmupFrameCount)
                {
                    PresentCameraSource(
                        cmd,
                        camera,
                        state.LastEditorPresentationSource,
                        target,
                        isTargetYFlipped,
                        dlssPlan,
                        state.IsLastPresentationUsedDlss || state.IsLastPresentationUsedTaa,
                        settings,
                        state.IsLastPresentationUsedTaa ? state : null);

                    RecordCameraDiagnostics(camera, settings, dlssPlan, useCheckerboard, adaptive, state.IsLastRayReconstructionActive, state.IsLastPresentationUsedDlss, useReblur, null);
                    return false;
                }
            }

#endif
            bool resetHistory = resetReason != null;
            if (resetHistory)
            {
                state.SampleCount = 0;
                state.NextPathSampleIndex = 0;
                state.IsValid = false;
            }

            Vector2 jitterPixels = Vector2.zero;
            if (jitterPhaseCount > 0)
            {
                int jitterFrame = useCheckerboard
                    ? (state.SampleCount >> 1) + (state.SampleCount & 1) * (jitterPhaseCount / 2)
                    : state.SampleCount;
                jitterPixels = DlssJitter.GetHaltonJitterPixels(jitterFrame, jitterPhaseCount);
            }

            Matrix4x4 gpuProj = jitterPhaseCount > 0
                ? DlssJitter.ApplyJitterToProjection(nonJitteredGpuProj, jitterPixels, state.Width, state.Height)
                : nonJitteredGpuProj;

            var viewProj = gpuProj * view;
            var invViewProj = viewProj.inverse;
            var cameraJitterUv = new Vector2(-jitterPixels.x / state.Width, -jitterPixels.y / state.Height);
            var prevCameraJitterUv = state.IsValid ? state.LastCameraJitterUv : cameraJitterUv;

            float pixelWidth = 2f / (Mathf.Max(1, dlssPlan.InputHeight) * Mathf.Max(Mathf.Abs(camera.projectionMatrix.m11), 1e-6f));
            cmd.SetGlobalFloat(PipelineShaderProperties.MotionTimeProperty, Application.isPlaying ? Time.time : 0f);
            if (dlssPlan.IsIntegration && dlssPlan.InputWidth < dlssPlan.OutputWidth)
                pixelWidth *= 0.5f * dlssPlan.InputWidth / dlssPlan.OutputWidth;
            cmd.SetGlobalVector("_LucentPixelSpread", new Vector4(camera.orthographic ? 0f : pixelWidth,
                camera.orthographic ? pixelWidth : 0f, _resources.FrameIndex & 65535, 0f));
            cmd.SetGlobalVector(PipelineShaderProperties.CameraJitterUvProperty, cameraJitterUv);
            cmd.SetGlobalVector(PipelineShaderProperties.PrevCameraJitterUvProperty, prevCameraJitterUv);
            cmd.SetGlobalTexture(PipelineShaderProperties.CheckerboardHistoryMomentsProperty, state.PrevMoments.nameID);

            cmd.SetGlobalInt(
                PipelineShaderProperties.CheckerboardFullRateHistoryFramesProperty,
                state.IsValid && !plainCheckerboard ? Mathf.Clamp(adaptive ? sampling.HistoryFrames : _resources.Asset.CheckerboardSettings.FullRateHistoryFrames, 0, 64) : 0);

            Vector3 cameraDisplacement = camera.transform.position - state.LastCameraWorldPos;
            float depthDisplacement = Vector3.Dot(cameraDisplacement, camera.transform.forward);
            bool hasDominantAxialMotion = depthDisplacement * depthDisplacement > 0.5f * cameraDisplacement.sqrMagnitude;
            bool limitCheckerboardPromotion = useCheckerboard && state.IsValid &&
                !hasDominantAxialMotion && !state.LastViewProj.Equals(nonJitteredViewProj);
            int promotionPhase = limitCheckerboardPromotion ? 1 + ((state.SampleCount >> 1) & 3) : 0;
            cmd.SetGlobalInt(PipelineShaderProperties.SeparateDistantLightingProperty,
                !useRayReconstruction && !useReblur && !debugView ? 1 : 0);
            cmd.SetGlobalInt(PipelineShaderProperties.CheckerboardPromotionPhaseProperty, promotionPhase);

            EnsureEmissiveSurfels();
            BindBlueNoiseGlobals(cmd);
            bool usePresampledEnvironment = BindEnvironmentGlobals(cmd, camera, state.FrameSettings.SamplesPerPixel == 1);
            _msLut.BakeIfNeeded(cmd);
            _msLut.BindGlobals(cmd);

            bool geometryMotion = preparedMotion ?? PrepareRtas(cmd, camera);
            cmd.SetRayTracingIntParam(_resources.PathTracingRayGenShader,
                PipelineShaderProperties.CameraMotionOnlyProperty, Application.isPlaying ? 0 : 1);
            cmd.SetGlobalInteger(_splitGeometryMask, _batches.SplitGeometryMask);

            if (_resources.Asset.PathTracingSettings.IsEmissiveSurfelNee && state.IsValid == false)
            {
                ResetEmissiveSurfels(cmd);
            }

            var lights = _sceneUploader.PrepareLights(cmd, cullingResults, out int analyticAreaLightCount);
            var pointLightConfiguration = 0;
            bool accumulateDlss = useDlssJitter && !dlssSettings.IsDlaaMode && !useRayReconstruction && !debugView &&
                _resources.DlssStationaryResolve.Compute != null && _resources.DlssMotionResolve.Compute != null;
            var taaLightConfiguration = 0;
            foreach (GpuLight light in lights)
            {
                if (useNativeTaaJitter || accumulateDlss)
                    taaLightConfiguration = unchecked(taaLightConfiguration + HashCode.Combine(light.PositionRange,
                        light.DirectionType, light.ColorIntensity, light.SpotAngles, light.AreaData, light.Right, light.Up));

                if (light.DirectionType.w == PipelineShaderProperties.LightTypePoint)
                {
                    var hash = HashHelper.AppendHash(HashHelper.CreateHash(), light.PositionRange.GetHashCode());
                    hash = HashHelper.AppendHash(hash, light.ColorIntensity.GetHashCode());
                    hash = HashHelper.AppendHash(hash, light.AreaData.x);
                    pointLightConfiguration = unchecked(pointLightConfiguration + hash);
                }
            }
            state.PointLightConfigurationChanged = state.PointLightConfiguration != pointLightConfiguration;
            state.PointLightConfiguration = pointLightConfiguration;

            SubsurfaceGlobals.PushGlobals(cmd, _resources.Asset.SubsurfaceSettings);

            _kernels.DispatchGuidingFieldDecay(cmd, state);

            _pathTracingRayGen.Dispatch(
                cmd,
                camera,
                state,
                lights.Length,
                analyticAreaLightCount,
                view,
                viewProj,
                nonJitteredViewProj,
                invViewProj,
                state.LastViewMatrix,
                state.LastViewProj,
                state.LastCameraWorldPos,
                nearClipNdc,
                farClipNdc,
                camera.orthographic,
                lensState,
                camera.transform.position,
                _resources.FrameIndex,
                state.IsValid,
                dlssPlan.IsIntegration || useNativeTaaJitter || useReblur,
                invNonJitteredViewProj,
                !useRayReconstruction,
                usePresampledEnvironment,
                useCheckerboard,
                useReblur);

            var groupsX = Mathf.CeilToInt(state.Width / 8f);
            var groupsY = Mathf.CeilToInt(state.Height / 8f);
            RTHandle presentationSource = state.Result;
            bool dlssSucceeded = false;
            bool streamlineRrSucceeded = false;

            if (useRayReconstruction)
            {
                cmd.BeginSample(_rayReconstructionMarker);
                _prepareBuffers.DispatchRayReconstruction(cmd, state, gpuProj, prepareBuffersMotionVectorSpace, groupsX, groupsY);
                cmd.Blit(state.Result.nameID, state.DlssOutput.nameID);

                streamlineRrSucceeded = _streamlineDlssRR.Dispatch(
                    cmd,
                    camera,
                    state,
                    dlssPlan,
                    nonJitteredGpuProj,
                    invNonJitteredViewProj,
                    jitterPixels,
                    resetHistory);

                cmd.EndSample(_rayReconstructionMarker);

                if (streamlineRrSucceeded)
                {
                    dlssSucceeded = true;
                    presentationSource = state.DlssOutput;
                }
            }

            if (!streamlineRrSucceeded)
            {
                if (useRayReconstruction)
                    _pathTracingRayGen.DispatchSecondaryGuides(cmd, state);
                if (useReblur)
                {
                    state.Reblur.Prepare(cmd, state, _resources.PrepareReblur, nonJitteredGpuProj, view,
                        -jitterPixels, resetHistory, groupsX, groupsY);
                    _kernels.DispatchTransmission(cmd, state, groupsX, groupsY);
                }
                else
                    _pathTracingRayGen.DispatchAccumulation(cmd, state, groupsX, groupsY, useRayReconstruction);
                _denoise.Dispatch(cmd, state, groupsX, groupsY, useReblur ? state.Reblur : null);
            }

            bool historyEligible = useNativeTaaJitter || accumulateDlss;
#if UNITY_EDITOR
            historyEligible &= state.LastEditorInvalidationVersion == editorInvalidationVersion;
#endif
            bool animatedShading = Application.isPlaying && Time.deltaTime > 0f && _materialTable.HasAnimatedMaterials;
            bool referenceEligible = historyEligible && !geometryMotion && !animatedShading;
            int referenceSceneSignature = historyEligible
                ? HashCode.Combine(taaLightConfiguration, _materialTable.Revision, _batches.SceneRevision, _skyboxBaker.Revision,
                    RenderSettings.skybox != null, RenderSettings.ambientSkyColor, RenderSettings.ambientEquatorColor,
                    RenderSettings.ambientGroundColor)
                : 0;

            if (dlssPlan.IsIntegration && !useRayReconstruction)
            {
                _prepareBuffers.Dispatch(cmd, state, gpuProj, prepareBuffersMotionVectorSpace, groupsX, groupsY);
                cmd.BeginSample(_dlssSuperResolutionMarker);

                if (state.PreparedDepth != null && state.PreparedMotionVectors != null)
                {
                    var dlssColorInput = !useReblur && _kernels.TryDispatchAntiFirefly(
                        cmd,
                        state,
                        state.Result,
                        state.FilterPing) ? state.FilterPing : state.Result;

                    var inputs = new DlssFrameInputs(
                        dlssColorInput.rt,
                        state.DlssOutput.rt,
                        state.PreparedDepth.rt,
                        state.PreparedMotionVectors.rt,
                        dlssPlan.InputWidth,
                        dlssPlan.InputHeight,
                        dlssPlan.OutputWidth,
                        dlssPlan.OutputHeight,
                        jitterPixels,
                        biasColorMask: state.DlssBiasColorMask.rt);

                    dlssSucceeded = state.DlssUpscaler.Execute(cmd, inputs, _resources.Asset.DlssSettings, resetHistory, out string dlssError);

                    if (dlssSucceeded == false)
                    {
                        _dlss.WarnOnce($"DLSS execution failed: {dlssError}. Presenting the denoised frame without DLSS SR.");

                        _resources.IsDlssRuntimeFailed = _resources.Asset.DlssSettings == null || _resources.Asset.DlssSettings.IsFallbackToNativeWhenUnavailable;
                    }
                }
                else
                {
                    _prepareBuffers.WarnOnce("Prepared depth/motion buffers are unavailable. Presenting the denoised frame without DLSS SR.");

                    _resources.IsDlssRuntimeFailed = _resources.Asset.DlssSettings == null || _resources.Asset.DlssSettings.IsFallbackToNativeWhenUnavailable;
                }

                cmd.EndSample(_dlssSuperResolutionMarker);

                if (dlssSucceeded)
                    presentationSource = state.DlssOutput;
            }

            if (accumulateDlss && dlssSucceeded && !resetHistory && historyEligible &&
                state.IsLastPresentationUsedDlss && state.DlssSceneSignature == referenceSceneSignature)
            {
                _cameraResources.EnsureDlssHistory(state);
                if (referenceEligible && state.LastViewProj.Equals(nonJitteredViewProj))
                {
                    _kernels.DispatchDlssStationaryResolve(cmd, state);
                }
                else
                {
                    if (state.HasDlssHistory)
                        _kernels.DispatchDlssMotionResolve(cmd, state);
                    (state.DlssOutput, state.DlssHistory) = (state.DlssHistory, state.DlssOutput);
                    state.DlssStationarySamples = 0;
                }

                state.HasDlssHistory = true;
                presentationSource = state.DlssHistory;
            }
            else
            {
                state.DlssStationarySamples = 0;
                state.HasDlssHistory = false;
            }

            state.DlssSceneSignature = referenceSceneSignature;

            bool taaSucceeded = false;

            if (!dlssSucceeded && canRunTaa)
            {
                bool hasTaaHistory = state.IsValid && state.IsLastPresentationUsedTaa;
                if (!state.UsesAdaptiveCoverage && state.TaaSubpixelOwners != null)
                    _pathTracingRayGen.DispatchTaaCoverage(cmd, state);
                bool signatureMatches = hasTaaHistory && historyEligible && state.TaaReferenceSceneSignature == referenceSceneSignature;
                bool sceneHistoryMatches = signatureMatches && referenceEligible;
                if (!sceneHistoryMatches)
                    state.TaaReferenceSample = -1;
                state.TaaReferenceSceneSignature = referenceSceneSignature;
                bool stationaryTaaCamera = useNativeTaaJitter && signatureMatches &&
                    state.LastViewProj.Equals(nonJitteredViewProj) && !state.PointLightConfigurationChanged;

                taaSucceeded = _kernels.DispatchTaa(cmd, state, state.Result, state.FilterPing,
                    hasTaaHistory, stationaryTaaCamera, sceneHistoryMatches, taaSettings.Feedback, view, nonJitteredGpuProj);
                if (taaSucceeded)
                {
                    cmd.CopyTexture(state.FilterPong.nameID, state.PrevResult.nameID);
                    if (referenceEligible && (state.TaaReferenceSample < 0 || state.SampleCount - state.TaaReferenceSample >= TaaReferenceInterval))
                    {
                        cmd.CopyTexture(state.FilterPong.nameID, state.TaaReferenceColor.nameID);
                        cmd.CopyTexture(state.StableTaaGuide.nameID, state.TaaReferenceGuide.nameID);
                        state.TaaReferenceViewProjection = nonJitteredViewProj;
                        state.TaaReferenceView = view;
                        state.TaaReferenceSample = state.SampleCount;
                    }

                    presentationSource = state.FilterPing;
                }
            }

            if (useFrameGeneration && LucentPathReflex.CurrentFrameIndex > 0 &&
                _prepareBuffers.DispatchFrameGenerationGuides(cmd, state, gpuProj, groupsX, groupsY))
            {
                _streamlineDlssRR.SubmitFrameGenerationGuides(cmd, camera, state, nonJitteredGpuProj,
                    invNonJitteredViewProj, jitterPixels, resetHistory);
            }

            PresentCameraSource(cmd, camera, presentationSource, target, isTargetYFlipped, dlssPlan, dlssSucceeded || taaSucceeded,
                settings, taaSucceeded ? state : null);
            RecordCameraDiagnostics(camera, settings, dlssPlan, useCheckerboard, adaptive, streamlineRrSucceeded, dlssSucceeded, useReblur, resetReason);

            state.LastViewProj = nonJitteredViewProj;
            state.LastNonJitteredGpuProjection = nonJitteredGpuProj;
            state.LastCameraJitterUv = cameraJitterUv;
            state.LastViewMatrix = view;
            state.LastCameraWorldPos = camera.transform.position;
            state.LastOrthographic = camera.orthographic ? 1 : 0;
            state.LastRenderSettingsHash = renderSettingsHash;
            state.IsLastRayReconstructionActive = streamlineRrSucceeded;
            state.LastDlssQuality = (int)dlssPlan.Quality;
            state.LastDlssSettingsHash = dlssPlan.SettingsHash;
            state.IsLastPresentationUsedDlss = dlssSucceeded;
            state.IsLastPresentationUsedTaa = taaSucceeded;
#if UNITY_EDITOR
            state.LastEditorPresentationSource = presentationSource;
            state.LastEditorCameraHash = editorCameraHash;
            state.LastEditorInvalidationVersion = editorInvalidationVersion;
#endif
            state.IsValid = true;

            state.SampleCount++;
            state.NextPathSampleIndex = unchecked(state.NextPathSampleIndex + settings.SamplesPerPixel);
            _cameraResources.SwapHistoryBuffers(state);

#if UNITY_EDITOR
            return editModeGameCamera && state.SampleCount < editorWarmupFrameCount;
#else
            return false;
#endif
        }

        private void RecordCameraDiagnostics(Camera camera, LucentCameraRenderSettings settings, DlssRenderPlan plan,
            bool checkerboard, bool adaptive, bool rr, bool dlss, bool reblur, string resetReason)
        {
            if (!Debug.isDebugBuild)
                return;

            string srName = _resources.Asset.DlssSettings?.IsDlaaMode == true ? "DLAA" : "DLSS Super Resolution";
            var requested = _resources.Asset.StreamlineSettings?.IsRuntimeActive == true ? "DLSS Ray Reconstruction" :
                _resources.Asset.DlssSettings?.IsRuntimeActive == true ? srName : "Native";
            var active = rr ? "DLSS Ray Reconstruction" : dlss ? srName : "Native";
            var mode = _resources.Asset.ATrousSettings.Mode;
            if (!rr && mode != NativeDenoiserMode.Native)
            {
                if (_resources.Asset.StreamlineSettings?.IsRuntimeActive != true)
                {
                    requested = mode == NativeDenoiserMode.Reblur ? "REBLUR" : "Native Full Rate";
                    if (_resources.Asset.DlssSettings?.IsRuntimeActive == true)
                        requested += " + " + srName;
                }
                active = reblur ? "REBLUR" : "Native Full Rate";
                if (dlss)
                    active += " + " + srName;
            }
            LucentPathRenderingDebugger.Record(camera, settings, requested, active, resetReason, plan, checkerboard, adaptive);
        }

        private void PresentCameraSource(
            CommandBuffer blitCmd,
            Camera camera,
            RTHandle presentationSource,
            RTHandle target,
            bool isTargetYFlipped,
            DlssRenderPlan dlssPlan,
            bool temporalPresentationSucceeded,
            LucentCameraRenderSettings settings,
            CameraState taaState)
        {
            blitCmd.BeginSample(_blitMarker);

            RenderTargetIdentifier source = presentationSource.nameID;
            if (taaState != null && !dlssPlan.IsIntegration)
            {
                var view = LucentPathRenderingDebugger.ResolveTaaView(camera);
                if (view == LucentPathRenderingDebugger.TaaView.BeforeTaa)
                {
                    source = taaState.Result.nameID;
                }
                else if (view != LucentPathRenderingDebugger.TaaView.Final &&
                    DXRPresentationPass.HasPass(_resources.CompositeMaterial, PipelineShaderProperties.CompositeTaaHistoryPass))
                {
                    blitCmd.SetGlobalInt(PipelineShaderProperties.TaaShowHistoryClampProperty,
                        view == LucentPathRenderingDebugger.TaaView.HistoryClamp ? 1 : 0);
                    blitCmd.SetGlobalFloat(PipelineShaderProperties.PresentationFlipYProperty, isTargetYFlipped ? 1f : 0f);
                    Blitter.BlitTexture(blitCmd, taaState.TaaDiagnostics.nameID, target, _resources.CompositeMaterial,
                        PipelineShaderProperties.CompositeTaaHistoryPass);
                    blitCmd.EndSample(_blitMarker);
                    return;
                }
            }
            bool releaseBloomOutput = false;

            if (_bloom.TryExecute(
                blitCmd,
                settings.Bloom,
                source,
                dlssPlan.OutputWidth,
                dlssPlan.OutputHeight,
                out RenderTargetIdentifier bloomSource))
            {
                source = bloomSource;
                releaseBloomOutput = true;
            }

            bool useTonemapping = TryGetTonemapPresentation(camera, settings, out Texture2D lutTexture);
            if (useTonemapping &&
                DXRPresentationPass.HasPass(_resources.CompositeMaterial, PipelineShaderProperties.CompositeTonemapPass))
            {
                if (lutTexture != null)
                {
                    blitCmd.SetGlobalTexture(PipelineShaderProperties.AgxDefaultContrastLutProperty, lutTexture);
                    blitCmd.SetGlobalFloat(PipelineShaderProperties.AgxDefaultContrastLutSizeProperty, lutTexture.width);
                }

                blitCmd.SetGlobalInt(PipelineShaderProperties.TonemapModeProperty, (int)settings.TonemapMode);
                blitCmd.SetGlobalInt(PipelineShaderProperties.AgxLookProperty, (int)settings.TonemapLook);
                blitCmd.SetGlobalFloat(PipelineShaderProperties.PresentationFlipYProperty, isTargetYFlipped ? 1f : 0f);
                bool useFxaa = !temporalPresentationSucceeded && camera.cameraType == CameraType.Game &&
                    _resources.Asset.ATrousSettings.Mode != NativeDenoiserMode.Reblur &&
                    settings.DebugVisualization == LucentPathDebugVisualizationMode.None &&
                    DXRPresentationPass.HasPass(_resources.FxaaMaterial, 0);
                if (useFxaa)
                {
                    int width = dlssPlan.OutputWidth;
                    int height = dlssPlan.OutputHeight;
                    int fxaaInput = PipelineShaderProperties.FxaaInputProperty;
                    var descriptor = new RenderTextureDescriptor(width, height,
                        UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat, 0);
                    blitCmd.GetTemporaryRT(fxaaInput, descriptor, FilterMode.Bilinear);
                    Blitter.BlitTexture(blitCmd, source, new RenderTargetIdentifier(fxaaInput),
                        _resources.CompositeMaterial, PipelineShaderProperties.CompositeTonemapPass);
                    blitCmd.SetGlobalVector(PipelineShaderProperties.FxaaSourceSizeProperty,
                        new Vector4(width, height, 1f / width, 1f / height));
                    Blitter.BlitTexture(blitCmd, new RenderTargetIdentifier(fxaaInput), target,
                        _resources.FxaaMaterial, 0);
                    blitCmd.ReleaseTemporaryRT(fxaaInput);
                }
                else
                {
                    Blitter.BlitTexture(blitCmd, source, target, _resources.CompositeMaterial, PipelineShaderProperties.CompositeTonemapPass);
                }
            }
            else
            {
                if (useTonemapping && !_resources.IsAgxPresentationWarningLogged)
                {
                    Debug.LogError("LucentPath tonemap is active, but the composite shader has no tonemap presentation pass.", _resources.Asset);

                    _resources.IsAgxPresentationWarningLogged = true;
                }

                int copyPass = isTargetYFlipped ? PipelineShaderProperties.CompositeCopyPass : PipelineShaderProperties.CompositeScaleCopyPass;
                Blitter.BlitTexture(blitCmd, source, target, _resources.CopyMaterial, copyPass);
            }

            if (releaseBloomOutput)
            {
                blitCmd.ReleaseTemporaryRT(PipelineShaderProperties.BloomOutputProperty);
            }

            blitCmd.EndSample(_blitMarker);
        }

        private bool TryGetTonemapPresentation(Camera camera, LucentCameraRenderSettings settings, out Texture2D lutTexture)
        {
            lutTexture = null;
            if (settings.TonemapMode == LucentTonemapMode.None)
            {
                return false;
            }

            if (camera.cameraType == CameraType.SceneView && !settings.TonemapInSceneView)
            {
                return false;
            }

            if (settings.TonemapMode != LucentTonemapMode.AgX)
            {
                return true;
            }

            var lut = settings.TonemapLut;

            if (lut == null || lut.IsValidOfficialDefaultContrast == false)
            {
                LogMissingAgxLut(lut);

                return false;
            }

            lutTexture = lut.GetOrCreateTexture();

            if (lutTexture == null)
            {
                LogMissingAgxLut(lut);

                return false;
            }

            return true;
        }

        private void LogMissingAgxLut(AgxSpi1dLut lut)
        {
            if (_resources.IsAgxLutWarningLogged)
            {
                return;
            }

            string reason = lut == null ? "no LUT is assigned" : lut.ValidationMessage;
            Debug.LogError(
                $"LucentPath AgX tonemap is active, but the Lucent Tonemap volume cannot use AgX_Default_Contrast.spi1d because {reason}. Assign the imported official .spi1d asset to the Lucent Tonemap volume's Default Contrast Lut parameter.",
                lut != null ? lut : _resources.Asset);

            _resources.IsAgxLutWarningLogged = true;
        }

        private void EnsureSobolMatricesBuffer()
        {
            if (_resources.SobolMatricesBuffer != null)
            {
                return;
            }

            var sobolMatrices = LoadSobolMatrices();

            _resources.SobolMatricesBuffer = new ComputeBuffer(sobolMatrices.Length, sizeof(uint), ComputeBufferType.Structured);

            _resources.SobolMatricesBuffer.SetData(sobolMatrices);
        }

        private static uint[] LoadSobolMatrices()
        {
            var requiredCount = SobolDimensionCount * SobolMatrixSize;

            if (_sobolMatrices != null && _sobolMatrices.Length == requiredCount)
            {
                return _sobolMatrices;
            }

            _sobolMatrices = Sampling.LucentPathSampling.GetSobolMatrices(SobolDimensionCount, SobolMatrixSize);

            return _sobolMatrices;
        }

        private void BindBlueNoiseGlobals(CommandBuffer cmd)
        {
            var settings = _resources.Asset.SamplerSettings;
            bool enabled = settings?.IsBlueNoiseActive == true;

            cmd.SetGlobalInt(PipelineShaderProperties.BlueNoiseEnabledProperty, enabled ? 1 : 0);

            if (enabled)
            {
                var texture = settings.BlueNoiseTexture;
                cmd.SetGlobalTexture(PipelineShaderProperties.BlueNoiseTextureProperty, texture);
                cmd.SetGlobalInt(PipelineShaderProperties.BlueNoiseLayerCountProperty, texture.depth);
                cmd.SetGlobalInt(PipelineShaderProperties.BlueNoiseTileWidthProperty, texture.width);
                cmd.SetGlobalInt(PipelineShaderProperties.BlueNoiseTileHeightProperty, texture.height);
            }
            else
            {
                cmd.SetGlobalInt(PipelineShaderProperties.BlueNoiseLayerCountProperty, 0);
                cmd.SetGlobalInt(PipelineShaderProperties.BlueNoiseTileWidthProperty, 0);
                cmd.SetGlobalInt(PipelineShaderProperties.BlueNoiseTileHeightProperty, 0);
            }
        }

        private bool BindEnvironmentGlobals(CommandBuffer cmd, Camera camera, bool allowPresampling)
        {
            bool hasSky = RenderSettings.skybox != null;

            if (hasSky)
            {
                _skyboxBaker.EnsureResources();

                bool needsRebuild = _skyboxBaker.RequiresBake(RenderSettings.skybox);
                Matrix4x4 restoreView = camera.worldToCameraMatrix;
                Matrix4x4 restoreProj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);

                _skyboxBaker.Bake(cmd, restoreView, restoreProj);
                cmd.SetGlobalInt(PipelineShaderProperties.EnvironmentModeProperty, 1);
                cmd.SetGlobalTexture(PipelineShaderProperties.EnvironmentCubemapProperty, _skyboxBaker.BakedCubemap);
                cmd.SetGlobalInt(PipelineShaderProperties.EnvironmentMaxMipProperty, Mathf.Max(0, _skyboxBaker.BakedCubemap.mipmapCount - 1));

                if (needsRebuild)
                {
                    _envImportance.Build(cmd, _skyboxBaker.BakedCubemap);
                }

                _envImportance.BindGlobals(cmd);
            }
            else
            {
                cmd.SetGlobalInt(PipelineShaderProperties.EnvironmentModeProperty, 0);
                cmd.SetGlobalInt(PipelineShaderProperties.EnvironmentMaxMipProperty, 0);

                Color ambientTop = RenderSettings.ambientSkyColor;
                Color ambientBottom = RenderSettings.ambientEquatorColor;

                cmd.SetGlobalColor(PipelineShaderProperties.EnvironmentTopColorProperty, ambientTop);
                cmd.SetGlobalColor(PipelineShaderProperties.EnvironmentBottomColorProperty, ambientBottom);
                cmd.SetGlobalFloat(PipelineShaderProperties.EnvironmentExponentProperty, 1f);
                _envImportance.BindGlobals(cmd);
            }

            cmd.SetGlobalInt(PipelineShaderProperties.EnvNeeEnabledProperty, _resources.Asset.PathTracingSettings.IsEnvironmentNee ? 1 : 0);

            cmd.SetGlobalInt(
                PipelineShaderProperties.LightNeeRisCandidatesProperty,
                Mathf.Clamp(_resources.Asset.PathTracingSettings.LightNeeRisCandidates, 1, 64));

            cmd.SetGlobalInt(PipelineShaderProperties.SkyObjectLightingProperty, _resources.Asset.PathTracingSettings.IsSkyObjectLighting ? 1 : 0);

            bool isSurfelNeeEnabled = _resources.Asset.PathTracingSettings.IsEmissiveSurfelNee;

            cmd.SetGlobalInt(PipelineShaderProperties.EmissiveSurfelNeeEnabledProperty, isSurfelNeeEnabled ? 1 : 0);
            cmd.SetGlobalBuffer(PipelineShaderProperties.EmissiveSurfelsReadProperty, _resources.EmissiveSurfelBuffer);
            cmd.SetGlobalBuffer(PipelineShaderProperties.EmissiveSurfelCounterProperty, _resources.EmissiveSurfelCounter);
            cmd.SetGlobalInt(PipelineShaderProperties.EmissiveSurfelCapacityProperty, _resources.EmissiveSurfelBuffer.count);

            if (isSurfelNeeEnabled)
            {
                cmd.SetGlobalInt(
                    PipelineShaderProperties.EmissiveSurfelNeeMaxCandidatesProperty,
                    Mathf.Clamp(_resources.Asset.PathTracingSettings.EmissiveSurfelNeeMaxCandidates, 1, 256));

                cmd.SetGlobalFloat(PipelineShaderProperties.SurfelDedupCellSizeProperty, SurfelDedupCellSize);
                cmd.SetGlobalInt(PipelineShaderProperties.SurfelDedupResolutionProperty, SurfelDedupResolution);
            }

            cmd.SetGlobalFloat(PipelineShaderProperties.EnvironmentRotationYawCosProperty, 1f);
            cmd.SetGlobalFloat(PipelineShaderProperties.EnvironmentRotationYawSinProperty, 0f);
            cmd.SetGlobalFloat(PipelineShaderProperties.EnvironmentIntensityProperty, 1f);

            return allowPresampling && hasSky && _resources.ShadeNee.Compute != null &&
                _resources.Asset.PathTracingSettings.IsEnvironmentNee && _resources.Asset.PathTracingSettings.IsSkyObjectLighting &&
                _envImportance.TryPresample(cmd, _skyboxBaker.BakedCubemap, _resources.FrameIndex);
        }

        private static int AppendDenoiserHash(int hash, LucentPathRendererSettings asset)
        {
            var temporal = asset.TemporalHistorySettings;

            if (temporal != null)
            {
                hash = HashHelper.AppendHash(hash, temporal.MaxHistoryLength);
                hash = HashHelper.AppendHash(hash, temporal.LowConfidenceSpatialBlend);
                hash = HashHelper.AppendHash(hash, temporal.GuideMinSignalWeight);
                hash = HashHelper.AppendHash(hash, temporal.GuidePlanarNormalThreshold);
                hash = HashHelper.AppendHash(hash, temporal.GuideMaxVirtualProjectionErrorPixels);
                hash = HashHelper.AppendHash(hash, temporal.GuideMaxPlaneMotionMeters);
            }

            var rejection = asset.TemporalHistoryRejectionSettings;

            if (rejection != null)
            {
                hash = HashHelper.AppendHash(hash, rejection.DepthRejectThreshold);
                hash = HashHelper.AppendHash(hash, rejection.NormalRejectThreshold);
                hash = HashHelper.AppendHash(hash, rejection.MotionRejectionStrength);
                hash = HashHelper.AppendHash(hash, rejection.HistoryColorClipSigma);
            }

            var confidence = asset.TemporalHistoryConfidenceSettings;

            if (confidence != null)
            {
                hash = HashHelper.AppendHash(hash, confidence.DepthConfidenceScale);
                hash = HashHelper.AppendHash(hash, confidence.NormalConfidencePower);
                hash = HashHelper.AppendHash(hash, confidence.ConfidencePower);
                hash = HashHelper.AppendHash(hash, confidence.ConfidenceDitherStrength);
            }

            var recovery = asset.DisocclusionRecoverySettings;

            if (recovery != null)
            {
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapRadius);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapDepthRejectThreshold);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapNormalThreshold);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapDepthPhi);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapNormalPhi);
                hash = HashHelper.AppendHash(hash, recovery.HistoryMissSpatialBlend);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapLuminancePhi);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapLuminanceFloor);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapVarianceCutoff);
                hash = HashHelper.AppendHash(hash, recovery.SpatialBootstrapVarianceMinBlend);
                hash = HashHelper.AppendHash(hash, recovery.HistoryFixRadius);
                hash = HashHelper.AppendHash(hash, recovery.RepairVarianceBoost);
            }

            var atrous = asset.ATrousSettings;

            if (atrous != null)
            {
                hash = HashHelper.AppendHash(hash, atrous.AtrousDepthPhi);
                hash = HashHelper.AppendHash(hash, atrous.AtrousNormalPhi);
                hash = HashHelper.AppendHash(hash, atrous.ReflectionPrePassRadius);
            }

            return hash;
        }

        private static int GetRenderSettingsHash(LucentPathRendererSettings asset, LucentCameraRenderSettings settings, bool useRayReconstruction)
        {
            unchecked
            {
                var hash = HashHelper.CreateHash();
                var path = asset.PathTracingSettings;

                if (path != null)
                {
                    hash = HashHelper.AppendHash(hash, settings.SurfaceBounces);
                    hash = HashHelper.AppendHash(hash, settings.ReflectionBounces);
                    hash = HashHelper.AppendHash(hash, settings.TransmissionBounces);
                    hash = HashHelper.AppendHash(hash, settings.RussianRouletteStart);
                    hash = HashHelper.AppendHash(hash, settings.DistanceRoulette.w);
                    if (settings.DistanceRoulette.z > 0f)
                    {
                        hash = HashHelper.AppendHash(hash, settings.DistanceRoulette.x);
                        hash = HashHelper.AppendHash(hash, settings.DistanceRoulette.y);
                        hash = HashHelper.AppendHash(hash, settings.DistanceRoulette.z);
                    }
                    hash = HashHelper.AppendHash(hash, path.MaxLights);
                    hash = HashHelper.AppendHash(hash, path.MaxBounceDistance);
                    hash = HashHelper.AppendHash(hash, path.SurfaceBias);
                    hash = HashHelper.AppendHash(hash, path.DirectIntensity);
                    hash = HashHelper.AppendHash(hash, (int)settings.DebugVisualization);
                }

                if (!useRayReconstruction)
                    hash = AppendDenoiserHash(hash, asset);

                var firefly = asset.FireflySuppressionSettings;

                if (firefly != null)
                {
                    hash = HashHelper.AppendHash(hash, firefly.IndirectClampMultiplierSurface);
                    hash = HashHelper.AppendHash(hash, firefly.IndirectClampMultiplierReflection);
                    hash = HashHelper.AppendHash(hash, firefly.IndirectClampMultiplierTransmission);
                }

                hash = HashHelper.AppendHash(hash, asset.SamplerSettings?.GetRuntimeConfigurationHash() ?? 0);
                hash = HashHelper.AppendHash(hash, asset.PathReuseSettings?.IsEnabled == true ? 1 : 0);

                var subsurface = asset.SubsurfaceSettings;

                if (subsurface != null)
                {
                    hash = HashHelper.AppendHash(hash, subsurface.IsEnabled ? 1 : 0);
                    hash = HashHelper.AppendHash(hash, subsurface.IndirectIntensity);
                }

                return hash;
            }
        }

#if UNITY_EDITOR
        private static int GetEditorWarmupFrameCount(LucentPathRendererSettings asset)
        {
            return Mathf.Max(1, asset.TemporalHistorySettings != null ? asset.TemporalHistorySettings.MaxHistoryLength : 1);
        }

        private static bool IsEditModeGameCamera(Camera camera)
        {
            return camera.cameraType == CameraType.Game && UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode == false;
        }

        private static int GetEditorCameraHash(Camera camera, DlssRenderPlan dlssPlan, CameraLensState lensState)
        {
            unchecked
            {
                var hash = HashHelper.CreateHash();
                var transform = camera.transform;
                var position = transform.position;
                var rotation = transform.rotation;

                hash = HashHelper.AppendHash(hash, camera.pixelWidth);
                hash = HashHelper.AppendHash(hash, camera.pixelHeight);
                hash = HashHelper.AppendHash(hash, dlssPlan.InputWidth);
                hash = HashHelper.AppendHash(hash, dlssPlan.InputHeight);
                hash = HashHelper.AppendHash(hash, dlssPlan.OutputWidth);
                hash = HashHelper.AppendHash(hash, dlssPlan.OutputHeight);
                hash = HashHelper.AppendHash(hash, position.x);
                hash = HashHelper.AppendHash(hash, position.y);
                hash = HashHelper.AppendHash(hash, position.z);
                hash = HashHelper.AppendHash(hash, rotation.x);
                hash = HashHelper.AppendHash(hash, rotation.y);
                hash = HashHelper.AppendHash(hash, rotation.z);
                hash = HashHelper.AppendHash(hash, rotation.w);
                hash = HashHelper.AppendHash(hash, camera.fieldOfView);
                hash = HashHelper.AppendHash(hash, camera.orthographic ? 1 : 0);
                hash = HashHelper.AppendHash(hash, camera.orthographicSize);
                hash = HashHelper.AppendHash(hash, camera.nearClipPlane);
                hash = HashHelper.AppendHash(hash, camera.farClipPlane);
                hash = HashHelper.AppendHash(hash, camera.targetTexture != null ? camera.targetTexture.GetEntityId().GetHashCode() : 0);

                return lensState.AppendHash(hash);
            }
        }

        private static class EditorRenderInvalidation
        {
            public static int Version
            {
                get
                {
                    EnsureInitialized();

                    return _version;
                }
            }

            private static int _version;
            private static bool _isInitialized;

            private static void EnsureInitialized()
            {
                if (_isInitialized)
                {
                    return;
                }

                _isInitialized = true;

                UnityEditor.EditorApplication.hierarchyChanged += MarkDirty;
                UnityEditor.EditorApplication.projectChanged += MarkDirty;
                UnityEditor.SceneManagement.EditorSceneManager.sceneDirtied += _ => MarkDirty();
                UnityEditor.Undo.undoRedoPerformed += MarkDirty;
                UnityEditor.Undo.postprocessModifications += PostprocessModifications;
            }

            private static UnityEditor.UndoPropertyModification[] PostprocessModifications(UnityEditor.UndoPropertyModification[] modifications)
            {
                MarkDirty();

                return modifications;
            }

            private static void MarkDirty()
            {
                unchecked
                {
                    _version++;
                }
            }
        }

#endif

        private void CreateMaterials(LucentPathRendererSettings asset)
        {
            var defaultCompositeShader = Shader.Find("Hidden/LucentPath/Composite");
            var compositeShader = asset.CompositeShader != null ? asset.CompositeShader : defaultCompositeShader;

            if (compositeShader != null)
            {
                _resources.CompositeMaterial = CoreUtils.CreateEngineMaterial(compositeShader);
            }

            if (defaultCompositeShader != null)
            {
                if (defaultCompositeShader == compositeShader)
                {
                    _resources.CopyMaterial = _resources.CompositeMaterial;
                }
                else
                {
                    _resources.CopyMaterial = CoreUtils.CreateEngineMaterial(defaultCompositeShader);
                    _resources.IsCopyMaterialOwned = true;
                }
            }

            if (asset.FxaaShader != null)
            {
                _resources.FxaaMaterial = CoreUtils.CreateEngineMaterial(asset.FxaaShader);
            }

            var bloomShader = asset.BloomShader != null ? asset.BloomShader : Shader.Find("Hidden/LucentPath/Bloom");

            if (bloomShader != null)
            {
                _resources.BloomMaterial = CoreUtils.CreateEngineMaterial(bloomShader);
            }
        }

        private static RayTracingInstanceCullingConfig CreateRtasCullingConfig()
        {
            var config = new RayTracingInstanceCullingConfig
            {
                flags = RayTracingInstanceCullingFlags.ComputeMaterialsCRC | RayTracingInstanceCullingFlags.EnableMeshLOD
            };

            config.subMeshFlagsConfig.opaqueMaterials = RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly;
            config.subMeshFlagsConfig.transparentMaterials = RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.UniqueAnyHitCalls;
            config.subMeshFlagsConfig.alphaTestedMaterials = RayTracingSubMeshFlags.Enabled;

            config.triangleCullingConfig.checkDoubleSidedGIMaterial = false;
            config.triangleCullingConfig.frontTriangleCounterClockwise = false;
            config.triangleCullingConfig.optionalDoubleSidedShaderKeywords = new string[0];

            config.alphaTestedMaterialConfig.renderQueueLowerBound = 2450;
            config.alphaTestedMaterialConfig.renderQueueUpperBound = 2499;
            config.alphaTestedMaterialConfig.optionalShaderKeywords = new string[0];

            config.transparentMaterialConfig.renderQueueLowerBound = 2501;
            config.transparentMaterialConfig.renderQueueUpperBound = 3500;
            config.transparentMaterialConfig.optionalShaderKeywords = new string[0];

            config.materialTest.requiredShaderTags = new RayTracingInstanceCullingShaderTagConfig[0];
            config.materialTest.deniedShaderPasses = new string[0];

            var test = new RayTracingInstanceCullingTest
            {
                allowOpaqueMaterials = true,
                allowAlphaTestedMaterials = true,
                allowTransparentMaterials = true,
                layerMask = -1,
                shadowCastingModeMask = (1 << (int)ShadowCastingMode.Off) | (1 << (int)ShadowCastingMode.On) | (1 << (int)ShadowCastingMode.TwoSided),
                instanceMask = 0xFF
            };

            config.instanceTests = new[] { test };

            return config;
        }

        internal bool PrepareRtas(CommandBuffer cmd, Camera camera)
        {
            _rtasCullingConfig.lodParameters = new LODParameters
            {
                isOrthographic = camera.orthographic,
                orthoSize = camera.orthographicSize,
                cameraPosition = camera.transform.position,
                fieldOfView = camera.fieldOfView,
                cameraPixelHeight = camera.pixelHeight
            };

            bool geometryMotion;
            using (_rtasUpdate.Auto())
            {
                bool ready = _batches.CollectMaterials() && _materialTable.IsReady;
                for (int i = 0; ready && i < _batches.ChangedMaterials.Count; ++i)
                    ready = _materialTable.CanRefresh(_batches.ChangedMaterials[i]);
                if (_batches.TryUpdate(_rtas, _rtasCullingConfig.lodParameters, ready,
                    out bool build, out geometryMotion))
                {
                    _materialTable.Refresh(_batches.ChangedMaterials);
                    _batches.RefreshVariants();
                }
                else
                {
                    using var marker = _rtasCull.Auto();
                    _rtas.ClearInstances();
                    var results = _rtas.CullInstances(ref _rtasCullingConfig);
                    geometryMotion |= results.transformsChanged;
                    _materialTable.Update(results.materialsCRC);
                    _batches.Apply(_rtas, ref _rtasCullingConfig, _materialTable.Revision, results.materialsCRC, ref geometryMotion);
                    build = true;
                }

                if (build)
                {
                    cmd.BeginSample(_rtasBuild);
                    cmd.BuildRayTracingAccelerationStructure(_rtas);
                    cmd.EndSample(_rtasBuild);
                }
            }

            return geometryMotion;
        }

        private const int EmissiveSurfelCapacity = 262144;
        private const int SurfelDedupResolution = 65536;
        private const float SurfelDedupCellSize = .5f;
        private static readonly uint[] _emissiveSurfelCounterReset = { 0u };

        private uint[] _emissiveSurfelOccupancyReset;

        private uint[] EnsureOccupancyResetPattern()
        {
            if (_emissiveSurfelOccupancyReset == null || _emissiveSurfelOccupancyReset.Length != SurfelDedupResolution)
            {
                _emissiveSurfelOccupancyReset = new uint[SurfelDedupResolution];

                for (int i = 0; i < SurfelDedupResolution; i++)
                {
                    _emissiveSurfelOccupancyReset[i] = 0xFFFFFFFFu;
                }
            }

            return _emissiveSurfelOccupancyReset;
        }

        private void EnsureEmissiveSurfels()
        {
            if (_resources.EmissiveSurfelBuffer == null || _resources.EmissiveSurfelBuffer.count != EmissiveSurfelCapacity)
            {
                _resources.EmissiveSurfelBuffer?.Release();

                var stride = System.Runtime.InteropServices.Marshal.SizeOf<GpuEmissiveSurfel>();

                _resources.EmissiveSurfelBuffer = new ComputeBuffer(EmissiveSurfelCapacity, stride, ComputeBufferType.Structured);
            }

            if (_resources.EmissiveSurfelCounter == null)
            {
                _resources.EmissiveSurfelCounter = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Structured);

                _resources.EmissiveSurfelCounter.SetData(_emissiveSurfelCounterReset);
            }

            if (_resources.EmissiveSurfelOccupancy == null || _resources.EmissiveSurfelOccupancy.count != SurfelDedupResolution)
            {
                _resources.EmissiveSurfelOccupancy?.Release();

                _resources.EmissiveSurfelOccupancy = new ComputeBuffer(SurfelDedupResolution, sizeof(uint), ComputeBufferType.Structured);

                _resources.EmissiveSurfelOccupancy.SetData(EnsureOccupancyResetPattern());
            }
        }

        private void ResetEmissiveSurfels(CommandBuffer cmd)
        {
            cmd.SetBufferData(_resources.EmissiveSurfelCounter, _emissiveSurfelCounterReset);
            cmd.SetBufferData(_resources.EmissiveSurfelOccupancy, EnsureOccupancyResetPattern());
        }

        public void Dispose()
        {
            _pathTracingRayGen.Dispose();
            _sceneUploader.Dispose();
            _cameraResources.Dispose();

            if (_resources.CompositeMaterial != null)
            {
                CoreUtils.Destroy(_resources.CompositeMaterial);
            }

            if (_resources.IsCopyMaterialOwned && _resources.CopyMaterial != null)
            {
                CoreUtils.Destroy(_resources.CopyMaterial);
            }

            if (_resources.FxaaMaterial != null)
            {
                CoreUtils.Destroy(_resources.FxaaMaterial);
            }

            if (_resources.BloomMaterial != null)
            {
                CoreUtils.Destroy(_resources.BloomMaterial);
            }

            if (_resources.SobolMatricesBuffer != null)
            {
                _resources.SobolMatricesBuffer.Release();

                _resources.SobolMatricesBuffer = null;
            }

            _standalone.Release();

            if (_resources.EmissiveSurfelBuffer != null)
            {
                _resources.EmissiveSurfelBuffer.Release();

                _resources.EmissiveSurfelBuffer = null;
            }

            if (_resources.EmissiveSurfelCounter != null)
            {
                _resources.EmissiveSurfelCounter.Release();

                _resources.EmissiveSurfelCounter = null;
            }

            if (_resources.EmissiveSurfelOccupancy != null)
            {
                _resources.EmissiveSurfelOccupancy.Release();

                _resources.EmissiveSurfelOccupancy = null;
            }

            _materialTable.Dispose();

            if (_rtas != null)
            {
                _rtas.Release();

                _rtas = null;
            }

            _batches.Dispose();
            _skyboxBaker.Dispose();
            _envImportance.Dispose();
            _msLut.Dispose();
        }
    }
}
