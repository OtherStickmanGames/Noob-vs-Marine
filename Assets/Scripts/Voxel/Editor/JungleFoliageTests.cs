using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

public class JungleFoliageTests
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
    public void FoliageShaderAndAtlasLoadAndCompileCleanly()
    {
        var shader = Resources.Load<Shader>("VoxelFoliage");
        var atlas = Resources.Load<Texture2D>("JungleFoliageAtlas");
        Assert.IsNotNull(shader, "VoxelFoliage shader missing from Resources");
        Assert.IsTrue(shader.isSupported, "VoxelFoliage shader is not supported");
        Assert.IsNotNull(atlas, "JungleFoliageAtlas texture missing from Resources");
        Assert.AreEqual(atlas.width, atlas.height, "2x2 foliage atlas must be square");
    }

    [Test]
    public void JungleShrineFoliageHasValidSupportAndNonZeroDensity()
    {
        int grassCount = 0;
        int fernCount = 0;
        int reedCount = 0;
        int vineCount = 0;

        for (int z = 136; z <= 320; z++)
        {
            for (int x = 150; x <= 350; x++)
            {
                for (int y = JungleShrineTerrain.CourtY; y <= 34; y++)
                {
                    if (Sample(x, y, z) != 0)
                        continue;

                    byte below = Sample(x, y - 1, z);
                    byte posZ = Sample(x, y, z + 1);
                    byte negZ = Sample(x, y, z - 1);
                    byte posX = Sample(x + 1, y, z);
                    byte negX = Sample(x - 1, y, z);
                    var p = JungleShrineTerrain.SampleFoliage(x, y, z, below, posZ, negZ, posX, negX, rule.seed);
                    if (p.kind == FoliageKind.None)
                        continue;

                    if (p.kind == FoliageKind.HangingVine)
                    {
                        byte wall = p.face == 0 ? posZ : p.face == 1 ? negZ : p.face == 2 ? posX : negX;
                        Assert.AreNotEqual(0, wall, $"Hanging vine without anchor wall at ({x},{y},{z}) face={p.face}");
                        vineCount++;
                    }
                    else
                    {
                        Assert.AreNotEqual(0, below, $"Grounded plant above air at ({x},{y},{z}) kind={p.kind}");
                        if (p.kind == FoliageKind.Grass) grassCount++;
                        else if (p.kind == FoliageKind.Fern) fernCount++;
                        else if (p.kind == FoliageKind.Reed) reedCount++;
                    }
                }
            }
        }

        Assert.Greater(grassCount, 50, "Expected rich grass clusters");
        Assert.Greater(fernCount, 30, "Expected fern clusters");
        Assert.Greater(reedCount, 20, "Expected tall reed clumps");
        Assert.Greater(vineCount, 20, "Expected hanging vines on walls/cliffs");
        Debug.Log($"JungleFoliage counts (sampled central region): grass={grassCount}, fern={fernCount}, reed={reedCount}, vines={vineCount}");
    }

    [Test]
    public void FoliageLayerRemovesEntriesWhenSupportBlockBreaks()
    {
        var host = new GameObject("FoliageLayerTestHost");
        try
        {
            var world = host.AddComponent<WorldGeneratorInit>();
            var chunkGo = new GameObject("TestChunk");
            chunkGo.transform.SetParent(host.transform, false);
            var chunk = chunkGo.AddComponent<Chunck>();
            chunk.size = 16;
            chunk.key = new Vector3Int(15, 0, 11);
            chunk.blocks = new NativeArray<byte>(16 * 16 * 16, Allocator.Persistent);

            // Place a mossy court floor at (240..255, 14, 176..191) — outside the central shrine exclusion box —
            // with a retaining wall on z=191 to host both grounded plants and hanging vines.
            for (int x = 0; x < 16; x++)
            {
                for (int z = 0; z < 16; z++)
                {
                    chunk.SetBlock(x, 14, z, (byte)BlockID.TOMB_MOSS);
                    if (z == 15)
                        chunk.SetBlock(x, 15, z, (byte)BlockID.JUNGLE_CARVED_WALL);
                }
            }
            world.chuncks.Add(new Vector3(15, 0, 11), chunk);

            using (var layer = new VoxelFoliageLayer(world, host.transform, MapTerrainStyle.JungleShrine, 16, rule.seed))
            {
                layer.Fx.DistanceCullingEnabled = false;
                layer.BuildAll(512, 512, 50);
                int before = layer.TotalEntryCount;
                Assert.Greater(before, 0, "Expected test chunk to spawn foliage");

                // Break every floor and wall block in the test chunk; foliage must drop cleanly to zero and emit FX.
                for (int x = 0; x < 16; x++)
                {
                    for (int z = 0; z < 16; z++)
                    {
                        layer.OnBlockRemoved(240 + x, 14, 176 + z);
                        if (z == 15)
                            layer.OnBlockRemoved(240 + x, 15, 176 + z);
                    }
                }
                layer.FlushDirty();
                Assert.AreEqual(0, layer.TotalEntryCount, "All foliage should clear when supporting blocks break");
                Assert.Greater(layer.ActiveFxCount, 0, "Breaking supported foliage must emit destruction shreds");
            }

            chunk.ReleaseResources(true);
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    [Test]
    public void FoliageFxEmitsStepsRendersAndExpiresCleanly()
    {
        var host = new GameObject("FoliageFxTestHost");
        try
        {
            var world = host.AddComponent<WorldGeneratorInit>();
            var chunkGo = new GameObject("TestChunk");
            chunkGo.transform.SetParent(host.transform, false);
            var chunk = chunkGo.AddComponent<Chunck>();
            chunk.size = 16;
            chunk.key = new Vector3Int(15, 0, 11);
            chunk.blocks = new NativeArray<byte>(16 * 16 * 16, Allocator.Persistent);

            for (int x = 0; x < 16; x++)
            {
                for (int z = 0; z < 16; z++)
                {
                    chunk.SetBlock(x, 14, z, (byte)BlockID.TOMB_MOSS);
                    if (z == 15)
                        chunk.SetBlock(x, 15, z, (byte)BlockID.JUNGLE_CARVED_WALL);
                }
            }
            world.chuncks.Add(new Vector3(15, 0, 11), chunk);

            Mesh fxMesh;
            Material fxMat;
            using (var layer = new VoxelFoliageLayer(world, host.transform, MapTerrainStyle.JungleShrine, 16, rule.seed))
            {
                var fx = layer.Fx;
                Assert.IsNotNull(fx, "Expected VoxelFoliageFx to be created");
                fxMesh = fx.Mesh;
                fxMat = fx.Material;
                Assert.IsNotNull(fxMesh);
                Assert.IsNotNull(fxMat);
                Assert.AreEqual(0f, fxMat.GetFloat("_WindStrength"), 1e-5f, "FX material must disable wind sway");
                Assert.AreEqual(0, layer.ActiveFxCount);
                Assert.IsFalse(fx.IsRendererEnabled);

                fx.DistanceCullingEnabled = false;
                layer.BuildAll(512, 512, 50);
                layer.BeginBlast(new Vector3(247.5f, 15f, 183.5f));
                try
                {
                    for (int x = 2; x < 14; x++)
                        for (int z = 2; z < 16; z++)
                        {
                            layer.OnBlockRemoved(240 + x, 14, 176 + z);
                            if (z == 15)
                                layer.OnBlockRemoved(240 + x, 15, 176 + z);
                        }
                }
                finally
                {
                    layer.EndBlast();
                }

                int emitted = layer.ActiveFxCount;
                Assert.Greater(emitted, 0, "Blast over foliage should emit shreds");
                Assert.LessOrEqual(emitted, VoxelFoliageFx.MaxFragments);

                // Pause and invalid deltaTimes must safely freeze simulation.
                layer.Tick(0f);
                layer.Tick(float.NaN);
                layer.Tick(float.PositiveInfinity);
                Assert.AreEqual(emitted, layer.ActiveFxCount);

                layer.Tick(0.03f);
                Assert.IsTrue(fx.IsRendererEnabled, "FX renderer must enable when active shreds exist");
                Assert.Greater(fxMesh.vertexCount, 0);
                Assert.Greater(fxMesh.GetIndexCount(0), 0);

                var verts0 = fxMesh.vertices;
                var norms0 = fxMesh.normals;
                var uvs0 = fxMesh.uv;
                for (int i = 0; i < verts0.Length; i++)
                {
                    Assert.IsTrue(IsFinite(verts0[i]), $"Non-finite vertex at {i}");
                    Assert.IsTrue(IsFinite(norms0[i]), $"Non-finite normal at {i}");
                    Assert.GreaterOrEqual(uvs0[i].x, 0f);
                    Assert.LessOrEqual(uvs0[i].x, 1f);
                    Assert.GreaterOrEqual(uvs0[i].y, 0f);
                    Assert.LessOrEqual(uvs0[i].y, 1f);
                }

                for (int s = 0; s < 6; s++)
                    layer.Tick(0.03f);

                var vertsLater = fxMesh.vertices;
                bool moved = vertsLater.Length != verts0.Length;
                if (!moved && verts0.Length > 0)
                    moved = (vertsLater[0] - verts0[0]).sqrMagnitude > 1e-4f;
                Assert.IsTrue(moved, "Shreds should advance under gravity, drag, and flutter");

                // Advance past maximum shred lifetime; everything must expire and disable the renderer.
                for (int s = 0; s < 90; s++)
                    layer.Tick(0.05f);

                Assert.AreEqual(0, layer.ActiveFxCount, "All shreds must expire cleanly");
                Assert.IsFalse(fx.IsRendererEnabled, "Renderer must disable when idle");
                Assert.AreEqual(0, fxMesh.vertexCount);
            }

            Assert.IsTrue(fxMesh == null, "FX mesh must be destroyed on Dispose");
            Assert.IsTrue(fxMat == null, "FX material must be destroyed on Dispose");
            chunk.ReleaseResources(true);
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    [Test]
    public void FoliageInstancingUsesSharedPrototypesAndCullsByDistanceAndFrustum()
    {
        var host = new GameObject("FoliageInstancingTestHost");
        var camGo = new GameObject("FoliageTestCam");
        try
        {
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 500f;
            cam.fieldOfView = 60f;

            var world = host.AddComponent<WorldGeneratorInit>();
            var chunkGo = new GameObject("TestChunk");
            chunkGo.transform.SetParent(host.transform, false);
            var chunk = chunkGo.AddComponent<Chunck>();
            chunk.size = 16;
            chunk.key = new Vector3Int(15, 0, 11);
            chunk.blocks = new NativeArray<byte>(16 * 16 * 16, Allocator.Persistent);

            for (int x = 0; x < 16; x++)
            {
                for (int z = 0; z < 16; z++)
                {
                    chunk.SetBlock(x, 14, z, (byte)BlockID.TOMB_MOSS);
                    if (z == 15)
                        chunk.SetBlock(x, 15, z, (byte)BlockID.JUNGLE_CARVED_WALL);
                }
            }
            world.chuncks.Add(new Vector3(15, 0, 11), chunk);

            Mesh crossProto;
            Mesh vineProto;
            Material instMat;
            using (var layer = new VoxelFoliageLayer(world, host.transform, MapTerrainStyle.JungleShrine, 16, rule.seed))
            {
                layer.DrawDistance = 90f;
                layer.FadeStartDistance = 60f;
                layer.BuildAll(512, 512, 50);

                crossProto = layer.CrossQuadMesh;
                vineProto = layer.VineQuadMesh;
                instMat = layer.Material;

                Assert.IsNotNull(crossProto);
                Assert.IsNotNull(vineProto);
                Assert.IsNotNull(instMat);
                Assert.IsTrue(instMat.enableInstancing, "Static foliage material must enable GPU instancing");
                Assert.IsFalse(layer.Fx.Material.enableInstancing, "Dynamic FX material must remain non-instanced");
                Assert.Greater(layer.TotalEntryCount, 0);
                Assert.Greater(layer.ActiveChunkCount, 0);

                var root = host.transform.Find("VoxelFoliageLayer");
                Assert.IsNotNull(root);
                Assert.AreEqual(1, root.childCount, "Instanced foliage must not spawn per-chunk GameObjects (only FoliageDestructionFx)");

                Vector3 chunkCenter = new Vector3(248f, 15f, 184f);

                // Near camera looking directly at the chunk -> visible in 1-2 instanced draw calls.
                cam.transform.position = chunkCenter + new Vector3(0f, 8f, -20f);
                cam.transform.LookAt(chunkCenter);
                Assert.IsTrue(layer.SubmitDrawCalls(cam, targetOnlyThisCamera: true));
                Assert.AreEqual(layer.TotalEntryCount, layer.LastVisibleInstanceCount);
                Assert.GreaterOrEqual(layer.LastDrawCallCount, 1);
                Assert.LessOrEqual(layer.LastDrawCallCount, 2);
                Assert.AreEqual(60f, instMat.GetFloat("_FadeStart"), 1e-4f);
                Assert.AreEqual(90f, instMat.GetFloat("_FadeEnd"), 1e-4f);

                // Camera looking 180 degrees away -> frustum culled completely.
                cam.transform.rotation = Quaternion.LookRotation(Vector3.back, Vector3.up);
                Assert.IsFalse(layer.SubmitDrawCalls(cam, targetOnlyThisCamera: true));
                Assert.AreEqual(0, layer.LastVisibleInstanceCount);
                Assert.AreEqual(0, layer.LastDrawCallCount);

                // Far camera beyond draw distance looking toward the chunk -> distance culled completely.
                cam.transform.position = chunkCenter + new Vector3(0f, 20f, -200f);
                cam.transform.LookAt(chunkCenter);
                Assert.IsFalse(layer.SubmitDrawCalls(cam, targetOnlyThisCamera: true));
                Assert.AreEqual(0, layer.LastVisibleInstanceCount);
                Assert.AreEqual(0, layer.LastDrawCallCount);
                Assert.AreEqual(layer.ActiveChunkCount, layer.LastCulledBucketCount);
            }

            Assert.IsTrue(crossProto == null, "Cross-quad prototype mesh must be destroyed on Dispose");
            Assert.IsTrue(vineProto == null, "Vine prototype mesh must be destroyed on Dispose");
            Assert.IsTrue(instMat == null, "Instanced material must be destroyed on Dispose");
            chunk.ReleaseResources(true);
        }
        finally
        {
            Object.DestroyImmediate(camGo);
            Object.DestroyImmediate(host);
        }
    }

    [Test]
    public void FoliageFxRespectsCapAndLandsOnSolidFloor()
    {
        var host = new GameObject("FoliageFxCapTestHost");
        try
        {
            var world = host.AddComponent<WorldGeneratorInit>();
            var chunkGo = new GameObject("TestChunk");
            chunkGo.transform.SetParent(host.transform, false);
            var chunk = chunkGo.AddComponent<Chunck>();
            chunk.size = 16;
            chunk.key = new Vector3Int(15, 0, 11);
            chunk.blocks = new NativeArray<byte>(16 * 16 * 16, Allocator.Persistent);

            for (int x = 0; x < 16; x++)
                for (int z = 0; z < 16; z++)
                    chunk.SetBlock(x, 14, z, (byte)BlockID.TOMB_MOSS);
            world.chuncks.Add(new Vector3(15, 0, 11), chunk);

            using (var layer = new VoxelFoliageLayer(world, host.transform, MapTerrainStyle.JungleShrine, 16, rule.seed))
            {
                var fx = layer.Fx;
                Assert.IsNotNull(fx);

                // First test grounded landing above solid floor at y=15.0.
                fx.Emit(248, 15, 184, new FoliagePlacement
                {
                    kind = FoliageKind.Grass,
                    scaleQ = 100,
                    widthQ = 100,
                    shade = 128
                }, ignoreDistanceCull: true);

                Assert.Greater(fx.Count, 0);
                for (int i = 0; i < 65; i++)
                {
                    fx.Tick(0.02f);
                    if (fx.Count == 0)
                        break;
                    var verts = fx.Mesh.vertices;
                    for (int v = 0; v < verts.Length; v++)
                        Assert.GreaterOrEqual(verts[v].y, 14.70f, "Airborne or landed shred clipped below floor slab");
                }

                // Stress cap across all plant kinds and vine faces.
                var kinds = new[] { FoliageKind.Grass, FoliageKind.Fern, FoliageKind.Reed, FoliageKind.HangingVine };
                for (int i = 0; i < 180; i++)
                {
                    fx.Emit(242 + (i % 12), 16, 178 + ((i / 12) % 12), new FoliagePlacement
                    {
                        kind = kinds[i % kinds.Length],
                        face = (byte)(i & 3),
                        scaleQ = 110,
                        widthQ = 105,
                        shade = (byte)(64 + (i % 180))
                    }, ignoreDistanceCull: true);
                }

                Assert.LessOrEqual(fx.Count, VoxelFoliageFx.MaxFragments, "FX pool must enforce hard fragment cap");
                fx.Tick(0.02f);
                Assert.LessOrEqual(fx.Mesh.vertexCount, VoxelFoliageFx.MaxFragments * 4);
            }

            chunk.ReleaseResources(true);
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    [Test]
    public void DryFoliageAtlasAndAllBiomeProfilesLoadCleanly()
    {
        var dryAtlas = Resources.Load<Texture2D>("DryFoliageAtlas");
        Assert.IsNotNull(dryAtlas, "DryFoliageAtlas texture missing from Resources");
        Assert.AreEqual(dryAtlas.width, dryAtlas.height, "2x2 dry foliage atlas must be square");

        Assert.IsFalse(VoxelFoliageLayer.SupportsStyle(MapTerrainStyle.NoVariantsGorge));
        Assert.IsFalse(VoxelFoliageLayer.SupportsStyle(MapTerrainStyle.ColdGlacier));
        Assert.IsFalse(VoxelFoliageLayer.SupportsStyle(MapTerrainStyle.HeightmapDefault));

        var supported = new[]
        {
            MapTerrainStyle.JungleShrine,
            MapTerrainStyle.Tomb,
            MapTerrainStyle.MoonlitValley,
            MapTerrainStyle.DesertCanyonConfrontation,
            MapTerrainStyle.RedRockCanyon,
            MapTerrainStyle.MiniPylons
        };
        foreach (var style in supported)
        {
            Assert.IsTrue(VoxelFoliageLayer.TryGetBiomeProfile(style, out var profile), $"Missing biome profile for {style}");
            Assert.IsNotNull(Resources.Load<Texture2D>(profile.atlasResource), $"Atlas {profile.atlasResource} missing for {style}");
            Assert.Greater(profile.drawDistance, profile.fadeStart, $"DrawDistance must exceed FadeStart for {style}");
        }
    }

    [Test]
    public void BiomeFoliageRulesProduceValidSupportedPlacementsAcrossMaps()
    {
        var tombCol = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        var valleyCol = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        var desertCol = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        var redCol = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        var pylonCol = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        try
        {
            new PrepareTombColumnsJob { mapWidth = 512, seed = 0x9E3779B9u ^ 5u, columns = tombCol }.Schedule(tombCol.Length, 256).Complete();
            new PrepareMoonlitValleyColumnsJob { mapWidth = 512, seed = 0x9E3779B9u ^ 6u, columns = valleyCol }.Schedule(valleyCol.Length, 256).Complete();
            new PrepareDesertConfrontationColumnsJob { mapWidth = 512, mapHeight = 512, heightMap = 50, seed = 0x9E3779B9u ^ 3u, columns = desertCol }.Schedule(desertCol.Length, 256).Complete();
            new PrepareRedRockCanyonColumnsJob { mapWidth = 512, mapHeight = 512, heightMap = 50, seed = 0x9E3779B9u ^ 4u, columns = redCol }.Schedule(redCol.Length, 256).Complete();
            new PrepareMiniPylonsColumnsJob { mapWidth = 512, mapHeight = 512, heightMap = 50, seed = 0x9E3779B9u ^ 2u, columns = pylonCol }.Schedule(pylonCol.Length, 256).Complete();

            Assert.Greater(CountValidPlacements(MapTerrainStyle.Tomb, tombCol, 0x9E3779B9u ^ 5u, 170, 330, 120, 390, 4, 46), 40);
            Assert.Greater(CountValidPlacements(MapTerrainStyle.MoonlitValley, valleyCol, 0x9E3779B9u ^ 6u, 180, 320, 120, 380, 8, 30), 20);
            Assert.Greater(CountValidPlacements(MapTerrainStyle.DesertCanyonConfrontation, desertCol, 0x9E3779B9u ^ 3u, 150, 350, 120, 390, 10, 30), 20);
            Assert.Greater(CountValidPlacements(MapTerrainStyle.RedRockCanyon, redCol, 0x9E3779B9u ^ 4u, 150, 350, 120, 390, 5, 30), 20);
            Assert.Greater(CountValidPlacements(MapTerrainStyle.MiniPylons, pylonCol, 0x9E3779B9u ^ 2u, 120, 310, 100, 260, 8, 28), 20);
        }
        finally
        {
            if (tombCol.IsCreated) tombCol.Dispose();
            if (valleyCol.IsCreated) valleyCol.Dispose();
            if (desertCol.IsCreated) desertCol.Dispose();
            if (redCol.IsCreated) redCol.Dispose();
            if (pylonCol.IsCreated) pylonCol.Dispose();
        }
    }

    static int CountValidPlacements(MapTerrainStyle style, NativeArray<MapColumnData> cols, uint seed, int x0, int x1, int z0, int z1, int y0, int y1)
    {
        var r = new VoxelWorldRule
        {
            mapWidth = 512,
            mapHeight = 512,
            heightMap = 50,
            heightWalls = 50,
            wallTopY = 64,
            size = 16,
            terrainStyle = (byte)style,
            seed = seed
        };
        int count = 0;
        for (int z = z0; z <= z1; z += 2)
        {
            for (int x = x0; x <= x1; x += 2)
            {
                for (int y = y0; y <= y1; y++)
                {
                    if (VoxelBlockSampler.SampleProceduralBlock(x, y, z, in r, in cols, default, default) != 0)
                        continue;

                    byte below = VoxelBlockSampler.SampleProceduralBlock(x, y - 1, z, in r, in cols, default, default);
                    byte posZ = VoxelBlockSampler.SampleProceduralBlock(x, y, z + 1, in r, in cols, default, default);
                    byte negZ = VoxelBlockSampler.SampleProceduralBlock(x, y, z - 1, in r, in cols, default, default);
                    byte posX = VoxelBlockSampler.SampleProceduralBlock(x + 1, y, z, in r, in cols, default, default);
                    byte negX = VoxelBlockSampler.SampleProceduralBlock(x - 1, y, z, in r, in cols, default, default);
                    if (below == 0 && posZ == 0 && negZ == 0 && posX == 0 && negX == 0)
                        continue;

                    FoliagePlacement p = style == MapTerrainStyle.Tomb
                        ? BiomeFoliageRules.SampleTomb(x, y, z, below, posZ, negZ, posX, negX, seed)
                        : style == MapTerrainStyle.MoonlitValley
                            ? BiomeFoliageRules.SampleMoonlitValley(x, y, z, below, posZ, negZ, posX, negX, seed)
                            : style == MapTerrainStyle.DesertCanyonConfrontation
                                ? BiomeFoliageRules.SampleDesertCanyon(x, y, z, below, posZ, negZ, posX, negX, seed)
                                : style == MapTerrainStyle.RedRockCanyon
                                    ? BiomeFoliageRules.SampleRedRockCanyon(x, y, z, below, posZ, negZ, posX, negX, seed)
                                    : BiomeFoliageRules.SampleMiniPylons(x, y, z, below, posZ, negZ, posX, negX, seed);

                    if (p.kind == FoliageKind.None)
                        continue;

                    if (p.kind == FoliageKind.HangingVine)
                    {
                        byte wall = p.face == 0 ? posZ : p.face == 1 ? negZ : p.face == 2 ? posX : negX;
                        Assert.AreNotEqual(0, wall, $"{style} hanging vine without wall at ({x},{y},{z})");
                    }
                    else
                    {
                        Assert.AreNotEqual(0, below, $"{style} grounded plant above air at ({x},{y},{z})");
                    }
                    count++;
                }
            }
        }
        Debug.Log($"Foliage test {style}: validSampled={count}");
        return count;
    }

    [Test]
    public void DryBiomeFoliageFxEmitsValidShredsForAllKinds()
    {
        var host = new GameObject("DryFxTestHost");
        try
        {
            var world = host.AddComponent<WorldGeneratorInit>();
            using (var layer = new VoxelFoliageLayer(world, host.transform, MapTerrainStyle.DesertCanyonConfrontation, 16, 42u))
            {
                var tex = layer.Material.GetTexture("_BaseMap");
                Assert.IsNotNull(tex);
                Assert.AreEqual("DryFoliageAtlas", tex.name);

                var fx = layer.Fx;
                var kinds = new[] { FoliageKind.Grass, FoliageKind.Fern, FoliageKind.Reed, FoliageKind.HangingVine };
                for (int i = 0; i < kinds.Length; i++)
                {
                    fx.Emit(250 + i, 18, 250, new FoliagePlacement
                    {
                        kind = kinds[i],
                        face = (byte)i,
                        scaleQ = 100,
                        widthQ = 100,
                        shade = 128
                    }, ignoreDistanceCull: true);
                }

                Assert.Greater(fx.Count, 15);
                fx.Tick(0.03f);
                var verts = fx.Mesh.vertices;
                var norms = fx.Mesh.normals;
                var uvs = fx.Mesh.uv;
                Assert.Greater(verts.Length, 0);
                for (int i = 0; i < verts.Length; i++)
                {
                    Assert.IsTrue(IsFinite(verts[i]));
                    Assert.IsTrue(IsFinite(norms[i]));
                    Assert.GreaterOrEqual(uvs[i].x, 0f);
                    Assert.LessOrEqual(uvs[i].x, 1f);
                    Assert.GreaterOrEqual(uvs[i].y, 0f);
                    Assert.LessOrEqual(uvs[i].y, 1f);
                }
            }
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    static bool IsFinite(Vector3 v)
    {
        return !(float.IsNaN(v.x) || float.IsInfinity(v.x)
              || float.IsNaN(v.y) || float.IsInfinity(v.y)
              || float.IsNaN(v.z) || float.IsInfinity(v.z));
    }
}
