using LucentPath.Rendering.Settings;
using UnityEngine;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class SamplingCard : RendererSettingsEditorCardBase
    {
        public SamplingCard(LucentPathRendererSettingsEditor editor)
            : base(
                editor,
                "Sampler",
                "Controls the Sobol scrambling mode.")
        { }

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var pathTracingSettings = Asset.PathTracingSettings;
            var samplerSettings = Asset.SamplerSettings;

            if (pathTracingSettings == null || samplerSettings == null)
            {
                return;
            }

            AddEnumField(parent, "Sampler", () => samplerSettings.Mode, value => samplerSettings.Mode = value,
                "Owen Sobol uses a per-pixel Owen scramble. Blue Noise uses a spatial mask for a fixed digital shift of the Owen-scrambled Sobol sequence.");

            RegisterConditionalElement(
                AddObjectField<Texture2DArray>(parent, "Blue Noise Texture",
                    () => samplerSettings.BlueNoiseTexture, value => samplerSettings.BlueNoiseTexture = value,
                    "R8 UNorm texture array. Each dimension uses a fixed slice and tile offset. Bake via Tools > LucentPath > Bake > Blue Noise Texture Array."),
                () => samplerSettings.Mode == SamplerMode.BlueNoise);

            var warning = new HelpBox("Assign an R8 UNorm blue-noise texture array. Rendering uses Owen Sobol until a valid texture is assigned.", HelpBoxMessageType.Warning);
            parent.Add(warning);
            RegisterConditionalElement(warning, () => samplerSettings.Mode == SamplerMode.BlueNoise && !samplerSettings.IsBlueNoiseActive);
        }
    }
}
