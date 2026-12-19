Shader "Legacy/Valley Snow"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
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
                float3 seed : POSITION;
                float2 corner : TEXCOORD0;
            };
            struct Varyings
            {
                float4 position : SV_POSITION;
                half2 corner : TEXCOORD0;
                half alpha : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 seed = input.seed;
                float t = _Time.y;
                float phase = t * (.6 + seed.z) + seed.x * 90;
                float3 wind = float3(.58 * t + .54 * sin(phase), -t * (1.2 + seed.x * 1.35),
                                     -.21 * t + .33 * cos(phase));
                // Tile a world-space flurry around each camera. At a wrap the
                // flake is already transparent, including during the spawn drop.
                float3 eye = GetCameraPositionWS();
                float3 delta = (frac(seed + (wind - eye) / 76 + .5) - .5) * 76;
                float d = length(delta);
                float3 view = TransformWorldToView(eye + delta);
                float size = .042 + .115 * seed.y * seed.y;
                view.xy += input.corner * size * float2(1, 1.14);
                output.position = mul(UNITY_MATRIX_P, float4(view, 1));
                output.corner = input.corner;
                output.alpha = smoothstep(.8, 3.8, d) * (1 - smoothstep(20, 37, d)) * (.5 + seed.z * .45);
                return output;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half r2 = dot(i.corner, i.corner);
                half soft = saturate(1 - r2);
                return half4(1.24h, 1.4h, 1.6h, i.alpha * soft * soft);
            }
            ENDHLSL
        }
    }
}
