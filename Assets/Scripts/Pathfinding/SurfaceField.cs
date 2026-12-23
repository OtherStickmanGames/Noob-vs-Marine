using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

// A bit per solid voxel. GenerateChunkMeshJob places block (x,y,z) at [x-1,x] on X.
// The current maps are 50 blocks tall. Bit 63 is reserved for a surface above block 62.
public struct SurfaceField
{
    public NativeArray<ulong> solid;
    public NativeArray<FragmentColumn> fragments;
    public NativeArray<ulong> floors;
    public int width, depth, columns, rows, step;
    public bool adaptive;

    public int Index(int x, int z) => z * columns + x;
    public int2 Cell(int column) => new int2(column % columns, column / columns);
    public int2 NearestCell(float3 pos) => (int2)math.round(pos.xz / step);
    public bool Inside(int2 c) => c.x >= 0 && c.y >= 0 && c.x < columns && c.y < rows;
    public float3 Position(int id)
    {
        int2 p = Cell(id >> 6) * step;
        return new float3(p.x, id & 63, p.y);
    }

    public ulong Blocks(int x, int z)
    {
        int bx = x + 1;
        if ((uint)bx >= width || (uint)z >= depth) return ulong.MaxValue;
        int index = z * width + bx;
        return solid[index] | fragments[index].solid;
    }

    // A steep face or a corner touching the column can obstruct without supporting feet.
    ulong Supports(int x, int z)
    {
        int bx = x + 1;
        if ((uint)bx >= width || (uint)z >= depth) return 0;
        int index = z * width + bx;
        return solid[index] | fragments[index].support;
    }

    public static ulong Range(int from, int to)
    {
        if (to <= 0 || from >= 64 || to <= from) return 0;
        ulong belowTop = to >= 64 ? ulong.MaxValue : (1UL << to) - 1;
        return belowTop & (ulong.MaxValue << math.max(0, from));
    }

    public ulong Sample(int column)
    {
        int2 c = Cell(column);
        int2 p = c * step;
        if (p.x < 1 || p.y < 1 || p.x >= width - 1 || p.y >= depth) return 0;
        ulong center = Blocks(p.x, p.y);
        // Retain half-step samples at ledges, entrances, thin obstacles and stacked floors.
        if (adaptive && ((c.x | c.y) & 1) != 0 && (center & (center + 1)) == 0)
        {
            bool flat = true;
            for (int z = -step; flat && z <= step; z++)
                for (int x = -step; x <= step; x++)
                    if (Blocks(p.x + x, p.y + z) != center) { flat = false; break; }
            if (flat) return 0;
        }
        ulong body = center | Blocks(p.x - 1, p.y) | Blocks(p.x, p.y - 1) | Blocks(p.x - 1, p.y - 1);
        return (Supports(p.x, p.y) << 1) & ~(body | (body >> 1));
    }

    bool Occluded(int3 p) =>
        p.y < 0 || (p.y < 64 && (Blocks(p.x, p.z) & (1UL << p.y)) != 0);

    public bool Visible(float3 from, float3 to)
    {
        // Traverse each voxel intersected by the segment, including thin diagonal walls.
        int3 p = (int3)math.floor(from);
        int3 end = (int3)math.floor(to);
        float3 delta = to - from;
        int3 dir = (int3)math.sign(delta);
        float3 perCell = 1f / math.max(math.abs(delta), 1e-8f);
        float3 next = math.select(from - p, (float3)p + 1f - from, delta > 0) * perCell;
        next = math.select(next, new float3(float.MaxValue), dir == 0);
        int limit = math.csum(math.abs(end - p)) + 1;
        for (int i = 0; i < limit; i++)
        {
            if (Occluded(p)) return false;
            if (math.all(p == end)) return true;
            float3 t = math.select(next, new float3(float.MaxValue), p == end);
            // At an edge or corner both traversal directions must visit the same
            // touching cells. Taking only X first lets one side see through a corner.
            bool3 cross = t <= math.cmin(t) + 1e-6f;
            int3 deltaCell = math.select(int3.zero, dir, cross);
            if (math.csum(math.abs(deltaCell)) > 1)
            {
                int3 across = p + deltaCell;
                for (int axis = 0; axis < 3; axis++)
                {
                    if (!cross[axis]) continue;
                    int3 offset = int3.zero;
                    offset[axis] = dir[axis];
                    if (Occluded(p + offset) || Occluded(across - offset)) return false;
                }
            }
            p += deltaCell;
            next = math.select(next, next + perCell, cross);
        }
        return false;
    }

