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
    public class SamplerSettings
    {
        [SerializeField, HideInInspector] private SamplerMode _mode;
        public Texture2DArray BlueNoiseTexture;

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
