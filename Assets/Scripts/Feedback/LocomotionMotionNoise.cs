using UnityEngine;

/// <summary>
/// Adds subtle multi-octave FBM variation to locomotion cadence, blend speed, and upper-body
/// carry posture so repeated walk and run cycles look organic and bots do not march in lockstep.
/// </summary>
[DefaultExecutionOrder(100)]
public sealed class LocomotionMotionNoise : MonoBehaviour
{
    static readonly int SpeedHash = Animator.StringToHash("Speed");
    static readonly int MotionSpeedHash = Animator.StringToHash("MotionSpeed");
    static readonly int GroundedHash = Animator.StringToHash("Grounded");
    static readonly int IdleWalkRunHash = Animator.StringToHash("Idle Walk Run Blend");

    [Header("Cadence & Stride Blend")]
    [SerializeField] bool randomizeCycleOnStart = true;
    [SerializeField, Range(0f, 0.2f)] float cadenceVariation = 0.075f;
    [SerializeField] float cadenceFrequency = 0.85f;
    [SerializeField, Range(0f, 1.5f)] float speedBlendVariation = 0.45f;
    [SerializeField] float strideFrequency = 1.15f;
    [SerializeField] float minMoveSpeed = 0.25f;
    [SerializeField] float fullNoiseSpeed = 2.0f;

    [Header("Torso & Head Organic Sway")]
    [SerializeField] float torsoPitchAmplitude = 1.3f;
    [SerializeField] float torsoYawAmplitude = 2.0f;
    [SerializeField] float torsoRollAmplitude = 1.4f;
    [SerializeField] float swayFrequency = 0.9f;
    [SerializeField] float strideAsymmetryAmplitude = 0.9f;
    [SerializeField] float strideAsymmetryFrequency = 2.35f;
    [SerializeField, Range(0f, 1f)] float headStabilization = 0.65f;
    [SerializeField] float headWanderAmplitude = 0.55f;

    [Header("Shoulders & Arms Carry Sway")]
    [SerializeField] float shoulderSwayAmplitude = 1.0f;
    [SerializeField] float armSwayAmplitude = 1.4f;
    [SerializeField, Range(0f, 1f)] float aimingDamping = 0.3f;

    Character character;
    Animator animator;
    CharacterBoneOverlay overlay;

    Transform spine;
    Transform chest;
    Transform upperChest;
    Transform head;
    Transform leftShoulder;
    Transform rightShoulder;
    Transform leftUpperArm;
    Transform rightUpperArm;

    bool hasSpeedParam;
    bool hasMotionSpeedParam;
    bool hasGroundedParam;
    bool initialized;
    bool modulatedMotionSpeed;
    bool modulatedSpeed;

    float seedA, seedB, seedC, seedD, seedE, seedF, seedCadence, seedStride;
    float timeOffset;
    float locomotionWeight;
    float shotBlend;
    float currentSpeed;
    float baseSpeed;
    float lastWrittenSpeed;
    float baseMotionSpeed = 1f;
    float lastWrittenMotionSpeed = 1f;

