using System.Collections.Generic;
using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

public class ChunkDrawDistanceTests
{
    bool hadSavedPref;
    int savedPrefValue;
    float savedTimeScale;

    [SetUp]
    public void SetUp()
    {
        hadSavedPref = PlayerPrefs.HasKey(ChunkDrawDistanceSettings.PrefKey);
        savedPrefValue = PlayerPrefs.GetInt(ChunkDrawDistanceSettings.PrefKey, 0);
        savedTimeScale = Time.timeScale;
        Time.timeScale = 1f;
    }

    [TearDown]
    public void TearDown()
    {
        Time.timeScale = savedTimeScale;
        if (hadSavedPref)
            PlayerPrefs.SetInt(ChunkDrawDistanceSettings.PrefKey, savedPrefValue);
        else
            PlayerPrefs.DeleteKey(ChunkDrawDistanceSettings.PrefKey);
        PlayerPrefs.Save();
        ChunkDrawDistanceSettings.ReadSettings();
    }

    [Test]
    public void SqrDistanceToChunkBounds_MatchesExactBoundsAndXOffset()
    {
        var chunkMin = new Vector3(16f, 0f, 32f);
        const int size = 16;

        // Mesh vertices span [15..31] in X, [0..16] in Y, [32..48] in Z.
        Assert.AreEqual(0f, ChunkDrawDistanceController.SqrDistanceToChunkBounds(new Vector3(15.5f, 8f, 40f), chunkMin, size), 1e-4f);
        Assert.AreEqual(0f, ChunkDrawDistanceController.SqrDistanceToChunkBounds(new Vector3(31f, 16f, 48f), chunkMin, size), 1e-4f);
        Assert.AreEqual(25f, ChunkDrawDistanceController.SqrDistanceToChunkBounds(new Vector3(10f, 8f, 40f), chunkMin, size), 1e-4f);
        Assert.AreEqual(100f, ChunkDrawDistanceController.SqrDistanceToChunkBounds(new Vector3(41f, 8f, 40f), chunkMin, size), 1e-4f);
    }

