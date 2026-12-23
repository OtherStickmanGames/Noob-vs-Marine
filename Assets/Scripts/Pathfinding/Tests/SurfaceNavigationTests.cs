using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Alloc = UnityEngine.TestTools.Constraints.Is;

public sealed class SurfaceNavigationTests
{
    SurfaceNavigator nav;
    NavBody body;
    RouteQuery query;

    [SetUp]
    public void Setup()
    {
        nav = new SurfaceNavigator(64, 64, 3, true);
        for (int i = 0; i < nav.field.solid.Length; i++) nav.field.solid[i] = 1;
        body = new NavBody { radius = .58f, height = 2.39f, gravity = 15, speed = 10, jumpHeight = 11.5f, step = .3f };
        query = new RouteQuery
        {
            body = body,
            start = new float3(6, 1, 12),
            target = new float3(54, 1, 12),
            range = .1f,
            costs = new RouteCosts { jump = 9, detour = .7f, crowd = 1 }
        };
    }

    [TearDown]
    public void Cleanup() => nav.Dispose();

    void Sample() => nav.Sample(0, nav.field.floors.Length);

    RouteState Search()
    {
        nav.Begin(query, 0);
        int slices = 0;
        while (nav.Advance(8) == RouteState.Running)
            Assert.Less(++slices, 300);
        return nav.State;
    }

    [Test]
    public void EditDuringSearchCannotLeaveAPhantomWaypoint()
    {
        Sample();
        nav.Begin(query, 0);
        Assert.AreEqual(RouteState.Running, nav.Advance(4));
        for (int z = 11; z <= 12; z++)
            for (int x = 18; x <= 19; x++) nav.RemoveBlock(x, 0, z);
        nav.Refresh(nav.DirtyCount);
        Assert.AreEqual(RouteState.Starting, nav.State);
        while (nav.Advance(8) == RouteState.Running) { }
        Assert.AreEqual(RouteState.Found, nav.State);
        foreach (var p in nav.job.result) Assert.IsTrue(nav.field.Supported(p.position));
        Assert.IsFalse(nav.field.CanJump(new float3(18, 1, 12), new float3(24, 1, 12), body));
    }

