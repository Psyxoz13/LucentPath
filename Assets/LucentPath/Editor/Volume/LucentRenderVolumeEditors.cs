using LucentPath.Rendering;
using LucentPath.Rendering.Settings;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Editor.Volume
{
    [VolumeParameterDrawer(typeof(LucentSampleBudgetParameter))]
    internal sealed class LucentSampleBudgetDrawer : LucentBudgetParameterDrawer { }

    [VolumeParameterDrawer(typeof(LucentSteppedIntParameter))]
    internal sealed class LucentSteppedBudgetDrawer : LucentBudgetParameterDrawer { }

    internal abstract class LucentBudgetParameterDrawer : VolumeParameterDrawer
    {
        public override bool OnGUI(SerializedDataParameter parameter, GUIContent title)
        {
            var limits = parameter.GetObjectRef<LucentClampedBudgetParameter>();
            var line = EditorGUILayout.GetControlRect();
            EditorGUI.BeginProperty(line, title, parameter.value);
            EditorGUI.IntSlider(line, parameter.value, limits.Min, limits.Max, title);
            EditorGUI.EndProperty();
            return true;
        }
    }

    internal abstract class LucentRenderDefaultsVolumeEditor<T> : VolumeComponentEditor where T : VolumeComponent
    {
        public sealed override void OnInspectorGUI()
        {
            var profile = VolumeManager.instance.globalDefaultProfile;
            if (profile == null || !profile.TryGet<T>(out var component) || component != target)
            {
                DrawSceneOverride();
                return;
            }

            var renderer = FindRenderer();
            if (renderer == null)
            {
                EditorGUILayout.HelpBox("Select a LucentPath renderer as the default renderer in the active URP asset.", MessageType.Info);
                return;
            }

            using var rendererSettings = new SerializedObject(renderer);
            DrawRendererDefaults(rendererSettings);
            if (rendererSettings.ApplyModifiedProperties())
                EditorApplication.QueuePlayerLoopUpdate();
        }

        protected abstract void DrawRendererDefaults(SerializedObject renderer);

        protected virtual void DrawSceneOverride() => base.OnInspectorGUI();

        private static LucentPathRendererData FindRenderer()
        {
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp)
                return null;

            using var pipeline = new SerializedObject(urp);
            var renderers = urp.rendererDataList;
            var defaultIndex = pipeline.FindProperty("m_DefaultRendererIndex").intValue;
            if (defaultIndex >= 0 && defaultIndex < renderers.Length && renderers[defaultIndex] is LucentPathRendererData defaultRenderer)
                return defaultRenderer;

            LucentPathRendererData result = null;
            foreach (var renderer in renderers)
            {
                if (renderer is not LucentPathRendererData lucentPath || lucentPath == result)
                    continue;

                if (result != null)
                    return null;

                result = lucentPath;
            }
            return result;
        }
    }

    [CustomEditor(typeof(LucentSamplingVolume))]
    internal sealed class LucentSamplingVolumeEditor : LucentRenderDefaultsVolumeEditor<LucentSamplingVolume>
    {
        private readonly System.Collections.Generic.Dictionary<string, (SerializedDataParameter parameter, GUIContent label)> _fields = new();

        public override void OnEnable()
        {
            _fields.Clear();
            foreach (var field in typeof(LucentSamplingVolume).GetFields())
            {
                if (!typeof(VolumeParameter).IsAssignableFrom(field.FieldType))
                    continue;

                var parameter = Unpack(serializedObject.FindProperty(field.Name));
                var label = parameter.GetAttribute<InspectorNameAttribute>()?.displayName ?? parameter.displayName;
                _fields.Add(field.Name, (parameter, new GUIContent(label, parameter.GetAttribute<TooltipAttribute>()?.tooltip)));
            }
        }

        protected override void DrawSceneOverride() => DrawSettings(null);
        protected override void DrawRendererDefaults(SerializedObject renderer) => DrawSettings(renderer);

        private bool DrawParameter(string name, SerializedProperty setting, int? upperLimit = null)
        {
            var (parameter, label) = _fields[name];
            if (setting == null)
            {
                PropertyField(parameter, label);
                return parameter.value.propertyType != SerializedPropertyType.Boolean ||
                    parameter.overrideState.hasMultipleDifferentValues || !parameter.overrideState.boolValue ||
                    parameter.value.hasMultipleDifferentValues || parameter.value.boolValue;
            }

            if (parameter.GetObjectRef<VolumeParameter>() is LucentClampedBudgetParameter limit)
                EditorGUILayout.IntSlider(setting, limit.Min, upperLimit ?? limit.Max, label);
            else
                EditorGUILayout.PropertyField(setting, label);
            return setting.propertyType != SerializedPropertyType.Boolean || setting.boolValue;
        }

        private static void Heading(string label)
        {
            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
            EditorGUILayout.Space(4);
        }

        private void DrawSettings(SerializedObject renderer)
        {
            var path = renderer?.FindProperty(nameof(LucentPathRendererSettings.PathTracingSettings));
            DrawParameter(nameof(LucentSamplingVolume.SamplesPerPixel), path?.FindPropertyRelative(nameof(PathTracingSettings.SamplesPerPixel)));
            var adaptive = renderer?.FindProperty(nameof(LucentPathRendererSettings.SamplerSettings))
                .FindPropertyRelative(nameof(SamplerSettings.Adaptive));
            if (!DrawParameter(nameof(LucentSamplingVolume.AdaptiveSampling), adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.IsEnabled))))
                return;

            var total = adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.ShadedPixels));
            DrawParameter(nameof(LucentSamplingVolume.ShadedPixels), total);
            var uniform = adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.UniformCoverage));
            if (uniform != null && uniform.intValue > total.intValue)
                uniform.intValue = total.intValue;
            DrawParameter(nameof(LucentSamplingVolume.UniformCoverage), uniform, total?.intValue);

            Heading("Sampling Priorities");
            DrawParameter(nameof(LucentSamplingVolume.ThinWeight), adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.ThinWeight)));
            DrawParameter(nameof(LucentSamplingVolume.EdgeWeight), adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.EdgeWeight)));
            DrawParameter(nameof(LucentSamplingVolume.YoungWeight), adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.YoungWeight)));
            DrawParameter(nameof(LucentSamplingVolume.InteriorWeight), adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.InteriorWeight)));

            Heading("Priority Rules");
            DrawParameter(nameof(LucentSamplingVolume.ThinCoverage), adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.ThinCoverage)));
            DrawParameter(nameof(LucentSamplingVolume.HistoryFrames), adaptive?.FindPropertyRelative(nameof(AdaptiveSamplingSettings.HistoryFrames)));
        }
    }

    [CustomEditor(typeof(LucentLightPathsVolume))]
    internal sealed class LucentLightPathsVolumeEditor : LucentRenderDefaultsVolumeEditor<LucentLightPathsVolume>
    {
        protected override void DrawRendererDefaults(SerializedObject renderer)
        {
            var path = renderer.FindProperty(nameof(LucentPathRendererSettings.PathTracingSettings));
            EditorGUILayout.IntSlider(path.FindPropertyRelative(nameof(PathTracingSettings.SurfaceBounces)), 1, 16);
            EditorGUILayout.IntSlider(path.FindPropertyRelative(nameof(PathTracingSettings.ReflectionBounces)), 1, 16);
            EditorGUILayout.IntSlider(path.FindPropertyRelative(nameof(PathTracingSettings.TransmissionBounces)), 1, 16);
        }

        protected override void DrawSceneOverride()
        {
            EditorGUILayout.HelpBox("Bounce limits switch at 50% effective Volume weight. A change restarts the camera's lighting history.", MessageType.Info);
            base.DrawSceneOverride();
        }
    }

    [CustomEditor(typeof(LucentNativeDenoiserVolume))]
    internal sealed class LucentNativeDenoiserVolumeEditor : LucentRenderDefaultsVolumeEditor<LucentNativeDenoiserVolume>
    {
        protected override void DrawRendererDefaults(SerializedObject renderer)
        {
            var filter = renderer.FindProperty(nameof(LucentPathRendererSettings.ATrousSettings));
            DrawLatePasses(filter.FindPropertyRelative(nameof(ATrousSettings.SurfaceAtrousIterations)), "Surface Late Passes");
            DrawLatePasses(filter.FindPropertyRelative(nameof(ATrousSettings.ReflectionAtrousIterations)), "Reflection Late Passes");
            DrawLatePasses(filter.FindPropertyRelative(nameof(ATrousSettings.TransmissionAtrousIterations)), "Transmission Late Passes");
        }

        private static void DrawLatePasses(SerializedProperty iterations, string label)
        {
            EditorGUI.BeginChangeCheck();
            int latePasses = EditorGUILayout.IntSlider(label, iterations.intValue - 1, 0, 4);
            if (EditorGUI.EndChangeCheck())
                iterations.intValue = latePasses + 1;
        }

        protected override void DrawSceneOverride()
        {
            EditorGUILayout.HelpBox("Late passes switch at 50% effective Volume weight. The native denoiser runs when Ray Reconstruction is inactive.", MessageType.Info);
            base.DrawSceneOverride();
        }
    }
}