    [Test]
    public void Controller_CullsOnlyRendererPreservingBlocksAndCollider()
    {
        var root = new GameObject("DrawDistanceTestRoot");
        var nearMesh = CreateDummyTriangleMesh();
        var farMesh = CreateDummyTriangleMesh();
        Chunck nearChunk = CreateTestChunk(root.transform, new Vector3Int(0, 0, 0), 16, nearMesh, blockId: 5);
        Chunck farChunk = CreateTestChunk(root.transform, new Vector3Int(20, 0, 0), 16, farMesh, blockId: 9);

        try
        {
            ChunkDrawDistanceSettings.SaveMode((int)ChunkDrawDistanceMode.Near);
            using var controller = new ChunkDrawDistanceController(null, manageShadowDistance: false);
            controller.RegisterChunk(nearChunk);
            controller.RegisterChunk(farChunk);

            controller.ForceSetDistancesForTest(100f, 80f, 70f, new Vector3(8f, 8f, 8f));

            Assert.IsTrue(nearChunk.renderer.enabled, "Near chunk renderer should be enabled");
            Assert.IsFalse(farChunk.renderer.enabled, "Far chunk renderer should be disabled beyond draw distance");

            // Chunk blocks, mesh, and collider stay intact so physics/pathfinding/destruction keep working.
            Assert.IsTrue(farChunk.blocks.IsCreated);
            Assert.AreEqual(9, farChunk.GetBlock(0, 0, 0));
            Assert.AreSame(farMesh, farChunk.meshFilter.sharedMesh);
            Assert.AreSame(farMesh, farChunk.collider.sharedMesh);

            // Hysteresis band (+4m): moving just past 100m (102m away) keeps visible once shown.
            controller.UpdateVisibilityForPosition(new Vector3(319f, 8f, 8f)); // far chunk covers [319..335] -> inside (0m)
            Assert.IsTrue(farChunk.renderer.enabled, "Far chunk should become visible when camera approaches");

            controller.UpdateVisibilityForPosition(new Vector3(217f, 8f, 8f)); // 319 - 217 = 102m (within 104m hysteresis)
            Assert.IsTrue(farChunk.renderer.enabled, "Chunk inside hysteresis margin should not flicker off");

            controller.UpdateVisibilityForPosition(new Vector3(210f, 8f, 8f)); // 319 - 210 = 109m (> 104m hysteresis)
            Assert.IsFalse(farChunk.renderer.enabled, "Chunk beyond hysteresis margin should hide");
        }
        finally
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(nearMesh);
            Object.DestroyImmediate(farMesh);
        }
    }

    [Test]
    public void EmptyGeometryChunk_NeverEnablesRendererWhenEnteringRange()
    {
        var root = new GameObject("EmptyChunkTestRoot");
        var emptyChunk = CreateTestChunk(root.transform, new Vector3Int(0, 0, 0), 16, null, blockId: 0);

        try
        {
            using var controller = new ChunkDrawDistanceController(null, manageShadowDistance: false);
            controller.RegisterChunk(emptyChunk);

            controller.ForceSetDistancesForTest(160f, 85f, 72f, new Vector3(8f, 8f, 8f));
            Assert.IsFalse(emptyChunk.renderer.enabled, "Chunk without mesh geometry must stay disabled even at 0m");

            var mesh = CreateDummyTriangleMesh();
            emptyChunk.meshFilter.sharedMesh = mesh;
            emptyChunk.collider.sharedMesh = mesh;
            emptyChunk.SetGeometryState(true);
            Assert.IsTrue(emptyChunk.renderer.enabled, "Chunk inside draw distance should enable once geometry exists");

            Object.DestroyImmediate(mesh);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    sealed class DummyQueueOwner : ChunkMeshQueue.IOwner
    {
        public readonly Dictionary<int3, Chunck> Chunks = new Dictionary<int3, Chunck>();
        public Mesh MeshToReturn;

        public bool TryGetChunk(int3 key, out Chunck chunk) => Chunks.TryGetValue(key, out chunk);

        public bool BuildAndUploadChunkMesh(Chunck chunk, out Mesh builtMesh, out bool hasGeometry)
        {
            builtMesh = MeshToReturn;
            hasGeometry = builtMesh != null;
            return true;
        }
    }

    [Test]
    public void ChunkMeshQueueFlushImmediate_KeepsOutOfRangeChunkHiddenWhileUpdatingCollider()
    {
        var root = new GameObject("QueueCullTestRoot");
        var initialMesh = CreateDummyTriangleMesh();
        var rebuiltMesh = CreateDummyTriangleMesh();
        var chunk = CreateTestChunk(root.transform, new Vector3Int(20, 0, 0), 16, initialMesh, blockId: 4);

        try
        {
            var owner = new DummyQueueOwner { MeshToReturn = rebuiltMesh };
            owner.Chunks[new int3(20, 0, 0)] = chunk;

            using var queue = new ChunkMeshQueue(owner);
            using var controller = new ChunkDrawDistanceController(null, manageShadowDistance: false);
            controller.RegisterChunk(chunk);
            controller.ForceSetDistancesForTest(100f, 80f, 70f, Vector3.zero);
            Assert.IsFalse(chunk.renderer.enabled);

            queue.FlushImmediate(chunk);

            Assert.AreSame(rebuiltMesh, chunk.meshFilter.sharedMesh);
            Assert.AreSame(rebuiltMesh, chunk.collider.sharedMesh);
            Assert.IsFalse(chunk.renderer.enabled, "Rebuilding an out-of-range chunk must not re-enable its renderer");
        }
        finally
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(initialMesh);
            Object.DestroyImmediate(rebuiltMesh);
        }
    }

    [Test]
    public void Atmosphere_ScalesAndRestoresFogWithDrawDistance()
    {
        bool prevFog = RenderSettings.fog;
        FogMode prevMode = RenderSettings.fogMode;
        float prevStart = RenderSettings.fogStartDistance;
        float prevEnd = RenderSettings.fogEndDistance;

        var host = new GameObject("AtmosphereTestHost");
        var atmosphere = host.AddComponent<Transform>();
        var controller = new ConfrontationAtmosphere();
        try
        {
            controller.ApplyDesertCanyon(atmosphere);
            Assert.AreEqual(480f, RenderSettings.fogEndDistance, 1e-3f);
            Assert.AreEqual(135f, RenderSettings.fogStartDistance, 1e-3f);

            controller.ApplyDrawDistance(200f);
            Assert.LessOrEqual(RenderSettings.fogEndDistance, 200f);
            Assert.Less(RenderSettings.fogStartDistance, RenderSettings.fogEndDistance);

            controller.ApplyDrawDistance(float.PositiveInfinity);
            Assert.AreEqual(480f, RenderSettings.fogEndDistance, 1e-3f);
            Assert.AreEqual(135f, RenderSettings.fogStartDistance, 1e-3f);
        }
        finally
        {
            controller.Restore();
            Object.DestroyImmediate(host);
        }

        Assert.AreEqual(prevFog, RenderSettings.fog);
        Assert.AreEqual(prevMode, RenderSettings.fogMode);
        Assert.AreEqual(prevStart, RenderSettings.fogStartDistance, 1e-3f);
        Assert.AreEqual(prevEnd, RenderSettings.fogEndDistance, 1e-3f);
    }

    [Test]
    public void Controller_CapsAndRestoresFoliageDrawDistance()
    {
        var host = new GameObject("FoliageCapTestHost");
        var world = host.AddComponent<WorldGeneratorInit>();
        try
        {
            using var foliage = new VoxelFoliageLayer(world, host.transform, MapTerrainStyle.JungleShrine, 16, 123u);
            float baseDraw = foliage.DrawDistance;
            float baseFade = foliage.FadeStartDistance;

            ChunkDrawDistanceSettings.SaveMode((int)ChunkDrawDistanceMode.Near);
            using var controller = new ChunkDrawDistanceController(null, manageShadowDistance: false);
            controller.AttachFoliageLayer(foliage);
            Assert.LessOrEqual(foliage.DrawDistance, 72f + 1e-3f);
            Assert.Less(foliage.FadeStartDistance, foliage.DrawDistance);

            controller.ForceSetDistancesForTest(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, Vector3.zero);
            Assert.AreEqual(baseDraw, foliage.DrawDistance, 1e-3f);
            Assert.AreEqual(baseFade, foliage.FadeStartDistance, 1e-3f);
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    [Test]
    public void AutoAdaptation_RespondsOnlyToSustainedFpsChanges()
    {
        ChunkDrawDistanceSettings.SaveMode((int)ChunkDrawDistanceMode.Auto);
        using var controller = new ChunkDrawDistanceController(null, manageShadowDistance: false);

        int initialTier = controller.ActiveTier;
        controller.NotifyWorldReady();

        // Warmup window (2s) must ignore low FPS.
        for (int i = 0; i < 60; i++)
            controller.TickAdaptation(1f / 30f, isWorldReady: true, isGameplayActive: true);
        Assert.AreEqual(initialTier, controller.ActiveTier);

        // Two consecutive low-FPS (~30 FPS) seconds drop tier by 1.
        for (int s = 0; s < 2; s++)
        {
            for (int f = 0; f < 31; f++)
                controller.TickAdaptation(1f / 30f, isWorldReady: true, isGameplayActive: true);
        }
        Assert.AreEqual(initialTier - 1, controller.ActiveTier);

        // Five consecutive high-FPS (~60 FPS) seconds raise tier back by 1.
        for (int s = 0; s < 5; s++)
        {
            for (int f = 0; f < 61; f++)
                controller.TickAdaptation(1f / 60f, isWorldReady: true, isGameplayActive: true);
        }
        Assert.AreEqual(initialTier, controller.ActiveTier);
    }

    [Test]
    public void AutoAdaptation_LetsBudgetSlowDownOnlyAtTheLowestTier()
    {
        ChunkDrawDistanceSettings.SaveMode((int)ChunkDrawDistanceMode.Auto);
        using var controller = new ChunkDrawDistanceController(null, manageShadowDistance: false);
        Assert.IsFalse(controller.MayDropTier, "The map is still loading");

        controller.NotifyWorldReady();
        for (int i = 0; i < 600 && controller.ActiveTier > (int)ChunkDrawDistanceMode.Near; i++)
        {
            Assert.IsTrue(controller.MayDropTier);
            controller.TickAdaptation(1f / 30f, isWorldReady: true, isGameplayActive: true);
        }
        Assert.AreEqual((int)ChunkDrawDistanceMode.Near, controller.ActiveTier);
        Assert.IsFalse(controller.MayDropTier);
    }

    // distance, view depth, current level, expected level. Simplified from 60 m, fog ends at 154 m.
    [TestCase(40f, 40f, "Full", "Full")]
    [TestCase(61f, 61f, "Full", "Full", TestName = "CharacterDetail_KeepsFullDetailOnTheBorder")]
    [TestCase(61f, 61f, "Reduced", "Reduced", TestName = "CharacterDetail_KeepsReducedDetailOnTheBorder")]
    [TestCase(80f, 80f, "Full", "Reduced")]
    [TestCase(170f, 130f, "Reduced", "Reduced", TestName = "CharacterDetail_StaysVisibleWhereFogIsThinAtTheScreenEdge")]
    [TestCase(160f, 160f, "Reduced", "Hidden")]
    [TestCase(155f, 155f, "Hidden", "Hidden")]
    [TestCase(200f, -200f, "Reduced", "Reduced")]
    public void CharacterDetail_PicksLevelByDistanceAndFog(float distance, float depth, string current, string expected)
    {
        var type = typeof(Character).Assembly.GetType("CharacterDetail");
        var level = type.GetNestedType("Level", System.Reflection.BindingFlags.NonPublic);
        var result = type.GetMethod("LevelFor", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            .Invoke(null, new[] { distance, depth, 60f, 154f, System.Enum.Parse(level, current) });
        Assert.AreEqual(expected, result.ToString());
    }

    static Chunck CreateTestChunk(Transform parent, Vector3Int key, int size, Mesh mesh, byte blockId)
    {
        var go = new GameObject($"Chunk_{key.x}_{key.y}_{key.z}");
        go.transform.SetParent(parent, false);
        go.transform.position = new Vector3(key.x * size, key.y * size, key.z * size);

        var chunk = go.AddComponent<Chunck>();
        chunk.renderer = go.AddComponent<MeshRenderer>();
        chunk.meshFilter = go.AddComponent<MeshFilter>();
        chunk.collider = go.AddComponent<MeshCollider>();
        chunk.size = size;
        chunk.key = key;
        chunk.pos = go.transform.position;
        chunk.blocks = new NativeArray<byte>(size * size * size, Allocator.Persistent);
        if (blockId != 0)
            chunk.SetBlock(0, 0, 0, blockId);

        chunk.meshFilter.sharedMesh = mesh;
        chunk.collider.sharedMesh = mesh;
        chunk.SetGeometryState(mesh != null);
        return chunk;
    }

    static Mesh CreateDummyTriangleMesh()
    {
        var mesh = new Mesh
        {
            vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
            triangles = new[] { 0, 1, 2 }
        };
        mesh.RecalculateBounds();
        return mesh;
    }
}
