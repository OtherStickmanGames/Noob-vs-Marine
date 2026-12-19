using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Legacy.Voxel
{
    internal static class PylonZone
    {
        public const byte Courtyard = 0;
        public const byte StonePaving = 1;
        public const byte Ramp = 2;
        public const byte OasisBasin = 3;
        public const byte SpawnPad = 4;
        public const byte QuarryCliff = 5;
    }

    /// <summary>
    /// Precomputes column height and surface zone metadata per (x, z) column
    /// for the "Мини Пилоны" (Sunken Sandstone Pylon Sanctuary) arena inside Burst.
    /// </summary>
    [BurstCompile]
    public struct PrepareMiniPylonsColumnsJob : IJobParallelFor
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

            MiniPylonsTerrain.ComputeColumn(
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
    /// Deterministic, Burst-compatible 3D voxel generator for "Мини Пилоны".
    /// Replaces the flat heightmap with a multi-tiered sunken sandstone sanctuary:
    /// monumental tapered pylons with walk-through halls, an elevated upper deck & 4 stone viaducts
    /// linked by wide ramps, flanking twin pylon bastions, ruined obelisk cover, and terraced quarry cliffs.
    /// 180-degree point-symmetric around (215, 180) bridging SpawnOne (80, 59) <-> SpawnTwo (350, 301).
    /// </summary>
    public static class MiniPylonsTerrain
    {
        public const int BaseFloorY = 10;
        public const int MidDeckY = 18;
        public const int ArenaCenterX = 215;
        public const int ArenaCenterZ = 180;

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
            bool mirrored = z > ArenaCenterZ;
            int px = mirrored ? ((2 * ArenaCenterX) - x) : x;
            int pz = mirrored ? ((2 * ArenaCenterZ) - z) : z;

            float duneN = DesertConfrontationTerrain.Fbm2D(px * 0.018f + 5.1f, pz * 0.018f - 3.4f, seed ^ 0x3F21u);
            float microN = DesertConfrontationTerrain.Fbm2D(px * 0.062f - 2.2f, pz * 0.062f + 8.7f, seed ^ 0x9B14u);

            // Base courtyard height: broad gentle sand swells without spiky single-voxel noise.
            float h = BaseFloorY + (duneN - 0.5f) * 2.2f + (microN - 0.5f) * 0.45f;
            zone = PylonZone.Courtyard;

            // Central world offsets (always symmetrical across Z=180 without mirroring discontinuities).
            int dx = math.abs(x - ArenaCenterX);
            int dz = math.abs(z - ArenaCenterZ);

            // Broad sunken diagonal processional avenue & carved stone axes linking spawns and center.
            float diagDist = PointToSegmentDist(px, pz, 80f, 59f, ArenaCenterX, ArenaCenterZ);
            if (diagDist < 22f)
            {
                float t = 1f - math.smoothstep(10f, 22f, diagDist);
                h = math.lerp(h, BaseFloorY, t);
                if (diagDist <= 13f)
                    zone = PylonZone.StonePaving;
            }

            // Keep foreground under Choose Team Cam (px=160..240, pz=24..96 -> north Z=264..336) flat & calm.
            if (px >= 160 && px <= 240 && pz >= 24 && pz <= 96)
            {
                h = BaseFloorY;
                if (px >= 174 && px <= 228 && pz >= 38 && pz <= 92)
                    zone = PylonZone.StonePaving;
            }

            // Axial paved courtyards around the Central Sanctuary & along the 4 viaduct corridors.
            if ((dx <= 26 && dz <= 26) || (dx <= 10 && dz <= 76) || (dz <= 10 && dx <= 96))
            {
                h = BaseFloorY;
                zone = PylonZone.StonePaving;
            }

            // Shallow dry stone oasis channels flanking the center (smooth y=8..10 so always easily walkable).
            float channelX = math.abs(dx - 52f + math.sin(dz * 0.045f) * 8f);
            if (channelX < 14f && dz > 24 && dz < 116)
            {
                float cBlend = 1f - math.smoothstep(5f, 14f, channelX);
                h = math.min(h, math.lerp(h, BaseFloorY - 1.8f, cBlend));
                if (cBlend > 0.45f)
                    zone = PylonZone.OasisBasin;
            }

            // Flanking Pylon Bastion Courtyards (px=266..330, pz=90..140 in canonical; mirrored automatically).
            if ((px >= 264 && px <= 332 && pz >= 90 && pz <= 140)
                || (px >= 118 && px <= 178 && pz >= 146 && pz <= 180)
                || (px >= 252 && px <= 312 && pz >= 146 && pz <= 180))
            {
                h = BaseFloorY;
                zone = PylonZone.StonePaving;
            }

            // 1. Central N/S Ramps leading smoothly onto the Viaducts (dz in [53..77], dx <= 5 -> 24 blocks run for 8 rise = 0.33/voxel).
            if (dx <= 5 && dz >= 53 && dz <= 77)
            {
                float t = 1f - math.saturate((dz - 53f) / 24f);
                h = math.max(h, math.lerp(BaseFloorY, MidDeckY, t));
                zone = PylonZone.Ramp;
            }

            // 2. Central E/W Ramps extending west/east past the outer pylon bastions (dx in [85..109], dz <= 5).
            if (dz <= 5 && dx >= 85 && dx <= 109)
            {
                float t = 1f - math.saturate((dx - 85f) / 24f);
                h = math.max(h, math.lerp(BaseFloorY, MidDeckY, t));
                zone = PylonZone.Ramp;
            }

            // 3. Flank Twin-Pylon Viaduct Ramps on BOTH ends (west entry px=242..266 and east exit px=302..326).
            if (pz >= 110 && pz <= 120)
            {
                if (px >= 242 && px <= 266)
                {
                    float t = math.saturate((px - 242f) / 24f);
                    h = math.max(h, math.lerp(BaseFloorY, MidDeckY, t));
                    zone = PylonZone.Ramp;
                }
                else if (px >= 302 && px <= 326)
                {
                    float t = 1f - math.saturate((px - 302f) / 24f);
                    h = math.max(h, math.lerp(BaseFloorY, MidDeckY, t));
                    zone = PylonZone.Ramp;
                }
            }

            // Choose-Team-Cam Vista Court (px=165..235, pz=38..82 on south -> mirrored 195..265, 278..322 on north under camera!).
            if (px >= 165 && px <= 235 && pz >= 38 && pz <= 82)
            {
                h = BaseFloorY;
                zone = PylonZone.StonePaving;
            }

            // Terraced Sandstone Quarry Walls enclosing the 512x512 arena (smooth multi-bench frame, zero flat white box).
            int edgeDist = math.min(math.min(x, (mapWidth - 1) - x), math.min(z, (mapHeight - 1) - z));
            if (edgeDist < 42)
            {
                float ridgeN = DesertConfrontationTerrain.Fbm2D(x * 0.042f + 2.1f, z * 0.042f - 7.3f, seed ^ 0xC119u);
                float cragN = DesertConfrontationTerrain.Fbm2D(x * 0.11f, z * 0.11f, seed ^ 0x4E8Bu);
                float maxWall = math.min(heightMap - 2f, 44.5f);
                float cliffDist = edgeDist + (ridgeN - 0.5f) * 11f;
                float climbT = 1f - math.smoothstep(10f, 38f, cliffDist);
                float stepped = math.floor(climbT * 5f) / 5f;
                float target = math.lerp(h, maxWall - (1f - cragN) * 3.5f, math.lerp(climbT, stepped, 0.42f));
                if (edgeDist < 10)
                    target = math.max(target, maxWall - 2.5f + cragN * 2f);
                if (target > h)
                {
                    h = target;
                    zone = PylonZone.QuarryCliff;
                }
            }

            // Flat circular Spawn Sanctuaries (SpawnOne (80, 59) & mirrored SpawnTwo (350, 301), R=22).
            int dSpawnSq = (px - 80) * (px - 80) + (pz - 59) * (pz - 59);
            if (dSpawnSq <= 576) // R=24 blend
            {
                float dist = math.sqrt(dSpawnSq);
                float blend = 1f - math.smoothstep(20f, 24f, dist);
                h = math.lerp(h, BaseFloorY, blend);
                if (dist <= 20f)
                    zone = PylonZone.SpawnPad;
            }

            groundY = math.clamp(h, 4f, heightMap - 2f);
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

                return SampleQuarryStrata(worldX, worldY, worldZ, rule.seed);
            }

            MapColumnData col = columns[(worldZ * rule.mapWidth) + worldX];
            int groundY = (int)math.floor(col.solidHeight);

            bool mirrored = worldZ > ArenaCenterZ;
            int px = mirrored ? ((2 * ArenaCenterX) - worldX) : worldX;
            int pz = mirrored ? ((2 * ArenaCenterZ) - worldZ) : worldZ;

            // Keep Spawn circles (R=20) clear overhead so BotSpawnPoints drops never collide with architecture.
            int dSpawnSq = (px - 80) * (px - 80) + (pz - 59) * (pz - 59);
            if (dSpawnSq <= 400 && worldY > groundY)
                return 0;

            // 1. Multi-level 3D Pylons, Upper Viaduct Bridges, Portals & Tactical Obelisk Cover.
            if (worldY > groundY && worldY <= 46)
            {
                byte structure = Sample3DStructures(worldX, worldY, worldZ, px, pz, groundY, col.blockKind, rule.seed);
                if (structure != 0)
                    return structure;
            }

            if (worldY > groundY)
                return 0;

            // 2. Floor patterns & stratified quarry bedrock.
            return SampleGroundAndGeology(worldX, worldY, worldZ, px, pz, groundY, col.blockKind, rule.seed);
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
            int dx = math.abs(worldX - ArenaCenterX);
            int dz = math.abs(worldZ - ArenaCenterZ);

            // A. GRAND CENTRAL DUAL-LEVEL PYLON SANCTUARY at (215, 180), |dx| <= 23, |dz| <= 23.
            if (dx <= 23 && dz <= 23)
            {
                byte centerBlock = SampleCentralSanctuary(worldX, y, worldZ, dx, dz, seed);
                if (centerBlock != 0)
                    return centerBlock;
            }

            // B. FOUR WIDE STONE VIADUCT BRIDGES (MidDeckY = 18, width = 11..13, clear y=11..16 underneath).
            // B1. North & South Viaducts connecting Center (dz=18..53) onto the N/S Ramps.
            if (dx <= 6 && dz >= 18 && dz <= 53)
            {
                byte v = SampleViaductDeck(worldX, y, worldZ, dx == 6, dz == 35, seed);
                if (v != 0) return v;
            }

            // B2. East & West Viaducts connecting Center (dx=18..85) through Side Walk-Through Pylons onto E/W Ramps.
            if (dz <= 6 && dx >= 18 && dx <= 85)
            {
                byte v = SampleViaductDeck(worldX, y, worldZ, dz == 6, dx == 50 || dx == 74, seed);
                if (v != 0) return v;
            }

            // B3. Flanking Twin-Pylon Bastion Bridges (canonical SE pylon bastion px=266..314, pz=100..130 + mirror NW).
            if (px >= 266 && px <= 314 && pz >= 100 && pz <= 130)
            {
                byte b = SampleFlankTwinPylonBastion(worldX, y, worldZ, px, pz, seed);
                if (b != 0) return b;
            }

            // C. SIDE AXIS WALK-THROUGH PYLON TOWERS framing the E/W Viaducts (dx in [48..62], dz in [0..14]).
            // Because dz<=6 viaduct carries players straight through the upper gallery (y=18..25) and ground level (y=11..16)!
            if (dx >= 46 && dx <= 62 && dz <= 15)
            {
                byte sideTower = SampleAxisGatePylon(worldX, y, worldZ, dx, dz, seed);
                if (sideTower != 0) return sideTower;
            }

            // D. DIAGONAL APPROACH GUARD PYLONS (canonical px=104..138, pz=76..118, framing Spawn approaches without blocking them).
            // Two flanking massive tapered pylons on opposite sides of the spawn approach diagonal, bridged by a ruined arch at y=18..21.
            if (px >= 104 && px <= 142 && pz >= 76 && pz <= 118)
            {
                byte gate = SampleDiagonalGuardPylons(worldX, y, worldZ, px, pz, seed);
                if (gate != 0) return gate;
            }

            // E. CHOOSE-TEAM VISTA MONOLITH ATRIUM (canonical px=176..228, pz=48..80; mirrored right in Choose Team Cam view at Z=280..312!).
            if (px >= 176 && px <= 228 && pz >= 48 && pz <= 80)
            {
                byte atrium = SampleVistaAtriumPylons(worldX, y, worldZ, px, pz, seed);
                if (atrium != 0) return atrium;
            }

            // F. TACTICAL RUINED OBELISK PILLARS & STONE COVER CLUSTERS across open courtyards & outer north ruins.
            // Protect Choose Team Cam corridor around X=[192..252], Z>=330 while enriching flank vistas.
            bool inNorthRuins = worldZ >= 352 && worldZ <= 448 && worldX >= 64 && worldX <= 448 && math.abs(worldX - 222) > 36;
            if (zone != PylonZone.QuarryCliff && zone != PylonZone.Ramp && zone != PylonZone.SpawnPad
                && y <= groundY + 11 && ((pz >= 34 && pz <= 165) || inNorthRuins))
            {
                int oxCoord = inNorthRuins ? worldX : px;
                int ozCoord = inNorthRuins ? worldZ : pz;
                byte cover = SampleCourtyardObelisks(worldX, y, worldZ, oxCoord, ozCoord, groundY, seed);
                if (cover != 0) return cover;
            }

            return 0;
        }

        static byte SampleCentralSanctuary(int worldX, int y, int worldZ, int dx, int dz, uint seed)
        {
            // 1. Sacred central altar brazier at (215, 180) on ground floor (wide corridors remain around it!).
            if (dx <= 1 && dz <= 1 && y >= BaseFloorY + 1 && y <= BaseFloorY + 3)
            {
                if (dx == 0 && dz == 0)
                {
                    if (y == BaseFloorY + 1) return (byte)BlockID.PYLON_ALTAR;
                    if (y == BaseFloorY + 2) return (byte)BlockID.TEMPLE_BRAZIER;
                    return 0;
                }
                if (y == BaseFloorY + 1)
                    return (byte)BlockID.DARK_DESERT_1;
                return 0;
            }

            // 2. Second-tier Sun Deck Floor (y = 17..18) across |dx|<=18, |dz|<=18, with a central open skylight shaft (|dx|<=4, |dz|<=4).
            if ((y == MidDeckY - 1 || y == MidDeckY) && dx <= 18 && dz <= 18)
            {
                bool centerSkylight = dx <= 4 && dz <= 4;
                if (!centerSkylight)
                {
                    bool trim = (dx == 5 && dz <= 5) || (dz == 5 && dx <= 5) || dx == 18 || dz == 18;
                    if (y == MidDeckY && trim)
                        return (byte)BlockID.PYLON_RIB;
                    return y == MidDeckY ? (byte)BlockID.PYLON_PAVING : (byte)BlockID.PYLON_ASHLAR;
                }
            }

            // Low broken parapet rim around central skylight & deck edges (y = MidDeckY + 1, keeping walkways wide open!).
            if (y == MidDeckY + 1 && dx <= 18 && dz <= 18)
            {
                bool onSkylightRim = (dx == 5 && dz <= 5 && dz >= 3) || (dz == 5 && dx <= 5 && dx >= 3);
                if (onSkylightRim)
                    return (dx == 5 && dz == 5) ? (byte)BlockID.TEMPLE_BRAZIER : (byte)BlockID.PYLON_ASHLAR;
            }

            // 3. Four Monumental Corner Tapered Pylons framing the Central Sanctuary (|dx| in [8..21], |dz| in [8..21]).
            // Clean trapezoid profiles without dangling cantilever stubs.
            if (dx >= 8 && dx <= 21 && dz >= 8 && dz <= 21 && y >= BaseFloorY + 1 && y <= 40)
            {
                int tierTaper = math.max(0, (y - BaseFloorY - 2) / 6); // 0..4
                int localMin = 8 + tierTaper / 2;
                int localMax = 21 - tierTaper;
                if (dx >= localMin && dx <= localMax && dz >= localMin && dz <= localMax)
                {
                    // Asymmetric ancient erosion on highest crowns (broken corners above y=32).
                    int topCap = 40 - ((dx + dz) & 3);
                    if (worldX < ArenaCenterX && worldZ > ArenaCenterZ) topCap -= 2;
                    if (y > topCap)
                        return 0;

                    // Interior diagonal lookout pocket at mid level (y=19..24) overlooking the central skylight.
                    bool innerNiche = dx >= localMin + 2 && dx <= localMax - 2 && dz >= localMin + 2 && dz <= localMax - 2;
                    if (innerNiche && y >= 19 && y <= 24)
                    {
                        if (dx == 14 && dz == 14 && y == 19) return (byte)BlockID.PYLON_ALTAR;
                        if (dx == 14 && dz == 14 && y == 20) return (byte)BlockID.TEMPLE_BRAZIER;
                        return 0;
                    }

                    // Tall vertical temple slit apertures on upper pylon faces (y=28..34) facing the axes.
                    if ((dx == 14 || dz == 14) && y >= 28 && y <= 34 && (dx <= localMin + 1 || dz <= localMin + 1))
                        return 0;

                    bool pilaster = (dx == localMin || dx == localMax) && (dz == localMin || dz == localMax);
                    bool cornice = y == 17 || y == 25 || y == 33;
                    bool goldBand = y == 26 && ((dx + dz) % 3 == 0);
                    return SamplePylonMasonry(worldX, y, worldZ, pilaster, cornice, goldBand, seed);
                }
            }

            // 4. Complete North & South Monumental Sky-Arch Lintels uniting corner pylon pairs cleanly across center (y=31..35).
            if (dx <= 10 && dz >= 12 && dz <= 16)
            {
                int archBottom = dx >= 8 ? 31 : 32;
                if (y >= archBottom && y <= 35)
                {
                    if (y == 35 && dx <= 3) return 0; // Weathered saddle dip along top crest only
                    bool cornice = y == 32 || y == 35;
                    bool gold = y == 33 && (dx % 3 == 0);
                    return SamplePylonMasonry(worldX, y, worldZ, dz == 12 || dz == 16, cornice, gold, seed);
                }
            }

            return 0;
        }

        static byte SampleAxisGatePylon(int worldX, int y, int worldZ, int dx, int dz, uint seed)
        {
            // Twin massive pylons flanking the East & West Viaducts (dx in [48..60], dz in [7..15]).
            // Complete overhead architrave lintel spanning safely across |dz| <= 6 at y=24..28 (no dangling ends!).
            if (dz <= 6)
            {
                if (dx >= 50 && dx <= 58)
                {
                    int bottom = dz >= 5 ? 24 : 25;
                    if (y >= bottom && y <= 28)
                    {
                        if (y == 28 && dz <= 2) return 0;
                        return SamplePylonMasonry(worldX, y, worldZ, dx == 50 || dx == 58, y == 25 || y == 27, y == 26 && (dz & 1) == 0, seed);
                    }
                }
                return 0;
            }

            int taper = math.max(0, (y - BaseFloorY - 2) / 6);
            int minX = 48 + taper;
            int maxX = 60 - taper;
            int minZ = 7 + taper / 2;
            int maxZ = 15 - taper;
            if (dx < minX || dx > maxX || dz < minZ || dz > maxZ || y > 35 - ((dx + dz) & 3))
                return 0;

            bool pilaster = (dx == minX || dx == maxX) && (dz == minZ || dz == maxZ);
            bool cornice = y == 17 || y == 25 || y == 31;
            return SamplePylonMasonry(worldX, y, worldZ, pilaster, cornice, y == 19 && dz == minZ, seed);
        }

        static byte SampleViaductDeck(int worldX, int y, int worldZ, bool isEdge, bool hasSupportPier, uint seed)
        {
            if (y == MidDeckY - 1 || y == MidDeckY)
            {
                if (y == MidDeckY && isEdge)
                    return (byte)BlockID.PYLON_RIB;
                return y == MidDeckY ? (byte)BlockID.PYLON_PAVING : (byte)BlockID.PYLON_ASHLAR;
            }

            if (y == MidDeckY + 1 && isEdge && ((worldX + worldZ) % 4 <= 1))
                return (byte)BlockID.PYLON_ASHLAR;

            // Grounded stone support piers beneath viaduct intervals (strictly on the outer 1-block edges so floor underneath is open!).
            if (hasSupportPier && isEdge && y >= BaseFloorY && y <= MidDeckY - 2)
                return SamplePylonMasonry(worldX, y, worldZ, true, y == MidDeckY - 2, false, seed);

            return 0;
        }

        static byte SampleFlankTwinPylonBastion(int worldX, int y, int worldZ, int px, int pz, uint seed)
        {
            // Canonical Flank Bastion at px in [266..314], pz in [100..130]:
            // Two flanking walk-in tapered pylon towers (pz=100..110 and pz=120..130) around a wide upper bridge at pz=110..120!
            if (pz >= 110 && pz <= 120)
            {
                // Connects ramps on both sides (px=242..266 and px=302..326) via elevated deck px=266..302 at y=17..18!
                if (px <= 302)
                {
                    bool edgeZ = pz == 110 || pz == 120;
                    return SampleViaductDeck(worldX, y, worldZ, edgeZ, px == 284, seed);
                }
                return 0;
            }

            // Flanking Twin Pylon Towers on pz=100..109 and pz=121..130, px=274..294.
            if (px < 274 || px > 294)
                return 0;

            int lz = pz <= 109 ? (pz - 100) : (130 - pz); // 0..9
            int lx = px - 274; // 0..20
            int taper = math.max(0, (y - BaseFloorY - 2) / 5);
            int maxY = 33 - ((lx + lz) % 3);
            if (lx < taper || lx > 20 - taper || lz < taper / 2 || lz > 9 - taper || y > maxY)
                return 0;

            // Hollow walk-through gallery on lower floor (y=11..16) along X=279..289!
            if (lx >= 6 && lx <= 14 && lz >= 2 && lz <= 7 && y >= 11 && y <= 16)
            {
                if (lx == 10 && lz == 5 && y == 11) return (byte)BlockID.PYLON_ALTAR;
                if (lx == 10 && lz == 5 && y == 12) return (byte)BlockID.TEMPLE_BRAZIER;
                return 0;
            }

            // Portal openings on side facing the bridge floor (lz <= 2, lx=8..12) and outward side (lz >= 7).
            if (lx >= 8 && lx <= 12 && y >= 11 && y <= 15)
                return 0;

            bool pilaster = (lx == taper || lx == 20 - taper) && (lz == taper / 2 || lz == 9 - taper);
            bool cornice = y == 17 || y == 25;
            return SamplePylonMasonry(worldX, y, worldZ, pilaster, cornice, y == 19 && (lx & 3) == 0, seed);
        }

        static byte SampleDiagonalGuardPylons(int worldX, int y, int worldZ, int px, int pz, uint seed)
        {
            // Twin monumental tapered approach pylons flanking the Spawn -> Center avenue, far outside spawn radius 20.
            // Pylon North-West of avenue: px=104..116, pz=102..114
            // Pylon South-East of avenue: px=126..138, pz=78..90
            bool onPylonA = px >= 104 && px <= 116 && pz >= 102 && pz <= 114;
            bool onPylonB = px >= 126 && px <= 138 && pz >= 78 && pz <= 90;
            if (!onPylonA && !onPylonB)
                return 0;

            int lx = onPylonA ? (px - 104) : (px - 126); // 0..12
            int lz = onPylonA ? (pz - 102) : (pz - 78);  // 0..12
            int taper = math.max(0, (y - BaseFloorY - 2) / 6); // 0..4
            int maxY = 34 - ((lx + lz) & 3);
            if (lx < taper || lx > 12 - taper || lz < taper || lz > 12 - taper || y > maxY)
                return 0;

            // Small glowing altar shrine niche carved into the avenue-facing base (y=11..15).
            if (lx >= 4 && lx <= 8 && lz >= 4 && lz <= 8 && y >= 11 && y <= 15)
            {
                if (lx == 6 && lz == 6 && y == 11) return (byte)BlockID.PYLON_ALTAR;
                if (lx == 6 && lz == 6 && y == 12) return (byte)BlockID.TEMPLE_BRAZIER;
                return 0;
            }
            if ((lx >= 5 && lx <= 7 || lz >= 5 && lz <= 7) && y >= 11 && y <= 14)
                return 0;

            bool pilaster = (lx == taper || lx == 12 - taper) && (lz == taper || lz == 12 - taper);
            bool cornice = y == 17 || y == 25 || y == 31;
            return SamplePylonMasonry(worldX, y, worldZ, pilaster, cornice, y == 18 && lx == 6, seed);
        }

        static byte SampleVistaAtriumPylons(int worldX, int y, int worldZ, int px, int pz, uint seed)
        {
            // Sits in px=176..228, pz=48..80 (mirrored automatically to X=202..254, Z=280..312 in Choose Team Cam view!).
            // Complete Karnak-style portal architrave uniting both flanking pylons smoothly via stepped corbels.
            if (px >= 189 && px <= 215 && pz >= 60 && pz <= 64)
            {
                int archBottom = (px <= 192 || px >= 212) ? 20 : 22;
                if (y >= archBottom && y <= 25)
                {
                    if (y == 25 && px >= 198 && px <= 206)
                        return 0; // Weathered saddle dip along top edge only, keeping unbroken span below
                    return SamplePylonMasonry(worldX, y, worldZ, pz == 60 || pz == 64, y == 22 || y == 24, y == 23 && (px & 1) == 0, seed);
                }
            }

            bool leftWing = px >= 180 && px <= 190 && pz >= 56 && pz <= 68;
            bool rightWing = px >= 214 && px <= 224 && pz >= 56 && pz <= 68;
            if (!leftWing && !rightWing)
                return 0;

            int lx = leftWing ? (px - 180) : (px - 214); // 0..10
            int lz = pz - 56; // 0..12
            int taper = math.max(0, (y - BaseFloorY - 2) / 5);
            int maxY = 27 - ((lx + lz) & 1);
            if (lx < taper || lx > 10 - taper || lz < taper || lz > 12 - taper || y > maxY)
                return 0;

            if (lx >= 3 && lx <= 7 && lz >= 4 && lz <= 8 && y >= 11 && y <= 16)
            {
                if (lx == 5 && lz == 6 && y == 11) return (byte)BlockID.TEMPLE_BRAZIER;
                return 0;
            }
            if ((lz <= 2 || lz >= 10) && lx >= 4 && lx <= 6 && y >= 11 && y <= 15)
                return 0;

            bool pilaster = (lx == taper || lx == 10 - taper) && (lz == taper || lz == 12 - taper);
            bool cornice = y == 17 || y == 23;
            return SamplePylonMasonry(worldX, y, worldZ, pilaster, cornice, y == 18 && ((lx + lz) & 1) == 0, seed);
        }

        static byte SampleCourtyardObelisks(int worldX, int y, int worldZ, int px, int pz, int groundY, uint seed)
        {
            // Deterministic coarse grid of small ruined obelisks & sandstone pillars (3x3..4x4) for tactical firefights.
            int cellX = (px + 4) / 24;
            int cellZ = (pz + 4) / 24;
            int ox = cellX * 24 + 8;
            int oz = cellZ * 24 + 8;

            // Protect major viaduct lanes, diagonal avenue, and central courtyard.
            if (math.abs(ox - ArenaCenterX) <= 32 && math.abs(oz - ArenaCenterZ) <= 32) return 0;
            if (math.abs(ox - ArenaCenterX) <= 14 || math.abs(oz - ArenaCenterZ) <= 14) return 0;
            if (PointToSegmentDist(ox, oz, 80f, 59f, ArenaCenterX, ArenaCenterZ) < 20f) return 0;
            if (ox >= 170 && ox <= 232 && oz >= 42 && oz <= 86) return 0;
            if ((ox - 80) * (ox - 80) + (oz - 59) * (oz - 59) <= 784) return 0; // Keep wide margin around spawn

            uint h = DesertConfrontationTerrain.Hash3(cellX, 13, cellZ, seed ^ 0x7A2Du);
            if ((h % 3u) != 0u)
                return 0;

            int dxO = math.abs(px - ox);
            int dzO = math.abs(pz - oz);
            if (dxO > 2 || dzO > 2)
                return 0;

            int maxRuin = groundY + 4 + (int)((h >> 4) % 6u);
            if (dxO + dzO >= 3 && y > groundY + 3)
                return 0;
            if (y > maxRuin)
                return 0;

            if (y == groundY + 1 || y == maxRuin)
                return (byte)BlockID.PYLON_FRIEZE;
            return (y <= groundY + 2 || (y % 4 == 0)) ? (byte)BlockID.PYLON_RIB : (byte)BlockID.PYLON_LIMESTONE;
        }

        static byte SamplePylonMasonry(int x, int y, int z, bool isPilaster, bool isCornice, bool isGold, uint seed)
        {
            if (isGold)
                return (byte)BlockID.PYLON_ALTAR;

            if (isCornice)
                return (byte)BlockID.PYLON_FRIEZE;

            if (isPilaster)
                return (byte)BlockID.PYLON_RIB;

            // Layered monumental courses built primarily from custom-painted Pylon Ashlar & weathered Limestone.
            float courseNoise = DesertConfrontationTerrain.ValueNoise2D(x * 0.20f, (y / 2) * 0.65f + z * 0.20f, seed ^ 0x41B9u);
            int course = y % 7;
            if (course == 3)
                return courseNoise < 0.72f ? (byte)BlockID.CANYON_CARVED : (byte)BlockID.PYLON_ASHLAR;
            if (course == 0 || y >= 33 || courseNoise > 0.64f)
                return (byte)BlockID.PYLON_LIMESTONE;
            return (byte)BlockID.PYLON_ASHLAR;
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

            // Quarry Cliffs along perimeter: horizontal stratified sandstone/slate benches.
            if (zone == PylonZone.QuarryCliff)
            {
                if (depth == 0 && worldY >= 40)
                {
                    float rimN = DesertConfrontationTerrain.Fbm2D(worldX * 0.06f, worldZ * 0.06f, seed ^ 0x19C3u);
                    return rimN < 0.55f ? (byte)BlockID.PYLON_ASHLAR : (byte)BlockID.PYLON_LIMESTONE;
                }
                return SampleQuarryStrata(worldX, worldY, worldZ, seed);
            }

            // Ramps & stairs built out of solid dressed sandstone masonry (never expose underground coal/granite on ramp sides!).
            if (zone == PylonZone.Ramp)
            {
                if (depth == 0)
                {
                    bool curb = math.abs(worldX - ArenaCenterX) == 5 || math.abs(worldZ - ArenaCenterZ) == 5 || pz == 110 || pz == 120;
                    return curb ? (byte)BlockID.PYLON_RIB : (byte)BlockID.PYLON_PAVING;
                }
                return SamplePylonMasonry(worldX, worldY, worldZ, false, false, false, seed);
            }

            // Carved stone courtyard compass around both Spawn circles (R=20).
            if (zone == PylonZone.SpawnPad && depth <= 1)
            {
                int dxs = math.abs(px - 80);
                int dzs = math.abs(pz - 59);
                int r2 = dxs * dxs + dzs * dzs;
                if (r2 <= 169 && r2 >= 121) return (byte)BlockID.PYLON_ASHLAR;
                if (dxs <= 1 || dzs <= 1) return (byte)BlockID.PYLON_RIB;
                return (byte)BlockID.PYLON_PAVING;
            }

            // Paved ceremonial avenues & sanctuary floors: custom carved paving slabs & ashlar borders.
            if (zone == PylonZone.StonePaving && depth <= 1)
            {
                float tileN = DesertConfrontationTerrain.Fbm2D(worldX * 0.065f, worldZ * 0.065f, seed ^ 0x62C4u);
                if (tileN < 0.68f) return (byte)BlockID.PYLON_PAVING;
                return tileN < 0.90f ? (byte)BlockID.PYLON_ASHLAR : (byte)BlockID.PYLON_LIMESTONE;
            }

            if (zone == PylonZone.OasisBasin && depth <= 1)
            {
                float bedN = DesertConfrontationTerrain.Fbm2D(worldX * 0.09f, worldZ * 0.09f, seed ^ 0x55A8u);
                return bedN < 0.58f ? (byte)BLOCKS.GRAVEL : (byte)BlockID.PYLON_LIMESTONE;
            }

            if (depth <= 1)
            {
                float sandN = DesertConfrontationTerrain.Fbm2D(worldX * 0.045f, worldZ * 0.045f, seed ^ 0x82D1u);
                if (sandN < 0.72f) return (byte)BlockID.PYLON_SAND;
                if (sandN < 0.90f) return (byte)BlockID.SAND_1;
                return (byte)BlockID.PYLON_LIMESTONE;
            }

            if (depth <= 5)
                return ((worldY & 1) == 0) ? (byte)BlockID.PYLON_LIMESTONE : (byte)BlockID.PYLON_ASHLAR;

            return DesertConfrontationTerrain.SampleDeepOreOrStone(worldX, worldY, worldZ, seed);
        }

        static byte SampleQuarryStrata(int x, int y, int z, uint seed)
        {
            float wave = math.sin(x * 0.032f) * 1.2f + math.cos(z * 0.032f) * 1.2f;
            int band = ((int)math.floor(y + wave)) % 9;
            if (band < 0) band += 9;

            switch (band)
            {
                case 0:
                case 1:
                    return (byte)BlockID.PYLON_ASHLAR;
                case 2:
                    return (byte)BlockID.TOMB_SLATE;
                case 3:
                case 4:
                    return (byte)BlockID.CANYON_CARVED;
                case 5:
                case 6:
                    return (byte)BlockID.PYLON_LIMESTONE;
                default:
                    return (byte)BlockID.DESERT_DIRT_1;
            }
        }

        static float PointToSegmentDist(float px, float pz, float ax, float az, float bx, float bz)
        {
            float abx = bx - ax;
            float abz = bz - az;
            float lenSq = math.max(1f, abx * abx + abz * abz);
            float t = math.saturate(((px - ax) * abx + (pz - az) * abz) / lenSq);
            float cx = ax + abx * t;
            float cz = az + abz * t;
            return math.distance(new float2(px, pz), new float2(cx, cz));
        }
    }
}
