using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Legacy.Voxel
{
    [BurstCompile]
    public struct PrepareTombColumnsJob : IJobParallelFor
    {
        public int mapWidth;
        public uint seed;
        [WriteOnly] public NativeArray<MapColumnData> columns;

        public void Execute(int index)
        {
            columns[index] = TombTerrain.Column(index % mapWidth, index / mapWidth, seed);
        }
    }

    // The two processional roads meet on a raised burial island. The floor below
    // the bridges is continuous, with four walkable exits either side of the gates.
    public static class TombTerrain
    {
        public const int CenterX = 250;
        public const int CenterZ = 259;
        public const int Court = 14;
        public const int Crypt = 4;
        public const int Gallery = 20;
        const byte Brick = (byte)BlockID.STONE_BRICK_1;
        const byte Moss = (byte)BlockID.TOMB_MOSS;
        const byte Leaf = (byte)BlockID.TOMB_IVY;
        const byte Slate = (byte)BlockID.TOMB_SLATE;
        const byte Seal = (byte)BlockID.TOMB_SEAL;
        const byte Gold = (byte)BlockID.TEMPLE_GOLD;
        const byte Soul = (byte)BlockID.TOMB_SOUL;
        const byte Rock = (byte)BlockID.STONE;
        const byte Vine = 64;
        const byte Green = 128;

        public static MapColumnData Column(int wx, int wz, uint seed)
        {
            int x = math.abs(wx - CenterX), z = math.abs(wz - CenterZ);
            float broad = DesertConfrontationTerrain.Fbm2D(wx * .031f, wz * .031f, seed);
            float fine = DesertConfrontationTerrain.ValueNoise2D(wx * .12f, wz * .12f, seed ^ 731u);
            float erosion = (broad - .5f) * 15 + (fine - .5f) * 4;
            float wall = math.max(x - 97 + math.max(0, z - 128) * .72f, z - 227) + erosion;
            int floor = Court;
            if (x >= 46)
            {
                // Both the side stair and the long ramp from spawn join this balcony.
                floor += math.clamp(math.min(x - 46, 166 - z) / 4, 0, Gallery - Court);
            }
            if (z < 83 && x < 70)
            {
                // Each exit meets its local terrace with at most one block per step.
                floor = Crypt + math.max(0, z - 53) * (floor - Crypt) / 30;
                if (x * x + z * z <= 29 * 29) floor = Court;
                if (x <= 30 && z >= 55) floor = 19;
            }
            if (x <= 30 && z >= 78 && z <= 98) floor = Court + (98 - z) / 4;
            if (wall > 0)
                floor = math.min(48, floor + 2 + (int)(wall * 1.65f));

            // Open shafts over the altar and approach gardens. Pack the underside
            // of the cave (0 = open sky) and foliage flags into the zone byte.
            int garden = z - 136;
            // Break the edge of the cenote into overhanging lobes and curtains of ivy.
            float scallop = 6f * math.sin(wx * .16f + wz * .09f) + 4f * math.cos(wz * .23f - wx * .05f);
            float margin = math.min(math.sqrt(x*x + z*z * 1.36f) - 53 + scallop,
                math.sqrt(x*x + garden*garden) - 31) + erosion;
            int roof = 0;
            if (margin > 0 && z < 177)
            {
                roof = math.clamp(42 + (int)(erosion * 1.35f + scallop * .44f), 34, 48);
                // Raise the soffit over the processional axis so the canopy
                // frames the entire mask even when viewed from the far bridge.
                if (z >= 32 && z <= 78 && x <= 36)
                    roof = math.max(roof, 48 - math.max(0, x - 20) / 2);
                if (z > 160) roof = math.max(roof, z - 129);
                if (margin < 6) roof |= Green;
                // Short hanging roots around the skylights; never close a walkway.
                if (margin < 13 && (roof & 63) > floor + 18 && !(x <= 21 && z >= 30 && z <= 80)
                    && (DesertConfrontationTerrain.Hash3(wx, 0, wz, seed) % 11u == 0))
                    roof |= Vine;
            }
            if (broad + .32f * fine > .69f) roof |= Green;
            return new MapColumnData { solidHeight = floor, blockKind = (byte)roof };
        }

        public static byte SampleBlock(int wx, int y, int wz, in VoxelWorldRule rule, in NativeArray<MapColumnData> columns)
        {
            if (y < 1) return (byte)BlockID.BADROCK;
            if ((uint)wx >= (uint)rule.mapWidth || (uint)wz >= (uint)rule.mapHeight)
                return y < rule.wallTopY ? Slate : (byte)0;
            if (y >= 50) return 0;
            var column = columns[wz * rule.mapWidth + wx];
            int floor = (int)column.solidHeight;
            int x = math.abs(wx - CenterX), z = math.abs(wz - CenterZ);
            bool green = (column.blockKind & Green) != 0;
            if (y <= floor)
            {
                if (y < floor - 4) return y < 3 || (y + x/14 + z/18) % 11 < 3 ? Slate : Rock;
                if (floor > Gallery) return green && y >= floor - 1 ? Leaf : Rock;
                if (y < floor) return y == floor - 1 ? Slate : green ? Moss : Brick;
                if (z > 176 && x < 29)
                {
                    int r2 = x*x + (z - 201)*(z - 201);
                    if (r2 <= 24*24) return r2 >= 22*22 || r2 < 16 ? Seal : Brick;
                }
                if (x*x + z*z <= 29*29)
                {
                    int r2 = x*x + z*z;
                    if (r2 >= 27*27 || (r2 > 17*17 && r2 < 19*19)) return Slate;
                    if (x == z && x % 4 == 0) return Gold;
                    return green ? Moss : Brick;
                }
                if (x == 10 || (x >= 70 && (x == 72 || x == 91))) return Seal;
                if (floor == Crypt) return green ? Moss : Slate;
                if (x < 10 || (z < 80 && x <= 30)) return green ? Moss : Brick;
                return green ? Leaf : Moss;
            }

            int ceiling = column.blockKind & 63;
            if (ceiling != 0)
            {
                if (y >= ceiling) return green ? Leaf : Rock;
                if ((column.blockKind & Vine) != 0 && y >= ceiling - 13)
                {
                    int length = 3 + (int)(DesertConfrontationTerrain.Hash3(wx, 0, wz, rule.seed) % 11);
                    if (ceiling - y <= length) return Leaf;
                }
            }
            if (x > 98 || z > 176) return 0;
            if (z <= 80)
            {
                if (x <= 12 && z <= 10) return Sarcophagus(x, y - Court, z);
                if (x <= 12 && z >= 24 && z < 55) return Bridge(x, y, z, 35, 5);
                if (z <= 12 && x >= 24 && x < 70) return Bridge(z, y, x, 42, 6);
                if (x <= 31 && z >= 57 && z <= 79) return Temple(x, y - 19, z);
                if (x >= 71 && x <= 94 && z <= 71)
                {
                    // The high cloister looks down on the lower path between pillars.
                    if (x <= 74 && z > 14 && z % 24 >= 6 && y <= Gallery + 2) return Moss;
                    int post = math.abs(z % 32 - 16);
                    if (post <= 4) return ColumnStone(math.abs(x - 84), y - Gallery, post, 24);
                }
            }
            return Approach(x, y, z, floor);
        }

        static byte Sarcophagus(int x, int h, int z)
        {
            // Three broad steps and a dark plinth. The cyan gap separates the
            // gilded lid from its base and reads from all four causeways.
            if (h <= 3 && x <= 13 - h && z <= 10 - h)
                return x == 13 - h || z == 10 - h ? Seal : Brick;
            if (x > 8 || z > 4) return 0;
            if (h == 4) return Slate;
            if (h == 5 && x <= 6 && z <= 2) return Soul;
            if (h == 6 || h == 9) return x >= 7 && z >= 3 ? Gold : Seal;
            if (h == 7 || h == 8)
            {
                if (x > 7 || z > 3) return 0;
                if (x == 0 && z == 3 || x == 7 && z == 0) return Soul;
                return x == 6 || z == 2 && x == 7 ? Gold : Seal;
            }
            if (h == 10 && x <= 6 && z <= 2) return x == 0 || x == 5 ? Gold : Slate;
            if (h == 11 && x <= 4 && z <= 1) return Seal;
            if (x >= 7 && z >= 3 && h >= 10 && h <= 11) return Slate;
            if (x == 8 && z == 4 && h == 12) return Gold;
            return 0;
        }

        static byte Bridge(int across, int y, int along, int start, int rise)
        {
            int deck = Court + math.clamp((along - start) / 4, 0, rise);
            int h = y - deck;
            int pier = math.abs(along - (start + 4));
            if (h == 0) return across >= 11 ? Seal : across == 9 ? Slate : Brick;
            if (h == -1) return Moss;
            if (h < -1)
            {
                // Twin piers and stepped arch soffits with a continuous underpass.
                if (across >= 8 && pier <= 2 + math.max(0, 6 + h)) return h == -3 ? Seal : Moss;
                return 0;
            }
            if (across >= 11)
            {
                if (h <= 1 || (along % 8 < 2 && h <= 3)) return h == 3 ? Seal : Slate;
                if (across == 11 && along % 16 == 0 && h == 4) return Soul;
            }
            if (rise == 6 && pier <= 4)
            {
                if (h >= 17 && h <= 20) return h == 20 ? Leaf : h == 18 ? Seal : Slate;
                if (h >= 21 && h <= 22 && across >= 7) return h == 22 ? Seal : Moss;
                if (h >= 10 && h < 17 && across >= 24 - h) return Brick;
                return ColumnStone(math.abs(across - 10), h, pier, 17);
            }
            return 0;
        }

        static byte ColumnStone(int dx, int h, int dz, int top)
        {
            int r2 = dx * dx + dz * dz;
            if (h > top || h < 1) return 0;
            if (h <= 2 || h >= top - 1)
                return math.max(dx, dz) <= 4 ? (h == 2 || h == top - 1 ? Seal : Moss) : (byte)0;
            if (h == 3 || h == top - 2 || h == 7 || h == top - 6)
                return r2 <= 14 ? Slate : (byte)0;
            return r2 <= 8 ? (r2 == 4 ? Moss : Brick) : (byte)0;
        }

        // A pair of fluted pillars frames a recessed, two-sided funerary mask.
        static byte Temple(int x, int h, int z)
        {
            int depth = math.abs(z - 68);
            if (x <= 11 && depth <= 7 && h >= 10)
            {
                int jaw = h - 11;
                if (jaw <= 16 && x <= math.min(10, 5 + jaw) && x <= 23 - jaw)
                {
                    int front = 6 - x / 5;
                    if (jaw >= 6 && jaw <= 9 && x >= 2 && x <= 7)
                    {
                        // Recessed sockets, with a bright inner pupil and sloping brow.
                        if (depth >= front - 1 && jaw <= 8 + x / 5)
                            return depth == front - 1 && x <= 5 && jaw >= 7 ? Soul : (byte)0;
                    }
                    if (jaw >= 3 && jaw <= 5 && x <= 5 - jaw && depth >= 5) return Slate;
                    if (jaw >= 0 && jaw <= 2 && x <= 4 && x % 2 == 0 && depth >= 5)
                        return depth == 5 ? Soul : (byte)0;
                    if (jaw >= 11 && x + math.abs(jaw - 13) <= 3 && depth <= 6)
                        return x + math.abs(jaw - 13) == 3 ? Gold : Soul;
                    if (depth <= front + (jaw == 10 ? 1 : 0))
                        return jaw == 11 || jaw >= 15 ? Seal : jaw > 9 ? Moss : Brick;
                }
            }
            if (depth <= 9 && x <= 25)
            {
                if (h == 10 || h == 11) return depth >= 8 ? Seal : Slate;
                if (h == 12 && x >= 10) return Moss;
                if (depth == 9 && x > 16 && h < 10 && h >= 4 + (x * 7) % 8) return Leaf;
                if (x >= 10 && x <= 22 && depth <= 3 && h < 10) return Brick;
                if (h >= 6 && h < 10 && x >= 17 - h && depth <= 4) return Slate;
            }
            if (x >= 10 && x <= 20 && depth <= 10)
            {
                byte pillar = ColumnStone(math.abs(x - 15), h, math.abs(depth - 6), 28);
                if (pillar != 0) return pillar;
            }
            // Small stelae and lanterns on the outer corners of the terrace.
            if (math.abs(x - 26) <= 2 && math.abs(depth - 6) <= 2)
            {
                if (h <= 2 || h == 8) return Seal;
                if (h <= 7) return Moss;
                if (h <= 10 && x == 26 && depth == 6) return Soul;
            }
            return 0;
        }

        static byte Approach(int x, int y, int z, int floor)
        {
            int h = y - floor;
            if (z >= 85 && z <= 173)
            {
                // Ruined porticoes split the long approaches into three lanes.
                int gate = math.abs(z - 112);
                if (gate <= 4 && x <= 39)
                {
                    if (h >= 12 && h <= 14) return h == 13 ? Seal : Moss;
                    if (h < 12 && h >= 8 && x >= 20 - h && x <= 6 + h) return Slate;
                    if (h == 15 && x % 6 < 3) return Slate;
                    return ColumnStone(math.min(math.abs(x - 14), math.abs(x - 35)), h, gate, 12);
                }
                // Pairs of broken burial chambers, with entrances on the inside.
                if (x >= 25 && x <= 43 && z >= 134 && z <= 157)
                {
                    int end = math.min(z - 134, 157 - z);
                    if (h == 10 && (x >= 33 || end <= 3)) return Moss;
                    if (h <= 9 && (x >= 42 || end <= 1 || (x <= 26 && end <= 6)))
                    {
                        if (h >= 4 && h <= 6 && x >= 32 && x <= 36) return 0;
                        return h == 8 || h == 1 ? Seal : Brick;
                    }
                    if (x >= 37 && end >= 9 && h <= 3) return h == 3 ? Seal : Slate;
                }
                if (math.abs(z - 165) <= 3 && x >= 6 && x <= 17 && h <= 4)
                    return h == 4 ? Moss : Brick;
                if (math.abs(z - 130) <= 3 && x <= 5 && h <= 5)
                    return h == 5 ? Seal : Moss;
                if (x >= 74 && x <= 90 && z <= 133)
                    return ColumnStone(math.abs(x - 82), h, math.abs(z - 102), 18);
            }
            // Repeated robed sentinels on the banks of the sunken court.
            if (x >= 35 && x <= 49 && z >= 21 && z <= 35)
            {
                int side = math.abs(z - 28);
                int back = math.abs(x - 43);
                if (h <= 3) return h == 3 ? Seal : Slate;
                if (h <= 17 && side + back <= 9 - h / 4)
                    return side == 0 && x < 43 ? Seal : Moss;
                if (h >= 12 && h <= 19 && side >= 4 && side <= 5 && x >= 37 && x <= 43)
                    return h == 19 ? Gold : Brick;
                if (h >= 18 && h <= 25 && side * side + back * back <= (h == 25 ? 8 : 17))
                    return h == 21 && side == 2 && x == 40 ? Soul : Slate;
            }
            return 0;
        }
    }
}
