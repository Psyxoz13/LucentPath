using LucentPath.EditorUi.Core;
using LucentPath.Rendering.Settings;
using System;
using UnityEditor;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal sealed class FrameGenerationSection : EditorSectionBase<RendererSettingsEditorContext>
    {
        private enum RequiredReflexMode
        {
            On = (int)StreamlineReflexMode.On,
            OnWithBoost = (int)StreamlineReflexMode.OnWithBoost
        }

        private const string ExpandedKey = "LucentPath.EditorUi.RendererSettings.Section.FrameGeneration";
        private readonly LucentPathRendererSettingsEditor _editor;

        public FrameGenerationSection(LucentPathRendererSettingsEditor editor)
            : base("Frame Generation", "DLSS Frame Generation requires the Windows Direct3D 12 host.",
                () => EditorPrefs.GetBool(ExpandedKey, true), value => EditorPrefs.SetBool(ExpandedKey, value), null)
        {
            _editor = editor;
        }

        public override bool ShouldDraw(RendererSettingsEditorContext context) => context.Asset?.StreamlineSettings != null;

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent,
            Action<VisualElement, EditorCardBase<RendererSettingsEditorContext>> cardBuilder)
        {
            if (!ShouldDraw(context))
                return;

            _editor.AddEnumField(parent, Title, "DLSS Frame Generation",
                () => context.Asset.StreamlineSettings.FrameGeneration,
                value => context.Asset.StreamlineSettings.FrameGeneration = value,
                "Dynamic adjusts the multiplier to target the display refresh rate on supported RTX 50 Series systems.");

            var reflex = _editor.AddEnumField(parent, Title, "NVIDIA Reflex",
                () => context.Asset.StreamlineSettings.ReflexMode,
                value =>
                {
                    var current = context.Asset.StreamlineSettings;
                    if (!current.IsFrameGenerationEnabled)
                        current.ReflexMode = value;
                });
            _editor.RegisterConditionalElement(reflex, () => !context.Asset.StreamlineSettings.IsFrameGenerationEnabled);

            var requiredReflex = _editor.AddEnumField(parent, Title, "NVIDIA Reflex",
                () => (RequiredReflexMode)context.Asset.StreamlineSettings.ResolveReflexMode(true),
                value =>
                {
                    var current = context.Asset.StreamlineSettings;
                    if (current.IsFrameGenerationEnabled)
                        current.ReflexMode = (StreamlineReflexMode)value;
                },
                "DLSS Frame Generation requires Reflex. Choose On or On With Boost.");
            _editor.RegisterConditionalElement(requiredReflex, () => context.Asset.StreamlineSettings.IsFrameGenerationEnabled);
        }
    }
}
