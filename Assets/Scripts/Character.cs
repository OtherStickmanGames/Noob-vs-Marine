using System.Collections;
using System.Collections.Generic;
using StarterAssets;
using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.Events;
using UnityEngine.Pool;
using System;
using Random = UnityEngine.Random;

public class Character : MonoBehaviour
{
    public Transform camTarget;
    public Transform grenkaDirPoint;
    public float rateOfFire = 0.5f;
    public float distanceToAtttack = 30;
    public int throwPower = 18;
    public Team team;
    public Projectile projectilePrefab;
    [SerializeField] ParticleSystem simpleDisolveEffectPrefab;
    internal ParticleSystem DissolvePrefab => simpleDisolveEffectPrefab;
    public Grenka grenkaPrefab;
    [SerializeField] Rig[] rigs;
    [SerializeField] Rig grenkaRig;
    public ParticleSystem[] shotEffect;
    public float weightIK = 0.8f;
    public Transform RightHandBone;
    public int offsetGrenkaAngle = -15;
    public Rigidbody[] bodyparts;
    internal RagdollLod reduced;
    internal float lastLaunch;
    internal bool allowReduced;

    internal void RestoreRagdoll()
    {
        if (reduced == null) return;
        var world = WorldGeneratorInit.Inst;
        if (world && world.Detail != null) world.Detail.Release(reduced);
        else reduced.Dispose();
        reduced = null;
    }
    public bool disableBoneRender;

    [Header("SHOOTING SETTINGS")]
    [SerializeField] float projectileSpeed = 100;

    [Header("WEAPON DROP SETTINGS")]
    [SerializeField, Range(0f, 1f)] float dropWeaponChance = 0.7f;
    [SerializeField] float droppedWeaponMass = 3.5f;
    [SerializeField] float droppedWeaponLifetime = 25f;

    [Space(18)]

    [ReadOnlyField] public HealthComponent healthComponent;
    [ReadOnlyField] public bool grenkaThrowing;
    [ReadOnlyField] public CharacterController characterController;

    StarterAssetsInputs _input;
    GameObject _mainCamera;
    Animator animator;
    LTDescr shotTween;

    [NonSerialized] public RaycastHit[] shotHits;
    public int ShotHitCount { get; private set; }
    public Ray shotRay;
    public Vector3 grenkaDir;
    public string nickname;
    public bool IsStun;
    public bool IsShot;
    public bool IsAnig;
    internal bool IsRagdolled { get; private set; }
    public bool IsGettingUp => recovery != null && recovery.IsPlaying;
    RagdollRecovery recovery;
    

    public Action<bool> onStunChange;
    public Action<Character, Character> onAnnig;
    public Action onShot;
    public Action onGrenadeThrow;
    public UnityEvent onDisappear;
    public UnityEvent onGroundCollision;
    public CharacterDeathInfo LastDeathInfo { get; private set; }

    private float _rotationVelocity;

    bool shoting;
    bool stunInIdle;
    bool weaponDropped;
    int throwGrenkaTweenId;
    float fireRate;
    float timeInStun;
    float wakeUpTimer;
    float stunVelocityThresold = 8;
    float delayBetweenCheckStun;

    private void Start()
    {
        animator = GetComponent<Animator>();
        if (!animator)
        {
            animator = GetComponentInChildren<Animator>();
        }
        
        characterController = GetComponent<CharacterController>();
        gameObject.AddComponent<HitFlash>();
        shotHits = new RaycastHit[16];
        Pool.WarmShots(projectilePrefab);
        healthComponent = GetComponent<HealthComponent>();

        _mainCamera = GameObject.FindGameObjectWithTag("MainCamera");

        EventsHolder.onPlayerAnySpawned?.Invoke(this);

        if (healthComponent)
            healthComponent.valueChanged += Health_Changed;

        foreach (var item in bodyparts)
        {
            item.isKinematic = true;
        }

        SetRigsWeight(0f);

        if (grenkaRig)
            grenkaRig.weight = 0;

        if (disableBoneRender)
        {
            GetComponent<BoneRenderer>().enabled = false;
        }

        InitRigidbodyesCallbacks();
        recovery = new RagdollRecovery(this, animator, characterController, rigs, grenkaRig);
    }

