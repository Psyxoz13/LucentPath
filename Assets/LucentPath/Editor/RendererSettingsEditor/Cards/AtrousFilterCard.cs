using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class AtrousFilterCard : RendererSettingsEditorCardBase
    {
        public AtrousFilterCard(LucentPathRendererSettingsEditor editor)
            : base(editor, "A-Trous Filter", "Runs edge-aware spatial cleanup after accumulation; more passes clean more noise but blur more detail.")
        { }

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var aTrousSettings = Asset.ATrousSettings;

            if (aTrousSettings == null)
            {
                return;
            }

            AddFloatSliderField(
                parent,
                "Reflection Pre-Pass Radius",
                () => aTrousSettings.ReflectionPrePassRadius,
                value => aTrousSettings.ReflectionPrePassRadius = value,
                0f,
                100f,
                "Max radius in pixels of the in-lobe reflection blur applied before temporal accumulation (NRD REBLUR pre-pass). 0 disables it.");

            AddLiveMinFloatField(
                parent,
                "A-Trous Depth Phi",
                () => aTrousSettings.AtrousDepthPhi,
                value => aTrousSettings.AtrousDepthPhi = value,
                .1f,
                "Depth sensitivity for the A-Trous filter.");

            AddLiveMinFloatField(
                parent,
                "A-Trous Normal Phi",
                () => aTrousSettings.AtrousNormalPhi,
                value => aTrousSettings.AtrousNormalPhi = value,
                1f,
                "Normal sensitivity for the A-Trous filter.");

        }
    }
}
