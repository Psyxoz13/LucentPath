[LucentPath](../README.md) / [Documentation](README.md) / Inside a frame

# Inside a frame

The custom URP renderer records the camera's RenderGraph and invokes the LucentPath render pass, which resolves camera settings from the Volume stack. The core renderer manages the acceleration structure and camera resources. [URP renderer](../Assets/LucentPath/Scripts/RenderPipeline/UrpRenderer/LucentPathUrpRenderer.cs) · [Render pass](../Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderPass.cs) · [Core renderer](../Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs)

The ray generation pass records the loops over samples, path planes and bounces. The ray generation shader handles intersections and terminal events. [DXR dispatch](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRPathTracingRayGenPass.cs) · [Ray generation](../Assets/LucentPath/Shaders/DXR/Passes/DXRLucentPathPass_RayGen.raytrace)

## From a camera sample to a pixel

```mermaid
flowchart TD
    A[Camera sample] --> B[Primary hit and guides]
    B --> C[Main path]
    B --> D[Saved smooth dielectric hits]
    D --> E[Front and rear reflection paths]
    C --> F[Compact active hits into material queues]
    E --> F
    F --> G[Estimate direct light]
    G --> H[Sample the BSDF and advance]
    H --> I[Trace continuation rays]
    I -->|Active hit| F
    I -->|Terminal contribution| J[Frame signals]
    G --> J
    B -->|Primary emission or sky| J
    J --> K[Resolve secondary guides]
    K --> L[Native temporal and spatial filtering]
    K --> M[Streamline Ray Reconstruction]
    L --> N[Native TAA or Unity DLSS]
    N --> O[Present]
    M --> O
```

The diagram shows data dependencies. The main path and two reflection planes are dispatched in sequence. Each reuses the continuation machinery. A plane is a branch of light transport associated with a camera pixel.

### 1. Find the first surface

`RayGenPrimarySample` generates the camera ray, traces it and prepares guides such as surface identity and motion. A jittered radiance sample can hit a different object from the guide ray at a silhouette. Check the owner comparison in this entry point when a shadow appears to stick to the foreground. With checkerboard enabled, primary visibility still supplies information on pixels that skip shading that frame.

The renderer uses three representations at different points in the pipeline.

| Representation | Lifetime | Contents |
| --- | --- | --- |
| [RayPayload](../Assets/LucentPath/Shaders/DXR/DXRLucentPathPayload.hlsl) | One DXR query | Nine 32-bit words. Distance, two normals, UVs, identity, packed hit flags, motion and tangent data |
| [GpuStoredHit](../Assets/LucentPath/Shaders/LucentPathSurfaceHit.hlsl) | Intersection to shading | Surface data that the compute shaders can unpack without tracing the same segment again |
| [PackedPathState](../Assets/LucentPath/Shaders/LucentPathPathState.hlsl) | Across continuation dispatches | 64 bytes per entry. Ray, flags, depth budget, previous BSDF density, throughput and medium data |

A queue slot identifies work. The path index stored in that slot identifies the pixel and its persistent state. They diverge as soon as paths terminate.

### 2. Compact, shade and trace

[CSCompactPaths](../Assets/LucentPath/Shaders/Passes/LucentPathPass_CompactPaths.compute) rejects inactive paths, appends the remaining indices to the continuation queue and classifies hits into simple and complex material queues. `CSBuildShadeArgs` converts counts to indirect compute arguments. Splitting the work lets simple materials execute a smaller shader variant.

The two [shade kernels](../Assets/LucentPath/Shaders/Passes/LucentPathPass_Shade.compute) share [LightAdvanceBody](../Assets/LucentPath/Shaders/LucentPathPass_LightAdvance.hlsl) through compile-time variants.

- **CSShadeNee** estimates direct lighting at the current vertex. It reads the incoming path state.
- **CSShadeAdvance** samples a scattering direction, updates throughput and medium state, and publishes the next ray or terminates the path.

