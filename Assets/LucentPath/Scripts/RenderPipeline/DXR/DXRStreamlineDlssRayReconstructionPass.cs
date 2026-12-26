using LucentPath.Streamline;
using LucentPath.Upscale.DLSS;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    internal class DXRStreamlineDlssRayReconstructionPass
    {
        private readonly DXRPipelineResources _resources;

        private DlssRenderPlan _optimalPlan;
        private string _lastWarning;
        private bool _hasIssuedEvaluate;
        private bool _needsRecoveryFence;
        private GraphicsFence? _recoveryFence;
        private bool _isReportedEvaluateSuccess;

        public DXRStreamlineDlssRayReconstructionPass(DXRPipelineResources resources)
        {
            _resources = resources;
        }

        public bool TryResolveRenderPlan(Camera camera, int outputWidth, int outputHeight, bool isDebugViewActive, out DlssRenderPlan plan)
        {
            plan = default;
            var dlss = _resources.Asset.DlssSettings;
            if (_resources.Asset.StreamlineSettings?.IsRuntimeActive != true || dlss == null)
                return false;

            dlss.Validate();
            if (outputWidth < dlss.MinimumOutputWidth || outputHeight < dlss.MinimumOutputHeight)
                return false;

            if (!IsAvailable(camera, isDebugViewActive))
                return false;

            int inputWidth = outputWidth;
            int inputHeight = outputHeight;
            var quality = dlss.IsRuntimeActive ? dlss.Quality : DlssUpscaleMode.Quality;
            var settings = _resources.Asset.StreamlineSettings;
            int hash = System.HashCode.Combine(dlss.GetRuntimeConfigurationHash(), settings.DlaaPreset, settings.QualityPreset,
                settings.BalancedPreset, settings.PerformancePreset, settings.UltraPerformancePreset,
                settings.PreExposure, settings.ExposureScale);
            if (_optimalPlan.IsIntegration && _optimalPlan.OutputWidth == outputWidth &&
                _optimalPlan.OutputHeight == outputHeight && _optimalPlan.SettingsHash == hash)
            {
                plan = _optimalPlan;
                return true;
            }

            bool optimal = quality != DlssUpscaleMode.DLAA && dlss.IsNvidiaOptimalSettingsPreferred &&
                LucentPathStreamlineNative.TryGetRayReconstructionOptimalSize((int)quality, outputWidth, outputHeight, out inputWidth, out inputHeight);
            if (quality != DlssUpscaleMode.DLAA && !optimal)
            {
                inputWidth = Mathf.CeilToInt(outputWidth * dlss.FallbackRenderScale);
                inputHeight = Mathf.CeilToInt(outputHeight * dlss.FallbackRenderScale);
            }

            plan = new DlssRenderPlan(true, Mathf.Clamp(inputWidth, 1, outputWidth), Mathf.Clamp(inputHeight, 1, outputHeight),
                outputWidth, outputHeight, quality, hash);
            if (optimal)
                _optimalPlan = plan;
            return true;
        }

        private bool IsAvailable(Camera camera, bool isDebugViewActive)
        {
            var settings = _resources.Asset.StreamlineSettings;

            if (settings == null || settings.IsRuntimeActive == false)
            {
                return false;
            }

            settings.Validate();

            if (camera.cameraType != CameraType.Game && !settings.IsSceneViewAllowed)
            {
                return false;
            }

            if (_resources.Asset.DlssSettings != null &&
                _resources.Asset.DlssSettings.IsDisableWhenDebugViewIsEnabled &&
                isDebugViewActive)
            {
                return false;
            }

            if (_resources.PrepareRayReconstruction.Compute == null || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                return false;

            string fallbackProjectId = _resources.Asset.DlssSettings != null ? _resources.Asset.DlssSettings.ProjectId : string.Empty;

            if (LucentPathStreamlineNative.TryInitialize(settings, fallbackProjectId, out string initError) == false)
            {
                WarnUnavailable(initError);

                return false;
            }

            int lastStatus = LucentPathStreamlineNative.GetLastEvaluateStatus(out string evaluateError);

            if (lastStatus < 0)
            {
                if (!_hasIssuedEvaluate)
                {
                    // This is a result from the previous renderer or managed domain.
                    _needsRecoveryFence = SystemInfo.supportsGraphicsFence;
                }
                else if (!_recoveryFence.HasValue || _recoveryFence.Value.passed)
                {
                    WarnOnce($"Previous DLSS-RR evaluate failed: {evaluateError}");

                    return false;
                }
            }

            if (lastStatus > 0 && _hasIssuedEvaluate && !_isReportedEvaluateSuccess)
            {
                _recoveryFence = null;
                _isReportedEvaluateSuccess = true;

                Debug.Log("LucentPath Streamline DLSS-RR: native evaluate completed successfully.");
            }

            if (LucentPathStreamlineNative.IsDlssRayReconstructionSupported(out string supportError) == false)
            {
                WarnUnavailable(supportError);

                return false;
            }

            return true;
        }

        public bool Dispatch(
            CommandBuffer cmd,
            Camera camera,
            CameraState state,
            DlssRenderPlan dlssPlan,
            Matrix4x4 nonJitteredGpuProjection,
            Matrix4x4 inverseNonJitteredViewProjection,
            Vector2 jitterPixels,
            bool resetHistory)
        {
            if (TryBuildDesc(
                camera,
                state,
                dlssPlan,
                nonJitteredGpuProjection,
                inverseNonJitteredViewProjection,
                jitterPixels,
                resetHistory,
                out LucentPathStreamlineNative.EvaluateDesc desc,
                out string error) == false)
            {
                WarnOnce(error);

                return false;
            }

            desc.ApplySettings(_resources.Asset.StreamlineSettings);

            if (LucentPathStreamlineNative.IssueEvaluateDlssRayReconstructionEvent(cmd, ref desc, out error))
            {
                _hasIssuedEvaluate = true;
                if (_needsRecoveryFence)
                {
                    _recoveryFence = cmd.CreateAsyncGraphicsFence();
                    _needsRecoveryFence = false;
                }
                return true;
            }

            WarnOnce($"Failed to issue DLSS-RR render event: {error}");

            return false;
        }

        private void WarnUnavailable(string error)
        {
            string message = $"DLSS-RR is unavailable: {error}";
#if UNITY_EDITOR_WIN
            if (error?.Contains("ErrorFeatureNotSupported") == true &&
                !System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(UnityEditor.EditorApplication.applicationPath), "nvngx_dlssd.dll")))
                message += " Check the driver and launch Unity with nvngx_dlssd.dll next to Unity.exe. The selected native denoiser is active instead of RR.";
            else
#endif
            if (DlssBackend.IsInitialized)
                message += " Unity DLSS Super Resolution was already initialized. Restart Unity with Streamline and DLSS Ray Reconstruction enabled.";

            WarnOnce(message);
        }

        public void WarnOnce(string message)
        {
            if (string.IsNullOrEmpty(message) || string.Equals(_lastWarning, message, System.StringComparison.Ordinal))
            {
                return;
            }

            _lastWarning = message;

            if (_resources.Asset.StreamlineSettings == null || _resources.Asset.StreamlineSettings.IsWarnWhenUnavailable)
            {
                Debug.LogWarning($"LucentPath Streamline DLSS-RR: {message}");
            }
        }

        private bool TryBuildDesc(
            Camera camera,
            CameraState state,
            DlssRenderPlan dlssPlan,
            Matrix4x4 nonJitteredGpuProjection,
            Matrix4x4 inverseNonJitteredViewProjection,
            Vector2 jitterPixels,
            bool resetHistory,
            out LucentPathStreamlineNative.EvaluateDesc desc,
            out string error)
        {
            desc = default;

            if (state.Result == null || state.DlssOutput == null || state.PreparedDepth == null || state.PreparedMotionVectors == null ||
                state.PrimaryDiffuseAlbedo == null || state.FilterPing == null || state.FilterPong == null)
            {
                error = "DLSS-RR resources are incomplete. Required: color input/output, prepared depth/motion, diffuse/specular albedo, normals and roughness.";

                return false;
            }

            var colorInput = GetNativeTexturePtr(state.Result.rt);
            var colorOutput = GetNativeTexturePtr(state.DlssOutput.rt);
            var depth = GetNativeTexturePtr(state.PreparedDepth.rt);
            var motion = GetNativeTexturePtr(state.PreparedMotionVectors.rt);
            var diffuseAlbedo = GetNativeTexturePtr(state.PrimaryDiffuseAlbedo.rt);
            var specularAlbedo = GetNativeTexturePtr(state.FilterPing.rt);
            var normalRoughness = GetNativeTexturePtr(state.FilterPong.rt);
            var specularHitDistance = state.ReflectionHitDistance != null ? GetNativeTexturePtr(state.ReflectionHitDistance.rt) : System.IntPtr.Zero;

            if (colorInput == System.IntPtr.Zero || colorOutput == System.IntPtr.Zero || depth == System.IntPtr.Zero ||
                motion == System.IntPtr.Zero || diffuseAlbedo == System.IntPtr.Zero || specularAlbedo == System.IntPtr.Zero ||
                normalRoughness == System.IntPtr.Zero)
            {
                error = "DLSS-RR failed to resolve one or more native D3D12 texture pointers.";

                return false;
            }

            Vector2 mvecScale = ResolveMotionVectorScale(_resources.Asset.DlssSettings, dlssPlan.InputWidth, dlssPlan.InputHeight);
            desc = BuildCameraDesc(camera, state, nonJitteredGpuProjection, inverseNonJitteredViewProjection, jitterPixels, resetHistory, mvecScale);
            desc.FrameIndex = LucentPathReflex.GetReconstructionFrameIndex(camera);
            desc.ViewportId = LucentPathStreamlineNative.GetViewportId(camera);
            desc.InputWidth = dlssPlan.InputWidth;
            desc.InputHeight = dlssPlan.InputHeight;
            desc.OutputWidth = dlssPlan.OutputWidth;
            desc.OutputHeight = dlssPlan.OutputHeight;
            desc.DlssMode = (int)dlssPlan.Quality;
            desc.ColorInput = colorInput;
            desc.ColorOutput = colorOutput;
            desc.Depth = depth;
            desc.MotionVectors = motion;
            desc.DiffuseAlbedo = diffuseAlbedo;
            desc.SpecularAlbedo = specularAlbedo;
            desc.NormalRoughness = normalRoughness;
            desc.SpecularHitDistance = specularHitDistance;
            error = null;
            return true;
        }

        internal void SubmitFrameGenerationGuides(CommandBuffer cmd, Camera camera, CameraState state,
            Matrix4x4 projection, Matrix4x4 inverseViewProjection, Vector2 jitterPixels, bool resetHistory)
        {
            var desc = BuildCameraDesc(camera, state, projection, inverseViewProjection, jitterPixels, resetHistory, new Vector2(0.5f, 0.5f));
            desc.FrameIndex = LucentPathReflex.CurrentFrameIndex;
            desc.Depth = GetNativeTexturePtr(state.PreparedDepth.rt);
            desc.MotionVectors = GetNativeTexturePtr(state.PreparedMotionVectors.rt);
            if (desc.Depth != System.IntPtr.Zero && desc.MotionVectors != System.IntPtr.Zero &&
                !LucentPathStreamlineNative.IssueFrameGenGuides(cmd, ref desc, out string error))
                WarnOnce(error);
        }

        private static LucentPathStreamlineNative.EvaluateDesc BuildCameraDesc(Camera camera, CameraState state,
            Matrix4x4 projection, Matrix4x4 inverseViewProjection, Vector2 jitterPixels, bool resetHistory, Vector2 mvecScale)
        {
            var view = camera.worldToCameraMatrix;
            var clipToPrevClip = state.IsValid ? state.LastViewProj * inverseViewProjection : Matrix4x4.identity;
            var transform = camera.transform;
            return new LucentPathStreamlineNative.EvaluateDesc
            {
                ResetHistory = resetHistory ? 1 : 0,
                DepthInverted = SystemInfo.usesReversedZBuffer ? 1 : 0,
                Orthographic = camera.orthographic ? 1 : 0,
                JitterX = jitterPixels.x,
                JitterY = jitterPixels.y,
                MotionVectorScaleX = mvecScale.x,
                MotionVectorScaleY = mvecScale.y,
                CameraNear = camera.nearClipPlane,
                CameraFar = camera.farClipPlane,
                CameraFovRadians = camera.fieldOfView * Mathf.Deg2Rad,
                CameraAspectRatio = camera.aspect,
                CameraPositionX = transform.position.x,
                CameraPositionY = transform.position.y,
                CameraPositionZ = transform.position.z,
                CameraUpX = transform.up.x,
                CameraUpY = transform.up.y,
                CameraUpZ = transform.up.z,
                CameraRightX = transform.right.x,
                CameraRightY = transform.right.y,
                CameraRightZ = transform.right.z,
                CameraForwardX = transform.forward.x,
                CameraForwardY = transform.forward.y,
                CameraForwardZ = transform.forward.z,
                CameraViewToClip = LucentPathStreamlineNative.Matrix4x4Native.From(projection),
                ClipToCameraView = LucentPathStreamlineNative.Matrix4x4Native.From(projection.inverse),
                ClipToPrevClip = LucentPathStreamlineNative.Matrix4x4Native.From(clipToPrevClip),
                PrevClipToClip = LucentPathStreamlineNative.Matrix4x4Native.From(clipToPrevClip.inverse),
                WorldToCameraView = LucentPathStreamlineNative.Matrix4x4Native.From(view),
                CameraViewToWorld = LucentPathStreamlineNative.Matrix4x4Native.From(view.inverse)
            };
        }

        private static System.IntPtr GetNativeTexturePtr(RenderTexture texture)
        {
            return texture != null && texture.IsCreated() ? texture.GetNativeTexturePtr() : System.IntPtr.Zero;
        }

        private static Vector2 ResolveMotionVectorScale(DlssSettings settings, int inputWidth, int inputHeight)
        {
            if (settings == null || settings.IsAutoMotionVectorApiScale == false)
            {
                return settings != null ? new Vector2(settings.MotionVectorScaleX, settings.MotionVectorScaleY) : Vector2.one;
            }

            switch (settings.MotionVectorSpace)
            {
                case LucentPathDlssMotionVectorSpace.PixelSpace:
                    return new Vector2(1.0f / Mathf.Max(1, inputWidth), 1.0f / Mathf.Max(1, inputHeight));
                case LucentPathDlssMotionVectorSpace.UvSpace:
                    return Vector2.one;
                case LucentPathDlssMotionVectorSpace.NormalizedDeviceCoordinates:
                default:
                    return new Vector2(0.5f, 0.5f);
            }
        }
    }
}