    void Start()
    {
        character = GetComponent<Character>();
        if (!character)
            return;

        animator = GetComponent<Animator>();
        if (!animator)
            animator = GetComponentInChildren<Animator>();

        if (!animator)
            return;

        overlay = CharacterBoneOverlay.For(gameObject);

        if (animator.isHuman)
        {
            spine = animator.GetBoneTransform(HumanBodyBones.Spine);
            chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            upperChest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
            head = animator.GetBoneTransform(HumanBodyBones.Head);
            leftShoulder = animator.GetBoneTransform(HumanBodyBones.LeftShoulder);
            rightShoulder = animator.GetBoneTransform(HumanBodyBones.RightShoulder);
            leftUpperArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            rightUpperArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        }

        var parameters = animator.parameters;
        for (int i = 0; i < parameters.Length; i++)
        {
            var param = parameters[i];
            if (param.type == AnimatorControllerParameterType.Float)
            {
                if (param.nameHash == SpeedHash)
                    hasSpeedParam = true;
                else if (param.nameHash == MotionSpeedHash)
                    hasMotionSpeedParam = true;
            }
            else if (param.type == AnimatorControllerParameterType.Bool && param.nameHash == GroundedHash)
            {
                hasGroundedParam = true;
            }
        }

        uint baseHash = MixHash((uint)GetInstanceID());
        seedA = SeedFromHash(baseHash ^ 0xA24BAED4u);
        seedB = SeedFromHash(baseHash ^ 0x9FB21C65u);
        seedC = SeedFromHash(baseHash ^ 0x4CF5AD43u);
        seedD = SeedFromHash(baseHash ^ 0x2D997879u);
        seedE = SeedFromHash(baseHash ^ 0x71E352A1u);
        seedF = SeedFromHash(baseHash ^ 0xC3A5C85Cu);
        seedCadence = SeedFromHash(baseHash ^ 0x1B873593u);
        seedStride = SeedFromHash(baseHash ^ 0x85EBCA6Bu);
        timeOffset = (MixHash(baseHash ^ 0xC2B2AE35u) & 0xFFFFu) * 0.005f;

        if (randomizeCycleOnStart && animator.enabled && animator.gameObject.activeInHierarchy)
        {
            var stateInfo = animator.GetCurrentAnimatorStateInfo(0);
            if (stateInfo.shortNameHash == IdleWalkRunHash)
            {
                float initialPhase = (MixHash(baseHash ^ 0x9E3779B9u) & 0xFFFFu) / 65536f;
                animator.Play(IdleWalkRunHash, 0, initialPhase);
            }
        }

        character.onStunChange += OnStunChanged;
        initialized = true;
    }

    void OnStunChanged(bool stunned)
    {
        if (stunned)
            ResetAndRevert();
    }

    void OnDisable()
    {
        ResetAndRevert();
    }

    void OnDestroy()
    {
        if (character)
            character.onStunChange -= OnStunChanged;
    }

    void Update()
    {
        if (!initialized || !character || !animator || !animator.enabled ||
            character.IsStun || character.IsGettingUp || character.IsAnig ||
            GameManager.IsGameplayInputBlocked ||
            Legacy.Vehicles.VehicleSeat.For(character) != null)
        {
            ResetState();
            return;
        }

        float dt = Time.deltaTime;
        if (dt <= 0f)
            return;

        bool grounded = !hasGroundedParam || animator.GetBool(GroundedHash);
        float rawSpeed = hasSpeedParam ? animator.GetFloat(SpeedHash) : 0f;
        if (!modulatedSpeed || !Mathf.Approximately(rawSpeed, lastWrittenSpeed))
            baseSpeed = rawSpeed;
        currentSpeed = baseSpeed;

        float rawMotionSpeed = hasMotionSpeedParam ? animator.GetFloat(MotionSpeedHash) : 1f;
        if (!modulatedMotionSpeed || !Mathf.Approximately(rawMotionSpeed, lastWrittenMotionSpeed))
            baseMotionSpeed = rawMotionSpeed;

        bool moving = grounded && currentSpeed > minMoveSpeed;
        float targetWeight = moving
            ? Mathf.InverseLerp(minMoveSpeed, Mathf.Max(minMoveSpeed + 0.05f, fullNoiseSpeed), currentSpeed)
            : 0f;

        locomotionWeight = Mathf.MoveTowards(locomotionWeight, targetWeight, dt * (targetWeight > locomotionWeight ? 5f : 7f));
        shotBlend = Mathf.MoveTowards(shotBlend, character.IsShot ? 1f : 0f, dt * 8f);

        if (locomotionWeight > 0.001f)
        {
            float t = Time.time + timeOffset;

            if (hasMotionSpeedParam && cadenceVariation > 0f)
            {
                float cadenceFbm = SampleFbm2(t * cadenceFrequency, seedCadence);
                float cadenceMultiplier = Mathf.Clamp(1f + cadenceFbm * cadenceVariation * locomotionWeight, 0.85f, 1.15f);
                lastWrittenMotionSpeed = baseMotionSpeed * cadenceMultiplier;
                animator.SetFloat(MotionSpeedHash, lastWrittenMotionSpeed);
                modulatedMotionSpeed = true;
            }
            else if (modulatedMotionSpeed)
            {
                if (hasMotionSpeedParam)
                    animator.SetFloat(MotionSpeedHash, baseMotionSpeed);
                modulatedMotionSpeed = false;
            }

            if (hasSpeedParam && speedBlendVariation > 0f && currentSpeed > 0.7f)
            {
                float strideFbm = SampleFbm2(t * strideFrequency, seedStride);
                lastWrittenSpeed = Mathf.Max(0.55f, currentSpeed + strideFbm * speedBlendVariation * locomotionWeight);
                animator.SetFloat(SpeedHash, lastWrittenSpeed);
                modulatedSpeed = true;
            }
            else if (modulatedSpeed)
            {
                if (hasSpeedParam)
                    animator.SetFloat(SpeedHash, baseSpeed);
                modulatedSpeed = false;
            }
        }
        else
        {
            RestoreAnimatorParameters();
        }
    }

