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

1. Start from the closest working ShaderLab definition. Use **Default** for an OpenPBR surface, **Foliage** for cutout vegetation or **Water** for a procedurally animated dielectric.
2. Keep the pass name `RayTracing` for LucentPath visibility. The DXR dispatch selects it explicitly through `SetRayTracingShaderPass`. Keep the hit program and its inputs compatible with the closest-hit implementation.
3. Use the existing ShaderLab property identifiers for inputs already supported by the renderer. Use the bindings below for existing material data with different property names.
4. Test one representative mesh in Game view before applying the shader to a full scene.

| Entry point | Source |
| --- | --- |
| OpenPBR surface | [DefaultShader.shader](../Assets/LucentPath/Shaders/Materials/DefaultShader.shader) |
| Foliage and coverage | [FoliageShader.shader](../Assets/LucentPath/Shaders/Materials/FoliageShader.shader) |
| Water surface | [WaterShader.shader](../Assets/LucentPath/Shaders/Materials/WaterShader.shader) |
| DXR hit program | [DXRLucentPathMaterialClosestHit.hlsl](../Assets/LucentPath/Shaders/DXR/DXRLucentPathMaterialClosestHit.hlsl) |
| DXR pass selection and dispatch | [DXRPathTracingRayGenPass.cs](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRPathTracingRayGenPass.cs) |

### Adding a material without renderer registration

The material on the renderer supplies its shader. Keep the hidden Integer `_LucentMaterialIndex`, declare `_OpenPbrBaseWeight` for OpenPBR and compile the common closest-hit include in the `RayTracing` pass. The material table and all guide consumers use the same material index. A forward pass alone cannot supply DXR hits. A shader referenced only by runtime code also needs a build dependency, for example a material in an included scene.

Canonical float, vector, texture and color properties take priority. For a different property name, put the canonical name in the SubShader tags and the source property in the tag value. Scalars also support `OneMinus` and `Signed` for the complement and bipolar mapping of a clamped unit interval. Texture aliases also select the scale and offset of the source map. Match the names used in the hit pass. Examples from Water and Foliage follow.

```shaderlab
Tags
{
    "_OpenPbrTransmissionColor" = "_WaterColor"
    "_OpenPbrTransmissionWeight" = "OneMinus:_WaterTurbidity"
    "_OpenPbrSubsurfaceScatterAnisotropy" = "Signed:_LeafForwardFraction"
}
```

Boolean tag values are compared case-insensitively. Property identifiers are case-sensitive. The tags describe CPU uploads. The shader must expose matching values to DXR for transmission, cutout and thin walls. Keep coverage and geometry consistent with the forward pass. `LucentCoverageResolved` set to `True` means a surviving hit has unit opacity. Use `LucentInstancing` set to `True` only with the `INSTANCING_ON` variant and previous transforms. The finer alpha-test LOD threshold applies to instanced batches. Individual rigid renderers use a common level across their submeshes.

LucentPath can split a multi-material renderer into up to 16 RTAS entries when every material declares LucentInstancing. The low 20 bits identify the renderer and the high four bits encode the part. Use LucentRendererId for history and LucentGeometryIndex for the material cache in both closest hit and inline ray queries. The global mask is zero when no renderer is split. [Unity 6000.7 RayTracingMeshInstanceConfig](https://docs.unity3d.com/6000.7/Documentation/ScriptReference/Rendering.RayTracingMeshInstanceConfig.html) · [AddInstance](https://docs.unity3d.com/6000.7/Documentation/ScriptReference/Rendering.RayTracingAccelerationStructure.AddInstance.html) · [UnityCsReference RTAS](https://github.com/Unity-Technologies/UnityCsReference/blob/master/Runtime/Export/Graphics/RayTracingAccelerationStructure.bindings.cs) · [Unity Graphics InstanceCuller](https://github.com/Unity-Technologies/Graphics/blob/6000.7/staging/Packages/com.unity.render-pipelines.core/Runtime/GPUDriven/Culling/InstanceCuller.cs) · [D3D12 24-bit InstanceID](https://learn.microsoft.com/en-us/windows/win32/api/d3d12/ns-d3d12-d3d12_raytracing_instance_desc) · [DXR HLSL GeometryIndex](https://microsoft.github.io/DirectX-Specs/d3d/Raytracing.html#geometryindex)

Define `LUCENT_MODIFY_NORMAL` as a function taking a world-space normal and hit position and returning a normalized world-space normal. Define `LUCENT_NO_TEXTURES` to skip footprint and normal-map evaluation and `LUCENT_NO_COVERAGE` for a shader without alpha tests or stochastic coverage. Set `LucentAnimated` to `True` for time-dependent shading so animated frames use motion-validated accumulation even with a static transform. Animated normals do not move the mesh. Actual geometry deformation requires matching ray-tracing geometry and previous positions. Additional scattering models outside the existing closure set still require integrator support.

[Unity 6000.7 Material.GetTag](https://docs.unity3d.com/6000.7/Documentation/ScriptReference/Material.GetTag.html) · [ShaderLab tags](https://docs.unity3d.com/6000.0/Documentation/Manual/SL-SubShaderTags.html) · [DXR HLSL](https://microsoft.github.io/DirectX-Specs/d3d/Raytracing.html) · [OpenPBR](https://academysoftwarefoundation.github.io/OpenPBR/) · [NVIDIA NRD guides](https://github.com/NVIDIA-RTX/NRD)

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
