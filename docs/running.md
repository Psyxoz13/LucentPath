[LucentPath](../README.md) / Running the renderer

# Running the renderer

## First frame

Open the project root in Unity **6000.6.9f1**. The project pins URP **17.6.0** in the [package manifest](../Packages/manifest.json). Unity also resolves a Git dependency for Unity MCP. A running MCP server is unnecessary for rendering.

Use the Windows Editor with Direct3D 12. If you have several graphics APIs configured, close the Editor and launch it from PowerShell with the project root as your working directory. Adjust the installation path to match Unity Hub.

```powershell
$editor = 'C:\Program Files\Unity\Hub\Editor\6000.6.9f1\Editor\Unity.exe'
& $editor -projectPath (Get-Location).Path -force-d3d12
```

Open [Kitchen](../Assets/Scenes/Kitchen.unity) directly in the Editor. [ShaderWarmup](../Assets/Scenes/ShaderWarmup.unity) is the player startup scene. Its [transition to scene 1](../Assets/LucentPath/Scripts/ShaderWarmupScreen.cs) is player-only.

After entering Play mode, select the game camera in **Window → Analysis → Rendering Debugger → LucentPath**. Wait for the camera to render. You should see the active reconstruction method, sample count, three bounce budgets and the reason for the last history reset.

## Native setup

Two controls affect reconstruction. Set both when comparing images.

1. Select [LucentPath_Renderer](../Assets/Settings/LucentPath_Renderer.asset). Under **Reconstruction → Method → Mode**, choose **Native**. This switches off DLSS upscaling and Ray Reconstruction.
2. Under **Native Denoiser → A-Trous Filter → Denoiser Mode**, choose **Native** to follow the checkerboard setting. Choose **Native Full Rate** to shade every pixel.
3. For the [profiling configuration](performance.md), use Native with checkerboard enabled, 1 SPP and **3 / 4 / 4** bounces. Keep Frame Generation off. Use a fixed 1920 × 1080 Game view or player and verify the actual render size.
4. Return **Debug View** to **Renderer Default**, with the renderer visualization set to **None**. Check **Reconstruction Active** again. Debug views can change reconstruction.

The Inspector edits a shared asset. Record the original values before experimenting. Changing a renderer asset in Play mode can persist after exiting Play mode.

| Question | Where to look |
| --- | --- |
| What did the camera ask for? | **Reconstruction Requested** |
| What actually produced the image? | **Reconstruction Active** |
| Why does a new sample count have no effect? | **Sampling Profile Override** and **Samples Per Pixel** |
| Why are the denoiser controls inactive? | **Native Late Passes** reports when Ray Reconstruction bypasses native filtering |
| Why does the image repeatedly turn noisy? | Watch **History Resets** and **Last History Reset** while the camera stands still |

The [debugger registration](../Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderingDebugger.cs) defines these fields. A difference between requested and active methods is a useful diagnostic when a feature falls back.

### Other reconstruction paths

- **Super Resolution** uses the DLSS quality selection to reconstruct the output. Check the internal resolution when comparing it with Native.
- **Ray Reconstruction** starts Streamline through the [reconstruction selector](../Assets/LucentPath/Editor/RendererSettingsEditor/Sections/DlssSuperResolutionSection.cs). It requires Direct3D 12. Native late filter passes are bypassed when RR is active.
- **Reblur** requires DX12 and 1 SPP. It operates on compatible opaque diffuse and specular signals. Glass, sky and incompatible guides still use LucentPath paths. See the [REBLUR integration and build instructions](../Native/LucentPathReblur/README.md).

## Set up a scene

The [PC pipeline asset](../Assets/Settings/PC_RPAsset.asset) has two renderer entries. LucentPath is the default at index 1. In Kitchen the camera inherits that default. If a new camera shows the rasterized scene, check the active quality level's pipeline asset and the camera's **Renderer** choice first.

For a small test, duplicate [Lights](../Assets/Scenes/Lights.unity). Place a sphere above a plane and keep a single rectangle light off to one side. Use the same material shader for both meshes. The light should produce a highlight on the sphere and a soft shadow on the plane. Increase roughness, then enlarge the light. The first change broadens the specular response. The second also changes the shadow penumbra.

### Materials and lights

