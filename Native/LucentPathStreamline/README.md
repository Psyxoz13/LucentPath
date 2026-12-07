# LucentPath Streamline Native Plugin

This is the Unity bridge for NVIDIA Streamline Ray Reconstruction, Reflex, PCL and DLSS Frame Generation, and the optional Windows presentation host for Frame Generation.

Build:

```powershell
cmake -S Native/LucentPathStreamline -B Temp/LucentPathStreamlineBuild -DSTREAMLINE_SDK_ROOT="D:/Programs/NVIDIA STREAMLINE v2.14.16" -DUNITY_EDITOR_ROOT="E:/UnityProjects/6000.6.9f1/Editor" -A x64
cmake --build Temp/LucentPathStreamlineBuild --config Release
```

Runtime DLLs required next to the Unity process or in the configured Streamline runtime directory:

- `sl.interposer.dll`
- `sl.common.dll`
- `sl.dlss_d.dll`
- `sl.reflex.dll` and `sl.pcl.dll` for Reflex and PCL
- `sl.dlss_g.dll` and `nvngx_dlssg.dll` for Frame Generation
- `nvngx_dlssd.dll`
- `nvngx_dlss.dll` from the same signed release SDK, for Unity DLSS Super Resolution when it shares NGX with Streamline

The integration follows NVIDIA Streamline 2.14.16 guidance: initialize Streamline with `kFeatureDLSS_RR`, use manual hooking for Unity, bind the real Unity D3D12 device through `IUnityGraphicsD3D12`, tag resources with `slSetTagForFrame`, provide common constants, then call `slEvaluateFeature` from Unity's render thread via `IssuePluginEventAndData`.

`LPStreamline_Initialize` takes `StreamlineSettings.IsLoadDownloadedPlugins` and `IsOverTheAirUpdatesAllowed` and maps them to `sl::PreferenceFlags::eLoadDownloadedPlugins` / `eAllowOTA`. Without a NVIDIA Application ID, set `StreamlineSettings.ProjectId` to a GUID: Streamline then identifies the app to NGX by engine type (`eUnity`), engine version and project ID.

The renderer queries `slDLSSDGetOptimalSettings` before considering the Unity DLSS SR fallback. A successful RR frame uses the current noisy HDR composite and primary guides at the RR input resolution. Unity resource states are requested on the render thread before tagging, with a UAV barrier for the output before presentation. The project supports Streamline presets D, E and F as well as the SDK default.

