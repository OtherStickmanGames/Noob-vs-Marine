using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

// Owns all native storage. Each call completes its jobs before edits or
// reservations may change. No worker thread is required on single-threaded WebGL.
public sealed class SurfaceNavigator : IDisposable
{
    public SurfaceField field;
    public RouteSearchJob job;
    // Native containers may not themselves be stored in a NativeArray.
    // Pass each team's buffers to jobs separately to retain Unity safety checks.
    struct TeamBuffers : IDisposable
    {
        public NativeArray<TransitionCache> cache;
        public NativeHashMap<int, int> traffic;
        public NavBody body;

        public TeamBuffers(int count)
        {
            cache = new NativeArray<TransitionCache>(count, Allocator.Persistent);
            traffic = new NativeHashMap<int, int>(2048, Allocator.Persistent);
            body = default;
        }

        public void Dispose()
        {
            cache.Dispose();
            traffic.Dispose();
        }
    }

    TeamBuffers one, two;
    NativeQueue<int> pending;
    NativeArray<byte> dirty;
    NativeArray<int> editedAt;
    NativeReference<RouteConnection> connection;
    public int DirtyCount => pending.Count;
    public RouteState State => job.state[0];
    public int Revision { get; private set; }

    public SurfaceNavigator(int width, int depth, int step, bool adaptive)
    {
        if (width < 1 || depth < 1 || step < 1) throw new ArgumentOutOfRangeException();
        int cols = (width - 1) / step + 1, rows = (depth - 1) / step + 1;
        int n = cols * rows;
        const Allocator a = Allocator.Persistent;
        field = new SurfaceField
        {
            width = width,
            depth = depth,
            step = step,
            adaptive = adaptive,
            columns = cols,
            rows = rows,
            solid = new NativeArray<ulong>(width * depth, a),
            fragments = new NativeArray<FragmentColumn>(width * depth, a),
            floors = new NativeArray<ulong>(n, a)
        };
        dirty = new NativeArray<byte>(n, a);
        editedAt = new NativeArray<int>(n, a);
        pending = new NativeQueue<int>(a);
        connection = new NativeReference<RouteConnection>(a);
        one = new TeamBuffers(n);
        two = new TeamBuffers(n);
        job = new RouteSearchJob
        {
            field = field,
            state = new NativeArray<RouteState>(1, a),
            expandedAt = new NativeArray<int>(n, a),
            visits = new NativeList<SearchVisit>(n, a),
            visited = new NativeHashMap<int, int>(n, a),
            heap = new NativeList<int>(2048, a),
            result = new NativeList<RoutePoint>(256, a),
            preferred = new NativeHashMap<int, byte>(256, a),
            trouble = new NativeHashMap<long, byte>(64, a)
        };
    }

    public void Sample(int first, int count)
    {
        if (count == 0) return;
        var sample = new SampleSurfacesJob
        {
            solid = field.solid,
            fragments = field.fragments,
            output = field.floors.GetSubArray(first, count),
            first = first,
            width = field.width, depth = field.depth, step = field.step,
            columns = field.columns, adaptive = field.adaptive
        };
#if UNITY_WEBGL && !UNITY_EDITOR
        sample.Run(count);
#else
        sample.Schedule(count, 64).Complete();
#endif
    }

    public void RemoveBlock(int x, int y, int z)
    {
        if ((uint)x >= field.width || (uint)z >= field.depth || (uint)y >= 63) return;
        int index = z * field.width + x;
        ulong old = field.solid[index];
        ulong updated = old & ~(1UL << y);
        if (old == updated) return;
        field.solid[index] = updated;
        MarkColumn(field, x, z, ++Revision, editedAt, dirty, pending);
    }