Create a material using **Path Tracing RP/Default**. Its [ShaderLab definition](../Assets/LucentPath/Shaders/Materials/DefaultShader.shader) includes the ray tracing pass. Start with **Base Color**, **Base Metalness**, **Specular Roughness** and **Specular IOR**. The material map packs metalness in **R** and roughness in **G**. A Unity smoothness map has the opposite convention to roughness. Import scalar data as linear.

For glass, start with a closed mesh, consistent outward normals, zero metalness, nonzero transmission weight and an IOR around 1.5. Compare a clear surface with a rough one before introducing tint. Watch **ReflectionSignal** and **TransmissionSignal** separately while moving the camera. The [material SDK](../Assets/LucentPath/Shaders/Sdk/README.md) covers custom surface code.

The [light builder](../Assets/LucentPath/Scripts/RenderPipeline/Runtime/GpuLightBuilder.cs) accepts directional, point, spot, pyramid, box, rectangle and disc lights. For a small luminous fixture, compare an analytic area light with an emissive mesh in [Emission](../Assets/Scenes/Emission.unity). Visible emission alone does not tell you how frequently a diffuse receiver samples that source. Avoid counting the same emitter twice when combining the two.

### Volumes

The renderer supplies the baseline. Add a Volume with a profile, enable the override for the individual parameter and check that the camera sees the Volume layer. Check the resolved values in the debugger while entering and leaving the volume.

| Add Override menu | What changes |
| --- | --- |
| LucentPath → Sampling | Samples per pixel, blended against the baseline and rounded for dispatch, from 1 to 8 |
| LucentPath → Light Paths | Surface, reflection and transmission bounce limits, each from 1 to 16 |
| LucentPath → Native Denoiser | Late à-trous passes per signal. The initial pass is counted separately |
| LucentPath → Bloom | Intensity, radius and optical spread |
| LucentPath → Tonemapping | Display transform and look |

See [camera settings resolution](../Assets/LucentPath/Scripts/Volume/LucentCameraRenderSettings.cs) and the [Volume components](../Assets/LucentPath/Scripts/Volume). A saved profile value alone does not prove that the rendered camera used it.

## Windows player

1. Install Windows Build Support for the selected scripting backend. For IL2CPP, install the corresponding MSVC toolchain and Windows SDK.
2. In Build Profiles select Windows x64. Keep [ShaderWarmup before Kitchen](../ProjectSettings/EditorBuildSettings.asset) for the normal startup flow. For a single-scene capture, include only Kitchen.
3. In Player Settings use Direct3D 12 as the only Windows graphics API for the tested configuration. A build including Vulkan has failed when compiling wave operations in `CSShadeNee`. The Editor launch flag only selects the Editor API.
4. For a standard Unity player, clear **Lucent Path → Build Settings → Include DLSS Frame Generation**. For Frame Generation, enable that item and follow the [Streamline host setup](../Native/LucentPathStreamline/README.md). The [build callback](../Assets/LucentPath/Editor/WindowsFrameGenerationBuild.cs) invokes CMake and packages a Windows presentation host. Runtime FG and packaging the host are separate choices.
5. Build to a fresh output directory. Verify the API, loaded plugins and render resolution in the player log before interpreting performance.

The reference runs used a DX12-only IL2CPP player with the project copy of `nvngx_dlss.dll` excluded from standalone packaging. If Unity reports a duplicate plugin, check both the project plugin importer and Unity's NVIDIA package before changing imports. Preserve the separate Ray Reconstruction and Frame Generation dependencies when testing those features.

## If the first frame fails

| Symptom | First check |
| --- | --- |
| Shader warmup screen stays open in the Editor | Open Kitchen directly |
| No path-traced image | Verify DX12 in the Editor log. The [renderer support check](../Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs) requires compute, ray tracing and inline ray tracing support |
| A mesh is missing | Compare its material and renderer settings with a visible Kitchen mesh, including the RayTracing pass and mesh ray tracing mode |
| The debugger reports no rendered camera | Select the active game camera and render a frame in Game view |
| The Editor looks fine but the player is slow | Check window size, selected GPU, internal resolution and GPU memory pressure with the Editor still rendering |

See Unity's [Editor command-line arguments](https://docs.unity3d.com/6000.0/Documentation/Manual/EditorCommandLineArguments.html), [inline ray tracing support](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SystemInfo-supportsInlineRayTracing.html) and [ShaderLab passes](https://docs.unity3d.com/6000.0/Documentation/Manual/SL-Pass.html). For the material model, see the [OpenPBR specification](https://github.com/AcademySoftwareFoundation/OpenPBR).
