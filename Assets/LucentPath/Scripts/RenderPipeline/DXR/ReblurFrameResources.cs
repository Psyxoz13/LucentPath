using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    internal sealed class ReblurFrameResources : IDisposable
    {
        private const string Plugin = "LucentPathReblur";
        private const int EvaluateEvent = 0x4E52;
        private static readonly CustomSampler _marker = CustomSampler.Create("LucentPath.DXR.Reblur", true);
        private static readonly int _firstHitProperty = Shader.PropertyToID("_ReblurFirstHitDistance");
        private static IntPtr _renderEvent;
        private static bool _pluginMissing;

        private readonly RTHandle _motion;
        private readonly RTHandle _depth;
        private readonly RTHandle _normal;
        private readonly RTHandle _diffuseInput;
        private readonly RTHandle _specularInput;
        private readonly RTHandle _diffuseOutput;
        private readonly RTHandle _specularOutput;
        private readonly IntPtr _context;
        private Frame _frame;
        private bool _reportedFailure;

        public readonly RTHandle FirstHitDistance;
        public readonly RTHandle Diffuse;
        public readonly RTHandle Specular;

        public static bool IsAvailable()
        {
            if (_pluginMissing || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 ||
                !SystemInfo.IsFormatSupported(GraphicsFormat.A2B10G10R10_UNormPack32, GraphicsFormatUsage.LoadStore))
                return false;

            try
            {
                if (_renderEvent == IntPtr.Zero)
                    _renderEvent = GetReblurEvent();
                return _renderEvent != IntPtr.Zero;
            }
            catch (DllNotFoundException)
            {
                _pluginMissing = true;
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                _pluginMissing = true;
                return false;
            }
        }

        public ReblurFrameResources(int width, int height)
        {
            const GraphicsFormat signal = GraphicsFormat.R16G16B16A16_SFloat;
            _motion = Allocate(width, height, signal, "REBLUR Motion");
            _depth = Allocate(width, height, GraphicsFormat.R32_SFloat, "REBLUR View Z");
            _normal = Allocate(width, height, GraphicsFormat.A2B10G10R10_UNormPack32, "REBLUR Normal Roughness");
            _diffuseInput = Allocate(width, height, signal, "REBLUR Diffuse Input");
            _specularInput = Allocate(width, height, signal, "REBLUR Specular Input");
            _diffuseOutput = Allocate(width, height, signal, "REBLUR Diffuse Output");
            _specularOutput = Allocate(width, height, signal, "REBLUR Specular Output");
            FirstHitDistance = Allocate(width, height, GraphicsFormat.R16G16_SFloat, "REBLUR First Hit Distance");
            Diffuse = Allocate(width, height, signal, "REBLUR Resolved Diffuse");
            Specular = Allocate(width, height, signal, "REBLUR Resolved Specular");
            _context = CreateReblurContext();
            _frame = new Frame
            {
                Motion = _motion.rt.GetNativeTexturePtr(),
                Depth = _depth.rt.GetNativeTexturePtr(),
                Normal = _normal.rt.GetNativeTexturePtr(),
                DiffuseInput = _diffuseInput.rt.GetNativeTexturePtr(),
                SpecularInput = _specularInput.rt.GetNativeTexturePtr(),
                DiffuseOutput = _diffuseOutput.rt.GetNativeTexturePtr(),
                SpecularOutput = _specularOutput.rt.GetNativeTexturePtr(),
                Width = (uint)width,
                Height = (uint)height
            };
        }

        public bool CanDispatch()
        {
            int status = GetReblurStatus(_context);
            if (status >= 0)
                return true;
            if (!_reportedFailure)
            {
                Debug.LogWarning($"LucentPath REBLUR dispatch failed ({status}). Using Native Full Rate.");
                _reportedFailure = true;
            }
            return false;
        }

        public void Prepare(CommandBuffer cmd, CameraState state, ComputeKernel prepare, Matrix4x4 projection,
            Matrix4x4 view, bool reset, int groupsX, int groupsY)
        {
            var compute = prepare.Compute;
            var kernel = prepare.Kernel;
            cmd.BeginSample(_marker);
            cmd.SetComputeTextureParam(compute, kernel, PipelineShaderProperties.Guide0Property, state.SurfaceSignal.Guide0.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PipelineShaderProperties.Guide1Property, state.SurfaceSignal.Guide1.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PipelineShaderProperties.Guide2Property, state.SurfaceSignal.Guide2.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PipelineShaderProperties.PrimaryRoughnessProperty, state.PrimaryRoughness.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PipelineShaderProperties.FrameSurfaceSignalSumProperty, state.FrameSurfaceSignalSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, PipelineShaderProperties.FrameReflectionSignalSumProperty, state.FrameReflectionSignalSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurFrameShadow", state.FrameShadowSum.nameID);
            cmd.SetComputeTextureParam(compute, kernel, _firstHitProperty, FirstHitDistance.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurMotion", _motion.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurViewDepth", _depth.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurNormalRoughness", _normal.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurDiffuseInput", _diffuseInput.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurSpecularInput", _specularInput.nameID);
            DXRKernelLibrary.DispatchCompute(cmd, prepare, groupsX, groupsY);

            if (GetReblurStatus(_context) == 0)
            {
                cmd.CopyTexture(_diffuseInput.nameID, _diffuseOutput.nameID);
                cmd.CopyTexture(_specularInput.nameID, _specularOutput.nameID);
            }

            _frame.Projection = projection;
            _frame.PreviousProjection = reset ? projection : state.LastNonJitteredGpuProjection;
            _frame.View = view;
            _frame.PreviousView = reset ? view : state.LastViewMatrix;
            _frame.Reset = reset ? 1u : 0u;
            cmd.IssuePluginEventAndData(_renderEvent, EvaluateEvent, CreateReblurRequest(_context, in _frame));
            cmd.EndSample(_marker);
        }

        public void Resolve(CommandBuffer cmd, ComputeKernel resolve, RTHandle nativeDiffuse, RTHandle nativeSpecular, int groupsX, int groupsY)
        {
            var compute = resolve.Compute;
            var kernel = resolve.Kernel;
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurDepthInput", _depth.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurDiffuseOutput", _diffuseOutput.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurSpecularOutput", _specularOutput.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurNativeDiffuse", nativeDiffuse.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurNativeSpecular", nativeSpecular.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurResolvedDiffuse", Diffuse.nameID);
            cmd.SetComputeTextureParam(compute, kernel, "_ReblurResolvedSpecular", Specular.nameID);
            DXRKernelLibrary.DispatchCompute(cmd, resolve, groupsX, groupsY);
        }

        public static RTHandle Allocate(int width, int height, GraphicsFormat format, string name)
        {
            var desc = new RenderTextureDescriptor(width, height, format, 0) { enableRandomWrite = true, msaaSamples = 1 };
            return DXRCameraResourceCache.CreateCameraTexture(desc, name, FilterMode.Point);
        }

        public void Dispose()
        {
            ReleaseReblurContext(_context);
            _motion.Release();
            _depth.Release();
            _normal.Release();
            _diffuseInput.Release();
            _specularInput.Release();
            _diffuseOutput.Release();
            _specularOutput.Release();
            FirstHitDistance.Release();
            Diffuse.Release();
            Specular.Release();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Frame
        {
            public IntPtr Motion, Depth, Normal, DiffuseInput, SpecularInput, DiffuseOutput, SpecularOutput;
            public Matrix4x4 Projection, PreviousProjection, View, PreviousView;
            public uint Width, Height, Reset;
        }

        [DllImport(Plugin, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr GetReblurEvent();

        [DllImport(Plugin, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CreateReblurContext();

        [DllImport(Plugin, CallingConvention = CallingConvention.Cdecl)]
        private static extern int GetReblurStatus(IntPtr context);

        [DllImport(Plugin, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CreateReblurRequest(IntPtr context, in Frame frame);

        [DllImport(Plugin, CallingConvention = CallingConvention.Cdecl)]
        private static extern void ReleaseReblurContext(IntPtr context);
    }
}
