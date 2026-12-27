using System;
using UnityEngine;

namespace StarterAssets
{
    [Serializable]
    public struct StepClimbSettings
    {
        [Tooltip("Enable smooth multi-frame climbing for 1-block terrain steps")]
        public bool enabled;

        [Tooltip("Maximum ledge height in meters climbed smoothly without jumping")]
        [Min(0.1f)] public float maxStepHeight;

        [Tooltip("Minimum ledge height in meters that triggers smooth climbing")]
        [Min(0.05f)] public float minStepHeight;

        [Tooltip("Forward probe distance ahead of the capsule rim")]
        [Min(0.05f)] public float checkDistance;

        [Tooltip("Minimum vertical climb speed in m/s when walking")]
        [Min(0.5f)] public float minClimbSpeed;

        [Tooltip("Multiplier on horizontal speed so sprinting up steps preserves momentum")]
        [Min(0.1f)] public float speedMultiplier;

        [Tooltip("Remaining height window in meters over which upward speed eases into the top surface")]
        [Min(0.05f)] public float easeHeight;

        [Tooltip("Minimum climb speed ratio near the top of the step")]
        [Range(0.2f, 1f)] public float minFinishSpeedRatio;

        [Tooltip("Temporary CharacterController.stepOffset used while smooth climbing to avoid single-frame snapping")]
        [Min(0f)] public float activeStepOffset;

        [Tooltip("Upper bound for CharacterController.stepOffset when smooth climbing is enabled")]
        [Min(0.05f)] public float maxBaseStepOffset;

        public static StepClimbSettings Default => new StepClimbSettings
        {
            enabled = true,
            maxStepHeight = 1.08f,
            minStepHeight = 0.16f,
            checkDistance = 0.24f,
            minClimbSpeed = 6.5f,
            speedMultiplier = 0.95f,
            easeHeight = 0.35f,
            minFinishSpeedRatio = 0.45f,
            activeStepOffset = 0.04f,
            maxBaseStepOffset = 0.30f,
        };
    }

    /// <summary>
    /// Detects 1-block terrain rises ahead of a CharacterController and guides it
    /// upward smoothly across multiple frames instead of snapping in one frame via StepOffset.
    /// </summary>
    public sealed class SmoothStepClimber
    {
        const float WallProbeLowerMargin = 0.12f;
        const float ClearanceFloorMargin = 0.06f;
        const float ClearanceCeilingMargin = 0.02f;
        const float MinApproachDot = 0.15f;
        const float MinTurnDot = 0.05f;
        const float MaxClimbDuration = 0.65f;
        const float TopSettleGraceDuration = 0.08f;
        const float CompletionTolerance = 0.008f;
        const float StationaryBodySpeedSqThreshold = 0.25f;

        readonly RaycastHit[] castHits = new RaycastHit[16];
        readonly Collider[] overlapHits = new Collider[16];

        bool isStepping;
        bool hasBaseStepOffset;
        bool reachedTopHeight;
        bool wasSteppingLastFrame;
        float baseStepOffset;
        float targetFeetY;
        float stepElapsed;
        float topSettleElapsed;
        Vector3 stepDirection;

        public bool IsStepping => isStepping;
        public bool WasSteppingLastFrame => wasSteppingLastFrame;

        public void SyncControllerStepOffset(CharacterController controller, in StepClimbSettings settings)
        {
            if (!controller)
                return;

            if (!hasBaseStepOffset)
            {
                baseStepOffset = controller.stepOffset;
                hasBaseStepOffset = true;
            }

            if (settings.enabled && baseStepOffset > settings.maxBaseStepOffset)
                baseStepOffset = settings.maxBaseStepOffset;

            if (!isStepping)
            {
                float targetOffset = settings.enabled
                    ? Mathf.Min(baseStepOffset, settings.maxBaseStepOffset)
                    : baseStepOffset;

                if (!Mathf.Approximately(controller.stepOffset, targetOffset))
                    controller.stepOffset = targetOffset;
            }
        }

        public void Reset(CharacterController controller)
        {
            isStepping = false;
            reachedTopHeight = false;
            stepElapsed = 0f;
            topSettleElapsed = 0f;
            if (controller && hasBaseStepOffset)
                controller.stepOffset = baseStepOffset;
        }

        public void ClearLastFrameFlag()
        {
            wasSteppingLastFrame = false;
        }

