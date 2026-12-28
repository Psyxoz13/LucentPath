using LucentPath.EditorUi.Core;
using LucentPath.Rendering.Settings;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal sealed partial class RenderProfileSection : EditorSectionBase<RendererSettingsEditorContext>
    {
        private const string ExpandedKey = "LucentPath.EditorUi.RendererSettings.Section.RenderProfile";
        public RenderProfileSection(LucentPathRendererSettingsEditor editor)
            : base("Renderer Defaults", "Base settings for cameras outside scene volume overrides.",
                () => EditorPrefs.GetBool(ExpandedKey, true), value => EditorPrefs.SetBool(ExpandedKey, value),
                new EditorCardBase<RendererSettingsEditorContext>[]
                {
                    new SamplingDefaultsCard(editor),
                    new CheckerboardDefaultsCard(editor),
                    new LightPathDefaultsCard(editor),
                    new DenoiserDefaultsCard(editor)
                })
        {
        }

        private sealed class SamplingDefaultsCard : SparseSamplingCard
        {
            public SamplingDefaultsCard(LucentPathRendererSettingsEditor editor)
                : base(editor, "Sampling")
            {
            }

            public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
            {
                var settings = Asset.PathTracingSettings;
                AddIntSliderField(parent, "Samples Per Pixel", () => settings.SamplesPerPixel, value => settings.SamplesPerPixel = value, 1, 8, "Number of paths per shaded pixel.");

                var checkerboard = Asset.CheckerboardSettings;
                var sampler = Asset.SamplerSettings;
                AddToggleField(parent, "Adaptive Sampling", () => sampler.Adaptive.IsEnabled, value => sampler.Adaptive.IsEnabled = value,
                    "Allocate paths by visibility and history with the Native denoiser. Full Rate, REBLUR and Ray Reconstruction use dense input.");

                var controls = new VisualElement();
                parent.Add(controls);
                RegisterConditionalElement(controls, () => sampler.Adaptive.IsEnabled);
                AddIntSliderField(controls, "Pixel Budget (%)", () => sampler.Adaptive.ShadedPixels,
                    value =>
                    {
                        sampler.Adaptive.ShadedPixels = value;
                        sampler.Adaptive.UniformCoverage = Mathf.Min(sampler.Adaptive.UniformCoverage, value);
                    }, 25, 100, "Pixel budget before checkerboard. Each shaded pixel receives the selected SPP. At 100% the weights have no effect.");
                AddIntSliderField(controls, "Uniform Sampling (%)", () => sampler.Adaptive.UniformCoverage,
                    value => sampler.Adaptive.UniformCoverage = value, () => 25, () => sampler.Adaptive.ShadedPixels,
                    "Reserved within the total. A 50% reserve refreshes complete blocks in two frames, or four with checkerboard. Set below Pixel Budget to leave room for adaptive updates.");

                var bar = new VisualElement();
                bar.style.flexDirection = FlexDirection.Row;
                bar.style.height = 8;
                bar.style.marginTop = 6;
                bar.style.marginBottom = 0;
                controls.Add(bar);
                var baseline = AddSegment(bar, new Color32(87, 161, 225, 255), "Uniform sampling");
                var weighted = AddSegment(bar, new Color32(79, 194, 155, 255), "Adaptive sampling");
                var skipped = AddSegment(bar, new Color32(116, 121, 132, 255), "Reconstructed");
                AddHeading(controls, "Sampling Priorities");
                var thinWeight = AddWeight(controls, "Thin Geometry", () => sampler.Adaptive.ThinWeight,
                    value => sampler.Adaptive.ThinWeight = value, "Relative share for a center mismatch, low mixed coverage or, with checkerboard, a surface without matching axial neighbors.");
                var edgeWeight = AddWeight(controls, "Object Edges", () => sampler.Adaptive.EdgeWeight,
                    value => sampler.Adaptive.EdgeWeight = value, "Relative share for remaining silhouettes and their immediate neighbors.");
                var youngWeight = AddWeight(controls, "Short History", () => sampler.Adaptive.YoungWeight,
                    value => sampler.Adaptive.YoungWeight = value, "Share for previously visible surfaces with only a few samples.");
                var interiorWeight = AddWeight(controls, "Stable History", () => sampler.Adaptive.InteriorWeight,
                    value => sampler.Adaptive.InteriorWeight = value, "Relative share for the remaining pixels, including interiors with stable history.");
                AddHeading(controls, "Priority Rules");
                AddIntSliderField(controls, "Thin Geometry ≤ N/4 px", () => sampler.Adaptive.ThinCoverage,
                    value => sampler.Adaptive.ThinCoverage = value, 0, 3, "At 2, a mixed edge pixel uses the Thin Geometry weight if 0, 1 or 2 of 4 visibility samples hit the shaded object. At 3 hits it uses Object Edges. Raising the threshold includes more edges. A center mismatch always counts as thin.");
                AddIntSliderField(controls, "Short History < N frames", () => sampler.Adaptive.HistoryFrames,
                    value => sampler.Adaptive.HistoryFrames = value, 0, 64, "At 16, non-edge surfaces use the Short History weight until their history reaches 16 frames, then Stable History. Raise this to keep the first weight longer. Zero skips Short History. Neither threshold changes the pixel budget.");

                void UpdateSummary()
                {
                    var current = sampler.Adaptive;
                    if (!current.IsEnabled)
                        return;
                    int total = current.ShadedPixels;
                    int baseRate = current.BasePercent;
                    int remaining = total - baseRate;
                    float scale = checkerboard.IsEnabled ? 0.5f : 1f;
                    float shaded = total * scale;
                    baseline.style.width = Length.Percent(baseRate * scale);
                    weighted.style.width = Length.Percent(remaining * scale);
                    skipped.style.width = Length.Percent(100f - shaded);
                    string estimate = $"Estimated {shaded:0.#}% shaded, {settings.SamplesPerPixel * shaded / 100f:0.000} paths per pixel.";
                    baseline.tooltip = $"Uniform sampling {baseRate * scale:0.#}%. {estimate}";
                    weighted.tooltip = $"Adaptive sampling {remaining * scale:0.#}%. {estimate}";
                    skipped.tooltip = $"Reconstructed {100f - shaded:0.#}%. {estimate}";
                    var weights = current.Weights;
                    float sum = weights.x + weights.y + weights.z + weights.w;
                    string Share(float weight) => sum > 0f ? $"{100f * weight / sum:0.#}%" : "-";
                    thinWeight.text = Share(weights.x);
                    edgeWeight.text = Share(weights.y);
                    youngWeight.text = Share(weights.z);
                    interiorWeight.text = Share(weights.w);
                }
                UpdateSummary();
                RegisterUiToolkitRefresh(UpdateSummary);
                AddReconstructionSettings(controls, () => !checkerboard.IsEnabled);
            }

            private Label AddWeight(VisualElement parent, string label, System.Func<int> read, System.Action<int> write, string tooltip)
            {
                var line = new VisualElement();
                line.style.flexDirection = FlexDirection.Row;
                line.style.alignItems = Align.Center;
                parent.Add(line);
                var slider = AddIntSliderField(line, label, read, write, 0, 100, tooltip + "\nNewly visible surfaces take priority. Weights split the remaining budget. Unused shares are redistributed. With all weights at zero, allocation follows pixel counts.");
                slider.style.flexGrow = 1;
                slider.style.flexShrink = 1;
                slider.style.minWidth = 0;
                var share = new Label { tooltip = "Normalized target share before redistribution" };
                share.style.width = 52;
                share.style.unityTextAlign = TextAnchor.MiddleRight;
                line.Add(share);
                return share;
            }

            private static VisualElement AddSegment(VisualElement parent, Color color, string tooltip)
            {
                var segment = new VisualElement { tooltip = tooltip };
                segment.style.backgroundColor = color;
                parent.Add(segment);
                return segment;
            }
        }

        private sealed class LightPathDefaultsCard : RendererSettingsEditorCardBase
        {
            public LightPathDefaultsCard(LucentPathRendererSettingsEditor editor)
                : base(editor, "Light Paths", "Bounce limits by signal. Configure distance roulette under Integrator → Path Termination.")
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