    private void Health_Changed(HealthComponent health, Character damager)
    {
        if (health.Value <= 0 && !IsAnig)
        {
            IsAnig = true;
            if (recovery != null && recovery.IsPlaying)
                EnableDisableRagdoll(true);

            CharacterDeathInfo deathInfo = health.LastDamageInfo;
            health.LastDamageInfo = default;
            LastDeathInfo = deathInfo;

            var seat = Legacy.Vehicles.VehicleSeat.For(this);
            bool wasInVehicle = seat != null;
            Vector3 vehicleExitRight = wasInVehicle ? seat.transform.right : Vector3.right;
            float vehicleExitSide = wasInVehicle ? seat.EntrySide : 1f;
            Vector3 weaponPos = RightHandBone ? RightHandBone.position : transform.position;
            Vector3 baseVelocity = CaptureWeaponBaseVelocity(seat, weaponPos);

            onAnnig?.Invoke(this, damager);
            EventsHolder.characterAnniged?.Invoke(this);

            TryDropWeapon(deathInfo, baseVelocity, wasInVehicle, vehicleExitRight, vehicleExitSide);
            DisappearTimer();
        }
    }

    float deltaTime;
    public void Update()
    {
        if (GameManager.IsGameplayInputBlocked)
            return;

        deltaTime = Time.deltaTime;
        fireRate += deltaTime;
        collisionTimer += deltaTime;

        if (_input)
        {
            if (GameManager.IsPlayerInputBlocked)
            {
                IsShot = false;
            }
            else
            {
                var crossPos = new Vector2(Screen.width / 2, Screen.height / 1.58f);

                shotRay = Camera.main.ScreenPointToRay(crossPos + (Random.insideUnitCircle * 8));

                IsShot = _input.shoting;


                if (Input.GetMouseButtonDown(1) && !IsStun && !IsAnig)
                {
                    ThrowGrenka();
                }
            }
        }

        if (IsStun)
        {
            if (shoting)
            {
                Idle();
            }
        }
        else
        {
            if (IsShot && !shoting)
            {
                Shot();
            }

            if(!IsShot && shoting)
            {
                Idle();
            }
        }

        recovery?.TickUpdate(deltaTime);

        if(bodyparts != null && bodyparts.Length > 0 && bodyparts[0] && bodyparts[0].transform.position.y < -50 && !IsAnig)
        {
            IsAnig = true;

            var seat = Legacy.Vehicles.VehicleSeat.For(this);
            bool wasInVehicle = seat != null;
            Vector3 vehicleExitRight = wasInVehicle ? seat.transform.right : Vector3.right;
            float vehicleExitSide = wasInVehicle ? seat.EntrySide : 1f;
            Vector3 weaponPos = RightHandBone ? RightHandBone.position : transform.position;
            Vector3 baseVelocity = CaptureWeaponBaseVelocity(seat, weaponPos);

            LastDeathInfo = CharacterDeathInfo.FromFallOutOfWorld();
            EventsHolder.characterAnniged?.Invoke(this);

            TryDropWeapon(
                CharacterDeathInfo.FromFallOutOfWorld(),
                baseVelocity,
                wasInVehicle,
                vehicleExitRight,
                vehicleExitSide);
            DisappearTimer();
        }

        if (collisionTimer > 1f)
        {
            countDestructions = 0;
        }

    }

    private void LateUpdate()
    {
        if (recovery != null && recovery.TickLateUpdate())
        {
            CompleteWakeUp();
            return;
        }

        reduced?.SyncPose();
        IntervalingCheckStun();
    }


    void ForceRotate()
    {
        if (shoting)
        {
            float _targetRotation = Mathf.Atan2(0, 1) * Mathf.Rad2Deg +
                                  _mainCamera.transform.eulerAngles.y;

            float rotation = Mathf.SmoothDampAngle(transform.eulerAngles.y, _targetRotation, ref _rotationVelocity,
                    0.038f);

            // rotate to face input direction relative to camera position
            transform.rotation = Quaternion.Euler(0.0f, rotation, 0.0f);
        }
    }

    public void Shot()
    {
        shoting = true;
        TweenRigsWeight(weightIK, 0.18f);

        //if (fireRate < rateOfFire)
        //    return;

        //fireRate = 0;

        animator.SetBool("Shoting", true);
    }

