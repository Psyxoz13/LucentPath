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
        protected override void DrawRendererDefaults(SerializedObject renderer)
        {
            var path = renderer.FindProperty(nameof(LucentPathRendererSettings.PathTracingSettings));
            EditorGUILayout.IntSlider(path.FindPropertyRelative(nameof(PathTracingSettings.SamplesPerPixel)), 1, 8);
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
