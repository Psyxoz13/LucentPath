# Streamline bridge for Unity

Build on Windows with the NVIDIA Streamline SDK and Unity Editor plugin headers.

    cmake -S Native/LucentPathStreamline -B NativeBuild -A x64 -DSTREAMLINE_SDK_ROOT=C:/SDK/Streamline -DUNITY_EDITOR_ROOT=C:/Unity/Editor
    cmake --build NativeBuild --config Release

The library is placed in Assets/LucentPath/Plugins/x86_64. Install the required NVIDIA runtime DLLs separately from the Streamline SDK.

For Ray Reconstruction, select `Reconstruction → Mode → Ray Reconstruction` on the LucentPath renderer asset. Model overrides are in Reconstruction advanced settings. Runtime paths and NGX IDs are in Resources. Leaving the NGX IDs empty uses the Unity project GUID. If Unity DLSS Super Resolution shares NGX with Streamline on DX12, install `nvngx_dlss.dll` and `nvngx_dlssd.dll` from the same signed SDK release before launching Unity.

The managed bridge assigns a fresh frame index to each evaluation request. Unity Editor reserves frame-index ranges to avoid reusing indices after Play Mode or assembly reload. Each live camera uses its own positive viewport handle.

[Streamline SDK setup](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuide.md) · [Unity 6000.6 plug-in importer](https://docs.unity.com/en-us/engine/6000.6/manual/programming-environment/plug-ins/plug-in-inspector)
