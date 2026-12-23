using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

// Shared world-space emitters for ground impacts and disintegrating bodies/weapons.
// Grenades keep their own prefab, emission and pool in Pool.GetExplossion.
internal sealed class CombatParticles
{
    static readonly ProfilerMarker ImpactMarker = new("CombatFX.GroundImpact");
    static readonly ProfilerMarker DissolveMarker = new("CombatFX.Dissolve");

    readonly Transform parent;
    readonly Transform impact;
    readonly ParticleSystem dust, chips;
    readonly Vector3 chipOffset;
    int impactFrame = -1, emitted;

    // Snapshot the ragdoll before it is destroyed. No live bone references or
    // per-bone particle systems survive the disappearance.
    sealed class Source
    {
        public readonly Vector3[] points = new Vector3[32];
        public Vector3 center;
        public int count, cursor;
        public float start, carry;
    }

    readonly Source[] sources = new Source[32];
    int active;
    ParticleSystem dissolve;
    ParticleSystem.MinMaxCurve rate;
    float duration;

    public CombatParticles(ParticleSystem stone, Transform parent)
    {
        this.parent = parent;
        var group = Object.Instantiate(stone, parent);
        var main = group.main;
        main.stopAction = ParticleSystemStopAction.None;
        group.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        impact = group.transform;
        dust = impact.Find("Dust").GetComponent<ParticleSystem>();
        chips = impact.Find("ImpactDebris").GetComponent<ParticleSystem>();
        chipOffset = Vector3.Scale(chips.transform.localPosition, impact.localScale);
        // Preserve the projected area of the cloud with fewer particles.
        Prepare(dust, 640, 1.25f);
        Prepare(chips, 768, 1.32f);
        // The two shared renderers can no longer interleave like the separate
        // prefab copies. Keep the stone silhouettes readable through the dust.
        var dustRenderer = dust.GetComponent<ParticleSystemRenderer>();
        dustRenderer.sortingOrder = chips.GetComponent<ParticleSystemRenderer>().sortingOrder - 1;
        // Increase opacity per puff instead of layering more transparent quads.
        // Only the shared ground emitter gets this override.
        var tint = dustRenderer.sharedMaterial.GetColor("_BaseColor");
        tint.a *= 2.5f;
        var properties = new MaterialPropertyBlock();
        properties.SetColor("_BaseColor", tint);
        dustRenderer.SetPropertyBlock(properties);
        // A burst starts all motes together, unlike the prefab's short emission ramp.
        var dustMain = dust.main;
        dustMain.startSpeedMultiplier *= .8f;
        var lifetime = dustMain.startLifetime;
        dustMain.startLifetime = new ParticleSystem.MinMaxCurve(lifetime.constantMin + .04f, lifetime.constantMax + .08f);
        // Keep slow chips at the base while the fastest ones form the upper edge.
        var chipMain = chips.main;
        chipMain.startSpeed = new ParticleSystem.MinMaxCurve(5.5f, 14.5f);
        chipMain.startLifetime = new ParticleSystem.MinMaxCurve(.36f, .84f);
        for (int i = 0; i < sources.Length; i++) sources[i] = new Source();
    }

    static void Prepare(ParticleSystem system, int limit, float sizeScale = 1f)
    {
        var main = system.main;
        if (sizeScale != 1f)
        {
            var size = main.startSize;
            main.startSize = new ParticleSystem.MinMaxCurve(size.constantMin * sizeScale, size.constantMax * sizeScale);
        }
        main.stopAction = ParticleSystemStopAction.None;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = limit;
        // Particles already emitted must age out even if the camera turns away.
        main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
        var emission = system.emission;
        emission.enabled = false;
    }

    static int Quality => ShotFeedback.Instance ? ShotFeedback.Instance.Level : 2;

    // Keep a margin for the cone of debris at the edge of the screen.
    static int Detail(Vector3 point, int quality)
    {
        var view = GameManager.Single ? GameManager.Single.MainCamera : null;
        if (!view) return 0;
        float distance = (point - view.transform.position).sqrMagnitude;
        if (distance > 70 * 70) return 0;
        if (distance > 5 * 5)
        {
            var p = view.WorldToViewportPoint(point);
            if (p.z <= 0 || p.x < -.15f || p.x > 1.15f || p.y < -.15f || p.y > 1.15f) return 0;
        }
        if (distance > 35 * 35) return 1;
        if (distance > 15 * 15) return Mathf.Min(2, quality);
        return Mathf.Min(3, quality + 1);
    }

