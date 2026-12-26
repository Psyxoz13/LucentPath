# Shader authoring

[Documentation home](README.md)

- [Material authoring](#material-authoring)
- [Writing shaders](#writing-shaders)
- [Material data path](#material-data-path)
- [Validation](#validation)
- [References](#references)

## Material authoring

1. Create a material in Unity and select **Path Tracing RP/Default**.
2. Start with **Base Color**, **Base Metalness**, **Specular Roughness** and **Specular IOR**. Use an existing preset for a known configuration.
3. For a packed material map, import the texture as linear data. Put metalness in **R** and roughness in **G**. Convert smoothness maps with `roughness = 1 - smoothness`.
4. Assign the material to a mesh in an existing test scene. Use **Lights** for opaque response, **Mirror** for reflection or **Glass** for transmission.

[Material presets](../Assets/Materials/OpenPBR%20Material%20Library/README.md) · [Scene setup](running.md#set-up-a-scene)

## Writing shaders

1. Start from the closest working ShaderLab definition. Use **Default** for an OpenPBR surface, **Foliage** for cutout vegetation or **Water** for the water-specific path.
2. Keep the pass name `RayTracing` for LucentPath visibility. The DXR dispatch selects it explicitly through `SetRayTracingShaderPass`. Keep the hit program and its inputs compatible with the closest-hit implementation.
3. Use the existing ShaderLab property identifiers for inputs already supported by the renderer. When adding an input that changes path-traced shading, follow the material data path below.
4. Test one representative mesh in Game view before applying the shader to a full scene.

| Entry point | Source |
| --- | --- |
| OpenPBR surface | [DefaultShader.shader](../Assets/LucentPath/Shaders/Materials/DefaultShader.shader) |
| Foliage and coverage | [FoliageShader.shader](../Assets/LucentPath/Shaders/Materials/FoliageShader.shader) |
| Water surface | [WaterShader.shader](../Assets/LucentPath/Shaders/Materials/WaterShader.shader) |
| DXR hit program | [DXRLucentPathMaterialClosestHit.hlsl](../Assets/LucentPath/Shaders/DXR/DXRLucentPathMaterialClosestHit.hlsl) |
| DXR pass selection and dispatch | [DXRPathTracingRayGenPass.cs](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRPathTracingRayGenPass.cs) |

## Material data path

LucentPath's closest-hit program records hit geometry, UVs and material identity. The integrator shades the hit using the uploaded material table. For a new GPU material input, trace the property across these stages.

| Stage | What to check | Source |
| --- | --- | --- |
| ShaderLab | Property identifier, type and default | [Shader properties](../Assets/LucentPath/Shaders/Materials/DefaultShader.shader) |
| CPU upload | Property lookup, fallback values, GPU rows and texture arrays | [DXRMaterialTable.cs](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRMaterialTable.cs) |
| HLSL | GPU row layout, texture sampling and surface values | [LucentPathMaterialTable.hlsl](../Assets/LucentPath/Shaders/LucentPathMaterialTable.hlsl) |
| Light transport | Surface evaluation, BSDF sampling and path continuation | [Rendering pipeline](rendering.md#2-compact-shade-and-trace) |

The experimental SDK headers declare surface helpers. Current DXR material authoring uses the ShaderLab property and material table path described above. [SDK status](../Assets/LucentPath/Shaders/Sdk/README.md)

## Validation

- Check Unity's Console after importing the shader. Render in Game view on DX12 and verify **Reconstruction Active** in the Rendering Debugger.
- Compare the new shader with its reference on the same mesh under fixed lighting. For a new material input, compare its default and two distinct values to verify that the GPU reads it.
- Inspect reflection and transmission independently for dielectric changes. For cutouts, inspect the silhouette and its shadow.

[Rendering Debugger and native setup](running.md#native-setup) · [Image validation](performance.md#check-the-image-separately)

## References

- [Unity 6.7 Manual](https://docs.unity3d.com/6000.7/Documentation/Manual/index.html)
- [Unity Graphics shader reference implementations](https://github.com/Unity-Technologies/Graphics/tree/master/Packages/com.unity.render-pipelines.universal/Shaders)
- [Microsoft HLSL reference](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl)
- [DirectX Raytracing specification](https://microsoft.github.io/DirectX-Specs/d3d/Raytracing.html)
- [OpenPBR Surface specification](https://academysoftwarefoundation.github.io/OpenPBR/)
