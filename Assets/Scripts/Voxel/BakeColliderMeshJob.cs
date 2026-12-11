using Unity.Jobs;
using UnityEngine;

namespace Legacy.Voxel
{
    /// <summary>
    /// Pre-bakes a concave MeshCollider acceleration structure off the main thread.
    /// Note: Physics.BakeMesh is not Burst-compilable, so this job runs under standard C# Jobs.
    /// </summary>
    public struct BakeColliderMeshJob : IJob
    {
#if UNITY_6000_5_OR_NEWER
        public EntityId meshInstanceId;
#else
        public int meshInstanceId;
#endif

        public void Execute()
        {
            Physics.BakeMesh(meshInstanceId, false);
        }
    }
}
