#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D(_MCSurfaceSignal);
TEXTURE2D(_MCReflectionSignal);
TEXTURE2D(_MCTransmissionSignal);
TEXTURE2D(_MCHitMask);

#if defined(LUCENT_FOLIAGE)
TEXTURE2D(_BaseMap);
SAMPLER(sampler_BaseMap);
TEXTURE2D(_CoverageMap);
TEXTURE2D(_BumpMap);
SAMPLER(sampler_BumpMap);
#endif

CBUFFER_START(UnityPerMaterial)
    int _LucentMaterialIndex;
    float _MotionSpeed;
    float _MotionStrength;
    float _MotionScale;
    float4 _MotionDirection;
    float _OpenPbrBaseWeight;
    float _OpenPbrSpecularRoughness;
#if defined(LUCENT_WATER)
    float4 _WaterColor;
    float4 _WaterBodyColor;
    float _WaterDepth;
    float _WaterTurbidity;
    float _OpenPbrSpecularIOR;
#else
    float4 _BaseMap_ST;
    float4 _BaseColor;
    float4 _LeafScatterColor;
    float _LeafScatterWeight;
    float _OpenPbrGeometryThinWalled;
    float _OpenPbrSubsurfaceUseBaseMap;
    float _LeafForwardFraction;
    float _OpenPbrSpecularWeight;
    float _AlphaSource;
    float _AlphaTestedShadows;
    float _Cutoff;
    float _BumpScale;
#endif
CBUFFER_END

#include "Assets/LucentPath/Shaders/Materials/EnvironmentMotion.hlsl"

#if defined(LUCENT_WATER)
static const float _AlphaClip = 0;
static const float _OpenPbrGeometryThinWalled = 0;
#define _OpenPbrTransmissionWeight (1.0 - _WaterTurbidity)
#else
static const float _AlphaClip = 1;

static const float _OpenPbrGeometryOpacity = 1;
static const float _OpenPbrTransmissionWeight = 0;
#endif

struct EnvironmentVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
#if defined(LUCENT_FOLIAGE)
    float2 uv : TEXCOORD2;
#endif
};

EnvironmentVaryings Vert(float3 positionOS : POSITION, float3 normalOS : NORMAL, float2 uv : TEXCOORD0)
{
    EnvironmentVaryings output;
    output.positionWS = TransformObjectToWorld(positionOS);
    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.normalWS = TransformObjectToWorldNormal(normalOS);
#if defined(LUCENT_FOLIAGE)
    output.uv = uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
#endif
    return output;
}

float4 FragForward(EnvironmentVaryings input) : SV_Target
{
#if defined(LUCENT_FOLIAGE)
    float4 leaf = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
    float coverage = _AlphaSource == 1.0 ? 1.0 : SAMPLE_TEXTURE2D(_CoverageMap, sampler_BaseMap, input.uv).r;
    float baseAlpha = _AlphaSource == 2.0 ? _BaseColor.a : leaf.a;
    clip(saturate(baseAlpha * coverage) - _Cutoff);
#endif
    uint2 size = (uint2)max(_ScreenParams.xy, 1.0.xx);
    uint2 pixel = min((uint2)input.positionCS.xy, size - 1u);
    if (_ProjectionParams.x > 0.0)
        pixel.y = size.y - 1u - pixel.y;

    float3 normal = LucentMotionNormal(normalize(input.normalWS), input.positionWS);
    float facing = saturate(abs(dot(normal, GetWorldSpaceNormalizeViewDir(input.positionWS))));
#if defined(LUCENT_WATER)
    float3 preview = lerp(_WaterColor.rgb, _WaterBodyColor.rgb, _WaterTurbidity);
    float ratio = (_OpenPbrSpecularIOR - 1.0) / (_OpenPbrSpecularIOR + 1.0);
    float fresnel = lerp(ratio * ratio, 1.0, pow(1.0 - facing, 5.0));
    preview = lerp(preview, 1.0.xxx, fresnel);
#else
    float3 preview = leaf.rgb * (0.25 + 0.75 * facing);
#endif
    float3 lighting = LOAD_TEXTURE2D(_MCSurfaceSignal, pixel).rgb +
                      LOAD_TEXTURE2D(_MCReflectionSignal, pixel).rgb +
                      LOAD_TEXTURE2D(_MCTransmissionSignal, pixel).rgb;
    return float4(lerp(preview, lighting, saturate(LOAD_TEXTURE2D(_MCHitMask, pixel).r)), 1.0);
}
