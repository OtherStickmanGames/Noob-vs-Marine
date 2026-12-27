using System.Collections.Generic;
using NUnit.Framework;
using StarterAssets;
using UnityEngine;

public sealed class SmoothStepClimbTests
{
    readonly List<Object> createdObjects = new List<Object>();
    int groundLayer;

    [SetUp]
    public void SetUp()
    {
        int layer = LayerMask.NameToLayer("Ground");
        groundLayer = layer >= 0 ? layer : 0;
    }

    [TearDown]
    public void TearDown()
    {
        for (int i = createdObjects.Count - 1; i >= 0; i--)
        {
            if (createdObjects[i] != null)
                Object.DestroyImmediate(createdObjects[i]);
        }
        createdObjects.Clear();
    }

    GameObject CreateBox(string name, Vector3 center, Vector3 size)
    {
        var go = new GameObject(name);
        go.layer = groundLayer;
        go.transform.position = center;
        var col = go.AddComponent<BoxCollider>();
        col.size = size;
        createdObjects.Add(go);
        return go;
    }

    GameObject CreateVoxelStepMesh(string name, float plateauStartX, float plateauEndX, float plateauHeight)
    {
        var go = new GameObject(name);
        go.layer = groundLayer;

        var mesh = new Mesh();
        // Single-sided stepped mesh matching voxel ChunkMeshCollider geometry:
        // floor at y=0 (x=-10..plateauStartX), vertical step wall at x=plateauStartX (y=0..plateauHeight),
        // top plateau at y=plateauHeight (x=plateauStartX..plateauEndX).
        float minZ = -10f;
        float maxZ = 10f;
        var vertices = new[]
        {
            // Floor (+Y)
            new Vector3(-10f, 0f, minZ),
            new Vector3(plateauStartX, 0f, minZ),
            new Vector3(plateauStartX, 0f, maxZ),
            new Vector3(-10f, 0f, maxZ),

            // Step front face (-X)
            new Vector3(plateauStartX, 0f, minZ),
            new Vector3(plateauStartX, plateauHeight, minZ),
            new Vector3(plateauStartX, plateauHeight, maxZ),
            new Vector3(plateauStartX, 0f, maxZ),

            // Top plateau (+Y)
            new Vector3(plateauStartX, plateauHeight, minZ),
            new Vector3(plateauEndX, plateauHeight, minZ),
            new Vector3(plateauEndX, plateauHeight, maxZ),
            new Vector3(plateauStartX, plateauHeight, maxZ),
        };
        var triangles = new[]
        {
            0, 2, 1, 0, 3, 2,
            4, 6, 5, 4, 7, 6,
            8, 10, 9, 8, 11, 10,
        };
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        var collider = go.AddComponent<MeshCollider>();
        collider.sharedMesh = mesh;
        createdObjects.Add(mesh);
        createdObjects.Add(go);
        return go;
    }

    CharacterController CreateController(bool marineProfile, float initialStepOffset = 0.3f)
    {
        var go = new GameObject(marineProfile ? "TestMarine" : "TestNoob");
        var controller = go.AddComponent<CharacterController>();
        if (marineProfile)
        {
            controller.height = 2.39f;
            controller.radius = 0.58f;
            controller.center = new Vector3(0f, 1.33f, 0f);
        }
        else
        {
            controller.height = 2.10f;
            controller.radius = 0.50f;
            controller.center = new Vector3(0f, 1.10f, 0f);
        }

        controller.slopeLimit = 45f;
        controller.skinWidth = 0.08f;
        controller.minMoveDistance = 0.001f;
        controller.stepOffset = initialStepOffset;
        createdObjects.Add(go);
        return controller;
    }

    static float PlaceOnFloor(CharacterController controller, float x, float floorY, float z)
    {
        SmoothStepClimber.GetCapsuleMetrics(controller, out float feetY, out _, out _, out _);
        float feetLocalY = feetY - controller.transform.position.y;
        controller.enabled = false;
        controller.transform.position = new Vector3(x, floorY - feetLocalY, z);
        controller.enabled = true;
        Physics.SyncTransforms();
        controller.Move(new Vector3(0f, -0.05f, 0f));
        SmoothStepClimber.GetCapsuleMetrics(controller, out float groundedFeetY, out _, out _, out _);
        return groundedFeetY;
    }

