using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Rendering
{
    [Serializable, VolumeComponentMenu("LucentPath/Sampling")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class LucentSamplingVolume : VolumeComponent
    {
        [Tooltip("Independent path samples per pixel per frame. Blends with the lower-priority budget and rounds once for dispatch.")]
        public LucentSampleBudgetParameter SamplesPerPixel = new(1);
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
