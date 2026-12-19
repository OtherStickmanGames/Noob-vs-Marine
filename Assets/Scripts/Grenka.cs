using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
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

    const int DebrisLimit = 80;
    static readonly List<(GameObject block, byte id)> debris = new List<(GameObject, byte)>(DebrisLimit + 1);

    public static bool TryRemoveDebris(GameObject block, out byte id)
    {
        for (int i = 0; i < debris.Count; i++)
        {
            if (debris[i].block != block) continue;
            id = debris[i].id;
            debris.RemoveAt(i);
            return true;
        }

        id = 0;
        return false;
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
        if (lifeTime < 0.03f)
            return;

        if (!wasContact)
        {
            //print(collision.gameObject + "   " + lifeTime);
            wasContact = true;

            var landedSound = Pool.GetGrenkaLandedSound(transform.position);
            landedSound.Play();

            StartCoroutine(Delay());
            
            IEnumerator Delay()
            {
                yield return new WaitForSeconds(explosionDelay);

                Explosion();

                Destroy(gameObject);
            }
        }
    }

    private void Explosion()
    {
        //print("Áäûù!");
        
        var clip = booms[Random.Range(0, booms.Length)];
        var boom = Pool.GetBoomSound(transform.position);
        boom.clip = clip;
        boom.Play();
        //AudioSource.PlayClipAtPoint(booms[Random.Range(0, booms.Length)], transform.position);

        var explossion = Pool.GetExplossion(transform.position);
        explossion.Play();
        //Instantiate(explossionEffectPrefab, transform.position, Quaternion.identity);
        List<DestructedBlockData> destroyedBlocks = new List<DestructedBlockData>();
        WorldEditor.Explosion(transform.position, radius, destroyedBlocks);
        ShotFeedback.Instance.Explosion(transform.position, destroyedBlocks, owner);
        const float explosionRadius = 5f;
        const float explosionForce = 5000f;
        var chars = PhysicsExplosioner.Boom(transform.position, explosionRadius, explosionForce);
        DroppedWeapon.ApplyExplosionImpulse(transform.position, explosionRadius, explosionForce);

        foreach (var character in chars)
        {
            if (!character || !character.healthComponent)
                continue;

            character.healthComponent.LastDamager = owner;
            character.healthComponent.LastDamageInfo = CharacterDeathInfo.FromExplosion(
                transform.position, explosionRadius, explosionForce);
            character.healthComponent.Value -= damage;
        }

        if (destroyedBlocks.Count < 11)
            return;

        DropedBlockGenerator blockGenerator = new DropedBlockGenerator();
        for (int i = 0; i < 11; i++)
        {
            var blockID = destroyedBlocks[Random.Range(0, destroyedBlocks.Count)].ID;
            var dropedBlock = new GameObject($"Droped Block - {blockID}");
            dropedBlock.AddComponent<MeshRenderer>().sharedMaterial = WorldGeneratorInit.Inst.mat;
            dropedBlock.AddComponent<MeshFilter>().sharedMesh = blockGenerator.GetSharedCenteredMesh(blockID);
            dropedBlock.layer = 10;
            dropedBlock.transform.SetParent(WorldGeneratorInit.Inst.transform);

            var xOffset = Random.Range(-3f, 3f);
            var yOffset = Random.Range(0.1f, 3f);
            var zOffset = Random.Range(-3f, 3f);
            var randomDirection = new Vector3(xOffset, yOffset, zOffset);

            var dir = randomDirection.normalized;
            dropedBlock.transform.position = transform.position + dir;
            dropedBlock.transform.forward = dir;

            var body = dropedBlock.AddComponent<Rigidbody>();
            body.AddForce(dir * forceDebris, ForceMode.Impulse);
            dropedBlock.AddComponent<BoxCollider>();


            debris.Add((dropedBlock, blockID));

            if (debris.Count > DebrisLimit)
            {
                var d = debris[0].block;
                debris.RemoveAt(0);
                Destroy(d);
            }
        }   
    }
}
