using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal.Internal;

namespace UnityEngine.Rendering.Universal
{
    public abstract class LucentPathUrpRendererData : ScriptableRendererData
    {
        protected sealed override ScriptableRenderer Create() => new LucentPathUrpRenderer(this, CreateCameraPass());

        protected abstract LucentPathUrpCameraPass CreateCameraPass();
    }

    public abstract class LucentPathUrpCameraPass : ScriptableRenderPass, IDisposable
    {
        public abstract void BeginFrame();
        public abstract void EndFrame();
        public abstract bool Prepare();
        public abstract bool IsFrameGenerationHosted { get; }
        public abstract bool IsFrameGenerationActive { get; }
        public abstract void RecordFrameGenerationOutput(RenderGraph graph, TextureHandle overlay, bool hudless);
        protected static bool IsFrameGenerationCamera(UniversalCameraData camera) =>
            camera.camera.cameraType == CameraType.Game && camera.targetTexture == null &&
            camera.isLastBaseCamera && camera.resolveFinalTarget && !camera.isHDROutputActive &&
            camera.renderType == CameraRenderType.Base;
        public abstract void Dispose();
    }

    public sealed class LucentPathUrpRenderer : ScriptableRenderer
    {
        private readonly LucentPathUrpCameraPass _cameraPass;
        private readonly FinalBlitPass _finalBlit;
        private readonly DrawScreenSpaceUIPass _overlayUI;
        private readonly Material _blitMaterial;
        private readonly Material _hdrBlitMaterial;
        private readonly Material _uiCompositeMaterial;
        private RTHandle _colorTarget;
        private RTHandle _depthTarget;
        private RTHandle _stackColor;
        private RTHandle _stackDepth;

        internal LucentPathUrpRenderer(LucentPathUrpRendererData data, LucentPathUrpCameraPass cameraPass) : base(data)
        {
            _cameraPass = cameraPass;
            var shaders = GraphicsSettings.GetRenderPipelineSettings<UniversalRenderPipelineRuntimeShaders>();
            _blitMaterial = CoreUtils.CreateEngineMaterial(shaders.coreBlitPS);
            _hdrBlitMaterial = CoreUtils.CreateEngineMaterial(shaders.blitHDROverlay);
            _uiCompositeMaterial = CoreUtils.CreateEngineMaterial(shaders.uiBackdropFilterCompositePS);
            _finalBlit = new FinalBlitPass(RenderPassEvent.AfterRendering, _blitMaterial, _hdrBlitMaterial);
            _overlayUI = new DrawScreenSpaceUIPass(RenderPassEvent.AfterRendering, _uiCompositeMaterial, _hdrBlitMaterial);
            RenderPipelineManager.beginContextRendering += BeginContext;
            RenderPipelineManager.endContextRendering += EndContext;
        }

        public override int SupportedCameraStackingTypes() =>
            (1 << (int)CameraRenderType.Base) | (1 << (int)CameraRenderType.Overlay);

        public override void OnBeginRenderGraphFrame()
        {
            frameData.Get<UniversalResourceData>().InitFrame();
        }

        public override void OnEndRenderGraphFrame()
        {
            frameData.Get<UniversalResourceData>().EndFrame();
        }

