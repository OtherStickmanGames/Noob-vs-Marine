using System.Collections.Generic;
using Legacy.Vehicles;
using Legacy.Voxel;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

// Owned by the current world. Only arithmetic runs on workers. Engine objects,
// joint changes and sleeping are handled in small main-thread batches.
internal sealed class PhysicsDetail : System.IDisposable
{
    struct Sample
    {
        public float3 position;
        public int bodies;
        public int tier;
        public float distanceSq;
    }

    [BurstCompile]
    struct Assess : IJobParallelFor
    {
        public NativeArray<Sample> samples;
        [ReadOnly] public NativeArray<float3> vehicles;
        public int count, pressure;
        public float3 eye, player;
        public void Execute(int index)
        {
            var s = samples[index];
            float d = math.min(math.distancesq(s.position, eye), math.distancesq(s.position, player));
            for (int i = 0; i < count; i++)
                if (math.distancesq(s.position, vehicles[i]) < 24 * 24) d = 0;
            s.distanceSq = d;
            // A three-metre overlap around the current tier avoids oscillation.
            float distance = math.sqrt(d);
            float scale = 1f - .14f * pressure;
            float near = math.max(18f, 25f * scale) + (s.bodies == 11 ? 3 : 0);
            float mid = 50f * scale + (s.bodies >= 5 ? 3 : 0);
            float far = 90f * scale + (s.bodies >= 3 ? 3 : 0);
            s.tier = distance < near ? 11 : distance < mid ? 5 : distance < far ? 3 : 1;
            samples[index] = s;
        }
    }

    static readonly ProfilerMarker Gather = new("PhysicsLOD.Gather");
    static readonly ProfilerMarker Apply = new("PhysicsLOD.Apply");
    readonly WorldGeneratorInit world;
    readonly List<Character> actors = new(48);
    readonly Stack<RagdollLod> free = new(16);
    NativeArray<float3> craft = new(SkatFleet.MaxVehicles, Allocator.Persistent);
    NativeList<Sample> samples = new(192, Allocator.Persistent);
    readonly List<Character> frameActors = new(48);
    readonly List<Rigidbody> loose = new(128);
    readonly Dictionary<Rigidbody, float> quietSince = new(128);
    JobHandle handle;
    bool pending;
    float window, cost, nextCheck, recover;
    int frames, steps, cursor;
    public int Pressure { get; private set; }

    public PhysicsDetail(WorldGeneratorInit owner) => world = owner;

    static Collider[] contacts = new Collider[64];
    internal static void WakeOverlapping(Vector3 center, Vector3 extents)
    {
        int count;
        while ((count = Physics.OverlapBoxNonAlloc(center, extents, contacts, Quaternion.identity,
                   (1 << 8) | (1 << 10) | (1 << 11), QueryTriggerInteraction.Ignore)) == contacts.Length)
            contacts = new Collider[contacts.Length * 2];
        for (int i = 0; i < count; i++)
        {
            var body = contacts[i].attachedRigidbody;
            contacts[i] = null;
            if (body && !body.isKinematic && body.IsSleeping()) body.WakeUp();
        }
    }

    public bool Warm()
    {
        if (free.Count >= 4) return false;
        free.Push(new RagdollLod(world.transform));
        return true;
    }

    public void Track(Character actor)
    {
        if (!actor.allowReduced || actor.TryGetComponent<Player>(out _) || actors.Contains(actor)) return;
        actors.Add(actor);
    }

    public void Release(RagdollLod rig)
    {
        rig.Release(world.transform);
        free.Push(rig);
    }

    // Measure the physics slice separately. A slow GPU or background tab on
    // its own must not reduce the simulation. Recovery takes longer than entry.
    internal void Observe(float dt, float physicsMs, int fixedSteps)
    {
        if (dt <= 0f || dt > .25f) return;
        window += dt;
        cost += physicsMs;
        frames++;
        steps += fixedSteps;
        if (window < .5f) return;
        float frameMs = 1000 * window / frames;
        float stepMs = steps == 0 ? 0 : cost / steps;
        int want = stepMs < 1.5f ? 0 : frameMs > 30 ? 3 : frameMs > 22 ? 2 : frameMs > 17 ? 1 : 0;
        if (want > Pressure) { Pressure++; recover = 0; }
        else if (want < Pressure && (stepMs < 1.2f || frameMs < (Pressure == 3 ? 28 : Pressure == 2 ? 21 : 16.9f)))
        {
            recover += window;
            if (recover >= 2f) { Pressure--; recover = 0; }
        }
        else recover = 0;
        window = cost = 0;
        frames = steps = 0;
    }