`RayGenMain` traces the next segment. A miss can contribute environment radiance. A surface hit can contribute emission and leave an active path for another shading pass. Look at [terminal handling](../Assets/LucentPath/Shaders/LucentPathPass_IntersectResolveCommon.hlsl) before changing the final bounce. The last intersection can still contribute even when there is no subsequent shading dispatch.

**State writes.** Most active continuations reach a surface with the same transport state they had when the ray was launched. LucentPath can leave that state in place while updating the hit. Inactive paths must publish their flags. The dielectric medium can attenuate throughput, and the rear reflection exit can change flags at depth two. Those cases and depth zero retain the store. A new mutation inside `DxrTraceAndResolveBounce` must be reflected in the write condition.

### 3. Account for direct lighting

At a diffuse point on the Kitchen counter, sampling a small ceiling light directly usually finds it more often than sampling the BSDF and hoping to hit it. Both strategies can reach an area light. Their contributions must be weighted consistently.

For a single non-delta light sample with a competing BSDF sample, the relevant terms are

```text
p_light = P(select light) × p(direction | light)
w_light = p_light² / (p_light² + p_bsdf²)
contribution = throughput × BSDF × incident radiance × transmission
             × abs(dot(normal, direction)) × w_light / p_light
```

Both densities must use the same measure. This expression illustrates the single-sample case. Delta sources, multiple candidate resampling and paths with no competing technique need their own handling.

- [AnalyticLightDistribution](../Assets/LucentPath/Shaders/Lighting/AnalyticLightDistribution.hlsl) and [environment importance sampling](../Assets/LucentPath/Shaders/Lighting/EnvImportanceSampling.hlsl) define proposals.
- [LightingShadow](../Assets/LucentPath/Shaders/Lighting/LightingShadow.hlsl) combines selection and sampling densities, evaluates the BSDF and traces visibility. `TraceShadowTransmission` can produce colored transmittance. A binary occlusion query would lose this behavior.
- The [intersection code](../Assets/LucentPath/Shaders/LucentPathPass_IntersectResolveCommon.hlsl) handles the complementary BSDF-sampled event. Review it whenever a light selection probability changes.

In the wave environment variant, `GetLateNeeSampleWeight` returns one for bounce indices zero and one. Later decisions can be shared across a wave and survivors receive reciprocal probability weighting. Reducing the number of late samples will leave the first two vertices untouched. When profiling, separate candidate evaluation from the number of shadow queries actually issued.

### 4. Follow a ray through glass

For eligible smooth dielectrics, LucentPath saves the primary hit and its pixel index. `RayGenDeltaReflectionPlane` and `RayGenSecondDeltaReflectionPlane` load that hit to start their branches. The second branch traces the next dielectric vertex. Reusing the first hit saves a camera intersection, while subsequent segments still require visibility tests and shading.

A reflected lamp and the object behind the pane can have different previous positions and depths. [Secondary guide resolution](../Assets/LucentPath/Shaders/Passes/LucentPathPass_ResolveSecondaryGuides.compute) converts events into per-signal guides. Follow the projected sky, missing event and previous-position branches separately when debugging glass. A guide can be valid for the present frame while its previous projection is unusable.

### 5. Reconstruct the native image

The [accumulation kernels](../Assets/LucentPath/Shaders/Passes/LucentPathPass_AccumulateFrame.compute) split surface and secondary work. With secondary compaction enabled, the classifier and history initialization must agree on which pixels the compact pass owns. Skipping a pixel in both leaves stale history. Processing it twice wastes bandwidth.

The [temporal implementation](../Assets/LucentPath/Shaders/LucentPathPass_AccumulateFrame.hlsl) evaluates previous samples and handles history rejection. The [à-trous filter](../Assets/LucentPath/Shaders/Passes/LucentPathPass_AtrousFilter.compute) reduces residual spatial noise. A wider filter can hide a rejection problem in a still image. Move past the window frame and watch newly visible pixels for several frames.