    [Test]
    public void ControllerCanLeaveASeamButCannotPlanALandingInTheHole()
    {
        float3 seam = new float3(12, 1, 12);
        nav.RemoveBlock(13, 0, 12);
        Assert.IsTrue(nav.field.GroundContact(seam, body));
        Assert.IsFalse(nav.field.Supported(seam));
        Assert.AreEqual(Passage.Walk, nav.field.Transition(seam, query.start, body));
        Assert.AreEqual(Passage.Blocked, nav.field.Transition(query.start, seam, body));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void GroundedBotCanLeaveTheOuterRimOfACrater(bool small)
    {
        // Heights and fractional XZ positions from two blocked agents on Mini Pylons.
        int[] heights = small
            ? new[] { 18, 18, 18, 18, 19, 19, 19, 20, 20 }
            : new[] { 18, 18, 18, 19, 18, 18, 20, 19, 19 };
        for (int i = 0; i < nav.field.solid.Length; i++) nav.field.solid[i] = SurfaceField.Range(0, 20);
        for (int z = 0; z < 3; z++)
            for (int x = 0; x < 3; x++)
                nav.field.solid[(23 + z) * 64 + 24 + x] = SurfaceField.Range(0, heights[z * 3 + x]);
        if (small)
            query.body = new NavBody { radius = .5f, height = 2.1f, speed = 9, jumpHeight = 11, gravity = 15, step = .3f };
        query.start = small ? new float3(24.549f, 20, 24.709f) : new float3(24.264f, 19, 24.328f);
        query.target = new float3(48, 20, 24);
        query.range = 6;
        Sample();
        Assert.IsFalse(nav.field.Supported(query.start));
        Assert.IsTrue(nav.field.GroundContact(query.start, query.body));
        Assert.AreEqual(RouteState.Found, Search());
        foreach (var point in nav.job.result) Assert.IsTrue(nav.field.Supported(point.position));
    }

    [Test]
    public void GroundBeyondFootprintCannotSupportTakeoff()
    {
        for (int i = 0; i < nav.field.solid.Length; i++) nav.field.solid[i] = 0;
        nav.field.solid[12 * 64 + 13] = 1;
        Assert.IsFalse(nav.field.GroundContact(new float3(11.4f, 1, 12.5f), body));
        Assert.IsFalse(nav.field.GroundContact(new float3(11.55f, 1, 11.55f), body));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void IsolatedSlopeRetriesFirstSegmentWithoutCrossingAWall(bool wall)
    {
        // Height profile of a damaged slope on Mini Pylons. The only local
        // neighbour is trapped too. Translate Z by 141 to preserve grid phase.
        int[] profile = { 45,45,45,45,45,45,45,45,44,42,40,38,37,35,34,32,31,30,29,28,28,27,27 };
        for (int z = 0; z < 64; z++)
            for (int x = 0; x < 63; x++)
            {
                int height = x < profile.Length ? profile[x] : 26;
                int dz = math.abs(z - 23);
                if (dz <= 3 && x >= 12 && x <= 15)
                {
                    if (dz == 3) height = x == 12 ? 34 : x == 15 ? 32 : 33;
                    else if (dz == 2) height = x == 12 ? 33 : 32;
                    else height = dz == 0 && x > 13 ? 31 : 32;
                }
                if (wall && x == 20) height = 56;
                nav.field.solid[z * 64 + x + 1] = SurfaceField.Range(0, height);
            }
        query.start = new float3(14.55f, 32, 25.34f);
        query.target = new float3(48, 26, 24);
        Sample();
        Assert.AreEqual(wall ? RouteState.Unreachable : RouteState.Found, Search());
        Assert.IsTrue(nav.job.extendedStart);
        if (wall) return;
        var first = nav.job.result[nav.job.result.Length - 1];
        Assert.Greater(math.distance(query.start.xz, first.position.xz), nav.field.step * 2.85f);
        Assert.AreEqual(first.arrival, nav.field.Transition(query.start, first.position, body));
    }

    [Test]
    public void DistantEditsDoNotRestartAnUnrelatedSearch()
    {
        Sample();
        nav.Begin(query, 0);
        Assert.AreEqual(RouteState.Running, nav.Advance(1));
        nav.RemoveBlock(55, 0, 54);
        nav.Refresh(nav.DirtyCount);
        Assert.AreEqual(RouteState.Running, nav.State);
    }

    [Test]
    public void DiagonalSightIsSymmetricAcrossAVoxelCorner()
    {
        var a = new float3(10.5f, 1.7f, 10.5f);
        var b = new float3(11.5f, 1.7f, 11.5f);
        Assert.IsTrue(nav.field.Visible(a, b));
        nav.field.solid[10 * 64 + 12] = 15;
        Assert.IsFalse(nav.field.Visible(a, b));
        Assert.IsFalse(nav.field.Visible(b, a));
    }

    [Test]
    public void BridgeLevelsAreIndependentAfterAnEdit()
    {
        for (int x = 2; x < 62; x++)
            for (int z = 8; z <= 15; z++)
                nav.field.solid[z * 64 + x] |= 7UL << 20;
        Sample();
        int col = nav.field.Index(8, 4);
        Assert.AreEqual((1UL << 1) | (1UL << 23), nav.field.floors[col]);
        Assert.AreEqual(RouteState.Found, Search());
        foreach (var p in nav.job.result) Assert.AreEqual(1, p.position.y);
        query.start.y = query.target.y = 23;
        Assert.AreEqual(RouteState.Found, Search());
        foreach (var p in nav.job.result) Assert.AreEqual(23, p.position.y);
        for (int x = 23; x <= 26; x++)
            for (int z = 11; z <= 13; z++)
                for (int y = 20; y <= 22; y++) nav.RemoveBlock(x, y, z);
        nav.Refresh(nav.DirtyCount);
        Assert.AreEqual(1UL << 1, nav.field.floors[col]);
        query.start.y = query.target.y = 1;
        Assert.AreEqual(RouteState.Found, Search());
    }

    [Test]
    public void WallIsNotAShortcutAndBreachOpensRoute()
    {
        for (int z = 0; z < 64; z++) nav.field.solid[z * 64 + 25] = SurfaceField.Range(0, 28);
        Sample();
        Assert.IsFalse(nav.field.Visible(query.start, query.target));
        Assert.AreEqual(RouteState.Unreachable, Search());
        for (int z = 33; z < 40; z++)
            for (int y = 1; y < 28; y++) nav.RemoveBlock(25, y, z);
        nav.Refresh(nav.DirtyCount);
        Assert.AreEqual(RouteState.Found, Search());
        float3 prev = query.start;
        float farthest = 0;
        for (int i = nav.job.result.Length - 1; i >= 0; i--)
        {
            var p = nav.job.result[i];
            Assert.AreEqual(Passage.Walk, nav.field.Transition(prev, p.position, body));
            farthest = math.max(farthest, p.position.z);
            prev = p.position;
        }
        Assert.Greater(farthest, 32);
    }

    [Test]
    public void NearbyTargetBehindWallRequiresVisibleGoal()
    {
        for (int z = 0; z < 21; z++) nav.field.solid[z * 64 + 16] = SurfaceField.Range(0, 28);
        Sample();
        query.target = new float3(24, 1, 12);
        query.range = 29;
        Assert.IsFalse(nav.field.Visible(query.start, query.target));
        Assert.AreEqual(RouteState.Found, Search());
        var end = nav.job.result[0].position;
        Assert.IsTrue(nav.field.Visible(end + new float3(0, 1.8f, 0), query.target + new float3(0, 1.4f, 0)));
        Assert.LessOrEqual(math.distance(end, query.target), query.range);
        Assert.Greater(math.distance(end, query.start), 6);
    }

    [Test]
    public void CornerCannotBeCut()
    {
        nav.field.solid[14 * 64 + 16] = SurfaceField.Range(0, 24);
        nav.field.solid[15 * 64 + 15] = SurfaceField.Range(0, 24);
        Assert.AreEqual(Passage.Blocked, nav.field.Transition(new float3(12, 1, 12), new float3(18, 1, 18), body));
    }

    [Test]
    public void JumpNeedsBodyClearanceAndSufficientHeight()
    {
        for (int x = 10; x <= 15; x++) for (int z = 9; z < 16; z++) nav.field.solid[z * 64 + x] = 31;
        float3 b = new float3(12, 5, 12);
        Assert.AreEqual(Passage.Jump, nav.field.Transition(query.start, b, body));
        var shorter = body;
        shorter.jumpHeight = 3;
        Assert.AreEqual(Passage.Blocked, nav.field.Transition(query.start, b, shorter));
        nav.field.solid[12 * 64 + 10] |= 1UL << 8;
        // A vertical launch can clear this single protruding block.
        Assert.Greater(nav.field.JumpDelay(query.start, b, body), 0f);
        for (int x = 5; x < 16; x++) nav.field.solid[12 * 64 + x] |= 1UL << 8;
        Assert.AreEqual(Passage.Blocked, nav.field.Transition(query.start, b, body));
    }

    [Test]
    public void NarrowCraterAllowsVerticalEscapeOnlyWhenHeadroomIsClear()
    {
        // Reproduces the one-voxel pocket observed after terrain destruction.
        for (int i = 0; i < nav.field.solid.Length; i++) nav.field.solid[i] = 0x7FFFFF;
        nav.field.solid[23 * 64 + 24] = 0x3FFFFF;
        nav.field.solid[22 * 64 + 25] = 0x3FFFFF;
        query.start = new float3(23.5f, 22, 23.66f);
        query.target = new float3(48, 23, 24);
        query.range = 6;
        Sample();
        Assert.IsFalse(nav.field.Clear(query.start, body));
        Assert.AreEqual(RouteState.Found, Search());
        var first = nav.job.result[nav.job.result.Length - 1];
        Assert.AreEqual(Passage.Jump, first.arrival);
        Assert.Greater(nav.field.JumpDelay(query.start, first.position, body), 0f);
        nav.field.solid[23 * 64 + 24] |= 1UL << 26;
        Assert.IsFalse(nav.field.CanJump(query.start, first.position, body));
    }

    [Test]
    public void JumpFromCraterWaitsForVerticalClearance()
    {
        for (int x = 8; x <= 14; x++) for (int z = 9; z < 16; z++)
                nav.field.solid[z * 64 + x] = SurfaceField.Range(0, 9);
        float3 b = new float3(12, 9, 12);
        Assert.Greater(nav.field.JumpDelay(query.start, b, body), 0f);
        nav.field.solid[12 * 64 + 7] |= 1UL << 7;
        Assert.Less(nav.field.JumpDelay(query.start, b, body), 0f);
    }

    [Test]
    public void GroundAndDeckUseDifferentCachedEdges()
    {
        for (int x = 2; x < 62; x++)
            for (int z = 2; z < 62; z++)
                nav.field.solid[z * 64 + x] |= 7UL << 20;
        // The lower tunnel is sealed, but the bridge is continuous.
        for (int z = 0; z < 64; z++)
            nav.field.solid[z * 64 + 25] = SurfaceField.Range(0, 23);
        Sample();
        Assert.AreEqual(RouteState.Unreachable, Search());
        query.start.y = query.target.y = 23;
        Assert.AreEqual(RouteState.Found, Search());
        query.start.y = query.target.y = 1;
        Assert.AreEqual(RouteState.Unreachable, Search());
        int revision = nav.Revision;
        for (int z = 9; z < 16; z++)
            for (int y = 1; y < 6; y++) nav.RemoveBlock(25, y, z);
        Assert.IsTrue(nav.Changed(new float3(21, 1, 12), new float3(27, 1, 12), revision));
        Assert.IsFalse(nav.Changed(new float3(3, 1, 33), new float3(6, 1, 33), revision));
        nav.Refresh(nav.DirtyCount);
        Assert.AreEqual(RouteState.Found, Search());
        foreach (var p in nav.job.result) Assert.AreEqual(1, p.position.y);
    }

    [Test]
    public void FlatGroundUsesCoarseStepButNarrowTerrainKeepsDetail()
    {
        nav.field.solid[14 * 64 + 18] = 3;
        Sample();
        Assert.AreEqual(0UL, nav.field.floors[nav.field.Index(3, 4)]);
        Assert.AreEqual(2UL, nav.field.floors[nav.field.Index(4, 4)]);
        Assert.AreEqual(2UL, nav.field.floors[nav.field.Index(5, 4)]);
    }

    [Test]
    public void OptionalHopNeedsHeadroomAndGroundToEitherSide()
    {
        var a = new float3(9, 1, 12);
        var b = new float3(15, 1, 12);
        var clearance = body;
        clearance.height += body.jumpHeight + .3f;
        clearance.radius += .35f;
        Assert.IsTrue(nav.field.SafeHopSegment(a, b, clearance));
        nav.field.solid[11 * 64 + 13] = 0;
        Assert.IsTrue(nav.field.Walk(a, b, body));
        Assert.IsFalse(nav.field.SafeHopSegment(a, b, clearance));
        nav.field.solid[11 * 64 + 13] = 1;
        nav.field.solid[12 * 64 + 13] |= 1UL << 9;
        Assert.IsTrue(nav.field.Walk(a, b, body));
        Assert.IsFalse(nav.field.SafeHopSegment(a, b, clearance));
    }

    [Test]
    public void FailedFirstStepCanBeExcludedWithoutIndexingANegativeColumn()
    {
        Sample();
        Assert.AreEqual(RouteState.Found, Search());
        int id = nav.job.result[nav.job.result.Length - 1].id;
        query.avoid = RouteSearchJob.Edge(-1, id);
        Assert.AreEqual(RouteState.Found, Search());
        Assert.AreNotEqual(id, nav.job.result[nav.job.result.Length - 1].id);
    }

    [Test]
    public void DropIsDirectedAndNeedsGround()
    {
        for (int x = 3; x <= 9; x++) for (int z = 9; z < 16; z++) nav.field.solid[z * 64 + x] = SurfaceField.Range(0, 24);
        float3 a = new float3(6, 24, 12), b = new float3(12, 1, 12);
        Assert.AreEqual(Passage.Drop, nav.field.Transition(a, b, body));
        Assert.AreEqual(Passage.Blocked, nav.field.Transition(b, a, body));
        nav.field.solid[12 * 64 + 13] = 0;
        Assert.AreEqual(Passage.Blocked, nav.field.Transition(a, b, body));
    }

    [Test]
    public void TrafficChangesRoutesWithinDetourLimit()
    {
        Sample();
        Assert.AreEqual(RouteState.Found, Search());
        foreach (var p in nav.job.result) nav.Reserve(0, p.id, 2);
        Assert.AreEqual(RouteState.Found, Search());
        bool different = false;
        float distance = 0;
        float3 last = query.start;
        for (int i = nav.job.result.Length - 1; i >= 0; i--)
        {
            var p = nav.job.result[i];
            different |= p.position.z != 12;
            distance += math.distance(last, p.position);
            last = p.position;
        }
        Assert.IsTrue(different);
        Assert.LessOrEqual(distance, 48 * 1.7f);
    }

    [Test]
    public void SearchReusesStorage()
    {
        Sample();
        void Run()
        {
            nav.Begin(query, 0);
            while (nav.Advance(64) == RouteState.Running) { }
        }
        Run();
        Assert.That(() => Run(), Alloc.Not.AllocatingGCMemory());
    }

    [Test]
    public void ScheduledFrameMatchesSingleThreadAndReusesBuffers()
    {
        const int count = 22;
        using var actorsBuffer = new NativeArray<NavigationActor>(2, Allocator.TempJob);
        var actors = actorsBuffer;
        using var inputsBuffer = new NativeArray<AgentFrame>(count, Allocator.TempJob);
        var inputs = inputsBuffer;
        using var pointsBuffer = new NativeArray<RoutePoint>(count, Allocator.TempJob);
        var points = pointsBuffer;
        using var serial = new NativeArray<AgentDecision>(count, Allocator.TempJob);
        using var parallel = new NativeArray<AgentDecision>(count, Allocator.TempJob);
        actors[0] = new NavigationActor { id = 1, team = 1, position = new float3(24, 1, 12) };
        actors[1] = new NavigationActor { id = 2, team = 0, position = new float3(7, 1, 12.1f) };
        for (int i = 0; i < count; i++)
        {
            points[i] = new RoutePoint { id = i + 1, position = new float3(12, 1, 12), arrival = Passage.Walk };
            inputs[i] = new AgentFrame
            {
                self = i + 3, team = 0, position = query.start, feet = query.start, body = body,
                first = i, length = 1, target = 1, range = 30, refreshNearby = true, grounded = true,
                steer = true, separation = i % 2 == 0 ? 2 : 0, strength = .8f, hopRun = 5
            };
        }
        var job = new AgentNavigationJob
        {
            actors = actors, inputs = inputs, field = nav.field, routes = points, output = serial
        };
        job.Run(count);
        job.output = parallel;
        job.Schedule(count, 4).Complete();
        for (int i = 0; i < count; i++)
        {
            Assert.AreEqual(serial[i], parallel[i]);
            Assert.AreEqual(i + 1, parallel[i].waypoint);
            Assert.IsTrue(parallel[i].targetVisible && parallel[i].supported);
            Assert.AreEqual(0, parallel[i].visibleNeighbour);
            if (i % 2 == 0) Assert.Less(parallel[i].direction.y, 0);
            else Assert.IsTrue(parallel[i].hop);
        }
        job.RunBatch();
        Assert.That(() => job.RunBatch(), Alloc.Not.AllocatingGCMemory());

        nav.field.solid[12 * 64 + 16] = SurfaceField.Range(0, 8);
        job.RunBatch();
        Assert.IsFalse(parallel[0].targetVisible);
        Assert.AreEqual(-1, parallel[0].visibleNeighbour);
    }

    [Test]
    public void FragmentContact_LeavesBlockedWalkAndDoesNotBackOverLedge()
    {
        using var inputs = new NativeArray<AgentFrame>(1, Allocator.TempJob);
        using var output = new NativeArray<AgentDecision>(1, Allocator.TempJob);
        using var moving = new NativeArray<MovingFragment>(0, Allocator.TempJob);
        var job = new FragmentAvoidanceJob
        {
            field = nav.field, inputs = inputs, output = output, moving = moving, count = 1
        };
        var frame = new AgentFrame
        {
            body = body, feet = new float3(7.3f, 1, 12), length = 1, grounded = true,
            steer = true, fragmentNormal = new float2(-1, 0)
        };
        var walk = new AgentDecision
        {
            direction = new float2(1, 0), waypointXZ = new float2(12, 12),
            arrival = Passage.Walk, supported = true, hop = true
        };
        job.inputs[0] = frame;
        job.output[0] = walk;
        // A corner of the physical collider can stop the controller even when
        // the raster still reports clearance. Use the actual contact normal.
        Assert.IsTrue(nav.field.Clear(frame.feet, body));
        job.Schedule().Complete();
        Assert.Greater(output[0].escapeDistance, 0);
        Assert.Less(output[0].direction.x, 0);
        Assert.IsFalse(output[0].hop);

        frame.feet.x = 8.1f;
        job.inputs[0] = frame;
        for (int z = 9; z <= 15; z++)
        {
            nav.field.fragments[z * 64 + 9] = new FragmentColumn { solid = 6 };
            nav.field.solid[z * 64 + 8] = 0;
        }
        job.output[0] = walk;
        job.Run();
        Assert.AreEqual(0f, output[0].escapeDistance, "No safe retreat over the cliff.");
        Assert.IsTrue(output[0].replanFragment);
        Assert.AreEqual(float2.zero, output[0].direction);
        for (int z = 9; z <= 15; z++) nav.field.solid[z * 64 + 8] = 7;
        job.output[0] = walk;
        job.Run();
        Assert.AreEqual(0f, output[0].escapeDistance, "No retreat through solid terrain.");
        Assert.IsTrue(output[0].replanFragment);
    }

    [Test]
    public void MovingFragments_OnlySteerGroundedAgentsInThisSlice()
    {
        using var inputs = new NativeArray<AgentFrame>(3, Allocator.TempJob);
        using var output = new NativeArray<AgentDecision>(3, Allocator.TempJob);
        using var moving = new NativeArray<MovingFragment>(1, Allocator.TempJob);
        var job = new FragmentAvoidanceJob
        {
            field = nav.field, inputs = inputs, output = output, moving = moving, first = 1, count = 2
        };
        job.moving[0] = new MovingFragment { min = new float3(7.5f, 1, 11), max = new float3(9, 3, 12) };
        var normal = new AgentDecision
        {
            direction = new float2(1, 0), waypointXZ = query.target.xz, arrival = Passage.Walk, supported = true, hop = true
        };
        for (int i = 0; i < inputs.Length; i++)
        {
            job.inputs[i] = new AgentFrame { body = body, feet = query.start, steer = i != 2, length = 1 };
            job.output[i] = normal;
        }
        job.Schedule().Complete();
        Assert.AreEqual(normal, output[0]);
        Assert.AreEqual(normal, output[2]);
        Assert.IsTrue(output[1].avoidFragment);
        Assert.IsFalse(output[1].hop);
        Assert.AreEqual(new float2(0, 1), output[1].direction);

        job.output[1] = normal;
        job.moving[0] = new MovingFragment { min = new float3(7.5f, 4, 11), max = new float3(9, 6, 12) };
        job.Run();
        Assert.IsFalse(output[1].avoidFragment, "Debris above head height should not block walking.");
        Assert.IsFalse(output[1].hop, "Do not jump into moving debris.");
        normal.arrival = Passage.Jump;
        job.output[1] = normal;
        job.Run();
        Assert.IsTrue(output[1].avoidFragment);
        Assert.AreEqual(float2.zero, output[1].direction);
    }

    [Test]
    public void MovingFragments_AvoidAnotherFragmentAndWaitAtLedge()
    {
        using var inputs = new NativeArray<AgentFrame>(1, Allocator.TempJob);
        using var output = new NativeArray<AgentDecision>(1, Allocator.TempJob);
        using var moving = new NativeArray<MovingFragment>(2, Allocator.TempJob);
        var job = new FragmentAvoidanceJob
        {
            field = nav.field, inputs = inputs, output = output, moving = moving, count = 1
        };
        job.moving[0] = new MovingFragment { min = new float3(7.5f, 1, 11), max = new float3(9, 3, 12) };
        job.moving[1] = new MovingFragment { min = new float3(5, 1, 13), max = new float3(7, 3, 14) };
        job.inputs[0] = new AgentFrame { body = body, feet = query.start, steer = true, length = 1 };
        var normal = new AgentDecision
        {
            direction = new float2(1, 0), waypointXZ = query.target.xz, arrival = Passage.Walk, supported = true, hop = true
        };
        job.output[0] = normal;
        job.Run();
        Assert.AreEqual(new float2(0, -1), output[0].direction);
        nav.field.solid[11 * 64 + 7] = 0;
        job.output[0] = normal;
        job.Run();
        Assert.IsTrue(output[0].avoidFragment);
        Assert.AreEqual(float2.zero, output[0].direction);
        Assert.IsFalse(output[0].hop);
        Assert.That(() => job.Run(), Alloc.Not.AllocatingGCMemory());
    }

    [Test]
    public void NativeRouteRejectsRemovedEndpointAndPreservesUnchangedPath()
    {
        Sample();
        Assert.AreEqual(RouteState.Found, Search());
        using var path = new NativeList<RoutePoint>(128, Allocator.TempJob);
        path.AddRange(nav.job.result.AsArray());
        nav.Begin(query, 0, path.AsArray());
        Assert.AreEqual(path.Length, nav.job.preferred.Count);
        int revision = nav.Revision;
        RouteConnection Check() => nav.Validate(path.AsArray(), query.start, body, revision, true, true);
        Assert.AreEqual(path.Length, Check().length);
        nav.RemoveBlock(55, 0, 54);
        nav.Refresh(nav.DirtyCount);
        Assert.AreEqual(path.Length, Check().length);
        Assert.That(() => { Check(); }, Alloc.Not.AllocatingGCMemory());
        nav.RemoveBlock(55, 0, 12);
        nav.Refresh(nav.DirtyCount);
        Assert.AreEqual(0, Check().length);
    }

    [Test]
    public void RelativeWeightsAndDisabledStyles()
    {
        Assert.AreEqual(0, NavigationSettings.Pick(new Vector3(50, 30, 20), .49f));
        Assert.AreEqual(1, NavigationSettings.Pick(new Vector3(50, 30, 20), .5f));
        Assert.AreEqual(2, NavigationSettings.Pick(new Vector3(50, 30, 20), .8f));
        Assert.AreEqual(2, NavigationSettings.Pick(new Vector3(0, 0, 1), 0));
    }
}