    public void Schedule(Camera view)
    {
        if (!view || Time.timeScale <= 0 || pending) return;
        Observe(FrameBudget.GameDeltaTime, (float)FrameBudget.PhysicsMs, FrameBudget.PhysicsSteps);
        if (Time.time < nextCheck) return;
        nextCheck = Time.time + .065f;
        using var marker = Gather.Auto();
        samples.Clear();
        frameActors.Clear();
        loose.Clear();
        for (int i = actors.Count - 1; i >= 0; i--)
        {
            var a = actors[i];
            if (!a || !a.IsRagdolled) { actors.RemoveAt(i); continue; }
            // Let launch forces reach all original limbs before grouping them.
            if (!a.isActiveAndEnabled || Time.time - a.lastLaunch < .13f) continue;
            frameActors.Add(a);
            samples.Add(new Sample { position = a.reduced?.Position ?? a.bodyparts[0].position, bodies = a.reduced?.Count ?? 11 });
        }

        world.GrenadeDebris?.CollectAwake(loose);
        int pieces = loose.Count;
        var fragments = world.StructuralIntegrity?.ActiveFragments;
        if (fragments != null)
        {
            for (int i = 0; i < fragments.Count; i++)
            {
                var f = fragments[i];
                if (f.IsActiveFragment && f.body && !f.body.isKinematic && !f.body.IsSleeping() &&
                    math.cmax(f.Dimensions) <= 5 && !f.needsColliderRebuild)
                    loose.Add(f.body);
            }
        }
        for (int i = 0; i < loose.Count; i++)
            samples.Add(new Sample { position = loose[i].worldCenterOfMass, bodies = i < pieces ? 0 : -1 });
        if (samples.Length == 0) return;
        int n = 0;
        for (int i = 0; i < SkatFleet.Count; i++)
        {
            var v = SkatFleet.At(i);
            if (v && v.isActiveAndEnabled) craft[n++] = v.transform.position;
        }
        var game = GameManager.Single;
        var eye = view.transform.position;
        var job = new Assess
        {
            samples = samples.AsArray(), vehicles = craft, count = n, eye = eye,
            player = game && game.player ? game.player.transform.position : eye, pressure = Pressure
        };
        if (samples.Length >= 32) handle = job.Schedule(samples.Length, 16);
        else { job.Run(samples.Length); handle = default; }
        pending = true;
    }

    public static bool Still(Rigidbody b) =>
        b.linearVelocity.sqrMagnitude < .0064f && b.angularVelocity.sqrMagnitude < .025f;

    public void Finish()
    {
        if (!pending) return;
        using var marker = Apply.Auto();
        handle.Complete();
        pending = false;

        int changes = 0, total = frameActors.Count;
        // Restore nearby bodies first. Round-robin demotions avoid starvation.
        for (int pass = 0; pass < 2 && changes < 2; pass++)
        for (int i = 0; i < total && changes < 2; i++)
        {
            int index = (cursor + i) % total;
            var actor = frameActors[index];
            var s = samples[index];
            if (!actor || !actor.IsRagdolled || !actor.isActiveAndEnabled || Time.time - actor.lastLaunch < .13f) continue;
            if (s.tier == s.bodies)
            {
                if (pass == 0 && actor.IsAnig && s.distanceSq > 35 * 35 && Time.time - actor.lastLaunch > .8f)
                    actor.reduced?.SleepIfSettled();
                continue;
            }
            if ((s.tier > s.bodies) != (pass == 0)) continue;
            actor.RestoreRagdoll();
            if (s.tier != 11)
            {
                bool cold = free.Count == 0;
                var rig = cold ? new RagdollLod(world.transform) : free.Pop();
                rig.Bind(actor, s.tier);
                actor.reduced = rig;
                if (cold) changes++; // At most one new rig per batch.
            }
            changes++;
        }
        if (total > 0) cursor = (cursor + 1) % total;

        // Spend the full solver budget on recent debris first, always making
        // exceptions for the player and vehicles. Keep flying pieces shootable.
        int full = Pressure switch { 0 => 80, 1 => 56, 2 => 36, _ => 20 };
        int sleeps = 0;
        for (int i = 0; i < loose.Count; i++)
        {
            var s = samples[total + i];
            var body = loose[i];
            if (!body || body.isKinematic || !body.gameObject.activeInHierarchy || body.IsSleeping()) continue;
            float range = s.bodies < 0 ? 55f : 32f - Pressure * 4;
            bool distant = s.distanceSq > range * range;
            if (s.bodies == 0)
            {
                bool cheap = distant && i >= full;
                int iterations = cheap ? 2 : Physics.defaultSolverIterations;
                if (body.solverIterations != iterations)
                {
                    body.solverIterations = iterations;
                    body.sleepThreshold = Physics.sleepThreshold * (cheap ? 3f : 1f);
                }
            }
            // Require continuous rest across samples. A slow body at the
            // apex of a throw, or a recycled object, must keep falling.
            if (!distant || !Still(body))
            {
                quietSince.Remove(body);
                continue;
            }
            if (!quietSince.TryGetValue(body, out float since))
            {
                quietSince.Add(body, Time.time);
                continue;
            }
            if (sleeps >= 12 || Time.time - since < .18f) continue;
            quietSince.Remove(body);
            if (!Physics.Raycast(body.worldCenterOfMass, Vector3.down, s.bodies < 0 ? 3.5f : .94f,
                    1 << 9, QueryTriggerInteraction.Ignore)) continue;
            body.Sleep();
            sleeps++;
        }
    }

    public void Dispose()
    {
        handle.Complete();
        // On scene exit the pool parent may already be in OnDestroy.
        // Restore live bones in place without returning rigs to that hierarchy.
        foreach (var a in actors)
        {
            if (!a || a.reduced == null) continue;
            a.reduced.Dispose();
            a.reduced = null;
        }
        while (free.Count > 0) free.Pop().Dispose();
        samples.Dispose();
        craft.Dispose();
    }
}
