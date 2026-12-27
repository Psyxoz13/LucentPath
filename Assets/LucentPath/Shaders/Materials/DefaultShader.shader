Shader "Path Tracing RP/Default"
{
    Properties
    {
        [MainTexture]_BaseMap("Base Map", 2D) = "white" {}
        [MainColor]_BaseColor("Base Color", Color) = (1,1,1,1)
        [NoScaleOffset]_MetallicRoughnessMap("Material Map (R=Base Metalness, G=Specular Roughness)", 2D) = "white" {}

        _OpenPbrBaseWeight("Base Weight", Range(0,1)) = 1
        _OpenPbrBaseDiffuseRoughness("Base Diffuse Roughness", Range(0,1)) = 0
        _OpenPbrBaseMetalness("Base Metalness", Range(0,1)) = 0

        _OpenPbrSpecularWeight("Specular Weight", Range(0,1)) = 1
        _OpenPbrSpecularColor("Specular Color", Color) = (1,1,1,1)
        _OpenPbrSpecularRoughness("Specular Roughness", Range(0,1)) = 0.3
        _OpenPbrSpecularIOR("Specular IOR", Range(1.0,2.5)) = 1.5
        _OpenPbrSpecularRoughnessAnisotropy("Specular Roughness Anisotropy", Range(0,1)) = 0
        _OpenPbrTransmissionDepth("Transmission Depth", Range(0,10)) = 1
        _OpenPbrTransmissionWeight("Transmission Weight", Range(0,1)) = 0
        _OpenPbrTransmissionColor("Transmission Color", Color) = (1,1,1,1)

        _OpenPbrSubsurfaceWeight("Subsurface Weight", Range(0,1)) = 0
        [NoScaleOffset] _OpenPbrSubsurfaceMap("Subsurface Map", 2D) = "white" {}
        [ToggleUI] _OpenPbrSubsurfaceUseBaseMap("Use Base Map for Subsurface", Float) = 0
        _OpenPbrSubsurfaceColor("Subsurface Color", Color) = (0.8,0.8,0.8,1)
        _OpenPbrSubsurfaceRadius("Subsurface Radius (mm)", Vector) = (1,0.5,0.25,0)
        _OpenPbrSubsurfaceRadiusScale("Subsurface Radius Scale", Range(0.001,10)) = 1
        _OpenPbrSubsurfaceScatterAnisotropy("Subsurface Scatter Anisotropy", Range(-0.95,0.95)) = 0

        _OpenPbrFuzzWeight("Fuzz Weight", Range(0,1)) = 0
        _OpenPbrFuzzColor("Fuzz Color", Color) = (1,1,1,1)
        _OpenPbrFuzzRoughness("Fuzz Roughness", Range(0,1)) = 0.5

        _OpenPbrCoatWeight("Coat Weight", Range(0,1)) = 0
        _OpenPbrCoatColor("Coat Color", Color) = (1,1,1,1)
        _OpenPbrCoatRoughness("Coat Roughness", Range(0,1)) = 0
        _OpenPbrCoatRoughnessAnisotropy("Coat Roughness Anisotropy", Range(0,1)) = 0
        _OpenPbrCoatIOR("Coat IOR", Range(1.0,2.5)) = 1.6
        _OpenPbrCoatDarkening("Coat Darkening", Range(0,1)) = 1
        _OpenPbrCoatAffectColor("Coat Affect Color", Range(0,1)) = 0
        _OpenPbrCoatAffectRoughness("Coat Affect Roughness", Range(0,1)) = 0

        _OpenPbrThinFilmWeight("Thin Film Weight", Range(0,1)) = 0
        _OpenPbrThinFilmThickness("Thin Film Thickness (um)", Range(0,2)) = 0.5
        _OpenPbrThinFilmIOR("Thin Film IOR", Range(1.0,2.5)) = 1.4

        _OpenPbrEmissionLuminance("Emission Luminance", Float) = 0
        [HDR]_OpenPbrEmissionColor("Emission Color", Color) = (1,1,1,1)
        _EmissionMap("Emission Map", 2D) = "white" {}

        _OpenPbrGeometryOpacity("Geometry Opacity", Range(0,1)) = 1
        [Toggle]_OpenPbrGeometryThinWalled("Geometry Thin Walled", Float) = 0

        [NoScaleOffset]_BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Range(0,2)) = 1
        [NoScaleOffset]_CoverageMap("Cutout Mask (R)", 2D) = "white" {}
        [Toggle]_AlphaClip("Alpha Clip", Float) = 0
        [Enum(Combined,0,Base Alpha,1,Coverage Map,2)] _AlphaSource("Alpha Source", Float) = 0
        [ToggleUI] _AlphaTestedShadows("Alpha-Tested Shadows", Float) = 1
        _Cutoff("Cutoff", Range(0,1)) = 0.5
        [Enum(Off,0,Front,1,Back,2)] _Cull("Cull", Float) = 2
        [HideInInspector]_LucentMaterialIndex("Lucent Material Index", Integer) = 0
    }

    HLSLINCLUDE
    #include "Assets/LucentPath/Shaders/Materials/OpenPbrSurface.hlsl"
    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "LucentInstancing" = "True"
        }

        Pass
        {
            Name "SRPDefaultUnlit"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull [_Cull]
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragForward
            ENDHLSL
        }

        Pass
        {
            Name "RayTracing"
            Tags { "LightMode" = "RayTracing" }

            HLSLPROGRAM
            #pragma target 6.3
            #pragma require RayTracing
            #pragma require int64
            #pragma raytracing DXRLucentPathPass
            #pragma multi_compile _ INSTANCING_ON
            #define LUCENT_PATH_OPENPBR_SHADER 1
            #include "Assets/LucentPath/Shaders/DXR/DXRLucentPathMaterialClosestHit.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "LucentPath.EditorUi.Materials.LucentPathOpenPbrShaderGUI"
}
