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

    public static List<GameObject> debris = new List<GameObject>();

   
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
        
        ShotFeedback.Instance.Explosion(transform.position);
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
        var chars = PhysicsExplosioner.Boom(transform.position, 5);

        foreach (var character in chars)
        {
            character.healthComponent.LastDamager = owner;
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


            debris.Add(dropedBlock);

            if(debris.Count > 80)
            {
                var d = debris[0];
                debris.RemoveAt(0);
                Destroy(d);
            }
        }   
    }
}