    public void ThrowGrenka()
    {
        grenkaThrowing = true;
        grenkaDir = camTarget.forward;

        animator.SetTrigger("Throw Grenka");
        animator.SetLayerWeight(2, 1);

        LeanTween.cancel(throwGrenkaTweenId);
        throwGrenkaTweenId = LeanTween.value
        (
            gameObject,
            w =>
            {
                grenkaRig.weight = w;
            },
            0,
            1,
            0.3f
        ).id;
    }

    void EnableAttackIKs()
    {
        TweenRigsWeight(weightIK, 0.18f);
    }

    void Idle()
    {
        shoting = false;
        TweenRigsWeight(0f, 0.38f);
        animator.SetBool("Shoting", false);
    }

    void SetRigsWeight(float weight)
    {
        if (rigs == null)
            return;

        foreach (var item in rigs)
        {
            if (item)
                item.weight = weight;
        }
    }

    void TweenRigsWeight(float targetWeight, float duration)
    {
        if (shotTween != null)
        {
            LeanTween.cancel(shotTween.uniqueId);
            shotTween = null;
        }

        if (rigs == null || rigs.Length == 0)
            return;

        float startWeight = 0f;
        foreach (var item in rigs)
        {
            if (item)
            {
                startWeight = item.weight;
                break;
            }
        }

        shotTween = LeanTween.value(gameObject, SetRigsWeight, startWeight, targetWeight, duration)
            .setOnComplete(() => shotTween = null);
    }

    // From Animation
    public void Anim_Shot()
    {
        if (IsAnig || IsStun || shotEffect == null || shotEffect.Length == 0 || !shotEffect[0])
            return;

        ShotHitCount = Physics.RaycastNonAlloc(shotRay, shotHits);
        while (ShotHitCount == shotHits.Length && shotHits.Length < 256)
        {
            Array.Resize(ref shotHits, shotHits.Length * 2);
            ShotHitCount = Physics.RaycastNonAlloc(shotRay, shotHits);
        }
        var pPos = shotEffect[0].transform.position;

        // RaycastNonAlloc gives no ordering guarantee, including for child colliders.
        float closest = float.PositiveInfinity;
        Vector3 direction = shotRay.direction;
        for (int i = 0; i < ShotHitCount; ++i)
        {
            var hit = shotHits[i];
            if (hit.distance >= closest || hit.collider.transform.IsChildOf(transform)) continue;
            if (DroppedWeapon.IsDroppedWeaponCollider(hit.collider)) continue;
            closest = hit.distance;
            direction = (hit.point - pPos).normalized;
        }
        SpawnProjectile(direction);

        void SpawnProjectile(Vector3 dir)
        {
            var p = Pool.GetShot(pPos);
            p.transform.up = dir;
            p.speed = projectileSpeed;
            p.Init(dir, this);
            onShot?.Invoke();
        }
    }

    public Transform FindWeaponRoot()
    {
        if (!RightHandBone || shotEffect == null || shotEffect.Length == 0 || !shotEffect[0])
            return null;

        Transform current = shotEffect[0].transform;
        while (current && current.parent != RightHandBone)
            current = current.parent;

        return current;
    }

    Vector3 CaptureWeaponBaseVelocity(Legacy.Vehicles.VehicleSeat seat, Vector3 weaponPos)
    {
        if (seat && seat.TryGetComponent<Rigidbody>(out var craftBody))
        {
            float side = Mathf.Abs(seat.EntrySide) > 0.01f ? Mathf.Sign(seat.EntrySide) : 1f;
            return craftBody.GetPointVelocity(weaponPos) + seat.transform.right * (side * 3f) + Vector3.up * 2f;
        }

        if (RightHandBone)
        {
            var handBody = RightHandBone.GetComponentInParent<Rigidbody>();
            if (handBody && !handBody.isKinematic)
                return handBody.linearVelocity;
        }

        if (characterController && characterController.enabled)
            return characterController.velocity;

        return Vector3.zero;
    }

