using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Legacy.Voxel
{
    public enum ConnectivityStatus : byte
    {
        Idle = 0,
        InProgress = 1,
        Grounded = 2,
        AnchoredTooLarge = 3,
        Ungrounded = 4,
        NeedsMissingChunk = 5
    }

    public static class VoxelCellMark
    {
        public const byte None = 0;
        public const byte Grounded = 1;
        public const byte AnchoredTooLarge = 2;
    }

    public struct CellStateEntry
    {
        public int epoch;
        public byte state;
    }

    public struct MinHeapNode
    {
        public int3 pos;
        public int key; // Ordered primarily by Y so searches dive straight to bedrock.
    }

    public struct PendingDetachBlock
    {
        public int3 pos;
        public byte id;
    }

    public struct PendingVolumeEdit
    {
        public int3 pos;
        public byte newId;
    }

    public struct FragmentBoxDesc
    {
        public int3 min;
        public int3 size;
    }

    public struct FragmentComponentInfo
    {
        public int3 min;
        public int3 max;
        public int count;
        public float totalWeight;
        public float3 weightedPosSum;
    }

    public struct WorldConnectivityResult
    {
        public ConnectivityStatus status;
        public int3 missingChunk;
        public int expansionsDone;
    }

    public struct FragmentExtractResult
    {
        public int3 minBounds;
        public int3 maxBounds;
        public int3 dims;
        public float3 centerOfMassLocal;
        public float totalWeight;
        public int solidCount;
    }

    public static class VoxelMaterialWeight
    {
        public static float GetDensity(byte blockId)
        {
            switch (blockId)
            {
                case 0:
                    return 0f;
                case BLOCKS.WOOD:
                case BLOCKS.WOODEN_PLANK:
                case (byte)BlockID.SNOW:
                case (byte)BlockID.POWDER_SNOW:
                case (byte)BlockID.SPRUCE:
                case (byte)BlockID.SNOWY_SPRUCE:
                case (byte)BlockID.TOMB_IVY:
                case (byte)BlockID.TOMB_MOSS:
                    return 0.55f;
                case (byte)BlockID.ICE_1:
                case (byte)BlockID.ICE_2:
                case (byte)BlockID.ICE_3:
                case (byte)BlockID.ICE_4:
                case (byte)BlockID.RIVER_ICE:
                case (byte)BlockID.ARCTIC_GLACIER_ICE:
                    return 0.85f;
                case (byte)BlockID.IRON:
                case (byte)BlockID.TEMPLE_GOLD:
                case (byte)BlockID.TEMPLE_RUNE_OBSIDIAN:
                case (byte)BlockID.JUNGLE_BRONZE_DOME:
                case (byte)BlockID.JUNGLE_FRIEZE_GOLD:
                case (byte)BlockID.JUNGLE_AMBER_GOLD:
                    return 1.6f;
                default:
                    return 1.0f;
            }
        }
    }

    /// <summary>
    /// Burst-compatible lazy-mirrored voxel chunk slab arena.
    /// Stores only non-empty chunks touched by connectivity queries, keeping memory tiny on WebGL.
    /// Must never be mutated while a job holding it is in flight.
    /// </summary>
    public struct VoxelChunkVolume : IDisposable
    {
        public int chunkSize;
        public int mapWidth;
        public int mapHeight;
        public int wallTopY;
        public byte anchorOuterWalls;

        public NativeHashMap<int3, int> chunkSlots;
        public NativeHashSet<int3> knownExistingChunks;
        public NativeList<byte> slabData;
        public NativeList<int> freeSlots;

        public bool IsCreated => chunkSlots.IsCreated;
        public int ChunkVolumeLength => chunkSize * chunkSize * chunkSize;

        public static VoxelChunkVolume Create(
            int chunkSize,
            int mapWidth,
            int mapHeight,
            int wallTopY,
            bool anchorOuterWalls,
            Allocator allocator,
            int initialChunkCapacity = 64)
        {
            int cap = math.max(8, initialChunkCapacity);
            int volumeLen = chunkSize * chunkSize * chunkSize;
            return new VoxelChunkVolume
            {
                chunkSize = chunkSize,
                mapWidth = mapWidth,
                mapHeight = mapHeight,
                wallTopY = wallTopY,
                anchorOuterWalls = anchorOuterWalls ? (byte)1 : (byte)0,
                chunkSlots = new NativeHashMap<int3, int>(cap, allocator),
                knownExistingChunks = new NativeHashSet<int3>(256, allocator),
                slabData = new NativeList<byte>(cap * volumeLen, allocator),
                freeSlots = new NativeList<int>(16, allocator)
            };
        }

        public static int FloorDiv(int a, int b)
        {
            return a >= 0 ? (a / b) : (((a + 1) / b) - 1);
        }

        public static int3 WorldToChunk(int3 pos, int size)
        {
            return new int3(FloorDiv(pos.x, size), FloorDiv(pos.y, size), FloorDiv(pos.z, size));
        }

        public static int LocalIndex(int lx, int ly, int lz, int size)
        {
            return (lx * size * size) + (lz * size) + ly;
        }

        public void RegisterExistingChunk(int3 chunkKey)
        {
            if (knownExistingChunks.IsCreated)
                knownExistingChunks.Add(chunkKey);
        }

        public void UnregisterChunk(int3 chunkKey)
        {
            if (knownExistingChunks.IsCreated)
                knownExistingChunks.Remove(chunkKey);

            if (chunkSlots.IsCreated && chunkSlots.TryGetValue(chunkKey, out int slot))
            {
                chunkSlots.Remove(chunkKey);
                freeSlots.Add(slot);
            }
        }

        public void CopyChunkBlocks(int3 chunkKey, NativeArray<byte> sourceBlocks)
        {
            int vol = ChunkVolumeLength;
            if (!chunkSlots.TryGetValue(chunkKey, out int slot))
            {
                if (freeSlots.Length > 0)
                {
                    int last = freeSlots.Length - 1;
                    slot = freeSlots[last];
                    freeSlots.RemoveAt(last);
                }
                else
                {
                    slot = slabData.Length / vol;
                    slabData.ResizeUninitialized(slabData.Length + vol);
                }
                chunkSlots.Add(chunkKey, slot);
            }

            NativeArray<byte>.Copy(sourceBlocks, 0, slabData.AsArray(), slot * vol, vol);
            knownExistingChunks.Add(chunkKey);
        }

        public bool SetBlockIfMirrored(int3 pos, byte newId)
        {
            if (chunkSize <= 0 || !chunkSlots.IsCreated)
                return false;

            int3 ck = WorldToChunk(pos, chunkSize);
            if (!chunkSlots.TryGetValue(ck, out int slot))
                return false;

            int lx = pos.x - (ck.x * chunkSize);
            int ly = pos.y - (ck.y * chunkSize);
            int lz = pos.z - (ck.z * chunkSize);
            int idx = (slot * ChunkVolumeLength) + LocalIndex(lx, ly, lz, chunkSize);
            if (slabData[idx] == newId)
                return false;

            slabData[idx] = newId;
            return true;
        }

        /// <summary>
        /// Reads a voxel from the mirrored volume inside Burst.
        /// Reports needsChunk when an existing non-empty chunk has not been copied into the slab arena yet.
        /// </summary>
        public byte Sample(int3 pos, out bool isAnchor, out bool needsChunk, out int3 missingChunk)
        {
            isAnchor = false;
            needsChunk = false;
            missingChunk = default;

            if (pos.y < 0)
            {
                isAnchor = true;
                return 1;
            }

            if (anchorOuterWalls != 0 && (pos.x < 0 || pos.x >= mapWidth || pos.z < 0 || pos.z >= mapHeight))
            {
                int3 wallCk = WorldToChunk(pos, chunkSize);
                if (chunkSlots.TryGetValue(wallCk, out int wallSlot))
                {
                    int wlx = pos.x - (wallCk.x * chunkSize);
                    int wly = pos.y - (wallCk.y * chunkSize);
                    int wlz = pos.z - (wallCk.z * chunkSize);
                    byte wallId = slabData[(wallSlot * ChunkVolumeLength) + LocalIndex(wlx, wly, wlz, chunkSize)];
                    if (wallId != 0)
                    {
                        isAnchor = true;
                        return wallId;
                    }
                    return 0;
                }

                if (pos.y < wallTopY)
                {
                    isAnchor = true;
                    return 1;
                }
                return 0;
            }

            int3 ck = WorldToChunk(pos, chunkSize);
            if (!chunkSlots.TryGetValue(ck, out int slot))
            {
                if (knownExistingChunks.Contains(ck))
                {
                    needsChunk = true;
                    missingChunk = ck;
                }
                return 0;
            }

            int lx = pos.x - (ck.x * chunkSize);
            int ly = pos.y - (ck.y * chunkSize);
            int lz = pos.z - (ck.z * chunkSize);
            byte id = slabData[(slot * ChunkVolumeLength) + LocalIndex(lx, ly, lz, chunkSize)];
            if (id != 0 && pos.y <= 0)
                isAnchor = true;
            return id;
        }

        public void Clear()
        {
            if (chunkSlots.IsCreated) chunkSlots.Clear();
            if (knownExistingChunks.IsCreated) knownExistingChunks.Clear();
            if (slabData.IsCreated) slabData.Clear();
            if (freeSlots.IsCreated) freeSlots.Clear();
        }

        public void Dispose()
        {
            if (chunkSlots.IsCreated) chunkSlots.Dispose();
            if (knownExistingChunks.IsCreated) knownExistingChunks.Dispose();
            if (slabData.IsCreated) slabData.Dispose();
            if (freeSlots.IsCreated) freeSlots.Dispose();
        }
    }

    /// <summary>
    /// Burst-compiled Y-biased Best-First Search step testing whether a single seed voxel stays anchored to ground.
    /// Equivalent in exactness to BFS for reachability and full-component enumeration, but dives downward in O(height)
    /// when a voxel sits on terrain instead of flooding a full 3D sphere around it.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct WorldConnectivityStepJob : IJob
    {
        [ReadOnly] public VoxelChunkVolume volume;
        [ReadOnly] public NativeHashMap<int3, CellStateEntry> cellState;
        public int groundedEpoch;
        public int maxExpansions;
        public int maxDetachableVoxels;

        public NativeList<MinHeapNode> heap;
        public NativeHashSet<int3> visitedSet;
        public NativeList<int3> visitedList;
        public NativeArray<WorldConnectivityResult> result;

        public void Execute()
        {
            var res = new WorldConnectivityResult
            {
                status = ConnectivityStatus.InProgress,
                missingChunk = default,
                expansionsDone = 0
            };

            if (heap.Length == 0)
            {
                res.status = visitedList.Length > 0 ? ConnectivityStatus.Ungrounded : ConnectivityStatus.Grounded;
                result[0] = res;
                return;
            }

            int expansions = 0;
            while (heap.Length > 0 && expansions < maxExpansions)
            {
                MinHeapNode node = heap[0];
                int3 p = node.pos;

                // Validate cell before popping so a paused NeedsMissingChunk resumes cleanly from this exact node.
                byte selfId = volume.Sample(p, out bool selfAnchor, out bool selfNeedsChunk, out int3 selfMissingChunk);
                if (selfNeedsChunk)
                {
                    res.status = ConnectivityStatus.NeedsMissingChunk;
                    res.missingChunk = selfMissingChunk;
                    res.expansionsDone = expansions;
                    result[0] = res;
                    return;
                }

                HeapPop(ref heap);
                if (selfId == 0)
                    continue;

                if (selfAnchor)
                {
                    res.status = ConnectivityStatus.Grounded;
                    res.expansionsDone = expansions;
                    result[0] = res;
                    return;
                }

                if (cellState.TryGetValue(p, out CellStateEntry mark) && mark.epoch == groundedEpoch && mark.state != VoxelCellMark.None)
                {
                    res.status = mark.state == VoxelCellMark.AnchoredTooLarge
                        ? ConnectivityStatus.AnchoredTooLarge
                        : ConnectivityStatus.Grounded;
                    res.expansionsDone = expansions;
                    result[0] = res;
                    return;
                }

                expansions++;

                // Check -Y first so grounded columns abort in minimal expansions.
                for (int d = 0; d < 6; d++)
                {
                    int3 np = p + NeighborOffset(d);
                    if (visitedSet.Contains(np))
                        continue;

                    byte nId = volume.Sample(np, out bool nAnchor, out bool nNeedsChunk, out int3 nMissingChunk);
                    if (nNeedsChunk)
                    {
                        // Re-push current node so we re-examine its neighbors once the missing chunk is mirrored.
                        HeapPush(ref heap, node);
                        res.status = ConnectivityStatus.NeedsMissingChunk;
                        res.missingChunk = nMissingChunk;
                        res.expansionsDone = expansions;
                        result[0] = res;
                        return;
                    }

                    if (nId == 0)
                        continue;

                    if (nAnchor)
                    {
                        res.status = ConnectivityStatus.Grounded;
                        res.expansionsDone = expansions;
                        result[0] = res;
                        return;
                    }

                    if (cellState.TryGetValue(np, out CellStateEntry nMark) && nMark.epoch == groundedEpoch && nMark.state != VoxelCellMark.None)
                    {
                        res.status = nMark.state == VoxelCellMark.AnchoredTooLarge
                            ? ConnectivityStatus.AnchoredTooLarge
                            : ConnectivityStatus.Grounded;
                        res.expansionsDone = expansions;
                        result[0] = res;
                        return;
                    }

                    if (visitedList.Length >= maxDetachableVoxels)
                    {
                        res.status = ConnectivityStatus.AnchoredTooLarge;
                        res.expansionsDone = expansions;
                        result[0] = res;
                        return;
                    }

                    visitedSet.Add(np);
                    visitedList.Add(np);
                    HeapPush(ref heap, new MinHeapNode { pos = np, key = np.y });
                }
            }

            if (heap.Length == 0)
                res.status = visitedList.Length > 0 ? ConnectivityStatus.Ungrounded : ConnectivityStatus.Grounded;
            else
                res.status = ConnectivityStatus.InProgress;

            res.expansionsDone = expansions;
            result[0] = res;
        }

        static int3 NeighborOffset(int dir)
        {
            switch (dir)
            {
                case 0: return new int3(0, -1, 0);
                case 1: return new int3(1, 0, 0);
                case 2: return new int3(-1, 0, 0);
                case 3: return new int3(0, 0, 1);
                case 4: return new int3(0, 0, -1);
                default: return new int3(0, 1, 0);
            }
        }

        public static void HeapPush(ref NativeList<MinHeapNode> heap, MinHeapNode item)
        {
            int idx = heap.Length;
            heap.Add(item);
            while (idx > 0)
            {
                int parent = (idx - 1) >> 1;
                if (heap[parent].key <= heap[idx].key)
                    break;
                MinHeapNode tmp = heap[parent];
                heap[parent] = heap[idx];
                heap[idx] = tmp;
                idx = parent;
            }
        }

        static MinHeapNode HeapPop(ref NativeList<MinHeapNode> heap)
        {
            MinHeapNode root = heap[0];
            int lastIdx = heap.Length - 1;
            if (lastIdx == 0)
            {
                heap.RemoveAt(0);
                return root;
            }

            heap[0] = heap[lastIdx];
            heap.RemoveAt(lastIdx);

            int idx = 0;
            int count = heap.Length;
            while (true)
            {
                int left = (idx << 1) + 1;
                if (left >= count)
                    break;

                int right = left + 1;
                int smallest = (right < count && heap[right].key < heap[left].key) ? right : left;
                if (heap[idx].key <= heap[smallest].key)
                    break;

                MinHeapNode tmp = heap[idx];
                heap[idx] = heap[smallest];
                heap[smallest] = tmp;
                idx = smallest;
            }
            return root;
        }
    }

    /// <summary>
    /// Computes tight bounding box, material-weighted center of mass, and populates a compact fragment grid.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ExtractIslandToGridJob : IJob
    {
        [ReadOnly] public NativeList<PendingDetachBlock> blocks;
        public NativeList<byte> outGrid;
        public NativeArray<FragmentExtractResult> outResult;

        public void Execute()
        {
            int count = blocks.Length;
            if (count == 0)
            {
                outGrid.Clear();
                outResult[0] = default;
                return;
            }

            int3 minB = blocks[0].pos;
            int3 maxB = blocks[0].pos;
            for (int i = 1; i < count; i++)
            {
                int3 p = blocks[i].pos;
                minB = math.min(minB, p);
                maxB = math.max(maxB, p);
            }

            int3 dims = (maxB - minB) + 1;
            int totalCells = dims.x * dims.y * dims.z;
            outGrid.ResizeUninitialized(totalCells);
            for (int i = 0; i < totalCells; i++)
                outGrid[i] = 0;

            float3 weightedSum = float3.zero;
            float totalWeight = 0f;
            int solidCount = 0;
            int strideX = dims.y * dims.z;

            for (int i = 0; i < count; i++)
            {
                PendingDetachBlock entry = blocks[i];
                if (entry.id == 0)
                    continue;

                int3 local = entry.pos - minB;
                int idx = (local.x * strideX) + (local.z * dims.y) + local.y;
                if (outGrid[idx] != 0)
                    continue;

                outGrid[idx] = entry.id;
                float w = VoxelMaterialWeight.GetDensity(entry.id);
                weightedSum += (new float3(local.x + 0.5f, local.y + 0.5f, local.z + 0.5f)) * w;
                totalWeight += w;
                solidCount++;
            }

            float3 com = totalWeight > 0f ? (weightedSum / totalWeight) : (new float3(dims) * 0.5f);
            outResult[0] = new FragmentExtractResult
            {
                minBounds = minB,
                maxBounds = maxB,
                dims = dims,
                centerOfMassLocal = com,
                totalWeight = totalWeight,
                solidCount = solidCount
            };
        }
    }

    /// <summary>
    /// Burst-compiled rectangular Greedy Mesher matching GenerateChunkMeshJob's exact shader attributes,
    /// directional face shading, 4-corner Voxel AO, diagonal flips, and Unity LH clockwise winding.
    /// Local voxel (x, y, z) spans [gridOriginLocal + (x, y, z), gridOriginLocal + (x+1, y+1, z+1)].
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct GenerateFragmentMeshJob : IJob
    {
        public int3 dims;
        public float3 gridOriginLocal;
        [ReadOnly] public NativeArray<byte> blocks;
        [ReadOnly] public NativeArray<BlockUVS> uvLookup;

        public NativeList<byte> paddedScratch;
        public NativeList<float3> vertices;
        public NativeList<float3> normals;
        public NativeList<int> triangles;
        public NativeList<float2> uvs;
        public NativeList<float2> uvTiles;
        public NativeList<Color32> colors;

        public void Execute()
        {
            vertices.Clear();
            normals.Clear();
            triangles.Clear();
            uvs.Clear();
            uvTiles.Clear();
            colors.Clear();

            if (dims.x <= 0 || dims.y <= 0 || dims.z <= 0)
                return;

            int pxDim = dims.x + 2;
            int pyDim = dims.y + 2;
            int pzDim = dims.z + 2;
            int pStrideX = pyDim * pzDim;
            int paddedLen = pxDim * pStrideX;

            paddedScratch.ResizeUninitialized(paddedLen);
            for (int i = 0; i < paddedLen; i++)
                paddedScratch[i] = 0;

            int bStrideX = dims.y * dims.z;
            for (int x = 0; x < dims.x; x++)
            {
                int pxOff = (x + 1) * pStrideX;
                int bxOff = x * bStrideX;
                for (int z = 0; z < dims.z; z++)
                {
                    int src = bxOff + (z * dims.y);
                    int dst = pxOff + ((z + 1) * pyDim) + 1;
                    NativeArray<byte>.Copy(blocks, src, paddedScratch.AsArray(), dst, dims.y);
                }
            }

            int maxMask = math.max(dims.x * dims.y, math.max(dims.z * dims.y, dims.x * dims.z));
            var sliceMask = new NativeArray<uint>(maxMask, Allocator.Temp);

            for (int side = 0; side < 6; side++)
            {
                GetSideDimensions(side, dims, out int uSize, out int vSize, out int sSize);
                for (int slice = 0; slice < sSize; slice++)
                {
                    BuildSliceMask(side, slice, uSize, vSize, pyDim, pStrideX, sliceMask);
                    EmitGreedyQuads(side, slice, uSize, vSize, sliceMask);
                }
            }

            sliceMask.Dispose();
        }

        static void GetSideDimensions(int side, int3 d, out int uSize, out int vSize, out int sSize)
        {
            switch (side)
            {
                case 0: // +Z Front
                case 1: // -Z Back
                    uSize = d.x; vSize = d.y; sSize = d.z;
                    break;
                case 2: // +X Right
                case 3: // -X Left
                    uSize = d.z; vSize = d.y; sSize = d.x;
                    break;
                default: // +Y Top / -Y Bottom
                    uSize = d.x; vSize = d.z; sSize = d.y;
                    break;
            }
        }

        void BuildSliceMask(int side, int slice, int uSize, int vSize, int pyDim, int pStrideX, NativeArray<uint> sliceMask)
        {
            for (int v = 0; v < vSize; v++)
            {
                int rowOffset = v * uSize;
                for (int u = 0; u < uSize; u++)
                {
                    int x, y, z;
                    switch (side)
                    {
                        case 0:
                        case 1:
                            x = u; y = v; z = slice;
                            break;
                        case 2:
                        case 3:
                            x = slice; y = v; z = u;
                            break;
                        default:
                            x = u; y = slice; z = v;
                            break;
                    }

                    int px = x + 1;
                    int py = y + 1;
                    int pz = z + 1;
                    byte blockId = paddedScratch[PaddedIndex(px, py, pz, pyDim, pStrideX)];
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

                    if (paddedScratch[PaddedIndex(bx, by, bz, pyDim, pStrideX)] != 0)
                    {
                        sliceMask[rowOffset + u] = 0u;
                        continue;
                    }

                    int ao0, ao1, ao2, ao3;
                    switch (side)
                    {
                        case 0:
                        case 1:
                            ao0 = ComputeCornerAOZ(bx, by, bz, 1, -1, pyDim, pStrideX);
                            ao1 = ComputeCornerAOZ(bx, by, bz, -1, -1, pyDim, pStrideX);
                            ao2 = ComputeCornerAOZ(bx, by, bz, -1, 1, pyDim, pStrideX);
                            ao3 = ComputeCornerAOZ(bx, by, bz, 1, 1, pyDim, pStrideX);
                            break;
                        case 2:
                        case 3:
                            ao0 = ComputeCornerAOX(bx, by, bz, -1, -1, pyDim, pStrideX);
                            ao1 = ComputeCornerAOX(bx, by, bz, -1, 1, pyDim, pStrideX);
                            ao2 = ComputeCornerAOX(bx, by, bz, 1, 1, pyDim, pStrideX);
                            ao3 = ComputeCornerAOX(bx, by, bz, 1, -1, pyDim, pStrideX);
                            break;
                        default:
                            ao0 = ComputeCornerAOY(bx, by, bz, 1, -1, pyDim, pStrideX);
                            ao1 = ComputeCornerAOY(bx, by, bz, -1, -1, pyDim, pStrideX);
                            ao2 = ComputeCornerAOY(bx, by, bz, -1, 1, pyDim, pStrideX);
                            ao3 = ComputeCornerAOY(bx, by, bz, 1, 1, pyDim, pStrideX);
                            break;
                    }

                    sliceMask[rowOffset + u] =
                        ((uint)blockId << 8)
                        | ((uint)ao0 << 6)
                        | ((uint)ao1 << 4)
                        | ((uint)ao2 << 2)
                        | (uint)ao3;
                }
            }
        }

        void EmitGreedyQuads(int side, int slice, int uSize, int vSize, NativeArray<uint> sliceMask)
        {
            for (int v = 0; v < vSize; v++)
            {
                int rowOffset = v * uSize;
                for (int u = 0; u < uSize; )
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

                    bool canGrowU = ao0 == ao1 && ao3 == ao2;
                    bool canGrowV = ao0 == ao3 && ao1 == ao2;

                    int w = 1;
                    if (canGrowU)
                    {
                        while (u + w < uSize && sliceMask[rowOffset + u + w] == key)
                            w++;
                    }

                    int h = 1;
                    if (canGrowV)
                    {
                        while (v + h < vSize)
                        {
                            int nextRowOffset = ((v + h) * uSize) + u;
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
                        int clearRowOffset = ((v + dv) * uSize) + u;
                        for (int du = 0; du < w; du++)
                            sliceMask[clearRowOffset + du] = 0u;
                    }

                    EmitGreedyQuad(side, slice, u, v, w, h, (byte)(key >> 8), ao0, ao1, ao2, ao3);
                    u += w;
                }
            }
        }

        void EmitGreedyQuad(
            int side, int slice, int u, int v, int w, int h,
            byte blockId, int ao0, int ao1, int ao2, int ao3)
        {
            int vStart = vertices.Length;
            BlockUVS bUv = uvLookup[blockId];
            float3 o = gridOriginLocal;

            float3 v0, v1, v2, v3;
            float3 normal;
            float dirShade;
            int texX, texY;

            switch (side)
            {
                case 0: // Front (+Z)
                    v0 = o + new float3(u + w, v,     slice + 1);
                    v1 = o + new float3(u,     v,     slice + 1);
                    v2 = o + new float3(u,     v + h, slice + 1);
                    v3 = o + new float3(u + w, v + h, slice + 1);
                    normal = new float3(0f, 0f, 1f);
                    dirShade = GenerateChunkMeshJob.ShadeSideZ;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;
                case 1: // Back (-Z)
                    v0 = o + new float3(u + w, v,     slice);
                    v1 = o + new float3(u,     v,     slice);
                    v2 = o + new float3(u,     v + h, slice);
                    v3 = o + new float3(u + w, v + h, slice);
                    normal = new float3(0f, 0f, -1f);
                    dirShade = GenerateChunkMeshJob.ShadeSideZ;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;
                case 2: // Right (+X)
                    v0 = o + new float3(slice + 1, v,     u);
                    v1 = o + new float3(slice + 1, v,     u + w);
                    v2 = o + new float3(slice + 1, v + h, u + w);
                    v3 = o + new float3(slice + 1, v + h, u);
                    normal = new float3(1f, 0f, 0f);
                    dirShade = GenerateChunkMeshJob.ShadeSideX;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;
                case 3: // Left (-X)
                    v0 = o + new float3(slice, v,     u);
                    v1 = o + new float3(slice, v,     u + w);
                    v2 = o + new float3(slice, v + h, u + w);
                    v3 = o + new float3(slice, v + h, u);
                    normal = new float3(-1f, 0f, 0f);
                    dirShade = GenerateChunkMeshJob.ShadeSideX;
                    texX = bUv.TextureXSide;
                    texY = bUv.TextureYSide;
                    break;
                case 4: // Top (+Y)
                    v0 = o + new float3(u + w, slice + 1, v);
                    v1 = o + new float3(u,     slice + 1, v);
                    v2 = o + new float3(u,     slice + 1, v + h);
                    v3 = o + new float3(u + w, slice + 1, v + h);
                    normal = new float3(0f, 1f, 0f);
                    dirShade = GenerateChunkMeshJob.ShadeTop;
                    texX = bUv.TextureX;
                    texY = bUv.TextureY;
                    break;
                default: // Bottom (-Y)
                    v0 = o + new float3(u + w, slice, v);
                    v1 = o + new float3(u,     slice, v);
                    v2 = o + new float3(u,     slice, v + h);
                    v3 = o + new float3(u + w, slice, v + h);
                    normal = new float3(0f, -1f, 0f);
                    dirShade = GenerateChunkMeshJob.ShadeBottom;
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

            bool flipDiag = ao0 + ao2 < ao1 + ao3;
            switch (side)
            {
                case 0:
                case 5:
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 2); triangles.Add(vStart + 1); triangles.Add(vStart + 0);
                        triangles.Add(vStart + 3); triangles.Add(vStart + 2); triangles.Add(vStart + 0);
                    }
                    else
                    {
                        triangles.Add(vStart + 3); triangles.Add(vStart + 1); triangles.Add(vStart + 0);
                        triangles.Add(vStart + 3); triangles.Add(vStart + 2); triangles.Add(vStart + 1);
                    }
                    break;
                case 1:
                case 4:
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 0); triangles.Add(vStart + 1); triangles.Add(vStart + 2);
                        triangles.Add(vStart + 0); triangles.Add(vStart + 2); triangles.Add(vStart + 3);
                    }
                    else
                    {
                        triangles.Add(vStart + 1); triangles.Add(vStart + 2); triangles.Add(vStart + 3);
                        triangles.Add(vStart + 1); triangles.Add(vStart + 3); triangles.Add(vStart + 0);
                    }
                    break;
                case 2:
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 0); triangles.Add(vStart + 2); triangles.Add(vStart + 1);
                        triangles.Add(vStart + 3); triangles.Add(vStart + 2); triangles.Add(vStart + 0);
                    }
                    else
                    {
                        triangles.Add(vStart + 0); triangles.Add(vStart + 3); triangles.Add(vStart + 1);
                        triangles.Add(vStart + 3); triangles.Add(vStart + 2); triangles.Add(vStart + 1);
                    }
                    break;
                default:
                    if (!flipDiag)
                    {
                        triangles.Add(vStart + 1); triangles.Add(vStart + 2); triangles.Add(vStart + 0);
                        triangles.Add(vStart + 0); triangles.Add(vStart + 2); triangles.Add(vStart + 3);
                    }
                    else
                    {
                        triangles.Add(vStart + 1); triangles.Add(vStart + 3); triangles.Add(vStart + 0);
                        triangles.Add(vStart + 1); triangles.Add(vStart + 2); triangles.Add(vStart + 3);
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

        static int PaddedIndex(int px, int py, int pz, int pyDim, int pStrideX)
        {
            return (px * pStrideX) + (pz * pyDim) + py;
        }

        int ComputeCornerAOZ(int bx, int by, int bz, int stepX, int stepY, int pyDim, int pStrideX)
        {
            bool s1 = paddedScratch[PaddedIndex(bx + stepX, by, bz, pyDim, pStrideX)] != 0;
            bool s2 = paddedScratch[PaddedIndex(bx, by + stepY, bz, pyDim, pStrideX)] != 0;
            if (s1 && s2) return 0;
            bool c = paddedScratch[PaddedIndex(bx + stepX, by + stepY, bz, pyDim, pStrideX)] != 0;
            return 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (c ? 1 : 0));
        }

        int ComputeCornerAOX(int bx, int by, int bz, int stepY, int stepZ, int pyDim, int pStrideX)
        {
            bool s1 = paddedScratch[PaddedIndex(bx, by + stepY, bz, pyDim, pStrideX)] != 0;
            bool s2 = paddedScratch[PaddedIndex(bx, by, bz + stepZ, pyDim, pStrideX)] != 0;
            if (s1 && s2) return 0;
            bool c = paddedScratch[PaddedIndex(bx, by + stepY, bz + stepZ, pyDim, pStrideX)] != 0;
            return 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (c ? 1 : 0));
        }

        int ComputeCornerAOY(int bx, int by, int bz, int stepX, int stepZ, int pyDim, int pStrideX)
        {
            bool s1 = paddedScratch[PaddedIndex(bx + stepX, by, bz, pyDim, pStrideX)] != 0;
            bool s2 = paddedScratch[PaddedIndex(bx, by, bz + stepZ, pyDim, pStrideX)] != 0;
            if (s1 && s2) return 0;
            bool c = paddedScratch[PaddedIndex(bx + stepX, by, bz + stepZ, pyDim, pStrideX)] != 0;
            return 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (c ? 1 : 0));
        }

        static Color32 EncodeAOColor(int aoLevel, float dirShade)
        {
            byte val = GenerateChunkMeshJob.ShadeCorner(aoLevel, dirShade);
            return new Color32(val, val, val, 255);
        }
    }

    /// <summary>
    /// Decomposes a dynamic voxel fragment into minimal axis-aligned BoxColliders using greedy 3D merging.
    /// If the exact decomposition exceeds maxColliders, falls back to spatial cell bounding boxes so PhysX
    /// always stays bounded while covering every surviving solid voxel.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct BuildFragmentCollidersJob : IJob
    {
        public int3 dims;
        public int maxColliders;
        [ReadOnly] public NativeArray<byte> blocks;
        public NativeList<FragmentBoxDesc> outBoxes;

        public void Execute()
        {
            outBoxes.Clear();
            if (dims.x <= 0 || dims.y <= 0 || dims.z <= 0 || maxColliders <= 0)
                return;

            int strideX = dims.y * dims.z;
            int total = dims.x * strideX;
            var strides = new int3(strideX, 1, dims.y);
            bool exact = Pack(dims, strides, total, maxColliders, outBoxes);
            // Small loose pieces often need fewer exact boxes if we grow runs
            // along a different axis. Never fill air gaps used by shots or paths.
            if (total <= 128 && (!exact || outBoxes.Length > 2))
            {
                var candidate = new NativeList<FragmentBoxDesc>(math.min(total, maxColliders), Allocator.Temp);
                for (int pass = 0; pass < 2; pass++)
                {
                    int limit = exact ? outBoxes.Length - 1 : maxColliders;
                    candidate.Clear();
                    if (!Pack(pass == 0 ? dims.yzx : dims.zxy, pass == 0 ? strides.yzx : strides.zxy,
                              total, limit, candidate)) continue;
                    outBoxes.Clear();
                    for (int i = 0; i < candidate.Length; i++)
                    {
                        var box = candidate[i];
                        box.min = pass == 0 ? box.min.zxy : box.min.yzx;
                        box.size = pass == 0 ? box.size.zxy : box.size.yzx;
                        outBoxes.Add(box);
                    }
                    exact = true;
                    if (outBoxes.Length <= 2) break;
                }
                candidate.Dispose();
            }
            if (!exact) BuildCoarsePartitionBoxes(strideX);
        }

        bool Pack(int3 extent, int3 stride, int total, int limit, NativeList<FragmentBoxDesc> boxes)
        {
            var consumed = new NativeArray<byte>(total, Allocator.Temp);
            bool overflow = false;

            for (int x = 0; x < extent.x && !overflow; x++)
            {
                int xOff = x * stride.x;
                for (int z = 0; z < extent.z && !overflow; z++)
                {
                    int xzOff = xOff + (z * stride.z);
                    for (int y = 0; y < extent.y; y++)
                    {
                        int idx = xzOff + y * stride.y;
                        if (consumed[idx] != 0 || blocks[idx] == 0)
                            continue;

                        int sx = 1;
                        while (x + sx < extent.x)
                        {
                            int nIdx = ((x + sx) * stride.x) + (z * stride.z) + y * stride.y;
                            if (consumed[nIdx] != 0 || blocks[nIdx] == 0)
                                break;
                            sx++;
                        }

                        int sz = 1;
                        while (z + sz < extent.z)
                        {
                            bool ok = true;
                            for (int dx = 0; dx < sx; dx++)
                            {
                                int nIdx = ((x + dx) * stride.x) + ((z + sz) * stride.z) + y * stride.y;
                                if (consumed[nIdx] != 0 || blocks[nIdx] == 0)
                                {
                                    ok = false;
                                    break;
                                }
                            }
                            if (!ok)
                                break;
                            sz++;
                        }

                        int sy = 1;
                        while (y + sy < extent.y)
                        {
                            bool ok = true;
                            for (int dx = 0; dx < sx && ok; dx++)
                            {
                                int dxOff = (x + dx) * stride.x;
                                for (int dz = 0; dz < sz; dz++)
                                {
                                    int nIdx = dxOff + ((z + dz) * stride.z) + (y + sy) * stride.y;
                                    if (consumed[nIdx] != 0 || blocks[nIdx] == 0)
                                    {
                                        ok = false;
                                        break;
                                    }
                                }
                            }
                            if (!ok)
                                break;
                            sy++;
                        }

                        if (boxes.Length >= limit)
                        {
                            overflow = true;
                            break;
                        }

                        for (int dx = 0; dx < sx; dx++)
                        {
                            int dxOff = (x + dx) * stride.x;
                            for (int dz = 0; dz < sz; dz++)
                            {
                                int dxzOff = dxOff + ((z + dz) * stride.z);
                                for (int dy = 0; dy < sy; dy++)
                                    consumed[dxzOff + (y + dy) * stride.y] = 1;
                            }
                        }

                        boxes.Add(new FragmentBoxDesc
                        {
                            min = new int3(x, y, z),
                            size = new int3(sx, sy, sz)
                        });
                    }
                }
            }

            consumed.Dispose();
            return !overflow;
        }

        void BuildCoarsePartitionBoxes(int strideX)
        {
            outBoxes.Clear();
            int3 splits = new int3(1, 1, 1);

            while (true)
            {
                // Split the axis with the largest cell span while staying strictly within maxColliders.
                int bestAxis = -1;
                float bestSpan = 1.0f;
                for (int axis = 0; axis < 3; axis++)
                {
                    if (splits[axis] >= dims[axis])
                        continue;

                    int nextCount = (axis == 0 ? splits.x + 1 : splits.x)
                                  * (axis == 1 ? splits.y + 1 : splits.y)
                                  * (axis == 2 ? splits.z + 1 : splits.z);
                    if (nextCount > maxColliders)
                        continue;

                    float span = (float)dims[axis] / splits[axis];
                    if (span > bestSpan)
                    {
                        bestSpan = span;
                        bestAxis = axis;
                    }
                }

                if (bestAxis < 0)
                    break;

                splits[bestAxis]++;
            }

            for (int cx = 0; cx < splits.x; cx++)
            {
                int x0 = (cx * dims.x) / splits.x;
                int x1 = ((cx + 1) * dims.x) / splits.x;
                for (int cz = 0; cz < splits.z; cz++)
                {
                    int z0 = (cz * dims.z) / splits.z;
                    int z1 = ((cz + 1) * dims.z) / splits.z;
                    for (int cy = 0; cy < splits.y; cy++)
                    {
                        int y0 = (cy * dims.y) / splits.y;
                        int y1 = ((cy + 1) * dims.y) / splits.y;

                        bool hasAny = false;
                        int3 bMin = default;
                        int3 bMax = default;

                        for (int x = x0; x < x1; x++)
                        {
                            int xOff = x * strideX;
                            for (int z = z0; z < z1; z++)
                            {
                                int xzOff = xOff + (z * dims.y);
                                for (int y = y0; y < y1; y++)
                                {
                                    if (blocks[xzOff + y] == 0)
                                        continue;

                                    int3 p = new int3(x, y, z);
                                    if (!hasAny)
                                    {
                                        bMin = p;
                                        bMax = p;
                                        hasAny = true;
                                    }
                                    else
                                    {
                                        bMin = math.min(bMin, p);
                                        bMax = math.max(bMax, p);
                                    }
                                }
                            }
                        }

                        if (hasAny)
                        {
                            outBoxes.Add(new FragmentBoxDesc
                            {
                                min = bMin,
                                size = (bMax - bMin) + 1
                            });
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Batched 6-connected component labeling for a damaged dynamic VoxelFragment.
    /// Splits a fragment cleanly into independent physical pieces while respecting per-batch expansion limits.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FragmentConnectivityStepJob : IJob
    {
        public int3 dims;
        public int maxExpansions;
        [ReadOnly] public NativeArray<byte> blocks;

        public NativeList<int> labels;
        public NativeList<int> queue;
        public NativeList<FragmentComponentInfo> components;
        // [0] = scanIndex, [1] = queueHead, [2] = currentLabel, [3] = doneFlag (0/1), [4] = largestLabel
        public NativeArray<int> state;

        public void Execute()
        {
            int strideX = dims.y * dims.z;
            int total = dims.x * strideX;
            if (total == 0)
            {
                state[3] = 1;
                state[4] = 0;
                return;
            }

            if (labels.Length != total)
            {
                labels.ResizeUninitialized(total);
                for (int i = 0; i < total; i++)
                    labels[i] = 0;
                queue.Clear();
                components.Clear();
                state[0] = 0;
                state[1] = 0;
                state[2] = 0;
                state[3] = 0;
                state[4] = 0;
            }

            int scan = state[0];
            int head = state[1];
            int label = state[2];
            int expansions = 0;

            while (expansions < maxExpansions)
            {
                if (head < queue.Length)
                {
                    int idx = queue[head++];
                    expansions++;

                    int x = idx / strideX;
                    int rem = idx - (x * strideX);
                    int z = rem / dims.y;
                    int y = rem - (z * dims.y);

                    if (x > 0) TryVisit(idx - strideX, x - 1, y, z, label);
                    if (x + 1 < dims.x) TryVisit(idx + strideX, x + 1, y, z, label);
                    if (y > 0) TryVisit(idx - 1, x, y - 1, z, label);
                    if (y + 1 < dims.y) TryVisit(idx + 1, x, y + 1, z, label);
                    if (z > 0) TryVisit(idx - dims.y, x, y, z - 1, label);
                    if (z + 1 < dims.z) TryVisit(idx + dims.y, x, y, z + 1, label);
                    continue;
                }

                // Queue exhausted for current component; scan forward for the next unlabeled solid voxel.
                bool found = false;
                while (scan < total)
                {
                    if (blocks[scan] != 0 && labels[scan] == 0)
                    {
                        label++;
                        int sx = scan / strideX;
                        int srem = scan - (sx * strideX);
                        int sz = srem / dims.y;
                        int sy = srem - (sz * dims.y);
                        float w = VoxelMaterialWeight.GetDensity(blocks[scan]);

                        labels[scan] = label;
                        queue.Clear();
                        head = 0;
                        queue.Add(scan);
                        components.Add(new FragmentComponentInfo
                        {
                            min = new int3(sx, sy, sz),
                            max = new int3(sx, sy, sz),
                            count = 1,
                            totalWeight = w,
                            weightedPosSum = new float3(sx + 0.5f, sy + 0.5f, sz + 0.5f) * w
                        });
                        scan++;
                        found = true;
                        break;
                    }
                    scan++;
                    expansions++;
                    if (expansions >= maxExpansions)
                        break;
                }

                if (!found && scan >= total)
                {
                    int largestLabel = 0;
                    int largestCount = -1;
                    for (int i = 0; i < components.Length; i++)
                    {
                        if (components[i].count > largestCount)
                        {
                            largestCount = components[i].count;
                            largestLabel = i + 1;
                        }
                    }

                    state[0] = scan;
                    state[1] = head;
                    state[2] = label;
                    state[3] = 1;
                    state[4] = largestLabel;
                    return;
                }
            }

            state[0] = scan;
            state[1] = head;
            state[2] = label;
            state[3] = 0;
        }

        void TryVisit(int idx, int x, int y, int z, int label)
        {
            byte id = blocks[idx];
            if (id == 0 || labels[idx] != 0)
                return;

            labels[idx] = label;
            queue.Add(idx);

            int compIdx = label - 1;
            FragmentComponentInfo info = components[compIdx];
            int3 p = new int3(x, y, z);
            info.min = math.min(info.min, p);
            info.max = math.max(info.max, p);
            info.count++;
            float w = VoxelMaterialWeight.GetDensity(id);
            info.totalWeight += w;
            info.weightedPosSum += new float3(x + 0.5f, y + 0.5f, z + 0.5f) * w;
            components[compIdx] = info;
        }
    }
}
