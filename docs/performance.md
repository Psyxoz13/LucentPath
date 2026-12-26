[LucentPath](../README.md) / [Documentation](README.md) / GPU measurements

# Measuring LucentPath in Kitchen

Moving from the kitchen island to the upper glass adds 3.6–6.1 ms to the 95th percentile of GPU frame time in these runs. Resolution and sample budget stay constant. The view through glass sends more pixels down additional reflection paths. Their cost extends beyond the initial reflection rays to shading, visibility queries and reconstruction.

## Reference runs

Renderer [cb203c2](https://github.com/Psyxoz13/LucentPath/commit/cb203c21dca9b7549e24a2507fa335485d7a502b) · Windows x64 IL2CPP Release · Direct3D 12 · Unity 6000.6.9f1 · GeForce RTX 5070.

[Kitchen](../Assets/Scenes/Kitchen.unity) at **1920 × 1080**, Native with checkerboard enabled, **1 SPP**, surface / reflection / transmission budgets **3 / 4 / 4**. DLSS, Ray Reconstruction and Frame Generation were off. These measurements apply to the revision above. The current [Kitchen settings](running.md#volumes) and [gallery](../README.md#kitchen-gallery) describe a later workload.

| Camera | Frames per run | Run 1 median | Run 1 P95 | Run 2 median | Run 2 P95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Interior, moving | 540 | 25.31 ms | 26.79 ms | 24.84 ms | 25.61 ms |
| Interior, still | 270 | 24.47 ms | 24.97 ms | 23.93 ms | 24.35 ms |
| Glass, moving | 540 | 29.07 ms | 30.39 ms | 29.31 ms | 31.67 ms |
| Glass, still | 360 | 28.17 ms | 28.65 ms | 29.04 ms | 29.80 ms |

P95 is the time at or below which 95% of the measured GPU frames completed. A 40 Hz rendering budget is 25 ms. Both moving views exceed it in both runs. CPU work, presentation and frame pacing can further affect the displayed frame rate.

## Recreate the workload

Use the [Windows player setup](running.md#windows-player) with Kitchen as the only scene, Frame Timing Stats enabled and the standard Unity player. Disable VSync and the frame cap. Leave the Editor on ShaderWarmup to reduce GPU memory pressure. Keep the player focused.

For a comparison on the current checkout, select **Native** for both reconstruction and denoising, enable checkerboard, disable adaptive sampling and set **Light Paths** to **3 / 4 / 4** in **Renderer Defaults**. Check any scene Volume overrides and confirm the resolved **1 SPP** and bounce budgets in the debugger. Use the reference revision to reproduce the original scene and renderer.

Disable [CameraControl](../Assets/Scripts/CameraControl.cs) for scripted motion. Use a vertical FOV of 60° and these world transforms. Quaternions use Unity's x, y, z, w order.

| View | Position | Rotation |
| --- | --- | --- |
| Interior | `(-3.541909, 2.742751, -1.023581)` | `(-0.06274517, 0.6838931, 0.05923153, 0.7244619)` |
| Glass | `(7.15, 4.87, 2.38)` | `(0.06764, 0.72561, 0.07207, -0.68097)`, normalized |

For each 180-frame block, hold the pose for a still run or evaluate this motion from the base pose each frame. The capture harness is local to the benchmark.

```csharp
float wave = Mathf.Sin(2f * Mathf.PI * frameIndex / 90f);
cameraTransform.SetPositionAndRotation(
    position + rotation * Vector3.right * (0.28f * wave),
    rotation * Quaternion.Euler(0f, 4f * wave, 0f));
```

1. Warm up with three blocks in order — moving interior, moving glass, still interior.
2. Number the routes **0** moving interior, **1** still interior, **2** moving glass, **3** still glass. Run `0 2 3 3 2 0 1 0 2 2 0 1 3 3 1 0 2 2 0`.
3. Discard frames 0–89 of each block. Pool frames 90–179 by route. Use FrameTimingManager for GPU time and record the actual frame interval separately. Check for missing or zero timings. [Unity 6000.6 FrameTimingManager](https://docs.unity.com/en-us/engine/6000.6/script-reference/unityengine/frametimingmanager)
4. Calculate the median and 95th percentile per route. Repeat in a fresh player process. For a change smaller than the spread between launches, alternate A/B/B/A and B/A/A/B in one build. Reject a comparison if focus, resolution or the active reconstruction path changes.

## Which pass got slower?

Start with GPU markers in the Editor. In the Release captures above, per-marker GPU recorders returned zero. Use full-frame timing for acceptance. The [dispatch loop](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRPathTracingRayGenPass.cs) defines the marker boundaries.

| Marker under `LucentPath.DXR` | What it covers |
| --- | --- |
| `PrimarySample` | Camera rays, first hit and primary guides |
| `Shade.Primary`, `Shade.Bounce` | Initial shading on a plane and later shading, including compaction when enabled. Each can include both NEE and path advancement |
| `RTASIntersectResolve` | Continuation intersection and hit or miss handling, including survivor compaction on applicable bounces |
| `DeltaReflectionPlane` | Launches of both glass reflection branches. Subsequent shading and tracing appear under the normal wavefront markers |
| `ResolveSecondaryGuides` | Reflection and transmission guides |
| `AccumulateFrame` | Temporal accumulation and associated work |
| `Reblur` | Optional REBLUR integration |

Markers can be nested and repeated. The duration of `DeltaReflectionPlane` alone underestimates the work caused by glass. To isolate NEE, capture `CSShadeNee` separately from `CSShadeAdvance` and group dispatches by bounce and plane.

## Check the image separately

Capture linear HDR before presentation in a separate run. Readback stalls can dominate a timing trace. Repeat the baseline first to establish run-to-run variation.

| Test | What to inspect |
| --- | --- |
| Static interior | Mean luminance, bright outliers and temporal variation in flat areas |
| Moving interior | Thin chair legs, faucet edges and newly exposed pixels near the island |
| Moving glass | Reflected lights against window frames, transmission behind the pane and trails after camera motion stops |
| Light change | Reduce a directional light to 10% and restore it. Compare the response of lit and shadowed regions over time |

Use **RawSurfaceFrame**, **SurfaceVariance**, **ReflectionVariance**, **TransmissionVariance** and **FireflyHeatmap** in the [debugger](running.md#native-setup) to narrow down a defect. The [rendering guide](rendering.md) links each stage to its HLSL implementation. NVIDIA's [RTX performance guidance](https://developer.nvidia.com/blog/best-practices-for-using-nvidia-rtx-ray-tracing-updated/) gives background on ray cost and live state.

When reporting a regression, include a camera pose, active reconstruction path, GPU and driver, internal and output resolutions, and the frame-time distribution. A still screenshot and a short sequence from the same pose help distinguish spatial blur from unstable history.
