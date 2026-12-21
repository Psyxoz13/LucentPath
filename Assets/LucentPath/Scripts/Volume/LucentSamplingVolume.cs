using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Rendering
{
    [Serializable, VolumeComponentMenu("LucentPath/Sampling")]
    [DisplayInfo(name = "LucentPath Sampling")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class LucentSamplingVolume : VolumeComponent
    {
        [Tooltip("Independent path samples per pixel per frame. Blends with the lower-priority budget and rounds once for dispatch.")]
        public LucentSampleBudgetParameter SamplesPerPixel = new(1);

        [InspectorName("Adaptive Sampling")]
        [Tooltip("Allocate paths by visibility and history with the Native denoiser. Full Rate, REBLUR and Ray Reconstruction use dense input.")]
        public BoolParameter AdaptiveSampling = new(true);

        [InspectorName("Pixel Budget (%)")]
        [Tooltip("Pixel budget before checkerboard. Checkerboard shades about half the selected pixels.")]
        public LucentSteppedIntParameter ShadedPixels = new(75, 25, 100);

        [InspectorName("Uniform Sampling (%)")]
        [Tooltip("Part of the pixel budget reserved for regular updates. 50% refreshes each complete block in two frames, or four with checkerboard. Newly exposed surfaces use the remainder first.")]
        public LucentSteppedIntParameter UniformCoverage = new(35, 25, 100);

        [InspectorName("Thin Geometry")]
        [Tooltip("Relative share for a center mismatch or a mixed surface visible in very few coverage taps.")]
        public LucentSteppedIntParameter ThinWeight = new(40, 0, 100);

        [InspectorName("Object Edges")]
        [Tooltip("Relative share for remaining silhouettes and their immediate neighbors.")]
        public LucentSteppedIntParameter EdgeWeight = new(30, 0, 100);

        [InspectorName("Short History")]
        [Tooltip("Share for recently sampled surfaces after reprojection. Newly exposed areas get the first adaptive samples.")]
        public LucentSteppedIntParameter YoungWeight = new(20, 0, 100);

        [InspectorName("Stable History")]
        [Tooltip("Share for surfaces with reliable history.")]
        public LucentSteppedIntParameter InteriorWeight = new(10, 0, 100);

        [InspectorName("Thin Geometry ≤ N/4 px")]
        [Tooltip("At 2, a mixed edge pixel uses the Thin Geometry weight if 0, 1 or 2 of 4 visibility samples hit the shaded object. At 3 hits it uses Object Edges. Raising the threshold includes more edges. A center mismatch always counts as thin.")]
        public LucentSteppedIntParameter ThinCoverage = new(2, 0, 3);

        [InspectorName("Short History < N frames")]
        [Tooltip("At 16, non-edge surfaces use the Short History weight until their history reaches 16 frames, then Stable History. Raise this to keep the first weight longer. Zero skips Short History. Neither threshold changes the pixel budget.")]
        public LucentSteppedIntParameter HistoryFrames = new(16, 0, 64);

        public override void Override(VolumeComponent state, float interpFactor)
        {
            if (interpFactor >= .5f)
            {
                base.Override(state, interpFactor);
                return;
            }

            if (SamplesPerPixel.overrideState)
            {
                var target = ((LucentSamplingVolume)state).SamplesPerPixel;
                target.overrideState = true;
                target.Interp(target.value, SamplesPerPixel.value, interpFactor);
            }
        }

        internal bool ApplyAdaptiveOverrides(ref Settings.AdaptiveSamplingSettings settings)
        {
            bool changed = AdaptiveSampling.overrideState;
            if (changed)
                settings.IsEnabled = AdaptiveSampling.value;
            changed |= Apply(ShadedPixels, ref settings.ShadedPixels);
            changed |= Apply(UniformCoverage, ref settings.UniformCoverage);
            changed |= Apply(ThinWeight, ref settings.ThinWeight);
            changed |= Apply(EdgeWeight, ref settings.EdgeWeight);
            changed |= Apply(YoungWeight, ref settings.YoungWeight);
            changed |= Apply(InteriorWeight, ref settings.InteriorWeight);
            changed |= Apply(ThinCoverage, ref settings.ThinCoverage);
            changed |= Apply(HistoryFrames, ref settings.HistoryFrames);
            return changed;
        }

        private static bool Apply(LucentSteppedIntParameter parameter, ref int target)
        {
            if (!parameter.overrideState)
                return false;
            target = parameter.value;
            return true;
        }
    }

    [Serializable]
    public abstract class LucentClampedBudgetParameter : VolumeParameter<int>
    {
        public int Min { get; }
        public int Max { get; }
        public override int value
        {
            get => m_Value;
            set => m_Value = Mathf.Clamp(value, Min, Max);
        }

        protected LucentClampedBudgetParameter(int value, int min, int max) : base(value)
        {
            Min = min;
            Max = max;
        }
    }

    [Serializable]
    public sealed class LucentSampleBudgetParameter : LucentClampedBudgetParameter
    {
        [NonSerialized] private float _contribution;
        [NonSerialized] private float _baselineWeight = 1f;
        internal bool HasOverride => overrideState && _baselineWeight < 1f;

        public LucentSampleBudgetParameter(int value) : base(value, 1, 8)
        {
        }

        public override void Interp(int from, int to, float t)
        {
            _contribution = Mathf.Lerp(_contribution, Mathf.Clamp(to, Min, Max), t);
            _baselineWeight *= 1f - t;
            m_Value = Resolve(1);
        }

        public override void SetValue(VolumeParameter parameter)
        {
            base.SetValue(parameter);
            _contribution = 0f;
            _baselineWeight = 1f;
        }

        internal int Resolve(int baseline) =>
            Mathf.Max(1, Mathf.RoundToInt(_contribution + _baselineWeight * baseline));
    }
}
