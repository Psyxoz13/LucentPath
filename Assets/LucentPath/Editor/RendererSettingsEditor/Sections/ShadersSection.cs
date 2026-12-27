using LucentPath.EditorUi.Core;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class ShadersSection : EditorSectionBase<RendererSettingsEditorContext>
    {
        public ShadersSection(LucentPathRendererSettingsEditor editor)
            : base(
                "Resources",
                "GPU limits, shader references and native runtime configuration.",
                () => editor.IsShadersSectionExpanded,
                editor.SetShadersSectionVisibility,
                new EditorCardBase<RendererSettingsEditorContext>[]
                {
                    new ResourceLimitsCard(editor),
                    new PipelineShadersCard(editor),
                    new StreamlineLibraryCard(editor)
                })
        { }
    }

    internal sealed class ResourceLimitsCard : RendererSettingsEditorCardBase
    {
        public ResourceLimitsCard(LucentPathRendererSettingsEditor editor)
            : base(editor, "GPU Limits", "Capacity of scene data and guiding buffers.")
        {
        }

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var path = Asset.PathTracingSettings;
            var guiding = Asset.RadianceCacheSettings;
            AddToggleField(parent, "Async Shadow Keys", () => path.AsyncShadowKeys, value => path.AsyncShadowKeys = value,
                "Clear the shadow material cache on the compute queue while graphics prepares the acceleration structure.");
            AddIntSliderField(parent, "Max Lights", () => path.MaxLights, value => path.MaxLights = value, 1, 128,
                "Upper limit for lights uploaded to the path tracer.");
            AddMinIntField(parent, "Max Instance Count", () => path.MaxInstanceCount, value => path.MaxInstanceCount = value, 1,
                "Capacity of the per-instance GPU material cache.");
            if (guiding != null)
                AddIntSliderField(parent, "Guiding Slot Count Exponent", () => guiding.SlotCountExponent,
                    value => guiding.SlotCountExponent = value, 16, 23,
                    "Log2 of the guiding cache capacity. Changing it reallocates the field.");
        }
    }
}
