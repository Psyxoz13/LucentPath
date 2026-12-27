Shader "Hidden/LucentPath/Present"
{
    SubShader
    {
        Pass
        {
            Cull Off ZTest Always ZWrite Off Blend Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_fragment _ HDR_COLORSPACE_CONVERSION_AND_ENCODING
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/HDROutput.hlsl"

            TEXTURE2D(_LucentDisplayColor);
            TEXTURE2D(_LucentDisplayUI);
            SAMPLER(sampler_LinearClamp);
            float4 _LucentDisplayParams;
            float _LucentDisplayHasUI;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(uint id : SV_VertexID)
            {
                Varyings output;
                output.positionCS = GetFullScreenTriangleVertexPosition(id);
                output.uv = GetFullScreenTriangleTexCoord(id);
                output.uv.y = output.uv.y * _LucentDisplayParams.x + _LucentDisplayParams.y;
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float4 color = SAMPLE_TEXTURE2D_LOD(_LucentDisplayColor, sampler_LinearClamp, input.uv, 0);
                #if defined(HDR_COLORSPACE_CONVERSION_AND_ENCODING)
                float3 nits = RotateRec709ToOutputSpace(color.rgb) * _LucentDisplayParams.z;
                if (_LucentDisplayHasUI > 0)
                {
                    float4 ui = SAMPLE_TEXTURE2D_LOD(_LucentDisplayUI, sampler_LinearClamp, input.uv, 0);
                    nits = SceneUIComposition(ui, nits, _LucentDisplayParams.z, _LucentDisplayParams.w);
                }
                color.rgb = OETF(nits, _LucentDisplayParams.w);
                #endif
                return color;
            }
            ENDHLSL
        }
    }
}
