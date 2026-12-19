using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

public struct RouteConnection
{
    public int length;
    public Passage arrival;
}

[BurstCompile(CompileSynchronously = true)]
public struct RouteValidationJob : IJob
{
    [ReadOnly] public SurfaceField field;
    [ReadOnly] public NativeArray<int> editedAt;
    [ReadOnly] public NativeArray<RoutePoint> route;
    public NativeReference<RouteConnection> result;
    public int since, revision;
    public NavBody body;
    public float3 feet;
    public float startReach;
    public bool grounded, reconnect;

    public static bool Changed(SurfaceField field, NativeArray<int> editedAt, float3 from, float3 to, int since)
    {
        int2 a = field.NearestCell(from), b = field.NearestCell(to);
        int2 lo = math.max(0, math.min(a, b) - 1);
        int2 hi = math.min(new int2(field.columns - 1, field.rows - 1), math.max(a, b) + 1);
        for (int z = lo.y; z <= hi.y; z++)
            for (int x = lo.x; x <= hi.x; x++)
                if (editedAt[field.Index(x, z)] > since) return true;
        return false;
    }

    public void Execute()
    {
        result.Value = default;
        int first = route.Length - 1;
        if (first < 0) return;
        Passage arrival = route[first].arrival;
        if (reconnect)
        {
            // A search can span several frames. Skip only a walkable prefix
            // that the agent has already passed, never a jump or a drop.
            while (first > 0 && route[first].arrival == Passage.Walk && route[first - 1].arrival == Passage.Walk &&
                   math.distancesq(feet, route[first - 1].position) < math.distancesq(feet, route[first].position) &&
                   field.Walk(feet, route[first - 1].position, body))
                first--;
            if (math.distance(feet.xz, route[first].position.xz) > startReach + .45f) return;
            arrival = field.Transition(feet, route[first].position, body);
            if (arrival == Passage.Blocked) return;
        }
        if (revision != since)
        {
            for (int i = reconnect ? first - 1 : first; i >= 0; i--)
            {
                var point = route[i];
                float3 from = i == first ? feet : route[i + 1].position;
                if (!Changed(field, editedAt, from, point.position, since)) continue;
                if (i == first && !grounded)
                {
                    if (!field.Supported(point.position)) return;
                }
                else if (field.Transition(from, point.position, body) != point.arrival) return;
            }
        }
        result.Value = new RouteConnection { length = first + 1, arrival = arrival };
    }
}
