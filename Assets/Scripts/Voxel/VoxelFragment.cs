using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Legacy.Voxel
{
    public readonly struct FragmentEffect
    {
        public readonly Vector3 point, normal;
        public readonly byte block;
        public readonly int blocks;
        public readonly float impactSpeed;
        public const int TinyLimit = 2;
        public bool Tiny => blocks <= TinyLimit;

        public FragmentEffect(Vector3 point, Vector3 normal, byte block, int blocks, float impactSpeed = 0)
        {
            this.point = point;
            this.normal = normal;
            this.block = block;
            this.blocks = blocks;
            this.impactSpeed = impactSpeed;
        }
    }

    // Snapshot the hit before the pooled projectile is reused and connectivity jobs finish.
    public readonly struct VoxelProjectileHit
    {
        public readonly Vector3 point;
        public readonly Vector3 direction;
        public readonly float scale;

        public VoxelProjectileHit(Vector3 point, Vector3 direction, float speed, int damage, bool heavy)
        {
            this.point = point;
            this.direction = direction.sqrMagnitude < 1e-6f ? Vector3.zero : direction.normalized;
            float speedFactor = Mathf.Clamp(speed / 100f, 0.5f, 3.0f);
            float damageFactor = Mathf.Clamp(damage / 10f, 0.5f, 4.0f);
            scale = Mathf.Lerp(1f, speedFactor, 0.45f)
                * Mathf.Lerp(1f, damageFactor, 0.35f)
                * (heavy ? 1.65f : 1f);
        }
    }

    /// <summary>
    /// Pooled dynamic physics object representing a detached voxel island (tree canopy, bridge span, tower shard, etc.).
    /// Preserves full voxel data in a reusable NativeList so projectiles and explosions continue carving blocks
    /// and splitting the fragment into smaller physical pieces.
    /// </summary>
    public sealed class VoxelFragment : MonoBehaviour
    {
        public const int FallbackFragmentLayer = 11;
        public const float MassPerWeightUnit = 0.5f;
        public const float MinMass = 0.35f;
        public const float MaxMass = 600f;
        public const float DefaultShotImpulse = 10f;
        public const float DefaultExplosionImpulse = 65f;
        public const float DefaultMaxLinearSpeed = 24f;
        public const float DefaultMaxAngularSpeed = 16f;
        public const float MaxDeltaSpeedPerShot = 14f;
        public const float MaxDeltaSpeedPerBlast = 18f;

        static int cachedFragmentLayer = -1;

        public static int FragmentLayer
        {
            get
            {
                if (cachedFragmentLayer < 0)
                {
                    int layer = LayerMask.NameToLayer("Fragments");
                    cachedFragmentLayer = layer >= 0 ? layer : FallbackFragmentLayer;
                }
                return cachedFragmentLayer;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStaticLayerCache()
        {
            cachedFragmentLayer = -1;
        }

        [HideInInspector] public MeshFilter meshFilter;
        [HideInInspector] public MeshRenderer meshRenderer;
        [HideInInspector] public Rigidbody body;

        internal VoxelStructuralIntegritySystem owner;
        internal NativeList<byte> blocks;
        internal Mesh mesh;
        internal int3 dims;
        internal Vector3 gridOriginLocal;
        internal int solidCount;
        internal float totalWeight;
        internal int poolGeneration;
        internal int poolSlot, colliderRevision, colliderEditVersion;
        internal int editVersion;
        internal bool isActive;
        internal bool queuedForProcessing;
        internal bool needsSplitCheck;
        internal bool needsMeshRebuild;
        internal bool needsColliderRebuild;
        internal float spawnTime;
        internal float expiresAt;
        internal Vector3 cutLocal, cutNormalLocal;
        internal byte cutBlock, contactMaterial;
        bool landed;

        internal readonly List<BoxCollider> activeColliders = new List<BoxCollider>(8);

        public int SolidCount => solidCount;
        public int3 Dimensions => dims;
        public Vector3 GridOriginLocal => gridOriginLocal;
        public bool IsActiveFragment => isActive && solidCount > 0;
        public int PoolGeneration => poolGeneration;
        public int EditVersion => editVersion;
        public int ActiveColliderCount => activeColliders.Count;
        public Mesh SharedMesh => mesh;

        public void EnsureComponents(Material sharedMaterial)
        {
            if (meshFilter == null)
            {
                meshFilter = GetComponent<MeshFilter>();
                if (meshFilter == null)
                    meshFilter = gameObject.AddComponent<MeshFilter>();
            }

            if (meshRenderer == null)
            {
                meshRenderer = GetComponent<MeshRenderer>();
                if (meshRenderer == null)
                    meshRenderer = gameObject.AddComponent<MeshRenderer>();
            }

            if (sharedMaterial != null)
                meshRenderer.sharedMaterial = sharedMaterial;

            if (body == null)
            {
                body = GetComponent<Rigidbody>();
                if (body == null)
                    body = gameObject.AddComponent<Rigidbody>();
            }

            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            body.maxDepenetrationVelocity = 3f;
            body.sleepThreshold = 0.01f;

            gameObject.layer = FragmentLayer;

            if (mesh == null)
            {
                mesh = new Mesh { name = "VoxelFragmentMesh" };
                mesh.MarkDynamic();
            }

            meshFilter.sharedMesh = mesh;

            if (!blocks.IsCreated)
                blocks = new NativeList<byte>(64, Allocator.Persistent);
        }

        public void ApplyPose(Vector3 worldPosition, Quaternion worldRotation)
        {
            transform.SetPositionAndRotation(worldPosition, worldRotation);
            if (body != null)
            {
                body.position = worldPosition;
                body.rotation = worldRotation;
            }
        }

        public void ApplyMassFromWeight()
        {
            if (body == null)
                return;

            body.mass = ComputeTargetMass();
            body.centerOfMass = Vector3.zero;
            body.ResetInertiaTensor();
        }

        public float ComputeTargetMass()
        {
            return Mathf.Clamp(totalWeight * MassPerWeightUnit, MinMass, MaxMass);
        }

        /// <summary>
        /// Applies directional momentum and off-center torque from a projectile hit,
        /// scaled inversely by this fragment's physical mass.
        /// </summary>
        public bool ApplyProjectileImpulse(
            Vector3 worldHitPoint,
            Vector3 shotDirection,
            float shotSpeed,
            int shotDamage,
            bool isHeavyShot,
            float baseImpulse = DefaultShotImpulse,
            float maxLinearSpeed = DefaultMaxLinearSpeed,
            float maxAngularSpeed = DefaultMaxAngularSpeed)
        {
            var hit = new VoxelProjectileHit(worldHitPoint, shotDirection, shotSpeed, shotDamage, isHeavyShot);
            return ApplyProjectileImpulse(hit, baseImpulse, maxLinearSpeed, maxAngularSpeed, addLift: true);
        }

        internal bool ApplyProjectileImpulse(in VoxelProjectileHit hit, float baseImpulse,
            float maxLinearSpeed, float maxAngularSpeed, bool addLift)
        {
            if (!IsActiveFragment || body == null || body.isKinematic || baseImpulse <= 0f || hit.direction == Vector3.zero)
                return false;

            float mass = ComputeTargetMass();
            if (!Mathf.Approximately(body.mass, mass))
                body.mass = mass;

            // Only existing debris needs help overcoming ground friction. Detach along the actual shot.
            Vector3 dir = addLift ? (hit.direction + Vector3.up * 0.12f).normalized : hit.direction;
            float cappedImpulse = Mathf.Min(baseImpulse * hit.scale, MaxDeltaSpeedPerShot * mass);
            ApplyClampedImpulseAtPosition(dir * cappedImpulse, hit.point, maxLinearSpeed, maxAngularSpeed);
            return true;
        }

        /// <summary>
        /// Applies radial blast momentum and torque from an explosion based on distance falloff and fragment mass.
        /// </summary>
        public bool ApplyExplosionImpulse(
            Vector3 blastOrigin,
            float blastRadius,
            float baseBlastImpulse = DefaultExplosionImpulse,
            float maxLinearSpeed = DefaultMaxLinearSpeed,
            float maxAngularSpeed = DefaultMaxAngularSpeed)
        {
            if (!IsActiveFragment || body == null || body.isKinematic || baseBlastImpulse <= 0f)
                return false;

            float effectiveRadius = Mathf.Max(2f, blastRadius * 2.4f);
            Bounds bounds = ComputeWorldBounds();
            Vector3 closest = bounds.ClosestPoint(blastOrigin);
            float dist = Vector3.Distance(blastOrigin, closest);
            if (dist >= effectiveRadius)
                return false;

            float mass = ComputeTargetMass();
            if (!Mathf.Approximately(body.mass, mass))
                body.mass = mass;

            float t = Mathf.Clamp01(1f - (dist / effectiveRadius));
            float falloff = Mathf.Clamp(t * t, 0.1f, 1f);
            float radiusScale = Mathf.Clamp(blastRadius / 5f, 0.35f, 2.0f);

            Vector3 delta = bounds.center - blastOrigin;
            Vector3 dir = delta.sqrMagnitude > 0.0001f ? delta.normalized : Vector3.up;
            dir.y = Mathf.Max(0.25f, dir.y + (0.35f * falloff));
            dir.Normalize();

            float rawImpulse = baseBlastImpulse * radiusScale * falloff;
            float cappedImpulse = Mathf.Min(rawImpulse, MaxDeltaSpeedPerBlast * mass);
            ApplyClampedImpulseAtPosition(dir * cappedImpulse, closest, maxLinearSpeed, maxAngularSpeed);
            return true;
        }

        void ApplyClampedImpulseAtPosition(Vector3 impulse, Vector3 worldPoint, float maxLinearSpeed, float maxAngularSpeed)
        {
            float mass = Mathf.Max(MinMass, body.mass);
            Vector3 comWorld = transform.position + (transform.rotation * body.centerOfMass);
            Vector3 lever = worldPoint - comWorld;

            Vector3 deltaLinear = impulse / mass;
            Vector3 nextLinear = body.linearVelocity + deltaLinear;
            if (maxLinearSpeed > 0f && nextLinear.sqrMagnitude > maxLinearSpeed * maxLinearSpeed)
                nextLinear = nextLinear.normalized * maxLinearSpeed;

            // Compute analytical inertia fallback if PhysX has not yet built the compound tensor for newly attached boxes.
            Quaternion inertiaRot = transform.rotation * body.inertiaTensorRotation;
            Vector3 inertia = body.inertiaTensor;
            if (inertia.x <= 1e-4f || inertia.y <= 1e-4f || inertia.z <= 1e-4f)
            {
                float w = Mathf.Max(1f, dims.x);
                float h = Mathf.Max(1f, dims.y);
                float d = Mathf.Max(1f, dims.z);
                inertia = new Vector3(
                    mass * ((h * h) + (d * d)) / 12f,
                    mass * ((w * w) + (d * d)) / 12f,
                    mass * ((w * w) + (h * h)) / 12f);
                inertiaRot = transform.rotation;
            }

            Vector3 worldTorque = Vector3.Cross(lever, impulse);
            Vector3 localTorque = Quaternion.Inverse(inertiaRot) * worldTorque;
            Vector3 localDeltaOmega = new Vector3(
                localTorque.x / Mathf.Max(1e-3f, inertia.x),
                localTorque.y / Mathf.Max(1e-3f, inertia.y),
                localTorque.z / Mathf.Max(1e-3f, inertia.z));
            Vector3 deltaAngular = inertiaRot * localDeltaOmega;

            Vector3 nextAngular = body.angularVelocity + deltaAngular;
            if (maxAngularSpeed > 0f && nextAngular.sqrMagnitude > maxAngularSpeed * maxAngularSpeed)
                nextAngular = nextAngular.normalized * maxAngularSpeed;

            body.WakeUp();
            body.linearVelocity = nextLinear;
            body.angularVelocity = nextAngular;
        }

        public void SetGridFromBuffer(
            int3 newDims,
            Vector3 newGridOriginLocal,
            int newSolidCount,
            float newTotalWeight,
            NativeArray<byte> sourceGrid,
            int length)
        {
            if (!blocks.IsCreated)
                blocks = new NativeList<byte>(Mathf.Max(64, length), Allocator.Persistent);

            blocks.ResizeUninitialized(length);
            if (length > 0)
                NativeArray<byte>.Copy(sourceGrid, 0, blocks.AsArray(), 0, length);

            dims = newDims;
            gridOriginLocal = newGridOriginLocal;
            solidCount = newSolidCount;
            totalWeight = newTotalWeight;
        }

        public byte GetLocalBlock(int lx, int ly, int lz)
        {
            if (!blocks.IsCreated || lx < 0 || lx >= dims.x || ly < 0 || ly >= dims.y || lz < 0 || lz >= dims.z)
                return 0;

            return blocks[(lx * dims.y * dims.z) + (lz * dims.y) + ly];
        }

        public bool SetLocalBlock(int lx, int ly, int lz, byte id)
        {
            if (!blocks.IsCreated || lx < 0 || lx >= dims.x || ly < 0 || ly >= dims.y || lz < 0 || lz >= dims.z)
                return false;

            int idx = (lx * dims.y * dims.z) + (lz * dims.y) + ly;
            byte oldId = blocks[idx];
            if (oldId == id)
                return false;

            blocks[idx] = id;
            if (oldId != 0)
            {
                solidCount--;
                totalWeight -= VoxelMaterialWeight.GetDensity(oldId);
            }
            if (id != 0)
            {
                solidCount++;
                totalWeight += VoxelMaterialWeight.GetDensity(id);
            }

            if (totalWeight < 0f)
                totalWeight = 0f;

            return true;
        }

        /// <summary>
        /// Computes a tight world-space bounding box enclosing the rotated local voxel volume with zero allocations.
        /// </summary>
        public Bounds ComputeWorldBounds()
        {
            Vector3 localSize = new Vector3(dims.x, dims.y, dims.z);
            Vector3 localHalf = localSize * 0.5f;
            Vector3 localCenter = gridOriginLocal + localHalf;

            Vector3 worldCenter = transform.TransformPoint(localCenter);
            Vector3 right = transform.right;
            Vector3 up = transform.up;
            Vector3 forward = transform.forward;

            Vector3 worldExtents = new Vector3(
                Mathf.Abs(right.x) * localHalf.x + Mathf.Abs(up.x) * localHalf.y + Mathf.Abs(forward.x) * localHalf.z,
                Mathf.Abs(right.y) * localHalf.x + Mathf.Abs(up.y) * localHalf.y + Mathf.Abs(forward.y) * localHalf.z,
                Mathf.Abs(right.z) * localHalf.x + Mathf.Abs(up.z) * localHalf.y + Mathf.Abs(forward.z) * localHalf.z);

            return new Bounds(worldCenter, worldExtents * 2f);
        }

        public Vector3 LocalVoxelCenterToWorld(int lx, int ly, int lz)
        {
            Vector3 local = gridOriginLocal + new Vector3(lx + 0.5f, ly + 0.5f, lz + 0.5f);
            return transform.TransformPoint(local);
        }

        /// <summary>
        /// Handles a direct projectile hit on this fragment: identifies the struck voxel ID (even under coarse collider fallback),
        /// carves a sphere around it, and queues re-meshing, collider rebuild, and connected-component splitting.
        /// </summary>
        public byte DestroySphereAtHit(
            Vector3 worldHitPoint,
            Vector3 worldHitNormal,
            int radius,
            List<DestructedBlockData> destroyedBlocks = null)
        {
            if (!isActive || solidCount <= 0 || !blocks.IsCreated)
                return 0;

            Vector3 localNormal = transform.InverseTransformDirection(worldHitNormal);
            if (localNormal.sqrMagnitude > 1e-6f)
                localNormal.Normalize();
            else
                localNormal = Vector3.up;

            Vector3 localHitPoint = transform.InverseTransformPoint(worldHitPoint);
            Vector3 localCenter = localHitPoint - (localNormal * 0.5f);
            byte hitId = FindNearestSolidAtHit(localHitPoint, localNormal, Mathf.Max(1, radius), out int3 hitCell);

            Vector3 worldCenter = transform.TransformPoint(localCenter);
            int removed = DestroySphereWorld(worldCenter, Mathf.Max(0, radius), destroyedBlocks, notifySystem: true);

            // Guarantee even a zero-radius hit removes the exact struck voxel.
            if (removed == 0 && radius <= 0 && hitId != 0 && SetLocalBlock(hitCell.x, hitCell.y, hitCell.z, 0))
            {
                if (destroyedBlocks != null)
                {
                    destroyedBlocks.Add(new DestructedBlockData
                    {
                        ID = hitId,
                        pos = LocalVoxelCenterToWorld(hitCell.x, hitCell.y, hitCell.z) + new Vector3(0.5f, -0.5f, -0.5f)
                    });
                }
                OnVoxelsModified(notifySystem: true);
                removed = 1;
            }

            if (removed > 0 && hitId != 0 && IsActiveFragment)
            {
                cutLocal = localHitPoint;
                cutNormalLocal = localNormal;
                cutBlock = hitId;
            }
            return hitId;
        }

        /// <summary>
        /// Returns the voxel block ID at or nearest to a world-space surface contact on this fragment.
        /// </summary>
        public byte SampleBlockAtHit(Vector3 worldHitPoint, Vector3 worldHitNormal)
        {
            if (!isActive || solidCount <= 0 || !blocks.IsCreated)
                return 0;

            Vector3 localNormal = transform.InverseTransformDirection(worldHitNormal);
            if (localNormal.sqrMagnitude > 1e-6f)
                localNormal.Normalize();
            else
                localNormal = Vector3.up;

            Vector3 localHitPoint = transform.InverseTransformPoint(worldHitPoint);
            return FindNearestSolidAtHit(localHitPoint, localNormal, 2, out _);
        }

        byte FindNearestSolidAtHit(Vector3 localHitPoint, Vector3 localNormal, int searchRadius, out int3 bestCell)
        {
            bestCell = int3.zero;
            Vector3 p = (localHitPoint - (localNormal * 0.5f)) - gridOriginLocal;
            int bx = Mathf.FloorToInt(p.x);
            int by = Mathf.FloorToInt(p.y);
            int bz = Mathf.FloorToInt(p.z);
            byte direct = GetLocalBlock(bx, by, bz);
            if (direct != 0)
            {
                bestCell = new int3(bx, by, bz);
                return direct;
            }

            // Step slightly deeper along the impact normal in case hit fell on a voxel edge.
            p = (localHitPoint - (localNormal * 0.08f)) - gridOriginLocal;
            int dx = Mathf.FloorToInt(p.x);
            int dy = Mathf.FloorToInt(p.y);
            int dz = Mathf.FloorToInt(p.z);
            direct = GetLocalBlock(dx, dy, dz);
            if (direct != 0)
            {
                bestCell = new int3(dx, dy, dz);
                return direct;
            }

            // Coarse collider fallback: locate nearest solid voxel within the impact radius.
            int r = Mathf.Clamp(searchRadius, 2, 6);
            int x0 = Mathf.Max(0, bx - r);
            int x1 = Mathf.Min(dims.x - 1, bx + r);
            int y0 = Mathf.Max(0, by - r);
            int y1 = Mathf.Min(dims.y - 1, by + r);
            int z0 = Mathf.Max(0, bz - r);
            int z1 = Mathf.Min(dims.z - 1, bz + r);

            float bestDistSq = float.MaxValue;
            byte bestId = 0;
            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    for (int y = y0; y <= y1; y++)
                    {
                        byte id = GetLocalBlock(x, y, z);
                        if (id == 0)
                            continue;

                        Vector3 diff = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) - p;
                        float dSq = diff.sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestId = id;
                            bestCell = new int3(x, y, z);
                        }
                    }
                }
            }

            return bestId;
        }

        /// <summary>
        /// Carves all fragment voxels whose centers lie inside the given world-space sphere.
        /// </summary>
        public int DestroySphereWorld(
            Vector3 worldCenter,
            int radius,
            List<DestructedBlockData> destroyedBlocks = null,
            bool notifySystem = true)
        {
            if (!isActive || solidCount <= 0 || !blocks.IsCreated || radius < 0)
                return 0;

            float effectiveRadius = radius + 0.5f;
            Bounds bounds = ComputeWorldBounds();
            bounds.Expand(effectiveRadius * 2f);
            if (!bounds.Contains(worldCenter))
                return 0;

            Vector3 localCenterFromOrigin = transform.InverseTransformPoint(worldCenter) - gridOriginLocal;
            float rSq = effectiveRadius * effectiveRadius;

            int x0 = Mathf.Max(0, Mathf.FloorToInt(localCenterFromOrigin.x - effectiveRadius));
            int x1 = Mathf.Min(dims.x - 1, Mathf.CeilToInt(localCenterFromOrigin.x + effectiveRadius));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(localCenterFromOrigin.y - effectiveRadius));
            int y1 = Mathf.Min(dims.y - 1, Mathf.CeilToInt(localCenterFromOrigin.y + effectiveRadius));
            int z0 = Mathf.Max(0, Mathf.FloorToInt(localCenterFromOrigin.z - effectiveRadius));
            int z1 = Mathf.Min(dims.z - 1, Mathf.CeilToInt(localCenterFromOrigin.z + effectiveRadius));

            int removed = 0;
            int strideX = dims.y * dims.z;
            for (int x = x0; x <= x1; x++)
            {
                float dx = (x + 0.5f) - localCenterFromOrigin.x;
                float dxSq = dx * dx;
                if (dxSq > rSq)
                    continue;

                int xOff = x * strideX;
                for (int z = z0; z <= z1; z++)
                {
                    float dz = (z + 0.5f) - localCenterFromOrigin.z;
                    float dxzSq = dxSq + (dz * dz);
                    if (dxzSq > rSq)
                        continue;

                    int xzOff = xOff + (z * dims.y);
                    for (int y = y0; y <= y1; y++)
                    {
                        float dy = (y + 0.5f) - localCenterFromOrigin.y;
                        if (dxzSq + (dy * dy) > rSq)
                            continue;

                        int idx = xzOff + y;
                        byte id = blocks[idx];
                        if (id == 0)
                            continue;

                        if (removed == 0) RememberCut(x, y, z, id);
                        blocks[idx] = 0;
                        solidCount--;
                        totalWeight -= VoxelMaterialWeight.GetDensity(id);
                        removed++;

                        if (destroyedBlocks != null)
                        {
                            Vector3 worldVoxelCenter = LocalVoxelCenterToWorld(x, y, z);
                            // Match WorldGeneratorInit/ShotFeedback storage convention (+0.5, -0.5, -0.5).
                            destroyedBlocks.Add(new DestructedBlockData
                            {
                                ID = id,
                                pos = worldVoxelCenter + new Vector3(0.5f, -0.5f, -0.5f)
                            });
                        }
                    }
                }
            }

            if (totalWeight < 0f)
                totalWeight = 0f;

            if (removed > 0)
                OnVoxelsModified(notifySystem);

            return removed;
        }

        /// <summary>
        /// Carves all fragment voxels whose centers lie inside the given vertical world-space cylinder.
        /// </summary>
        public int DestroyCylinderWorld(
            Vector3 worldCenter,
            int radius,
            int height,
            List<DestructedBlockData> destroyedBlocks = null,
            bool notifySystem = true)
        {
            if (!isActive || solidCount <= 0 || !blocks.IsCreated || radius < 0 || height < 0)
                return 0;

            float effR = radius + 0.5f;
            float effH = height + 0.5f;
            Bounds bounds = ComputeWorldBounds();
            Vector3 expand = new Vector3(effR * 2f, effH * 2f, effR * 2f);
            bounds.Expand(expand);
            if (!bounds.Contains(worldCenter))
                return 0;

            float maxExtent = Mathf.Sqrt((effR * effR) + (effH * effH));
            Vector3 localCenterFromOrigin = transform.InverseTransformPoint(worldCenter) - gridOriginLocal;
            float rSq = effR * effR;

            int x0 = Mathf.Max(0, Mathf.FloorToInt(localCenterFromOrigin.x - maxExtent));
            int x1 = Mathf.Min(dims.x - 1, Mathf.CeilToInt(localCenterFromOrigin.x + maxExtent));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(localCenterFromOrigin.y - maxExtent));
            int y1 = Mathf.Min(dims.y - 1, Mathf.CeilToInt(localCenterFromOrigin.y + maxExtent));
            int z0 = Mathf.Max(0, Mathf.FloorToInt(localCenterFromOrigin.z - maxExtent));
            int z1 = Mathf.Min(dims.z - 1, Mathf.CeilToInt(localCenterFromOrigin.z + maxExtent));

            int removed = 0;
            int strideX = dims.y * dims.z;
            for (int x = x0; x <= x1; x++)
            {
                int xOff = x * strideX;
                for (int z = z0; z <= z1; z++)
                {
                    int xzOff = xOff + (z * dims.y);
                    for (int y = y0; y <= y1; y++)
                    {
                        int idx = xzOff + y;
                        byte id = blocks[idx];
                        if (id == 0)
                            continue;

                        Vector3 wp = LocalVoxelCenterToWorld(x, y, z);
                        float dy = Mathf.Abs(wp.y - worldCenter.y);
                        if (dy > effH)
                            continue;

                        float dx = wp.x - worldCenter.x;
                        float dz = wp.z - worldCenter.z;
                        if ((dx * dx) + (dz * dz) > rSq)
                            continue;

                        if (removed == 0) RememberCut(x, y, z, id);
                        blocks[idx] = 0;
                        solidCount--;
                        totalWeight -= VoxelMaterialWeight.GetDensity(id);
                        removed++;

                        if (destroyedBlocks != null)
                        {
                            destroyedBlocks.Add(new DestructedBlockData
                            {
                                ID = id,
                                pos = wp + new Vector3(0.5f, -0.5f, -0.5f)
                            });
                        }
                    }
                }
            }

            if (totalWeight < 0f)
                totalWeight = 0f;

            if (removed > 0)
                OnVoxelsModified(notifySystem);

            return removed;
        }

        void RememberCut(int x, int y, int z, byte id)
        {
            cutLocal = gridOriginLocal + new Vector3(x + .5f, y + .5f, z + .5f);
            cutNormalLocal = transform.InverseTransformDirection(Vector3.up);
            cutBlock = id;
        }

        void OnCollisionEnter(Collision collision)
        {
            // Ignore initial resting contacts, scrapes and subsequent bounces.
            if (landed || solidCount <= FragmentEffect.TinyLimit || !IsActiveFragment || owner == null || body.isKinematic ||
                collision.gameObject.layer != LayerMask.NameToLayer("Ground")) return;
            float strongest = 0;
            ContactPoint contact = default;
            for (int i = 0; i < Mathf.Min(4, collision.contactCount); i++)
            {
                var c = collision.GetContact(i);
                if (c.normal.y < .35f) continue;
                float speed = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, c.normal));
                if (speed <= strongest) continue;
                contact = c;
                strongest = speed;
            }
            if (strongest < 3.5f) return;
            landed = true;
            Vector3 inside = contact.point + contact.normal * .15f;
            Vector3 local = Quaternion.Inverse(body.rotation) * (inside - body.position) - gridOriginLocal;
            byte id = GetLocalBlock(Mathf.FloorToInt(local.x), Mathf.FloorToInt(local.y), Mathf.FloorToInt(local.z));
            owner.EmitFragmentEffect(new FragmentEffect(contact.point, contact.normal,
                id == 0 ? contactMaterial : id, solidCount, strongest));
        }

        void OnVoxelsModified(bool notifySystem)
        {
            editVersion++;

            if (solidCount <= 0)
            {
                if (owner != null)
                    owner.ReleaseFragment(this);
                else
                    ResetForPool();
                return;
            }

            if (body != null)
                body.mass = ComputeTargetMass();

            needsMeshRebuild = true;
            needsColliderRebuild = true;
            needsSplitCheck = true;

            if (notifySystem && owner != null)
                owner.EnqueueFragmentProcessing(this);
        }

        internal void ResetForPool()
        {
            if (meshRenderer) meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            isActive = false;
            landed = false;
            cutBlock = contactMaterial = 0;
            queuedForProcessing = false;
            needsSplitCheck = false;
            needsMeshRebuild = false;
            needsColliderRebuild = false;
            solidCount = 0;
            totalWeight = 0f;
            dims = int3.zero;
            gridOriginLocal = Vector3.zero;
            poolGeneration++;
            editVersion++;

            if (blocks.IsCreated)
                blocks.Clear();

            if (mesh != null)
                mesh.Clear();

            if (body != null)
            {
                if (!body.isKinematic)
                {
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
                body.isKinematic = true;
                body.detectCollisions = false;
            }

            gameObject.SetActive(false);
        }

        internal void DisposeNativeResources()
        {
            if (blocks.IsCreated)
                blocks.Dispose();

            if (mesh != null)
            {
                if (Application.isPlaying)
                    Destroy(mesh);
                else
                    DestroyImmediate(mesh);
                mesh = null;
            }
        }

        void OnDestroy()
        {
            DisposeNativeResources();
        }
    }
}
