using System;
using System.Linq;
using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public class NavigationMapTests
{
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    [TestCase(7)]
    public void BasesConnectedInBothDirections(int index)
    {
        const string path = "Assets/Scenes/Game.unity";
        var scene = SceneManager.GetSceneByPath(path);
        bool preview = !scene.isLoaded;
        if (preview) scene = EditorSceneManager.OpenPreviewScene(path);
        try
        {
            var world = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<WorldGeneratorInit>(true)).Single();
            var manager = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<GameManager>(true)).Single();
            var serialized = new UnityEditor.SerializedObject(manager);
            var data = world.maps[index];
            var settings = Resources.Load<NavigationSettings>("NavigationSettings");
            using var nav = new SurfaceNavigator(data.map.width, data.map.height, settings.fineStep, settings.adaptive);
            Generate(nav, world, data, index);
            nav.Sample(0, nav.field.floors.Length);
            var a = OnGround(nav.field, data.spawnTeamOne.position);
            var b = OnGround(nav.field, data.spawnTeamTwo.position);
            for (int team = 0; team < 2; team++)
            {
                var prefab = (Character)serialized.FindProperty(team == 0 ? "aiCharacterPrefab" : "aiNoobPrefab").objectReferenceValue;
                var body = PathfinderAgent.BodyFor(prefab.GetComponent<CharacterController>(), prefab.GetComponent<MoveComponent>());
                var centre = team == 0 ? data.spawnTeamOne.position : data.spawnTeamTwo.position;
                using var occupied = new NativeList<float3>(16, Allocator.TempJob);
                using var spawnResult = new NativeReference<float3>(Allocator.TempJob);
                // Worst case: all eleven random choices coincide on the same frame.
                int count = serialized.FindProperty("teamSize").intValue;
                for (int i = 0; i < count; i++)
                {
                    new BotSpawnPoints
                    {
                        field = nav.field, body = body, centre = centre, offset = new float2(9, 3),
                        occupied = occupied.AsArray(), result = spawnResult
                    }.Run();
                    float3 spawn = spawnResult.Value;
                    Assert.IsTrue(math.all(math.isfinite(spawn)));
                    Assert.AreEqual(centre.y, spawn.y);
                    Assert.LessOrEqual(Vector3.Distance(centre, spawn), BotSpawnPoints.Radius);
                    foreach (var previous in occupied) Assert.GreaterOrEqual(Vector3.Distance(previous, spawn), 2);
                    occupied.Add(spawn);
                }
                var request = new RouteQuery { start = team == 0 ? a : b, target = team == 0 ? b : a, body = body, costs = settings.Costs(0), range = 5 };
                nav.Begin(request, team);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (nav.Advance(128) == RouteState.Running) { }
                timer.Stop();
                Debug.Log($"{data.name}, team {team}, {nav.State}, {nav.job.result.Length} points, {nav.job.visits.Length} visits, {timer.Elapsed.TotalMilliseconds:F2} ms");
                Assert.AreEqual(RouteState.Found, nav.State, $"{data.name} team {team}, {request.start} to {request.target}");
                // Measure reuse separately from the first search, which also fills the edge cache.
                timer.Restart();
                for (int i = 0; i < 3; i++)
                {
                    nav.Begin(request, team);
                    while (nav.Advance(settings.expansionsPerSlice) == RouteState.Running) { }
                }
                timer.Stop();
                Assert.AreEqual(RouteState.Found, nav.State);
                Debug.Log($"{data.name}, team {team}, warm search {timer.Elapsed.TotalMilliseconds / 3:F2} ms");
                float3 last = request.start;
                for (int i = nav.job.result.Length - 1; i >= 0; i--)
                {
                    var p = nav.job.result[i];
                    Assert.AreEqual(p.arrival, nav.field.Transition(last, p.position, body));
                    last = p.position;
                }
                foreach (var spawn in occupied)
                {
                    request.start = OnGround(nav.field, spawn);
                    request.range = prefab.distanceToAtttack - 1;
                    nav.Begin(request, team);
                    while (nav.Advance(settings.expansionsPerSlice) == RouteState.Running) { }
                    Assert.AreEqual(RouteState.Found, nav.State, $"{data.name}: no exit at {request.start}");
                }
            }
            if (index == 0)
            {
                int col = nav.field.Index(252 / nav.field.step, 252 / nav.field.step);
                Assert.GreaterOrEqual(math.countbits(nav.field.floors[col]), 2, "Bridge and route below must survive sampling");
            }
        }
        finally
        {
            if (preview) EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    static float3 OnGround(SurfaceField field, Vector3 spawn)
    {
        int x = Mathf.FloorToInt(spawn.x), z = Mathf.FloorToInt(spawn.z);
        ulong s = field.Blocks(x, z) | field.Blocks(x - 1, z) | field.Blocks(x, z - 1) | field.Blocks(x - 1, z - 1);
        return new float3(spawn.x, 64 - math.lzcnt(s), spawn.z);
    }

    // Only sample block jobs, without instantiating the scene, colliders or players.
    static void Generate(SurfaceNavigator nav, WorldGeneratorInit world, WorldGeneratorInit.MapData data, int index)
    {
        int w = nav.field.width, d = nav.field.depth, h = world.heightMap, size = w / world.chunkCount;
        uint seed = 0x9E3779B9u ^ (uint)index;
        using var cols = new NativeArray<MapColumnData>(w * d, Allocator.TempJob);
        var style = data.terrainStyle;
        if (style == MapTerrainStyle.NoVariantsGorge)
            new PrepareNoVariantsGorgeColumnsJob { mapWidth = w, mapHeight = d, heightMap = h, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        else if (style == MapTerrainStyle.DesertCanyonConfrontation)
            new PrepareDesertConfrontationColumnsJob { mapWidth = w, mapHeight = d, heightMap = h, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        else if (style == MapTerrainStyle.MoonlitValley)
            new PrepareMoonlitValleyColumnsJob { mapWidth = w, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        else if (style == MapTerrainStyle.Tomb)
            new PrepareTombColumnsJob { mapWidth = w, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        else if (style == MapTerrainStyle.RedRockCanyon)
            new PrepareRedRockCanyonColumnsJob { mapWidth = w, mapHeight = d, heightMap = h, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        else if (style == MapTerrainStyle.MiniPylons)
            new PrepareMiniPylonsColumnsJob { mapWidth = w, mapHeight = d, heightMap = h, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        else if (style == MapTerrainStyle.JungleShrine)
            new PrepareJungleShrineColumnsJob { mapWidth = w, mapHeight = d, heightMap = h, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        else if (style == MapTerrainStyle.ColdGlacier)
        {
            using var pixels = new NativeArray<Color32>(data.map.GetPixels32(), Allocator.TempJob);
            new PrepareColdGlacierColumnsJob { mapPixels = pixels, mapWidth = w, mapHeight = d, heightMap = h, seed = seed, columns = cols }.Schedule(w * d, 256).Complete();
        }
        else
        {
            using var pixels = new NativeArray<Color32>(data.map.GetPixels32(), Allocator.TempJob);
            new PrepareMapColumnsJob { mapPixels = pixels, heightMap = h, columns = cols }.Schedule(w * d, 256).Complete();
        }
        var set = data.blockSet;
        using var main = new NativeArray<byte>(Array.ConvertAll(set.mainIDs, b => (byte)b), Allocator.TempJob);
        using var blue = new NativeArray<byte>(Array.ConvertAll(set.bluePixelBlocks, b => (byte)b), Allocator.TempJob);
        using var blocks = new NativeArray<byte>(size * size * size, Allocator.TempJob);
        using var flags = new NativeArray<byte>(2, Allocator.TempJob);
        var rule = new VoxelWorldRule
        {
            mapWidth = w,
            mapHeight = d,
            heightMap = h,
            size = size,
            heightWalls = world.heightWalls,
            wallTopY = ((world.heightWalls + size - 1) / size) * size,
            seed = seed,
            terrainStyle = (byte)style,
            bottomBlock = (byte)set.bottom,
            greenBlock = (byte)set.greenPixel,
            redBlock = (byte)set.redPixel
        };
        for (int z = 0; z < d; z += size)
            for (int x = 0; x < w; x += size)
                for (int y = 0; y < h; y += size)
                {
                    var origin = new int3(x, y, z);
                    new GenerateChunkBlocksJob
                    {
                        chunkWorldOrigin = origin,
                        rule = rule,
                        columns = cols,
                        mainIds = main,
                        blueIds = blue,
                        blocks = blocks,
                        flags = flags
                    }.Run();
                    if (flags[0] != 0)
                        new PackNavigationChunk
                        {
                            origin = origin,
                            blocks = blocks,
                            solid = nav.field.solid,
                            width = w,
                            depth = d,
                            size = size,
                            height = h
                        }.Run();
                }
    }
}
