using System;
using System.Collections.Generic;
using LucentPath.Rendering.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    internal static class LucentPathRenderingDebugger
    {
        internal enum TaaView
        {
            Final,
            BeforeTaa,
            HistoryWeight,
            HistoryClamp
        }

        private sealed class CameraInfo
        {
            public LucentPathDebugVisualizationMode? DebugView;
            public TaaView TaaInspection;
            public LucentCameraRenderSettings Settings;
            public bool HasRendered;
            public string RequestedReconstruction;
            public string ActiveReconstruction;
            public string LastReset;
            public int ResetCount;
            public DlssRenderPlan Plan;
            public string Shading;
        }

        private static readonly Dictionary<EntityId, CameraInfo> _cameras = new();
        private static Camera _selectedCamera;
        private static Camera SelectedCamera => _selectedCamera != null ? _selectedCamera : Camera.main;
        private static CameraInfo SelectedInfo =>
            SelectedCamera is { } camera && camera != null && _cameras.TryGetValue(camera.GetEntityId(), out var info) ? info : null;

        public static void Register()
        {
            if (!Debug.isDebugBuild)
                return;

            var manager = DebugManager.instance;
            if (manager.GetPanel("LucentPath") != null)
                return;

            var panel = manager.GetPanel("LucentPath", createIfNull: true);
            panel.children.Add(new DebugUI.CameraSelector
            {
                getter = () => SelectedCamera,
                setter = value => _selectedCamera = value as Camera
            });

            var views = Enum.GetNames(typeof(LucentPathDebugVisualizationMode));
            var names = new GUIContent[views.Length + 1];
            var values = new int[names.Length];
            names[0] = new GUIContent("Renderer Default");
            values[0] = -1;
            for (int i = 0; i < views.Length; ++i)
            {
                names[i + 1] = new GUIContent(views[i]);
                values[i + 1] = i;
            }

            panel.children.Add(new DebugUI.EnumField
            {
                displayName = "Debug View",
                enumNames = names,
                enumValues = values,
                getter = GetDebugView,
                setter = SetDebugView,
                getIndex = () => GetDebugView() + 1,
                setIndex = _ => { }
            });
            panel.children.Add(new DebugUI.EnumField
            {
                displayName = "Native TAA Inspection",
                enumNames = new[] { new GUIContent("Final"), new GUIContent("Before TAA (jittered)"),
                    new GUIContent("History Weight"), new GUIContent("History Clamp") },
                enumValues = new[] { 0, 1, 2, 3 },
                getter = () => (int)(SelectedInfo?.TaaInspection ?? TaaView.Final),
                setter = SetTaaInspection,
                getIndex = () => (int)(SelectedInfo?.TaaInspection ?? TaaView.Final),
                setIndex = _ => { }
            });
            AddValue(panel, "Reconstruction Requested", info => info.RequestedReconstruction);
            AddValue(panel, "Reconstruction Active", info => info.ActiveReconstruction);
            AddValue(panel, "Render / Output", info =>
                $"{info.Plan.InputWidth}×{info.Plan.InputHeight} / {info.Plan.OutputWidth}×{info.Plan.OutputHeight}");
            AddValue(panel, "DLSS Mode", info => info.Plan.Quality.ToString());
            AddValue(panel, "Shading", info => info.Shading);
            AddValue(panel, "Samples Per Pixel", info => info.Settings.SamplesPerPixel);
            AddValue(panel, "Bounces (Surface / Reflection / Transmission)", info =>
                $"{info.Settings.SurfaceBounces} / {info.Settings.ReflectionBounces} / {info.Settings.TransmissionBounces}");
            AddValue(panel, "Russian Roulette Start", info => info.Settings.RussianRouletteStart);
            AddValue(panel, "Roulette Timing", info => info.Settings.RouletteTiming.ToString());
            AddValue(panel, "Distance Roulette", info =>
            {
                var range = info.Settings.DistanceRoulette;
                if (range.z <= 0f)
                    return "Off";
                if (info.Settings.SurfaceBounces <= info.Settings.RussianRouletteStart)
                    return "Outside surface bounce budget";
                return $"{range.x:g4} – {range.y:g4} units at {range.z:P1}";
            });
            AddValue(panel, "Native Late Passes (Surface / Reflection / Transmission)", info =>
                info.ActiveReconstruction == "DLSS Ray Reconstruction" ? "Bypassed by Ray Reconstruction" :
                    $"{info.Settings.SurfaceAtrousIterations - 1} / {info.Settings.ReflectionAtrousIterations - 1} / {info.Settings.TransmissionAtrousIterations - 1}");
            AddValue(panel, "Sampling Profile Override", info => info.Settings.HasSamplingOverride ? "Active" : "Renderer default");
            AddValue(panel, "Light Paths Profile Override", info => info.Settings.HasLightPathsOverride ? "Active" : "Renderer default");
            AddValue(panel, "Native Denoiser Profile Override", info => info.Settings.HasDenoiserOverride ? "Active" : "Renderer default");
            AddValue(panel, "Bloom Intensity", info => info.Settings.Bloom.Intensity);
            AddValue(panel, "Tonemapping", info => info.Settings.TonemapMode);
            AddValue(panel, "History Resets", info => info.ResetCount);
            AddValue(panel, "Last History Reset", info => info.LastReset);
        }

        public static LucentPathDebugVisualizationMode ResolveDebugView(Camera camera, LucentPathDebugVisualizationMode fallback) =>
            Debug.isDebugBuild && camera != null && _cameras.TryGetValue(camera.GetEntityId(), out var info) ? info.DebugView ?? fallback : fallback;

        public static TaaView ResolveTaaView(Camera camera) =>
            Debug.isDebugBuild && camera != null && _cameras.TryGetValue(camera.GetEntityId(), out var info) ? info.TaaInspection : TaaView.Final;

        public static void Record(Camera camera, LucentCameraRenderSettings settings, string requested, string active, string reset,
            DlssRenderPlan plan, bool checkerboard, bool adaptive)
        {
            if (!Debug.isDebugBuild)
                return;

            var info = GetCameraInfo(camera);
            info.Settings = settings;
            info.Plan = plan;
            info.Shading = checkerboard ? (adaptive ? "Adaptive + Checkerboard" : "Checkerboard") :
                adaptive ? "Adaptive" : "Full Rate";
            info.RequestedReconstruction = requested;
            info.ActiveReconstruction = active;
            info.HasRendered = true;
            if (reset != null)
            {
                info.LastReset = reset;
                ++info.ResetCount;
            }
        }

        private static int GetDebugView() => (int?)SelectedInfo?.DebugView ?? -1;

        private static void SetDebugView(int value)
        {
            var camera = SelectedCamera;
            if (camera == null)
                return;

            GetCameraInfo(camera).DebugView = value < 0 ? null : (LucentPathDebugVisualizationMode)value;
            RepaintViews();
        }

        private static void SetTaaInspection(int value)
        {
            var camera = SelectedCamera;
            if (camera == null)
                return;

            GetCameraInfo(camera).TaaInspection = (TaaView)value;
            RepaintViews();
        }

        private static void RepaintViews()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            UnityEditor.SceneView.RepaintAll();
#endif
        }

        private static CameraInfo GetCameraInfo(Camera camera)
        {
            var id = camera.GetEntityId();
            if (_cameras.TryGetValue(id, out var info))
                return info;

            using var pooled = UnityEngine.Pool.ListPool<EntityId>.Get(out var destroyed);
            foreach (var otherId in _cameras.Keys)
            {
                if (Resources.EntityIdToObject(otherId) == null)
                    destroyed.Add(otherId);
            }
            foreach (var otherId in destroyed)
                _cameras.Remove(otherId);

            info = new CameraInfo();
            _cameras.Add(id, info);
            return info;
        }

        private static void AddValue(DebugUI.Panel panel, string label, Func<CameraInfo, object> read)
        {
            panel.children.Add(new DebugUI.Value
            {
                displayName = label,
                getter = () => SelectedInfo is { HasRendered: true } info ? read(info) ?? "—" : "Camera has not rendered"
            });
        }
    }
}
