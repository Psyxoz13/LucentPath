using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace LucentPath.Rendering
{
    public sealed class LucentPathRenderPipeline : RenderPipeline
    {
        private readonly RenderGraph _graph = new("LucentPath");
        private readonly LucentPathRenderPass _pass;
        private readonly Material _display;
        private readonly Material _hdrDisplay;
        private readonly List<Camera> _request = new(1);
        private RTHandle _stackColor;
        private readonly HashSet<Camera> _overlays = new();
        private static readonly int _color = Shader.PropertyToID("_LucentDisplayColor");
        private static readonly int _ui = Shader.PropertyToID("_LucentDisplayUI");
        private static readonly int _hasUI = Shader.PropertyToID("_LucentDisplayHasUI");
        private static readonly int _parameters = Shader.PropertyToID("_LucentDisplayParams");

        internal LucentPathRenderPipeline(LucentPathPipelineAsset asset)
        {
            _pass = new LucentPathRenderPass(asset.Renderer);
            _display = CoreUtils.CreateEngineMaterial(asset.PresentationShader);
            _hdrDisplay = CoreUtils.CreateEngineMaterial(asset.PresentationShader);
            GraphicsSettings.useScriptableRenderPipelineBatching = true;
            GraphicsSettings.lightsUseLinearIntensity = QualitySettings.activeColorSpace == ColorSpace.Linear;
            GraphicsSettings.lightsUseColorTemperature = true;
            SupportedRenderingFeatures.active = new SupportedRenderingFeatures { rendersUIOverlay = true };
            RTHandles.Initialize(Mathf.Max(Screen.width, 1), Mathf.Max(Screen.height, 1));
            VolumeManager.instance.Initialize(asset.DefaultProfile);
        }

        protected override void Dispose(bool disposing)
        {
            _pass.Dispose();
            _graph.Cleanup();
            _stackColor?.Release();
            CoreUtils.Destroy(_display);
            CoreUtils.Destroy(_hdrDisplay);
            VolumeManager.instance.Deinitialize();
            SupportedRenderingFeatures.active = new SupportedRenderingFeatures();
            base.Dispose(disposing);
        }

        protected override bool IsRenderRequestSupported<T>(Camera camera, T data) => data is StandardRequest;

        protected override void ProcessRenderRequests<T>(ScriptableRenderContext context, Camera camera, T data)
        {
            if (data is not StandardRequest request || !request.destination)
                return;
            var target = request.destination;
            var old = camera.targetTexture;
            var active = RenderTexture.active;
            RenderTexture temp = null;
            try
            {
                if (target.dimension != TextureDimension.Tex2D || request.mipLevel != 0)
                {
                    var desc = target.descriptor;
                    desc.dimension = TextureDimension.Tex2D;
                    desc.volumeDepth = 1;
                    desc.width = Mathf.Max(1, desc.width >> request.mipLevel);
                    desc.height = Mathf.Max(1, desc.height >> request.mipLevel);
                    desc.useMipMap = false;
                    desc.mipCount = 1;
                    temp = RenderTexture.GetTemporary(desc);
                }
                camera.targetTexture = temp ? temp : target;
                _request.Add(camera);
                Render(context, _request);
                if (temp)
                {
                    int element = request.slice;
                    if (target.dimension == TextureDimension.Cube || target.dimension == TextureDimension.CubeArray)
                        element = 6 * request.slice + (int)request.face;
                    Graphics.CopyTexture(temp, 0, 0, target, element, request.mipLevel);
                }
            }
            finally
            {
                _request.Clear();
                camera.targetTexture = old;
                RenderTexture.active = active;
                if (temp) RenderTexture.ReleaseTemporary(temp);
            }
        }

        protected override void Render(ScriptableRenderContext context, List<Camera> cameras)
        {
            _overlays.Clear();
            if (cameras.Count > 1)
                cameras.Sort(static (a, b) => a.depth.CompareTo(b.depth));
            foreach (var camera in cameras)
                if (camera.TryGetComponent<LucentPathCamera>(out var options) && options.isActiveAndEnabled && options.Overlays != null)
                    foreach (var overlay in options.Overlays)
                        if (overlay && overlay != camera && overlay.isActiveAndEnabled)
                            _overlays.Add(overlay);

            Camera last = null;
            foreach (var camera in cameras)
                if (camera.cameraType == CameraType.Game && !camera.targetTexture && !_overlays.Contains(camera))
                    last = camera;
            SupportedRenderingFeatures.active.rendersUIOverlay = cameras.Count != 0;
            BeginContextRendering(context, cameras);
            try
            {
                _pass.BeginFrame();
                foreach (var camera in cameras)
                {
                    if (_overlays.Contains(camera)) continue;
                    camera.TryGetComponent<LucentPathCamera>(out var options);
                    var overlays = options && options.isActiveAndEnabled ? options.Overlays : null;
                    int end = -1;
                    if (overlays != null)
                        for (int i = 0; i < overlays.Length; ++i)
                            if (overlays[i] && overlays[i] != camera && _overlays.Contains(overlays[i])) end = i;
                    RenderCamera(context, camera, camera, end < 0, camera == last);
                    for (int i = 0; i <= end; ++i)
                        if (overlays[i] && overlays[i] != camera && _overlays.Contains(overlays[i]))
                            RenderCamera(context, overlays[i], camera, i == end, camera == last);
                }
            }
            finally
            {
                _graph.EndFrame();
                _pass.EndFrame();
                EndContextRendering(context, cameras);
            }
        }

        private void RenderCamera(ScriptableRenderContext context, Camera camera, Camera output, bool resolve, bool last)
        {
            if (output.pixelWidth < 1 || output.pixelHeight < 1) return;
            BeginCameraRendering(context, camera);
            var cmd = CommandBufferPool.Get();
            try
            {
                camera.TryGetComponent<LucentPathCamera>(out var options);
                if (options && !options.isActiveAndEnabled) options = null;
                var target = output.targetTexture;
                var depthOnly = target && target.format == RenderTextureFormat.Depth;
                var trace = !depthOnly && (!options || !options.DisplayOnly) &&
                    (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView) && _pass.Prepare();
                if (trace)
                    camera.depthTextureMode |= DepthTextureMode.MotionVectors | DepthTextureMode.Depth;
#if UNITY_EDITOR
                if (camera.cameraType == CameraType.SceneView)
                    ScriptableRenderContext.EmitWorldGeometryForSceneView(camera);
#endif
                if (camera.cameraType == CameraType.Preview || camera.cameraType == CameraType.Reflection)
                    ScriptableRenderContext.EmitGeometryForCamera(camera);

                var trigger = options && options.VolumeTrigger ? options.VolumeTrigger : camera.transform;
                VolumeManager.instance.Update(trigger, options ? options.VolumeLayerMask : (LayerMask)1);
                var culling = default(CullingResults);
                if (trace)
                {
                    if (!camera.TryGetCullingParameters(out var parameters)) return;
                    parameters.cullingOptions &= ~(CullingOptions.ShadowCasters | CullingOptions.NeedsReflectionProbes);
                    parameters.cullingOptions |= CullingOptions.DisablePerObjectCulling | CullingOptions.NeedsLighting;
                    culling = context.Cull(ref parameters);
                }
                context.SetupCameraProperties(camera);
                if (depthOnly)
                {
                    cmd.SetRenderTarget(target);
                    cmd.ClearRenderTarget(RTClearFlags.DepthStencil, Color.clear, 1f, 0);
                }
                else
                {
                    RTHandles.SetReferenceSize(output.pixelWidth, output.pixelHeight);
                    var rg = new RenderGraphParameters
                    {
                        executionId = camera.GetEntityId(),
                        generateDebugData = camera.cameraType != CameraType.Preview && !camera.isProcessingRenderRequest,
                        commandBuffer = cmd,
                        scriptableRenderContext = context,
                        currentFrameIndex = Time.frameCount,
                        renderTextureUVOriginStrategy = RenderTextureUVOriginStrategy.BottomLeft
                    };
                    try
                    {
                        _graph.BeginRecording(rg);
                        Record(camera, output, resolve, last, trace, culling, !options || options.AllowHdrOutput);
                        _graph.EndRecordingAndExecute();
                    }
                    catch (System.Exception exception)
                    {
                        if (_graph.ResetGraphAndLogException(exception)) throw;
                    }
                }
                context.ExecuteCommandBuffer(cmd);
                context.Submit();
            }
            finally
            {
                CommandBufferPool.Release(cmd);
                EndCameraRendering(context, camera);
            }
        }

        private static GraphicsFormat GetColorFormat(bool hdr)
        {
            if (!hdr) return SystemInfo.GetGraphicsFormat(DefaultFormat.LDR);
            return SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.Blend)
                ? GraphicsFormat.B10G11R11_UFloatPack32 : SystemInfo.GetGraphicsFormat(DefaultFormat.HDR);
        }

        private sealed class ClearData
        {
            public Color Background;
        }

        private sealed class OutputData
        {
            public TextureHandle Color, Depth, Overlay, OverlayDepth;
            public RendererListHandle Pre, Post, Wire, UI, LowLevel;
            public Camera Camera;
            public Material Material;
            public bool Resolve, Direct, Gizmos, DrawUI, Hdr, FrameGeneration;
            public Vector4 Parameters;
        }

        private void Record(Camera camera, Camera output, bool resolve, bool last, bool trace, CullingResults culling, bool allowHdr)
        {
            int width = output.pixelWidth, height = output.pixelHeight;
            var target = output.targetTexture;
            var hdr = allowHdr && output.allowHDR && !target && output.cameraType == CameraType.Game && HDROutputSettings.main.active;
            var ui = resolve && last && SupportedRenderingFeatures.active.rendersUIOverlay;
            var presentation = last && resolve && camera == output && !hdr && trace;
            var hosted = resolve && last && trace && _pass.IsFrameGenerationHosted;
            var fg = hosted && presentation && _pass.IsFrameGenerationActive;
            var format = target ? target.graphicsFormat : GetColorFormat(output.allowHDR);
            var gizmos = false;
#if UNITY_EDITOR
            gizmos = UnityEditor.Handles.ShouldRenderGizmos();
#endif
            bool flip = SystemInfo.graphicsUVStartsAtTop && !target && camera.cameraType != CameraType.SceneView && camera.cameraType != CameraType.Preview;
            bool direct = trace && resolve && camera == output && camera.cameraType == CameraType.Game &&
                !hdr && !gizmos && camera.rect == new Rect(0, 0, 1, 1) &&
                (!target || (target.dimension == TextureDimension.Tex2D && target.width == width && target.height == height));
            TextureHandle color;
            if (direct)
            {
                RenderTargetIdentifier destination = target ? new RenderTargetIdentifier(target) : BuiltinRenderTextureType.CameraTarget;
                color = _graph.ImportBackbuffer(destination, new RenderTargetInfo
                {
                    width = width, height = height, volumeDepth = 1,
                    msaaSamples = target ? target.antiAliasing : Screen.currentBackbufferMSAASamples,
                    format = target ? target.graphicsFormat : SystemInfo.GetGraphicsFormat(DefaultFormat.LDR)
                });
            }
            else if (camera != output || !resolve)
            {
                if (_stackColor == null || _stackColor.rt.width != width || _stackColor.rt.height != height ||
                    _stackColor.rt.graphicsFormat != format)
                {
                    _stackColor?.Release();
                    _stackColor = RTHandles.Alloc(width, height, colorFormat: format, filterMode: FilterMode.Bilinear,
                        name: "LucentPath Camera Stack");
                }
                color = _graph.ImportTexture(_stackColor);
            }
            else
                color = _graph.CreateTexture(new TextureDesc(width, height)
                {
                    name = "LucentPath Camera Color", format = format, filterMode = FilterMode.Bilinear
                });
            if (!trace && camera == output)
            {
                using var clear = _graph.AddRasterRenderPass<ClearData>("LucentPath Clear", out var data);
                data.Background = camera.backgroundColor.linear;
                clear.SetRenderAttachment(color, 0, AccessFlags.WriteAll);
                clear.SetRenderFunc(static (ClearData data, RasterGraphContext ctx) =>
                    ctx.cmd.ClearRenderTarget(RTClearFlags.Color, data.Background, 1f, 0));
            }
            if (trace)
                _pass.RecordRenderGraph(_graph, camera, culling, color, width, height, presentation, !(direct && flip));
            if (direct && !ui && !hosted) return;

            var overlay = TextureHandle.nullHandle;
            using (var builder = _graph.AddUnsafePass<OutputData>("LucentPath Presentation", out var data))
            {
                data.Camera = output;
                data.Resolve = resolve;
                data.Direct = direct;
                data.Color = color;
                data.DrawUI = ui;
                data.Gizmos = gizmos;
                data.FrameGeneration = fg;
                data.Hdr = hdr;
                data.Material = hdr ? _hdrDisplay : _display;
                data.Parameters = new Vector4(flip ? -1 : 1, flip ? 1 : 0, 0, 0);
                if (hdr)
                {
                    var screen = HDROutputSettings.main;
                    data.Parameters.z = screen.paperWhiteNits;
                    data.Parameters.w = screen.maxToneMapLuminance;
                    HDROutputUtils.ConfigureHDROutput(_hdrDisplay, screen.displayColorGamut,
                        HDROutputUtils.Operation.ColorConversion | HDROutputUtils.Operation.ColorEncoding);
                }
                builder.UseTexture(color, gizmos || direct ? AccessFlags.ReadWrite : AccessFlags.Read);
                if (gizmos)
                {
                    data.Depth = _graph.CreateTexture(new TextureDesc(width, height)
                    {
                        name = "LucentPath Gizmo Depth", format = CoreUtils.GetDefaultDepthStencilFormat()
                    });
                    builder.UseTexture(data.Depth, AccessFlags.WriteAll);
                    data.Pre = _graph.CreateGizmoRendererList(camera, GizmoSubset.PreImageEffects);
                    data.Post = _graph.CreateGizmoRendererList(camera, GizmoSubset.PostImageEffects);
                    builder.UseRendererList(data.Pre);
                    builder.UseRendererList(data.Post);
                }
                if (camera.cameraType == CameraType.SceneView)
                {
                    data.Wire = _graph.CreateWireOverlayRendererList(camera);
                    builder.UseRendererList(data.Wire);
                }
                if (ui)
                {
                    data.UI = _graph.CreateUIOverlayRendererList(camera, UISubset.UIToolkit_UGUI);
                    data.LowLevel = _graph.CreateUIOverlayRendererList(camera, UISubset.LowLevel);
                    builder.UseRendererList(data.UI);
                    builder.UseRendererList(data.LowLevel);
                }
                data.Overlay = TextureHandle.nullHandle;
                if ((hdr || fg) && ui)
                {
                    overlay = _graph.CreateTexture(new TextureDesc(Screen.width, Screen.height)
                    {
                        name = "LucentPath UI", format = GraphicsFormat.R8G8B8A8_SRGB
                    });
                    data.Overlay = overlay;
                    data.OverlayDepth = _graph.CreateTexture(new TextureDesc(Screen.width, Screen.height)
                    {
                        name = "LucentPath UI Depth", format = CoreUtils.GetDefaultDepthStencilFormat()
                    });
                    builder.UseTexture(overlay, AccessFlags.WriteAll);
                    builder.UseTexture(data.OverlayDepth, AccessFlags.WriteAll);
                }
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (OutputData data, UnsafeGraphContext ctx) =>
                    Present(data, CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd)));
            }
            if (hosted) _pass.RecordFrameGenerationOutput(_graph, fg ? overlay : TextureHandle.nullHandle);
        }

        private static void Present(OutputData data, CommandBuffer cmd)
        {
            RTHandle color = data.Color;
            if (data.Gizmos)
            {
                RTHandle depth = data.Depth;
                cmd.SetRenderTarget(color.nameID, depth.nameID);
                cmd.ClearRenderTarget(RTClearFlags.DepthStencil, Color.clear, 1f, 0);
                cmd.DrawRendererList(data.Pre);
            }
            if (!data.Resolve) return;
            var camera = data.Camera;
            RenderTargetIdentifier target = camera.targetTexture
                ? new RenderTargetIdentifier(camera.targetTexture) : BuiltinRenderTextureType.CameraTarget;
            if (data.Overlay.IsValid())
            {
                RTHandle overlay = data.Overlay;
                RTHandle depth = data.OverlayDepth;
                cmd.SetRenderTarget(overlay.nameID, depth.nameID);
                cmd.ClearRenderTarget(RTClearFlags.All, Color.clear, 1f, 0);
                cmd.DrawRendererList(data.UI);
                cmd.DrawRendererList(data.LowLevel);
                if (data.Hdr) cmd.SetGlobalTexture(_ui, overlay.nameID);
            }
            else if (data.Hdr)
                cmd.SetGlobalTexture(_ui, Texture2D.blackTexture);
            cmd.SetRenderTarget(target);
            cmd.SetViewport(camera.pixelRect);
            if (data.Hdr) cmd.SetGlobalFloat(_hasUI, data.DrawUI ? 1f : 0f);
            if (!data.Direct)
            {
                cmd.SetGlobalTexture(_color, color.nameID);
                cmd.SetGlobalVector(_parameters, data.Parameters);
                cmd.DrawProcedural(Matrix4x4.identity, data.Material, 0, MeshTopology.Triangles, 3);
            }
            if (data.FrameGeneration) LucentPathRenderPass.RecordHudless(cmd);
            if (data.DrawUI && !data.Hdr)
            {
                cmd.DrawRendererList(data.UI);
                cmd.DrawRendererList(data.LowLevel);
            }
            if (camera.cameraType == CameraType.SceneView) cmd.DrawRendererList(data.Wire);
            if (data.Gizmos) cmd.DrawRendererList(data.Post);
        }
    }
}
