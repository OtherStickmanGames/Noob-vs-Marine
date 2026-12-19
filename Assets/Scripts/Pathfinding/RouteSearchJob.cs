using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

public struct RouteQuery
{
    public float3 start, target;
    public float range;
    public NavBody body;
    public RouteCosts costs;
    public int side;
    public long avoid;
}

public struct SearchVisit
{
    public float cost, priority;
    public int id, parent, heapIndex;
    public Passage arrival;
}

public enum RouteState { Starting, Running, Found, Unreachable }

// Each direction uses three bits. Cache the four level pairs for ground / bridge.
// Further layers are always evaluated directly, never aliased to another height.
public struct TransitionCache
{
    ulong ground, up, down, upper;

    public Passage Get(int pair, int shift)
    {
        ulong bits = pair == 0 ? ground : pair == 1 ? up : pair == 2 ? down : upper;
        return (Passage)((bits >> shift) & 7UL);
    }

    public void Set(int pair, int shift, Passage move)
    {
        ulong bits = (ulong)move << shift;
        if (pair == 0) ground |= bits;
        else if (pair == 1) up |= bits;
        else if (pair == 2) down |= bits;
        else upper |= bits;
    }
}

[BurstCompile(CompileSynchronously = true)]
public struct RouteSearchJob : IJob
{
    public SurfaceField field;
    public RouteQuery query;
    public int iterations;
    public bool extendedStart;
    public float StartReach => field.step * (extendedStart ? 4.25f : 2.85f);
    // Generation stamps avoid clearing a map-sized array for each search.
    public int generation;
    public NativeArray<int> expandedAt;
    public NativeArray<RouteState> state;
    public NativeArray<TransitionCache> cache;
    public NativeList<SearchVisit> visits;
    public NativeHashMap<int, int> visited;
    public NativeList<int> heap;
    public NativeList<RoutePoint> result;
    [ReadOnly] public NativeHashMap<int, int> traffic;
    [ReadOnly] public NativeHashMap<int, byte> preferred;
    [ReadOnly] public NativeHashMap<long, byte> trouble;

    public static long Edge(int from, int to) => ((long)from << 32) | (uint)to;

    public static int2 Direction(int i)
    {
        int n = i & 7;
        int dx = n == 0 || n == 4 ? 0 : n < 4 ? 1 : -1;
        int dz = n == 2 || n == 6 ? 0 : n < 2 || n == 7 ? 1 : -1;
        return new int2(dx, dz) * (1 + (i >> 3));
    }

    public void Execute()
    {
        if (state[0] == RouteState.Starting)
        {
            visits.Clear();
            heap.Clear();
            result.Clear();
            visited.Clear();
            state[0] = RouteState.Running;
            Seed();
        }

        for (int i = 0; i < iterations; i++)
        {
            if (heap.Length == 0) { state[0] = RouteState.Unreachable; return; }
            int index = Pop();
            var node = visits[index];
            float3 pos = field.Position(node.id);
            if (math.distancesq(pos, query.target) <= query.range * query.range &&
                field.Visible(pos + new float3(0, query.body.height * .78f, 0), query.target + new float3(0, 1.4f, 0)))
            {
                do
                {
                    node = visits[index];
                    result.Add(new RoutePoint { id = node.id, position = field.Position(node.id), arrival = node.arrival });
                    index = node.parent;
                } while (index >= 0);
                state[0] = RouteState.Found;
                return;
            }
            Expand(index, node, pos);
        }
    }

    // Virtual start connects only to reachable surfaces. Never snap through a wall
    // or onto the deck directly above an agent.
    void Seed()
    {
        int2 center = field.NearestCell(query.start);
        if (field.Inside(center)) expandedAt[field.Index(center.x, center.y)] = generation;
        int radius = extendedStart ? 4 : 2;
        for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
            {
                int2 c = center + new int2(x, z);
                if (!field.Inside(c)) continue;
                int col = field.Index(c.x, c.y);
                // The extended first segment can cross beyond the usual edge-cache
                // neighbourhood. Reconsider it when an intervening column changes.
                if (extendedStart) expandedAt[col] = generation;
                ulong mask = field.floors[col];
                while (mask != 0)
                {
                    int id = col * 64 + math.tzcnt(mask);
                    mask &= mask - 1;
                    float3 p = field.Position(id);
                    if (math.distance(query.start.xz, p.xz) > StartReach) continue;
                    if (query.avoid != 0 && id == (int)query.avoid &&
                        (query.avoid < 0 || math.distance(query.start, field.Position((int)(query.avoid >> 32))) < field.step)) continue;
                    var move = field.Transition(query.start, p, query.body);
                    if (move == Passage.Blocked) continue;
                    Relax(id, -1, move, Cost(query.start, p, move, id), p);
                }
            }
    }

