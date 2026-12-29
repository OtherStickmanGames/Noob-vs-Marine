Shader "Legacy/Voxel Foliage AO"
{
    Properties
    {
        _ShadowStrength("Shadow Strength", Range(0.0, 1.0)) = 0.66
        _ShadowTint("Shadow Tint", Color) = (0.14, 0.17, 0.20, 1.0)
        _FadeStart("Distance Fade Start", Float) = 28.0
        _FadeEnd("Distance Fade End", Float) = 44.0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Geometry+400"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 200

        // Lightweight single-pass multiplicative ground contact AO for instanced foliage.
        // Requires no depth texture, no texture fetch, and no ShadowCaster pass; draws after
        // opaque terrain (2000) and before cutout foliage (2450) with hardware Early-Z intact.
        Pass
        {
            Name "FoliageGroundAO"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Blend DstColor Zero

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _ShadowStrength;
                half4 _ShadowTint;
                float _FadeStart;
                float _FadeEnd;
            CBUFFER_END

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _InstanceShadowParams)
            UNITY_INSTANCING_BUFFER_END(Props)

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                half4  aoData     : TEXCOORD1; // x = effective strength, yz = stem offset in quad space, w = fogFactor
            };

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);

                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 centerWS = TransformObjectToWorld(float3(0.0, 0.0, 0.0));
                float dist = distance(centerWS, GetCameraPositionWS());
                float fadeSpan = max(_FadeEnd - _FadeStart, 0.001);
                float fade = smoothstep(0.0, 1.0, saturate((_FadeEnd - dist) / fadeSpan));

                #ifdef INSTANCING_ON
                    float4 shadowParams = UNITY_ACCESS_INSTANCED_PROP(Props, _InstanceShadowParams);
                #else
                    float4 shadowParams = float4(1.0, 0.0, 0.0, 0.0);
                #endif

                o.positionCS = TransformWorldToHClip(posWS);
                o.uv = input.uv;
                half fogFactor = half(ComputeFogFactor(o.positionCS.z));
                o.aoData = half4(half(shadowParams.x * fade) * _ShadowStrength, half2(shadowParams.yz), fogFactor);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half2 p = half2(input.uv * 2.0 - 1.0);
                half r2 = dot(p, p);
                // Smoothly drops to 0 before quad edges so cliff-clamped rectangles never show hard seams.
                half edgeFade = smoothstep(1.0h, 0.70h, r2);

                half2 stemDelta = p - input.aoData.yz;
                // Broad contact plateau covers the full blade base instead of pinching to a pinpoint.
                half contact = smoothstep(0.95h, 0.18h, dot(stemDelta, stemDelta));

                // Subtle directional offset opposite main directional light without overflowing quad bounds.
                half isDir = half(1.0 - step(0.5, _MainLightPosition.w));
                half2 sunXZ = -half2(_MainLightPosition.xz) * isDir;
                half2 dirDelta = stemDelta - sunXZ * 0.20h;
                half sunLobe = smoothstep(0.95h, 0.15h, dot(dirDelta, dirDelta));

                half aoMask = saturate(max(contact, sunLobe * 0.78h)) * edgeFade;
                half strength = saturate(input.aoData.x) * aoMask;

                half3 mult = lerp(half3(1.0h, 1.0h, 1.0h), _ShadowTint.rgb, strength);
                mult = MixFogColor(mult, half3(1.0h, 1.0h, 1.0h), input.aoData.w);
                return half4(mult, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