        internal override void OnRecordRenderGraph(RenderGraph graph, ScriptableRenderContext context)
        {
            var camera = frameData.Get<UniversalCameraData>();
            var resources = frameData.Get<UniversalResourceData>();
            camera.requiresDepthTexture = false;
            camera.requiresOpaqueTexture = false;

            var depthOnly = camera.targetTexture != null && camera.targetTexture.format == RenderTextureFormat.Depth;
            ImportOutput(graph, camera, resources, depthOnly);
            if (depthOnly)
            {
                resources.SwitchActiveTexturesToBackbuffer();
                RecordClear(graph, TextureHandle.nullHandle, resources.backBufferDepth, camera.backgroundColor, RTClearFlags.DepthStencil);
                return;
            }

            ReportDisplayTargetMSAA(camera, true);
            CreateCameraTargets(graph, camera, resources);
            DebugHandler?.Setup(graph, camera.isPreviewCamera);
            SetupRenderGraphDefaultCameraProperties(graph, resources.activeColorTexture);

            var drawPath = (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView) &&
                _cameraPass.Prepare();
            RecordClear(graph, resources.cameraColor, resources.cameraDepth, camera.backgroundColor,
                drawPath ? RTClearFlags.DepthStencil : RTClearFlags.All);

            RecordCustomRenderGraphPassesInEventRange(graph, RenderPassEvent.BeforeRendering, RenderPassEvent.BeforeRenderingPostProcessing);
            if (drawPath)
            {
                camera.camera.depthTextureMode |= DepthTextureMode.MotionVectors | DepthTextureMode.Depth;
                _cameraPass.RecordRenderGraph(graph, frameData);
            }

            DrawRenderGraphGizmos(graph, frameData, resources.cameraColor, resources.cameraDepth, GizmoSubset.PreImageEffects);

            RecordCustomRenderGraphPassesInEventRange(graph, RenderPassEvent.BeforeRenderingPostProcessing, RenderPassEvent.AfterRendering);
            bool hostOutput = _cameraPass.IsFrameGenerationHosted && camera.camera.cameraType == CameraType.Game &&
                camera.targetTexture == null && camera.isLastBaseCamera && camera.resolveFinalTarget;
            bool frameGeneration = hostOutput && _cameraPass.IsFrameGenerationActive && !camera.isHDROutputActive &&
                camera.renderType == CameraRenderType.Base;
            TextureHandle frameGenOverlay = TextureHandle.nullHandle;
            if (camera.resolveFinalTarget)
            {
                _overlayUI.Setup(camera);
                if (camera.isHDROutputActive && camera.rendersOverlayUI)
                {
                    var descriptor = new TextureDesc(camera.cameraTargetDescriptor);
                    DrawScreenSpaceUIPass.ConfigureOffscreenUITextureDesc(ref descriptor, camera);
                    resources.overlayUITexture = graph.CreateTexture(descriptor);
                    _overlayUI.RenderOffscreen(graph, frameData, camera.cameraTargetDescriptor.depthStencilFormat, resources.overlayUITexture);
                }

                var compositeUI = _overlayUI.RequiresComposition() && !camera.isHDROutputActive;
                if (compositeUI)
                    _overlayUI.BlitCameraColorToOverlayCompositeBuffer(graph, resources, camera.pixelRect, camera.cameraTargetDescriptor.depthStencilFormat);

                _finalBlit.RecordRenderGraph(graph, frameData);
                if (frameGeneration)
                {
                    _cameraPass.RecordFrameGenerationOutput(graph, TextureHandle.nullHandle, true);
                    if (camera.rendersOverlayUI)
                    {
                        var descriptor = new TextureDesc(camera.cameraTargetDescriptor);
                        DrawScreenSpaceUIPass.ConfigureOffscreenUITextureDesc(ref descriptor, camera);
                        frameGenOverlay = graph.CreateTexture(descriptor);
                        _overlayUI.RenderOffscreen(graph, frameData, camera.cameraTargetDescriptor.depthStencilFormat, frameGenOverlay);
                    }
                }

                if (camera.rendersOverlayUI && camera.isLastBaseCamera && !camera.isHDROutputActive)
                {
                    var color = resources.backBufferColor;
                    var depth = resources.backBufferDepth;
                    if (compositeUI)
                        _overlayUI.RenderOverlayUIToolkitAndUGUIComposite(graph, frameData, color);
                    else
                        _overlayUI.RenderOverlayUIToolkitAndUGUI(graph, frameData, color, depth);
                    _overlayUI.RenderOverlayIMGUI(graph, frameData, color, depth);
                }
            }

            RecordCustomRenderGraphPasses(graph, RenderPassEvent.AfterRendering);
            DrawRenderGraphWireOverlay(graph, frameData, resources.activeColorTexture);
            DrawRenderGraphGizmos(graph, frameData, resources.activeColorTexture, resources.activeDepthTexture, GizmoSubset.PostImageEffects);
            if (hostOutput)
                _cameraPass.RecordFrameGenerationOutput(graph, frameGenOverlay, false);
        }

