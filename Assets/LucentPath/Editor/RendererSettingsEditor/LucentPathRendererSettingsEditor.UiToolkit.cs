using LucentPath.EditorUi.Core;
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    public partial class LucentPathRendererSettingsEditor
    {
        internal VisualElement AddToggleField(VisualElement parent, string cardTitle, string label, Func<bool> getValue, Action<bool> assign, string tooltip = null)
        {
            return _uiToolkitFields.AddToggleField(parent, cardTitle, label, getValue, assign, tooltip);
        }

        internal VisualElement AddMinIntField(VisualElement parent, string cardTitle, string label, Func<int> getValue, Action<int> assign, int minValue, string tooltip = null)
        {
            return _uiToolkitFields.AddMinIntField(parent, cardTitle, label, getValue, assign, minValue, tooltip);
        }

        internal VisualElement AddIntField(VisualElement parent, string cardTitle, string label, Func<int> getValue, Action<int> assign, Func<int, int> normalize = null, string tooltip = null)
        {
            return _uiToolkitFields.AddIntField(parent, cardTitle, label, getValue, assign, normalize, tooltip);
        }

        internal VisualElement AddIntSliderField(VisualElement parent, string cardTitle, string label, Func<int> getValue, Action<int> assign, int minValue, int maxValue, string tooltip = null)
        {
            return _uiToolkitFields.AddIntSliderField(parent, cardTitle, label, getValue, assign, minValue, maxValue, tooltip);
        }

        internal VisualElement AddIntSliderField(VisualElement parent, string cardTitle, string label, Func<int> getValue, Action<int> assign, Func<int> getMinValue, Func<int> getMaxValue, string tooltip = null)
        {
            return _uiToolkitFields.AddIntSliderField(parent, cardTitle, label, getValue, assign, getMinValue, getMaxValue, tooltip);
        }

        internal VisualElement AddFloatField(VisualElement parent, string cardTitle, string label, Func<float> getValue, Action<float> assign, string tooltip = null)
        {
            return _uiToolkitFields.AddFloatField(parent, cardTitle, label, getValue, assign, tooltip);
        }

        internal VisualElement AddMinFloatField(VisualElement parent, string cardTitle, string label, Func<float> getValue, Action<float> assign, float minValue, string tooltip = null)
        {
            return _uiToolkitFields.AddMinFloatField(parent, cardTitle, label, getValue, assign, minValue, tooltip);
        }

        internal VisualElement AddLiveMinFloatField(VisualElement parent, string cardTitle, string label, Func<float> getValue, Action<float> assign, float minValue, string tooltip = null)
        {
            return _uiToolkitFields.AddLiveMinFloatField(parent, cardTitle, label, getValue, assign, minValue, tooltip);
        }

        internal VisualElement AddClampedFloatField(VisualElement parent, string cardTitle, string label, Func<float> getValue, Action<float> assign, float minValue, Func<float> getMaxValue, string tooltip = null)
        {
            return _uiToolkitFields.AddClampedFloatField(parent, cardTitle, label, getValue, assign, minValue, getMaxValue, tooltip);
        }

        internal VisualElement AddFloatSliderField(VisualElement parent, string cardTitle, string label, Func<float> getValue, Action<float> assign, float minValue, float maxValue, string tooltip = null)
        {
            return _uiToolkitFields.AddFloatSliderField(parent, cardTitle, label, getValue, assign, minValue, maxValue, tooltip);
        }

        internal VisualElement AddColorField(VisualElement parent, string cardTitle, string label, Func<Color> getValue, Action<Color> assign, string tooltip = null)
        {
            return _uiToolkitFields.AddColorField(parent, cardTitle, label, getValue, assign, tooltip);
        }

        internal VisualElement AddObjectField<T>(VisualElement parent, string cardTitle, string label, Func<T> getValue, Action<T> assign, string tooltip = null)
            where T : UnityEngine.Object
        {
            return _uiToolkitFields.AddObjectField(parent, cardTitle, label, getValue, assign, tooltip);
        }

        internal VisualElement AddTextField(VisualElement parent, string cardTitle, string label, Func<string> getValue, Action<string> assign, string tooltip = null)
        {
            return _uiToolkitFields.AddTextField(parent, cardTitle, label, getValue, assign, tooltip);
        }

        internal VisualElement AddEnumField<TEnum>(VisualElement parent, string cardTitle, string label, Func<TEnum> getValue, Action<TEnum> assign, string tooltip = null)
            where TEnum : Enum
        {
            return _uiToolkitFields.AddEnumField(parent, cardTitle, label, getValue, assign, tooltip);
        }

        internal void RegisterConditionalElement(VisualElement element, Func<bool> isVisible)
        {
            _uiToolkitView.RegisterConditionalElement(element, isVisible);
        }

        internal void RegisterUiToolkitRefresh(Action refresh)
        {
            _uiToolkitView.RegisterRefresh(refresh);
        }

        internal void ClampBounceDistanceToCameraLimit()
        {
            var pathTracingSettings = Asset.PathTracingSettings;

            if (pathTracingSettings == null)
            {
                return;
            }

            var primaryRayDistanceLimit = GetGameCameraFarDistance(float.PositiveInfinity);

            if (float.IsPositiveInfinity(primaryRayDistanceLimit) || pathTracingSettings.MaxBounceDistance <= primaryRayDistanceLimit)
            {
                return;
            }

            Undo.RecordObject(Asset, "Clamp Max Bounce Distance");

            pathTracingSettings.MaxBounceDistance = primaryRayDistanceLimit;

            Asset.ValidateForEditor();
            EditorUtility.SetDirty(Asset);
        }

        private void EnsureUiToolkitInfrastructure()
        {
            if (_uiToolkitView == null)
            {
                _chrome ??= new EditorChrome();
                _chrome.EnsureStyles();
                _uiToolkitView = new EditorUiToolkitView(
                    _chrome,
                    () => EnsureAssetState(Asset),
                    Repaint,
                    () => Asset);
            }

            _uiToolkitFields ??= new EditorUiToolkitFields(_uiToolkitView, this);
        }

        void IEditorUiToolkitValueSink.CommitUiToolkitValueChange<T>(string cardTitle, string label, T newValue, Action<T> assign)
        {
            CommitUiToolkitValueChange(cardTitle, label, newValue, assign);
        }

        private void CommitUiToolkitValueChange<T>(string cardTitle, string label, T newValue, Action<T> assign)
        {
            if (_uiToolkitView?.IsRefreshing == true)
            {
                return;
            }

            var asset = Asset;

            if (asset == null || assign == null)
            {
                return;
            }

            Undo.RecordObject(asset, "Modify " + label);
            assign(newValue);
            asset.ValidateForEditor();
            EditorUtility.SetDirty(asset);

            RefreshUiToolkitState();
            Repaint();
        }

        private void RefreshUiToolkitState()
        {
            _uiToolkitView?.Refresh(() => EnsureAssetState(Asset));
        }

    }
}
