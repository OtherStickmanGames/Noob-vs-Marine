using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    static class TombParticles
    {
        // The atmosphere owns both the parent and the single shared material.
        public static Material Create(Transform parent, Vector3 center)
        {
            var shader = Resources.Load<Shader>("TombMotes");
            if (!shader || !shader.isSupported) return null;

            var material = new Material(shader) { name = "Tomb Motes" };
            var pollen = new Color(.74f, 1f, .24f, .64f);
            var spirit = new Color(.13f, .82f, 1f, .91f);

            // Match the tilted shaft in VoxelSimpleLitForwardPass.TombLight.
            var axis = new Vector3(.38f, 1f, -.12f);
            var dust = Emit(parent, material, "Sunlit dust", center + new Vector3(14, 0, 3) + axis * 13,
                new Vector3(24, 34, 24), new Color(1f, .92f, .43f, .69f), -.42f, .65f, 10, 24);
            dust.transform.rotation = Quaternion.FromToRotation(Vector3.up, axis);

            Emit(parent, material, "Court fireflies", center + Vector3.down * 3,
                new Vector3(164, 19, 124), pollen, .15f, .93f, 9, 36);
            for (int side = -1; side <= 1; side += 2)
            {
                Emit(parent, material, "Gallery fireflies", center + new Vector3(0, 1, side * 140),
                    new Vector3(76, 11, 156), pollen, .12f, .76f, 9, 24);
                Emit(parent, material, "Sarcophagus sparks", center + Vector3.forward * (side * 5.2f),
                    new Vector3(16, 1, 1.4f), spirit, 1.05f, .65f, 5, 8);
            }

            return material;
        }

        static ParticleSystem Emit(Transform parent, Material material, string name, Vector3 position,
            Vector3 bounds, Color tint, float rise, float size, int lifetime, int rate)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            var particles = go.AddComponent<ParticleSystem>();
            var main = particles.main;
            main.playOnAwake = false;
            main.loop = true;
            main.simulationSpeed = .6f; // Keep drift, noise and fading in sync at the same particle density.
            main.duration = lifetime;
            main.prewarm = true;
            main.cullingMode = ParticleSystemCullingMode.Pause;
            main.startLifetime = new ParticleSystem.MinMaxCurve(.65f * lifetime, lifetime);
            main.startSize = new ParticleSystem.MinMaxCurve(size * .45f, size);
            main.startSpeed = 0;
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
            noise.strength = .52f;
            noise.frequency = .32f;
            noise.scrollSpeed = .22f;

            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, .23f),
                    new GradientAlphaKey(.38f, .48f), new GradientAlphaKey(.9f, .68f), new GradientAlphaKey(0, 1) });
            var color = particles.colorOverLifetime;
            color.enabled = true;
            color.color = fade;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.maxParticleSize = .05f;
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