    internal static void MarkColumn(in SurfaceField field, int x, int z, int revision,
        NativeArray<int> editedAt, NativeArray<byte> dirty, NativeQueue<int> pending)
    {
        int2 c = field.NearestCell(new float3(x - .5f, 0, z + .5f));
        if (field.Inside(c)) editedAt[field.Index(c.x, c.y)] = revision;
        // Half-step sampling reads up to one fine step around each column.
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int2 p = c + new int2(dx, dz);
                if (!field.Inside(p)) continue;
                int col = field.Index(p.x, p.y);
                if (dirty[col] != 0) continue;
                dirty[col] = 1;
                pending.Enqueue(col);
            }
    }

    internal void ApplyFragments(FragmentColumnsJob update)
    {
        update.field = field;
        update.editedAt = editedAt;
        update.dirty = dirty;
        update.pending = pending;
        update.revision = Revision + 1;
        update.Run();
        if (update.cursor.Value.changed) Revision++;
    }

    public bool Changed(float3 from, float3 to, int since) =>
        RouteValidationJob.Changed(field, editedAt, from, to, since);

    public RouteConnection Validate(NativeArray<RoutePoint> route, float3 feet, NavBody body,
        int since, bool grounded, bool reconnect)
    {
        new RouteValidationJob
        {
            route = route, field = field, editedAt = editedAt, result = connection,
            feet = feet, body = body, since = since, revision = Revision,
            startReach = job.StartReach, grounded = grounded, reconnect = reconnect
        }.Run();
        return connection.Value;
    }

    public void Refresh(int count)
    {
        if (count <= 0 || pending.IsEmpty()) return;
        new RefreshSurfacesJob
        {
            count = count, pending = pending, dirty = dirty, field = field,
            firstCache = one.cache, secondCache = two.cache,
            expandedAt = job.expandedAt, generation = job.generation, state = job.state
        }.Run();
    }

    public void Reserve(int team, int id, int delta)
    {
        var counts = team == 0 ? one.traffic : two.traffic;
        counts.TryGetValue(id, out int n);
        if (n + delta <= 0) counts.Remove(id);
        else counts[id] = n + delta;
    }

    public int Load(int id)
    {
        one.traffic.TryGetValue(id, out int a);
        two.traffic.TryGetValue(id, out int b);
        return a + b;
    }

    public void Begin(RouteQuery query, int team, NativeArray<RoutePoint> previous = default)
    {
        ref var buffers = ref (team == 0 ? ref one : ref two);
        var b = buffers.body;
        var q = query.body;
        if (b.height != q.height || b.radius != q.radius || b.speed != q.speed ||
            b.gravity != q.gravity || b.jumpHeight != q.jumpHeight || b.step != q.step)
        {
            var cache = buffers.cache;
            if (b.speed > 0)
                for (int i = 0; i < cache.Length; i++) cache[i] = default;
            buffers.body = q;
        }
        job.cache = buffers.cache;
        job.traffic = buffers.traffic;
        job.preferred.Clear();
        if (previous.IsCreated)
            for (int i = 0; i < previous.Length; i++) job.preferred.TryAdd(previous[i].id, 1);
        job.query = query;
        job.extendedStart = false;
        job.state[0] = RouteState.Starting;
    }

    public RouteState Advance(int iterations)
    {
        if (!pending.IsEmpty())
            throw new InvalidOperationException("Refresh pending columns before advancing a search.");
        if (State == RouteState.Starting) job.generation++;
        job.iterations = iterations;
        job.Run();
        // An explosion can leave a tiny island of nodes on a steep slope. If
        // the reachable set is no bigger than the regular 5x5 start window,
        // retry once with a wider first step. Each candidate still needs a
        // complete walk, drop or jump test. Leave the retry to the next slice.
        if (State == RouteState.Unreachable && !job.extendedStart &&
            job.visits.Length <= 25 && field.GroundContact(job.query.start, job.query.body))
        {
            job.extendedStart = true;
            job.state[0] = RouteState.Starting;
            return RouteState.Running;
        }
        return State;
    }

    public void Dispose()
    {
        field.solid.Dispose();
        field.fragments.Dispose();
        field.floors.Dispose();
        pending.Dispose();
        connection.Dispose();
        dirty.Dispose();
        editedAt.Dispose();
        one.Dispose();
        two.Dispose();
        job.state.Dispose();
        job.expandedAt.Dispose();
        job.visits.Dispose();
        job.visited.Dispose();
        job.heap.Dispose();
        job.result.Dispose();
        job.preferred.Dispose();
        job.trouble.Dispose();
    }
}

[BurstCompile(CompileSynchronously = true)]
public struct RefreshSurfacesJob : IJob
{
    public int count, generation;
    public SurfaceField field;
    public NativeQueue<int> pending;
    public NativeArray<byte> dirty;
    public NativeArray<TransitionCache> firstCache, secondCache;
    [ReadOnly] public NativeArray<int> expandedAt;
    public NativeArray<RouteState> state;

    public void Execute()
    {
        // Neighbourhoods overlap. Invalidate them in one writer before resuming A*.
        while (count-- > 0 && pending.TryDequeue(out int col))
        {
            dirty[col] = 0;
            field.floors[col] = field.Sample(col);
            int2 c = field.Cell(col);
            for (int z = -2; z <= 2; z++)
                for (int x = -2; x <= 2; x++)
                {
                    int2 p = c + new int2(x, z);
                    if (!field.Inside(p)) continue;
                    int i = field.Index(p.x, p.y);
                    if (expandedAt[i] == generation && state[0] == RouteState.Running)
                        state[0] = RouteState.Starting;
                    firstCache[i] = default;
                    secondCache[i] = default;
                }
        }
    }
}
