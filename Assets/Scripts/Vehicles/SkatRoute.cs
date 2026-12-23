using Legacy.Voxel;
using Stopwatch = System.Diagnostics.Stopwatch;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    internal sealed partial class SkatRoute
    {
        static readonly ProfilerMarker AllocateMarker = new("Skat.Route.Allocate");
        static readonly ProfilerMarker StartMarker = new("Skat.Route.Start");
        static readonly ProfilerMarker AcceptMarker = new("Skat.Route.AcceptPath");
        static readonly ProfilerMarker RefineMarker = new("Skat.Route.BeginRefinement");
        static readonly ProfilerMarker LandingMarker = new("Skat.Route.DropOff");
        static readonly ProfilerMarker LaneMarker = new("Skat.Route.LaneClear");
        static readonly ProfilerMarker RevalidateMarker = new("Skat.Route.Revalidate");

        static readonly Vector3 Margin = Vector3.one * 4;
        Search search;
        SurfaceNavigator source;
        int revision;
        bool queued, ready;
        internal bool ClearSmall;
        internal Vector3 StartForward;
        public bool AlignedStart => search.entryHeading != Wide && IsPassage(1);
        public int Count => Searching || !search.path.IsCreated ? 0 : search.path.Length;
        // The job emitted the path from the goal back to the start.
        Link At(int i) => search.path[search.path.Length - 1 - i];
        public Vector3 this[int i] => At(i).point;
        public bool Searching { get; private set; }
        public bool Exhausted { get; private set; }
        public int ReachedZone { get; private set; }

        // All drivers read the same live columns. Schedule their limited slices
        // together and release the read locks before any subsequent terrain edit.
        internal sealed class Batch
        {
            static readonly ProfilerMarker Marker = new("Skat.RouteBatch");
            static readonly ProfilerMarker BakeMarker = new("Skat.Route.BakeHull");
            static readonly ProfilerMarker RunMarker = new("Skat.Route.RunSingle");
            static readonly ProfilerMarker ScheduleMarker = new("Skat.Route.Schedule");
            static readonly ProfilerMarker CompleteMarker = new("Skat.Route.Complete");
            const double TargetMs = .65;
            const int Slice = 200;
            readonly int[] parallelWork = new int[SkatFleet.MaxVehicles + 1];
            public double LastMilliseconds { get; private set; }
            readonly SkatRoute[] requests = new SkatRoute[SkatFleet.MaxVehicles];
            int count;
            NativeArray<ulong> shapes;
            // Lane and landing checks are short synchronous Burst jobs. A single
            // result slot is reused on the main thread outside the search jobs.
            NativeReference<int> scratch;
            internal NativeReference<int> Scratch
            {
                get
                {
                    if (!scratch.IsCreated) scratch = new NativeReference<int>(Allocator.Persistent);
                    return scratch;
                }
            }
            internal NativeArray<ulong> Shapes
            {
                get
                {
                    if (shapes.IsCreated) return shapes;
                    using var sample = BakeMarker.Auto();
                    shapes = new NativeArray<ulong>(96, Allocator.Persistent);
                    new BakeHull { masks = shapes }.Schedule(shapes.Length, 4).Complete();
                    return shapes;
                }
            }

            internal void Add(SkatRoute r)
            {
                if (r.queued) return;
                for (int i = 0; i < count; i++)
                    if (requests[i] == r) { r.queued = true; return; }
                if (count == requests.Length) return;
                r.queued = true;
                requests[count++] = r;
            }

            public void Flush()
            {
                if (count == 0) return;
                using var sample = Marker.Auto();
                long start = Stopwatch.GetTimestamp();
                bool busy = FrameBudget.LeftMs < TargetMs;
                int limit = math.min(480, 1200 / count);
                int available = parallelWork[count];
                if (available == 0) available = limit;
                if (busy) available = math.min(available, 480 / count);
                JobHandle pending = default;
                bool scheduled = false;
                try
                {
                    using var dispatch = (count == 1 ? RunMarker : ScheduleMarker).Auto();
                    var nav = Pathfinder.Single ? Pathfinder.Single.Navigator : null;
                    for (int i = 0; i < count; i++)
                    {
                        var r = requests[i];
                        if (!r.queued || !r.Searching || !ReferenceEquals(r.source, nav)) continue;
                        r.search.slice++;
                        if (count == 1)
                        {
                            // No parallelism to exploit. Check the clock between
                            // short Burst runs and reserve time for the last one.
                            r.search.budget = Slice;
                            for (int j = 0; j < 7; j++)
                            {
                                r.search.Run();
                                if (busy || r.search.heap.Length == 0 ||
                                    (Stopwatch.GetTimestamp() - start) * FrameBudget.MsPerTick >= TargetMs * .5) break;
                            }
                        }
                        else
                        {
                            r.search.budget = available;
                            var job = r.search.Schedule();
                            pending = scheduled ? JobHandle.CombineDependencies(pending, job) : job;
                            scheduled = true;
                        }
                        r.ready = true;
                    }
                }
                finally
                {
                    using (CompleteMarker.Auto())
                        pending.Complete();
                    for (int i = 0; i < count; i++)
                    {
                        requests[i].queued = false;
                        requests[i] = null;
                    }
                    LastMilliseconds = (Stopwatch.GetTimestamp() - start) * FrameBudget.MsPerTick;
                    if (scheduled && !busy)
                    {
                        if (LastMilliseconds > TargetMs * .75) parallelWork[count] = math.max(48, available * 3 / 4);
                        else if (LastMilliseconds < TargetMs * .45) parallelWork[count] = math.min(limit, available + 12);
                    }
                    count = 0;
                }
            }

            public void Dispose()
            {
                if (shapes.IsCreated) shapes.Dispose();
                if (scratch.IsCreated) scratch.Dispose();
            }
        }

        void Allocate()
        {
            if (search.visits.IsCreated) return;
            using var sample = AllocateMarker.Auto();
            const Allocator a = Allocator.Persistent;
            search.visits = new NativeList<Visit>(MaxVisits, a);
            search.heap = new NativeList<int>(MaxVisits, a);
            search.best = new NativeHashMap<int4, float>(MaxVisits, a);
            search.profiles = new NativeArray<ProfileSample>(1024, a);
            search.path = new NativeList<Link>(128, a);
            search.result = new NativeReference<int>(a);
        }

        public void Dispose()
        {
            Reset();
            if (!search.visits.IsCreated) return;
            search.visits.Dispose();
            search.heap.Dispose();
            search.best.Dispose();
            search.profiles.Dispose();
            search.path.Dispose();
            search.result.Dispose();
            search = default;
        }

        public void Reset()
        {
            Searching = ready = queued = Exhausted = false;
            if (search.path.IsCreated) search.path.Clear();
            source = null;
            search.damaged = default;
            search.avoid = default;
        }

        void ClearQueue()
        {
            search.visits.Clear();
            search.heap.Clear();
            search.best.Clear();
            search.path.Clear();
        }

        public void Begin(SurfaceNavigator nav, Vector3 position, Vector3 destination, Vector3 obstacle)
            => Start(nav, position, destination, obstacle, null);

        public void BeginRecovery(SurfaceNavigator nav, Vector3 position, SkatOrders orders, Vector3 obstacle)
            => Start(nav, position, default, obstacle, orders);

        public void BeginDispatch(SurfaceNavigator nav, Vector3 position, SkatOrders orders)
            => Start(nav, position, default, Vector3.zero, orders, true);

        void Start(SurfaceNavigator nav, Vector3 position, Vector3 destination, Vector3 obstacle,
            SkatOrders alternatives, bool pickup = false)
        {
            using var sample = StartMarker.Auto();
            Reset();
            var batch = SkatFleet.Routes;
            if (batch == null) return;
            Allocate();
            ClearQueue();
            source = nav;
            revision = nav.Revision;
            search.road = new Road(nav.field, ClearSmall, batch.Shapes);
            search.departure = position - Vector3.up * SkatMotor.Clearance;
            search.avoid = obstacle;
            search.recovery = alternatives != null;
            search.refining = false;
            search.pickup = pickup;
            search.entryHeading = Wide;
            search.goals.Clear();
            int3 p = (int3)math.round(search.departure);
            if (!search.road.Profile(p.x, p.z, ref p.y))
            {
                // Pedestrian footing directly under the centre is not required
                // for a hovercraft already aligned on a sloping strip.
                if (!TryAlignedStart(destination, ref p))
                {
                    if (!nav.field.Supported(p)) return;
                    search.damaged = p;
                }
            }
            if (alternatives == null)
            {
                if (!HasDropOff(nav.field, new Vector3Int(p.x, p.y, p.z), destination, ClearSmall)) return;
                search.goals.Add(destination);
            }
            else
            {
                search.goals.Add(alternatives.RecoveryHome);
                foreach (var zone in alternatives.RecoveryZones) search.goals.Add(zone);
            }
            search.start = new int4(2 * p.x, p.y, 2 * p.z, Wide);
            if (search.entryHeading != Wide) search.start.xz = Half(search.departure);
            Searching = true;
        }

        bool TryAlignedStart(Vector3 destination, ref int3 p)
        {
            // A standalone query assumes a straight departure towards its
            // destination. Drivers supply the actual hull direction.
            float2 axis = StartForward == Vector3.zero
                ? ((float3)destination).xz - search.departure.xz : ((float3)StartForward).xz;
            int h = ((int)math.round(math.atan2(axis.y, axis.x) * (4 / math.PI))) & 7;
            var dir = math.normalize((float2)Dir(h));
            var half = Half(search.departure);
            if (math.dot(dir, math.normalizesafe(axis)) < .999f ||
                math.abs(math.dot(new float2(-dir.y, dir.x), search.departure.xz - .5f * (float2)half)) > .08f)
                return false;
            int level = p.y;
            if (!search.road.StepMask(half, h, ref level)) return false;
            p.y = level;
            search.entryHeading = h;
            return true;
        }

        public void Advance(SurfaceNavigator nav)
        {
            if (!Searching || queued) return;
            if (source != nav) { Reset(); return; }
            if (ready)
            {
                ready = false;
                if (search.path.Length > 0)
                {
                    using var sample = AcceptMarker.Auto();
                    Searching = false;
                    ReachedZone = search.result.Value;
                    if (Count > 1 && !IsPassage(1))
                    {
                        var first = At(0);
                        first.point = search.departure;
                        search.path[Count - 1] = first;
                    }
                    if (!Valid(nav, 1)) Reset();
                    return;
                }
                if (search.heap.Length == 0)
                {
                    if (search.refining)
                    {
                        Searching = false;
                        // Hitting the node cap or excluding temporary traffic
                        // does not prove that the craft has no other way out.
                        Exhausted = search.visits.Length < MaxVisits && math.all(search.avoid == 0);
                        return;
                    }
                    using var refine = RefineMarker.Auto();
                    ClearQueue();
                    search.refining = true;
                }
            }
            SkatFleet.Routes?.Add(this);
        }

        public bool TightTurn(int i)
        {
            if (i <= 0 || i + 1 >= Count) return false;
            var a = this[i] - this[i - 1];
            var b = this[i + 1] - this[i];
            return (a.sqrMagnitude < 5 || b.sqrMagnitude < 5) && Mathf.Abs(a.x * b.z - a.z * b.x) > .1f;
        }

        [BurstCompile]
        struct Landing : IJob
        {
            [ReadOnly] public Road road;
            public float3 goal;
            public int2 start;
            public NativeReference<int> result;
            public void Execute()
            {
                int3 centre = (int3)math.round(goal);
                for (int pass = 0; pass < 2; pass++)
                {
                    int step = pass == 0 ? 3 : 1, r = pass == 0 ? 3 : 4;
                    int2 origin = pass == 0 ? start + 3 * (int2)math.round((goal.xz - start) / 3f) : centre.xz;
                    for (int x = origin.x - r; x <= origin.x + r; x += step)
                    for (int z = origin.y - r; z <= origin.y + r; z += step)
                    {
                        int y = centre.y;
                        if (math.distancesq(new float2(x, z), goal.xz) <= 16 && road.Profile(x, z, ref y) &&
                            math.distancesq(new float3(x, y, z), goal) <= 16)
                        {
                            result.Value = 1;
                            return;
                        }
                    }
                }
                result.Value = 0;
            }
        }

        internal static bool HasDropOff(SurfaceField field, Vector3Int start, Vector3 goal, bool armed = false)
        {
            using var sample = LandingMarker.Auto();
            var result = SkatFleet.Routes.Scratch;
            new Landing { road = new Road(field, armed, SkatFleet.Routes.Shapes), goal = goal,
                start = new int2(start.x, start.z), result = result }.Run();
            return result.Value != 0;
        }

        [BurstCompile]
        struct LaneProbe : IJob
        {
            [ReadOnly] public Road road;
            public float3 a, b;
            public int3 damaged;
            public NativeReference<int> result;
            public void Execute() => result.Value = road.Lane(a, b, damaged, out int y) ? y : -1;
        }

        internal static bool LaneClear(SurfaceField field, Vector3 a, Vector3 b, out int y, SkatRoute route = null)
        {
            using var sample = LaneMarker.Auto();
            var batch = SkatFleet.Routes;
            var result = batch.Scratch;
            new LaneProbe
            {
                road = new Road(field, route != null && route.ClearSmall, batch.Shapes),
                a = a, b = b, damaged = route == null ? default : route.search.damaged, result = result
            }.Run();
            y = result.Value;
            return y >= 0;
        }

        public bool Clear(SurfaceField field, Vector3 start, Vector3 end, bool following = false) =>
            Away(start, end, search.avoid, following ? 7 : 8.5f) &&
            LaneClear(field, start, end, out int y, this) && Mathf.Abs(y - end.y) <= 1;

        public bool Valid(SurfaceNavigator nav, int next)
        {
            if (revision == nav.Revision) return true;
            using var sample = RevalidateMarker.Auto();
            for (int i = Mathf.Max(1, next); i < Count; i++)
            {
                var a = this[i - 1];
                var b = this[i];
                if (nav.Changed(Vector3.Min(a, b) - Margin, Vector3.Max(a, b) + Margin, revision) &&
                    !(IsPassage(i) ? PassageClear(nav.field, i) : Clear(nav.field, a, b))) return false;
            }
            revision = nav.Revision;
            return true;
        }
    }
}
