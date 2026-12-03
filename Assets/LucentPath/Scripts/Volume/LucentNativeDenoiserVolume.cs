using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Rendering
{
    [Serializable, VolumeComponentMenu("LucentPath/Native Denoiser")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class LucentNativeDenoiserVolume : VolumeComponent
    {
        [Tooltip("Late spatial passes for the surface signal, after the fixed history feedback pass.")]
        public LucentSteppedIntParameter SurfaceLatePasses = new(4, 0, 4);

        [Tooltip("Late spatial passes for the reflection signal, after the fixed history feedback pass.")]
        public LucentSteppedIntParameter ReflectionLatePasses = new(4, 0, 4);

        [Tooltip("Late spatial passes for the transmission signal, after the fixed history feedback pass.")]
        public LucentSteppedIntParameter TransmissionLatePasses = new(4, 0, 4);

        public override void Override(VolumeComponent state, float interpFactor)
        {
            if (interpFactor >= .5f)
                base.Override(state, 1f);
        }
    }
}
