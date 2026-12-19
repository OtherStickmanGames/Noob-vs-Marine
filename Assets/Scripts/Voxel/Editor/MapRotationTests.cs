using System;
using NUnit.Framework;
using UnityEngine;

public class MapRotationTests
{
    Texture2D dummyTexture;

    [SetUp]
    public void SetUp()
    {
        dummyTexture = new Texture2D(2, 2);
    }

    [TearDown]
    public void TearDown()
    {
        if (dummyTexture != null)
            UnityEngine.Object.DestroyImmediate(dummyTexture);
    }

    WorldGeneratorInit.MapData[] CreateMaps(int count)
    {
        var result = new WorldGeneratorInit.MapData[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = new WorldGeneratorInit.MapData
            {
                name = $"Map_{i}",
                map = dummyTexture
            };
        }
        return result;
    }

    [Test]
    public void PickRandomMapIndex_ReturnsMinusOne_WhenMapsMissingOrInvalid()
    {
        Assert.AreEqual(-1, WorldGeneratorInit.PickRandomMapIndex(null, -1, -1));
        Assert.AreEqual(-1, WorldGeneratorInit.PickRandomMapIndex(Array.Empty<WorldGeneratorInit.MapData>(), -1, -1));

        var invalid = new[]
        {
            null,
            new WorldGeneratorInit.MapData { name = "NoTexture", map = null }
        };
        Assert.AreEqual(-1, WorldGeneratorInit.PickRandomMapIndex(invalid, -1, -1));
    }

    [Test]
    public void PickRandomMapIndex_SevenMaps_NeverRepeatsWithinTwoMapsAndReachesAllMaps()
    {
        var maps = CreateMaps(7);
        var rng = new System.Random(20261213);
        var counts = new int[7];

        int prev1 = -1;
        int prev2 = -1;

        for (int step = 0; step < 2000; step++)
        {
            int next = WorldGeneratorInit.PickRandomMapIndex(maps, prev1, prev2, count => rng.Next(count));
            Assert.That(next, Is.InRange(0, 6));
            if (prev1 >= 0)
                Assert.AreNotEqual(prev1, next, $"Map repeated back-to-back at step {step}");
            if (prev2 >= 0)
                Assert.AreNotEqual(prev2, next, $"Map repeated within 2 maps at step {step}");

            counts[next]++;
            prev2 = prev1;
            prev1 = next;
        }

        for (int i = 0; i < counts.Length; i++)
            Assert.Greater(counts[i], 150, $"Expected map {i} to be selected reasonably often, got {counts[i]}");
    }

    [Test]
    public void PickRandomMapIndex_ThreeMaps_EnforcesTwoMapCooldown()
    {
        var maps = CreateMaps(3);
        int prev1 = -1;
        int prev2 = -1;

        for (int step = 0; step < 30; step++)
        {
            int next = WorldGeneratorInit.PickRandomMapIndex(maps, prev1, prev2, _ => 0);
            Assert.That(next, Is.InRange(0, 2));
            if (prev1 >= 0)
                Assert.AreNotEqual(prev1, next);
            if (prev2 >= 0)
                Assert.AreNotEqual(prev2, next);

            prev2 = prev1;
            prev1 = next;
        }
    }

    [Test]
    public void PickRandomMapIndex_TwoMaps_FallsBackToAlternatingWithoutBackToBackRepeat()
    {
        var maps = CreateMaps(2);
        int prev1 = 0;
        int prev2 = 1;

        for (int step = 0; step < 10; step++)
        {
            int next = WorldGeneratorInit.PickRandomMapIndex(maps, prev1, prev2, _ => 0);
            Assert.AreNotEqual(prev1, next, $"Two-map fallback should still avoid immediate repeat at step {step}");
            prev2 = prev1;
            prev1 = next;
        }
    }

    [Test]
    public void PickRandomMapIndex_OneMap_ReturnsSingleValidMap()
    {
        var maps = CreateMaps(1);
        Assert.AreEqual(0, WorldGeneratorInit.PickRandomMapIndex(maps, 0, 0, _ => 0));
    }

    [Test]
    public void PickRandomMapIndex_SparseMaps_SkipsInvalidEntriesAndRespectsHistory()
    {
        var maps = new[]
        {
            null,
            new WorldGeneratorInit.MapData { name = "Valid1", map = dummyTexture },
            new WorldGeneratorInit.MapData { name = "NoTex", map = null },
            new WorldGeneratorInit.MapData { name = "Valid3", map = dummyTexture },
            new WorldGeneratorInit.MapData { name = "Valid4", map = dummyTexture },
        };

        int prev1 = -1;
        int prev2 = -1;
        var rng = new System.Random(42);

        for (int step = 0; step < 100; step++)
        {
            int next = WorldGeneratorInit.PickRandomMapIndex(maps, prev1, prev2, count => rng.Next(count));
            Assert.IsTrue(next == 1 || next == 3 || next == 4, $"Picked invalid map index {next}");
            if (prev1 >= 0)
                Assert.AreNotEqual(prev1, next);
            if (prev2 >= 0)
                Assert.AreNotEqual(prev2, next);

            prev2 = prev1;
            prev1 = next;
        }
    }

    [Test]
    public void AdvanceMap_PersistsHistoryInPlayerPrefsAndNeverRepeatsWithinTwoSteps()
    {
        bool hadIdx = PlayerPrefs.HasKey("mapIdx");
        int savedIdx = PlayerPrefs.GetInt("mapIdx", 0);
        bool hadPrev = PlayerPrefs.HasKey("mapPrevIdx");
        int savedPrev = PlayerPrefs.GetInt("mapPrevIdx", -1);

        try
        {
            PlayerPrefs.DeleteKey("mapIdx");
            PlayerPrefs.DeleteKey("mapPrevIdx");

            var maps = CreateMaps(7);
            int prev1 = -1;
            int prev2 = -1;

            for (int step = 0; step < 40; step++)
            {
                int next = WorldGeneratorInit.AdvanceMap(maps);
                Assert.That(next, Is.InRange(0, 6));
                Assert.AreEqual(next, PlayerPrefs.GetInt("mapIdx"));
                Assert.AreEqual(prev1, PlayerPrefs.GetInt("mapPrevIdx"));

                if (prev1 >= 0)
                    Assert.AreNotEqual(prev1, next);
                if (prev2 >= 0)
                    Assert.AreNotEqual(prev2, next);

                prev2 = prev1;
                prev1 = next;
            }
        }
        finally
        {
            if (hadIdx)
                PlayerPrefs.SetInt("mapIdx", savedIdx);
            else
                PlayerPrefs.DeleteKey("mapIdx");

            if (hadPrev)
                PlayerPrefs.SetInt("mapPrevIdx", savedPrev);
            else
                PlayerPrefs.DeleteKey("mapPrevIdx");

            PlayerPrefs.Save();
        }
    }
}
