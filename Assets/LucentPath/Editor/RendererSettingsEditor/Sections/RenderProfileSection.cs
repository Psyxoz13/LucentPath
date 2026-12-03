using LucentPath.EditorUi.Core;
using UnityEditor;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal sealed class RenderProfileSection : EditorSectionBase<RendererSettingsEditorContext>
    {
        private const string ExpandedKey = "LucentPath.EditorUi.RendererSettings.Section.RenderProfile";
        public RenderProfileSection(LucentPathRendererSettingsEditor editor)
            : base("Renderer Defaults", "Base settings for cameras outside scene volume overrides.",
                () => EditorPrefs.GetBool(ExpandedKey, true), value => EditorPrefs.SetBool(ExpandedKey, value),
                new EditorCardBase<RendererSettingsEditorContext>[]
                {
                    new SamplingDefaultsCard(editor),
                    new LightPathDefaultsCard(editor),
                    new DenoiserDefaultsCard(editor)
                })
        {
        }

        private sealed class SamplingDefaultsCard : RendererSettingsEditorCardBase
        {
            public SamplingDefaultsCard(LucentPathRendererSettingsEditor editor)
                : base(editor, "Sampling", "Independent samples per pixel per frame.")
            {
            }

            public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
            {
                var settings = Asset.PathTracingSettings;
                AddIntSliderField(parent, "Samples Per Pixel", () => settings.SamplesPerPixel, value => settings.SamplesPerPixel = value, 1, 8);
            }
        }

        private sealed class LightPathDefaultsCard : RendererSettingsEditorCardBase
        {
            public LightPathDefaultsCard(LucentPathRendererSettingsEditor editor)
                : base(editor, "Light Paths", "Bounce limits by signal.")
            {
            }

            public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
            {
                var settings = Asset.PathTracingSettings;
                AddIntSliderField(parent, "Surface Bounces", () => settings.SurfaceBounces, value => settings.SurfaceBounces = value, 1, 16);
                AddIntSliderField(parent, "Reflection Bounces", () => settings.ReflectionBounces, value => settings.ReflectionBounces = value, 1, 16);
                AddIntSliderField(parent, "Transmission Bounces", () => settings.TransmissionBounces, value => settings.TransmissionBounces = value, 1, 16);
            }
        }

        private sealed class DenoiserDefaultsCard : RendererSettingsEditorCardBase
        {
            public DenoiserDefaultsCard(LucentPathRendererSettingsEditor editor)
                : base(editor, "Native Denoiser", "Spatial filtering after the history feedback pass.")
            {
            }

            public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
            {
                var settings = Asset.ATrousSettings;
                AddIntSliderField(parent, "Surface Late Passes", () => settings.SurfaceAtrousIterations - 1, value => settings.SurfaceAtrousIterations = value + 1, 0, 4);
                AddIntSliderField(parent, "Reflection Late Passes", () => settings.ReflectionAtrousIterations - 1, value => settings.ReflectionAtrousIterations = value + 1, 0, 4);
                AddIntSliderField(parent, "Transmission Late Passes", () => settings.TransmissionAtrousIterations - 1, value => settings.TransmissionAtrousIterations = value + 1, 0, 4);
            }
        }
    }
}
