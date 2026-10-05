using System;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Debug = UnityEngine.Debug;
using Is = UnityEngine.TestTools.Constraints.Is;
using Random = System.Random;

public class FindPathJobTests
{
    // Размеры сетки как у Pathfinder в сцене Game
    const int SceneWidth = 512;
    const int SceneHeight = 76;
    const int SceneStartY = 0;
    const int ScenePointSize = 12;

    [Test]
    public void RandomGrids_SameAsLegacySearch()
    {
        var random = new Random(12345);
        var compared = 0;
        var withPath = 0;

        for (int iteration = 0; iteration < 300; iteration++)
        {
            var pointWidth = random.Next(0, 2) == 0 ? 8 : 12;
            var pointHeight = random.Next(0, 2) == 0 ? 8 : 12;
            var startY = random.Next(0, 3) * 5;
            var width = pointWidth * random.Next(2, 12) + random.Next(0, pointWidth);
            var height = startY + pointHeight * random.Next(1, 6) + random.Next(0, pointHeight);

            using var grid = new PathGrid(width, height, startY, pointWidth, pointHeight);
            if (iteration % 2 == 0)
                FillRandomTerrain(grid, random, 0.1);
            else
                FillSmoothTerrain(grid, random, 0.05);

            if (!HasAvailable(grid))
                continue;

            using var batch = new PathSearchBatch(grid, 4);
            var agents = new Vector3[batch.Capacity];
            var targets = new Vector3[batch.Capacity];
            for (int s = 0; s < batch.Capacity; s++)
            {
                agents[s] = RandomPosition(grid, random);
                targets[s] = RandomPosition(grid, random);
                batch.Schedule(agents[s], targets[s]);
            }
            batch.Complete();

            for (int s = 0; s < batch.Capacity; s++)
            {
                var expected = LegacyPathSearch.FindPath(grid, width, height, startY, pointWidth, pointHeight, agents[s], targets[s]);
                var actual = ReadPath(batch, s);

                Assert.AreEqual(expected, actual, $"Итерация {iteration}, поиск {s}: сетка {grid.size}, бот {agents[s]}, цель {targets[s]}");

                compared++;
                if (expected.Count > 1)
                    withPath++;
            }
        }

        Debug.Log($"Сравнено путей: {compared}, из них длиннее одной точки: {withPath}");
        Assert.Greater(withPath, compared / 4, "Слишком мало настоящих путей — тест ничего не проверяет");
    }

    [Test]
    public void SceneSizedGrid_SameAsLegacySearch()
    {
        var random = new Random(777);

        using var grid = CreateSceneGrid();
        FillSmoothTerrain(grid, random, 0.02);

        using var batch = new PathSearchBatch(grid, 3);
        var agents = new Vector3[batch.Capacity];
        var targets = new Vector3[batch.Capacity];
        for (int s = 0; s < batch.Capacity; s++)
        {
            agents[s] = RandomPosition(grid, random);
            targets[s] = RandomPosition(grid, random);
            batch.Schedule(agents[s], targets[s]);
        }
        batch.Complete();

        for (int s = 0; s < batch.Capacity; s++)
        {
            var expected = LegacyPathSearch.FindPath(grid, SceneWidth, SceneHeight, SceneStartY, ScenePointSize, ScenePointSize, agents[s], targets[s]);
            Assert.AreEqual(expected, ReadPath(batch, s), $"Поиск {s}: бот {agents[s]}, цель {targets[s]}");
        }
    }

    [Test]
    public void PointInAir_IsNotAvailable()
    {
        using var grid = new PathGrid(24, 24, 0, 12, 12);
        int Index(int x, int y, int z) => PathGridMath.GetIndex(new int3(x, y, z), grid.size);

        grid.SetSolid(Index(1, 0, 1), true);

        Assert.IsTrue(grid.IsAvailable(Index(0, 0, 0)), "Свободная точка нижнего слоя доступна");
        Assert.IsFalse(grid.IsAvailable(Index(0, 1, 0)), "Точка над свободной висит в воздухе");
        Assert.IsFalse(grid.IsAvailable(Index(1, 0, 1)), "Занятая точка недоступна");
        Assert.IsTrue(grid.IsAvailable(Index(1, 1, 1)), "Точка прямо над занятой доступна");
        Assert.IsFalse(grid.IsAvailable(Index(1, 2, 1)), "Точка над доступной висит в воздухе");
    }