        public bool UpdateStep(
            CharacterController controller,
            in StepClimbSettings settings,
            int stepMask,
            bool grounded,
            bool hasMoveInput,
            Vector3 moveDir,
            float currentSpeed,
            float targetSpeed,
            float verticalVelocity,
            float dt,
            out float verticalDelta)
        {
            wasSteppingLastFrame = isStepping;
            verticalDelta = 0f;

            if (!controller || dt <= 0f)
                return false;

            SyncControllerStepOffset(controller, settings);

            if (!settings.enabled)
            {
                Reset(controller);
                return false;
            }

            moveDir.y = 0f;
            if (!hasMoveInput || moveDir.sqrMagnitude < 1e-4f || verticalVelocity > 0.5f)
            {
                Reset(controller);
                return false;
            }
            moveDir.Normalize();

            GetCapsuleMetrics(controller, out float feetY, out float radius, out float height, out float effectiveRadius);
            float activeSpeed = Mathf.Max(currentSpeed, targetSpeed);
            float plannedHorizDistance = activeSpeed * dt;

            if (!isStepping)
            {
                if (!grounded && !controller.isGrounded)
                    return false;

                if (!TryFindStepTarget(controller, settings, stepMask, moveDir, plannedHorizDistance,
                        feetY, radius, height, effectiveRadius, out float foundTopY))
                {
                    return false;
                }

                isStepping = true;
                reachedTopHeight = false;
                targetFeetY = foundTopY;
                stepDirection = moveDir;
                stepElapsed = 0f;
                topSettleElapsed = 0f;
                controller.stepOffset = Mathf.Min(baseStepOffset, settings.activeStepOffset);
            }
            else
            {
                stepElapsed += dt;
                if (stepElapsed > MaxClimbDuration)
                {
                    Reset(controller);
                    return false;
                }

                if (!reachedTopHeight && Vector3.Dot(moveDir, stepDirection) < MinTurnDot &&
                    feetY < targetFeetY - baseStepOffset)
                {
                    Reset(controller);
                    return false;
                }

                // Follow consecutive 1-block steps seamlessly without losing climb state.
                if (TryFindStepTarget(controller, settings, stepMask, moveDir, plannedHorizDistance,
                        feetY, radius, height, effectiveRadius, out float higherTopY) &&
                    higherTopY > targetFeetY + 0.05f &&
                    (higherTopY - feetY) <= settings.maxStepHeight)
                {
                    targetFeetY = higherTopY;
                    stepDirection = moveDir;
                    reachedTopHeight = false;
                    topSettleElapsed = 0f;
                }
            }

            float remaining = targetFeetY - feetY;
            if (remaining <= CompletionTolerance)
            {
                reachedTopHeight = true;
                topSettleElapsed += dt;
                if (controller.isGrounded || topSettleElapsed >= TopSettleGraceDuration)
                {
                    Reset(controller);
                    return false;
                }

                verticalDelta = Mathf.Max(0f, remaining);
                return true;
            }

            reachedTopHeight = false;
            float cruiseSpeed = Mathf.Max(settings.minClimbSpeed, activeSpeed * settings.speedMultiplier);
            float minFinishSpeed = cruiseSpeed * settings.minFinishSpeedRatio;
            float easeRate = cruiseSpeed / Mathf.Max(0.05f, settings.easeHeight);
            float climbSpeed = Mathf.Min(cruiseSpeed, Mathf.Max(minFinishSpeed, remaining * easeRate));
            verticalDelta = Mathf.Min(remaining, climbSpeed * dt);
            return true;
        }

        public bool CompleteAfterMove(CharacterController controller, CollisionFlags collisionFlags)
        {
            if (!isStepping || !controller)
                return false;

            if ((collisionFlags & CollisionFlags.Above) != 0)
            {
                Reset(controller);
                return true;
            }

            GetCapsuleMetrics(controller, out float feetY, out _, out _, out _);
            if (feetY >= targetFeetY - CompletionTolerance && controller.isGrounded)
            {
                Reset(controller);
                return true;
            }

            return false;
        }

        bool TryFindStepTarget(
            CharacterController controller,
            in StepClimbSettings settings,
            int stepMask,
            Vector3 moveDir,
            float plannedHorizDistance,
            float feetY,
            float radius,
            float height,
            float effectiveRadius,
            out float foundTopY)
        {
            foundTopY = 0f;

            float walkableSlopeCos = Mathf.Cos(controller.slopeLimit * Mathf.Deg2Rad) + 0.01f;
            float reach = Mathf.Max(settings.checkDistance, plannedHorizDistance + 0.08f);
            float probeRadius = Mathf.Max(0.05f, radius * 0.72f);

            Vector3 pos = controller.transform.position;
            Vector3 pBottom = new Vector3(pos.x, feetY + WallProbeLowerMargin + probeRadius, pos.z);
            Vector3 pTop = new Vector3(pos.x, Mathf.Max(pBottom.y, feetY + settings.maxStepHeight - probeRadius), pos.z);
            float castDistance = Mathf.Max(0.05f, (effectiveRadius - probeRadius) + reach);

            int hitCount = Physics.CapsuleCastNonAlloc(
                pBottom, pTop, probeRadius, moveDir, castHits, castDistance, stepMask, QueryTriggerInteraction.Ignore);
            if (!TryGetClosestValidHit(controller.transform, hitCount, out RaycastHit obstacleHit))
                return false;

            if (obstacleHit.normal.y >= walkableSlopeCos)
                return false;

            Vector3 wallNormalXZ = new Vector3(obstacleHit.normal.x, 0f, obstacleHit.normal.z);
            Vector3 intoWall;
            if (wallNormalXZ.sqrMagnitude > 1e-4f)
            {
                wallNormalXZ.Normalize();
                if (Vector3.Dot(moveDir, -wallNormalXZ) < MinApproachDot)
                    return false;
                intoWall = -wallNormalXZ;
            }
            else
            {
                intoWall = moveDir;
            }

            if (!TryProbeStepSurface(controller, settings, stepMask, walkableSlopeCos, feetY, height,
                    obstacleHit.point + intoWall * 0.12f, out foundTopY) &&
                !TryProbeStepSurface(controller, settings, stepMask, walkableSlopeCos, feetY, height,
                    obstacleHit.point + moveDir * 0.14f, out foundTopY))
            {
                return false;
            }

            float distToWall = obstacleHit.distance + probeRadius;
            return HasStepClearance(controller, stepMask, pos, moveDir, distToWall, radius, height, foundTopY);
        }