    void TryDropWeapon(
        in CharacterDeathInfo deathInfo,
        Vector3 capturedBaseVelocity,
        bool wasInVehicle,
        Vector3 vehicleExitRight,
        float vehicleExitSide)
    {
        if (weaponDropped || !this || !gameObject)
            return;

        if (dropWeaponChance <= 0f || Random.value > dropWeaponChance)
            return;

        Transform weaponRoot = FindWeaponRoot();
        if (!weaponRoot)
            return;

        Vector3 baseVelocity = capturedBaseVelocity;
        if (RightHandBone)
        {
            var handBody = RightHandBone.GetComponentInParent<Rigidbody>();
            if (handBody && !handBody.isKinematic && handBody.linearVelocity.sqrMagnitude > baseVelocity.sqrMagnitude)
                baseVelocity = handBody.linearVelocity;
        }

        weaponDropped = true;
        GetComponent<ShotMotionNoise>()?.DetachWeapon();

        DroppedWeapon.DetachAndLaunch(
            weaponRoot,
            this,
            deathInfo,
            baseVelocity,
            wasInVehicle,
            vehicleExitRight,
            vehicleExitSide,
            droppedWeaponMass,
            droppedWeaponLifetime,
            simpleDisolveEffectPrefab);
    }
    

    public void Anim_ThrowGrenka()
    {
        var grenka = Instantiate(grenkaPrefab, RightHandBone.position, Quaternion.identity);
        grenka.Init(this);
        var body = grenka.GetComponent<Rigidbody>();
        grenka.transform.forward = grenkaDirPoint.forward;
        //grenka.transform.rotation = Quaternion.Euler(grenka.transform.rotation.eulerAngles.x + offsetGrenkaAngle, grenka.transform.rotation.eulerAngles.y, 0);
        var dir = grenka.transform.forward;
        var characterVelocity = GetComponent<CharacterController>().velocity;
        var finalForce = (dir * throwPower) + characterVelocity;
        body.AddForce(finalForce, ForceMode.Impulse);

        var grankaCol = body.GetComponent<Collider>();
        foreach (var part in bodyparts)
        {
            Physics.IgnoreCollision(grankaCol, part.GetComponent<Collider>(), true);
        }

        Invoke(nameof(FinishGrenadeThrow), 1f);
        onGrenadeThrow?.Invoke();
    }

    void FinishGrenadeThrow() => grenkaThrowing = false;

    void IntervalingCheckStun()
    {
        if (!IsRagdolled || healthComponent.Value <= 0)
            return;

        delayBetweenCheckStun += Time.deltaTime;

        if(delayBetweenCheckStun > 1f)
        {
            delayBetweenCheckStun = 0;

            CheckVelocity();
        }

        if (stunInIdle)
        {
            timeInStun += Time.deltaTime;

            if (timeInStun > 3)
            {
                var vel = TotalRigidbodysVelocity();
                if (vel < stunVelocityThresold)
                {
                    WakeUp();
                    stunInIdle = false;
                    timeInStun = 0;
                }
            }
        }
    }

    public void EnableDisableRagdoll(bool value)
    {
        if (value)
        {
            recovery?.Cancel();
            if (shotTween != null)
            {
                LeanTween.cancel(shotTween.uniqueId);
                shotTween = null;
            }
            LeanTween.cancel(throwGrenkaTweenId);
            shoting = false;
            grenkaThrowing = false;
            SetRigsWeight(0f);
            if (grenkaRig)
                grenkaRig.weight = 0f;
        }

        RestoreRagdoll();
        IsRagdolled = value;
        if (value)
        {
            lastLaunch = Time.time;
            var world = WorldGeneratorInit.Inst;
            if (world) world.Detail?.Track(this);
        }

        if (animator)
        {
            if (value)
                animator.SetBool("Shoting", false);
            animator.enabled = !value;
        }

        foreach (var item in bodyparts)
        {
            item.isKinematic = !value;
        }
        characterController.detectCollisions = !value;
        IsStun = value;

        onStunChange?.Invoke(IsStun);

        // HOT FIX
        // ���� ����� ��������� ��������, � ��� ���������� ����� ��������
        // ������ �������� � ����� ������� ������� ����� ����-�� ������������
        var moveComponent = GetComponent<MoveComponent>();
        if (moveComponent)
        {
            moveComponent.Sleep = value;
        }
    }

