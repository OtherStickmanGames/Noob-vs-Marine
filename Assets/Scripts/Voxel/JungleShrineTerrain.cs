using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Legacy.Voxel
{
    internal static class ShrineZone
    {
        public const byte Chasm = 0;
        public const byte Court = 1;
        public const byte Terrace = 2;
        public const byte Stair = 3;
        public const byte Bridge = 4;
        public const byte BridgeSlope = 5;
        public const byte Cliff = 6;
        public const byte SpawnPad = 7;
        public const byte RuinsMasonry = 8;
        public const byte Causeway = 9;
    }

    /// <summary>
    /// Precomputes base terrain height and zone metadata per (x, z) column
    /// for "Забытое святилище" (Foggy Jungle Temple Shrine) inside Burst.
    /// </summary>
    [BurstCompile]
    public struct PrepareJungleShrineColumnsJob : IJobParallelFor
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

            JungleShrineTerrain.ComputeColumn(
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
    /// Deterministic, Burst-compatible 3D voxel generator for "Забытое святилище".
    /// Inspired by overgrown jungle temple ruins submerged in olive-green chasm mist:
    /// - Elevated base temple terraces (y=22) descending via wide monumental grand staircases (y=22->14)
    ///   flanked by carved bastion pylons with recessed niches, gold friezes, and tall ruined columns.
    /// - Twin continuous flank stone bridges (y=18) suspended above a deep misty chasm (y=3),
    ///   lined with carved amber-lit lamp bollards and connected to both bases and the central plaza.
    /// - Central mossy circular courtyard (y=14) crowned by an octagonal bronze-domed Reliquary Shrine
    ///   with glowing amber windows, a radiant golden warrior spire, and 4 ruined gothic double-arch buttresses.
    /// - Steep mossy jungle cliffs with hanging woody roots, trailing ivy curtains, and silhouette pillars.
    /// 180-degree point-symmetric around (250, 259) and bilaterally symmetric in X for competitive fairness.
    /// </summary>
    public static class JungleShrineTerrain
    {
        public const int CenterX = 250;
        public const int CenterZ = 259;
        public const int ChasmY = 3;
        public const int CourtY = 14;
        public const int BridgeY = 18;
        public const int UpperY = 22;

        // Exposed for atmosphere / VFX / shader anchoring.
        public const float ShrineSpireY = 36.5f;

        // Flank bridge centerline X offset from CenterX (smooth subtle curve along Z).
        public static float BridgeOffsetX(int worldZ)
        {
            int dz = math.abs(worldZ - CenterZ);
            float bend = 6f * math.sin(math.saturate(dz / 160f) * math.PI * 0.5f);
            return 78f + bend; // 78 near center -> 84 near bases
        }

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
            // Bilateral X and 180-degree Z symmetry keep the seam at z=259 <-> 260 completely smooth.
            int dx = math.abs(x - CenterX);
            int dz = math.abs(z - CenterZ);
            int pz = z <= CenterZ ? z : ((2 * CenterZ) - z);

            float macroN = DesertConfrontationTerrain.Fbm2D(x * 0.022f + 4.3f, z * 0.022f - 7.1f, seed ^ 0x5A31u);
            float detailN = DesertConfrontationTerrain.Fbm2D(x * 0.068f - 3.2f, z * 0.068f + 5.7f, seed ^ 0x2C9Du);

            // Default: deep misty jungle chasm floor hidden beneath volumetric olive haze.
            float h = ChasmY + (detailN - 0.5f) * 1.0f;
            zone = ShrineZone.Chasm;

            // 1. Steep mossy outer jungle cliffs framing the arena behind the chasm (zero flat white box).
            float edgeWarp = (macroN - 0.5f) * 14f + (detailN - 0.5f) * 4f;
            float outerX = dx - 108f + edgeWarp;
            float outerZ = dz - 228f + edgeWarp * 0.7f;
            float cliffMetric = math.max(outerX, outerZ);
            if (cliffMetric > 0f)
            {
                float maxCliff = math.min(heightMap - 2f, 44f + (macroN - 0.5f) * 8f);
                float climbT = math.saturate(cliffMetric / 18f);
                float stepped = math.floor(climbT * 5f) / 5f;
                float wallTarget = math.lerp(ChasmY, maxCliff - (1f - detailN) * 4.0f, math.lerp(climbT, stepped, 0.42f));
                if (cliffMetric > 18f)
                    wallTarget = math.max(wallTarget, maxCliff - 2.5f + detailN * 2.5f);
                h = wallTarget;
                zone = ShrineZone.Cliff;
            }

            // Dramatic cliffside mesa jutting closer toward the central chasm west/east flanks (reference 9 background cliff).
            if (dz >= 52 && dz <= 108 && dx >= 98)
            {
                float promT = 1f - math.smoothstep(0f, 28f, math.abs(dz - 80f));
                float promX = math.saturate((dx - 98f + (macroN - 0.5f) * 8f) / 14f);
                float mesaH = math.lerp(ChasmY, 37f + detailN * 4f, promX * promT);
                if (mesaH > h)
                {
                    h = mesaH;
                    zone = ShrineZone.Cliff;
                }
            }

            // 2. Central circular mossy plaza (y=14, R=54) with organic eroded rim overlooking the chasm.
            float rCenter = math.sqrt(dx * dx + dz * dz);
            float plazaEdge = 54f + (macroN - 0.5f) * 4f;
            if (rCenter <= plazaEdge)
            {
                h = CourtY;
                zone = ShrineZone.Court;
            }
            else if (rCenter <= plazaEdge + 5f)
            {
                float rimT = 1f - math.smoothstep(plazaEdge, plazaEdge + 5f, rCenter);
                float rimH = math.lerp(ChasmY, CourtY, rimT);
                if (rimH > h)
                {
                    h = rimH;
                    zone = ShrineZone.Cliff;
                }
            }

            // 3. Elevated Base Temple Terraces (y=22) around both spawns & leading onto the grand staircases.
            // Spawn zone pz in [32..154], dx <= 38 (plus wide upper deck edge up to dx=48 near stairs).
            bool onUpperTerrace = pz >= 34 && pz <= 152 && dx <= 46;
            if (onUpperTerrace)
            {
                float edgeDrop = 0f;
                if (pz < 40) edgeDrop = math.max(edgeDrop, (40f - pz) / 6f);
                if (edgeDrop > 0f && dx > 30)
                {
                    // Gentle natural rounding behind distant base corners.
                }
                h = UpperY;
                zone = ShrineZone.Terrace;
            }
            // Terrace outer cliff skirt dropping sharply into the jungle chasm.
            else if (pz >= 30 && pz <= 156 && dx > 46 && dx <= 54 && !(pz >= 96 && pz <= 122))
            {
                float skirtT = 1f - math.smoothstep(46f, 54f, dx + (detailN - 0.5f) * 2.5f);
                float skirtH = math.lerp(ChasmY, UpperY, skirtT);
                if (skirtH > h)
                {
                    h = skirtH;
                    zone = ShrineZone.Cliff;
                }
            }

            // 4. Grand Ceremonial Approach Staircase (ref 11): y=22 (pz=152) -> y=14 (pz=176), 22 blocks wide (dx <= 11).
            if (pz >= 152 && pz <= 176 && dx <= 11)
            {
                float t = math.saturate((pz - 152f) / 24f);
                h = math.lerp(UpperY, CourtY, t);
                zone = ShrineZone.Stair;
            }

            // Lower landing plaza connecting foot of grand staircase (pz=176) smoothly into Central Plaza (pz=208..259).
            if (pz >= 176 && pz <= 218 && dx <= 34)
            {
                h = CourtY;
                zone = ShrineZone.Court;
            }
            // Eroded mossy shoulders flanking the lower grand-stair courtyard before dropping to chasm.
            else if (pz >= 176 && pz <= 212 && dx > 34 && dx <= 44)
            {
                float sT = 1f - math.smoothstep(34f, 44f, dx + (detailN - 0.5f) * 3f);
                float sH = math.lerp(ChasmY, CourtY, sT);
                if (sH > h)
                {
                    h = sH;
                    zone = ShrineZone.Cliff;
                }
            }

            // 5. Twin Flank Stone Bridges over the misty chasm (ref 9): continuous from pz=106 to z=412.
            float bridgeAxis = BridgeOffsetX(z);
            float bDist = math.abs(dx - bridgeAxis);
            if (dz <= 162 && bDist <= 7.0f)
            {
                h = BridgeY;
                zone = bDist >= 5.6f ? ShrineZone.RuinsMasonry : ShrineZone.Bridge;
            }

            // Upper Lateral Causeway linking Base Temple Terrace (dx=42, y=22) -> Flank Bridge (dx=84, y=18).
            // Runs along pz in [96..116], sloping evenly (1 block per 8 cells!).
            if (pz >= 96 && pz <= 116 && dx >= 42 && dx <= 86)
            {
                float t = math.saturate((dx - 42f) / 36f);
                float causeY = math.lerp(UpperY, BridgeY, t);
                if (causeY > h || zone == ShrineZone.Chasm)
                {
                    h = causeY;
                    zone = (dx >= 44 && dx <= 78) ? ShrineZone.Causeway : ShrineZone.Bridge;
                }
            }

            // Central Lateral Stone Viaduct Ramp linking Flank Bridge (dx=74, y=18) -> Central Plaza (dx=50, y=14).
            // Runs along dz <= 14 (28 blocks wide) so teams can flank directly into the Shrine plaza or push through.
            if (dz <= 14 && dx >= 48 && dx <= 76)
            {
                float t = math.saturate((dx - 50f) / 24f);
                float rampY = math.lerp(CourtY, BridgeY, t);
                if (rampY > h || zone == ShrineZone.Chasm || zone == ShrineZone.Cliff)
                {
                    h = rampY;
                    zone = ShrineZone.BridgeSlope;
                }
            }

            // Mossy broken rocky crag islands emerging from the chasm fog near the flank bridge (ref 9 foreground rocks).
            if (zone == ShrineZone.Chasm)
            {
                float crag1 = EvaluateCrag(dx, pz, 64f, 178f, 7.5f, detailN);
                float crag2 = EvaluateCrag(dx, pz, 98f, 206f, 8.5f, macroN);
                float crag3 = EvaluateCrag(dx, pz, 62f, 224f, 6.5f, detailN);
                float cragH = math.max(crag1, math.max(crag2, crag3));
                if (cragH > 0f)
                {
                    h = math.max(h, ChasmY + cragH * 14f);
                    zone = ShrineZone.Cliff;
                }
            }

            // 6. Bastion foundations supporting the monumental staircase wing pylons (px=222..238 & 262..278, pz=148..175).
            if (pz >= 148 && pz <= 174 && dx >= 12 && dx <= 28)
            {
                // Solid plinth meets both terrace (y=22) and lower stair court (y=14).
                h = math.max(h, CourtY);
            }

            // 7. Guaranteed flat unobstructed Spawn Pads (SpawnOne 250,59 & mirror SpawnTwo 250,460), R=24.
            int dSpawnSq = dx * dx + (pz - 59) * (pz - 59);
            if (dSpawnSq <= 784) // R=28 blend
            {
                float dist = math.sqrt(dSpawnSq);
                float blend = 1f - math.smoothstep(22f, 28f, dist);
                h = math.lerp(h, UpperY, blend);
                if (dist <= 22f)
                    zone = ShrineZone.SpawnPad;
            }

            groundY = math.clamp(h, 2f, heightMap - 2f);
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

            if (worldX < 0 || worldX >= rule.mapWidth || worldZ < 0 || worldZ >= rule.mapHeight)
            {
                if (worldY >= rule.wallTopY)
                    return 0;

                return SampleCliffStrata(worldX, worldY, worldZ, rule.seed);
            }

            MapColumnData col = columns[(worldZ * rule.mapWidth) + worldX];
            int groundY = (int)math.floor(col.solidHeight);

            int dx = math.abs(worldX - CenterX);
            int dz = math.abs(worldZ - CenterZ);
            int pz = worldZ <= CenterZ ? worldZ : ((2 * CenterZ) - worldZ);

            // Protect airspace above Spawn circles (R=22) so BotSpawnPoints drops never snag.
            if (dx * dx + (pz - 59) * (pz - 59) <= 484 && worldY > groundY)
                return 0;

            // Keep Grand Staircase walking surface and headroom unobstructed.
            bool onGrandStair = pz >= 152 && pz <= 176 && dx <= 11;
            if (onGrandStair && worldY > groundY)
                return 0;

            // 1. Hollow underside beneath flank bridges so chasm mist passes visibly below the stone ridge.
            float bridgeAxis = BridgeOffsetX(worldZ);
            float bDist = math.abs(dx - bridgeAxis);
            if (dz <= 162 && bDist <= 7.0f && worldY < BridgeY - 3 && worldY > ChasmY)
            {
                // Thick tapered stone bridge piers every 48 blocks anchoring the span into the chasm floor.
                int pierDist = math.abs(((worldZ - CenterZ + 240) % 48) - 24);
                bool isPier = pierDist <= 3 && bDist <= 4.5f;
                if (!isPier)
                    return 0;
                return (worldY % 5 == 0) ? (byte)BlockID.JUNGLE_FRIEZE_GOLD : (byte)BlockID.TOMB_SLATE;
            }

            // 2. 3D Above-ground Temple Architecture, Reliquary Shrine, Gothic Arches, Lamp Bollards & Hanging Jungle Roots.
            byte structure = Sample3DStructures(worldX, worldY, worldZ, dx, dz, pz, groundY, col.blockKind, rule.seed, rule.mapWidth, in columns);
            if (structure != 0)
                return structure;

            if (worldY > groundY)
                return 0;

            // 3. Surface tiling & cliff/subsurface geology.
            return SampleGroundAndGeology(worldX, worldY, worldZ, dx, dz, pz, groundY, col.blockKind, rule.seed);
        }

        static byte Sample3DStructures(
            int x,
            int y,
            int z,
            int dx,
            int dz,
            int pz,
            int groundY,
            byte zone,
            uint seed,
            int mapWidth,
            in NativeArray<MapColumnData> columns)
        {
            // A. CENTRAL RELIQUARY SHRINE ROTUNDA (ref 10) at (250, 259), floor y=14, spire tip y=41.
            if (dx <= 12 && dz <= 12 && y >= CourtY + 1 && y <= 43)
            {
                byte shrine = SampleCentralShrine(x, y, z, dx, dz);
                if (shrine != 0)
                    return shrine;
            }

            // B. FOUR RUINED GOTHIC DOUBLE-ARCH BUTTRESSES surrounding the Shrine (ref 10).
            if (dx >= 12 && dx <= 34 && dz >= 12 && dz <= 34 && y >= CourtY + 1 && y <= 36)
            {
                byte arches = SampleRuinedGothicArches(x, y, z, dx, dz, seed);
                if (arches != 0)
                    return arches;
            }

            // C. Small mossy stone sarcophagi & corner shrine braziers on the central plaza (ref 10 bottom-left).
            if (zone == ShrineZone.Court && y >= CourtY + 1 && y <= CourtY + 4)
            {
                if (dx >= 34 && dx <= 38 && dz >= 16 && dz <= 20 && y <= CourtY + 2)
                {
                    if (y == CourtY + 2 && (dx == 36 && dz == 18)) return (byte)BlockID.JUNGLE_AMBER_GOLD;
                    return (y == CourtY + 2) ? (byte)BlockID.JUNGLE_RUIN_STONE : (byte)BlockID.TOMB_SLATE;
                }
                if (dx >= 26 && dx <= 28 && dz >= 40 && dz <= 42)
                {
                    if (y == CourtY + 1) return (byte)BlockID.JUNGLE_CARVED_WALL;
                    if (y == CourtY + 2) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                    if (y == CourtY + 3 && dx == 27 && dz == 41) return (byte)BlockID.JUNGLE_SHRINE_WINDOW;
                    if (y == CourtY + 4 && dx == 27 && dz == 41) return (byte)BlockID.JUNGLE_AMBER_GOLD;
                }
            }

            // D. GRAND STAIRCASE WING BASTION PYLONS & RETAINING WALL (ref 11).
            if (pz >= 146 && pz <= 174 && dx >= 12 && dx <= 47 && y >= CourtY && y <= 36)
            {
                byte bastion = SampleGrandStairBastions(x, y, z, dx, pz, seed);
                if (bastion != 0)
                    return bastion;
            }

            // E. Tall Slender Ruined Temple Columns on the Upper Terrace overlooking the stairs (ref 11 silhouette).
            if (pz >= 118 && pz <= 146 && dx >= 16 && dx <= 45 && y >= UpperY + 1 && y <= 46)
            {
                byte col = SampleTerraceColumns(x, y, z, dx, pz);
                if (col != 0)
                    return col;
            }

            // F. Two framing monolith pillars at the foot of the grand stair approach court (pz=196..200, dx=26..29).
            if (pz >= 196 && pz <= 200 && dx >= 25 && dx <= 29 && y >= CourtY + 1 && y <= 30)
            {
                int lx = dx - 27;
                int lz = pz - 198;
                if (math.abs(lx) <= 1 && math.abs(lz) <= 1)
                {
                    int top = x < CenterX ? 28 : 25;
                    if (y <= top)
                    {
                        if (y == CourtY + 1 || y == CourtY + 6 || y == top) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                        return (byte)BlockID.JUNGLE_CARVED_WALL;
                    }
                }
            }

            // G. Base Sanctuary Backdrop Obelisks behind the spawn circles (pz=36..44, dx=24..38) for vista depth.
            if (pz >= 36 && pz <= 44 && dx >= 24 && dx <= 38 && y >= UpperY + 1 && y <= 39)
            {
                if ((dx == 26 || dx == 36) && pz >= 38 && pz <= 41)
                {
                    int maxH = dx == 26 ? 37 : 32;
                    if (y <= maxH)
                    {
                        if (y == UpperY + 1 || y == 28 || y == maxH) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                        if (y == maxH - 2 && pz == 39) return (byte)BlockID.JUNGLE_SHRINE_WINDOW;
                        return (byte)BlockID.JUNGLE_RUIN_STONE;
                    }
                }
            }

            // H. FLANK BRIDGE AMBER-GOLD LAMP BOLLARDS (ref 9 stone posts with subtle gilded caps).
            if (dz <= 156 && y >= BridgeY + 1 && y <= BridgeY + 3)
            {
                float bridgeAxis = BridgeOffsetX(z);
                int offX = (int)math.round(math.abs(dx - bridgeAxis));
                bool atLateralRamp = dz <= 15 || (pz >= 95 && pz <= 117);
                if (!atLateralRamp && offX == 6 && ((z - CenterZ + 270) % 18 == 0))
                {
                    if (y == BridgeY + 1) return (byte)BlockID.JUNGLE_CARVED_WALL;
                    if (y == BridgeY + 2) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                    if (y == BridgeY + 3) return (byte)BlockID.JUNGLE_SHRINE_WINDOW;
                }
            }

            // I. Hanging Jungle Roots, Trailing Ivy Curtains & Cliff Silhouette Pillars (ref 9 chasm cliffs).
            if (y > ChasmY + 2 && y <= 48)
            {
                byte foliage = SampleHangingRootsAndCliffRuins(x, y, z, dx, dz, groundY, zone, seed);
                if (foliage != 0)
                    return foliage;
            }

            // J. Low Jungle Shrubs / Palms around stair wing corners, checked by trunk position against real Court columns.
            if (y >= CourtY + 1 && y <= CourtY + 6 && dx >= 31 && dx <= 47 && dz >= 35 && dz <= 73)
            {
                int cx = (x + 2) / 11;
                int cz = (z + 2) / 11;
                uint h = DesertConfrontationTerrain.Hash3(cx, 19, cz, seed ^ 0x4E33u);
                if ((h & 3u) == 0u)
                {
                    int tx = cx * 11 + 5;
                    int tz = cz * 11 + 5;
                    int tdx = math.abs(tx - CenterX);
                    int tdz = math.abs(tz - CenterZ);
                    if (tdx >= 32 && tdx <= 46 && tdz >= 36 && tdz <= 72
                        && columns[tz * mapWidth + tx].blockKind == ShrineZone.Court)
                    {
                        int lx = math.abs(x - tx);
                        int lz = math.abs(z - tz);
                        int treeH = 4 + (int)((h >> 4) % 3u);
                        int rel = y - CourtY;
                        if (lx == 0 && lz == 0 && rel <= treeH - 1)
                            return (byte)BlockID.WOOD;
                        // Connected canopy attached to the trunk with no detached floating corner blocks.
                        if (rel == treeH - 1 && lx <= 1 && lz <= 1 && lx + lz <= 2)
                            return (byte)BlockID.TOMB_IVY;
                        if (rel == treeH && lx + lz <= 1)
                            return (byte)BlockID.TOMB_IVY;
                    }
                }
            }

            return 0;
        }

        // Octagonal bronze-domed Reliquary Shrine with 4 walkable portals, amber windows, and glowing golden warrior spire.
        static byte SampleCentralShrine(int x, int y, int z, int dx, int dz)
        {
            int cheb = math.max(dx, dz);
            int manh = dx + dz;

            // Octagonal perimeter check (radius 10, chamfered corners).
            bool inOctBase = cheb <= 10 && manh <= 15;
            bool inInnerHall = cheb <= 7 && manh <= 11;

            // 1. Grounded plinth step (y=15), keeping all 4 cardinal portals flush with the courtyard floor (y=14).
            if (y == CourtY + 1 && cheb <= 11 && manh <= 16)
            {
                bool cardinalDoor = (dx <= 3 || dz <= 3);
                if (cardinalDoor) return 0;
                return (cheb == 11 || manh == 16) ? (byte)BlockID.JUNGLE_STEP_STONE : (byte)BlockID.JUNGLE_MOSS_STONE;
            }

            // 2. Lower sanctuary walls (y=15..21): 4 open portals (dx<=3 or dz<=3, y<=19) + tall amber windows on diagonals.
            if (y >= CourtY + 1 && y <= 21 && inOctBase)
            {
                if (inInnerHall)
                {
                    if (y == CourtY + 1 && dx <= 1 && dz <= 1)
                        return (dx == 0 && dz == 0) ? (byte)BlockID.JUNGLE_AMBER_GOLD : (byte)BlockID.TOMB_SLATE;
                    return 0;
                }

                bool isDoorway = (dx <= 3 || dz <= 3) && y <= 19;
                if (isDoorway)
                    return 0;

                // Clean blazing amber stained-glass windows right on the OUTER diagonal facade (manh == 15).
                bool isOuterDiagonalWindow = (dx == 7 && dz == 8) || (dx == 8 && dz == 7);
                if (isOuterDiagonalWindow && y >= 17 && y <= 18)
                    return (byte)BlockID.JUNGLE_SHRINE_WINDOW;

                bool isCornerRib = (dx == 10 && dz <= 5) || (dz == 10 && dx <= 5) || (dx == 4 && dz == 10) || (dz == 4 && dx == 10);
                if (y == 21) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                if (isCornerRib || y == 20) return (byte)BlockID.JUNGLE_BRONZE_DOME;
                return (byte)BlockID.JUNGLE_RUIN_STONE;
            }

            // 3. Bright pale-stone crenellated octagonal parapet ringing the dark bronze dome (signature ref 10 silhouette).
            if (y == 22 && inOctBase)
                return (cheb == 10 || manh == 15) ? (byte)BlockID.JUNGLE_RUIN_STONE : (byte)BlockID.JUNGLE_BRONZE_DOME;
            if (y == 23 && cheb <= 10 && manh <= 15)
            {
                bool battlement = (cheb == 10 || manh == 15) && (((dx + dz) & 1) == 0);
                if (battlement) return (byte)BlockID.JUNGLE_RUIN_STONE;
                if (cheb <= 8 && manh <= 12) return (byte)BlockID.JUNGLE_BRONZE_DOME;
            }

            // 4. Stepped ribbed dark-bronze dome (y=24..29) — clean silhouette with subtle gilded ribs (no speckled mini-windows).
            if (y >= 24 && y <= 29)
            {
                float domeR = 8.4f - (y - 24) * 1.12f;
                float d = math.sqrt(dx * dx + dz * dz);
                if (d <= domeR)
                {
                    bool isRib = (dx == 0 || dz == 0 || dx == dz) && d >= domeR - 1.0f;
                    if (isRib && y <= 28)
                        return (byte)BlockID.JUNGLE_AMBER_GOLD;
                    return (byte)BlockID.JUNGLE_BRONZE_DOME;
                }
            }

            // 5. Radiant golden pedestal & heroic winged warrior statue spire (y=30..41).
            if (y >= 30 && y <= 41)
            {
                if (y <= 32 && dx <= 2 && dz <= 2 && dx + dz <= 3)
                    return y == 32 ? (byte)BlockID.JUNGLE_FRIEZE_GOLD : (byte)BlockID.JUNGLE_BRONZE_DOME;

                if (y >= 33 && y <= 34 && dx <= 1 && dz <= 1 && dx + dz <= 1)
                    return (byte)BlockID.JUNGLE_AMBER_GOLD;

                // Distinct winged angel/warrior silhouette visible cleanly inside the warm halo.
                if (y >= 35 && y <= 38)
                {
                    if (dx == 0 && dz == 0) return (byte)BlockID.JUNGLE_AMBER_GOLD;
                    if (y == 37 && dx <= 2 && dz == 0) return (byte)BlockID.JUNGLE_AMBER_GOLD; // Raised wingtips
                    if (y == 36 && dx == 1 && dz == 0) return (byte)BlockID.JUNGLE_AMBER_GOLD; // Shoulders
                    if (y == 38 && dx == 2 && dz == 0) return (byte)BlockID.JUNGLE_AMBER_GOLD; // Swept-up wingtips
                    if (y == 35 && dx <= 1 && dz == 0) return (byte)BlockID.JUNGLE_AMBER_GOLD; // Cloak flare
                }
                if (y == 39 && dx == 0 && dz == 0) return (byte)BlockID.JUNGLE_AMBER_GOLD; // Crowned head
                if (y >= 40 && y <= 41 && dx == 0 && dz == 0) return (byte)BlockID.JUNGLE_SHRINE_WINDOW; // Radiant beacon tip
            }

            return 0;
        }

        // Four tall weathered gothic double-arch ruins ringing the central shrine (ref 10).
        static byte SampleRuinedGothicArches(int x, int y, int z, int dx, int dz, uint seed)
        {
            // Canonical anchor in the NE quadrant (23, 23), rotated tangentially along X/Z.
            int rx = dx - 23;
            int rz = dz - 23;
            // Project onto local wall tangent axis u (along arch facade) and thickness v (perpendicular).
            float diagU = (rx - rz) * 0.70710678f;
            float diagV = (rx + rz) * 0.70710678f;
            float au = math.abs(diagU);
            float av = math.abs(diagV);

            if (au > 9.5f || av > 2.1f)
                return 0;

            int h = y - CourtY; // 1..22
            // Asymmetric jagged ruined skyline across the top of each arch.
            float ruinSeed = DesertConfrontationTerrain.ValueNoise2D(x * 0.25f, z * 0.25f, seed ^ 0x87B2u);
            int maxH = 19 - (int)math.round(au * 0.45f) + (ruinSeed > 0.62f ? 2 : -1);
            if (x < CenterX && z > CenterZ) maxH -= 2; // Natural variation across the 4 quadrants.
            if (h > maxH)
                return 0;

            // Three vertical piers framing two tall open gothic lancet arches (passable & transparent to Shrine glow!).
            if (IsInArchWindow(au, h))
                return 0;

            // Only grow moss/ivy tops when directly supported by solid masonry below (no floating overhangs).
            if (h == maxH && ruinSeed > 0.38f && h > 1 && !IsInArchWindow(au, h - 1))
                return (byte)BlockID.TOMB_IVY;
            if (h == maxH - 1 && ruinSeed > 0.50f)
                return (byte)BlockID.TOMB_MOSS;
            if (h == 1 || h == 15)
                return (byte)BlockID.TOMB_MOSS;
            if (h == 14 && au <= 8.5f && (ruinSeed < 0.45f))
                return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
            return (h <= 3 || (h % 5 == 0)) ? (byte)BlockID.TOMB_MOSS : (byte)BlockID.JUNGLE_RUIN_STONE;
        }

        static bool IsInArchWindow(float au, int h)
        {
            bool isPier = au >= 7.2f || au <= 1.2f;
            if (isPier || h < 1 || h > 13)
                return false;
            if (h >= 11)
            {
                float distC = math.abs(au - 4.2f);
                if (distC > 2.9f - (h - 10) * 0.75f)
                    return false;
            }
            return true;
        }

        // Massive carved wing bastion pylons framing the Grand Staircase & retaining wall (ref 11).
        static byte SampleGrandStairBastions(int x, int y, int z, int dx, int pz, uint seed)
        {
            if (dx >= 12 && dx <= 27 && pz >= 148 && pz <= 172)
            {
                int topY = 31;
                // Stepped temple crown turret & organic moss clusters (replaces single-block sawtooth dots).
                if (y == topY + 1)
                {
                    bool onRim = dx == 12 || dx == 27 || pz == 148 || pz == 172;
                    bool cornerBlock = (dx <= 14 || dx >= 25) && (pz <= 150 || pz >= 170);
                    if (cornerBlock) return (byte)BlockID.JUNGLE_RUIN_STONE;
                    if (onRim)
                    {
                        float mossPatch = DesertConfrontationTerrain.ValueNoise2D(x * 0.16f, z * 0.16f, seed ^ 0x3A17u);
                        if (mossPatch > 0.56f) return (byte)BlockID.TOMB_IVY;
                    }
                    return 0;
                }
                if (y == topY + 2)
                {
                    bool cornerCap = (dx == 13 || dx == 26) && (pz == 149 || pz == 171);
                    return cornerCap ? (byte)BlockID.JUNGLE_RUIN_STONE : (byte)0;
                }
                if (y > topY + 2)
                    return 0;

                // Deeply recessed square front portal/niche facing down the staircase court (pz >= 167, y=15..25).
                bool inFrontNiche = pz >= 167 && dx >= 16 && dx <= 23 && y >= 15 && y <= 25;
                if (inFrontNiche)
                {
                    if (pz == 167 && dx >= 19 && dx <= 20 && y >= 18 && y <= 20)
                        return (byte)BlockID.JUNGLE_SHRINE_WINDOW;
                    if (pz >= 168 && (dx == 16 || dx == 23))
                        return (y == 20) ? (byte)BlockID.JUNGLE_FRIEZE_GOLD : (byte)BlockID.JUNGLE_RUIN_STONE; // Fluted side pilasters
                    if (pz >= 169)
                        return 0;
                }

                // Shallow carved blind relief recesses on outer stair-facing flanks for rich architectural depth.
                bool inFlankNiche = (dx == 27 || dx == 12) && (pz >= 155 && pz <= 158 || pz >= 162 && pz <= 165) && y >= 21 && y <= 26;
                if (inFlankNiche)
                    return 0;

                // Hollow dark inner gallery doorway facing the stair flank right at stair height (y=19..24).
                if (pz >= 159 && pz <= 165 && dx >= 12 && dx <= 15 && y >= 19 && y <= 24 && pz <= 164)
                    return 0;

                if (y == topY)
                    return (byte)BlockID.JUNGLE_MOSS_STONE;
                if (y == topY - 1 || y == 27 || y == 20 || y == 15)
                    return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                // Bold corner pilasters & vertical central rib on long flank walls.
                bool corner = (dx <= 14 || dx >= 25) && (pz <= 150 || pz >= 170);
                bool flankRib = (dx == 27 || dx == 12) && pz == 160;
                if (corner || flankRib)
                    return (byte)BlockID.JUNGLE_RUIN_STONE;
                // Subtle moss creep near base and top seams.
                if ((y == 29 || y == 16) && DesertConfrontationTerrain.ValueNoise2D(x * 0.22f, z * 0.22f, seed ^ 0x5B21u) > 0.62f)
                    return (byte)BlockID.TOMB_MOSS;
                return (byte)BlockID.JUNGLE_CARVED_WALL;
            }

            // Long carved terrace retaining wall extending outward from the bastion pylons (dx in [28..47], pz in [148..154]).
            if (dx >= 28 && dx <= 47 && pz >= 148 && pz <= 154 && y >= CourtY && y <= UpperY)
            {
                if (y == UpperY)
                    return (byte)BlockID.JUNGLE_MOSS_STONE;
                if (y == UpperY - 1 || y == CourtY + 4)
                    return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                if (dx % 6 == 0 && pz >= 153)
                    return (byte)BlockID.JUNGLE_RUIN_STONE; // Vertical pilaster rib
                // Overhanging ivy tufts along the retaining wall lip.
                if (pz == 154 && y >= UpperY - 3 && DesertConfrontationTerrain.ValueNoise2D(x * 0.28f, z * 0.28f, seed ^ 0x6D1Bu) > 0.65f)
                    return (byte)BlockID.TOMB_IVY;
                return (byte)BlockID.JUNGLE_CARVED_WALL;
            }

            return 0;
        }

        // Slender tall ruined temple columns rising into the olive fog atop the Upper Terrace (ref 11).
        static byte SampleTerraceColumns(int x, int y, int z, int dx, int pz)
        {
            for (int i = 0; i < 4; i++)
            {
                int cdx, cpz, height;
                switch (i)
                {
                    case 0: cdx = 20; cpz = 136; height = 22; break;
                    case 1: cdx = 27; cpz = 128; height = 16; break;
                    case 2: cdx = 34; cpz = 140; height = 19; break;
                    default: cdx = 40; cpz = 124; height = 13; break;
                }

                int lx = math.abs(dx - cdx);
                int lz = math.abs(pz - cpz);
                if (lx > 1 || lz > 1 || y > UpperY + height)
                    continue;

                // Broken rounded column silhouette (1-block shaft above wide plinth).
                if (y == UpperY + 1)
                    return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                if (lx == 0 && lz == 0)
                    return (y == UpperY + height) ? (byte)BlockID.TOMB_MOSS : (byte)BlockID.JUNGLE_RUIN_STONE;
                if (y <= UpperY + 2 && lx + lz <= 1)
                    return (byte)BlockID.JUNGLE_CARVED_WALL;
            }

            return 0;
        }

        // Hanging woody jungle roots / trailing ivy curtains on chasm cliffs & distant silhouette pillars (ref 9).
        static byte SampleHangingRootsAndCliffRuins(
            int x,
            int y,
            int z,
            int dx,
            int dz,
            int groundY,
            byte zone,
            uint seed)
        {
            // Distant temple pillars rising silently out of the cliff ridges in the mist (dx >= 114).
            if (zone == ShrineZone.Cliff && dx >= 114 && dx <= 128 && y > groundY && y <= groundY + 14)
            {
                int cellZ = (z + 24) / 48;
                int pz = cellZ * 48;
                if (math.abs(z - pz) <= 1 && math.abs(dx - 118) <= 1)
                {
                    uint h = DesertConfrontationTerrain.Hash3(cellZ, 7, dx, seed ^ 0x91A3u);
                    if ((h & 1u) == 0u && y <= groundY + 9 + (int)((h >> 2) % 6u))
                        return (byte)BlockID.TOMB_SLATE;
                }
            }

            // Continuous drooping jungle roots hugging the mossy chasm mesa cliff without floating gaps (ref 9).
            if (zone == ShrineZone.Cliff && dz >= 54 && dz <= 108 && dx >= 96 && dx <= 112)
            {
                if (y >= groundY - 14 && y <= groundY && y >= ChasmY + 6)
                {
                    int zBucket = (z + 512) / 9;
                    uint rh = DesertConfrontationTerrain.Hash3(zBucket, 3, dx >> 2, seed ^ 0x62C9u);
                    int rz = zBucket * 9 + (int)(rh % 5u) + 2;
                    if (z == rz && (rh & 1u) == 0u)
                    {
                        int dropLen = 6 + (int)((rh >> 3) % 8u);
                        if (groundY - y <= dropLen && y <= 34)
                            return ((groundY - y) % 3 == 0) ? (byte)BlockID.TOMB_IVY : (byte)BlockID.WOOD;
                    }
                }
            }

            // Lush vertical ivy curtains draping directly down the outer cliff rock faces.
            if (zone == ShrineZone.Cliff && y <= groundY && y >= groundY - 8 && dx >= 50 && dx <= 112)
            {
                uint vh = DesertConfrontationTerrain.Hash3(x >> 1, 0, z >> 1, seed ^ 0x2F8Du);
                if ((vh % 11u) == 0u)
                {
                    int len = 3 + (int)((vh >> 5) % 5u);
                    if (groundY - y <= len)
                        return (byte)BlockID.TOMB_IVY;
                }
            }

            return 0;
        }

        static byte SampleGroundAndGeology(
            int x,
            int y,
            int z,
            int dx,
            int dz,
            int pz,
            int groundY,
            byte zone,
            uint seed)
        {
            int depth = groundY - y;

            // Circular inlaid temple compass medallion on Spawn Pads (R=22).
            if (zone == ShrineZone.SpawnPad && depth <= 1)
            {
                int dzS = math.abs(pz - 59);
                int r2 = dx * dx + dzS * dzS;
                if (r2 <= 169 && r2 >= 121) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                if (dx <= 1 || dzS <= 1) return (byte)BlockID.JUNGLE_STEP_STONE;
                return (byte)BlockID.JUNGLE_MOSS_STONE;
            }

            // Grand ceremonial staircase treads & bright carved stone side curbs.
            if (zone == ShrineZone.Stair)
            {
                if (depth == 0)
                    return dx == 11 ? (byte)BlockID.JUNGLE_RUIN_STONE : (byte)BlockID.JUNGLE_STEP_STONE;
                return (depth <= 2) ? (byte)BlockID.JUNGLE_CARVED_WALL : (byte)BlockID.TOMB_SLATE;
            }

            // Flank stone bridge surface with rich mossy stone patching & clean carved curbs.
            if (zone == ShrineZone.Bridge || zone == ShrineZone.RuinsMasonry)
            {
                if (depth == 0)
                {
                    if (zone == ShrineZone.RuinsMasonry)
                        return (byte)BlockID.JUNGLE_RUIN_STONE;
                    float patch = DesertConfrontationTerrain.Fbm2D(x * 0.085f, z * 0.085f, seed ^ 0x714Bu);
                    return patch > 0.62f ? (byte)BlockID.TOMB_MOSS : (byte)BlockID.JUNGLE_MOSS_STONE;
                }
                if (depth == 1) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                return (byte)BlockID.JUNGLE_CARVED_WALL;
            }

            if (zone == ShrineZone.Causeway || zone == ShrineZone.BridgeSlope)
            {
                if (depth == 0)
                    return (pz == 96 || pz == 116 || dz == 14) ? (byte)BlockID.JUNGLE_FRIEZE_GOLD : (byte)BlockID.JUNGLE_STEP_STONE;
                return (depth <= 2) ? (byte)BlockID.JUNGLE_CARVED_WALL : (byte)BlockID.TOMB_SLATE;
            }

            // Central circular plaza: weathered stone rings & generous organic moss patches (no harsh black ring).
            if (zone == ShrineZone.Court && depth == 0)
            {
                float r = math.sqrt(dx * dx + dz * dz);
                if (r >= 49.5f && r <= 51.5f) return (byte)BlockID.JUNGLE_RUIN_STONE;
                if ((r >= 32f && r <= 33.4f) || (r >= 14.5f && r <= 15.8f)) return (byte)BlockID.JUNGLE_STEP_STONE;
                if (r <= 14.5f && ((dx == 0 || dz == 0) && r > 10f)) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                float m = DesertConfrontationTerrain.Fbm2D(x * 0.065f, z * 0.065f, seed ^ 0x1B93u);
                if (m > 0.63f) return (byte)BlockID.TOMB_MOSS;
                return (byte)BlockID.JUNGLE_MOSS_STONE;
            }

            // Upper terrace paving with grand processional walkway leading from spawn toward the stairs & flanks.
            if (zone == ShrineZone.Terrace && depth == 0)
            {
                if (dx >= 44) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                if (dx <= 6 && pz >= 82 && pz <= 152) return (byte)BlockID.JUNGLE_STEP_STONE;
                if ((dx == 7 || dx == 8) && pz >= 82 && pz <= 152 && (pz % 6 == 0)) return (byte)BlockID.JUNGLE_FRIEZE_GOLD;
                if (pz >= 101 && pz <= 111 && dx >= 7 && dx <= 43) return (byte)BlockID.JUNGLE_STEP_STONE;
                float m = DesertConfrontationTerrain.Fbm2D(x * 0.06f, z * 0.06f, seed ^ 0x4C21u);
                return m > 0.66f ? (byte)BlockID.TOMB_MOSS : (byte)BlockID.JUNGLE_MOSS_STONE;
            }

            // Steep mossy jungle cliff faces & deep chasm rock.
            if (zone == ShrineZone.Cliff)
            {
                if (depth == 0)
                {
                    float gN = DesertConfrontationTerrain.Fbm2D(x * 0.075f, z * 0.075f, seed ^ 0x8F41u);
                    if (gN > 0.56f && y >= CourtY) return (byte)BlockID.TOMB_IVY;
                    return (byte)BlockID.TOMB_MOSS;
                }
                return SampleCliffStrata(x, y, z, seed);
            }

            // Deep foggy chasm bed.
            if (zone == ShrineZone.Chasm)
                return (y == groundY) ? (byte)BlockID.TOMB_SLATE : (byte)BlockID.STONE;

            if (depth <= 2) return (byte)BlockID.TOMB_MOSS;
            return SampleCliffStrata(x, y, z, seed);
        }

        /// <summary>
        /// Deterministic vegetation placement for "Забытое святилище" (kept completely outside Chunck.blocks).
        /// Places dense clumps of grass, ferns, and tall reeds along bastion walls, stair approaches, ruined arches,
        /// mossy patches, and bridge rims, plus wall-anchored hanging ivy curtains over terraces and cliffs.
        /// </summary>
        public static FoliagePlacement SampleFoliage(
            int x,
            int y,
            int z,
            byte below,
            byte posZ,
            byte negZ,
            byte posX,
            byte negX,
            uint seed)
        {
            // Skip deep chasm floor under fog and distant non-playable cliff rims to keep WebGL vertex count lean.
            if (y <= ChasmY + 2)
                return default;

            int dx = math.abs(x - CenterX);
            int dz = math.abs(z - CenterZ);
            if (dx > 106 || dz > 186)
                return default;

            int pz = z <= CenterZ ? z : ((2 * CenterZ) - z);

            // Protect spawn compass centers and central shrine interior/portals.
            if (dx <= 12 && dz <= 12 && y <= 23)
                return default;
            if (dx * dx + (pz - 59) * (pz - 59) <= 169 && y >= UpperY && y <= UpperY + 3)
                return default;

            uint h = DesertConfrontationTerrain.Hash3(x, y, z, seed ^ 0xA9E1u);

            // 1. Grounded vegetation (strictly requires solid natural/mossy block directly underneath).
            bool validFloor = below == (byte)BlockID.JUNGLE_MOSS_STONE
                           || below == (byte)BlockID.TOMB_MOSS
                           || below == (byte)BlockID.TOMB_IVY
                           || below == (byte)BlockID.JUNGLE_RUIN_STONE;
            bool onGrandStair = pz >= 152 && pz <= 176 && dx <= 11;

            // Keep outer cliff slopes light; concentrate lush foliage where players actually fight.
            bool inPlayableArea = dx <= 92 || (dz <= 162 && math.abs(dx - BridgeOffsetX(z)) <= 7.5f);

            if (validFloor && !onGrandStair && inPlayableArea)
            {
                float bridgeAxis = BridgeOffsetX(z);
                float bDist = math.abs(dx - bridgeAxis);
                bool onBridgeCenter = dz <= 160 && y >= BridgeY && y <= BridgeY + 2 && bDist < 3.6f;

                if (!onBridgeCenter)
                {
                    float clusterN = DesertConfrontationTerrain.Fbm2D(x * 0.11f + 3.7f, z * 0.11f - 5.1f, seed ^ 0x71C3u);
                    float bias = 0f;

                    // Lush borders along mossy patches, bastion walls, stair approaches, arches & bridge rims (refs 9, 10, 11).
                    if (below == (byte)BlockID.TOMB_MOSS || below == (byte)BlockID.TOMB_IVY) bias += 0.28f;
                    if (posZ != 0 || negZ != 0 || posX != 0 || negX != 0) bias += 0.28f;
                    if (pz >= 142 && pz <= 194 && dx >= 11 && dx <= 47) bias += 0.26f;
                    if (dx >= 12 && dx <= 35 && dz >= 12 && dz <= 35 && y >= CourtY + 1) bias += 0.22f;
                    if (dz <= 160 && y >= BridgeY && y <= BridgeY + 2 && bDist >= 3.6f && bDist <= 5.6f) bias += 0.26f;
                    // Keep distant base walkway slightly calmer.
                    if (y == UpperY + 1 && pz < 138 && dx <= 18) bias -= 0.16f;

                    float score = clusterN + bias;
                    if (score > 0.62f)
                    {
                        float roll = (h & 1023u) * (1f / 1023f);
                        float spawnProb = math.saturate((score - 0.56f) * 1.40f);
                        if (roll < spawnProb)
                        {
                            uint typeRoll = (h >> 10) % 100u;
                            FoliageKind kind;
                            byte scaleQ;
                            byte widthQ;

                            bool nearWall = posZ != 0 || negZ != 0 || posX != 0 || negX != 0;
                            if ((nearWall || score > 0.98f) && typeRoll < 34u)
                            {
                                kind = FoliageKind.Reed;
                                scaleQ = (byte)(132 + ((h >> 18) % 62u)); // 1.32..1.93
                                widthQ = (byte)(98 + ((h >> 24) % 26u));  // 0.98..1.23
                            }
                            else if ((below == (byte)BlockID.TOMB_MOSS || below == (byte)BlockID.TOMB_IVY || nearWall) && typeRoll < 70u)
                            {
                                kind = FoliageKind.Fern;
                                scaleQ = (byte)(88 + ((h >> 18) % 44u));  // 0.88..1.31
                                widthQ = (byte)(116 + ((h >> 24) % 34u)); // 1.16..1.49
                            }
                            else
                            {
                                kind = FoliageKind.Grass;
                                scaleQ = (byte)(68 + ((h >> 18) % 40u));  // 0.68..1.07
                                widthQ = (byte)(98 + ((h >> 24) % 28u));  // 0.98..1.25
                            }

                            return new FoliagePlacement
                            {
                                kind = kind,
                                scaleQ = scaleQ,
                                widthQ = widthQ,
                                shade = (byte)((h >> 2) & 255u)
                            };
                        }
                    }
                }
            }

            // 2. Wall-anchored hanging vines draped down retaining walls, bastions, ruined arches & bridge ledges.
            bool vineZone = (pz >= 146 && pz <= 176 && dx >= 12 && dx <= 49 && y >= 15 && y <= 31)
                         || (dx >= 11 && dx <= 36 && dz >= 11 && dz <= 36 && y >= 18 && y <= 34)
                         || (dz <= 160 && y >= 14 && y <= 17 && math.abs(dx - BridgeOffsetX(z)) <= 8.2f)
                         || (dx >= 48 && dx <= 104 && dz <= 172 && y >= 14 && y <= 36);
            if (vineZone && !onGrandStair)
            {
                float vineN = DesertConfrontationTerrain.Fbm2D(x * 0.16f - 1.9f, z * 0.16f + 4.3f, seed ^ 0x3D57u);
                if (vineN > 0.49f && ((h >> 6) & 1u) == 0u)
                {
                    byte face;
                    if (IsVineAnchorWall(posZ)) face = 0;
                    else if (IsVineAnchorWall(negZ)) face = 1;
                    else if (IsVineAnchorWall(posX)) face = 2;
                    else if (IsVineAnchorWall(negX)) face = 3;
                    else return default;

                    return new FoliagePlacement
                    {
                        kind = FoliageKind.HangingVine,
                        face = face,
                        scaleQ = (byte)(115 + ((h >> 16) % 75u)), // 1.15..1.89 drape length
                        widthQ = 100,
                        shade = (byte)((h >> 4) & 255u)
                    };
                }
            }

            return default;
        }

        static bool IsVineAnchorWall(byte blockId)
        {
            return blockId == (byte)BlockID.JUNGLE_CARVED_WALL
                || blockId == (byte)BlockID.JUNGLE_FRIEZE_GOLD
                || blockId == (byte)BlockID.JUNGLE_RUIN_STONE
                || blockId == (byte)BlockID.TOMB_MOSS
                || blockId == (byte)BlockID.TOMB_IVY
                || blockId == (byte)BlockID.TOMB_SLATE;
        }

        static byte SampleCliffStrata(int x, int y, int z, uint seed)
        {
            float wave = math.sin(x * 0.045f) * 1.1f + math.cos(z * 0.045f) * 1.1f;
            int band = ((int)math.floor(y + wave)) % 8;
            if (band < 0) band += 8;

            switch (band)
            {
                case 0:
                case 1:
                    return (byte)BlockID.TOMB_SLATE;
                case 2:
                case 3:
                    return (byte)BlockID.TOMB_MOSS;
                case 4:
                    return (byte)BlockID.JUNGLE_CARVED_WALL;
                case 5:
                    return (byte)BlockID.STONE;
                default:
                    return (byte)BlockID.TOMB_MOSS;
            }
        }

        static float EvaluateCrag(int dx, int pz, float cx, float cz, float radius, float n)
        {
            float rx = dx - cx;
            float rz = pz - cz;
            float d = math.sqrt(rx * rx + rz * rz) + (n - 0.5f) * 3.5f;
            if (d >= radius)
                return 0f;
            return 1f - math.smoothstep(radius * 0.25f, radius, d);
        }
    }
}
