# Material authoring in LucentPath

[Shader authoring guide](../../../../docs/shaders.md) · [Documentation index](../../../../docs/README.md)

Create a Unity material with **Path Tracing RP/Default** and set its OpenPBR parameters in the Inspector. The shader includes the **RayTracing** pass used by DXR. Start with the material presets when comparing metallic, transmissive or thin-walled surfaces. [ShaderLab definition](../Materials/DefaultShader.shader) · [Material library](../../../Materials/OpenPBR%20Material%20Library/README.md) · [Scene setup](../../../../docs/running.md#materials-and-lights)

The closest-hit shader records geometry, UVs and material identity. The C# material table uploads GPU rows and texture arrays. Subsequent shading resolves the material parameters from that table. The integrator owns light sampling, BSDF sampling and path continuation. [Closest hit](../DXR/DXRLucentPathMaterialClosestHit.hlsl) · [Material table upload](../../Scripts/RenderPipeline/DXR/DXRMaterialTable.cs) · [HLSL material table](../LucentPathMaterialTable.hlsl) · [Unity 6000.6 ShaderLab passes](https://docs.unity.com/en-us/engine/6000.6/manual/materials-and-shaders/shaders/reference/sl-reference/sl-sub-shader-pass/sl-pass) · [DXR HLSL TraceRay](https://microsoft.github.io/DirectX-Specs/d3d/Raytracing.html#traceray) · [ASWF OpenPBR](https://academysoftwarefoundation.github.io/OpenPBR/index.html)

## SDK headers

`LucentMaterialSdk.hlsl` defines `LucentSurface`, `LucentHitContext` and `SurfaceFunction`. `LucentStandardHit.hlsl` defines `LucentPackSurface`. The current DXR path has no call sites for those functions. To author a material for the current renderer, use the properties in **Path Tracing RP/Default**. [Surface definitions](LucentMaterialSdk.hlsl) · [Packing helper](LucentStandardHit.hlsl)
