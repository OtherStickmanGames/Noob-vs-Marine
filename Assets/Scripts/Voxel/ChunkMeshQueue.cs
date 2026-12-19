using System;
using System.Collections;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Voxel
{
    /// <summary>
    /// Deduplicated chunk mesh rebuild queue driven by FrameBudget.
    /// Avoids duplicate rebuilds within the same frame, reuses existing Mesh instances,
    /// and schedules off-thread Physics.BakeMesh on multi-threaded platforms.
    /// </summary>
    public sealed class ChunkMeshQueue : IDisposable
    {
        public interface IOwner
        {
            bool TryGetChunk(int3 key, out Chunck chunk);
            bool BuildAndUploadChunkMesh(Chunck chunk, out Mesh builtMesh, out bool hasGeometry);
        }

        readonly IOwner owner;
        NativeList<int3> meshQueue;
        NativeHashSet<int3> meshQueued;

        IEnumerator meshRoutine;
        int3 activeRoutineKey;
        bool hasActiveBake;
        JobHandle activeBakeHandle;

        static readonly ProfilerMarker StartMeshMarker = new ProfilerMarker("ChunkMeshQueue.StartMesh");
        static readonly ProfilerMarker ApplyMeshMarker = new ProfilerMarker("ChunkMeshQueue.ApplyMesh");

        public ChunkMeshQueue(IOwner owner)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            meshQueue = new NativeList<int3>(64, Allocator.Persistent);
            meshQueued = new NativeHashSet<int3>(64, Allocator.Persistent);
        }

        public bool HasPendingWork =>
            (meshQueue.IsCreated && meshQueue.Length > 0) || meshRoutine != null;

        public bool IsChunkPending(int3 key)
        {
            if (meshQueued.IsCreated && meshQueued.Contains(key))
                return true;

            return meshRoutine != null && activeRoutineKey.Equals(key);
        }

        public void CompletePendingJobs()
        {
            if (hasActiveBake)
            {
                activeBakeHandle.Complete();
                hasActiveBake = false;
            }
        }

        public void Dispose()
        {
            CompletePendingJobs();
            meshRoutine = null;

            if (meshQueue.IsCreated)
                meshQueue.Dispose();

            if (meshQueued.IsCreated)
                meshQueued.Dispose();
        }

        public void QueueMesh(int3 key)
        {
            if (!meshQueue.IsCreated)
                return;

            if (meshQueued.Add(key))
                meshQueue.Add(key);
        }

        /// <summary>
        /// Queues the modified chunk plus any neighbor (up to corner diagonals) that share a face or AO corner.
        /// </summary>
        public void QueueBlockEdit(int3 chunkKey, int localX, int localY, int localZ, int chunkSize)
        {
            int dxMin = localX == 0 ? -1 : 0;
            int dxMax = localX == chunkSize - 1 ? 1 : 0;
            int dyMin = localY == 0 ? -1 : 0;
            int dyMax = localY == chunkSize - 1 ? 1 : 0;
            int dzMin = localZ == 0 ? -1 : 0;
            int dzMax = localZ == chunkSize - 1 ? 1 : 0;

            for (int ox = dxMin; ox <= dxMax; ox++)
            {
                for (int oy = dyMin; oy <= dyMax; oy++)
                {
                    for (int oz = dzMin; oz <= dzMax; oz++)
                        QueueMesh(new int3(chunkKey.x + ox, chunkKey.y + oy, chunkKey.z + oz));
                }
            }
        }

        public void ClearQueue()
        {
            CompletePendingJobs();
            meshRoutine = null;
            if (meshQueue.IsCreated)
                meshQueue.Clear();
            if (meshQueued.IsCreated)
                meshQueued.Clear();
        }

        public bool MeshPack()
        {
            if (meshRoutine == null && !StartNextMesh())
                return false;

            return FrameBudget.RoutinePack(ref meshRoutine);
        }

        /// <summary>
        /// Immediately processes one chunk outside FrameBudget (for callers expecting immediate collider state).
        /// Drops any redundant queued/active async work for that chunk to avoid duplicate rebuilds or races.
        /// </summary>
        public void FlushImmediate(Chunck chunk)
        {
            if (chunk == null)
                return;

            var key = new int3(chunk.key.x, chunk.key.y, chunk.key.z);
            RemoveQueuedKey(key);

            if (meshRoutine != null && activeRoutineKey.Equals(key))
            {
                CompletePendingJobs();
                meshRoutine = null;
            }
            else
            {
                CompletePendingJobs();
            }

            if (!owner.BuildAndUploadChunkMesh(chunk, out Mesh builtMesh, out bool hasGeometry))
                return;

            ApplyColliderImmediate(chunk, builtMesh, hasGeometry);
        }

        void RemoveQueuedKey(int3 key)
        {
            if (!meshQueued.IsCreated || !meshQueued.Remove(key))
                return;

            for (int i = meshQueue.Length - 1; i >= 0; i--)
            {
                if (meshQueue[i].Equals(key))
                {
                    meshQueue.RemoveAt(i);
                    break;
                }
            }
        }

        bool StartNextMesh()
        {
            if (!meshQueue.IsCreated || meshQueue.Length == 0)
                return false;

            using var marker = StartMeshMarker.Auto();

            while (meshQueue.Length > 0)
            {
                int3 key = meshQueue[0];
                meshQueue.RemoveAt(0);
                meshQueued.Remove(key);

                if (!owner.TryGetChunk(key, out Chunck chunk) || chunk == null)
                    continue;

                activeRoutineKey = key;
                meshRoutine = BuildAndBakeRoutine(chunk, key);
                return true;
            }

            return false;
        }

        IEnumerator BuildAndBakeRoutine(Chunck chunk, int3 key)
        {
            Mesh builtMesh = null;
            bool hasGeometry = false;

            if (!owner.BuildAndUploadChunkMesh(chunk, out builtMesh, out hasGeometry))
                yield break;

            if (hasGeometry && builtMesh != null)
            {
                var bakeJob = new BakeColliderMeshJob
                {
#if UNITY_6000_5_OR_NEWER
                    meshInstanceId = builtMesh.GetEntityId()
#else
                    meshInstanceId = builtMesh.GetInstanceID()
#endif
                };

#if UNITY_WEBGL && !UNITY_EDITOR
                bakeJob.Run();
#else
                activeBakeHandle = bakeJob.Schedule();
                hasActiveBake = true;

                while (!activeBakeHandle.IsCompleted)
                    yield return FrameBudget.Waiting;

                activeBakeHandle.Complete();
                hasActiveBake = false;
#endif
            }

            if (chunk == null)
                yield break;

            // Skip stale mesh if chunk was destroyed or removed while collider baked.
            if (!owner.TryGetChunk(key, out Chunck current) || current != chunk)
                yield break;

            ApplyMeshMarker.Begin();
            ApplyColliderState(chunk, builtMesh, hasGeometry);
            ApplyMeshMarker.End();
        }

        static void ApplyColliderImmediate(Chunck chunk, Mesh builtMesh, bool hasGeometry)
        {
            if (hasGeometry && builtMesh != null)
            {
#if UNITY_6000_5_OR_NEWER
                Physics.BakeMesh(builtMesh.GetEntityId(), false);
#else
                Physics.BakeMesh(builtMesh.GetInstanceID(), false);
#endif
            }
            ApplyColliderState(chunk, builtMesh, hasGeometry);
        }

        static void ApplyColliderState(Chunck chunk, Mesh builtMesh, bool hasGeometry)
        {
            if (chunk.renderer != null)
                chunk.renderer.enabled = hasGeometry;

            if (chunk.meshFilter != null)
                chunk.meshFilter.sharedMesh = hasGeometry ? builtMesh : null;

            if (chunk.collider != null)
            {
                // Clearing sharedMesh forces PhysX/MeshCollider to bind the newly baked mesh cleanly.
                chunk.collider.sharedMesh = null;
                if (hasGeometry && builtMesh != null)
                    chunk.collider.sharedMesh = builtMesh;
            }
        }
    }
}
