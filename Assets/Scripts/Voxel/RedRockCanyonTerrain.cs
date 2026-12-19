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

            // Steep natural cliff spurs framing both East wall-embedded temple niches so cliffs wrap tightly around their flanks.
            ApplyCliffTempleSpur(px, pz, 303f, 156f, 14f, 41.5f + rimWaveN * 2.5f, ref h, ref zone);
            ApplyCliffTempleSpur(px, pz, 295f, 212f, 14f, 42.0f + rimWaveN * 2.5f, ref h, ref zone);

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

            // 1. Half-ruined cliffside temple towers, rock-cut porticoes, and mysterious shrines (carved cavities & tall spires).
            if (worldY >= BaseFloorY && worldY <= 48
                && TrySampleTempleRuin(worldX, worldY, worldZ, px, pz, rule.seed, out byte templeBlock))
            {
                return templeBlock;
            }

            // 2. Above-ground 3D canyon landmarks: Central Natural Rock Arch, Timber Suspension Bridges, and Floor Boulders/Crates.
            if (worldY > groundY && worldY <= 34)
            {
                byte structure = Sample3DStructures(worldX, worldY, worldZ, px, pz, groundY, col.blockKind, rule.seed);
                if (structure != 0)
                    return structure;
            }

            if (worldY > groundY)
                return 0;

            // 3. Surface sand/gravel/rock & stratified sedimentary canyon geology.
            return SampleGroundAndGeology(worldX, worldY, worldZ, px, pz, groundY, col.blockKind, rule.seed);
        }

        static void ApplyCliffTempleSpur(
            int px,
            int pz,
            float startX,
            float centerZ,
            float halfSpanZ,
            float rimH,
            ref float h,
            ref byte zone)
        {
            float dz = math.abs(pz - centerZ);
            if (dz >= halfSpanZ || px < startX)
                return;

            float zBlend = 1f - math.smoothstep(halfSpanZ * 0.52f, halfSpanZ, dz);
            float xClimb = math.saturate((px - startX) / 7f);
            float target = math.lerp(BaseFloorY, rimH, xClimb * zBlend);
            if (target > h)
            {
                h = target;
                zone = RedCanyonZone.CliffWall;
            }
        }

        static bool TrySampleTempleRuin(
            int worldX,
            int y,
            int worldZ,
            int px,
            int pz,
            uint seed,
            out byte block)
        {
            if (px >= 302 && px <= 319 && pz >= 149 && pz <= 163)
                return SampleBendWatchtower(worldX, y, worldZ, px, pz, seed, out block);

            if (px >= 294 && px <= 314 && pz >= 204 && pz <= 220)
                return SampleCliffPorticoTemple(worldX, y, worldZ, px, pz, seed, out block);

            if (px >= 244 && px <= 252 && pz >= 138 && pz <= 146 && y >= 27)
                return SampleButteSummitRuin(worldX, y, worldZ, px, pz, seed, out block);

            if (px >= 156 && px <= 173 && pz >= 195 && pz <= 207 && y >= ShelfY)
                return SampleSlotTrailShrine(worldX, y, worldZ, px, pz, seed, out block);

            block = 0;
            return false;
        }

        static bool SampleBendWatchtower(int worldX, int y, int worldZ, int px, int pz, uint seed, out byte block)
        {
            // Threshold steps cleanly meeting the floor right in front of the recessed cliff pocket.
            if (y == BaseFloorY)
            {
                if (pz < 151 || pz > 161)
                {
                    block = 0;
                    return false;
                }
                bool rim = px == 302 || pz == 151 || pz == 161;
                block = SampleTempleMasonry(worldX, y, worldZ, rim, false, false, seed);
                return true;
            }

            if (pz == 149 || pz == 163)
            {
                // Natural cliff cheeks interlock right around the carved tower sides.
                block = 0;
                return false;
            }

            // Carve open a dramatic shadowed vertical alcove in front of the recessed central shaft (px=304..305, pz=152..160).
            bool inWingPiers = pz <= 151 || pz >= 161;
            if (!inWingPiers && px <= 305)
            {
                if (y == 7 && px >= 304)
                {
                    block = SampleTempleMasonry(worldX, y, worldZ, pz == 152 || pz == 160, false, false, seed);
                    return true;
                }
                block = 0;
                return true;
            }

            // Wing pylon piers stop at front line px >= 304, back blends cleanly into mountain strata past px=318.
            if (px < 304 || px > 318)
            {
                block = 0;
                return false;
            }

            int lx = px - 304; // 0..14 (deep inside cliff spur)
            int lz = pz - 150; // 0..12
            int ruinTop = 44 - ((14 - lx) + math.max(0, lz - 2)) / 2;
            if (inWingPiers)
                ruinTop = math.max(ruinTop, 36 + lx / 2);
            if ((px + pz) % 3 == 0 && ruinTop < 45)
                ruinTop += 1;

            if (y > ruinTop)
            {
                block = 0;
                return true;
            }

            // Eroded breach on the upper south shoulder revealing hollow gallery inside the cliff.
            if (px <= 308 && pz >= 158 && pz <= 160 && y >= 20 && y <= 24)
            {
                block = 0;
                return true;
            }

            // Lower floor & rock-cut threshold sill.
            if (y == 7)
            {
                bool inner = px >= 308 && pz >= 153 && pz <= 159;
                block = SampleTempleMasonry(worldX, y, worldZ, inner, false, false, seed);
                return true;
            }

            // Deep lower sanctuary carved straight into cliff rock (px=308..315, pz=153..159, y=8..16).
            if (px >= 308 && px <= 315 && pz >= 153 && pz <= 159 && y >= 8 && y <= 16)
            {
                if (px == 314 && pz >= 155 && pz <= 156 && y == 8)
                {
                    block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }
                if (px == 314 && pz == 155 && y == 9)
                {
                    block = (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }
                if (px == 313 && (pz == 153 || pz == 159) && y == 10)
                {
                    block = (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }

                block = 0;
                return true;
            }

            // Hollow middle gallery & upper belfry inside cliff shaft.
            if (px >= 308 && px <= 314 && pz >= 153 && pz <= 159 && y >= 19 && y <= 25)
            {
                block = 0;
                return true;
            }
            if (px >= 309 && px <= 315 && pz >= 154 && pz <= 158 && y >= 30 && y <= 37)
            {
                block = 0;
                return true;
            }

            // Facade openings through recessed tower face (px=306..307).
            bool lowerPortal = px <= 307 && pz >= 155 && pz <= 157 && y >= 8 && y <= 14;
            bool midTwinLancets = px <= 307 && (pz == 154 || pz == 158) && y >= 19 && y <= 25;
            bool upperSlit = px <= 308 && pz >= 155 && pz <= 157 && y >= 30 && y <= 35;
            if (lowerPortal || midTwinLancets || upperSlit)
            {
                block = 0;
                return true;
            }

            // Dark rune lintel over recessed sanctuary entrance.
            if (px <= 307 && pz >= 155 && pz <= 157 && y == 15)
            {
                block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                return true;
            }

            // Subtle obsidian/gold crown relic near back crest.
            if (px == 315 && pz == 152)
            {
                if (y == ruinTop)
                {
                    block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }
                if (y == ruinTop - 1)
                {
                    block = (byte)BlockID.TEMPLE_GOLD;
                    return true;
                }
            }

            // Interlock outer flanks directly with natural canyon rock strata so tower grows straight from cliff wall.
            if (px >= 312 && (pz == 150 || pz == 162) && ((px + y) % 3 == 0))
            {
                block = SampleCanyonStrata(worldX, y, worldZ, seed);
                return true;
            }

            bool isPilaster = (px <= 307 && inWingPiers) || pz == 152 || pz == 160;
            bool isCornice = y == 16 || y == 27 || y == 36;
            bool isGold = y == 17 && px <= 307 && ((pz % 3) == 0);
            block = SampleTempleMasonry(worldX, y, worldZ, isPilaster, isCornice, isGold, seed);
            return true;
        }

        static bool SampleCliffPorticoTemple(int worldX, int y, int worldZ, int px, int pz, uint seed, out byte block)
        {
            if (y <= 7)
            {
                if (px > 312)
                {
                    block = 0;
                    return false;
                }
                bool step = px == 294 || pz == 204 || pz == 220;
                block = SampleTempleMasonry(worldX, y, worldZ, step, false, false, seed);
                return true;
            }

            // Outer flanking walls blend into natural cliff spurs behind px=299.
            if (pz == 204 || pz == 220)
            {
                if (px >= 299 || y > 23)
                {
                    block = 0;
                    return false;
                }
                if (px >= 296)
                {
                    block = SampleTempleMasonry(worldX, y, worldZ, true, y == 14 || y == 20 || y == 23, false, seed);
                    return true;
                }
                block = 0;
                return false;
            }

            // Upper wall-embedded temple tower rising vertically inside the carved cliff notch (y=24..44, px=298..313, pz=206..218).
            if (y >= 24)
            {
                if (px < 298 || px > 313 || pz < 206 || pz > 218)
                {
                    block = 0;
                    return false;
                }

                bool upperPiers = pz <= 207 || pz >= 217;
                if (!upperPiers && px <= 299)
                {
                    block = 0;
                    return true;
                }

                int ruinMax = 44 - ((312 - math.min(px, 312)) + math.abs(pz - 213)) / 2;
                if (upperPiers)
                    ruinMax = math.max(ruinMax, 36 + (px - 298) / 3);
                if (((px + pz) & 3) == 0 && ruinMax < 45)
                    ruinMax += 1;

                if (y > ruinMax)
                {
                    block = 0;
                    return true;
                }

                // Hollow upper belfry & twin vertical lancet arches embedded inside the mountain face.
                if (px >= 302 && px <= 309 && pz >= 209 && pz <= 215 && y <= 36)
                {
                    if (px == 307 && pz == 212 && y == 25)
                    {
                        block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                        return true;
                    }
                    if (px == 307 && pz == 212 && y == 26)
                    {
                        block = (byte)BlockID.TEMPLE_BRAZIER;
                        return true;
                    }
                    block = 0;
                    return true;
                }

                if (px <= 301 && (pz == 210 || pz == 214) && y >= 25 && y <= 34)
                {
                    block = 0;
                    return true;
                }

                if (px == 310 && pz == 208 && y == ruinMax)
                {
                    block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }

                if (px >= 308 && upperPiers && ((px + y) % 3 == 0))
                {
                    block = SampleCanyonStrata(worldX, y, worldZ, seed);
                    return true;
                }

                block = SampleTempleMasonry(worldX, y, worldZ, upperPiers, y == 31, y == 25 && (pz & 1) == 0, seed);
                return true;
            }

            // Carved architrave pediment (y=20..23) set flush into the cliff pocket with collapsed breach over broken column.
            if (y >= 20)
            {
                if (px < 296 || px > 310)
                {
                    block = 0;
                    return false;
                }

                if (px <= 299 && pz >= 208 && pz <= 212)
                {
                    block = 0;
                    return true;
                }

                bool isCornice = y == 20 || y == 23;
                bool isGold = px == 296 && y == 22 && (pz % 3 == 0);
                block = SampleTempleMasonry(worldX, y, worldZ, y == 21, isCornice, isGold, seed);
                return true;
            }

            // Carve rock cleanly open in front of the colonnade threshold (px=294..295, y=8..19).
            if (px <= 295)
            {
                block = 0;
                return true;
            }

            // Deep rock-cut shadowed sanctum chamber (px=298..309, pz=207..217) + recessed inner shrine niche (px=310..312, pz=210..214).
            if (px >= 298 && px <= 309 && pz >= 207 && pz <= 217)
            {
                if (px == 309 && pz == 212 && y <= 12)
                {
                    block = y == 12 ? (byte)BlockID.TEMPLE_GOLD : (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }
                if (px == 308 && pz == 212 && y <= 9)
                {
                    block = y == 8 ? (byte)BlockID.DESERT_DIRT_1 : (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }
                if (px == 307 && (pz == 208 || pz == 216) && y <= 9)
                {
                    block = y == 8 ? (byte)BlockID.DARK_DESERT_1 : (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }

                // Back sanctum relief pilasters (deep carved shadow bays).
                if (px == 309 && (pz == 209 || pz == 215))
                {
                    block = (y % 4 == 0) ? (byte)BlockID.DARK_DESERT_1 : (byte)BlockID.DESERT_1;
                    return true;
                }

                block = 0;
                return true;
            }

            // Deep central mystery niche recessed further into mountain heart (px=310..312, pz=210..214, y=8..14).
            if (px >= 310 && px <= 312 && pz >= 210 && pz <= 214 && y >= 8 && y <= 14)
            {
                if (px == 310 && pz == 212 && y == 14)
                {
                    block = (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }
                if (px <= 310 && y <= 13)
                {
                    block = 0;
                    return true;
                }
            }

            // Front rock-cut colonnade pillars aligned directly inside the cliff opening (px=296..297).
            if (px <= 297)
            {
                bool col1 = pz >= 205 && pz <= 206;
                bool col2Broken = pz >= 209 && pz <= 210 && y <= 13;
                bool col3 = pz >= 214 && pz <= 215;
                bool col4Weathered = pz >= 218 && pz <= 219 && y <= 18;
                if (col1 || col2Broken || col3 || col4Weathered)
                {
                    bool colRim = y == 8 || y == 19;
                    block = SampleTempleMasonry(worldX, y, worldZ, true, colRim, false, seed);
                    return true;
                }

                block = 0;
                return true;
            }

            if (px >= 311)
            {
                block = 0;
                return false;
            }

            bool isBorder = pz == 205 || pz == 219 || px == 310;
            block = SampleTempleMasonry(worldX, y, worldZ, isBorder, y == 14, false, seed);
            return true;
        }

        static bool SampleButteSummitRuin(int worldX, int y, int worldZ, int px, int pz, uint seed, out byte block)
        {
            if (y <= 32)
            {
                bool rim = (y == 32) && (px == 244 || px == 252 || pz == 138 || pz == 146);
                block = SampleTempleMasonry(worldX, y, worldZ, rim, y == 31, false, seed);
                return true;
            }

            if (px < 245 || px > 251 || pz < 139 || pz > 145)
            {
                block = 0;
                return true;
            }

            int lx = px - 245; // 0..6
            int lz = pz - 139; // 0..6
            int ruinMax = 43 - ((6 - lx) + (6 - lz)) / 2;
            if (((lx + lz) & 1) == 0 && ruinMax < 44)
                ruinMax += 1;

            if (y > ruinMax)
            {
                block = 0;
                return true;
            }

            bool insideShrine = lx >= 2 && lx <= 4 && lz >= 2 && lz <= 4;
            if (insideShrine)
            {
                if (lx == 3 && lz == 3 && y == 33)
                {
                    block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }
                if (lx == 3 && lz == 3 && y == 34)
                {
                    block = (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }
                block = 0;
                return true;
            }

            bool southDoor = lz <= 1 && lx == 3 && y >= 33 && y <= 37;
            bool slitWindow = (lx <= 1 && lz == 3 && y >= 35 && y <= 39) || (lx >= 5 && lz == 3 && y >= 36 && y <= 40);
            if (southDoor || slitWindow)
            {
                block = 0;
                return true;
            }

            if (lx == 6 && lz == 6)
            {
                if (y == ruinMax)
                {
                    block = (byte)BlockID.TEMPLE_GOLD;
                    return true;
                }
                if (y == ruinMax - 1)
                {
                    block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }
            }

            bool corner = (lx <= 1 || lx >= 5) && (lz <= 1 || lz >= 5);
            block = SampleTempleMasonry(worldX, y, worldZ, corner, y == 38, y == 39 && lx == 3, seed);
            return true;
        }

        static bool SampleSlotTrailShrine(int worldX, int y, int worldZ, int px, int pz, uint seed, out byte block)
        {
            // Keep West Cliff Shelf walkable path (px >= 174, X=180) unobstructed.
            if (y == ShelfY)
            {
                if (px >= 170 && pz >= 197 && pz <= 205)
                {
                    block = SampleTempleMasonry(worldX, y, worldZ, px == 173, false, false, seed);
                    return true;
                }
                block = 0;
                return false;
            }

            // Natural cliff rock flanks interlock around sides and rear (px <= 156, pz = 195 or 207).
            if (pz == 195 || pz == 207 || px <= 156)
            {
                block = 0;
                return false;
            }

            // Carve open shadow forecourt right in front of recessed central tower (px=171..173, pz=198..204).
            bool wingPiers = pz <= 197 || pz >= 205;
            if (!wingPiers && px >= 171)
            {
                block = 0;
                return true;
            }

            if (px >= 173)
            {
                block = 0;
                return false;
            }

            int ruinMax = 43 - ((px - 157) + math.abs(pz - 201)) / 2;
            if (wingPiers)
                ruinMax = math.max(ruinMax, 34 + (172 - px) / 2);
            if (((px + pz) & 3) == 0 && ruinMax < 44)
                ruinMax += 1;

            if (y > ruinMax)
            {
                block = 0;
                return true;
            }

            // Deep lower sanctuary carved straight into the 40-block West canyon cliff (px=160..168, pz=198..204, y=19..26).
            if (px >= 160 && px <= 168 && pz >= 198 && pz <= 204 && y >= 19 && y <= 26)
            {
                if (px == 161 && pz == 201 && y == 19)
                {
                    block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }
                if (px == 161 && pz == 201 && y == 20)
                {
                    block = (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }
                block = 0;
                return true;
            }

            // Upper recessed cliff tower gallery inside the mountain face (px=162..168, pz=199..203, y=28..35).
            if (px >= 162 && px <= 168 && pz >= 199 && pz <= 203 && y >= 28 && y <= 35)
            {
                if (px == 163 && pz == 201 && y == 28)
                {
                    block = (byte)BlockID.TEMPLE_RUNE_OBSIDIAN;
                    return true;
                }
                if (px == 163 && pz == 201 && y == 29)
                {
                    block = (byte)BlockID.TEMPLE_BRAZIER;
                    return true;
                }
                block = 0;
                return true;
            }

            bool lowerPortal = px >= 169 && pz >= 200 && pz <= 202 && y >= 19 && y <= 24;
            bool upperLancet = px >= 169 && pz == 201 && y >= 28 && y <= 34;
            if (lowerPortal || upperLancet)
            {
                block = 0;
                return true;
            }

            if (px <= 161 && wingPiers && ((px + y) % 3 == 0))
            {
                block = SampleCanyonStrata(worldX, y, worldZ, seed);
                return true;
            }

            bool cornice = y == 25 || y == 36;
            bool gold = y == 26 && (pz & 1) == 0 && px >= 169;
            block = SampleTempleMasonry(worldX, y, worldZ, wingPiers, cornice, gold, seed);
            return true;
        }

        static byte SampleTempleMasonry(int x, int y, int z, bool isPilaster, bool isCornice, bool isGold, uint seed)
        {
            if (isGold)
                return (byte)BlockID.TEMPLE_GOLD;

            // Deep canyon-carved stone cornice alternating carved frieze and dark ironstone.
            if (isCornice)
                return ((x + z) % 3) == 0 ? (byte)BlockID.TEMPLE_MAROON : (byte)BlockID.PYLON_FRIEZE;

            // Weathered fluted pilasters: alternate chiseled rib stone with rough canyon rock so columns harmonize with cliffs.
            if (isPilaster)
                return ((y % 4) == 0) ? (byte)BlockID.DESERT_DIRT_2 : ((y % 3) == 0 ? (byte)BlockID.PYLON_RIB : (byte)BlockID.CANYON_CARVED);

            float patch = DesertConfrontationTerrain.ValueNoise2D(x * 0.24f, (y / 2) * 0.65f + z * 0.24f, seed ^ 0x517Bu);
            uint h = DesertConfrontationTerrain.Hash3(x, y, z, seed ^ 0x517Bu);
            if (patch < 0.42f)
                return (h & 3u) == 0u ? (byte)BlockID.DESERT_DIRT_2 : (byte)BlockID.CANYON_CARVED; // Rough red carved canyon rock
            if (patch < 0.72f)
                return (byte)BlockID.PYLON_LIMESTONE; // Weathered ancient rock courses
            if (patch < 0.88f)
                return (byte)BlockID.DESERT_DIRT_2;   // Fractured strata interlock
            return (byte)BlockID.DESERT_1;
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
