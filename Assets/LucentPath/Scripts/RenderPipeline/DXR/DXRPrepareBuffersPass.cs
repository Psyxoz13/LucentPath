using LucentPath.Upscale.DLSS;
using UnityEngine;
using UnityEngine.Rendering;
using static LucentPath.Rendering.PipelineShaderProperties;

namespace LucentPath.Rendering
{
    internal class DXRPrepareBuffersPass
    {
        private readonly DXRPipelineResources _resources;

        private string _lastWarning;

        public DXRPrepareBuffersPass(DXRPipelineResources resources)
        {
            _resources = resources;
        }

        public void Dispatch(CommandBuffer cmd, CameraState state, Matrix4x4 gpuProjection, int motionVectorSpace, int groupsX, int groupsY)
        {
            var pass = _resources.PrepareBuffers;
            var compute = pass.Compute;
            var kernel = pass.Kernel;
            BindDepthAndMotion(cmd, state, pass, gpuProjection, motionVectorSpace);
            var surfaceDenoised = state.FrameSettings.SurfaceAtrousIterations == 1
                ? state.SurfaceSignal.Signal : state.SurfaceSignal.DenoisedSignal;
            var reflectionDenoised = state.FrameSettings.ReflectionAtrousIterations == 1
                ? state.ReflectionSignal.Signal : state.ReflectionSignal.DenoisedSignal;
            var transmissionDenoised = state.FrameSettings.TransmissionAtrousIterations == 1
                ? state.TransmissionSignal.Signal : state.TransmissionSignal.DenoisedSignal;

            cmd.SetComputeTextureParam(compute, kernel, PrimaryDiffuseAlbedoProperty, state.PrimaryDiffuseAlbedo.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PrimarySpecularF0Property, state.PrimarySpecularF0.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PrimaryTransmissionTintProperty, state.PrimaryTransmissionTint.nameID);
            cmd.SetComputeTextureParam(compute, kernel, DlssSurfaceSignalProperty, surfaceDenoised.nameID);
            cmd.SetComputeTextureParam(compute, kernel, DlssReflectionSignalProperty, reflectionDenoised.nameID);
            cmd.SetComputeTextureParam(compute, kernel, FrameEmissionSumProperty, state.FrameEmissionSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, DlssTransmissionSignalProperty, transmissionDenoised.nameID);
            cmd.SetComputeTextureParam(compute, kernel, DlssTransparencyMaskProperty, state.DlssTransparencyMask.nameID);
            cmd.SetComputeTextureParam(compute, kernel, DlssBiasColorMaskProperty, state.DlssBiasColorMask.nameID);
            DXRKernelLibrary.DispatchCompute(cmd, _resources.PrepareBuffers, groupsX, groupsY);
        }

        public void DispatchRayReconstruction(CommandBuffer cmd, CameraState state, Matrix4x4 gpuProjection, int motionVectorSpace, int groupsX, int groupsY)
        {
            var pass = _resources.PrepareRayReconstruction;
            var compute = pass.Compute;
            var kernel = pass.Kernel;
            BindDepthAndMotion(cmd, state, pass, gpuProjection, motionVectorSpace);
            cmd.SetComputeTextureParam(compute, kernel, FrameSurfaceSignalSumProperty, state.FrameSurfaceSignalSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, FrameReflectionSignalSumProperty, state.FrameReflectionSignalSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, FrameTransmissionSignalSumProperty, state.FrameTransmissionSignalSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, FrameEmissionSumProperty, state.FrameEmissionSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PrimaryDiffuseAlbedoProperty, state.PrimaryDiffuseAlbedo.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PrimarySpecularF0Property, state.PrimarySpecularF0.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PrimaryTransmissionTintProperty, state.PrimaryTransmissionTint.nameID);
            cmd.SetComputeTextureParam(compute, kernel, CompositeOutputProperty, state.Result.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PrimaryRoughnessProperty, state.PrimaryRoughness.nameID);
            cmd.SetComputeTextureParam(compute, kernel, RayReconstructionSpecularAlbedoProperty, state.FilterPing.nameID);
            cmd.SetComputeTextureParam(compute, kernel, RayReconstructionNormalRoughnessProperty, state.FilterPong.nameID);
            DXRKernelLibrary.DispatchCompute(cmd, pass, groupsX, groupsY);
        }

        public bool DispatchFrameGenerationGuides(CommandBuffer cmd, CameraState state, Matrix4x4 gpuProjection, int groupsX, int groupsY)
        {
            var pass = _resources.PrepareFrameGenerationGuides;
            if (pass.Compute == null || state.PreparedDepth == null || state.PreparedMotionVectors == null)
                return false;

            BindDepthAndMotion(cmd, state, pass, gpuProjection, (int)LucentPathDlssMotionVectorSpace.NormalizedDeviceCoordinates);
            DXRKernelLibrary.DispatchCompute(cmd, pass, groupsX, groupsY);
            return true;
        }

        private static void BindDepthAndMotion(CommandBuffer cmd, CameraState state, ComputeKernel pass, Matrix4x4 gpuProjection, int motionVectorSpace)
        {
            var compute = pass.Compute;
            var kernel = pass.Kernel;
            var viewToClipZ = new Vector4(gpuProjection.m22, gpuProjection.m23, gpuProjection.m32, gpuProjection.m33);
            float skyDepth = SystemInfo.usesReversedZBuffer ? 0f : 1f;
            cmd.SetComputeVectorParam(compute, PreparedViewToClipZProperty, viewToClipZ);
            cmd.SetComputeVectorParam(compute, PreparedMotionVectorScaleProperty, new Vector4(1f, 1f, 0f, 0f));
            cmd.SetComputeFloatParam(compute, PreparedSkyDepthProperty, skyDepth);
            cmd.SetComputeIntParam(compute, PreparedMotionVectorSpaceProperty, motionVectorSpace);
            cmd.SetComputeTextureParam(compute, kernel, Guide0Property, state.SurfaceSignal.Guide0.nameID);
            cmd.SetComputeTextureParam(compute, kernel, Guide1Property, state.SurfaceSignal.Guide1.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PreparedDepthProperty, state.PreparedDepth.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PreparedMotionVectorsProperty, state.PreparedMotionVectors.nameID);
        }

        public int ResolveMotionVectorSpace(bool dlssActive)
        {
            if (dlssActive && _resources.Asset.DlssSettings != null)
            {
                return (int)_resources.Asset.DlssSettings.MotionVectorSpace;
            }

            return (int)LucentPathDlssMotionVectorSpace.NormalizedDeviceCoordinates;
        }

        public void WarnOnce(string message)
        {
            if (string.IsNullOrEmpty(message) || string.Equals(_lastWarning, message, System.StringComparison.Ordinal))
            {
                return;
            }

            _lastWarning = message;

            Debug.LogWarning($"LucentPath Prepare Buffers: {message}");
        }
    }
}
