using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace LucentPath.Rendering.Settings
{
    public enum SamplerMode
    {
        OwenSobol = 1,
        BlueNoise = 2
    }

    [Serializable]
    public struct AdaptiveSamplingSettings
    {
        public bool IsEnabled;
        public int ShadedPixels;
        public int UniformCoverage;
        public int ThinWeight;
        public int EdgeWeight;
        public int YoungWeight;
        public int InteriorWeight;
        public int ThinCoverage;
        public int HistoryFrames;

        public static AdaptiveSamplingSettings Default => new()
        {
            IsEnabled = true,
            ShadedPixels = 75,
            UniformCoverage = 35,
            ThinWeight = 40,
            EdgeWeight = 30,
            YoungWeight = 20,
            InteriorWeight = 10,
            ThinCoverage = 2,
            HistoryFrames = 16
        };

        public Vector4 Weights => new(Mathf.Clamp(ThinWeight, 0, 100), Mathf.Clamp(EdgeWeight, 0, 100),
            Mathf.Clamp(YoungWeight, 0, 100), Mathf.Clamp(InteriorWeight, 0, 100));

        public int BasePercent => Mathf.Clamp(UniformCoverage, 25, Mathf.Clamp(ShadedPixels, 25, 100));
    }

    [Serializable]
    public class SamplerSettings
    {
        [SerializeField, HideInInspector] private SamplerMode _mode;
        public Texture2DArray BlueNoiseTexture;
        public AdaptiveSamplingSettings Adaptive = AdaptiveSamplingSettings.Default;

        public SamplerMode Mode
        {
            get => _mode == 0
                ? (BlueNoiseTexture != null ? SamplerMode.BlueNoise : SamplerMode.OwenSobol)
                : _mode;
            set => _mode = value;
        }

        public bool IsBlueNoiseActive => Mode == SamplerMode.BlueNoise &&
            BlueNoiseTexture != null && BlueNoiseTexture.graphicsFormat == GraphicsFormat.R8_UNorm;

        public int GetRuntimeConfigurationHash()
        {
            unchecked
            {
                return IsBlueNoiseActive
                    ? 17 * 31 + BlueNoiseTexture.GetEntityId().GetHashCode()
                    : 0;
            }
        }
    }
}
