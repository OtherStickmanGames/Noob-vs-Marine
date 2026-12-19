using UnityEngine;

/// <summary>
/// Adds subtle, low-frequency variation and per-shot recoil nuance on top of the
/// looped shooting clip so consecutive shots look similar without appearing mechanically identical.
/// </summary>
[DefaultExecutionOrder(100)]
public sealed class ShotMotionNoise : MonoBehaviour
{
    static readonly int ShotSpeedHash = Animator.StringToHash("ShotSpeed");

    [Header("Subtle Torso & Arms Variation")]
    [SerializeField] float pitchKickPerShot = 0.75f;
    [SerializeField] float yawJitterPerShot = 0.35f;
    [SerializeField] float rollJitterPerShot = 0.25f;
    [SerializeField] float recoilRecoveryRate = 10f;
    [SerializeField] float swayAmplitude = 0.55f;
    [SerializeField] float swayFrequency = 1.15f;
    [SerializeField, Range(0f, 1f)] float headStabilization = 0.55f;

    [Header("Subtle Weapon Kickback")]
    [SerializeField] float weaponKickPerShot = 0.008f;
    [SerializeField] float weaponMaxKick = 0.015f;
    [SerializeField] float weaponRecoveryRate = 16f;

    [Header("Cadence Modulation")]
    [SerializeField] float speedVariation = 0.07f;

    Character character;
    Animator animator;
    Transform chest;
    Transform upperChest;
    Transform head;
    Transform rightUpperArm;
    Transform leftUpperArm;
    Transform weapon;
    Vector3 weaponRecoilDirInHand = Vector3.up;

    bool hasShotSpeedParam;
    bool initialized;
    bool hasAppliedPose;

    float seedA, seedB, seedC;
    float timeOffset;
    float noiseWeight;
    float recoilPitch, recoilYaw, recoilRoll;
    float weaponKick;
    float speedImpulse;

    Quaternion lastChestDelta = Quaternion.identity;
    Quaternion lastUpperChestDelta = Quaternion.identity;
    Quaternion lastHeadDelta = Quaternion.identity;
    Quaternion lastRightArmDelta = Quaternion.identity;
    Quaternion lastLeftArmDelta = Quaternion.identity;
    Vector3 lastWeaponPosDelta;

