using Unity.Mathematics;

namespace Legacy.Voxel
{
    /// <summary>
    /// Deterministic biome vegetation placement rules for all supported maps outside "Забытое святилище"
    /// (which keeps its dedicated JungleShrineTerrain.SampleFoliage). Every returned placement is guaranteed
    /// to sit on a non-zero floor block or attach to a non-zero horizontal wall face so nothing ever floats.
    /// </summary>
    public static class BiomeFoliageRules
    {
        public static FoliagePlacement SampleTomb(int wx, int wy, int wz, byte below, byte posZ, byte negZ, byte posX, byte negX, uint seed)
        {
            int dx = math.abs(wx - TombTerrain.CenterX);
            int dz = math.abs(wz - TombTerrain.CenterZ);
            if (dx > 96 || dz > 175)
                return default;

                    // Keep spawn sanctuaries (z > 176) and the central sarcophagus clean.
                    if (dx <= 14 && dz <= 11)
                        return default;

            uint h = DesertConfrontationTerrain.Hash3(wx, wy, wz, seed ^ 0x70B1u);
            float patch = DesertConfrontationTerrain.Fbm2D(wx * 0.09f, wz * 0.09f, seed ^ 0x70B2u);
            bool hasWall = posZ != 0 || negZ != 0 || posX != 0 || negX != 0;

            if (below != 0)
            {
                bool mossy = below == (byte)BlockID.TOMB_MOSS || below == (byte)BlockID.TOMB_IVY;
                bool stonework = below == (byte)BlockID.TOMB_SLATE || below == (byte)BlockID.STONE_BRICK_1;

                if (mossy && wy >= TombTerrain.Crypt && wy <= 34)
                {
                    // Avoid burying the narrow main funerary stair treads directly around the central mask.
                    if (dx <= 10 && dz >= 57 && dz <= 79 && wy >= 18)
                        return default;

                    float density = 0.15f + patch * 0.20f;
                    if (hasWall) density += 0.12f;
                    float roll = (h & 1023u) / 1023f;
                    if (roll < density)
                    {
                        float typeRoll = ((h >> 10) & 255u) / 255f;
                        FoliageKind kind = (wy <= 15 && typeRoll < 0.18f) ? FoliageKind.Reed
                            : typeRoll < 0.44f ? FoliageKind.Fern
                            : FoliageKind.Grass;
                        return MakeGrounded(kind, h, kind == FoliageKind.Reed ? 92 : 76, kind == FoliageKind.Reed ? 132 : 112);
                    }
                }
                else if (stonework && hasWall && wy >= TombTerrain.Crypt && wy <= 28)
                {
                    if (((h & 255u) / 255f) < (0.09f + patch * 0.09f))
                    {
                        FoliageKind kind = (((h >> 11) & 3u) == 0u) ? FoliageKind.Fern : FoliageKind.Grass;
                        return MakeGrounded(kind, h, 58, 92);
                    }
                }
            }

            // Hanging ivy curtains along tomb walls, cenote rim overhangs, and mossy arches.
            if (hasWall && wy >= 7 && wy <= 46)
            {
                if (TryPickWallFace(posZ, negZ, posX, negX, h, out byte face, out byte wallId))
                {
                    bool lushWall = wallId == (byte)BlockID.TOMB_IVY || wallId == (byte)BlockID.TOMB_MOSS;
                    bool masonry = wallId == (byte)BlockID.STONE_BRICK_1 || wallId == (byte)BlockID.TOMB_SLATE;
                    float chance = lushWall ? 0.14f : masonry ? 0.045f : 0f;
                    if (chance > 0f && (((h >> 18) & 255u) / 255f) < chance)
                    {
                        return new FoliagePlacement
                        {
                            kind = FoliageKind.HangingVine,
                            face = face,
                            scaleQ = (byte)(82 + ((h >> 8) % 44u)),
                            widthQ = (byte)(84 + ((h >> 12) % 30u)),
                            shade = (byte)(60 + ((h >> 22) % 130u))
                        };
                    }
                }
            }

            return default;
        }

