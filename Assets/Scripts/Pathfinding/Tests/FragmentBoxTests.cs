using NUnit.Framework;
using Unity.Mathematics;

public sealed class FragmentBoxTests
{
    [Test]
    public void AlignedBoxHasHalfOpenBoundsAndOneWalkableTop()
    {
        var box = new FragmentBox(new float3(3, 4, 7), quaternion.identity, new float3(2, 1, 1));
        Assert.AreEqual(new int2(1, 6), box.min);
        Assert.AreEqual(new int2(4, 7), box.max);
        box.Sample(4, 7, out ulong solid, out ulong support);
        Assert.AreEqual(3UL << 3, solid);
        Assert.AreEqual(1UL << 4, support);
        box.Sample(5, 7, out solid, out support);
        Assert.AreEqual(0UL, solid | support);
    }

    [Test]
    public void FallenColumnUsesItsSideAsTheNewFloor()
    {
        var box = new FragmentBox(new float3(7, 2.6f, 5.5f), quaternion.RotateZ(math.PI * .5f),
            new float3(.5f, 3, .5f));
        Assert.AreEqual(new int2(4, 5), box.min);
        Assert.AreEqual(new int2(9, 5), box.max);
        box.Sample(4, 5, out ulong solid, out ulong support);
        Assert.AreEqual(1UL << 2, solid);
        Assert.AreEqual(solid, support);
    }

    [Test]
    public void DiagonalBeamKeepsCornersClearAndDoesNotOfferFootingAtItsEdge()
    {
        var box = new FragmentBox(new float3(5.5f, 3.5f, 5.5f), quaternion.RotateY(math.PI * .25f),
            new float3(4, .5f, .5f));
        box.Sample(7, 3, out ulong solid, out ulong support);
        Assert.AreEqual(1UL << 3, solid);
        Assert.AreEqual(solid, support);
        box.Sample(5, 6, out solid, out support);
        Assert.AreEqual(1UL << 3, solid);
        Assert.AreEqual(0UL, support);
        box.Sample(7, 7, out solid, out support);
        Assert.AreEqual(0UL, solid | support);
    }

    [Test]
    public void SteepFaceBlocksMovementWithoutCreatingAPhantomFloor()
    {
        var box = new FragmentBox(new float3(6.5f, 5, 4.5f), quaternion.RotateZ(math.radians(60)),
            new float3(4, .5f, 1));
        box.Sample(6, 4, out ulong solid, out ulong support);
        Assert.AreNotEqual(0UL, solid);
        Assert.AreEqual(0UL, support);
    }

    [Test]
    public void VerticalClippingDoesNotCreateSupportAtTheMapCeiling()
    {
        var box = new FragmentBox(new float3(.5f, 63, .5f), quaternion.identity, new float3(1));
        box.Sample(0, 0, out ulong solid, out ulong support);
        Assert.AreEqual(1UL << 62, solid);
        Assert.AreEqual(0UL, support);
        box = new FragmentBox(new float3(.5f, -1, .5f), quaternion.identity, new float3(1));
        box.Sample(0, 0, out solid, out support);
        Assert.AreEqual(0UL, solid | support);
    }
}
