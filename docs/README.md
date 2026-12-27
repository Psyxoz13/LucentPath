# LucentPath documentation

[Project README](../README.md) · [Русский README](../README.ru.md)

## Run and configure

| Task | Guide |
| --- | --- |
| Open the project and render Kitchen | [First frame](running.md#first-frame) |
| Configure native reconstruction | [Native setup](running.md#native-setup) |
| Configure render settings per camera | [Volumes](running.md#volumes) |
| Build a Windows player | [Windows player](running.md#windows-player) |
| Diagnose startup and missing meshes | [Troubleshooting](running.md#if-the-first-frame-fails) |

## Author scenes, materials and shaders

| Task | Guide |
| --- | --- |
| Configure a scene and its lighting | [Scene setup](running.md#set-up-a-scene) |
| Create a material from existing presets | [Material authoring](shaders.md#material-authoring) |
| Write or modify a ShaderLab shader for LucentPath | [Writing shaders](shaders.md#writing-shaders) |
| Add a material input consumed by GPU shading | [Material data path](shaders.md#material-data-path) |
| Find HLSL, DXR and Unity references | [Shader references](shaders.md#references) |

## Renderer internals and profiling

| Topic | Guide |
| --- | --- |
| Visibility, wavefront scheduling and light transport | [Rendering pipeline](rendering.md#from-a-camera-sample-to-a-pixel) |
| Temporal accumulation and filtering | [Native reconstruction](rendering.md#5-reconstruct-the-native-image) |
| Inspect Car GPU timings and marker boundaries | [GPU time by pass](gpu-passes.md) |
| Inspect shadow work, visibility cost and A/B results | [Shadow replay](shadow-replay.md) |
| Compare direct DXR on M1 and F0, GPU timings and signal differences | [Direct DXR](direct-dxr.md) |
| Reproduce the Kitchen benchmark | [Profiling](performance.md#recreate-the-workload) |
| Build and configure native plugins | [NRD REBLUR](../Native/LucentPathReblur/README.md) · [NVIDIA Streamline](../Native/LucentPathStreamline/README.md) |
| Project and dependency licensing | [License and third-party notices](licensing.md) |
