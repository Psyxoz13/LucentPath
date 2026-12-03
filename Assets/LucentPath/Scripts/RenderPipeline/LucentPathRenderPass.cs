using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Rendering
{
    public class LucentPathRenderPass : LucentPathUrpCameraPass
    {
        private readonly LucentPathRendererSettings _settings;
        private LucentPathRenderer _renderer;
        private bool _isUnsupportedLogged;

        private class PassData
        {
            public LucentPathRenderer Renderer;
            public UniversalCameraData CameraData;
            public CullingResults CullingResults;
            public TextureHandle Target;
            public LucentCameraRenderSettings Settings;
        }

        internal LucentPathRenderPass(LucentPathRendererSettings settings)
        {
            _settings = settings;
            profilingSampler = new ProfilingSampler("LucentPath");
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            if (_settings != null)
                _settings.OnValidated += ReleaseRenderer;
        }

        public override bool Prepare()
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
            return true;
        }

        public override void BeginFrame() => _renderer?.BeginFrame();

        public override void EndFrame() => _renderer?.EndFrame();

        public override void Dispose()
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

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var renderingData = frameData.Get<UniversalRenderingData>();

            using (var builder = renderGraph.AddUnsafePass<PassData>(passName, out PassData passData, profilingSampler))
            {
                passData.Renderer = _renderer;
                passData.CameraData = cameraData;
                passData.CullingResults = renderingData.cullResults;
                passData.Target = resourceData.activeColorTexture;
                passData.Settings = _renderer.ResolveCameraSettings(cameraData.camera, VolumeManager.instance.stack);

                builder.UseTexture(passData.Target, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) => ExecutePass(data, context));
            }
        }

        private static void ExecutePass(PassData data, UnsafeGraphContext context)
        {
            RTHandle target = data.Target;
            var descriptor = data.CameraData.cameraTargetDescriptor;

            data.Renderer.RenderCamera(
                CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),
                data.CameraData.camera,
                data.CullingResults,
                target,
                data.CameraData.IsHandleYFlipped(target),
                descriptor.width,
                descriptor.height,
                data.Settings);
        }
    }
}