    void LateUpdate()
    {
        if (!initialized || !overlay || !character || !animator || !animator.enabled ||
            character.IsStun || character.IsGettingUp || character.IsAnig ||
            Legacy.Vehicles.VehicleSeat.For(character) != null)
        {
            return;
        }

        if (locomotionWeight <= 0.0005f)
            return;

        float t = Time.time + timeOffset;
        float sprintFactor = Mathf.InverseLerp(3.2f, 8.0f, currentSpeed);
        float torsoScale = locomotionWeight * Mathf.Lerp(1f, 0.6f, shotBlend);
        float upperLimbScale = locomotionWeight * Mathf.Lerp(1f, aimingDamping, shotBlend);

        float driftPitch = SampleFbm3(t * swayFrequency, seedA) * torsoPitchAmplitude;
        float driftYaw = SampleFbm3(t * (swayFrequency * 0.87f), seedB) * torsoYawAmplitude;
        float driftRoll = SampleFbm3(t * (swayFrequency * 1.11f), seedC) * torsoRollAmplitude;

        float stepFreq = strideAsymmetryFrequency * Mathf.Lerp(1f, 1.35f, sprintFactor);
        float stepRoll = SampleFbm2(t * stepFreq, seedD) * strideAsymmetryAmplitude;
        float stepYaw = SampleFbm2(t * (stepFreq * 0.93f), seedE) * (strideAsymmetryAmplitude * 0.85f);

        float totalPitch = torsoScale * driftPitch;
        float totalYaw = torsoScale * (driftYaw + stepYaw);
        float totalRoll = torsoScale * (driftRoll + stepRoll);

        if (upperChest)
        {
            overlay.AddRotation(spine, totalPitch * 0.35f, totalYaw * 0.35f, totalRoll * 0.35f);
            overlay.AddRotation(chest, totalPitch * 0.40f, totalYaw * 0.40f, totalRoll * 0.40f);
            overlay.AddRotation(upperChest, totalPitch * 0.25f, totalYaw * 0.25f, totalRoll * 0.25f);
        }
        else
        {
            overlay.AddRotation(spine, totalPitch * 0.45f, totalYaw * 0.45f, totalRoll * 0.45f);
            overlay.AddRotation(chest, totalPitch * 0.55f, totalYaw * 0.55f, totalRoll * 0.55f);
        }

        if (head)
        {
            float headWanderPitch = SampleFbm2(t * 0.95f, seedF) * headWanderAmplitude * torsoScale;
            float headWanderYaw = SampleFbm2(t * 0.81f, seedA + 19.3f) * headWanderAmplitude * torsoScale;
            overlay.AddRotation(
                head,
                -totalPitch * headStabilization + headWanderPitch,
                -totalYaw * headStabilization + headWanderYaw,
                -totalRoll * (headStabilization * 0.65f));
        }

        // Keep most arm/shoulder carry sway shared so two-handed weapon alignment stays cohesive.
        float sharedCarryPitch = SampleFbm2(t * (swayFrequency * 1.32f), seedB + 23.7f);
        float sharedCarryRoll = SampleFbm2(t * (swayFrequency * 1.18f), seedC + 47.1f);
        float armAsymL = SampleFbm2(t * (stepFreq * 0.97f), seedD + 11.9f);
        float armAsymR = SampleFbm2(t * (stepFreq * 1.03f), seedE + 29.4f);

        float shoulderPitchL = upperLimbScale * shoulderSwayAmplitude * (sharedCarryPitch * 0.7f + armAsymL * 0.3f);
        float shoulderPitchR = upperLimbScale * shoulderSwayAmplitude * (sharedCarryPitch * 0.7f - armAsymR * 0.3f);
        float shoulderRollL = upperLimbScale * shoulderSwayAmplitude * (sharedCarryRoll * 0.6f + armAsymL * 0.4f);
        float shoulderRollR = upperLimbScale * shoulderSwayAmplitude * (sharedCarryRoll * 0.6f - armAsymR * 0.4f);

        overlay.AddRotation(leftShoulder, shoulderPitchL, 0f, shoulderRollL);
        overlay.AddRotation(rightShoulder, shoulderPitchR, 0f, shoulderRollR);

        float armPitchL = upperLimbScale * armSwayAmplitude * (sharedCarryPitch * 0.75f + armAsymL * 0.25f);
        float armPitchR = upperLimbScale * armSwayAmplitude * (sharedCarryPitch * 0.75f + armAsymR * 0.25f);
        float armYawL = upperLimbScale * (armSwayAmplitude * 0.55f) * (sharedCarryRoll * 0.65f + armAsymL * 0.35f);
        float armYawR = upperLimbScale * (armSwayAmplitude * 0.55f) * (sharedCarryRoll * 0.65f + armAsymR * 0.35f);

        overlay.AddRotation(leftUpperArm, armPitchL, armYawL, 0f);
        overlay.AddRotation(rightUpperArm, armPitchR, armYawR, 0f);
    }

