using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    /// <summary>
    /// Creates exterior volumetric glacier mist banks (kept strictly outside caves) and
    /// restrained glowing frost/rune motes across caverns, portals, lakes, and shrines.
    /// Owned by ConfrontationAtmosphere.
    /// </summary>
    static class ColdGlacierEffects
    {
        public static void Create(Transform parent, out Material hazeMaterial, out Material motesMaterial)
        {
            hazeMaterial = null;
            motesMaterial = null;

            var hazeShader = Resources.Load<Shader>("ColdHaze");
            if (hazeShader && hazeShader.isSupported)
            {
                hazeMaterial = new Material(hazeShader) { name = "Cold Glacier Haze" };
                Color paleMist = new Color(0.86f, 0.94f, 1.00f, 0.21f);
                Color gateMist = new Color(0.78f, 0.92f, 1.00f, 0.22f);

                // Keep all volumetric mist strictly outdoors (lakes and outer portal snow approaches); zero mist inside caves.
                EmitMist(parent, hazeMaterial, "North forecourt mist", new Vector3(248f, 9.2f, 297f),
                    new Vector3(20f, 3.0f, 10f), gateMist, 0.05f, 9.0f, 10, 4, 0.28f);
                EmitMist(parent, hazeMaterial, "West approach mist", new Vector3(162f, 8.8f, 130f),
                    new Vector3(14f, 3.0f, 14f), paleMist, 0.04f, 9.0f, 10, 4, 0.26f);
                EmitMist(parent, hazeMaterial, "East approach mist", new Vector3(334f, 8.8f, 134f),
                    new Vector3(14f, 3.0f, 14f), paleMist, 0.04f, 9.0f, 10, 4, 0.26f);

                // Low frosted haze clinging over the frozen West & East glacier lakes around shrines.
                EmitMist(parent, hazeMaterial, "West lake mist", new Vector3(128f, 8.2f, 216f),
                    new Vector3(46f, 2.8f, 66f), paleMist, 0.04f, 12.5f, 12, 6, 0.34f);
                EmitMist(parent, hazeMaterial, "East lake mist", new Vector3(370f, 8.2f, 216f),
                    new Vector3(46f, 2.8f, 66f), paleMist, 0.04f, 12.5f, 12, 6, 0.34f);
            }

            var motesShader = Resources.Load<Shader>("TombMotes");
            if (motesShader && motesShader.isSupported)
            {
                motesMaterial = new Material(motesShader) { name = "Cold Glacier Motes" };
                Color sunFrost = new Color(0.76f, 0.94f, 1.00f, 0.68f);
                Color runeSpark = new Color(0.24f, 0.88f, 1.00f, 0.86f);
                Color shrineSpark = new Color(0.32f, 0.86f, 1.00f, 0.72f);

                // Vertical sunlit diamond-dust descending through the Rotunda Sky-Well Oculus.
                EmitMotes(parent, motesMaterial, "Oculus shaft frost", new Vector3(246f, 22f, 132f),
                    new Vector3(7f, 25f, 7f), sunFrost, -0.35f, 0.58f, 9, 14, 0.045f);
                EmitMotes(parent, motesMaterial, "Rotunda altar sparks", new Vector3(246f, 11.2f, 132f),
                    new Vector3(6f, 2.5f, 6f), runeSpark, 0.52f, 0.55f, 6, 8, 0.045f);

                // North cliff temple brazier crystal sparks.
                EmitMotes(parent, motesMaterial, "West brazier sparks", new Vector3(234f, 13.5f, 291.5f),
                    new Vector3(2f, 1.8f, 2f), runeSpark, 0.72f, 0.50f, 5, 5, 0.042f);
                EmitMotes(parent, motesMaterial, "East brazier sparks", new Vector3(262f, 13.5f, 291.5f),
                    new Vector3(2f, 1.8f, 2f), runeSpark, 0.72f, 0.50f, 5, 5, 0.042f);

                // Gentle rune embers floating within the West & East frozen-lake bay shrines.
                EmitMotes(parent, motesMaterial, "West shrine motes", new Vector3(128f, 11.5f, 216f),
                    new Vector3(14f, 5f, 14f), shrineSpark, 0.28f, 0.52f, 7, 6, 0.042f);
                EmitMotes(parent, motesMaterial, "East shrine motes", new Vector3(370f, 11.5f, 216f),
                    new Vector3(14f, 5f, 14f), shrineSpark, 0.28f, 0.52f, 7, 6, 0.042f);
            }
        }

        static ParticleSystem EmitMist(Transform parent, Material material, string name, Vector3 position,
            Vector3 bounds, Color tint, float rise, float size, int lifetime, int rate, float maxParticleSize)
        {
            var fade = new Gradient();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.30f), new GradientAlphaKey(1f, 0.70f), new GradientAlphaKey(0f, 1f) });

            return CreateBoxSystem(parent, material, name, position, bounds, tint, rise,
                size * 0.72f, size * 1.15f, lifetime, rate, maxParticleSize, 0.35f, 0.85f, 0.14f, fade);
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
                    new GradientAlphaKey(1f, 0.23f),
                    new GradientAlphaKey(0.42f, 0.50f),
                    new GradientAlphaKey(0.90f, 0.72f),
                    new GradientAlphaKey(0f, 1f)
                });

            return CreateBoxSystem(parent, material, name, position, bounds, tint, rise,
                size * 0.45f, size, lifetime, rate, maxParticleSize, 0.6f, 0.48f, 0.22f, fade);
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
            noise.frequency = 0.24f;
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
