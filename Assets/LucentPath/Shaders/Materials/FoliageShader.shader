Shader "Path Tracing RP/Foliage"
{
    Properties
    {
        [HideInInspector] _OpenPbrBaseWeight("Base Weight", Float) = 1
        [HideInInspector] _OpenPbrGeometryThinWalled("Thin Walled", Float) = 1
        [HideInInspector] _OpenPbrSubsurfaceUseBaseMap("Tint Scattering", Float) = 1
        [Header(Leaf surface)]
        [MainTexture] _BaseMap("Leaf Albedo", 2D) = "white" {}
        [MainColor] _BaseColor("Leaf Tint", Color) = (1,1,1,1)
        [NoScaleOffset] _CoverageMap("Silhouette (R)", 2D) = "white" {}
        [Enum(Combined,0,Base Alpha,1,Coverage Map,2)] _AlphaSource("Alpha Source", Float) = 0
        [ToggleUI] _AlphaTestedShadows("Alpha-Tested Shadows", Float) = 1
        _Cutoff("Alpha Cutoff", Range(0,1)) = 0.4
        [Normal][NoScaleOffset] _BumpMap("Leaf Normal", 2D) = "bump" {}
        _BumpScale("Vein Strength", Range(0,2)) = 0.6
        _OpenPbrSpecularRoughness("Surface Roughness", Range(0,1)) = 0.65
        _OpenPbrSpecularWeight("Specular Weight", Range(0,1)) = 0.35

        [Header(Thin leaf subsurface scattering)]
        _LeafScatterColor("Scattering Tint", Color) = (0.86,1,0.59,1)
        _LeafScatterWeight("Scattering Weight", Range(0,1)) = 0.55
        _LeafForwardFraction("Forward Fraction", Range(0,1)) = 0.72

        [Header(Wind)]
        _MotionSpeed("Flutter Speed", Range(0, 3)) = 1.15
        _MotionStrength("Flutter Strength", Range(0, 0.5)) = 0.12
        _MotionScale("Flutter Scale", Range(0.1, 8)) = 2
        _MotionDirection("Flutter Direction (XZ)", Vector) = (1, 0.35, 0, 0)
        [HideInInspector]_LucentMaterialIndex("Lucent Material Index", Integer) = 0
    }

    HLSLINCLUDE
    #define LUCENT_FOLIAGE 1
    #define LUCENT_MODIFY_NORMAL LucentMotionNormal
    #include "Assets/LucentPath/Shaders/Materials/EnvironmentSurface.hlsl"
    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderType" = "TransparentCutout"
            "Queue" = "AlphaTest"
            "LucentInstancing" = "True"
            "LucentCoverageResolved" = "True"
            "LucentAnimated" = "True"
            "_OpenPbrSubsurfaceColor" = "_LeafScatterColor"
            "_OpenPbrSubsurfaceWeight" = "_LeafScatterWeight"
            "_OpenPbrSubsurfaceScatterAnisotropy" = "Signed:_LeafForwardFraction"
        }

        Pass
        {
            Name "SRPDefaultUnlit"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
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

    CustomEditor "LucentPath.EditorUi.Materials.LucentPathEnvironmentShaderGUI"
}
