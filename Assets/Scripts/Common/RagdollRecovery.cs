using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations.Rigging;

/// <summary>
/// 100% runtime procedural IK recovery from explosion ragdoll.
/// Measures each character rig's standing proportions and bone bind offsets at Start(),
/// probes surrounding voxel/ground geometry via raycasts/spherecasts, solves spine, head,
/// and 2-bone analytic IK limbs in world space, and blends smoothly out of the ragdoll pose
/// and back into the Animator when standing.
/// </summary>
internal sealed class RagdollRecovery
{
    enum PostureType { Prone, Supine, SideLeft, SideRight }

    struct BoneBind
    {
        public Transform transform;
        public Quaternion anatOffset;
    }

    struct IKLimb
    {
        public Transform upper;
        public Transform lower;
        public Transform tip;
        public float upperLen;
        public float lowerLen;
        public Quaternion upperOffset;
        public Quaternion lowerOffset;
        public Quaternion tipAnatOffset;
        public Vector3 idleLocalPos;

        public bool Valid => upper && lower && tip && upperLen > 0.01f && lowerLen > 0.01f;
        public float MaxReach => (upperLen + lowerLen) * 0.988f;

        public static IKLimb Create(
            Animator anim,
            Transform root,
            HumanBodyBones a,
            HumanBodyBones b,
            HumanBodyBones c,
            Vector3 bindPoleDir)
        {
            var u = anim.GetBoneTransform(a);
            var l = anim.GetBoneTransform(b);
            var t = anim.GetBoneTransform(c);
            if (!u || !l || !t)
                return default;

            Vector3 uDir = (l.position - u.position).normalized;
            Vector3 lDir = (t.position - l.position).normalized;
            Vector3 uPole = Vector3.ProjectOnPlane(bindPoleDir, uDir);
            Vector3 lPole = Vector3.ProjectOnPlane(bindPoleDir, lDir);
            if (uPole.sqrMagnitude < 1e-4f) uPole = root.up;
            if (lPole.sqrMagnitude < 1e-4f) lPole = root.up;

            Quaternion uFrame = Quaternion.LookRotation(uDir, uPole.normalized);
            Quaternion lFrame = Quaternion.LookRotation(lDir, lPole.normalized);

            return new IKLimb
            {
                upper = u,
                lower = l,
                tip = t,
                upperLen = Vector3.Distance(u.position, l.position),
                lowerLen = Vector3.Distance(l.position, t.position),
                upperOffset = Quaternion.Inverse(uFrame) * u.rotation,
                lowerOffset = Quaternion.Inverse(lFrame) * l.rotation,
                tipAnatOffset = Quaternion.Inverse(root.rotation) * t.rotation,
                idleLocalPos = root.InverseTransformPoint(t.position),
            };
        }

        public void Solve(Vector3 targetWorld, Vector3 poleWorld, Quaternion tipDesiredAnat)
        {
            Vector3 rootPos = upper.position;
            Vector3 delta = targetWorld - rootPos;
            float minD = Mathf.Abs(upperLen - lowerLen) + 0.02f;
            float maxD = MaxReach;
            float dist = Mathf.Clamp(delta.magnitude, minD, maxD);
            Vector3 dir = delta.sqrMagnitude > 1e-6f ? delta.normalized : Vector3.down;

            float along = (upperLen * upperLen - lowerLen * lowerLen + dist * dist) / (2f * dist);
            float perpSq = Mathf.Max(0f, upperLen * upperLen - along * along);

            Vector3 bend = Vector3.ProjectOnPlane(poleWorld, dir);
            if (bend.sqrMagnitude < 1e-5f)
                bend = Vector3.ProjectOnPlane(Vector3.up, dir);
            if (bend.sqrMagnitude < 1e-5f)
                bend = Vector3.ProjectOnPlane(Vector3.forward, dir);
            bend.Normalize();

            Vector3 midPos = rootPos + dir * along + bend * Mathf.Sqrt(perpSq);
            Vector3 endPos = rootPos + dir * dist;

            Vector3 uSeg = (midPos - rootPos).normalized;
            Vector3 lSeg = (endPos - midPos).normalized;

            Vector3 uPole = Vector3.ProjectOnPlane(bend, uSeg);
            if (uPole.sqrMagnitude < 1e-5f) uPole = bend;
            Vector3 lPole = Vector3.ProjectOnPlane(bend, lSeg);
            if (lPole.sqrMagnitude < 1e-5f) lPole = bend;

            upper.rotation = Quaternion.LookRotation(uSeg, uPole.normalized) * upperOffset;
            lower.rotation = Quaternion.LookRotation(lSeg, lPole.normalized) * lowerOffset;
            tip.rotation = tipDesiredAnat * tipAnatOffset;
        }
    }

    const float BlendInDuration = 0.24f;
    const float BlendOutStartNorm = 0.80f;
    const float ArmLayerFadeStart = 0.80f;
    const float ArmLayerFadeEnd = 0.98f;

    static readonly HumanBodyBones[] BlendBoneIds =
    {
        HumanBodyBones.Spine,
        HumanBodyBones.Chest,
        HumanBodyBones.UpperChest,
        HumanBodyBones.Neck,
        HumanBodyBones.Head,
        HumanBodyBones.LeftShoulder,
        HumanBodyBones.LeftUpperArm,
        HumanBodyBones.LeftLowerArm,
        HumanBodyBones.LeftHand,
        HumanBodyBones.RightShoulder,
        HumanBodyBones.RightUpperArm,
        HumanBodyBones.RightLowerArm,
        HumanBodyBones.RightHand,
        HumanBodyBones.LeftUpperLeg,
        HumanBodyBones.LeftLowerLeg,
        HumanBodyBones.LeftFoot,
        HumanBodyBones.LeftToes,
        HumanBodyBones.RightUpperLeg,
        HumanBodyBones.RightLowerLeg,
        HumanBodyBones.RightFoot,
        HumanBodyBones.RightToes,
    };

