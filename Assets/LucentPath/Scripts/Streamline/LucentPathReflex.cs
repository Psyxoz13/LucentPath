using LucentPath.Rendering;
using LucentPath.Rendering.Settings;
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;

namespace LucentPath.Streamline
{
    internal static class LucentPathReflex
    {
        private enum PclMarker : uint
        {
            SimulationStart,
            SimulationEnd,
            RenderSubmitStart,
            RenderSubmitEnd
        }

        private struct FrameStart { }
        private struct SimulationStart { }
        private struct RenderStart { }
        private struct RenderEnd { }

        private static LucentPathRendererSettings _settings;
        private static StreamlineReflexMode? _configuredMode;
        private static bool _isInstalled;
        private static bool _isTracking;
        private static bool _isBeginFrameErrorLogged;
        private static int _frameIndex = -1;
        internal static int CurrentFrameIndex => _frameIndex;

        internal static void Attach(LucentPathRendererSettings settings)
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer || Application.isBatchMode ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                return;

            if (_isInstalled)
            {
                if (_settings != settings)
                {
                    _settings = settings;
                    _configuredMode = null;
                }

                return;
            }

            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (!Insert<FrameStart>(ref loop, typeof(Initialization), BeginFrame, false) ||
                !Insert<SimulationStart>(ref loop, typeof(FixedUpdate), BeginSimulation, false) ||
                !Insert<RenderStart>(ref loop, typeof(PostLateUpdate.FinishFrameRendering), BeginRender, false) ||
                !Insert<RenderEnd>(ref loop, typeof(PostLateUpdate.FinishFrameRendering), EndRender, true))
            {
                Debug.LogWarning("NVIDIA Reflex could not find the required PlayerLoop phases.", settings);
                return;
            }

            _settings = settings;
            PlayerLoop.SetPlayerLoop(loop);
            _isInstalled = true;
        }

        internal static int GetReconstructionFrameIndex(Camera camera)
        {
            if (_frameIndex >= 0 && camera.cameraType == CameraType.Game && camera.targetTexture == null)
                return _frameIndex;

            return LucentPathStreamlineNative.GetNextFrameIndex();
        }

        private static void BeginFrame()
        {
            _frameIndex = -1;
            if (_settings == null || _settings.StreamlineSettings == null)
                return;

            var settings = _settings.StreamlineSettings;
            var mode = settings.ResolveReflexMode(LucentPathFrameGeneration.IsActive(settings));
            if (_configuredMode != mode)
            {
                _configuredMode = mode;
                _isTracking = Configure(mode);
            }

            if (!_isTracking)
                return;

            if (LucentPathFrameGeneration.IsActive(_settings.StreamlineSettings))
                LucentPathFrameGeneration.ReportStatus();

            int index = LucentPathStreamlineNative.GetNextFrameIndex();
            if (LPStreamline_BeginReflexFrame((uint)index) != 0)
            {
                _frameIndex = index;
                _isBeginFrameErrorLogged = false;
            }
            else if (!_isBeginFrameErrorLogged)
            {
                _isBeginFrameErrorLogged = true;
                Debug.LogWarning("NVIDIA Reflex could not start latency tracking for this frame.", _settings);
            }
        }

        private static bool Configure(StreamlineReflexMode mode)
        {
            if (!LucentPathStreamlineNative.TryInitialize(
                    _settings.StreamlineSettings, _settings.DlssSettings?.ProjectId, out string error))
            {
                Debug.LogWarning($"NVIDIA Reflex initialization failed. {error}", _settings);
                return false;
            }

            try
            {
                int capabilities = LPStreamline_ConfigureReflex((int)mode);
                bool lowLatencyAvailable = (capabilities & 1) != 0;
                bool pclAvailable = (capabilities & 2) != 0;
                if (mode != StreamlineReflexMode.Off && !lowLatencyAvailable)
                    Debug.LogWarning("NVIDIA Reflex Low Latency is unavailable on the active graphics device.", _settings);
                if (pclAvailable && (capabilities & 4) == 0)
                    Debug.LogWarning("NVIDIA PCL could not register its Windows latency ping.", _settings);

                return lowLatencyAvailable || pclAvailable;
            }
            catch (EntryPointNotFoundException ex)
            {
                Debug.LogWarning($"NVIDIA Reflex requires the updated LucentPathStreamline DLL. {ex.Message}", _settings);
                return false;
            }
        }

        private static void BeginSimulation() => Mark(PclMarker.SimulationStart);

        private static void BeginRender()
        {
            Mark(PclMarker.SimulationEnd);
            Mark(PclMarker.RenderSubmitStart);
        }

        private static void EndRender() => Mark(PclMarker.RenderSubmitEnd);

        private static void Mark(PclMarker marker)
        {
            if (_frameIndex >= 0)
                LPStreamline_SetPclMarker((uint)_frameIndex, marker);
        }

        private static bool Insert<T>(ref PlayerLoopSystem parent, Type anchor, PlayerLoopSystem.UpdateFunction update, bool after)
        {
            var systems = parent.subSystemList;
            if (systems == null)
                return false;

            for (int i = 0; i < systems.Length; ++i)
            {
                if (systems[i].type == anchor)
                {
                    int slot = i + (after ? 1 : 0);
                    var expanded = new PlayerLoopSystem[systems.Length + 1];
                    Array.Copy(systems, expanded, slot);
                    expanded[slot] = new PlayerLoopSystem { type = typeof(T), updateDelegate = update };
                    Array.Copy(systems, slot, expanded, slot + 1, systems.Length - slot);
                    parent.subSystemList = expanded;
                    return true;
                }

                var child = systems[i];
                if (Insert<T>(ref child, anchor, update, after))
                {
                    var expanded = (PlayerLoopSystem[])systems.Clone();
                    expanded[i] = child;
                    parent.subSystemList = expanded;
                    return true;
                }
            }

            return false;
        }

        [DllImport("LucentPathStreamline", CallingConvention = CallingConvention.Cdecl)]
        private static extern int LPStreamline_ConfigureReflex(int mode);

        [DllImport("LucentPathStreamline", CallingConvention = CallingConvention.Cdecl)]
        private static extern int LPStreamline_BeginReflexFrame(uint frameIndex);

        [DllImport("LucentPathStreamline", CallingConvention = CallingConvention.Cdecl)]
        private static extern void LPStreamline_SetPclMarker(uint frameIndex, PclMarker marker);
    }
}
