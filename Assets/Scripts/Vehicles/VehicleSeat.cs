using System.Collections.Generic;
using StarterAssets;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Run after the Animator, rig constraints and the craft's visual motion.
    [DefaultExecutionOrder(150)]
    public sealed class VehicleSeat : MonoBehaviour
    {
        static readonly ProfilerMarker PlanEntryMarker = new("Skat.Seat.PlanEntry");
        static readonly ProfilerMarker AttachMarker = new("Skat.Seat.Attach");
        static readonly ProfilerMarker SelectExitMarker = new("Skat.Seat.SelectExit");
        static readonly ProfilerMarker LateUpdateMarker = new("Skat.Seat.LateUpdate");
        static readonly ProfilerMarker PoseMarker = new("Skat.Seat.Pose");
        static readonly ProfilerMarker TorsoMarker = new("Skat.Seat.Torso");
        static readonly ProfilerMarker LegIKMarker = new("Skat.Seat.LegIK");
        static readonly ProfilerMarker ArmIKMarker = new("Skat.Seat.ArmIK");
        static readonly ProfilerMarker EjectMarker = new("Skat.Seat.Eject");
        static readonly ProfilerMarker DetachMarker = new("Skat.Seat.Detach");

        static readonly Dictionary<Character, VehicleSeat> Crew = new();
        readonly Dictionary<Collider, LayerMask> hitMasks = new();
        readonly Collider[] obstacles = new Collider[32];
        SkatVoxels body;
        SkatCraft craft;
        CharacterController capsule;
        ThirdPersonController player;
        PathfinderAgent agent;
        MoveComponent motor;
        Animator animator;
        AnimatorCullingMode culling;
        Transform hips, spine, head;
        GameObject heldItem;
        Limb leftArm, rightArm, leftLeg, rightLeg;
        bool walking, navigating, sleeping, climbing;
        float armLayer, side, phase, walkTime;
        int groundMask;
        Vector3 approach, landing;
        Quaternion initialFacing;

        public Character Occupant { get; private set; }
        internal SkatVoxels Body => body;
        public bool IsDriver { get; private set; }
        public bool Exiting { get; private set; }
        public bool Boarding => Occupant && !Exiting && phase < 1;
        public bool Seated => Occupant && !Exiting && phase >= 1;
        public float EntrySide => side;
        public bool Available => isActiveAndEnabled && ReferenceEquals(Occupant, null) &&
            Intact && (HasHold(-1) || HasHold(1));
        bool Intact => body && (IsDriver ? body.DriverSeat : body.OperatorSeat);
        float SeatZ => IsDriver ? .90f : -.875f;

        public static event System.Action<VehicleSeat, Character> OnSeatEntered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetAnalyticsEvents()
        {
            Crew.Clear();
            OnSeatEntered = null;
        }

        public static VehicleSeat For(Character character) =>
            character && Crew.TryGetValue(character, out var seat) ? seat : null;

        public void Initialize(SkatVoxels voxels, bool driver)
        {
            body = voxels;
            groundMask = LayerMask.GetMask("Ground");
            craft = voxels.GetComponent<SkatCraft>();
            IsDriver = driver;
        }

        // A footboard spans both cockpits. It can still be functional at the
        // other seat when the cells directly beneath this step are gone.
        bool HasStep(float sign) => (sign < 0 ? body.LeftStep : body.RightStep) &&
            body.SolidAt(new Vector3(sign * .94f, .3125f, SeatZ + .17f)) &&
            body.SolidAt(new Vector3(sign * .94f, .3125f, SeatZ - .17f));
        internal bool AvailableToBot => Available && (HasStep(-1) || HasStep(1));
        // Aim at the centre of the cell attached to the upright, mirrored on both sides.
        Vector3 Rail(float sign) => new Vector3(sign * .6875f, 1.1875f, IsDriver ? .4375f : -1.3125f);
        bool HasHold(float sign) => HasStep(sign) || body.SolidAt(Rail(sign));
        internal bool HasApproachHold => HasHold(-1) || HasHold(1);
        float SideNear(Vector3 from)
        {
            float sign = Mathf.Sign(transform.InverseTransformPoint(from).x);
            if (HasStep(sign)) return sign;
            if (HasStep(-sign)) return -sign;
            return HasHold(sign) ? sign : -sign;
        }

        Vector3 Beside(float sign) => transform.TransformPoint(sign * 2.22f, -.5f, SeatZ);
        public Vector3 EntryPoint(Vector3 from) => Beside(SideNear(from));

        internal bool TryGetApproachDoors(Character actor, Vector3 from, out Vector3 primary, out Vector3 secondary)
        {
            primary = secondary = default;
            if (!actor || !actor.characterController || !Intact) return false;
            float nearSign = Mathf.Sign(transform.InverseTransformPoint(from).x);
            bool hasPrimary = false, hasSecondary = false;
            // Prefer walkable sides (step intact) over rail-only sides, and grounded positions over overhangs.
            for (int pass = 0; pass < 2; pass++)
            {
                bool requireStep = pass == 0;
                for (int i = 0; i < 2; i++)
                {
                    float sign = i == 0 ? nearSign : -nearSign;
                    bool step = HasStep(sign);
                    if (requireStep ? !step : (step || !HasHold(sign))) continue;
                    Vector3 door = Beside(sign);
                    bool foundLanding = false;
                    for (int k = 0; k < 3; k++)
                    {
                        float offset = k == 0 ? 0f : (k == 1 ? 1.15f : -1.15f);
                        if (FindLanding(actor, sign, out var local, offset))
                        {
                            door = transform.TransformPoint(local);
                            foundLanding = true;
                            break;
                        }
                    }
                    if (!foundLanding && Physics.Raycast(door + Vector3.up * 2f, Vector3.down, out var groundHit, 6f, groundMask, QueryTriggerInteraction.Ignore))
                    {
                        var controller = actor.characterController;
                        float halfH = controller.height * actor.transform.lossyScale.y * .5f;
                        float centerY = controller.center.y * actor.transform.lossyScale.y;
                        door.y = groundHit.point.y + .04f + halfH - centerY;
                    }
                    if (!hasPrimary) { primary = door; hasPrimary = true; }
                    else if (!hasSecondary && (door - primary).sqrMagnitude > .25f) { secondary = door; hasSecondary = true; }
                }
            }
            if (!hasPrimary) return false;
            if (!hasSecondary) secondary = primary;
            return true;
        }

        // Ground may disappear under a previous exit. Test the whole standing capsule,
        // including nearby characters, and repeat at the end of the dismount.
        bool FindLanding(Character actor, float sign, out Vector3 local, float offset = 0, float outward = 0)
        {
            local = default;
            var probe = Beside(sign) + transform.forward * offset + transform.right * (outward * sign) + Vector3.up * 1.45f;
            if (!Physics.Raycast(probe, Vector3.down,
                out var hit, 3.1f, groundMask, QueryTriggerInteraction.Ignore)) return false;
            var controller = actor.characterController;
            var scale = actor.transform.lossyScale;
            float height = controller.height * scale.y;
            float radius = controller.radius * Mathf.Max(scale.x, scale.z);
            var feet = hit.point + Vector3.up * .04f;
            int count = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * radius,
                feet + Vector3.up * (height - radius), radius, obstacles, ~0, QueryTriggerInteraction.Ignore);
            if (count == obstacles.Length) return false;
            for (int i = 0; i < count; i++)
                if (!obstacles[i].transform.IsChildOf(actor.transform)) return false;
            local = transform.InverseTransformPoint(feet + Vector3.up * (height * .5f - controller.center.y * scale.y));
            return true;
        }

        public enum Entry
        {
            Walk, Climb, TooFar, TooLow, TooHigh, JumpCloser, OtherSide, Obstructed,
            NoHold, Occupied, Moving, Damaged, Hostile, Busy, Unavailable
        }

        public Entry CheckEntry(Character actor) => PlanEntry(actor, out _, out _);

        Entry PlanEntry(Character actor, out float sign, out Vector3 start)
        {
            sign = 0;
            start = default;
            if (!actor || !actor.characterController || !isActiveAndEnabled || !craft || !craft.enabled)
                return Entry.Unavailable;
            if (Occupant) return Entry.Occupied;
            if (!Intact || !(IsDriver ? body.CanDrive : body.CanOperate)) return Entry.Damaged;
            if (craft.Motor.Speed > 1.5f) return Entry.Moving;
            if (For(actor) || actor.IsStun || actor.IsAnig || actor.grenkaThrowing) return Entry.Busy;
            using var sample = PlanEntryMarker.Auto();
            if (!HasHold(-1) && !HasHold(1)) return Entry.NoHold;
            if (!craft.CanBoard(actor, this)) return Entry.Hostile;

            var from = actor.transform.position;
            var local = transform.InverseTransformPoint(from);
            sign = Mathf.Sign(local.x);
            if (!HasHold(sign))
            {
                if (Mathf.Abs(local.x) > .6f) return Entry.OtherSide;
                sign = -sign;
            }
            float along = local.z - SeatZ;
            float across = Mathf.Abs(local.x);
            float distance = new Vector2(across - 2.22f, along).sqrMagnitude;
            bool onDeck = across <= 1.5f && local.y >= .18f && Mathf.Abs(along) <= 1.5f;
            if (!onDeck && distance > 2.2f * 2.2f) return Entry.TooFar;
            bool grounded = actor.characterController.isGrounded;
            // Allow a small drop onto the rim, but never pull someone down from high above.
            if (local.y > (grounded ? 1.95f : 2.8f)) return Entry.TooHigh;
            if (local.y < -2.15f || (!onDeck && across < .72f)) return Entry.TooLow;

            bool step = HasStep(sign);
            if (step && grounded && !onDeck)
            {
                // A single missing block should not invalidate the entire side.
                for (int i = 0; i < 3; i++)
                {
                    float offset = i == 0 ? 0 : Mathf.Sign(along) * (i == 1 ? 1.15f : -1.15f);
                    if (!FindLanding(actor, sign, out var candidate, offset)) continue;
                    Vector3 point = transform.TransformPoint(candidate);
                    if ((point - from).sqrMagnitude > 2.2f * 2.2f || Mathf.Abs(point.y - from.y) > .6f) continue;
                    if (!Clear(actor, from + Vector3.up, point + Vector3.up)) continue;
                    if (!Physics.Raycast((from + point) * .5f + Vector3.up * .45f, Vector3.down,
                        1f, groundMask, QueryTriggerInteraction.Ignore)) continue;
                    if (!Clear(actor, point + Vector3.up, transform.TransformPoint(sign * .88f, 1.61f, SeatZ))) continue;
                    start = candidate;
                    return Entry.Walk;
                }
            }

            // A player can catch the rail from a ledge or a jump. Never walk an
            // agent over the void or pull the player across the craft from below.
            if (!actor.TryGetComponent<Player>(out _)) return Entry.Obstructed;
            if (!onDeck && (across > 4.1f || Mathf.Abs(along) > 2f)) return Entry.JumpCloser;
            var chest = from + Vector3.up * (actor.characterController.center.y * actor.transform.lossyScale.y);
            var rim = transform.TransformPoint(sign * .88f, 1.61f, SeatZ);
            if (!Clear(actor, chest, rim)) return Entry.Obstructed;
            start = local;
            return Entry.Climb;
        }

        bool Clear(Character actor, Vector3 from, Vector3 to)
        {
            int count = Physics.OverlapCapsuleNonAlloc(from, to, .24f, obstacles, ~0, QueryTriggerInteraction.Ignore);
            if (count == obstacles.Length) return false;
            for (int i = 0; i < count; i++)
            {
                var t = obstacles[i].transform;
                if (!t.IsChildOf(actor.transform) && !t.IsChildOf(transform)) return false;
            }
            return true;
        }

        public bool TryEnter(Character actor) => TryEnter(actor, out _);

        public bool TryEnter(Character actor, out Entry result)
        {
            result = PlanEntry(actor, out float entrySide, out var entryPoint);
            if (result != Entry.Walk && result != Entry.Climb) return false;
            using var sample = AttachMarker.Auto();
            climbing = result == Entry.Climb;
            side = entrySide;
            landing = entryPoint;
            var root = actor.transform;
            animator = actor.GetComponentInChildren<Animator>();
            if (!animator || !animator.isHuman || !animator.isActiveAndEnabled)
            { result = Entry.Unavailable; return false; }
            hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            spine = animator.GetBoneTransform(HumanBodyBones.Spine);
            head = animator.GetBoneTransform(HumanBodyBones.Head);
            leftLeg = new Limb(animator, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);
            rightLeg = new Limb(animator, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot);
            leftArm = new Limb(animator, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
            rightArm = new Limb(animator, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand);
            if (!hips || !leftLeg.Valid || !rightLeg.Valid || !leftArm.Valid || !rightArm.Valid)
            { result = Entry.Unavailable; return false; }

            Occupant = actor;
            Crew.Add(actor, this);
            actor.onStunChange += StunChanged;
            actor.onAnnig += Died;
            approach = transform.InverseTransformPoint(root.position);
            initialFacing = Quaternion.Inverse(transform.rotation) * root.rotation;
            walkTime = Mathf.Clamp(Vector3.Distance(approach, landing) / 4, .12f, .55f);
            phase = -walkTime;
            Exiting = false;

            player = actor.GetComponent<ThirdPersonController>();
            walking = player && player.enabled;
            if (player) player.enabled = false;
            actor.SetInput(null);
            actor.IsShot = false;
            agent = actor.GetComponent<PathfinderAgent>();
            navigating = agent && agent.enabled;
            if (agent) agent.enabled = false;
            motor = actor.GetComponent<MoveComponent>();
            sleeping = motor && motor.Sleep;
            if (motor) { motor.Brake(); motor.Sleep = true; }
            capsule = actor.characterController;
            capsule.enabled = false;
            // Keep the original limb hitboxes. Exclude only the craft's physical
            // layer, including any newly rebuilt hull sections.
            foreach (var part in actor.bodyparts)
            {
                if (!part || !part.TryGetComponent(out Collider hitbox)) continue;
                hitMasks[hitbox] = hitbox.excludeLayers;
                hitbox.excludeLayers = hitbox.excludeLayers.value | (1 << 2);
            }
            culling = animator.cullingMode;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            armLayer = animator.GetLayerWeight(1);
            animator.SetLayerWeight(1, 0);
            animator.SetBool("Shoting", false);
            animator.SetBool("Grounded", true);
            animator.SetBool("Jump", false);
            animator.SetBool("FreeFall", false);
            animator.SetFloat("Speed", Vector3.Distance(approach, landing) / walkTime);
            animator.SetFloat("MotionSpeed", 1);
            // Both prefabs parent their held item to the right hand.
            if (actor.RightHandBone && actor.shotEffect != null && actor.shotEffect.Length > 0 && actor.shotEffect[0])
            {
                Transform item = actor.shotEffect[0].transform;
                while (item && item.parent != actor.RightHandBone) item = item.parent;
                if (item && item.gameObject.activeSelf)
                {
                    heldItem = item.gameObject;
                    heldItem.SetActive(false);
                }
            }
            OnSeatEntered?.Invoke(this, actor);
            return true;
        }

        public bool TryExit()
        {
            if (!Occupant || Exiting || !body) return false;
            if (Seated)
            {
                if (!SelectExit()) return false;
                climbing = false;
            }
            Exiting = true;
            return true;
        }

        bool SelectExit()
        {
            using var sample = SelectExitMarker.Auto();
            float preferred = !HasStep(side) && HasStep(-side) ? -side : side;
            // A crater or another person can block the usual footprint.
            for (int i = 0; i < 8; i++)
            {
                float sign = i % 2 == 0 ? preferred : -preferred;
                float offset = i < 2 || i >= 6 ? 0 : i < 4 ? 1.15f : -1.15f;
                if (!FindLanding(Occupant, sign, out var candidate, offset, i >= 6 ? 1.15f : 0)) continue;
                if (!Clear(Occupant, transform.TransformPoint(sign * .88f, 1.61f, SeatZ),
                    transform.TransformPoint(candidate) + Vector3.up)) continue;
                side = sign;
                landing = candidate;
                return true;
            }
            return false;
        }

        void LateUpdate()
        {
            if (ReferenceEquals(Occupant, null)) return;
            using var sample = LateUpdateMarker.Auto();
            if (!Occupant || !Occupant.isActiveAndEnabled || !animator || !Intact ||
                Occupant.IsAnig || Occupant.IsStun)
            {
                Release();
                return;
            }
            if (Boarding && !HasHold(side)) Exiting = true;
            float dt = Time.deltaTime;
            if (dt <= 0) return;
            if (Exiting && phase < 0) { Detach(); return; }
            phase = Mathf.Clamp(phase + (Exiting ? -dt / .9f : dt / 1.12f), -walkTime, 1);
            if (Exiting && phase <= 0)
            {
                if (climbing) { phase = 0; Pose(); Detach(); return; }
                float offset = landing.z - SeatZ;
                float outward = Mathf.Abs(landing.x) - 2.22f;
                if (!FindLanding(Occupant, side, out landing, offset, outward)) { Release(); return; }
                phase = 0;
            }
            Pose();
            if (Exiting && phase <= 0) Detach();
        }

        float Ease(float start, float end) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, end, phase));

        void Pose()
        {
            using var sample = PoseMarker.Auto();
            var root = Occupant.transform;
            var inward = Quaternion.Euler(0, -90 * side, 0);
            var direction = Vector3.ProjectOnPlane(landing - approach, Vector3.up);
            var approachFacing = direction.sqrMagnitude > .1f ? Quaternion.LookRotation(direction) : inward;
            var rotation = Quaternion.Slerp(initialFacing, approachFacing, Ease(-walkTime, -.6f * walkTime));
            rotation = Quaternion.Slerp(rotation, inward, Ease(-.6f * walkTime, 0));
            rotation = Quaternion.Slerp(rotation, Quaternion.identity, Ease(.4f, .86f));
            var position = Vector3.Lerp(approach, landing, Ease(-walkTime, 0));
            root.SetPositionAndRotation(transform.TransformPoint(position), transform.rotation * rotation);
            if (phase < 0) return;
            animator.SetFloat("Speed", 0);
            Vector3 hip = Vector3.Lerp(hips.position, transform.TransformPoint(side * .88f, 1.61f, SeatZ), Ease(0, .57f));
            if (climbing && phase < .57f)
                hip += transform.up * (.3f * Mathf.Sin(Mathf.PI * phase / .57f));
            hip = Vector3.Lerp(hip, transform.TransformPoint(0, 1.02f, SeatZ), Ease(.48f, 1));
            root.position += hip - hips.position;
            if (spine)
            {
                using var torso = TorsoMarker.Auto();
                // Both idle clips keep one shoulder forward. Straighten the torso
                // before solving the limbs so the two controls are within reach.
                var across = Vector3.ProjectOnPlane(rightArm.Start - leftArm.Start, root.up);
                float twist = Vector3.SignedAngle(across, root.right, root.up) * Ease(.24f, .85f);
                float lean = 17 * Ease(0, .32f) - 13 * Ease(.55f, 1);
                spine.rotation = Quaternion.AngleAxis(lean, root.right) *
                    Quaternion.AngleAxis(twist, root.up) * spine.rotation;
                if (head) head.rotation = Quaternion.AngleAxis(-twist, root.up) * head.rotation;
            }
            PlaceLimbs(-1, leftLeg, leftArm);
            PlaceLimbs(1, rightLeg, rightArm);
        }

        void PlaceLimbs(float sign, Limb leg, Limb arm)
        {
            bool leading = sign == side;
            using (LegIKMarker.Auto())
            {
                Vector3 step = transform.TransformPoint(side * .94f, .49f, SeatZ + (leading ? .17f : -.17f));
                if (!leading)
                {
                    float lift = Ease(.24f, .60f);
                    var start = transform.TransformPoint(landing + new Vector3(0, .13f, -.17f));
                    step = Vector3.Lerp(start, step, lift) + transform.up * (.21f * Mathf.Sin(lift * Mathf.PI));
                }
                Vector3 pedal = transform.TransformPoint(sign * .24f, .62f, SeatZ + .49f);
                float transfer = leading ? Ease(.55f, .95f) : Ease(.64f, 1);
                var ankle = Vector3.Lerp(step, pedal, transfer) + transform.up * (.18f * Mathf.Sin(transfer * Mathf.PI));
                float plant = leading ? Ease(.02f, .36f) : Ease(0, .14f);
                if (climbing) plant *= Ease(.18f, .53f);
                if (!HasStep(side)) plant *= Ease(.5f, .84f);
                leg.Reach(ankle, Occupant.transform.forward + transform.right * (sign * .15f), plant);
            }
            using var armSample = ArmIKMarker.Auto();
            var rail = Rail(side);
            var grip = new Vector3(sign * .3125f, 1.3125f, IsDriver ? 1.5625f : -.1875f);
            if (!body.SolidAt(rail)) rail = new Vector3(side * .32f, 1.27f, rail.z);
            if (!body.SolidAt(grip)) grip = new Vector3(sign * .25f, 1.2f, SeatZ + .36f);
            arm.Reach(transform.TransformPoint(leading ? grip : Vector3.Lerp(rail, grip, Ease(.61f, .92f))),
                -transform.up + Occupant.transform.right * sign, leading ? Ease(.33f, .74f) : Ease(.02f, .32f));
        }

        // Analytic two-bone IK uses actual avatar lengths and world-space joint
        // directions. No dependency on the different local bone axes of the rigs.
        readonly struct Limb
        {
            readonly Transform upper, lower, tip;
            public Vector3 Start => upper.position;
            public bool Valid => upper && lower && tip;

            public Limb(Animator rig, HumanBodyBones a, HumanBodyBones b, HumanBodyBones c)
            {
                upper = rig.GetBoneTransform(a);
                lower = rig.GetBoneTransform(b);
                tip = rig.GetBoneTransform(c);
            }

            public void Reach(Vector3 target, Vector3 pole, float weight)
            {
                if (weight <= 0) return;
                var endRotation = tip.rotation;
                Vector3 delta = target - upper.position;
                float a = Vector3.Distance(upper.position, lower.position);
                float b = Vector3.Distance(lower.position, tip.position);
                float d = Mathf.Clamp(delta.magnitude, Mathf.Abs(a - b) + .001f, a + b - .001f);
                var direction = delta.normalized;
                float along = (a * a - b * b + d * d) / (2 * d);
                var bend = Vector3.ProjectOnPlane(pole, direction).normalized;
                var joint = direction * along + bend * Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
                var upperTurn = Quaternion.FromToRotation(lower.position - upper.position, joint);
                var lowerTurn = Quaternion.FromToRotation(upperTurn * (tip.position - lower.position), direction * d - joint);
                upper.rotation = Quaternion.Slerp(Quaternion.identity, upperTurn, weight) * upper.rotation;
                lower.rotation = Quaternion.Slerp(Quaternion.identity, lowerTurn, weight) * lower.rotation;
                tip.rotation = endRotation;
            }
        }

        void Died(Character actor, Character source) => Release();
        void StunChanged(bool stunned) { if (stunned) Detach(); }
        void OnDisable() => Release();

        public void Release()
        {
            var actor = Occupant;
            Detach();
            if (!actor || actor.IsStun || !actor.isActiveAndEnabled) return;
            using var sample = EjectMarker.Auto();
            actor.EnableDisableRagdoll(true);
            Vector3 velocity = transform.right * (side * 3) + Vector3.up * 2;
            if (TryGetComponent(out Rigidbody craft)) velocity += craft.GetPointVelocity(actor.transform.position);
            foreach (var part in actor.bodyparts)
                if (part) part.linearVelocity = velocity;
        }

        internal void Detach()
        {
            var actor = Occupant;
            if (ReferenceEquals(actor, null)) return;
            using var sample = DetachMarker.Auto();
            Crew.Remove(actor);
            Occupant = null;
            Exiting = false;
            foreach (var pair in hitMasks)
                if (pair.Key) pair.Key.excludeLayers = pair.Value;
            hitMasks.Clear();
            if (!actor) return;
            actor.onStunChange -= StunChanged;
            actor.onAnnig -= Died;
            if (heldItem) heldItem.SetActive(true);
            heldItem = null;
            if (animator)
            {
                animator.SetLayerWeight(1, armLayer);
                animator.cullingMode = culling;
                if (animator.enabled) animator.SetFloat("Speed", 0);
            }
            if (capsule) capsule.enabled = true;
            if (player)
            {
                actor.SetInput(player.Controls);
                if (walking && GameManager.Single && GameManager.Single.MainCamera)
                    player.ResumeView(GameManager.Single.MainCamera.transform.eulerAngles);
                player.enabled = walking;
            }
            if (motor) motor.Sleep = sleeping || actor.IsStun;
            if (agent) agent.enabled = navigating;
        }
    }
}
