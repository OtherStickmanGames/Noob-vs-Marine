using System.Collections.Generic;
using Legacy.Voxel;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

public class VoxelStructuralIntegrityTests
{
    sealed class TestWorldHost : VoxelStructuralIntegritySystem.IWorldHost
    {
        public readonly Dictionary<Vector3, Chunck> Chunks = new Dictionary<Vector3, Chunck>();
        public readonly List<int3> BlockRemovedEvents = new List<int3>();
        public readonly List<GameObject> ObjectsToDestroy = new List<GameObject>();
        public readonly Transform Root;

        public int ChunkSize { get; }
        public int MapWidth { get; }
        public int MapHeight { get; }
        public int WallTopY { get; }
        public bool AnchorOuterWalls { get; set; }
        public Material SharedMaterial => null;
        public Transform FragmentParent => Root;

        public TestWorldHost(int chunkSize, int mapWidth, int mapHeight, int wallTopY = 32, bool anchorOuterWalls = true)
        {
            ChunkSize = chunkSize;
            MapWidth = mapWidth;
            MapHeight = mapHeight;
            WallTopY = wallTopY;
            AnchorOuterWalls = anchorOuterWalls;
            var rootGo = new GameObject("StructuralTestRoot");
            Root = rootGo.transform;
            ObjectsToDestroy.Add(rootGo);
        }

        public Chunck GetOrCreateChunk(int cx, int cy, int cz)
        {
            var key = new Vector3(cx, cy, cz);
            if (Chunks.TryGetValue(key, out Chunck existing) && existing != null)
                return existing;

            var go = new GameObject($"Chunk_{cx}_{cy}_{cz}");
            go.transform.SetParent(Root, false);
            var chunk = go.AddComponent<Chunck>();
            chunk.size = ChunkSize;
            chunk.key = new Vector3Int(cx, cy, cz);
            chunk.pos = new Vector3(cx * ChunkSize, cy * ChunkSize, cz * ChunkSize);
            chunk.blocks = new NativeArray<byte>(ChunkSize * ChunkSize * ChunkSize, Allocator.Persistent);
            Chunks[key] = chunk;
            ObjectsToDestroy.Add(go);
            return chunk;
        }

        public void SetWorldBlock(int bx, int by, int bz, byte id)
        {
            int cx = VoxelChunkVolume.FloorDiv(bx, ChunkSize);
            int cy = VoxelChunkVolume.FloorDiv(by, ChunkSize);
            int cz = VoxelChunkVolume.FloorDiv(bz, ChunkSize);
            var chunk = GetOrCreateChunk(cx, cy, cz);
            chunk.SetBlock(bx - (cx * ChunkSize), by - (cy * ChunkSize), bz - (cz * ChunkSize), id);
        }

        public byte GetWorldBlock(int bx, int by, int bz)
        {
            int cx = VoxelChunkVolume.FloorDiv(bx, ChunkSize);
            int cy = VoxelChunkVolume.FloorDiv(by, ChunkSize);
            int cz = VoxelChunkVolume.FloorDiv(bz, ChunkSize);
            if (!Chunks.TryGetValue(new Vector3(cx, cy, cz), out Chunck chunk) || chunk == null)
                return 0;

            return chunk.GetBlock(bx - (cx * ChunkSize), by - (cy * ChunkSize), bz - (cz * ChunkSize));
        }

        public void RegisterAllChunks(VoxelStructuralIntegritySystem system)
        {
            foreach (var kv in Chunks)
                system.NotifyChunkCreated(new int3(kv.Value.key.x, kv.Value.key.y, kv.Value.key.z));
        }

        public bool TryGetChunk(int3 key, out Chunck chunk)
        {
            return Chunks.TryGetValue(new Vector3(key.x, key.y, key.z), out chunk);
        }

        public bool ClearBlockFromDetach(int bx, int by, int bz, bool queueMesh)
        {
            int cx = VoxelChunkVolume.FloorDiv(bx, ChunkSize);
            int cy = VoxelChunkVolume.FloorDiv(by, ChunkSize);
            int cz = VoxelChunkVolume.FloorDiv(bz, ChunkSize);
            if (!Chunks.TryGetValue(new Vector3(cx, cy, cz), out Chunck chunk) || chunk == null || !chunk.blocks.IsCreated)
                return false;

            int lx = bx - (cx * ChunkSize);
            int ly = by - (cy * ChunkSize);
            int lz = bz - (cz * ChunkSize);
            if (chunk.GetBlock(lx, ly, lz) == 0)
                return false;

            chunk.SetBlock(lx, ly, lz, 0);
            return true;
        }

        public void NotifyBlockRemovedEvent(int bx, int by, int bz)
        {
            BlockRemovedEvents.Add(new int3(bx, by, bz));
        }

        public bool MeshPending { get; set; }
        public bool IsChunkMeshPending(int3 key) => MeshPending;

        public void Dispose()
        {
            foreach (var kv in Chunks)
            {
                if (kv.Value != null)
                    kv.Value.ReleaseResources(immediate: true);
            }
            Chunks.Clear();

            for (int i = ObjectsToDestroy.Count - 1; i >= 0; i--)
            {
                if (ObjectsToDestroy[i] != null)
                    Object.DestroyImmediate(ObjectsToDestroy[i]);
            }
            ObjectsToDestroy.Clear();
        }
    }

    static void PumpUntilIdle(VoxelStructuralIntegritySystem system, float budgetMs = 2.0f, int maxSteps = 2000)
    {
        for (int i = 0; i < maxSteps && system.HasPendingWork; i++)
            system.Tick(budgetMs);

        Assert.IsFalse(system.HasPendingWork, "Structural integrity system did not finish within step limit.");
    }

    [Test]
    public void GenerateFragmentMeshJob_SingleVoxelAndAO_ValidWindingUVsAndExactBounds()
    {
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        // 3x2x3 L-shaped volume with concave corner to exercise AO and diagonal flips.
        int3 dims = new int3(3, 2, 3);
        var blocks = new NativeArray<byte>(dims.x * dims.y * dims.z, Allocator.TempJob);
        var padded = new NativeList<byte>(Allocator.TempJob);
        var verts = new NativeList<float3>(Allocator.TempJob);
        var normals = new NativeList<float3>(Allocator.TempJob);
        var tris = new NativeList<int>(Allocator.TempJob);
        var uvs = new NativeList<float2>(Allocator.TempJob);
        var uvTiles = new NativeList<float2>(Allocator.TempJob);
        var colors = new NativeList<Color32>(Allocator.TempJob);

        int Idx(int x, int y, int z) => (x * dims.y * dims.z) + (z * dims.y) + y;
        blocks[Idx(0, 0, 0)] = 1; // Grass (distinct top/side/bottom tiles)
        blocks[Idx(1, 0, 0)] = 2; // Stone
        blocks[Idx(0, 0, 1)] = 2;
        blocks[Idx(1, 0, 1)] = 2;
        blocks[Idx(1, 1, 1)] = 2; // Raised corner casting AO onto floor

        float3 origin = new float3(-1.5f, -0.5f, -1.5f);

        try
        {
            new GenerateFragmentMeshJob
            {
                dims = dims,
                gridOriginLocal = origin,
                blocks = blocks,
                uvLookup = uvLookup,
                paddedScratch = padded,
                vertices = verts,
                normals = normals,
                triangles = tris,
                uvs = uvs,
                uvTiles = uvTiles,
                colors = colors
            }.Run();

            Assert.Greater(verts.Length, 0);
            Assert.AreEqual(verts.Length, normals.Length);
            Assert.AreEqual(verts.Length, uvs.Length);
            Assert.AreEqual(verts.Length, uvTiles.Length);
            Assert.AreEqual(verts.Length, colors.Length);

            bool sawDarkAO = false;
            for (int i = 0; i < colors.Length; i++)
            {
                if (colors[i].r < 200)
                    sawDarkAO = true;
            }
            Assert.IsTrue(sawDarkAO, "Fragment greedy mesh should keep concave voxel AO.");

            for (int t = 0; t < tris.Length; t += 3)
            {
                float3 v0 = verts[tris[t]];
                float3 v1 = verts[tris[t + 1]];
                float3 v2 = verts[tris[t + 2]];
                float3 cross = math.cross(v1 - v0, v2 - v0);
                Assert.Greater(math.dot(cross, normals[tris[t]]), 0.9f, $"Triangle {t / 3} has inverted winding for normal {normals[tris[t]]}");
            }

            BlockUVS grass = BlockUVS.GetBlock(1);
            bool sawGrassTop = false, sawGrassBottom = false, sawGrassSide = false;
            for (int i = 0; i < verts.Length; i++)
            {
                if (!uvTiles[i].Equals(new float2(grass.TextureX, grass.TextureY))
                    && !uvTiles[i].Equals(new float2(grass.TextureXBottom, grass.TextureYBottom))
                    && !uvTiles[i].Equals(new float2(grass.TextureXSide, grass.TextureYSide)))
                    continue;

                if (normals[i].y > 0.5f && uvTiles[i].Equals(new float2(grass.TextureX, grass.TextureY))) sawGrassTop = true;
                if (normals[i].y < -0.5f && uvTiles[i].Equals(new float2(grass.TextureXBottom, grass.TextureYBottom))) sawGrassBottom = true;
                if (math.abs(normals[i].y) < 0.5f && uvTiles[i].Equals(new float2(grass.TextureXSide, grass.TextureYSide))) sawGrassSide = true;
            }
            Assert.IsTrue(sawGrassTop && sawGrassBottom && sawGrassSide);
        }
        finally
        {
            uvLookup.Dispose();
            blocks.Dispose();
            padded.Dispose();
            verts.Dispose();
            normals.Dispose();
            tris.Dispose();
            uvs.Dispose();
            uvTiles.Dispose();
            colors.Dispose();
        }
    }

