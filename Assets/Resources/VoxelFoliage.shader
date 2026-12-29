Shader "Legacy/Voxel Foliage"
{
    Properties
    {
        [MainTexture] _BaseMap("Foliage Atlas (2x2 RGBA)", 2D) = "white" {}
        _BaseColor("Tint Color", Color) = (1, 1, 1, 1)
        _Cutoff("Alpha Clipping", Range(0.0, 1.0)) = 0.42
        _WindSpeed("Wind Speed", Float) = 1.35
        _WindStrength("Wind Strength", Float) = 0.085
        _FadeStart("Distance Fade Start", Float) = 68.0
        _FadeEnd("Distance Fade End", Float) = 98.0
        _ShadowFadeStart("Shadow Fade Start", Float) = 28.0
        _ShadowFadeEnd("Shadow Fade End", Float) = 44.0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "AlphaTest"
            "RenderType" = "TransparentCutout"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 200

        // Lightweight single-pass cutout without ShadowCaster for crisp WebGL 2.0 / PC performance.
        // Supports both GPU Instancing (static foliage layer with distance-sink fade) and standard dynamic meshes (VoxelFoliageFx).
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite On
            Blend One Zero

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _Cutoff;
                float _WindSpeed;
                float _WindStrength;
                float _FadeStart;
                float _FadeEnd;
                float _ShadowFadeStart;
                float _ShadowFadeEnd;
            CBUFFER_END

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _InstanceTileAndMode)
                UNITY_DEFINE_INSTANCED_PROP(float4, _InstanceColor)
            UNITY_INSTANCING_BUFFER_END(Props)

            float4 _LegacyJungleCenter;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 tileCoord  : TEXCOORD1;
                float4 color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 uvAndTile  : TEXCOORD1;
                half3  normalWS   : TEXCOORD2;
                half   fogFactor  : TEXCOORD3;
                half3  sh         : TEXCOORD4;
                half3  aoData     : TEXCOORD5; // x = crevice AO, y = 1 grounded / 0 hanging, z = synced ground shadow fade
                half4  color      : COLOR0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);

                float3 posWS;
                float2 tileCoord;
                float swayFactor;
                float fade = 1.0;

                #ifdef INSTANCING_ON
                    float4 tileAndMode = UNITY_ACCESS_INSTANCED_PROP(Props, _InstanceTileAndMode);
                    float4 instColor = UNITY_ACCESS_INSTANCED_PROP(Props, _InstanceColor);
                    tileCoord = tileAndMode.xy;
                    float anchorMode = tileAndMode.w;
                    float creviceAO = tileAndMode.z > 0.001 ? tileAndMode.z : 1.0;

                    // Local origin (0,0,0) is the root base for grounded plants and top wall anchor for hanging vines.
                    float3 anchorWS = TransformObjectToWorld(float3(0.0, 0.0, 0.0));
                    float dist = distance(anchorWS, GetCameraPositionWS());
                    float fadeSpan = max(_FadeEnd - _FadeStart, 0.001);
                    fade = smoothstep(0.0, 1.0, saturate((_FadeEnd - dist) / fadeSpan));

                    float shadowFade = 0.0;
                    if (_ShadowFadeEnd > 0.001)
                    {
                        float shadowSpan = max(_ShadowFadeEnd - _ShadowFadeStart, 0.001);
                        shadowFade = smoothstep(0.0, 1.0, saturate((_ShadowFadeEnd - dist) / shadowSpan));
                    }

                    float widthFade = lerp(0.65, 1.0, fade);
                    float3 localPos = input.positionOS.xyz * float3(widthFade, fade, widthFade);
                    posWS = TransformObjectToWorld(localPos);

                    swayFactor = anchorMode >= 0.5 ? input.uv.y : (1.0 - input.uv.y);
                    o.aoData = half3(half(creviceAO), anchorMode >= 0.5 ? 1.0h : 0.0h, half(shadowFade));
                    o.color = half4(instColor.rgb * input.color.rgb, 1.0h);
                #else
                    posWS = TransformObjectToWorld(input.positionOS.xyz);
                    tileCoord = input.tileCoord;
                    // color.a >= 0.5 => grounded grass/fern/reed (anchored at uv.y == 0).
                    // color.a <  0.5 => hanging vine (anchored at uv.y == 1).
                    swayFactor = input.color.a >= 0.5h ? input.uv.y : (1.0 - input.uv.y);
                    o.aoData = half3(1.0h, 1.0h, 0.0h);
                    o.color = input.color;
                #endif

                float bend = swayFactor * swayFactor * fade;
                float phase = _Time.y * _WindSpeed + posWS.x * 0.37 + posWS.z * 0.43 + posWS.y * 0.21;
                float gust = sin(phase) * 0.65 + sin(phase * 2.13 + posWS.x * 0.19) * 0.35;
                posWS.x += gust * _WindStrength * bend;
                posWS.z += cos(phase * 0.87 + posWS.z * 0.29) * (_WindStrength * 0.65) * bend;

                o.positionWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.uvAndTile = float4(input.uv, tileCoord);
                o.normalWS = NormalizeNormalPerVertex(TransformObjectToWorldNormal(input.normalOS));
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                o.sh = SampleSHVertex(o.normalWS);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // Clamp slightly inside each 2x2 cell so mipmaps never bleed neighboring sprite edges.
                float2 localUv = clamp(input.uvAndTile.xy, 0.012, 0.988);
                float2 dx = ddx(localUv) * 0.5;
                float2 dy = ddy(localUv) * 0.5;
                float maxGrad = max(max(abs(dx.x), abs(dx.y)), max(abs(dy.x), abs(dy.y)));
                float cap = min(1.0, 0.125 / max(maxGrad, 1e-8));
                float2 atlasUv = (input.uvAndTile.zw + localUv) * 0.5;

                half4 tex = SAMPLE_TEXTURE2D_GRAD(_BaseMap, sampler_BaseMap, atlasUv, dx * cap, dy * cap);
                clip(tex.a - _Cutoff);

                half3 albedo = tex.rgb * _BaseColor.rgb * input.color.rgb;
                half rootAO = 1.0h;
                #ifdef INSTANCING_ON
                    albedo *= input.aoData.x;
                    // Synchronized with ground AO quad strength (~0.45 linear at soil contact) and distance fade.
                    half contactDarken = input.aoData.y >= 0.5h
                        ? lerp(0.68h, 1.0h, smoothstep(0.0h, 0.34h, half(input.uvAndTile.y)))
                        : lerp(0.84h, 1.0h, smoothstep(0.0h, 0.24h, 1.0h - half(input.uvAndTile.y)));
                    rootAO = lerp(1.0h, contactDarken, input.aoData.z);
                #endif

                Light mainLight = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                half3 n = normalize(input.normalWS);
                // Soft wrap lighting keeps flat cross-quad blades rich from every camera angle without dark backs.
                half ndl = saturate(dot(n, mainLight.direction) * 0.45h + 0.55h);
                half shadow = lerp(0.58h, 1.0h, mainLight.shadowAttenuation);
                half3 lit = albedo * (mainLight.color * (ndl * shadow * 0.85h) + max(input.sh, half3(0.22h, 0.22h, 0.22h)));

                UNITY_BRANCH
                if (_LegacyJungleCenter.w > 0.5)
                {
                    // Match terrain olive-green mood compensation while keeping MoonlitValley character lighting intact.
                    lit *= half3(1.06h, 1.10h, 0.76h);
                    lit += half3(0.010h, 0.032h, 0.014h) * albedo;

                    // Subtle golden warmth from the central shrine spilling onto nearby courtyard foliage.
                    float3 courtDelta = (input.positionWS - _LegacyJungleCenter.xyz) - float3(0, -18.5, 0);
                    half spill = half(saturate(1.0 - dot(courtDelta, courtDelta) * 0.0019));
                    lit += half3(0.42h, 0.24h, 0.05h) * (spill * spill) * (0.18h + albedo);
                }

                lit *= rootAO;
                lit = MixFog(lit, input.fogFactor);
                return half4(lit, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
