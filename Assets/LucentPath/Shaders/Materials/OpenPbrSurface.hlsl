    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    TEXTURE2D(_CoverageMap);
    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);
    TEXTURE2D(_MetallicRoughnessMap);
    SAMPLER(sampler_MetallicRoughnessMap);
    TEXTURE2D(_BumpMap);
    SAMPLER(sampler_BumpMap);
    TEXTURE2D(_EmissionMap);
    SAMPLER(sampler_EmissionMap);
    TEXTURE2D(_MCDirectLighting);
    TEXTURE2D(_MCIndirectLighting);
    TEXTURE2D(_MCSurfaceSignal);
    TEXTURE2D(_MCReflectionSignal);
    TEXTURE2D(_MCTransmissionSignal);
    TEXTURE2D(_MCHitMask);

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseMap_ST;
        float4 _EmissionMap_ST;
        float4 _BaseColor;
        float _OpenPbrBaseWeight;
        float _OpenPbrBaseDiffuseRoughness;
        float _OpenPbrBaseMetalness;
        float _OpenPbrSpecularWeight;
        float4 _OpenPbrSpecularColor;
        float _OpenPbrSpecularRoughness;
        float _OpenPbrSpecularIOR;
        float _OpenPbrSpecularRoughnessAnisotropy;
        float _OpenPbrTransmissionWeight;
        float4 _OpenPbrTransmissionColor;
        float _OpenPbrTransmissionDepth;
        float _OpenPbrSubsurfaceWeight;
        float4 _OpenPbrSubsurfaceColor;
        float4 _OpenPbrSubsurfaceRadius;
        float _OpenPbrSubsurfaceRadiusScale;
        float _OpenPbrSubsurfaceScatterAnisotropy;
        float _OpenPbrFuzzWeight;
        float4 _OpenPbrFuzzColor;
        float _OpenPbrFuzzRoughness;
        float _OpenPbrCoatWeight;
        float4 _OpenPbrCoatColor;
        float _OpenPbrCoatRoughness;
        float _OpenPbrCoatRoughnessAnisotropy;
        float _OpenPbrCoatIOR;
        float _OpenPbrCoatDarkening;
        float _OpenPbrCoatAffectColor;
        float _OpenPbrCoatAffectRoughness;
        float _OpenPbrThinFilmWeight;
        float _OpenPbrThinFilmThickness;
        float _OpenPbrThinFilmIOR;
        float _OpenPbrEmissionLuminance;
        float4 _OpenPbrEmissionColor;
        float _OpenPbrGeometryOpacity;
        float _OpenPbrGeometryThinWalled;
        float _BumpScale;
        float _AlphaClip;
        float _AlphaSource;
        float _AlphaTestedShadows;
        float _Cutoff;
        float _Cull;
        int _LucentMaterialIndex;
        float _OpenPbrSubsurfaceUseBaseMap;
    CBUFFER_END


    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float4 tangentOS : TANGENT;
        float2 uv : TEXCOORD0;
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float3 tangentWS : TEXCOORD2;
        float3 bitangentWS : TEXCOORD3;
        float2 uv0 : TEXCOORD4;
    };

    float3 UnpackOpenPbrNormal(float4 packedNormal, float scale)
    {
        return UnpackNormalScale(packedNormal, max(scale, 0.0));
    }

    Varyings Vert(Attributes i)
    {
        Varyings o;
        float3 positionWS = TransformObjectToWorld(i.positionOS.xyz);
        float3 normalWS = TransformObjectToWorldNormal(i.normalOS);
        float3 tangentWS = TransformObjectToWorldDir(i.tangentOS.xyz);
        o.positionCS = TransformWorldToHClip(positionWS);
        o.positionWS = positionWS;
        o.normalWS = normalize(normalWS);
        o.tangentWS = normalize(tangentWS);
        o.bitangentWS = normalize(cross(o.normalWS, o.tangentWS) * i.tangentOS.w);
        o.uv0 = i.uv;
        return o;
    }

    void LoadOpenPbrPreviewLighting(uint2 pixel, out float3 directLighting, out float3 indirectLighting, out float hitMask)
    {
        directLighting = LOAD_TEXTURE2D(_MCSurfaceSignal, pixel).rgb;
        indirectLighting = LOAD_TEXTURE2D(_MCReflectionSignal, pixel).rgb + LOAD_TEXTURE2D(_MCTransmissionSignal, pixel).rgb;
        hitMask = LOAD_TEXTURE2D(_MCHitMask, pixel).r;
    }

    uint2 GetOpenPbrLightingPixel(float4 positionCS)
    {
        float2 screenSizeF = max(_ScreenParams.xy, 1.0.xx);
        uint2 screenSize = (uint2)screenSizeF;
        uint2 pixel = (uint2)floor(positionCS.xy);
        if (_ProjectionParams.x > 0.0)
            pixel.y = (screenSize.y - 1u) - pixel.y;

        return min(pixel, screenSize - 1u);
    }

    float4 FragForward(Varyings i) : SV_Target
    {
        float2 uv = i.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
        float4 baseColor = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
        float alpha = saturate(baseColor.a * _OpenPbrGeometryOpacity);
        if (_AlphaClip > 0.5)
        {
            float coverage = _AlphaSource == 1.0 ? 1.0 : SAMPLE_TEXTURE2D(_CoverageMap, sampler_BaseMap, uv).r;
            float baseAlpha = _AlphaSource == 2.0 ? _BaseColor.a * _OpenPbrGeometryOpacity : alpha;
            clip(saturate(baseAlpha * coverage) - _Cutoff);
        }

        float4 materialSample = SAMPLE_TEXTURE2D(_MetallicRoughnessMap, sampler_MetallicRoughnessMap, uv);
        float metalness = saturate(_OpenPbrBaseMetalness * materialSample.r);
        float roughness = saturate(max(0.02, _OpenPbrSpecularRoughness * materialSample.g));
        float3 normalTS = UnpackOpenPbrNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, uv), _BumpScale);
        float3x3 tbn = float3x3(normalize(i.tangentWS), normalize(i.bitangentWS), normalize(i.normalWS));
        float3 n = normalize(mul(normalTS, tbn));
        float3 v = normalize(_WorldSpaceCameraPos.xyz - i.positionWS);
        float ndv = saturate(dot(n, v));
        float3 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, i.uv0 * _EmissionMap_ST.xy + _EmissionMap_ST.zw).rgb *
            _OpenPbrEmissionColor.rgb * _OpenPbrEmissionLuminance;

        float3 fallback = baseColor.rgb * (0.05 + 0.35 * ndv) * (1.0 - metalness) +
            lerp(0.04.xxx, baseColor.rgb, metalness) * pow(1.0 - ndv, 5.0) * (1.0 - roughness);

        uint2 pixel = GetOpenPbrLightingPixel(i.positionCS);
        float3 mcDirect;
        float3 mcIndirect;
        float mcHit;
        LoadOpenPbrPreviewLighting(pixel, mcDirect, mcIndirect, mcHit);
        float3 color = lerp(fallback, emission + mcDirect + mcIndirect, saturate(mcHit));
        return float4(color, alpha);
    }
