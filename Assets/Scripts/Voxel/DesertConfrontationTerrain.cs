using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Legacy.Voxel
{
    public enum MapTerrainStyle : byte
    {
        HeightmapDefault = 0,
        DesertCanyonConfrontation = 1,
        NoVariantsGorge = 2,
        RedRockCanyon = 3,
        Tomb = 4,
        MoonlitValley = 5,
        MiniPylons = 6,
        ColdGlacier = 7,
        JungleShrine = 8
    }

    // Stored in MapColumnData.blockKind for DesertCanyonConfrontation columns.
    internal static class CanyonZone
    {
        public const byte OpenDesert = 0;
        public const byte CanyonRim = 1;
        public const byte SpawnPad = 2;
        public const byte FlankTerrace = 3;
        public const byte DryRiverbed = 4;
        public const byte OutpostPad = 5;
        public const byte CitadelPad = 6;
        public const byte Crater = 7;
        public const byte CitadelRamp = 8;
    }

    /// <summary>
    /// Precomputes base elevation, ramps, riverbed, craters, and zone metadata per (x, z) column
    /// for the "Противостояние" (Desert Canyon) arena cleanly inside Burst.
    /// </summary>
    [BurstCompile]
    public struct PrepareDesertConfrontationColumnsJob : IJobParallelFor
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

            DesertConfrontationTerrain.ComputeColumn(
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
    /// Deterministic, Burst-compatible 3D voxel arena generator for "Противостояние".
    /// Builds canyon terraces, ramps, arches, bunkers with embrasures, ruins, crates, craters,
    /// and layered underground geology (sand -> clay/sandstone -> stone/gravel -> ores).
    /// Guaranteed identical across chunk borders and neighbor padding queries.
    /// </summary>
    public static class DesertConfrontationTerrain
    {
        public const int BaseArenaY = 16;
        public const int FlankTerraceY = 22;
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
            float baseN = Fbm2D(x * 0.016f, z * 0.016f, seed);
            float detailN = Fbm2D(x * 0.055f + 17.3f, z * 0.055f - 9.1f, seed ^ 0x51A7u);

            // Gentle, character-controller-friendly desert floor (15..17.8) so bots/players don't snag constantly.
            float h = BaseArenaY + (baseN - 0.5f) * 2.4f + (detailN - 0.5f) * 0.7f;
            zone = CanyonZone.OpenDesert;

            // Symmetrical mirror coordinate along combat axis Z around ArenaCenterZ (259).
            int symZ = z <= ArenaCenterZ ? z : (2 * ArenaCenterZ - z);
            int distFromSpawnOneSq = (x - ArenaCenterX) * (x - ArenaCenterX) + (z - 59) * (z - 59);
            int distFromSpawnTwoSq = (x - ArenaCenterX) * (x - ArenaCenterX) + (z - 460) * (z - 460);

            // Dry winding riverbed cutting across mid-field (|z - 259| < 36).
            float riverBend = math.sin((x - ArenaCenterX) * 0.025f) * 11f;
            float riverDist = math.abs((z - ArenaCenterZ) - riverBend);
            if (riverDist < 36f)
            {
                float t = 1f - math.smoothstep(12f, 36f, riverDist);
                h -= t * 2.6f;
                if (riverDist < 26f)
                    zone = CanyonZone.DryRiverbed;
            }

            // Old battle craters in mid-arena approaches (symmetrical around Z=259 and flanking lanes).
            float craterDrop = EvaluateCrater(x, symZ, 168, 178, 14f)
                             + EvaluateCrater(x, symZ, 336, 198, 12f);
            if (craterDrop > 0.05f)
            {
                h -= craterDrop * 2.4f;
                zone = CanyonZone.Crater;
            }

            // Raised side canyon balconies (West & East) + ramps at Z ends and center.
            float flankBlend = EvaluateFlankTerrace(x, symZ, out bool onFlankPlateau);
            if (flankBlend > 0f)
            {
                float terraceTarget = FlankTerraceY + (detailN - 0.5f) * 0.45f;
                h = math.lerp(h, terraceTarget, flankBlend);
                if (onFlankPlateau)
                    zone = CanyonZone.FlankTerrace;
            }

            // Central Citadel foundation pad: flat, clean floor at y = 16 for indoor combat & 4 gates.
            int dxCit = math.abs(x - ArenaCenterX);
            int dzCit = math.abs(z - ArenaCenterZ);
            if (dxCit <= 35 && dzCit <= 31)
            {
                h = BaseArenaY;
                zone = CanyonZone.CitadelPad;
            }

            // Offset symmetrical ramps ascending onto the Citadel roof (y = 28) without blocking any of the 4 gates!
            // West ramp: X in [175..215], Z in [231..243]; East mirror ramp: X in [285..325], Z in [275..287].
            bool onWestRamp = x >= 175 && x <= 215 && z >= 231 && z <= 243;
            bool onEastRamp = x >= 285 && x <= 325 && z >= 275 && z <= 287;
            if (onWestRamp)
            {
                float t = math.saturate((x - 175f) / 40f);
                h = math.max(h, math.lerp(BaseArenaY, 28f, t));
                zone = CanyonZone.CitadelRamp;
            }
            else if (onEastRamp)
            {
                float t = math.saturate((325f - x) / 40f);
                h = math.max(h, math.lerp(BaseArenaY, 28f, t));
                zone = CanyonZone.CitadelRamp;
            }

            // Forward outpost foundations (Z ~ 131 & 387): flat base level y = 16 for arches and bunkers.
            if (math.abs(symZ - 131) <= 12 && ((x >= 128 && x <= 182) || (x >= 216 && x <= 284) || (x >= 322 && x <= 376)))
            {
                h = BaseArenaY;
                zone = CanyonZone.OutpostPad;
            }

            // Multi-tiered outer canyon cliffs framing the 512x512 arena (replaces flat white brush rim).
            int edgeDist = math.min(math.min(x, (mapWidth - 1) - x), math.min(z, (mapHeight - 1) - z));
            if (edgeDist < 48)
            {
                float ridgeNoise = Fbm2D(x * 0.045f + 3.7f, z * 0.045f - 11.4f, seed ^ 0xA3C9u);
                float cragNoise = Fbm2D(x * 0.11f, z * 0.11f, seed ^ 0x7E1Du);
                float maxWall = math.min(heightMap - 2f, 46.5f);

                float cliffDist = edgeDist + (ridgeNoise - 0.5f) * 14f;
                float cliffT = 1f - math.smoothstep(14f, 44f, cliffDist);
                float terraced = math.floor(cliffT * 6f) / 6f;
                float cliffTarget = math.lerp(h, maxWall - (1f - cragNoise) * 4.5f, math.lerp(cliffT, terraced, 0.35f));

                if (edgeDist < 14)
                    cliffTarget = math.max(cliffTarget, maxWall - 3f + cragNoise * 2.5f);

                if (cliffTarget > h)
                {
                    h = cliffTarget;
                    zone = CanyonZone.CanyonRim;
                }
            }

            // Safe landing pads at SpawnOne (250, 59) & SpawnTwo (250, 460) applied AFTER cliff foothills
            // so bots dropping inside R=18 never collide with South canyon cliff slopes, forming a clean alcove.
            if (distFromSpawnOneSq <= 961 || distFromSpawnTwoSq <= 961) // R = 31
            {
                float rDist = math.sqrt(math.min(distFromSpawnOneSq, distFromSpawnTwoSq));
                float padBlend = 1f - math.smoothstep(22f, 31f, rDist);
                h = math.lerp(h, BaseArenaY, padBlend);
                if (rDist <= 22f)
                    zone = CanyonZone.SpawnPad;
            }

            groundY = math.clamp(h, 4f, heightMap - 1.5f);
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

            // Solid outer perimeter canyon boundary outside [0..mapWidth).
            if (worldX < 0 || worldX >= rule.mapWidth || worldZ < 0 || worldZ >= rule.mapHeight)
            {
                if (worldY >= rule.wallTopY)
                    return 0;

                return SampleSedimentaryStrata(worldX, worldY, worldZ, rule.seed);
            }

            MapColumnData col = columns[(worldZ * rule.mapWidth) + worldX];
            int groundY = (int)math.floor(col.solidHeight);

            // 1. Check 3D above-ground architectural structures FIRST (arches, Citadel bunker, roofs, battlements, crates).
            if (worldY > groundY && worldY <= 34)
            {
                byte structure = Sample3DStructures(worldX, worldY, worldZ, groundY, col.blockKind);
                if (structure != 0)
                    return structure;
            }

            if (worldY > groundY)
                return 0;

            // 2. Surface and layered underground geology (rewards explosions/craters with rich strata & ores).
            return SampleGroundAndGeology(worldX, worldY, worldZ, groundY, col.blockKind, rule.seed, in mainIds);
        }

        static byte Sample3DStructures(int x, int y, int z, int groundY, byte zone)
        {
            int symZ = z <= ArenaCenterZ ? z : (2 * ArenaCenterZ - z);
            int relY = y - groundY;

            // A. Central Citadel-Bunker: X in [216..284], Z in [229..289], floor y = 16, ceiling at y = 27..28.
            int dxCit = math.abs(x - ArenaCenterX);
            int dzCit = math.abs(z - ArenaCenterZ);
            if (dxCit <= 34 && dzCit <= 30)
            {
                int localY = y - BaseArenaY; // > 0 above floor

                bool onOuterWallX = dxCit >= 31 && dxCit <= 34;
                bool onOuterWallZ = dzCit >= 27 && dzCit <= 30;
                bool isNorthSouthGate = dxCit <= 12; // 25-block wide clear doorway
                bool isWestEastGate = dzCit <= 12;   // 25-block wide clear doorway (matches PathGrid z=252 & 264 lanes)
                bool inCornerTower = dxCit >= 26 && dzCit >= 22;

                // Ramp roof-entry cutouts on West (x=216..219, z=231..243) & East (x=281..284, z=275..287)
                // so players/bots walk cleanly from the exterior ramps onto the y=28 Citadel roof.
                bool isWestRampEntry = x >= 216 && x <= 219 && z >= 231 && z <= 243;
                bool isEastRampEntry = x >= 281 && x <= 284 && z >= 275 && z <= 287;
                bool isRampEntry = isWestRampEntry || isEastRampEntry;

                // Walls up to y=26 (10 blocks high inside), leaving wide doorways and side firing embrasures open.
                if ((onOuterWallX || onOuterWallZ) && localY >= 1 && localY <= 10)
                {
                    bool openForDoorway = (onOuterWallZ && isNorthSouthGate && localY <= 9)
                                       || (onOuterWallX && isWestEastGate && localY <= 9);
                    bool isEmbrasure = !inCornerTower && localY >= 3 && localY <= 5
                                    && ((onOuterWallZ && dxCit >= 17 && dxCit <= 23)
                                     || (onOuterWallX && dzCit >= 15 && dzCit <= 19));

                    if (!openForDoorway && !isEmbrasure)
                    {
                        if (inCornerTower)
                            return (localY % 4 == 0) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
                        return (localY == 10 || dxCit == 13 || dzCit == 11) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
                    }
                }

                // 3D Roof deck at y = 27..28 with a central open skylight crater (r = 10) so sunlight pours inside!
                int rCenterSq = (dxCit * dxCit) + (dzCit * dzCit);
                if ((localY == 11 || localY == 12) && rCenterSq > 100)
                {
                    bool onSkylightRim = rCenterSq <= 128;
                    if (onSkylightRim)
                        return (byte)BlockID.IRON;
                    if (localY == 11)
                        return ((x + z) & 3) == 0 ? (byte)BlockID.IRON : (byte)BLOCKS.WOODEN_PLANK;
                    return ((dxCit <= 14 || dzCit <= 12) && (dxCit >= 12 || dzCit >= 10))
                        ? (byte)BlockID.STONE_BRICK_1
                        : (byte)BlockID.IRON;
                }

                // Roof battlements & corner towers (localY 13..15), keeping ramp entrances clear.
                if (!isRampEntry)
                {
                    if (inCornerTower && localY >= 13 && localY <= 15 && (dxCit == 34 || dzCit == 30 || dxCit == 26 || dzCit == 22))
                    {
                        if (localY < 15 || (((x + z) & 1) == 0))
                            return (localY == 13) ? (byte)BlockID.IRON : (byte)BlockID.STONE_BRICK_1;
                    }
                    else if ((onOuterWallX && dxCit == 34 || onOuterWallZ && dzCit == 30) && localY >= 13 && localY <= 14)
                    {
                        if (localY == 13 || ((x + z) % 4 < 2))
                            return (byte)BlockID.STONE_BRICK_1;
                    }
                }

                // Interior wooden crate clusters for indoor cover inside the Citadel.
                if (localY >= 1 && localY <= 2 && dxCit >= 16 && dxCit <= 18 && dzCit >= 10 && dzCit <= 12)
                    return (byte)BLOCKS.WOODEN_PLANK;
            }

            // Ramp edge curb trim (wooden planks on outer side edge of Citadel ramps for readability).
            if (relY == 1 && ((x >= 175 && x <= 215 && (z == 231 || z == 243)) || (x >= 285 && x <= 325 && (z == 275 || z == 287))))
                return (byte)BLOCKS.WOODEN_PLANK;

            // B. Symmetrical Forward Fortified Outposts & Overhead Arch Bridges at symZ ~ 131 (both sides).
            int dzOut = math.abs(symZ - 131);
            if (dzOut <= 5)
            {
                int localY = y - BaseArenaY;
                // Central Gatehouse Arch: X in [220..280], opening X in [239..261] (23 blocks wide, 9 high).
                if (x >= 220 && x <= 280 && localY >= 1 && localY <= 13)
                {
                    bool isLeftTower = x <= 238;
                    bool isRightTower = x >= 262;
                    bool isOverheadBridge = x > 238 && x < 262 && localY >= 10 && localY <= 11;
                    bool isBridgeParapet = x > 238 && x < 262 && localY == 12 && (dzOut == 5 || dzOut == 4) && ((x & 3) < 2);

                    if (isOverheadBridge)
                        return localY == 10 ? (byte)BLOCKS.WOOD : (byte)BLOCKS.WOODEN_PLANK;

                    if (isBridgeParapet)
                        return (byte)BlockID.STONE_BRICK_1;

                    if (isLeftTower || isRightTower)
                    {
                        bool towerHollow = (x >= 224 && x <= 234 || x >= 266 && x <= 276) && dzOut <= 2 && localY <= 8;
                        bool towerDoor = dzOut <= 2 && (x == 238 || x == 262) && localY <= 6;
                        if (!towerHollow && !towerDoor)
                        {
                            if (localY == 9 && dzOut <= 3)
                                return (byte)BLOCKS.WOOD;
                            if (localY <= 11)
                            {
                                bool isCornerBeam = (x == 220 || x == 238 || x == 262 || x == 280) && dzOut >= 4;
                                if (isCornerBeam)
                                    return (byte)BLOCKS.WOOD;
                                return (localY <= 3 || localY == 8) ? (byte)BlockID.DESERT_1 : (byte)BlockID.STONE_BRICK_1;
                            }
                            if (localY == 12 && (dzOut >= 4 || x == 220 || x == 238 || x == 262 || x == 280) && (((x + z) & 1) == 0))
                                return (byte)BlockID.STONE_BRICK_1;
                        }
                    }
                }

                // Flanking Outpost Bunkers / Parapets at X in [132..176] and [328..372].
                bool inLeftBunker = x >= 132 && x <= 176;
                bool inRightBunker = x >= 324 && x <= 368;
                if ((inLeftBunker || inRightBunker) && dzOut <= 4 && localY >= 1 && localY <= 7)
                {
                    int localBx = inLeftBunker ? (x - 132) : (368 - x);
                    if (localY == 6 && localBx >= 8 && localBx <= 36)
                        return (localBx & 3) == 0 ? (byte)BLOCKS.WOOD : (byte)BLOCKS.WOODEN_PLANK;

                    if (localY <= 5)
                    {
                        bool isPillar = localBx == 0 || localBx == 22 || localBx == 44;
                        if (isPillar && dzOut >= 3)
                            return (byte)BLOCKS.WOOD;

                        bool frontWall = dzOut >= 3 && (localY <= 2 || (localY <= 5 && ((localBx % 11) < 5)));
                        if (frontWall && localBx != 22)
                            return (localY == 1 || localY == 4) ? (byte)BlockID.DESERT_1 : (byte)BlockID.STONE_BRICK_1;
                    }
                }
            }

            // C. Mid-field ruined arches, pillars, and destructible wooden cover crates (symZ ~ 184).
            int dzMid = math.abs(symZ - 184);
            if (dzMid <= 4 && relY >= 1 && relY <= 8)
            {
                bool leftArch = x >= 186 && x <= 204;
                bool rightArch = x >= 296 && x <= 314;
                if ((leftArch || rightArch) && dzMid <= 2)
                {
                    int ax = leftArch ? (x - 186) : (314 - x);
                    bool isLeftPier = ax <= 3;
                    bool isRightPier = ax >= 15;
                    bool isLintel = relY >= 6 && relY <= 7 && (relY == 6 || ax <= 13);
                    if ((isLeftPier && relY <= 8) || (isRightPier && relY <= 7) || isLintel)
                        return (ax == 0 || ax == 18 || relY == 7) ? (byte)3 : (byte)BlockID.STONE_BRICK_1;
                }

                if (x >= 232 && x <= 238 && dzMid <= 1 && relY <= 2)
                    return (byte)BLOCKS.WOODEN_PLANK;
                if (x >= 262 && x <= 268 && dzMid <= 1 && relY <= 3 && !(x == 268 && relY == 3))
                    return (relY == 3 || x == 262) ? (byte)BLOCKS.WOOD : (byte)BLOCKS.WOODEN_PLANK;
            }

            // D. Flank Terrace battlements along inner edge of flank balconies.
            if (zone == CanyonZone.FlankTerrace && relY >= 1 && relY <= 3)
            {
                bool onInnerWestEdge = x >= 109 && x <= 112;
                bool onInnerEastEdge = x >= 388 && x <= 391;
                if ((onInnerWestEdge || onInnerEastEdge) && symZ >= 120 && symZ <= 240)
                {
                    int seg = symZ % 20;
                    if (seg < 12 && (relY <= 2 || (seg >= 2 && seg <= 9 && (seg & 3) < 2)))
                        return (relY == 3) ? (byte)BlockID.DESERT_1 : (byte)BlockID.STONE_BRICK_1;
                }
            }

            // E. Low weathered sandstone outcrops on distant flanks (avoid 1x1 vertical sticks or blocking lanes).
            if (relY == 1 && zone == CanyonZone.OpenDesert && math.abs(x - ArenaCenterX) > 84 && math.abs(symZ - 185) > 28)
            {
                if (ValueNoise2D(x * 0.22f, z * 0.22f, 0x9931u) > 0.87f)
                    return (byte)BlockID.DESERT_1;
            }

            return 0;
        }

        static byte SampleGroundAndGeology(
            int x,
            int y,
            int z,
            int groundY,
            byte zone,
            uint seed,
            in NativeArray<byte> mainIds)
        {
            if (zone == CanyonZone.CanyonRim)
                return SampleSedimentaryStrata(x, y, z, seed);

            int depth = groundY - y;

            // Citadel exterior ramps: clean masonry steps & sandstone fill (never expose bright red ore on ramp sides).
            if (zone == CanyonZone.CitadelRamp)
            {
                if (depth == 0)
                    return (byte)BlockID.STONE_BRICK_1;
                if (depth <= 2)
                    return (byte)BlockID.DESERT_3;
                return ((y + x) % 4 == 0) ? (byte)BlockID.STONE_BRICK_1 : (byte)BlockID.DESERT_1;
            }

            // Spawn pad circular stone-and-sandstone courtyard medallion (avoids harsh flat grey slab).
            if (zone == CanyonZone.SpawnPad && depth <= 1)
            {
                int dxS = math.abs(x - ArenaCenterX);
                int dzS = z < ArenaCenterZ ? math.abs(z - 59) : math.abs(z - 460);
                int r2 = (dxS * dxS) + (dzS * dzS);
                if (r2 <= 121)
                {
                    if (r2 >= 96)
                        return (byte)BlockID.STONE_BRICK_1;
                    if (dxS <= 1 || dzS <= 1)
                        return (r2 <= 16) ? (byte)BlockID.IRON : (byte)BlockID.DESERT_1;
                    if (r2 >= 25 && r2 <= 36)
                        return (byte)BLOCKS.WOODEN_PLANK;
                    return (byte)BlockID.DESERT_2;
                }
            }

            // Citadel floor paving.
            if (zone == CanyonZone.CitadelPad && depth == 0)
            {
                int dxC = math.abs(x - ArenaCenterX);
                int dzC = math.abs(z - ArenaCenterZ);
                if ((dxC + dzC) % 6 == 0)
                    return (byte)BlockID.DARK_DESERT_1;
                return ((x ^ z) & 1) == 0 ? (byte)3 : (byte)BlockID.STONE_BRICK_1;
            }

            // Scorched crater beds.
            if (zone == CanyonZone.Crater && depth <= 1)
            {
                uint h = Hash3(x, y, z, seed);
                return (h & 7u) == 0u ? (byte)BLOCKS.ORE_COAL : (byte)BlockID.DARK_DESERT_1;
            }

            // Topsoil desert surface (0..1 blocks deep) — coherent dune/riverbed patches so Greedy Mesher merges cleanly.
            if (depth <= 1)
            {
                if (zone == CanyonZone.DryRiverbed)
                {
                    float bedN = Fbm2D(x * 0.085f + 4.1f, z * 0.085f - 2.7f, seed ^ 0x2F41u);
                    if (bedN < 0.42f)
                        return (byte)BLOCKS.GRAVEL;
                    return (bedN < 0.78f) ? (byte)BlockID.DESERT_DIRT_2 : (byte)BlockID.DESERT_2;
                }

                if (zone == CanyonZone.FlankTerrace)
                {
                    float terrN = Fbm2D(x * 0.08f, z * 0.08f, seed ^ 0x6113u);
                    return (terrN < 0.36f) ? (byte)BlockID.DESERT_1 : (byte)BlockID.DESERT_2;
                }

                return PickDesertSand(x, y, z, seed, in mainIds);
            }

            // Subsurface clay/sandstone transition (2..4 blocks deep).
            if (depth <= 4)
            {
                uint h = Hash3(x, y, z, seed ^ 0x42A1u);
                if ((h & 3u) == 0u)
                    return (byte)BlockID.DESERT_1;
                if ((h & 3u) == 1u)
                    return (byte)BlockID.DESERT_3;
                return (byte)BlockID.DESERT_DIRT_1;
            }

            // Deep bedrock / quarry strata revealed in deep explosions: stone, cobblestone, gravel & rare ore veins.
            return SampleDeepOreOrStone(x, y, z, seed);
        }

        internal static byte SampleDeepOreOrStone(int x, int y, int z, uint seed)
        {
            uint oreHash = Hash3(x >> 1, y >> 1, z >> 1, seed ^ 0xBEEF1234u);
            uint veinCheck = oreHash % 64u;
            if (veinCheck == 0u)
                return (byte)BLOCKS.SALTPETER;
            if (veinCheck <= 2u)
                return 30; // Iron ore
            if (veinCheck <= 5u)
                return (byte)BLOCKS.ORE_COAL;
            if (veinCheck <= 12u)
                return (byte)BLOCKS.GRAVEL;

            uint stoneHash = Hash3(x, y, z, seed);
            return (stoneHash & 3u) == 0u ? (byte)3 : (byte)BlockID.STONE;
        }

        static byte SampleSedimentaryStrata(int x, int y, int z, uint seed)
        {
            float wave = math.sin(x * 0.045f) * 1.4f + math.cos(z * 0.045f) * 1.4f;
            int band = ((int)math.floor(y + wave)) % 8;
            if (band < 0) band += 8;

            switch (band)
            {
                case 0:
                case 1:
                    return (byte)BlockID.DESERT_DIRT_3;
                case 2:
                    return (byte)BlockID.DARK_DESERT_1;
                case 3:
                case 4:
                    return (byte)BlockID.DESERT_1;
                case 5:
                    return (byte)BlockID.DESERT_3;
                case 6:
                    return (byte)BlockID.DESERT_2;
                default:
                    return (byte)BlockID.SAND_1;
            }
        }

        static byte PickDesertSand(int x, int y, int z, uint seed, in NativeArray<byte> mainIds)
        {
            // Coherent wind-swept dune patches instead of per-block noise speckle; dramatically improves readability & greedy batching.
            float patch = Fbm2D(x * 0.055f, z * 0.055f, seed ^ 0x19B5u)
                        + math.sin((x * 0.14f) + (z * 0.09f)) * 0.10f;

            if (patch < 0.56f)
                return (byte)BlockID.SAND_1;
            if (patch < 0.80f)
                return (byte)BlockID.DESERT_2;
            return (byte)BlockID.DESERT_DIRT_2;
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

        static float EvaluateFlankTerrace(int x, int symZ, out bool onPlateau)
        {
            onPlateau = false;
            int fx = x <= ArenaCenterX ? x : ((2 * ArenaCenterX) - x);
            if (fx < 38 || fx > 124 || symZ < 80 || symZ > 268)
                return 0f;

            float zFactor;
            if (symZ < 108)
                zFactor = math.saturate((symZ - 80f) / 28f);
            else if (symZ <= 236)
                zFactor = 1f;
            else
                zFactor = 1f - math.saturate((symZ - 236f) / 30f);

            float xFactor = (fx <= 110)
                ? math.saturate((fx - 38f) / 8f)
                : 1f - math.saturate((fx - 110f) / 14f);

            float combined = math.min(zFactor, xFactor);
            if (combined > 0.92f)
                onPlateau = true;

            return combined;
        }

        internal static uint Hash3(int x, int y, int z, uint seed)
        {
            uint h = math.hash(new int3(x, y, z)) ^ seed;
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return h;
        }

        internal static float Fbm2D(float x, float y, uint seed)
        {
            float v = 0f;
            float amp = 0.5f;
            float freq = 1f;
            for (int i = 0; i < 3; i++)
            {
                v += amp * ValueNoise2D(x * freq, y * freq, seed + (uint)(i * 101));
                freq *= 2.02f;
                amp *= 0.5f;
            }
            return v * (1f / 0.875f);
        }

        internal static float ValueNoise2D(float x, float y, uint seed)
        {
            int xi = (int)math.floor(x);
            int yi = (int)math.floor(y);
            float tx = x - xi;
            float ty = y - yi;
            float u = tx * tx * (3f - 2f * tx);
            float v = ty * ty * (3f - 2f * ty);

            float a = (Hash3(xi, 0, yi, seed) & 1023u) * (1f / 1023f);
            float b = (Hash3(xi + 1, 0, yi, seed) & 1023u) * (1f / 1023f);
            float c = (Hash3(xi, 0, yi + 1, seed) & 1023u) * (1f / 1023f);
            float d = (Hash3(xi + 1, 0, yi + 1, seed) & 1023u) * (1f / 1023f);

            float x1 = math.lerp(a, b, u);
            float x2 = math.lerp(c, d, u);
            return math.lerp(x1, x2, v);
        }
    }
}
