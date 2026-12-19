using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

public class MoonlitValleyTests
{
    [Test]
    public void LandingsAndFrozenChannelsStayClear()
    {
        var rule = new VoxelWorldRule
        {
            mapWidth = 512, mapHeight = 512, heightMap = 50, wallTopY = 64,
            terrainStyle = (byte)MapTerrainStyle.MoonlitValley, seed = 0x9E3779B9u ^ 6u
        };
        using var columns = new NativeArray<MapColumnData>(512 * 512, Allocator.TempJob);
        new PrepareMoonlitValleyColumnsJob { mapWidth = 512, seed = rule.seed, columns = columns }
            .Schedule(columns.Length, 256).Complete();

        byte At(int x, int y, int z) =>
            VoxelBlockSampler.SampleProceduralBlock(x, y, z, rule, columns, default, default);

        foreach (int spawn in new[] { 59, 460 })
            for (int x = -18; x <= 18; x++)
                for (int z = -18; z <= 18; z++)
                {
                    if (x*x + z*z > 324) continue;
                    var c = columns[(spawn + z) * 512 + 250 + x];
                    Assert.AreEqual(MoonlitValleyTerrain.LandingY, c.solidHeight);
                    Assert.AreEqual(0, c.treeHeight);
                }

        foreach (int x in new[] { 232, 268 })
        {
            Assert.AreEqual((byte)BlockID.RIVER_ICE, At(x, 8, 259));
            for (int y = 9; y < 16; y++) Assert.AreEqual(0, At(x, y, 259));
        }
        Assert.AreEqual((byte)BlockID.WOOD, At(250, 17, 259));
        Assert.AreEqual((byte)BlockID.POWDER_SNOW, At(250, 48, 259));
        for (int i = 0; i < columns.Length; i++)
        {
            var c = columns[i];
            if (c.rootY + c.treeHeight >= 50) Assert.Fail($"Crown outside navigation at {i}");
        }
    }

    [Test]
    public void SwitchingAwayReleasesSnow()
    {
        var atmosphere = new ConfrontationAtmosphere();
        var parent = new GameObject("Valley Test");
        try
        {
            atmosphere.ApplyForStyle(parent.transform, MapTerrainStyle.MoonlitValley);
            var filter = parent.GetComponentInChildren<MeshFilter>();
            Assert.IsNotNull(filter);
            var mesh = filter.sharedMesh;
            var material = filter.GetComponent<Renderer>().sharedMaterial;
            Assert.IsFalse(UnityEditor.ShaderUtil.ShaderHasError(material.shader));
            atmosphere.ApplyForStyle(parent.transform, MapTerrainStyle.NoVariantsGorge);
            Assert.IsTrue(!filter && !mesh && !material);
        }
        finally
        {
            atmosphere.Restore();
            Object.DestroyImmediate(parent);
        }
    }
}
