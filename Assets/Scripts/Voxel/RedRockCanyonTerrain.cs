using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Legacy.Voxel
{
    // Stored in MapColumnData.blockKind for RedRockCanyon columns.
    internal static class RedCanyonZone
    {
        public const byte Riverbed = 0;
        public const byte CanyonFloor = 1;
        public const byte CliffWall = 2;
        public const byte SpawnAlcove = 3;
        public const byte CliffShelf = 4;
        public const byte CliffRamp = 5;
        public const byte ButteMesa = 6;
    }

    /// <summary>
    /// Precomputes column height and geological zone metadata per (x, z) column
    /// for the "Каньон" (Red-Rock Winding Canyon) arena cleanly inside Burst.
    /// </summary>
    [BurstCompile]
    public struct PrepareRedRockCanyonColumnsJob : IJobParallelFor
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

            RedRockCanyonTerrain.ComputeColumn(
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
    /// Deterministic, Burst-compatible 3D voxel generator for "Каньон".
    /// Carves an S-curved red-sandstone main canyon (y=6) flanked by twin narrow slot canyons,
    /// monumental stratified butte mesas dividing each approach, outer stepped cliff shelves (y=18)
    /// linked by natural rocky ramps, rustic timber suspension bridges over the slot canyons,
    /// and a vaulted natural sandstone rock arch spanning the central confluence.
    /// Point-symmetric around (250, 259) for competitive balance and seamless across chunk borders.
    /// </summary>
    public static class RedRockCanyonTerrain
    {
        public const int BaseFloorY = 6;
        public const int ShelfY = 18;
        public const int ArchDeckY = 22;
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
            // Point-symmetric canonical coordinates so S-bends, buttes, slot canyons, and ramps mirror fairly.
            bool mirrored = z > ArenaCenterZ;
            int px = mirrored ? ((2 * ArenaCenterX) - x) : x;
            int pz = mirrored ? ((2 * ArenaCenterZ) - z) : z;

            float macroN = DesertConfrontationTerrain.Fbm2D(px * 0.024f + 3.1f, pz * 0.024f - 6.7f, seed ^ 0xA24Bu);
            float detailN = DesertConfrontationTerrain.Fbm2D(px * 0.068f - 4.5f, pz * 0.068f + 9.2f, seed ^ 0x5E19u);
            float rimWaveN = DesertConfrontationTerrain.Fbm2D(px * 0.014f + 11.4f, pz * 0.014f - 3.8f, seed ^ 0xC831u);
            float fluteN = DesertConfrontationTerrain.ValueNoise2D(px * 0.068f + 1.3f, pz * 0.068f - 2.1f, seed ^ 0x71D3u);

            float axisX = EvaluateMainSpineX(pz);
            float distMain = math.abs(px - axisX);

            // Narrow flanking West Slot Canyon branching off Spawn 1 amphitheater and rejoining center confluence.
            float slotDist = EvaluateSlotCanyonDist(px, pz);

            // Distance to the closest carved canyon passage (main meandering gorge or flanking slot canyon).
            float openDist = math.min(distMain, slotDist);

            // Smooth sculpted sandstone terraces (avoids high-frequency voxel stair-stepping).
            float cliffOffset = (macroN - 0.5f) * 8.0f + (fluteN - 0.5f) * 1.2f;
            float wallMetric = openDist + cliffOffset;

            // Default: dry winding canyon bottom.
            float h = BaseFloorY;
            zone = RedCanyonZone.CanyonFloor;

            // Central dry riverbed wash winding down the main canyon curve (kept >= 4 so PathGrid y=0 supports y=12).
            float riverDist = distMain + (macroN - 0.5f) * 5f;
            if (riverDist <= 9.5f && pz >= 82)
            {
                float bedT = 1f - math.smoothstep(3f, 9.5f, riverDist);
                h = BaseFloorY - bedT * 1.6f;
                zone = RedCanyonZone.Riverbed;
            }

            // Detect the isolated Red-Rock Butte Mesa rising between Main Gorge and West Slot Canyon (pz in [114..206]).
            bool inButteSpan = pz >= 112 && pz <= 208 && px >= 220 && px <= 262 && distMain >= 17f && slotDist >= 12f;

            // Towering terraced red-rock canyon walls enclosing the gorge & carving the central Butte Mesa.
            float mainCorridorRadius = pz <= 92 ? 27f : 23f;
            float activeThreshold = distMain <= slotDist ? mainCorridorRadius : 12.5f;

            if (wallMetric > activeThreshold)
            {
                // Undulating canyon rim skyline (38..48.5) breaks flat tabletop horizon into real mesa ridges.
                float skylineRim = math.min(heightMap - 1.5f, 38.5f + rimWaveN * 10.5f);
                float maxRim = inButteSpan ? (31.5f + rimWaveN * 4.5f) : skylineRim;
                float climbSpan = inButteSpan ? 10.5f : 20f;
                float climbT = math.saturate((wallMetric - activeThreshold) / climbSpan);

                // Stepped sedimentary canyon benches (characteristic Grand-Canyon cliff profile).
                float terraced = math.floor(climbT * 6f) / 6f;
                float benchBlend = math.lerp(climbT, terraced, 0.50f);
                float wallTarget = math.lerp(BaseFloorY, maxRim - (1f - detailN) * 3.4f, benchBlend);

                if (wallMetric > activeThreshold + climbSpan)
                    wallTarget = math.max(wallTarget, maxRim - 2.0f + detailN * 2.0f);

                h = wallTarget;
                zone = inButteSpan ? RedCanyonZone.ButteMesa : RedCanyonZone.CliffWall;
            }

            // North/South end canyon bowls enclosing behind both spawns (pz < 30).
            if (pz < 30)
            {
                float endT = 1f - math.smoothstep(6f, 29f, pz + (macroN - 0.5f) * 7f);
                float maxEndRim = math.min(heightMap - 1.5f, 38.5f + rimWaveN * 10.0f);
                float endTarget = math.lerp(BaseFloorY, maxEndRim - (1f - detailN) * 3.0f, endT);
                if (endTarget > h)
                {
                    h = endTarget;
                    zone = RedCanyonZone.CliffWall;
                }
            }

            // Mid-canyon Natural Cliff Shelf & Rocky Ascent Ramp hugging the West outer cliff (aligned to PathGrid X=180 & 192).
            // Ascends pz=[96..132] from floor y=6 -> shelf y=18, then hugs px=[176..196] along pz=[132..259].
            // Also wraps onto the Butte saddle near pz=[158..174], px=[226..244] at y=22 via the timber bridge!
            if (px >= 174 && px <= 198 && pz >= 96 && pz <= 259)
            {
                if (pz < 132)
                {
                    float rampT = math.saturate((pz - 96f) / 36f);
                    float rampH = math.lerp(BaseFloorY, ShelfY, rampT);
                    h = rampH;
                    zone = RedCanyonZone.CliffRamp;
                }
                else
                {
                    // Gentle natural elevation ramp-up only right next to central Arch mouth (pz in [242..259]) so PathGrid reaches ArchDeckY=22.
                    if (pz >= 238)
                    {
                        float approachT = math.saturate((pz - 238f) / 14f);
                        h = math.lerp(ShelfY, ArchDeckY, approachT);
                        zone = approachT > 0.7f ? RedCanyonZone.CliffShelf : RedCanyonZone.CliffRamp;
                    }
                    else if (pz >= 156 && pz <= 174 && px >= 186)
                    {
                        // Bridge approach shelf rising cleanly to meet timber suspension bridge deck (y=22).
                        float bridgeT = 1f - math.smoothstep(2f, 8f, math.abs(pz - 165f));
                        h = math.lerp(ShelfY, ArchDeckY, math.saturate((px - 186f) / 10f) * bridgeT);
                        if (px >= 190 && pz >= 160 && pz <= 172)
                            h = ArchDeckY;
                        zone = RedCanyonZone.CliffShelf;
                    }
                    else
                    {
                        h = ShelfY;
                        zone = RedCanyonZone.CliffShelf;
                    }
                }
            }

            // Organic sloped talus transition right outside the walkable cliff shelf rim (keeps [174..198] flat for PathGrid).
            if (pz >= 132 && pz <= 254 && !(pz >= 156 && pz <= 174))
            {
                int cliffLedgeOuter = 172 - (int)math.round(macroN * 5f);
                if (px >= cliffLedgeOuter && px < 174)
                {
                    h = ShelfY + (174 - px) * 2.5f;
                    zone = RedCanyonZone.CliffWall;
                }
            }

            // Mirror-side cliff shelf landing right outside the Central Natural Arch so both West and East shelves connect cleanly across Z=259.
            if (px >= 302 && px <= 326 && pz >= 238 && pz <= 259)
            {
                float approachT = math.saturate((pz - 238f) / 14f);
                float eastTarget = math.lerp(ShelfY, ArchDeckY, approachT);
                h = eastTarget;
                zone = approachT > 0.7f ? RedCanyonZone.CliffShelf : RedCanyonZone.CliffRamp;
            }

            // Carve a carved canyon landing bay on the Butte West face for the Timber Suspension Bridge (px=[228..244], pz=[158..174], y=22)
            // plus a gentle descending rock spur into the Main Gorge floor (px=[244..258], pz=[174..206])!
            if (px >= 228 && px <= 246 && pz >= 158 && pz <= 174)
            {
                h = ArchDeckY;
                zone = RedCanyonZone.CliffShelf;
            }
            else if (px >= 232 && px <= 248 && pz > 174 && pz <= 212)
            {
                float downT = math.saturate((pz - 174f) / 38f);
                float slopeH = math.lerp(ArchDeckY, BaseFloorY, downT);
                if (slopeH < h || zone == RedCanyonZone.ButteMesa)
                {
                    h = slopeH;
                    zone = RedCanyonZone.CliffRamp;
                }
            }

            // Flat circular Spawn Oasis Alcove (SpawnOne 250,59 & mirror SpawnTwo 250,460) applied last so spawns never snag.
            int dSpawnSq = (px - ArenaCenterX) * (px - ArenaCenterX) + (pz - 59) * (pz - 59);
            if (dSpawnSq <= 676) // R = 26
            {
                float rDist = math.sqrt(dSpawnSq);
                float padBlend = 1f - math.smoothstep(20f, 26f, rDist);
                h = math.lerp(h, BaseFloorY, padBlend);
                if (rDist <= 20f)
                    zone = RedCanyonZone.SpawnAlcove;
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

            // Indestructible towering sandstone cliffs framing outside [0..mapWidth).
            if (worldX < 0 || worldX >= rule.mapWidth || worldZ < 0 || worldZ >= rule.mapHeight)
            {
                if (worldY >= rule.wallTopY)
                    return 0;

                return SampleCanyonStrata(worldX, worldY, worldZ, rule.seed);
            }

            MapColumnData col = columns[(worldZ * rule.mapWidth) + worldX];
            int groundY = (int)math.floor(col.solidHeight);

            bool mirrored = worldZ > ArenaCenterZ;
            int px = mirrored ? ((2 * ArenaCenterX) - worldX) : worldX;
            int pz = mirrored ? ((2 * ArenaCenterZ) - worldZ) : worldZ;

            // 1. Above-ground 3D canyon landmarks: Central Natural Rock Arch, Timber Suspension Bridges, and Floor Boulders/Crates.
            if (worldY > groundY && worldY <= 34)
            {
                byte structure = Sample3DStructures(worldX, worldY, worldZ, px, pz, groundY, col.blockKind, rule.seed);
                if (structure != 0)
                    return structure;
            }

            if (worldY > groundY)
                return 0;

            // 2. Surface sand/gravel/rock & stratified sedimentary canyon geology.
            return SampleGroundAndGeology(worldX, worldY, worldZ, px, pz, groundY, col.blockKind, rule.seed);
        }

        static float EvaluateMainSpineX(int pz)
        {
            if (pz <= 59)
                return ArenaCenterX;

            float u = math.saturate((pz - 59f) / 200f);
            return ArenaCenterX + 26f * math.sin(u * math.PI);
        }

        static float EvaluateSlotCanyonDist(int px, int pz)
        {
            if (pz < 74 || pz > 246)
                return 999f;

            float t = math.saturate((pz - 74f) / 172f);
            float center = 250f - 42f * math.sin(t * math.PI);
            // Smooth entry from Spawn 1 bay and smooth rejoin at central confluence.
            return math.abs(px - center);
        }

        static byte Sample3DStructures(
            int worldX,
            int y,
            int worldZ,
            int px,
            int pz,
            int groundY,
            byte zone,
            uint seed)
        {
            // Keep sky cleanly clear above both spawn amphitheaters.
            if (pz <= 86)
                return 0;

            int relY = y - groundY;

            // A. Monumental Natural Red-Rock Canyon Arch spanning Central Confluence (worldZ in [245..273], worldX in [196..304]).
            // Symmetrical in world coords around (250, 259) so seam across Z=259 <-> 260 is completely smooth.
            int dzArch = math.abs(worldZ - ArenaCenterZ);
            if (dzArch <= 14 && worldX >= 196 && worldX <= 304)
            {
                int dxArch = math.abs(worldX - ArenaCenterX);
                float spanRatio = math.saturate(dxArch / 54f);
                // Smooth tapered sandstone vault curving gracefully down from y=20 crest to y=10 abutments.
                int vaultBottomY = (int)math.round(math.lerp(20f, 10f, math.pow(spanRatio, 1.85f)));
                // Protect floor PathGrid clearance (y=7..17 strictly empty for dx <= 34!).
                if (dxArch <= 34)
                    vaultBottomY = math.max(vaultBottomY, 18);

                // Irregular weathered arch edge along Z tapering naturally thinner over the center span and wider at abutments.
                float edgeWarp = DesertConfrontationTerrain.ValueNoise2D(worldX * 0.09f, worldZ * 0.09f, seed ^ 0x3A11u);
                int maxHalfSpanZ = (int)math.round(math.lerp(7.5f, 12.5f, spanRatio)) + (int)math.round(edgeWarp * 2f);

                if (dzArch <= maxHalfSpanZ && y >= vaultBottomY && y <= ArchDeckY)
                {
                    if (y == ArchDeckY)
                        return SampleArchDeckTile(worldX, worldZ, seed);

                    return SampleCanyonStrata(worldX, y, worldZ, seed);
                }

                // Natural stepped sandstone boulders framing the arch crest ends (never repeating little blocks across the middle).
                if (dzArch == maxHalfSpanZ && y == ArchDeckY + 1 && dxArch >= 28 && (dxArch % 7 <= 2))
                    return (byte)BlockID.DESERT_1;
            }

            // B. Rustic Timber & Log Frontier Suspension Bridges spanning the West/East Slot Canyons (pz in [160..171], px in [196..230]).
            if (pz >= 160 && pz <= 171 && px >= 196 && px <= 230 && y >= 18 && y <= 25)
            {
                bool isEdgeZ = pz == 160 || pz == 171;
                // Gentle slight sag at mid-span (y=21 in middle, y=22 at both shelf abutments) while keeping underside >= 19!
                int midDist = math.abs(px - 213);
                int deckY = midDist <= 5 ? 21 : 22;

                // Vertical anchor timber posts anchored onto both cliff shelves.
                bool atAnchorX = px == 197 || px == 229;
                if (atAnchorX && isEdgeZ && y >= deckY && y <= deckY + 2)
                    return (byte)BLOCKS.WOOD;

                if (y == deckY - 1 && (isEdgeZ || (px % 5 == 0)))
                    return (byte)BLOCKS.WOOD;

                if (y == deckY)
                    return isEdgeZ ? (byte)BLOCKS.WOOD : (byte)BLOCKS.WOODEN_PLANK;

                // Rustic rope-and-rail wooden handrails along bridge edges.
                if (isEdgeZ && y == deckY + 1 && (px % 3 != 1))
                    return (byte)BLOCKS.WOODEN_PLANK;
            }

            // C. Eroded Sandstone Riverbed Boulders & Frontier Crates on Canyon Floor (y=6..9), never cluttering main PathGrid centers.
            if ((zone == RedCanyonZone.CanyonFloor || zone == RedCanyonZone.Riverbed) && relY >= 1 && relY <= 4)
            {
                // Natural sandstone rock clusters near bend shoulders (symmetric in canonical px, pz).
                if (pz >= 112 && pz <= 234)
                {
                    int modZ = pz % 36;
                    if (modZ >= 4 && modZ <= 8)
                    {
                        float mainSpine = EvaluateMainSpineX(pz);
                        float dSpine = px - mainSpine;
                        // Rock boulder stacks nestled ~13..18 blocks off river centerline.
                        bool onShoulder = (dSpine >= 12f && dSpine <= 17f) || (dSpine <= -12f && dSpine >= -17f);
                        if (onShoulder && relY <= 3)
                        {
                            float shape = DesertConfrontationTerrain.ValueNoise2D(px * 0.35f, pz * 0.35f, seed ^ 0x8F21u);
                            if (shape > 0.38f + relY * 0.14f)
                                return relY == 1 ? (byte)BlockID.DESERT_1 : (byte)BlockID.DESERT_3;
                        }
                    }

                    // Small weathered wooden mining crate clusters tucked on cliff shadow corners (pz ~ 138..141 & 214..217).
                    if ((pz >= 138 && pz <= 141 && px >= 254 && px <= 258 && relY <= 2)
                        || (pz >= 214 && pz <= 217 && px >= 232 && px <= 235 && relY <= 2))
                    {
                        return (px + pz + relY) % 3 == 0 ? (byte)BLOCKS.WOOD : (byte)BLOCKS.WOODEN_PLANK;
                    }
                }
            }

            return 0;
        }

        static byte SampleArchDeckTile(int worldX, int worldZ, uint seed)
        {
            float pathN = DesertConfrontationTerrain.Fbm2D(worldX * 0.08f, worldZ * 0.08f, seed ^ 0x44A1u);
            if (pathN < 0.45f)
                return (byte)BlockID.SAND_1;
            if (pathN < 0.78f)
                return (byte)BlockID.DESERT_3;
            return (byte)BlockID.DESERT_1;
        }

        static byte SampleGroundAndGeology(
            int worldX,
            int worldY,
            int worldZ,
            int px,
            int pz,
            int groundY,
            byte zone,
            uint seed)
        {
            int depth = groundY - worldY;

            // Spawn Alcove circular sandstone courtyard compass (Desert sand & carved sandstone ring).
            if (zone == RedCanyonZone.SpawnAlcove && depth <= 1)
            {
                int dxS = math.abs(px - ArenaCenterX);
                int dzS = math.abs(pz - 59);
                int r2 = (dxS * dxS) + (dzS * dzS);
                if (r2 <= 144)
                {
                    if (r2 >= 108)
                        return (byte)BlockID.DESERT_DIRT_2;
                    if (dxS <= 1 || dzS <= 1)
                        return (byte)BlockID.DESERT_1;
                    if (r2 >= 25 && r2 <= 36)
                        return (byte)BLOCKS.WOODEN_PLANK;
                    return (byte)BlockID.DESERT_2;
                }
            }

            // Cliff Walls & Monumental Butte Mesas: Pure sculpted red/terracotta sandstone strata (never expose red glowing ores on open walls).
            if (zone == RedCanyonZone.CliffWall || zone == RedCanyonZone.ButteMesa)
            {
                // Sun-bleached golden caprock on highest flat canyon rim & mesa plateau tops.
                if (depth == 0 && ((zone == RedCanyonZone.ButteMesa && worldY >= 30) || worldY >= 43))
                {
                    float capN = DesertConfrontationTerrain.Fbm2D(worldX * 0.06f, worldZ * 0.06f, seed ^ 0x11C9u);
                    return capN < 0.55f ? (byte)BlockID.DESERT_2 : (byte)BlockID.DESERT_DIRT_1;
                }

                if (depth >= 18 && worldY <= 18)
                    return DesertConfrontationTerrain.SampleDeepOreOrStone(worldX, worldY, worldZ, seed);

                return SampleCanyonStrata(worldX, worldY, worldZ, seed);
            }

            // Cliff Shelves & Rocky Ascent Trails: carved wind-swept sandstone shelves without repeating dot patterns.
            if (zone == RedCanyonZone.CliffShelf || zone == RedCanyonZone.CliffRamp)
            {
                if (depth == 0)
                {
                    float trailN = DesertConfrontationTerrain.Fbm2D(worldX * 0.085f, worldZ * 0.085f, seed ^ 0x773Au);
                    if (trailN < 0.50f)
                        return (byte)BlockID.SAND_1;
                    if (trailN < 0.80f)
                        return (byte)BlockID.DESERT_3;
                    return (byte)BlockID.DESERT_1;
                }

                if (depth <= 3)
                    return (byte)BlockID.DESERT_1;

                return SampleCanyonStrata(worldX, worldY, worldZ, seed);
            }

            // Dry Winding Riverbed Wash & Canyon Sand Floor (smooth desert sand + gravel pebbles, free of polka-dot tile grid).
            if (depth <= 1)
            {
                if (zone == RedCanyonZone.Riverbed)
                {
                    float bedN = DesertConfrontationTerrain.Fbm2D(worldX * 0.08f + 2.3f, worldZ * 0.08f - 5.1f, seed ^ 0x62B3u);
                    if (bedN < 0.56f)
                        return (byte)BLOCKS.GRAVEL;
                    return bedN < 0.82f ? (byte)BlockID.DESERT_3 : (byte)BlockID.SAND_1;
                }

                float sandN = DesertConfrontationTerrain.Fbm2D(worldX * 0.052f, worldZ * 0.052f, seed ^ 0x91D5u);
                if (sandN < 0.68f)
                    return (byte)BlockID.SAND_1;
                if (sandN < 0.88f)
                    return (byte)BlockID.DESERT_3;
                return (byte)BlockID.DESERT_1;
            }

            if (depth <= 4)
            {
                uint h = DesertConfrontationTerrain.Hash3(worldX, worldY, worldZ, seed ^ 0x29F1u);
                if ((h & 3u) == 0u)
                    return (byte)BlockID.DESERT_1;
                if ((h & 3u) == 1u)
                    return (byte)BlockID.DESERT_3;
                return (byte)BlockID.DESERT_DIRT_1;
            }

            return DesertConfrontationTerrain.SampleDeepOreOrStone(worldX, worldY, worldZ, seed);
        }

        static byte SampleCanyonStrata(int x, int y, int z, uint seed)
        {
            // Gently undulating sedimentary canyon bands (rich rust, terracotta, ochre, sunlit sandstone).
            float wave = math.sin(x * 0.038f) * 1.4f + math.cos(z * 0.036f) * 1.4f
                       + (DesertConfrontationTerrain.ValueNoise2D(x * 0.05f, z * 0.05f, seed ^ 0x451Au) - 0.5f) * 2.2f;
            int band = ((int)math.floor(y + wave)) % 10;
            if (band < 0) band += 10;

            switch (band)
            {
                case 0:
                case 1:
                    return (byte)BlockID.DESERT_1;      // Rich rust-brown canyon sandstone
                case 2:
                    return (byte)BlockID.DARK_DESERT_1; // Thin dark volcanic rock shadow vein (natural stone, never metal grating)
                case 3:
                case 4:
                    return (byte)BlockID.DESERT_3;      // Terracotta / clay cliff stone
                case 5:
                case 6:
                    return (byte)BlockID.DESERT_DIRT_1; // Golden ochre sandstone rock
                case 7:
                    return (byte)BlockID.DESERT_2;      // Bright cream/buff sandstone
                case 8:
                    return (byte)BlockID.DESERT_1;
                default:
                    return (byte)BlockID.DESERT_DIRT_2; // Fractured buff limestone stratum
            }
        }
    }
}
