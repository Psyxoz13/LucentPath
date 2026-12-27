Shader "Path Tracing RP/Water"
{
    Properties
    {
        [HideInInspector] _OpenPbrBaseWeight("Base Weight", Float) = 1
        [Header(Water column)]
        [MainColor] _WaterColor("Transmission at Reference Depth", Color) = (0.32,0.76,0.79,1)
        _WaterDepth("Reference Depth (m)", Range(0.01,10)) = 0.65
        _WaterBodyColor("Suspended Matter Color", Color) = (0.12,0.32,0.28,1)
        _WaterTurbidity("Diffuse Fraction", Range(0,1)) = 0.035

        [Header(Surface)]
        _OpenPbrSpecularIOR("Water IOR", Range(1.0,1.6)) = 1.333
        _OpenPbrSpecularRoughness("Ripple Roughness", Range(0,1)) = 0.035

        [Header(Current)]
        _MotionSpeed("Flow Speed", Range(0, 3)) = 0.56
        _MotionStrength("Flow Strength", Range(0, 0.5)) = 0.095
        _MotionScale("Flow Scale", Range(0.1, 8)) = 1
        _MotionDirection("Flow Direction (XZ)", Vector) = (0, -1, 0, 0)
        [HideInInspector]_LucentMaterialIndex("Lucent Material Index", Integer) = 0
    }

    HLSLINCLUDE
    #define LUCENT_WATER 1
    #define LUCENT_NO_COVERAGE 1
    #define LUCENT_NO_TEXTURES 1
    #define LUCENT_MODIFY_NORMAL LucentMotionNormal
    #include "Assets/LucentPath/Shaders/Materials/EnvironmentSurface.hlsl"
    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "LucentCoverageResolved" = "True"
            "LucentAnimated" = "True"
            "_BaseColor" = "_WaterBodyColor"
            "_OpenPbrTransmissionColor" = "_WaterColor"
            "_OpenPbrTransmissionDepth" = "_WaterDepth"
            "_OpenPbrTransmissionWeight" = "OneMinus:_WaterTurbidity"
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
            #define LUCENT_PATH_OPENPBR_SHADER 1
            #include "Assets/LucentPath/Shaders/DXR/DXRLucentPathMaterialClosestHit.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "LucentPath.EditorUi.Materials.LucentPathEnvironmentShaderGUI"
}
