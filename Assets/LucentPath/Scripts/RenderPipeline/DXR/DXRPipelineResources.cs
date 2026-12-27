using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LucentPath.Rendering
{
    internal class DXRPipelineResources
    {
        public LucentPathRendererSettings Asset { get; }

        public ComputeKernel ResolveSecondaryGuides;
        public ComputeKernel AccumulateFrame;
        public ComputeKernel AccumulateFrameSpecular;
        public ComputeKernel AccumulateTransmission;
        public ComputeKernel BuildSurfaceFastHistory;
        public ComputeKernel CheckerboardResolve;
        public ComputeKernel PrepareBuffers;
        public ComputeKernel PrepareRayReconstruction;
        public ComputeKernel PrepareFrameGenerationGuides;
        public ComputeKernel PrepareReblur;
        public ComputeKernel ResolveReblur;
        public ComputeKernel DecayGuidingField;
        public ComputeKernel BuildLightingAliases;
        public ComputeKernel TaaResolve;
        public ComputeKernel AntiFirefly;
        public ComputeKernel DlssStationaryResolve;
        public ComputeKernel DlssMotionResolve;
        public ComputeKernel HistoryFix;
        public ComputeKernel AtrousFilter;
        public ComputeKernel ShadeNee;
        public ComputeKernel ShadeAdvance;
        public ComputeKernel ClearPathReuse;
        public ComputeKernel BeginPathReuse;
        public ComputeKernel FinishPathReuse;
        public ComputeKernel ResolvePathReuse;
        public ComputeKernel ClearShadowKeys;
        public ComputeKernel ClearPathArgs;
        public ComputeKernel CompactPaths;
        public ComputeKernel CompactSurvivingPaths;
        public ComputeKernel BuildShadeArgs;
        public ComputeKernel AccumulateSecondary;
        public ComputeKernel ReflectionPrePass;
        public ComputeKernel ClearSecondaryArgs;
        public ComputeKernel CompactSecondary;
        public ComputeKernel FinalizeSecondaryArgs;
        public ComputeKernel BootstrapSurface;
        public ComputeKernel ClearBootstrapArgs;
        public ComputeKernel FinalizeBootstrapArgs;
        public ComputeKernel[] FrameComputes = Array.Empty<ComputeKernel>();

        public RayTracingShader PathTracingRayGenShader;

        public Material CompositeMaterial;
        public Material FxaaMaterial;
        public Material CopyMaterial;
        public bool IsCopyMaterialOwned;
        public Material BloomMaterial;
        public bool IsAgxLutWarningLogged;
        public bool IsAgxPresentationWarningLogged;
        public bool IsBloomProfileWarningLogged;
        public bool IsBloomMaterialWarningLogged;

        public ComputeBuffer PathStateBuffer;
        public ComputeBuffer ShadowWorkBuffer;
        public ComputeBuffer PathDistanceBuffer;
        public ComputeBuffer HitGBuffer;
        public ComputeBuffer LightBuffer;
        public ComputeBuffer SobolMatricesBuffer;
        public WavefrontScratch Scratch;

        internal struct WavefrontScratch
        {
            public GraphicsBuffer SimplePathIndicesBuffer;
            public GraphicsBuffer ComplexPathIndicesBuffer;
            public GraphicsBuffer DeltaReflectionPrimaryHitsBuffer;
            public GraphicsBuffer MaterialCache;
            public bool KeysCleared;

            public void Release()
            {
                SimplePathIndicesBuffer?.Dispose();
                ComplexPathIndicesBuffer?.Dispose();
                DeltaReflectionPrimaryHitsBuffer?.Dispose();
                MaterialCache?.Dispose();
                this = default;
            }
        }
        public ComputeBuffer EmissiveSurfelBuffer;
        public ComputeBuffer EmissiveSurfelCounter;
        public ComputeBuffer EmissiveSurfelOccupancy;

        public RayTracingAccelerationStructure RTAS;

        public int FrameIndex;
        public string LastDlssWarning;
        public bool IsDlssRuntimeFailed;
        public int LastDlssRuntimeConfigurationHash;
        public readonly Dictionary<EntityId, CameraState> CameraStates = new();
        public readonly GpuLight[] DummyLight = new GpuLight[1];

        public DXRPipelineResources(LucentPathRendererSettings asset)
        {
            Asset = asset;
        }
    }
}
