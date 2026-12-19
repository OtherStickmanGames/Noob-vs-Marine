#ifndef LEGACY_VOXEL_SIMPLE_LIT_PASS_INCLUDED
#define LEGACY_VOXEL_SIMPLE_LIT_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif
#include "Assets/Art/Shaders/BlockAtlas.hlsl"

struct Attributes
{
    float4 positionOS        : POSITION;
    float3 normalOS          : NORMAL;
    float4 tangentOS         : TANGENT;
    float2 texcoord          : TEXCOORD0;
    float2 staticLightmapUV  : TEXCOORD1;
    float2 dynamicLightmapUV : TEXCOORD2;
    float3 tileCoord         : TEXCOORD3;
    float4 color             : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 uvAndTile                : TEXCOORD0;
    float3 positionWS               : TEXCOORD1;

    #ifdef _NORMALMAP
        half4 normalWS              : TEXCOORD2;
        half4 tangentWS             : TEXCOORD3;
        half4 bitangentWS           : TEXCOORD4;
    #else
        half3 normalWS              : TEXCOORD2;
    #endif

    #ifdef _ADDITIONAL_LIGHTS_VERTEX
        half4 fogFactorAndVertexLight : TEXCOORD5;
    #else
        half fogFactor              : TEXCOORD5;
    #endif

    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        float4 shadowCoord          : TEXCOORD6;
    #endif

    DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 7);

#ifdef DYNAMICLIGHTMAP_ON
    float2 dynamicLightmapUV        : TEXCOORD8;
#endif

#ifdef USE_APV_PROBE_OCCLUSION
    float4 probeOcclusion           : TEXCOORD9;
#endif

    half4 tintAndAO                 : COLOR0;
    float4 positionCS               : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

void InitializeInputData(Varyings input, half3 normalTS, out InputData inputData)
{
    inputData = (InputData)0;

    inputData.positionWS = input.positionWS;
#if defined(DEBUG_DISPLAY)
    inputData.positionCS = input.positionCS;
#endif

    #ifdef _NORMALMAP
        half3 viewDirWS = half3(input.normalWS.w, input.tangentWS.w, input.bitangentWS.w);
        inputData.tangentToWorld = half3x3(input.tangentWS.xyz, input.bitangentWS.xyz, input.normalWS.xyz);
        inputData.normalWS = TransformTangentToWorld(normalTS, inputData.tangentToWorld);
    #else
        half3 viewDirWS = GetWorldSpaceNormalizeViewDir(inputData.positionWS);
        inputData.normalWS = input.normalWS;
    #endif

    inputData.normalWS = NormalizeNormalPerPixel(inputData.normalWS);
    viewDirWS = SafeNormalize(viewDirWS);
    inputData.viewDirectionWS = viewDirWS;

    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        inputData.shadowCoord = input.shadowCoord;
    #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
        inputData.shadowCoord = TransformWorldToShadowCoord(inputData.positionWS);
    #else
        inputData.shadowCoord = float4(0, 0, 0, 0);
    #endif

    #ifdef _ADDITIONAL_LIGHTS_VERTEX
        inputData.fogCoord = InitializeInputDataFog(float4(inputData.positionWS, 1.0), input.fogFactorAndVertexLight.x);
        inputData.vertexLighting = input.fogFactorAndVertexLight.yzw;
    #else
        inputData.fogCoord = InitializeInputDataFog(float4(inputData.positionWS, 1.0), input.fogFactor);
        inputData.vertexLighting = half3(0, 0, 0);
    #endif

    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);

    #if defined(DEBUG_DISPLAY)
    #if defined(DYNAMICLIGHTMAP_ON)
        inputData.dynamicLightmapUV = input.dynamicLightmapUV.xy;
    #endif
    #if defined(LIGHTMAP_ON)
        inputData.staticLightmapUV = input.staticLightmapUV;
    #else
        inputData.vertexSH = input.vertexSH;
    #endif
    #endif
}

void InitializeBakedGIData(Varyings input, inout InputData inputData)
{
#if defined(DYNAMICLIGHTMAP_ON)
    inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.dynamicLightmapUV, input.vertexSH, inputData.normalWS);
    inputData.shadowMask = SAMPLE_SHADOWMASK(input.staticLightmapUV);
