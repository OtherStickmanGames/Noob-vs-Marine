Shader "Legacy/Procedural Biome Sky"
{
    Properties
    {
        _ZenithColor("Zenith Color", Color) = (0.14, 0.36, 0.72, 1)
        _MidSkyColor("Mid Sky Color", Color) = (0.42, 0.66, 0.90, 1)
        _HorizonColor("Horizon Color", Color) = (0.86, 0.80, 0.68, 1)
        _GroundColor("Ground Color", Color) = (0.28, 0.22, 0.16, 1)

        _FogBlendColor("Fog Blend Color", Color) = (0.86, 0.80, 0.68, 1)
        _FogBlendStrength("Horizon Fog Blend", Range(0.0, 1.0)) = 0.85

        _SunDirection("Celestial Direction", Vector) = (0.3, 0.6, 0.7, 0)
        [HDR] _SunColor("Sun / Moon Color", Color) = (2.8, 2.5, 2.1, 1)
        _SunAngularSize("Celestial Disc Size", Range(0.005, 0.15)) = 0.032
        _HaloColor("Atmospheric Halo Color", Color) = (1.0, 0.72, 0.44, 1)
        _HaloExponent("Halo Tightness", Range(2.0, 64.0)) = 10.0
        _HaloIntensity("Halo Intensity", Range(0.0, 2.0)) = 0.65

        _CloudLitColor("Cloud Lit Color", Color) = (1.0, 0.96, 0.90, 1)
        _CloudShadowColor("Cloud Shadow Color", Color) = (0.50, 0.56, 0.66, 1)
        _CloudScale("Cloud Scale", Range(0.2, 4.0)) = 1.0
        _CloudCoverage("Cloud Coverage", Range(0.0, 1.0)) = 0.42
        _CloudSoftness("Cloud Softness", Range(0.05, 0.6)) = 0.22
        _CloudWarp("Cloud Domain Warp", Range(0.0, 1.5)) = 0.45
        _CloudSpeed("Cloud Drift Speed", Range(0.0, 0.05)) = 0.004
        _CloudOffset("Cloud Seed Offset", Vector) = (1.7, 3.4, 8.2, 5.1)

        _CirrusCoverage("Cirrus Coverage", Range(0.0, 1.0)) = 0.35
        _CirrusOpacity("Cirrus Opacity", Range(0.0, 1.0)) = 0.35

        _StarIntensity("Starfield Intensity", Range(0.0, 2.0)) = 0.0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "RenderPipeline" = "UniversalPipeline"
            "PreviewType" = "Skybox"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "ProceduralBiomeSky"
            Cull Off
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex SkyVert
            #pragma fragment SkyFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 viewDirOS : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _ZenithColor;
                half4 _MidSkyColor;
                half4 _HorizonColor;
                half4 _GroundColor;
                half4 _FogBlendColor;
                half _FogBlendStrength;

                float4 _SunDirection;
                half4 _SunColor;
                half _SunAngularSize;
                half4 _HaloColor;
                half _HaloExponent;
                half _HaloIntensity;

                half4 _CloudLitColor;
                half4 _CloudShadowColor;
                half _CloudScale;
                half _CloudCoverage;
                half _CloudSoftness;
                half _CloudWarp;
                half _CloudSpeed;
                float4 _CloudOffset;

                half _CirrusCoverage;
                half _CirrusOpacity;
                half _StarIntensity;
            CBUFFER_END

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float3 Hash33(float3 p3)
            {
                p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yxz + 33.33);
                return frac((p3.xxy + p3.yxx) * p3.zyx);
            }

            float SmoothNoise2(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);

                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));

                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float CloudFbm(float2 p)
            {
                float sum = 0.0;
                float amp = 0.5;
                float2x2 rot = float2x2(0.80, -0.60, 0.60, 0.80);
                for (int k = 0; k < 4; k++)
                {
                    sum += amp * SmoothNoise2(p);
                    p = mul(rot, p) * 2.03 + float2(17.1, 31.7);
                    amp *= 0.5;
                }
                return sum * (1.0 / 0.9375);
            }

            half SampleStarfield(float3 dir)
            {
                if (_StarIntensity <= 0.001h || dir.y <= 0.02)
                    return 0.0h;

                float3 grid = dir * 135.0;
                float3 cell = floor(grid);
                float3 local = frac(grid) - 0.5;

                float3 rnd = Hash33(cell);
                if (rnd.x < 0.962)
                    return 0.0h;

                float3 starCenter = (rnd - 0.5) * 0.48;
                float dist = length(local - starCenter);
                half disc = smoothstep(0.16, 0.015, dist);
                half flicker = 0.72h + 0.28h * sin(_Time.y * 1.4 + rnd.z * 62.83);
                half altMask = smoothstep(0.03, 0.28, dir.y);
                return disc * flicker * altMask * _StarIntensity;
            }

            Varyings SkyVert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.viewDirOS = input.positionOS.xyz;
                return output;
            }

            half4 SkyFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 dir = normalize(input.viewDirOS);
                float3 sunDir = normalize(_SunDirection.xyz);
                float y = dir.y;

                // 1. Smooth multi-band atmospheric dome gradient.
                half midT = pow(saturate(y), 0.42);
                half zenithT = pow(saturate(y), 1.15);
                half3 skyCol = lerp(_HorizonColor.rgb, _MidSkyColor.rgb, midT);
                skyCol = lerp(skyCol, _ZenithColor.rgb, zenithT);

                if (y < 0.0)
                {
                    half groundT = smoothstep(0.0, -0.25, y);
                    skyCol = lerp(_HorizonColor.rgb, _GroundColor.rgb, groundT);
                }

                // 2. Solar/lunar Mie atmospheric scattering glow & crisp disc.
                float sunDot = saturate(dot(dir, sunDir));
                half halo = pow(sunDot, _HaloExponent) * _HaloIntensity;
                half wideMie = pow(sunDot, 4.0) * (_HaloIntensity * 0.22h);
                skyCol += _HaloColor.rgb * (halo + wideMie) * smoothstep(-0.08, 0.15, y);

                float sunAngle = acos(clamp(dot(dir, sunDir), -1.0, 1.0));
                float sunEdge = _StarIntensity > 0 ? .002 : max(0.004, _SunAngularSize * 0.25);
                if (_StarIntensity > 0)
                    skyCol += _HaloColor.rgb * exp(-sunAngle * 13.0) * 1.35;
                half sunDisc = smoothstep(_SunAngularSize + sunEdge, _SunAngularSize - sunEdge, sunAngle)
                             * smoothstep(-0.04, 0.03, y);

                // 3. Stars behind clouds (visible at twilight / dusk).
                half stars = SampleStarfield(dir);

                // 4. Perspective-projected smooth volumetric + cirrus cloud layers.
                half cloudAlpha = 0.0h;
                half3 cloudRgb = 0.0h;

                if (y > 0.005)
                {
                    float projScale = rcp(max(0.09, y + 0.16));
                    float2 skyPlane = dir.xz * projScale;
                    float2 drift = float2(_Time.y * _CloudSpeed, _Time.y * (_CloudSpeed * 0.35));

                    // Secondary high-altitude wispy cirrus layer.
                    if (_CirrusCoverage > 0.01h && _CirrusOpacity > 0.005h)
                    {
                        float2 cuv = skyPlane * (_CloudScale * 1.65) * float2(1.0, 2.15) + _CloudOffset.zw + drift * 0.55;
                        float cw = CloudFbm(cuv * 0.65);
                        float cn = CloudFbm(cuv + float2(cw, cw * 0.7) * 0.65);
                        half cirrus = smoothstep(1.0 - _CirrusCoverage, 1.0 - _CirrusCoverage + 0.28, cn) * _CirrusOpacity;
                        cirrus *= smoothstep(0.01, 0.18, y);

                        half3 cirrusCol = lerp(_CloudLitColor.rgb, _HaloColor.rgb + 0.35h, pow(sunDot, 3.0) * 0.45h);
                        skyCol = lerp(skyCol, cirrusCol, cirrus * 0.75h);
                        stars *= (1.0h - cirrus * 0.85h);
                    }

                    // Primary cumulus/stratus layer with directional self-shadow & solar silver-lining.
                    if (_CloudCoverage > 0.01h)
                    {
                        float2 uv1 = skyPlane * _CloudScale + _CloudOffset.xy + drift;
                        float2 warp = float2(CloudFbm(uv1 * 0.52 + float2(2.1, 4.7)), CloudFbm(uv1 * 0.52 - float2(5.3, 1.9)));
                        float n1 = CloudFbm(uv1 + warp * _CloudWarp);

                        half thresh = 1.0h - _CloudCoverage;
                        half density = smoothstep(thresh, thresh + _CloudSoftness, n1);
                        density *= smoothstep(0.008, 0.15, y);

                        float2 sunStep = sunDir.xz * (0.14 * _CloudScale);
                        float nTowardSun = CloudFbm(uv1 + warp * _CloudWarp + sunStep);
                        half sunLit = saturate((n1 - nTowardSun) * 2.8h + 0.55h);
                        half silverLining = pow(sunDot, 6.0) * (1.0h - density * 0.55h) * 0.85h;

                        cloudRgb = lerp(_CloudShadowColor.rgb, _CloudLitColor.rgb, sunLit);
                        cloudRgb += _HaloColor.rgb * silverLining;
                        if (_StarIntensity > 0)
                        {
                            // A break in the night clouds leaves the lunar disc visible as they drift.
                            float detail = SmoothNoise2(uv1 * 19 + warp * 6) - .5;
                            float billow = n1 + detail * .085;
                            density = smoothstep(thresh, thresh + _CloudSoftness, billow)
                                    * smoothstep(.025, .16, y)
                                    * smoothstep(_SunAngularSize * 1.2, .24 + detail * .17, sunAngle);
                            half lining = pow(sunDot, 15.0) * saturate(1.35h - density);
                            cloudRgb = lerp(_CloudShadowColor.rgb, _CloudLitColor.rgb, sunLit * sunLit);
                            cloudRgb += _HaloColor.rgb * lining * (.85 + detail);
                        }
                        cloudAlpha = density;
                    }
                }

                // Compose celestial disc + stars behind opaque clouds, then clouds on top.
                skyCol += half3(stars, stars * 0.98h, stars * 1.04h) * (1.0h - cloudAlpha);
                skyCol = lerp(skyCol + _SunColor.rgb * sunDisc * (1.0h - cloudAlpha * 0.85h), cloudRgb, cloudAlpha * 0.92h);

                // 5. Smooth horizon haze blending seamlessly into scene RenderSettings.fogColor.
                half horizonHaze = pow(1.0h - smoothstep(0.0, 0.22, abs(y)), 1.65h) * _FogBlendStrength;
                skyCol = lerp(skyCol, _FogBlendColor.rgb, horizonHaze);

                return half4(skyCol, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback "Skybox/Procedural"
}