    struct SimulationStats
    {
        public float finalFeetY;
        public float finalX;
        public float maxPositiveDeltaY;
        public int climbingFrames;
        public float minFeetYAfterReachingTop;
        public bool everEnteredStep;
    }

    SimulationStats SimulateWalk(
        CharacterController controller,
        SmoothStepClimber climber,
        StepClimbSettings settings,
        Vector3 moveDir,
        float speed,
        float dt,
        int frames)
    {
        int mask = (1 << 0) | (1 << groundLayer);
        float verticalVelocity = -2f;
        SmoothStepClimber.GetCapsuleMetrics(controller, out float prevFeetY, out _, out _, out _);

        var stats = new SimulationStats
        {
            minFeetYAfterReachingTop = float.PositiveInfinity,
        };
        bool reachedOneBlock = false;

        for (int i = 0; i < frames; i++)
        {
            bool grounded = climber.IsStepping || controller.isGrounded;
            if (grounded && verticalVelocity < 0f)
                verticalVelocity = climber.IsStepping ? 0f : -2f;

            bool stepping = climber.UpdateStep(
                controller,
                settings,
                mask,
                grounded,
                true,
                moveDir,
                speed,
                speed,
                verticalVelocity,
                dt,
                out float stepDeltaY);

            if (stepping)
            {
                stats.everEnteredStep = true;
                stats.climbingFrames++;
                verticalVelocity = 0f;
            }
            else
            {
                if (climber.WasSteppingLastFrame && verticalVelocity <= 0f)
                    verticalVelocity = -2f;
                verticalVelocity += -15f * dt;
            }

            Vector3 motion = moveDir.normalized * (speed * dt)
                + new Vector3(0f, stepping ? stepDeltaY : verticalVelocity * dt, 0f);
            CollisionFlags flags = controller.Move(motion);
            if (climber.CompleteAfterMove(controller, flags))
                verticalVelocity = -2f;

            SmoothStepClimber.GetCapsuleMetrics(controller, out float currentFeetY, out _, out _, out _);
            float dy = currentFeetY - prevFeetY;
            if (dy > stats.maxPositiveDeltaY)
                stats.maxPositiveDeltaY = dy;
            if (currentFeetY >= 0.99f)
                reachedOneBlock = true;
            if (reachedOneBlock && currentFeetY < stats.minFeetYAfterReachingTop)
                stats.minFeetYAfterReachingTop = currentFeetY;

            prevFeetY = currentFeetY;
            stats.finalFeetY = currentFeetY;
            stats.finalX = controller.transform.position.x;
        }

        return stats;
    }

    [TestCase(true, 5f, 60f)]
    [TestCase(true, 11f, 60f)]
    [TestCase(false, 5f, 60f)]
    [TestCase(false, 11f, 60f)]
    [TestCase(true, 5f, 120f)]
    [TestCase(true, 11f, 30f)]
    public void SmoothClimb_OneBlockVoxelStep_AscendsGraduallyWithoutSnap(bool marine, float speed, float fps)
    {
        CreateVoxelStepMesh("StepMesh", 2.0f, 30.0f, 1.0f);
        var controller = CreateController(marine, 1.3f);
        var climber = new SmoothStepClimber();
        var settings = StepClimbSettings.Default;
        climber.SyncControllerStepOffset(controller, settings);
        Assert.LessOrEqual(controller.stepOffset, 0.301f, "High scene stepOffset should be capped");

        float initialFeetY = PlaceOnFloor(controller, 0.2f, 0f, 0f);
        Assert.AreEqual(0f, initialFeetY, 0.02f);

        float dt = 1f / fps;
        float simDuration = speed > 8f ? 0.8f : 1.2f;
        int frames = Mathf.CeilToInt(simDuration * fps);
        SimulationStats stats = SimulateWalk(controller, climber, settings, Vector3.right, speed, dt, frames);

        Assert.IsTrue(stats.everEnteredStep, "Expected smooth step climb to activate");
        Assert.GreaterOrEqual(stats.finalFeetY, 0.985f, "Character should reach top of 1-block plateau");
        Assert.GreaterOrEqual(stats.finalX, 3.0f, "Character should continue moving onto plateau");
        Assert.GreaterOrEqual(stats.climbingFrames, fps >= 59f ? 5 : 3, "Climb should span multiple frames smoothly");

        float maxAllowedPerFrameRise = fps >= 119f ? 0.14f : fps >= 59f ? 0.24f : 0.45f;
        Assert.LessOrEqual(stats.maxPositiveDeltaY, maxAllowedPerFrameRise,
            $"Single-frame vertical jump {stats.maxPositiveDeltaY:F3} exceeded smooth limit {maxAllowedPerFrameRise:F3}");
        Assert.GreaterOrEqual(stats.minFeetYAfterReachingTop, 0.98f,
            "Character should not drop sharply after clearing the edge");
        Assert.IsFalse(climber.IsStepping, "Climb state should complete once on plateau");
        Assert.AreEqual(0.30f, controller.stepOffset, 0.001f, "Base stepOffset should be restored after climb");
    }

