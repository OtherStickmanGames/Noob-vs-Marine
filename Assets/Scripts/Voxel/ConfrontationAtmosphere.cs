using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Legacy.Voxel
{
    /// <summary>
    /// Applies biome-specific atmospheric fog, trilight ambient lighting, key light tuning,
    /// and a clean runtime URP Volume profile (ACES Tonemapping, Bloom, ColorAdjustments, Vignette)
    /// for custom 3D arenas, restoring all original scene values on shutdown.
    /// </summary>
    public sealed class ConfrontationAtmosphere
    {
        struct AtmospherePreset
        {
            public Color fogColor;
            public float fogStart;
            public float fogEnd;
            public Color ambientSky;
            public Color ambientEquator;
            public Color ambientGround;
            public Color lightColor;
            public float lightIntensity;
            public Vector3 sunEuler;

            public Color skyZenith;
            public Color skyMid;
            public Color skyHorizon;
            public Color skyGround;
            public float skyFogBlendStrength;
            public Color sunColor;
            public float sunAngularSize;
            public Color haloColor;
            public float haloExponent;
            public float haloIntensity;

            public Color cloudLitColor;
            public Color cloudShadowColor;
            public float cloudScale;
            public float cloudCoverage;
            public float cloudSoftness;
            public float cloudWarp;
            public float cloudSpeed;
            public Vector4 cloudOffset;
            public float cirrusCoverage;
            public float cirrusOpacity;
            public float starIntensity;

            public float bloomThreshold;
            public float bloomIntensity;
            public float bloomScatter;
            public float postExposure;
            public float contrast;
            public float saturation;
            public Color colorFilter;
            public float whiteBalanceTemperature;
            public float whiteBalanceTint;
            public Color splitShadows;
            public Color splitHighlights;
            public float splitBalance;
            public float vignetteIntensity;
            public float vignetteSmoothness;
        }

        // Map #3 "Противостояние": bright midday desert dunes with high wispy cirrus streaks.
        static readonly AtmospherePreset DesertCanyonPreset = new AtmospherePreset
        {
            fogColor = new Color(0.86f, 0.82f, 0.72f, 1f),
            fogStart = 135f,
            fogEnd = 480f,
            ambientSky = new Color(0.60f, 0.76f, 0.92f, 1f),
            ambientEquator = new Color(0.85f, 0.80f, 0.70f, 1f),
            ambientGround = new Color(0.36f, 0.30f, 0.22f, 1f),
            lightColor = new Color(1.0f, 0.97f, 0.90f, 1f),
            lightIntensity = 1.28f,
            sunEuler = new Vector3(56f, -35f, 0f),
            skyZenith = new Color(0.16f, 0.42f, 0.78f, 1f),
            skyMid = new Color(0.44f, 0.70f, 0.92f, 1f),
            skyHorizon = new Color(0.86f, 0.82f, 0.72f, 1f),
            skyGround = new Color(0.45f, 0.38f, 0.28f, 1f),
            skyFogBlendStrength = 0.84f,
            sunColor = new Color(3.8f, 3.5f, 2.8f, 1f),
            sunAngularSize = 0.034f,
            haloColor = new Color(1.0f, 0.93f, 0.78f, 1f),
            haloExponent = 12f,
            haloIntensity = 0.40f,
            cloudLitColor = new Color(1.0f, 0.98f, 0.95f, 1f),
            cloudShadowColor = new Color(0.72f, 0.79f, 0.88f, 1f),
            cloudScale = 0.9f,
            cloudCoverage = 0.0f,
            cloudSoftness = 0.24f,
            cloudWarp = 0.35f,
            cloudSpeed = 0.004f,
            cloudOffset = new Vector4(1.3f, 2.8f, 7.5f, 4.1f),
            cirrusCoverage = 0.44f,
            cirrusOpacity = 0.46f,
            starIntensity = 0.0f,
            bloomThreshold = 1.22f,
            bloomIntensity = 0.70f,
            bloomScatter = 0.62f,
            postExposure = 0.06f,
            contrast = 8f,
            saturation = 4f,
            colorFilter = Color.white,
            whiteBalanceTemperature = 6f,
            whiteBalanceTint = 1f,
            splitShadows = new Color(0.48f, 0.50f, 0.53f, 1f),
            splitHighlights = new Color(0.55f, 0.54f, 0.51f, 1f),
            splitBalance = 0f,
            vignetteIntensity = 0.15f,
            vignetteSmoothness = 0.35f
        };

        // Map #0 "Без Вариантов": crisp cool overcast alpine gorge with broken silver cloud cover.
        static readonly AtmospherePreset NoVariantsGorgePreset = new AtmospherePreset
        {
            fogColor = new Color(0.64f, 0.70f, 0.78f, 1f),
            fogStart = 105f,
            fogEnd = 410f,
            ambientSky = new Color(0.55f, 0.68f, 0.86f, 1f),
            ambientEquator = new Color(0.66f, 0.71f, 0.78f, 1f),
            ambientGround = new Color(0.32f, 0.34f, 0.39f, 1f),
            lightColor = new Color(0.90f, 0.94f, 1.0f, 1f),
            lightIntensity = 1.18f,
            sunEuler = new Vector3(40f, -148f, 0f),
            skyZenith = new Color(0.20f, 0.30f, 0.46f, 1f),
            skyMid = new Color(0.36f, 0.48f, 0.64f, 1f),
            skyHorizon = new Color(0.64f, 0.70f, 0.78f, 1f),
            skyGround = new Color(0.24f, 0.27f, 0.32f, 1f),
            skyFogBlendStrength = 0.88f,
            sunColor = new Color(2.8f, 3.0f, 3.3f, 1f),
            sunAngularSize = 0.030f,
            haloColor = new Color(0.75f, 0.84f, 0.96f, 1f),
            haloExponent = 14f,
            haloIntensity = 0.42f,
            cloudLitColor = new Color(0.84f, 0.88f, 0.93f, 1f),
            cloudShadowColor = new Color(0.42f, 0.48f, 0.58f, 1f),
            cloudScale = 1.15f,
            cloudCoverage = 0.56f,
            cloudSoftness = 0.25f,
            cloudWarp = 0.62f,
            cloudSpeed = 0.005f,
            cloudOffset = new Vector4(4.7f, 1.9f, 2.3f, 8.9f),
            cirrusCoverage = 0.50f,
            cirrusOpacity = 0.26f,
            starIntensity = 0.0f,
            bloomThreshold = 1.18f,
            bloomIntensity = 0.75f,
            bloomScatter = 0.64f,
            postExposure = 0.05f,
            contrast = 9f,
            saturation = 0f,
            colorFilter = Color.white,
            whiteBalanceTemperature = -12f,
            whiteBalanceTint = -1f,
            splitShadows = new Color(0.46f, 0.49f, 0.54f, 1f),
            splitHighlights = new Color(0.52f, 0.54f, 0.58f, 1f),
            splitBalance = 0f,
            vignetteIntensity = 0.16f,
            vignetteSmoothness = 0.36f
        };

        // Map #4 "Каньон": warm late-afternoon red-rock canyon with scattered clouds and golden diagonal sunlight.
        static readonly AtmospherePreset RedRockCanyonPreset = new AtmospherePreset
        {
            fogColor = new Color(0.84f, 0.73f, 0.60f, 1f),
            fogStart = 115f,
            fogEnd = 430f,
            ambientSky = new Color(0.56f, 0.70f, 0.88f, 1f),
            ambientEquator = new Color(0.84f, 0.70f, 0.56f, 1f),
            ambientGround = new Color(0.36f, 0.25f, 0.19f, 1f),
            lightColor = new Color(1.0f, 0.92f, 0.80f, 1f),
            lightIntensity = 1.32f,
            sunEuler = new Vector3(34f, -152f, 0f),
            skyZenith = new Color(0.16f, 0.36f, 0.68f, 1f),
            skyMid = new Color(0.48f, 0.62f, 0.80f, 1f),
            skyHorizon = new Color(0.88f, 0.74f, 0.58f, 1f),
            skyGround = new Color(0.38f, 0.27f, 0.20f, 1f),
            skyFogBlendStrength = 0.78f,
            sunColor = new Color(3.6f, 3.0f, 2.2f, 1f),
            sunAngularSize = 0.044f,
            haloColor = new Color(1.0f, 0.78f, 0.52f, 1f),
            haloExponent = 10f,
            haloIntensity = 0.45f,
            cloudLitColor = new Color(1.0f, 0.92f, 0.80f, 1f),
            cloudShadowColor = new Color(0.56f, 0.58f, 0.68f, 1f),
            cloudScale = 0.78f,
            cloudCoverage = 0.36f,
            cloudSoftness = 0.20f,
            cloudWarp = 0.38f,
            cloudSpeed = 0.004f,
            cloudOffset = new Vector4(9.1f, 5.2f, 3.8f, 1.4f),
            cirrusCoverage = 0.32f,
            cirrusOpacity = 0.34f,
            starIntensity = 0.0f,
            bloomThreshold = 1.20f,
            bloomIntensity = 0.72f,
            bloomScatter = 0.64f,
            postExposure = 0.05f,
            contrast = 10f,
            saturation = 6f,
            colorFilter = Color.white,
            whiteBalanceTemperature = 12f,
            whiteBalanceTint = 2f,
            splitShadows = new Color(0.46f, 0.49f, 0.55f, 1f),
            splitHighlights = new Color(0.58f, 0.54f, 0.49f, 1f),
            splitBalance = 5f,
            vignetteIntensity = 0.16f,
            vignetteSmoothness = 0.35f
        };

        // Map #2 "Мини Пилоны": soft early-morning desert sanctuary with clear sky, light cirrus, and diagonal low sunlight.
        static readonly AtmospherePreset MiniPylonsPreset = new AtmospherePreset
        {
            fogColor = new Color(0.84f, 0.80f, 0.72f, 1f),
            fogStart = 120f,
            fogEnd = 450f,
            ambientSky = new Color(0.58f, 0.74f, 0.94f, 1f),
            ambientEquator = new Color(0.82f, 0.76f, 0.66f, 1f),
            ambientGround = new Color(0.35f, 0.29f, 0.22f, 1f),
            lightColor = new Color(1.0f, 0.95f, 0.87f, 1f),
            lightIntensity = 1.28f,
            sunEuler = new Vector3(31f, 44f, 0f),
            skyZenith = new Color(0.17f, 0.40f, 0.76f, 1f),
            skyMid = new Color(0.42f, 0.66f, 0.89f, 1f),
            skyHorizon = new Color(0.86f, 0.79f, 0.68f, 1f),
            skyGround = new Color(0.41f, 0.34f, 0.25f, 1f),
            skyFogBlendStrength = 0.82f,
            sunColor = new Color(3.6f, 3.2f, 2.4f, 1f),
            sunAngularSize = 0.038f,
            haloColor = new Color(1.0f, 0.88f, 0.68f, 1f),
            haloExponent = 14f,
            haloIntensity = 0.38f,
            cloudLitColor = new Color(1.0f, 0.96f, 0.90f, 1f),
            cloudShadowColor = new Color(0.64f, 0.71f, 0.82f, 1f),
            cloudScale = 0.88f,
            cloudCoverage = 0.24f,
            cloudSoftness = 0.22f,
            cloudWarp = 0.34f,
            cloudSpeed = 0.004f,
            cloudOffset = new Vector4(3.2f, 6.4f, 1.9f, 5.1f),
            cirrusCoverage = 0.38f,
            cirrusOpacity = 0.36f,
            starIntensity = 0.0f,
            bloomThreshold = 1.22f,
            bloomIntensity = 0.68f,
            bloomScatter = 0.62f,
            postExposure = 0.05f,
            contrast = 8f,
            saturation = 3f,
            colorFilter = Color.white,
            whiteBalanceTemperature = 4f,
            whiteBalanceTint = 0f,
            splitShadows = new Color(0.47f, 0.50f, 0.55f, 1f),
            splitHighlights = new Color(0.56f, 0.54f, 0.50f, 1f),
            splitBalance = 2f,
            vignetteIntensity = 0.14f,
            vignetteSmoothness = 0.35f
        };

        // Map #1 "Холод": crisp polar glacier afternoon light with clear sky, pale frost haze, and balanced non-tinted highlights.
        static readonly AtmospherePreset ColdGlacierPreset = new AtmospherePreset
        {
            fogColor = new Color(0.76f, 0.85f, 0.94f, 1f),
            fogStart = 128f,
            fogEnd = 460f,
            ambientSky = new Color(0.60f, 0.76f, 0.94f, 1f),
            ambientEquator = new Color(0.76f, 0.84f, 0.92f, 1f),
            ambientGround = new Color(0.44f, 0.52f, 0.62f, 1f),
            lightColor = new Color(0.98f, 0.98f, 1.00f, 1f),
            lightIntensity = 1.18f,
            sunEuler = new Vector3(37f, 146f, 0f),
            skyZenith = new Color(0.18f, 0.42f, 0.72f, 1f),
            skyMid = new Color(0.45f, 0.68f, 0.88f, 1f),
            skyHorizon = new Color(0.78f, 0.87f, 0.95f, 1f),
            skyGround = new Color(0.38f, 0.46f, 0.56f, 1f),
            skyFogBlendStrength = 0.85f,
            sunColor = new Color(3.2f, 3.3f, 3.5f, 1f),
            sunAngularSize = 0.036f,
            haloColor = new Color(0.84f, 0.92f, 1.00f, 1f),
            haloExponent = 18f,
            haloIntensity = 0.34f,
            cloudLitColor = new Color(0.98f, 0.99f, 1.00f, 1f),
            cloudShadowColor = new Color(0.62f, 0.72f, 0.84f, 1f),
            cloudScale = 0.92f,
            cloudCoverage = 0.28f,
            cloudSoftness = 0.24f,
            cloudWarp = 0.36f,
            cloudSpeed = 0.005f,
            cloudOffset = new Vector4(4.8f, 2.3f, 7.1f, 3.6f),
            cirrusCoverage = 0.42f,
            cirrusOpacity = 0.38f,
            starIntensity = 0.0f,
            bloomThreshold = 1.24f,
            bloomIntensity = 0.62f,
            bloomScatter = 0.60f,
            postExposure = 0.0f,
            contrast = 6f,
            saturation = 2f,
            colorFilter = Color.white,
            whiteBalanceTemperature = -5f,
            whiteBalanceTint = 0f,
            splitShadows = new Color(0.45f, 0.50f, 0.57f, 1f),
            splitHighlights = new Color(0.53f, 0.54f, 0.56f, 1f),
            splitBalance = 0f,
            vignetteIntensity = 0.14f,
            vignetteSmoothness = 0.34f
        };

        static readonly AtmospherePreset MoonlitValleyPreset = new AtmospherePreset
        {
            fogColor = new Color(.42f, .51f, .62f),
            fogStart = 18f, fogEnd = 178f,
            ambientSky = new Color(.51f, .60f, .75f),
            ambientEquator = new Color(.39f, .47f, .58f),
            ambientGround = new Color(.31f, .36f, .46f),
            lightColor = new Color(.85f, .91f, 1f),
            lightIntensity = 1.26f,
            sunEuler = new Vector3(23f, 182f, 0f),
            skyZenith = new Color(.025f, .035f, .085f),
            skyMid = new Color(.055f, .083f, .145f),
            skyHorizon = new Color(.38f, .48f, .60f),
            skyGround = new Color(.23f, .29f, .36f),
            skyFogBlendStrength = .95f,
            sunColor = new Color(3f, 3.1f, 3.2f),
            sunAngularSize = .061f,
            haloColor = new Color(.65f, .79f, 1f),
            haloExponent = 48f, haloIntensity = .51f,
            cloudLitColor = new Color(.57f, .66f, .77f),
            cloudShadowColor = new Color(.047f, .061f, .097f),
            cloudScale = 1.45f, cloudCoverage = .57f, cloudSoftness = .15f,
            cloudWarp = .81f, cloudSpeed = .005f,
            cloudOffset = new Vector4(1.8f, 7.2f, 4.3f, 1.2f),
            cirrusCoverage = .52f, cirrusOpacity = .31f, starIntensity = 1.5f,
            bloomThreshold = 1.04f, bloomIntensity = .65f, bloomScatter = .63f,
            postExposure = .14f, contrast = 9f, saturation = -29f,
            colorFilter = Color.white,
            splitShadows = new Color(.46f, .48f, .53f),
            splitHighlights = new Color(.52f, .51f, .49f),
            vignetteIntensity = .19f, vignetteSmoothness = .4f
        };

        static readonly AtmospherePreset TombPreset = new AtmospherePreset
        {
            fogColor = new Color(.095f, .21f, .22f),
            fogStart = 20f, fogEnd = 190f,
            ambientSky = new Color(.51f, .68f, .64f),
            ambientEquator = new Color(.38f, .51f, .54f),
            ambientGround = new Color(.17f, .27f, .35f),
            lightColor = new Color(.85f, 1f, .48f),
            lightIntensity = 1.55f,
            sunEuler = new Vector3(68f, -73f, 0f),
            skyZenith = new Color(.34f, .60f, .24f),
            skyMid = new Color(.14f, .34f, .22f),
            skyHorizon = new Color(.08f, .18f, .19f),
            skyGround = new Color(.05f, .12f, .14f),
            skyFogBlendStrength = .9f,
            sunColor = new Color(3f, 4f, 1.2f),
            sunAngularSize = .055f,
            haloColor = new Color(.62f, 1f, .13f),
            haloExponent = 14f, haloIntensity = .95f,
            cloudLitColor = new Color(.61f, .80f, .20f),
            cloudShadowColor = new Color(.065f, .16f, .12f),
            cloudScale = 1.65f, cloudCoverage = .56f, cloudSoftness = .27f,
            cloudWarp = .58f, cloudSpeed = .003f,
            cloudOffset = new Vector4(5f, 3f, 2f, 7f),
            bloomThreshold = .74f, bloomIntensity = 1.2f, bloomScatter = .72f,
            postExposure = .1f, contrast = 9f, saturation = -3f,
            colorFilter = Color.white,
            splitShadows = new Color(.44f, .51f, .56f),
            splitHighlights = new Color(.53f, .56f, .44f),
            vignetteIntensity = .26f, vignetteSmoothness = .43f
        };

        // Map #7 "Забытое святилище": cool neutral MoonlitValley lighting for characters while fog, sky, VFX,
        // and terrain shader tint preserve the humid olive-green jungle temple atmosphere.
        static readonly AtmospherePreset JungleShrinePreset = new AtmospherePreset
        {
            fogColor = new Color(0.39f, 0.47f, 0.37f, 1f),
            fogStart = 32f,
            fogEnd = 225f,
            ambientSky = new Color(.51f, .60f, .75f, 1f),
            ambientEquator = new Color(.39f, .47f, .58f, 1f),
            ambientGround = new Color(.31f, .36f, .46f, 1f),
            lightColor = new Color(.85f, .91f, 1f, 1f),
            lightIntensity = 1.26f,
            sunEuler = new Vector3(46f, -38f, 0f),
            skyZenith = new Color(0.16f, 0.26f, 0.21f, 1f),
            skyMid = new Color(0.28f, 0.38f, 0.29f, 1f),
            skyHorizon = new Color(0.40f, 0.48f, 0.37f, 1f),
            skyGround = new Color(0.20f, 0.27f, 0.20f, 1f),
            skyFogBlendStrength = 0.92f,
            sunColor = new Color(2.8f, 2.4f, 1.3f, 1f),
            sunAngularSize = 0.040f,
            haloColor = new Color(0.76f, 0.78f, 0.46f, 1f),
            haloExponent = 14f,
            haloIntensity = 0.48f,
            cloudLitColor = new Color(0.54f, 0.62f, 0.48f, 1f),
            cloudShadowColor = new Color(0.18f, 0.26f, 0.20f, 1f),
            cloudScale = 1.25f,
            cloudCoverage = 0.54f,
            cloudSoftness = 0.26f,
            cloudWarp = 0.56f,
            cloudSpeed = 0.004f,
            cloudOffset = new Vector4(6.2f, 3.1f, 4.9f, 2.7f),
            cirrusCoverage = 0.38f,
            cirrusOpacity = 0.26f,
            starIntensity = 0.0f,
            bloomThreshold = 0.78f,
            bloomIntensity = 1.08f,
            bloomScatter = 0.72f,
            postExposure = 0.14f,
            contrast = 9f,
            saturation = 4f,
            colorFilter = Color.white,
            whiteBalanceTemperature = 0f,
            whiteBalanceTint = 0f,
            splitShadows = new Color(.46f, .48f, .53f, 1f),
            splitHighlights = new Color(.52f, .51f, .49f, 1f),
            splitBalance = 0f,
            vignetteIntensity = 0.20f,
            vignetteSmoothness = 0.40f
        };

        static readonly int TombCenter = Shader.PropertyToID("_LegacyTombCenter");
        static readonly int ColdCenter = Shader.PropertyToID("_LegacyColdCenter");
        static readonly int JungleCenter = Shader.PropertyToID("_LegacyJungleCenter");
        Vector4 previousTombCenter;
        Vector4 previousColdCenter;
        Vector4 previousJungleCenter;
        bool applied;
        MapTerrainStyle activeStyle;
        bool hasPresetFog;
        float baseFogStart;
        float baseFogEnd;

        bool prevFog;
        FogMode prevFogMode;
        Color prevFogColor;
        float prevFogStart;
        float prevFogEnd;
        float prevFogDensity;

        AmbientMode prevAmbientMode;
        Color prevSkyColor;
        Color prevEquatorColor;
        Color prevGroundColor;

        Material prevSkybox;
        Material runtimeSkybox;
        Material tombMotes;
        Material coldHazeMaterial;
        Material coldMotesMaterial;
        Material jungleHazeMaterial;
        Material jungleMotesMaterial;
        Mesh snowMesh;
        Material snowMaterial;

        Light directionalLight;
        Color prevLightColor;
        float prevLightIntensity;
        Quaternion prevLightRotation;

        GameObject volumeObject;
        Volume volume;
        VolumeProfile runtimeProfile;
        struct ParticleGroup
        {
            public ParticleSystemRenderer renderer;
            public Bounds bounds;
            public float range;
        }
        ParticleGroup[] groups;

        internal float FogShadowLimit => applied && hasPresetFog && RenderSettings.fog &&
            RenderSettings.fogMode == FogMode.Linear && RenderSettings.fogEndDistance > 0
                ? RenderSettings.fogEndDistance : float.PositiveInfinity;

        public void ApplyForStyle(Transform parent, MapTerrainStyle style)
        {
            switch (style)
            {
                case MapTerrainStyle.DesertCanyonConfrontation:
                    ApplyPreset(parent, style, DesertCanyonPreset);
                    break;
                case MapTerrainStyle.NoVariantsGorge:
                    ApplyPreset(parent, style, NoVariantsGorgePreset);
                    break;
                case MapTerrainStyle.MoonlitValley:
                    ApplyPreset(parent, style, MoonlitValleyPreset);
                    break;
                case MapTerrainStyle.Tomb:
                    ApplyPreset(parent, style, TombPreset);
                    break;
                case MapTerrainStyle.RedRockCanyon:
                    ApplyPreset(parent, style, RedRockCanyonPreset);
                    break;
                case MapTerrainStyle.MiniPylons:
                    ApplyPreset(parent, style, MiniPylonsPreset);
                    break;
                case MapTerrainStyle.ColdGlacier:
                    ApplyPreset(parent, style, ColdGlacierPreset);
                    break;
                case MapTerrainStyle.JungleShrine:
                    ApplyPreset(parent, style, JungleShrinePreset);
                    break;
                default:
                    Restore();
                    break;
            }
        }

        public void ApplyDesertCanyon(Transform parent)
        {
            ApplyPreset(parent, MapTerrainStyle.DesertCanyonConfrontation, DesertCanyonPreset);
        }

        public void ApplyNoVariantsGorge(Transform parent)
        {
            ApplyPreset(parent, MapTerrainStyle.NoVariantsGorge, NoVariantsGorgePreset);
        }

        public void ApplyRedRockCanyon(Transform parent)
        {
            ApplyPreset(parent, MapTerrainStyle.RedRockCanyon, RedRockCanyonPreset);
        }

        public void ApplyMiniPylons(Transform parent)
        {
            ApplyPreset(parent, MapTerrainStyle.MiniPylons, MiniPylonsPreset);
        }

        public void ApplyColdGlacier(Transform parent)
        {
            ApplyPreset(parent, MapTerrainStyle.ColdGlacier, ColdGlacierPreset);
        }

        void ApplyPreset(Transform parent, MapTerrainStyle style, in AtmospherePreset preset)
        {
            if (applied)
            {
                if (activeStyle == style)
                    return;
                Restore();
            }

            SaveCurrentRenderSettings();
            if (style == MapTerrainStyle.Tomb)
            {
                previousTombCenter = Shader.GetGlobalVector(TombCenter);
                Shader.SetGlobalVector(TombCenter, new Vector4(TombTerrain.CenterX - .5f,
                    TombTerrain.Court + 5.5f, TombTerrain.CenterZ + .5f, 1));
            }
            else if (style == MapTerrainStyle.ColdGlacier)
            {
                previousColdCenter = Shader.GetGlobalVector(ColdCenter);
                Shader.SetGlobalVector(ColdCenter, new Vector4(246f - .5f, 11f, 132f + .5f, 1f));
            }
            else if (style == MapTerrainStyle.JungleShrine)
            {
                previousJungleCenter = Shader.GetGlobalVector(JungleCenter);
                Shader.SetGlobalVector(JungleCenter, new Vector4(
                    JungleShrineTerrain.CenterX - .5f,
                    JungleShrineTerrain.ShrineSpireY,
                    JungleShrineTerrain.CenterZ + .5f,
                    1f));
            }
            applied = true;
            activeStyle = style;
            hasPresetFog = true;
            baseFogStart = preset.fogStart;
            baseFogEnd = preset.fogEnd;

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = preset.fogColor;
            RenderSettings.fogStartDistance = preset.fogStart;
            RenderSettings.fogEndDistance = preset.fogEnd;

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = preset.ambientSky;
            RenderSettings.ambientEquatorColor = preset.ambientEquator;
            RenderSettings.ambientGroundColor = preset.ambientGround;

            directionalLight = FindDirectionalLight();
            if (directionalLight != null)
            {
                prevLightColor = directionalLight.color;
                prevLightIntensity = directionalLight.intensity;
                prevLightRotation = directionalLight.transform.rotation;
                directionalLight.color = preset.lightColor;
                directionalLight.intensity = preset.lightIntensity;
                directionalLight.transform.rotation = Quaternion.Euler(preset.sunEuler);
            }

            ApplyBiomeSkybox(in preset);
            CreateRuntimePostProcessVolume(parent, in preset);
            if (style == MapTerrainStyle.Tomb)
                tombMotes = TombParticles.Create(volumeObject.transform, Shader.GetGlobalVector(TombCenter));
            else if (style == MapTerrainStyle.MoonlitValley)
                ValleySnow.Create(volumeObject.transform, out snowMesh, out snowMaterial);
            else if (style == MapTerrainStyle.ColdGlacier)
            {
                CreateColdGlacierCaveLights(volumeObject.transform);
                ColdGlacierEffects.Create(volumeObject.transform, out coldHazeMaterial, out coldMotesMaterial);
            }
            else if (style == MapTerrainStyle.JungleShrine)
            {
                JungleShrineEffects.Create(volumeObject.transform, out jungleHazeMaterial, out jungleMotesMaterial);
            }

            if (coldHazeMaterial || coldMotesMaterial || jungleHazeMaterial || jungleMotesMaterial || tombMotes)
                CacheParticleGroups();
        }

        void CacheParticleGroups()
        {
            // Only the fixed box emitters under the biome volume. Snow follows
            // the camera in its vertex shader and must never be culled this way.
            var systems = volumeObject.GetComponentsInChildren<ParticleSystem>();
            groups = new ParticleGroup[systems.Length];
            for (int i = 0; i < systems.Length; i++)
            {
                var ps = systems[i];
                var renderer = ps.GetComponent<ParticleSystemRenderer>();
                var material = renderer.sharedMaterial;
                // Match the ends of the fades in ColdHaze and TombMotes.
                bool haze = material == coldHazeMaterial || material == jungleHazeMaterial;
                var size = ps.shape.scale;
                var t = ps.transform;
                // Include the tilted dust shaft, full vertical travel, noise
                // and billboard corners even when the system is paused.
                var bounds = new Bounds(t.position, Vector3.zero);
                for (int j = 0; j < 8; j++)
                    bounds.Encapsulate(t.TransformPoint(.5f * new Vector3(
                        (j & 1) == 0 ? size.x : -size.x, (j & 2) == 0 ? size.y : -size.y,
                        (j & 4) == 0 ? size.z : -size.z)));
                float drift = Mathf.Abs(ps.velocityOverLifetime.y.constant) * ps.main.startLifetime.constantMax;
                bounds.Expand(2f * (drift + ps.main.startSize.constantMax + 4f));
                groups[i] = new ParticleGroup { renderer = renderer, bounds = bounds, range = haze ? 210f : 96f };
            }
        }

        internal void UpdateParticleVisibility(Vector3 camera)
        {
            if (groups == null) return;
            foreach (var group in groups)
            {
                // Keep both thresholds beyond full fade. Pause culling preserves
                // prewarmed particles, so returning to a group needs no restart.
                bool visible = group.renderer.enabled;
                float range = group.range + (visible ? 6f : 2f);
                bool show = group.bounds.SqrDistance(camera) <= range * range;
                if (show != visible) group.renderer.enabled = show;
            }
        }

        static void CreateColdGlacierCaveLights(Transform root)
        {
            // Illuminate glacier caverns & temple braziers cleanly with lightweight non-shadow URP crystal point lights
            // parented under volumeObject so Restore() destroys them automatically without scene leftovers.
            AddPointLight(root, "RotundaSanctumLight", new Vector3(246f, 14f, 132f), new Color(0.36f, 0.86f, 1.00f), 46f, 36f);
            AddPointLight(root, "CaveWestWingLight", new Vector3(212f, 14f, 134f), new Color(0.46f, 0.84f, 1.00f), 32f, 28f);
            AddPointLight(root, "CaveEastWingLight", new Vector3(280f, 14f, 134f), new Color(0.46f, 0.84f, 1.00f), 32f, 28f);
            AddPointLight(root, "CaveNorthMidLight", new Vector3(248f, 14f, 196f), new Color(0.46f, 0.84f, 1.00f), 32f, 28f);
            AddPointLight(root, "CaveNorthGateLight", new Vector3(248f, 14f, 260f), new Color(0.48f, 0.88f, 1.00f), 34f, 30f);
            AddPointLight(root, "WestPortalCrystal", new Vector3(182f, 13f, 130f), new Color(0.42f, 0.84f, 1.00f), 26f, 24f);
            AddPointLight(root, "EastPortalCrystal", new Vector3(314f, 13f, 134f), new Color(0.42f, 0.84f, 1.00f), 26f, 24f);
        }

        static void AddPointLight(Transform root, string name, Vector3 pos, Color color, float intensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            go.transform.position = pos;
            var lt = go.AddComponent<Light>();
            lt.type = LightType.Point;
            lt.color = color;
            lt.intensity = intensity;
            lt.range = range;
            lt.shadows = LightShadows.None;
        }

        public void ApplyDrawDistance(float maxDrawDistance)
        {
            if (!applied || !hasPresetFog)
                return;

            if (maxDrawDistance <= 0f || float.IsPositiveInfinity(maxDrawDistance))
            {
                RenderSettings.fogStartDistance = baseFogStart;
                RenderSettings.fogEndDistance = baseFogEnd;
                return;
            }

            // Pull fog inward so distant terrain dissolves into horizon haze before chunk cutoff.
            float targetEnd = Mathf.Min(baseFogEnd, Mathf.Max(24f, maxDrawDistance * 0.96f));
            float ratio = baseFogEnd > 0.01f ? (baseFogStart / baseFogEnd) : 0.25f;
            float targetStart = Mathf.Min(baseFogStart, targetEnd * ratio);

            RenderSettings.fogStartDistance = targetStart;
            RenderSettings.fogEndDistance = targetEnd;
        }

        public void Restore()
        {
            if (!applied)
                return;

            hasPresetFog = false;
            groups = null;

            if (activeStyle == MapTerrainStyle.Tomb)
                Shader.SetGlobalVector(TombCenter, previousTombCenter);
            else if (activeStyle == MapTerrainStyle.ColdGlacier)
                Shader.SetGlobalVector(ColdCenter, previousColdCenter);
            else if (activeStyle == MapTerrainStyle.JungleShrine)
                Shader.SetGlobalVector(JungleCenter, previousJungleCenter);
            applied = false;

            RenderSettings.fog = prevFog;
            RenderSettings.fogMode = prevFogMode;
            RenderSettings.fogColor = prevFogColor;
            RenderSettings.fogStartDistance = prevFogStart;
            RenderSettings.fogEndDistance = prevFogEnd;
            RenderSettings.fogDensity = prevFogDensity;

            RenderSettings.ambientMode = prevAmbientMode;
            RenderSettings.ambientSkyColor = prevSkyColor;
            RenderSettings.ambientEquatorColor = prevEquatorColor;
            RenderSettings.ambientGroundColor = prevGroundColor;
            RenderSettings.skybox = prevSkybox;

            if (runtimeSkybox != null)
            {
                DestroyUnityObject(runtimeSkybox);
                runtimeSkybox = null;
            }

            if (directionalLight != null)
            {
                directionalLight.color = prevLightColor;
                directionalLight.intensity = prevLightIntensity;
                directionalLight.transform.rotation = prevLightRotation;
                directionalLight = null;
            }

            if (runtimeProfile != null)
            {
                for (int i = runtimeProfile.components.Count - 1; i >= 0; i--)
                    DestroyUnityObject(runtimeProfile.components[i]);
                runtimeProfile.components.Clear();
                DestroyUnityObject(runtimeProfile);
                runtimeProfile = null;
            }

            if (volumeObject != null)
            {
                volumeObject.SetActive(false);
                DestroyUnityObject(volumeObject);
                volumeObject = null;
            }

            DestroyUnityObject(snowMesh);
            DestroyUnityObject(snowMaterial);
            snowMesh = null;
            snowMaterial = null;
            DestroyUnityObject(tombMotes);
            tombMotes = null;
            DestroyUnityObject(coldHazeMaterial);
            DestroyUnityObject(coldMotesMaterial);
            coldHazeMaterial = null;
            coldMotesMaterial = null;
            DestroyUnityObject(jungleHazeMaterial);
            DestroyUnityObject(jungleMotesMaterial);
            jungleHazeMaterial = null;
            jungleMotesMaterial = null;
            volume = null;
        }

        void SaveCurrentRenderSettings()
        {
            prevFog = RenderSettings.fog;
            prevFogMode = RenderSettings.fogMode;
            prevFogColor = RenderSettings.fogColor;
            prevFogStart = RenderSettings.fogStartDistance;
            prevFogEnd = RenderSettings.fogEndDistance;
            prevFogDensity = RenderSettings.fogDensity;

            prevAmbientMode = RenderSettings.ambientMode;
            prevSkyColor = RenderSettings.ambientSkyColor;
            prevEquatorColor = RenderSettings.ambientEquatorColor;
            prevGroundColor = RenderSettings.ambientGroundColor;

            prevSkybox = RenderSettings.skybox;
        }

        void ApplyBiomeSkybox(in AtmospherePreset preset)
        {
            Material template = Resources.Load<Material>("ProceduralBiomeSky");
            if (template != null && template.shader != null && template.shader.isSupported)
            {
                runtimeSkybox = new Material(template) { name = "ProceduralBiomeSky_Runtime" };
            }
            else
            {
                Shader skyShader = Shader.Find("Legacy/Procedural Biome Sky");
                if (skyShader == null || !skyShader.isSupported)
                    return;
                runtimeSkybox = new Material(skyShader) { name = "ProceduralBiomeSky_Runtime" };
            }

            Vector3 sunDir = -(Quaternion.Euler(preset.sunEuler) * Vector3.forward);
            if (sunDir.sqrMagnitude > 0.0001f)
                sunDir.Normalize();
            else
                sunDir = new Vector3(0.3f, 0.6f, 0.7f).normalized;

            runtimeSkybox.SetColor("_ZenithColor", preset.skyZenith);
            runtimeSkybox.SetColor("_MidSkyColor", preset.skyMid);
            runtimeSkybox.SetColor("_HorizonColor", preset.skyHorizon);
            runtimeSkybox.SetColor("_GroundColor", preset.skyGround);
            runtimeSkybox.SetColor("_FogBlendColor", preset.fogColor);
            runtimeSkybox.SetFloat("_FogBlendStrength", preset.skyFogBlendStrength);

            runtimeSkybox.SetVector("_SunDirection", new Vector4(sunDir.x, sunDir.y, sunDir.z, 0f));
            runtimeSkybox.SetColor("_SunColor", preset.sunColor);
            runtimeSkybox.SetFloat("_SunAngularSize", preset.sunAngularSize);
            runtimeSkybox.SetColor("_HaloColor", preset.haloColor);
            runtimeSkybox.SetFloat("_HaloExponent", preset.haloExponent);
            runtimeSkybox.SetFloat("_HaloIntensity", preset.haloIntensity);

            runtimeSkybox.SetColor("_CloudLitColor", preset.cloudLitColor);
            runtimeSkybox.SetColor("_CloudShadowColor", preset.cloudShadowColor);
            runtimeSkybox.SetFloat("_CloudScale", preset.cloudScale);
            runtimeSkybox.SetFloat("_CloudCoverage", preset.cloudCoverage);
            runtimeSkybox.SetFloat("_CloudSoftness", preset.cloudSoftness);
            runtimeSkybox.SetFloat("_CloudWarp", preset.cloudWarp);
            runtimeSkybox.SetFloat("_CloudSpeed", preset.cloudSpeed);
            runtimeSkybox.SetVector("_CloudOffset", preset.cloudOffset);

            runtimeSkybox.SetFloat("_CirrusCoverage", preset.cirrusCoverage);
            runtimeSkybox.SetFloat("_CirrusOpacity", preset.cirrusOpacity);
            runtimeSkybox.SetFloat("_StarIntensity", preset.starIntensity);

            RenderSettings.skybox = runtimeSkybox;
        }

        void CreateRuntimePostProcessVolume(Transform parent, in AtmospherePreset preset)
        {
            volumeObject = new GameObject("ConfrontationAtmosphereVolume");
            if (parent != null)
                volumeObject.transform.SetParent(parent, false);

            volume = volumeObject.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10f;
            volume.weight = 1f;

            runtimeProfile = ScriptableObject.CreateInstance<VolumeProfile>();

            var tonemapping = runtimeProfile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.ACES);

            var bloom = runtimeProfile.Add<Bloom>(true);
            bloom.threshold.Override(preset.bloomThreshold);
            bloom.intensity.Override(preset.bloomIntensity);
            bloom.scatter.Override(preset.bloomScatter);

            var whiteBalance = runtimeProfile.Add<WhiteBalance>(true);
            whiteBalance.temperature.Override(preset.whiteBalanceTemperature);
            whiteBalance.tint.Override(preset.whiteBalanceTint);

            var colorAdjustments = runtimeProfile.Add<ColorAdjustments>(true);
            colorAdjustments.postExposure.Override(preset.postExposure);
            colorAdjustments.contrast.Override(preset.contrast);
            colorAdjustments.saturation.Override(preset.saturation);
            colorAdjustments.colorFilter.Override(preset.colorFilter);

            var splitToning = runtimeProfile.Add<SplitToning>(true);
            splitToning.shadows.Override(preset.splitShadows);
            splitToning.highlights.Override(preset.splitHighlights);
            splitToning.balance.Override(preset.splitBalance);

            var vignette = runtimeProfile.Add<Vignette>(true);
            vignette.intensity.Override(preset.vignetteIntensity);
            vignette.smoothness.Override(preset.vignetteSmoothness);

            volume.sharedProfile = runtimeProfile;
        }

        static Light FindDirectionalLight()
        {
            Light[] lights = Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null && lights[i].type == LightType.Directional && lights[i].isActiveAndEnabled)
                    return lights[i];
            }
            return null;
        }

        static void DestroyUnityObject(Object obj)
        {
            if (obj == null)
                return;

            if (Application.isPlaying)
                Object.Destroy(obj);
            else
                Object.DestroyImmediate(obj);
        }
    }
}
