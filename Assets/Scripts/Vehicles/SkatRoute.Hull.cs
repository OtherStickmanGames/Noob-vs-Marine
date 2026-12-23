using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Legacy.Vehicles
{
    internal sealed partial class SkatRoute
    {
        // A node is (2*x, floor, 2*z, heading). 8 denotes a wide apron.
        // Odd coordinates put the centre of the hull on a voxel centre.
        const int Wide = 8;
        static int2 Dir(int heading)
        {
            int d = heading & 7;
            return new int2(d == 2 || d == 6 ? 0 : d < 2 || d > 6 ? 1 : -1,
                d == 0 || d == 4 ? 0 : d < 4 ? 1 : -1);
        }
        static float3 World(int4 p) => new float3(.5f * p.x, p.y, .5f * p.z);
        static int Parity(int2 p) => (p.x & 1) + 2 * (p.y & 1);

        // Four centre parities x eight headings x (half-step, left 45, left 90).
        // Each bit represents one column in the local 8x8 square. A straight
        // sweep is one longer oriented rectangle. A pivot is the union of
        // rectangles padded by the maximum corner displacement between samples.
        [BurstCompile]
        struct BakeHull : IJobParallelFor
        {
            [WriteOnly] public NativeArray<ulong> masks;
            public void Execute(int id)
            {
                int turn = id / 32, heading = (id >> 2) & 7;
                int2 start = new int2(id & 1, (id >> 1) & 1);
                int2 shift = turn == 0 ? Dir(heading) : int2.zero;
                float2 centre = turn != 0 ? .5f * (float2)start : .5f * (float2)start + .25f * (float2)shift - ((2 * start + shift + 2) >> 2);
                int samples = turn * 24;
                float pad = turn == 0 ? 0f : .056f;
                float length = 3f + pad + .25f * math.length((float2)shift);
                float width = 1.5f + pad;
                ulong bits = 0;
                for (int s = 0; s <= samples; s++)
                {
                    float angle = (heading + s / 24f) * (math.PI / 4);
                    math.sincos(angle, out float sn, out float cs);
                    float ax = math.abs(cs), az = math.abs(sn), half = .5f * (ax + az);
                    for (int i = 0; i < 64; i++)
                    {
                        if ((bits & (1UL << i)) != 0) continue;
                        float x = (i & 7) - 3.5f - centre.x, z = (i >> 3) - 3.5f - centre.y;
                        if (math.abs(x) >= length * ax + width * az + .49999f ||
                            math.abs(z) >= length * az + width * ax + .49999f ||
                            math.abs(x * cs + z * sn) >= length + half - .00001f ||
                            math.abs(z * cs - x * sn) >= width + half - .00001f) continue;
                        bits |= 1UL << i;
                    }
                }
                masks[id] = bits;
            }
        }

        struct Road
        {
            [ReadOnly] public NativeArray<ulong> terrain;
            [ReadOnly] public NativeArray<FragmentColumn> debris;
            [ReadOnly] public NativeArray<ulong> shapes;
            public int width, depth;
            public bool armed;

            public Road(SurfaceField field, bool clearSmall, NativeArray<ulong> masks = default)
            {
                terrain = field.solid;
                debris = field.fragments;
                width = field.width;
                depth = field.depth;
                armed = clearSmall;
                shapes = masks;
            }

            public ulong Obstacles(int index)
            {
                var f = debris[index];
                return armed ? f.solid & ~f.smashable : f.solid;
            }

            public bool Profile(int x, int z, ref int y) => Fits(new int2(x, z), ulong.MaxValue, ref y);

            bool Fits(int2 centre, ulong mask, ref int y)
            {
                if (centre.x < 4 || centre.y < 4 || centre.x + 4 >= width || centre.y + 4 > depth) return false;
                ulong levels = SurfaceField.Range(y - 1, y + 2), support = 0, occupied = 0;
                ulong shallow = levels, footprint = mask;
                int first = (centre.y - 4) * width + centre.x - 3; // terrain storage is shifted by +1 on X
                while (mask != 0)
                {
                    int bit = math.tzcnt(mask);
                    mask &= mask - 1;
                    int column = first + (bit >> 3) * width + (bit & 7);
                    ulong b = terrain[column];
                    support |= b;
                    ulong top = (b << 1) | (b << 2);
                    shallow &= top;
                    levels &= top | (top << 2);
                    if (levels == 0) return false;
                    occupied |= b | Obstacles(column);
                }
                levels &= (support << 1) & ~(occupied | (occupied >> 1) | (occupied >> 2));
                if (levels == 0) return false;
                int deck = (levels & (1UL << y)) != 0 ? y :
                    (levels & (1UL << (y + 1))) != 0 ? y + 1 : y - 1;
                if ((shallow & (1UL << deck)) == 0 && !Graded(first, footprint, deck)) return false;
                y = deck;
                return true;
            }

            // The motor follows the highest probe. The hull can span several
            // risers, but a two-block step at the leading edge is a wall.
            // Allow one block of relief per two grid steps. Preserve the
            // support and headroom checks for every cell of the swept hull.
            bool Graded(int first, ulong mask, int deck)
            {
                if (deck < 4) return false;
                ulong top = 0, upper = 0, lower = 0, bottom = 0;
                while (mask != 0)
                {
                    int bit = math.tzcnt(mask);
                    mask &= mask - 1;
                    int column = first + (bit >> 3) * width + (bit & 7);
                    ulong cell = 1UL << bit;
                    ulong heights = terrain[column] >> (deck - 4);
                    int drop = (heights & 8) != 0 ? 0 : (heights & 4) != 0 ? 1 : (heights & 2) != 0 ? 2 : 3;
                    if (drop > 0 && (Obstacles(column) & SurfaceField.Range(deck - drop, deck)) != 0)
                        return false;
                    if (drop == 0) top |= cell;
                    else if (drop == 1) upper |= cell;
                    else if (drop == 2) lower |= cell;
                    else bottom |= cell;
                }
                return (Neighbours(Neighbours(top)) & (lower | bottom)) == 0 &&
                       (Neighbours(Neighbours(bottom)) & upper) == 0;
            }

            static ulong Neighbours(ulong cells)
            {
                const ulong firstColumn = 0x0101010101010101UL;
                ulong row = cells | ((cells << 1) & ~firstColumn) | ((cells & ~firstColumn) >> 1);
                return row | (row >> 8) | (row << 8);
            }

            public bool StepMask(int2 p, int heading, ref int y)
            {
                int2 centre = (2 * p + Dir(heading) + 2) >> 2;
                return Fits(centre, shapes[heading * 4 + Parity(p)], ref y);
            }

            public bool Pivot(int2 p, int y, int from, int to)
            {
                int delta = ((to - from + 4) & 7) - 4;
                if (delta == 0) return true;
                if (math.abs(delta) == 3)
                {
                    int mid = (from + (delta > 0 ? 2 : -2)) & 7;
                    return Arc(p, y, from, mid, delta > 0 ? 2 : -2) && Arc(p, y, mid, to, delta > 0 ? 1 : -1);
                }
                return math.abs(delta) <= 2 && Arc(p, y, from, to, delta);
            }

            bool Arc(int2 p, int y, int from, int to, int delta)
            {
                int key = math.abs(delta) * 32 + (delta > 0 ? from : to) * 4 + Parity(p);
                int level = y;
                return Fits(p >> 1, shapes[key], ref level) && level == y;
            }

            public bool Retreat(int3 start, int x, int z, int y)
            {
                int dx = x - start.x, dz = z - start.z;
                if (start.y == 0 || y != start.y || math.abs(dx) >= 8 || math.abs(dz) >= 8 ||
                    x < 4 || z < 4 || x + 4 >= width || z + 4 > depth) return false;
                ulong floor = SurfaceField.Range(y - 2, y), clear = SurfaceField.Range(y, y + 3);
                for (int k = z - 4; k < z + 4; k++)
                for (int i = x - 4; i < x + 4; i++)
                {
                    int column = k * width + i + 1;
                    ulong b = terrain[column];
                    if (((b | Obstacles(column)) & clear) != 0) return false;
                    if ((b & floor) != 0) continue;
                    float rx = i + .5f - start.x, rz = k + .5f - start.z;
                    if (math.abs(rx) > 4 || math.abs(rz) > 4 || rx * dx + rz * dz >= 0 || (i == x && k == z)) return false;
                }
                return true;
            }

            // Neighbouring edges repeatedly check the same 8x8 footprint.
            // Each search owns its cache. Never reuse a sample after releasing
            // the terrain/fragment read locks, even if the map revision matches.
            bool CachedProfile(int2 p, ref int y, NativeArray<ProfileSample> profiles, int slice)
            {
                int index = (p.x * 397 + p.y) & (profiles.Length - 1);
                var sample = profiles[index];
                if (sample.slice == slice && sample.from == y && math.all(sample.point == p))
                {
                    if (sample.deck < 0) return false;
                    y = sample.deck;
                    return true;
                }
                int from = y;
                bool fits = Profile(p.x, p.y, ref y);
                profiles[index] = new ProfileSample { point = p, from = from, deck = fits ? y : -1, slice = slice };
                return fits;
            }

            public bool Lane(float3 a, float3 b, int3 damaged, out int y,
                NativeArray<ProfileSample> profiles = default, int slice = 0)
            {
                int n = math.max(1, (int)math.ceil(math.cmax(math.abs(b.xz - a.xz))));
                y = (int)math.round(a.y);
                for (int i = 1; i <= n; i++)
                {
                    int2 p = (int2)math.round(math.lerp(a.xz, b.xz, (float)i / n));
                    bool fits = profiles.IsCreated ? CachedProfile(p, ref y, profiles, slice) : Profile(p.x, p.y, ref y);
                    if (!fits && !Retreat(damaged, p.x, p.y, y)) return false;
                }
                return true;
            }
        }
    }
}