    static readonly int SpeedHash = Animator.StringToHash("Speed");
    static readonly int MotionSpeedHash = Animator.StringToHash("MotionSpeed");
    static readonly int GroundedHash = Animator.StringToHash("Grounded");
    static readonly int JumpHash = Animator.StringToHash("Jump");
    static readonly int FreeFallHash = Animator.StringToHash("FreeFall");
    static readonly int ShotingHash = Animator.StringToHash("Shoting");

    readonly Character owner;
    readonly Animator animator;
    readonly CharacterController controller;
    readonly RigBuilder rigBuilder;
    readonly Rig[] characterRigs;
    readonly Rig grenkaRig;
    readonly int groundMask;

    readonly Transform hips;
    readonly Transform head;
    readonly BoneBind hipsBind;
    readonly BoneBind[] spineBinds;
    readonly BoneBind[] headBinds;
    readonly IKLimb leftLeg;
    readonly IKLimb rightLeg;
    readonly IKLimb leftArm;
    readonly IKLimb rightArm;
    readonly Transform[] blendBones;
    readonly Quaternion[] ragdollLocalRots;
    readonly Quaternion[] animLocalRots;
    readonly float[] savedRigWeights;

    readonly float standingHipsHeight;
    readonly float standingAnkleHeight;
    readonly float rigScale;
    readonly float footLength;
    readonly bool initialized;

    // Per-recovery runtime state
    PostureType posture;
    float sideSign;
    float duration;
    float elapsed;
    float shakeFreq;
    float shakeAmp;
    Quaternion targetRootRot;
    Vector3 ragdollHipsPos;
    Quaternion ragdollHipsRot;
    Vector3 startGroundPos;
    float targetGroundY;
    Vector3 lFootStartWorld;
    Vector3 rFootStartWorld;
    Vector3 lHandStartWorld;
    Vector3 rHandStartWorld;
    Vector3 lFootPlantXZ;
    Vector3 rFootPlantXZ;
    Vector3 lHandPlantXZ;
    Vector3 rHandPlantXZ;
    AnimatorCullingMode savedCullingMode;
    float savedArmLayerWeight;
    bool animBlendStarted;

    public bool IsSupported => initialized;
    public bool IsPlaying { get; private set; }

    public RagdollRecovery(
        Character owner,
        Animator animator,
        CharacterController controller,
        Rig[] characterRigs,
        Rig grenkaRig)
    {
        this.owner = owner;
        this.animator = animator;
        this.controller = controller;
        this.characterRigs = characterRigs;
        this.grenkaRig = grenkaRig;
        groundMask = LayerMask.GetMask("Ground") | (1 << Legacy.Voxel.VoxelFragment.FragmentLayer);

        if (!animator || !animator.isHuman)
            return;

        // Evaluate Idle frame 0 once so bind offsets reflect standing Idle rather than rest/prefab twist.
        bool wasEnabled = animator.enabled;
        animator.enabled = true;
        animator.Update(0f);
        if (!wasEnabled)
            animator.enabled = false;

        hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        head = animator.GetBoneTransform(HumanBodyBones.Head);
        if (!hips || !head)
            return;

        Transform root = owner.transform;
        Quaternion rootRot = root.rotation;

        hipsBind = new BoneBind
        {
            transform = hips,
            anatOffset = Quaternion.Inverse(rootRot) * hips.rotation
        };

        spineBinds = CollectChain(animator, rootRot,
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest);
        headBinds = CollectChain(animator, rootRot,
            HumanBodyBones.Neck, HumanBodyBones.Head);

        leftLeg = IKLimb.Create(animator, root,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, root.forward);
        rightLeg = IKLimb.Create(animator, root,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, root.forward);
        leftArm = IKLimb.Create(animator, root,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, -root.forward);
        rightArm = IKLimb.Create(animator, root,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, -root.forward);

        if (!leftLeg.Valid || !rightLeg.Valid || !leftArm.Valid || !rightArm.Valid)
            return;

        standingHipsHeight = Mathf.Max(0.55f, hips.position.y - root.position.y);
        standingAnkleHeight = Mathf.Max(0.08f,
            0.5f * (leftLeg.tip.position.y + rightLeg.tip.position.y) - root.position.y);
        rigScale = standingHipsHeight / 0.96f;
        footLength = 0.14f * rigScale;

        var boneList = new List<Transform>(BlendBoneIds.Length);
        var seen = new HashSet<Transform> { hips };
        for (int i = 0; i < BlendBoneIds.Length; i++)
        {
            var t = animator.GetBoneTransform(BlendBoneIds[i]);
            if (t && seen.Add(t))
                boneList.Add(t);
        }
        blendBones = boneList.ToArray();
        ragdollLocalRots = new Quaternion[blendBones.Length];
        animLocalRots = new Quaternion[blendBones.Length];

        rigBuilder = animator.GetComponent<RigBuilder>();
        if (rigBuilder && rigBuilder.layers != null)
            savedRigWeights = new float[rigBuilder.layers.Count];

        initialized = true;
    }

    static BoneBind[] CollectChain(Animator anim, Quaternion rootRot, params HumanBodyBones[] ids)
    {
        var list = new List<BoneBind>(ids.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            var t = anim.GetBoneTransform(ids[i]);
            if (!t) continue;
            list.Add(new BoneBind
            {
                transform = t,
                anatOffset = Quaternion.Inverse(rootRot) * t.rotation
            });
        }
        return list.ToArray();
    }