Ray Reconstruction tags use `eValidUntilEvaluate` because the native render event immediately records the evaluation that consumes them. This avoids Streamline copies of transient inputs. Unity releases the per-camera render targets and buffers when their camera is destroyed. [NVIDIA Streamline resource tagging](https://github.com/NVIDIA-RTX/Streamline/blob/v2.14.16/docs/ProgrammingGuide.md#29-tagging-resources) · [Unity 6000.6 native rendering plug-ins](https://docs.unity3d.com/6000.6/Documentation/Manual/low-level-native-plugin-rendering-extensions.html) · [HLSL texture loads](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load)

[Streamline DLSS-RR guide](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuideDLSS_RR.md) · [Unity 6000.6 graphics plug-ins](https://docs.unity3d.com/6000.6/Documentation/Manual/low-level-native-plugin-rendering-extensions.html) · [HLSL texture loads](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load)

Select `Ray Reconstruction` in `Reconstruction → Mode`. The renderer chooses Quality for the first activation. Model overrides are in `Reconstruction → Advanced Settings`. Native runtime paths and NGX IDs are in `Resources → Streamline Runtime Library`. Leaving NGX IDs empty uses the Unity project GUID. On DX12, the Unity SR path prepares Streamline with both packaged NGX libraries before Unity creates its NVIDIA graphics device. With both libraries present this allows SR and RR to be selected in the same process.

In Windows D3D12 Standalone, set `Frame Generation → NVIDIA Reflex` to Off, On or On With Boost on the renderer asset. The default is On. Selecting DLSS Frame Generation limits the Reflex selector to On and On With Boost. An Off preference becomes On while Frame Generation is enabled in the host, and the saved preference applies again when Frame Generation is disabled. The bridge checks support using the active D3D12 adapter LUID. The PlayerLoop calls `slReflexSleep` before input, sends PCL simulation and render submission markers, and forwards the Windows PCL ping. PCL Present markers require access to the native presentation path. Check measured latency in a Standalone Player with NVIDIA Reflex Verification Tools.

On-screen game cameras in a tracked frame use its frame index for RR. Other evaluations allocate their own index. Unity Editor reserves frame-index ranges in `SessionState` to avoid reusing indices after Play Mode or assembly reload while the native Streamline session is alive. Each live camera uses its own positive viewport handle.

[NVIDIA Reflex](https://github.com/NVIDIA-RTX/Streamline/blob/v2.14.16/docs/ProgrammingGuideReflex.md) · [NVIDIA PCL](https://github.com/NVIDIA-RTX/Streamline/blob/v2.14.16/docs/ProgrammingGuidePCL.md) · [Unity 6000.6 PlayerLoop](https://docs.unity.com/en-us/engine/6000.6/manual/scripting/managing-update-order/player-loop-customizing) · [HLSL texture loads](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load)

[Streamline SDK setup](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuide.md) · [Unity 6000.6 plugin importer](https://docs.unity.com/en-us/engine/6000.6/manual/programming-environment/plug-ins/plug-in-inspector)

## Windows Frame Generation host

**Lucent Path → Build Settings → Include DLSS Frame Generation** controls whether the Windows x64 build includes the host. The menu item is checked by default and stores its value in the project settings. Select **Build** or **Build And Run** with Direct3D12 in Graphics APIs. With the item checked, `WindowsFrameGenerationBuild` builds and installs the host as the Player executable. The renderer setting controls the startup mode, including Off. The native build cache is `Library/LucentPathFrameGenHost`.

The Windows build machine needs Visual Studio with Desktop development with C++ and C++ CMake tools for Windows. The build looks for CMake through Visual Studio Installer and then on PATH. [Unity 6000.6 build callbacks](https://docs.unity.com/en-us/engine/6000.6/manual/building-and-publishing/build-customize-build-pipeline/build-callbacks) · [CMake CLI](https://cmake.org/cmake/help/latest/manual/cmake.1.html)

Set `Frame Generation → DLSS Frame Generation` in the renderer inspector before building. The single-application release uses 2× with NVIDIA Reflex On. The presenter clamps fixed multipliers to the active adapter's SDK capability. Dynamic uses Streamline's `eDynamic` mode with the display refresh rate as its target. The presenter checks `bIsDynamicMFGSupported` before enabling it. An unsupported Dynamic request is logged and Unity presents the real frame. Its eligible path is SDR with one on-screen Base game camera resolving the final target.

The host embeds Unity via `UnityMain2`. Unity produces an ordinary frame in the embedded window. The plug-in presents the frame on the host's Streamline-proxied child surface using a dedicated D3D12 queue. The host shows that surface when the SDK presentation succeeds. The embedded Unity window handles input.

The build writes Unity's startup display mode to `lucentpath-window-mode.txt` inside the Player's `_Data` folder. The host opens both Unity fullscreen modes as a borderless window on the primary display. Maximized and windowed modes use a framed host window. [Unity 6000.6 fullscreen options](https://docs.unity.com/en-us/engine/6000.6/script-reference/unityengine/fullscreenmode) · [Win32 monitor bounds](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getmonitorinfow)

After two consecutive DLSS-G presentations taking at least 500 ms each, the presenter releases its swap chain and unloads the DLSS-G feature for the rest of the session. Unity resumes direct presentation through its embedded window. The Player log records the fallback. The selected display mode and Ray Reconstruction setting continue to apply. [NVIDIA DLSS-G presentation timing and feature teardown](https://github.com/NVIDIA-RTX/Streamline/blob/v2.14.16/docs/ProgrammingGuideDLSS_G.md#180-how-to-avoid-unnecessary-overhead-when-dlss-g-is-turned-off)

The primary path-tracing guide pair supplies depth and motion. The renderer tags HUD-less color after final blit and tags the offscreen UI before submission. The Unity graphics queue waits for the dedicated queue's color copy before reusing the source. DLSS-G uses the same frame index as Reflex and emits PCL markers around the native `Present`.

[Unity 6000.6 Windows embedding](https://docs.unity.com/en-us/engine/6000.6/manual/platform-specific/windows/unityasa-library) · [NVIDIA DLSS-G](https://github.com/NVIDIA-RTX/Streamline/blob/v2.14.16/docs/ProgrammingGuideDLSS_G.md) · [D3D12 queue synchronization](https://learn.microsoft.com/en-us/windows/win32/direct3d12/user-mode-heap-synchronization) · [HLSL texture loads](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load)