    void Expand(int parent, SearchVisit node, float3 pos)
    {
        int col = node.id >> 6;
        expandedAt[col] = generation;
        int2 here = field.Cell(col);
        var packed = cache[col];
        int sourceLevel = math.countbits(field.floors[col] & ((1UL << (node.id & 63)) - 1));
        for (int i = 0; i < 16; i++)
        {
            int2 c = here + Direction(i);
            if (!field.Inside(c)) continue;
            int other = field.Index(c.x, c.y);
            ulong mask = field.floors[other];
            int level = -1;
            while (mask != 0)
            {
                int id = other * 64 + math.tzcnt(mask);
                mask &= mask - 1;
                level++;
                bool useCache = sourceLevel < 2 && level < 2;
                int pair = sourceLevel * 2 + level;
                long key = Edge(node.id, id);
                if (key == query.avoid || (visited.TryGetValue(id, out int known) && visits[known].heapIndex < 0)) continue;
                int shift = i * 3;
                Passage move = useCache ? packed.Get(pair, shift) : Passage.Unknown;
                if (move == Passage.Blocked) continue;
                float3 p = field.Position(id);
                if (move == Passage.Unknown)
                {
                    move = field.Transition(pos, p, query.body);
                    if (useCache) packed.Set(pair, shift, move);
                    if (move == Passage.Blocked) continue;
                }
                float cost = Cost(pos, p, move, id);
                if (trouble.ContainsKey(key)) cost += query.costs.trouble;
                Relax(id, parent, move, node.cost + cost, p);
            }
        }
        cache[col] = packed;
    }

    float Cost(float3 a, float3 b, Passage move, int id)
    {
        var c = query.costs;
        float cost = math.distance(a, b) + math.max(0, b.y - a.y) * c.climb + math.max(0, a.y - b.y) * c.fall;
        if (move == Passage.Jump) cost += c.jump;
        traffic.TryGetValue(id, out int load);
        float bias = load * c.crowd;
        if (query.side != 0)
        {
            float2 forward = math.normalizesafe(query.target.xz - query.start.xz);
            float lateral = math.dot(new float2(-forward.y, forward.x), b.xz - query.start.xz);
            bias += .65f * math.saturate(1 - query.side * lateral / 32f);
        }
        if (preferred.ContainsKey(id)) bias *= 1 - c.continuity;
        // Every preference multiplier is in [1, 1 + detour]. With the distance
        // lower bound this caps the base cost relative to the least costly valid route.
        return cost * (1 + math.saturate(bias) * c.detour);
    }

    void Relax(int id, int parent, Passage move, float g, float3 p)
    {
        int slot;
        if (visited.TryGetValue(id, out int index))
        {
            var old = visits[index];
            if (old.heapIndex < 0 || old.cost <= g) return;
            slot = old.heapIndex;
        }
        else
        {
            index = visits.Length;
            visited.Add(id, index);
            visits.Add(default);
            slot = heap.Length;
            heap.Add(index);
        }
        float f = g + math.max(0, math.distance(p, query.target) - query.range);
        visits[index] = new SearchVisit { id = id, parent = parent, arrival = move, cost = g, priority = f, heapIndex = slot };
        while (slot > 0)
        {
            int up = (slot - 1) / 2;
            if (visits[heap[up]].priority <= f) break;
            Place(slot, heap[up]);
            slot = up;
        }
        Place(slot, index);
    }

    void Place(int slot, int index)
    {
        heap[slot] = index;
        var node = visits[index];
        node.heapIndex = slot;
        visits[index] = node;
    }

    int Pop()
    {
        int index = heap[0];
        var node = visits[index];
        node.heapIndex = -1;
        visits[index] = node;
        int count = heap.Length - 1;
        int last = heap[count];
        heap.RemoveAt(count);
        if (count == 0) return index;
        int slot = 0;
        while (slot * 2 + 1 < count)
        {
            int next = slot * 2 + 1;
            if (next + 1 < count && visits[heap[next + 1]].priority < visits[heap[next]].priority) next++;
            if (visits[last].priority <= visits[heap[next]].priority) break;
            Place(slot, heap[next]);
            slot = next;
        }
        Place(slot, last);
        return index;
    }
}
