# LucentPath

**A real-time wavefront path tracer for Unity 6 and the Universal Render Pipeline.**

[Русский](README.ru.md) · [Running the renderer](docs/running.md) · [Inside a frame](docs/rendering.md) · [GPU measurements](docs/performance.md)

![Kitchen rendered by LucentPath, with pendant lights reflected in the windows behind the island](docs/images/kitchen-91efa7c/overview.png)

*Kitchen · 1920 × 1080 · Native · 1 sample per pixel · GeForce RTX 5070. DLSS and Frame Generation were off.*

Look at the pendant lights in the window. As the camera moves, the window frame, the reflected lights and the room behind the glass move differently on screen. Reprojecting all three with the motion of the window would drag the lighting along with the glass.

LucentPath keeps separate histories for surface lighting, reflection and transmission. It traces additional paths at smooth dielectric interfaces and records where those paths land. The native denoiser can then test the history of a reflection independently of the surface in front of it. [Follow a path through the renderer →](docs/rendering.md)

## Kitchen gallery

Open any frame at full resolution. Rendered in Unity Play Mode at 1920 × 1080.

| [![Pendant reflected in polished marble](docs/images/kitchen-91efa7c/marble.png)](docs/images/kitchen-91efa7c/marble.png)<br>Pendant reflected in polished marble | [![Glass, satin plastic and ceramic](docs/images/kitchen-91efa7c/vase.png)](docs/images/kitchen-91efa7c/vase.png)<br>Glass, satin plastic and ceramic |
| :--- | :--- |
| [![Glass airplane](docs/images/kitchen-91efa7c/glass-plane-t5.png)](docs/images/kitchen-91efa7c/glass-plane-t5.png)<br>Glass airplane with a five-bounce transmission budget | [![Upholstery in side light](docs/images/kitchen-91efa7c/dining.png)](docs/images/kitchen-91efa7c/dining.png)<br>Upholstery in side light |

## Run Kitchen

The repository contains a complete Unity project. Start with **Windows x64, Direct3D 12 and a hardware ray tracing GPU**. The tested configuration uses **Unity 6000.7.1f1**, URP **17.7.0** and a GeForce RTX 5070.

```sh
git clone https://github.com/Psyxoz13/LucentPath.git
```

1. In Unity Hub, add the cloned folder that contains `Assets`, `Packages` and `ProjectSettings`. Open it with the [recorded Editor version](ProjectSettings/ProjectVersion.txt). Keep Git on your PATH for the [package dependencies](Packages/manifest.json).
2. Open [Kitchen](Assets/Scenes/Kitchen.unity) and press **Play**. Click the Game view. Hold **RMB** to look around, use **WASD** to move and **Q / E** to descend or ascend. **Left Shift** speeds up movement and **Left Ctrl** slows it down.
3. Open **Window → Analysis → Rendering Debugger → LucentPath**. Check **Reconstruction Requested**, **Reconstruction Active** and **Samples Per Pixel** for the game camera. To match the gallery's reconstruction method, select Native explicitly. [Native setup](docs/running.md#native-setup)

## What runs on the GPU

| Stage | Implementation |
| --- | --- |
| Visibility | DXR ray generation and closest-hit shaders, compacted continuation queues, inline shadow queries |
| Light transport | Next-event estimation for analytic lights and the environment, multiple importance sampling, separate bounce budgets and Russian roulette |
| Materials | OpenPBR-style surface parameters, rough reflection and transmission, coat, thin film, emission and subsurface scattering |
| Native reconstruction | Signal-specific temporal accumulation and edge-aware à-trous filtering, with adaptive sampling, checkerboard and full-rate modes |
| Optional integrations | [NRD REBLUR](Native/LucentPathReblur/README.md), DLSS Super Resolution and DLAA, [Streamline Ray Reconstruction, Reflex and Frame Generation](Native/LucentPathStreamline/README.md) |

## Explore the project

- **Author a scene** with the [renderer and material guide](docs/running.md). Try [Lights](Assets/Scenes/Lights.unity) for direct lighting, [Mirror](Assets/Scenes/Mirror.unity) for reflections and [Glass](Assets/Scenes/Glass.unity) for transmission.
- **Read the implementation** from the URP RenderGraph entry point through camera rendering, dispatch and intersection. [URP renderer](Assets/LucentPath/Scripts/RenderPipeline/UrpRenderer/LucentPathUrpRenderer.cs) · [Camera rendering](Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs) · [DXR dispatch](Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRPathTracingRayGenPass.cs) · [Ray generation](Assets/LucentPath/Shaders/DXR/Passes/DXRLucentPathPass_RayGen.raytrace)
- **Profile the frame** using the [Kitchen measurements and capture protocol](docs/performance.md). The published timings predate the material and lighting changes shown above.

## Scope

LucentPath is a rendering research project. The Windows DX12 path is the reference configuration for these guides. The project includes native Windows plugins. Support for individual NVIDIA features depends on the device, driver and runtime. See [build notes and limitations](docs/running.md#windows-player) before changing graphics APIs or packaging a player.
