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
            public float bloomThreshold;
            public float bloomIntensity;
            public float bloomScatter;
            public float postExposure;
            public float contrast;
            public float saturation;
            public float vignetteIntensity;
            public float vignetteSmoothness;
        }

        static readonly AtmospherePreset DesertCanyonPreset = new AtmospherePreset
        {
            fogColor = new Color(0.84f, 0.74f, 0.60f, 1f),
            fogStart = 120f,
            fogEnd = 470f,
            ambientSky = new Color(0.58f, 0.70f, 0.82f, 1f),
            ambientEquator = new Color(0.83f, 0.73f, 0.59f, 1f),
            ambientGround = new Color(0.32f, 0.23f, 0.17f, 1f),
            lightColor = new Color(1.0f, 0.945f, 0.82f, 1f),
            lightIntensity = 1.22f,
            bloomThreshold = 1.15f,
            bloomIntensity = 0.95f,
            bloomScatter = 0.65f,
            postExposure = 0.04f,
            contrast = 8f,
            saturation = 10f,
            vignetteIntensity = 0.18f,
            vignetteSmoothness = 0.35f
        };

        static readonly AtmospherePreset NoVariantsGorgePreset = new AtmospherePreset
        {
            fogColor = new Color(0.56f, 0.64f, 0.74f, 1f),
            fogStart = 90f,
            fogEnd = 380f,
            ambientSky = new Color(0.50f, 0.63f, 0.80f, 1f),
            ambientEquator = new Color(0.64f, 0.68f, 0.75f, 1f),
            ambientGround = new Color(0.30f, 0.30f, 0.34f, 1f),
            lightColor = new Color(0.93f, 0.96f, 1.0f, 1f),
            lightIntensity = 1.15f,
            bloomThreshold = 1.05f,
            bloomIntensity = 1.10f,
            bloomScatter = 0.68f,
            postExposure = 0.06f,
            contrast = 12f,
            saturation = 6f,
            vignetteIntensity = 0.22f,
            vignetteSmoothness = 0.38f
        };

        static readonly AtmospherePreset RedRockCanyonPreset = new AtmospherePreset
        {
            fogColor = new Color(0.86f, 0.65f, 0.46f, 1f),
            fogStart = 85f,
            fogEnd = 360f,
            ambientSky = new Color(0.55f, 0.72f, 0.88f, 1f),
            ambientEquator = new Color(0.90f, 0.64f, 0.44f, 1f),
            ambientGround = new Color(0.38f, 0.21f, 0.14f, 1f),
            lightColor = new Color(1.0f, 0.89f, 0.72f, 1f),
            lightIntensity = 1.32f,
            bloomThreshold = 1.12f,
            bloomIntensity = 0.85f,
            bloomScatter = 0.66f,
            postExposure = 0.05f,
            contrast = 12f,
            saturation = 18f,
            vignetteIntensity = 0.20f,
            vignetteSmoothness = 0.36f
        };

        bool applied;
        MapTerrainStyle activeStyle;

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

        Light directionalLight;
        Color prevLightColor;
        float prevLightIntensity;

        GameObject volumeObject;
        Volume volume;
        VolumeProfile runtimeProfile;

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
                case MapTerrainStyle.RedRockCanyon:
                    ApplyPreset(parent, style, RedRockCanyonPreset);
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

        void ApplyPreset(Transform parent, MapTerrainStyle style, in AtmospherePreset preset)
        {
            if (applied)
            {
                if (activeStyle == style)
                    return;
                Restore();
            }

            SaveCurrentRenderSettings();
            applied = true;
            activeStyle = style;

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
                directionalLight.color = preset.lightColor;
                directionalLight.intensity = preset.lightIntensity;
            }

            CreateRuntimePostProcessVolume(parent, in preset);
        }

        public void Restore()
        {
            if (!applied)
                return;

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

            if (directionalLight != null)
            {
                directionalLight.color = prevLightColor;
                directionalLight.intensity = prevLightIntensity;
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
                DestroyUnityObject(volumeObject);
                volumeObject = null;
            }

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

            var colorAdjustments = runtimeProfile.Add<ColorAdjustments>(true);
            colorAdjustments.postExposure.Override(preset.postExposure);
            colorAdjustments.contrast.Override(preset.contrast);
            colorAdjustments.saturation.Override(preset.saturation);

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