#elif !defined(LIGHTMAP_ON) && (defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2))
    inputData.bakedGI = SAMPLE_GI(input.vertexSH,
        GetAbsolutePositionWS(inputData.positionWS),
        inputData.normalWS,
        inputData.viewDirectionWS,
        input.positionCS.xy,
        input.probeOcclusion,
        inputData.shadowMask);
#else
    inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.vertexSH, inputData.normalWS);
    inputData.shadowMask = SAMPLE_SHADOWMASK(input.staticLightmapUV);
#endif
}

Varyings LitPassVertexSimple(Attributes input)
{
    Varyings output = (Varyings)0;

    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    VertexPositionInputs vertexInput = GetVertexPositionInputs(input.positionOS.xyz);
    VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS, input.tangentOS);

#if defined(_FOG_FRAGMENT)
    half fogFactor = 0;
#else
    half fogFactor = ComputeFogFactor(vertexInput.positionCS.z);
#endif

    output.uvAndTile = float4(input.texcoord, input.tileCoord.xy);
    // A damaged, powered module flickers as a unit. World tiles never use negative X.
    if (input.tileCoord.x < 0 && input.tileCoord.z > 0)
    {
        float phase = _Time.y * 5.2 + input.tileCoord.z * 2.31;
        float dim = smoothstep(.68, 1.0, sin(phase) * .67 + sin(phase * 2.7) * .33);
        output.uvAndTile.z *= 1.0 - .85 * dim;
    }
    output.positionWS = vertexInput.positionWS;
    output.positionCS = vertexInput.positionCS;

#ifdef _NORMALMAP
    half3 viewDirWS = GetWorldSpaceViewDir(vertexInput.positionWS);
    output.normalWS = half4(normalInput.normalWS, viewDirWS.x);
    output.tangentWS = half4(normalInput.tangentWS, viewDirWS.y);
    output.bitangentWS = half4(normalInput.bitangentWS, viewDirWS.z);
#else
    output.normalWS = NormalizeNormalPerVertex(normalInput.normalWS);
#endif

    OUTPUT_LIGHTMAP_UV(input.staticLightmapUV, unity_LightmapST, output.staticLightmapUV);
#ifdef DYNAMICLIGHTMAP_ON
    output.dynamicLightmapUV = input.dynamicLightmapUV.xy * unity_DynamicLightmapST.xy + unity_DynamicLightmapST.zw;
#endif
    OUTPUT_SH4(vertexInput.positionWS, output.normalWS.xyz, GetWorldSpaceNormalizeViewDir(vertexInput.positionWS), output.vertexSH, output.probeOcclusion);

    #ifdef _ADDITIONAL_LIGHTS_VERTEX
        half3 vertexLight = VertexLighting(vertexInput.positionWS, normalInput.normalWS);
        output.fogFactorAndVertexLight = half4(fogFactor, vertexLight);
    #else
        output.fogFactor = fogFactor;
    #endif

    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        output.shadowCoord = GetShadowCoord(vertexInput);
    #endif

    // WebGL/GLES3 defaults unbound vertex colors to (0,0,0,1); treat exact black as unoccluded white.
    half3 colRgb = half3(input.color.rgb);
    output.tintAndAO.rgb = any(colRgb > half3(0.001, 0.001, 0.001)) ? colRgb : half3(1.0, 1.0, 1.0);
    output.tintAndAO.a = input.color.a;

    return output;
}

// xyz = heart of the reliquary. Only enabled while its biome is active.
float4 _LegacyTombCenter;
// xyz = Rotunda altar / oculus center. Only enabled while ColdGlacier is active.
float4 _LegacyColdCenter;
// xyz = Radiant shrine warrior spire center. Only enabled while JungleShrine is active.
float4 _LegacyJungleCenter;

