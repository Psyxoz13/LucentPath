using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class StreamlineRuntimeCard : RendererSettingsEditorCardBase
    {
        public StreamlineRuntimeCard(LucentPathRendererSettingsEditor editor)
            : base(editor, "Ray Reconstruction Advanced", "Controls optional Ray Reconstruction overrides.")
        { }

        public override bool ShouldDraw(RendererSettingsEditorContext context) => Asset?.StreamlineSettings?.IsRuntimeActive == true;

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var settings = Asset?.StreamlineSettings;
            if (settings == null)
                return;

            AddToggleField(parent, "Allow Scene View", () => settings.IsSceneViewAllowed, value => settings.IsSceneViewAllowed = value,
                "Runs Ray Reconstruction in Scene View as well as Game View.");
            AddToggleField(parent, "Use DLSS SR If RR Is Unavailable", () => settings.IsFallbackToUnityDlssOrNative,
                value => settings.IsFallbackToUnityDlssOrNative = value,
                "Tries Super Resolution if Ray Reconstruction is unavailable. Otherwise the renderer uses native resolution.");
            AddToggleField(parent, "Warn When Unavailable", () => settings.IsWarnWhenUnavailable, value => settings.IsWarnWhenUnavailable = value);
            AddToggleField(parent, "Alpha Upscaling", () => settings.IsAlphaUpscalingEnabled, value => settings.IsAlphaUpscalingEnabled = value);
            AddMinFloatField(parent, "Pre Exposure", () => settings.PreExposure, value => settings.PreExposure = value, 0.0001f);
            AddMinFloatField(parent, "Exposure Scale", () => settings.ExposureScale, value => settings.ExposureScale = value, 0.0001f);
            AddEnumField(parent, "Quality Model", () => settings.QualityPreset, value => settings.QualityPreset = value);
            AddEnumField(parent, "Balanced Model", () => settings.BalancedPreset, value => settings.BalancedPreset = value);
            AddEnumField(parent, "Performance Model", () => settings.PerformancePreset, value => settings.PerformancePreset = value);
            AddEnumField(parent, "Ultra Performance Model", () => settings.UltraPerformancePreset, value => settings.UltraPerformancePreset = value);
            AddEnumField(parent, "DLAA Model", () => settings.DlaaPreset, value => settings.DlaaPreset = value);
        }
    }
}
