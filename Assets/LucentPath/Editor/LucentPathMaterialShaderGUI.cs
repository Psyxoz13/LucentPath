using LucentPath.EditorUi.Core;
using UnityEditor;
using UnityEngine;

namespace LucentPath.EditorUi.Materials
{
    public abstract class LucentPathMaterialShaderGUI : ShaderGUI
    {
        protected MaterialEditor _materialEditor;
        protected MaterialProperty[] _properties;
        protected EditorChrome _chrome;
        private static readonly RectOffset _shaderCardPadding = new(10, 10, 0, 10);

        protected void DrawSection(string title, string hint, System.Func<bool> getExpanded, System.Action<bool> setExpanded, System.Action drawContent)
        {
            var current = getExpanded?.Invoke() ?? true;

            _chrome.DrawSectionShell(title, hint, current, () => setExpanded?.Invoke(current == false), drawContent);
        }

        protected void DrawCard(string title, string hint, System.Action drawContent)
        {
            _chrome.DrawCard(title, hint, _shaderCardPadding, () => _chrome.DrawWithPipelineFieldStyling(drawContent));
        }

        protected void DrawProperty(MaterialProperty property, GUIContent content = null)
        {
            if (property == null)
            {
                return;
            }

            if (property.propertyType == UnityEngine.Rendering.ShaderPropertyType.Range)
            {
                DrawRangeProperty(property, content ?? new GUIContent(property.displayName));

                return;
            }

            var label = content ?? new GUIContent(property.displayName);
            if (property.propertyType == UnityEngine.Rendering.ShaderPropertyType.Color)
            {
                var row = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                var previousWidth = EditorGUIUtility.labelWidth;
                try
                {
                    EditorGUIUtility.labelWidth = GetLabelWidth(row, label, 70f);
                    _materialEditor.DefaultShaderProperty(row, property, label.text);
                }
                finally
                {
                    EditorGUIUtility.labelWidth = previousWidth;
                }
                return;
            }

            _materialEditor.ShaderProperty(property, label);
        }

        private void DrawRangeProperty(MaterialProperty property, GUIContent content)
        {
            var limits = property.rangeLimits;
            var rowRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            var previousMixedValue = EditorGUI.showMixedValue;
            var previousWidth = EditorGUIUtility.labelWidth;

            try
            {
                EditorGUI.showMixedValue = property.hasMixedValue;
                EditorGUIUtility.labelWidth = GetLabelWidth(rowRect, content, 100f);

                EditorGUI.BeginChangeCheck();

                var newValue = EditorGUI.Slider(rowRect, content, property.floatValue, limits.x, limits.y);

                if (EditorGUI.EndChangeCheck() == false)
                {
                    return;
                }

                _materialEditor.RegisterPropertyChangeUndo(content?.text ?? property.displayName);

                property.floatValue = newValue;
            }
            finally
            {
                EditorGUI.showMixedValue = previousMixedValue;
                EditorGUIUtility.labelWidth = previousWidth;
            }
        }

        protected MaterialProperty Find(string name, MaterialProperty[] properties)
        {
            return FindProperty(name, properties, false);
        }

        protected void BindEditor(MaterialEditor editor, MaterialProperty[] properties)
        {
            _materialEditor = editor;
            _properties = properties;
            EnsureStyles();
        }

        protected void DrawToggle(MaterialProperty property, GUIContent content = null)
        {
            if (property == null)
                return;

            var label = content ?? new GUIContent(property.displayName);
            var row = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            var previousWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = GetLabelWidth(row, label, EditorGUIUtility.singleLineHeight + 2f);
                _materialEditor.ShaderProperty(row, property, label);
            }
            finally
            {
                EditorGUIUtility.labelWidth = previousWidth;
            }
        }

        private static float GetLabelWidth(Rect row, GUIContent label, float fieldWidth)
        {
            var indent = EditorGUI.IndentedRect(row).x - row.x;
            var textWidth = Mathf.Ceil(EditorStyles.label.CalcSize(label).x) + indent + 6f;
            return Mathf.Min(Mathf.Max(EditorGUIUtility.labelWidth, textWidth), Mathf.Max(1f, row.width - fieldWidth));
        }

        private void EnsureStyles()
        {
            _chrome ??= new EditorChrome(useSdfCardRounding: true);

            _chrome.EnsureStyles();
        }

        protected static bool IsEnabled(MaterialProperty property)
        {
            return property != null && (property.hasMixedValue || property.floatValue > .5f);
        }
    }
}
