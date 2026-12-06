# LucentPath Streamline Native Plugin

This is the Unity native bridge for NVIDIA Streamline DLSS Ray Reconstruction.

Build:

```powershell
cmake -S Native/LucentPathStreamline -B Temp/LucentPathStreamlineBuild -DSTREAMLINE_SDK_ROOT="D:/Programs/NVIDIA STREAMLINE v2.14.16" -DUNITY_EDITOR_ROOT="E:/UnityProjects/6000.6.9f1/Editor" -A x64
cmake --build Temp/LucentPathStreamlineBuild --config Release
```

Runtime DLLs required next to the Unity process or in the configured Streamline runtime directory:

- `sl.interposer.dll`
- `sl.common.dll`
- `sl.dlss_d.dll`
- `nvngx_dlssd.dll`
- `nvngx_dlss.dll` from the same signed release SDK, for Unity DLSS Super Resolution when it shares NGX with Streamline

The integration follows NVIDIA Streamline 2.14.16 guidance: initialize Streamline with `kFeatureDLSS_RR`, use manual hooking for Unity, bind the real Unity D3D12 device through `IUnityGraphicsD3D12`, tag resources with `slSetTagForFrame`, provide common constants, then call `slEvaluateFeature` from Unity's render thread via `IssuePluginEventAndData`.

`LPStreamline_Initialize` takes `StreamlineSettings.IsLoadDownloadedPlugins` and `IsOverTheAirUpdatesAllowed` and maps them to `sl::PreferenceFlags::eLoadDownloadedPlugins` / `eAllowOTA`. Without a NVIDIA Application ID, set `StreamlineSettings.ProjectId` to a GUID: Streamline then identifies the app to NGX by engine type (`eUnity`), engine version and project ID.

The renderer queries `slDLSSDGetOptimalSettings` before considering the Unity DLSS SR fallback. A successful RR frame uses the current noisy HDR composite and primary guides at the RR input resolution. Unity resource states are requested on the render thread before tagging, with a UAV barrier for the output before presentation. The project supports Streamline presets D, E and F as well as the SDK default.

[Streamline DLSS-RR guide](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuideDLSS_RR.md) · [Unity 6000.6 graphics plug-ins](https://docs.unity3d.com/6000.6/Documentation/Manual/low-level-native-plugin-rendering-extensions.html) · [HLSL texture loads](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load)

Select `Ray Reconstruction` in `Reconstruction → Mode`. The renderer chooses Quality for the first activation. Model overrides are in `Reconstruction → Advanced Settings`. Native runtime paths and NGX IDs are in `Resources → Streamline Runtime Library`. Leaving NGX IDs empty uses the Unity project GUID. On DX12, the Unity SR path prepares Streamline with both packaged NGX libraries before Unity creates its NVIDIA graphics device. With both libraries present this allows SR and RR to be selected in the same process.

The managed bridge assigns a fresh frame index to each evaluation request. Unity Editor reserves frame-index ranges in `SessionState` to avoid reusing indices after Play Mode or assembly reload while the native Streamline session is alive. Each live camera uses its own positive viewport handle.

[Streamline SDK setup](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuide.md) · [Unity 6000.6 plugin importer](https://docs.unity.com/en-us/engine/6000.6/manual/programming-environment/plug-ins/plug-in-inspector)
