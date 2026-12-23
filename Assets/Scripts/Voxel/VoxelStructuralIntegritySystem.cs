using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Voxel
{
    [Serializable]
    public struct VoxelStructuralSettings
    {
        [Min(0.25f), Tooltip("Maximum main-thread time budget per frame (ms) spent on connectivity checks, detachment, meshing and collider updates.")]
        public float frameBudgetMs;

        [Min(32), Tooltip("Maximum voxel expansions executed per Burst job batch.")]
        public int maxExpansionsPerBatch;

        [Min(32), Tooltip("Maximum voxels copied/notified per batch slice when detaching an island.")]
        public int extractBlocksPerBatch;

        [Min(64), Tooltip("Islands larger than this voxel count are treated as anchored to keep memory and PhysX stable.")]
        public int maxDetachableVoxels;

        [Range(1, 128), Tooltip("Maximum compound BoxColliders per dynamic fragment before switching to spatial AABB partition fallback.")]
        public int maxCollidersPerFragment;

        [Min(1), Tooltip("Maximum simultaneous active pooled VoxelFragment physics objects.")]
        public int maxActiveFragments;

        [Min(0), Tooltip("Pre-warmed pooled fragment count.")]
        public int initialPoolSize;

        [Min(0f), Tooltip("Optional fragment lifetime in seconds (0 = never auto-expire).")]
        public float fragmentLifetime;

        [Min(0f), Tooltip("Maximum blast tip-over impulse applied to newly detached islands near an explosion (0 = pure gravity).")]
        public float maxDetachBlastImpulse;

        [Min(0f), Tooltip("Base physical impulse (N*s) applied to a dynamic VoxelFragment per projectile hit, scaled inversely by fragment mass.")]
        public float shotImpulse;

        [Min(0f), Tooltip("Base blast impulse (N*s) applied to dynamic VoxelFragments inside explosions, scaled inversely by fragment mass.")]
        public float explosionImpulse;

        [Min(1f), Tooltip("Maximum linear speed clamp (m/s) for dynamic fragments under weapon impacts.")]
        public float maxLinearSpeed;

        [Min(1f), Tooltip("Maximum angular speed clamp (rad/s) for dynamic fragments under weapon impacts.")]
        public float maxAngularSpeed;

        public static VoxelStructuralSettings Default => new VoxelStructuralSettings
        {
            frameBudgetMs = 2.0f,
            maxExpansionsPerBatch = 512,
            extractBlocksPerBatch = 256,
            maxDetachableVoxels = 4096,
            maxCollidersPerFragment = 48,
            maxActiveFragments = 32,
            initialPoolSize = 8,
            fragmentLifetime = 45f,
            maxDetachBlastImpulse = 3.5f,
            shotImpulse = VoxelFragment.DefaultShotImpulse,
            explosionImpulse = VoxelFragment.DefaultExplosionImpulse,
            maxLinearSpeed = VoxelFragment.DefaultMaxLinearSpeed,
            maxAngularSpeed = VoxelFragment.DefaultMaxAngularSpeed
        };
    }

    /// <summary>
    /// Frame-budgeted (default 2 ms/frame) voxel structural integrity and destructible fragment system.
    /// Uses NativeCollections, Job System + Burst, lazy chunk slab mirroring, and pooled VoxelFragment / BoxCollider objects.
    /// </summary>
    public sealed class VoxelStructuralIntegritySystem : IDisposable
    {
        public interface IWorldHost
        {
            int ChunkSize { get; }
            int MapWidth { get; }
            int MapHeight { get; }
            int WallTopY { get; }
            bool AnchorOuterWalls { get; }
            Material SharedMaterial { get; }
            Transform FragmentParent { get; }

            bool TryGetChunk(int3 key, out Chunck chunk);
            bool ClearBlockFromDetach(int bx, int by, int bz, bool queueMesh);
            void NotifyBlockRemovedEvent(int bx, int by, int bz);
            bool IsChunkMeshPending(int3 key);
        }

        struct SeedEdit
        {
            public long sequence;
            public int3 removed;
            public VoxelProjectileHit shot;
        }

        struct PendingPhysicsActivation
        {
            public VoxelFragment fragment;
            public int poolGeneration;
            public VoxelProjectileHit shot;
            public List<int3> watchedChunks;
            public int waitFrames;
        }

        struct DirtyFragmentRequest
        {
            public VoxelFragment fragment;
            public int poolGeneration;
        }

        enum WorkPhase : byte
        {
            Idle = 0,
            WorldConnectivityJob = 1,
            DetachCopying = 2,
            DetachExtracting = 3,
            DetachMeshing = 4,
            DetachBuildingColliders = 5,
            DetachFinalizing = 6,
            FragmentSplitting = 7,
            FragmentSpawningPieces = 8,
            FragmentRebuildingMesh = 9,
            FragmentRebuildingColliders = 10
        }

        readonly IWorldHost host;
        readonly VoxelStructuralSettings settings;
        readonly bool useAsyncJobs;

        VoxelChunkVolume volume;
        NativeList<int3> pendingDestroyedSeeds;
        NativeList<int3> pendingSeedQueue;
        NativeHashMap<int3, SeedEdit> pendingSeedEdits;
        long editSequence;
        SeedEdit activeEdit;
        NativeList<PendingVolumeEdit> pendingVolumeEdits;
        NativeList<int3> pendingBlockRemovedEvents;

        NativeHashMap<int3, CellStateEntry> cellState;
        int groundedEpoch = 1;
        int activeSeedEpoch;
        int3 activeSeed;
        int3 fractureCell;

        NativeList<MinHeapNode> heap;
        NativeHashSet<int3> visitedSet;
        NativeList<int3> visitedList;
        NativeArray<WorldConnectivityResult> connectivityResult;

        NativeList<PendingDetachBlock> detachStaging;
        int detachCopyIndex;
        bool detachSawMissingVoxel;
        NativeList<byte> stagingGrid;
        NativeArray<FragmentExtractResult> extractResult;

        // Snapshot buffer so async mesh/collider jobs never alias live VoxelFragment.blocks.
        NativeList<byte> rebuildBlocksSnapshot;
        int3 rebuildSnapshotDims;
        Vector3 rebuildSnapshotOriginLocal;
        int rebuildSnapshotGeneration;
        int rebuildSnapshotEditVersion;

        // Fragment rebuild/split persistent buffers
        NativeList<byte> fragPaddedScratch;
        NativeList<float3> vertsScratch;
        NativeList<float3> normalsScratch;
        NativeList<int> trisScratch;
        NativeList<float2> uvsScratch;
        NativeList<float2> uvTilesScratch;
        NativeList<Color32> colorsScratch;
        NativeList<FragmentBoxDesc> boxesScratch;

        NativeList<int> splitLabelsScratch;
        NativeList<int> splitQueueScratch;
        NativeList<FragmentComponentInfo> splitComponentsScratch;
        NativeArray<int> splitState;

        // Snapshot used while spawning sub-fragments across multiple budgeted frames.
        NativeList<byte> splitSourceBlocks;
        NativeList<byte> splitPieceGrid;
        int3 splitSourceDims;
        Vector3 splitSourceOriginLocal;
        Vector3 splitSourcePos;
        Quaternion splitSourceRot;
        Vector3 splitSourceLinVel;
        Vector3 splitSourceAngVel;
        float splitSourceExpiresAt;
        int splitSourceGeneration;
        int splitSourceEditVersion;
        int splitLargestLabel;
        int splitNextComponentIdx;

        struct StagedSplitPiece
        {
            public VoxelFragment fragment;
            public Vector3 worldPivot;
            public Vector3 linVel;
        }

        VoxelFragment activeFragment;
        int activeFragmentGeneration;
        int activeFragmentEditVersion;
        int activeFragmentLargestIndex = -1;
        bool activeFragmentBuildingSpawnedPiece;
        bool activeFragmentBuildingPrimaryStaged;
        VoxelFragment pendingSpawnedPiece;

        NativeList<byte> primaryTargetGrid;
        int3 primaryTargetDims;
        Vector3 primaryTargetOriginLocal;
        Vector3 primaryTargetWorldPivot;
        Vector3 primaryTargetLinVel;
        float primaryTargetTotalWeight;
        int primaryTargetSolidCount;

        // Pools
        readonly Stack<VoxelFragment> fragmentPool = new Stack<VoxelFragment>(16);
        int nextPoolSlot;
        readonly List<VoxelFragment> activeFragments = new List<VoxelFragment>(32);
        readonly Stack<BoxCollider> colliderPool = new Stack<BoxCollider>(64);
        readonly Stack<List<int3>> watchedChunkListPool = new Stack<List<int3>>(16);
        readonly Queue<DirtyFragmentRequest> dirtyFragmentQueue = new Queue<DirtyFragmentRequest>(16);
        readonly HashSet<VoxelFragment> dirtyFragmentSet = new HashSet<VoxelFragment>();
        readonly List<PendingPhysicsActivation> pendingPhysicsActivations = new List<PendingPhysicsActivation>(8);
        readonly List<StagedSplitPiece> stagedSplitPieces = new List<StagedSplitPiece>(8);
        readonly HashSet<int3> detachedChunkKeysScratch = new HashSet<int3>(16);

        Transform poolContainer;
        WorkPhase phase = WorkPhase.Idle;
        bool hasActiveJob;
        JobHandle activeJobHandle;
        bool disposed;

        int lastTickFrame = -1;
        double spentMsThisFrame;

        bool hasRecentBlast;
        Vector3 lastBlastCenter;
        int lastBlastRadius;
        float lastBlastTime;

        int totalDetachedIslands;
        int totalSplitPieces;

        static readonly ProfilerMarker TickMarker = new ProfilerMarker("VoxelStructural.Tick");
        static readonly ProfilerMarker DetachMarker = new ProfilerMarker("VoxelStructural.DetachFinalize");
        static readonly ProfilerMarker SplitMarker = new ProfilerMarker("VoxelStructural.Split");

        public int ActiveFragmentCount => activeFragments.Count;
        public event Action<FragmentEffect> FragmentEffectRequested;

        internal void EmitFragmentEffect(FragmentEffect effect)
        {
            if (!disposed && effect.block != 0 && effect.blocks > 0)
                FragmentEffectRequested?.Invoke(effect);
        }
        public int PooledFragmentCount => fragmentPool.Count;
        public int PooledColliderCount => colliderPool.Count;
        public int TotalDetachedIslands => totalDetachedIslands;
        public int TotalSplitPieces => totalSplitPieces;
        public int PendingSeedCount => pendingSeedQueue.IsCreated ? pendingSeedQueue.Length : 0;
        public int PendingDirtyFragmentCount => dirtyFragmentQueue.Count;
        public int PendingBlockRemovedEventCount => pendingBlockRemovedEvents.IsCreated ? pendingBlockRemovedEvents.Length : 0;
        public double LastSpentMs => spentMsThisFrame;
        public bool IsJobInFlight => hasActiveJob;
        public VoxelStructuralSettings Settings => settings;
        public IReadOnlyList<VoxelFragment> ActiveFragments => activeFragments;
        public bool HasPendingWork =>
            phase != WorkPhase.Idle
            || hasActiveJob
            || (pendingSeedQueue.IsCreated && pendingSeedQueue.Length > 0)
            || (pendingVolumeEdits.IsCreated && pendingVolumeEdits.Length > 0)
            || (pendingBlockRemovedEvents.IsCreated && pendingBlockRemovedEvents.Length > 0)
            || dirtyFragmentQueue.Count > 0
            || pendingPhysicsActivations.Count > 0;

        public VoxelStructuralIntegritySystem(IWorldHost host, VoxelStructuralSettings settings, bool? useAsyncJobsOverride = null)
        {
            this.host = host ?? throw new ArgumentNullException(nameof(host));
            this.settings = NormalizeSettings(settings);
#if UNITY_WEBGL && !UNITY_EDITOR
            useAsyncJobs = false;
#else
            // Small Burst batches run inline within the 2 ms Stopwatch loop so 300-seed craters resolve in 1-2 frames instead of 300 frames.
            useAsyncJobs = useAsyncJobsOverride ?? false;
#endif
            AllocateNativeBuffers();
            EnsureUvLookup();
            WarmBurstJobs();
            CreatePoolContainer();
            WarmFragmentPool(this.settings.initialPoolSize);
            WarmColliderPool(this.settings.initialPoolSize * 4);
        }

        static VoxelStructuralSettings NormalizeSettings(VoxelStructuralSettings s)
        {
            bool uninitialized = s.frameBudgetMs <= 0f;
            if (s.frameBudgetMs <= 0f) s.frameBudgetMs = 2.0f;
            if (s.maxExpansionsPerBatch < 32) s.maxExpansionsPerBatch = 512;
            if (s.extractBlocksPerBatch < 32) s.extractBlocksPerBatch = 256;
            if (s.maxDetachableVoxels < 64) s.maxDetachableVoxels = 4096;
            if (s.maxCollidersPerFragment < 1) s.maxCollidersPerFragment = 48;
            if (s.maxActiveFragments < 1) s.maxActiveFragments = 32;
            if (s.initialPoolSize < 0) s.initialPoolSize = 0;
            if (s.fragmentLifetime < 0f) s.fragmentLifetime = 0f;
            if (s.maxDetachBlastImpulse < 0f) s.maxDetachBlastImpulse = 0f;
            if (uninitialized)
            {
                s.shotImpulse = VoxelFragment.DefaultShotImpulse;
                s.explosionImpulse = VoxelFragment.DefaultExplosionImpulse;
            }
            if (s.shotImpulse < 0f) s.shotImpulse = 0f;
            if (s.explosionImpulse < 0f) s.explosionImpulse = 0f;
            if (s.maxLinearSpeed < 1f) s.maxLinearSpeed = VoxelFragment.DefaultMaxLinearSpeed;
            if (s.maxAngularSpeed < 1f) s.maxAngularSpeed = VoxelFragment.DefaultMaxAngularSpeed;
            return s;
        }

        void AllocateNativeBuffers()
        {
            volume = VoxelChunkVolume.Create(
                Mathf.Max(1, host.ChunkSize),
                host.MapWidth,
                host.MapHeight,
                host.WallTopY,
                host.AnchorOuterWalls,
                Allocator.Persistent);

            pendingDestroyedSeeds = new NativeList<int3>(256, Allocator.Persistent);
            pendingSeedQueue = new NativeList<int3>(512, Allocator.Persistent);
            pendingSeedEdits = new NativeHashMap<int3, SeedEdit>(512, Allocator.Persistent);
            pendingVolumeEdits = new NativeList<PendingVolumeEdit>(256, Allocator.Persistent);
            pendingBlockRemovedEvents = new NativeList<int3>(512, Allocator.Persistent);

            cellState = new NativeHashMap<int3, CellStateEntry>(2048, Allocator.Persistent);
            heap = new NativeList<MinHeapNode>(1024, Allocator.Persistent);
            visitedSet = new NativeHashSet<int3>(2048, Allocator.Persistent);
            visitedList = new NativeList<int3>(2048, Allocator.Persistent);
            connectivityResult = new NativeArray<WorldConnectivityResult>(1, Allocator.Persistent);

            detachStaging = new NativeList<PendingDetachBlock>(512, Allocator.Persistent);
            stagingGrid = new NativeList<byte>(1024, Allocator.Persistent);
            extractResult = new NativeArray<FragmentExtractResult>(1, Allocator.Persistent);
            rebuildBlocksSnapshot = new NativeList<byte>(1024, Allocator.Persistent);

            fragPaddedScratch = new NativeList<byte>(2048, Allocator.Persistent);
            vertsScratch = new NativeList<float3>(2048, Allocator.Persistent);
            normalsScratch = new NativeList<float3>(2048, Allocator.Persistent);
            trisScratch = new NativeList<int>(3072, Allocator.Persistent);
            uvsScratch = new NativeList<float2>(2048, Allocator.Persistent);
            uvTilesScratch = new NativeList<float2>(2048, Allocator.Persistent);
            colorsScratch = new NativeList<Color32>(2048, Allocator.Persistent);
            boxesScratch = new NativeList<FragmentBoxDesc>(64, Allocator.Persistent);

            splitLabelsScratch = new NativeList<int>(1024, Allocator.Persistent);
            splitQueueScratch = new NativeList<int>(1024, Allocator.Persistent);
            splitComponentsScratch = new NativeList<FragmentComponentInfo>(32, Allocator.Persistent);
            splitState = new NativeArray<int>(5, Allocator.Persistent);

            splitSourceBlocks = new NativeList<byte>(1024, Allocator.Persistent);
            splitPieceGrid = new NativeList<byte>(512, Allocator.Persistent);
            primaryTargetGrid = new NativeList<byte>(1024, Allocator.Persistent);
        }

        void WarmBurstJobs()
        {
            // Force Burst compilation/loading of zero-work kernels at startup so the first explosion never pays JIT cost.
            heap.Clear();
            visitedSet.Clear();
            visitedList.Clear();
            new WorldConnectivityStepJob
            {
                volume = volume,
                cellState = cellState,
                groundedEpoch = groundedEpoch,
                maxExpansions = 1,
                maxDetachableVoxels = 1,
                heap = heap,
                visitedSet = visitedSet,
                visitedList = visitedList,
                result = connectivityResult
            }.Run();

            detachStaging.Clear();
            new ExtractIslandToGridJob
            {
                blocks = detachStaging,
                outGrid = stagingGrid,
                outResult = extractResult
            }.Run();

            new GenerateFragmentMeshJob
            {
                dims = int3.zero,
                gridOriginLocal = float3.zero,
                blocks = stagingGrid.AsArray(),
                uvLookup = uvLookupNative,
                paddedScratch = fragPaddedScratch,
                vertices = vertsScratch,
                normals = normalsScratch,
                triangles = trisScratch,
                uvs = uvsScratch,
                uvTiles = uvTilesScratch,
                colors = colorsScratch
            }.Run();

            new BuildFragmentCollidersJob
            {
                dims = int3.zero,
                maxColliders = 1,
                blocks = stagingGrid.AsArray(),
                outBoxes = boxesScratch
            }.Run();

            new FragmentConnectivityStepJob
            {
                dims = int3.zero,
                maxExpansions = 1,
                blocks = splitSourceBlocks.AsArray(),
                labels = splitLabelsScratch,
                queue = splitQueueScratch,
                components = splitComponentsScratch,
                state = splitState
            }.Run();
        }

        void CreatePoolContainer()
        {
            var go = new GameObject("VoxelFragmentPool");
            go.hideFlags = HideFlags.DontSave;
            if (host.FragmentParent != null)
                go.transform.SetParent(host.FragmentParent, false);
            poolContainer = go.transform;
        }

        void WarmFragmentPool(int count)
        {
            int target = Mathf.Min(count, settings.maxActiveFragments);
            for (int i = 0; i < target; i++)
                fragmentPool.Push(CreateFragmentInstance());
        }

        void WarmColliderPool(int count)
        {
            int cap = Mathf.Min(count, settings.maxActiveFragments * settings.maxCollidersPerFragment);
            int fragmentLayer = VoxelFragment.FragmentLayer;
            for (int i = 0; i < cap; i++)
            {
                var proxy = new GameObject("FragmentBoxCollider") { layer = fragmentLayer };
                proxy.transform.SetParent(poolContainer, false);
                var box = proxy.AddComponent<BoxCollider>();
                box.enabled = false;
                proxy.SetActive(false);
                colliderPool.Push(box);
            }
        }

        VoxelFragment CreateFragmentInstance()
        {
            var go = new GameObject("VoxelFragment") { layer = VoxelFragment.FragmentLayer };
            go.SetActive(false);
            if (host.FragmentParent != null)
                go.transform.SetParent(host.FragmentParent, false);

            var frag = go.AddComponent<VoxelFragment>();
            frag.poolSlot = nextPoolSlot++;
            frag.owner = this;
            frag.EnsureComponents(host.SharedMaterial);
            frag.ResetForPool();
            return frag;
        }

        BoxCollider AcquireBoxCollider(Transform parent)
        {
            int fragmentLayer = VoxelFragment.FragmentLayer;
            BoxCollider box;
            while (colliderPool.Count > 0)
            {
                box = colliderPool.Pop();
                if (box == null)
                    continue;

                box.gameObject.layer = fragmentLayer;
                box.transform.SetParent(parent, false);
                box.transform.localPosition = Vector3.zero;
                box.transform.localRotation = Quaternion.identity;
                box.transform.localScale = Vector3.one;
                box.enabled = true;
                box.gameObject.SetActive(true);
                return box;
            }

            var proxy = new GameObject("FragmentBoxCollider") { layer = fragmentLayer };
            proxy.transform.SetParent(parent, false);
            box = proxy.AddComponent<BoxCollider>();
            return box;
        }

        void ReturnFragmentColliders(VoxelFragment fragment)
        {
            if (fragment == null)
                return;

            var list = fragment.activeColliders;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                BoxCollider box = list[i];
                if (box == null)
                    continue;

                box.enabled = false;
                box.gameObject.SetActive(false);
                if (poolContainer != null)
                    box.transform.SetParent(poolContainer, false);
                colliderPool.Push(box);
            }
            list.Clear();
        }

        VoxelFragment AcquireFragment(VoxelFragment excludeFromEviction = null)
        {
            if (activeFragments.Count >= settings.maxActiveFragments)
            {
                VoxelFragment victim = FindEvictionCandidate(excludeFromEviction);
                if (victim == null)
                    return null;
                ReleaseFragment(victim);
            }

            VoxelFragment frag = null;
            while (fragmentPool.Count > 0 && frag == null)
                frag = fragmentPool.Pop();

            if (frag == null)
                frag = CreateFragmentInstance();

            frag.owner = this;
            frag.EnsureComponents(host.SharedMaterial);
            frag.poolGeneration++;
            frag.editVersion++;
            frag.spawnTime = Time.time;
            frag.expiresAt = settings.fragmentLifetime > 0f ? Time.time + settings.fragmentLifetime : 0f;
            if (host.FragmentParent != null)
                frag.transform.SetParent(host.FragmentParent, false);
            frag.isActive = true;
            activeFragments.Add(frag);
            return frag;
        }

        VoxelFragment FindEvictionCandidate(VoxelFragment exclude)
        {
            VoxelFragment oldest = null;
            float oldestTime = float.MaxValue;
            for (int i = 0; i < activeFragments.Count; i++)
            {
                VoxelFragment f = activeFragments[i];
                if (f == null || f == exclude || f == activeFragment || f == pendingSpawnedPiece || IsStagedSplitPiece(f))
                    continue;

                if (f.spawnTime < oldestTime)
                {
                    oldestTime = f.spawnTime;
                    oldest = f;
                }
            }
            return oldest;
        }

        bool IsStagedSplitPiece(VoxelFragment fragment)
        {
            for (int i = 0; i < stagedSplitPieces.Count; i++)
            {
                if (stagedSplitPieces[i].fragment == fragment)
                    return true;
            }
            return false;
        }

        void ReleaseStagedSplitPieces()
        {
            for (int i = stagedSplitPieces.Count - 1; i >= 0; i--)
            {
                VoxelFragment f = stagedSplitPieces[i].fragment;
                stagedSplitPieces.RemoveAt(i);
                if (f != null)
                    ReleaseFragment(f);
            }
            stagedSplitPieces.Clear();
        }

        public void ReleaseFragment(VoxelFragment fragment)
        {
            if (fragment == null)
                return;

            if (fragment == activeFragment && hasActiveJob && IsFragmentPhase(phase))
                CompleteActiveJob();

            ReturnFragmentColliders(fragment);
            activeFragments.Remove(fragment);
            dirtyFragmentSet.Remove(fragment);

            if (fragment == activeFragment)
            {
                activeFragment = null;
                activeFragmentBuildingSpawnedPiece = false;
                activeFragmentBuildingPrimaryStaged = false;
                if (IsFragmentPhase(phase))
                    phase = WorkPhase.Idle;
                ReleaseStagedSplitPieces();
            }
            if (fragment == pendingSpawnedPiece)
                pendingSpawnedPiece = null;

            fragment.ResetForPool();
            if (poolContainer != null)
                fragment.transform.SetParent(poolContainer, false);
            fragmentPool.Push(fragment);
        }

        static bool IsFragmentPhase(WorkPhase p)
        {
            return p == WorkPhase.FragmentSplitting
                || p == WorkPhase.FragmentSpawningPieces
                || p == WorkPhase.FragmentRebuildingMesh
                || p == WorkPhase.FragmentRebuildingColliders;
        }

        public void NotifyChunkCreated(int3 chunkKey)
        {
            if (disposed || !volume.IsCreated)
                return;

            if (hasActiveJob && phase == WorkPhase.WorldConnectivityJob)
            {
                // Keep knownExistingChunks untouched while a worker reads it; register cleanly after job completes.
                pendingChunkRegistrations.Add(chunkKey);
                return;
            }

            volume.RegisterExistingChunk(chunkKey);
        }

        readonly List<int3> pendingChunkRegistrations = new List<int3>(32);

        public void NotifyChunkRemoved(int3 chunkKey)
        {
            if (disposed || !volume.IsCreated)
                return;

            if (hasActiveJob && phase == WorkPhase.WorldConnectivityJob)
            {
                CompleteActiveJob();
                ReEnqueueSeed(activeSeed);
                phase = WorkPhase.Idle;
            }

            volume.UnregisterChunk(chunkKey);
        }

        public void BeginEditBatch()
        {
            if (disposed)
                return;

            pendingDestroyedSeeds.Clear();
        }

        public void NotifyBlockDestroyed(int bx, int by, int bz)
        {
            if (disposed)
                return;

            var pos = new int3(bx, by, bz);
            pendingVolumeEdits.Add(new PendingVolumeEdit { pos = pos, newId = 0 });
            pendingDestroyedSeeds.Add(pos);
        }

        /// <summary>
        /// Finalizes a sphere/cylinder edit batch by queuing only surviving surface 6-neighbors around the crater
        /// instead of every interior air cell.
        /// </summary>
        public void EndEditBatch(Vector3 worldCenter, int radius, bool recordBlast = true, VoxelProjectileHit shot = default)
        {
            if (disposed)
                return;

            if (recordBlast && radius >= 2)
            {
                hasRecentBlast = true;
                lastBlastCenter = worldCenter;
                lastBlastRadius = radius;
                lastBlastTime = Time.time;
            }

            var edit = new SeedEdit { sequence = ++editSequence, shot = shot };
            int count = pendingDestroyedSeeds.Length;
            for (int i = 0; i < count; i++)
            {
                int3 p = pendingDestroyedSeeds[i];
                edit.removed = p;
                EnqueueNeighborSeed(new int3(p.x, p.y + 1, p.z), edit);
                EnqueueNeighborSeed(new int3(p.x + 1, p.y, p.z), edit);
                EnqueueNeighborSeed(new int3(p.x - 1, p.y, p.z), edit);
                EnqueueNeighborSeed(new int3(p.x, p.y, p.z + 1), edit);
                EnqueueNeighborSeed(new int3(p.x, p.y, p.z - 1), edit);
                EnqueueNeighborSeed(new int3(p.x, p.y - 1, p.z), edit);
            }

            pendingDestroyedSeeds.Clear();
        }

        void EnqueueNeighborSeed(int3 p, in SeedEdit edit)
        {
            if (p.y <= 0)
                return;

            if (host.AnchorOuterWalls && (p.x < 0 || p.x >= host.MapWidth || p.z < 0 || p.z >= host.MapHeight))
                return;

            if (pendingSeedEdits.TryAdd(p, edit))
                pendingSeedQueue.Add(p);
            else
                pendingSeedEdits[p] = edit;
        }

        public int DamageFragmentsInSphere(Vector3 worldCenter, int radius, List<DestructedBlockData> destroyedBlocks = null)
        {
            if (disposed || activeFragments.Count == 0)
                return 0;

            int totalRemoved = 0;
            // Iterate backwards so any fragment destroyed down to 0 blocks removes itself safely from activeFragments.
            for (int i = activeFragments.Count - 1; i >= 0; i--)
            {
                VoxelFragment f = activeFragments[i];
                if (f == null || !f.IsActiveFragment)
                    continue;

                totalRemoved += f.DestroySphereWorld(worldCenter, radius, destroyedBlocks, notifySystem: true);
            }
            return totalRemoved;
        }

        public int DamageFragmentsInCylinder(Vector3 worldCenter, int radius, int height, List<DestructedBlockData> destroyedBlocks = null)
        {
            if (disposed || activeFragments.Count == 0)
                return 0;

            int totalRemoved = 0;
            for (int i = activeFragments.Count - 1; i >= 0; i--)
            {
                VoxelFragment f = activeFragments[i];
                if (f == null || !f.IsActiveFragment)
                    continue;

                totalRemoved += f.DestroyCylinderWorld(worldCenter, radius, height, destroyedBlocks, notifySystem: true);
            }
            return totalRemoved;
        }

        internal void EnqueueFragmentProcessing(VoxelFragment fragment)
        {
            if (disposed || fragment == null || !fragment.IsActiveFragment || fragment.queuedForProcessing)
                return;

            if (dirtyFragmentSet.Add(fragment))
            {
                fragment.queuedForProcessing = true;
                dirtyFragmentQueue.Enqueue(new DirtyFragmentRequest
                {
                    fragment = fragment,
                    poolGeneration = fragment.poolGeneration
                });
            }
        }

        void CompleteActiveJob()
        {
            if (!hasActiveJob)
                return;

            activeJobHandle.Complete();
            hasActiveJob = false;
        }

        /// <summary>
        /// Completes any currently running background job and immediately processes its result.
        /// Used by synchronous test loops or flush callers without dropping phase transitions.
        /// </summary>
        public void CompleteAndProcessActiveJob()
        {
            if (!hasActiveJob)
                return;

            activeJobHandle.Complete();
            hasActiveJob = false;
            OnActiveJobCompleted();
        }

        /// <summary>
        /// Advances structural integrity work strictly within the per-frame millisecond budget (default 2 ms).
        /// </summary>
        public void Tick(float? overrideBudgetMs = null)
        {
            if (disposed)
                return;

            using var marker = TickMarker.Auto();

            bool usingFrameAccumulator = !overrideBudgetMs.HasValue;
            if (usingFrameAccumulator && Time.frameCount != lastTickFrame)
            {
                lastTickFrame = Time.frameCount;
                spentMsThisFrame = 0.0;
            }

            double budgetMs = overrideBudgetMs ?? settings.frameBudgetMs;
            double remainingMs = usingFrameAccumulator ? (budgetMs - spentMsThisFrame) : budgetMs;
            if (remainingMs <= 0.0)
                return;

            long startTicks = Stopwatch.GetTimestamp();
            UpdatePendingPhysicsActivations();

            while ((Stopwatch.GetTimestamp() - startTicks) * FrameBudget.MsPerTick < remainingMs)
            {
                if (hasActiveJob)
                {
                    if (!activeJobHandle.IsCompleted)
                        break;

                    CompleteActiveJob();
                    if (!OnActiveJobCompleted())
                        continue;

                    if (hasActiveJob)
                        break;
                    continue;
                }

                // Always keep world block removal events flowing in bounded slices (for foliage drop FX).
                if (pendingBlockRemovedEvents.Length > 0 && phase == WorkPhase.Idle)
                {
                    DrainBlockRemovedEventsBatch(startTicks, remainingMs);
                    if ((Stopwatch.GetTimestamp() - startTicks) * FrameBudget.MsPerTick >= remainingMs)
                        break;
                }

                if (phase == WorkPhase.Idle)
                {
                    FlushPendingChunkRegistrations();
                    FlushPendingVolumeEdits();
                    ExpireOldFragments();

                    if (TryStartNextWorldSeed())
                        continue;

                    if (TryStartNextDirtyFragment())
                        continue;

                    if (pendingBlockRemovedEvents.Length > 0)
                    {
                        DrainBlockRemovedEventsBatch(startTicks, remainingMs);
                        continue;
                    }

                    break;
                }

                if (!AdvanceCurrentPhase(startTicks, remainingMs))
                    break;
            }

            double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * FrameBudget.MsPerTick;
            if (usingFrameAccumulator)
                spentMsThisFrame += elapsedMs;
            else
                spentMsThisFrame = elapsedMs;
        }

        void FlushPendingChunkRegistrations()
        {
            if (pendingChunkRegistrations.Count == 0)
                return;

            for (int i = 0; i < pendingChunkRegistrations.Count; i++)
                volume.RegisterExistingChunk(pendingChunkRegistrations[i]);
            pendingChunkRegistrations.Clear();
        }

        void FlushPendingVolumeEdits()
        {
            if (pendingVolumeEdits.Length == 0)
                return;

            bool anyProcessed = pendingVolumeEdits.Length > 0;
            for (int i = 0; i < pendingVolumeEdits.Length; i++)
            {
                PendingVolumeEdit edit = pendingVolumeEdits[i];
                volume.SetBlockIfMirrored(edit.pos, edit.newId);
            }
            pendingVolumeEdits.Clear();

            if (anyProcessed)
            {
                groundedEpoch++;
                if (groundedEpoch == int.MaxValue || cellState.Count > 16384)
                {
                    cellState.Clear();
                    groundedEpoch = 1;
                }
            }
        }

        void DrainBlockRemovedEventsBatch(long startTicks, double remainingMs)
        {
            int limit = Mathf.Min(settings.extractBlocksPerBatch, pendingBlockRemovedEvents.Length);
            int processed = 0;
            while (processed < limit && pendingBlockRemovedEvents.Length > 0)
            {
                int last = pendingBlockRemovedEvents.Length - 1;
                int3 p = pendingBlockRemovedEvents[last];
                pendingBlockRemovedEvents.RemoveAt(last);
                host.NotifyBlockRemovedEvent(p.x, p.y, p.z);
                processed++;

                if ((processed & 31) == 0 && (Stopwatch.GetTimestamp() - startTicks) * FrameBudget.MsPerTick >= remainingMs)
                    break;
            }
        }

        void ExpireOldFragments()
        {
            if (settings.fragmentLifetime <= 0f || activeFragments.Count == 0)
                return;

            float now = Time.time;
            for (int i = activeFragments.Count - 1; i >= 0; i--)
            {
                VoxelFragment f = activeFragments[i];
                if (f == null || f == activeFragment || f == pendingSpawnedPiece)
                    continue;

                if (f.expiresAt > 0f && now >= f.expiresAt)
                    ReleaseFragment(f);
            }
        }

        bool TryStartNextWorldSeed()
        {
            while (pendingSeedQueue.Length > 0)
            {
                int last = pendingSeedQueue.Length - 1;
                int3 seed = pendingSeedQueue[last];
                pendingSeedQueue.RemoveAt(last);
                activeEdit = pendingSeedEdits[seed];
                pendingSeedEdits.Remove(seed);

                byte id = ReadOrMirrorWorldVoxel(seed, out bool isAnchor);
                if (id == 0 || isAnchor)
                    continue;

                if (cellState.TryGetValue(seed, out CellStateEntry mark)
                    && mark.epoch == groundedEpoch
                    && mark.state != VoxelCellMark.None)
                {
                    continue;
                }

                activeSeed = seed;
                fractureCell = seed;
                activeSeedEpoch = groundedEpoch;
                heap.Clear();
                visitedSet.Clear();
                visitedList.Clear();

                visitedSet.Add(seed);
                visitedList.Add(seed);
                heap.Add(new MinHeapNode { pos = seed, key = seed.y });

                phase = WorkPhase.WorldConnectivityJob;
                ScheduleWorldConnectivityBatch();
                return true;
            }

            // Reset grounded cache cleanly when completely idle so future partial cuts stay exact.
            if (cellState.Count > 0 && pendingSeedQueue.Length == 0 && pendingVolumeEdits.Length == 0)
            {
                cellState.Clear();
                groundedEpoch = 1;
            }

            return false;
        }

        byte ReadOrMirrorWorldVoxel(int3 pos, out bool isAnchor)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                byte id = volume.Sample(pos, out isAnchor, out bool needsChunk, out int3 missingChunk);
                if (!needsChunk)
                    return id;

                if (!MirrorChunk(missingChunk))
                {
                    isAnchor = false;
                    return 0;
                }
            }

            isAnchor = false;
            return 0;
        }

        bool MirrorChunk(int3 chunkKey)
        {
            if (host.TryGetChunk(chunkKey, out Chunck chunk) && chunk != null && chunk.blocks.IsCreated)
            {
                volume.CopyChunkBlocks(chunkKey, chunk.blocks);
                return true;
            }

            volume.UnregisterChunk(chunkKey);
            return false;
        }

        void ScheduleWorldConnectivityBatch()
        {
            var job = new WorldConnectivityStepJob
            {
                volume = volume,
                cellState = cellState,
                groundedEpoch = activeSeedEpoch,
                maxExpansions = settings.maxExpansionsPerBatch,
                maxDetachableVoxels = settings.maxDetachableVoxels,
                heap = heap,
                visitedSet = visitedSet,
                visitedList = visitedList,
                result = connectivityResult
            };

            if (useAsyncJobs)
            {
                activeJobHandle = job.Schedule();
                hasActiveJob = true;
            }
            else
            {
                job.Run();
                OnActiveJobCompleted();
            }
        }

        bool OnActiveJobCompleted()
        {
            switch (phase)
            {
                case WorkPhase.WorldConnectivityJob:
                    return HandleWorldConnectivityResult();

                case WorkPhase.DetachExtracting:
                    phase = WorkPhase.DetachMeshing;
                    return true;

                case WorkPhase.DetachMeshing:
                    phase = WorkPhase.DetachBuildingColliders;
                    return true;

                case WorkPhase.DetachBuildingColliders:
                    phase = WorkPhase.DetachFinalizing;
                    return true;

                case WorkPhase.FragmentSplitting:
                    return HandleFragmentSplitJobResult();

                case WorkPhase.FragmentRebuildingMesh:
                    return HandleFragmentMeshJobResult();

                case WorkPhase.FragmentRebuildingColliders:
                    return HandleFragmentCollidersJobResult();

                default:
                    phase = WorkPhase.Idle;
                    return true;
            }
        }

        bool HandleWorldConnectivityResult()
        {
            WorldConnectivityResult res = connectivityResult[0];
            bool editsArrivedMidSearch = pendingVolumeEdits.Length > 0 || pendingChunkRegistrations.Count > 0;

            if (res.status == ConnectivityStatus.NeedsMissingChunk)
            {
                FlushPendingChunkRegistrations();
                MirrorChunk(res.missingChunk);
                if (editsArrivedMidSearch)
                {
                    // Apply pending edits safely before resuming so we never rely on already-removed voxels.
                    FlushPendingVolumeEdits();
                    ReEnqueueSeed(activeSeed);
                    phase = WorkPhase.Idle;
                    return true;
                }

                // Yield back to Tick() loop so Stopwatch checks the 2 ms frame budget between steps.
                phase = WorkPhase.WorldConnectivityJob;
                return true;
            }

            if (res.status == ConnectivityStatus.InProgress)
            {
                if (editsArrivedMidSearch)
                {
                    FlushPendingChunkRegistrations();
                    bool touchedVisited = DoesPendingEditTouchVisited();
                    FlushPendingVolumeEdits();
                    if (touchedVisited)
                    {
                        ReEnqueueSeed(activeSeed);
                        phase = WorkPhase.Idle;
                        return true;
                    }
                    activeSeedEpoch = groundedEpoch;
                }

                // Yield back to Tick() loop so Stopwatch enforces the 2 ms budget across every batch.
                phase = WorkPhase.WorldConnectivityJob;
                return true;
            }

            if (res.status == ConnectivityStatus.Grounded || res.status == ConnectivityStatus.AnchoredTooLarge)
            {
                FlushPendingChunkRegistrations();
                FlushPendingVolumeEdits();

                if (activeSeedEpoch != groundedEpoch)
                {
                    ReEnqueueSeed(activeSeed);
                    phase = WorkPhase.Idle;
                    return true;
                }

                byte mark = res.status == ConnectivityStatus.AnchoredTooLarge
                    ? VoxelCellMark.AnchoredTooLarge
                    : VoxelCellMark.Grounded;
                StampVisitedCells(mark);
                phase = WorkPhase.Idle;
                return true;
            }

            if (res.status == ConnectivityStatus.Ungrounded)
            {
                FlushPendingChunkRegistrations();
                FlushPendingVolumeEdits();

                if (visitedList.Length == 0)
                {
                    phase = WorkPhase.Idle;
                    return true;
                }

                detachStaging.Clear();
                detachCopyIndex = 0;
                detachSawMissingVoxel = false;
                phase = WorkPhase.DetachCopying;
                return true;
            }

            phase = WorkPhase.Idle;
            return true;
        }

        bool DoesPendingEditTouchVisited()
        {
            for (int i = 0; i < pendingVolumeEdits.Length; i++)
            {
                if (visitedSet.Contains(pendingVolumeEdits[i].pos))
                    return true;
            }
            return false;
        }

        void ReEnqueueSeed(int3 seed)
        {
            // A newer hit may already have queued this seed while the search was running.
            if (pendingSeedEdits.TryAdd(seed, activeEdit))
                pendingSeedQueue.Add(seed);
        }

        void StampVisitedCells(byte mark)
        {
            var entry = new CellStateEntry { epoch = groundedEpoch, state = mark };
            int count = visitedList.Length;
            for (int i = 0; i < count; i++)
                cellState[visitedList[i]] = entry;
        }

        bool AdvanceCurrentPhase(long startTicks, double remainingMs)
        {
            switch (phase)
            {
                case WorkPhase.WorldConnectivityJob:
                    ScheduleWorldConnectivityBatch();
                    return !hasActiveJob;

                case WorkPhase.DetachCopying:
                    return StepDetachCopying();

                case WorkPhase.DetachExtracting:
                    ScheduleExtractIslandJob();
                    return !hasActiveJob;

                case WorkPhase.DetachMeshing:
                    ScheduleDetachMeshJob();
                    return !hasActiveJob;

                case WorkPhase.DetachBuildingColliders:
                    ScheduleDetachCollidersJob();
                    return !hasActiveJob;

                case WorkPhase.DetachFinalizing:
                    FinalizeDetachedIsland();
                    // Stop this frame after spawning/uploading a fragment so PhysX/Mesh upload doesn't stack inside the same 2 ms slice.
                    return false;

                case WorkPhase.FragmentSplitting:
                    return StepFragmentSplitting();

                case WorkPhase.FragmentSpawningPieces:
                    return StepFragmentSpawningPieces();

                case WorkPhase.FragmentRebuildingMesh:
                    return StepFragmentRebuildingMesh();

                case WorkPhase.FragmentRebuildingColliders:
                    return StepFragmentRebuildingColliders();

                default:
                    phase = WorkPhase.Idle;
                    return true;
            }
        }

        bool StepDetachCopying()
        {
            int end = Mathf.Min(visitedList.Length, detachCopyIndex + settings.extractBlocksPerBatch);
            int size = host.ChunkSize;

            for (int i = detachCopyIndex; i < end; i++)
            {
                int3 p = visitedList[i];
                // Several support cuts can share one island. Use its latest edit exactly once,
                // even when an older search was requeued ahead of the final cut.
                if (pendingSeedEdits.TryGetValue(p, out SeedEdit edit) && edit.sequence > activeEdit.sequence)
                {
                    activeEdit = edit;
                    fractureCell = p;
                }
                int3 ck = VoxelChunkVolume.WorldToChunk(p, size);
                if (!host.TryGetChunk(ck, out Chunck chunk) || chunk == null || !chunk.blocks.IsCreated)
                    continue;

                int lx = p.x - (ck.x * size);
                int ly = p.y - (ck.y * size);
                int lz = p.z - (ck.z * size);
                byte id = chunk.GetBlock(lx, ly, lz);
                if (id != 0)
                    detachStaging.Add(new PendingDetachBlock { pos = p, id = id });
                else
                    detachSawMissingVoxel = true;
            }

            detachCopyIndex = end;
            if (detachCopyIndex >= visitedList.Length)
            {
                if (detachStaging.Length == 0)
                {
                    phase = WorkPhase.Idle;
                    return true;
                }
                phase = WorkPhase.DetachExtracting;
            }
            return true;
        }

        void ScheduleExtractIslandJob()
        {
            var job = new ExtractIslandToGridJob
            {
                blocks = detachStaging,
                outGrid = stagingGrid,
                outResult = extractResult
            };

            if (useAsyncJobs)
            {
                activeJobHandle = job.Schedule();
                hasActiveJob = true;
            }
            else
            {
                job.Run();
                OnActiveJobCompleted();
            }
        }

        void ScheduleDetachMeshJob()
        {
            FragmentExtractResult info = extractResult[0];
            if (info.solidCount <= 0)
            {
                phase = WorkPhase.Idle;
                return;
            }

            var uvLookup = EnsureUvLookup();
            var job = new GenerateFragmentMeshJob
            {
                dims = info.dims,
                gridOriginLocal = -info.centerOfMassLocal,
                blocks = stagingGrid.AsArray(),
                uvLookup = uvLookup,
                paddedScratch = fragPaddedScratch,
                vertices = vertsScratch,
                normals = normalsScratch,
                triangles = trisScratch,
                uvs = uvsScratch,
                uvTiles = uvTilesScratch,
                colors = colorsScratch
            };

            if (useAsyncJobs)
            {
                activeJobHandle = job.Schedule();
                hasActiveJob = true;
            }
            else
            {
                job.Run();
                OnActiveJobCompleted();
            }
        }

        void ScheduleDetachCollidersJob()
        {
            FragmentExtractResult info = extractResult[0];
            var job = new BuildFragmentCollidersJob
            {
                dims = info.dims,
                maxColliders = settings.maxCollidersPerFragment,
                blocks = stagingGrid.AsArray(),
                outBoxes = boxesScratch
            };

            if (useAsyncJobs)
            {
                activeJobHandle = job.Schedule();
                hasActiveJob = true;
            }
            else
            {
                job.Run();
                OnActiveJobCompleted();
            }
        }

        void FinalizeDetachedIsland()
        {
            using var marker = DetachMarker.Auto();
            FragmentExtractResult info = extractResult[0];
            if (info.solidCount <= 0)
            {
                phase = WorkPhase.Idle;
                return;
            }

            // Clear voxels from live world chunks on the same frame the fragment appears (zero pop / flicker).
            bool modifiedMidDetach = detachSawMissingVoxel;
            int liveSolidCount = info.solidCount;
            float liveWeight = info.totalWeight;
            int3 minB = info.minBounds;
            int3 dims = info.dims;
            int strideX = dims.y * dims.z;
            int chunkSize = host.ChunkSize;
            detachedChunkKeysScratch.Clear();
            PendingDetachBlock seam = default;

            for (int i = 0; i < detachStaging.Length; i++)
            {
                PendingDetachBlock entry = detachStaging[i];
                bool cleared = host.ClearBlockFromDetach(entry.pos.x, entry.pos.y, entry.pos.z, queueMesh: true);
                volume.SetBlockIfMirrored(entry.pos, 0);

                if (cleared)
                {
                    if (seam.id == 0 || entry.pos.Equals(fractureCell)) seam = entry;
                    pendingBlockRemovedEvents.Add(entry.pos);
                    detachedChunkKeysScratch.Add(VoxelChunkVolume.WorldToChunk(entry.pos, chunkSize));
                }
                else
                {
                    // Destroyed by another shot between DetachCopying and DetachFinalizing; never resurrect it.
                    int3 local = entry.pos - minB;
                    int idx = (local.x * strideX) + (local.z * dims.y) + local.y;
                    if (idx >= 0 && idx < stagingGrid.Length && stagingGrid[idx] != 0)
                    {
                        byte removedId = stagingGrid[idx];
                        stagingGrid[idx] = 0;
                        liveSolidCount--;
                        liveWeight -= VoxelMaterialWeight.GetDensity(removedId);
                        modifiedMidDetach = true;
                    }
                }
            }

            if (liveSolidCount <= 0)
            {
                phase = WorkPhase.Idle;
                return;
            }

            VoxelFragment fragment = AcquireFragment();
            if (fragment == null)
            {
                phase = WorkPhase.Idle;
                return;
            }

            Vector3 gridOriginLocal = new Vector3(-info.centerOfMassLocal.x, -info.centerOfMassLocal.y, -info.centerOfMassLocal.z);
            // Match GenerateChunkMeshJob's -1 X world coordinate convention at the exact world boundary.
            Vector3 worldMinCorner = new Vector3(minB.x - 1f, minB.y, minB.z);
            Vector3 worldPivot = worldMinCorner + new Vector3(info.centerOfMassLocal.x, info.centerOfMassLocal.y, info.centerOfMassLocal.z);

            fragment.SetGridFromBuffer(dims, gridOriginLocal, liveSolidCount, Mathf.Max(0f, liveWeight), stagingGrid.AsArray(), stagingGrid.Length);
            ApplyMeshScratchToFragment(fragment);
            ApplyColliderBoxesToFragment(fragment, gridOriginLocal);

            fragment.ApplyPose(worldPivot, Quaternion.identity);
            fragment.ApplyMassFromWeight();
            fragment.gameObject.SetActive(true);

            // Delay enabling dynamic collision until cleared source chunk colliders finish baking in ChunkMeshQueue,
            // preventing PhysX depenetration kicks from the momentarily stale static chunk collider.
            bool waitingForChunks = false;
            List<int3> watched = null;
            foreach (int3 ck in detachedChunkKeysScratch)
            {
                if (!host.IsChunkMeshPending(ck))
                    continue;
                if (watched == null)
                {
                    watched = AcquireWatchedChunkList();
                    watched.Clear();
                }
                watched.Add(ck);
                waitingForChunks = true;
            }

            if (waitingForChunks)
            {
                fragment.body.detectCollisions = false;
                fragment.body.isKinematic = true;
                pendingPhysicsActivations.Add(new PendingPhysicsActivation
                {
                    fragment = fragment,
                    poolGeneration = fragment.poolGeneration,
                    shot = activeEdit.shot,
                    watchedChunks = watched,
                    waitFrames = 0
                });
            }
            else
            {
                ActivateDynamicPhysics(fragment, activeEdit.shot);
            }

            totalDetachedIslands++;
            // The exposed face lies halfway between the surviving cell and the cut.
            // World voxel storage is offset by +1 on X.
            Vector3 outward = ((Vector3)(float3)(activeEdit.removed - seam.pos)).normalized;
            Vector3 face = new Vector3(seam.pos.x - .5f, seam.pos.y + .5f, seam.pos.z + .5f) + outward * .5f;
            fragment.contactMaterial = seam.id;
            EmitFragmentEffect(new FragmentEffect(face, outward, seam.id, liveSolidCount));

            if (modifiedMidDetach)
            {
                fragment.needsMeshRebuild = true;
                fragment.needsColliderRebuild = true;
                fragment.needsSplitCheck = true;
                EnqueueFragmentProcessing(fragment);
            }

            phase = WorkPhase.Idle;
        }

        void ActivateDynamicPhysics(VoxelFragment fragment, in VoxelProjectileHit shot)
        {
            if (fragment == null || !fragment.IsActiveFragment || fragment.body == null)
                return;

            fragment.body.detectCollisions = true;
            fragment.body.isKinematic = false;
            fragment.body.linearVelocity = Vector3.zero;
            fragment.body.angularVelocity = Vector3.zero;
            fragment.body.WakeUp();
            fragment.ApplyProjectileImpulse(shot, settings.shotImpulse, settings.maxLinearSpeed, settings.maxAngularSpeed, addLift: false);
            ApplyOptionalBlastImpulse(fragment);
        }

        List<int3> AcquireWatchedChunkList()
        {
            return watchedChunkListPool.Count > 0 ? watchedChunkListPool.Pop() : new List<int3>(4);
        }

        void ReturnWatchedChunkList(List<int3> list)
        {
            if (list == null)
                return;
            list.Clear();
            watchedChunkListPool.Push(list);
        }

        void UpdatePendingPhysicsActivations()
        {
            const int MaxWaitFrames = 12;
            for (int i = pendingPhysicsActivations.Count - 1; i >= 0; i--)
            {
                PendingPhysicsActivation entry = pendingPhysicsActivations[i];
                if (entry.fragment == null || !entry.fragment.IsActiveFragment || entry.fragment.poolGeneration != entry.poolGeneration)
                {
                    ReturnWatchedChunkList(entry.watchedChunks);
                    pendingPhysicsActivations.RemoveAt(i);
                    continue;
                }

                bool stillPending = false;
                if (entry.watchedChunks != null && entry.waitFrames < MaxWaitFrames)
                {
                    for (int c = 0; c < entry.watchedChunks.Count; c++)
                    {
                        if (host.IsChunkMeshPending(entry.watchedChunks[c]))
                        {
                            stillPending = true;
                            break;
                        }
                    }
                }

                if (stillPending)
                {
                    entry.waitFrames++;
                    pendingPhysicsActivations[i] = entry;
                    continue;
                }

                ReturnWatchedChunkList(entry.watchedChunks);
                pendingPhysicsActivations.RemoveAt(i);
                ActivateDynamicPhysics(entry.fragment, entry.shot);
            }
        }

        public void ApplyExplosionImpulseToFragments(Vector3 worldOrigin, int radius)
        {
            if (disposed || activeFragments.Count == 0 || settings.explosionImpulse <= 0f)
                return;

            for (int i = 0; i < activeFragments.Count; i++)
            {
                VoxelFragment f = activeFragments[i];
                if (f == null || !f.IsActiveFragment)
                    continue;

                f.ApplyExplosionImpulse(
                    worldOrigin,
                    radius,
                    settings.explosionImpulse,
                    settings.maxLinearSpeed,
                    settings.maxAngularSpeed);
            }
        }

        void ApplyOptionalBlastImpulse(VoxelFragment fragment)
        {
            if (!hasRecentBlast || settings.maxDetachBlastImpulse <= 0f || settings.explosionImpulse <= 0f || fragment.body == null)
                return;

            if (Time.time - lastBlastTime > 0.75f)
            {
                hasRecentBlast = false;
                return;
            }

            // Use a gentler scaled impulse for newly severed islands so large towers topple instead of flying away.
            float detachBlastImpulse = Mathf.Min(settings.explosionImpulse * 0.45f, settings.maxDetachBlastImpulse * 12f);
            fragment.ApplyExplosionImpulse(
                lastBlastCenter,
                lastBlastRadius,
                detachBlastImpulse,
                settings.maxLinearSpeed,
                settings.maxAngularSpeed);
        }

        bool TryStartNextDirtyFragment()
        {
            while (dirtyFragmentQueue.Count > 0)
            {
                DirtyFragmentRequest req = dirtyFragmentQueue.Dequeue();
                VoxelFragment frag = req.fragment;
                if (frag == null || !frag.IsActiveFragment || frag.poolGeneration != req.poolGeneration)
                    continue;

                dirtyFragmentSet.Remove(frag);
                frag.queuedForProcessing = false;

                activeFragment = frag;
                activeFragmentGeneration = frag.poolGeneration;
                activeFragmentEditVersion = frag.editVersion;
                activeFragmentBuildingSpawnedPiece = false;
                activeFragmentBuildingPrimaryStaged = false;
                pendingSpawnedPiece = null;
                stagedSplitPieces.Clear();

                if (frag.needsSplitCheck)
                {
                    frag.needsSplitCheck = false;
                    BeginFragmentSplit(frag);
                    return true;
                }

                if (frag.needsMeshRebuild)
                {
                    frag.needsMeshRebuild = false;
                    phase = WorkPhase.FragmentRebuildingMesh;
                    return true;
                }

                if (frag.needsColliderRebuild)
                {
                    frag.needsColliderRebuild = false;
                    phase = WorkPhase.FragmentRebuildingColliders;
                    return true;
                }

                activeFragment = null;
            }

            return false;
        }

        void BeginFragmentSplit(VoxelFragment frag)
        {
            splitSourceGeneration = frag.poolGeneration;
            splitSourceEditVersion = frag.editVersion;
            splitSourceDims = frag.dims;
            splitSourceOriginLocal = frag.gridOriginLocal;
            splitSourcePos = frag.transform.position;
            splitSourceRot = frag.transform.rotation;
            splitSourceLinVel = frag.body != null && !frag.body.isKinematic ? frag.body.linearVelocity : Vector3.zero;
            splitSourceAngVel = frag.body != null && !frag.body.isKinematic ? frag.body.angularVelocity : Vector3.zero;
            splitSourceExpiresAt = frag.expiresAt;

            int len = frag.blocks.Length;
            splitSourceBlocks.ResizeUninitialized(len);
            if (len > 0)
                NativeArray<byte>.Copy(frag.blocks.AsArray(), 0, splitSourceBlocks.AsArray(), 0, len);

            splitLabelsScratch.Clear();
            splitQueueScratch.Clear();
            splitComponentsScratch.Clear();
            for (int i = 0; i < 5; i++)
                splitState[i] = 0;

            phase = WorkPhase.FragmentSplitting;
        }

        bool IsActiveFragmentStale()
        {
            return activeFragment == null
                || !activeFragment.IsActiveFragment
                || activeFragment.poolGeneration != splitSourceGeneration
                || activeFragment.editVersion != splitSourceEditVersion;
        }

        bool StepFragmentSplitting()
        {
            if (IsActiveFragmentStale())
            {
                RequeueIfStillAlive(activeFragment);
                activeFragment = null;
                phase = WorkPhase.Idle;
                return true;
            }

            var job = new FragmentConnectivityStepJob
            {
                dims = splitSourceDims,
                maxExpansions = settings.maxExpansionsPerBatch,
                blocks = splitSourceBlocks.AsArray(),
                labels = splitLabelsScratch,
                queue = splitQueueScratch,
                components = splitComponentsScratch,
                state = splitState
            };

            if (useAsyncJobs)
            {
                activeJobHandle = job.Schedule();
                hasActiveJob = true;
                return false;
            }

            job.Run();
            return OnActiveJobCompleted();
        }

        bool HandleFragmentSplitJobResult()
        {
            if (IsActiveFragmentStale())
            {
                RequeueIfStillAlive(activeFragment);
                activeFragment = null;
                phase = WorkPhase.Idle;
                return true;
            }

            if (splitState[3] == 0)
                return true; // More batches remaining; continue next loop/frame.

            int compCount = splitComponentsScratch.Length;
            if (compCount <= 0)
            {
                ReleaseFragment(activeFragment);
                phase = WorkPhase.Idle;
                return true;
            }

            splitLargestLabel = splitState[4];
            activeFragmentLargestIndex = splitLargestLabel - 1;

            if (compCount == 1)
            {
                // Still one connected component; crop bounds tightly only if empty margins exist, then rebuild mesh/colliders.
                FragmentComponentInfo only = splitComponentsScratch[0];
                ApplyComponentToFragment(activeFragment, splitLargestLabel, only, isPrimaryKeep: true);
                activeFragmentBuildingSpawnedPiece = false;
                phase = WorkPhase.FragmentRebuildingMesh;
                return true;
            }

            using (SplitMarker.Auto())
            {
                ReleaseStagedSplitPieces();
                splitNextComponentIdx = 0;
                phase = WorkPhase.FragmentSpawningPieces;
            }
            return true;
        }

        bool StepFragmentSpawningPieces()
        {
            if (IsActiveFragmentStale())
            {
                ReleaseStagedSplitPieces();
                pendingSpawnedPiece = null;
                activeFragmentBuildingSpawnedPiece = false;
                activeFragmentBuildingPrimaryStaged = false;
                RequeueIfStillAlive(activeFragment);
                activeFragment = null;
                phase = WorkPhase.Idle;
                return true;
            }

            // Skip the largest component until all smaller split-off pieces are built and staged.
            while (splitNextComponentIdx < splitComponentsScratch.Length && (splitNextComponentIdx + 1) == splitLargestLabel)
                splitNextComponentIdx++;

            if (splitNextComponentIdx >= splitComponentsScratch.Length)
            {
                FragmentComponentInfo mainInfo = splitComponentsScratch[activeFragmentLargestIndex];
                ExtractComponentGrid(
                    splitLargestLabel,
                    mainInfo,
                    primaryTargetGrid,
                    out primaryTargetDims,
                    out primaryTargetOriginLocal,
                    out primaryTargetWorldPivot,
                    out primaryTargetLinVel);
                primaryTargetSolidCount = mainInfo.count;
                primaryTargetTotalWeight = mainInfo.totalWeight;
                activeFragmentBuildingSpawnedPiece = false;
                activeFragmentBuildingPrimaryStaged = true;
                pendingSpawnedPiece = null;
                phase = WorkPhase.FragmentRebuildingMesh;
                return true;
            }

            int compIdx = splitNextComponentIdx++;
            int label = compIdx + 1;
            FragmentComponentInfo info = splitComponentsScratch[compIdx];

            VoxelFragment piece = AcquireFragment(excludeFromEviction: activeFragment);
            if (piece == null)
                return true;

            piece.expiresAt = splitSourceExpiresAt;
            ExtractComponentGrid(
                label,
                info,
                splitPieceGrid,
                out int3 pieceDims,
                out Vector3 pieceOriginLocal,
                out Vector3 pieceWorldPivot,
                out Vector3 pieceLinVel);

            // Keep the new piece hidden and kinematic until every split piece + primary swap atomically.
            piece.SetGridFromBuffer(pieceDims, pieceOriginLocal, info.count, info.totalWeight, splitPieceGrid.AsArray(), splitPieceGrid.Length);
            piece.ApplyPose(pieceWorldPivot, splitSourceRot);
            piece.ApplyMassFromWeight();
            piece.body.detectCollisions = false;
            piece.body.isKinematic = true;
            piece.gameObject.SetActive(false);

            stagedSplitPieces.Add(new StagedSplitPiece
            {
                fragment = piece,
                worldPivot = pieceWorldPivot,
                linVel = pieceLinVel
            });

            pendingSpawnedPiece = piece;
            activeFragmentBuildingSpawnedPiece = true;
            activeFragmentBuildingPrimaryStaged = false;
            phase = WorkPhase.FragmentRebuildingMesh;
            return true;
        }

        void ExtractComponentGrid(
            int label,
            FragmentComponentInfo info,
            NativeList<byte> dstGrid,
            out int3 dims,
            out Vector3 newOriginLocal,
            out Vector3 newWorldPivot,
            out Vector3 inheritedLinVel)
        {
            int3 minB = info.min;
            dims = (info.max - info.min) + 1;
            int newStrideX = dims.y * dims.z;
            int newLen = dims.x * newStrideX;

            dstGrid.ResizeUninitialized(newLen);
            for (int i = 0; i < newLen; i++)
                dstGrid[i] = 0;

            int srcStrideX = splitSourceDims.y * splitSourceDims.z;
            for (int x = minB.x; x <= info.max.x; x++)
            {
                int srcXOff = x * srcStrideX;
                int dstXOff = (x - minB.x) * newStrideX;
                for (int z = minB.z; z <= info.max.z; z++)
                {
                    int srcXZOff = srcXOff + (z * splitSourceDims.y);
                    int dstXZOff = dstXOff + ((z - minB.z) * dims.y);
                    for (int y = minB.y; y <= info.max.y; y++)
                    {
                        int srcIdx = srcXZOff + y;
                        if (splitLabelsScratch[srcIdx] == label)
                            dstGrid[dstXZOff + (y - minB.y)] = splitSourceBlocks[srcIdx];
                    }
                }
            }

            Vector3 comInOldVoxel = info.totalWeight > 0f
                ? (Vector3)(info.weightedPosSum / info.totalWeight)
                : new Vector3((minB.x + info.max.x + 1) * 0.5f, (minB.y + info.max.y + 1) * 0.5f, (minB.z + info.max.z + 1) * 0.5f);

            Vector3 comInNewGrid = comInOldVoxel - new Vector3(minB.x, minB.y, minB.z);
            newOriginLocal = -comInNewGrid;

            Vector3 comInOldLocal = splitSourceOriginLocal + comInOldVoxel;
            newWorldPivot = splitSourcePos + (splitSourceRot * comInOldLocal);
            Vector3 rFromOldCom = newWorldPivot - splitSourcePos;
            inheritedLinVel = splitSourceLinVel + Vector3.Cross(splitSourceAngVel, rFromOldCom);
        }

        void ApplyComponentToFragment(VoxelFragment target, int label, FragmentComponentInfo info, bool isPrimaryKeep)
        {
            ExtractComponentGrid(
                label,
                info,
                splitPieceGrid,
                out int3 dims,
                out Vector3 newOriginLocal,
                out Vector3 newWorldPivot,
                out Vector3 inheritedLinVel);

            target.SetGridFromBuffer(dims, newOriginLocal, info.count, info.totalWeight, splitPieceGrid.AsArray(), splitPieceGrid.Length);
            target.ApplyPose(newWorldPivot, splitSourceRot);
            target.ApplyMassFromWeight();

            if (!isPrimaryKeep)
            {
                target.body.detectCollisions = true;
                target.body.isKinematic = false;
                target.body.linearVelocity = inheritedLinVel;
                target.body.angularVelocity = splitSourceAngVel;
                target.gameObject.SetActive(true);
                target.body.WakeUp();
            }
            else if (target.body != null && !target.body.isKinematic)
            {
                target.body.linearVelocity = inheritedLinVel;
                target.body.angularVelocity = splitSourceAngVel;
                target.body.WakeUp();
                splitSourceEditVersion = target.editVersion;
            }
        }

        bool StepFragmentRebuildingMesh()
        {
            if (activeFragmentBuildingPrimaryStaged)
            {
                if (IsActiveFragmentStale())
                {
                    ReleaseStagedSplitPieces();
                    activeFragmentBuildingPrimaryStaged = false;
                    RequeueIfStillAlive(activeFragment);
                    activeFragment = null;
                    phase = WorkPhase.Idle;
                    return true;
                }

                var stagedMeshJob = new GenerateFragmentMeshJob
                {
                    dims = primaryTargetDims,
                    gridOriginLocal = primaryTargetOriginLocal,
                    blocks = primaryTargetGrid.AsArray(),
                    uvLookup = EnsureUvLookup(),
                    paddedScratch = fragPaddedScratch,
                    vertices = vertsScratch,
                    normals = normalsScratch,
                    triangles = trisScratch,
                    uvs = uvsScratch,
                    uvTiles = uvTilesScratch,
                    colors = colorsScratch
                };

                if (useAsyncJobs)
                {
                    activeJobHandle = stagedMeshJob.Schedule();
                    hasActiveJob = true;
                    return false;
                }

                stagedMeshJob.Run();
                return OnActiveJobCompleted();
            }

            VoxelFragment target = activeFragmentBuildingSpawnedPiece ? pendingSpawnedPiece : activeFragment;
            if (target == null || !target.IsActiveFragment)
            {
                phase = activeFragmentBuildingSpawnedPiece ? WorkPhase.FragmentSpawningPieces : WorkPhase.Idle;
                activeFragmentBuildingSpawnedPiece = false;
                pendingSpawnedPiece = null;
                return true;
            }

            if (!activeFragmentBuildingSpawnedPiece && target.editVersion != activeFragmentEditVersion && target.editVersion != splitSourceEditVersion)
            {
                RequeueIfStillAlive(target);
                activeFragment = null;
                phase = WorkPhase.Idle;
                return true;
            }

            SnapshotFragmentBlocksForRebuild(target);

            var job = new GenerateFragmentMeshJob
            {
                dims = rebuildSnapshotDims,
                gridOriginLocal = rebuildSnapshotOriginLocal,
                blocks = rebuildBlocksSnapshot.AsArray(),
                uvLookup = EnsureUvLookup(),
                paddedScratch = fragPaddedScratch,
                vertices = vertsScratch,
                normals = normalsScratch,
                triangles = trisScratch,
                uvs = uvsScratch,
                uvTiles = uvTilesScratch,
                colors = colorsScratch
            };

            if (useAsyncJobs)
            {
                activeJobHandle = job.Schedule();
                hasActiveJob = true;
                return false;
            }

            job.Run();
            return OnActiveJobCompleted();
        }

        bool HandleFragmentMeshJobResult()
        {
            if (activeFragmentBuildingPrimaryStaged)
            {
                // Keep activeFragment untouched until colliders also finish so mesh/colliders/pieces swap atomically.
                phase = WorkPhase.FragmentRebuildingColliders;
                return true;
            }

            VoxelFragment target = activeFragmentBuildingSpawnedPiece ? pendingSpawnedPiece : activeFragment;
            if (target != null && target.IsActiveFragment
                && target.poolGeneration == rebuildSnapshotGeneration
                && target.editVersion == rebuildSnapshotEditVersion)
            {
                ApplyMeshScratchToFragment(target);
                target.needsMeshRebuild = false;
            }

            phase = WorkPhase.FragmentRebuildingColliders;
            return true;
        }

        bool StepFragmentRebuildingColliders()
        {
            if (activeFragmentBuildingPrimaryStaged)
            {
                if (IsActiveFragmentStale())
                {
                    ReleaseStagedSplitPieces();
                    activeFragmentBuildingPrimaryStaged = false;
                    RequeueIfStillAlive(activeFragment);
                    activeFragment = null;
                    phase = WorkPhase.Idle;
                    return true;
                }

                var stagedCollJob = new BuildFragmentCollidersJob
                {
                    dims = primaryTargetDims,
                    maxColliders = settings.maxCollidersPerFragment,
                    blocks = primaryTargetGrid.AsArray(),
                    outBoxes = boxesScratch
                };

                if (useAsyncJobs)
                {
                    activeJobHandle = stagedCollJob.Schedule();
                    hasActiveJob = true;
                    return false;
                }

                stagedCollJob.Run();
                return OnActiveJobCompleted();
            }

            VoxelFragment target = activeFragmentBuildingSpawnedPiece ? pendingSpawnedPiece : activeFragment;
            if (target == null || !target.IsActiveFragment)
            {
                phase = activeFragmentBuildingSpawnedPiece ? WorkPhase.FragmentSpawningPieces : WorkPhase.Idle;
                activeFragmentBuildingSpawnedPiece = false;
                pendingSpawnedPiece = null;
                return true;
            }

            SnapshotFragmentBlocksForRebuild(target);

            var job = new BuildFragmentCollidersJob
            {
                dims = rebuildSnapshotDims,
                maxColliders = settings.maxCollidersPerFragment,
                blocks = rebuildBlocksSnapshot.AsArray(),
                outBoxes = boxesScratch
            };

            if (useAsyncJobs)
            {
                activeJobHandle = job.Schedule();
                hasActiveJob = true;
                return false;
            }

            job.Run();
            return OnActiveJobCompleted();
        }

        bool HandleFragmentCollidersJobResult()
        {
            if (activeFragmentBuildingPrimaryStaged)
            {
                activeFragmentBuildingPrimaryStaged = false;
                FinalizeSplitSwap();
                return false;
            }

            VoxelFragment target = activeFragmentBuildingSpawnedPiece ? pendingSpawnedPiece : activeFragment;
            if (target != null && target.IsActiveFragment
                && target.poolGeneration == rebuildSnapshotGeneration
                && target.editVersion == rebuildSnapshotEditVersion)
            {
                ApplyColliderBoxesToFragment(target, rebuildSnapshotOriginLocal);
                target.needsColliderRebuild = false;
                target.ApplyMassFromWeight();
                if (target.body != null && !target.body.isKinematic)
                    target.body.WakeUp();
            }

            if (activeFragmentBuildingSpawnedPiece)
            {
                activeFragmentBuildingSpawnedPiece = false;
                pendingSpawnedPiece = null;
                phase = WorkPhase.FragmentSpawningPieces;
                return true;
            }

            activeFragment = null;
            phase = WorkPhase.Idle;
            return true;
        }

        void FinalizeSplitSwap()
        {
            if (IsActiveFragmentStale())
            {
                ReleaseStagedSplitPieces();
                RequeueIfStillAlive(activeFragment);
                activeFragment = null;
                phase = WorkPhase.Idle;
                return;
            }

            // Sample the cut in the original grid before the primary piece changes pivot.
            int separated = activeFragment.SolidCount - primaryTargetSolidCount;
            var splitPoint = splitSourcePos + splitSourceRot * activeFragment.cutLocal;
            var splitNormal = splitSourceRot * activeFragment.cutNormalLocal;
            byte splitBlock = activeFragment.cutBlock;
            activeFragment.SetGridFromBuffer(
                primaryTargetDims,
                primaryTargetOriginLocal,
                primaryTargetSolidCount,
                primaryTargetTotalWeight,
                primaryTargetGrid.AsArray(),
                primaryTargetGrid.Length);
            ApplyMeshScratchToFragment(activeFragment);
            ApplyColliderBoxesToFragment(activeFragment, primaryTargetOriginLocal);
            activeFragment.ApplyPose(primaryTargetWorldPivot, splitSourceRot);
            activeFragment.ApplyMassFromWeight();
            activeFragment.needsMeshRebuild = false;
            activeFragment.needsColliderRebuild = false;

            if (activeFragment.body != null && !activeFragment.body.isKinematic)
            {
                activeFragment.body.linearVelocity = primaryTargetLinVel;
                activeFragment.body.angularVelocity = splitSourceAngVel;
                activeFragment.body.WakeUp();
            }

            bool spawned = false;
            for (int i = 0; i < stagedSplitPieces.Count; i++)
            {
                StagedSplitPiece staged = stagedSplitPieces[i];
                VoxelFragment piece = staged.fragment;
                if (piece == null || !piece.IsActiveFragment)
                    continue;

                piece.ApplyPose(staged.worldPivot, splitSourceRot);
                piece.ApplyMassFromWeight();
                piece.gameObject.SetActive(true);
                piece.body.detectCollisions = true;
                piece.body.isKinematic = false;
                piece.body.linearVelocity = staged.linVel;
                piece.body.angularVelocity = splitSourceAngVel;
                piece.body.WakeUp();
                piece.contactMaterial = splitBlock;
                spawned = true;
                totalSplitPieces++;
            }

            stagedSplitPieces.Clear();
            if (spawned)
                EmitFragmentEffect(new FragmentEffect(splitPoint, splitNormal, splitBlock, separated));
            activeFragment = null;
            phase = WorkPhase.Idle;
        }

        void SnapshotFragmentBlocksForRebuild(VoxelFragment target)
        {
            rebuildSnapshotDims = target.dims;
            rebuildSnapshotOriginLocal = target.gridOriginLocal;
            rebuildSnapshotGeneration = target.poolGeneration;
            rebuildSnapshotEditVersion = target.editVersion;
            int len = target.blocks.Length;
            rebuildBlocksSnapshot.ResizeUninitialized(len);
            if (len > 0)
                NativeArray<byte>.Copy(target.blocks.AsArray(), 0, rebuildBlocksSnapshot.AsArray(), 0, len);
        }

        void RequeueIfStillAlive(VoxelFragment frag)
        {
            if (frag != null && frag.IsActiveFragment)
            {
                frag.needsSplitCheck = true;
                frag.needsMeshRebuild = true;
                frag.needsColliderRebuild = true;
                EnqueueFragmentProcessing(frag);
            }
        }

        void ApplyMeshScratchToFragment(VoxelFragment fragment)
        {
            if (fragment.mesh == null)
                fragment.EnsureComponents(host.SharedMaterial);

            bool hasGeom = VoxelMeshUtility.UploadToMesh(
                fragment.mesh,
                vertsScratch,
                normalsScratch,
                trisScratch,
                uvsScratch,
                uvTilesScratch,
                colorsScratch);

            if (fragment.meshRenderer != null)
                fragment.meshRenderer.enabled = hasGeom;

            if (fragment.meshFilter != null)
                fragment.meshFilter.sharedMesh = hasGeom ? fragment.mesh : null;
        }

        void ApplyColliderBoxesToFragment(VoxelFragment fragment, Vector3 gridOriginLocal)
        {
            ReturnFragmentColliders(fragment);
            fragment.colliderRevision++;
            fragment.colliderEditVersion = fragment.editVersion;

            int count = boxesScratch.Length;
            for (int i = 0; i < count; i++)
            {
                FragmentBoxDesc desc = boxesScratch[i];
                BoxCollider box = AcquireBoxCollider(fragment.transform);
                Vector3 size = new Vector3(desc.size.x, desc.size.y, desc.size.z);
                box.size = size;
                box.center = gridOriginLocal + new Vector3(
                    desc.min.x + size.x * 0.5f,
                    desc.min.y + size.y * 0.5f,
                    desc.min.z + size.z * 0.5f);
                fragment.activeColliders.Add(box);
            }
        }

        NativeArray<BlockUVS> uvLookupNative;

        NativeArray<BlockUVS> EnsureUvLookup()
        {
            if (!uvLookupNative.IsCreated)
            {
                uvLookupNative = new NativeArray<BlockUVS>(256, Allocator.Persistent);
                for (int i = 0; i < 256; i++)
                    uvLookupNative[i] = BlockUVS.GetBlock((byte)i);
            }
            return uvLookupNative;
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            CompleteActiveJob();

            for (int i = activeFragments.Count - 1; i >= 0; i--)
            {
                VoxelFragment f = activeFragments[i];
                if (f == null)
                    continue;
                ReturnFragmentColliders(f);
                f.DisposeNativeResources();
                DestroyObjectSafe(f.gameObject);
            }
            activeFragments.Clear();

            while (fragmentPool.Count > 0)
            {
                VoxelFragment f = fragmentPool.Pop();
                if (f == null)
                    continue;
                f.DisposeNativeResources();
                DestroyObjectSafe(f.gameObject);
            }

            while (colliderPool.Count > 0)
            {
                BoxCollider box = colliderPool.Pop();
                if (box != null)
                    DestroyObjectSafe(box.gameObject);
            }

            if (poolContainer != null)
            {
                DestroyObjectSafe(poolContainer.gameObject);
                poolContainer = null;
            }

            dirtyFragmentQueue.Clear();
            dirtyFragmentSet.Clear();
            stagedSplitPieces.Clear();
            for (int i = 0; i < pendingPhysicsActivations.Count; i++)
                ReturnWatchedChunkList(pendingPhysicsActivations[i].watchedChunks);
            pendingPhysicsActivations.Clear();
            watchedChunkListPool.Clear();
            detachedChunkKeysScratch.Clear();
            pendingChunkRegistrations.Clear();

            volume.Dispose();
            if (pendingDestroyedSeeds.IsCreated) pendingDestroyedSeeds.Dispose();
            if (pendingSeedQueue.IsCreated) pendingSeedQueue.Dispose();
            if (pendingSeedEdits.IsCreated) pendingSeedEdits.Dispose();
            if (pendingVolumeEdits.IsCreated) pendingVolumeEdits.Dispose();
            if (pendingBlockRemovedEvents.IsCreated) pendingBlockRemovedEvents.Dispose();

            if (cellState.IsCreated) cellState.Dispose();
            if (heap.IsCreated) heap.Dispose();
            if (visitedSet.IsCreated) visitedSet.Dispose();
            if (visitedList.IsCreated) visitedList.Dispose();
            if (connectivityResult.IsCreated) connectivityResult.Dispose();

            if (detachStaging.IsCreated) detachStaging.Dispose();
            if (stagingGrid.IsCreated) stagingGrid.Dispose();
            if (extractResult.IsCreated) extractResult.Dispose();
            if (rebuildBlocksSnapshot.IsCreated) rebuildBlocksSnapshot.Dispose();

            if (fragPaddedScratch.IsCreated) fragPaddedScratch.Dispose();
            if (vertsScratch.IsCreated) vertsScratch.Dispose();
            if (normalsScratch.IsCreated) normalsScratch.Dispose();
            if (trisScratch.IsCreated) trisScratch.Dispose();
            if (uvsScratch.IsCreated) uvsScratch.Dispose();
            if (uvTilesScratch.IsCreated) uvTilesScratch.Dispose();
            if (colorsScratch.IsCreated) colorsScratch.Dispose();
            if (boxesScratch.IsCreated) boxesScratch.Dispose();

            if (splitLabelsScratch.IsCreated) splitLabelsScratch.Dispose();
            if (splitQueueScratch.IsCreated) splitQueueScratch.Dispose();
            if (splitComponentsScratch.IsCreated) splitComponentsScratch.Dispose();
            if (splitState.IsCreated) splitState.Dispose();

            if (splitSourceBlocks.IsCreated) splitSourceBlocks.Dispose();
            if (splitPieceGrid.IsCreated) splitPieceGrid.Dispose();
            if (primaryTargetGrid.IsCreated) primaryTargetGrid.Dispose();
            if (uvLookupNative.IsCreated) uvLookupNative.Dispose();
        }

        static void DestroyObjectSafe(UnityEngine.Object obj)
        {
            if (obj == null)
                return;

            if (Application.isPlaying)
                UnityEngine.Object.Destroy(obj);
            else
                UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
