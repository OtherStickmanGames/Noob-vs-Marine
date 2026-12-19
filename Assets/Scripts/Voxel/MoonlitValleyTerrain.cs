using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Legacy.Voxel
{
    [BurstCompile]
    public struct PrepareMoonlitValleyColumnsJob : IJobParallelFor
    {
        public int mapWidth;
        public uint seed;
        [WriteOnly] public NativeArray<MapColumnData> columns;

        public void Execute(int index)
        {
            columns[index] = MoonlitValleyTerrain.Column(index % mapWidth, index / mapWidth, seed);
        }
    }

    public static class MoonlitValleyTerrain
    {
        public const int CenterX = 250, CenterZ = 259, IceY = 8, LandingY = 11;
        const byte Snow = (byte)BlockID.POWDER_SNOW;
        const byte Ice = (byte)BlockID.RIVER_ICE;
        const byte Rock = (byte)BlockID.STONE;
        const byte Slate = (byte)BlockID.TOMB_SLATE;
        const byte Wood = (byte)BlockID.WOOD;
        const byte Needles = (byte)BlockID.SPRUCE;
        const byte Frost = (byte)BlockID.SNOWY_SPRUCE;

        // Signed coordinates keep both approaches equally long. The stream
        // straightens into a shallow fan just before each landing.
        public static float StreamX(int z)
        {
            return (13f * math.sin(.042f * z) + 5f * math.sin(.075f * z))
                * (1f - math.smoothstep(126f, 177f, math.abs(z)));
        }

        static float Noise(float x, float z, uint seed) =>
            DesertConfrontationTerrain.ValueNoise2D(x, z, seed) - .5f;

        static int Surface(int x, int z, uint seed, out byte material)
        {
            int end = math.abs(z);
            float offset = x - StreamX(z);
            float bank = math.abs(offset);
            float basin = 1f - math.smoothstep(12f, 48f, end);
            float width = 6f + 19f * basin + 3f * Noise(bank * .065f, end * .065f, seed);
            float shore = bank - width;
            float rise = math.smoothstep(144f, 176f, end);
            float h = IceY + 3f * rise;
            material = shore <= 0 && end < 157 ? Ice : Snow;

            // A snow-capped granite island splits the ice into two clear channels.
            if (end < 22 && math.abs(x) < 16)
            {
                float ridge = math.length(new float2(x + z * .22f, z * .64f));
                float edge = 11f + 4f * Noise(x * .17f, z * .17f, seed);
                if (ridge < edge)
                {
                    h += 2f + math.min(5f, (edge - ridge) * 1.15f);
                    material = ridge < 9 || Noise(x * .31f, z * .31f, seed) > -.12f ? Snow : Slate;
                }
            }

            if (shore > 0)
            {
                // A low rolling bank, a walkable high contour on either side,
                // then layered crags. Keep the stream itself perfectly level.
                float coarse = Noise(x * .027f, z * .027f, seed ^ 0x1AC3u);
                float drift = Noise(x * .087f, z * .087f, seed ^ 0xD45u);
                float trail = 1f - math.smoothstep(5, 14, math.abs(bank - 55));
                float slope = math.saturate(shore / (44f - basin * 16f));
                h += slope * (11f + 3f * math.sin(end * .049f))
                   + math.saturate(shore * .12f) * (coarse * 9f + drift * 2.6f) * (1f - .9f * trail);
                float cliff = bank - 70f + coarse * 19f;
                if (cliff > 0)
                    h += math.smoothstep(0f, 48f, cliff) * (20f + 14f * coarse + 5f * drift);
                if (cliff > 9 && drift > .18f && coarse > .04f) material = Slate;

                // Separate low outcrops leave a clear corridor along each high trail.
                if (shore > 4 && bank < 82 && trail < .15f)
                {
                    int cx = (x + 512) / 17, cz = (z + 512) / 17;
                    uint hash = DesertConfrontationTerrain.Hash3(cx, 11, cz, seed);
                    int dx = x + 512 - 17 * cx - 6 - (int)(hash % 5);
                    int dz = z + 512 - 17 * cz - 6 - (int)((hash >> 5) % 5);
                    int radius = 3 + (int)((hash >> 10) % 4);
                    float cap = radius * radius - (dx * dx + dz * dz * .78f);
                    if (cap > 0 && (hash & 3) != 0)
                    {
                        h += math.sqrt(cap) * .94f;
                        material = cap < radius * 2 ? Slate : Snow;
                    }
                }
            }
            // Scattered stones at the waterline, plus a narrow band of rim frost.
            if (end < 150 && shore >= -1 && shore <= 5 && bank > 6 && material != Slate)
            {
                float rubble = Noise(x * .23f, z * .23f, seed ^ 0x5BAu);
                if (rubble > .17f)
                {
                    h += math.round((rubble - .14f) * 8f);
                    material = rubble < .32f ? Slate : Snow;
                }
                else if (shore > -.45f) material = Snow;
            }

            // Enclose the valley with a broken skyline behind both bases.
            float rim = math.max(math.abs(x) - 108, end - 222);
            if (rim > 0)
                h = math.lerp(h, 39f + 13f * Noise(x * .046f, z * .046f, seed), math.smoothstep(0, 24, rim));
            if (end > 164)
            {
                float pad = math.length(new float2(x, end - 201));
                h = math.lerp(LandingY, h, math.smoothstep(21, 36, pad));
                if (pad <= 21) material = Snow;
            }
            return math.clamp((int)math.round(h), IceY, 47);
        }

        public static MapColumnData Column(int worldX, int worldZ, uint seed)
        {
            int x = worldX - CenterX, z = worldZ - CenterZ;
            int y = Surface(x, z, seed, out byte material);
            var col = new MapColumnData { solidHeight = y, blockKind = material };
            if (math.abs(x) > 156 || math.abs(z) > 244) return col;

            // One jittered tree per cell. The largest bough fits inside the cell,
            // so a chunk never needs to know if its neighbour has been generated.
            const int spacing = 19;
            int cellX = (x + 389) / spacing, cellZ = (z + 389) / spacing;
            uint hash = DesertConfrontationTerrain.Hash3(cellX, 7, cellZ, seed);
            int tx = (cellX - 20) * spacing + (int)(hash % 7) - 3;
            int tz = (cellZ - 20) * spacing + (int)((hash >> 4) % 7) - 3;
            bool central = cellX == 20 && cellZ == 20;
            if (central) { tx = 0; tz = 0; }

            int dx = math.abs(x - tx), dz = math.abs(z - tz);
            if (dx * dx + dz * dz > 40) return col;
            if (!central)
            {
                float side = math.abs(tx - StreamX(tz));
                float iceMargin = 13 + 19 * (1f - math.smoothstep(12, 48, math.abs(tz)));
                if (side < iceMargin || math.abs(side - 55) < 6) return col;
                if (tx * tx + (math.abs(tz) - 201) * (math.abs(tz) - 201) < 31 * 31) return col;
                if (side < 65 && (hash >> 12) % 5 == 0) return col;
            }

            int root = Surface(tx, tz, seed, out _);
            int height = math.min(49 - root, central ? 33 : 14 + (int)((hash >> 16) % 18));
            if (height < 7) return col;
            // Pack radius in quarter-blocks and an angular sector. Different
            // sectors carry the long, drooping branches at each successive tier.
            int radius = (int)math.round(4f * math.sqrt(dx * dx + dz * dz));
            int sector = (int)math.round(math.atan2(z - tz, x - tx) * (8f / math.PI));
            sector = (sector + (int)(hash >> 25)) & 7;
            col.rootY = (byte)root;
            col.treeHeight = (byte)height;
            col.branchDistance = (byte)(radius | (sector << 5));
            return col;
        }

        public static byte SampleBlock(int x, int y, int z, in VoxelWorldRule rule, in NativeArray<MapColumnData> columns)
        {
            if (y < 1) return (byte)BlockID.BADROCK;
            if ((uint)x >= (uint)rule.mapWidth || (uint)z >= (uint)rule.mapHeight)
                return y < rule.wallTopY ? Slate : (byte)0;

            var col = columns[z * rule.mapWidth + x];
            int depth = (int)col.solidHeight - y;
            if (depth >= 0)
            {
                if (depth == 0) return col.blockKind;
                if (depth == 1 && col.blockKind == Ice) return Ice;
                if (depth == 1 && col.blockKind == Snow) return Snow;
                if (depth < 5) return Slate;
                return ((y + x / 17 + z / 23) % 9) < 3 ? Slate : Rock;
            }
            int height = col.treeHeight;
            if (height == 0) return 0;
            int fromTop = col.rootY + height - y;
            if (fromTop < 0) return 0;
            int r = col.branchDistance & 31;
            if (fromTop == 0) return r == 0 ? Snow : (byte)0;
            if (r == 0) return fromTop <= 4 ? Frost : Wood;
            if (fromTop > height - 5) return 0;

            int sector = col.branchDistance >> 5;
            int tier = fromTop / 3;
            int phase = (sector + tier * 5) & 7;
            int layer = fromTop % 3;
            int reach = 4 + tier * 2 + (layer - 1) * 2;
            if (fromTop >= 3) reach += phase < 3 ? 3 : phase >= 6 ? -2 : 0;
            reach = math.clamp(reach, fromTop == 1 ? 1 : 4, 25);
            if (r > reach) return 0;
            return r > reach - 4 || (layer == 0 && r > 4) ? Frost : Needles;
        }
    }
}