    public void WakeUp()
    {
        RestoreRagdoll();
        IsRagdolled = false;

        if (recovery != null && recovery.BeginWakeUp())
            return;

        var pelvis = Array.Find(bodyparts, part => part.CompareTag("Pelvis"));
        var pelvisPosition = pelvis.position;
        var landingPosition = pelvisPosition;
        if (Physics.Raycast(pelvisPosition, Vector3.down, out var ground, characterController.height,
                LayerMask.GetMask("Ground"), QueryTriggerInteraction.Ignore))
        {
            landingPosition.y = ground.point.y;
        }

        // Recreate the controller at the landing point before the next Move.
        characterController.enabled = false;
        transform.position = landingPosition;
        // Moving the root also moves the ragdoll until the animator takes over.
        pelvis.transform.position = pelvisPosition;
        characterController.enabled = true;
        EnableDisableRagdoll(false);
    }

    void CompleteWakeUp()
    {
        IsStun = false;
        if (characterController)
            characterController.detectCollisions = true;

        var moveComponent = GetComponent<MoveComponent>();
        if (moveComponent)
            moveComponent.Sleep = false;

        onStunChange?.Invoke(false);
    }

    float TotalRigidbodysVelocity()
    {
        if (reduced != null) return reduced.Motion();
        float vel = 0;
        foreach (var body in bodyparts)
        {
            vel += body.linearVelocity.sqrMagnitude;
        }
        return vel;
    }

    void CheckVelocity()
    {
        var vel = TotalRigidbodysVelocity();
        //print(vel);
        if(vel < stunVelocityThresold)
        {
            stunInIdle = true;
        }
        else
        {
            stunInIdle = false;
            timeInStun = 0;
        }
    }

    public void Anim_ResetIK()
    {
        //foreach (var item in rigs)
        //{
        //    LeanTween.value(gameObject, v => item.weight = v, w, 0, 0.38f);
        //    item.weight = 0;
        //}
    }

    public void AnimEvent_ExitThrowGrenka()
    {
        //print("����� ������, ������� � �������� ��� ��� ������");
        LeanTween.value(gameObject, w => grenkaRig.weight = w, 1, 0, 0.3f);
    }

    void DisappearTimer()
    {
        StartCoroutine(Timer());

        IEnumerator Timer()
        {
            var velocityLimitTimer = 0f;
            yield return new WaitForSeconds(0.5f);

            while (TotalRigidbodysVelocity() > stunVelocityThresold && velocityLimitTimer < 18)
            {
                yield return new WaitForSeconds(0.5f);
                velocityLimitTimer += 0.5f;
            }

            yield return new WaitForSeconds(1.8f);

            onDisappear?.Invoke();

            //print("�������� ������ ������������");
            yield return new WaitForSeconds(3f);

            Pool.Contacts?.Dissolve(simpleDisolveEffectPrefab, transform.position, bodyparts);

            yield return new WaitForSeconds(1.38f);

            RestoreRagdoll();
            Destroy(gameObject);

            //if (TotalRigidbodysVelocity() < stunVelocityThresold)
            //    Destroy(gameObject);
            //else
            //    DisappearTimer();
        }
    }

    void InitRigidbodyesCallbacks()
    {
        allowReduced = !TryGetComponent<Player>(out _) && RagdollLod.Supports(bodyparts);
        foreach (var body in bodyparts)
        {
            var component = body.gameObject.AddComponent<RigidbodyCollisionCallback>();
            component.onCollision += BodyPart_Collisioned;
        }
    }

    float collisionTimer = 3f;
    int countDestructions = 0;
    internal void BodyPart_Collisioned(Collision collision)
    {
        if (countDestructions >= 5 || collision.contactCount == 0) return;
        float magnitude = collision.relativeVelocity.magnitude;
        if (magnitude <= 8 || collision.gameObject.layer != LayerMask.NameToLayer("Ground")) return;

        var contact = collision.GetContact(0);
        int radius = (int)Mathf.Clamp(magnitude / 10, 0, 30);
        using (ListPool<DestructedBlockData>.Get(out var destroyedBlocks))
        {
            WorldEditor.GroundImpact(contact.point, radius, destroyedBlocks);
            Pool.Contacts?.GroundImpact(contact.point, contact.normal, radius, destroyedBlocks);
        }
        countDestructions++;
        onGroundCollision?.Invoke();
        collisionTimer = 0;
    }

    public void SetInput(StarterAssetsInputs input) => _input = input;

    private void OnDestroy()
    {
        LeanTween.cancel(gameObject);
    }

    public enum Team
    {
        One, Two,
        None
    }
}