    [Test]
    public void AgentNearTarget_EmptyPath()
    {
        using var grid = new PathGrid(120, 0, 0, 12, 12);
        using var batch = new PathSearchBatch(grid, 1);

        batch.Schedule(new Vector3(61, 0, 59), new Vector3(59, 0, 61));
        batch.Complete();

        Assert.AreEqual(0, batch.GetPathLength(0));
    }

    [Test]
    public void FlatGround_PathGoesFromAgentToTarget()
    {
        using var grid = new PathGrid(120, 0, 0, 12, 12);
        using var batch = new PathSearchBatch(grid, 1);
        int Index(int x, int z) => PathGridMath.GetIndex(new int3(x, 0, z), grid.size);

        batch.Schedule(new Vector3(5, 0, 5), new Vector3(115, 0, 115));
        batch.Complete();

        var path = ReadPath(batch, 0);

        // Поиск в ширину по диагоналям: от (0, 0) до (10, 10) десять шагов, точка у цели в путь не входит
        Assert.AreEqual(10, path.Count);
        Assert.AreEqual(Index(0, 0), path[0], "Путь начинается с точки у бота");
        AssertNeighbours(grid, path);
        AssertNeighbours(grid, new List<int> { path[path.Count - 1], Index(10, 10) });
    }

    [Test]
    public void WallWithGap_PathGoesThroughGap()
    {
        using var grid = new PathGrid(120, 12, 0, 12, 12);
        using var batch = new PathSearchBatch(grid, 1);
        int Index(int x, int y, int z) => PathGridMath.GetIndex(new int3(x, y, z), grid.size);

        // Стена во всю высоту поперёк x = 5 с проходом внизу на z = 8
        for (int z = 0; z < grid.size.z; z++)
        {
            if (z == 8)
                continue;

            grid.SetSolid(Index(5, 0, z), true);
            grid.SetSolid(Index(5, 1, z), true);
        }

        batch.Schedule(new Vector3(0, 0, 0), new Vector3(120, 0, 0));
        batch.Complete();

        var path = ReadPath(batch, 0);

        Assert.Contains(Index(5, 0, 8), path, "Путь идёт через проход");
        AssertNeighbours(grid, path);
        foreach (var point in path)
        {
            Assert.IsTrue(grid.IsAvailable(point), $"Точка {PathGridMath.GetCell(point, grid.size)} недоступна");
        }
    }

    [Test]
    public void ClosedWall_OnlyPointNearAgent()
    {
        using var grid = new PathGrid(120, 12, 0, 12, 12);
        using var batch = new PathSearchBatch(grid, 1);
        int Index(int x, int y, int z) => PathGridMath.GetIndex(new int3(x, y, z), grid.size);

        for (int z = 0; z < grid.size.z; z++)
        {
            grid.SetSolid(Index(5, 0, z), true);
            grid.SetSolid(Index(5, 1, z), true);
        }

        batch.Schedule(new Vector3(0, 0, 0), new Vector3(120, 0, 0));
        batch.Complete();

        // Как в старом BuildPath: до бота не дошли, в пути только точка у бота,
        // а PathfinderAgent.SetPath её потом отрезает
        Assert.AreEqual(new List<int> { Index(0, 0, 0) }, ReadPath(batch, 0));
    }

    [Test]
    public void Search_DoesNotAllocateGCMemory()
    {
        using var grid = CreateSceneGrid();
        FillSmoothTerrain(grid, new Random(1), 0.02);
        using var batch = new PathSearchBatch(grid, 2);

        var agentPos = new Vector3(10, 5, 10);
        var targetPos = new Vector3(400, 5, 400);

        void Search()
        {
            batch.Schedule(agentPos, targetPos);
            batch.Schedule(targetPos, agentPos);
            batch.Complete();
            for (int s = 0; s < batch.ScheduledCount; s++)
            {
                for (int i = 0; i < batch.GetPathLength(s); i++)
                {
                    batch.GetPathPoint(s, i);
                }
            }
            batch.Clear();
        }

        // Прогрев: компиляция Burst и кэш данных о задаче
        Search();

        Assert.That(() => Search(), Is.Not.AllocatingGCMemory());
    }

