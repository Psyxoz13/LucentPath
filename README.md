# LucentPath

[Русский](README.ru.md) · [Documentation](docs/README.md) · [Writing shaders](docs/shaders.md) · [License](LICENSE.md)

LucentPath is a real-time wavefront path tracer built on a custom Unity Scriptable Render Pipeline with SRP Core RenderGraph. It targets Windows x64 with Direct3D 12 and DXR.

![Kitchen scene rendered by LucentPath](docs/images/kitchen-91efa7c/overview.png)

*Kitchen capture at 1920 × 1080 on a GeForce RTX 5070, using native reconstruction at one sample per pixel.*

## Contents

- [Kitchen gallery](#kitchen-gallery)
- [Requirements and first run](#requirements-and-first-run)
- [Documentation](#documentation)
- [Rendering pipeline](#rendering-pipeline)
- [Scenes and profiling](#scenes-and-profiling)
- [License](#license)

## Kitchen gallery

| [![Pendant reflected in polished marble](docs/images/kitchen-91efa7c/marble.png)](docs/images/kitchen-91efa7c/marble.png)<br>Pendant reflected in polished marble | [![Glass, satin plastic and ceramic](docs/images/kitchen-91efa7c/vase.png)](docs/images/kitchen-91efa7c/vase.png)<br>Glass, satin plastic and ceramic |
| :--- | :--- |
| [![Glass airplane](docs/images/kitchen-91efa7c/glass-plane-t5.png)](docs/images/kitchen-91efa7c/glass-plane-t5.png)<br>Glass airplane with a five-bounce transmission budget | [![Upholstery in side light](docs/images/kitchen-91efa7c/dining.png)](docs/images/kitchen-91efa7c/dining.png)<br>Upholstery in side light |

## Requirements and first run

- Unity **6000.7.1f1** with SRP Core **17.7.0**. Versions are pinned in [ProjectVersion.txt](ProjectSettings/ProjectVersion.txt) and the [package manifest](Packages/manifest.json).
- A Direct3D 12 GPU and driver with compute shader, hardware ray tracing and inline ray tracing support.
- Git LFS to retrieve the meshes used by the Car scene.

```sh
git lfs install
git clone https://github.com/Psyxoz13/LucentPath.git
```

Open the cloned project in Unity Hub, load [Kitchen](Assets/Scenes/Kitchen.unity) and enter Play mode. Under **Window → Analysis → Rendering Debugger → LucentPath**, select the game camera and check **Reconstruction Active** and **Samples Per Pixel**. See the [setup guide](docs/running.md) for DX12 launch arguments, camera controls and Windows build instructions.

## Documentation

- [Documentation index](docs/README.md)
- [Setup and Windows build](docs/running.md)
- [Materials](docs/shaders.md#material-authoring)
- [Writing ShaderLab and HLSL shaders](docs/shaders.md#writing-shaders)
- [Material table and GPU data layout](docs/shaders.md#material-data-path)
- [Frame pipeline](docs/rendering.md)
- [GPU profiling](docs/performance.md)

## Rendering pipeline

| Stage | Implementation |
| --- | --- |
| Visibility | DXR ray generation and closest-hit programs, compacted continuation queues, inline shadow queries |
| Light transport | Next-event estimation for analytic lights and the environment, multiple importance sampling, separate bounce budgets and Russian roulette |
| Materials | OpenPBR-style surface parameters with rough reflection and transmission, coat, thin film, emission and subsurface scattering |
| Native reconstruction | Separate surface, reflection and transmission histories, temporal accumulation and edge-aware à-trous filtering |
| Sampling | Full-rate, adaptive and checkerboard modes |
| Optional integrations | [NRD REBLUR](Native/LucentPathReblur/README.md), DLSS Super Resolution, DLAA, and [Streamline integration](Native/LucentPathStreamline/README.md) for Ray Reconstruction, Reflex and Frame Generation |

Start with the [LucentPath pipeline](Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderPipeline.cs) for RenderGraph integration, the [per-camera renderer](Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs) for execution and reconstruction selection, and the [ray-generation shader](Assets/LucentPath/Shaders/DXR/Passes/DXRLucentPathPass_RayGen.raytrace) for GPU traversal.

## Scenes and profiling

| Scene | Workload |
| --- | --- |
| [Kitchen](Assets/Scenes/Kitchen.unity) | Interior lighting, glossy reflections and glass |
| [Car](Assets/Scenes/Car.unity) | Outdoor lighting, foliage and water |
| [Lights](Assets/Scenes/Lights.unity), [Mirror](Assets/Scenes/Mirror.unity), [Glass](Assets/Scenes/Glass.unity) | Focused checks for direct lighting, reflection and transmission |

The [profiling guide](docs/performance.md) records the renderer revision, hardware, workload and capture procedure for the published Kitchen timings.

## License

LucentPath's original source uses the [PolyForm Noncommercial License 1.0.0](LICENSE.md). See the [third-party notices](docs/licensing.md) for bundled components and assets.