        public static FoliagePlacement SampleMoonlitValley(int wx, int wy, int wz, byte below, byte posZ, byte negZ, byte posX, byte negX, uint seed)
        {
            int x = wx - MoonlitValleyTerrain.CenterX;
            int z = wz - MoonlitValleyTerrain.CenterZ;
            int dx = math.abs(x);
            int dz = math.abs(z);
            if (dx > 92 || dz > 192)
                return default;

            // Keep landing spawn pads clean.
            int endZ = dz - 201;
            if (dx * dx + endZ * endZ < 27 * 27)
                return default;

            uint h = DesertConfrontationTerrain.Hash3(wx, wy, wz, seed ^ 0x55A1u);
            float patch = DesertConfrontationTerrain.Fbm2D(wx * 0.075f, wz * 0.075f, seed ^ 0x55A2u);
            bool hasWall = posZ != 0 || negZ != 0 || posX != 0 || negX != 0;

            if (below != 0 && below != (byte)BlockID.RIVER_ICE)
            {
                bool groundMat = below == (byte)BlockID.POWDER_SNOW || below == (byte)BlockID.TOMB_SLATE;
                if (groundMat && wy >= MoonlitValleyTerrain.IceY && wy <= 34)
                {
                    float streamOffset = math.abs(x - MoonlitValleyTerrain.StreamX(z));
                    bool nearBank = wy <= MoonlitValleyTerrain.IceY + 3 && streamOffset >= 4f && streamOffset <= 29f;
                    bool onHighTrail = math.abs(streamOffset - 55f) < 7.5f;
                    bool nearTreeOrRock = hasWall && (
                        IsAny(posZ, negZ, posX, negX, (byte)BlockID.TOMB_SLATE, (byte)BlockID.WOOD, (byte)BlockID.SPRUCE)
                        || below == (byte)BlockID.TOMB_SLATE);

                    float roll = (h & 1023u) / 1023f;
                    if (nearBank)
                    {
                        float density = 0.14f + patch * 0.16f;
                        if (roll < density)
                        {
                            FoliageKind kind = (((h >> 10) & 255u) / 255f) < 0.46f ? FoliageKind.Reed : FoliageKind.Grass;
                            return MakeGrounded(kind, h, kind == FoliageKind.Reed ? 82 : 60, kind == FoliageKind.Reed ? 122 : 96);
                        }
                    }
                    else if (nearTreeOrRock)
                    {
                        float density = 0.14f + patch * 0.14f;
                        if (roll < density)
                        {
                            FoliageKind kind = (((h >> 10) & 255u) / 255f) < 0.42f ? FoliageKind.Fern : FoliageKind.Grass;
                            return MakeGrounded(kind, h, 56, 94);
                        }
                    }
                    else if (!onHighTrail && below == (byte)BlockID.POWDER_SNOW && patch > 0.56f && roll < 0.042f)
                    {
                        FoliageKind kind = (((h >> 10) & 255u) / 255f) < 0.25f ? FoliageKind.Fern : FoliageKind.Grass;
                        return MakeGrounded(kind, h, 50, 82);
                    }
                }
            }

            // Rare frosted tendrils hanging off rocky slate ledges.
            if (hasWall && wy >= 12 && wy <= 34)
            {
                if (TryPickWallFace(posZ, negZ, posX, negX, h, out byte face, out byte wallId)
                    && wallId == (byte)BlockID.TOMB_SLATE
                    && (((h >> 18) & 255u) / 255f) < 0.045f)
                {
                    return new FoliagePlacement
                    {
                        kind = FoliageKind.HangingVine,
                        face = face,
                        scaleQ = (byte)(66 + ((h >> 8) % 34u)),
                        widthQ = (byte)(76 + ((h >> 12) % 28u)),
                        shade = (byte)(85 + ((h >> 22) % 120u))
                    };
                }
            }

            return default;
        }

