using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal sealed partial class RenderProfileSection
    {
        private sealed class CheckerboardDefaultsCard : SparseSamplingCard
        {
            public CheckerboardDefaultsCard(LucentPathRendererSettingsEditor editor)
                : base(editor, "Checkerboard")
            {
            }

            public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
            {
                var checkerboard = Asset.CheckerboardSettings;
                AddToggleField(parent, "Enabled", () => checkerboard.IsEnabled, value => checkerboard.IsEnabled = value,
                    "Checkerboard halves the sampling budget. Thin geometry can use either diagonal when adaptive budget is available. At 1 SPP a 55% budget targets 27.5 paths per 100 pixels.");
                var fullRate = AddIntSliderField(parent, "Full Rate (frames)",
                    () => checkerboard.FullRateHistoryFrames, value => checkerboard.FullRateHistoryFrames = value, 0, 64,
                    "Shade pixels with shorter history every frame.");
                RegisterConditionalElement(fullRate, () => checkerboard.IsEnabled);
                RegisterUiToolkitRefresh(() => fullRate.SetEnabled(!Asset.SamplerSettings.Adaptive.IsEnabled));

                var note = new Label("With Adaptive Sampling, short history alone does not force full-rate shading.");
                note.style.fontSize = 11;
                note.style.whiteSpace = WhiteSpace.Normal;
                note.style.opacity = 0.8f;
                parent.Add(note);
                RegisterConditionalElement(note, () => checkerboard.IsEnabled && Asset.SamplerSettings.Adaptive.IsEnabled);
                AddReconstructionSettings(parent, () => checkerboard.IsEnabled);
            }
        }

        private abstract class SparseSamplingCard : RendererSettingsEditorCardBase
        {
            protected SparseSamplingCard(LucentPathRendererSettingsEditor editor, string title)
                : base(editor, title, string.Empty)
            {
            }

            protected static void AddHeading(VisualElement parent, string text)
            {
                var heading = new Label(text);
                heading.style.unityFontStyleAndWeight = UnityEngine.FontStyle.Bold;
                heading.style.marginTop = 16;
                heading.style.marginBottom = 6;
                parent.Add(heading);
            }

            protected void AddReconstructionSettings(VisualElement parent, System.Func<bool> isVisible)
            {
                var settings = Asset.CheckerboardSettings;
                var group = new VisualElement();
                parent.Add(group);
                RegisterConditionalElement(group, isVisible);
                AddHeading(group, "Reconstruction");
                AddIntSliderField(group, "Search Radius (px)",
                    () => settings.ReconstructionRadius, value => settings.ReconstructionRadius = value, 1, 3,
                    "Maximum search radius in pixels. Checkerboard expands the search only when one or more adjacent samples are missing or incompatible.");

                AddFloatSliderField(group, "Min Normal Similarity",
                    () => settings.NeighborNormalThreshold, value => settings.NeighborNormalThreshold = value, 0f, 1f,
                    "Minimum normal agreement a shaded neighbour must have with the reconstructed pixel to contribute. Higher = more edge-aware fill (rejects neighbours across normal discontinuities).");

                AddMinFloatField(group, "Max Relative Depth Gap",
                    () => settings.NeighborDepthThreshold, value => settings.NeighborDepthThreshold = value, 1e-4f,
                    "Maximum relative depth difference a shaded neighbour may have to contribute. Lower = more edge-aware fill (rejects neighbours across depth discontinuities).");
            }
        }
    }
}
