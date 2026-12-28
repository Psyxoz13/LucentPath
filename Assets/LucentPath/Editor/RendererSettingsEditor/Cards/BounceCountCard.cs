using UnityEngine;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class BounceCountCard : RendererSettingsEditorCardBase
    {
        public BounceCountCard(LucentPathRendererSettingsEditor editor)
            : base(editor, "Path Termination", "Vertex 1 is the first camera hit. The last scattering vertex always keeps its outgoing ray.")
        { }

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var pathTracingSettings = Asset.PathTracingSettings;

            if (pathTracingSettings == null)
            {
                return;
            }

            AddIntSliderField(
                parent,
                "Russian Roulette Start",
                () => pathTracingSettings.RussianRouletteStart,
                value => pathTracingSettings.RussianRouletteStart = value,
                1,
                17,
                "First scattering vertex eligible for roulette. Use 1 for the primary surface. A value at or above the path budget disables roulette for that path.");

            AddEnumField(parent, "Roulette Timing", () => pathTracingSettings.RouletteTiming,
                value => pathTracingSettings.RouletteTiming = value,
                "After Next Hit preserves the next emitter or sky sample. Early Secondary can skip rays from vertex 2 onward. Early Diffuse And Secondary also thins diffuse primary continuations.");
            AddToggleField(parent, "Distance Roulette", () => pathTracingSettings.DistanceRoulette,
                value => pathTracingSettings.DistanceRoulette = value, "Add distance-based thinning to diffuse reflections. Turning this off keeps luminance and depth roulette.");
            AddFloatField(parent, "Distance Roulette Near", () => pathTracingSettings.DistanceRouletteNear,
                value => pathTracingSettings.DistanceRouletteNear = Mathf.Max(0f, value), "Total length from the camera in world units where reduction begins.");
            AddFloatField(parent, "Distance Roulette Far", () => pathTracingSettings.DistanceRouletteFar,
                value => pathTracingSettings.DistanceRouletteFar = Mathf.Max(0f, value), "Length at full strength. Far must exceed Near or the reduction is disabled.");
            AddFloatSliderField(parent, "Distance Roulette Strength", () => pathTracingSettings.DistanceRouletteStrength,
                value => pathTracingSettings.DistanceRouletteStrength = value, 0f, .5f,
                "Maximum relative reduction in survival probability. Higher values can increase noise.");

        }
    }
}
