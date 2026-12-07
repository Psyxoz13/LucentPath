using LucentPath.Rendering.Settings;
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Streamline
{
    internal static class LucentPathFrameGeneration
    {
        private const int DynamicModeNotSupported = unchecked((int)0x80070032);
        private const int PresentationTimeout = unchecked((int)0x800705B4);
        private static readonly bool _isHosted = Application.platform == RuntimePlatform.WindowsPlayer &&
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LUCENTPATH_FRAMEGEN_PRESENTER"));

        internal static bool IsHosted => _isHosted;

        internal static bool IsActive(StreamlineSettings settings) =>
            _isHosted && _loggedError != PresentationTimeout && settings?.IsFrameGenerationEnabled == true;

        internal static StreamlineFrameGenerationMode GetMode(StreamlineSettings settings) =>
            IsActive(settings) ? settings.FrameGeneration : StreamlineFrameGenerationMode.Off;

        private static bool _isGenerationLogged;
        private static int _loggedError;

        internal static void ReportStatus()
        {
            int status = LPStreamline_GetFrameGenStatus(out uint presented);
            if (status != _loggedError)
            {
                _loggedError = status;
                if (status == PresentationTimeout)
                    Debug.LogWarning("DLSS Frame Generation was disabled for this session after repeated presentation stalls. Unity is presenting rendered frames directly.");
                else if (status == DynamicModeNotSupported)
                    Debug.LogWarning("DLSS Dynamic Multi Frame Generation is unavailable on the active system.");
                else if (status < 0)
                    Debug.LogWarning($"DLSS Frame Generation presentation failed (0x{status:X8}).");
            }

            if (!_isGenerationLogged && presented > 1)
            {
                _isGenerationLogged = true;
                Debug.Log($"DLSS Frame Generation presented {presented} frames for one rendered frame.");
            }
        }

        [DllImport("LucentPathStreamline", CallingConvention = CallingConvention.Cdecl)]
        private static extern int LPStreamline_GetFrameGenStatus(out uint presentedFrames);
    }
}