        public static FoliagePlacement SampleDesertCanyon(int wx, int wy, int wz, byte below, byte posZ, byte negZ, byte posX, byte negX, uint seed)
        {
            int dx = math.abs(wx - DesertConfrontationTerrain.ArenaCenterX);
            int dz = math.abs(wz - DesertConfrontationTerrain.ArenaCenterZ);
            if (dx > 135 || dz > 215)
                return default;

            // Keep spawn landing alcoves clean (250, 59) & (250, 460).
            if (DistSq(wx, wz, 250, 59) < 28 * 28 || DistSq(wx, wz, 250, 460) < 28 * 28)
                return default;

            uint h = DesertConfrontationTerrain.Hash3(wx, wy, wz, seed ^ 0xD5E7u);
            float patch = DesertConfrontationTerrain.Fbm2D(wx * 0.072f, wz * 0.072f, seed ^ 0xD5E8u);
            bool hasWall = posZ != 0 || negZ != 0 || posX != 0 || negX != 0;

            if (below != 0)
            {
                if (below == (byte)BlockID.IRON || below == (byte)BlockID.STONE_BRICK_1 || below == (byte)BlockID.STONE)
                    return default;

                bool desertSoil = IsAny(below, (byte)BlockID.SAND_1, (byte)BlockID.DESERT_1, (byte)BlockID.DESERT_2)
                               || IsAny(below, (byte)BlockID.DESERT_3, (byte)BlockID.DARK_DESERT_1, (byte)BlockID.DESERT_DIRT_1)
                               || below == (byte)BlockID.DESERT_DIRT_2 || below == (byte)BlockID.DESERT_DIRT_3;

                if (desertSoil && wy >= 10 && wy <= 34)
                {
                    bool richSoil = below == (byte)BlockID.DESERT_DIRT_1 || below == (byte)BlockID.DESERT_DIRT_2 || below == (byte)BlockID.DESERT_DIRT_3 || below == (byte)BlockID.DARK_DESERT_1;
                    float roll = (h & 1023u) / 1023f;
                    if (hasWall || richSoil)
                    {
                        float density = (hasWall ? 0.13f : 0.055f) + patch * 0.09f;
                        if (roll < density)
                        {
                            float typeRoll = ((h >> 10) & 255u) / 255f;
                            FoliageKind kind = (wy <= 16 && typeRoll < 0.18f) ? FoliageKind.Reed
                                : typeRoll < 0.44f ? FoliageKind.Fern
                                : FoliageKind.Grass;
                            return MakeGrounded(kind, h, kind == FoliageKind.Reed ? 78 : 54, kind == FoliageKind.Reed ? 116 : 92);
                        }
                    }
                    else if (patch > 0.62f && roll < 0.024f)
                    {
                        FoliageKind kind = (((h >> 10) & 255u) / 255f) < 0.34f ? FoliageKind.Fern : FoliageKind.Grass;
                        return MakeGrounded(kind, h, 48, 82);
                    }
                }
            }

            // Rare gnarled dry roots clinging under canyon sandstone overhangs.
            if (hasWall && wy >= 20 && wy <= 34)
            {
                if (TryPickWallFace(posZ, negZ, posX, negX, h, out byte face, out byte wallId)
                    && (wallId == (byte)BlockID.DARK_DESERT_1 || wallId == (byte)BlockID.DESERT_DIRT_1 || wallId == (byte)BlockID.DESERT_3)
                    && (((h >> 18) & 255u) / 255f) < 0.036f)
                {
                    return new FoliagePlacement
                    {
                        kind = FoliageKind.HangingVine,
                        face = face,
                        scaleQ = (byte)(64 + ((h >> 8) % 36u)),
                        widthQ = (byte)(72 + ((h >> 12) % 28u)),
                        shade = (byte)(85 + ((h >> 22) % 120u))
                    };
                }
            }

            return default;
        }

