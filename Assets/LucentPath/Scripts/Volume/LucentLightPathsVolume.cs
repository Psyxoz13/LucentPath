using System;
using LucentPath.Rendering.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    [Serializable, VolumeComponentMenu("LucentPath/Light Paths")]
    [SupportedOnRenderPipeline(typeof(LucentPathPipelineAsset))]
    public sealed class LucentLightPathsVolume : VolumeComponent
    {
        [Tooltip("Bounce budget for primary diffuse and glossy surfaces.")]
        public LucentSteppedIntParameter SurfaceBounces = new(3, 1, 16);

        [Tooltip("Bounce budget for mirror and conductor paths, including the reflection-guide chain.")]
        public LucentSteppedIntParameter ReflectionBounces = new(4, 1, 16);

        [Tooltip("Bounce budget for primary transmissive surfaces.")]
        public LucentSteppedIntParameter TransmissionBounces = new(4, 1, 16);

        [Tooltip("First eligible scattering vertex. The first camera hit is 1. Set at or above the path budget to disable roulette.")]
        public LucentSteppedIntParameter RussianRouletteStart = new(1, 1, 17);

        [Tooltip("After Next Hit always evaluates the next emitter or sky before stopping. Early Secondary can skip that ray from vertex 2 onward. Early Diffuse And Secondary also samples diffuse primary continuations probabilistically.")]
        public PathRouletteTimingParameter RouletteTiming = new(PathRouletteTiming.EarlySecondary);

        [Tooltip("Reduce continuation of diffuse reflections as travel distance increases. Luminance and depth roulette remain active when disabled.")]
        public BoolParameter DistanceRoulette = new(true);

        [Tooltip("Total path length from the camera in world units where the reduction begins.")]
        public MinFloatParameter DistanceRouletteNear = new(2f, 0f);

        [Tooltip("Length at full strength. Values at or below Near disable the reduction.")]
        public MinFloatParameter DistanceRouletteFar = new(10f, 0f);

        [Tooltip("Maximum relative reduction in survival probability. Higher values can increase noise.")]
        public ClampedFloatParameter DistanceRouletteStrength = new(.25f, 0f, .5f);

        public override void Override(VolumeComponent state, float interpFactor)
        {
            if (interpFactor >= .5f)
                base.Override(state, 1f);
        }
    }

    [Serializable]
    public sealed class PathRouletteTimingParameter : VolumeParameter<PathRouletteTiming>
    {
        public PathRouletteTimingParameter(PathRouletteTiming value) : base(value) { }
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
