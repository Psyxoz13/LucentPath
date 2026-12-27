[LucentPath](../README.md) / [Documentation](README.md) / Running the renderer

# Running the renderer

## First frame

Run `git lfs install` before cloning the project. If the project was cloned without Git LFS, install it and run `git lfs pull` from the project root to retrieve the meshes used by Car.

Open the project root in Unity **6000.7.1f1**. The project pins SRP Core **17.7.0** and retains URP for shader includes and imported assets in the [package manifest](../Packages/manifest.json).

Use the Windows Editor with Direct3D 12. If you have several graphics APIs configured, close the Editor and launch it from PowerShell with the project root as your working directory. Adjust the installation path to match Unity Hub.

```powershell
$editor = 'C:\Program Files\Unity\Hub\Editor\6000.7.1f1\Editor\Unity.exe'
& $editor -projectPath (Get-Location).Path -force-d3d12
```

Open [Kitchen](../Assets/Scenes/Kitchen.unity) directly in the Editor. [ShaderWarmup](../Assets/Scenes/ShaderWarmup.unity) is the player startup scene. Its [transition to scene 1](../Assets/LucentPath/Scripts/ShaderWarmupScreen.cs) is player-only.

After entering Play mode, select the game camera in **Window → Analysis → Rendering Debugger → LucentPath**. Wait for the camera to render. You should see the active reconstruction method, sample count, three bounce budgets and the reason for the last history reset.

The shared renderer asset sets **Reconstruction Requested**. Feature availability and camera settings determine **Reconstruction Active**. Ray Reconstruction takes priority over all three denoiser modes. The selected denoiser is retained for use outside RR. When RR is requested and its render plan is unavailable, the renderer uses native resolution if **Use DLSS SR If RR Is Unavailable** is off. Select Native explicitly for the gallery workflow below. [Reconstruction selection](../Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs) · [Streamline setup](../Native/LucentPathStreamline/README.md)

## Native setup

1. Select [LucentPath_Renderer](../Assets/Settings/LucentPath_Renderer.asset). Under **Reconstruction → Method → Mode**, choose **Native**. This switches off DLSS upscaling and Ray Reconstruction.
2. Under **Native Denoiser → A-Trous Filter → Denoiser Mode**, choose **Native** to use the configured adaptive and checkerboard settings. Choose **Native Full Rate** to shade every pixel.
3. Use a fixed 1920 × 1080 Game view and verify the actual render size. The gallery uses 1 SPP with Frame Generation off. For the glass airplane frame, set **Transmission Bounces** to **5** under **Renderer Defaults → Light Paths** and verify it in the debugger. See the [profiling configuration](performance.md#recreate-the-workload) for the historical benchmark settings.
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

- **Super Resolution** feeds the native denoiser output to Unity DLSS. When the input is smaller than the output in either dimension, every input pixel gets the configured SPP and both checkerboard and adaptive sampling are bypassed. Selecting **DLAA** under **Quality** keeps full input resolution and can retain the configured sparse sampling.
- **Ray Reconstruction** starts Streamline through the [reconstruction selector](../Assets/LucentPath/Editor/RendererSettingsEditor/Sections/DlssSuperResolutionSection.cs). It requires Direct3D 12 and shades every input pixel. A successful evaluation uses the RR output and bypasses the native denoiser.
- **Reblur** requires DX12 and 1 SPP. It operates on compatible opaque diffuse and specular signals. Glass, sky and incompatible guides still use LucentPath paths. See the [REBLUR integration and build instructions](../Native/LucentPathReblur/README.md).

## Set up a scene

The [LucentPath pipeline asset](../Assets/Settings/LucentPath_Pipeline.asset) is assigned in Graphics and the PC quality level. It references the renderer settings, default Volume profile and presentation shader. Game and Scene View cameras use path tracing by default. Add LucentPath Camera to override the Volume layer mask, trigger, HDR output or camera stack. Display Only draws the background and overlay UI for ShaderWarmup.

For a small test, duplicate [Lights](../Assets/Scenes/Lights.unity). Place a sphere above a plane and keep a single rectangle light off to one side. Use the same material shader for both meshes. The light should produce a highlight on the sphere and a soft shadow on the plane. Increase roughness, then enlarge the light. The first change broadens the specular response. The second also changes the shadow penumbra.

### Materials and lights

Create a material using **Path Tracing RP/Default**. Its [ShaderLab definition](../Assets/LucentPath/Shaders/Materials/DefaultShader.shader) includes the ray tracing pass. Start with **Base Color**, **Base Metalness**, **Specular Roughness** and **Specular IOR**. The material map packs metalness in **R** and roughness in **G**. A Unity smoothness map has the opposite convention to roughness. Import scalar data as linear.

For glass, start with a closed mesh, consistent outward normals, zero metalness, nonzero transmission weight and an IOR around 1.5. Compare a clear surface with a rough one before introducing tint. Watch **ReflectionSignal** and **TransmissionSignal** separately while moving the camera. [Material authoring and shader implementation](../Assets/LucentPath/Shaders/Sdk/README.md)

The [light builder](../Assets/LucentPath/Scripts/RenderPipeline/Runtime/GpuLightBuilder.cs) accepts directional, point, spot, pyramid, box, rectangle and disc lights. For a small luminous fixture, compare an analytic area light with an emissive mesh in [Emission](../Assets/Scenes/Emission.unity). Visible emission alone does not tell you how frequently a diffuse receiver samples that source. Avoid counting the same emitter twice when combining the two.

### Volumes

The renderer supplies the baseline. Add a Volume with a profile, enable the override for the individual parameter and check that the camera sees the Volume layer. Check the resolved values in the debugger while entering and leaving the volume.

Kitchen uses the Renderer Asset for **1 SPP**, the **75% adaptive pixel budget** and bounce limits. Its scene Volume supplies tonemapping and bloom. For Sampling, Light Paths and Native Denoiser, the LucentPath inspector under **Graphics → Default Volume Profile** edits the Renderer Asset. The renderer applies scene Volume overrides when those parameters are marked as overridden in the camera stack. An eligible Native frame applies the adaptive budget before checkerboard, which shades about half of the selected pixels when enabled. [Camera settings resolution](../Assets/LucentPath/Scripts/Volume/LucentCameraRenderSettings.cs) · [Volume Inspector](../Assets/LucentPath/Editor/Volume/LucentRenderVolumeEditors.cs) · [Unity Graphics VolumeManager](https://github.com/Unity-Technologies/Graphics/blob/master/Packages/com.unity.render-pipelines.core/Runtime/Volume/VolumeManager.cs)

| Add Override menu | What changes |
| --- | --- |
| LucentPath → Sampling | Samples per pixel from 1 to 8, blended before rounding for dispatch. Also controls adaptive sampling, pixel budget and allocation weights |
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

[Unity 6000.6 Editor arguments](https://docs.unity.com/en-us/engine/6000.6/manual/unity-editor/command-line-arguments/editor) · [Unity 6000.6 DirectX support](https://docs.unity.com/en-us/engine/6000.6/manual/platform-specific/cross-platform-features/graphics-apis/using-dx11gl3features) · [ShaderLab passes](https://docs.unity.com/en-us/engine/6000.6/manual/materials-and-shaders/shaders/reference/sl-reference/sl-sub-shader-pass/sl-pass) · [OpenPBR specification](https://github.com/AcademySoftwareFoundation/OpenPBR)