    [Test]
    public void BuildFragmentCollidersJob_GreedyMergeAndOverflowFallback_CoversEverySolidVoxel()
    {
        int3 dims = new int3(6, 5, 6);
        int total = dims.x * dims.y * dims.z;
        var blocks = new NativeArray<byte>(total, Allocator.TempJob);
        var boxes = new NativeList<FragmentBoxDesc>(Allocator.TempJob);

        int Idx(int x, int y, int z) => (x * dims.y * dims.z) + (z * dims.y) + y;

        // 1) Solid 4x2x4 block should merge cleanly into a single BoxCollider!
        for (int x = 0; x < 4; x++)
            for (int y = 0; y < 2; y++)
                for (int z = 0; z < 4; z++)
                    blocks[Idx(x, y, z)] = 2;

        try
        {
            new BuildFragmentCollidersJob
            {
                dims = dims,
                maxColliders = 32,
                blocks = blocks,
                outBoxes = boxes
            }.Run();

            Assert.AreEqual(1, boxes.Length, "Solid rectangular block should collapse to 1 BoxCollider.");
            Assert.AreEqual(new int3(0, 0, 0), boxes[0].min);
            Assert.AreEqual(new int3(4, 2, 4), boxes[0].size);

            // 2) Checkerboard forces overflow past maxColliders=12 -> fallback must stay <= 12 and cover 100% of solid cells.
            for (int x = 0; x < dims.x; x++)
                for (int y = 0; y < dims.y; y++)
                    for (int z = 0; z < dims.z; z++)
                        blocks[Idx(x, y, z)] = ((x + y + z) & 1) == 0 ? (byte)2 : (byte)0;

            new BuildFragmentCollidersJob
            {
                dims = dims,
                maxColliders = 12,
                blocks = blocks,
                outBoxes = boxes
            }.Run();

            Assert.Greater(boxes.Length, 0);
            Assert.LessOrEqual(boxes.Length, 12, "Fallback must respect maxColliders.");

            for (int x = 0; x < dims.x; x++)
            {
                for (int y = 0; y < dims.y; y++)
                {
                    for (int z = 0; z < dims.z; z++)
                    {
                        if (blocks[Idx(x, y, z)] == 0)
                            continue;

                        bool covered = false;
                        for (int b = 0; b < boxes.Length; b++)
                        {
                            int3 mn = boxes[b].min;
                            int3 mx = mn + boxes[b].size;
                            if (x >= mn.x && x < mx.x && y >= mn.y && y < mx.y && z >= mn.z && z < mx.z)
                            {
                                covered = true;
                                break;
                            }
                        }
                        Assert.IsTrue(covered, $"Solid voxel ({x},{y},{z}) was not covered by any collider box.");
                    }
                }
            }
        }
        finally
        {
            blocks.Dispose();
            boxes.Dispose();
        }
    }

