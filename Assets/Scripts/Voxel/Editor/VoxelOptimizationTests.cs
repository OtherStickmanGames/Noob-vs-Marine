using System.Collections;
using System.Collections.Generic;
using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public class VoxelOptimizationTests
{
    sealed class TestQueueOwner : ChunkMeshQueue.IOwner
    {
        public readonly Dictionary<Vector3, Chunck> Chunks = new Dictionary<Vector3, Chunck>();
        public readonly NativeArray<BlockUVS> UvLookup;
        public readonly NativeArray<MapColumnData> Columns;
        public readonly NativeArray<byte> MainIds;
        public readonly NativeArray<byte> BlueIds;
        public readonly VoxelWorldRule Rule;

        readonly NativeArray<byte> paddedBlocks;
        readonly NativeList<float3> verts;
        readonly NativeList<float3> normals;
        readonly NativeList<int> tris;
        readonly NativeList<float2> uvs;
        readonly NativeList<float2> uvTiles;
        readonly NativeList<Color32> colors;

        public TestQueueOwner(int size)
        {
            UvLookup = new NativeArray<BlockUVS>(256, Allocator.Persistent);
            for (int i = 0; i < 256; i++)
                UvLookup[i] = BlockUVS.GetBlock((byte)i);

            Columns = new NativeArray<MapColumnData>(0, Allocator.Persistent);
            MainIds = new NativeArray<byte>(new byte[] { 2 }, Allocator.Persistent);
            BlueIds = new NativeArray<byte>(new byte[] { 51 }, Allocator.Persistent);
            Rule = new VoxelWorldRule
            {
                mapWidth = 0,
                mapHeight = 0,
                heightMap = 50,
                heightWalls = 50,
                wallTopY = 64,
                size = size,
                bottomBlock = 70,
                greenBlock = 14,
                redBlock = 12,
                seed = 12345u
            };

            int paddedLen = (size + 2) * (size + 2) * (size + 2);
            paddedBlocks = new NativeArray<byte>(paddedLen, Allocator.Persistent);
            verts = new NativeList<float3>(256, Allocator.Persistent);
            normals = new NativeList<float3>(256, Allocator.Persistent);
            tris = new NativeList<int>(384, Allocator.Persistent);
            uvs = new NativeList<float2>(256, Allocator.Persistent);
            uvTiles = new NativeList<float2>(256, Allocator.Persistent);
            colors = new NativeList<Color32>(256, Allocator.Persistent);
        }

        public bool TryGetChunk(int3 key, out Chunck chunk)
        {
            return Chunks.TryGetValue(new Vector3(key.x, key.y, key.z), out chunk);
        }

        public bool BuildAndUploadChunkMesh(Chunck chunk, out Mesh builtMesh, out bool hasGeometry)
        {
            VoxelMeshUtility.FillPaddedBlocks(
                chunk.blocks,
                new int3(chunk.key.x, chunk.key.y, chunk.key.z),
                Rule.size,
                Chunks,
                in Rule,
                in Columns,
                in MainIds,
                in BlueIds,
                paddedBlocks);

            new GenerateChunkMeshJob
            {
                size = Rule.size,
                paddedBlocks = paddedBlocks,
                uvLookup = UvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            builtMesh = chunk.GetOrCreateMesh();
            hasGeometry = VoxelMeshUtility.UploadToMesh(builtMesh, verts, normals, tris, uvs, uvTiles, colors);
            return true;
        }

        public void Dispose()
        {
            if (UvLookup.IsCreated) UvLookup.Dispose();
            if (Columns.IsCreated) Columns.Dispose();
            if (MainIds.IsCreated) MainIds.Dispose();
            if (BlueIds.IsCreated) BlueIds.Dispose();
            if (paddedBlocks.IsCreated) paddedBlocks.Dispose();
            if (verts.IsCreated) verts.Dispose();
            if (normals.IsCreated) normals.Dispose();
            if (tris.IsCreated) tris.Dispose();
            if (uvs.IsCreated) uvs.Dispose();
            if (uvTiles.IsCreated) uvTiles.Dispose();
            if (colors.IsCreated) colors.Dispose();
        }
    }

    [Test]
    public void PrepareMapColumnsJob_ClassifiesColorsAndHeights()
    {
        var pixels = new NativeArray<Color32>(4, Allocator.TempJob);
        pixels[0] = new Color32(255, 255, 255, 255); // White -> height 45, kind main (0)
        pixels[1] = new Color32(10, 200, 10, 255);   // Green -> kind 1
        pixels[2] = new Color32(200, 10, 10, 255);   // Red   -> kind 2
        pixels[3] = new Color32(10, 10, 200, 255);   // Blue  -> kind 3

        var columns = new NativeArray<MapColumnData>(4, Allocator.TempJob);
        try
        {
            new PrepareMapColumnsJob
            {
                mapPixels = pixels,
                heightMap = 50,
                columns = columns
            }.Schedule(4, 1).Complete();

            Assert.AreEqual(45f, columns[0].solidHeight, 0.01f);
            Assert.AreEqual(0, columns[0].blockKind);
            Assert.AreEqual(1, columns[1].blockKind);
            Assert.AreEqual(2, columns[2].blockKind);
            Assert.AreEqual(3, columns[3].blockKind);
        }
        finally
        {
            pixels.Dispose();
            columns.Dispose();
        }
    }

    [Test]
    public void GenerateChunkBlocksJob_DetectsOnlyAirAndPlacesBedrock()
    {
        const int size = 4;
        var columns = new NativeArray<MapColumnData>(16, Allocator.TempJob);
        for (int i = 0; i < columns.Length; i++)
            columns[i] = new MapColumnData { solidHeight = 2.0f, blockKind = 1 };

        var mainIds = new NativeArray<byte>(new byte[] { 2 }, Allocator.TempJob);
        var blueIds = new NativeArray<byte>(new byte[] { 51 }, Allocator.TempJob);
        var blocks = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);

        var rule = new VoxelWorldRule
        {
            mapWidth = size,
            mapHeight = size,
            heightMap = 50,
            heightWalls = 50,
            wallTopY = 52,
            size = size,
            bottomBlock = 70,
            greenBlock = 14,
            redBlock = 12,
            seed = 777u
        };

        try
        {
            // Sky chunk above terrain height (y = 16) -> only air.
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = new int3(0, 16, 0),
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocks,
                flags = flags
            }.Run();

            Assert.AreEqual(0, flags[0], "Sky chunk should report hasSolid == 0");
            Assert.AreEqual(1, flags[1], "Sky chunk should report hasAir == 1");

            // Ground chunk (y = 0) -> bottom bedrock at y=0, green at y=1, air at y>=2.
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = new int3(0, 0, 0),
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocks,
                flags = flags
            }.Run();

            Assert.AreEqual(1, flags[0]);
            Assert.AreEqual(70, blocks[(1 * size * size) + (1 * size) + 0]);
            Assert.AreEqual(14, blocks[(1 * size * size) + (1 * size) + 1]);
            Assert.AreEqual(0, blocks[(1 * size * size) + (1 * size) + 2]);
        }
        finally
        {
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocks.Dispose();
            flags.Dispose();
        }
    }

    [Test]
    public void GenerateChunkMeshJob_IsolatedCube_HasValidOutwardNormalsAndTileUVs()
    {
        const int size = 4;
        int paddedSize = size + 2;
        var padded = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        var verts = new NativeList<float3>(Allocator.TempJob);
        var normals = new NativeList<float3>(Allocator.TempJob);
        var tris = new NativeList<int>(Allocator.TempJob);
        var uvs = new NativeList<float2>(Allocator.TempJob);
        var uvTiles = new NativeList<float2>(Allocator.TempJob);
        var colors = new NativeList<Color32>(Allocator.TempJob);

        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        // Single grass block (id=1 has distinct top/side/bottom tiles) at local (1, 1, 1) -> padded (2, 2, 2).
        padded[(2 * paddedSize * paddedSize) + (2 * paddedSize) + 2] = 1;

        try
        {
            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = padded,
                uvLookup = uvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            Assert.AreEqual(24, verts.Length);
            Assert.AreEqual(24, normals.Length);
            Assert.AreEqual(36, tris.Length);
            Assert.AreEqual(24, uvs.Length);
            Assert.AreEqual(24, uvTiles.Length);
            Assert.AreEqual(24, colors.Length);

            // Verify every triangle winds clockwise around its emitted outward normal (Unity LH).
            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                float3 faceNormal = math.cross(v1 - v0, v2 - v0);
                float alignment = math.dot(faceNormal, normals[tris[t]]);
                Assert.Greater(alignment, 0.9f, $"Triangle {t / 3} winding opposes normal {normals[tris[t]]}");
            }

            BlockUVS expected = BlockUVS.GetBlock(1);
            bool sawTop = false, sawSide = false, sawBottom = false;
            for (int i = 0; i < uvs.Length; i++)
            {
                Assert.GreaterOrEqual(uvs[i].x, 0f);
                Assert.LessOrEqual(uvs[i].x, 1f);
                Assert.GreaterOrEqual(uvs[i].y, 0f);
                Assert.LessOrEqual(uvs[i].y, 1f);

                if (normals[i].y > 0.5f)
                {
                    Assert.AreEqual(new float2(expected.TextureX, expected.TextureY), uvTiles[i]);
                    sawTop = true;
                }
                else if (normals[i].y < -0.5f)
                {
                    Assert.AreEqual(new float2(expected.TextureXBottom, expected.TextureYBottom), uvTiles[i]);
                    sawBottom = true;
                }
                else
                {
                    Assert.AreEqual(new float2(expected.TextureXSide, expected.TextureYSide), uvTiles[i]);
                    sawSide = true;
                }
            }

            Assert.IsTrue(sawTop && sawSide && sawBottom);
        }
        finally
        {
            padded.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void GenerateChunkMeshJob_VoxelAOAndDiagonalFlip_PreserveClockwiseWinding()
    {
        const int size = 4;
        int paddedSize = size + 2;
        var padded = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        var verts = new NativeList<float3>(Allocator.TempJob);
        var normals = new NativeList<float3>(Allocator.TempJob);
        var tris = new NativeList<int>(Allocator.TempJob);
        var uvs = new NativeList<float2>(Allocator.TempJob);
        var uvTiles = new NativeList<float2>(Allocator.TempJob);
        var colors = new NativeList<Color32>(Allocator.TempJob);

        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        // Floor block at local (1,1,1) -> padded (2,2,2), plus raised occluders beside corners
        // so ao0 != ao1 and diagonal flip executes cleanly.
        padded[(2 * paddedSize * paddedSize) + (2 * paddedSize) + 2] = 2;
        padded[(3 * paddedSize * paddedSize) + (2 * paddedSize) + 3] = 2;
        padded[(1 * paddedSize * paddedSize) + (3 * paddedSize) + 3] = 2;

        try
        {
            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = padded,
                uvLookup = uvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            bool sawDarkenedVertex = false;
            for (int i = 0; i < colors.Length; i++)
            {
                if (colors[i].r < 200)
                    sawDarkenedVertex = true;
            }
            Assert.IsTrue(sawDarkenedVertex, "Expected concave corner AO to darken nearby vertices");

            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                float alignment = math.dot(math.cross(v1 - v0, v2 - v0), normals[tris[t]]);
                Assert.Greater(alignment, 0.9f, $"AO flipped triangle {t / 3} lost outward winding");
            }
        }
        finally
        {
            padded.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void GenerateChunkMeshJob_GreedyMergesFlatSlab_ReducesQuadsAndScalesUVs()
    {
        const int size = 4;
        int paddedSize = size + 2;
        var padded = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        var verts = new NativeList<float3>(Allocator.TempJob);
        var normals = new NativeList<float3>(Allocator.TempJob);
        var tris = new NativeList<int>(Allocator.TempJob);
        var uvs = new NativeList<float2>(Allocator.TempJob);
        var uvTiles = new NativeList<float2>(Allocator.TempJob);
        var colors = new NativeList<Color32>(Allocator.TempJob);

        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        // Fill an entire 4x1x4 slab at y = 1 (padded y = 2) with identical stone blocks (id = 2).
        for (int x = 0; x < size; x++)
        {
            for (int z = 0; z < size; z++)
            {
                padded[((x + 1) * paddedSize * paddedSize) + ((z + 1) * paddedSize) + 2] = 2;
            }
        }

        try
        {
            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = padded,
                uvLookup = uvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            // 6 faces of the 4x1x4 box = 6 merged quads (vs 48 quads without greedy) = 24 verts, 36 tris.
            Assert.AreEqual(24, verts.Length, "Uniform 4x1x4 slab must merge into 6 greedy quads (24 verts)");
            Assert.AreEqual(36, tris.Length, "Uniform 4x1x4 slab must produce 12 triangles");

            bool saw4x4TopUv = false;
            bool saw4x1SideUv = false;
            for (int i = 0; i < uvs.Length; i++)
            {
                if (normals[i].y > 0.5f && math.abs(uvs[i].x - 4f) < 0.01f && math.abs(uvs[i].y - 4f) < 0.01f)
                    saw4x4TopUv = true;

                if (math.abs(normals[i].y) < 0.5f && math.abs(uvs[i].x - 4f) < 0.01f && math.abs(uvs[i].y - 1f) < 0.01f)
                    saw4x1SideUv = true;
            }
            Assert.IsTrue(saw4x4TopUv, "Top/Bottom greedy face should scale local UV to (4, 4)");
            Assert.IsTrue(saw4x1SideUv, "Side greedy face should scale local UV to (4, 1)");

            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                float alignment = math.dot(math.cross(v1 - v0, v2 - v0), normals[tris[t]]);
                Assert.Greater(alignment, 0.9f, $"Merged greedy triangle {t / 3} lost outward winding");
            }
        }
        finally
        {
            padded.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void GenerateChunkMeshJob_GreedySplitsMixedBlockIdsAndPreservesWallAO()
    {
        const int size = 4;
        int paddedSize = size + 2;
        var padded = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        var verts = new NativeList<float3>(Allocator.TempJob);
        var normals = new NativeList<float3>(Allocator.TempJob);
        var tris = new NativeList<int>(Allocator.TempJob);
        var uvs = new NativeList<float2>(Allocator.TempJob);
        var uvTiles = new NativeList<float2>(Allocator.TempJob);
        var colors = new NativeList<Color32>(Allocator.TempJob);

        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        // Floor 4x1x4 at y=0: back half z in {0,1} is block 2, front half z in {2,3} is block 14.
        // Wall along z=0 at y=1 (padded z=1, y=2) casts uniform wall AO onto row z=1 (top vertices darker near wall).
        for (int x = 0; x < size; x++)
        {
            for (int z = 0; z < size; z++)
            {
                byte id = z < 2 ? (byte)2 : (byte)14;
                padded[((x + 1) * paddedSize * paddedSize) + ((z + 1) * paddedSize) + 1] = id;
            }
            padded[((x + 1) * paddedSize * paddedSize) + (1 * paddedSize) + 2] = 2; // wall along z=0
        }

        try
        {
            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = padded,
                uvLookup = uvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            BlockUVS stoneUv = BlockUVS.GetBlock(2);
            BlockUVS brickUv = BlockUVS.GetBlock(14);
            int topQuadsWithWallAO = 0;
            bool sawStoneTop = false;
            bool sawBrickTop = false;

            // Count distinct quads emitting +Y top faces and confirm IDs remain cleanly separated.
            for (int i = 0; i < verts.Length; i += 4)
            {
                if (normals[i].y > 0.5f)
                {
                    if (uvTiles[i].Equals(new float2(stoneUv.TextureX, stoneUv.TextureY)))
                    {
                        sawStoneTop = true;
                        if (colors[i].r < 240)
                            topQuadsWithWallAO++;
                    }
                    else if (uvTiles[i].Equals(new float2(brickUv.TextureX, brickUv.TextureY)))
                    {
                        sawBrickTop = true;
                    }
                }
            }

            Assert.IsTrue(sawStoneTop && sawBrickTop, "Distinct block IDs must not merge together");
            Assert.GreaterOrEqual(topQuadsWithWallAO, 1, "Floor row beside wall must keep AO shading even after greedy strip merge");

            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                float alignment = math.dot(math.cross(v1 - v0, v2 - v0), normals[tris[t]]);
                Assert.Greater(alignment, 0.9f, $"Triangle {t / 3} has invalid outward winding");
            }
        }
        finally
        {
            padded.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void DropedBlockGenerator_ProducesUV3AndVertexColors()
    {
        try
        {
            var generator = new DropedBlockGenerator();
            Mesh shared1 = generator.GetSharedCenteredMesh(2);
            Mesh shared2 = generator.GetSharedCenteredMesh(2);

            Assert.IsNotNull(shared1);
            Assert.AreSame(shared1, shared2, "Debris meshes should be reused from cache per block ID");
            Assert.AreEqual(24, shared1.vertexCount);
            Assert.AreEqual(36, shared1.triangles.Length);

            var uv0 = new List<Vector2>();
            var uv3 = new List<Vector2>();
            shared1.GetUVs(0, uv0);
            shared1.GetUVs(3, uv3);

            Assert.AreEqual(24, uv0.Count);
            Assert.AreEqual(24, uv3.Count);
            Assert.AreEqual(24, shared1.colors32.Length);

            BlockUVS expected = BlockUVS.GetBlock(2);
            Assert.AreEqual(new Vector2(expected.TextureXSide, expected.TextureYSide), uv3[0]);
        }
        finally
        {
            DropedBlockGenerator.ClearMeshCache();
        }
    }

    [Test]
    public void GenerateChunkMeshJob_Full16x16x16Terrain_BakesPhysicsColliderCleanly()
    {
        const int size = 16;
        int paddedSize = size + 2;
        var pixels = new NativeArray<Color32>(size * size, Allocator.TempJob);
        for (int z = 0; z < size; z++)
        {
            for (int x = 0; x < size; x++)
            {
                // Stepped terrain height with green/red zones + flat plateau.
                byte heightByte = (x < 8 && z < 8) ? (byte)60 : (byte)110;
                pixels[(z * size) + x] = x == 12
                    ? new Color32(220, 40, 40, 255)
                    : new Color32(heightByte, heightByte, heightByte, 255);
            }
        }

        var columns = new NativeArray<MapColumnData>(size * size, Allocator.TempJob);
        var mainIds = new NativeArray<byte>(new byte[] { 2 }, Allocator.TempJob);
        var blueIds = new NativeArray<byte>(new byte[] { 51 }, Allocator.TempJob);
        var blocks = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var padded = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        var verts = new NativeList<float3>(2048, Allocator.TempJob);
        var normals = new NativeList<float3>(2048, Allocator.TempJob);
        var tris = new NativeList<int>(3072, Allocator.TempJob);
        var uvs = new NativeList<float2>(2048, Allocator.TempJob);
        var uvTiles = new NativeList<float2>(2048, Allocator.TempJob);
        var colors = new NativeList<Color32>(2048, Allocator.TempJob);

        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        var rule = new VoxelWorldRule
        {
            mapWidth = size,
            mapHeight = size,
            heightMap = 50,
            heightWalls = 50,
            wallTopY = 64,
            size = size,
            bottomBlock = 70,
            greenBlock = 14,
            redBlock = 12,
            seed = 42u
        };

        Mesh mesh = new Mesh();
        var go = new GameObject("ColliderStressTest");
        var mc = go.AddComponent<MeshCollider>();

        try
        {
            new PrepareMapColumnsJob
            {
                mapPixels = pixels,
                heightMap = rule.heightMap,
                columns = columns
            }.Schedule(pixels.Length, 32).Complete();

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = int3.zero,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocks,
                flags = flags
            }.Run();

            Assert.AreEqual(1, flags[0]);
            VoxelMeshUtility.FillPaddedBlocks(
                blocks,
                int3.zero,
                size,
                new Dictionary<Vector3, Chunck>(),
                in rule,
                in columns,
                in mainIds,
                in blueIds,
                padded);

            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = padded,
                uvLookup = uvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            Assert.Greater(verts.Length, 0);
            Assert.Less(verts.Length, 400, "Greedy Mesher should heavily compress uniform 16x16x16 plateaus and borders");

            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                float3 cross = math.cross(v1 - v0, v2 - v0);
                Assert.Greater(math.lengthsq(cross), 0.25f, "No degenerate triangles permitted");
                Assert.Greater(math.dot(cross, normals[tris[t]]), 0.5f, "Triangle winding must match outward normal");
            }

            Assert.IsTrue(VoxelMeshUtility.UploadToMesh(mesh, verts, normals, tris, uvs, uvTiles, colors));
            Physics.BakeMesh(mesh.GetInstanceID(), false);
            mc.sharedMesh = mesh;
            Assert.Greater(mc.bounds.size.sqrMagnitude, 1f);
        }
        finally
        {
            Object.DestroyImmediate(go);
            Object.DestroyImmediate(mesh);
            pixels.Dispose();
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocks.Dispose();
            flags.Dispose();
            padded.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void ChunkMeshQueue_FlushImmediate_ClearsPendingQueuedDuplicate()
    {
        const int size = 4;
        var owner = new TestQueueOwner(size);
        var queue = new ChunkMeshQueue(owner);

        var go = new GameObject("ChunkFlush");
        var chunk = go.AddComponent<Chunck>();
        chunk.size = size;
        chunk.key = new Vector3Int(0, 0, 0);
        chunk.renderer = go.AddComponent<MeshRenderer>();
        chunk.meshFilter = go.AddComponent<MeshFilter>();
        chunk.collider = go.AddComponent<MeshCollider>();
        chunk.blocks = new NativeArray<byte>(size * size * size, Allocator.Persistent);
        chunk.SetBlock(1, 1, 1, 2);
        owner.Chunks[Vector3.zero] = chunk;

        try
        {
            queue.QueueMesh(int3.zero);
            Assert.IsTrue(queue.HasPendingWork);

            queue.FlushImmediate(chunk);
            Assert.IsFalse(queue.HasPendingWork, "FlushImmediate should drop redundant queued work for the same chunk");
            Assert.IsFalse(queue.MeshPack(), "No duplicate pack should remain after FlushImmediate");
        }
        finally
        {
            queue.Dispose();
            chunk.ReleaseResources(immediate: true);
            Object.DestroyImmediate(go);
            owner.Dispose();
        }
    }

    [Test]
    public void WorldGeneratorInit_DestroySphere_ProtectsBedrockAndArenaWalls()
    {
        const int size = 8;
        var tex = new Texture2D(16, 16, TextureFormat.RGBA32, false);
        var texPixels = new Color32[16 * 16];
        for (int i = 0; i < texPixels.Length; i++)
            texPixels[i] = new Color32(180, 180, 180, 255);
        tex.SetPixels32(texPixels);
        tex.Apply();

        var prefabGo = new GameObject("ChunkPrefab");
        var prefabChunk = prefabGo.AddComponent<Chunck>();
        prefabChunk.renderer = prefabGo.AddComponent<MeshRenderer>();
        prefabChunk.meshFilter = prefabGo.AddComponent<MeshFilter>();
        prefabChunk.collider = prefabGo.AddComponent<MeshCollider>();

        var genGo = new GameObject("WorldGenTest");
        var gen = genGo.AddComponent<WorldGeneratorInit>();
        gen.chunkCount = 2; // size = 16 / 2 = 8
        gen.heightMap = 20;
        gen.heightWalls = 20;
        gen.chunckPrefab = prefabChunk;
        gen.maps = new[]
        {
            new WorldGeneratorInit.MapData
            {
                name = "Test",
                map = tex,
                blockSet = new WorldGeneratorInit.BlockIdSet
                {
                    bottom = BlockID.BADROCK,
                    mainIDs = new[] { BlockID.STONE },
                    redPixel = BlockID.IRON,
                    greenPixel = BlockID.STONE_BRICK_1,
                    bluePixelBlocks = new[] { BlockID.SNOW }
                }
            }
        };

        try
        {
            WorldGeneratorInit.Inst = gen;
            gen.Init();

            // Force creation of interior chunk (0,0,0) and outer wall chunk (-1,0,0).
            Chunck interior = gen.GetChunckFast(new Vector3(0f, 0f, 0f));
            Chunck wall = gen.GetChunckFast(new Vector3(-size, 0f, 0f));
            Assert.IsNotNull(interior);
            Assert.IsNotNull(wall);

            byte bedrockBefore = interior.GetBlock(0, 0, 0);
            byte wallBefore = wall.GetBlock(size - 1, 2, 0);
            Assert.AreEqual((byte)BlockID.BADROCK, bedrockBefore);
            Assert.AreNotEqual(0, wallBefore);

            // Explosion right on the arena corner x=0, y=1, z=0 with radius 2.
            var destroyed = new List<DestructedBlockData>();
            gen.DestroySphere(new Vector3(0f, 1f, 0f), 2, destroyed, rebuildImmediate: true);

            Assert.Greater(destroyed.Count, 0, "Expected interior terrain blocks above y=0 to break");
            Assert.AreEqual(0, interior.GetBlock(1, 1, 0), "Interior block inside explosion radius should be destroyed");
            Assert.AreEqual((byte)BlockID.BADROCK, interior.GetBlock(0, 0, 0), "Bedrock at y=0 must remain indestructible");
            Assert.AreEqual(wallBefore, wall.GetBlock(size - 1, 2, 0), "Outer arena wall beyond x < 0 must remain indestructible");
        }
        finally
        {
            gen.Shutdown();
            Object.DestroyImmediate(genGo);
            Object.DestroyImmediate(prefabGo);
            Object.DestroyImmediate(tex);
        }
    }

    [Test]
    public void ChunkMeshQueue_ReusesMeshAndUpdatesAcrossNeighborSeam()
    {
        const int size = 4;
        var owner = new TestQueueOwner(size);
        var queue = new ChunkMeshQueue(owner);

        var goA = new GameObject("ChunkA");
        var chunkA = goA.AddComponent<Chunck>();
        chunkA.size = size;
        chunkA.key = new Vector3Int(0, 0, 0);
        chunkA.pos = Vector3.zero;
        chunkA.renderer = goA.AddComponent<MeshRenderer>();
        chunkA.meshFilter = goA.AddComponent<MeshFilter>();
        chunkA.collider = goA.AddComponent<MeshCollider>();
        chunkA.blocks = new NativeArray<byte>(size * size * size, Allocator.Persistent);

        var goB = new GameObject("ChunkB");
        var chunkB = goB.AddComponent<Chunck>();
        chunkB.size = size;
        chunkB.key = new Vector3Int(1, 0, 0);
        chunkB.pos = new Vector3(size, 0f, 0f);
        chunkB.renderer = goB.AddComponent<MeshRenderer>();
        chunkB.meshFilter = goB.AddComponent<MeshFilter>();
        chunkB.collider = goB.AddComponent<MeshCollider>();
        chunkB.blocks = new NativeArray<byte>(size * size * size, Allocator.Persistent);

        try
        {
            owner.Chunks[new Vector3(0, 0, 0)] = chunkA;
            owner.Chunks[new Vector3(1, 0, 0)] = chunkB;

            // Touching blocks across X border: chunkA(3,1,1) touches chunkB(0,1,1).
            chunkA.SetBlock(3, 1, 1, 2);
            chunkB.SetBlock(0, 1, 1, 2);

            queue.FlushImmediate(chunkA);
            Mesh initialMeshA = chunkA.mesh;
            Assert.IsNotNull(initialMeshA);
            int initialTrisA = initialMeshA.triangles.Length / 3;
            Assert.AreEqual(10, initialTrisA, "Shared border face should be culled (5 visible faces = 10 tris)");

            // Carve block in chunkB -> queues both chunkB and neighbor chunkA.
            chunkB.SetBlock(0, 1, 1, 0);
            queue.QueueBlockEdit(new int3(1, 0, 0), 0, 1, 1, size);

            Assert.IsTrue(queue.HasPendingWork);
            queue.FlushImmediate(chunkA);

            Assert.AreSame(initialMeshA, chunkA.mesh, "Chunk mesh instance must be reused in-place without leaking");
            Assert.AreEqual(12, chunkA.mesh.triangles.Length / 3, "Exposed border face must now appear (6 faces = 12 tris)");
        }
        finally
        {
            queue.Dispose();
            if (chunkA != null) chunkA.ReleaseResources(immediate: true);
            if (chunkB != null) chunkB.ReleaseResources(immediate: true);
            Object.DestroyImmediate(goA);
            Object.DestroyImmediate(goB);
            owner.Dispose();
        }
    }

    [Test]
    public void FrameBudget_RoutinePack_StepsUntilCompletion()
    {
        int stepCount = 0;
        IEnumerator Routine()
        {
            stepCount++;
            yield return null;
            stepCount++;
            yield return FrameBudget.Waiting;
            stepCount++;
        }

        IEnumerator r = Routine();
        Assert.IsTrue(FrameBudget.RoutinePack(ref r));
        Assert.AreEqual(1, stepCount);

        Assert.IsFalse(FrameBudget.RoutinePack(ref r), "Yielding Waiting should report no active work");
        Assert.AreEqual(2, stepCount);

        Assert.IsTrue(FrameBudget.RoutinePack(ref r), "Final completion step should report work done");
        Assert.AreEqual(3, stepCount);
        Assert.IsNull(r);
        Assert.IsFalse(FrameBudget.RoutinePack(ref r));
    }

    [Test]
    public void FrameBudget_InstallAndUninstall_RestoresPlayerLoopCleanly()
    {
        var initialLoop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
        int CountSubsystems(UnityEngine.LowLevel.PlayerLoopSystem loop)
        {
            int count = 0;
            if (loop.subSystemList != null)
            {
                foreach (var phase in loop.subSystemList)
                {
                    if (phase.subSystemList != null)
                        count += phase.subSystemList.Length;
                }
            }
            return count;
        }

        int before = CountSubsystems(initialLoop);
        FrameBudget.Install(
            new[] { new FrameWork("TestPriority", () => false) },
            new[] { new FrameWork("TestOther", () => false) });

        int installed = CountSubsystems(UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop());
        Assert.AreEqual(before + 5, installed, "FrameBudget.Install should register exactly 5 PlayerLoop hooks");

        FrameBudget.Uninstall();
        int after = CountSubsystems(UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop());
        Assert.AreEqual(before, after, "FrameBudget.Uninstall should remove all hooks cleanly");
    }

    // One second of frames whose own length, without deferred work, is gameMs.
    static void RunBudgetSecond(double gameMs)
    {
        var update = typeof(FrameBudget).GetMethod("UpdateTarget",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        for (int i = 0; i < 51; i++)
            update.Invoke(null, new object[] { gameMs, .02f });
    }

    [Test]
    public void FrameBudget_AcceptsThirtyFpsOnlyAfterQualityHasNothingLeftToDrop()
    {
        FrameBudget.Install(null, null);
        try
        {
            Assert.AreEqual(FrameBudget.FastTargetMs, FrameBudget.TargetMs);

            FrameBudget.QualityMayDrop = true;
            RunBudgetSecond(25);
            Assert.AreEqual(FrameBudget.FastTargetMs, FrameBudget.TargetMs, "Quality goes down first");

            FrameBudget.QualityMayDrop = false;
            RunBudgetSecond(25);
            Assert.AreEqual(FrameBudget.SlowTargetMs, FrameBudget.TargetMs);
            RunBudgetSecond(15);
            Assert.AreEqual(FrameBudget.SlowTargetMs, FrameBudget.TargetMs, "Between the thresholds the target must not flap");
            RunBudgetSecond(8);
            Assert.AreEqual(FrameBudget.FastTargetMs, FrameBudget.TargetMs);

            var update = typeof(FrameBudget).GetMethod("UpdateTarget",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            update.Invoke(null, new object[] { 900.0, .02f });
            RunBudgetSecond(8);
            Assert.AreEqual(FrameBudget.FastTargetMs, FrameBudget.TargetMs, "One hitch must not change the target");

            FrameBudget.Loading = true;
            RunBudgetSecond(8);
            Assert.AreEqual(FrameBudget.LoadingTargetMs, FrameBudget.TargetMs);
            FrameBudget.Loading = false;
            RunBudgetSecond(8);
            Assert.AreEqual(FrameBudget.FastTargetMs, FrameBudget.TargetMs);
        }
        finally
        {
            FrameBudget.Uninstall();
        }
    }

    // frame, main thread, deferred part of it, vsync, expected game frame
    [TestCase(16.7, 14, 9, true, 16.7, TestName = "GameFrame_FilledWithinSixtyFps_IsUnchanged")]
    [TestCase(33.3, 30, 18, true, 16.667, TestName = "GameFrame_StretchedByDeferredWork_CountsAsSixtyFps")]
    [TestCase(33.3, 30, 10, true, 33.3, TestName = "GameFrame_SlowWithoutDeferredWork_StaysSlow")]
    [TestCase(30, 30, 10, false, 20, TestName = "GameFrame_WithoutVsync_DropsOnlyDeferredTime")]
    [TestCase(33.3, 10, 2, true, 33.3, TestName = "GameFrame_LimitedByGpu_StaysSlow")]
    [TestCase(50, 28, 18, true, 50, TestName = "GameFrame_LimitedByGpuWhileFilled_StaysSlow")]
    public void FrameBudget_GameFrameExcludesOnlyDeferredStretch(double frame, double main, double deferred, bool vsync, double expected)
    {
        Assert.AreEqual(expected, FrameBudget.GameFrameMs(frame, main, deferred, vsync), .01);
    }

    [Test]
    public void VoxelAtlasShader_AndMapMaterial_CompileWithoutErrors()
    {
        var shader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Art/Shaders/VoxelAtlasSimpleLit.shader");
        Assert.IsNotNull(shader, "VoxelAtlasSimpleLit.shader missing");
        Assert.IsFalse(UnityEditor.ShaderUtil.ShaderHasError(shader), "VoxelAtlasSimpleLit.shader has compile errors");
        Assert.IsTrue(shader.isSupported, "VoxelAtlasSimpleLit.shader is not supported");

        var mat = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Materials/Map.mat");
        Assert.IsNotNull(mat, "Map.mat missing");
        Assert.AreSame(shader, mat.shader, "Map.mat should reference VoxelAtlasSimpleLit.shader");
        Assert.IsNotNull(mat.GetTexture("_BaseMap"), "Map.mat should preserve Tiles.psd _BaseMap");
    }

    [Test]
    public void VoxelBlockSampler_PickRandomId_HasNoPeriodicStripes()
    {
        const int grid = 16;
        var columns = new NativeArray<MapColumnData>(grid * grid, Allocator.TempJob);
        for (int i = 0; i < columns.Length; i++)
            columns[i] = new MapColumnData { solidHeight = 30f, blockKind = 0 };

        var mainIds = new NativeArray<byte>(new byte[] { 10, 20, 30, 40 }, Allocator.TempJob);
        var blueIds = new NativeArray<byte>(new byte[] { 51 }, Allocator.TempJob);

        var rule = new VoxelWorldRule
        {
            mapWidth = grid,
            mapHeight = grid,
            heightMap = 50,
            heightWalls = 50,
            wallTopY = 64,
            size = grid,
            bottomBlock = 70,
            greenBlock = 14,
            redBlock = 12,
            seed = 0x9E3779B9u
        };

        try
        {
            int diagonalMatches = 0;
            int totalChecked = 0;
            var counts = new int[4];

            for (int x = 0; x < grid - 1; x++)
            {
                for (int z = 0; z < grid - 1; z++)
                {
                    byte b = VoxelBlockSampler.SampleProceduralBlock(x, 10, z, in rule, in columns, in mainIds, in blueIds);
                    byte diag = VoxelBlockSampler.SampleProceduralBlock(x + 1, 10, z + 1, in rule, in columns, in mainIds, in blueIds);
                    if (b == diag)
                        diagonalMatches++;
                    totalChecked++;

                    int slot = (b / 10) - 1;
                    Assert.IsTrue(slot >= 0 && slot < 4);
                    counts[slot]++;
                }
            }

            // Old linear math.hash matched ~0 or ~100% along fixed diagonals depending on slope;
            // proper 4-bucket hash stays near 25% diagonal matches and hits every ID cleanly.
            float diagRatio = (float)diagonalMatches / totalChecked;
            Assert.Greater(diagRatio, 0.08f, "Hash distribution collapsed into periodic non-matching diagonals");
            Assert.Less(diagRatio, 0.50f, "Hash distribution formed periodic diagonal stripes");

            for (int i = 0; i < counts.Length; i++)
                Assert.Greater(counts[i], 20, $"Block slot {i} underrepresented");
        }
        finally
        {
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
        }
    }

    static void AllocateDesertConfrontationData(
        out NativeArray<MapColumnData> columns,
        out NativeArray<byte> mainIds,
        out NativeArray<byte> blueIds,
        out VoxelWorldRule rule)
    {
        AllocateProceduralMapData(MapTerrainStyle.DesertCanyonConfrontation, out columns, out mainIds, out blueIds, out rule);
    }

    static void AllocateProceduralMapData(
        MapTerrainStyle style,
        out NativeArray<MapColumnData> columns,
        out NativeArray<byte> mainIds,
        out NativeArray<byte> blueIds,
        out VoxelWorldRule rule)
    {
        const int width = 512;
        const int height = 512;
        const int heightMap = 50;
        const uint seed = 0x51C49A2Du;

        columns = new NativeArray<MapColumnData>(width * height, Allocator.TempJob);
        mainIds = new NativeArray<byte>(new byte[] { (byte)BlockID.SAND_1, (byte)BlockID.SAND_1, (byte)BlockID.DESERT_2 }, Allocator.TempJob);
        blueIds = new NativeArray<byte>(new byte[] { 3 }, Allocator.TempJob);

        if (style == MapTerrainStyle.DesertCanyonConfrontation)
        {
            new PrepareDesertConfrontationColumnsJob
            {
                mapWidth = width,
                mapHeight = height,
                heightMap = heightMap,
                seed = seed,
                columns = columns
            }.Schedule(width * height, 64).Complete();
        }
        else if (style == MapTerrainStyle.NoVariantsGorge)
        {
            new PrepareNoVariantsGorgeColumnsJob
            {
                mapWidth = width,
                mapHeight = height,
                heightMap = heightMap,
                seed = seed,
                columns = columns
            }.Schedule(width * height, 64).Complete();
        }
        else if (style == MapTerrainStyle.RedRockCanyon)
        {
            new PrepareRedRockCanyonColumnsJob
            {
                mapWidth = width,
                mapHeight = height,
                heightMap = heightMap,
                seed = seed,
                columns = columns
            }.Schedule(width * height, 64).Complete();
        }
        else if (style == MapTerrainStyle.MiniPylons)
        {
            new PrepareMiniPylonsColumnsJob
            {
                mapWidth = width,
                mapHeight = height,
                heightMap = heightMap,
                seed = seed,
                columns = columns
            }.Schedule(width * height, 64).Complete();
        }
        else if (style == MapTerrainStyle.ColdGlacier)
        {
            Texture2D coldMap = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Art/Map.psd");
            Assert.IsNotNull(coldMap, "Assets/Art/Map.psd must exist for ColdGlacier test generation.");
            using var rawPixels = new NativeArray<Color32>(coldMap.GetPixels32(), Allocator.TempJob);
            new PrepareColdGlacierColumnsJob
            {
                mapPixels = rawPixels,
                mapWidth = width,
                mapHeight = height,
                heightMap = heightMap,
                seed = seed,
                columns = columns
            }.Schedule(width * height, 64).Complete();
        }

        rule = new VoxelWorldRule
        {
            mapWidth = width,
            mapHeight = height,
            heightMap = heightMap,
            heightWalls = 50,
            wallTopY = 50,
            size = 16,
            bottomBlock = (byte)BlockID.BADROCK,
            greenBlock = (byte)BlockID.STONE_BRICK_1,
            redBlock = (byte)BlockID.IRON,
            terrainStyle = (byte)style,
            seed = seed
        };
    }

    static int FindTopSolidY(
        int x,
        int z,
        int maxY,
        in VoxelWorldRule rule,
        in NativeArray<MapColumnData> columns,
        in NativeArray<byte> mainIds,
        in NativeArray<byte> blueIds)
    {
        for (int y = maxY; y >= 0; y--)
        {
            if (VoxelBlockSampler.SampleProceduralBlock(x, y, z, in rule, in columns, in mainIds, in blueIds) != 0)
                return y;
        }
        return -1;
    }

    [Test]
    public void DesertConfrontationTerrain_KeepsSpawnPadsFlatAndGatesPassable()
    {
        AllocateDesertConfrontationData(out var columns, out var mainIds, out var blueIds, out var rule);

        try
        {
            // 1. Both spawn drop pads (250, 59) and (250, 460) must be flat y=16 with clear headroom inside drop radius R=18.
            int[] spawnZs = { 59, 460 };
            for (int s = 0; s < spawnZs.Length; s++)
            {
                int sz = spawnZs[s];
                for (int d = -16; d <= 16; d += 4)
                {
                    int topA = FindTopSolidY(DesertConfrontationTerrain.ArenaCenterX + d, sz, 45, in rule, in columns, in mainIds, in blueIds);
                    int topB = FindTopSolidY(DesertConfrontationTerrain.ArenaCenterX, sz + d, 45, in rule, in columns, in mainIds, in blueIds);
                    Assert.AreEqual(DesertConfrontationTerrain.BaseArenaY, topA, $"Spawn X+{d} at Z={sz} should be flat floor");
                    Assert.AreEqual(DesertConfrontationTerrain.BaseArenaY, topB, $"Spawn Z+{d} at Z={sz} should be flat floor");
                }
            }

            // 2. Central Citadel: all 4 wide gates (including 12-unit PathGrid lanes) must allow unobstructed movement under an intact roof deck.
            (int x, int z)[] gates =
            {
                (250, 230), // North gate center
                (252, 230), // North gate PathGrid x=252 lane
                (250, 288), // South gate center
                (252, 288), // South gate PathGrid x=252 lane
                (217, 259), // West gate center
                (217, 252), // West gate PathGrid z=252 lane
                (217, 264), // West gate PathGrid z=264 lane
                (283, 259), // East gate center
                (283, 252), // East gate PathGrid z=252 lane
                (283, 264)  // East gate PathGrid z=264 lane
            };
            for (int g = 0; g < gates.Length; g++)
            {
                int gx = gates[g].x;
                int gz = gates[g].z;
                Assert.AreNotEqual(0, VoxelBlockSampler.SampleProceduralBlock(gx, 16, gz, in rule, in columns, in mainIds, in blueIds),
                    $"Citadel gate ({gx},{gz}) floor must be solid");

                for (int y = 17; y <= 25; y++)
                {
                    Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(gx, y, gz, in rule, in columns, in mainIds, in blueIds),
                        $"Citadel gate ({gx},{gz}) blocked at y={y}");
                }

                byte roof27 = VoxelBlockSampler.SampleProceduralBlock(gx, 27, gz, in rule, in columns, in mainIds, in blueIds);
                byte roof28 = VoxelBlockSampler.SampleProceduralBlock(gx, 28, gz, in rule, in columns, in mainIds, in blueIds);
                Assert.IsTrue(roof27 != 0 && roof28 != 0, $"Citadel gate ({gx},{gz}) missing overhead roof at y=27..28");
            }

            // 3. Forward outposts on both sides (symZ = 131 -> Z = 131 & 387): open archway underneath overhead timber bridge.
            int[] outpostZs = { 131, 387 };
            for (int o = 0; o < outpostZs.Length; o++)
            {
                int oz = outpostZs[o];
                for (int y = 17; y <= 25; y++)
                {
                    Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(250, y, oz, in rule, in columns, in mainIds, in blueIds),
                        $"Outpost arch at Z={oz} blocked at y={y}");
                }
                Assert.AreNotEqual(0, VoxelBlockSampler.SampleProceduralBlock(250, 26, oz, in rule, in columns, in mainIds, in blueIds),
                    $"Outpost arch Z={oz} missing bridge deck at y=26");
                Assert.AreNotEqual(0, VoxelBlockSampler.SampleProceduralBlock(250, 27, oz, in rule, in columns, in mainIds, in blueIds),
                    $"Outpost arch Z={oz} missing bridge deck at y=27");
            }

            // 4. West ramp (X=175..215, Z=237) and East mirror ramp (X=325..285, Z=281) reach Citadel roof at y=28 with clear entry cutouts.
            int prevWestTop = DesertConfrontationTerrain.BaseArenaY;
            for (int x = 175; x <= 219; x++)
            {
                int topY = FindTopSolidY(x, 237, 36, in rule, in columns, in mainIds, in blueIds);
                Assert.GreaterOrEqual(topY, prevWestTop, $"West ramp/roof should climb monotonically at x={x}");
                Assert.LessOrEqual(topY - prevWestTop, 1, $"West ramp step too steep at x={x}");
                prevWestTop = topY;
            }
            Assert.AreEqual(28, prevWestTop, "West ramp entry must align seamlessly with Citadel roof at y=28");

            int prevEastTop = DesertConfrontationTerrain.BaseArenaY;
            for (int x = 325; x >= 281; x--)
            {
                int topY = FindTopSolidY(x, 281, 36, in rule, in columns, in mainIds, in blueIds);
                Assert.GreaterOrEqual(topY, prevEastTop, $"East ramp/roof should climb monotonically at x={x}");
                Assert.LessOrEqual(topY - prevEastTop, 1, $"East ramp step too steep at x={x}");
                prevEastTop = topY;
            }
            Assert.AreEqual(28, prevEastTop, "East ramp entry must align seamlessly with Citadel roof at y=28");
        }
        finally
        {
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
        }
    }

    [Test]
    public void DesertConfrontationTerrain_UndergroundGeologyAndSeamMeshAreValid()
    {
        AllocateDesertConfrontationData(out var columns, out var mainIds, out var blueIds, out var rule);

        const int size = 16;
        int paddedSize = size + 2;
        var blocksA = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var blocksB = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var paddedWithNeighbor = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var paddedProcedural = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        var verts = new NativeList<float3>(Allocator.TempJob);
        var normals = new NativeList<float3>(Allocator.TempJob);
        var tris = new NativeList<int>(Allocator.TempJob);
        var uvs = new NativeList<float2>(Allocator.TempJob);
        var uvTiles = new NativeList<float2>(Allocator.TempJob);
        var colors = new NativeList<Color32>(Allocator.TempJob);

        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        var goA = new GameObject("ConfrontationSeamChunkA");
        var chunkA = goA.AddComponent<Chunck>();
        chunkA.size = size;
        chunkA.key = new Vector3Int(13, 1, 14); // X=208..223, Y=16..31, Z=224..239 (bisects Citadel wall/roof + West ramp)
        chunkA.blocks = blocksA;

        var goB = new GameObject("ConfrontationSeamChunkB");
        var chunkB = goB.AddComponent<Chunck>();
        chunkB.size = size;
        chunkB.key = new Vector3Int(14, 1, 14); // X=224..239, Y=16..31, Z=224..239
        chunkB.blocks = blocksB;

        try
        {
            // 1. Check layered underground geology and ore veins.
            bool sawSaltpeter = false;
            bool sawCoal = false;
            bool sawSubsurfaceDesert = false;
            bool sawStone = false;

            Assert.AreEqual((byte)BlockID.BADROCK, VoxelBlockSampler.SampleProceduralBlock(250, 0, 210, in rule, in columns, in mainIds, in blueIds));

            for (int x = 230; x < 270; x++)
            {
                for (int z = 195; z < 235; z++)
                {
                    int colGroundY = (int)math.floor(columns[(z * rule.mapWidth) + x].solidHeight);
                    for (int y = 2; y <= colGroundY; y++)
                    {
                        byte b = VoxelBlockSampler.SampleProceduralBlock(x, y, z, in rule, in columns, in mainIds, in blueIds);
                        Assert.AreNotEqual(0, b, $"Underground ({x},{y},{z}) [groundY={colGroundY}] must be solid");
                        if (b == (byte)BLOCKS.SALTPETER) sawSaltpeter = true;
                        else if (b == (byte)BLOCKS.ORE_COAL) sawCoal = true;
                        else if (b == (byte)BlockID.DESERT_1 || b == (byte)BlockID.DESERT_DIRT_1) sawSubsurfaceDesert = true;
                        else if (b == (byte)BlockID.STONE) sawStone = true;
                    }
                }
            }

            Assert.IsTrue(sawSubsurfaceDesert, "Expected subsurface sandstone/clay layer below topsoil");
            Assert.IsTrue(sawStone, "Expected deep stone stratum below subsurface clay");
            Assert.IsTrue(sawCoal, "Expected coal veins in deep stone stratum");
            Assert.IsTrue(sawSaltpeter, "Expected rare glowing saltpeter veins in deep stratum");

            // 2. Generate two adjacent chunks across X=223|224 and prove zero cross-chunk padding drift.
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = new int3(chunkA.key.x * size, chunkA.key.y * size, chunkA.key.z * size),
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksA,
                flags = flags
            }.Run();
            Assert.AreEqual(1, flags[0], "Citadel seam chunk A should contain solid blocks");

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = new int3(chunkB.key.x * size, chunkB.key.y * size, chunkB.key.z * size),
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksB,
                flags = flags
            }.Run();

            var lookupBoth = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(chunkA.key.x, chunkA.key.y, chunkA.key.z), chunkA },
                { new Vector3(chunkB.key.x, chunkB.key.y, chunkB.key.z), chunkB }
            };
            var lookupAOnly = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(chunkA.key.x, chunkA.key.y, chunkA.key.z), chunkA }
            };

            VoxelMeshUtility.FillPaddedBlocks(
                blocksA, new int3(chunkA.key.x, chunkA.key.y, chunkA.key.z), size,
                lookupBoth, in rule, in columns, in mainIds, in blueIds, paddedWithNeighbor);

            VoxelMeshUtility.FillPaddedBlocks(
                blocksA, new int3(chunkA.key.x, chunkA.key.y, chunkA.key.z), size,
                lookupAOnly, in rule, in columns, in mainIds, in blueIds, paddedProcedural);

            for (int i = 0; i < paddedWithNeighbor.Length; i++)
                Assert.AreEqual(paddedWithNeighbor[i], paddedProcedural[i], $"Chunk padding mismatch at index {i} across seam");

            // 3. Build Greedy Mesh on the Citadel chunk seam and verify valid non-degenerate triangles & normals.
            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = paddedWithNeighbor,
                uvLookup = uvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            Assert.Greater(verts.Length, 0);
            Assert.Greater(tris.Length, 0);
            Assert.AreEqual(0, tris.Length % 3);

            for (int i = 0; i < normals.Length; i++)
                Assert.AreEqual(1f, math.length(normals[i]), 0.001f);

            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                float3 cross = math.cross(v1 - v0, v2 - v0);
                Assert.Greater(math.lengthsq(cross), 0.0001f, $"Degenerate triangle at index {t}");
            }
        }
        finally
        {
            Object.DestroyImmediate(goA);
            Object.DestroyImmediate(goB);
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocksA.Dispose();
            blocksB.Dispose();
            flags.Dispose();
            paddedWithNeighbor.Dispose();
            paddedProcedural.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void ConfrontationAtmosphere_AppliesAndRestoresCleanly()
    {
        bool initialFog = RenderSettings.fog;
        FogMode initialFogMode = RenderSettings.fogMode;
        Color initialFogColor = RenderSettings.fogColor;
        AmbientMode initialAmbientMode = RenderSettings.ambientMode;
        Color initialSky = RenderSettings.ambientSkyColor;
        Material initialSkybox = RenderSettings.skybox;

        var atmosphere = new ConfrontationAtmosphere();
        try
        {
            atmosphere.ApplyDesertCanyon(null);

            Assert.IsTrue(RenderSettings.fog);
            Assert.AreEqual(FogMode.Linear, RenderSettings.fogMode);
            Assert.AreEqual(AmbientMode.Trilight, RenderSettings.ambientMode);

            var volGo = GameObject.Find("ConfrontationAtmosphereVolume");
            Assert.IsNotNull(volGo, "Runtime URP Volume GameObject should exist after ApplyDesertCanyon");

            var volume = volGo.GetComponent<Volume>();
            Assert.IsNotNull(volume);
            Assert.IsTrue(volume.isGlobal);
            Assert.IsNotNull(volume.sharedProfile);

            Assert.IsTrue(volume.sharedProfile.TryGet<Tonemapping>(out var tonemapping));
            Assert.AreEqual(TonemappingMode.ACES, tonemapping.mode.value);
            Assert.IsTrue(volume.sharedProfile.TryGet<Bloom>(out _));
            Assert.IsTrue(volume.sharedProfile.TryGet<ColorAdjustments>(out _));
            Assert.IsTrue(volume.sharedProfile.TryGet<WhiteBalance>(out var whiteBalance));
            Assert.AreEqual(6f, whiteBalance.temperature.value, 0.01f);
            Assert.IsTrue(volume.sharedProfile.TryGet<SplitToning>(out _));
            Assert.IsTrue(volume.sharedProfile.TryGet<Vignette>(out _));

            Assert.IsNotNull(RenderSettings.skybox);
            Assert.AreEqual("Legacy/Procedural Biome Sky", RenderSettings.skybox.shader.name);
            Assert.AreNotSame(initialSkybox, RenderSettings.skybox, "Runtime skybox instance should avoid mutating shared scene material");
            Assert.AreEqual(0.0f, RenderSettings.skybox.GetFloat("_CloudCoverage"), 0.001f);
            Assert.AreEqual(0.0f, RenderSettings.skybox.GetFloat("_StarIntensity"), 0.001f);
        }
        finally
        {
            atmosphere.Restore();
            atmosphere.Restore(); // Must be idempotent
        }

        Assert.AreEqual(initialFog, RenderSettings.fog);
        Assert.AreEqual(initialFogMode, RenderSettings.fogMode);
        Assert.AreEqual(initialFogColor, RenderSettings.fogColor);
        Assert.AreEqual(initialAmbientMode, RenderSettings.ambientMode);
        Assert.AreEqual(initialSky, RenderSettings.ambientSkyColor);
        Assert.AreSame(initialSkybox, RenderSettings.skybox);
        Assert.IsNull(GameObject.Find("ConfrontationAtmosphereVolume"), "Runtime Volume GameObject must be destroyed on Restore");
    }

    [Test]
    public void NoVariantsGorgeTerrain_SpawnsClearCatacombsAndBridgesPassable()
    {
        AllocateProceduralMapData(MapTerrainStyle.NoVariantsGorge, out var columns, out var mainIds, out var blueIds, out var rule);

        try
        {
            // 1. Both spawn drop bays (250, 59) & (250, 460) must be flat y=6 with unobstructed open sky above.
            int[] spawnZs = { 59, 460 };
            for (int s = 0; s < spawnZs.Length; s++)
            {
                int sz = spawnZs[s];
                for (int d = -16; d <= 16; d += 4)
                {
                    int topA = FindTopSolidY(NoVariantsGorgeTerrain.ArenaCenterX + d, sz, 48, in rule, in columns, in mainIds, in blueIds);
                    int topB = FindTopSolidY(NoVariantsGorgeTerrain.ArenaCenterX, sz + d, 48, in rule, in columns, in mainIds, in blueIds);
                    Assert.AreEqual(NoVariantsGorgeTerrain.BaseFloorY, topA, $"Gorge spawn X+{d} at Z={sz} should be flat floor");
                    Assert.AreEqual(NoVariantsGorgeTerrain.BaseFloorY, topB, $"Gorge spawn Z+{d} at Z={sz} should be flat floor");
                }
            }

            // 2. Three suspended bridges (PathGrid Z=168, 252, 264, 348): clear canyon underneath & intact bridge deck at y=22.
            int[] bridgeZs = { 168, 252, 264, 348 };
            int[] pathXs = { 228, 240, 252, 264, 276 };
            for (int b = 0; b < bridgeZs.Length; b++)
            {
                int bz = bridgeZs[b];
                for (int px = 0; px < pathXs.Length; px++)
                {
                    int x = pathXs[px];
                    for (int y = 7; y <= 17; y++)
                    {
                        Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(x, y, bz, in rule, in columns, in mainIds, in blueIds),
                            $"Under-bridge floor path ({x},{y},{bz}) blocked");
                    }

                    Assert.AreNotEqual(0, VoxelBlockSampler.SampleProceduralBlock(x, NoVariantsGorgeTerrain.TerraceY, bz, in rule, in columns, in mainIds, in blueIds),
                        $"Bridge deck missing at ({x},{NoVariantsGorgeTerrain.TerraceY},{bz})");

                    for (int y = 23; y <= 36; y++)
                    {
                        Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(x, y, bz, in rule, in columns, in mainIds, in blueIds),
                            $"Above-bridge PathGrid space ({x},{y},{bz}) blocked");
                    }
                }
            }

            // 3. West (X=192) & East (X=312) subterranean catacombs: floor solid, y=7..17 clear across +-5 cube, ceiling solid outside shafts (Z=384 hits mirrored shaft symZ=134).
            int[] catacombXs = { 192, 312 };
            int[] catacombZs = { 96, 168, 192, 252, 324, 360, 420 };
            for (int cx = 0; cx < catacombXs.Length; cx++)
            {
                int mainX = catacombXs[cx];
                for (int cz = 0; cz < catacombZs.Length; cz++)
                {
                    int z = catacombZs[cz];
                    for (int dx = -5; dx <= 5; dx += 5)
                    {
                        int tx = mainX + dx;
                        Assert.AreNotEqual(0, VoxelBlockSampler.SampleProceduralBlock(tx, NoVariantsGorgeTerrain.BaseFloorY, z, in rule, in columns, in mainIds, in blueIds),
                            $"Catacomb floor missing at ({tx},{NoVariantsGorgeTerrain.BaseFloorY},{z})");

                        for (int y = 7; y <= 17; y++)
                        {
                            Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(tx, y, z, in rule, in columns, in mainIds, in blueIds),
                                $"Catacomb passage blocked at ({tx},{y},{z})");
                        }
                    }

                    // Roof check away from skylights
                    Assert.AreNotEqual(0, VoxelBlockSampler.SampleProceduralBlock(mainX, 24, z, in rule, in columns, in mainIds, in blueIds),
                        $"Catacomb roof missing overhead at ({mainX},24,{z})");
                }
            }

            // 4. Cross-cuts at base/mid/center connect catacombs directly to the lower gorge floor (y=7..17).
            int[] crossCutZs = { 96, 192, 252, 324, 420 };
            for (int c = 0; c < crossCutZs.Length; c++)
            {
                int cz = crossCutZs[c];
                for (int x = 192; x <= 216; x += 4)
                {
                    for (int y = 8; y <= 16; y += 4)
                        Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(x, y, cz, in rule, in columns, in mainIds, in blueIds),
                            $"West cross-cut blocked at ({x},{y},{cz})");
                }
                for (int x = 284; x <= 312; x += 4)
                {
                    for (int y = 8; y <= 16; y += 4)
                        Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(x, y, cz, in rule, in columns, in mainIds, in blueIds),
                            $"East cross-cut blocked at ({x},{y},{cz})");
                }
            }

            // 5. Ascending side ramps (Z=106..154 along PathGrid X=204 & X=300) smoothly climb from y=6 to TerraceY=22.
            int[] rampXs = { 204, 300 };
            for (int rx = 0; rx < rampXs.Length; rx++)
            {
                int x = rampXs[rx];
                int prevSouth = NoVariantsGorgeTerrain.BaseFloorY;
                for (int z = 106; z <= 160; z++)
                {
                    int topY = FindTopSolidY(x, z, 36, in rule, in columns, in mainIds, in blueIds);
                    Assert.GreaterOrEqual(topY, prevSouth, $"Gallery ramp X={x} slipped down at z={z}");
                    Assert.LessOrEqual(topY - prevSouth, 1, $"Gallery ramp X={x} too steep at z={z}");
                    prevSouth = topY;
                }
                Assert.AreEqual(NoVariantsGorgeTerrain.TerraceY, prevSouth, $"Gallery ramp X={x} failed to reach TerraceY");
            }
        }
        finally
        {
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
        }
    }

    [Test]
    public void NoVariantsGorgeTerrain_SkylightsOresAndCatacombSeamAreValid()
    {
        AllocateProceduralMapData(MapTerrainStyle.NoVariantsGorge, out var columns, out var mainIds, out var blueIds, out var rule);

        const int size = 16;
        int paddedSize = size + 2;
        var blocksA = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var blocksB = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var paddedWithNeighbor = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var paddedProcedural = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        var verts = new NativeList<float3>(Allocator.TempJob);
        var normals = new NativeList<float3>(Allocator.TempJob);
        var tris = new NativeList<int>(Allocator.TempJob);
        var uvs = new NativeList<float2>(Allocator.TempJob);
        var uvTiles = new NativeList<float2>(Allocator.TempJob);
        var colors = new NativeList<Color32>(Allocator.TempJob);

        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        // Chunks (11, 0, 15) [X=176..191] and (12, 0, 15) [X=192..207] bisect the west catacomb & center cross-cut seam X=191|192.
        var goA = new GameObject("GorgeSeamChunkA");
        var chunkA = goA.AddComponent<Chunck>();
        chunkA.size = size;
        chunkA.key = new Vector3Int(11, 0, 15);
        chunkA.blocks = blocksA;

        var goB = new GameObject("GorgeSeamChunkB");
        var chunkB = goB.AddComponent<Chunck>();
        chunkB.size = size;
        chunkB.key = new Vector3Int(12, 0, 15);
        chunkB.blocks = blocksB;

        try
        {
            // 1. Ventilation skylight shafts open all the way from tunnel ceiling to mountain top.
            for (int y = 7; y <= 48; y++)
            {
                Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(192, y, 132, in rule, in columns, in mainIds, in blueIds),
                    $"West skylight shaft blocked at y={y}");
                Assert.AreEqual(0, VoxelBlockSampler.SampleProceduralBlock(312, y, 222, in rule, in columns, in mainIds, in blueIds),
                    $"East skylight shaft blocked at y={y}");
            }

            // 2. Check sparse frost caps on outer horizon peaks & deep ore veins (no glowing ores exposed on canyon face).
            bool sawSnow = false;
            bool sawSaltpeter = false;
            for (int x = 12; x < 44; x++)
            {
                int topY = FindTopSolidY(x, 200, 49, in rule, in columns, in mainIds, in blueIds);
                if (topY >= 45 && VoxelBlockSampler.SampleProceduralBlock(x, topY, 200, in rule, in columns, in mainIds, in blueIds) == (byte)BlockID.SNOW)
                    sawSnow = true;

                for (int y = 2; y <= 20; y++)
                {
                    if (VoxelBlockSampler.SampleProceduralBlock(x, y, 200, in rule, in columns, in mainIds, in blueIds) == (byte)BLOCKS.SALTPETER)
                        sawSaltpeter = true;
                }
            }
            Assert.IsTrue(sawSnow, "Expected outer mountain peaks y>=45 to carry frost caps");
            Assert.IsTrue(sawSaltpeter, "Expected deep mountain strata to contain saltpeter ore veins");

            // 3. Cross-chunk seam determinism and valid Greedy Mesh over catacomb tunnel walls.
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = new int3(chunkA.key.x * size, chunkA.key.y * size, chunkA.key.z * size),
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksA,
                flags = flags
            }.Run();
            Assert.AreEqual(1, flags[0]);
            Assert.AreEqual(1, flags[1], "Catacomb seam chunk A should contain both tunnel air and rock walls");

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = new int3(chunkB.key.x * size, chunkB.key.y * size, chunkB.key.z * size),
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksB,
                flags = flags
            }.Run();

            var lookupBoth = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(chunkA.key.x, chunkA.key.y, chunkA.key.z), chunkA },
                { new Vector3(chunkB.key.x, chunkB.key.y, chunkB.key.z), chunkB }
            };
            var lookupAOnly = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(chunkA.key.x, chunkA.key.y, chunkA.key.z), chunkA }
            };

            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(chunkA.key.x, chunkA.key.y, chunkA.key.z), size, lookupBoth, in rule, in columns, in mainIds, in blueIds, paddedWithNeighbor);
            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(chunkA.key.x, chunkA.key.y, chunkA.key.z), size, lookupAOnly, in rule, in columns, in mainIds, in blueIds, paddedProcedural);

            for (int i = 0; i < paddedWithNeighbor.Length; i++)
                Assert.AreEqual(paddedWithNeighbor[i], paddedProcedural[i], $"Catacomb seam mismatch at padded index {i}");

            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = paddedWithNeighbor,
                uvLookup = uvLookup,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            Assert.Greater(verts.Length, 0);
            Assert.Greater(tris.Length, 0);
            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                Assert.Greater(math.lengthsq(math.cross(v1 - v0, v2 - v0)), 0.0001f);
            }
        }
        finally
        {
            Object.DestroyImmediate(goA);
            Object.DestroyImmediate(goB);
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocksA.Dispose();
            blocksB.Dispose();
            flags.Dispose();
            paddedWithNeighbor.Dispose();
            paddedProcedural.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void ProceduralBiomeSkyShader_AndTemplateMaterial_CompileWithoutErrors()
    {
        var shader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Art/Shaders/ProceduralBiomeSky.shader");
        Assert.IsNotNull(shader, "ProceduralBiomeSky.shader missing");
        Assert.IsFalse(UnityEditor.ShaderUtil.ShaderHasError(shader), "ProceduralBiomeSky.shader has compile errors");
        Assert.IsTrue(shader.isSupported, "ProceduralBiomeSky.shader is not supported");

        var mat = Resources.Load<Material>("ProceduralBiomeSky");
        Assert.IsNotNull(mat, "Assets/Resources/ProceduralBiomeSky.mat missing");
        Assert.AreSame(shader, mat.shader, "ProceduralBiomeSky.mat should reference ProceduralBiomeSky.shader");
    }

    [Test]
    public void ArenaAtmosphere_SwitchesBetweenDesertAndGorgeCleanly()
    {
        bool initialFog = RenderSettings.fog;
        float initialStart = RenderSettings.fogStartDistance;
        Material initialSkybox = RenderSettings.skybox;
        var atmosphere = new ConfrontationAtmosphere();
        try
        {
            atmosphere.ApplyForStyle(null, MapTerrainStyle.DesertCanyonConfrontation);
            Assert.AreEqual(135f, RenderSettings.fogStartDistance, 0.01f);
            float desertTemp = GameObject.Find("ConfrontationAtmosphereVolume").GetComponent<Volume>().sharedProfile.TryGet<WhiteBalance>(out var wbDesert) ? wbDesert.temperature.value : 0f;
            Color desertFog = RenderSettings.fogColor;
            float desertClouds = RenderSettings.skybox.GetFloat("_CloudCoverage");
            float desertStars = RenderSettings.skybox.GetFloat("_StarIntensity");

            atmosphere.ApplyForStyle(null, MapTerrainStyle.NoVariantsGorge);
            Assert.IsTrue(RenderSettings.fog);
            Assert.AreEqual(105f, RenderSettings.fogStartDistance, 0.01f);
            float gorgeTemp = GameObject.Find("ConfrontationAtmosphereVolume").GetComponent<Volume>().sharedProfile.TryGet<WhiteBalance>(out var wbGorge) ? wbGorge.temperature.value : 0f;
            Color gorgeFog = RenderSettings.fogColor;
            float gorgeClouds = RenderSettings.skybox.GetFloat("_CloudCoverage");

            atmosphere.ApplyForStyle(null, MapTerrainStyle.RedRockCanyon);
            Assert.IsTrue(RenderSettings.fog);
            Assert.AreEqual(115f, RenderSettings.fogStartDistance, 0.01f);
            float canyonTemp = GameObject.Find("ConfrontationAtmosphereVolume").GetComponent<Volume>().sharedProfile.TryGet<WhiteBalance>(out var wbCanyon) ? wbCanyon.temperature.value : 0f;
            Color canyonFog = RenderSettings.fogColor;
            float canyonClouds = RenderSettings.skybox.GetFloat("_CloudCoverage");
            float canyonSunSize = RenderSettings.skybox.GetFloat("_SunAngularSize");

            Assert.Greater(desertTemp, 0f);
            Assert.Less(gorgeTemp, -5f);
            Assert.Greater(canyonTemp, 8f);
            Assert.Greater(canyonTemp, desertTemp);
            Assert.AreEqual(0f, desertClouds, 0.001f);
            Assert.Greater(gorgeClouds, 0.4f);
            Assert.AreEqual(0f, desertStars, 0.001f);
            Assert.Greater(canyonClouds, 0.2f);
            Assert.Greater(canyonSunSize, 0.040f);
            Assert.Greater(Vector4.Distance(desertFog, gorgeFog), 0.12f);
            Assert.Greater(Vector4.Distance(desertFog, canyonFog), 0.08f);
            Assert.Greater(Vector4.Distance(gorgeFog, canyonFog), 0.12f);
        }
        finally
        {
            atmosphere.Restore();
        }

        Assert.AreEqual(initialFog, RenderSettings.fog);
        Assert.AreEqual(initialStart, RenderSettings.fogStartDistance, 0.01f);
        Assert.AreSame(initialSkybox, RenderSettings.skybox);
        Assert.IsNull(GameObject.Find("ConfrontationAtmosphereVolume"));
    }

    [Test]
    public void RedRockCanyonTerrain_SpawnsClearSlotArchBridgeAndButteValid()
    {
        AllocateProceduralMapData(MapTerrainStyle.RedRockCanyon, out var columns, out var mainIds, out var blueIds, out var rule);
        try
        {
            // Spawn bases must stay flat (y=6) with clear sky overhead.
            Assert.AreEqual(RedRockCanyonTerrain.BaseFloorY, FindTopSolidY(250, 59, 49, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(RedRockCanyonTerrain.BaseFloorY, FindTopSolidY(250, 460, 49, in rule, in columns, in mainIds, in blueIds));

            // ChooseTeamCam corridor around (222..226, 376..382) must sit inside open chasm sky (ground well below y=35).
            Assert.LessOrEqual(FindTopSolidY(222, 381, 49, in rule, in columns, in mainIds, in blueIds), RedRockCanyonTerrain.BaseFloorY);
            Assert.LessOrEqual(FindTopSolidY(225, 377, 49, in rule, in columns, in mainIds, in blueIds), RedRockCanyonTerrain.BaseFloorY);

            // West outer cliff shelf (X=180..192, Z=140) and mirror Butte Mesa peak (X=240, Z=138) must form multi-tiered relief.
            int shelfTop = FindTopSolidY(180, 144, 49, in rule, in columns, in mainIds, in blueIds);
            Assert.AreEqual(RedRockCanyonTerrain.ShelfY, shelfTop);
            int butteTop = FindTopSolidY(240, 138, 49, in rule, in columns, in mainIds, in blueIds);
            Assert.GreaterOrEqual(butteTop, 28);

            // Central Natural Rock Arch at (250, 259): open canyon floor y=7..17 beneath, solid sandstone deck y=22 on top.
            for (int y = RedRockCanyonTerrain.BaseFloorY + 1; y <= 17; y++)
                Assert.AreEqual(0, RedRockCanyonTerrain.SampleBlock(250, y, 259, in rule, in columns, in mainIds, in blueIds), $"Arch should be open at y={y}");
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(250, RedRockCanyonTerrain.ArchDeckY, 259, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, RedRockCanyonTerrain.SampleBlock(250, RedRockCanyonTerrain.ArchDeckY + 2, 259, in rule, in columns, in mainIds, in blueIds));

            // Rustic Timber Bridge across West Slot Canyon at (213, 165): open slot canyon below (y=7..17), timber deck at y=21.
            for (int y = RedRockCanyonTerrain.BaseFloorY + 1; y <= 17; y++)
                Assert.AreEqual(0, RedRockCanyonTerrain.SampleBlock(213, y, 165, in rule, in columns, in mainIds, in blueIds), $"Slot bridge should be open at y={y}");
            Assert.AreEqual((byte)BLOCKS.WOODEN_PLANK, RedRockCanyonTerrain.SampleBlock(213, 21, 165, in rule, in columns, in mainIds, in blueIds));
        }
        finally
        {
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
        }
    }

    [Test]
    public void RedRockCanyonTerrain_CliffCleanlinessAndChunkSeamAreValid()
    {
        AllocateProceduralMapData(MapTerrainStyle.RedRockCanyon, out var columns, out var mainIds, out var blueIds, out var rule);
        const int size = 16;
        var originA = new int3(240, 16, 240);
        var originB = new int3(240, 16, 256);
        var blocksA = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var blocksB = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var paddedWithNeighbor = new NativeArray<byte>((size + 2) * (size + 2) * (size + 2), Allocator.TempJob);
        var paddedProcedural = new NativeArray<byte>((size + 2) * (size + 2) * (size + 2), Allocator.TempJob);
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        var verts = new NativeList<float3>(256, Allocator.TempJob);
        var normals = new NativeList<float3>(256, Allocator.TempJob);
        var tris = new NativeList<int>(256, Allocator.TempJob);
        var uvs = new NativeList<float2>(256, Allocator.TempJob);
        var uvTiles = new NativeList<float2>(256, Allocator.TempJob);
        var colors = new NativeList<Color32>(256, Allocator.TempJob);

        var goA = new GameObject("RedCanyonSeamA");
        var goB = new GameObject("RedCanyonSeamB");
        try
        {
            // Exposed high cliff rock (outside subterranean depth>=18 & y<=18) must not place glowing red Saltpeter or castle iron/snow.
            int sampleCount = 0;
            for (int x = 140; x <= 170; x += 6)
            {
                for (int y = 20; y <= 40; y += 5)
                {
                    byte b = RedRockCanyonTerrain.SampleBlock(x, y, 160, in rule, in columns, in mainIds, in blueIds);
                    if (b != 0)
                    {
                        sampleCount++;
                        Assert.AreNotEqual((byte)BLOCKS.SALTPETER, b);
                        Assert.AreNotEqual((byte)BlockID.IRON, b);
                        Assert.AreNotEqual((byte)BlockID.SNOW, b);
                    }
                }
            }
            Assert.Greater(sampleCount, 0);

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originA,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksA,
                flags = flags
            }.Run();

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originB,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksB,
                flags = flags
            }.Run();

            var ca = goA.AddComponent<Chunck>();
            var cb = goB.AddComponent<Chunck>();
            ca.key = new Vector3Int(15, 1, 15);
            ca.size = size;
            ca.blocks = blocksA;
            cb.key = new Vector3Int(15, 1, 16);
            cb.size = size;
            cb.blocks = blocksB;

            var lookupBoth = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca },
                { new Vector3(cb.key.x, cb.key.y, cb.key.z), cb }
            };
            var lookupAOnly = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca }
            };

            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupBoth, in rule, in columns, in mainIds, in blueIds, paddedWithNeighbor);
            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupAOnly, in rule, in columns, in mainIds, in blueIds, paddedProcedural);

            for (int i = 0; i < paddedProcedural.Length; i++)
                Assert.AreEqual(paddedWithNeighbor[i], paddedProcedural[i], $"Seam mismatch across Central Arch chunk boundary at index={i}");

            new GenerateChunkMeshJob
            {
                paddedBlocks = paddedProcedural,
                uvLookup = uvLookup,
                size = size,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            Assert.Greater(tris.Length, 0);
            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                Assert.Greater(math.lengthsq(math.cross(v1 - v0, v2 - v0)), 0.0001f);
            }
        }
        finally
        {
            Object.DestroyImmediate(goA);
            Object.DestroyImmediate(goB);
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocksA.Dispose();
            blocksB.Dispose();
            flags.Dispose();
            paddedWithNeighbor.Dispose();
            paddedProcedural.Dispose();
            uvLookup.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void RedRockCanyonTerrain_TempleRuinsHollowAndSeamAreValid()
    {
        // Verify new temple UV mappings exist cleanly on unique atlas tiles.
        var s = BlockUVS.GetBlock((byte)BlockID.TEMPLE_SANDSTONE);
        var m = BlockUVS.GetBlock((byte)BlockID.TEMPLE_MAROON);
        var g = BlockUVS.GetBlock((byte)BlockID.TEMPLE_GOLD);
        var r = BlockUVS.GetBlock((byte)BlockID.TEMPLE_RUNE_OBSIDIAN);
        var b = BlockUVS.GetBlock((byte)BlockID.TEMPLE_BRAZIER);
        Assert.AreEqual(0, s.TextureX); Assert.AreEqual(2, s.TextureY);
        Assert.AreEqual(0, m.TextureX); Assert.AreEqual(1, m.TextureY);
        Assert.AreEqual(7, g.TextureX); Assert.AreEqual(14, g.TextureY);
        Assert.AreEqual(7, r.TextureX); Assert.AreEqual(4, r.TextureY);
        Assert.AreEqual(9, b.TextureX); Assert.AreEqual(9, b.TextureY);

        AllocateProceduralMapData(MapTerrainStyle.RedRockCanyon, out var columns, out var mainIds, out var blueIds, out var rule);
        const int size = 16;
        var originA = new int3(18 * size, 0, 12 * size); // (288, 0, 192) -> meets Cliff Portico Temple seam at Z=208
        var originB = new int3(18 * size, 0, 13 * size); // (288, 0, 208) -> contains Cliff Portico Temple portico & brazier altar
        var blocksA = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var blocksB = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var paddedWithNeighbor = new NativeArray<byte>((size + 2) * (size + 2) * (size + 2), Allocator.TempJob);
        var paddedProcedural = new NativeArray<byte>((size + 2) * (size + 2) * (size + 2), Allocator.TempJob);

        var goA = new GameObject("TempleSeamA");
        var goB = new GameObject("TempleSeamB");
        try
        {
            // 1. East Bend Wall-Embedded Temple Tower (px=302..319, pz=149..163): flanked by tall cliff spurs, hollow altar, uneven crown.
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(312, 34, 148, in rule, in columns, in mainIds, in blueIds));
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(312, 34, 164, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, RedRockCanyonTerrain.SampleBlock(306, 10, 156, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_RUNE_OBSIDIAN, RedRockCanyonTerrain.SampleBlock(314, 8, 155, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_BRAZIER, RedRockCanyonTerrain.SampleBlock(314, 9, 155, in rule, in columns, in mainIds, in blueIds));
            int towerFrontTop = FindTopSolidY(306, 160, 48, in rule, in columns, in mainIds, in blueIds);
            int towerBackTop = FindTopSolidY(316, 151, 48, in rule, in columns, in mainIds, in blueIds);
            Assert.Less(towerFrontTop, towerBackTop, "Wall-embedded watchtower crown should erode unevenly toward the canyon");
            Assert.GreaterOrEqual(towerBackTop, 41);

            // 2. Rock-cut Cliff Portico Temple Tower (px=294..314, pz=204..220): solid rock flanks, broken column, inner & upper gallery braziers.
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(304, 34, 203, in rule, in columns, in mainIds, in blueIds));
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(304, 34, 221, in rule, in columns, in mainIds, in blueIds));
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(296, 12, 209, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, RedRockCanyonTerrain.SampleBlock(296, 17, 209, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_BRAZIER, RedRockCanyonTerrain.SampleBlock(308, 9, 212, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_RUNE_OBSIDIAN, RedRockCanyonTerrain.SampleBlock(309, 9, 212, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_BRAZIER, RedRockCanyonTerrain.SampleBlock(307, 26, 212, in rule, in columns, in mainIds, in blueIds));

            // 3. West Shelf Wall-Embedded Tower (px=156..173, pz=195..207), Butte Summit Shrine, & clear PathGrid X=180.
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(164, 35, 194, in rule, in columns, in mainIds, in blueIds));
            Assert.AreNotEqual(0, RedRockCanyonTerrain.SampleBlock(164, 35, 208, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_BRAZIER, RedRockCanyonTerrain.SampleBlock(248, 34, 142, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_BRAZIER, RedRockCanyonTerrain.SampleBlock(161, 20, 201, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_BRAZIER, RedRockCanyonTerrain.SampleBlock(163, 29, 201, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(RedRockCanyonTerrain.ShelfY, FindTopSolidY(180, 201, 48, in rule, in columns, in mainIds, in blueIds));

            // 4. Cross-chunk seam parity (Burst vs managed) right across Portico Temple chunk boundary Z=208.
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originA,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksA,
                flags = flags
            }.Run();

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originB,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksB,
                flags = flags
            }.Run();

            var ca = goA.AddComponent<Chunck>();
            var cb = goB.AddComponent<Chunck>();
            ca.key = new Vector3Int(18, 0, 12);
            ca.size = size;
            ca.blocks = blocksA;
            cb.key = new Vector3Int(18, 0, 13);
            cb.size = size;
            cb.blocks = blocksB;

            var lookupBoth = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca },
                { new Vector3(cb.key.x, cb.key.y, cb.key.z), cb }
            };
            var lookupAOnly = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca }
            };

            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupBoth, in rule, in columns, in mainIds, in blueIds, paddedWithNeighbor);
            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupAOnly, in rule, in columns, in mainIds, in blueIds, paddedProcedural);

            for (int i = 0; i < paddedProcedural.Length; i++)
                Assert.AreEqual(paddedWithNeighbor[i], paddedProcedural[i], $"Temple seam mismatch across Z=208 at padded index={i}");
        }
        finally
        {
            Object.DestroyImmediate(goA);
            Object.DestroyImmediate(goB);
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocksA.Dispose();
            blocksB.Dispose();
            flags.Dispose();
            paddedWithNeighbor.Dispose();
            paddedProcedural.Dispose();
        }
    }

    [Test]
    public void MiniPylonsTerrain_SpawnsMultiLevelViaductsAndSeamAreValid()
    {
        AllocateProceduralMapData(MapTerrainStyle.MiniPylons, out var columns, out var mainIds, out var blueIds, out var rule);
        const int size = 16;
        var originA = new int3(13 * size, 16, 10 * size); // (208, 16, 160) -> spans MidDeckY=18 & Sanctuary pylons across Z=176
        var originB = new int3(13 * size, 16, 11 * size); // (208, 16, 176)
        var blocksA = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var blocksB = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var paddedWithNeighbor = new NativeArray<byte>((size + 2) * (size + 2) * (size + 2), Allocator.TempJob);
        var paddedProcedural = new NativeArray<byte>((size + 2) * (size + 2) * (size + 2), Allocator.TempJob);

        var goA = new GameObject("PylonsSeamA");
        var goB = new GameObject("PylonsSeamB");
        try
        {
            // 0. Verify custom hand-painted PylonTiles UVs and non-overlapping atlas cells (103..110).
            var pAshlar = BlockUVS.GetBlock((byte)BlockID.PYLON_ASHLAR);
            var pPaving = BlockUVS.GetBlock((byte)BlockID.PYLON_PAVING);
            var pRib = BlockUVS.GetBlock((byte)BlockID.PYLON_RIB);
            var pFrieze = BlockUVS.GetBlock((byte)BlockID.PYLON_FRIEZE);
            var pAltar = BlockUVS.GetBlock((byte)BlockID.PYLON_ALTAR);
            var pLimestone = BlockUVS.GetBlock((byte)BlockID.PYLON_LIMESTONE);
            var cCarved = BlockUVS.GetBlock((byte)BlockID.CANYON_CARVED);
            var pSand = BlockUVS.GetBlock((byte)BlockID.PYLON_SAND);
            Assert.AreEqual(12, pAshlar.TextureX); Assert.AreEqual(2, pAshlar.TextureY);
            Assert.AreEqual(13, pPaving.TextureX); Assert.AreEqual(2, pPaving.TextureY);
            Assert.AreEqual(11, pRib.TextureXSide); Assert.AreEqual(6, pRib.TextureYSide);
            Assert.AreEqual(11, pFrieze.TextureXSide); Assert.AreEqual(7, pFrieze.TextureYSide);
            Assert.AreEqual(14, pAltar.TextureX); Assert.AreEqual(15, pAltar.TextureY);
            Assert.AreEqual(15, pLimestone.TextureX); Assert.AreEqual(14, pLimestone.TextureY);
            Assert.AreEqual(15, cCarved.TextureX); Assert.AreEqual(4, cCarved.TextureY);
            Assert.AreEqual(13, pSand.TextureX); Assert.AreEqual(0, pSand.TextureY);

            // 1. Both diagonal spawn pads (80, 59) & mirrored (350, 301) stay flat at y=10 with clear sky overhead.
            int[] sx = { 80, 350 };
            int[] sz = { 59, 301 };
            for (int s = 0; s < sx.Length; s++)
            {
                for (int d = -16; d <= 16; d += 4)
                {
                    Assert.AreEqual(MiniPylonsTerrain.BaseFloorY, FindTopSolidY(sx[s] + d, sz[s], 48, in rule, in columns, in mainIds, in blueIds));
                    Assert.AreEqual(MiniPylonsTerrain.BaseFloorY, FindTopSolidY(sx[s], sz[s] + d, 48, in rule, in columns, in mainIds, in blueIds));
                }
            }

            // 2. Central Sanctuary (215, 180): solar altar/brazier below, open skylight overhead, MidDeckY ring & tall corner pylons.
            Assert.AreEqual((byte)BlockID.PYLON_ALTAR, MiniPylonsTerrain.SampleBlock(215, 11, 180, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TEMPLE_BRAZIER, MiniPylonsTerrain.SampleBlock(215, 12, 180, in rule, in columns, in mainIds, in blueIds));
            for (int y = 13; y <= 30; y++)
                Assert.AreEqual(0, MiniPylonsTerrain.SampleBlock(215, y, 180, in rule, in columns, in mainIds, in blueIds), $"Center skylight should stay open at y={y}");

            Assert.AreNotEqual(0, MiniPylonsTerrain.SampleBlock(224, MiniPylonsTerrain.MidDeckY, 180, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, MiniPylonsTerrain.SampleBlock(224, 13, 180, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, MiniPylonsTerrain.SampleBlock(224, 22, 180, in rule, in columns, in mainIds, in blueIds));
            Assert.GreaterOrEqual(FindTopSolidY(230, 195, 48, in rule, in columns, in mainIds, in blueIds), 34);

            // 3. Viaduct bridges & twin-pylon flank bastions (passable both above at y=18 and underneath at y=13).
            Assert.AreNotEqual(0, MiniPylonsTerrain.SampleBlock(215, MiniPylonsTerrain.MidDeckY, 212, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, MiniPylonsTerrain.SampleBlock(215, 13, 212, in rule, in columns, in mainIds, in blueIds));
            Assert.AreNotEqual(0, MiniPylonsTerrain.SampleBlock(260, MiniPylonsTerrain.MidDeckY, 180, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, MiniPylonsTerrain.SampleBlock(260, 13, 180, in rule, in columns, in mainIds, in blueIds));
            Assert.AreNotEqual(0, MiniPylonsTerrain.SampleBlock(280, MiniPylonsTerrain.MidDeckY, 115, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, MiniPylonsTerrain.SampleBlock(280, 13, 115, in rule, in columns, in mainIds, in blueIds));
            Assert.AreNotEqual(0, MiniPylonsTerrain.SampleBlock(150, MiniPylonsTerrain.MidDeckY, 245, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual(0, MiniPylonsTerrain.SampleBlock(150, 13, 245, in rule, in columns, in mainIds, in blueIds));

            // 4. Cross-chunk Burst vs Managed seam parity across Central Sanctuary boundary Z=176.
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originA,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksA,
                flags = flags
            }.Run();

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originB,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksB,
                flags = flags
            }.Run();

            var ca = goA.AddComponent<Chunck>();
            var cb = goB.AddComponent<Chunck>();
            ca.key = new Vector3Int(13, 1, 10);
            ca.size = size;
            ca.blocks = blocksA;
            cb.key = new Vector3Int(13, 1, 11);
            cb.size = size;
            cb.blocks = blocksB;

            var lookupBoth = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca },
                { new Vector3(cb.key.x, cb.key.y, cb.key.z), cb }
            };
            var lookupAOnly = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca }
            };

            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupBoth, in rule, in columns, in mainIds, in blueIds, paddedWithNeighbor);
            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupAOnly, in rule, in columns, in mainIds, in blueIds, paddedProcedural);

            for (int i = 0; i < paddedProcedural.Length; i++)
                Assert.AreEqual(paddedWithNeighbor[i], paddedProcedural[i], $"MiniPylons seam mismatch across Z=176 at padded index={i}");

            // 5. Atmosphere preset switches and restores cleanly.
            var atmosphere = new ConfrontationAtmosphere();
            try
            {
                atmosphere.ApplyMiniPylons(null);
                Assert.IsTrue(RenderSettings.fog);
                Assert.IsNotNull(RenderSettings.skybox);
            }
            finally
            {
            atmosphere.Restore();
            }
        }
        finally
        {
            Object.DestroyImmediate(goA);
            Object.DestroyImmediate(goB);
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocksA.Dispose();
            blocksB.Dispose();
            flags.Dispose();
            paddedWithNeighbor.Dispose();
            paddedProcedural.Dispose();
        }
    }

    [Test]
    public void ColdGlacierTerrain_PreservesShapeAddsCavesTemplesStelesAndSeam()
    {
        AllocateProceduralMapData(MapTerrainStyle.ColdGlacier, out var columns, out var mainIds, out var blueIds, out var rule);
        const int size = 16;
        int3 originA = new int3(15 * size, 0, 8 * size); // X=240..255, Z=128..143 (slices Central Rotunda & cave walls!)
        int3 originB = new int3(15 * size, 0, 9 * size); // X=240..255, Z=144..159

        var blocksA = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var blocksB = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var paddedWithNeighbor = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedProcedural = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var goA = new GameObject("ColdGlacierChunkA");
        var goB = new GameObject("ColdGlacierChunkB");

        try
        {
            // 1. Custom Arctic tile UV cells occupy distinct free slots (no default grass fallback).
            BlockUVS fallback = BlockUVS.GetBlock(254);
            Assert.AreNotEqual(fallback.TextureX, BlockUVS.GetBlock((byte)BlockID.ARCTIC_GRANITE).TextureX);
            Assert.AreNotEqual(fallback.TextureX, BlockUVS.GetBlock((byte)BlockID.ARCTIC_RUNE_STELE).TextureXSide);
            Assert.AreNotEqual(fallback.TextureX, BlockUVS.GetBlock((byte)BlockID.ARCTIC_GLACIER_ICE).TextureX);
            Assert.AreNotEqual(fallback.TextureY, BlockUVS.GetBlock((byte)BlockID.ARCTIC_FROST_PAVING).TextureY);

            // 2. Authentic Map.psd bays & untouched mountain flanks remain preserved; spawns stay clear.
            int[] sx = { 80, 350 };
            int[] sz = { 58, 58 };
            for (int s = 0; s < 2; s++)
            {
                for (int d = -12; d <= 12; d += 6)
                {
                    Assert.AreEqual(6, FindTopSolidY(sx[s] + d, sz[s], 48, in rule, in columns, in mainIds, in blueIds));
                    Assert.AreEqual(6, FindTopSolidY(sx[s], sz[s] + d, 48, in rule, in columns, in mainIds, in blueIds));
                }
            }
            Assert.GreaterOrEqual(FindTopSolidY(215, 195, 48, in rule, in columns, in mainIds, in blueIds), 28);

            // 3. Central Ridge Cavern Network: Rotunda altar + oculus skylight + E-W & N-S open passages under solid ridge.
            Assert.AreEqual((byte)BlockID.RIVER_ICE, ColdGlacierTerrain.SampleBlock(248, 7, 132, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.TOMB_SOUL, ColdGlacierTerrain.SampleBlock(246, 11, 132, in rule, in columns, in mainIds, in blueIds));
            for (int y = 12; y <= 37; y++)
                Assert.AreEqual(0, ColdGlacierTerrain.SampleBlock(246, y, 132, in rule, in columns, in mainIds, in blueIds), $"Oculus shaft should stay open at y={y}");
            Assert.AreEqual(0, ColdGlacierTerrain.SampleBlock(210, 11, 132, in rule, in columns, in mainIds, in blueIds)); // E-W tunnel clear
            Assert.AreNotEqual(0, ColdGlacierTerrain.SampleBlock(210, 26, 132, in rule, in columns, in mainIds, in blueIds)); // Ridge solid above tunnel
            Assert.AreEqual(0, ColdGlacierTerrain.SampleBlock(248, 11, 200, in rule, in columns, in mainIds, in blueIds)); // N-S gallery clear

            // 4. North Cliff-Cut Temple & Bay Outposts + Steles (showcase hero center around Z=346 stays open).
            Assert.AreEqual(0, ColdGlacierTerrain.SampleBlock(248, 12, 280, in rule, in columns, in mainIds, in blueIds)); // Open portal doorway
            Assert.AreEqual((byte)BlockID.ARCTIC_GRANITE, ColdGlacierTerrain.SampleBlock(248, 22, 280, in rule, in columns, in mainIds, in blueIds)); // Portal bridge
            Assert.AreNotEqual(0, ColdGlacierTerrain.SampleBlock(235, 38, 260, in rule, in columns, in mainIds, in blueIds)); // West tower outer wall
            Assert.AreNotEqual(0, ColdGlacierTerrain.SampleBlock(261, 38, 260, in rule, in columns, in mainIds, in blueIds)); // East tower outer wall
            Assert.AreEqual(0, ColdGlacierTerrain.SampleBlock(232, 9, 344, in rule, in columns, in mainIds, in blueIds)); // Showcase podium clear
            Assert.AreEqual((byte)BlockID.ARCTIC_FROST_PAVING, ColdGlacierTerrain.SampleBlock(128, 7, 216, in rule, in columns, in mainIds, in blueIds));
            Assert.AreEqual((byte)BlockID.ARCTIC_RUNE_STELE, ColdGlacierTerrain.SampleBlock(128, 11, 216, in rule, in columns, in mainIds, in blueIds)); // Inner shrine altar obelisk
            Assert.AreEqual(0, ColdGlacierTerrain.SampleBlock(128, 11, 220, in rule, in columns, in mainIds, in blueIds)); // Walkable open promenade inside shrine

            bool sawRuneStele = false;
            bool sawSoulCrown = false;
            for (int y = 6; y <= 18; y++)
            {
                byte b = ColdGlacierTerrain.SampleBlock(146, y, 132, in rule, in columns, in mainIds, in blueIds);
                if (b == (byte)BlockID.ARCTIC_RUNE_STELE) sawRuneStele = true;
                if (b == (byte)BlockID.TOMB_SOUL) sawSoulCrown = true;
            }
            Assert.IsTrue(sawRuneStele && sawSoulCrown, "Ancient perimeter stele at (146,132) must contain ARCTIC_RUNE_STELE and TOMB_SOUL crown.");

            // 5. Cross-chunk Burst vs Managed seam parity across Rotunda border Z=144.
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originA,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksA,
                flags = flags
            }.Run();

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = originB,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocksB,
                flags = flags
            }.Run();

            var ca = goA.AddComponent<Chunck>();
            var cb = goB.AddComponent<Chunck>();
            ca.key = new Vector3Int(15, 0, 8);
            ca.size = size;
            ca.blocks = blocksA;
            cb.key = new Vector3Int(15, 0, 9);
            cb.size = size;
            cb.blocks = blocksB;

            var lookupBoth = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca },
                { new Vector3(cb.key.x, cb.key.y, cb.key.z), cb }
            };
            var lookupAOnly = new Dictionary<Vector3, Chunck>
            {
                { new Vector3(ca.key.x, ca.key.y, ca.key.z), ca }
            };

            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupBoth, in rule, in columns, in mainIds, in blueIds, paddedWithNeighbor);
            VoxelMeshUtility.FillPaddedBlocks(blocksA, new int3(ca.key.x, ca.key.y, ca.key.z), size, lookupAOnly, in rule, in columns, in mainIds, in blueIds, paddedProcedural);

            for (int i = 0; i < paddedProcedural.Length; i++)
                Assert.AreEqual(paddedWithNeighbor[i], paddedProcedural[i], $"ColdGlacier seam mismatch across Z=144 at padded index={i}");

            // 6. Polar atmosphere preset, shader glow uniform, and localized mist/motes activate and restore cleanly.
            int coldCenterId = Shader.PropertyToID("_LegacyColdCenter");
            Vector4 prevCold = Shader.GetGlobalVector(coldCenterId);
            var atmosphere = new ConfrontationAtmosphere();
            try
            {
                atmosphere.ApplyColdGlacier(null);
                Assert.IsTrue(RenderSettings.fog);
                Assert.IsNotNull(RenderSettings.skybox);
                Assert.Greater(Shader.GetGlobalVector(coldCenterId).w, 0.5f, "_LegacyColdCenter must activate emissive ColdGlacier shader glow.");
            }
            finally
            {
                atmosphere.Restore();
                Assert.AreEqual(prevCold, Shader.GetGlobalVector(coldCenterId), "_LegacyColdCenter must be restored on atmosphere shutdown.");
            }
        }
        finally
        {
            Object.DestroyImmediate(goA);
            Object.DestroyImmediate(goB);
            columns.Dispose();
            mainIds.Dispose();
            blueIds.Dispose();
            blocksA.Dispose();
            blocksB.Dispose();
            flags.Dispose();
            paddedWithNeighbor.Dispose();
            paddedProcedural.Dispose();
        }
    }
}
