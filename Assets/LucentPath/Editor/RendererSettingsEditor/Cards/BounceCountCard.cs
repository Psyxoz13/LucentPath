using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class BounceCountCard : RendererSettingsEditorCardBase
    {
        public BounceCountCard(LucentPathRendererSettingsEditor editor)
            : base(editor, "Path Termination", "Russian roulette starts after the selected bounce.")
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
                "Bounce index at which probabilistic path termination begins.");

        }
    }
}
