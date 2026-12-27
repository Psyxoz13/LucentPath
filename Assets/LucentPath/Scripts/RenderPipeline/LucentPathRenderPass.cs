using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using LucentPath.Streamline;
using LucentPath.Rendering.Settings;
using System;

namespace LucentPath.Rendering
{
    internal sealed class LucentPathRenderPass : IDisposable
    {
        private readonly LucentPathRendererSettings _settings;
        private LucentPathRenderer _renderer;
        private bool _isUnsupportedLogged;

        private class PassData
        {
            public LucentPathRenderer Renderer;
            public Camera Camera;
            public DlssRenderPlan Plan;
            public bool RayReconstruction;
            public BufferHandle Simple, Complex, Delta, Keys;
            public SceneData Scene;
            public CullingResults CullingResults;
            public TextureHandle Target;
            public LucentCameraRenderSettings Settings;
            public bool IsPresentationCamera, IsTargetYFlipped;
        }

        private sealed class FrameGenPassData
        {
            public TextureHandle Overlay;
            public StreamlineFrameGenerationMode Mode;
            public int FrameIndex;
        }

        internal LucentPathRenderPass(LucentPathRendererSettings settings)
        {
            _settings = settings;
            if (_settings != null)
                _settings.OnValidated += ReleaseRenderer;
        }

        public bool Prepare()
        {
            if (_renderer != null)
                return true;
            if (_settings == null)
                return false;
            if (!LucentPathRenderer.IsSupported)
            {
                if (!_isUnsupportedLogged)
                {
                    Debug.LogError("LucentPath requires compute shaders, hardware ray tracing and inline ray tracing support.", _settings);
                    _isUnsupportedLogged = true;
                }
                return false;
            }

            _renderer = new LucentPathRenderer(_settings);
            LucentPathReflex.Attach(_settings);
            return true;
        }

        public void BeginFrame() => _renderer?.BeginFrame();

        public void EndFrame() => _renderer?.EndFrame();

        public bool IsFrameGenerationHosted => LucentPathFrameGeneration.IsHosted;

        public bool IsFrameGenerationActive => LucentPathFrameGeneration.IsActive(_settings?.StreamlineSettings);

        public void RecordFrameGenerationOutput(RenderGraph graph, TextureHandle overlay)
        {
            using var builder = graph.AddUnsafePass<FrameGenPassData>(
                "DLSS-G presentation", out var passData);
            passData.Overlay = overlay;
            passData.Mode = LucentPathFrameGeneration.GetMode(_settings?.StreamlineSettings);
            passData.FrameIndex = LucentPathReflex.CurrentFrameIndex;
            if (overlay.IsValid())
                builder.UseTexture(overlay, AccessFlags.Read);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (FrameGenPassData data, UnsafeGraphContext context) =>
            {
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                RTHandle overlayTarget = data.Overlay.IsValid() ? data.Overlay : null;
                var texture = overlayTarget?.rt;
                LucentPathStreamlineNative.IssueFrameGenPresent(cmd, data.FrameIndex, data.Mode,
                    texture != null ? texture.GetNativeTexturePtr() : IntPtr.Zero);
            });
        }

        public void Dispose()
        {
            if (_settings != null)
                _settings.OnValidated -= ReleaseRenderer;
            ReleaseRenderer();
        }

        private void ReleaseRenderer()
        {
            _renderer?.Dispose();
            _renderer = null;
        }

        public static void RecordHudless(CommandBuffer cmd) =>
            LucentPathStreamlineNative.IssueFrameGenHudless(cmd, Math.Max(0, LucentPathReflex.CurrentFrameIndex));

        private sealed class SceneData
        {
            public LucentPathRenderer Renderer;
            public Camera Camera;
            public bool Motion;
        }

        private sealed class ClearKeysData
        {
            public BufferHandle Keys;
            public ComputeKernel Kernel;
            public int Capacity;
        }