// Warm amber shrine windows, golden spire aura, and volumetric halo piercing the olive jungle mist.
half3 JungleShrineLight(float3 p, float2 tile, float4 atlasSample, half3 albedo)
{
    half3 light = 0;

    // Soft feathered golden volumetric halo rising around the warrior statue spire (p = positionWS - spireCenter).
    float3 eye = GetCameraPositionWS() - _LegacyJungleCenter.xyz;
    float3 ray = eye - p;
    float along = saturate(-dot(p, ray) / max(0.001, dot(ray, ray)));
    float3 closest = p + along * ray;
    float haloDistSq = dot(closest.xz, closest.xz) + (closest.y - 1.5) * (closest.y - 1.5) * 0.40;
    half halo = half(exp(-haloDistSq * 0.018));
    half verticalBeam = half(exp(-dot(closest.xz, closest.xz) * 0.036) * saturate((closest.y + 6.0) * 0.09) * saturate((26.0 - closest.y) * 0.07));
    half rayFade = half(saturate(length(eye - p) * 0.045));
    light += half3(1.10, 0.68, 0.14) * (halo * 0.36h + verticalBeam * 0.32h) * rayFade;

    // Warm golden bounce spilling down across the bronze dome and mossy courtyard flagstones.
    float3 courtDelta = p - float3(0, -18.5, 0);
    half spill = half(saturate(1.0 - dot(courtDelta, courtDelta) * 0.0019));
    light += half3(0.42, 0.24, 0.05) * (spill * spill) * (0.20h + albedo);

    half pulse = 0.92h + 0.08h * sin(_Time.y * 1.45h + p.x * 0.08h + p.z * 0.08h);

    // BlockID.JUNGLE_SHRINE_WINDOW (atlas cell 13, 10): blaze only on warm amber stained-glass pixels.
    if (all(abs(tile - float2(13, 10)) < 0.1))
    {
        half amberMask = saturate((half(atlasSample.r) - half(atlasSample.b) - 0.16h) * 3.8h)
                       * saturate((half(atlasSample.r) - 0.32h) * 2.8h);
        light += half3(2.45, 1.38, 0.28) * (amberMask * pulse);
    }
    // BlockID.JUNGLE_AMBER_GOLD (atlas cell 14, 10): gentle metallic warmth preserving sculpted silhouette (no white blowout).
    else if (all(abs(tile - float2(14, 10)) < 0.1))
    {
        half nearSpire = half(saturate(1.0 - dot(p, p) * 0.006));
        light += half3(0.62, 0.38, 0.08) * (nearSpire * nearSpire * pulse) * (0.28h + albedo);
    }
    // BlockID.JUNGLE_FRIEZE_GOLD (atlas cell 13, 11): subtle burnished sheen on carved gold frieze bands in shadow.
    else if (all(abs(tile - float2(13, 11)) < 0.1))
    {
        half goldMask = saturate((half(atlasSample.r) - half(atlasSample.b) - 0.14h) * 3.2h)
                      * saturate((half(atlasSample.r) - 0.24h) * 2.6h);
        light += half3(0.32, 0.21, 0.05) * goldMask;
    }

    return light;
}

// Vertical sky-well sunlight beam + selective HDR glow for rune steles, soul crystals, and glacier veins.
half3 ColdGlacierLight(float3 p, float2 tile, float4 atlasSample, half3 albedo)
{
    half3 light = 0;

    // Vertical oculus sunlight column pouring down into the Central Subterranean Rotunda + soft cyan bounce near altar.
    float radialSq = dot(p.xz, p.xz);
    float shaft = saturate(1.0 - radialSq * 0.0095);
    float streaks = 0.76 + 0.16 * sin(p.x * 0.9 + p.z * 0.6) + 0.08 * cos(p.x * 1.6 - p.z * 1.1);
    float shaftWindow = saturate((p.y + 4.5) * 0.18) * saturate((29.0 - p.y) * 0.09);
    half beam = half(shaft * shaft * streaks * shaftWindow);
    half altarSpill = half(saturate(1.0 - dot(p, p) * 0.008));
    light += half3(0.32, 0.56, 0.78) * beam + half3(0.08, 0.48, 1.05) * (altarSpill * altarSpill) * (0.22h + albedo);

    half spatialPhase = half(dot(p.xz, float2(0.08, 0.11)));

    // BlockID.TOMB_SOUL (atlas cell 10, 12): bright crystalline frost-cyan emission.
    if (all(abs(tile - float2(10, 12)) < .1))
    {
        half pulse = 0.90h + 0.10h * sin(_Time.y * 1.6h + spatialPhase);
        light += half3(0.18, 1.65, 3.60) * pulse * (0.28h + albedo);
    }
    // BlockID.ARCTIC_RUNE_STELE (atlas cell 11, 0): illuminate ONLY engraved high-chroma cyan runes across mips, rejecting slate & frost.
    else if (all(abs(tile - float2(11, 0)) < .1))
    {
        half cyanExcess = half(atlasSample.b - atlasSample.r);
        half hueRatio = half(atlasSample.b) - half(atlasSample.r) * 1.45h;
        half runeMask = saturate((cyanExcess - 0.07h) * 14.0h) * saturate(hueRatio * 8.0h);
        half pulse = 0.88h + 0.12h * sin(_Time.y * 1.5h + spatialPhase);
        light += half3(0.24, 1.85, 4.10) * (runeMask * pulse);
    }
    // BlockID.ARCTIC_GLACIER_ICE (atlas cell 12, 0): subtle internal sapphire refraction sheen without over-blooming.
    else if (all(abs(tile - float2(12, 0)) < .1))
    {
        half crystalVein = saturate((half(atlasSample.g) - 0.48h) * 3.0h) * saturate(half(atlasSample.b - atlasSample.r) - 0.10h);
        light += half3(0.05, 0.28, 0.54) * crystalVein;
    }

    return light;
}

