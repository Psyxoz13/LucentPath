using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Rendering
{
    [Serializable, VolumeComponentMenu("LucentPath/Light Paths")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class LucentLightPathsVolume : VolumeComponent
    {
        [Tooltip("Bounce budget for primary diffuse and glossy surfaces.")]
        public LucentSteppedIntParameter SurfaceBounces = new(2, 1, 16);

        [Tooltip("Bounce budget for mirror and conductor paths, including the reflection-guide chain.")]
        public LucentSteppedIntParameter ReflectionBounces = new(3, 1, 16);

        [Tooltip("Bounce budget for primary transmissive surfaces.")]
        public LucentSteppedIntParameter TransmissionBounces = new(4, 1, 16);

        public override void Override(VolumeComponent state, float interpFactor)
        {
            if (interpFactor >= .5f)
                base.Override(state, 1f);
        }
    }

    [Serializable]
    public sealed class LucentSteppedIntParameter : LucentClampedBudgetParameter
    {
        internal bool HasOverride => overrideState;

        public LucentSteppedIntParameter(int value, int min, int max) : base(value, min, max)
        {
        }

        public override void Interp(int from, int to, float t)
        {
            value = to;
        }

        internal int Resolve(int baseline) => HasOverride ? value : Mathf.Max(Min, baseline);
    }
}