        private SceneData RecordAsyncPreparation(RenderGraph graph, Camera camera, BufferHandle keys)
        {
            using (var clear = graph.AddComputePass<ClearKeysData>("LucentPath Clear Shadow Keys", out var pass))
            {
                pass.Keys = keys;
                pass.Kernel = _renderer.ShadowClear;
                pass.Capacity = _renderer.CacheCapacity;
                clear.UseBuffer(keys, AccessFlags.WriteAll);
                clear.EnableAsyncCompute(true);
                clear.SetRenderFunc(static (ClearKeysData data, ComputeGraphContext ctx) =>
                {
                    var kernel = data.Kernel;
                    ctx.cmd.SetComputeBufferParam(kernel.Compute, kernel.Kernel, PipelineShaderProperties.MaterialCacheProperty, data.Keys);
                    ctx.cmd.SetComputeIntParam(kernel.Compute, PipelineShaderProperties.MaterialCacheCapacityProperty, data.Capacity);
                    ctx.cmd.DispatchCompute(kernel.Compute, kernel.Kernel, Mathf.Min(65535, (data.Capacity - 1) / 256 + 1), 1, 1);
                });
            }

            using var scene = graph.AddUnsafePass<SceneData>("LucentPath Prepare RTAS", out var sceneData);
            sceneData.Renderer = _renderer;
            sceneData.Camera = camera;
            scene.AllowPassCulling(false);
            scene.AllowGlobalStateModification(true);
            scene.SetRenderFunc(static (SceneData data, UnsafeGraphContext ctx) =>
                data.Motion = data.Renderer.PrepareRtas(CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd), data.Camera));
            return sceneData;
        }

        public void RecordRenderGraph(RenderGraph graph, Camera camera, CullingResults culling, TextureHandle target,
            int width, int height, bool presentation, bool isTargetYFlipped)
        {
            var settings = _renderer.ResolveCameraSettings(camera, VolumeManager.instance.stack);
            var plan = _renderer.Plan(camera, width, height, settings, out bool rr);
            int pixels = checked(plan.InputWidth * plan.InputHeight);
            bool asyncKeys = _settings.PathTracingSettings.AsyncShadowKeys && SystemInfo.supportsAsyncCompute &&
                _renderer.ShadowClear.Compute != null && (Application.isPlaying || camera.cameraType != CameraType.Game);
            var keyDesc = new BufferDesc(_renderer.CacheCapacity, 4) { name = "LucentPath Shadow Keys" };
            var keys = asyncKeys ? graph.CreateBuffer(keyDesc) : BufferHandle.nullHandle;
            var scene = asyncKeys ? RecordAsyncPreparation(graph, camera, keys) : null;

            using var builder = graph.AddUnsafePass<PassData>("LucentPath", out var data);
            data.Renderer = _renderer;
            data.Camera = camera;
            data.CullingResults = culling;
            data.Target = target;
            data.Settings = settings;
            data.IsPresentationCamera = presentation;
            data.IsTargetYFlipped = isTargetYFlipped;
            data.Plan = plan;
            data.RayReconstruction = rr;
            data.Scene = scene;
            data.Simple = builder.CreateTransientBuffer(new BufferDesc(pixels, 4) { name = "LucentPath Simple Paths" });
            data.Complex = builder.CreateTransientBuffer(new BufferDesc(pixels, 4) { name = "LucentPath Complex Paths" });
            data.Delta = builder.CreateTransientBuffer(new BufferDesc(checked(pixels * DXRCameraResourceCache.DeltaReflectionRecordWordCount),
                4, GraphicsBuffer.Target.Raw) { name = "LucentPath Delta Hits" });
            data.Keys = asyncKeys ? keys : builder.CreateTransientBuffer(keyDesc);
            if (asyncKeys) builder.UseBuffer(keys, AccessFlags.ReadWrite);
            builder.UseTexture(target, AccessFlags.WriteAll);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
                data.Renderer.RenderCamera(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),
                    data.Camera, data.CullingResults, data.Target, data.IsTargetYFlipped, data.Settings,
                    data.IsPresentationCamera, data.Plan, data.RayReconstruction, new DXRPipelineResources.WavefrontScratch
                    {
                        SimplePathIndicesBuffer = data.Simple,
                        ComplexPathIndicesBuffer = data.Complex,
                        DeltaReflectionPrimaryHitsBuffer = data.Delta,
                        MaterialCache = data.Keys,
                        KeysCleared = data.Scene != null
                    }, data.Scene?.Motion));
        }
    }
}