// Approximate sunlight between the camera and the visible voxel with a
// closest-point sample in the plane perpendicular to the slanting beam.
half3 TombLight(float3 p, float2 tile, half3 albedo)
{
    float3 eye = GetCameraPositionWS() - _LegacyTombCenter.xyz;
    float2 lean = float2(.38, -.12);
    float2 q = p.xz - lean * p.y - float2(14, 3);
    float2 ray = eye.xz - lean * eye.y - float2(14, 3) - q;
    float along = saturate(-dot(q, ray) / max(.001, dot(ray, ray)));
    float2 radial = q + along * ray;
    float height = lerp(p.y, eye.y, along);
    float shaft = saturate(1 - dot(radial, radial) * .0025);
    float streaks = .75 + .16 * sin(radial.x * 1.7 + radial.y * .58)
                         + .09 * sin(radial.x * 3.3 - radial.y * .74);
    half haze = shaft * shaft * streaks * saturate((height + 12) * .022)
        * saturate(length(eye - p) * .05) * saturate((54 - height) * .05);
    float3 delta = max(abs(p) - float3(6, 0, 2), 0);
    half spill = saturate(1 - dot(delta, delta) / 175);
    float3 mask = abs(p) - float3(4, 18, 62);
    half eyes = saturate(1 - dot(mask, mask) * .007);
    half3 light = half3(.53, .86, .095) * haze
        + half3(.028, .06, .07) * albedo
        + half3(.005, .44, .56) * eyes * eyes * albedo
        + half3(.006, .45, 1.85) * spill * spill * (.14 + albedo);
    if (all(abs(tile - float2(10, 12)) < .1))
        light += half3(.09, 1.75, 4.8) * (.88 + .12 * sin(_Time.y * 1.8)) * (.2 + albedo);
    return light;
}

// SkatTiles is a 4x2 point-sampled sheet. The signed metadata on the
// light faces still describes their emission, with a common diffuser tile.
half4 SampleVehicleAtlas(float2 uv, float2 tile)
{
    const float2 cellSize = float2(.25, .5);
    float2 cell = tile.x < 0 ? float2(1, 0) : tile - float2(16, 0);
    // Gradients of continuous grid coordinates avoid mip seams at fold lines.
    float2 dx = ddx(uv);
    float2 dy = ddy(uv);
    float footprint = max(max(abs(dx.x), abs(dx.y)), max(abs(dy.x), abs(dy.y)));
    float cap = min(1.0, .125 / max(footprint, .000001));
    float2 mirrored = 1.0 - abs(frac(uv * .5) * 2.0 - 1.0);
    float2 coords = (cell + clamp(mirrored, .016, .984)) * cellSize;
    return SAMPLE_TEXTURE2D_GRAD(_BaseMap, sampler_BaseMap, coords, dx * cellSize * cap, dy * cellSize * cap);
}

