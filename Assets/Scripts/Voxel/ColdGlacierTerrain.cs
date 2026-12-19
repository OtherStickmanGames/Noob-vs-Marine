using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Legacy.Voxel
{
    [BurstCompile]
    public struct PrepareColdGlacierColumnsJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<Color32> mapPixels;
        public int mapWidth;
        public int mapHeight;
        public int heightMap;
        public uint seed;
        [WriteOnly] public NativeArray<MapColumnData> columns;

        public void Execute(int index)
        {
            int z = index / mapWidth;
            int x = index - (z * mapWidth);

            float r = 0.4f, g = 0.4f, b = 0.4f;
            if (mapPixels.IsCreated && index < mapPixels.Length)
            {
                Color32 px = mapPixels[index];
                r = px.r * (1f / 255f);
                g = px.g * (1f / 255f);
                b = px.b * (1f / 255f);
            }

            float h = ((r + g + b) * (1f / 3f)) * math.max(1, heightMap - 5);
            byte zone = (byte)ColdGlacierTerrain.ColdZone.SnowPlain;

            if (g > r + 0.08f)
                zone = (byte)ColdGlacierTerrain.ColdZone.GreenSpawnSnow;

            // Measure local steepness from neighboring heightmap pixels for cliff strata placement.
            if (mapPixels.IsCreated && x > 0 && x < mapWidth - 1 && z > 0 && z < mapHeight - 1)
            {
                float hL = SampleMapH(x - 1, z);
                float hR = SampleMapH(x + 1, z);
                float hD = SampleMapH(x, z - 1);
                float hU = SampleMapH(x, z + 1);
                float grad = math.max(math.abs(hR - hL), math.abs(hU - hD));
                if (grad > 0.72f || h > 22f)
                    zone = (byte)ColdGlacierTerrain.ColdZone.SteepCliff;
            }

            // Carve / grade temple courts & ravine passes seamlessly into original terrain without distorting the ridge silhouette.
            h = ShapeTempleAndPortalGround(x, z, h, ref zone);

            // Safe flat ice-bay zones for spawn pads (80, 58) & (350, 58): keep landing zones clean.
            float spawn1Sq = ColdGlacierTerrain.DistSq(x, z, 80, 58);
            float spawn2Sq = ColdGlacierTerrain.DistSq(x, z, 350, 58);
            if (spawn1Sq <= 484f || spawn2Sq <= 484f) // R = 22
            {
                float d = math.sqrt(math.min(spawn1Sq, spawn2Sq));
                float blend = 1f - math.smoothstep(16f, 22f, d);
                h = math.lerp(h, 6.8f, blend);
            }
            else
            {
                // Organic Fbm-warped frozen glacier lake basins in flat snow bays (zero rigid ovals).
                float coastWarp = (DesertConfrontationTerrain.Fbm2D(x * 0.035f, z * 0.035f, seed ^ 0x91B7u) - 0.5f) * 0.42f;
                if (ColdGlacierTerrain.InOrganicLake(x, z, 128f, 216f, 34f, 52f, coastWarp) ||
                    ColdGlacierTerrain.InOrganicLake(x, z, 370f, 216f, 34f, 52f, coastWarp) ||
                    ColdGlacierTerrain.InOrganicLake(x, z, 248f, 346f, 56f, 36f, coastWarp * 0.7f))
                {
                    if (h < 9.2f)
                    {
                        h = math.min(h, 6.8f);
                        zone = (byte)ColdGlacierTerrain.ColdZone.GlacierLakeIce;
                    }
                }
            }

            // Soft organic saddle atop the central ridge for the Summit Sanctuary (y=38, avoids boxy rectangular pit!).
            if (x >= 220 && x <= 274 && z >= 104 && z <= 160 && zone != (byte)ColdGlacierTerrain.ColdZone.TempleCourt)
            {
                float nx = (x - ColdGlacierTerrain.RotundaCenterX) / 18f;
                float nz = (z - ColdGlacierTerrain.RotundaCenterZ) / 21f;
                float rDist = math.sqrt(nx * nx + nz * nz);
                if (rDist <= 1.45f)
                {
                    float blend = 1f - math.smoothstep(0.75f, 1.45f, rDist);
                    h = math.lerp(h, ColdGlacierTerrain.SummitCourtY + 0.5f, blend * 0.92f);
                    if (rDist <= 0.88f)
                    {
                        h = ColdGlacierTerrain.SummitCourtY + 0.5f;
                        zone = (byte)ColdGlacierTerrain.ColdZone.SummitCourt;
                    }
                }
            }

            columns[index] = new MapColumnData
            {
                solidHeight = math.clamp(h, 4f, heightMap - 2f),
                blockKind = zone
            };
        }

        float SampleMapH(int pxX, int pxZ)
        {
            int idx = pxZ * mapWidth + pxX;
            if ((uint)idx >= (uint)mapPixels.Length) return 6.7f;
            Color32 px = mapPixels[idx];
            return ((px.r + px.g + px.b) * (1f / 765f)) * math.max(1, heightMap - 5);
        }

        static float ShapeTempleAndPortalGround(int x, int z, float h, ref byte zone)
        {
            // North Cliff Temple lower portal forecourt & navigable flanking ramps (X=216..280, Z=248..308).
            if (x >= 216 && x <= 280 && z >= 248 && z <= 308)
            {
                // Central lower gate forecourt & portal apron: flush bay ground y = 7.
                if (x >= 234 && x <= 262 && z >= 276 && z <= 304)
                {
                    zone = (byte)ColdGlacierTerrain.ColdZone.TempleCourt;
                    return ColdGlacierTerrain.CaveFloorY + 0.5f;
                }

                // Upper cliff temple terrace carved cleanly into the headland (Z=252..275, X=228..268 -> deck y=25).
                if (x >= 228 && x <= 268 && z >= 252 && z <= 275)
                {
                    zone = (byte)ColdGlacierTerrain.ColdZone.TempleCourt;
                    return ColdGlacierTerrain.NorthBalconyY + 0.5f;
                }

                // Smooth flanking stair ramps (West X=220..233 & East X=263..276, Z=262..302): climbs 1 block per 2 Z steps!
                bool inWestRamp = x >= 220 && x <= 233 && z >= 262 && z <= 302;
                bool inEastRamp = x >= 263 && x <= 276 && z >= 262 && z <= 302;
                if (inWestRamp || inEastRamp)
                {
                    float t = math.saturate((300f - z) / 36f); // Z=300->0 (y=7), Z=264->1 (y=25)
                    float rampY = ColdGlacierTerrain.CaveFloorY + t * (ColdGlacierTerrain.NorthBalconyY - ColdGlacierTerrain.CaveFloorY) + 0.5f;
                    zone = (byte)ColdGlacierTerrain.ColdZone.TempleCourt;
                    return rampY;
                }
            }

            // West Cave Approach Ravine (X=156..190 around Z=130): smoothly opens through foothill berm to bay!
            if (x >= 156 && x <= 190 && z >= 112 && z <= 148)
            {
                float dz = math.abs(z - 130f);
                if (dz <= 9f)
                {
                    if (x >= 176)
                        zone = (byte)ColdGlacierTerrain.ColdZone.TempleCourt;
                    else
                        zone = (byte)ColdGlacierTerrain.ColdZone.SnowPlain;
                    return ColdGlacierTerrain.CaveFloorY + 0.5f;
                }
                if (dz <= 18f && x <= 184)
                {
                    float slopeBlend = 1f - math.smoothstep(9f, 18f, dz);
                    return math.lerp(h, ColdGlacierTerrain.CaveFloorY + 0.5f, slopeBlend);
                }
            }

            // East Cave Approach Ravine (X=306..342 around Z=134): smoothly opens through foothill berm to bay!
            if (x >= 306 && x <= 342 && z >= 116 && z <= 152)
            {
                float dz = math.abs(z - 134f);
                if (dz <= 9f)
                {
                    if (x <= 320)
                        zone = (byte)ColdGlacierTerrain.ColdZone.TempleCourt;
                    else
                        zone = (byte)ColdGlacierTerrain.ColdZone.SnowPlain;
                    return ColdGlacierTerrain.CaveFloorY + 0.5f;
                }
                if (dz <= 18f && x >= 312)
                {
                    float slopeBlend = 1f - math.smoothstep(9f, 18f, dz);
                    return math.lerp(h, ColdGlacierTerrain.CaveFloorY + 0.5f, slopeBlend);
                }
            }

            return h;
        }
    }

    /// <summary>
    /// Arctic glacier terrain built on top of the original Map.psd heightmap silhouette:
    /// preserves the central peninsula ridge, frozen perimeter bowl, and spawn bays while adding
    /// mountain-carved glacier caverns, rock-cut northern cliff temples, a summit ruin sanctuary,
    /// ice-bay outpost shrines, and ancient carved Nordic rune steles.
    /// </summary>
    public static class ColdGlacierTerrain
    {
        public enum ColdZone : byte
        {
            SnowPlain = 0,
            GreenSpawnSnow = 1,
            GlacierLakeIce = 2,
            SteepCliff = 3,
            TempleCourt = 4,
            SummitCourt = 5
        }

        // Authentic Map.psd ridge & bay anchors (512 x 512 world).
        internal const int RidgeCenterX = 248;
        internal const int RotundaCenterX = 246;
        internal const int RotundaCenterZ = 132;
        internal const int CaveFloorY = 7;
        internal const int NorthBalconyY = 25;
        internal const int SummitCourtY = 38;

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

                return SampleOuterRimGeology(worldX, worldY, worldZ, rule.wallTopY, rule.seed);
            }

            MapColumnData col = columns[(worldZ * rule.mapWidth) + worldX];
            int groundY = (int)math.floor(col.solidHeight);

            // 1. Evaluate cave carve bounds, portal arches & rotunda features.
            bool carvedAir = false;
            byte caveBlock = 0;
            bool isCaveFloorSurface = false;
            float caveNormDist = 99f;
            TryEvaluateCaveSystem(worldX, worldY, worldZ, groundY, out caveBlock, out carvedAir, out isCaveFloorSurface, out caveNormDist);
            if (carvedAir)
                return 0;

            // 2. Above-ground 3D temples, arches, shrines, ancient steles & wind-sheltered arctic spruces
            // (checked before cave wall glacier lining so carved portal masonry & runes override raw cave ice).
            byte structure = SampleAboveGroundStructures(worldX, worldY, worldZ, groundY, col.blockKind, in rule, in columns);
            if (structure != 0)
                return structure;

            if (caveBlock != 0)
                return caveBlock;

            if (worldY > groundY)
                return 0;

            // 3. Bright readable central glacier-ice cavern roadbed bordered by frost flagstone curbs.
            if (isCaveFloorSurface)
            {
                if (worldY == CaveFloorY || worldY == CaveFloorY + 1)
                {
                    if (caveNormDist <= 0.45f)
                        return (byte)BlockID.RIVER_ICE;
                    if (caveNormDist <= 0.56f)
                        return (byte)BlockID.POWDER_SNOW;
                    return (byte)BlockID.ARCTIC_FROST_PAVING;
                }
                return (byte)BlockID.STONE;
            }

            return SampleArcticGeology(worldX, worldY, worldZ, groundY, col.blockKind, rule.seed);
        }

        static bool TryEvaluateCaveSystem(
            int x,
            int y,
            int z,
            int groundY,
            out byte specialBlock,
            out bool carvedAir,
            out bool isCaveFloorSurface,
            out float normDistOut)
        {
            specialBlock = 0;
            carvedAir = false;
            isCaveFloorSurface = false;
            normDistOut = 99f;

            // Quick bounding box rejection outside the central ridge massif.
            if (x < 178 || x > 318 || z < 104 || z > 292)
                return false;

            // Skylight Oculus Shaft above Central Rotunda (246, 132), y = 12..SummitCourtY+2 (starts cleanly above y=11 Altar spire!).
            int rOculusSq = (x - RotundaCenterX) * (x - RotundaCenterX) + (z - RotundaCenterZ) * (z - RotundaCenterZ);
            if (rOculusSq <= 16 && y >= CaveFloorY + 5 && y <= SummitCourtY + 2)
            {
                carvedAir = true;
                return true;
            }
            if (rOculusSq > 16 && rOculusSq <= 24 && y >= 22 && y <= SummitCourtY)
            {
                specialBlock = (y % 4 == 0) ? (byte)BlockID.ARCTIC_GRANITE : (byte)BlockID.ARCTIC_GLACIER_ICE;
                return true;
            }

            // Wide cathedral proportions with gentle organic bend so tunnels never bulge into line of sight.
            float ewCurveZ = 132f + 1.8f * math.sin((x - 190f) * 0.045f);
            float ewDist = (x >= 180 && x <= 314) ? (math.abs(z - ewCurveZ) / 10.5f) : 99f;

            float rotDist = math.sqrt((x - RotundaCenterX) * (x - RotundaCenterX) + (z - RotundaCenterZ) * (z - RotundaCenterZ)) / 20.5f;

            float nsCurveX = RidgeCenterX + 1.4f * math.sin((z - 140f) * 0.032f);
            if (z >= 252) nsCurveX = math.lerp(nsCurveX, RidgeCenterX, math.saturate((z - 252f) / 16f));
            float nsHalfW = (z >= 266) ? 7.8f : 8.8f;
            float nsDist = (z >= RotundaCenterZ && z <= 284) ? (math.abs(x - nsCurveX) / nsHalfW) : 99f;

            float normDist = math.min(rotDist, math.min(ewDist, nsDist));
            normDistOut = normDist;
            if (normDist > 1.25f)
                return false;

            // Vaulted parabolic arch height profile: high spacious rotunda dome (y=23), wide tunnels (y=19).
            bool inRotunda = rotDist <= 1.0f && rotDist <= ewDist && rotDist <= nsDist;
            float baseCeil = inRotunda ? 23.0f : 19.0f;
            if (z >= 268) baseCeil = 18.0f;

            float clampedT = math.min(1f, normDist);
            float archCurve = math.sqrt(math.max(0f, 1f - clampedT * clampedT * 0.90f));
            int ceilY = (int)math.round(CaveFloorY + 3f + (baseCeil - CaveFloorY - 3f) * archCurve);

            bool inNorthBridgeSlab = z >= 252 && z <= 287 && x >= 228 && x <= 268;
            if (normDist <= 1.0f && y > CaveFloorY)
            {
                if (y <= ceilY && y <= groundY)
                {
                    byte rotProp = SampleRotundaInteriorProp(x, y, z, ceilY);
                    if (rotProp != 0)
                    {
                        specialBlock = rotProp;
                        return true;
                    }

                    // Occasional glacier icicle tips tucked ONLY against outer haunch shoulders (center stays wide open!).
                    if (normDist >= 0.80f && y >= ceilY - 2 && (DesertConfrontationTerrain.Hash3(x, 0, z, 0xA1CEu) & 7u) == 0u)
                    {
                        specialBlock = (byte)BlockID.ARCTIC_GLACIER_ICE;
                        return true;
                    }

                    carvedAir = true;
                    return true;
                }

                // Clear fragile thin (< 3 blocks) overburden right at unbridged E/W cave mouths.
                if (!inNorthBridgeSlab && y > ceilY && y <= groundY && groundY <= ceilY + 2)
                {
                    carvedAir = true;
                    return true;
                }
            }

            if (normDist <= 1.0f && y <= CaveFloorY)
            {
                isCaveFloorSurface = true;
                return true;
            }

            if (normDist > 1.0f && normDist <= 1.24f && y > CaveFloorY - 1 && y <= math.min(groundY, ceilY + 2))
            {
                // Periodic carved ribs & embedded glowing soul crystals illuminating cave passages.
                bool isRib = ((inRotunda || ewDist < nsDist) ? (x % 14 == 0) : (z % 14 == 0));
                if (isRib && y <= ceilY + 1)
                {
                    specialBlock = (y == 11) ? (byte)BlockID.ARCTIC_RUNE_STELE
                                 : (y == 12) ? (byte)BlockID.TOMB_SOUL
                                 : (byte)BlockID.ARCTIC_GRANITE;
                    return true;
                }

                if (y >= 11 && y <= 14 && ((DesertConfrontationTerrain.Hash3(x >> 1, y >> 1, z >> 1, 0xC4FEu) & 23u) == 0u))
                {
                    specialBlock = (byte)BlockID.TOMB_SOUL;
                    return true;
                }

                specialBlock = (byte)BlockID.ARCTIC_GLACIER_ICE;
                return true;
            }

            return false;
        }

        static byte SampleRotundaInteriorProp(int x, int y, int z, int ceilY)
        {
            int dx = math.abs(x - RotundaCenterX);
            int dz = math.abs(z - RotundaCenterZ);

            // Central Sanctum Altar beneath sky-well oculus (steps y=8, rune plinth y=9, glowing soul spire y=10..11).
            if (dx <= 2 && dz <= 2 && y <= 11)
            {
                if (dx == 0 && dz == 0 && (y == 10 || y == 11))
                    return (byte)BlockID.TOMB_SOUL;
                if (dx <= 1 && dz <= 1 && y <= 10)
                    return (byte)BlockID.ARCTIC_RUNE_STELE;
                if (y <= 8)
                    return (byte)BlockID.ARCTIC_FROST_PAVING;
            }

            // Four symmetrical rune pillars anchoring the Rotunda vault (leaving > 14-block wide cross passages).
            if (dx >= 11 && dx <= 13 && dz >= 11 && dz <= 13)
            {
                if (y <= ceilY + 1)
                {
                    if (y == 11 || y == 15) return (byte)BlockID.ARCTIC_RUNE_STELE;
                    return (byte)BlockID.ARCTIC_GRANITE;
                }
            }

            return 0;
        }

        static byte SampleAboveGroundStructures(int x, int y, int z, int groundY, byte zone, in VoxelWorldRule rule, in NativeArray<MapColumnData> columns)
        {
            // A. North Cliff-Cut Temple Balcony, Lower Cavern Gatehouse & Ruined Twin Towers.
            byte northTemple = SampleNorthCliffTemple(x, y, z, groundY);
            if (northTemple != 0)
                return northTemple;

            // B. West & East Cave Mouth Portal Arches.
            byte ewPortals = SampleEastWestCavePortals(x, y, z);
            if (ewPortals != 0)
                return ewPortals;

            // C. Central Ridge Summit Ruined Frost Sanctuary.
            byte summit = SampleSummitSanctuary(x, y, z, groundY);
            if (summit != 0)
                return summit;

            // D. Twin Ice-Bay Outpost Shrines & Wide Framing North Bay Obelisk Gates (clear of Choose Team hexes!).
            byte shrines = SampleBayShrinesAndFramingGates(x, y, z);
            if (shrines != 0)
                return shrines;

            // E. Ten Ancient Carved Nordic Rune Steles guarding approaches and mountain passes.
            byte steles = SampleAncientSteles(x, y, z, in rule, in columns);
            if (steles != 0)
                return steles;

            // F. Wind-sheltered arctic spruce clusters along calm perimeter snow hollows.
            return SampleArcticSpruceGroves(x, y, z, groundY, zone);
        }

        static byte SampleNorthCliffTemple(int x, int y, int z, int groundY)
        {
            if (x < 218 || x > 278 || z < 250 || z > 296)
                return 0;

            int dx = math.abs(x - RidgeCenterX);

            // 1. Lower Cliff Gatehouse Facade (Z=276..288) flanking the central 15-block wide cavern entrance (dx <= 7 open!).
            if (z >= 276 && z <= 288 && dx <= 15)
            {
                if (dx >= 8 && dx <= 14 && y >= CaveFloorY && y <= NorthBalconyY)
                {
                    if (dx >= 10 && dx <= 11 && z >= 286 && y >= 10 && y <= 21)
                        return (byte)BlockID.ARCTIC_RUNE_STELE;
                    return (y == 24 && dx % 2 == 0) ? (byte)BlockID.ARCTIC_RUNE_STELE : (byte)BlockID.ARCTIC_GRANITE;
                }

                // Monumental lintel & carved cornice bridging over the lower portal opening (y = 19..25, keeps y=8..18 open!).
                if (dx <= 14 && y >= 19 && y <= NorthBalconyY)
                {
                    if (y == NorthBalconyY)
                        return (byte)BlockID.ARCTIC_FROST_PAVING;
                    if (z >= 285 && y == 21 && (dx == 0 || dx == 4))
                        return (byte)BlockID.ARCTIC_RUNE_STELE;
                    return (byte)BlockID.ARCTIC_GRANITE;
                }
            }

            // Foreground Twin Brazier Pedestals flanking the paved approach forecourt (Z=290..293, dx=13..15).
            if (z >= 290 && z <= 293 && dx >= 13 && dx <= 15 && y >= CaveFloorY && y <= 13)
            {
                if (dx == 14 && z >= 291 && z <= 292)
                {
                    if (y == 12 || y == 13) return (byte)BlockID.TOMB_SOUL;
                    return (y == 10) ? (byte)BlockID.ARCTIC_RUNE_STELE : (byte)BlockID.ARCTIC_GRANITE;
                }
                if (y <= 8) return (byte)BlockID.ARCTIC_FROST_PAVING;
            }

            // Flanking masonry curb wall alongside stairs; inner curb stops at Z=276 so upper Z=264..275 ramp opens flush onto terrace!
            if (z >= 262 && z <= 296 && (dx == 29 || (dx == 15 && z >= 276)))
            {
                if (y >= groundY - 2 && y <= groundY + 2)
                    return (z % 8 == 0 && y == groundY + 2) ? (byte)BlockID.TOMB_SOUL : (byte)BlockID.ARCTIC_GRANITE;
            }

            // 2. Upper Cliff Temple Balcony & Twin Ruined Watchtowers (Z=252..275, deck = 25).
            if (z >= 252 && z <= 275 && dx <= 20)
            {
                if (y >= 19 && y <= NorthBalconyY)
                    return (y == NorthBalconyY) ? (byte)BlockID.ARCTIC_FROST_PAVING : (byte)BlockID.ARCTIC_GRANITE;

                // Twin asymmetrical ruined Nordic towers pushed cleanly forward to Z=256..266 so they silhouette proudly!
                if (dx >= 12 && dx <= 19 && z >= 256 && z <= 266 && y > NorthBalconyY)
                {
                    bool isWest = x < RidgeCenterX;
                    int towerMaxY = isWest ? 46 : 43;
                    int localH = towerMaxY - ((dx - 12 + z - 256) % 3);
                    if (y <= localH)
                    {
                        bool inTowerInterior = dx >= 14 && dx <= 17 && z >= 258 && z <= 264;
                        bool openDoor = z == 266 && (dx == 15 || dx == 16) && y <= 31;
                        bool runeSlit = (z == 266 || z == 256) && (dx == 15 || dx == 16) && y >= 33 && y <= 40;
                        if (inTowerInterior || openDoor)
                            return 0;
                        if (runeSlit)
                            return (byte)BlockID.ARCTIC_RUNE_STELE;
                        if (y == 35 || y == 41)
                            return (byte)BlockID.ARCTIC_GLACIER_ICE;
                        return (byte)BlockID.ARCTIC_GRANITE;
                    }
                }

                // Carved Sanctum Portal Arch spanning between the twin towers (Z=258..261, dx <= 11).
                if (z >= 258 && z <= 261 && dx <= 11 && y > NorthBalconyY && y <= 38)
                {
                    if (dx >= 7)
                        return (y == 31 || y == 32) ? (byte)BlockID.ARCTIC_RUNE_STELE : (byte)BlockID.ARCTIC_GRANITE;
                    if (y >= 34)
                    {
                        if (dx >= 2 && dx <= 3 && y >= 37) return 0;
                        if (dx == 0 && y == 35) return (byte)BlockID.TOMB_SOUL;
                        return (byte)BlockID.ARCTIC_GRANITE;
                    }
                }
            }

            return 0;
        }

        static byte SampleEastWestCavePortals(int x, int y, int z)
        {
            // West Portal around X=180..189, Z~130; East Portal around X=307..316, Z~134.
            bool isWest = x >= 180 && x <= 189;
            bool isEast = x >= 307 && x <= 316;
            if (!isWest && !isEast)
                return 0;

            float portalZ = isWest ? 130f : 134f;
            float dz = math.abs(z - portalZ);
            if (dz > 12f)
                return 0;

            if (y >= CaveFloorY && y <= 21)
            {
                if (dz >= 8f && dz <= 11.5f)
                {
                    if (dz >= 9.5f && dz <= 10f && y >= 10 && y <= 16)
                        return (byte)BlockID.ARCTIC_RUNE_STELE;
                    return (byte)BlockID.ARCTIC_GRANITE;
                }
                if (y >= 17 && y <= 20)
                {
                    if (y == 19 && dz < 1.2f) return (byte)BlockID.TOMB_SOUL;
                    return (byte)BlockID.ARCTIC_GRANITE;
                }
            }

            return 0;
        }

        static byte SampleSummitSanctuary(int x, int y, int z, int groundY)
        {
            if (x < 228 || x > 268 || z < 110 || z > 154)
                return 0;

            int dx = math.abs(x - RotundaCenterX);
            int dz = math.abs(z - RotundaCenterZ);
            int rCheb = math.max(dx, dz);

            // Oculus protective carved parapet ring (r in 5..6, height 39..40) flush on the y=38 saddle!
            if (rCheb == 5 || rCheb == 6)
            {
                if (y >= SummitCourtY && y <= SummitCourtY + 2)
                {
                    if (rCheb == 6 && dx == dz && y == SummitCourtY + 2)
                        return (byte)BlockID.TOMB_SOUL;
                    return (byte)BlockID.ARCTIC_GRANITE;
                }
            }

            // Eight perimeter sanctuary pillars standing around the ridge sanctuary (rCheb = 11..13, height 45..48).
            bool atCornerPillar = dx >= 11 && dx <= 13 && dz >= 11 && dz <= 13;
            bool atCardinalPillar = (dx >= 11 && dx <= 13 && dz <= 1) || (dz >= 11 && dz <= 13 && dx <= 1);
            if (y > groundY - 2 && y <= 48 && (atCornerPillar || atCardinalPillar))
            {
                int pillarH = 46 + ((x + z) % 2);
                if (y <= pillarH)
                {
                    if (y == 42 || y == 43) return (byte)BlockID.ARCTIC_RUNE_STELE;
                    if (y == pillarH && atCardinalPillar) return (byte)BlockID.POWDER_SNOW;
                    return (byte)BlockID.ARCTIC_GRANITE;
                }
            }

            // Full pillar-to-pillar corner stone lintel spans (connects West cardinal & North-West corner, and East & South-East!).
            bool onNWArch = x <= RotundaCenterX && ((dz >= 11 && dz <= 13 && dx <= 12) || (dx >= 11 && dx <= 13 && dz <= 12));
            bool onSEArch = x >= RotundaCenterX && ((dz >= 11 && dz <= 13 && dx <= 12) || (dx >= 11 && dx <= 13 && dz <= 12));
            if ((onNWArch || onSEArch) && y >= 45 && y <= 46)
                return (byte)BlockID.ARCTIC_GRANITE;

            return 0;
        }

        static byte SampleBayShrinesAndFramingGates(int x, int y, int z)
        {
            // 1. Upgraded West & East Frozen Bay Outpost Shrines centered at (128, 216) and (370, 216).
            int shrineX = (x < RidgeCenterX) ? 128 : 370;
            int dxS = math.abs(x - shrineX);
            int dzS = math.abs(z - 216);
            if (dxS <= 13 && dzS <= 13)
            {
                // Stepped octagonal/square ritual dais (y=7 outer terrace, y=8 raised inner floor).
                if (dxS <= 11 && dzS <= 11 && y >= 5 && y <= 7)
                    return (byte)BlockID.ARCTIC_FROST_PAVING;
                if (dxS <= 6 && dzS <= 6 && y == 8)
                    return (byte)BlockID.ARCTIC_FROST_PAVING;

                // Central glowing Rune Altar Monolith (1x1 inside open 12x12 promenade!).
                if (dxS == 0 && dzS == 0 && y >= 9 && y <= 13)
                    return (y == 13) ? (byte)BlockID.TOMB_SOUL : (byte)BlockID.ARCTIC_RUNE_STELE;

                // Four carved corner temple piers at (dxS, dzS) in 8..10 -> wide 16-block central open arches!
                if (dxS >= 8 && dxS <= 10 && dzS >= 8 && dzS <= 10 && y >= 7 && y <= 18)
                {
                    if (dxS == 9 && dzS == 9 && (y == 12 || y == 13))
                        return (byte)BlockID.ARCTIC_RUNE_STELE;
                    if (dxS == 9 && dzS == 9 && y == 18)
                        return (byte)BlockID.TOMB_SOUL;
                    if (y <= 17)
                        return (byte)BlockID.ARCTIC_GRANITE;
                }

                // Stepped Nordic gable roof cornice arches at y = 15..17 (>= 7 blocks headroom above y=8 dais!).
                if ((dxS >= 8 && dxS <= 10 && dzS <= 7) || (dzS >= 8 && dzS <= 10 && dxS <= 7))
                {
                    int span = math.min(dxS, dzS);
                    int roofH = 16 + (span <= 3 ? 1 : 0);
                    if (y >= 15 && y <= roofH)
                    {
                        if (span == 0 && y == 17) return (byte)BlockID.ARCTIC_RUNE_STELE;
                        return (byte)BlockID.ARCTIC_GRANITE;
                    }
                }
            }

            // 2. Wide Framing Northern Obelisk Gateways positioned at West/East wings (X=198 & X=298, Z=328),
            // leaving central X=206..290, Z=320..385 completely open so Choose Team showcase heroes never clip blocks!
            int gateX = (x < RidgeCenterX) ? 198 : 298;
            int dxG = math.abs(x - gateX);
            int dzG = math.abs(z - 328);
            if (dxG <= 5 && dzG <= 3)
            {
                if (dxG <= 3 && dzG <= 2 && y >= 5 && y <= 7)
                    return (byte)BlockID.ARCTIC_FROST_PAVING;

                if (dxG <= 1 && dzG <= 1 && y >= 7 && y <= 17)
                {
                    if (y == 12 || y == 13) return (byte)BlockID.ARCTIC_RUNE_STELE;
                    if (y == 17 && dxG == 0 && dzG == 0) return (byte)BlockID.TOMB_SOUL;
                    if (y <= 16) return (byte)BlockID.ARCTIC_GRANITE;
                }
            }

            return 0;
        }

        static byte SampleAncientSteles(int x, int y, int z, in VoxelWorldRule rule, in NativeArray<MapColumnData> columns)
        {
            for (int i = 0; i < 10; i++)
            {
                GetSteleCoord(i, out int sx, out int sz, out int shaftH);
                int dx = math.abs(x - sx);
                int dz = math.abs(z - sz);
                if (dx > 2 || dz > 2)
                    continue;

                int centerIdx = (sz * rule.mapWidth) + sx;
                int baseY = ((uint)centerIdx < (uint)columns.Length)
                    ? (int)math.floor(columns[centerIdx].solidHeight)
                    : 7;

                if (y < baseY - 2)
                    continue;

                if (y <= baseY)
                    return (byte)BlockID.ARCTIC_FROST_PAVING;

                if (dx <= 1 && dz <= 1 && y == baseY + 1)
                    return (byte)BlockID.ARCTIC_GRANITE;

                if (dx == 0 && dz == 0 && y > baseY + 1 && y <= baseY + 1 + shaftH)
                {
                    int rel = y - (baseY + 1);
                    if (rel == shaftH)
                        return (byte)BlockID.TOMB_SOUL;
                    if (rel >= 2 && rel <= shaftH - 2 && (rel % 2 == 0))
                        return (byte)BlockID.ARCTIC_RUNE_STELE;
                    return (byte)BlockID.ARCTIC_GRANITE;
                }
            }

            return 0;
        }

        static void GetSteleCoord(int index, out int sx, out int sz, out int shaftH)
        {
            switch (index)
            {
                case 0: sx = 148; sz = 104; shaftH = 7; return;  // SW bay approach waystone
                case 1: sx = 146; sz = 132; shaftH = 8; return;  // W cave portal axis monolith
                case 2: sx = 150; sz = 166; shaftH = 6; return;  // W shrine trail waystone
                case 3: sx = 380; sz = 96; shaftH = 7; return;   // SE bay approach waystone
                case 4: sx = 352; sz = 134; shaftH = 8; return;  // E cave portal axis monolith
                case 5: sx = 344; sz = 166; shaftH = 6; return;  // E shrine trail waystone
                case 6: sx = 154; sz = 268; shaftH = 7; return;  // NW frozen bay monolith
                case 7: sx = 344; sz = 268; shaftH = 7; return;  // NE frozen bay monolith
                case 8: sx = 166; sz = 312; shaftH = 6; return;  // N cliff west watchstone
                default: sx = 332; sz = 312; shaftH = 6; return; // N cliff east watchstone
            }
        }

        static byte SampleArcticSpruceGroves(int x, int y, int z, int groundY, byte zone)
        {
            if (zone == (byte)ColdZone.GlacierLakeIce || zone == (byte)ColdZone.SteepCliff || zone == (byte)ColdZone.TempleCourt)
                return 0;
            if (groundY > 11 || y <= groundY || y > groundY + 9)
                return 0;

            for (int i = 0; i < 12; i++)
            {
                GetTreeCoord(i, out int tx, out int tz, out int treeH);
                int dx = math.abs(x - tx);
                int dz = math.abs(z - tz);
                if (dx > 2 || dz > 2)
                    continue;

                int rel = y - groundY;
                if (rel <= 2 && dx == 0 && dz == 0)
                    return (byte)BlockID.WOOD;

                if (rel >= 3 && rel <= treeH)
                {
                    int distMax = dx + dz;
                    int layerMax = (rel <= 4) ? 2 : (rel <= treeH - 2 ? 1 : 0);
                    if (distMax <= layerMax)
                    {
                        if (rel == treeH)
                            return (byte)BlockID.POWDER_SNOW;
                        return (rel >= treeH - 2 || distMax == layerMax) ? (byte)BlockID.SNOWY_SPRUCE : (byte)BlockID.SPRUCE;
                    }
                }
            }

            return 0;
        }

        static void GetTreeCoord(int index, out int tx, out int tz, out int h)
        {
            switch (index)
            {
                case 0:  tx = 52;  tz = 104; h = 7; return;
                case 1:  tx = 60;  tz = 122; h = 6; return;
                case 2:  tx = 56;  tz = 148; h = 8; return;
                case 3:  tx = 98;  tz = 292; h = 7; return;
                case 4:  tx = 114; tz = 306; h = 6; return;
                case 5:  tx = 82;  tz = 338; h = 7; return;
                case 6:  tx = 446; tz = 106; h = 7; return;
                case 7:  tx = 434; tz = 126; h = 6; return;
                case 8:  tx = 440; tz = 152; h = 8; return;
                case 9:  tx = 402; tz = 294; h = 7; return;
                case 10: tx = 388; tz = 310; h = 6; return;
                default: tx = 414; tz = 336; h = 7; return;
            }
        }

        static byte SampleArcticGeology(int x, int y, int z, int groundY, byte zone, uint seed)
        {
            if (zone == (byte)ColdZone.TempleCourt || zone == (byte)ColdZone.SummitCourt)
            {
                if (y == groundY) return (byte)BlockID.ARCTIC_FROST_PAVING;
                if (y >= groundY - 2) return (byte)BlockID.ARCTIC_GRANITE;
            }

            if (zone == (byte)ColdZone.GlacierLakeIce)
            {
                if (y == groundY)
                {
                    float vein = DesertConfrontationTerrain.Fbm2D(x * 0.085f + z * 0.03f, z * 0.085f - x * 0.03f, seed ^ 0x51C3u);
                    if (math.abs(vein - 0.5f) < 0.055f)
                        return (byte)BlockID.ARCTIC_GLACIER_ICE;
                    return (byte)BlockID.RIVER_ICE;
                }
                return (y >= groundY - 2) ? (byte)BlockID.ARCTIC_GLACIER_ICE : (byte)BlockID.STONE;
            }

            if (y == groundY)
            {
                if (zone == (byte)ColdZone.SteepCliff)
                {
                    float snowCap = DesertConfrontationTerrain.Fbm2D(x * 0.07f, z * 0.07f, seed ^ 0x2F11u);
                    return (snowCap > 0.36f || y >= 37) ? (byte)BlockID.POWDER_SNOW : (byte)BlockID.STONE;
                }

                float drift = DesertConfrontationTerrain.Fbm2D(x * 0.05f, z * 0.05f, seed ^ 0x44A1u);
                if (zone == (byte)ColdZone.GreenSpawnSnow || drift > 0.34f)
                    return (byte)BlockID.POWDER_SNOW;
                return (byte)BlockID.SNOW;
            }

            if (y >= groundY - 2)
                return (zone == (byte)ColdZone.SteepCliff) ? (byte)BlockID.STONE : (byte)BlockID.SNOW;

            int band = ((y + (int)(DesertConfrontationTerrain.Fbm2D(x * 0.04f, z * 0.04f, seed ^ 0x89A1u) * 4f)) % 9);
            if (band == 2 || band == 3)
                return (byte)BlockID.ARCTIC_GLACIER_ICE;
            if (band == 6)
                return (byte)BlockID.ICE_2;
            return (byte)BlockID.STONE;
        }

        static byte SampleOuterRimGeology(int x, int y, int z, int wallTopY, uint seed)
        {
            if (y >= wallTopY - 2)
                return (byte)BlockID.POWDER_SNOW;

            int band = (y + ((x ^ z) & 1)) % 7;
            if (band == 2 || band == 3)
                return (byte)BlockID.ARCTIC_GLACIER_ICE;
            return (byte)BlockID.STONE;
        }

        internal static float DistSq(int x, int z, int cx, int cz)
        {
            float dx = x - cx;
            float dz = z - cz;
            return dx * dx + dz * dz;
        }

        internal static bool InOrganicLake(int x, int z, float cx, float cz, float rx, float rz, float warp)
        {
            float nx = (x - cx) / rx;
            float nz = (z - cz) / rz;
            float d = math.sqrt(nx * nx + nz * nz);
            return d <= (1f + warp);
        }
    }
}