    [Test]
    public void SmoothClimb_DiagonalApproach_ClimbsSmoothly()
    {
        CreateBox("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
        CreateBox("StepBlock", new Vector3(6f, 0.5f, 6f), new Vector3(8f, 1f, 8f));

        var controller = CreateController(true);
        var climber = new SmoothStepClimber();
        var settings = StepClimbSettings.Default;
        climber.SyncControllerStepOffset(controller, settings);
        PlaceOnFloor(controller, 0.5f, 0f, 0.5f);

        Vector3 diag = new Vector3(1f, 0f, 1f).normalized;
        SimulationStats stats = SimulateWalk(controller, climber, settings, diag, 5f, 1f / 60f, 90);

        Assert.IsTrue(stats.everEnteredStep);
        Assert.GreaterOrEqual(stats.finalFeetY, 0.985f);
        Assert.LessOrEqual(stats.maxPositiveDeltaY, 0.24f);
    }

    [TestCase(true, 5f)]
    [TestCase(true, 11f)]
    [TestCase(false, 5f)]
    [TestCase(false, 11f)]
    public void SmoothClimb_TightOneBlockDeepStairs_ClimbsThreeBlocksSmoothly(bool marine, float speed)
    {
        CreateBox("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 10f));
        CreateBox("Step1", new Vector3(11f, 0.5f, 0f), new Vector3(18f, 1f, 10f));
        CreateBox("Step2", new Vector3(11.5f, 1.5f, 0f), new Vector3(17f, 1f, 10f));
        CreateBox("Step3", new Vector3(12f, 2.5f, 0f), new Vector3(16f, 1f, 10f));

        var controller = CreateController(marine);
        var climber = new SmoothStepClimber();
        var settings = StepClimbSettings.Default;
        climber.SyncControllerStepOffset(controller, settings);
        PlaceOnFloor(controller, 0.5f, 0f, 0f);

        int frames = speed > 8f ? 60 : 100;
        SimulationStats stats = SimulateWalk(controller, climber, settings, Vector3.right, speed, 1f / 60f, frames);

        Assert.IsTrue(stats.everEnteredStep);
        Assert.GreaterOrEqual(stats.finalFeetY, 2.98f, "Should smoothly climb all three 1-block-deep stairs");
        Assert.LessOrEqual(stats.maxPositiveDeltaY, 0.24f, "No single-frame snap anywhere on stairs");
    }

    [Test]
    public void SmoothClimb_TwoBlockWall_DoesNotClimb()
    {
        CreateVoxelStepMesh("TwoBlockWall", 2.0f, 12.0f, 2.0f);
        var controller = CreateController(true);
        var climber = new SmoothStepClimber();
        var settings = StepClimbSettings.Default;
        climber.SyncControllerStepOffset(controller, settings);
        PlaceOnFloor(controller, 0.5f, 0f, 0f);

        SimulationStats stats = SimulateWalk(controller, climber, settings, Vector3.right, 5f, 1f / 60f, 60);

        Assert.IsFalse(stats.everEnteredStep, "2-block wall must not trigger step climb");
        Assert.Less(stats.finalFeetY, 0.05f, "Character must stay on ground floor in front of 2-block wall");
    }

    [Test]
    public void SmoothClimb_LowCeilingOverStep_DoesNotClimb()
    {
        CreateBox("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 10f));
        CreateBox("Step1", new Vector3(5f, 0.5f, 0f), new Vector3(6f, 1f, 10f));
        // Ceiling at y=2.8 leaves only 1.8m headroom above y=1.0, insufficient for 2.39m Space Marine.
        CreateBox("LowCeiling", new Vector3(5f, 3.3f, 0f), new Vector3(6f, 1f, 10f));

        var controller = CreateController(true);
        var climber = new SmoothStepClimber();
        var settings = StepClimbSettings.Default;
        climber.SyncControllerStepOffset(controller, settings);
        PlaceOnFloor(controller, 0.5f, 0f, 0f);

        SimulationStats stats = SimulateWalk(controller, climber, settings, Vector3.right, 5f, 1f / 60f, 60);

        Assert.IsFalse(stats.everEnteredStep, "Low ceiling should reject step climb");
        Assert.Less(stats.finalFeetY, 0.05f);
    }

    [Test]
    public void SmoothClimb_StopOrJumpMidClimb_CancelsAndRestoresStepOffset()
    {
        CreateBox("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 10f));
        CreateBox("Step1", new Vector3(5f, 0.5f, 0f), new Vector3(6f, 1f, 10f));

        var controller = CreateController(true);
        var climber = new SmoothStepClimber();
        var settings = StepClimbSettings.Default;
        climber.SyncControllerStepOffset(controller, settings);
        PlaceOnFloor(controller, 1.1f, 0f, 0f);

        int mask = (1 << 0) | (1 << groundLayer);
        bool started = false;
        for (int i = 0; i < 15; i++)
        {
            if (climber.UpdateStep(controller, settings, mask, true, true, Vector3.right, 5f, 5f, -2f, 1f / 60f, out float dy))
            {
                started = true;
                controller.Move(Vector3.right * (5f / 60f) + Vector3.up * dy);
                break;
            }
            controller.Move(Vector3.right * (5f / 60f) + Vector3.down * (2f / 60f));
        }

        Assert.IsTrue(started);
        Assert.IsTrue(climber.IsStepping);
        Assert.Less(controller.stepOffset, 0.1f);

        bool continuesWithoutInput = climber.UpdateStep(
            controller, settings, mask, true, false, Vector3.right, 5f, 0f, 0f, 1f / 60f, out _);
        Assert.IsFalse(continuesWithoutInput);
        Assert.IsFalse(climber.IsStepping);
        Assert.AreEqual(0.30f, controller.stepOffset, 0.001f);

        // Re-engage then cancel via jump velocity.
        Assert.IsTrue(climber.UpdateStep(
            controller, settings, mask, true, true, Vector3.right, 5f, 5f, -2f, 1f / 60f, out _));
        Assert.IsTrue(climber.IsStepping);

        bool continuesOnJump = climber.UpdateStep(
            controller, settings, mask, true, true, Vector3.right, 5f, 5f, 10f, 1f / 60f, out _);
        Assert.IsFalse(continuesOnJump);
        Assert.IsFalse(climber.IsStepping);
        Assert.AreEqual(0.30f, controller.stepOffset, 0.001f);
    }

    [Test]
    public void SmoothClimb_GrazingWallNearlyParallel_DoesNotClimb()
    {
        CreateBox("Floor", new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f));
        CreateBox("SideWall", new Vector3(0f, 0.5f, 3.0f), new Vector3(20f, 1f, 2f));

        var controller = CreateController(true);
        var climber = new SmoothStepClimber();
        var settings = StepClimbSettings.Default;
        climber.SyncControllerStepOffset(controller, settings);
        // SideWall starts at z = 2.0; effective radius = 0.66, place character brushing at z = 1.32 moving almost along +X.
        PlaceOnFloor(controller, -3.0f, 0f, 1.32f);

        Vector3 grazingDir = new Vector3(1f, 0f, 0.05f).normalized;
        SimulationStats stats = SimulateWalk(controller, climber, settings, grazingDir, 5f, 1f / 60f, 60);

        Assert.IsFalse(stats.everEnteredStep, "Parallel wall grazing should not climb onto side wall");
        Assert.Less(stats.finalFeetY, 0.05f);
    }
}
