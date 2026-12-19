using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;


[BurstCompile(CompileSynchronously = true)]
public struct BotSpawnPoints : IJob
{
    public const float Radius = 18f;

    [ReadOnly] public SurfaceField field;
    [ReadOnly] public NativeArray<float3> occupied;
    public NativeReference<float3> result;
    public NavBody body;
    public float3 centre;
    public float2 offset;

    public void Execute()
    {
        result.Value = TryFind(field, body, centre, offset, occupied, out var spawn)
            ? spawn : new float3(float.NaN);
    }

    // Keep the original drop height and radius. Prefer the available landing
    // closest to the random offset. The centre is reserved for the player.
    public static bool TryFind(SurfaceField field, NavBody body, float3 centre, float2 offset,
        NativeArray<float3> occupied, out float3 spawn)
    {
        spawn = default;
        float best = float.PositiveInfinity;
        float spacing = math.max(2, body.radius * 2 + .5f);
        int2 origin = field.NearestCell(centre);
        int extent = (int)math.ceil(Radius / field.step);
        for (int z = -extent; z <= extent; z++)
            for (int x = -extent; x <= extent; x++)
            {
                int2 c = origin + new int2(x, z);
                if (!field.Inside(c)) continue;
                int col = field.Index(c.x, c.y);
                ulong floors = field.floors[col];
                if (floors == 0) continue;
                float3 landing = field.Position(col * 64 + 63 - math.lzcnt(floors));
                if (landing.y >= centre.y || !field.Supported(landing)) continue;
                var drop = body;
                drop.height += centre.y - landing.y;
                if (!field.Clear(landing, drop)) continue;
                // Additional positions on open ground also work with a coarse grid.
                for (int i = 0; i < 5; i++)
                {
                    float3 p = landing;
                    if (i > 0)
                    {
                        int2 d = RouteSearchJob.Direction((i - 1) * 2);
                        p.xz += (float2)d * spacing;
                    }
                    float2 delta = p.xz - centre.xz;
                    float score = math.distancesq(delta, offset);
                    if (score >= best || math.lengthsq(delta) > Radius * Radius ||
                        math.lengthsq(delta) < spacing * spacing) continue;
                    if (i > 0 && (!field.Clear(p, drop) || !field.Walk(landing, p, body))) continue;
                    bool taken = false;
                    for (int k = 0; k < occupied.Length; k++)
                    {
                        float3 other = occupied[k];
                        if (math.distancesq(p.xz, other.xz) >= spacing * spacing) continue;
                        taken = true;
                        break;
                    }
                    if (taken) continue;
                    best = score;
                    spawn = new float3(p.x, centre.y, p.z);
                }
            }
        return math.isfinite(best);
    }
}
