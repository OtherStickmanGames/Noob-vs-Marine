using System.Collections.Generic;
using System.Reflection;
using Legacy.Vehicles;
using Legacy.Voxel;
using NUnit.Framework;
using StarterAssets;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Legacy.Feedback.Tests
{
    public sealed class FootstepTests
    {
        readonly List<Object> createdObjects = new List<Object>();
        readonly List<NativeArray<byte>> nativeBuffers = new List<NativeArray<byte>>();
        readonly List<VoxelFragment> createdFragments = new List<VoxelFragment>();

        [TearDown]
        public void TearDown()
        {
            var disposeFragment = typeof(VoxelFragment).GetMethod(
                "DisposeNativeResources",
                BindingFlags.Instance | BindingFlags.NonPublic);
            for (int i = createdFragments.Count - 1; i >= 0; i--)
            {
                if (createdFragments[i] != null)
                    disposeFragment?.Invoke(createdFragments[i], null);
            }
            createdFragments.Clear();

            for (int i = createdObjects.Count - 1; i >= 0; i--)
            {
                if (createdObjects[i] != null)
                    Object.DestroyImmediate(createdObjects[i]);
            }
            createdObjects.Clear();

            for (int i = nativeBuffers.Count - 1; i >= 0; i--)
            {
                if (nativeBuffers[i].IsCreated)
                    nativeBuffers[i].Dispose();
            }
            nativeBuffers.Clear();
        }

        [Test]
        public void FootstepSettings_HasAllSurfacesPopulatedWithMonoNormalizedClips()
        {
            var settings = Resources.Load<FootstepSettings>("FootstepSettings");
            Assert.IsNotNull(settings, "Assets/Resources/FootstepSettings.asset must load via Resources.Load");

            var expectedSurfaces = new[]
            {
                FootstepSurface.Stone,
                FootstepSurface.Sandstone,
                FootstepSurface.Sand,
                FootstepSurface.Soil,
                FootstepSurface.Grass,
                FootstepSurface.Wood,
                FootstepSurface.Metal,
                FootstepSurface.Snow,
                FootstepSurface.Ice
            };

            foreach (var surface in expectedSurfaces)
            {
                var bank = settings.ForSurface(surface);
                Assert.IsNotNull(bank, $"Missing bank for {surface}");
                Assert.GreaterOrEqual(bank.stepClips.Length, 6, $"Expected >= 6 step clips for {surface}");
                Assert.GreaterOrEqual(bank.landClips.Length, 2, $"Expected >= 2 land clips for {surface}");
                Assert.GreaterOrEqual(bank.heavyStepClips.Length, 6, $"Expected >= 6 heavy step clips for {surface}");
                Assert.GreaterOrEqual(bank.heavyLandClips.Length, 2, $"Expected >= 2 heavy land clips for {surface}");

                foreach (var clip in bank.stepClips)
                    AssertClipValid(clip, surface.ToString());
                foreach (var clip in bank.landClips)
                    AssertClipValid(clip, surface + " Land");
                foreach (var clip in bank.heavyStepClips)
                    AssertClipValid(clip, surface + " Heavy");
                foreach (var clip in bank.heavyLandClips)
                    AssertClipValid(clip, surface + " Heavy Land");

                Assert.AreSame(bank.stepClips, bank.ResolveClips(isHeavy: false, isLanding: false));
                Assert.AreSame(bank.landClips, bank.ResolveClips(isHeavy: false, isLanding: true));
                Assert.AreSame(bank.heavyStepClips, bank.ResolveClips(isHeavy: true, isLanding: false));
                Assert.AreSame(bank.heavyLandClips, bank.ResolveClips(isHeavy: true, isLanding: true));
            }

            Assert.Greater(settings.heavyVolumeScale, 1.0f);
            Assert.Less(settings.heavyPitchScale, 1.0f);
        }

        static void AssertClipValid(AudioClip clip, string label)
        {
            Assert.IsNotNull(clip, $"Null clip in {label}");
            Assert.AreEqual(1, clip.channels, $"{clip.name} in {label} must be Mono");
            Assert.AreEqual(AudioClipLoadType.DecompressOnLoad, clip.loadType, $"{clip.name} loadType");
            Assert.Greater(clip.length, 0.08f, $"{clip.name} too short");
            Assert.LessOrEqual(clip.length, 0.50f, $"{clip.name} unexpectedly long");
        }

        [Test]
        public void SurfaceForBlock_MapsRepresentativeBlocksToExpectedSurfaces()
        {
            Assert.AreEqual(FootstepSurface.Metal, FootstepSettings.SurfaceForBlock((byte)BlockID.IRON));
            Assert.AreEqual(FootstepSurface.Metal, FootstepSettings.SurfaceForBlock((byte)BlockID.JUNGLE_BRONZE_DOME));
            Assert.AreEqual(FootstepSurface.Wood, FootstepSettings.SurfaceForBlock(BLOCKS.WOOD));
            Assert.AreEqual(FootstepSurface.Wood, FootstepSettings.SurfaceForBlock(BLOCKS.WOODEN_PLANK));
            Assert.AreEqual(FootstepSurface.Sand, FootstepSettings.SurfaceForBlock((byte)BlockID.SAND_1));
            Assert.AreEqual(FootstepSurface.Grass, FootstepSettings.SurfaceForBlock(1));
            Assert.AreEqual(FootstepSurface.Grass, FootstepSettings.SurfaceForBlock((byte)BlockID.TOMB_MOSS));
            Assert.AreEqual(FootstepSurface.Grass, FootstepSettings.SurfaceForBlock((byte)BlockID.JUNGLE_MOSS_STONE));
            Assert.AreEqual(FootstepSurface.Soil, FootstepSettings.SurfaceForBlock((byte)BlockID.DESERT_DIRT_2));
            Assert.AreEqual(FootstepSurface.Sandstone, FootstepSettings.SurfaceForBlock((byte)BlockID.DESERT_1));
            Assert.AreEqual(FootstepSurface.Sandstone, FootstepSettings.SurfaceForBlock(BLOCKS.GRAVEL));
            Assert.AreEqual(FootstepSurface.Snow, FootstepSettings.SurfaceForBlock((byte)BlockID.SNOW));
            Assert.AreEqual(FootstepSurface.Snow, FootstepSettings.SurfaceForBlock((byte)BlockID.POWDER_SNOW));
            Assert.AreEqual(FootstepSurface.Ice, FootstepSettings.SurfaceForBlock((byte)BlockID.RIVER_ICE));
            Assert.AreEqual(FootstepSurface.Ice, FootstepSettings.SurfaceForBlock((byte)BlockID.ARCTIC_GLACIER_ICE));
            Assert.AreEqual(FootstepSurface.Stone, FootstepSettings.SurfaceForBlock((byte)BlockID.STONE));
            Assert.AreEqual(FootstepSurface.Stone, FootstepSettings.SurfaceForBlock((byte)BlockID.TOMB_SLATE));
        }

        [Test]
        public void SurfaceDetector_DetectsChunkBlockWithPlusOneXOffsetAndOverhangFallback()
        {
            const int size = 16;
            int groundLayer = LayerMask.NameToLayer("Ground");
            if (groundLayer < 0) groundLayer = 9;

            var chunkGo = new GameObject("TestChunk");
            chunkGo.layer = groundLayer;
            createdObjects.Add(chunkGo);

            var chunk = chunkGo.AddComponent<Chunck>();
            chunk.size = size;
            chunk.key = Vector3Int.zero;
            chunk.pos = Vector3.zero;
            chunk.blocks = new NativeArray<byte>(size * size * size, Allocator.Persistent);
            nativeBuffers.Add(chunk.blocks);

            // Place a SNOW block at voxel storage (bx=6, by=1, bz=5), which occupies world [5..6] x [1..2] x [5..6],
            // and a WOOD block next to it at (bx=7, by=1, bz=5), occupying world [6..7] x [1..2] x [5..6].
            chunk.SetBlock(6, 1, 5, (byte)BlockID.SNOW);
            chunk.SetBlock(7, 1, 5, BLOCKS.WOOD);

            var col = chunkGo.AddComponent<BoxCollider>();
            col.center = new Vector3(5.5f, 1.5f, 5.5f);
            col.size = new Vector3(1.0f, 1.0f, 1.0f);

            var actorGo = new GameObject("TestActor");
            actorGo.transform.position = new Vector3(5.5f, 2.0f, 5.5f);
            createdObjects.Add(actorGo);

            // Self-child collider must be ignored by detector
            var selfChild = new GameObject("SelfHitbox");
            selfChild.transform.SetParent(actorGo.transform, false);
            selfChild.layer = groundLayer;
            selfChild.AddComponent<BoxCollider>().size = new Vector3(0.4f, 0.4f, 0.4f);

            var cc = actorGo.AddComponent<CharacterController>();
            cc.center = new Vector3(0f, 1.0f, 0f);
            cc.height = 2.0f;
            cc.radius = 0.4f;

            Physics.SyncTransforms();

            FootstepSurface detected = FootstepSurfaceDetector.Detect(actorGo.transform, cc, 1 << groundLayer, out _);
            Assert.AreEqual(FootstepSurface.Snow, detected);

            // Test overhang spherecast fallback: shift actor slightly past collider edge (x = 4.82)
            actorGo.transform.position = new Vector3(4.82f, 2.0f, 5.5f);
            Physics.SyncTransforms();
            FootstepSurface overhangDetected = FootstepSurfaceDetector.Detect(actorGo.transform, cc, 1 << groundLayer, out _);
            Assert.AreEqual(FootstepSurface.Snow, overhangDetected);

            // Direct world sample check for adjacent wood voxel at world x=6.3 -> bx=7
            Assert.IsTrue(FootstepSurfaceDetector.TrySampleBlockAtWorldPoint(new Vector3(6.3f, 1.5f, 5.5f), chunk, out byte woodId));
            Assert.AreEqual(BLOCKS.WOOD, woodId);
        }

        [Test]
        public void SurfaceDetector_DetectsRotatedVoxelFragmentAndVehicleMetal()
        {
            var fragGo = new GameObject("TestFragment");
            fragGo.layer = VoxelFragment.FragmentLayer;
            createdObjects.Add(fragGo);

            var frag = fragGo.AddComponent<VoxelFragment>();
            createdFragments.Add(frag);
            frag.EnsureComponents(null);

            var grid = new NativeArray<byte>(8, Allocator.Temp);
            for (int i = 0; i < 8; i++) grid[i] = (byte)BlockID.RIVER_ICE;
            frag.SetGridFromBuffer(new int3(2, 2, 2), new Vector3(-1f, -1f, -1f), 8, 8f, grid, 8);
            grid.Dispose();

            var isActiveField = typeof(VoxelFragment).GetField("isActive", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(isActiveField, "VoxelFragment.isActive field missing");
            isActiveField.SetValue(frag, true);
            var fragBox = fragGo.AddComponent<BoxCollider>();
            fragBox.size = new Vector3(2f, 2f, 2f);
            fragGo.transform.SetPositionAndRotation(new Vector3(10f, 1f, 10f), Quaternion.Euler(0f, 45f, 0f));

            var actorGo = new GameObject("TestActor");
            actorGo.transform.position = new Vector3(10f, 2.0f, 10f);
            createdObjects.Add(actorGo);
            var cc = actorGo.AddComponent<CharacterController>();
            cc.center = new Vector3(0f, 1.0f, 0f);
            cc.height = 2.0f;
            cc.radius = 0.4f;

            Physics.SyncTransforms();

            FootstepSurface fragSurface = FootstepSurfaceDetector.Detect(actorGo.transform, cc, 1 << VoxelFragment.FragmentLayer, out _);
            Assert.AreEqual(FootstepSurface.Ice, fragSurface);

            // Now place a SkatVoxels vehicle hull directly under actor
            var craftGo = new GameObject("TestSkat");
            craftGo.layer = 2;
            createdObjects.Add(craftGo);
            craftGo.AddComponent<SkatVoxels>();
            var deckCol = craftGo.AddComponent<BoxCollider>();
            deckCol.size = new Vector3(3f, 0.5f, 5f);
            craftGo.transform.position = new Vector3(10f, 2.0f, 10f);
            actorGo.transform.position = new Vector3(10f, 2.25f, 10f);

            Physics.SyncTransforms();

            FootstepSurface vehicleSurface = FootstepSurfaceDetector.Detect(actorGo.transform, cc, 1 << 9, out _);
            Assert.AreEqual(FootstepSurface.Metal, vehicleSurface);
        }

        [Test]
        public void CharacterPrefabs_HaveNormalizedFootstepDefaults()
        {
            string[] prefabPaths =
            {
                "Assets/Prefabs/Space Marine Base Variant.prefab",
                "Assets/Prefabs/Player Marine Variant.prefab",
                "Assets/Prefabs/AI Space Marine Base  Variant.prefab",
                "Assets/Prefabs/AI Noob Base.prefab",
                "Assets/Prefabs/Player Noob Variant.prefab"
            };

            foreach (var path in prefabPaths)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsNotNull(go, $"Missing prefab {path}");
                var expectedProfile = path.Contains("Marine") ? FootstepWeight.Heavy : FootstepWeight.Light;

                var tpc = go.GetComponent<ThirdPersonController>();
                if (tpc != null)
                {
                    Assert.AreEqual(1.0f, tpc.FootstepAudioVolume, 0.001f, path);
                    Assert.AreEqual(expectedProfile, tpc.FootstepProfile, path);
                    Assert.IsNotNull(tpc.LandingAudioClip, path);
                    Assert.GreaterOrEqual(tpc.FootstepAudioClips.Length, 6, path);
                }

                var mc = go.GetComponent<MoveComponent>();
                if (mc != null)
                {
                    Assert.AreEqual(1.0f, mc.FootstepAudioVolume, 0.001f, path);
                    Assert.AreEqual(expectedProfile, mc.FootstepProfile, path);
                    Assert.IsNotNull(mc.LandingAudioClip, path);
                    Assert.GreaterOrEqual(mc.FootstepAudioClips.Length, 6, path);
                }
            }
        }

        [Test]
        public void FootstepAudio_ResolvesWeightExplicitlyAndByTeamFallback()
        {
            var go = new GameObject("TeamCharacter");
            createdObjects.Add(go);
            var ch = go.AddComponent<Character>();

            ch.team = Character.Team.One;
            Assert.IsTrue(FootstepAudio.ResolveIsHeavy(FootstepWeight.Auto, ch));
            Assert.IsFalse(FootstepAudio.ResolveIsHeavy(FootstepWeight.Light, ch));
            Assert.IsTrue(FootstepAudio.ResolveIsHeavy(FootstepWeight.Heavy, ch));

            ch.team = Character.Team.Two;
            Assert.IsFalse(FootstepAudio.ResolveIsHeavy(FootstepWeight.Auto, ch));
            Assert.IsTrue(FootstepAudio.ResolveIsHeavy(FootstepWeight.Heavy, ch));
            Assert.IsFalse(FootstepAudio.ResolveIsHeavy(FootstepWeight.Light, ch));
        }
    }
}
