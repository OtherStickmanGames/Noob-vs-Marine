using Legacy.Vehicles;
using Legacy.Voxel;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Resolves the physical surface under a character's feet across voxel chunks,
/// detached voxel fragments, hover vehicles, and standard scene colliders without GC allocations.
/// </summary>
public static class FootstepSurfaceDetector
{
    const int CharacterLayer = 8;
    const int IgnoreRaycastLayer = 2;
    const int DebrisLayer = 10;
    const float ProbeStartOffset = 0.45f;
    const float RayDistance = 1.30f;
    const float SphereDistance = 1.20f;

    static readonly RaycastHit[] HitBuffer = new RaycastHit[12];

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ClearBuffers()
    {
        System.Array.Clear(HitBuffer, 0, HitBuffer.Length);
    }

    public static Vector3 GetFootPosition(Transform actorRoot, CharacterController controller)
    {
        if (!actorRoot)
            return Vector3.zero;

        if (!controller)
            return actorRoot.position;

        float halfHeight = controller.height * 0.5f * Mathf.Abs(actorRoot.lossyScale.y);
        return actorRoot.TransformPoint(controller.center) - Vector3.up * halfHeight;
    }

    public static FootstepSurface Detect(
        Transform actorRoot,
        CharacterController controller,
        LayerMask groundLayers,
        out Vector3 contactPoint)
    {
        Vector3 footPos = GetFootPosition(actorRoot, controller);
        contactPoint = footPos;
        if (!actorRoot)
            return FootstepSurface.Stone;

        int probeMask = (groundLayers.value | (1 << VoxelFragment.FragmentLayer) | (1 << IgnoreRaycastLayer))
            & ~((1 << CharacterLayer) | (1 << DebrisLayer));
        if (probeMask == 0)
            probeMask = ~((1 << CharacterLayer) | (1 << DebrisLayer));

        Vector3 rayOrigin = footPos + Vector3.up * ProbeStartOffset;
        int hitCount = Physics.RaycastNonAlloc(
            rayOrigin,
            Vector3.down,
            HitBuffer,
            RayDistance,
            probeMask,
            QueryTriggerInteraction.Ignore);

        if (TryPickClosestHit(actorRoot, hitCount, out RaycastHit bestHit))
        {
            contactPoint = bestHit.point;
            return ResolveHitSurface(bestHit);
        }

        float castRadius = controller
            ? Mathf.Clamp(controller.radius * Mathf.Max(Mathf.Abs(actorRoot.lossyScale.x), Mathf.Abs(actorRoot.lossyScale.z)) * 0.72f, 0.12f, 0.35f)
            : 0.25f;

        Vector3 sphereOrigin = footPos + Vector3.up * (ProbeStartOffset + castRadius * 0.5f);
        hitCount = Physics.SphereCastNonAlloc(
            sphereOrigin,
            castRadius,
            Vector3.down,
            HitBuffer,
            SphereDistance,
            probeMask,
            QueryTriggerInteraction.Ignore);

        if (TryPickClosestHit(actorRoot, hitCount, out bestHit))
        {
            contactPoint = bestHit.point;
            return ResolveHitSurface(bestHit);
        }

        return FootstepSurface.Stone;
    }

    static bool TryPickClosestHit(Transform actorRoot, int hitCount, out RaycastHit closest)
    {
        closest = default;
        float bestDist = float.PositiveInfinity;
        bool found = false;

        int count = Mathf.Min(hitCount, HitBuffer.Length);
        for (int i = 0; i < count; i++)
        {
            RaycastHit candidate = HitBuffer[i];
            Collider col = candidate.collider;
            if (!col || col.transform.IsChildOf(actorRoot))
                continue;

            if (DroppedWeapon.IsDroppedWeaponCollider(col))
                continue;

            if (candidate.distance < bestDist)
            {
                bestDist = candidate.distance;
                closest = candidate;
                found = true;
            }
        }

        return found;
    }

    static FootstepSurface ResolveHitSurface(in RaycastHit hit)
    {
        Collider col = hit.collider;
        if (!col)
            return FootstepSurface.Stone;

        if (col.GetComponentInParent<SkatVoxels>() != null)
            return FootstepSurface.Metal;

        var fragment = col.GetComponentInParent<VoxelFragment>();
        if (fragment != null)
        {
            byte fragBlock = fragment.SampleBlockAtHit(hit.point, hit.normal);
            if (fragBlock != 0)
                return FootstepSettings.SurfaceForBlock(fragBlock);
        }

        var directChunk = col.GetComponent<Chunck>();
        if (directChunk != null || WorldGeneratorInit.Inst != null)
        {
            if (TrySampleChunkHit(hit, directChunk, out byte blockId))
                return FootstepSettings.SurfaceForBlock(blockId);
        }

        return FootstepSurface.Stone;
    }

    static bool TrySampleChunkHit(in RaycastHit hit, Chunck hintChunk, out byte blockId)
    {
        Vector3 normal = hit.normal.sqrMagnitude > 1e-6f ? hit.normal : Vector3.up;

        if (TrySampleBlockAtWorldPoint(hit.point - normal * 0.15f, hintChunk, out blockId))
            return true;

        if (TrySampleBlockAtWorldPoint(hit.point - normal * 0.42f, hintChunk, out blockId))
            return true;

        if (TrySampleBlockAtWorldPoint(hit.point + Vector3.down * 0.25f, hintChunk, out blockId))
            return true;

        blockId = 0;
        return false;
    }

    // Matches GenerateChunkMeshJob's +1 X storage offset: block (bx, by, bz) spans [bx-1, bx] x [by, by+1] x [bz, bz+1].
    public static bool TrySampleBlockAtWorldPoint(Vector3 worldPoint, Chunck hintChunk, out byte blockId)
    {
        blockId = 0;
        int bx = Mathf.FloorToInt(worldPoint.x) + 1;
        int by = Mathf.FloorToInt(worldPoint.y);
        int bz = Mathf.FloorToInt(worldPoint.z);

        var world = WorldGeneratorInit.Inst;
        if (world != null && world.size > 0)
        {
            int size = world.size;
            int cx = VoxelChunkVolume.FloorDiv(bx, size);
            int cy = VoxelChunkVolume.FloorDiv(by, size);
            int cz = VoxelChunkVolume.FloorDiv(bz, size);
            if (world.TryGetChunk(new int3(cx, cy, cz), out Chunck chunk) && chunk != null && chunk.blocks.IsCreated)
            {
                blockId = chunk.GetBlock(bx - cx * size, by - cy * size, bz - cz * size);
                return blockId != 0;
            }
        }

        if (hintChunk != null && hintChunk.blocks.IsCreated && hintChunk.size > 0)
        {
            int size = hintChunk.size;
            int lx = bx - (hintChunk.key.x * size);
            int ly = by - (hintChunk.key.y * size);
            int lz = bz - (hintChunk.key.z * size);
            blockId = hintChunk.GetBlock(lx, ly, lz);
            return blockId != 0;
        }

        return false;
    }
}
