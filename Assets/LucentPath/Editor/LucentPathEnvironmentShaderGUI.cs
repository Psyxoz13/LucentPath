using UnityEditor;
using UnityEngine;

namespace LucentPath.EditorUi.Materials
{
    public sealed class LucentPathEnvironmentShaderGUI : LucentPathMaterialShaderGUI
    {
        private bool _surfaceShown = true;
        private bool _motionShown = true;

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            BindEditor(materialEditor, properties);
            var foliage = Find("_LeafScatterWeight", properties) != null;
            var material = materialEditor.target as Material;
            var name = material != null && material.shader != null ? material.shader.name : "Path Tracing RP";
            _chrome.DrawFullWidthHeader(name, foliage ? "Leaf coverage, scattering and wind." : "Water transmission, surface and current.");

            DrawSection(foliage ? "Foliage" : "Water", foliage ? "Leaf surface and light transport." : "Water column and surface response.",
                () => _surfaceShown, value => _surfaceShown = value, () =>
                {
                    if (foliage)
                    {
                        DrawCard("Leaf Surface", "Color, silhouette and shading normals.", DrawLeafSurface);
                        DrawCard("Scattering", "Diffuse light reflected and transmitted by the leaf.", DrawScattering);
                    }
                    else
                    {
                        DrawCard("Water Column", "Transmission tint and suspended matter.", DrawWaterColumn);
                        DrawCard("Surface", "Refraction and ripple roughness.", DrawSurface);
                    }
                });

            DrawSection(foliage ? "Wind" : "Current", foliage ? "Leaf flutter." : "Water flow.",
                () => _motionShown, value => _motionShown = value,
                () => DrawCard(foliage ? "Flutter" : "Flow", "Speed, strength, scale and direction.", DrawMotion));
        }

        private void DrawLeafSurface()
        {
            var baseMap = Find("_BaseMap", _properties);
            _chrome.DrawTexturePropertySingleLine(_materialEditor, new GUIContent("Leaf Albedo"), baseMap, Find("_BaseColor", _properties));
            _materialEditor.TextureScaleOffsetProperty(baseMap);

            DrawToggle(Find("_AlphaTestedShadows", _properties), new GUIContent("Alpha-Tested Shadows",
                "When disabled, shadow rays pass through this foliage. Camera and reflection rays still use the silhouette."));
            var source = Find("_AlphaSource", _properties);
            DrawProperty(source);
            if (source.hasMixedValue || source.floatValue != 1f)
                _chrome.DrawTexturePropertySingleLine(_materialEditor, new GUIContent("Silhouette (R)"), Find("_CoverageMap", _properties));
            DrawProperty(Find("_Cutoff", _properties));
            _chrome.DrawTexturePropertySingleLine(_materialEditor, new GUIContent("Leaf Normal"), Find("_BumpMap", _properties));
            DrawProperty(Find("_BumpScale", _properties));
            DrawProperty(Find("_OpenPbrSpecularRoughness", _properties));
            DrawProperty(Find("_OpenPbrSpecularWeight", _properties));
        }

        private void DrawScattering()
        {
            DrawProperty(Find("_LeafScatterColor", _properties));
            DrawProperty(Find("_LeafScatterWeight", _properties));
            DrawProperty(Find("_LeafForwardFraction", _properties));
        }

        private void DrawWaterColumn()
        {
            DrawProperty(Find("_WaterColor", _properties));
            DrawProperty(Find("_WaterDepth", _properties));
            DrawProperty(Find("_WaterBodyColor", _properties));
            DrawProperty(Find("_WaterTurbidity", _properties));
        }

        private void DrawSurface()
        {
            DrawProperty(Find("_OpenPbrSpecularIOR", _properties));
            DrawProperty(Find("_OpenPbrSpecularRoughness", _properties));
        }

        private void DrawMotion()
        {
            DrawProperty(Find("_MotionSpeed", _properties));
            DrawProperty(Find("_MotionStrength", _properties));
            DrawProperty(Find("_MotionScale", _properties));
            DrawProperty(Find("_MotionDirection", _properties));
        }
    }
}
