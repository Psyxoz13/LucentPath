using System;
using UnityEngine;

namespace LucentPath.Rendering.Settings
{
    public enum LucentPathDebugVisualizationMode
    {
        None = 0,
        SurfaceSignal = 1,
        ReflectionSignal = 2,
        TransmissionSignal = 3,
        ShadowSignal = 4,
        DemodulatedDiffuseFactor = 5,
        DemodulatedSpecularFactor = 6,
        DemodulatedTransmissionFactor = 7,
        PrimaryDiffuseAlbedo = 8,
        PrimarySpecularF0 = 9,
        PrimaryTransmissionTint = 10,
        SurfaceVariance = 11,
        ReflectionVariance = 12,
        TransmissionVariance = 13,
        FireflyHeatmap = 14,
        RawSurfaceFrame = 15
    }

    public enum PathRouletteTiming
    {
        AfterNextHit = 0,
        EarlySecondary = 1,
        EarlyDiffuseAndSecondary = 2
    }

    [Serializable]
    public class PathTracingSettings
    {
        public bool IsDebugVisualizationAvailable =>
            DebugVisualizationMode != LucentPathDebugVisualizationMode.None;

        public int SamplesPerPixel = 1;
        public int SurfaceBounces = 3;
        public int ReflectionBounces = 4;
        public int TransmissionBounces = 4;
        [Tooltip("First eligible scattering vertex. The first camera hit is 1. At or above the path budget roulette is disabled.")]
        public int RussianRouletteStart = 1;
        public PathRouletteTiming RouletteTiming = PathRouletteTiming.EarlySecondary;
        [Tooltip("Reduce diffuse continuation from Russian Roulette Start. Surface Bounces must exceed that depth.")]
        public bool DistanceRoulette = true;
        [Min(0f)] public float DistanceRouletteNear = 2f;
        [Min(0f)] public float DistanceRouletteFar = 10f;
        [Range(0f, .5f)] public float DistanceRouletteStrength = .25f;
        public bool IsEnvironmentNee = true;
        public int LightNeeRisCandidates = 1;
        public bool IsEmissiveSurfelNee = false;
        public int EmissiveSurfelNeeMaxCandidates = 32;
        public bool IsSkyObjectLighting = true;
        public bool AsyncShadowKeys;
        public int MaxLights = 32;
        public int MaxInstanceCount = 65536;
        public float MaxBounceDistance = 100f;
        public float SurfaceBias = .001f;
        public float DirectIntensity = 1f;

        public LucentPathDebugVisualizationMode DebugVisualizationMode = LucentPathDebugVisualizationMode.None;
    }
}
