using NUnit.Framework;
using Unity.Mathematics;

public sealed class FragmentOverlayTests
{
    SurfaceNavigator nav;
    FragmentOverlay overlay;
    RouteQuery query;

    [SetUp]
    public void SetUp()
    {
        nav = new SurfaceNavigator(48, 24, 3, true);
        overlay = new FragmentOverlay(nav);
        query = new RouteQuery
        {
            start = new float3(6, 2, 12),
            target = new float3(36, 2, 12),
            range = .1f,
            // The only way across a gap must be to walk on a fragment.
            body = new NavBody { radius = .58f, height = 2.39f, speed = 10, gravity = 15, step = .3f }
        };
        for (int i = 0; i < nav.field.solid.Length; i++) nav.field.solid[i] = 3;
    }

    [TearDown]
    public void TearDown()
    {
        overlay.Dispose();
        nav.Dispose();
    }

    void Add(int owner, FragmentBox box)
    {
        int offset = 0, slices = 0;
        while (!overlay.AddBox(owner, box, ref offset, 7)) Assert.Less(++slices, 100);
    }

    void Remove(int owner)
    {
        int slices = 0;
        while (!overlay.Remove(owner, 7)) Assert.Less(++slices, 100);
    }

    RouteState Search()
    {
        nav.Refresh(nav.DirtyCount);
        nav.Begin(query, 0);
        int slices = 0;
        while (nav.Advance(8) == RouteState.Running) Assert.Less(++slices, 100);
        return nav.State;
    }

    [Test]
    public void FallenColumnConnectsBanksUntilRemoved()
    {
        for (int z = 0; z < nav.field.depth; z++)
            for (int x = 12; x < 30; x++)
                nav.field.solid[z * nav.field.width + x + 1] = 0;
        nav.Sample(0, nav.field.floors.Length);
        Assert.AreEqual(RouteState.Unreachable, Search());

        Add(0, new FragmentBox(new float3(21, 1.5f, 12), quaternion.RotateZ(math.PI * .5f),
            new float3(.5f, 9, 3)));
        Assert.AreEqual(RouteState.Found, Search());
        bool crossedDeck = false;
        foreach (var point in nav.job.result)
        {
            Assert.AreEqual(Passage.Walk, point.arrival);
            Assert.AreEqual(2f, point.position.y);
            if (point.position.x >= 12 && point.position.x < 30) crossedDeck = true;
        }
        Assert.IsTrue(crossedDeck);
        int revision = nav.Revision;
        Remove(0);
        nav.Refresh(nav.DirtyCount);
        Assert.IsFalse(nav.field.Supported(new float3(21, 2, 12)));
        Assert.AreEqual(0, nav.Validate(nav.job.result.AsArray(), query.start, query.body, revision, true, false).length);
        Assert.AreEqual(RouteState.Unreachable, Search());
    }

    [Test]
    public void WallBetweenNodesInvalidatesCachedWalkAndReopensOnRemoval()
    {
        nav.Sample(0, nav.field.floors.Length);
        Assert.AreEqual(RouteState.Found, Search());
        int revision = nav.Revision;
        // X = [19,20) contains no graph node, so a stale cached edge would cross it.
        Add(0, new FragmentBox(new float3(19.5f, 5, 12), quaternion.identity, new float3(.5f, 3, 12)));
        Assert.IsTrue(nav.Changed(query.start, query.target, revision));
        Assert.IsFalse(nav.Changed(new float3(30, 2, 12), query.target, revision));
        Assert.IsFalse(nav.field.Visible(query.start, query.target));
        Assert.AreEqual(RouteState.Unreachable, Search());
        Remove(0);
        Assert.IsTrue(nav.field.Visible(query.start, query.target));
        Assert.AreEqual(RouteState.Found, Search());
    }

    [Test]
    public void RemovingCompoundFragmentPreservesOtherOwnerAndTerrainEdits()
    {
        var half = new float3(.5f, 1, .5f);
        Add(0, new FragmentBox(new float3(12.5f, 2, 12.5f), quaternion.identity, half));
        Add(0, new FragmentBox(new float3(12.5f, 7, 12.5f), quaternion.identity, half));
        Add(1, new FragmentBox(new float3(12.5f, 3, 12.5f), quaternion.identity, half));
        nav.RemoveBlock(13, 1, 12);
        Assert.AreEqual(15UL | (3UL << 6), nav.field.Blocks(12, 12));
        Remove(0);
        Assert.AreEqual(13UL, nav.field.Blocks(12, 12));
        Assert.IsTrue(nav.field.Supported(new float3(12, 4, 12)));
        Assert.IsFalse(nav.field.Supported(new float3(12, 8, 12)));
        Remove(1);
        Assert.AreEqual(1UL, nav.field.Blocks(12, 12));
        Assert.AreEqual(3UL, nav.field.Blocks(11, 12));
    }

    [Test]
    public void PartialRasterCanBeCancelledAndSlotReused()
    {
        var box = new FragmentBox(new float3(12, 3, 12), quaternion.identity, new float3(4, 1, 4));
        int offset = 0;
        Assert.IsFalse(overlay.AddBox(0, box, ref offset, 4));
        Assert.AreEqual(4, offset);
        Assert.IsFalse(overlay.Remove(0, 1));
        Remove(0);
        Add(0, new FragmentBox(new float3(30, 3, 12), quaternion.identity, new float3(2, 1, 2)));
        for (int z = 8; z < 16; z++)
            for (int x = 8; x < 16; x++)
                Assert.AreEqual(3UL, nav.field.Blocks(x, z));
        Assert.AreEqual(15UL, nav.field.Blocks(30, 12));
    }
}
