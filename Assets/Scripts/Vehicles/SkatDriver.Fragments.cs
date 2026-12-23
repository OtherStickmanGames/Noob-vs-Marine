using Legacy.Voxel;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatDriver
    {
        static readonly ProfilerMarker FragmentProbe = new ProfilerMarker("Skat.FragmentProbe");
        static readonly ProfilerMarker ClearShotMarker = new("Skat.Driver.ClearShot");

        readonly RaycastHit[] fragmentSight = new RaycastHit[24];
        VoxelFragment clearing;
        int pieceGeneration, pieceCount, clearingFrame = -1;
        float scanRoadAt, retryFireAt, nextSightAt, clearSince, lastCutAt;

        internal bool ClearingRoad => clearingFrame == Time.frameCount;
        internal VoxelFragment RoadTarget => ClearingRoad ? clearing : null;
        internal bool CanClearFragments
        {
            get
            {
                if (!Driving || !craft.Driver.Seated || Time.time < retryFireAt) return false;
                var gunner = craft.TurretController;
                return gunner && !gunner.IsStun && !gunner.IsAnig && !gunner.TryGetComponent<Player>(out _);
            }
        }

        void ResetFragments()
        {
            clearing = null;
            clearingFrame = -1;
            scanRoadAt = retryFireAt = nextSightAt = 0;
        }

        // The route uses the settled fragment overlay. A single swept physics
        // query also catches a new fall, or a piece moving after a shot.
        bool HandleFragments(SurfaceNavigator nav)
        {
            var world = WorldGeneratorInit.Inst;
            if (!world || world.StructuralIntegrity == null || world.StructuralIntegrity.ActiveFragmentCount == 0 ||
                arrivedAt > 0 || Time.time < scanRoadAt)
            {
                clearing = null;
                return false;
            }
            using var sample = FragmentProbe.Auto();
            var pos = transform.position;
            float speed = craft.Motor.Speed;
            Vector3 direction = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            if (Time.time < reverseUntil || crossing == Crossing.Reverse) direction = -direction;
            else if (speed < 1 && crossing == Crossing.None && next < route.Count)
            {
                // Don't keep braking for an obstacle we've just planned to turn away from.
                var toward = Vector3.ProjectOnPlane(route[next] - pos, Vector3.up);
                if (toward.sqrMagnitude > .25f) direction = toward.normalized;
            }
            float stopping = 4.6f + speed * .24f + speed * speed / 84f;
            float look = Mathf.Max(10.5f, stopping);
            var origin = pos + Vector3.up * .8f + direction * 1.8f;
            bool found = Physics.BoxCast(origin, new Vector3(1.51f, 1.12f, .1f), direction, out var hit,
                Quaternion.LookRotation(direction), look - 1.9f, 1 << VoxelFragment.FragmentLayer,
                QueryTriggerInteraction.Ignore);
            VoxelFragment piece;
            Collider target;
            if (found)
            {
                target = hit.collider;
                piece = target.GetComponentInParent<VoxelFragment>();
            }
            else if (clearing && clearing.IsActiveFragment && clearing.PoolGeneration == pieceGeneration &&
                CanClearFragments && clearing.ActiveColliderCount > 0 &&
                Vector3.Dot(clearing.transform.position-pos,direction) > 1 &&
                (clearing.transform.position-pos).sqrMagnitude < 20*20)
            {
                // A hit can push the piece just beyond the probe. Finish it
                // with the same turret while it is still close and visible.
                piece = clearing;
                target = piece.activeColliders[0];
            }
            else
            {
                clearing = null;
                scanRoadAt = Time.time + .065f;
                return false;
            }

            if (!piece || !piece.IsActiveFragment || !piece.body) return false;
            if (piece.SolidCount > FragmentNavigation.SmashableLimit || !CanClearFragments)
            {
                clearing = null;
                // Let the route follow its planned detour or retreat down a
                // collapsed strip. Only override it for an imminent collision.
                if (hit.distance + 1.9f > stopping || route.Count == 0 || !route.Valid(nav, next))
                    return false;
                meeting?.End();
                Avoid(pos + direction * (hit.distance + 1.9f));
                return true;
            }

            // Splitting or alternating between two pieces is still one stop.
            if (clearingFrame != Time.frameCount - 1) clearSince = Time.time;
            if (clearing != piece || pieceGeneration != piece.PoolGeneration)
            {
                clearing = piece;
                pieceGeneration = piece.PoolGeneration;
                pieceCount = piece.SolidCount;
                lastCutAt = Time.time;
            }
            if (piece.SolidCount < pieceCount)
            {
                pieceCount = piece.SolidCount;
                lastCutAt = Time.time;
            }
            if (Time.time - lastCutAt > 2.5f || Time.time - clearSince > 10)
            {
                // A blocked line of fire or unreachable remnant must not trap
                // the crew. Retry with all fragments treated as solid.
                retryFireAt = Time.time + 8;
                clearing = null;
                meeting?.End();
                Replan();
                return true;
            }

            Stop();
            progressAt = Time.time;
            blockedAt = 0;
            clearingFrame = Time.frameCount;
            // Aim into this collider, not the pivot of a possibly hollow object.
            var focus = target.bounds.center;
            bool shoot = false;
            if (speed < .6f && craft.StationReady && Time.time >= nextSightAt &&
                !piece.needsColliderRebuild && piece.colliderEditVersion == piece.EditVersion)
            {
                nextSightAt = Time.time + .05f;
                shoot = ClearShot(piece, focus);
            }
            craft.Operate(craft.TurretController, focus, shoot);
            return true;
        }

        bool ClearShot(VoxelFragment piece, Vector3 focus)
        {
            var origin = craft.StationOrigin;
            var delta = focus - origin;
            float distance = delta.magnitude;
            if (distance < .01f) return false;
            // Wait out fast fragments kicked across the sightline. A miss
            // could cut away the very terrain needed for this crossing.
            if (!piece.body.IsSleeping() &&
                piece.body.GetPointVelocity(focus).sqrMagnitude * delta.sqrMagnitude >
                .09f * SkatCraft.ShotSpeed * SkatCraft.ShotSpeed) return false;
            using var sample = ClearShotMarker.Auto();
            var direction = delta / distance;
            int n = Physics.RaycastNonAlloc(origin, direction, fragmentSight, distance);
            if (n == fragmentSight.Length) return false;
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                var hit = fragmentSight[i];
                if (hit.distance > distance || craft.IsCrewCollider(hit.collider.transform)) continue;
                distance = hit.distance;
                found = hit.rigidbody == piece.body;
            }
            // Vehicle hulls are on Ignore Raycast. Check their actual voxels,
            // just as a live Projectile does, before releasing the shot.
            return found && !SkatFleet.Trace(origin, origin + direction * distance, craft, out _);
        }
    }
}