void LitPassFragmentSimple(
    Varyings input,
    out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out float4 outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    float4 atlasSample;
    bool vehicle = input.uvAndTile.z < 0 || input.uvAndTile.z > 15.5;
    UNITY_BRANCH
    if (vehicle)
        atlasSample = SampleVehicleAtlas(input.uvAndTile.xy, input.uvAndTile.zw);
    else
        atlasSample = SampleBlockAtlasTiled(TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap), input.uvAndTile.xy, input.uvAndTile.zw);
    half alpha = half(atlasSample.a) * _BaseColor.a;
    alpha = AlphaDiscard(alpha, _Cutoff);

    SurfaceData surfaceData = (SurfaceData)0;
    surfaceData.alpha = alpha;
    // Terrain stores greyscale AO in RGB. Vehicles need RGB for paint and
    // use vertex alpha for AO, without affecting transparency or emissive light.
    half3 tint = input.tintAndAO.rgb;
    half3 shadedTint = vehicle ? tint * input.tintAndAO.a : tint;
    surfaceData.albedo = AlphaModulate(half3(atlasSample.rgb) * _BaseColor.rgb * shadedTint, alpha);
    half4 specularSmoothness = SampleSpecularSmoothness(input.uvAndTile.xy, alpha, _SpecColor, TEXTURE2D_ARGS(_SpecGlossMap, sampler_SpecGlossMap));
    surfaceData.metallic = 0.0;
    surfaceData.specular = specularSmoothness.rgb;
    surfaceData.smoothness = specularSmoothness.a;
    surfaceData.normalTS = SampleNormal(input.uvAndTile.xy, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap));
    surfaceData.occlusion = vehicle ? input.tintAndAO.a : saturate(dot(tint, half3(0.3333, 0.3333, 0.3334)));
    surfaceData.emission = SampleEmission(input.uvAndTile.xy, _EmissionColor.rgb, TEXTURE2D_ARGS(_EmissionMap, sampler_EmissionMap));
    // Atlas tile indices are non-negative. Illuminated vehicle faces use a
    // negative X for HDR emission strength and Y for a gentle energy pulse.
    UNITY_BRANCH
    if (input.uvAndTile.z < 0.0)
    {
        half pulse = 1.0h + half(input.uvAndTile.w) * sin(_Time.y * 1.8h);
        surfaceData.emission += tint * atlasSample.rgb * (-half(input.uvAndTile.z) * pulse);
    }

#ifdef LOD_FADE_CROSSFADE
    LODFadeCrossFade(input.positionCS);
#endif

    InputData inputData;
    InitializeInputData(input, surfaceData.normalTS, inputData);
    SETUP_DEBUG_TEXTURE_DATA(inputData, UNDO_TRANSFORM_TEX(input.uvAndTile.xy, _BaseMap));

#if defined(_DBUFFER)
    ApplyDecalToSurfaceData(input.positionCS, surfaceData, inputData);
#endif

    InitializeBakedGIData(input, inputData);

    half4 color = UniversalFragmentBlinnPhong(inputData, surfaceData);
    UNITY_BRANCH
    if (_LegacyTombCenter.w > .5)
        color.rgb += TombLight(input.positionWS - _LegacyTombCenter.xyz, input.uvAndTile.zw, surfaceData.albedo);
    UNITY_BRANCH
    if (_LegacyColdCenter.w > .5)
        color.rgb += ColdGlacierLight(input.positionWS - _LegacyColdCenter.xyz, input.uvAndTile.zw, atlasSample, surfaceData.albedo);
    UNITY_BRANCH
    if (!vehicle && _LegacyJungleCenter.w > .5)
    {
        // Restore the humid olive-green mood on world voxels only, leaving characters and vehicles under MoonlitValley light.
        color.rgb *= half3(1.06, 1.10, 0.76);
        color.rgb += half3(0.010, 0.032, 0.014) * surfaceData.albedo;
        color.rgb += JungleShrineLight(input.positionWS - _LegacyJungleCenter.xyz, input.uvAndTile.zw, atlasSample, surfaceData.albedo);
    }
    // Frozen river (atlas tile 14,4). Broad sky reflection at grazing angles,
    // broken up by the lighter frost and fissures in the ice albedo.
    UNITY_BRANCH
    if (all(abs(input.uvAndTile.zw - float2(14, 4)) < .1) && inputData.normalWS.y > .9h)
    {
        float3 reflected = reflect(-inputData.viewDirectionWS, inputData.normalWS);
        half fresnel = pow(1 - saturate(reflected.y), 3);
        half glint = pow(saturate(dot(reflected, GetMainLight().direction)), 38);
        half frost = saturate(atlasSample.g * 2.1h);
        color.rgb *= half3(.85, .85, .68);
        color.rgb += half3(.45, .61, .8) * (.37 * fresnel + .56 * glint) * (.27 + frost) * shadedTint;
    }
    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    color.a = OutputAlpha(color.a, IsSurfaceTypeTransparent(_Surface));

    outColor = color;

#ifdef _WRITE_RENDERING_LAYERS
    uint renderingLayers = GetMeshRenderingLayer();
    outRenderingLayers = float4(EncodeMeshRenderingLayer(renderingLayers), 0, 0, 0);
#endif
}

#endif
