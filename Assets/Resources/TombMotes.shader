Shader "Legacy/Tomb Motes"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Blend One One
            ColorMask RGB
            Cull Off
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float3 position : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };
            struct Varyings
            {
                float4 position : SV_POSITION;
                half3 glow : COLOR;
                half2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(input.position);
                output.position = TransformWorldToHClip(world);
                float d = distance(world, GetCameraPositionWS());
                half fade = smoothstep(1.5, 5.0, d) * (1 - smoothstep(55.0, 96.0, d));
                output.glow = input.color.rgb * (input.color.a * fade);
                output.uv = input.uv * 2 - 1;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // A small, almost square ember with a soft, circular penumbra.
                half2 p = abs(input.uv);
                half core = 1 - smoothstep(.095h, .24h, max(p.x, p.y));
                half halo = saturate(1 - dot(p, p));
                halo *= halo;
                return half4(input.glow * (core * 2.3h + halo * halo * .38h), 0);
            }
            ENDHLSL
        }
    }
}
