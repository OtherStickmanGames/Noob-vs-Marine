using System.Collections.Generic;
using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

public class JungleShrineTerrainTests
{
    NativeArray<MapColumnData> columns;
    VoxelWorldRule rule;

    [SetUp]
    public void Prepare()
    {
        rule = new VoxelWorldRule
        {
            mapWidth = 512,
            mapHeight = 512,
            heightMap = 50,
            heightWalls = 50,
            wallTopY = 64,
            size = 16,
            terrainStyle = (byte)MapTerrainStyle.JungleShrine,
            seed = 0x9E3779B9u ^ 7u
        };
        columns = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        new PrepareJungleShrineColumnsJob
        {
            mapWidth = 512,
            mapHeight = 512,
            heightMap = 50,
            seed = rule.seed,
            columns = columns
        }.Schedule(columns.Length, 256).Complete();
    }

    [TearDown]
    public void Release()
    {
        if (columns.IsCreated)
            columns.Dispose();
    }

    byte Sample(int x, int y, int z) =>
        VoxelBlockSampler.SampleProceduralBlock(x, y, z, in rule, in columns, default, default);

    [Test]
    public void BothSpawnPadsAreFlatAndOpen()
    {
        int[] spawnsZ = { 59, 460 };
        foreach (int sz in spawnsZ)
        {
            for (int x = JungleShrineTerrain.CenterX - 18; x <= JungleShrineTerrain.CenterX + 18; x++)
            {
                for (int z = sz - 18; z <= sz + 18; z++)
                {
                    int dx = x - JungleShrineTerrain.CenterX;
                    int dz = z - sz;
                    if (dx * dx + dz * dz > 18 * 18) continue;

                    Assert.AreNotEqual(0, Sample(x, JungleShrineTerrain.UpperY, z),
                        $"Missing spawn floor at ({x},{JungleShrineTerrain.UpperY},{z})");
                    for (int y = JungleShrineTerrain.UpperY + 1; y < 50; y++)
                    {
                        Assert.AreEqual(0, Sample(x, y, z),
                            $"Blocked spawn airspace at ({x},{y},{z})");
                    }
                }
            }
        }
    }

    [Test]
    public void GrandStairsBridgesAndShrinePortalsArePassable()
    {
        // Grand staircases on both sides (dx in [-9..9], pz in [152..176]).
        for (int side = -1; side <= 1; side += 2)
        {
            for (int wx = JungleShrineTerrain.CenterX - 9; wx <= JungleShrineTerrain.CenterX + 9; wx += 3)
            {
                int prevFloor = -1;
                for (int pz = 152; pz <= 176; pz++)
                {
                    int wz = side < 0 ? pz : (2 * JungleShrineTerrain.CenterZ - pz);
                    int floorY = FindTopSolid(wx, wz, 26);
                    Assert.GreaterOrEqual(floorY, JungleShrineTerrain.CourtY, $"Stair dropped at ({wx},{wz})");
                    Assert.LessOrEqual(floorY, JungleShrineTerrain.UpperY, $"Stair too high at ({wx},{wz})");
                    for (int h = 1; h <= 5; h++)
                        Assert.AreEqual(0, Sample(wx, floorY + h, wz), $"Stair obstructed at ({wx},{floorY + h},{wz})");
                    if (prevFloor >= 0)
                        Assert.LessOrEqual(math.abs(floorY - prevFloor), 1, $"Uneven step along stair at ({wx},{wz})");
                    prevFloor = floorY;
                }
            }
        }

        // Flank bridges continuous with hollow chasm underneath and clear center lane.
        for (int side = -1; side <= 1; side += 2)
        {
            for (int z = 112; z <= 406; z += 6)
            {
                int bx = JungleShrineTerrain.CenterX + side * (int)math.round(JungleShrineTerrain.BridgeOffsetX(z));
                Assert.AreNotEqual(0, Sample(bx, JungleShrineTerrain.BridgeY, z), $"Bridge gap at ({bx},{z})");
                for (int off = -4; off <= 4; off += 4)
                    for (int h = 1; h <= 5; h++)
                        Assert.AreEqual(0, Sample(bx + off, JungleShrineTerrain.BridgeY + h, z),
                            $"Bridge headroom blocked at ({bx + off},{JungleShrineTerrain.BridgeY + h},{z})");
            }

            // Confirm chasm is genuinely carved hollow below bridge mid-span (between piers).
            int probeZ = 180;
            int probeX = JungleShrineTerrain.CenterX + side * (int)math.round(JungleShrineTerrain.BridgeOffsetX(probeZ));
            Assert.AreEqual(0, Sample(probeX, 10, probeZ), $"Chasm should be hollow under bridge at ({probeX},10,{probeZ})");
        }

        // Central Reliquary Shrine: 4 cardinal portals open, golden spire present.
        int cx = JungleShrineTerrain.CenterX;
        int cz = JungleShrineTerrain.CenterZ;
        Assert.AreEqual((byte)BlockID.JUNGLE_AMBER_GOLD, Sample(cx, 38, cz));
        Assert.AreEqual((byte)BlockID.JUNGLE_SHRINE_WINDOW, Sample(cx, 41, cz));
        int[][] dirs = { new[] { 0, -1 }, new[] { 0, 1 }, new[] { -1, 0 }, new[] { 1, 0 } };
        foreach (var d in dirs)
        {
            for (int dist = 2; dist <= 12; dist++)
            {
                int px = cx + d[0] * dist;
                int pz = cz + d[1] * dist;
                for (int y = JungleShrineTerrain.CourtY + 1; y <= JungleShrineTerrain.CourtY + 4; y++)
                {
                    if (y == JungleShrineTerrain.CourtY + 1 && dist <= 1) continue;
                    Assert.AreEqual(0, Sample(px, y, pz), $"Shrine portal blocked at ({px},{y},{pz})");
                }
            }
        }

        // Verify blazing amber diagonal windows sit flush on the outer rotunda facade.
        Assert.AreEqual((byte)BlockID.JUNGLE_SHRINE_WINDOW, Sample(cx + 7, 18, cz + 8));
        Assert.AreEqual((byte)BlockID.JUNGLE_SHRINE_WINDOW, Sample(cx + 8, 18, cz + 7));
    }