    public bool BeginWakeUp()
    {
        if (!initialized)
            return false;

        Vector3 pelvisPos = hips.position;
        DetectPostureAndFacing(pelvisPos);

        // Snapshot exact ragdoll state before touching root or bodyparts.
        ragdollHipsPos = pelvisPos;
        ragdollHipsRot = hips.rotation;
        lFootStartWorld = leftLeg.tip.position;
        rFootStartWorld = rightLeg.tip.position;
        lHandStartWorld = leftArm.tip.position;
        rHandStartWorld = rightArm.tip.position;
        for (int i = 0; i < blendBones.Length; i++)
            ragdollLocalRots[i] = blendBones[i].localRotation;

        float groundY = SampleGroundY(pelvisPos, pelvisPos.y - 0.15f * rigScale, -0.8f * rigScale, 0.5f * rigScale);
        startGroundPos = new Vector3(pelvisPos.x, groundY, pelvisPos.z);

        // Choose asymmetry and per-character timing variation.
        sideSign = UnityEngine.Random.value < 0.5f ? -1f : 1f;
        if (posture == PostureType.SideLeft) sideSign = -1f;
        else if (posture == PostureType.SideRight) sideSign = 1f;

        duration = posture == PostureType.Supine
            ? UnityEngine.Random.Range(1.50f, 1.72f)
            : UnityEngine.Random.Range(1.36f, 1.56f);
        shakeFreq = UnityEngine.Random.Range(13f, 17f);
        shakeAmp = UnityEngine.Random.Range(9f, 14f);

        // Precompute anchor points in world XZ for planted support limbs.
        lFootPlantXZ = startGroundPos + targetRootRot * new Vector3(-0.17f * rigScale, 0f, -0.08f * rigScale);
        rFootPlantXZ = startGroundPos + targetRootRot * new Vector3( 0.17f * rigScale, 0f, -0.08f * rigScale);
        lHandPlantXZ = startGroundPos + targetRootRot * new Vector3(-0.24f * rigScale, 0f,
            posture == PostureType.Supine ? -0.05f * rigScale : 0.24f * rigScale);
        rHandPlantXZ = startGroundPos + targetRootRot * new Vector3( 0.28f * rigScale, 0f,
            posture == PostureType.Supine ? -0.05f * rigScale : 0.24f * rigScale);

        float endLFootY = SampleGroundY(startGroundPos + targetRootRot * leftLeg.idleLocalPos, groundY, -0.55f * rigScale, 0.55f * rigScale);
        float endRFootY = SampleGroundY(startGroundPos + targetRootRot * rightLeg.idleLocalPos, groundY, -0.55f * rigScale, 0.55f * rigScale);
        targetGroundY = Mathf.Max(groundY, 0.5f * (endLFootY + endRFootY));

        if (controller)
            controller.enabled = false;
        owner.transform.SetPositionAndRotation(startGroundPos, targetRootRot);
        if (animator.transform != owner.transform)
            animator.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        if (controller)
        {
            controller.enabled = true;
            controller.detectCollisions = false;
        }

        if (owner.bodyparts != null)
        {
            for (int i = 0; i < owner.bodyparts.Length; i++)
            {
                if (owner.bodyparts[i])
                    owner.bodyparts[i].isKinematic = true;
            }
        }

        SuppressRigsAndLayers();

        // Keep Animator disabled during active procedural IK phase; re-enable at BlendOutStartNorm.
        savedCullingMode = animator.cullingMode;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.enabled = false;

        elapsed = 0f;
        animBlendStarted = false;
        IsPlaying = true;

        EvaluateFrame(0f);
        return true;
    }

    public void TickUpdate(float deltaTime)
    {
        if (!IsPlaying)
            return;

        elapsed += deltaTime;
        float norm = Mathf.Clamp01(elapsed / duration);

        if (norm >= BlendOutStartNorm && !animBlendStarted)
        {
            animBlendStarted = true;
            animator.enabled = true;
            animator.SetBool(GroundedHash, true);
            animator.SetBool(JumpHash, false);
            animator.SetBool(FreeFallHash, false);
            animator.SetBool(ShotingHash, false);
            animator.SetFloat(SpeedHash, 0f);
            animator.SetFloat(MotionSpeedHash, 1f);
            animator.Play("Idle Walk Run Blend", 0, 0f);
            animator.Update(0f);
        }

        if (animBlendStarted && animator.layerCount > 1)
        {
            float armWeight = Mathf.SmoothStep(0f, savedArmLayerWeight,
                Mathf.InverseLerp(ArmLayerFadeStart, ArmLayerFadeEnd, norm));
            animator.SetLayerWeight(1, armWeight);
        }
    }

    /// <summary>
    /// Runs in LateUpdate after Animator evaluation (when active during blend-out).
    /// Returns true on the frame recovery completes.
    /// </summary>
    public bool TickLateUpdate()
    {
        if (!IsPlaying)
            return false;

        if (animator.transform != owner.transform)
            animator.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);

        float norm = Mathf.Clamp01(elapsed / duration);
        EvaluateFrame(norm);

