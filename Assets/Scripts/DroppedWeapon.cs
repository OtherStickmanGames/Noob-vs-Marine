using System.Collections.Generic;
using UnityEngine;

public enum CharacterDeathCause
{
    Unknown = 0,
    Projectile = 1,
    Explosion = 2,
    FallOutOfWorld = 3,
}

public readonly struct CharacterDeathInfo
{
    public readonly CharacterDeathCause Cause;
    public readonly Vector3 Point;
    public readonly Vector3 Direction;
    public readonly float Force;
    public readonly float Radius;
    public readonly bool IsHeavyShot;

    public CharacterDeathInfo(
        CharacterDeathCause cause,
        Vector3 point,
        Vector3 direction,
        float force,
        float radius,
        bool isHeavyShot)
    {
        Cause = cause;
        Point = point;
        Direction = direction;
        Force = force;
        Radius = radius;
        IsHeavyShot = isHeavyShot;
    }

    public static CharacterDeathInfo FromProjectile(
        Vector3 hitPoint,
        Vector3 direction,
        float speed,
        bool isHeavyShot = false)
    {
        Vector3 normalizedDir = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
        return new CharacterDeathInfo(
            CharacterDeathCause.Projectile,
            hitPoint,
            normalizedDir,
            speed,
            0f,
            isHeavyShot);
    }

    public static CharacterDeathInfo FromExplosion(Vector3 origin, float radius, float force)
    {
        return new CharacterDeathInfo(
            CharacterDeathCause.Explosion,
            origin,
            Vector3.up,
            force,
            Mathf.Max(0.1f, radius),
            false);
    }

    public static CharacterDeathInfo FromFallOutOfWorld()
    {
        return new CharacterDeathInfo(
            CharacterDeathCause.FallOutOfWorld,
            Vector3.zero,
            Vector3.down,
            0f,
            0f,
            false);
    }
}

public sealed class DroppedWeapon : MonoBehaviour
{
    public const int FallbackDebrisLayer = 10;
    const int MaxActiveWeapons = 24;
    const float MinColliderThickness = 0.14f;
    const float MinWorldY = -120f;
    const float MaxLinearSpeed = 24f;
    const float MaxBaseSpeed = 20f;
    const float MaxAngularSpeed = 16f;
    const float DefaultExplosionForce = 5000f;

    static int cachedDebrisLayer = -1;
    static Transform container;
    static PhysicsMaterial sharedPhysicsMaterial;

    static readonly List<DroppedWeapon> ActiveWeapons = new List<DroppedWeapon>(MaxActiveWeapons + 1);
    static readonly List<MeshRenderer> RendererBuffer = new List<MeshRenderer>(16);
    static readonly List<AudioSource> AudioBuffer = new List<AudioSource>(4);
    static readonly List<ParticleSystem> ParticleBuffer = new List<ParticleSystem>(4);
    static readonly List<Transform> TransformBuffer = new List<Transform>(32);
    static readonly List<Collider> OwnerColliderBuffer = new List<Collider>(16);

    Rigidbody body;
    ParticleSystem dissolveEffectPrefab;
    float expireTime;
    bool destroying;

    public Rigidbody Body => body;

    public static int DebrisLayer
    {
        get
        {
            if (cachedDebrisLayer < 0)
            {
                int layer = LayerMask.NameToLayer("Debris");
                cachedDebrisLayer = layer >= 0 ? layer : FallbackDebrisLayer;
            }
            return cachedDebrisLayer;
        }
    }

