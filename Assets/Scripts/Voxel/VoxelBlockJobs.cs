using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Legacy.Voxel
{
    public struct VoxelWorldRule
    {
        public int mapWidth;
        public int mapHeight;
        public int heightMap;
        public int heightWalls;
        public int wallTopY;
        public int size;
        public byte bottomBlock;
        public byte greenBlock;
        public byte redBlock;
        public byte terrainStyle;
        public uint seed;
    }

    public struct MapColumnData
    {
        public float solidHeight;
        public byte blockKind;
        // The three padding bytes store the conifer profile on winter maps.
        public byte rootY;
        public byte treeHeight;
        public byte branchDistance;
    }

    /// <summary>
    /// Extracts terrain height and block category from heightmap pixels once per loaded map.
    /// Avoids per-block Texture2D.GetPixel calls during world and mesh generation.
    /// </summary>
    [BurstCompile]
    public struct PrepareMapColumnsJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<Color32> mapPixels;
        public int heightMap;
        [WriteOnly] public NativeArray<MapColumnData> columns;

        public void Execute(int index)
        {
            Color32 p = mapPixels[index];
            float r = p.r * (1f / 255f);
            float g = p.g * (1f / 255f);
            float b = p.b * (1f / 255f);

            float h = (r + g + b) * (1f / 3f);
            float solidHeight = h * (heightMap - 5);

            byte kind = 0;
            if (g > r + 0.08f && g > b + 0.08f)
                kind = 1;
            else if (b > r + 0.08f)
                kind = 3;
            else if (r > g + 0.08f && r > b + 0.08f)
                kind = 2;

            columns[index] = new MapColumnData
            {
                solidHeight = solidHeight,
                blockKind = kind
            };
        }
    }

    public static class VoxelBlockSampler
    {
        public static byte SampleProceduralBlock(
            int worldX,
            int worldY,
            int worldZ,
            in VoxelWorldRule rule,
            in NativeArray<MapColumnData> columns,
            in NativeArray<byte> mainIds,
            in NativeArray<byte> blueIds)
        {
            if (rule.terrainStyle == (byte)MapTerrainStyle.DesertCanyonConfrontation)
                return DesertConfrontationTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns, in mainIds, in blueIds);

            if (rule.terrainStyle == (byte)MapTerrainStyle.NoVariantsGorge)
                return NoVariantsGorgeTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns, in mainIds, in blueIds);

            if (rule.terrainStyle == (byte)MapTerrainStyle.MoonlitValley)
                return MoonlitValleyTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns);

            if (rule.terrainStyle == (byte)MapTerrainStyle.Tomb)
                return TombTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns);

            if (rule.terrainStyle == (byte)MapTerrainStyle.RedRockCanyon)
                return RedRockCanyonTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns, in mainIds, in blueIds);

            if (rule.terrainStyle == (byte)MapTerrainStyle.MiniPylons)
                return MiniPylonsTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns, in mainIds, in blueIds);

            if (rule.terrainStyle == (byte)MapTerrainStyle.ColdGlacier)
                return ColdGlacierTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns, in mainIds, in blueIds);

            if (rule.terrainStyle == (byte)MapTerrainStyle.JungleShrine)
                return JungleShrineTerrain.SampleBlock(worldX, worldY, worldZ, in rule, in columns, in mainIds, in blueIds);

            if (worldY < 1)
                return rule.bottomBlock;

            // Leave sky above border wall top open so wall tops render cleanly.
            if (worldX < 0 || worldX >= rule.mapWidth || worldZ < 0 || worldZ >= rule.mapHeight)
            {
                if (worldY >= rule.wallTopY)
                    return 0;

                return PickRandomId(worldX, worldY, worldZ, rule.seed, in mainIds, rule.bottomBlock);
            }

            MapColumnData col = columns[worldZ * rule.mapWidth + worldX];
            if (col.solidHeight <= worldY)
                return 0;

            switch (col.blockKind)
            {
                case 1:
                    return rule.greenBlock;
                case 2:
                    return rule.redBlock;
                case 3:
                    return PickRandomId(worldX, worldY, worldZ, rule.seed, in blueIds, rule.bottomBlock);
                default:
                    return PickRandomId(worldX, worldY, worldZ, rule.seed, in mainIds, rule.bottomBlock);
            }
        }

        static byte PickRandomId(int x, int y, int z, uint seed, in NativeArray<byte> ids, byte fallback)
        {
            if (!ids.IsCreated || ids.Length == 0)
                return fallback;

            uint hash = math.hash(new int3(x, y, z)) ^ seed;
            // Murmur3/Wang avalanche prevents linear mod-N diagonal striping from math.hash(int3).
            hash ^= hash >> 16;
            hash *= 0x85EBCA6Bu;
            hash ^= hash >> 13;
            hash *= 0xC2B2AE35u;
            hash ^= hash >> 16;

            int idx = (int)(hash % (uint)ids.Length);
            return ids[idx];
        }
    }

    /// <summary>
    /// Populates a flat chunk block buffer using Burst and reports solid/air occupancy flags.
    /// Layout: (x * size * size) + (z * size) + y.
    /// </summary>
    [BurstCompile]
    public struct GenerateChunkBlocksJob : IJob
    {
        public int3 chunkWorldOrigin;
        public VoxelWorldRule rule;

        [ReadOnly] public NativeArray<MapColumnData> columns;
        [ReadOnly] public NativeArray<byte> mainIds;
        [ReadOnly] public NativeArray<byte> blueIds;

        [WriteOnly] public NativeArray<byte> blocks;
        [WriteOnly] public NativeArray<byte> flags; // [0] = hasSolid, [1] = hasAir

        public void Execute()
        {
            int size = rule.size;
            byte hasSolid = 0;
            byte hasAir = 0;

            for (int x = 0; x < size; x++)
            {
                int worldX = chunkWorldOrigin.x + x;
                int xOffset = x * size * size;

                for (int z = 0; z < size; z++)
                {
                    int worldZ = chunkWorldOrigin.z + z;
                    int xzOffset = xOffset + (z * size);

                    for (int y = 0; y < size; y++)
                    {
                        byte blockId = VoxelBlockSampler.SampleProceduralBlock(
                            worldX,
                            chunkWorldOrigin.y + y,
                            worldZ,
                            in rule,
                            in columns,
                            in mainIds,
                            in blueIds);

                        blocks[xzOffset + y] = blockId;

                        if (blockId == 0)
                            hasAir = 1;
                        else
                            hasSolid = 1;
                    }
                }
            }

            flags[0] = hasSolid;
            flags[1] = hasAir;
        }
    }
}