        public static FoliagePlacement SampleRedRockCanyon(int wx, int wy, int wz, byte below, byte posZ, byte negZ, byte posX, byte negX, uint seed)
        {
            int dx = math.abs(wx - RedRockCanyonTerrain.ArenaCenterX);
            int dz = math.abs(wz - RedRockCanyonTerrain.ArenaCenterZ);
            if (dx > 135 || dz > 215)
                return default;

            if (DistSq(wx, wz, 250, 59) < 26 * 26 || DistSq(wx, wz, 250, 460) < 26 * 26)
                return default;

            uint h = DesertConfrontationTerrain.Hash3(wx, wy, wz, seed ^ 0xA3C9u);
            float patch = DesertConfrontationTerrain.Fbm2D(wx * 0.075f, wz * 0.075f, seed ^ 0xA3CAu);
            bool hasWall = posZ != 0 || negZ != 0 || posX != 0 || negX != 0;

            if (below != 0)
            {
                bool aridSurface = IsAny(below, (byte)BlockID.SAND_1, (byte)BlockID.DESERT_1, (byte)BlockID.DESERT_2)
                                || IsAny(below, (byte)BlockID.DESERT_3, (byte)BlockID.DARK_DESERT_1, (byte)BlockID.DESERT_DIRT_1)
                                || below == (byte)BlockID.DESERT_DIRT_2;

                if (aridSurface && wy >= 5 && wy <= 34)
                {
                    bool riverbed = wy <= RedRockCanyonTerrain.BaseFloorY + 3;
                    float roll = (h & 1023u) / 1023f;
                    if (riverbed && (hasWall || patch > 0.50f))
                    {
                        float density = (hasWall ? 0.14f : 0.06f) + patch * 0.08f;
                        if (roll < density)
                        {
                            float typeRoll = ((h >> 10) & 255u) / 255f;
                            FoliageKind kind = typeRoll < 0.28f ? FoliageKind.Reed
                                : typeRoll < 0.52f ? FoliageKind.Fern
                                : FoliageKind.Grass;
                            return MakeGrounded(kind, h, kind == FoliageKind.Reed ? 80 : 54, kind == FoliageKind.Reed ? 118 : 90);
                        }
                    }
                    else if (hasWall)
                    {
                        if (roll < (0.09f + patch * 0.08f))
                        {
                            FoliageKind kind = (((h >> 10) & 255u) / 255f) < 0.40f ? FoliageKind.Fern : FoliageKind.Grass;
                            return MakeGrounded(kind, h, 50, 86);
                        }
                    }
                    else if (patch > 0.63f && roll < 0.022f)
                    {
                        return MakeGrounded(FoliageKind.Grass, h, 46, 78);
                    }
                }
            }

            if (hasWall && wy >= 11 && wy <= 32)
            {
                if (TryPickWallFace(posZ, negZ, posX, negX, h, out byte face, out byte wallId)
                    && IsAny(wallId, (byte)BlockID.CANYON_CARVED, (byte)BlockID.DARK_DESERT_1, (byte)BlockID.DESERT_3)
                    && (((h >> 18) & 255u) / 255f) < 0.048f)
                {
                    return new FoliagePlacement
                    {
                        kind = FoliageKind.HangingVine,
                        face = face,
                        scaleQ = (byte)(66 + ((h >> 8) % 38u)),
                        widthQ = (byte)(74 + ((h >> 12) % 28u)),
                        shade = (byte)(78 + ((h >> 22) % 120u))
                    };
                }
            }

            return default;
        }

