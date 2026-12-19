using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    /// <summary>
    /// Burst-compiled Greedy Mesher reading an L1-hot (size + 2)^3 padded block neighborhood.
    /// Merges coplanar faces sharing identical blockID and compatible 4-corner Voxel AO without
    /// distorting AO gradients, emitting continuous block-space UV0 and atlas tile index UV3.
    /// </summary>
    [BurstCompile]
    public struct GenerateChunkMeshJob : IJob
    {
        public int size;
        [ReadOnly] public NativeArray<byte> paddedBlocks;
        [ReadOnly] public NativeArray<BlockUVS> uvLookup;

        public NativeList<float3> vertices;
        public NativeList<float3> normals;
        public NativeList<int> triangles;
        public NativeList<float2> uvs;
        public NativeList<float2> uvTiles;
        public NativeList<Color32> colors;

        // Subtle face directional shading preserves blocky readability when shadows flatten faces.
        internal const float ShadeTop = 1.00f;
        internal const float ShadeSideX = 0.94f;
        internal const float ShadeSideZ = 0.88f;
        internal const float ShadeBottom = 0.72f;

        public void Execute()
        {
            vertices.Clear();
            normals.Clear();
            triangles.Clear();
            uvs.Clear();
            uvTiles.Clear();
            colors.Clear();

            if (size <= 0)
                return;

            int paddedSize = size + 2;
            var sliceMask = new NativeArray<uint>(size * size, Allocator.Temp);

            for (int side = 0; side < 6; side++)
            {
                for (int slice = 0; slice < size; slice++)
                {
                    BuildSliceMask(side, slice, paddedSize, sliceMask);
                    EmitGreedyQuadsFromMask(side, slice, sliceMask);
                }
            }

            sliceMask.Dispose();
        }

        void BuildSliceMask(int side, int slice, int paddedSize, NativeArray<uint> sliceMask)
        {
            for (int v = 0; v < size; v++)
            {
                int rowOffset = v * size;
                for (int u = 0; u < size; u++)
                {
                    int x, y, z;
                    switch (side)
                    {
                        case 0: // +Z Front: (u=x, v=y, slice=z)
                        case 1: // -Z Back
                            x = u;
                            y = v;
                            z = slice;
                            break;
                        case 2: // +X Right: (u=z, v=y, slice=x)
                        case 3: // -X Left
                            x = slice;
                            y = v;
                            z = u;
                            break;
                        default: // +Y Top / -Y Bottom: (u=x, v=z, slice=y)
                            x = u;
                            y = slice;
                            z = v;
                            break;
                    }

                    int px = x + 1;
                    int py = y + 1;
                    int pz = z + 1;
                    byte blockId = paddedBlocks[PaddedIndex(px, py, pz, paddedSize)];
                    if (blockId == 0)
                    {
                        sliceMask[rowOffset + u] = 0u;
                        continue;
                    }

                    int bx = px, by = py, bz = pz;
                    switch (side)
                    {
                        case 0: bz = pz + 1; break;
                        case 1: bz = pz - 1; break;
                        case 2: bx = px + 1; break;
                        case 3: bx = px - 1; break;
                        case 4: by = py + 1; break;
                        default: by = py - 1; break;
                    }

                    if (paddedBlocks[PaddedIndex(bx, by, bz, paddedSize)] != 0)
                    {
                        sliceMask[rowOffset + u] = 0u;
                        continue;
                    }

                    int ao0, ao1, ao2, ao3;
                    switch (side)
                    {
                        case 0:
                        case 1:
                            ao0 = ComputeCornerAOZ(bx, by, bz, 1, -1, paddedSize);
                            ao1 = ComputeCornerAOZ(bx, by, bz, -1, -1, paddedSize);
                            ao2 = ComputeCornerAOZ(bx, by, bz, -1, 1, paddedSize);
                            ao3 = ComputeCornerAOZ(bx, by, bz, 1, 1, paddedSize);
                            break;
                        case 2:
                        case 3:
                            ao0 = ComputeCornerAOX(bx, by, bz, -1, -1, paddedSize);
                            ao1 = ComputeCornerAOX(bx, by, bz, -1, 1, paddedSize);
                            ao2 = ComputeCornerAOX(bx, by, bz, 1, 1, paddedSize);
                            ao3 = ComputeCornerAOX(bx, by, bz, 1, -1, paddedSize);
                            break;
                        default:
                            ao0 = ComputeCornerAOY(bx, by, bz, 1, -1, paddedSize);
                            ao1 = ComputeCornerAOY(bx, by, bz, -1, -1, paddedSize);
                            ao2 = ComputeCornerAOY(bx, by, bz, -1, 1, paddedSize);
                            ao3 = ComputeCornerAOY(bx, by, bz, 1, 1, paddedSize);
                            break;
                    }

                    // Non-zero mask guarantees blockId >= 1 is distinct from culled cells (0u).
                    sliceMask[rowOffset + u] =
                        ((uint)blockId << 8)
                        | ((uint)ao0 << 6)
                        | ((uint)ao1 << 4)
                        | ((uint)ao2 << 2)
                        | (uint)ao3;
                }
            }
        }

        void EmitGreedyQuadsFromMask(int side, int slice, NativeArray<uint> sliceMask)
        {
            for (int v = 0; v < size; v++)
            {
                int rowOffset = v * size;
                for (int u = 0; u < size; )
                {
                    uint key = sliceMask[rowOffset + u];
                    if (key == 0u)
                    {
                        u++;
                        continue;
                    }

                    int ao0 = (int)((key >> 6) & 3u);
                    int ao1 = (int)((key >> 4) & 3u);
                    int ao2 = (int)((key >> 2) & 3u);
                    int ao3 = (int)(key & 3u);

                    // Only merge along an axis when AO is constant along that axis so vertex interpolation matches per-block AO.
                    bool canGrowU = ao0 == ao1 && ao3 == ao2;
                    bool canGrowV = ao0 == ao3 && ao1 == ao2;

                    int w = 1;
                    if (canGrowU)
                    {
                        while (u + w < size && sliceMask[rowOffset + u + w] == key)
                            w++;
                    }

                    int h = 1;
                    if (canGrowV)
                    {
                        while (v + h < size)
                        {
                            int nextRowOffset = ((v + h) * size) + u;
                            bool rowMatches = true;
                            for (int du = 0; du < w; du++)
                            {
                                if (sliceMask[nextRowOffset + du] != key)
                                {
                                    rowMatches = false;
                                    break;
                                }
                            }

                            if (!rowMatches)
                                break;

                            h++;
                        }
                    }

                    for (int dv = 0; dv < h; dv++)
                    {
                        int clearRowOffset = ((v + dv) * size) + u;
                        for (int du = 0; du < w; du++)
                            sliceMask[clearRowOffset + du] = 0u;
                    }

                    byte blockId = (byte)(key >> 8);
                    EmitGreedyQuad(side, slice, u, v, w, h, blockId, ao0, ao1, ao2, ao3);

                    u += w;
                }
            }
        }

        void EmitGreedyQuad(
            int side,
            int slice,
            int u,
            int v,
            int w,
            int h,
            byte blockId,
            int ao0,
            int ao1,
            int ao2,
            int ao3)
        {
            int vStart = vertices.Length;
            BlockUVS bUv = uvLookup[blockId];

            float3 v0, v1, v2, v3;
            float3 normal;
            float dirShade;
            int texX, texY;

            switch (side)
            {
                case 0: // Front (+Z): u=x, v=y, slice=z
                    v0 = new float3(u + w - 1, v,     slice + 1);
                    v1 = new float3(u - 1,     v,     slice + 1);
                    v2 = new float3(u - 1,     v + h, slice + 1);
                    v3 = new float3(u + w - 1, v + h, slice + 1);
                    normal = new float3(0f, 0f, 1f);
                    dirShade = ShadeSideZ;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;

                case 1: // Back (-Z): u=x, v=y, slice=z
                    v0 = new float3(u + w - 1, v,     slice);
                    v1 = new float3(u - 1,     v,     slice);
                    v2 = new float3(u - 1,     v + h, slice);
                    v3 = new float3(u + w - 1, v + h, slice);
                    normal = new float3(0f, 0f, -1f);
                    dirShade = ShadeSideZ;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;

                case 2: // Right (+X): u=z, v=y, slice=x
                    v0 = new float3(slice, v,     u    );
                    v1 = new float3(slice, v,     u + w);
                    v2 = new float3(slice, v + h, u + w);
                    v3 = new float3(slice, v + h, u    );
                    normal = new float3(1f, 0f, 0f);
                    dirShade = ShadeSideX;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;

                case 3: // Left (-X): u=z, v=y, slice=x
                    v0 = new float3(slice - 1, v,     u    );
                    v1 = new float3(slice - 1, v,     u + w);
                    v2 = new float3(slice - 1, v + h, u + w);
                    v3 = new float3(slice - 1, v + h, u    );
                    normal = new float3(-1f, 0f, 0f);
                    dirShade = ShadeSideX;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;

                case 4: // Top (+Y): u=x, v=z, slice=y
                    v0 = new float3(u + w - 1, slice + 1, v    );
                    v1 = new float3(u - 1,     slice + 1, v    );
                    v2 = new float3(u - 1,     slice + 1, v + h);
                    v3 = new float3(u + w - 1, slice + 1, v + h);
                    normal = new float3(0f, 1f, 0f);
                    dirShade = ShadeTop;
                    texX = bUv.TextureX;
                    texY = bUv.TextureY;
                    break;

                default: // Bottom (-Y): u=x, v=z, slice=y
                    v0 = new float3(u + w - 1, slice, v    );
                    v1 = new float3(u - 1,     slice, v    );
                    v2 = new float3(u - 1,     slice, v + h);
                    v3 = new float3(u + w - 1, slice, v + h);
                    normal = new float3(0f, -1f, 0f);
                    dirShade = ShadeBottom;
                    texX = bUv.TextureXBottom;
                    texY = bUv.TextureYBottom;
                    break;
            }

            vertices.Add(v0);
            vertices.Add(v1);
            vertices.Add(v2);
            vertices.Add(v3);

            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);
            normals.Add(normal);

            colors.Add(EncodeAOColor(ao0, dirShade));
            colors.Add(EncodeAOColor(ao1, dirShade));
            colors.Add(EncodeAOColor(ao2, dirShade));
            colors.Add(EncodeAOColor(ao3, dirShade));

            // Flip quad diagonal when diagonal 1-3 avoids dark AO streaks across the quad.
            bool flipDiag = ao0 + ao2 < ao1 + ao3;

            switch (side)
            {
                case 0: // Front (+Z)
                case 5: // Bottom (-Y)
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 0);
                    }
                    else
                    {
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 1);
                    }
                    break;

                case 1: // Back (-Z)
                case 4: // Top (+Y)
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 3);
                    }
                    else
                    {
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 0);
                    }
                    break;

                case 2: // Right (+X)
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 0);
                    }
                    else
                    {
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 1);
                    }
                    break;

                default: // Left (-X)
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 3);
                    }
                    else
                    {
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 3);
                        triangles.Add(vStart + 0);
                        triangles.Add(vStart + 1);
                        triangles.Add(vStart + 2);
                        triangles.Add(vStart + 3);
                    }
                    break;
            }

            uvs.Add(new float2(0f, 0f));
            uvs.Add(new float2(w, 0f));
            uvs.Add(new float2(w, h));
            uvs.Add(new float2(0f, h));

            var tile = new float2(texX, texY);
            uvTiles.Add(tile);
            uvTiles.Add(tile);
            uvTiles.Add(tile);
            uvTiles.Add(tile);
        }

        static int PaddedIndex(int px, int py, int pz, int paddedSize)
        {
            return (px * paddedSize * paddedSize) + (pz * paddedSize) + py;
        }

        int ComputeCornerAOZ(int bx, int by, int bz, int stepX, int stepY, int paddedSize)
        {
            bool s1 = paddedBlocks[PaddedIndex(bx + stepX, by, bz, paddedSize)] != 0;
            bool s2 = paddedBlocks[PaddedIndex(bx, by + stepY, bz, paddedSize)] != 0;
            if (s1 && s2)
                return 0;

            bool corner = paddedBlocks[PaddedIndex(bx + stepX, by + stepY, bz, paddedSize)] != 0;
            return 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (corner ? 1 : 0));
        }

        int ComputeCornerAOX(int bx, int by, int bz, int stepY, int stepZ, int paddedSize)
        {
            bool s1 = paddedBlocks[PaddedIndex(bx, by + stepY, bz, paddedSize)] != 0;
            bool s2 = paddedBlocks[PaddedIndex(bx, by, bz + stepZ, paddedSize)] != 0;
            if (s1 && s2)
                return 0;

            bool corner = paddedBlocks[PaddedIndex(bx, by + stepY, bz + stepZ, paddedSize)] != 0;
            return 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (corner ? 1 : 0));
        }

        int ComputeCornerAOY(int bx, int by, int bz, int stepX, int stepZ, int paddedSize)
        {
            bool s1 = paddedBlocks[PaddedIndex(bx + stepX, by, bz, paddedSize)] != 0;
            bool s2 = paddedBlocks[PaddedIndex(bx, by, bz + stepZ, paddedSize)] != 0;
            if (s1 && s2)
                return 0;

            bool corner = paddedBlocks[PaddedIndex(bx + stepX, by, bz + stepZ, paddedSize)] != 0;
            return 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (corner ? 1 : 0));
        }

        internal static byte ShadeCorner(int aoLevel, float dirShade)
        {
            float ao;
            switch (aoLevel)
            {
                case 0: ao = 0.48f; break;
                case 1: ao = 0.66f; break;
                case 2: ao = 0.84f; break;
                default: ao = 1.00f; break;
            }

            return (byte)math.clamp((int)math.round(ao * dirShade * 255f), 0, 255);
        }

        static Color32 EncodeAOColor(int aoLevel, float dirShade)
        {
            byte val = ShadeCorner(aoLevel, dirShade);
            return new Color32(val, val, val, 255);
        }
    }

    public static class VoxelMeshUtility
    {
        /// <summary>
        /// Fills a (size + 2)^3 padded buffer from the center chunk, existing adjacent chunks (all 26 directions),
        /// and deterministic procedural sampling for uninstantiated boundary coordinates (such as bedrock floor or walls).
        /// </summary>
        public static void FillPaddedBlocks(
            NativeArray<byte> centerBlocks,
            int3 chunkKey,
            int size,
            Dictionary<Vector3, Chunck> chunks,
            in VoxelWorldRule rule,
            in NativeArray<MapColumnData> columns,
            in NativeArray<byte> mainIds,
            in NativeArray<byte> blueIds,
            NativeArray<byte> paddedBlocks)
        {
            int paddedSize = size + 2;
            int paddedPlane = paddedSize * paddedSize;
            int chunkPlane = size * size;

            // Fast copy interior [1..size]^3 directly by Y columns.
            for (int x = 0; x < size; x++)
            {
                int pxOffset = (x + 1) * paddedPlane;
                int cxOffset = x * chunkPlane;
                for (int z = 0; z < size; z++)
                {
                    int srcOffset = cxOffset + (z * size);
                    int dstOffset = pxOffset + ((z + 1) * paddedSize) + 1;
                    NativeArray<byte>.Copy(centerBlocks, srcOffset, paddedBlocks, dstOffset, size);
                }
            }

            int3 chunkOrigin = chunkKey * size;

            // Populate the 1-voxel outer shell across the 26 surrounding neighbor slots.
            for (int ox = -1; ox <= 1; ox++)
            {
                int pxMin = ox == -1 ? 0 : (ox == 0 ? 1 : size + 1);
                int pxMax = ox == -1 ? 0 : (ox == 0 ? size : size + 1);
                int srcBaseX = ox == -1 ? size - 1 : (ox == 0 ? -1 : 0);

                for (int oz = -1; oz <= 1; oz++)
                {
                    int pzMin = oz == -1 ? 0 : (oz == 0 ? 1 : size + 1);
                    int pzMax = oz == -1 ? 0 : (oz == 0 ? size : size + 1);
                    int srcBaseZ = oz == -1 ? size - 1 : (oz == 0 ? -1 : 0);

                    for (int oy = -1; oy <= 1; oy++)
                    {
                        if (ox == 0 && oy == 0 && oz == 0)
                            continue;

                        int pyMin = oy == -1 ? 0 : (oy == 0 ? 1 : size + 1);
                        int pyMax = oy == -1 ? 0 : (oy == 0 ? size : size + 1);
                        int srcBaseY = oy == -1 ? size - 1 : (oy == 0 ? -1 : 0);

                        Vector3 nKey = new Vector3(chunkKey.x + ox, chunkKey.y + oy, chunkKey.z + oz);
                        if (chunks.TryGetValue(nKey, out Chunck neighbor) && neighbor != null && neighbor.blocks.IsCreated)
                        {
                            NativeArray<byte> nBlocks = neighbor.blocks;
                            for (int px = pxMin; px <= pxMax; px++)
                            {
                                int sx = ox == 0 ? px - 1 : srcBaseX;
                                int pXOff = px * paddedPlane;
                                int sXOff = sx * chunkPlane;

                                for (int pz = pzMin; pz <= pzMax; pz++)
                                {
                                    int sz = oz == 0 ? pz - 1 : srcBaseZ;
                                    int pXZOff = pXOff + (pz * paddedSize);
                                    int sXZOff = sXOff + (sz * size);

                                    for (int py = pyMin; py <= pyMax; py++)
                                    {
                                        int sy = oy == 0 ? py - 1 : srcBaseY;
                                        paddedBlocks[pXZOff + py] = nBlocks[sXZOff + sy];
                                    }
                                }
                            }
                        }
                        else
                        {
                            for (int px = pxMin; px <= pxMax; px++)
                            {
                                int worldX = chunkOrigin.x + (px - 1);
                                int pXOff = px * paddedPlane;

                                for (int pz = pzMin; pz <= pzMax; pz++)
                                {
                                    int worldZ = chunkOrigin.z + (pz - 1);
                                    int pXZOff = pXOff + (pz * paddedSize);

                                    for (int py = pyMin; py <= pyMax; py++)
                                    {
                                        int worldY = chunkOrigin.y + (py - 1);
                                        paddedBlocks[pXZOff + py] = VoxelBlockSampler.SampleProceduralBlock(
                                            worldX, worldY, worldZ,
                                            in rule, in columns, in mainIds, in blueIds);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Uploads NativeList mesh streams directly to a Mesh with zero managed array allocations.
        /// Reuses the existing Mesh instance to prevent GPU buffer leaks on chunk updates.
        /// </summary>
        public static bool UploadToMesh(
            Mesh mesh,
            NativeList<float3> vertices,
            NativeList<float3> normals,
            NativeList<int> triangles,
            NativeList<float2> uvs,
            NativeList<float2> uvTiles,
            NativeList<Color32> colors)
        {
            mesh.Clear();

            int vertCount = vertices.Length;
            if (vertCount == 0 || triangles.Length == 0)
                return false;

            mesh.indexFormat = vertCount > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(vertices.AsArray());
            mesh.SetNormals(normals.AsArray());
            mesh.SetUVs(0, uvs.AsArray());
            mesh.SetUVs(3, uvTiles.AsArray());
            mesh.SetColors(colors.AsArray());
            mesh.SetIndices(triangles.AsArray(), MeshTopology.Triangles, 0, calculateBounds: true);
            return true;
        }
    }
}