        private void ImportOutput(RenderGraph graph, UniversalCameraData camera, UniversalResourceData resources, bool depthOnly)
        {
            RenderTargetIdentifier color = BuiltinRenderTextureType.CameraTarget;
            RenderTargetIdentifier depth = BuiltinRenderTextureType.Depth;
            if (camera.targetTexture != null)
                color = depth = new RenderTargetIdentifier(camera.targetTexture);

#if ENABLE_VR && ENABLE_XR_MODULE
            if (camera.xr.enabled)
                color = depth = camera.xr.renderTarget;
#endif

            SetTarget(ref _colorTarget, color, "LucentPath Output Color");
            SetTarget(ref _depthTarget, depth, "LucentPath Output Depth");
            var importParams = new ImportResourceParams { textureUVOrigin = RenderingUtils.GetBackBufferUVOrientation(camera) };
            if (!depthOnly)
                resources.backBufferColor = graph.ImportTexture(_colorTarget, camera.backbufferColor, importParams);
            importParams.clearOnFirstUse = true;
            resources.backBufferDepth = graph.ImportTexture(_depthTarget, camera.backbufferDepth, importParams);
        }

        private static void SetTarget(ref RTHandle handle, RenderTargetIdentifier target, string name)
        {
            if (handle == null)
                handle = RTHandles.Alloc(target, name);
            else if (handle.nameID != target)
                RTHandleStaticHelpers.SetRTHandleUserManagedWrapper(ref handle, target);
        }

        private void CreateCameraTargets(RenderGraph graph, UniversalCameraData camera, UniversalResourceData resources)
        {
            var descriptor = camera.cameraTargetDescriptor;
            descriptor.msaaSamples = 1;
            descriptor.bindMS = false;
            descriptor.useMipMap = false;
            descriptor.autoGenerateMips = false;
            descriptor.depthStencilFormat = GraphicsFormat.None;
            var depthDescriptor = descriptor;
            depthDescriptor.graphicsFormat = GraphicsFormat.None;
            depthDescriptor.depthStencilFormat = camera.cameraTargetDescriptor.depthStencilFormat;
            if (depthDescriptor.depthStencilFormat == GraphicsFormat.None)
                depthDescriptor.depthStencilFormat = CoreUtils.GetDefaultDepthStencilFormat();

            if (camera.renderType == CameraRenderType.Base && camera.resolveFinalTarget)
            {
                resources.cameraColor = graph.CreateTexture(new TextureDesc(descriptor) { name = "LucentPath Camera Color" });
                resources.cameraDepth = graph.CreateTexture(new TextureDesc(depthDescriptor) { name = "LucentPath Camera Depth" });
            }
            else
            {
                RenderingUtils.ReAllocateHandleIfNeeded(ref _stackColor, descriptor, FilterMode.Bilinear, name: "LucentPath Stack Color");
                RenderingUtils.ReAllocateHandleIfNeeded(ref _stackDepth, depthDescriptor, name: "LucentPath Stack Depth");
                resources.cameraColor = graph.ImportTexture(_stackColor);
                resources.cameraDepth = graph.ImportTexture(_stackDepth);
            }

            resources.activeColorID = UniversalResourceData.ActiveID.Camera;
            resources.activeDepthID = UniversalResourceData.ActiveID.Camera;
        }

        private sealed class ClearData
        {
            public Color Color;
            public RTClearFlags Flags;
        }

        private static void RecordClear(RenderGraph graph, TextureHandle color, TextureHandle depth, Color background, RTClearFlags flags)
        {
            using var builder = graph.AddRasterRenderPass<ClearData>("LucentPath Clear", out var data);
            data.Color = background;
            data.Flags = flags;
            if ((flags & RTClearFlags.Color) != 0)
                builder.SetRenderAttachment(color, 0, AccessFlags.WriteAll);
            builder.SetRenderAttachmentDepth(depth, AccessFlags.WriteAll);
            builder.SetRenderFunc(static (ClearData data, RasterGraphContext ctx) => ctx.cmd.ClearRenderTarget(data.Flags, data.Color, 1f, 0));
        }

        private void BeginContext(ScriptableRenderContext _, List<Camera> __) => _cameraPass.BeginFrame();

        private void EndContext(ScriptableRenderContext _, List<Camera> __) => _cameraPass.EndFrame();

        protected override void Dispose(bool disposing)
        {
            RenderPipelineManager.beginContextRendering -= BeginContext;
            RenderPipelineManager.endContextRendering -= EndContext;
            _cameraPass.Dispose();
            _finalBlit.Dispose();
            _overlayUI.Dispose();
            CoreUtils.Destroy(_blitMaterial);
            CoreUtils.Destroy(_hdrBlitMaterial);
            CoreUtils.Destroy(_uiCompositeMaterial);
            _colorTarget?.Release();
            _depthTarget?.Release();
            _stackColor?.Release();
            _stackDepth?.Release();
            base.Dispose(disposing);
        }
    }
}