        public static FoliagePlacement SampleMiniPylons(int wx, int wy, int wz, byte below, byte posZ, byte negZ, byte posX, byte negX, uint seed)
        {
            int dx = math.abs(wx - MiniPylonsTerrain.ArenaCenterX);
            int dz = math.abs(wz - MiniPylonsTerrain.ArenaCenterZ);
            if (dx > 155 || dz > 145)
                return default;

            if (DistSq(wx, wz, 80, 59) < 26 * 26 || DistSq(wx, wz, 350, 301) < 26 * 26)
                return default;

            uint h = DesertConfrontationTerrain.Hash3(wx, wy, wz, seed ^ 0x41B7u);
            float patch = DesertConfrontationTerrain.Fbm2D(wx * 0.075f, wz * 0.075f, seed ^ 0x41B8u);
            bool hasWall = posZ != 0 || negZ != 0 || posX != 0 || negX != 0;

            if (below != 0)
            {
                if (below == (byte)BlockID.PYLON_ALTAR || below == (byte)BlockID.PYLON_PAVING || below == (byte)BlockID.TEMPLE_BRAZIER)
                    return default;

                bool soil = IsAny(below, (byte)BlockID.PYLON_SAND, (byte)BlockID.SAND_1, (byte)BlockID.DESERT_DIRT_1)
                         || below == (byte)BlockID.DARK_DESERT_1;

                if (soil && wy >= 8 && wy <= 34)
                {
                    bool oasis = wy <= MiniPylonsTerrain.BaseFloorY + 1;
                    float roll = (h & 1023u) / 1023f;
                    if (hasWall || oasis)
                    {
                        float density = (hasWall ? 0.11f : 0.045f) + patch * 0.08f;
                        if (roll < density)
                        {
                            float typeRoll = ((h >> 10) & 255u) / 255f;
                            FoliageKind kind = (oasis && typeRoll < 0.22f) ? FoliageKind.Reed
                                : typeRoll < 0.44f ? FoliageKind.Fern
                                : FoliageKind.Grass;
                            return MakeGrounded(kind, h, kind == FoliageKind.Reed ? 76 : 52, kind == FoliageKind.Reed ? 114 : 88);
                        }
                    }
                    else if (patch > 0.64f && roll < 0.020f)
                    {
                        return MakeGrounded(FoliageKind.Grass, h, 46, 76);
                    }
                }
            }

            if (hasWall && wy >= 14 && wy <= 32)
            {
                // Avoid sticking stray dry roots onto clean dressed pylon ashlar/rib masonry.
                if (TryPickWallFace(posZ, negZ, posX, negX, h, out byte face, out byte wallId)
                    && (wallId == (byte)BlockID.DESERT_DIRT_1 || wallId == (byte)BlockID.DARK_DESERT_1)
                    && (((h >> 18) & 255u) / 255f) < 0.032f)
                {
                    return new FoliagePlacement
                    {
                        kind = FoliageKind.HangingVine,
                        face = face,
                        scaleQ = (byte)(62 + ((h >> 8) % 34u)),
                        widthQ = (byte)(72 + ((h >> 12) % 28u)),
                        shade = (byte)(86 + ((h >> 22) % 120u))
                    };
                }
            }

            return default;
        }

        static FoliagePlacement MakeGrounded(FoliageKind kind, uint h, int minScaleQ, int maxScaleQ)
        {
            uint span = (uint)math.max(1, maxScaleQ - minScaleQ);
            return new FoliagePlacement
            {
                kind = kind,
                face = 0,
                scaleQ = (byte)(minScaleQ + ((h >> 8) % span)),
                widthQ = (byte)(82 + ((h >> 14) % 36u)),
                shade = (byte)(70 + ((h >> 22) % 140u))
            };
        }

        static bool TryPickWallFace(byte posZ, byte negZ, byte posX, byte negX, uint h, out byte face, out byte wallId)
        {
            int start = (int)(h & 3u);
            for (int k = 0; k < 4; k++)
            {
                int idx = (start + k) & 3;
                byte id = idx == 0 ? posZ : idx == 1 ? negZ : idx == 2 ? posX : negX;
                if (id != 0)
                {
                    face = (byte)idx;
                    wallId = id;
                    return true;
                }
            }
            face = 0;
            wallId = 0;
            return false;
        }

        static bool IsAny(byte v, byte a, byte b, byte c) => v == a || v == b || v == c;

        static bool IsAny(byte posZ, byte negZ, byte posX, byte negX, byte a, byte b, byte c)
        {
            return IsAny(posZ, a, b, c) || IsAny(negZ, a, b, c) || IsAny(posX, a, b, c) || IsAny(negX, a, b, c);
        }

        static int DistSq(int x, int z, int cx, int cz)
        {
            int dx = x - cx;
            int dz = z - cz;
            return dx * dx + dz * dz;
        }
    }
}