    public static bool IsDroppedWeaponCollider(Collider collider) =>
        collider && collider.gameObject.layer == DebrisLayer && collider.TryGetComponent<DroppedWeapon>(out _);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        ActiveWeapons.Clear();
        RendererBuffer.Clear();
        AudioBuffer.Clear();
        ParticleBuffer.Clear();
        TransformBuffer.Clear();
        OwnerColliderBuffer.Clear();
        container = null;
        cachedDebrisLayer = -1;
    }

    public static DroppedWeapon DetachAndLaunch(
        Transform weaponRoot,
        Character owner,
        in CharacterDeathInfo deathInfo,
        Vector3 baseVelocity,
        bool wasInVehicle,
        Vector3 vehicleExitRight,
        float vehicleExitSide,
        float mass,
        float lifetime,
        ParticleSystem dissolvePrefab)
    {
        if (!weaponRoot || !owner)
            return null;

        if (!weaponRoot.gameObject.activeSelf)
            weaponRoot.gameObject.SetActive(true);

        Bounds localBounds = ComputeLocalBounds(weaponRoot);

        Transform targetParent = GetOrCreateContainer(owner.gameObject);
        weaponRoot.SetParent(targetParent, true);

        if (wasInVehicle)
        {
            float side = Mathf.Abs(vehicleExitSide) > 0.01f ? Mathf.Sign(vehicleExitSide) : 1f;
            Vector3 exitOffset = vehicleExitRight.sqrMagnitude > 0.0001f
                ? vehicleExitRight.normalized * (side * 0.55f)
                : Vector3.right * (side * 0.55f);
            weaponRoot.position += Vector3.up * 0.55f + exitOffset;
        }

        StopWeaponEffectsAndAudio(weaponRoot);
        SetLayerRecursively(weaponRoot, DebrisLayer);

        BoxCollider boxCollider = EnsureBoxCollider(weaponRoot, localBounds);
        boxCollider.sharedMaterial = GetOrCreatePhysicsMaterial();
        IgnoreOwnerCollisions(boxCollider, owner);

        Rigidbody rb = weaponRoot.GetComponent<Rigidbody>();
        if (!rb)
            rb = weaponRoot.gameObject.AddComponent<Rigidbody>();

        rb.mass = Mathf.Max(0.5f, mass);
        rb.centerOfMass = boxCollider.center;
        rb.linearDamping = 0.25f;
        rb.angularDamping = 0.45f;
        rb.useGravity = true;
        rb.isKinematic = false;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        rb.maxAngularVelocity = MaxAngularSpeed;

        Vector3 clampedBaseVelocity = Vector3.ClampMagnitude(baseVelocity, MaxBaseSpeed);
        rb.linearVelocity = clampedBaseVelocity;
        rb.angularVelocity = Vector3.zero;
        rb.WakeUp();

        ApplyDeathVelocity(rb, weaponRoot, boxCollider, deathInfo);

        if (rb.linearVelocity.sqrMagnitude > MaxLinearSpeed * MaxLinearSpeed)
            rb.linearVelocity = rb.linearVelocity.normalized * MaxLinearSpeed;

        var dropped = weaponRoot.GetComponent<DroppedWeapon>();
        if (!dropped)
            dropped = weaponRoot.gameObject.AddComponent<DroppedWeapon>();

        dropped.body = rb;
        dropped.dissolveEffectPrefab = dissolvePrefab;
        dropped.expireTime = Time.time + Mathf.Max(1f, lifetime);
        dropped.destroying = false;

        Register(dropped);
        return dropped;
    }

    public static void ApplyExplosionImpulse(Vector3 origin, float radius, float force)
    {
        PruneDestroyed();
        if (ActiveWeapons.Count == 0)
            return;

        float effectiveRadius = Mathf.Max(0.5f, radius * 3f);
        float forceScale = Mathf.Clamp(force / DefaultExplosionForce, 0.2f, 2.5f);

        for (int i = 0; i < ActiveWeapons.Count; i++)
        {
            DroppedWeapon weapon = ActiveWeapons[i];
            if (!weapon || !weapon.body || weapon.destroying)
                continue;

            Vector3 worldCenter = weapon.body.worldCenterOfMass;
            Vector3 delta = worldCenter - origin;
            float dist = delta.magnitude;
            if (dist >= effectiveRadius)
                continue;

            float falloff = Mathf.Clamp01(1f - dist / effectiveRadius);
            Vector3 radialDir = dist > 0.01f ? delta / dist : Vector3.up;
            Vector3 launchDir = (radialDir + Vector3.up * Random.Range(0.45f, 0.85f)).normalized;

            weapon.body.WakeUp();
            float deltaSpeed = Mathf.Lerp(2f, 14f, falloff) * forceScale;
            Vector3 deltaAngular = Random.onUnitSphere * (Mathf.Lerp(2f, 11f, falloff) * forceScale);

            weapon.body.linearVelocity = Vector3.ClampMagnitude(
                weapon.body.linearVelocity + launchDir * deltaSpeed,
                MaxLinearSpeed);
            weapon.body.angularVelocity = Vector3.ClampMagnitude(
                weapon.body.angularVelocity + deltaAngular,
                MaxAngularSpeed);
        }
    }

    static void ApplyDeathVelocity(Rigidbody rb, Transform weaponRoot, BoxCollider weaponCollider, in CharacterDeathInfo deathInfo)
    {
        // Compute center and closest point from transforms so this stays exact before the next physics step.
        Vector3 boxCenter = weaponCollider.center;
        Vector3 boxExtents = weaponCollider.size * 0.5f;
        Vector3 center = weaponRoot.TransformPoint(boxCenter);
        Vector3 deltaVelocity;
        Vector3 deltaAngular;

        switch (deathInfo.Cause)
        {
            case CharacterDeathCause.Projectile:
            {
                Vector3 dir = deathInfo.Direction.sqrMagnitude > 0.0001f
                    ? deathInfo.Direction.normalized
                    : Vector3.forward;

                float speedScale = deathInfo.Force > 1f
                    ? Mathf.Clamp(deathInfo.Force / 100f, 0.6f, 1.8f)
                    : 1f;
                if (deathInfo.IsHeavyShot)
                    speedScale *= 1.3f;

                Vector3 localHit = weaponRoot.InverseTransformPoint(deathInfo.Point);
                Vector3 localClosest = new Vector3(
                    Mathf.Clamp(localHit.x, boxCenter.x - boxExtents.x, boxCenter.x + boxExtents.x),
                    Mathf.Clamp(localHit.y, boxCenter.y - boxExtents.y, boxCenter.y + boxExtents.y),
                    Mathf.Clamp(localHit.z, boxCenter.z - boxExtents.z, boxCenter.z + boxExtents.z));
                Vector3 closestPoint = weaponRoot.TransformPoint(localClosest);

                float distToWeapon = Vector3.Distance(closestPoint, deathInfo.Point);
                float proximity = Mathf.InverseLerp(2.2f, 0.25f, distToWeapon);

                float forwardSpeed = Mathf.Lerp(2.8f, 6.2f, proximity) * speedScale;
                float upwardSpeed = Mathf.Lerp(2.2f, 3.8f, proximity) * Mathf.Lerp(1f, speedScale, 0.5f);
                Vector3 scatter = Random.insideUnitSphere * Mathf.Lerp(0.7f, 1.4f, proximity);
                deltaVelocity = dir * forwardSpeed + Vector3.up * upwardSpeed + scatter;

                // Use a clamped lever arm so off-center hits spin the weapon naturally without wild torque spikes.
                Vector3 lever = closestPoint - center;
                if (lever.sqrMagnitude > 0.45f * 0.45f)
                    lever = lever.normalized * 0.45f;

                Vector3 spinFromHit = Vector3.Cross(lever, deltaVelocity) * 2.2f;
                deltaAngular = spinFromHit + Random.onUnitSphere * (Random.Range(2.5f, 6.5f) * speedScale);
                break;
            }

            case CharacterDeathCause.Explosion:
            {
                float effectiveRadius = Mathf.Max(1.5f, deathInfo.Radius * 3f);
                float forceScale = Mathf.Clamp(deathInfo.Force / DefaultExplosionForce, 0.25f, 2.5f);
                Vector3 delta = center - deathInfo.Point;
                float dist = delta.magnitude;
                float falloff = Mathf.Clamp(1f - dist / effectiveRadius, 0.35f, 1f);

                Vector3 radialDir = dist > 0.01f ? delta / dist : Vector3.up;
                Vector3 launchDir = (radialDir + Vector3.up * Random.Range(0.55f, 0.95f)).normalized;
                float targetSpeed = Mathf.Lerp(8f, 16f, falloff) * forceScale;
                Vector3 scatter = Random.insideUnitSphere * 1.2f;

                deltaVelocity = launchDir * targetSpeed + scatter;
                deltaAngular = Random.onUnitSphere * (Random.Range(8f, 14f) * forceScale);
                break;
            }

            case CharacterDeathCause.FallOutOfWorld:
            {
                Vector3 drift = new Vector3(Random.Range(-1f, 1f), Random.Range(-0.2f, 0.5f), Random.Range(-1f, 1f));
                deltaVelocity = drift * 0.8f;
                deltaAngular = Random.onUnitSphere * Random.Range(1.5f, 3f);
                break;
            }

            default:
            {
                Vector3 horizontal = Random.insideUnitSphere;
                horizontal.y = 0f;
                if (horizontal.sqrMagnitude < 0.01f)
                    horizontal = Vector3.right;
                horizontal.Normalize();

                deltaVelocity = horizontal * Random.Range(1.2f, 2.2f) + Vector3.up * Random.Range(1.5f, 2.6f);
                deltaAngular = Random.onUnitSphere * Random.Range(2f, 4.5f);
                break;
            }
        }

        // Write velocities directly so speed/angular clamps take effect immediately, independent of FixedUpdate timing.
        rb.linearVelocity = Vector3.ClampMagnitude(rb.linearVelocity + deltaVelocity, MaxLinearSpeed);
        rb.angularVelocity = Vector3.ClampMagnitude(rb.angularVelocity + deltaAngular, MaxAngularSpeed);
    }

    static Bounds ComputeLocalBounds(Transform weaponRoot)
    {
        RendererBuffer.Clear();
        try
        {
            weaponRoot.GetComponentsInChildren(false, RendererBuffer);
            bool hasBounds = false;
            Vector3 min = Vector3.positiveInfinity;
            Vector3 max = Vector3.negativeInfinity;
            Matrix4x4 worldToRoot = weaponRoot.worldToLocalMatrix;

            for (int i = 0; i < RendererBuffer.Count; i++)
            {
                MeshRenderer mr = RendererBuffer[i];
                if (!mr || !mr.enabled)
                    continue;

                if (!mr.TryGetComponent(out MeshFilter mf) || !mf.sharedMesh)
                    continue;

                Bounds meshBounds = mf.sharedMesh.bounds;
                Matrix4x4 localMatrix = worldToRoot * mr.transform.localToWorldMatrix;
                Vector3 c = meshBounds.center;
                Vector3 e = meshBounds.extents;

                for (int ix = -1; ix <= 1; ix += 2)
                for (int iy = -1; iy <= 1; iy += 2)
                for (int iz = -1; iz <= 1; iz += 2)
                {
                    Vector3 corner = localMatrix.MultiplyPoint3x4(
                        new Vector3(c.x + e.x * ix, c.y + e.y * iy, c.z + e.z * iz));
                    min = Vector3.Min(min, corner);
                    max = Vector3.Max(max, corner);
                }

                hasBounds = true;
            }

            if (!hasBounds)
                return new Bounds(Vector3.zero, new Vector3(0.25f, 0.4f, 1f));

            Vector3 size = max - min;
            size.x = Mathf.Max(size.x, MinColliderThickness);
            size.y = Mathf.Max(size.y, MinColliderThickness);
            size.z = Mathf.Max(size.z, MinColliderThickness);
            return new Bounds((min + max) * 0.5f, size);
        }
        finally
        {
            RendererBuffer.Clear();
        }
    }

    static BoxCollider EnsureBoxCollider(Transform weaponRoot, in Bounds localBounds)
    {
        BoxCollider box = weaponRoot.GetComponent<BoxCollider>();
        if (!box)
            box = weaponRoot.gameObject.AddComponent<BoxCollider>();

        box.center = localBounds.center;
        box.size = localBounds.size;
        box.isTrigger = false;
        box.enabled = true;
        return box;
    }

    static void IgnoreOwnerCollisions(Collider weaponCollider, Character owner)
    {
        if (owner.characterController && owner.characterController.enabled && owner.characterController.gameObject.activeInHierarchy)
            Physics.IgnoreCollision(weaponCollider, owner.characterController, true);

        if (owner.bodyparts == null)
            return;

        OwnerColliderBuffer.Clear();
        try
        {
            for (int i = 0; i < owner.bodyparts.Length; i++)
            {
                Rigidbody part = owner.bodyparts[i];
                if (!part)
                    continue;

                OwnerColliderBuffer.Clear();
                part.GetComponents(OwnerColliderBuffer);
                for (int j = 0; j < OwnerColliderBuffer.Count; j++)
                {
                    Collider col = OwnerColliderBuffer[j];
                    if (col && col.enabled && col.gameObject.activeInHierarchy)
                        Physics.IgnoreCollision(weaponCollider, col, true);
                }
            }
        }
        finally
        {
            OwnerColliderBuffer.Clear();
        }
    }

    static void StopWeaponEffectsAndAudio(Transform weaponRoot)
    {
        AudioBuffer.Clear();
        try
        {
            weaponRoot.GetComponentsInChildren(true, AudioBuffer);
            for (int i = 0; i < AudioBuffer.Count; i++)
            {
                AudioSource source = AudioBuffer[i];
                if (!source)
                    continue;
                source.loop = false;
                source.Stop();
            }
        }
        finally
        {
            AudioBuffer.Clear();
        }

        ParticleBuffer.Clear();
        try
        {
            weaponRoot.GetComponentsInChildren(true, ParticleBuffer);
            for (int i = 0; i < ParticleBuffer.Count; i++)
            {
                ParticleSystem ps = ParticleBuffer[i];
                if (!ps)
                    continue;
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }
        finally
        {
            ParticleBuffer.Clear();
        }
    }

    static void SetLayerRecursively(Transform root, int layer)
    {
        TransformBuffer.Clear();
        try
        {
            root.GetComponentsInChildren(true, TransformBuffer);
            for (int i = 0; i < TransformBuffer.Count; i++)
            {
                Transform t = TransformBuffer[i];
                if (t)
                    t.gameObject.layer = layer;
            }
        }
        finally
        {
            TransformBuffer.Clear();
        }
    }

    static Transform GetOrCreateContainer(GameObject context)
    {
        if (container)
            return container;

        var go = new GameObject("Dropped Weapons");
        if (context && context.scene.IsValid() && go.scene != context.scene)
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, context.scene);
        container = go.transform;
        return container;
    }

    static PhysicsMaterial GetOrCreatePhysicsMaterial()
    {
        if (sharedPhysicsMaterial)
            return sharedPhysicsMaterial;

        sharedPhysicsMaterial = new PhysicsMaterial("DroppedWeapon")
        {
            dynamicFriction = 0.55f,
            staticFriction = 0.65f,
            bounciness = 0.18f,
            frictionCombine = PhysicsMaterialCombine.Average,
            bounceCombine = PhysicsMaterialCombine.Average,
        };
        return sharedPhysicsMaterial;
    }

    static void Register(DroppedWeapon weapon)
    {
        PruneDestroyed();
        if (!ActiveWeapons.Contains(weapon))
            ActiveWeapons.Add(weapon);

        while (ActiveWeapons.Count > MaxActiveWeapons)
        {
            DroppedWeapon oldest = ActiveWeapons[0];
            ActiveWeapons.RemoveAt(0);
            if (oldest)
                oldest.Despawn(oldest.transform.position.y > MinWorldY);
        }
    }

    static void PruneDestroyed()
    {
        for (int i = ActiveWeapons.Count - 1; i >= 0; i--)
        {
            if (!ActiveWeapons[i])
                ActiveWeapons.RemoveAt(i);
        }
    }

    void Update()
    {
        if (destroying)
            return;

        if (transform.position.y < MinWorldY)
        {
            Despawn(false);
        }
        else if (Time.time >= expireTime)
        {
            Despawn(true);
        }
    }

    void Despawn(bool withEffect)
    {
        if (destroying)
            return;
        destroying = true;

        ActiveWeapons.Remove(this);

        if (withEffect && dissolveEffectPrefab)
        {
            Vector3 pos = body ? body.worldCenterOfMass : transform.position;
            ParticleSystem effect = Instantiate(dissolveEffectPrefab, pos, Quaternion.identity);
            effect.Play();
        }

        Destroy(gameObject);
    }

    void OnDestroy()
    {
        ActiveWeapons.Remove(this);
    }
}