    public void GroundImpact(Vector3 point, Vector3 normal, int radius, List<DestructedBlockData> blocks)
    {
        if (blocks.Count == 0) return;
        using var sample = ImpactMarker.Auto();
        // Keep the first nearby impact readable even when auto quality drops.
        int quality = Quality, level = Detail(point, 3);
        if (level == 0) return;
        if (impactFrame != Time.frameCount)
        {
            impactFrame = Time.frameCount;
            emitted = 0;
        }
        // A single character can hit the ground with several limbs in one step.
        // Reserve part of the frame allowance for nearby hits.
        int budget = quality == 3 ? 600 : quality == 2 ? 512 : 416;
        if (level == 1) budget /= 3;
        // Spread the allowance over the crater before thinning individual plumes.
        int remaining = budget - emitted;
        int count = Mathf.Min(blocks.Count, level == 3 ? 21 : level == 2 ? 12 : 3);
        count = Mathf.Min(count, remaining / 11);
        if (count <= 0) return;
        int perSite = Mathf.Min(remaining, level == 3 ? 546 : level == 2 ? 204 : 33) / count;
        perSite = Mathf.Min(perSite, level == 3 ? 32 : level == 2 ? 17 : 11);
        int dustCount = (perSite * 2 + 2) / 5;
        int chipCount = perSite - dustCount;
        emitted += count * perSite;

        // Anchor one plume at contact, even if the voxel scan skips its centre.
        // The prefab's chips are offset sideways from its root. Without this
        // correction, sparse hits can leave a gap right where the body landed.
        Vector3 target = point + normal * radius;
        for (int i = 0; i < count; i++)
        {
            int index = (2 * i + 1) * blocks.Count / (2 * count);
            var origin = blocks[index].pos;
            bool center = i == count / 2;
            var direction = center ? normal : target - origin;
            if (direction.sqrMagnitude < .0001f) direction = normal;
            var rotation = Quaternion.LookRotation(direction);
            if (center) origin = point - rotation * chipOffset;
            else if (i % 3 == 0) origin -= rotation * chipOffset * .4f;
            impact.SetPositionAndRotation(origin, rotation);
            dust.Emit(dustCount);
            chips.Emit(chipCount);
        }
    }

    public void Dissolve(ParticleSystem prefab, Vector3 position, Rigidbody[] bones = null)
    {
        if (!prefab || active == sources.Length) return;
        if (!dissolve)
        {
            // The character and its dropped weapon use the same dissolve prefab.
            dissolve = Object.Instantiate(prefab, Vector3.zero, Quaternion.identity, parent);
            duration = dissolve.main.duration;
            rate = dissolve.emission.rateOverTime;
            Prepare(dissolve, 1200);
            var noise = dissolve.noise;
            noise.quality = ParticleSystemNoiseQuality.Low;
        }

        var source = sources[active++];
        source.count = source.cursor = 0;
        source.center = Vector3.zero;
        if (bones != null)
        {
            foreach (var bone in bones)
            {
                if (!bone) continue;
                var p = bone.position;
                source.center += p;
                source.points[source.count++] = p;
                if (source.count == source.points.Length) break;
            }
        }
        if (source.count == 0)
        {
            source.points[source.count++] = position;
            source.center = position;
        }
        source.center /= source.count;
        source.start = Time.time;
        source.carry = 0;
    }

    public void Tick()
    {
        if (active == 0 || Time.deltaTime <= 0) return;
        using var sample = DissolveMarker.Auto();
        int quality = Quality;
        int budget = quality == 3 ? 80 : quality == 2 ? 56 : 32;
        for (int i = active - 1; i >= 0; i--)
        {
            var source = sources[i];
            float t = (Time.time - source.start) / duration;
            if (t >= 1)
            {
                sources[i] = sources[--active];
                sources[active] = source;
                continue;
            }
            if (budget == 0) continue;
            int level = Detail(source.center, quality);
            if (level == 0) continue;
            float density = level == 3 ? 1f : level == 2 ? .5f : .18f;
            if (source.count > 1) density *= 1.5f;
            source.carry += rate.Evaluate(t) * density * Time.deltaTime;
            int requested = (int)source.carry;
            source.carry -= requested;
            int count = Mathf.Min(budget, requested);
            // Rotate emission between limbs over the original three-second curve.
            // Avoid an engine call per particle when a frame needs several at once.
            while (count > 0)
            {
                var emit = new ParticleSystem.EmitParams {
                    position = source.points[source.cursor], applyShapeToPosition = true
                };
                source.cursor = (source.cursor + 1) % source.count;
                int batch = source.count == 1 ? count : Mathf.Min(count, 4);
                dissolve.Emit(emit, batch);
                budget -= batch;
                count -= batch;
            }
        }
    }
}
