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
        protected override void DrawSceneOverride()
        {
            var adaptive = Unpack(serializedObject.FindProperty(nameof(LucentSamplingVolume.AdaptiveSampling)));
            if (!adaptive.overrideState.boolValue || adaptive.value.boolValue ||
                adaptive.overrideState.hasMultipleDifferentValues || adaptive.value.hasMultipleDifferentValues)
            {
                base.DrawSceneOverride();
                return;
            }

            PropertyField(Unpack(serializedObject.FindProperty(nameof(LucentSamplingVolume.SamplesPerPixel))));
            PropertyField(adaptive);
        }

        protected override void DrawRendererDefaults(SerializedObject renderer)
        {
            var path = renderer.FindProperty(nameof(LucentPathRendererSettings.PathTracingSettings));
            EditorGUILayout.IntSlider(path.FindPropertyRelative(nameof(PathTracingSettings.SamplesPerPixel)), 1, 8);
            var adaptive = renderer.FindProperty(nameof(LucentPathRendererSettings.SamplerSettings))
                .FindPropertyRelative(nameof(SamplerSettings.Adaptive));
            var enabled = adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.IsEnabled));
            EditorGUILayout.PropertyField(enabled, new GUIContent("Adaptive Sampling", "Allocate paths by visibility and history with the Native denoiser. Full Rate, REBLUR and Ray Reconstruction use dense input."));
            if (enabled.boolValue)
                DrawAdaptiveSettings(adaptive);

            using var card = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            var checkerboard = renderer.FindProperty(nameof(LucentPathRendererSettings.CheckerboardSettings));
            var pattern = checkerboard.FindPropertyRelative(nameof(CheckerboardSettings.IsEnabled));
            EditorGUILayout.PropertyField(pattern, new GUIContent("Checkerboard", "With Adaptive Sampling, shade only the current diagonal after budget allocation. A 55% budget shades about 27.5% of the frame."));
            if (pattern.boolValue && !enabled.boolValue)
                EditorGUILayout.IntSlider(checkerboard.FindPropertyRelative(nameof(CheckerboardSettings.FullRateHistoryFrames)),
                    0, 64, new GUIContent("Full Rate (frames)", "Shade pixels with shorter history every frame."));
        }

        private static void DrawAdaptiveSettings(SerializedProperty adaptive)
        {
            var total = adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.ShadedPixels));
            EditorGUILayout.IntSlider(total, 25, 100, new GUIContent("Pixel Budget (%)", "Pixel budget before checkerboard. Each shaded pixel receives the selected SPP. At 100% the weights have no effect."));
            var baseline = adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.UniformCoverage));
            baseline.intValue = Mathf.Clamp(baseline.intValue, 25, total.intValue);
            EditorGUILayout.IntSlider(baseline, 25, total.intValue, new GUIContent("Uniform Sampling (%)", "Reserved within the total. A 50% reserve refreshes complete blocks in two frames, or four with checkerboard. Set below Pixel Budget to leave room for adaptive updates."));
            EditorGUILayout.Space(12);
            EditorGUILayout.LabelField(new GUIContent("Sampling Priorities", "Newly visible surfaces take priority. Weights split the remaining budget. Unused shares are redistributed. With all weights at zero, allocation follows pixel counts."), EditorStyles.boldLabel);
            EditorGUILayout.Space(4);
            var thinWeight = adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.ThinWeight));
            EditorGUILayout.IntSlider(thinWeight, 0, 100, new GUIContent("Thin Geometry", "Relative share for a center mismatch or a mixed surface visible in very few coverage taps."));
            var edgeWeight = adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.EdgeWeight));
            EditorGUILayout.IntSlider(edgeWeight, 0, 100, new GUIContent("Object Edges", "Relative share for remaining silhouettes and their immediate neighbors."));
            var youngWeight = adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.YoungWeight));
            EditorGUILayout.IntSlider(youngWeight, 0, 100, new GUIContent("Short History", "Relative share for non-edge pixels with short history."));
            var interiorWeight = adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.InteriorWeight));
            EditorGUILayout.IntSlider(interiorWeight, 0, 100, new GUIContent("Stable History", "Relative share for the remaining pixels, including interiors with stable history."));
            EditorGUILayout.Space(12);
            EditorGUILayout.LabelField("Priority Rules", EditorStyles.boldLabel);
            EditorGUILayout.Space(4);
            EditorGUILayout.IntSlider(adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.ThinCoverage)), 0, 3,
                new GUIContent("Thin Geometry ≤ N/4 px", "At 2, a mixed edge pixel uses the Thin Geometry weight if 0, 1 or 2 of 4 visibility samples hit the shaded object. At 3 hits it uses Object Edges. Raising the threshold includes more edges. A center mismatch always counts as thin."));
            EditorGUILayout.IntSlider(adaptive.FindPropertyRelative(nameof(AdaptiveSamplingSettings.HistoryFrames)), 0, 64,
                new GUIContent("Short History < N frames", "At 16, non-edge surfaces use the Short History weight until their history reaches 16 frames, then Stable History. Raise this to keep the first weight longer. Zero skips Short History. Neither threshold changes the pixel budget."));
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
