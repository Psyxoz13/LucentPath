using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace LucentPath.Editor
{
    internal sealed class WindowsFrameGenerationBuild : IPreprocessBuildWithContext, IPostprocessBuildWithContext
    {
        private const string _nativeProject = "Native/LucentPathStreamline";
        private const string _nativeBuild = "Library/LucentPathFrameGenHost";
        private const string _hostName = "LucentPathFrameGenHost.exe";

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);
        private static string HostPath => Path.Combine(ProjectRoot, _nativeBuild, "Release", _hostName);

        public int callbackOrder => int.MaxValue;

        public void OnPreprocessBuild(BuildCallbackContext context)
        {
            if (!RequiresHost(context))
                return;

            if (Application.platform != RuntimePlatform.WindowsEditor)
                throw new BuildFailedException("Building LucentPath with DLSS Frame Generation requires the Windows Unity Editor.");

            if (Array.IndexOf(PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64), GraphicsDeviceType.Direct3D12) < 0)
                throw new BuildFailedException("Add Direct3D12 to Graphics APIs for Windows to build with DLSS Frame Generation.");

            try
            {
                string cmake = FindCMake();
                RunCommand(cmake, $"-S \"{Path.Combine(ProjectRoot, _nativeProject)}\" -B \"{Path.Combine(ProjectRoot, _nativeBuild)}\" -A x64");
                RunCommand(cmake, $"--build \"{Path.Combine(ProjectRoot, _nativeBuild)}\" --config Release --target LucentPathFrameGenHost");
                if (!File.Exists(HostPath))
                    throw new FileNotFoundException("CMake did not produce the LucentPath host.", HostPath);
            }
            catch (Exception exception)
            {
                throw new BuildFailedException($"Could not build the LucentPath Windows host. {exception.Message}");
            }
        }

        public void OnPostprocessBuild(BuildCallbackContext context)
        {
            if (!IsWindowsPlayerBuild(context) || context.Report.summary.result != BuildResult.Succeeded)
                return;

            string executable = Path.GetFullPath(context.Report.summary.outputPath);
            string directory = Path.GetDirectoryName(executable);
            string dataDirectory = Path.Combine(directory, Path.GetFileNameWithoutExtension(executable) + "_Data");
            string stagedHost = executable + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                if (!Directory.Exists(dataDirectory) || !File.Exists(Path.Combine(directory, "UnityPlayer.dll")))
                    throw new IOException("The Windows Player output is missing UnityPlayer.dll or its _Data folder.");

                string plugins = Path.Combine(dataDirectory, "Plugins", "x86_64");
                File.Copy(Path.Combine(plugins, "nvngx_dlssd.dll"), Path.Combine(directory, "nvngx_dlssd.dll"), true);
                if (!LucentPathBuildSettings.instance.IncludeFrameGeneration)
                    return;

                File.Copy(Path.Combine(plugins, "nvngx_dlssg.dll"), Path.Combine(directory, "nvngx_dlssg.dll"), true);
                string windowMode = PlayerSettings.fullScreenMode switch
                {
                    FullScreenMode.FullScreenWindow or FullScreenMode.ExclusiveFullScreen => "fullscreen",
                    FullScreenMode.MaximizedWindow => "maximized",
                    _ => "windowed"
                };
                File.WriteAllText(Path.Combine(dataDirectory, "lucentpath-window-mode.txt"), windowMode);

                File.Copy(HostPath, stagedHost);
                File.Replace(stagedHost, executable, null, true);
                Debug.Log($"LucentPath: installed the DLSS Frame Generation host as {executable}.");
            }
            catch (Exception exception)
            {
                throw new BuildFailedException($"Could not install the LucentPath Windows runtime. {exception.Message}");
            }
            finally
            {
                if (File.Exists(stagedHost))
                    File.Delete(stagedHost);
            }
        }

        private static bool RequiresHost(BuildCallbackContext context) =>
            IsWindowsPlayerBuild(context) && LucentPathBuildSettings.instance.IncludeFrameGeneration;

        private static bool IsWindowsPlayerBuild(BuildCallbackContext context)
        {
            if (!context.IsPlayerBuild || context.Report.summary.platform != BuildTarget.StandaloneWindows64)
                return false;

            var summary = context.Report.summary;
            return (summary.options & BuildOptions.BuildScriptsOnly) == 0 &&
                string.Equals(Path.GetExtension(summary.outputPath), ".exe", StringComparison.OrdinalIgnoreCase);
        }

        private static string FindCMake()
        {
            string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft Visual Studio", "Installer", "vswhere.exe");
            if (File.Exists(vswhere))
            {
                string cmake = RunCommand(vswhere,
                    "-latest -products * -requires Microsoft.VisualStudio.Component.VC.CMake.Project " +
                    "-find Common7\\IDE\\CommonExtensions\\Microsoft\\CMake\\CMake\\bin\\cmake.exe").Trim();
                if (File.Exists(cmake))
                    return cmake;
            }

            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string directory in path.Split(Path.PathSeparator))
            {
                string cmake = Path.Combine(directory.Trim().Trim('"'), "cmake.exe");
                if (File.Exists(cmake))
                    return Path.GetFullPath(cmake);
            }

            throw new FileNotFoundException("Install Visual Studio with Desktop development with C++ and C++ CMake tools for Windows.");
        }

        private static string RunCommand(string program, string arguments)
        {
            var startInfo = new ProcessStartInfo(program, arguments)
            {
                WorkingDirectory = ProjectRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = Process.Start(startInfo);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.WaitForExit();

            string stdout = output.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"{Path.GetFileName(program)} exited with code {process.ExitCode}.\n{stdout}{errors.GetAwaiter().GetResult()}");

            return stdout;
        }
    }
}
