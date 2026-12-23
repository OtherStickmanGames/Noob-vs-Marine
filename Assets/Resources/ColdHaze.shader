Shader "Legacy/Cold Haze"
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
                float3 position : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                half4 tint : COLOR;
                half2 p : TEXCOORD0;
                float3 phase : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(input.position);
                output.position = TransformWorldToHClip(world);

                // Smooth near fade so mist never clips abruptly across camera lens, plus far atmospheric roll-off.
                float d = distance(world, GetCameraPositionWS());
                half distFade = smoothstep(2.0, 7.0, d) * (1.0 - smoothstep(115.0, 210.0, d));
                output.tint = half4(input.color.rgb, input.color.a * distFade);

                // Continuous spatial phase varies smoothly across mist puffs without sudden floor-grid steps.
                float t = _Time.y * 0.24 + dot(world, float3(0.11, 0.17, 0.13));
                float2 p = input.uv * 2.0 - 1.0;
                output.p = p;
                // These three phases are affine across the billboard. Interpolate
                // them before applying the nonlinear wave functions per pixel.
                output.phase = float3(p.x * 2.8 + t, p.y * 2.4 - t * 0.75,
                                      (p.x - p.y) * 4.0 + t * 1.15);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half r2 = dot(input.p, input.p);
                if (r2 >= 1.0h || input.tint.a <= 0.0h) return 0;
                half smooth = saturate(1.0h - r2);
                half radial = smooth * smooth * (3.0h - 2.0h * smooth);

                // Soft multi-lobe vapor silhouette breaks circular billboard edges into natural mist wisps.
                half wisp = 0.72h
                    + 0.18h * sin(input.phase.x) * cos(input.phase.y)
                    + 0.10h * sin(input.phase.z);

                half alpha = input.tint.a * radial * saturate(wisp);
                return half4(input.tint.rgb, alpha);
            }
            ENDHLSL
        }
    }
}
