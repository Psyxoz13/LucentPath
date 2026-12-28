using LucentPath.Rendering.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    internal readonly struct LucentCameraRenderSettings
    {
        public readonly int SamplesPerPixel;
        public readonly AdaptiveSamplingSettings Adaptive;
        public readonly int SurfaceBounces;
        public readonly int ReflectionBounces;
        public readonly int TransmissionBounces;
        public readonly int RussianRouletteStart;
        public readonly Vector4 DistanceRoulette;
        public PathRouletteTiming RouletteTiming => (PathRouletteTiming)(int)DistanceRoulette.w;
        public readonly int SurfaceAtrousIterations;
        public readonly int ReflectionAtrousIterations;
        public readonly int TransmissionAtrousIterations;
        public readonly LucentBloomSettings Bloom;
        public readonly LucentTonemapMode TonemapMode;
        public readonly LucentTonemapLook TonemapLook;
        public readonly AgxSpi1dLut TonemapLut;
        public readonly bool TonemapInSceneView;
        public readonly LucentPathDebugVisualizationMode DebugVisualization;
        public readonly bool HasSamplingOverride;
        public readonly bool HasLightPathsOverride;
        public readonly bool HasDenoiserOverride;

        public LucentCameraRenderSettings(LucentPathRendererSettings asset, VolumeStack stack,
            LucentPathDebugVisualizationMode debugVisualization)
        {
            var path = asset.PathTracingSettings;
            var atrous = asset.ATrousSettings;
            var sampling = stack?.GetComponent<LucentSamplingVolume>();
            var lightPaths = stack?.GetComponent<LucentLightPathsVolume>();
            var denoiser = stack?.GetComponent<LucentNativeDenoiserVolume>();

            var baselineSamples = Mathf.Max(1, path.SamplesPerPixel);
            HasSamplingOverride = sampling?.SamplesPerPixel.HasOverride == true;
            SamplesPerPixel = HasSamplingOverride ? sampling.SamplesPerPixel.Resolve(baselineSamples) : baselineSamples;
            var adaptive = asset.SamplerSettings?.Adaptive ?? default;
            if (sampling != null && sampling.ApplyAdaptiveOverrides(ref adaptive))
                HasSamplingOverride = true;
            Adaptive = adaptive;
            SurfaceBounces = lightPaths?.SurfaceBounces.Resolve(path.SurfaceBounces) ?? Mathf.Max(1, path.SurfaceBounces);
            ReflectionBounces = lightPaths?.ReflectionBounces.Resolve(path.ReflectionBounces) ?? Mathf.Max(1, path.ReflectionBounces);
            TransmissionBounces = lightPaths?.TransmissionBounces.Resolve(path.TransmissionBounces) ?? Mathf.Max(1, path.TransmissionBounces);
            RussianRouletteStart = lightPaths?.RussianRouletteStart.Resolve(path.RussianRouletteStart) ?? Mathf.Max(1, path.RussianRouletteStart);
            var timing = lightPaths?.RouletteTiming.overrideState == true ? lightPaths.RouletteTiming.value : path.RouletteTiming;
            var enabled = lightPaths?.DistanceRoulette.overrideState == true ? lightPaths.DistanceRoulette.value : path.DistanceRoulette;
            var near = lightPaths?.DistanceRouletteNear.overrideState == true ? lightPaths.DistanceRouletteNear.value : path.DistanceRouletteNear;
            var far = lightPaths?.DistanceRouletteFar.overrideState == true ? lightPaths.DistanceRouletteFar.value : path.DistanceRouletteFar;
            var strength = lightPaths?.DistanceRouletteStrength.overrideState == true ? lightPaths.DistanceRouletteStrength.value : path.DistanceRouletteStrength;
            near = Mathf.Max(0f, near);
            DistanceRoulette = enabled && strength > 0f && far > near && float.IsFinite(far)
                ? new Vector4(near, far, Mathf.Min(strength, .5f), (float)timing)
                : new Vector4(0f, 0f, 0f, (float)timing);
            SurfaceAtrousIterations = ResolveIterations(denoiser?.SurfaceLatePasses, atrous.SurfaceAtrousIterations);
            ReflectionAtrousIterations = ResolveIterations(denoiser?.ReflectionLatePasses, atrous.ReflectionAtrousIterations);
            TransmissionAtrousIterations = ResolveIterations(denoiser?.TransmissionLatePasses, atrous.TransmissionAtrousIterations);

            var bloom = stack?.GetComponent<LucentBloomVolume>();
            Bloom = bloom?.IsActive() == true
                ? new LucentBloomSettings(bloom.Intensity.value, bloom.RadiusScale.value,
                    bloom.ChromaticSpreadScale.value, bloom.RgbPsfProfile.value as Texture2D)
                : default;
            var tonemap = stack?.GetComponent<LucentTonemapVolume>();
            TonemapMode = tonemap?.IsActive() == true ? tonemap.Mode.value : LucentTonemapMode.None;
            TonemapLook = tonemap?.Look.value ?? LucentTonemapLook.Base;
            TonemapLut = tonemap?.DefaultContrastLut.value;
            TonemapInSceneView = tonemap?.ApplyInSceneView.value == true;
            DebugVisualization = debugVisualization;
            HasLightPathsOverride = lightPaths != null &&
                (lightPaths.SurfaceBounces.HasOverride || lightPaths.ReflectionBounces.HasOverride || lightPaths.TransmissionBounces.HasOverride ||
                 lightPaths.RussianRouletteStart.HasOverride || lightPaths.RouletteTiming.overrideState || lightPaths.DistanceRoulette.overrideState ||
                 lightPaths.DistanceRouletteNear.overrideState || lightPaths.DistanceRouletteFar.overrideState ||
                 lightPaths.DistanceRouletteStrength.overrideState);
            HasDenoiserOverride = denoiser != null &&
                (denoiser.SurfaceLatePasses.HasOverride || denoiser.ReflectionLatePasses.HasOverride || denoiser.TransmissionLatePasses.HasOverride);
        }

        private static int ResolveIterations(LucentSteppedIntParameter passes, int baseline) =>
            passes == null ? Mathf.Max(1, baseline) : 1 + passes.Resolve(baseline - 1);
    }

    internal readonly struct LucentBloomSettings
    {
        public readonly float Intensity;
        public readonly float RadiusScale;
        public readonly float ChromaticSpreadScale;
        public readonly Texture2D Profile;

        public LucentBloomSettings(float intensity, float radiusScale, float chromaticSpreadScale, Texture2D profile)
        {
            Intensity = intensity;
            RadiusScale = radiusScale;
            ChromaticSpreadScale = chromaticSpreadScale;
            Profile = profile;
        }
    }
}
