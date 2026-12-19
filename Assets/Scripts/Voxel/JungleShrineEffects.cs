using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    /// <summary>
    /// Creates low olive-green chasm fog banks beneath the flank bridges (ref 9),
    /// a radiant golden aura and rising amber embers around the central shrine spire (ref 10),
    /// floating jungle spores across the courtyard, and warm non-shadow shrine point lights.
    /// Owned by ConfrontationAtmosphere and cleaned up cleanly on Restore().
    /// </summary>
    static class JungleShrineEffects
    {
        public static void Create(Transform parent, out Material hazeMaterial, out Material motesMaterial)
        {
            hazeMaterial = null;
            motesMaterial = null;

            Vector3 shrineCenter = new Vector3(JungleShrineTerrain.CenterX, JungleShrineTerrain.CourtY + 5f, JungleShrineTerrain.CenterZ);
            Vector3 spireCenter = new Vector3(JungleShrineTerrain.CenterX, JungleShrineTerrain.ShrineSpireY + 2f, JungleShrineTerrain.CenterZ);

            // Warm incandescent golden lights illuminating the rotunda arches and bastion portal alcoves.
            AddPointLight(parent, "ShrineSpireBeaconLight", spireCenter + Vector3.up * 2f, new Color(1.00f, 0.72f, 0.24f), 62f, 44f);
            AddPointLight(parent, "ShrineCourtWarmLight", shrineCenter + Vector3.up * 1.5f, new Color(1.00f, 0.68f, 0.22f), 46f, 36f);
            AddPointLight(parent, "SouthBastionWestLight", new Vector3(JungleShrineTerrain.CenterX - 19f, 20f, 170f), new Color(1.00f, 0.66f, 0.20f), 16f, 22f);
            AddPointLight(parent, "SouthBastionEastLight", new Vector3(JungleShrineTerrain.CenterX + 19f, 20f, 170f), new Color(1.00f, 0.66f, 0.20f), 16f, 22f);
            AddPointLight(parent, "NorthBastionWestLight", new Vector3(JungleShrineTerrain.CenterX - 19f, 20f, 348f), new Color(1.00f, 0.66f, 0.20f), 16f, 22f);
            AddPointLight(parent, "NorthBastionEastLight", new Vector3(JungleShrineTerrain.CenterX + 19f, 20f, 348f), new Color(1.00f, 0.66f, 0.20f), 16f, 22f);

            var hazeShader = Resources.Load<Shader>("ColdHaze");
            if (hazeShader && hazeShader.isSupported)
            {
                hazeMaterial = new Material(hazeShader) { name = "Jungle Shrine Chasm Haze" };
                Color chasmMist = new Color(0.39f, 0.47f, 0.36f, 0.34f);
                Color deepMist = new Color(0.31f, 0.40f, 0.30f, 0.40f);
                Color goldenAura = new Color(1.00f, 0.72f, 0.22f, 0.11f);

                // Dense olive-green abyss fog billowing below both flank stone bridges (ref 9).
                for (int side = -1; side <= 1; side += 2)
                {
                    float bx = JungleShrineTerrain.CenterX + side * 66f;
                    EmitMist(parent, hazeMaterial, side < 0 ? "West chasm mist" : "East chasm mist",
                        new Vector3(bx, 9.5f, JungleShrineTerrain.CenterZ),
                        new Vector3(44f, 5.5f, 260f), chasmMist, 0.06f, 19f, 12, 7, 0.45f);

                    float outerX = JungleShrineTerrain.CenterX + side * 98f;
                    EmitMist(parent, hazeMaterial, side < 0 ? "West cliff mist" : "East cliff mist",
                        new Vector3(outerX, 11.5f, JungleShrineTerrain.CenterZ),
                        new Vector3(34f, 7.0f, 270f), deepMist, 0.08f, 21f, 12, 6, 0.46f);
                }

                // Soft billowing mist around the cliff corners behind both grand staircases.
                EmitMist(parent, hazeMaterial, "South chasm mist", new Vector3(JungleShrineTerrain.CenterX, 10.5f, 184f),
                    new Vector3(110f, 5.0f, 36f), chasmMist, 0.05f, 18f, 11, 5, 0.40f);
                EmitMist(parent, hazeMaterial, "North chasm mist", new Vector3(JungleShrineTerrain.CenterX, 10.5f, 334f),
                    new Vector3(110f, 5.0f, 36f), chasmMist, 0.05f, 18f, 11, 5, 0.40f);

                // Restrained translucent golden aura rising around the shrine statue spire (keeps silhouette sharp).
                EmitMist(parent, hazeMaterial, "Shrine golden halo", spireCenter + Vector3.up * 2.5f,
                    new Vector3(4.5f, 8.0f, 4.5f), goldenAura, 0.30f, 8.5f, 8, 5, 0.24f);
            }

            var motesShader = Resources.Load<Shader>("TombMotes");
            if (motesShader && motesShader.isSupported)
            {
                motesMaterial = new Material(motesShader) { name = "Jungle Shrine Motes" };
                Color amberSparks = new Color(1.00f, 0.72f, 0.20f, 0.90f);
                Color jungleSpores = new Color(0.72f, 0.86f, 0.42f, 0.52f);

                // Rising radiant sparks around the central golden statue spire.
                EmitMotes(parent, motesMaterial, "Shrine spire embers", spireCenter,
                    new Vector3(7f, 12f, 7f), amberSparks, 0.95f, 0.65f, 6, 16, 0.048f);

                // Subtle drifting spores across the mossy courtyard and bridge canyons.
                EmitMotes(parent, motesMaterial, "Plaza jungle spores", new Vector3(JungleShrineTerrain.CenterX, 18.5f, JungleShrineTerrain.CenterZ),
                    new Vector3(96f, 12f, 96f), jungleSpores, 0.16f, 0.72f, 9, 28, 0.042f);

                for (int side = -1; side <= 1; side += 2)
                {
                    EmitMotes(parent, motesMaterial, side < 0 ? "West bridge spores" : "East bridge spores",
                        new Vector3(JungleShrineTerrain.CenterX + side * 80f, 20.5f, JungleShrineTerrain.CenterZ),
                        new Vector3(18f, 7f, 180f), jungleSpores, 0.14f, 0.68f, 9, 14, 0.040f);
                }
            }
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

        static ParticleSystem EmitMist(Transform parent, Material material, string name, Vector3 position,
            Vector3 bounds, Color tint, float rise, float size, int lifetime, int rate, float maxParticleSize)
        {
            var fade = new Gradient();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.30f), new GradientAlphaKey(1f, 0.70f), new GradientAlphaKey(0f, 1f) });

            return CreateBoxSystem(parent, material, name, position, bounds, tint, rise,
                size * 0.75f, size * 1.15f, lifetime, rate, maxParticleSize, 0.30f, 0.75f, 0.12f, fade);
        }

        static ParticleSystem EmitMotes(Transform parent, Material material, string name, Vector3 position,
            Vector3 bounds, Color tint, float rise, float size, int lifetime, int rate, float maxParticleSize)
        {
            var fade = new Gradient();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, 0.25f),
                    new GradientAlphaKey(0.45f, 0.55f),
                    new GradientAlphaKey(0.90f, 0.75f),
                    new GradientAlphaKey(0f, 1f)
                });

            return CreateBoxSystem(parent, material, name, position, bounds, tint, rise,
                size * 0.45f, size, lifetime, rate, maxParticleSize, 0.55f, 0.46f, 0.20f, fade);
        }

        static ParticleSystem CreateBoxSystem(
            Transform parent,
            Material material,
            string name,
            Vector3 position,
            Vector3 bounds,
            Color tint,
            float rise,
            float minSize,
            float maxSize,
            int lifetime,
            int rate,
            float maxParticleSize,
            float simulationSpeed,
            float noiseStrength,
            float noiseScrollSpeed,
            Gradient fade)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            go.transform.SetParent(parent, false);
            go.transform.position = position;

            var particles = go.AddComponent<ParticleSystem>();
            var main = particles.main;
            main.playOnAwake = false;
            main.loop = true;
            main.simulationSpeed = simulationSpeed;
            main.duration = lifetime;
            main.prewarm = true;
            main.cullingMode = ParticleSystemCullingMode.Pause;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.70f * lifetime, lifetime);
            main.startSize = new ParticleSystem.MinMaxCurve(minSize, maxSize);
            main.startSpeed = 0f;
            main.startColor = tint;
            main.maxParticles = rate * lifetime;

            var shape = particles.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = bounds;

            var emission = particles.emission;
            emission.enabled = true;
            emission.rateOverTime = rate;

            var velocity = particles.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.Local;
            velocity.y = rise;

            var noise = particles.noise;
            noise.enabled = true;
            noise.quality = ParticleSystemNoiseQuality.Low;
            noise.strength = noiseStrength;
            noise.frequency = 0.22f;
            noise.scrollSpeed = noiseScrollSpeed;

            var colorOverLifetime = particles.colorOverLifetime;
            colorOverLifetime.enabled = true;
            colorOverLifetime.color = fade;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.maxParticleSize = maxParticleSize;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            go.SetActive(true);
            particles.Play();
            return particles;
        }
    }
}