    [Test]
    public void NoFloatingIvyOverCourtAndArches()
    {
        for (int z = 180; z <= 340; z++)
        {
            for (int x = 195; x <= 305; x++)
            {
                for (int y = JungleShrineTerrain.CourtY + 1; y < 48; y++)
                {
                    if (Sample(x, y, z) != (byte)BlockID.TOMB_IVY)
                        continue;

                    Assert.AreNotEqual(0, Sample(x, y - 1, z),
                        $"Floating TOMB_IVY block above air at ({x},{y},{z})");
                }
            }
        }
    }

    [Test]
    public void ChunkSeamAndAtmosphereRestoreCleanly()
    {
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        using var mainIds = new NativeArray<byte>(new byte[] { (byte)BlockID.TOMB_MOSS }, Allocator.TempJob);
        using var blueIds = new NativeArray<byte>(new byte[] { (byte)BlockID.TOMB_SLATE }, Allocator.TempJob);
        using var flags = new NativeArray<byte>(2, Allocator.TempJob);
        int size = rule.size;
        int paddedLen = (size + 2) * (size + 2) * (size + 2);
        using var padded = new NativeArray<byte>(paddedLen, Allocator.TempJob);
        using var verts = new NativeList<float3>(4096, Allocator.TempJob);
        using var normals = new NativeList<float3>(4096, Allocator.TempJob);
        using var tris = new NativeList<int>(6144, Allocator.TempJob);
        using var uvs = new NativeList<float2>(4096, Allocator.TempJob);
        using var uvTiles = new NativeList<float2>(4096, Allocator.TempJob);
        using var colors = new NativeList<Color32>(4096, Allocator.TempJob);

        // Mesh the chunk containing the central Shrine spire (250, 16..31, 259) across chunk seam.
        int3 chunkKey = new int3(15, 1, 16);
        using var blocks = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        var mesh = new Mesh();
        try
        {
            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = chunkKey * size,
                rule = rule,
                columns = columns,
                mainIds = mainIds,
                blueIds = blueIds,
                blocks = blocks,
                flags = flags
            }.Run();

            Assert.AreEqual(1, flags[0], "Central shrine chunk should contain solid blocks");

            var dummy = new Dictionary<Vector3, Chunck>();
            VoxelMeshUtility.FillPaddedBlocks(blocks, chunkKey, size, dummy, in rule, in columns, in mainIds, in blueIds, padded);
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
            Assert.Greater(tris.Length, 0);
            Assert.AreEqual(verts.Length, uvTiles.Length);

            Assert.IsTrue(VoxelMeshUtility.UploadToMesh(mesh, verts, normals, tris, uvs, uvTiles, colors));
#if UNITY_6000_5_OR_NEWER
            Physics.BakeMesh(mesh.GetEntityId(), false);
#else
            Physics.BakeMesh(mesh.GetInstanceID(), false);
#endif
        }
        finally
        {
            uvLookup.Dispose();
            Object.DestroyImmediate(mesh);
        }

        // Atmosphere applies and cleanly resets _LegacyJungleCenter without leaks.
        var prop = Shader.PropertyToID("_LegacyJungleCenter");
        Vector4 before = Shader.GetGlobalVector(prop);
        bool prevFog = RenderSettings.fog;
        var root = new GameObject("JungleAtmoTest");
        try
        {
            var atmo = new ConfrontationAtmosphere();
            atmo.ApplyForStyle(root.transform, MapTerrainStyle.JungleShrine);
            Assert.Greater(Shader.GetGlobalVector(prop).w, 0.5f);
            Assert.IsTrue(RenderSettings.fog);
            Assert.Greater(root.GetComponentsInChildren<ParticleSystem>(true).Length, 0);
            Assert.Greater(root.GetComponentsInChildren<Light>(true).Length, 0);

            atmo.Restore();
            Assert.AreEqual(before, Shader.GetGlobalVector(prop));
            Assert.AreEqual(prevFog, RenderSettings.fog);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    int FindTopSolid(int x, int z, int maxY)
    {
        for (int y = maxY; y >= 0; y--)
            if (Sample(x, y, z) != 0)
                return y;
        return -1;
    }
}
