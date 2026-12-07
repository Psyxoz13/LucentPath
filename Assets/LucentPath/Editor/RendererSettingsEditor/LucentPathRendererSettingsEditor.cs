using LucentPath.EditorUi.Core;
using LucentPath.Rendering;
using LucentPath.Rendering.Settings;
using LucentPath.Upscale.DLSS;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    [CustomEditor(typeof(LucentPathRendererData))]
    public partial class LucentPathRendererSettingsEditor : UnityEditor.Editor, IEditorUiToolkitValueSink
    {
        private const string SectionPrefsKeyPrefix = "LucentPath.EditorUi.RendererSettings.Section.";
        private const string ShadersSectionPrefsKey = SectionPrefsKeyPrefix + "Shaders";
        private const string DlssSectionPrefsKey = SectionPrefsKeyPrefix + "Dlss";
        private const string PathTracingSectionPrefsKey = SectionPrefsKeyPrefix + "PathTracing";
        private const string TemporalSectionPrefsKey = SectionPrefsKeyPrefix + "Temporal";

        internal LucentPathRendererSettings Asset => target as LucentPathRendererSettings;

        private RendererSettingsEditorContext _uiContext;
        private EditorUiToolkitView _uiToolkitView;
        private EditorUiToolkitFields _uiToolkitFields;
        private IReadOnlyList<EditorSectionBase<RendererSettingsEditorContext>> _sections;

        private bool _isShadersShown;
        private bool _isDlssShown;
        private bool _isPathTracingShown;
        private bool _isTemporalShown;

        internal bool IsShadersSectionExpanded => _isShadersShown;
        internal bool IsDlssSectionExpanded => _isDlssShown;
        internal bool IsPathTracingSectionExpanded => _isPathTracingShown;
        internal bool IsTemporalSectionExpanded => _isTemporalShown;

        private EditorChrome _chrome;

        private void OnEnable()
        {
            Undo.undoRedoPerformed += HandleUndoRedoPerformed;
            LoadSectionVisibilityState();
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= HandleUndoRedoPerformed;
        }

        private void HandleUndoRedoPerformed()
        {
            if (target == null)
            {
                return;
            }

            serializedObject.UpdateIfRequiredOrScript();
            RefreshUiToolkitState();
            Repaint();
        }

        private void EnsureUiComposition()
        {
            _uiContext ??= new RendererSettingsEditorContext(this);
            _sections ??= CreateSections();
        }

        private IReadOnlyList<EditorSectionBase<RendererSettingsEditorContext>> CreateSections()
        {
            return new EditorSectionBase<RendererSettingsEditorContext>[]
            {
                new RenderProfileSection(this),
                new DlssSuperResolutionSection(this),
                new FrameGenerationSection(this),
                new PathTracingSection(this),
                new TemporalDenoisingSection(this),
                new ShadersSection(this)
            };
        }

        internal void BuildCompactSection(VisualElement parent, EditorSectionBase<RendererSettingsEditorContext> section)
        {
            parent.Add(_uiToolkitView.CreateSectionElement(section, _uiContext, BuildCardElement, compact: true));
        }

        private void BuildCardElement(VisualElement parent, EditorCardBase<RendererSettingsEditorContext> card)
        {
            parent.Add(_uiToolkitView.CreateCardElement(card, _uiContext));
        }

        public override VisualElement CreateInspectorGUI()
        {
            EnsureAssetState(Asset);
            EnsureUiComposition();
            EnsureUiToolkitInfrastructure();
            _uiToolkitView.Reset();

            var root = _uiToolkitView.CreateRoot();
            root.Add(CreateAssetHeaderElement());
            foreach (var section in _sections)
                root.Add(_uiToolkitView.CreateSectionElement(section, _uiContext, BuildCardElement));

            root.TrackSerializedObjectValue(serializedObject, _ =>
            {
                RefreshUiToolkitState();
                InternalEditorUtility.RepaintAllViews();
            });
            RefreshUiToolkitState();
            return root;
        }

        public override bool UseDefaultMargins() => false;

        private VisualElement CreateAssetHeaderElement()
        {
            var status = new Label
            {
                style =
                {
                    unityTextAlign = TextAnchor.MiddleCenter,
                    unityFontStyleAndWeight = FontStyle.Bold,
                    color = _chrome.Palette.AccentColor,
                    marginBottom = 5f
                }
            };
            RegisterUiToolkitRefresh(() => status.text = IsUsedByCurrentRenderPipeline() ? "Active Asset" : "Inactive Asset");
            return _uiToolkitView.CreateHeader("LucentPath Renderer Settings", "Render profiles and pipeline configuration",
                trailing =>
                {
                    trailing.Add(status);
                    trailing.Add(new Button(() => EditorGUIUtility.PingObject(Asset)) { text = "Ping" });
                });
        }

        internal bool IsUsedByCurrentRenderPipeline()
        {
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp)
                return false;

            foreach (var renderer in urp.rendererDataList)
            {
                if (renderer == Asset)
                    return true;
            }

            return false;
        }

        internal void OnPathTracingSectionVisibilityChanged(bool visible) =>
            SetSectionVisibility(PathTracingSectionPrefsKey, ref _isPathTracingShown, visible);

        internal void OnTemporalSectionVisibilityChanged(bool visible) =>
            SetSectionVisibility(TemporalSectionPrefsKey, ref _isTemporalShown, visible);

        private void LoadSectionVisibilityState()
        {
            _isShadersShown = EditorPrefs.GetBool(ShadersSectionPrefsKey, false);
            _isDlssShown = EditorPrefs.GetBool(DlssSectionPrefsKey, false);
            _isPathTracingShown = EditorPrefs.GetBool(PathTracingSectionPrefsKey, false);
            _isTemporalShown = EditorPrefs.GetBool(TemporalSectionPrefsKey, false);
        }

        internal void SetShadersSectionVisibility(bool visible)
        {
            SetSectionVisibility(ShadersSectionPrefsKey, ref _isShadersShown, visible);
        }

        internal void SetDlssSectionVisibility(bool visible)
        {
            SetSectionVisibility(DlssSectionPrefsKey, ref _isDlssShown, visible);
        }

        private static void SetSectionVisibility(string prefsKey, ref bool field, bool visible)
        {
            field = visible;

            EditorPrefs.SetBool(prefsKey, visible);
        }

        internal float GetGameCameraFarDistance(float fallback)
        {
            var camera = Camera.main;

            if (camera != null && camera.enabled && camera.cameraType == CameraType.Game)
            {
                return camera.farClipPlane;
            }

            var cameras = FindObjectsByType<Camera>();

            for (var i = 0; i < cameras.Length; i++)
            {
                camera = cameras[i];

                if (camera != null && camera.enabled && camera.cameraType == CameraType.Game)
                {
                    return camera.farClipPlane;
                }
            }

            return fallback;
        }

        private void EnsureAssetState(LucentPathRendererSettings asset)
        {
            if (asset == null)
            {
                return;
            }

            var changed = false;

            if (asset.DlssSettings == null)
            {
                asset.DlssSettings = new DlssSettings();
                changed = true;
            }

            if (asset.PathTracingSettings == null)
            {
                asset.PathTracingSettings = new PathTracingSettings();
                changed = true;
            }

            if (asset.TemporalHistorySettings == null)
            {
                asset.TemporalHistorySettings = new TemporalHistorySettings();
                changed = true;
            }

            if (asset.TemporalHistoryConfidenceSettings == null)
            {
                asset.TemporalHistoryConfidenceSettings = new TemporalHistoryConfidenceSettings();
                changed = true;
            }

            if (asset.TemporalHistoryRejectionSettings == null)
            {
                asset.TemporalHistoryRejectionSettings = new TemporalHistoryRejectionSettings();
                changed = true;
            }

            if (asset.FireflySuppressionSettings == null)
            {
                asset.FireflySuppressionSettings = new FireflySuppressionSettings();
                changed = true;
            }

            if (changed)
            {
                asset.ValidateForEditor();
                EditorUtility.SetDirty(asset);
            }
        }

    }
}
