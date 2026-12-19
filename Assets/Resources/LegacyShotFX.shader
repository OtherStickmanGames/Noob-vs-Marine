Shader "Legacy/ShotFX"
{
    Properties
    {
        _Density ("Smoke density", 2D) = "gray" {}
        _Volume ("Smoke lighting atlas", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent+10" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_Density);
            SAMPLER(sampler_Density);
            TEXTURE2D(_Volume);
            SAMPLER(sampler_Volume);
            struct Input { float3 position: POSITION; half4 color: COLOR; float4 uv: TEXCOORD0; };
            struct Varyings { float4 position: SV_POSITION; half4 color: COLOR; float4 uv: TEXCOORD0; };
            Varyings vert(Input v)
            {
                Varyings o;
                o.position = TransformObjectToHClip(v.position);
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }
            half4 frag(Varyings i): SV_Target
            {
                half3 tint = i.color.rgb;
                half a = i.color.a;
                // Zero output alpha adds light. Dust and chips use premultiplied alpha.
                if (i.uv.z < 0.5)
                {
                    if (i.uv.z < -1.5)
                    {
                        // The over-shoulder streak spans very different depths across only a few pixels.
                        float2 p = i.uv.xy / max(i.uv.w, .001);
                        half x = saturate(p.x);
                        half y = abs(p.y);
                        half core = 1 - smoothstep(.055h, .38h, y);
                        half edge = 1 - smoothstep(.08h, .98h, y);
                        half3 light = half3(.86h,.38h,.08h) * edge * edge
                            + half3(1.45h,1.05h,.54h) * core;
                        return half4(light * (a * smoothstep(.0h,.22h,x) * (.52h + .48h*x)), 0);
                    }
                    if (i.uv.z < -0.5)
                    {
                        // A smooth hot centre and softer turbulent fringe survive foreshortening.
                        half x = saturate(i.uv.x);
                        half y = abs(i.uv.y) / lerp(.08h, 1.0h, x);
                        half turbulence = SAMPLE_TEXTURE2D(_Density, sampler_Density,
                            float2(x * .65 - _Time.y * 1.8, i.uv.y * .12)).r;
                        half flame = (1 - smoothstep(.04h, .96h, y)) * (.71h + .5h * turbulence);
                        half core = (1 - smoothstep(.06h,.47h,y)) * smoothstep(.09h,.91h,x);
                        half3 fire = (tint * flame + half3(1.6h,1.15h,.52h) * core) * smoothstep(0,.25h,x);
                        return half4(fire * a, 0);
                    }
                    half edge = saturate(1 - abs(i.uv.y) / lerp(0.08h, 1.0h, i.uv.x));
                    half core = smoothstep(0.73h, 0.98h, edge);
                    half3 light = tint * edge * edge + core * (0.65h + tint);
                    return half4(light * a * smoothstep(0, 0.55h, i.uv.x), 0);
                }
                if (i.uv.z > 9.5 && i.uv.z < 10.5)
                {
                    half2 q = i.uv.xy;
                    half radius = length(q);
                    half halo = saturate(1 - radius);
                    half core = 1 - smoothstep(.21h, .43h, radius);
                    half3 hot = half3(1.8h, 1.45h, .77h) * core + tint * (halo * halo * 2.6h);
                    return half4(hot * a, 0);
                }
                if (i.uv.z > 8.5 && i.uv.z < 9.5)
                {
                    // White-hot centre, irregular expanding amber vapour and a short forward lobe.
                    float2 p = i.uv.xy;
                    half age = tint.r;
                    half reach = tint.g;
                    half2 flow = SAMPLE_TEXTURE2D(_Density, sampler_Density,
                        p * .24 + float2(tint.b - age * .14, tint.b * 2.2 + age * .05)).rb - .5h;
                    half2 q = p + flow * (.21h + age * .33h);
                    half bulb = length((q + half2(.14h * reach,0)) * half2(1.22h,1.0h));
                    half jet = length((q - half2(.36h,0)) * half2(1.18h,2.1h));
                    half r = lerp(bulb,min(bulb,jet),reach);
                    half flame = 1 - smoothstep(.24h,.85h,r + age * .17h);
                    half core = 1 - smoothstep(.04h,.56h,bulb + age * .2h);
                    half falloff = 1 - smoothstep(.72h,.99h,max(abs(p.x),abs(p.y)));
                    half3 fire = half3(1.95h,.78h,.135h) * flame * (.91h + flow.x * .54h)
                               + half3(2.1h,1.87h,1.31h) * core;
                    return half4(fire * (falloff * a),0);
                }
                if (i.uv.z > 6.5)
                {
                    // Four pre-integrated volumes. RGB hold opacity, scattered light and depth.
                    bool impact = i.uv.z > 10.5;
                    half age = saturate(i.uv.z - (impact ? 11.0 : 7.0));
                    float index = min(3.0, floor((impact ? i.uv.w : tint.b) * 4));
                    float2 tile = float2(frac(index * .5), floor(index * .5) * .5);
                    float2 q = i.uv.xy;
                    half3 vol = SAMPLE_TEXTURE2D(_Volume, sampler_Volume, tile + .25 + q * .248).rgb;
                    a *= (1 - smoothstep(.23h, .99h, age)) * (1 - smoothstep(.72h, .99h, dot(q,q)));
                    half3 light = half3(.13h,.11h,.10h) * vol.r + half3(.76h,.74h,.71h) * vol.g
                        + half3(.14h,.13h,.12h) * vol.b;
                    if (impact)
                    {
                        half flash = 1 - smoothstep(.02h, .28h, age);
                        light = tint * (.19h * vol.r + .94h * vol.g + .17h * vol.b
                            + .72h * flash * vol.g);
                    }
                    else if (tint.r < .5h)
                    {
                        half heat = 1 - smoothstep(.04h, .39h, age);
                        light = half3(.065h,.042h,.026h) * vol.r + half3(.67h,.52h,.38h) * vol.g
                            + half3(.18h,.13h,.08h) * vol.b
                            + half3(2.55h,.62h,.065h) * heat * (vol.g + vol.r * .28h);
                    }
                    return half4(light * a, vol.r * a);
                }
                if (i.uv.z > 4.5)
                {
                    half age = saturate(i.uv.z - 5.0);
                    float2 q = i.uv.xy;
                    float2 coord = q * float2(.145 * tint.r,.127);
                    coord += float2(tint.b, tint.b * 2.7) + age * float2(.055,-.087);
                    half3 cloud = SAMPLE_TEXTURE2D(_Density, sampler_Density, coord).rgb;
                    half grain = cloud.r - .5h;
                    half drift = (cloud.b - .5h) * (.19h + .44h * age);
                    half y = q.y - drift;
                    half width = .19h + .49h * age;
                    half radius = abs(y) / width;
                    half opacity = smoothstep(-.25h, .86h, 1 - radius + grain * .75h);
                    opacity *= 1 - smoothstep(.63h, .99h, abs(q.y));
                    half ends = smoothstep(0.0,lerp(2.8,1.0,tint.r),q.x) * smoothstep(0.0,.44 + age * 2.6,i.uv.w);
                    a *= ends * opacity * (1 - smoothstep(.19h,1.0h,age));
                    a *= saturate(.81h + grain * .68h - age * .22h);
                    // R and G are offset samples of the same density field, approximating top lighting.
                    half lit = saturate(.47h + (cloud.r - cloud.g) * .92h + y * .67h + grain * .42h);
                    half3 smoke = lerp(half3(.095h,.086h,.081h), half3(.97h,.91h,.82h), lit);
                    half heat = saturate(1 - age * 7);
                    smoke += half3(1.6h,.54h,.07h) * heat * heat * opacity;
                    return half4(smoke * a, a);
                }
                if (i.uv.z < 2.5)
                {
                    half f = saturate(1 - dot(i.uv.xy, i.uv.xy));
                    if (i.uv.z < 1.5)
                        return half4((tint + f*f*f) * (a*f*f), 0);
                    a *= f*f;
                }
                return half4(tint * a, a);
            }
            ENDHLSL
        }
    }
}
