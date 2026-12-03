using LucentPath.EditorUi.Core;
using LucentPath.Upscale.DLSS;
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class DlssSuperResolutionSection : EditorSectionBase<RendererSettingsEditorContext>
    {
        private readonly LucentPathRendererSettingsEditor _editor;
        private readonly DlssAdvancedSection _advanced;

        public DlssSuperResolutionSection(LucentPathRendererSettingsEditor editor)
            : base(
                "Reconstruction",
                "Selects the image reconstruction method and DLSS quality.",
                () => editor.IsDlssSectionExpanded,
                editor.SetDlssSectionVisibility,
                new EditorCardBase<RendererSettingsEditorContext>[]
                {
                    new DlssModeCard(editor),
                    new TaaCard(editor)
                })
        {
            _editor = editor;
            _advanced = new DlssAdvancedSection(editor);
        }

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent,
            Action<VisualElement, EditorCardBase<RendererSettingsEditorContext>> cardBuilder)
        {
            base.BuildUiToolkit(context, parent, cardBuilder);
            _editor.BuildCompactSection(parent, _advanced);
        }
    }

    internal sealed class DlssAdvancedSection : EditorSectionBase<RendererSettingsEditorContext>
    {
        private const string ExpandedKey = "LucentPath.DlssAdvanced.Expanded";

        public DlssAdvancedSection(LucentPathRendererSettingsEditor editor)
            : base("Advanced Settings", "Model, motion vectors, and runtime overrides.",
                () => SessionState.GetBool(ExpandedKey, false), value => SessionState.SetBool(ExpandedKey, value),
                new EditorCardBase<RendererSettingsEditorContext>[]
                {
                    new StreamlineRuntimeCard(editor),
                    new DlssRuntimeCard(editor),
                    new DlssResolutionCard(editor),
                    new DlssMotionVectorsCard(editor),
                    new DlssSharpeningCard(editor),
                })
        { }

        public override bool ShouldDraw(RendererSettingsEditorContext context) =>
            context.Asset?.DlssSettings?.IsRuntimeActive == true || context.Asset?.StreamlineSettings?.IsRuntimeActive == true;
    }

    internal sealed class DlssModeCard : RendererSettingsEditorCardBase
    {
        private enum Mode { Native, RayReconstruction, SuperResolution }

        private enum ActiveQuality
        {
            Quality = (int)DlssUpscaleMode.Quality,
            Balanced = (int)DlssUpscaleMode.Balanced,
            Performance = (int)DlssUpscaleMode.Performance,
            UltraPerformance = (int)DlssUpscaleMode.UltraPerformance,
            DLAA = (int)DlssUpscaleMode.DLAA
        }

        public DlssModeCard(LucentPathRendererSettingsEditor editor)
            : base(editor, "Method", "Ray Reconstruction starts Streamline automatically.")
        { }

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var dlss = Asset.DlssSettings;
            var streamline = Asset.StreamlineSettings;
            if (dlss == null || streamline == null)
                return;

            Mode GetMode() => streamline.IsRuntimeActive ? Mode.RayReconstruction : dlss.IsRuntimeActive ? Mode.SuperResolution : Mode.Native;

            AddEnumField(parent, "Mode", GetMode, value =>
            {
                streamline.IsStreamlineEnabled = value == Mode.RayReconstruction;
                streamline.IsDlssRayReconstructionEnabled = value == Mode.RayReconstruction;
                if (value == Mode.Native)
                    dlss.Quality = DlssUpscaleMode.Off;
                else if (dlss.Quality == DlssUpscaleMode.Off)
                    dlss.Quality = DlssUpscaleMode.Quality;
            });

            RegisterConditionalElement(AddEnumField(parent, "Quality", () => dlss.IsRuntimeActive ? (ActiveQuality)dlss.Quality : ActiveQuality.Quality,
                value => dlss.Quality = (DlssUpscaleMode)value), () => GetMode() != Mode.Native);

            var graphicsApi = new HelpBox("Ray Reconstruction requires Direct3D 12. The renderer uses the configured fallback with this graphics API.", HelpBoxMessageType.Info);
            parent.Add(graphicsApi);
            RegisterConditionalElement(graphicsApi, () => GetMode() == Mode.RayReconstruction && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12);
        }
    }
}
