using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Legacy.Voxel
{
    // Stored in MapColumnData.blockKind for NoVariantsGorge columns.
    internal static class GorgeZone
    {
        public const byte GorgeFloor = 0;
        public const byte CliffWall = 1;
        public const byte SpawnPad = 2;
        public const byte TerraceRamp = 3;
        public const byte UpperTerrace = 4;
        public const byte Crater = 5;
    }

    /// <summary>
    /// Precomputes column height and biome zone metadata per (x, z) column
    /// for the "Без Вариантов" (Fortified Mountain Gorge) arena cleanly inside Burst.
    /// </summary>
    [BurstCompile]
    public struct PrepareNoVariantsGorgeColumnsJob : IJobParallelFor
    {
        public int mapWidth;
        public int mapHeight;
        public int heightMap;
        public uint seed;

        [WriteOnly] public NativeArray<MapColumnData> columns;

        public void Execute(int index)
        {
            int x = index % mapWidth;
            int z = index / mapWidth;

            NoVariantsGorgeTerrain.ComputeColumn(
                x, z, mapWidth, mapHeight, heightMap, seed,
                out float groundY, out byte zone);

            columns[index] = new MapColumnData
            {
                solidHeight = groundY,
                blockKind = zone
            };
        }
    }

    /// <summary>
    /// Deterministic, Burst-compatible 3D voxel arena generator for "Без Вариантов".
    /// Features a deep multi-tiered mountain gorge (y=6), fortified floor barricades,
    /// ascending side ramps to upper cliff galleries (y=22), 3 suspended bridges across the abyss,
    /// full side catacomb tunnels (X=192 / 312) with skylights and cross-cuts, and layered mountain geology.
    /// Guaranteed identical across chunk borders and neighbor padding queries.
    /// </summary>
    public static class NoVariantsGorgeTerrain
    {
        public const int BaseFloorY = 6;
        public const int TerraceY = 22;
        public const int TunnelCeilingY = 18;
        public const int ArenaCenterX = 250;
        public const int ArenaCenterZ = 259;

        public static void ComputeColumn(
            int x,
            int z,
            int mapWidth,
            int mapHeight,
            int heightMap,
            uint seed,
            out float groundY,
            out byte zone)
        {
            int symZ = z <= ArenaCenterZ ? z : ((2 * ArenaCenterZ) - z);

            float ridgeN = DesertConfrontationTerrain.Fbm2D(x * 0.032f + 5.1f, z * 0.032f - 8.3f, seed ^ 0x91E3u);
            float detailN = DesertConfrontationTerrain.Fbm2D(x * 0.075f - 2.4f, z * 0.075f + 11.7f, seed ^ 0x3D21u);

            // Organic winding gorge canyon axis along combat axis Z.
            float axisOffset = math.sin((z - ArenaCenterZ) * 0.024f) * 6.5f;
            float distFromAxis = math.abs(x - (ArenaCenterX + axisOffset));

            float h = BaseFloorY;
            zone = GorgeZone.GorgeFloor;

            // Steep terraced mountain canyon walls enclosing the narrow corridor (inspired by Map 3.psd).
            float wallDist = distFromAxis + (ridgeN - 0.5f) * 6f;
            if (wallDist > 34f)
            {
                float maxMountain = math.min(heightMap - 2f, 46.5f);
                float climbT = math.saturate((wallDist - 34f) / 18f);
                float terraced = math.floor(climbT * 5f) / 5f;
                float targetWall = math.lerp(BaseFloorY, maxMountain - (1f - detailN) * 4f, math.lerp(climbT, terraced, 0.45f));

                if (wallDist > 52f)
                    targetWall = math.max(targetWall, maxMountain - 2.5f + detailN * 2.5f);

                h = targetWall;
                zone = GorgeZone.CliffWall;
            }
            else if (distFromAxis <= 31f && symZ > 92 && symZ < 240)
            {
                // Subtle low battle craters & rough floor slabs away from spawns and ramp mouths.
                float c1 = EvaluateCrater(x, symZ, 232, 152, 9f);
                float c2 = EvaluateCrater(x, symZ, 268, 224, 10f);
                float craterDrop = c1 + c2;
                if (craterDrop > 0.05f)
                {
                    h = math.max(3f, h - craterDrop * 2f);
                    zone = GorgeZone.Crater;
                }
            }

            // Outer boundary mountain ring closing North/South ends behind both spawns (Z < 26 & Z > 493).
            int edgeZ = math.min(z, (mapHeight - 1) - z);
            if (edgeZ < 30)
            {
                float endT = 1f - math.smoothstep(6f, 28f, edgeZ + (ridgeN - 0.5f) * 8f);
                float maxEndWall = math.min(heightMap - 2f, 45.5f);
                float endTarget = math.lerp(BaseFloorY, maxEndWall - (1f - detailN) * 3.5f, endT);
                if (endTarget > h)
                {
                    h = endTarget;
                    zone = GorgeZone.CliffWall;
                }
            }

            // Upper side cliff galleries & ascending ramps (aligned to PathGrid X=204 & X=300 lanes).
            // Starts cleanly after spawn bay & first catacomb portal (symZ in [106..259]).
            bool inWestGalleryX = x >= 199 && x <= 214;
            bool inEastGalleryX = x >= 286 && x <= 305;
            if ((inWestGalleryX || inEastGalleryX) && symZ >= 106 && symZ <= 259)
            {
                if (symZ < 154)
                {
                    float rampT = math.saturate((symZ - 106f) / 48f);
                    h = math.lerp(BaseFloorY, TerraceY, rampT);
                    zone = GorgeZone.TerraceRamp;
                }
                else
                {
                    h = TerraceY;
                    zone = GorgeZone.UpperTerrace;
                }
            }

            // Safe landing bays at SpawnOne (250, 59) & SpawnTwo (250, 460) applied last so spawns never snag.
            int dOneSq = (x - ArenaCenterX) * (x - ArenaCenterX) + (z - 59) * (z - 59);
            int dTwoSq = (x - ArenaCenterX) * (x - ArenaCenterX) + (z - 460) * (z - 460);
            int minSpawnDistSq = math.min(dOneSq, dTwoSq);
            if (minSpawnDistSq <= 676) // R = 26
            {
                float rDist = math.sqrt(minSpawnDistSq);
                float padBlend = 1f - math.smoothstep(20f, 26f, rDist);
                h = math.lerp(h, BaseFloorY, padBlend);
                if (rDist <= 20f)
                    zone = GorgeZone.SpawnPad;
            }

            groundY = math.clamp(h, 3f, heightMap - 1.5f);
        }

        public static byte SampleBlock(
            int worldX,
            int worldY,
            int worldZ,
            in VoxelWorldRule rule,
            in NativeArray<MapColumnData> columns,
            in NativeArray<byte> mainIds,
            in NativeArray<byte> blueIds)
        {
            if (worldY < 1)
                return (byte)BlockID.BADROCK;

            // Indestructible mountain outer wall outside [0..mapWidth).
            if (worldX < 0 || worldX >= rule.mapWidth || worldZ < 0 || worldZ >= rule.mapHeight)
            {
                if (worldY >= rule.wallTopY)
                    return 0;

                return SampleGorgeStrata(worldX, worldY, worldZ, rule.seed);
            }

            MapColumnData col = columns[(worldZ * rule.mapWidth) + worldX];
            int groundY = (int)math.floor(col.solidHeight);
            int symZ = worldZ <= ArenaCenterZ ? worldZ : ((2 * ArenaCenterZ) - worldZ);

            // 1. Subterranean catacomb tunnels & cross-cuts carved through the gorge walls (y=7..18).
            if (IsInsideCatacombSystem(worldX, symZ, worldZ, out bool isGalleryWallWindow, out bool isSkylightShaft))
            {
                if (isSkylightShaft && worldY > BaseFloorY && worldY <= groundY)
                    return 0;

                // Firing embrasure windows looking from catacombs into the lower gorge canyon.
                if (isGalleryWallWindow && worldY >= 8 && worldY <= 11)
                    return 0;

                if (!isGalleryWallWindow && worldY > BaseFloorY && worldY <= TunnelCeilingY)
                {
                    // Timber mining props pinned to outer tunnel edges & ceiling corners (keeps 12-unit PathGrid open).
                    byte prop = SampleTunnelTimberProp(worldX, worldY, worldZ);
                    if (prop != 0)
                        return prop;

                    return 0;
                }

                // Expose reinforced floor slab inside tunnels if column dipped in a crater or portal mouth.
                if (worldY == BaseFloorY && groundY >= BaseFloorY)
                    return ((worldX ^ worldZ) & 1) == 0 ? (byte)BlockID.STONE_BRICK_1 : (byte)BlockID.DARK_DESERT_1;
            }

            // 2. Above-ground 3D structures: suspended bridges, gallery battlements, bunkers, skylight rims.
            if (worldY > groundY && worldY <= 47)
            {
                byte structure = Sample3DStructures(worldX, worldY, worldZ, symZ, groundY, col.blockKind);
                if (structure != 0)
                    return structure;
            }

            if (worldY > groundY)
                return 0;

            // 3. Surface and layered mountain geology.
            return SampleGroundAndGeology(worldX, worldY, worldZ, groundY, col.blockKind, rule.seed);
        }

        static bool IsInsideCatacombSystem(
            int x,
            int symZ,
            int worldZ,
            out bool isGalleryWallWindow,
            out bool isSkylightShaft)
        {
            isGalleryWallWindow = false;
            isSkylightShaft = false;

            bool inWestMain = x >= 186 && x <= 198 && worldZ >= 90 && worldZ <= 428;
            bool inEastMain = x >= 306 && x <= 318 && worldZ >= 90 && worldZ <= 428;

            // 3 wide cross-cuts on each side aligned to PathGrid Z lanes: base mouth (96/420), mid (192/324), center (252/264).
            // Center cross-cut stops at dz <= 12 (Z=247..271) so the main bridge end piers (dz >= 13) rest solidly on the gorge floor.
            bool inCrossCutZ = (symZ >= 90 && symZ <= 103)
                             || (symZ >= 186 && symZ <= 201)
                             || math.abs(worldZ - ArenaCenterZ) <= 12;
            bool inWestCross = inCrossCutZ && x >= 186 && x <= 224;
            bool inEastCross = inCrossCutZ && x >= 276 && x <= 318;

            bool inTunnel = inWestMain || inEastMain || inWestCross || inEastCross;

            // Daylight ventilation shafts dropping vertically through the mountain roof into the catacombs.
            if ((x >= 190 && x <= 194 || x >= 310 && x <= 314)
                && ((symZ >= 130 && symZ <= 134) || (symZ >= 220 && symZ <= 224)))
            {
                isSkylightShaft = true;
                return true;
            }

            if (inTunnel)
                return true;

            // Arrow-slit gallery windows connecting main tunnel out to the canyon wall.
            bool inWindowZ = (symZ >= 148 && symZ <= 154) || (symZ >= 222 && symZ <= 228);
            if (inWindowZ && ((x > 198 && x <= 216) || (x >= 284 && x < 306)))
            {
                isGalleryWallWindow = true;
                return true;
            }

            return false;
        }

        static byte SampleTunnelTimberProp(int x, int y, int z)
        {
            // Timber support arches every 12 blocks along the main tunnels on outermost wall columns (X=186/198 & 306/318).
            bool onWestRim = x == 186 || x == 198;
            bool onEastRim = x == 306 || x == 318;
            if ((onWestRim || onEastRim) && (z % 12 == 0))
            {
                if (y <= TunnelCeilingY)
                    return (byte)BLOCKS.WOOD;
            }

            if (((x >= 186 && x <= 198) || (x >= 306 && x <= 318)) && (z % 12 == 0) && y == TunnelCeilingY)
                return (byte)BLOCKS.WOODEN_PLANK;

            return 0;
        }

        static byte Sample3DStructures(int x, int y, int z, int symZ, int groundY, byte zone)
        {
            // Protect sky strictly above both spawn bays (R=26 around 59 & 460).
            if (symZ <= 88)
                return 0;

            int relY = y - groundY;

            // A. Skylight shaft rim collars on top of mountain cliffs (prevents accidental blind drops).
            if (relY == 1 && ((x >= 189 && x <= 195) || (x >= 309 && x <= 315)))
            {
                bool nearShaftA = symZ >= 129 && symZ <= 135 && !(x >= 190 && x <= 194 && symZ >= 130 && symZ <= 134) && !(x >= 310 && x <= 314 && symZ >= 130 && symZ <= 134);
                bool nearShaftB = symZ >= 219 && symZ <= 225 && !(x >= 190 && x <= 194 && symZ >= 220 && symZ <= 224) && !(x >= 310 && x <= 314 && symZ >= 220 && symZ <= 224);
                if (nearShaftA || nearShaftB)
                    return (byte)BLOCKS.WOOD;
            }

            // B. Suspended Bridges spanning across the gorge at y = 20..22 (clear y=7..19 floor underneath!).
            if (x >= 214 && x <= 286 && y >= 7 && y <= 26)
            {
                // B1. Forward Outpost Suspended Bridges: symZ in [160..176] (covers PathGrid Z=168 & Z=348).
                bool onOutpostBridge = symZ >= 160 && symZ <= 176;
                if (onOutpostBridge)
                {
                    bool isBridgeEdgeZ = symZ == 160 || symZ == 176;
                    bool isPierColumnX = (x >= 215 && x <= 217) || (x >= 283 && x <= 285);

                    if (isPierColumnX && (symZ <= 162 || symZ >= 174) && y <= 21)
                        return (y % 4 == 0) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;

                    if (y == 20 && (isBridgeEdgeZ || (x % 8 == 0)))
                        return (byte)BLOCKS.WOOD;
                    if (y == 21 && (isBridgeEdgeZ || (symZ == 161 || symZ == 175) || (x & 3) == 0))
                        return (byte)BLOCKS.WOOD;
                    if (y == 22)
                        return (isBridgeEdgeZ || (x % 10 == 0)) ? (byte)BlockID.IRON : (byte)BLOCKS.WOODEN_PLANK;
                    if ((y == 23 || (y == 24 && (x % 4 < 2))) && isBridgeEdgeZ)
                        return (y == 24) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
                }

                // B2. Central Bastion Bridge: dzCenter <= 16 (Z in [243..275], covers PathGrid Z=252 & Z=264).
                int dzCenter = math.abs(z - ArenaCenterZ);
                if (dzCenter <= 16)
                {
                    bool isEdgeZ = dzCenter >= 15;
                    bool isPierX = (x >= 215 && x <= 218) || (x >= 282 && x <= 285);

                    if (isPierX && dzCenter >= 13 && y <= 21)
                        return (y % 4 == 0) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;

                    if (y == 20 && (isEdgeZ || dzCenter == 0 || (x % 8 == 0)))
                        return (byte)BlockID.IRON;
                    if (y == 21 && (dzCenter >= 14 || (x % 6 == 0)))
                        return (byte)BLOCKS.WOOD;
                    if (y == 22)
                    {
                        if (isEdgeZ || (math.abs(x - ArenaCenterX) <= 6 && dzCenter <= 6))
                            return (byte)BlockID.IRON;
                        return ((x + z) % 4 == 0) ? (byte)BlockID.STONE_BRICK_1 : (byte)BLOCKS.WOODEN_PLANK;
                    }

                    // Crenellated iron-stone parapet on North/South edges of central bridge.
                    if (dzCenter == 16 && (y == 23 || (y == 24 && (x % 4 < 2))))
                        return (y == 24) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;

                    // Corner watchtower pillars on bridge ends (outside walking lanes X=220..280).
                    if ((x <= 219 || x >= 281) && dzCenter >= 14 && y >= 23 && y <= 25)
                        return (y == 25) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
                }
            }

            // C. Upper Cliff Gallery edge parapets (symZ in [154..259], leaving bridge mouths open).
            if (zone == GorgeZone.UpperTerrace && relY >= 1 && relY <= 2)
            {
                bool onInnerGalleryEdge = x == 213 || x == 214 || x == 286 || x == 287;
                bool atBridgeMouth = (symZ >= 160 && symZ <= 176) || math.abs(z - ArenaCenterZ) <= 16;
                if (onInnerGalleryEdge && !atBridgeMouth && (relY == 1 || (symZ % 4 < 2)))
                    return (relY == 2) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
            }

            // D. Timber safety curb along ascending ramp edge overlooking the gorge drop.
            if (zone == GorgeZone.TerraceRamp && relY == 1 && (x == 214 || x == 286))
                return (byte)BLOCKS.WOODEN_PLANK;

            // E. Lower Gorge Floor tactical barricades, bunkers, and supply crates (keeps X=245..257, 228, 276 open).
            if (zone == GorgeZone.GorgeFloor && relY >= 1 && relY <= 5)
            {
                // Forward fortified bunkers at symZ in [124..131] framing center rush corridor.
                if (symZ >= 124 && symZ <= 131)
                {
                    bool inLeftBunker = x >= 236 && x <= 244;
                    bool inRightBunker = x >= 258 && x <= 266;
                    if (inLeftBunker || inRightBunker)
                    {
                        if (relY == 4)
                            return (byte)BLOCKS.WOOD;
                        if (symZ <= 126 && (relY <= 2 || x == 236 || x == 244 || x == 258 || x == 266))
                            return (relY == 3) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
                    }
                }

                // Mid-field cover crates & stone blocks at symZ in [208..213], keeping X=228, 252, 276 lanes clear.
                if (symZ >= 208 && symZ <= 213 && relY <= 2)
                {
                    if ((x >= 235 && x <= 243) || (x >= 259 && x <= 268))
                        return ((x + symZ) % 3 == 0) ? (byte)BLOCKS.WOOD : (byte)BLOCKS.WOODEN_PLANK;
                }
            }

            return 0;
        }

        static byte SampleGroundAndGeology(
            int x,
            int y,
            int z,
            int groundY,
            byte zone,
            uint seed)
        {
            int depth = groundY - y;

            // Ramp & gallery masonry decks (keep sides free of red glowing ores).
            if (zone == GorgeZone.TerraceRamp || zone == GorgeZone.UpperTerrace)
            {
                if (depth == 0)
                    return (x == 212 || x == 288 || (z % 12 == 0)) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
                if (depth <= 2)
                    return (byte)BlockID.DESERT_DIRT_3;
                return ((x + y) % 4 == 0) ? (byte)BlockID.STONE_BRICK_1 : (byte)BlockID.DARK_DESERT_1;
            }

            // Mountain cliff walls: layered dark slate/ochre rock with sparse frost caps only on distant outer peaks (never coating the inner ridge).
            if (zone == GorgeZone.CliffWall)
            {
                if (depth == 0 && y >= 45 && (x < 44 || x > 468 || z < 44 || z > 468))
                {
                    if (DesertConfrontationTerrain.Fbm2D(x * 0.08f, z * 0.08f, seed ^ 0x5511u) > 0.45f)
                        return (byte)BlockID.SNOW;
                }

                if (depth >= 16 && y <= 20)
                    return DesertConfrontationTerrain.SampleDeepOreOrStone(x, y, z, seed);

                return SampleGorgeStrata(x, y, z, seed);
            }

            // Spawn landing bay stone-and-iron circular platform.
            if (zone == GorgeZone.SpawnPad && depth <= 1)
            {
                int dxS = math.abs(x - ArenaCenterX);
                int dzS = z < ArenaCenterZ ? math.abs(z - 59) : math.abs(z - 460);
                int r2 = (dxS * dxS) + (dzS * dzS);
                if (r2 <= 144)
                {
                    if (r2 >= 100)
                        return (byte)BlockID.IRON;
                    if (dxS <= 1 || dzS <= 1)
                        return (byte)BlockID.STONE_BRICK_1;
                    return ((x ^ z) & 2) == 0 ? (byte)BlockID.DARK_DESERT_1 : (byte)BlockID.DESERT_DIRT_3;
                }
            }

            // Scorched battle craters on the gorge floor.
            if (zone == GorgeZone.Crater && depth <= 1)
            {
                uint h = DesertConfrontationTerrain.Hash3(x, y, z, seed);
                return (h & 7u) == 0u ? (byte)BLOCKS.ORE_COAL : (byte)BlockID.DARK_DESERT_1;
            }

            // Coherent FBM basalt/slate gorge floor (no 1x1 speckle).
            if (depth <= 1)
            {
                float floorN = DesertConfrontationTerrain.Fbm2D(x * 0.06f, z * 0.06f, seed ^ 0x4A19u);
                if (floorN < 0.45f)
                    return (byte)BlockID.DARK_DESERT_1;
                if (floorN < 0.78f)
                    return (byte)BlockID.DESERT_DIRT_3;
                return (byte)BlockID.STONE;
            }

            if (depth <= 3)
                return ((DesertConfrontationTerrain.Hash3(x, y, z, seed) & 3u) == 0u) ? (byte)BlockID.STONE : (byte)BlockID.DESERT_DIRT_3;

            return DesertConfrontationTerrain.SampleDeepOreOrStone(x, y, z, seed);
        }

        static byte SampleGorgeStrata(int x, int y, int z, uint seed)
        {
            float wave = math.sin(x * 0.04f) * 1.2f + math.cos(z * 0.04f) * 1.2f;
            int band = ((int)math.floor(y + wave)) % 9;
            if (band < 0) band += 9;

            switch (band)
            {
                case 0:
                case 1:
                    return (byte)BlockID.DARK_DESERT_1;
                case 2:
                case 3:
                    return (byte)BlockID.DESERT_DIRT_3;
                case 4:
                    return (byte)BlockID.STONE;
                case 5:
                    return (byte)BlockID.DESERT_3;
                case 6:
                    return (byte)BlockID.DESERT_DIRT_1;
                case 7:
                    return (byte)BlockID.DESERT_2;
                default:
                    return (byte)BlockID.STONE_BRICK_1;
            }
        }

        static float EvaluateCrater(int x, int symZ, int cx, int cz, float radius)
        {
            float dx = x - cx;
            float dz = symZ - cz;
            float d = math.sqrt(dx * dx + dz * dz);
            if (d >= radius)
                return 0f;

            return 1f - math.smoothstep(2f, radius, d);
        }
    }
}