In normal Native output and Unity DLSS, the renderer can keep the direct contribution of a single directional light separate from the noisy signals. This applies to the primary surface and to transmission before a stochastic scatter. The contribution is added once during composition, after remodulation and firefly suppression. Native TAA can use valid motion from the object behind the glass on uniformly covered pixels. [Lighting split](../Assets/LucentPath/Shaders/LucentPathPass_LightAdvance.hlsl) · [Composition](../Assets/LucentPath/Shaders/Passes/LucentPathPass_AccumulateFrame.compute) · [TAA](../Assets/LucentPath/Shaders/Passes/LucentPathPass_Taa.compute)

### 6. Choose the reconstruction output

| Path | Input and output |
| --- | --- |
| Native | Uses the filtered lighting, with TAA when eligible. Adaptive sampling and checkerboard depend on the camera settings and renderer asset |
| DLSS Super Resolution | Shades every pixel when the input resolution is reduced. Unity DLSS receives native filtered lighting, primary depth, motion and transparency and bias masks. Successful jittered SR can use LucentPath's output-resolution history for motion and stationary stabilization |
| DLAA | Uses the Unity DLSS path at full input resolution. Configured adaptive and checkerboard sampling can still apply |
| Ray Reconstruction | Uses dense path-traced signals and prepares Streamline guides before native temporal or spatial filtering |
| REBLUR | Denoises compatible opaque diffuse and specular signals at 1 SPP. LucentPath handles the remaining signals and final composition |

Unity DLSS receives the primary depth and can use a valid nonzero motion vector from a separate object behind glass. It runs without a preceding Native TAA pass. Check **Reconstruction Active** in the Rendering Debugger when comparing outputs. [DLSS inputs](../Assets/LucentPath/Shaders/Passes/LucentPathPass_PrepareBuffers.compute) · [Output history](../Assets/LucentPath/Shaders/Passes/LucentPathPass_Taa.compute) · [Streamline RR pass](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRStreamlineDlssRayReconstructionPass.cs) · [REBLUR resources](../Assets/LucentPath/Scripts/RenderPipeline/DXR/ReblurFrameResources.cs) · [Unity 6000.6 DLSS execution data](https://docs.unity.com/en-us/engine/6000.6/script-reference/unityengine/nvidia/dlsscommandexecutiondata) · [HLSL texture loads](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load) · [NVIDIA Streamline RR](https://github.com/NVIDIA-RTX/Streamline/blob/v2.14.16/docs/ProgrammingGuideDLSS_RR.md)

## Further reading

- [Laine, Karras and Aila, Megakernels Considered Harmful](https://research.nvidia.com/publication/2013-07_megakernels-considered-harmful-wavefront-path-tracing-gpus) and [PBRT, wavefront rendering on GPUs](https://pbr-book.org/4ed/Wavefront_Rendering_on_GPUs) explain the queue design trade-offs.
- [PBRT, a better path tracer](https://pbr-book.org/4ed/Light_Transport_I_Surface_Reflection/A_Better_Path_Tracer) derives the MIS terms for direct lighting and emitter hits.
- [Unity 6000.6 DispatchRays](https://docs.unity.com/en-us/engine/6000.6/script-reference/unityengine/rendering/commandbuffer/dispatchrays), the [DXR specification](https://microsoft.github.io/DirectX-Specs/d3d/Raytracing.html) and [HLSL wave intrinsics](https://github.com/microsoft/DirectXShaderCompiler/wiki/Wave-Intrinsics) describe the execution model.
- [NVIDIA RTXPT design](https://github.com/NVIDIA-RTX/RTXPT/blob/main/Docs/Design.md) and [NRD integration](https://github.com/NVIDIA-RTX/NRD) provide reference implementations for comparison. Their buffer layouts and guide conventions differ from LucentPath's.