    [Test]
    public void SceneSizedGrid_Timing()
    {
        var random = new Random(42);

        using var grid = CreateSceneGrid();
        FillSmoothTerrain(grid, random, 0.02);
        using var batch = new PathSearchBatch(grid, 2);

        var positions = new Vector3[400];
        for (int i = 0; i < positions.Length; i++)
        {
            positions[i] = RandomPosition(grid, random);
        }

        batch.Schedule(positions[0], positions[1]);
        batch.Complete();
        batch.Clear();

        var totalLength = 0;
        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i < positions.Length; i += 4)
        {
            batch.Schedule(positions[i], positions[i + 1]);
            batch.Schedule(positions[i + 2], positions[i + 3]);
            batch.Complete();
            totalLength += batch.GetPathLength(0) + batch.GetPathLength(1);
            batch.Clear();
        }
        stopwatch.Stop();

        var searches = positions.Length / 2;
        Debug.Log($"Сетка {grid.size} ({grid.count} точек), Burst включён: {BurstCompiler.IsEnabled}. " +
                  $"{searches} поисков по два параллельно: {stopwatch.Elapsed.TotalMilliseconds:F1} мс, " +
                  $"{stopwatch.Elapsed.TotalMilliseconds / searches:F3} мс на поиск, средняя длина пути {(float)totalLength / searches:F1}");
    }

    static PathGrid CreateSceneGrid()
    {
        return new PathGrid(SceneWidth, SceneHeight, SceneStartY, ScenePointSize, ScenePointSize);
    }

    static List<int> ReadPath(PathSearchBatch batch, int search)
    {
        var path = new List<int>();
        for (int i = 0; i < batch.GetPathLength(search); i++)
        {
            path.Add(batch.GetPathIndex(search, i));
        }
        return path;
    }

    static void AssertNeighbours(PathGrid grid, List<int> path)
    {
        for (int i = 1; i < path.Count; i++)
        {
            var delta = math.abs(PathGridMath.GetCell(path[i], grid.size) - PathGridMath.GetCell(path[i - 1], grid.size));
            Assert.IsTrue(math.all(delta <= 1) && math.any(delta > 0), $"Точки {i - 1} и {i} пути не соседи");
        }
    }

    static bool HasAvailable(PathGrid grid)
    {
        for (int i = 0; i < grid.count; i++)
        {
            if (grid.IsAvailable(i))
                return true;
        }
        return false;
    }

    // Высота земли в каждом столбце своя, плюс случайные дыры и навесы
    static void FillRandomTerrain(PathGrid grid, Random random, double noise)
    {
        for (int x = 0; x < grid.size.x; x++)
        {
            for (int z = 0; z < grid.size.z; z++)
            {
                FillColumn(grid, random, x, z, random.Next(0, grid.size.y), noise);
            }
        }
    }

    // Плавные холмы, похожие на карты из текстуры
    static void FillSmoothTerrain(PathGrid grid, Random random, double noise)
    {
        var phaseX = random.NextDouble() * Math.PI * 2;
        var phaseZ = random.NextDouble() * Math.PI * 2;
        var frequency = 0.2 + random.NextDouble() * 0.4;

        for (int x = 0; x < grid.size.x; x++)
        {
            for (int z = 0; z < grid.size.z; z++)
            {
                var wave = (Math.Sin(x * frequency + phaseX) + Math.Sin(z * frequency + phaseZ) + 2) / 4;
                FillColumn(grid, random, x, z, (int)(wave * grid.size.y), noise);
            }
        }
    }

    static void FillColumn(PathGrid grid, Random random, int x, int z, int groundHeight, double noise)
    {
        for (int y = 0; y < grid.size.y; y++)
        {
            var isSolid = y < groundHeight;
            if (random.NextDouble() < noise)
                isSolid = !isSolid;

            grid.SetSolid(PathGridMath.GetIndex(new int3(x, y, z), grid.size), isSolid);
        }
    }

    static Vector3 RandomPosition(PathGrid grid, Random random)
    {
        Vector3 min = grid.origin - grid.step;
        Vector3 max = grid.origin + (float3)grid.size * grid.step;

        return new Vector3(
            Mathf.Lerp(min.x, max.x, (float)random.NextDouble()),
            Mathf.Lerp(min.y, max.y, (float)random.NextDouble()),
            Mathf.Lerp(min.z, max.z, (float)random.NextDouble()));
    }
}
