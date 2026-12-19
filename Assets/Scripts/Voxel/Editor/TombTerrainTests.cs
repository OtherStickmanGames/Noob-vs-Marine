using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;

public class TombTerrainTests
{
    NativeArray<MapColumnData> columns;
    VoxelWorldRule rule;

    [SetUp]
    public void Prepare()
    {
        rule = new VoxelWorldRule
        {
            mapWidth = 512, mapHeight = 512, heightMap = 50, wallTopY = 64,
            terrainStyle = (byte)MapTerrainStyle.Tomb, seed = 0x9E3779B9u ^ 5u
        };
        columns = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        new PrepareTombColumnsJob { mapWidth = 512, seed = rule.seed, columns = columns }
            .Schedule(columns.Length, 256).Complete();
    }

    [TearDown]
    public void Release() => columns.Dispose();

    byte At(int x, int y, int z) =>
        VoxelBlockSampler.SampleProceduralBlock(x + TombTerrain.CenterX, y, z + TombTerrain.CenterZ,
            rule, columns, default, default);

    [Test]
    public void BothLandingZonesAreFlatAndOpen()
    {
        foreach (int centre in new[] { -200, 201 })
            for (int x = -18; x <= 18; x++)
                for (int z = -18; z <= 18; z++)
                {
                    if (x*x + z*z > 324) continue;
                    Assert.AreNotEqual(0, At(x, 14, centre + z));
                    for (int y = 15; y < 50; y++)
                        if (At(x, y, centre + z) != 0) Assert.Fail($"Blocked drop at {x}, {y}, {centre + z}");
                }
    }

    [Test]
    public void CausewaysAndLowerExitsHaveHeadroom()
    {
        foreach (int sign in new[] { -1, 1 })
        {
            for (int t = 15; t <= 98; t++)
            {
                int height = t < 55 ? 14 + System.Math.Max(0, t - 35) / 4 :
                    t < 78 ? 19 : 14 + (98 - t) / 4;
                Clear(0, height, sign * t);
                if (t <= 82) Clear(sign * t, 14 + System.Math.Clamp((t - 42) / 4, 0, 6), 0);
            }
            for (int t = -15; t <= 15; t++)
            {
                Clear(t, 4, sign * 48);
                Clear(sign * 55, 4, t);
            }
            for (int t = 44; t <= 83; t++)
                foreach (int flank in new[] { -55, 55 })
                    Clear(flank, 4 + System.Math.Max(0, t - 53) * 12 / 30, sign * t);
        }
        Assert.AreEqual((byte)BlockID.TOMB_SOUL, At(0, 19, 0));
        Assert.AreEqual((byte)BlockID.TOMB_SOUL, At(4, 37, 63));
    }

    void Clear(int x, int y, int z)
    {
        Assert.AreNotEqual(0, At(x, y, z), $"Gap at {x}, {y}, {z}");
        for (int h = 1; h <= 5; h++)
            Assert.AreEqual(0, At(x, y + h, z), $"Obstruction at {x}, {y + h}, {z}");
    }
}