    public bool Supported(float3 p)
    {
        int y = (int)math.round(p.y) - 1;
        return (uint)y < 63 && (Supports((int)math.floor(p.x), (int)math.floor(p.z)) & (1UL << y)) != 0;
    }

    // The actual controller can be grounded at a seam with the supporting block
    // just to one side of its centre. Endpoints still require centre support.
    public bool GroundContact(float3 p, NavBody body)
    {
        if (Supported(p)) return true;
        int y = (int)math.round(p.y) - 1;
        if ((uint)y >= 63) return false;
        // The motor already confirmed ground contact. The supporting voxel may
        // intersect any part of the circular footprint, including its outer rim.
        float tolerance = body.radius;
        int2 lo = (int2)math.floor(p.xz - tolerance);
        int2 hi = (int2)math.floor(p.xz + tolerance);
        for (int z = lo.y; z <= hi.y; z++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                if (x < 0 || x >= width - 1 || z < 0 || z >= depth || (Supports(x, z) & (1UL << y)) == 0) continue;
                float2 d = math.max(math.abs(p.xz - new float2(x + .5f, z + .5f)) - .5f, 0);
                if (math.lengthsq(d) < tolerance * tolerance) return true;
            }
        return false;
    }

    // Vertical cylinder enclosing the controller. Reject any overlapping voxel, including
    // obstacles inside the footprint. The radius includes a small margin between samples.
    public bool Clear(float3 p, NavBody body)
    {
        if (p.y < -0.01f || p.x < 0 || p.z < 0 || p.x >= width - 1 || p.z >= depth) return false;
        ulong mask = Range((int)math.floor(p.y + .01f), (int)math.ceil(p.y + body.height - .01f));
        float r = body.radius + .025f;
        int2 lo = (int2)math.floor(p.xz - r);
        int2 hi = (int2)math.floor(p.xz + r);
        for (int z = lo.y; z <= hi.y; z++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                if ((Blocks(x, z) & mask) == 0) continue;
                float2 d = math.max(math.abs(p.xz - new float2(x + .5f, z + .5f)) - .5f, 0);
                if (math.lengthsq(d) < r * r) return false;
            }
        return true;
    }

    public bool Walk(float3 a, float3 b, NavBody body)
    {
        if (math.abs(b.y - a.y) > body.step) return false;
        int n = math.max(1, (int)math.ceil(math.distance(a.xz, b.xz) * 2.5f));
        for (int i = 0; i <= n; i++)
        {
            float3 p = math.lerp(a, b, (float)i / n);
            if (!(i == 0 ? GroundContact(p, body) : Supported(p)) || !Clear(p, body)) return false;
        }
        return true;
    }

    // Optional jumps need shoulder room and continuous ground on both sides
    // of the route, even when the agent could balance on a one-block rim.
    public bool SafeHopSegment(float3 a, float3 b, NavBody clearance)
    {
        if (!Supported(a) || !Walk(a, b, clearance)) return false;
        float2 dir = math.normalizesafe(b.xz - a.xz);
        float3 margin = new float3(-dir.y, 0, dir.x) * clearance.radius;
        int n = math.max(1, (int)math.ceil(math.distance(a.xz, b.xz) * 2.5f));
        for (int i = 0; i <= n; i++)
        {
            float3 p = math.lerp(a, b, (float)i / n);
            if (!Supported(p + margin) || !Supported(p - margin)) return false;
        }
        return true;
    }