    [Test]
    public void CutTreeTrunk_DetachesCanopyAtExactWorldPositionWithZeroPop()
    {
        var host = new TestWorldHost(chunkSize: 8, mapWidth: 32, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var settings = VoxelStructuralSettings.Default;
        settings.frameBudgetMs = 2.0f;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);

        try
        {
            // Ground floor at y=0.
            for (int x = 0; x < 20; x++)
                for (int z = 0; z < 20; z++)
                    host.SetWorldBlock(x, 0, z, (byte)BlockID.BADROCK);

            // Tree trunk at (10, 1..5, 10).
            for (int y = 1; y <= 5; y++)
                host.SetWorldBlock(10, y, 10, BLOCKS.WOOD);

            // Tree canopy: 3x3x3 centered at (10, 7, 10) -> 27 blocks, total above cut = trunk(y=3..5 -> 3) + canopy(27) = 30 blocks.
            for (int x = 9; x <= 11; x++)
                for (int y = 6; y <= 8; y++)
                    for (int z = 9; z <= 11; z++)
                        host.SetWorldBlock(x, y, z, (byte)BlockID.SPRUCE);

            host.RegisterAllChunks(system);

            // Cut trunk at y=2!
            system.BeginEditBatch();
            host.SetWorldBlock(10, 2, 10, 0);
            system.NotifyBlockDestroyed(10, 2, 10);
            system.EndEditBatch(new Vector3(9.5f, 2.5f, 10.5f), radius: 0, recordBlast: false);

            PumpUntilIdle(system);

            Assert.AreEqual(1, system.ActiveFragmentCount, "Upper trunk + canopy should detach as exactly one fragment.");
            VoxelFragment tree = system.ActiveFragments[0];
            Assert.AreEqual(30, tree.SolidCount, "Expected 3 trunk + 27 canopy voxels.");
            Assert.AreEqual(VoxelFragment.FragmentLayer, tree.gameObject.layer);
            Assert.IsFalse(Physics.GetIgnoreLayerCollision(tree.gameObject.layer, tree.gameObject.layer),
                "Fragments layer must collide with itself.");
            Assert.IsFalse(tree.body.isKinematic);
            Assert.Greater(tree.ActiveColliderCount, 0);

            // Verify stump at y=1 stays grounded in world, while canopy is cleared from world.
            Assert.AreEqual(BLOCKS.WOOD, host.GetWorldBlock(10, 1, 10));
            Assert.AreEqual(0, host.GetWorldBlock(10, 3, 10));
            Assert.AreEqual(0, host.GetWorldBlock(10, 7, 10));

            // Verify exact world-space bounds match terrain's [bx-1, bx] x [by, by+1] x [bz, bz+1] contract.
            Bounds wb = tree.ComputeWorldBounds();
            Assert.AreEqual(8f, wb.min.x, 0.01f);   // min bx=9 -> worldX=8
            Assert.AreEqual(11f, wb.max.x, 0.01f);  // max bx=11 -> worldX=11
            Assert.AreEqual(3f, wb.min.y, 0.01f);   // min by=3
            Assert.AreEqual(9f, wb.max.y, 0.01f);   // max by=8 -> top=9
            Assert.AreEqual(9f, wb.min.z, 0.01f);   // min bz=9
            Assert.AreEqual(12f, wb.max.z, 0.01f);  // max bz=11 -> maxZ=12

            // Verify rendered mesh world bounds overlap voxel bounds identically (zero visual pop).
            Bounds mb = tree.SharedMesh.bounds;
            Vector3 meshMinWorld = tree.transform.TransformPoint(mb.min);
            Vector3 meshMaxWorld = tree.transform.TransformPoint(mb.max);
            Assert.AreEqual(wb.min.x, meshMinWorld.x, 0.01f);
            Assert.AreEqual(wb.min.y, meshMinWorld.y, 0.01f);
            Assert.AreEqual(wb.min.z, meshMinWorld.z, 0.01f);
            Assert.AreEqual(wb.max.x, meshMaxWorld.x, 0.01f);
            Assert.AreEqual(wb.max.y, meshMaxWorld.y, 0.01f);
            Assert.AreEqual(wb.max.z, meshMaxWorld.z, 0.01f);

            // Verify BlockRemoved event drained for every detached voxel (foliage cleanup).
            Assert.AreEqual(30, host.BlockRemovedEvents.Count);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void FragmentNavigation_FullPoolBatchesSettleAndClearWithoutLosingColumns()
    {
        const int count = 32, side = 16;
        var host = new TestWorldHost(16, 160, 96);
        var settings = VoxelStructuralSettings.Default;
        settings.maxActiveFragments = count;
        settings.fragmentLifetime = 0;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);
        using var nav = new SurfaceNavigator(160, 96, 3, true);
        using var fragments = new FragmentNavigation(nav, count);
        using var agents = new NativeArray<AgentFrame>(24, Allocator.TempJob);
        using var decisions = new NativeArray<AgentDecision>(24, Allocator.TempJob);
        int X(int i) => 2 + (i % 8) * 19;
        int Z(int i) => 2 + (i / 8) * 19;
        try
        {
            for (int i = 0; i < count; i++)
            {
                host.SetWorldBlock(X(i), 5, Z(i), (byte)BlockID.STONE);
                for (int x = 0; x < side; x++)
                    for (int z = 0; z < side; z++)
                        host.SetWorldBlock(X(i) + x, 6, Z(i) + z, (byte)BlockID.STONE);
            }
            host.RegisterAllChunks(system);
            system.BeginEditBatch();
            for (int i = 0; i < count; i++)
            {
                host.SetWorldBlock(X(i), 5, Z(i), 0);
                system.NotifyBlockDestroyed(X(i), 5, Z(i));
            }
            system.EndEditBatch(Vector3.zero, 0, false);
            PumpUntilIdle(system);
            Assert.AreEqual(count, system.ActiveFragmentCount);
            for (int i = 0; i < nav.field.solid.Length; i++) nav.field.solid[i] = 1UL << 4;
            var input = agents;
            var output = decisions;
            for (int i = 0; i < agents.Length; i++)
                input[i] = new AgentFrame
                {
                    body = new NavBody { height = 2, radius = .58f, speed = 10 },
                    feet = new float3(X(i) + 4, 5, Z(i) - .35f), grounded = true, steer = true, length = 1
                };

            int frame = 0;
            var samples = new double[160];
            for (int pass = 0; pass < 10; pass++)
            {
                bool resting = (pass & 1) == 0;
                foreach (var f in system.ActiveFragments)
                {
                    if (resting) f.body.Sleep();
                    else { f.body.WakeUp(); f.body.linearVelocity = Vector3.right * 2; }
                }
                for (int j = 0; j < 20; j++)
                {
                    for (int i = 0; i < agents.Length; i++)
                        output[i] = new AgentDecision
                        {
                            supported = true, direction = new float2(0, 1), arrival = Passage.Walk,
                            waypointXZ = input[i].feet.xz + new float2(0, 3)
                        };
                    fragments.Tick(++frame, system, input, output);
                    if (pass >= 2) samples[frame - 41] = fragments.LastMilliseconds;
                }
                Assert.IsFalse(fragments.RefreshPending);
                for (int i = 0; i < count; i++)
                    Assert.AreEqual(resting, nav.field.Supported(new float3(X(i) + 14, 7, Z(i) + 15)));
            }
            System.Array.Sort(samples);
            Debug.Log($"Fragment navigation (32 bodies, 24 agents, 160 warmed ticks): median {samples[80]:F3}, p95 {samples[151]:F3}, max {samples[159]:F3} ms.");
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [TestCase("Player Noob Variant")]
    [TestCase("Space Marine Base Variant")]
    public void PlayerLanding_FragmentSupportsRejumpButNotWallJump(string prefabName)
    {
        var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/{prefabName}.prefab");
        var actor = new GameObject("LandingTest") { layer = LayerMask.NameToLayer("Character") };
        var piece = new GameObject("FragmentBoxCollider") { layer = VoxelFragment.FragmentLayer };
        try
        {
            // Use the playable prefab's ground probe and capsule away from the open scene.
            Vector3 top = new Vector3(3000, 100, 3000);
            piece.transform.position = top - Vector3.up * .5f;
            piece.AddComponent<BoxCollider>().size = new Vector3(6, 1, 6);
            actor.transform.position = top + Vector3.up;
            var capsule = actor.AddComponent<CharacterController>();
            UnityEditor.EditorUtility.CopySerialized(prefab.GetComponent<CharacterController>(), capsule);
            var player = actor.AddComponent<StarterAssets.ThirdPersonController>();
            UnityEditor.EditorUtility.CopySerialized(prefab.GetComponent<StarterAssets.ThirdPersonController>(), player);
            player.CinemachineCameraTarget = actor;
            player.JumpTimeout = 0;
            var input = actor.AddComponent<StarterAssets.StarterAssetsInputs>();
            var animator = actor.AddComponent<Animator>();
            animator.runtimeAnimatorController = UnityEditor.AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(
                "Assets/Character/Animations/StarterAssetsThirdPerson.controller");
            animator.Rebind();
            const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance;
            void Invoke(string method) => player.GetType().GetMethod(method, instance).Invoke(player, null);
            Invoke("Start");
            // Keep the test independent of any input singleton in the open scene.
            player.GetType().GetField("_input", instance).SetValue(player, input);
            Physics.SyncTransforms();
            animator.SetBool("FreeFall", true);
            capsule.Move(Vector3.down * 2);
            Assert.IsTrue(capsule.isGrounded);
            Invoke("GroundedCheck");
            Assert.IsTrue(player.Grounded, "Player ground probe missed the fragment below the capsule.");
            Invoke("JumpAndGravity");
            Assert.IsTrue(animator.GetBool("Grounded"));
            Assert.IsFalse(animator.GetBool("FreeFall"));
            input.JumpInput(true);
            Invoke("JumpAndGravity");
            Assert.IsTrue(animator.GetBool("Jump"));

            // The sphere overlaps a fragment at the side, but the capsule is airborne.
            piece.transform.position = actor.transform.position + new Vector3(3.25f, -.7f, 0);
            Physics.SyncTransforms();
            capsule.Move(Vector3.up * .1f);
            Assert.IsFalse(capsule.isGrounded);
            Assert.IsTrue(Physics.CheckSphere(actor.transform.position - Vector3.up * player.GroundedOffset,
                player.GroundedRadius, 1 << VoxelFragment.FragmentLayer));
            Invoke("GroundedCheck");
            Assert.IsFalse(player.Grounded);
            Assert.IsFalse(animator.GetBool("Grounded"));
        }
        finally
        {
            Object.DestroyImmediate(actor);
            Object.DestroyImmediate(piece);
        }
    }

    [Test]
    public void FragmentNavigation_ControllerWalksOnFallenPillar()
    {
        var host = new TestWorldHost(16, 64, 64);
        var settings = VoxelStructuralSettings.Default;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);
        using var nav = new SurfaceNavigator(64, 64, 3, true);
        using var fragments = new FragmentNavigation(nav, settings.maxActiveFragments);
        try
        {
            for (int y = 2; y <= 13; y++)
                for (int z = 20; z <= 23; z++)
                    host.SetWorldBlock(20, y, z, (byte)BlockID.STONE);
            host.SetWorldBlock(20, 1, 20, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);
            system.BeginEditBatch();
            host.SetWorldBlock(20, 1, 20, 0);
            system.NotifyBlockDestroyed(20, 1, 20);
            system.EndEditBatch(Vector3.zero, 0, false);
            PumpUntilIdle(system);
            var pillar = system.ActiveFragments[0];
            pillar.ApplyPose(new Vector3(24, 29.5f, 24), Quaternion.Euler(0, 0, 90));
            pillar.body.Sleep();
            for (int i = 0; i < 10; i++) fragments.Tick(i, system);

            var actor = new GameObject("FragmentWalker") { layer = LayerMask.NameToLayer("Character") };
            host.ObjectsToDestroy.Add(actor);
            actor.transform.position = new Vector3(21, 30.1f, 24);
            var controller = actor.AddComponent<CharacterController>();
            controller.height = 2.1f;
            controller.center = Vector3.up * 1.1f;
            controller.radius = .5f;
            controller.stepOffset = .3f;
            Physics.SyncTransforms();
            var body = new NavBody { radius = .5f, height = 2.1f, step = .3f };
            Assert.IsTrue(nav.field.Walk(new float3(21, 30, 24), new float3(27, 30, 24), body));
            controller.Move(Vector3.down * .3f);
            for (int i = 0; i < 30; i++)
            {
                controller.Move(new Vector3(.2f, -.05f, 0));
                Assert.IsTrue(controller.isGrounded);
            }
            Assert.AreEqual(27f, actor.transform.position.x, .1f);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void FragmentNavigation_ControllerAtWallGetsOutAndWalksAroundIt()
    {
        var host = new TestWorldHost(16, 64, 64);
        var settings = VoxelStructuralSettings.Default;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);
        using var nav = new SurfaceNavigator(64, 64, 3, true);
        using var fragments = new FragmentNavigation(nav, settings.maxActiveFragments);
        using var inputs = new NativeArray<AgentFrame>(1, Allocator.TempJob);
        using var decisions = new NativeArray<AgentDecision>(1, Allocator.TempJob);
        try
        {
            for (int x = 20; x < 26; x++)
                for (int y = 2; y < 8; y++)
                    host.SetWorldBlock(x, y, 20, (byte)BlockID.STONE);
            host.SetWorldBlock(20, 1, 20, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);
            system.BeginEditBatch();
            host.SetWorldBlock(20, 1, 20, 0);
            system.NotifyBlockDestroyed(20, 1, 20);
            system.EndEditBatch(Vector3.zero, 0, false);
            PumpUntilIdle(system);
            var wall = system.ActiveFragments[0];
            wall.ApplyPose(new Vector3(24.1f, 33, 24), Quaternion.Euler(0, 90, 0));
            wall.body.Sleep();

            var floor = new GameObject("Floor") { layer = LayerMask.NameToLayer("Ground") };
            host.ObjectsToDestroy.Add(floor);
            floor.transform.position = new Vector3(32, 29.5f, 32);
            floor.AddComponent<BoxCollider>().size = new Vector3(64, 1, 64);
            for (int i = 0; i < nav.field.solid.Length; i++) nav.field.solid[i] = 1UL << 29;
            nav.Sample(0, nav.field.floors.Length);
            var actor = new GameObject("CornerWalker") { layer = LayerMask.NameToLayer("Character") };
            host.ObjectsToDestroy.Add(actor);
            actor.transform.position = new Vector3(22, 30.1f, 24);
            var controller = actor.AddComponent<CharacterController>();
            controller.height = 2.1f;
            controller.center = Vector3.up * 1.1f;
            controller.radius = .5f;
            Physics.SyncTransforms();
            var body = new NavBody { radius = .5f, height = 2.1f, step = .3f, speed = 10, gravity = 15 };
            float3 Feet() => new float3(actor.transform.position.x, 30, actor.transform.position.z);
            int frame = 0;
            for (int i = 0; i < 12; i++)
            {
                controller.Move(new Vector3(.2f, -.05f, 0));
                fragments.Tick(++frame, system);
            }
            Assert.IsTrue(controller.isGrounded);
            Assert.IsFalse(nav.field.Clear(Feet(), body), "The controller touches the real face inside a rounded grid cell.");
            var input = inputs;
            var output = decisions;
            for (int i = 0; i < 30 && !nav.field.Clear(Feet(), body); i++)
            {
                input[0] = new AgentFrame { body = body, grounded = true, steer = true, feet = Feet() };
                output[0] = new AgentDecision { supported = true, waypoint = -1 };
                fragments.Tick(++frame, system, inputs, decisions);
                var d = output[0].direction;
                controller.Move(new Vector3(d.x * .12f, -.05f, d.y * .12f));
            }
            Assert.IsTrue(nav.field.Clear(Feet(), body), "A bot with no route must be able to step away from the fragment.");
            float3 goal = new float3(33, 30, 24);
            nav.Begin(new RouteQuery { start = Feet(), target = goal, range = .1f, body = body }, 0);
            for (int i = 0; i < 100 && nav.Advance(16) == RouteState.Running; i++) { }
            Assert.AreEqual(RouteState.Found, nav.State);
            for (int i = nav.job.result.Length - 1; i >= 0; i--)
            {
                float2 aim = nav.job.result[i].position.xz;
                for (int j = 0; j < 100 && math.distance(Feet().xz, aim) > .1f; j++)
                {
                    float2 d = math.normalizesafe(aim - Feet().xz);
                    controller.Move(new Vector3(d.x * .12f, -.05f, d.y * .12f));
                }
                Assert.Less(math.distance(Feet().xz, aim), .11f);
            }
            Assert.Less(math.distance(Feet(), goal), .11f);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void FragmentNavigation_TracksSleepingMovingSplitAndRecycledBodies()
    {
        var host = new TestWorldHost(8, 32, 32);
        var settings = VoxelStructuralSettings.Default;
        settings.maxActiveFragments = 2;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);
        using var nav = new SurfaceNavigator(32, 32, 3, true);
        using var fragments = new FragmentNavigation(nav, settings.maxActiveFragments);
        int frame = 0;
        void UpdateMap()
        {
            for (int i = 0; i < 12; i++) fragments.Tick(++frame, system);
            Assert.IsFalse(fragments.RefreshPending);
        }
        void DropBeam(int z)
        {
            for (int x = 5; x <= 11; x++) host.SetWorldBlock(x, 6, z, (byte)BlockID.STONE);
            host.SetWorldBlock(5, 5, z, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);
            system.BeginEditBatch();
            host.SetWorldBlock(5, 5, z, 0);
            system.NotifyBlockDestroyed(5, 5, z);
            system.EndEditBatch(Vector3.zero, 0, false);
            PumpUntilIdle(system);
        }
        bool Floor(int x, int z) => nav.field.Supported(new float3(x + .5f, 7, z + .5f));
        try
        {
            DropBeam(10);
            var beam = system.ActiveFragments[0];
            beam.body.Sleep();
            UpdateMap();
            Assert.IsTrue(Floor(7, 10));
            int revision = nav.Revision;
            beam.body.WakeUp();
            beam.body.linearVelocity = Vector3.forward * 3;
            fragments.Tick(frame, system);
            Assert.AreEqual(revision, nav.Revision, "A second call in the same frame must not start another slice.");
            UpdateMap();
            Assert.IsFalse(Floor(7, 10));

            beam.ApplyPose(beam.body.position + Vector3.forward * 3, Quaternion.identity);
            beam.body.Sleep();
            UpdateMap();
            Assert.IsFalse(Floor(7, 10));
            Assert.IsTrue(Floor(7, 13));
            Assert.AreEqual(1, beam.DestroySphereWorld(new Vector3(4.5f, 6.5f, 13.5f), 0));
            PumpUntilIdle(system);
            Assert.AreEqual(1, system.ActiveFragmentCount);
            beam.body.Sleep();
            UpdateMap();
            Assert.IsFalse(Floor(4, 13));
            Assert.IsTrue(Floor(7, 13), "A chipped beam must remain in the map after its colliders have been rebuilt.");
            Assert.AreEqual(1, beam.DestroySphereWorld(new Vector3(7.5f, 6.5f, 13.5f), 0));
            PumpUntilIdle(system);
            Assert.AreEqual(2, system.ActiveFragmentCount);
            foreach (var part in system.ActiveFragments) part.body.Sleep();
            UpdateMap();
            Assert.IsFalse(Floor(7, 13));
            Assert.IsTrue(Floor(5, 13) && Floor(9, 13));
            while (system.ActiveFragmentCount > 0) system.ReleaseFragment(system.ActiveFragments[0]);
            DropBeam(20);
            system.ActiveFragments[0].body.Sleep();
            UpdateMap();
            Assert.IsFalse(Floor(5, 13) || Floor(9, 13));
            Assert.IsTrue(Floor(7, 20));
            system.ReleaseFragment(system.ActiveFragments[0]);
            UpdateMap();
            Assert.IsFalse(Floor(7, 20));
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void FragmentEffects_FollowTheCutOnceAndIgnoreChipsAndRecycling()
    {
        var host = new TestWorldHost(16, 32, 32);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: false);
        var events = new List<FragmentEffect>();
        system.FragmentEffectRequested += events.Add;
        try
        {
            for (int x = 5; x <= 11; x++) host.SetWorldBlock(x, 6, 10, BLOCKS.WOOD);
            host.SetWorldBlock(5, 5, 10, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);
            system.BeginEditBatch();
            host.SetWorldBlock(5, 5, 10, 0);
            system.NotifyBlockDestroyed(5, 5, 10);
            system.EndEditBatch(new Vector3(4.5f, 5.5f, 10.5f), 0);
            PumpUntilIdle(system);
            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(BLOCKS.WOOD, events[0].block);
            Assert.AreEqual(7, events[0].blocks);
            Assert.AreEqual(Vector3.down, events[0].normal);
            Assert.AreEqual(new Vector3(4.5f, 6, 10.5f), events[0].point);

            var beam = system.ActiveFragments[0];
            beam.DestroySphereWorld(beam.LocalVoxelCenterToWorld(0, 0, 0), 0);
            PumpUntilIdle(system);
            Assert.AreEqual(1, events.Count, "A chip without a split already has bullet impact FX.");
            beam.ApplyPose(new Vector3(8, 12, 9), Quaternion.Euler(0, 43, 0));
            Vector3 cut = beam.LocalVoxelCenterToWorld(2, 0, 0);
            beam.DestroySphereWorld(cut, 0);
            PumpUntilIdle(system);
            Assert.AreEqual(2, system.ActiveFragmentCount);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual(2, events[1].blocks);
            Assert.Less(Vector3.Distance(cut, events[1].point), .001f);
            Assert.AreEqual(BLOCKS.WOOD, events[1].block);
            while (system.ActiveFragmentCount > 0) system.ReleaseFragment(system.ActiveFragments[0]);
            Assert.AreEqual(2, events.Count);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void FragmentSplit_CarvingMiddleSplitsIntoTwoIndependentPooledPieces_ThenRecyclesToZero()
    {
        var host = new TestWorldHost(chunkSize: 8, mapWidth: 32, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var settings = VoxelStructuralSettings.Default;
        settings.initialPoolSize = 4;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);

        try
        {
            // Floating horizontal bridge bar (7x1x1) at y=6 -> detaches as one fragment.
            for (int x = 5; x <= 11; x++)
                host.SetWorldBlock(x, 6, 10, (byte)BlockID.STONE);
            host.SetWorldBlock(5, 5, 10, (byte)BlockID.STONE); // tiny stub removed to trigger BFS
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(5, 5, 10, 0);
            system.NotifyBlockDestroyed(5, 5, 10);
            system.EndEditBatch(new Vector3(4.5f, 5.5f, 10.5f), 0, recordBlast: false);
            PumpUntilIdle(system);

            Assert.AreEqual(1, system.ActiveFragmentCount);
            VoxelFragment bridge = system.ActiveFragments[0];
            Assert.AreEqual(7, bridge.SolidCount);

            // Carve center voxel (bx=8 => world center (7.5, 6.5, 10.5)) -> splits into 2 pieces of 3 voxels each!
            var destroyed = new List<DestructedBlockData>();
            int removed = bridge.DestroySphereWorld(new Vector3(7.5f, 6.5f, 10.5f), radius: 0, destroyedBlocks: destroyed);
            Assert.AreEqual(1, removed);
            Assert.AreEqual(1, destroyed.Count);

            PumpUntilIdle(system);

            Assert.AreEqual(2, system.ActiveFragmentCount, "Cutting the middle of a floating fragment must split it into 2 pieces.");
            Assert.AreEqual(3, system.ActiveFragments[0].SolidCount);
            Assert.AreEqual(3, system.ActiveFragments[1].SolidCount);

            // Destroy remaining two fragments completely -> must return cleanly to the pool.
            int guard = 0;
            while (system.ActiveFragments.Count > 0 && guard++ < 10)
            {
                Bounds b = system.ActiveFragments[0].ComputeWorldBounds();
                system.DamageFragmentsInSphere(b.center, radius: 5);
            }
            PumpUntilIdle(system);

            Assert.AreEqual(0, system.ActiveFragmentCount);
            Assert.GreaterOrEqual(system.PooledFragmentCount, 2);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void BridgeTouchingOuterWall_RemainsAnchored_AndCenterBreakDetachesDisconnectedSpan()
    {
        var host = new TestWorldHost(chunkSize: 8, mapWidth: 20, mapHeight: 20, wallTopY: 16, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: false);

        try
        {
            // Bridge spanning x=0..10 at y=8, z=10. x=0 touches indestructible outer wall at x=-1!
            for (int x = 0; x <= 10; x++)
                host.SetWorldBlock(x, 8, 10, (byte)BlockID.STONE_BRICK_1);
            host.RegisterAllChunks(system);

            // Remove x=5: left half (x=0..4) stays anchored to outer wall; right half (x=6..10) detaches!
            system.BeginEditBatch();
            host.SetWorldBlock(5, 8, 10, 0);
            system.NotifyBlockDestroyed(5, 8, 10);
            system.EndEditBatch(new Vector3(4.5f, 8.5f, 10.5f), 0, recordBlast: false);
            PumpUntilIdle(system);

            Assert.AreEqual(1, system.ActiveFragmentCount, "Only the unanchored half of the bridge should detach.");
            Assert.AreEqual(5, system.ActiveFragments[0].SolidCount);
            Assert.AreNotEqual(0, host.GetWorldBlock(0, 8, 10), "Wall-anchored bridge half must remain intact.");
            Assert.AreNotEqual(0, host.GetWorldBlock(4, 8, 10));
            Assert.AreEqual(0, host.GetWorldBlock(6, 8, 10));
            Assert.AreEqual(0, host.GetWorldBlock(10, 8, 10));
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void LargeIsland_DetachesAcrossMultipleBatchedFramesWithoutResurrectingMidSearchEdits()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 32, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var settings = VoxelStructuralSettings.Default;
        settings.maxExpansionsPerBatch = 64;     // Force many batched steps across frames
        settings.extractBlocksPerBatch = 64;
        settings.maxDetachableVoxels = 2048;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);

        try
        {
            // 10x5x10 solid floating stone block (500 voxels) resting on a single pillar at (10, 1, 10).
            for (int x = 6; x <= 15; x++)
                for (int y = 2; y <= 6; y++)
                    for (int z = 6; z <= 15; z++)
                        host.SetWorldBlock(x, y, z, (byte)BlockID.STONE);
            host.SetWorldBlock(10, 1, 10, (byte)BlockID.STONE);
            host.SetWorldBlock(10, 0, 10, (byte)BlockID.BADROCK);
            host.RegisterAllChunks(system);

            // Cut pillar at y=1.
            system.BeginEditBatch();
            host.SetWorldBlock(10, 1, 10, 0);
            system.NotifyBlockDestroyed(10, 1, 10);
            system.EndEditBatch(new Vector3(9.5f, 1.5f, 10.5f), 0, recordBlast: false);

            // Step once with tiny budget to enter mid-search, then destroy a voxel inside the island!
            system.Tick(0.05f);
            system.BeginEditBatch();
            host.SetWorldBlock(10, 4, 10, 0);
            system.NotifyBlockDestroyed(10, 4, 10);
            system.EndEditBatch(new Vector3(9.5f, 4.5f, 10.5f), 0, recordBlast: false);

            PumpUntilIdle(system, budgetMs: 2.0f, maxSteps: 5000);

            Assert.AreEqual(1, system.ActiveFragmentCount);
            Assert.AreEqual(499, system.ActiveFragments[0].SolidCount, "Voxel destroyed mid-search must never be resurrected.");
            Assert.AreEqual(0, host.GetWorldBlock(10, 4, 10));
            Assert.AreEqual(0, host.GetWorldBlock(6, 2, 6));
            Assert.AreEqual((byte)BlockID.BADROCK, host.GetWorldBlock(10, 0, 10));
            Assert.LessOrEqual(system.ActiveFragments[0].ActiveColliderCount, settings.maxCollidersPerFragment);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void PoolLimit_EvictsOldestFragmentSafelyWithoutExceedingCapOrLeaking()
    {
        var host = new TestWorldHost(chunkSize: 8, mapWidth: 64, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var settings = VoxelStructuralSettings.Default;
        settings.maxActiveFragments = 3;
        settings.initialPoolSize = 2;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);

        try
        {
            // Create 5 separate 1-block floating pedestals.
            for (int i = 0; i < 5; i++)
            {
                int bx = 5 + (i * 4);
                host.SetWorldBlock(bx, 1, 10, (byte)BlockID.STONE);
                host.SetWorldBlock(bx, 2, 10, (byte)BlockID.WOOD);
                host.SetWorldBlock(bx, 3, 10, (byte)BlockID.WOOD);
            }
            host.RegisterAllChunks(system);

            for (int i = 0; i < 5; i++)
            {
                int bx = 5 + (i * 4);
                system.BeginEditBatch();
                host.SetWorldBlock(bx, 1, 10, 0);
                system.NotifyBlockDestroyed(bx, 1, 10);
                system.EndEditBatch(new Vector3(bx - 0.5f, 1.5f, 10.5f), 0, recordBlast: false);
                PumpUntilIdle(system);
            }

            Assert.AreEqual(5, system.TotalDetachedIslands);
            Assert.AreEqual(3, system.ActiveFragmentCount, "Active fragments must remain capped at maxActiveFragments.");
            Assert.AreEqual(0, system.PooledFragmentCount, "Reused slots should cycle cleanly.");
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void GroundedColumn_CarvingTopDoesNotDetach_AndAbortsFast()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 32, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: false);

        try
        {
            // Tall solid 3x20x3 pillar grounded on y=0.
            for (int x = 10; x <= 12; x++)
                for (int y = 0; y <= 19; y++)
                    for (int z = 10; z <= 12; z++)
                        host.SetWorldBlock(x, y, z, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);

            // Destroy top center block.
            system.BeginEditBatch();
            host.SetWorldBlock(11, 19, 11, 0);
            system.NotifyBlockDestroyed(11, 19, 11);
            system.EndEditBatch(new Vector3(10.5f, 19.5f, 11.5f), 0, recordBlast: false);
            PumpUntilIdle(system);

            Assert.AreEqual(0, system.ActiveFragmentCount, "Grounded pillar must not detach.");
            Assert.AreNotEqual(0, host.GetWorldBlock(10, 19, 10));
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void ChunkAndFragmentMeshes_ShareIdenticalWorldCoordinates()
    {
        const int size = 4;
        var uvLookup = new NativeArray<BlockUVS>(256, Allocator.TempJob);
        for (int i = 0; i < 256; i++)
            uvLookup[i] = BlockUVS.GetBlock((byte)i);

        int paddedSize = size + 2;
        var chunkPadded = new NativeArray<byte>(paddedSize * paddedSize * paddedSize, Allocator.TempJob);
        var fragBlocks = new NativeArray<byte>(2 * 2 * 1, Allocator.TempJob);
        var fragPadded = new NativeList<byte>(Allocator.TempJob);

        var cVerts = new NativeList<float3>(Allocator.TempJob);
        var cNormals = new NativeList<float3>(Allocator.TempJob);
        var cTris = new NativeList<int>(Allocator.TempJob);
        var cUvs = new NativeList<float2>(Allocator.TempJob);
        var cTiles = new NativeList<float2>(Allocator.TempJob);
        var cColors = new NativeList<Color32>(Allocator.TempJob);

        var fVerts = new NativeList<float3>(Allocator.TempJob);
        var fNormals = new NativeList<float3>(Allocator.TempJob);
        var fTris = new NativeList<int>(Allocator.TempJob);
        var fUvs = new NativeList<float2>(Allocator.TempJob);
        var fTiles = new NativeList<float2>(Allocator.TempJob);
        var fColors = new NativeList<Color32>(Allocator.TempJob);

        // Place a 2x2x1 block at chunk local (1..2, 1..2, 2) -> world storage minB=(1,1,2) in chunk 0.
        for (int x = 1; x <= 2; x++)
        {
            for (int y = 1; y <= 2; y++)
            {
                chunkPadded[((x + 1) * paddedSize * paddedSize) + ((2 + 1) * paddedSize) + (y + 1)] = 2;
                fragBlocks[((x - 1) * 2 * 1) + (0 * 2) + (y - 1)] = 2;
            }
        }

        try
        {
            new GenerateChunkMeshJob
            {
                size = size,
                paddedBlocks = chunkPadded,
                uvLookup = uvLookup,
                vertices = cVerts,
                normals = cNormals,
                triangles = cTris,
                uvs = cUvs,
                uvTiles = cTiles,
                colors = cColors
            }.Run();

            float3 comLocal = new float3(1f, 1f, 0.5f);
            float3 worldMinCorner = new float3(1 - 1, 1, 2); // (minB.x - 1, minB.y, minB.z)
            float3 worldPivot = worldMinCorner + comLocal;

            new GenerateFragmentMeshJob
            {
                dims = new int3(2, 2, 1),
                gridOriginLocal = -comLocal,
                blocks = fragBlocks,
                uvLookup = uvLookup,
                paddedScratch = fragPadded,
                vertices = fVerts,
                normals = fNormals,
                triangles = fTris,
                uvs = fUvs,
                uvTiles = fTiles,
                colors = fColors
            }.Run();

            Bounds cb = new Bounds(cVerts[0], Vector3.zero);
            for (int i = 1; i < cVerts.Length; i++) cb.Encapsulate(cVerts[i]);

            Bounds fb = new Bounds(worldPivot + fVerts[0], Vector3.zero);
            for (int i = 1; i < fVerts.Length; i++) fb.Encapsulate(worldPivot + fVerts[i]);

            Assert.AreEqual(cVerts.Length, fVerts.Length);
            Assert.AreEqual(cb.min.x, fb.min.x, 1e-4f);
            Assert.AreEqual(cb.min.y, fb.min.y, 1e-4f);
            Assert.AreEqual(cb.min.z, fb.min.z, 1e-4f);
            Assert.AreEqual(cb.max.x, fb.max.x, 1e-4f);
            Assert.AreEqual(cb.max.y, fb.max.y, 1e-4f);
            Assert.AreEqual(cb.max.z, fb.max.z, 1e-4f);
        }
        finally
        {
            uvLookup.Dispose();
            chunkPadded.Dispose();
            fragBlocks.Dispose();
            fragPadded.Dispose();
            cVerts.Dispose(); cNormals.Dispose(); cTris.Dispose(); cUvs.Dispose(); cTiles.Dispose(); cColors.Dispose();
            fVerts.Dispose(); fNormals.Dispose(); fTris.Dispose(); fUvs.Dispose(); fTiles.Dispose(); fColors.Dispose();
        }
    }

    [Test]
    public void RotatedFragment_DestroySphereAtHit_CarvesCorrectLocalVoxelAndSplits()
    {
        var host = new TestWorldHost(chunkSize: 8, mapWidth: 32, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: false);

        try
        {
            // Horizontal 5x1x1 floating beam.
            for (int x = 10; x <= 14; x++)
                host.SetWorldBlock(x, 6, 10, (byte)BlockID.IRON);
            host.SetWorldBlock(10, 5, 10, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(10, 5, 10, 0);
            system.NotifyBlockDestroyed(10, 5, 10);
            system.EndEditBatch(new Vector3(9.5f, 5.5f, 10.5f), 0, recordBlast: false);
            PumpUntilIdle(system);

            Assert.AreEqual(1, system.ActiveFragmentCount);
            VoxelFragment beam = system.ActiveFragments[0];
            beam.ApplyPose(new Vector3(12f, 10f, 12f), Quaternion.Euler(0f, 90f, 0f));

            // Center voxel (2,0,0) rotated 90 deg around Y sits at beam.transform.position; hit from +X face.
            Vector3 centerWorld = beam.LocalVoxelCenterToWorld(2, 0, 0);
            Vector3 faceHitWorld = centerWorld + Vector3.right * 0.5f;
            var destroyed = new List<DestructedBlockData>();

            byte hitId = beam.DestroySphereAtHit(faceHitWorld, Vector3.right, radius: 0, destroyedBlocks: destroyed);
            Assert.AreEqual((byte)BlockID.IRON, hitId);
            Assert.AreEqual(1, destroyed.Count);
            Assert.AreEqual(4, beam.SolidCount);

            PumpUntilIdle(system);

            Assert.AreEqual(2, system.ActiveFragmentCount, "Rotated beam hit in center must split cleanly into 2 fragments.");
            Assert.AreEqual(2, system.ActiveFragments[0].SolidCount);
            Assert.AreEqual(2, system.ActiveFragments[1].SolidCount);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void AsyncJobsMode_DetachesTreeAndSplitsCleanlyWithZeroSafetyErrors()
    {
        var host = new TestWorldHost(chunkSize: 8, mapWidth: 32, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: true);

        try
        {
            for (int y = 0; y <= 4; y++)
                host.SetWorldBlock(10, y, 10, BLOCKS.WOOD);
            for (int x = 9; x <= 11; x++)
                host.SetWorldBlock(x, 5, 10, (byte)BlockID.SPRUCE);
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(10, 1, 10, 0);
            system.NotifyBlockDestroyed(10, 1, 10);
            system.EndEditBatch(new Vector3(9.5f, 1.5f, 10.5f), 0, recordBlast: false);

            for (int i = 0; i < 4000 && system.HasPendingWork; i++)
            {
                system.Tick(2.0f);
                if (system.IsJobInFlight)
                    system.CompleteAndProcessActiveJob();
            }

            Assert.IsFalse(system.HasPendingWork);
            Assert.AreEqual(1, system.ActiveFragmentCount);
            Assert.AreEqual(6, system.ActiveFragments[0].SolidCount); // y=2,3,4 (3) + top 3x1x1 (3)
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void CliffCrater_HundredsOfGroundedSeedsFinishWithinAFewFrames()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 48, mapHeight: 48, wallTopY: 48, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default);

        try
        {
            // 20x12x20 grounded cliff block.
            for (int x = 10; x < 30; x++)
                for (int y = 0; y < 12; y++)
                    for (int z = 10; z < 30; z++)
                        host.SetWorldBlock(x, y, z, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);

            // Carve a radius-4 crater -> ~250 surface seeds.
            system.BeginEditBatch();
            for (int x = 16; x <= 24; x++)
                for (int y = 4; y <= 11; y++)
                    for (int z = 16; z <= 24; z++)
                    {
                        int dx = x - 20, dy = y - 8, dz = z - 20;
                        if (dx * dx + dy * dy + dz * dz <= 16)
                        {
                            host.SetWorldBlock(x, y, z, 0);
                            system.NotifyBlockDestroyed(x, y, z);
                        }
                    }
            system.EndEditBatch(new Vector3(19.5f, 8.5f, 20.5f), radius: 4);

            int frames = 0;
            while (system.HasPendingWork && frames < 15)
            {
                system.Tick(2.0f);
                frames++;
            }

            Assert.IsFalse(system.HasPendingWork, $"Expected ~250 cliff seeds to finish swiftly within a few frames, took >= {frames}.");
            Assert.AreEqual(0, system.ActiveFragmentCount);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void ThreeWaySplit_HitMidSplitDoesNotDuplicateOrLoseVoxels()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 48, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var settings = VoxelStructuralSettings.Default;
        settings.maxExpansionsPerBatch = 32;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);

        try
        {
            // 11-voxel floating bar at y=8: [x=5..15].
            for (int x = 5; x <= 15; x++)
                host.SetWorldBlock(x, 8, 10, (byte)BlockID.STONE);
            host.SetWorldBlock(5, 7, 10, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(5, 7, 10, 0);
            system.NotifyBlockDestroyed(5, 7, 10);
            system.EndEditBatch(new Vector3(4.5f, 7.5f, 10.5f), 0, recordBlast: false);
            PumpUntilIdle(system);

            VoxelFragment bar = system.ActiveFragments[0];
            Assert.AreEqual(11, bar.SolidCount);

            // Cut at x=7 and x=11 -> creates 3 components: [5..6]=2, [8..10]=3, [12..15]=4 -> total 9 voxels.
            bar.DestroySphereWorld(bar.LocalVoxelCenterToWorld(2, 0, 0), radius: 0);
            bar.DestroySphereWorld(bar.LocalVoxelCenterToWorld(6, 0, 0), radius: 0);
            Assert.AreEqual(9, bar.SolidCount);

            // Step into FragmentSpawningPieces, then carve 1 voxel from the largest piece mid-split!
            system.Tick(0.05f);
            bar.DestroySphereWorld(bar.LocalVoxelCenterToWorld(10, 0, 0), radius: 0); // removes x=15 -> total remaining must be 8!

            PumpUntilIdle(system);

            int sum = 0;
            for (int i = 0; i < system.ActiveFragments.Count; i++)
                sum += system.ActiveFragments[i].SolidCount;

            Assert.AreEqual(8, sum, "Total voxels across split pieces must equal exact surviving count (no duplication or loss).");
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void StagedSplit_NeverExposesVisibleFragmentWithoutMeshOrColliders()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 48, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var settings = VoxelStructuralSettings.Default;
        settings.maxExpansionsPerBatch = 32;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);

        try
        {
            for (int x = 5; x <= 15; x++)
                host.SetWorldBlock(x, 8, 10, (byte)BlockID.STONE);
            host.SetWorldBlock(5, 7, 10, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(5, 7, 10, 0);
            system.NotifyBlockDestroyed(5, 7, 10);
            system.EndEditBatch(new Vector3(4.5f, 7.5f, 10.5f), 0, recordBlast: false);
            PumpUntilIdle(system);

            VoxelFragment bar = system.ActiveFragments[0];
            bar.DestroySphereWorld(bar.LocalVoxelCenterToWorld(2, 0, 0), radius: 0);
            bar.DestroySphereWorld(bar.LocalVoxelCenterToWorld(6, 0, 0), radius: 0);

            int steps = 0;
            while (system.HasPendingWork && steps < 2000)
            {
                system.Tick(0.01f);
                steps++;

                for (int i = 0; i < system.ActiveFragments.Count; i++)
                {
                    VoxelFragment f = system.ActiveFragments[i];
                    if (f.gameObject.activeSelf)
                    {
                        Assert.Greater(f.ActiveColliderCount, 0, "Visible active fragment must always have colliders.");
                        Assert.IsNotNull(f.SharedMesh);
                        Assert.Greater(f.SharedMesh.vertexCount, 0, "Visible active fragment must always have a built mesh.");
                    }
                }
            }

            Assert.IsFalse(system.HasPendingWork);
            Assert.AreEqual(3, system.ActiveFragmentCount);
            for (int i = 0; i < system.ActiveFragments.Count; i++)
            {
                Assert.IsTrue(system.ActiveFragments[i].gameObject.activeSelf);
                Assert.IsFalse(system.ActiveFragments[i].body.isKinematic);
                Assert.Greater(system.ActiveFragments[i].ActiveColliderCount, 0);
            }
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void DetachImpulse_QueuedShotsKeepTheirDirectionMassScalingAndHitPoint()
    {
        var host = new TestWorldHost(16, 64, 32);
        var settings = VoxelStructuralSettings.Default;
        settings.shotImpulse = 2f;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);
        try
        {
            // Two beams of different mass and a third detached without a shot.
            for (int x = 8; x <= 24; x += 8)
            {
                int halfWidth = x == 16 ? 3 : 1;
                for (int dx = -halfWidth; dx <= halfWidth; dx++)
                    host.SetWorldBlock(x + dx, 6, 8, (byte)BlockID.STONE);
                host.SetWorldBlock(x, 5, 8, (byte)BlockID.STONE);
            }
            host.RegisterAllChunks(system);

            void Cut(int x, VoxelProjectileHit shot)
            {
                system.BeginEditBatch();
                host.SetWorldBlock(x, 5, 8, 0);
                system.NotifyBlockDestroyed(x, 5, 8);
                system.EndEditBatch(new Vector3(x - .5f, 5.5f, 8.5f), 0, shot: shot);
            }

            Cut(8, new VoxelProjectileHit(new Vector3(7.8f, 5.5f, 8f), Vector3.forward, 100f, 10, false));
            Cut(16, new VoxelProjectileHit(new Vector3(15.5f, 5.5f, 9f), Vector3.back, 100f, 10, false));
            Cut(24, default);
            PumpUntilIdle(system);

            Assert.AreEqual(3, system.ActiveFragmentCount);
            foreach (var fragment in system.ActiveFragments)
            {
                var body = fragment.body;
                Vector3 momentum = body.mass * body.linearVelocity;
                if (body.position.x < 10f)
                {
                    Assert.Less((momentum - Vector3.forward * settings.shotImpulse).magnitude, 1e-4f);
                    Assert.Less(body.angularVelocity.y, -1e-3f, "Hit right of center must produce yaw.");
                }
                else if (body.position.x < 20f)
                {
                    Assert.Less((momentum - Vector3.back * settings.shotImpulse).magnitude, 1e-4f);
                    Assert.AreEqual(0f, body.angularVelocity.y, 1e-4f);
                }
                else
                {
                    Assert.AreEqual(Vector3.zero, momentum);
                    Assert.AreEqual(Vector3.zero, body.angularVelocity);
                }
            }
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void DetachImpulse_FinalSupportShotSurvivesDelayedActivation()
    {
        var host = new TestWorldHost(16, 32, 32) { MeshPending = true };
        var settings = VoxelStructuralSettings.Default;
        settings.shotImpulse = 1f;
        var system = new VoxelStructuralIntegritySystem(host, settings, useAsyncJobsOverride: false);
        try
        {
            for (int x = 7; x <= 9; x++)
                host.SetWorldBlock(x, 6, 8, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);
            // Both edits queue the same surviving voxel. The final shot passes through its center.
            foreach (int x in new[] { 7, 9 })
            {
                system.BeginEditBatch();
                host.SetWorldBlock(x, 6, 8, 0);
                system.NotifyBlockDestroyed(x, 6, 8);
                var point = new Vector3(x, 6.5f, 8.5f);
                var shot = new VoxelProjectileHit(point, x == 7 ? Vector3.forward : Vector3.left, 100f, 10, false);
                system.EndEditBatch(point, 0, shot: shot);
            }
            for (int i = 0; i < 100 && system.ActiveFragmentCount == 0; i++)
                system.Tick(5f);
            Assert.AreEqual(1, system.ActiveFragmentCount);
            var body = system.ActiveFragments[0].body;
            Assert.IsTrue(body.isKinematic);
            host.MeshPending = false;
            PumpUntilIdle(system);
            Assert.IsFalse(body.isKinematic);
            Assert.Less((body.mass * body.linearVelocity - Vector3.left * settings.shotImpulse).magnitude, 1e-4f);
            Assert.Less(body.angularVelocity.magnitude, 1e-4f);
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void ShotImpulse_ScalesInverselyWithFragmentMassAndProducesTorque()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 64, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: false);

        try
        {
            // Small floating 2x1x1 stone fragment (mass ~1.0 kg) at x=10..11.
            host.SetWorldBlock(10, 6, 10, (byte)BlockID.STONE);
            host.SetWorldBlock(11, 6, 10, (byte)BlockID.STONE);
            host.SetWorldBlock(10, 5, 10, (byte)BlockID.STONE);

            // Large floating 5x4x3 stone block (60 voxels, mass ~30 kg) at x=24..28.
            for (int x = 24; x <= 28; x++)
                for (int y = 6; y <= 9; y++)
                    for (int z = 10; z <= 12; z++)
                        host.SetWorldBlock(x, y, z, (byte)BlockID.STONE);
            host.SetWorldBlock(26, 5, 11, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(10, 5, 10, 0);
            system.NotifyBlockDestroyed(10, 5, 10);
            host.SetWorldBlock(26, 5, 11, 0);
            system.NotifyBlockDestroyed(26, 5, 11);
            system.EndEditBatch(Vector3.zero, 0, recordBlast: false);
            PumpUntilIdle(system);

            Assert.AreEqual(2, system.ActiveFragmentCount);
            VoxelFragment smallFrag = system.ActiveFragments[0].SolidCount < system.ActiveFragments[1].SolidCount
                ? system.ActiveFragments[0]
                : system.ActiveFragments[1];
            VoxelFragment largeFrag = smallFrag == system.ActiveFragments[0]
                ? system.ActiveFragments[1]
                : system.ActiveFragments[0];

            Assert.Greater(largeFrag.body.mass, smallFrag.body.mass * 10f);

            // Hit each fragment off-center with the exact same shot.
            Vector3 smallHit = smallFrag.ComputeWorldBounds().max;
            Vector3 largeHit = largeFrag.ComputeWorldBounds().max;
            Vector3 shotDir = Vector3.forward;

            Assert.IsTrue(smallFrag.ApplyProjectileImpulse(smallHit, shotDir, shotSpeed: 150f, shotDamage: 10, isHeavyShot: false));
            Assert.IsTrue(largeFrag.ApplyProjectileImpulse(largeHit, shotDir, shotSpeed: 150f, shotDamage: 10, isHeavyShot: false));

            float smallSpeed = smallFrag.body.linearVelocity.magnitude;
            float largeSpeed = largeFrag.body.linearVelocity.magnitude;

            Assert.Greater(smallFrag.body.linearVelocity.z, 0.1f, "Small fragment should accelerate forward along shot direction.");
            Assert.Greater(largeFrag.body.linearVelocity.z, 0.01f, "Large fragment should accelerate slightly along shot direction.");
            Assert.Greater(smallSpeed, largeSpeed * 5f, $"Light fragment ({smallFrag.body.mass}kg, v={smallSpeed}) must receive significantly more speed than heavy fragment ({largeFrag.body.mass}kg, v={largeSpeed}).");
            Assert.Greater(smallFrag.body.angularVelocity.sqrMagnitude, 0.01f, "Off-center shot must impart angular velocity.");
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void ExplosionImpulse_MovesLighterFragmentsFarMoreThanHeavyFragments()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 64, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: false);

        try
        {
            // Light 2-voxel wood piece at x=10.
            host.SetWorldBlock(10, 6, 10, BLOCKS.WOOD);
            host.SetWorldBlock(11, 6, 10, BLOCKS.WOOD);
            host.SetWorldBlock(10, 5, 10, BLOCKS.WOOD);

            // Heavy 4x4x3 iron block (48 voxels, density 1.6 -> mass ~38.4 kg) at x=20.
            for (int x = 20; x <= 23; x++)
                for (int y = 6; y <= 9; y++)
                    for (int z = 10; z <= 12; z++)
                        host.SetWorldBlock(x, y, z, (byte)BlockID.IRON);
            host.SetWorldBlock(21, 5, 11, (byte)BlockID.IRON);
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(10, 5, 10, 0);
            system.NotifyBlockDestroyed(10, 5, 10);
            host.SetWorldBlock(21, 5, 11, 0);
            system.NotifyBlockDestroyed(21, 5, 11);
            system.EndEditBatch(Vector3.zero, 0, recordBlast: false);
            PumpUntilIdle(system);

            Assert.AreEqual(2, system.ActiveFragmentCount);
            VoxelFragment lightFrag = system.ActiveFragments[0].SolidCount < system.ActiveFragments[1].SolidCount
                ? system.ActiveFragments[0]
                : system.ActiveFragments[1];
            VoxelFragment heavyFrag = lightFrag == system.ActiveFragments[0]
                ? system.ActiveFragments[1]
                : system.ActiveFragments[0];

            // Place equidistant from blast origin (0, 6.5, 10.5) by offsetting origin at midpoint x=15.
            Vector3 blastOrigin = new Vector3(15f, 5.5f, 10.5f);
            system.ApplyExplosionImpulseToFragments(blastOrigin, radius: 5);

            float lightSpeed = lightFrag.body.linearVelocity.magnitude;
            float heavySpeed = heavyFrag.body.linearVelocity.magnitude;

            Assert.Greater(lightSpeed, 1.0f);
            Assert.Greater(heavySpeed, 0.05f);
            Assert.Greater(lightSpeed, heavySpeed * 4f, $"Light fragment (v={lightSpeed}) must receive much stronger blast kick than heavy iron block (v={heavySpeed}).");
        }
        finally
        {
            system.Dispose();
            host.Dispose();
        }
    }

    [Test]
    public void Fragments_PhysicallyCollideWithEachOther_AndDoNotPassThrough()
    {
        var host = new TestWorldHost(chunkSize: 16, mapWidth: 64, mapHeight: 32, wallTopY: 32, anchorOuterWalls: true);
        var system = new VoxelStructuralIntegritySystem(host, VoxelStructuralSettings.Default, useAsyncJobsOverride: false);
        SimulationMode prevMode = Physics.simulationMode;

        try
        {
            // Bottom 3x1x3 stone slab at y=2 and top 2x1x2 stone block directly above at y=5.
            for (int x = 10; x <= 12; x++)
                for (int z = 10; z <= 12; z++)
                    host.SetWorldBlock(x, 2, z, (byte)BlockID.STONE);
            host.SetWorldBlock(11, 1, 11, (byte)BlockID.STONE);

            for (int x = 10; x <= 11; x++)
                for (int z = 10; z <= 11; z++)
                    host.SetWorldBlock(x, 5, z, (byte)BlockID.STONE);
            host.SetWorldBlock(10, 4, 10, (byte)BlockID.STONE);
            host.RegisterAllChunks(system);

            system.BeginEditBatch();
            host.SetWorldBlock(11, 1, 11, 0);
            system.NotifyBlockDestroyed(11, 1, 11);
            host.SetWorldBlock(10, 4, 10, 0);
            system.NotifyBlockDestroyed(10, 4, 10);
            system.EndEditBatch(Vector3.zero, 0, recordBlast: false);
            PumpUntilIdle(system);

            Assert.AreEqual(2, system.ActiveFragmentCount);
            VoxelFragment bottom = system.ActiveFragments[0].transform.position.y < system.ActiveFragments[1].transform.position.y
                ? system.ActiveFragments[0]
                : system.ActiveFragments[1];
            VoxelFragment top = bottom == system.ActiveFragments[0]
                ? system.ActiveFragments[1]
                : system.ActiveFragments[0];

            // Pin bottom slab in place and drop top fragment straight onto it via Physics.Simulate.
            bottom.body.isKinematic = true;
            Physics.simulationMode = SimulationMode.Script;
            Physics.SyncTransforms();

            for (int i = 0; i < 60; i++)
                Physics.Simulate(1f / 60f);

            // Top center should rest on top of bottom slab (bottom top Y = 3.0, top half-height = 0.5 -> ~3.5), never pass below y=2.5!
            Assert.GreaterOrEqual(top.transform.position.y, bottom.transform.position.y + 0.85f,
                $"Top fragment ({top.transform.position.y:F2}) passed through bottom fragment ({bottom.transform.position.y:F2})!");
        }
        finally
        {
            Physics.simulationMode = prevMode;
            system.Dispose();
            host.Dispose();
        }
    }
}