    void Start()
    {
        character = GetComponent<Character>();
        if (!character) return;

        animator = GetComponent<Animator>();
        if (!animator) animator = GetComponentInChildren<Animator>();

        if (animator && animator.isHuman)
        {
            chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            upperChest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
            head = animator.GetBoneTransform(HumanBodyBones.Head);
            rightUpperArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            leftUpperArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        }

        if (animator)
        {
            var parameters = animator.parameters;
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].nameHash == ShotSpeedHash && parameters[i].type == AnimatorControllerParameterType.Float)
                {
                    hasShotSpeedParam = true;
                    break;
                }
            }
        }

        ResolveWeaponTransform();

        int id = Mathf.Abs(GetInstanceID());
        seedA = (id % 997) * 0.731f + 13.7f;
        seedB = ((id / 7) % 991) * 0.619f + 41.3f;
        seedC = ((id / 13) % 983) * 0.523f + 79.1f;
        timeOffset = (id % 509) * 0.11f;

        character.onShot += OnCharacterShot;
        character.onStunChange += OnStunChanged;
        initialized = true;
    }

    void ResolveWeaponTransform()
    {
        if (!character.RightHandBone || character.shotEffect == null || character.shotEffect.Length == 0 || !character.shotEffect[0])
            return;

        Transform muzzle = character.shotEffect[0].transform;
        Transform t = muzzle;
        while (t && t.parent != character.RightHandBone)
            t = t.parent;

        if (!t) return;
        weapon = t;

        Vector3 toMuzzle = muzzle.position - weapon.position;
        if (toMuzzle.sqrMagnitude > 0.0001f && weapon.parent)
            weaponRecoilDirInHand = -weapon.parent.InverseTransformDirection(toMuzzle.normalized);
    }

    void OnCharacterShot()
    {
        if (!isActiveAndEnabled || !character || character.IsStun || character.IsAnig)
            return;

        recoilPitch = Mathf.Min(recoilPitch + Random.Range(0.75f, 1.25f) * pitchKickPerShot, 2.0f);
        recoilYaw = Mathf.Clamp(recoilYaw + Random.Range(-1f, 1f) * yawJitterPerShot, -1.2f, 1.2f);
        recoilRoll = Mathf.Clamp(recoilRoll + Random.Range(-1f, 1f) * rollJitterPerShot, -0.9f, 0.9f);
        weaponKick = Mathf.Min(weaponKick + Random.Range(0.8f, 1.2f) * weaponKickPerShot, weaponMaxKick);
        speedImpulse = Random.Range(-speedVariation * 0.4f, speedVariation * 0.4f);
    }

    void OnStunChanged(bool stunned)
    {
        if (stunned)
            ResetAndRevert();
    }

    public void DetachWeapon()
    {
        if (hasAppliedPose && weapon)
            weapon.localPosition -= lastWeaponPosDelta;

        lastWeaponPosDelta = Vector3.zero;
        weaponKick = 0f;
        weapon = null;
    }

    void OnDisable()
    {
        ResetAndRevert();
    }

    void OnDestroy()
    {
        if (character)
        {
            character.onShot -= OnCharacterShot;
            character.onStunChange -= OnStunChanged;
        }
    }

    void Update()
    {
        // Revert before Animator/RigBuilder run so offscreen culling never accumulates bone offsets.
        RevertAppliedPose();

        if (!initialized || !character || !animator || !animator.enabled || character.IsStun || character.IsAnig)
        {
            ResetState();
            return;
        }

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        bool shooting = character.IsShot && !GameManager.IsGameplayInputBlocked;
        noiseWeight = Mathf.MoveTowards(noiseWeight, shooting ? 1f : 0f, dt * (shooting ? 8f : 5f));

        float decay = Mathf.Exp(-recoilRecoveryRate * dt);
        recoilPitch *= decay;
        recoilYaw *= decay;
        recoilRoll *= decay;
        speedImpulse *= Mathf.Exp(-6f * dt);
        weaponKick *= Mathf.Exp(-weaponRecoveryRate * dt);

        if (hasShotSpeedParam)
        {
            if (shooting)
            {
                float t = Time.time + timeOffset;
                float speedNoise = SampleSignedNoise(t * 1.2f, seedA);
                float targetSpeed = Mathf.Clamp(1f + speedNoise * speedVariation + speedImpulse, 0.9f, 1.1f);
                animator.SetFloat(ShotSpeedHash, targetSpeed);
            }
            else
            {
                animator.SetFloat(ShotSpeedHash, 1f);
            }
        }
    }

    void LateUpdate()
    {
        if (!initialized || !character || !animator || !animator.enabled || character.IsStun || character.IsAnig)
            return;

        if (noiseWeight <= 0.0005f && recoilPitch <= 0.005f && weaponKick <= 0.0001f)
            return;

        float t = Time.time + timeOffset;

        float swayPitch = SampleSignedNoise(t * swayFrequency, seedA);
        float swayYaw   = SampleSignedNoise(t * (swayFrequency * 0.85f), seedB);
        float swayRoll  = SampleSignedNoise(t * (swayFrequency * 1.1f), seedC);

        float totalPitch = noiseWeight * (recoilPitch + swayPitch * swayAmplitude);
        float totalYaw   = noiseWeight * (recoilYaw   + swayYaw   * swayAmplitude);
        float totalRoll  = noiseWeight * (recoilRoll  + swayRoll  * (swayAmplitude * 0.7f));

        Vector3 rootRight = transform.right;
        Vector3 rootUp = transform.up;
        Vector3 rootForward = transform.forward;

        if (upperChest)
        {
            lastUpperChestDelta = ApplyBoneRotation(upperChest, rootRight, rootUp, rootForward,
                totalPitch * 0.6f, totalYaw * 0.6f, totalRoll * 0.6f);
        }

        if (chest)
        {
            lastChestDelta = ApplyBoneRotation(chest, rootRight, rootUp, rootForward,
                totalPitch * 0.4f, totalYaw * 0.4f, totalRoll * 0.4f);
        }

        if (head)
        {
            lastHeadDelta = ApplyBoneRotation(head, rootRight, rootUp, rootForward,
                -totalPitch * headStabilization, -totalYaw * headStabilization, -totalRoll * (headStabilization * 0.5f));
        }

        if (rightUpperArm)
        {
            lastRightArmDelta = ApplyBoneRotation(rightUpperArm, rootRight, rootUp, rootForward,
                totalPitch * 0.35f, totalYaw * 0.15f, totalRoll * 0.25f);
        }

        if (leftUpperArm)
        {
            lastLeftArmDelta = ApplyBoneRotation(leftUpperArm, rootRight, rootUp, rootForward,
                totalPitch * 0.30f, totalYaw * 0.15f, totalRoll * 0.20f);
        }

        if (weapon && weapon.gameObject.activeInHierarchy)
        {
            lastWeaponPosDelta = weaponRecoilDirInHand * weaponKick;
            weapon.localPosition += lastWeaponPosDelta;
        }
        else
        {
            lastWeaponPosDelta = Vector3.zero;
        }

        hasAppliedPose = true;
    }

    static float SampleSignedNoise(float x, float y) => (Mathf.PerlinNoise(x, y) - 0.5f) * 2f;

    static Quaternion ApplyBoneRotation(Transform bone, Vector3 rootRight, Vector3 rootUp, Vector3 rootForward,
        float pitchDeg, float yawDeg, float rollDeg)
    {
        Vector3 localPitch = bone.InverseTransformDirection(rootRight);
        Vector3 localYaw   = bone.InverseTransformDirection(rootUp);
        Vector3 localRoll  = bone.InverseTransformDirection(rootForward);

        // Negative rotation around root.right pitches forward-aiming torso/barrel upward.
        Quaternion delta = Quaternion.AngleAxis(-pitchDeg, localPitch)
                         * Quaternion.AngleAxis(yawDeg, localYaw)
                         * Quaternion.AngleAxis(rollDeg, localRoll);

        bone.localRotation *= delta;
        return delta;
    }

    void ResetAndRevert()
    {
        RevertAppliedPose();
        ResetState();
        if (hasShotSpeedParam && animator)
            animator.SetFloat(ShotSpeedHash, 1f);
    }

    void ResetState()
    {
        noiseWeight = 0f;
        recoilPitch = recoilYaw = recoilRoll = 0f;
        weaponKick = 0f;
        speedImpulse = 0f;
    }

    void RevertAppliedPose()
    {
        if (!hasAppliedPose) return;

        if (upperChest) upperChest.localRotation *= Quaternion.Inverse(lastUpperChestDelta);
        if (chest) chest.localRotation *= Quaternion.Inverse(lastChestDelta);
        if (head) head.localRotation *= Quaternion.Inverse(lastHeadDelta);
        if (rightUpperArm) rightUpperArm.localRotation *= Quaternion.Inverse(lastRightArmDelta);
        if (leftUpperArm) leftUpperArm.localRotation *= Quaternion.Inverse(lastLeftArmDelta);
        if (weapon) weapon.localPosition -= lastWeaponPosDelta;

        lastChestDelta = Quaternion.identity;
        lastUpperChestDelta = Quaternion.identity;
        lastHeadDelta = Quaternion.identity;
        lastRightArmDelta = Quaternion.identity;
        lastLeftArmDelta = Quaternion.identity;
        lastWeaponPosDelta = Vector3.zero;
        hasAppliedPose = false;
    }
}