    // A drop walks to a lip, then falls. There must be enough room to clear the lip
    // without relying on an upward impulse or passing through an overhang.
    bool CanDrop(float3 a, float3 b, NavBody body)
    {
        float dist = math.distance(a.xz, b.xz);
        int n = math.max(1, (int)math.ceil(dist * 3));
        bool falling = false;
        float lip = dist;
        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n;
            float3 p = math.lerp(a, b, t);
            p.y = a.y;
            if (!Clear(p, body)) return false;
            if (Supported(p))
            {
                if (falling) return false;
                continue;
            }
            if (!falling) { lip = dist * t; falling = true; }
            float elapsed = math.max(0, dist * t - lip - body.radius) / body.speed;
            p.y = math.max(b.y, a.y - .5f * body.gravity * elapsed * elapsed);
            if (!Clear(p, body) || (p.y <= b.y && !Supported(p))) return false;
        }
        for (float y = b.y; y < a.y; y += .5f)
            if (!Clear(new float3(b.x, y, b.z), body)) return false;
        return true;
    }

    public bool CanJump(float3 a, float3 b, NavBody body) => JumpDelay(a, b, body) >= 0;

    // A crater rim can be too close for a running jump. In that case first gain
    // height vertically, then accelerate horizontally towards the same landing.
    public float JumpDelay(float3 a, float3 b, NavBody body)
    {
        if (!GroundContact(a, body) || body.gravity <= 0 || body.speed <= 0 || body.jumpHeight <= 0) return -1;
        if (ClearArc(a, b, body, 0)) return 0;
        float delay = math.sqrt(2 * body.jumpHeight / body.gravity) * .57f;
        return ClearArc(a, b, body, delay) ? delay : -1;
    }

    bool ClearArc(float3 a, float3 b, NavBody body, float delay)
    {
        float rise = b.y - a.y;
        if (rise > body.jumpHeight - .45f || !Supported(b) || !Clear(b, body)) return false;
        float time = body.FlightTime(rise);
        float distance = math.distance(a.xz, b.xz);
        if (distance > body.speed * (time - .16f - delay)) return false;
        // A real controller can settle against a crater wall within its skin.
        // During vertical take-off the existing contacts do not sweep sideways:
        // test the centre and every newly occupied slice above the head. Before
        // any horizontal movement require clearance for the entire body again.
        if (delay > 0)
        {
            ulong centre = Blocks((int)math.floor(a.x), (int)math.floor(a.z));
            if ((centre & Range((int)a.y, (int)math.ceil(a.y + body.height))) != 0) return false;
            var overhead = body;
            overhead.height = body.jumpHeight;
            if (!Clear(a + new float3(0, body.height, 0), overhead)) return false;
        }
        float v = math.sqrt(2 * body.jumpHeight * body.gravity);
        int n = math.max(1, (int)math.ceil(time * math.max(body.speed, v + body.gravity * math.max(0, time - v / body.gravity)) * 2));
        for (int i = 0; i <= n; i++)
        {
            float t = time * i / n;
            if (t < delay) continue;
            float3 p = math.lerp(a, b, math.saturate((t - delay) * body.speed / math.max(.01f, distance)));
            p.y = a.y + v * t - .5f * body.gravity * t * t;
            if (!Clear(p, body)) return false;
        }
        return true;
    }

    public Passage Transition(float3 a, float3 b, NavBody body)
    {
        if (!GroundContact(a, body) || !Supported(b) || !Clear(b, body)) return Passage.Blocked;
        if (Walk(a, b, body)) return Passage.Walk;
        if (a.y > b.y + body.step && CanDrop(a, b, body)) return Passage.Drop;
        return CanJump(a, b, body) ? Passage.Jump : Passage.Blocked;
    }
}

[BurstCompile(CompileSynchronously = true)]
public struct PackNavigationChunk : IJob
{
    [ReadOnly] public NativeArray<byte> blocks;
    public NativeArray<ulong> solid;
    public int3 origin;
    public int width, depth, size, height;

    public void Execute()
    {
        for (int x = 0; x < size; x++)
            for (int z = 0; z < size; z++)
            {
                int bx = origin.x + x, bz = origin.z + z;
                if ((uint)bx >= width || (uint)bz >= depth) continue;
                ulong bits = 0;
                int offset = (x * size + z) * size;
                for (int y = 0; y < size && y + origin.y < height; y++)
                    if (blocks[offset + y] != 0) bits |= 1UL << (origin.y + y);
                solid[bz * width + bx] |= bits;
            }
    }
}

[BurstCompile(CompileSynchronously = true)]
public struct SampleSurfacesJob : IJobParallelFor
{
    [ReadOnly] public NativeArray<ulong> solid;
    [ReadOnly] public NativeArray<FragmentColumn> fragments;
    [WriteOnly] public NativeArray<ulong> output;
    public int first, width, depth, columns, step;
    public bool adaptive;

    public void Execute(int i)
    {
        var input = new SurfaceField
        {
            solid = solid, fragments = fragments, width = width, depth = depth,
            columns = columns, step = step, adaptive = adaptive
        };
        output[i] = input.Sample(first + i);
    }
}