        bool TryProbeStepSurface(
            CharacterController controller,
            in StepClimbSettings settings,
            int stepMask,
            float walkableSlopeCos,
            float feetY,
            float height,
            Vector3 probeXZ,
            out float topY)
        {
            topY = 0f;
            float rayStartY = feetY + height;
            float rayLength = Mathf.Max(0.2f, height - settings.minStepHeight + 0.05f);
            Vector3 origin = new Vector3(probeXZ.x, rayStartY, probeXZ.z);

            int hitCount = Physics.RaycastNonAlloc(
                origin, Vector3.down, castHits, rayLength, stepMask, QueryTriggerInteraction.Ignore);
            if (!TryGetClosestValidHit(controller.transform, hitCount, out RaycastHit surfaceHit))
                return false;

            if (surfaceHit.normal.y < walkableSlopeCos)
                return false;

            float rise = surfaceHit.point.y - feetY;
            if (rise <= settings.minStepHeight || rise > settings.maxStepHeight)
                return false;

            topY = surfaceHit.point.y;
            return true;
        }

        bool HasStepClearance(
            CharacterController controller,
            int stepMask,
            Vector3 pos,
            Vector3 moveDir,
            float distToWall,
            float radius,
            float height,
            float stepTopY)
        {
            float clearRadius = Mathf.Max(0.05f, radius * 0.88f);
            float sweepDistance = Mathf.Max(0.06f, distToWall - clearRadius + 0.14f);

            Vector3 clearBottom = new Vector3(pos.x, stepTopY + ClearanceFloorMargin + clearRadius, pos.z);
            Vector3 clearTop = new Vector3(pos.x,
                Mathf.Max(clearBottom.y, stepTopY + height - clearRadius - ClearanceCeilingMargin), pos.z);

            int overlapCount = Physics.OverlapCapsuleNonAlloc(
                clearBottom, clearTop, clearRadius, overlapHits, stepMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < overlapCount; i++)
            {
                if (!IsIgnoredCollider(controller.transform, overlapHits[i]))
                    return false;
            }

            int sweepCount = Physics.CapsuleCastNonAlloc(
                clearBottom, clearTop, clearRadius, moveDir, castHits, sweepDistance, stepMask, QueryTriggerInteraction.Ignore);
            return !TryGetClosestValidHit(controller.transform, sweepCount, out _);
        }

        bool TryGetClosestValidHit(Transform selfRoot, int hitCount, out RaycastHit closest)
        {
            closest = default;
            float bestDistance = float.PositiveInfinity;
            bool found = false;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit candidate = castHits[i];
                if (candidate.distance <= 0f && candidate.point == Vector3.zero)
                    continue;
                if (IsIgnoredCollider(selfRoot, candidate.collider))
                    continue;
                if (candidate.distance < bestDistance)
                {
                    bestDistance = candidate.distance;
                    closest = candidate;
                    found = true;
                }
            }

            return found;
        }

        static bool IsIgnoredCollider(Transform selfRoot, Collider collider)
        {
            if (!collider || collider.transform.IsChildOf(selfRoot))
                return true;

            Rigidbody body = collider.attachedRigidbody;
            return body != null && !body.isKinematic && body.linearVelocity.sqrMagnitude > StationaryBodySpeedSqThreshold;
        }

        public static void GetCapsuleMetrics(
            CharacterController controller,
            out float feetY,
            out float radius,
            out float height,
            out float effectiveRadius)
        {
            Transform tr = controller.transform;
            Vector3 scale = tr.lossyScale;
            float scaleY = Mathf.Abs(scale.y);
            float scaleXZ = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));

            radius = controller.radius * scaleXZ;
            height = Mathf.Max(controller.height * scaleY, radius * 2f);
            float skin = controller.skinWidth;
            effectiveRadius = radius + skin;
            float feetLocalY = controller.center.y * scaleY - height * 0.5f - skin;
            feetY = tr.position.y + feetLocalY;
        }
    }
}
