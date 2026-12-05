Shader "Hidden/LucentPath/FXAA"
{
    SubShader
    {
        Pass
        {
            Name "FXAA"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #define _FXAA 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PostProcessing/Common.hlsl"

            float4 _LucentFxaaSourceSize;

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = UnityStereoTransformScreenSpaceTex(input.texcoord);
                float4 color = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
                color.rgb = ApplyFXAA(color.rgb, uv, int2(uv * _LucentFxaaSourceSize.xy),
                    _LucentFxaaSourceSize, _BlitTexture, 1.0, 1.0);
                return color;
            }
            ENDHLSL
        }
    }
}