        if (norm >= 1f)
        {
            Complete();
            return true;
        }
        return false;
    }

    public void Cancel()
    {
        if (!IsPlaying)
            return;

        IsPlaying = false;
        RestoreAnimatorAndRigs(restoreToIdle: false);
    }

    void Complete()
    {
        IsPlaying = false;
        RestoreAnimatorAndRigs(restoreToIdle: true);
    }

    void EvaluateFrame(float norm)
    {
        // During blend-out, capture live Animator Idle pose before procedural solver writes to bones.
        Vector3 animHipsPos = Vector3.zero;
        Quaternion animHipsRot = Quaternion.identity;
        if (animBlendStarted)
        {
            animHipsPos = hips.position;
            animHipsRot = hips.rotation;
            for (int i = 0; i < blendBones.Length; i++)
                animLocalRots[i] = blendBones[i].localRotation;
        }

        // Smoothly adjust root Y toward real standing voxel height under planted feet.
        float standRootBlend = SmootherStep(Mathf.InverseLerp(0.45f, 0.90f, norm));
        Vector3 rootPos = startGroundPos;
        rootPos.y = Mathf.Lerp(startGroundPos.y, targetGroundY, standRootBlend);
        owner.transform.SetPositionAndRotation(rootPos, targetRootRot);
        if (animator.transform != owner.transform)
            animator.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);

        SolveProceduralPose(norm, rootPos);

        // Blend-in from exact ragdoll snapshot so t=0 has zero pop.
        if (elapsed < BlendInDuration)
        {
            float alpha = SmootherStep(elapsed / BlendInDuration);
            hips.position = Vector3.Lerp(ragdollHipsPos, hips.position, alpha);
            hips.rotation = Quaternion.Slerp(ragdollHipsRot, hips.rotation, alpha);
            for (int i = 0; i < blendBones.Length; i++)
                blendBones[i].localRotation = Quaternion.Slerp(ragdollLocalRots[i], blendBones[i].localRotation, alpha);
        }

        // Blend-out smoothly into live Animator Idle pose.
        if (animBlendStarted)
        {
            float beta = SmootherStep(Mathf.InverseLerp(BlendOutStartNorm, 1f, norm));
            hips.position = Vector3.Lerp(hips.position, animHipsPos, beta);
            hips.rotation = Quaternion.Slerp(hips.rotation, animHipsRot, beta);
            for (int i = 0; i < blendBones.Length; i++)
                blendBones[i].localRotation = Quaternion.Slerp(blendBones[i].localRotation, animLocalRots[i], beta);
        }
    }

    void SolveProceduralPose(float u, Vector3 rootPos)
    {
        float groundY = rootPos.y;
        Vector3 f = targetRootRot * Vector3.forward;
        Vector3 r = targetRootRot * Vector3.right;
        Vector3 up = Vector3.up;

        // Shared standing targets derived from actual calibrated Idle pose
        Vector3 lFootIdleW = rootPos + targetRootRot * leftLeg.idleLocalPos;
        Vector3 rFootIdleW = rootPos + targetRootRot * rightLeg.idleLocalPos;
        Vector3 lHandIdleW = rootPos + targetRootRot * leftArm.idleLocalPos;
        Vector3 rHandIdleW = rootPos + targetRootRot * rightArm.idleLocalPos;

        float hipsPitch, hipsRoll, hipsYaw;
        float spinePitch, spineRoll, spineYaw;
        float headPitch, headRoll, headYaw;
        Vector3 hipsLocalOffset;
        Vector3 lFootTarget, rFootTarget;
        Vector3 lHandTarget, rHandTarget;
        Vector3 lKneePole, rKneePole;
        Vector3 lElbowPole, rElbowPole;
        float lHeelLift = 0f, rHeelLift = 0f;

        // Post-explosion head-shake concussion tremor
        float shake = BlastShake(u, 0.05f, 0.24f, shakeAmp, shakeFreq)
                    + BlastShake(u, 0.72f, 0.90f, shakeAmp * 0.5f, shakeFreq * 1.1f);

        if (posture == PostureType.Supine)
        {
            // Supine: t=0 head at -Z, feet at +Z, chest facing +Y.
            // Always roll slightly onto left hip (+roll) so unarmed left hand plants onto voxel terrain
            // while right weapon-hand swings forward as counterbalance.
            float pCrunch = SmootherStep(Mathf.InverseLerp(0.00f, 0.35f, u));
            float pRoll   = Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.14f, 0.72f, u)) * Mathf.PI);
            float pSit    = SmootherStep(Mathf.InverseLerp(0.18f, 0.62f, u));
            float pStand  = SmootherStep(Mathf.InverseLerp(0.56f, 0.88f, u));
            float overshoot = Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.76f, 0.98f, u)) * Mathf.PI) * 0.03f;

            hipsLocalOffset = new Vector3(
                -0.07f * rigScale * pRoll,
                Mathf.Lerp(0.135f * rigScale, standingHipsHeight * 0.44f, pSit) * (1f - pStand)
                    + (standingHipsHeight + overshoot * rigScale) * pStand,
                -0.06f * rigScale * Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.40f, 0.85f, u)) * Mathf.PI));

            hipsPitch = Mathf.Lerp(-86f, 26f, pSit) * (1f - pStand) + 3f * pStand;
            hipsRoll  = 40f * pRoll;
            hipsYaw   = sideSign * 12f * pRoll - 4f * pStand;

            spinePitch = 26f * Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.10f, 0.82f, u)) * Mathf.PI) + 2f * pStand;
            spineRoll  = -12f * pRoll;
            spineYaw   = -sideSign * 10f * pRoll + 4f * pStand;

            headPitch = 30f * pCrunch * (1f - pStand) - 4f * pStand;
            headRoll  = -8f * pRoll;
            headYaw   = shake;

            // Feet pull back from +Z toward hips and plant on voxel surface
            Vector3 lFootCrouch = rootPos + r * (-0.18f * rigScale) + f * (0.14f * rigScale);
            Vector3 rFootCrouch = rootPos + r * ( 0.18f * rigScale) + f * (0.20f * rigScale);
            lFootCrouch.y = SampleGroundY(lFootCrouch, groundY, -0.55f * rigScale, 0.55f * rigScale) + standingAnkleHeight;
            rFootCrouch.y = SampleGroundY(rFootCrouch, groundY, -0.55f * rigScale, 0.55f * rigScale) + standingAnkleHeight;

            float pPull = SmootherStep(Mathf.InverseLerp(0.05f, 0.44f, u));
            lFootTarget = Vector3.Lerp(lFootStartWorld, lFootCrouch, pPull);
            lFootTarget = Vector3.Lerp(lFootTarget, lFootIdleW, pStand);
            rFootTarget = Vector3.Lerp(rFootStartWorld, rFootCrouch, pPull);
            rFootTarget = Vector3.Lerp(rFootTarget, rFootIdleW, pStand);

            lHeelLift = Mathf.Lerp(0f, 12f, pRoll) * (1f - pStand);
            rHeelLift = Mathf.Lerp(0f, 8f, pRoll) * (1f - pStand);

            // Left hand pushes off ground beside hip; right hand (with weapon) swings forward for balance!
            Vector3 lBracePos = rootPos + r * (-0.34f * rigScale) + f * (-0.06f * rigScale);
            lBracePos.y = SampleGroundY(lBracePos, groundY, -0.45f * rigScale, 0.55f * rigScale) + 0.055f * rigScale;
            Vector3 rSwingPos = rootPos + r * (0.26f * rigScale) + f * (0.36f * rigScale) + up * (0.46f * rigScale);
            rSwingPos.y = Mathf.Max(rSwingPos.y, SampleGroundY(rSwingPos, groundY, -0.4f, 0.5f) + 0.14f * rigScale);

            float pArmPlant = SmootherStep(Mathf.InverseLerp(0.08f, 0.34f, u));
            float pArmRelease = SmootherStep(Mathf.InverseLerp(0.56f, 0.88f, u));
            lHandTarget = Vector3.Lerp(Vector3.Lerp(lHandStartWorld, lBracePos, pArmPlant), lHandIdleW, pArmRelease);
            rHandTarget = Vector3.Lerp(Vector3.Lerp(rHandStartWorld, rSwingPos, pArmPlant), rHandIdleW, pArmRelease);

            lKneePole = f * 0.85f + up * 0.45f - r * 0.25f;
            rKneePole = f * 0.85f + up * 0.45f + r * 0.25f;
            lElbowPole = -f * 0.65f + up * 0.45f - r * 0.55f;
            rElbowPole = -f * 0.50f + up * 0.25f + r * 0.55f;
        }
        else if (posture == PostureType.Prone)
        {
            // Prone: t=0 head at +Z, feet at -Z, chest facing -Y.
            // Phase 1 (0..0.20): dazed head lift, slide left palm under shoulder onto voxel block.
            // Phase 2 (0.20..0.58): push torso up while pulling lead leg forward into half-kneel/lunge on terrain.
            // Phase 3 (0.58..0.88): rear leg steps up, arms clear terrain, stand with weight inertia.
            float pPush  = SmootherStep(Mathf.InverseLerp(0.14f, 0.54f, u));
            float pStand = SmootherStep(Mathf.InverseLerp(0.54f, 0.88f, u));
            float pRoll  = Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.18f, 0.72f, u)) * Mathf.PI);
            float overshoot = Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.76f, 0.98f, u)) * Mathf.PI) * 0.03f;

            hipsLocalOffset = new Vector3(
                -sideSign * 0.06f * rigScale * pRoll,
                Mathf.Lerp(0.135f * rigScale, standingHipsHeight * 0.50f, pPush) * (1f - pStand)
                    + (standingHipsHeight + overshoot * rigScale) * pStand,
                -0.12f * rigScale * pRoll);

            hipsPitch = Mathf.Lerp(88f, 34f, pPush) * (1f - pStand) + 3f * pStand;
            hipsRoll  = -sideSign * 14f * pRoll;
            hipsYaw   = sideSign * 10f * pRoll - 4f * pStand;

            spinePitch = -14f * Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.12f, 0.52f, u)) * Mathf.PI)
                       + 18f * Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.45f, 0.88f, u)) * Mathf.PI) + 2f * pStand;
            spineRoll  = sideSign * 8f * pRoll;
            spineYaw   = sideSign * 8f * pRoll + 4f * pStand;

            headPitch = -32f * pPush * (1f - pStand) - 4f * pStand;
            headRoll  = 0f;
            headYaw   = shake;

            // Right leg leads first if sideSign > 0, else left leg leads
            bool rightLeads = sideSign > 0f;
            Vector3 lKneeFoot = rootPos + r * (-0.17f * rigScale) + f * ((rightLeads ? 0.22f : 0.02f) * rigScale);
            Vector3 rKneeFoot = rootPos + r * ( 0.17f * rigScale) + f * ((rightLeads ? 0.02f : 0.22f) * rigScale);
            lKneeFoot.y = SampleGroundY(lKneeFoot, groundY, -0.55f * rigScale, 0.55f * rigScale) + standingAnkleHeight;
            rKneeFoot.y = SampleGroundY(rKneeFoot, groundY, -0.55f * rigScale, 0.55f * rigScale) + standingAnkleHeight;

            float pLead = SmootherStep(Mathf.InverseLerp(0.24f, 0.62f, u));
            float pTrail = SmootherStep(Mathf.InverseLerp(0.44f, 0.78f, u));
            float leadArc = Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.24f, 0.62f, u)) * Mathf.PI) * 0.16f * rigScale;
            float trailArc = Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.44f, 0.78f, u)) * Mathf.PI) * 0.16f * rigScale;

            lFootTarget = Vector3.Lerp(lFootStartWorld, lKneeFoot, rightLeads ? pTrail : pLead);
            lFootTarget.y += (rightLeads ? trailArc : leadArc);
            lFootTarget = Vector3.Lerp(lFootTarget, lFootIdleW, pStand);

            rFootTarget = Vector3.Lerp(rFootStartWorld, rKneeFoot, rightLeads ? pLead : pTrail);
            rFootTarget.y += (rightLeads ? leadArc : trailArc);
            rFootTarget = Vector3.Lerp(rFootTarget, rFootIdleW, pStand);

            lHeelLift = Mathf.Lerp(55f, 0f, pStand);
            rHeelLift = Mathf.Lerp(55f, 0f, pStand);

            // Left palm plants solidly under shoulder on real voxel surface; right arm braces safely
            Vector3 lPalmPos = rootPos + r * (-0.24f * rigScale) + f * (0.24f * rigScale);
            lPalmPos.y = SampleGroundY(lPalmPos, groundY, -0.45f * rigScale, 0.55f * rigScale) + 0.055f * rigScale;
            Vector3 rBracePos = rootPos + r * (0.28f * rigScale) + f * (0.22f * rigScale);
            rBracePos.y = SampleGroundY(rBracePos, groundY, -0.45f * rigScale, 0.55f * rigScale) + 0.135f * rigScale;

            float pHandPlant = SmootherStep(Mathf.InverseLerp(0.05f, 0.25f, u));
            float pHandLift  = SmootherStep(Mathf.InverseLerp(0.52f, 0.88f, u));
            lHandTarget = Vector3.Lerp(Vector3.Lerp(lHandStartWorld, lPalmPos, pHandPlant), lHandIdleW, pHandLift);
            rHandTarget = Vector3.Lerp(Vector3.Lerp(rHandStartWorld, rBracePos, pHandPlant), rHandIdleW, pHandLift);

            lKneePole = f * 0.90f + up * 0.35f - r * 0.25f;
            rKneePole = f * 0.90f + up * 0.35f + r * 0.25f;
            lElbowPole = -f * 0.55f + up * 0.55f - r * 0.55f;
            rElbowPole = -f * 0.55f + up * 0.55f + r * 0.55f;
        }
        else
        {
            // Side-Lying (SideLeft: sideSign=-1, roll=+86; SideRight: sideSign=+1, roll=-86)
            // Phase 1 (0..0.24): head lifts, left palm plants on voxel surface in front of chest, top leg steps forward.
            // Phase 2 (0.24..0.60): roll onto prone/crouch pushing off left hand, plant second leg.
            // Phase 3 (0.60..0.88): rise to stand.
            float rollStart = posture == PostureType.SideLeft ? 86f : -86f;
            float pRollOut = SmootherStep(Mathf.InverseLerp(0.14f, 0.62f, u));
            float pStand   = SmootherStep(Mathf.InverseLerp(0.54f, 0.88f, u));
            float overshoot = Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(0.76f, 0.98f, u)) * Mathf.PI) * 0.03f;

            hipsLocalOffset = new Vector3(
                0f,
                Mathf.Lerp(0.16f * rigScale, standingHipsHeight * 0.48f, pRollOut) * (1f - pStand)
                    + (standingHipsHeight + overshoot * rigScale) * pStand,
                0f);

            hipsPitch = Mathf.Lerp(84f, 30f, pRollOut) * (1f - pStand) + 3f * pStand;
            hipsRoll  = Mathf.Lerp(rollStart, 0f, pRollOut) * (1f - pStand);
            hipsYaw   = sideSign * 10f * Mathf.Sin(pRollOut * Mathf.PI) - 4f * pStand;

            spinePitch = -10f * Mathf.Sin(pRollOut * Mathf.PI) + 16f * Mathf.Sin(pStand * Mathf.PI) + 2f * pStand;
            spineRoll  = -hipsRoll * 0.25f;
            spineYaw   = 4f * pStand;

            headPitch = -24f * pRollOut * (1f - pStand) - 4f * pStand;
            headRoll  = -hipsRoll * 0.35f;
            headYaw   = shake;

            bool leftSide = (posture == PostureType.SideLeft);
            Vector3 lPlant = rootPos + r * (-0.17f * rigScale) + f * ((leftSide ? 0.16f : 0.02f) * rigScale);
            Vector3 rPlant = rootPos + r * ( 0.17f * rigScale) + f * ((leftSide ? 0.02f : 0.16f) * rigScale);
            lPlant.y = SampleGroundY(lPlant, groundY, -0.55f * rigScale, 0.55f * rigScale) + standingAnkleHeight;
            rPlant.y = SampleGroundY(rPlant, groundY, -0.55f * rigScale, 0.55f * rigScale) + standingAnkleHeight;

            float pTopStep = SmootherStep(Mathf.InverseLerp(0.16f, 0.52f, u));
            float pBotStep = SmootherStep(Mathf.InverseLerp(0.38f, 0.72f, u));
            lFootTarget = Vector3.Lerp(Vector3.Lerp(lFootStartWorld, lPlant, leftSide ? pBotStep : pTopStep), lFootIdleW, pStand);
            rFootTarget = Vector3.Lerp(Vector3.Lerp(rFootStartWorld, rPlant, leftSide ? pTopStep : pBotStep), rFootIdleW, pStand);
            lHeelLift = Mathf.Lerp(25f, 0f, pStand);
            rHeelLift = Mathf.Lerp(25f, 0f, pStand);

            Vector3 lPalmPos = rootPos + r * (-0.23f * rigScale) + f * (0.26f * rigScale);
            lPalmPos.y = SampleGroundY(lPalmPos, groundY, -0.45f * rigScale, 0.55f * rigScale) + 0.055f * rigScale;
            Vector3 rBracePos = rootPos + r * (0.26f * rigScale) + f * (0.26f * rigScale);
            rBracePos.y = SampleGroundY(rBracePos, groundY, -0.45f * rigScale, 0.55f * rigScale) + 0.135f * rigScale;

            float pHandPlant = SmootherStep(Mathf.InverseLerp(0.06f, 0.28f, u));
            float pHandLift  = SmootherStep(Mathf.InverseLerp(0.52f, 0.88f, u));
            lHandTarget = Vector3.Lerp(Vector3.Lerp(lHandStartWorld, lPalmPos, pHandPlant), lHandIdleW, pHandLift);
            rHandTarget = Vector3.Lerp(Vector3.Lerp(rHandStartWorld, rBracePos, pHandPlant), rHandIdleW, pHandLift);

            Vector3 sideOut = leftSide ? r : -r;
            lKneePole = Vector3.Lerp(sideOut * 0.6f + up * 0.5f, f * 0.9f + up * 0.35f - r * 0.25f, pRollOut);
            rKneePole = Vector3.Lerp(sideOut * 0.6f + up * 0.5f, f * 0.9f + up * 0.35f + r * 0.25f, pRollOut);
            lElbowPole = -f * 0.55f + up * 0.55f - r * 0.55f;
            rElbowPole = -f * 0.55f + up * 0.55f + r * 0.55f;
        }

        // Apply hips world position & anatomical rotation
        Quaternion anatFrame = targetRootRot *
            Quaternion.AngleAxis(hipsYaw, Vector3.up) *
            Quaternion.AngleAxis(hipsRoll, Vector3.forward) *
            Quaternion.AngleAxis(hipsPitch, Vector3.right);

        hips.position = rootPos + targetRootRot * hipsLocalOffset;
        hips.rotation = anatFrame * hipsBind.anatOffset;

        // Distribute spine bend across Spine / Chest / UpperChest
        Quaternion curAnat = anatFrame;
        if (spineBinds.Length > 0)
        {
            float inv = 1f / spineBinds.Length;
            for (int i = 0; i < spineBinds.Length; i++)
            {
                float w = spineBinds.Length == 3 ? (i == 0 ? 0.25f : i == 1 ? 0.35f : 0.40f) : inv;
                curAnat = curAnat
                    * Quaternion.AngleAxis(spineYaw * w, Vector3.up)
                    * Quaternion.AngleAxis(spineRoll * w, Vector3.forward)
                    * Quaternion.AngleAxis(spinePitch * w, Vector3.right);
                spineBinds[i].transform.rotation = curAnat * spineBinds[i].anatOffset;
            }
        }

        // Distribute neck / head bend
        if (headBinds.Length > 0)
        {
            float inv = 1f / headBinds.Length;
            for (int i = 0; i < headBinds.Length; i++)
            {
                float w = headBinds.Length == 2 ? (i == 0 ? 0.40f : 0.60f) : inv;
                curAnat = curAnat
                    * Quaternion.AngleAxis(headYaw * w, Vector3.up)
                    * Quaternion.AngleAxis(headRoll * w, Vector3.forward)
                    * Quaternion.AngleAxis(headPitch * w, Vector3.right);
                headBinds[i].transform.rotation = curAnat * headBinds[i].anatOffset;
            }
        }

        // Raise ankle slightly when heel lifts off toes so toes stay on floor
        Vector3 lAnkleSolve = lFootTarget + up * (footLength * Mathf.Sin(Mathf.Deg2Rad * Mathf.Clamp(lHeelLift, 0f, 65f)) * 0.6f);
        Vector3 rAnkleSolve = rFootTarget + up * (footLength * Mathf.Sin(Mathf.Deg2Rad * Mathf.Clamp(rHeelLift, 0f, 65f)) * 0.6f);

        Quaternion lFootAnat = targetRootRot * Quaternion.AngleAxis(lHeelLift, Vector3.right);
        Quaternion rFootAnat = targetRootRot * Quaternion.AngleAxis(rHeelLift, Vector3.right);
        leftLeg.Solve(lAnkleSolve, lKneePole, lFootAnat);
        rightLeg.Solve(rAnkleSolve, rKneePole, rFootAnat);

        // Hand orientations: flat palm down facing forward during push-off, smoothly back to Idle grip
        float handPushWeight = 1f - SmootherStep(Mathf.InverseLerp(0.50f, 0.85f, u));
        Quaternion lHandPushAnat = targetRootRot
            * Quaternion.AngleAxis(85f, Vector3.up)
            * Quaternion.AngleAxis(-90f, Vector3.forward);
        Quaternion rHandPushAnat = targetRootRot
            * Quaternion.AngleAxis(-30f, Vector3.up)
            * Quaternion.AngleAxis(35f, Vector3.forward);
        Quaternion lHandAnat = Quaternion.Slerp(targetRootRot, lHandPushAnat, handPushWeight);
        Quaternion rHandAnat = Quaternion.Slerp(targetRootRot, rHandPushAnat, handPushWeight);
        leftArm.Solve(lHandTarget, lElbowPole, lHandAnat);
        rightArm.Solve(rHandTarget, rElbowPole, rHandAnat);
    }

    void DetectPostureAndFacing(Vector3 pelvisPos)
    {
        Transform chestT = spineBinds.Length > 0 ? spineBinds[spineBinds.Length - 1].transform : head;
        Vector3 spineUp = chestT.position - pelvisPos;
        if (spineUp.sqrMagnitude < 1e-4f)
            spineUp = owner.transform.up;
        spineUp.Normalize();

        Vector3 shoulderSpan = rightArm.upper.position - leftArm.upper.position;
        Vector3 thighSpan = rightLeg.upper.position - leftLeg.upper.position;
        Vector3 torsoRight = shoulderSpan.sqrMagnitude >= thighSpan.sqrMagnitude ? shoulderSpan : thighSpan;
        if (torsoRight.sqrMagnitude < 1e-4f)
            torsoRight = owner.transform.right;
        torsoRight.Normalize();

        // Cross(Right, Up) = Chest Forward in Unity's left-handed frame.
        Vector3 chestFront = Vector3.Cross(torsoRight, spineUp);
        if (chestFront.sqrMagnitude < 1e-4f)
            chestFront = owner.transform.forward;
        chestFront.Normalize();

        Vector3 headToHipsXZ = Vector3.ProjectOnPlane(pelvisPos - head.position, Vector3.up);
        Vector3 hipsToHeadXZ = -headToHipsXZ;
        Vector3 facingXZ;

        if (chestFront.y > 0.35f)
        {
            posture = PostureType.Supine;
            facingXZ = headToHipsXZ.sqrMagnitude > 0.04f
                ? headToHipsXZ
                : Vector3.ProjectOnPlane(chestFront, Vector3.up);
        }
        else if (chestFront.y < -0.35f)
        {
            posture = PostureType.Prone;
            facingXZ = hipsToHeadXZ.sqrMagnitude > 0.04f
                ? hipsToHeadXZ
                : Vector3.ProjectOnPlane(-chestFront, Vector3.up);
        }
        else
        {
            posture = torsoRight.y >= 0f ? PostureType.SideLeft : PostureType.SideRight;
            facingXZ = hipsToHeadXZ.sqrMagnitude > 0.04f
                ? hipsToHeadXZ
                : Vector3.ProjectOnPlane(chestFront, Vector3.up);
        }

        if (facingXZ.sqrMagnitude < 1e-4f)
            facingXZ = Vector3.ProjectOnPlane(owner.transform.forward, Vector3.up);
        if (facingXZ.sqrMagnitude < 1e-4f)
            facingXZ = Vector3.forward;

        targetRootRot = Quaternion.LookRotation(facingXZ.normalized, Vector3.up);
    }

    float SampleGroundY(Vector3 worldXZ, float fallbackY, float minDelta, float maxDelta)
    {
        Vector3 origin = new Vector3(worldXZ.x, fallbackY + 0.85f, worldXZ.z);
        float maxDist = 1.9f;
        if (Physics.Raycast(origin, Vector3.down, out var hit, maxDist, groundMask, QueryTriggerInteraction.Ignore))
            return Mathf.Clamp(hit.point.y, fallbackY + minDelta, fallbackY + maxDelta);

        if (Physics.SphereCast(origin, 0.16f, Vector3.down, out hit, maxDist, groundMask, QueryTriggerInteraction.Ignore))
            return Mathf.Clamp(hit.point.y, fallbackY + minDelta, fallbackY + maxDelta);

        return fallbackY;
    }

    static float BlastShake(float u, float start, float end, float ampDeg, float freq)
    {
        if (u < start || u > end) return 0f;
        float t = (u - start) / (end - start);
        float env = Mathf.Pow(Mathf.Sin(t * Mathf.PI), 1.5f);
        return ampDeg * env * Mathf.Sin(t * freq);
    }

    static float SmootherStep(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    void SuppressRigsAndLayers()
    {
        if (animator.layerCount > 1)
        {
            savedArmLayerWeight = animator.GetLayerWeight(1);
            animator.SetLayerWeight(1, 0f);
        }
        if (animator.layerCount > 2)
            animator.SetLayerWeight(2, 0f);

        if (rigBuilder && savedRigWeights != null)
        {
            int count = Mathf.Min(rigBuilder.layers.Count, savedRigWeights.Length);
            for (int i = 0; i < count; i++)
            {
                var rig = rigBuilder.layers[i].rig;
                if (!rig) continue;
                savedRigWeights[i] = rig.weight;
                rig.weight = 0f;
            }
        }

        if (characterRigs != null)
        {
            for (int i = 0; i < characterRigs.Length; i++)
            {
                if (characterRigs[i])
                    characterRigs[i].weight = 0f;
            }
        }

        if (grenkaRig)
            grenkaRig.weight = 0f;
    }

    void RestoreAnimatorAndRigs(bool restoreToIdle)
    {
        if (!animator)
            return;

        animator.cullingMode = savedCullingMode;

        if (animator.layerCount > 1)
            animator.SetLayerWeight(1, savedArmLayerWeight);

        if (rigBuilder && savedRigWeights != null)
        {
            int count = Mathf.Min(rigBuilder.layers.Count, savedRigWeights.Length);
            for (int i = 0; i < count; i++)
            {
                var rig = rigBuilder.layers[i].rig;
                if (!rig) continue;
                if (rig == grenkaRig)
                {
                    rig.weight = 0f;
                    continue;
                }
                rig.weight = savedRigWeights[i];
            }
        }

        if (!restoreToIdle && characterRigs != null)
        {
            for (int i = 0; i < characterRigs.Length; i++)
            {
                if (characterRigs[i])
                    characterRigs[i].weight = 0f;
            }
        }
    }
}