    void ResetAndRevert()
    {
        overlay?.RevertNow();
        ResetState();
    }

    void ResetState()
    {
        locomotionWeight = 0f;
        shotBlend = 0f;
        currentSpeed = 0f;
        RestoreAnimatorParameters();
    }

    void RestoreAnimatorParameters()
    {
        bool canWriteAnimator = animator && animator.enabled &&
            character && !character.IsStun && !character.IsGettingUp &&
            Legacy.Vehicles.VehicleSeat.For(character) == null;

        if (modulatedMotionSpeed)
        {
            modulatedMotionSpeed = false;
            if (canWriteAnimator && hasMotionSpeedParam)
                animator.SetFloat(MotionSpeedHash, baseMotionSpeed);
        }

        if (modulatedSpeed)
        {
            modulatedSpeed = false;
            if (canWriteAnimator && hasSpeedParam && Mathf.Approximately(animator.GetFloat(SpeedHash), lastWrittenSpeed))
                animator.SetFloat(SpeedHash, baseSpeed);
        }
    }

    static float SampleFbm2(float x, float seed)
    {
        float n1 = (Mathf.PerlinNoise(x, seed) - 0.5f) * 2f;
        float n2 = (Mathf.PerlinNoise(x * 2.071f + 17.3f, seed + 31.7f) - 0.5f) * 2f;
        return n1 * 0.68f + n2 * 0.32f;
    }

    static float SampleFbm3(float x, float seed)
    {
        float n1 = (Mathf.PerlinNoise(x, seed) - 0.5f) * 2f;
        float n2 = (Mathf.PerlinNoise(x * 2.071f + 17.3f, seed + 31.7f) - 0.5f) * 2f;
        float n3 = (Mathf.PerlinNoise(x * 4.319f + 43.9f, seed + 71.1f) - 0.5f) * 2f;
        return n1 * 0.62f + n2 * 0.28f + n3 * 0.10f;
    }

    static uint MixHash(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x;
    }

    static float SeedFromHash(uint hash) => (hash % 4096u) * 0.371f + 11.3f;
}
