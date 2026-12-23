using System;
using System.Diagnostics;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Voxel
{
    // All Unity references stay in the existing physics pool. Its slot is stable even
    // when ActiveFragments is reordered. The generation distinguishes successive lives.
    public sealed class FragmentNavigation : IDisposable
    {
        // Compare the entire surviving grid, not each collider of a large ruin.
        public const int SmashableLimit = 32;
        public const double BudgetMs = 1.0;
        // Run() cannot be interrupted. Leave room for the last batch and its bookkeeping.
        const double BatchReserveMs = .1;
        const double AvoidanceSliceMs = BudgetMs / 3;
        const int PoseBatch = 8, AgentBatch = 4, ColumnBatch = 96;
        static readonly ProfilerMarker Marker = new ProfilerMarker("Navigation.Fragments");

        struct Pose
        {
            public int stamp, index, generation, revision;
            public float3 position, velocity, half, center;
            public quaternion rotation;
            public float spin;
            public bool sleeping, ready;
        }

        struct Track
        {
            public int generation, revision;
            public float3 position;
            public quaternion rotation;
            public float since;
            public int box, offset;
            public bool settled, painted, removing, queued;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ObserveJob : IJob
        {
            [ReadOnly] public NativeArray<Pose> poses;
            public NativeArray<Track> tracks;
            public NativeList<MovingFragment> moving;
            public NativeQueue<int> work;
            public int first, count, stamp;
            public float now;

            public void Execute()
            {
                for (int i = first; i < first + count; i++)
                {
                    var p = poses[i];
                    var t = tracks[i];
                    bool live = p.stamp == stamp;
                    bool reset = !live || p.generation != t.generation || p.revision != t.revision;
                    if (live)
                    {
                        float radius = math.length(p.half);
                        // Bound angular drift by displacement at the outermost corner.
                        float4 q = p.rotation.value, r = t.rotation.value;
                        float turn = math.min(math.lengthsq(q - r), math.lengthsq(q + r));
                        bool moved = math.distancesq(p.position, t.position) > .04f * .04f ||
                            turn * 4f * radius * radius > .05f * .05f;
                        bool fast = !p.sleeping && (math.lengthsq(p.velocity) > .08f * .08f || p.spin * radius > .12f);
                        reset |= moved || fast || !p.ready;
                        if (reset)
                        {
                            t.position = p.position;
                            t.rotation = p.rotation;
                            t.generation = p.generation;
                            t.revision = p.revision;
                            t.since = now;
                        }
                        t.settled = p.ready && (p.sleeping || (!fast && now - t.since >= .25f));
                        if (!t.settled)
                        {
                            var axes = new float3x3(p.rotation);
                            float3 center = p.position + math.mul(axes, p.center);
                            float3 extent = math.abs(axes.c0) * p.half.x + math.abs(axes.c1) * p.half.y
                                + math.abs(axes.c2) * p.half.z;
                            const float horizon = .2f;
                            float3 travel = p.velocity * horizon;
                            extent += math.min(.75f, p.spin * radius * horizon);
                            moving.Add(new MovingFragment
                            {
                                min = center - extent + math.min(travel, 0f),
                                max = center + extent + math.max(travel, 0f)
                            });
                        }
                    }
                    else t.settled = false;

                    if (reset)
                    {
                        t.removing |= t.painted;
                        t.painted = false;
                        t.box = t.offset = 0;
                    }
                    if (!t.queued && (t.removing || (t.settled && t.box >= 0)))
                    {
                        t.queued = true;
                        work.Enqueue(i);
                    }
                    tracks[i] = t;
                }
            }
        }

        readonly SurfaceNavigator nav;
        readonly FragmentOverlay overlay;
        NativeArray<Pose> poses;
        NativeArray<Track> tracks;
        NativeList<MovingFragment> moving;
        NativeQueue<int> work;
        int stamp = 1, capture, observe, nextAgent, nextObstacle;
        int frame = -1;
        bool observing, hadFragments;
        public bool RefreshPending { get; private set; }
        public double LastMilliseconds { get; private set; }

        public FragmentNavigation(SurfaceNavigator nav, int capacity)
        {
            this.nav = nav;
            overlay = new FragmentOverlay(nav);
            poses = new NativeArray<Pose>(capacity, Allocator.Persistent);
            tracks = new NativeArray<Track>(capacity, Allocator.Persistent);
            moving = new NativeList<MovingFragment>(capacity, Allocator.Persistent);
            work = new NativeQueue<int>(Allocator.Persistent);
#if UNITY_EDITOR
            // Pay the synchronous Burst compilation cost during map initialization.
            new ObserveJob { poses = poses, tracks = tracks, moving = moving, work = work }.Run();
            int offset = 0;
            overlay.AddBox(0, default, ref offset, 0);
            using var inputs = new NativeArray<AgentFrame>(0, Allocator.TempJob);
            using var output = new NativeArray<AgentDecision>(0, Allocator.TempJob);
            new FragmentAvoidanceJob
            {
                inputs = inputs, output = output, moving = moving.AsArray(), field = nav.field
            }.Run();
#endif
        }

        // Called with the agent snapshot, or from LateUpdate if no agents are active.
        // Both entry points share one deadline, including physics reads and resampling.
        public void Tick(int frameIndex, VoxelStructuralIntegritySystem system, NativeArray<AgentFrame> inputs = default,
            NativeArray<AgentDecision> output = default)
        {
            if (frame == frameIndex) return;
            frame = frameIndex;
            LastMilliseconds = 0;
            if (system.ActiveFragmentCount == 0 && !hadFragments && !RefreshPending && work.IsEmpty()) return;
            using var marker = Marker.Auto();
            long start = Stopwatch.GetTimestamp();
            long deadline = start + (long)((BudgetMs - BatchReserveMs) / FrameBudget.MsPerTick);
            // A column edit also needs a refresh before path searches can resume.
            long editDeadline = deadline - (long)(BatchReserveMs / FrameBudget.MsPerTick);
            if (Observe(system, deadline))
            {
                // A settled obstacle can overlap a grounded controller's starting cell.
                if (inputs.IsCreated && hadFragments)
                    Avoid(inputs, output, math.min(deadline, Stopwatch.GetTimestamp() + (long)(AvoidanceSliceMs / FrameBudget.MsPerTick)));
                while (Stopwatch.GetTimestamp() < deadline)
                {
                    if (RefreshPending)
                    {
                        nav.Refresh(24);
                        RefreshPending = nav.DirtyCount != 0;
                    }
                    else if (Stopwatch.GetTimestamp() < editDeadline && work.TryDequeue(out int slot))
                        UpdateColumns(system, slot);
                    else break;
                }
            }
            LastMilliseconds = (Stopwatch.GetTimestamp() - start) * FrameBudget.MsPerTick;
        }

        bool Observe(VoxelStructuralIntegritySystem system, long deadline)
        {
            var active = system.ActiveFragments;
            while (!observing && capture < active.Count)
            {
                int end = math.min(capture + PoseBatch, active.Count);
                for (; capture < end; capture++)
                {
                    var f = active[capture];
                    if (!f || !f.IsActiveFragment || !f.body || f.body.isKinematic || !f.body.detectCollisions ||
                        !f.isActiveAndEnabled || f.ActiveColliderCount == 0) continue;
                    var b = f.body;
                    float3 half = (float3)f.dims * .5f;
                    poses[f.poolSlot] = new Pose
                    {
                        stamp = stamp, index = capture, generation = f.poolGeneration, revision = f.colliderRevision,
                        ready = f.colliderEditVersion == f.editVersion && !f.needsColliderRebuild,
                        position = b.position, rotation = b.rotation, velocity = b.linearVelocity,
                        spin = b.angularVelocity.magnitude, sleeping = b.IsSleeping(),
                        half = half, center = (float3)f.gridOriginLocal + half
                    };
                }
                if (Stopwatch.GetTimestamp() >= deadline) return false;
            }
            if (!observing)
            {
                moving.Clear();
                observing = true;
            }
            while (observe < tracks.Length)
            {
                if (Stopwatch.GetTimestamp() >= deadline) return false;
                int count = math.min(PoseBatch, tracks.Length - observe);
                new ObserveJob
                {
                    poses = poses, tracks = tracks, moving = moving, work = work,
                    first = observe, count = count, stamp = stamp, now = Time.time
                }.Run();
                observe += count;
            }
            hadFragments = capture != 0;
            capture = observe = 0;
            observing = false;
            stamp++;
            return true;
        }

        void Avoid(NativeArray<AgentFrame> inputs, NativeArray<AgentDecision> output, long deadline)
        {
            // The default pool fits in one pass. Rotate windows for larger custom pools.
            if (nextObstacle >= moving.Length || moving.Length <= FragmentAvoidanceJob.MaxObstacles)
                nextObstacle = 0;
            int size = math.min(FragmentAvoidanceJob.MaxObstacles, moving.Length - nextObstacle);
            var obstacles = moving.AsArray().GetSubArray(nextObstacle, size);
            nextObstacle += size;
            int left = inputs.Length;
            while (left > 0 && Stopwatch.GetTimestamp() < deadline)
            {
                if (nextAgent >= inputs.Length) nextAgent = 0;
                int count = math.min(AgentBatch, math.min(inputs.Length - nextAgent, left));
                new FragmentAvoidanceJob
                {
                    inputs = inputs, output = output, field = nav.field, moving = obstacles,
                    first = nextAgent, count = count
                }.Run();
                nextAgent += count;
                left -= count;
            }
        }

        void UpdateColumns(VoxelStructuralIntegritySystem system, int slot)
        {
            var t = tracks[slot];
            t.queued = false;
            if (t.removing)
            {
                t.removing = !overlay.Remove(slot, ColumnBatch);
            }
            else if (t.settled && t.box >= 0)
            {
                var p = poses[slot];
                var active = system.ActiveFragments;
                // The pool can recycle or reorder objects between two slices.
                var f = p.index < active.Count ? active[p.index] : null;
                if (!f || f.poolSlot != slot || f.poolGeneration != t.generation || f.colliderRevision != t.revision)
                {
                    tracks[slot] = t;
                    return;
                }
                var collider = f.activeColliders[t.box];
                var box = new FragmentBox(t.position + math.rotate(t.rotation, (float3)collider.center),
                    t.rotation, (float3)collider.size * .5f);
                t.painted = true;
                if (overlay.AddBox(slot, box, ref t.offset, ColumnBatch, f.SolidCount <= SmashableLimit))
                {
                    t.offset = 0;
                    if (++t.box == f.ActiveColliderCount) t.box = -1;
                }
            }
            if (t.removing || (t.settled && t.box >= 0))
            {
                work.Enqueue(slot);
                t.queued = true;
            }
            tracks[slot] = t;
            RefreshPending = nav.DirtyCount != 0;
        }

        public void Dispose()
        {
            poses.Dispose();
            tracks.Dispose();
            moving.Dispose();
            work.Dispose();
            overlay.Dispose();
        }
    }
}
