using UnityEngine;
using UnityEngine.Pool;
using Random = UnityEngine.Random;

public class Grenka : MonoBehaviour
{
    [SerializeField] float explosionDelay = 0.8f;
    [SerializeField] new Collider collider;
    [SerializeField] float forceDebris = 18f;
    [SerializeField] int damage = 50;
    [SerializeField] int radius = 5;

    [Space]

    [SerializeField] AudioClip grenkaThrow;
    [SerializeField] AudioClip[] booms;

    Character owner;
    bool wasContact;
    float lifeTime;

    const int PiecesPerExplosion = 11;

    public static bool TryRemoveDebris(GameObject block, out byte id)
    {
        id = 0;
        var world = WorldGeneratorInit.Inst;
        return world && world.GrenadeDebris != null && world.GrenadeDebris.TryReturn(block, out id);
    }

    public void Init(Character character)
    {
        owner = character;

        var throwSound = Pool.GetSound(grenkaThrow, transform.position);
        throwSound.Play();
    }

    private void Update()
    {
        lifeTime += Time.deltaTime;
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (lifeTime < .03f || wasContact) return;
        wasContact = true;
        Pool.GetGrenkaLandedSound(transform.position).Play();
        Invoke(nameof(Detonate), explosionDelay);
    }

    void Detonate()
    {
        Explosion();
        Destroy(gameObject);
    }

    private void Explosion()
    {
        var center = transform.position;
        var clip = booms[Random.Range(0, booms.Length)];
        var boom = Pool.GetBoomSound(center);
        boom.clip = clip;
        boom.Play();
        Pool.GetExplossion(center).Play();

        // Hold both leases through damage callbacks, which may cause another blast.
        using var blockLease = ListPool<DestructedBlockData>.Get(out var destroyedBlocks);
        WorldEditor.Explosion(center, radius, destroyedBlocks);
        ShotFeedback.Instance.Explosion(center, destroyedBlocks, owner);
        const float explosionRadius = 5f;
        const float explosionForce = 5000f;
        using var targetLease = ListPool<Character>.Get(out var chars);
        PhysicsExplosioner.Boom(center, explosionRadius, explosionForce, chars);
        DroppedWeapon.ApplyExplosionImpulse(center, explosionRadius, explosionForce);

        foreach (var character in chars)
        {
            if (!character || !character.healthComponent) continue;
            character.healthComponent.LastDamager = owner;
            character.healthComponent.LastDamageInfo = CharacterDeathInfo.FromExplosion(
                center, explosionRadius, explosionForce);
            character.healthComponent.Value -= damage;
        }

        var world = WorldGeneratorInit.Inst;
        if (destroyedBlocks.Count < PiecesPerExplosion || !world || world.GrenadeDebris == null) return;
        for (int i = 0; i < PiecesPerExplosion; i++)
        {
            byte blockId = destroyedBlocks[Random.Range(0, destroyedBlocks.Count)].ID;
            var direction = new Vector3(Random.Range(-3f, 3f), Random.Range(.1f, 3f),
                Random.Range(-3f, 3f)).normalized;
            world.GrenadeDebris.Spawn(blockId, center, direction, forceDebris);
        }
    }
}
