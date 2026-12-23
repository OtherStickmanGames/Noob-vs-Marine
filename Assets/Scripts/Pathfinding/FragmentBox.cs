using Unity.Mathematics;

// One physical box in a settled fragment's compound collider. Columns use world X,Z.
public readonly struct FragmentBox
{
    public readonly int2 min, max;
    readonly float3 center, half;
    readonly float3x3 worldToLocal;
    readonly float3 inverseY;
    readonly bool3 parallel;

    public FragmentBox(float3 worldCenter, quaternion rotation, float3 halfSize)
    {
        center = worldCenter;
        half = halfSize;
        var axes = new float3x3(rotation);
        float2 extent = math.abs(axes.c0.xz) * half.x + math.abs(axes.c1.xz) * half.y
            + math.abs(axes.c2.xz) * half.z;
        min = (int2)math.floor(center.xz - extent + .0001f);
        max = (int2)math.ceil(center.xz + extent - .0001f) - 1;
        worldToLocal = math.transpose(axes);
        parallel = math.abs(worldToLocal.c1) < 1e-6f;
        inverseY = math.rcp(math.select(worldToLocal.c1, new float3(1), parallel));
    }

    public void Sample(int x, int z, out ulong solid, out ulong support)
    {
        float2 d = new float2(x + .5f, z + .5f) - center.xz;
        float3 origin = worldToLocal.c0 * d.x + worldToLocal.c2 * d.y;
        solid = Intersect(origin, out support);
        if (solid != 0) return;

        // Catch narrow diagonal obstacles between column centres. A corner hit
        // can block movement, but cannot provide footing under the centre.
        float3 a = (worldToLocal.c0 + worldToLocal.c2) * .25f;
        float3 b = (worldToLocal.c0 - worldToLocal.c2) * .25f;
        solid = Intersect(origin + a, out _) | Intersect(origin - a, out _)
            | Intersect(origin + b, out _) | Intersect(origin - b, out _);
    }

    // Intersect a world-vertical line with the three local slabs. The limiting
    // upper slab determines which face the character would actually stand on.
    ulong Intersect(float3 origin, out ulong support)
    {
        support = 0;
        if (math.any(parallel & (math.abs(origin) > half + .0001f))) return 0;
        float3 a = (-half - origin) * inverseY;
        float3 b = (half - origin) * inverseY;
        float3 near = math.select(math.min(a, b), new float3(float.MinValue), parallel);
        float3 far = math.select(math.max(a, b), new float3(float.MaxValue), parallel);
        float exit = math.cmin(far);
        float bottom = center.y + math.cmax(near);
        float top = center.y + exit;
        if (top <= bottom + .0001f || top <= 0 || bottom >= 63) return 0;

        // The controller's slope limit is 45 degrees. Quantise walkable tops
        // like PathfinderAgent.Feet so a fractional height doesn't block itself.
        float normalY = math.cmax(math.select(float3.zero, math.abs(worldToLocal.c1), far == exit));
        bool walkable = normalY >= .7071067f;
        int level = walkable ? (int)math.round(top) : (int)math.ceil(top);
        int first = math.max(0, (int)math.floor(bottom + .0001f));
        int end = math.min(63, math.max(first + 1, level));
        if (walkable && level > first && level <= 63 && top < 63.5f)
            support = 1UL << (level - 1);
        return SurfaceField.Range(first, end);
    }
}
