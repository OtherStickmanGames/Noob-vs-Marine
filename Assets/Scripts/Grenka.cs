using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Random = UnityEngine.Random;

public class Grenka : MonoBehaviour
{
    [SerializeField] float explosionDelay = 0.8f;
    [SerializeField] new Collider collider;
    [SerializeField] GameObject explossionEffectPrefab;
    [SerializeField] float forceDebris = 18f;
    [SerializeField] int damage = 50;
    [SerializeField] int radius = 5;

    Character owner;
    bool wasContact;
    float lifeTime;

    public static List<GameObject> debris = new List<GameObject>();

   
    public void Init(Character character)
    {
        owner = character;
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

            StartCoroutine(Delay());
            //LeanTween.delayedCall(explosionDelay, Explosion);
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
        Instantiate(explossionEffectPrefab, transform.position, Quaternion.identity);
        List<byte> destroyedBlocks = new List<byte>();
        WorldEditor.Explosion(transform.position, radius, destroyedBlocks);
        var chars = PhysicsExplosioner.Boom(transform.position, 5);

        foreach (var character in chars)
        {
            character.healthComponent.Value -= damage;
            character.healthComponent.LastDamager = owner;
        }

        if (destroyedBlocks.Count < 11)
            return;

        DropedBlockGenerator blockGenerator = new DropedBlockGenerator();
        for (int i = 0; i < 11; i++)
        {
            var blockID = destroyedBlocks[Random.Range(0, destroyedBlocks.Count)];
            var dropedBlock = new GameObject($"Droped Block - {blockID}");
            dropedBlock.AddComponent<MeshRenderer>().material = WorldGeneratorInit.Inst.mat;
            dropedBlock.AddComponent<MeshFilter>().mesh = blockGenerator.GenerateMesh(blockID);
            dropedBlock.layer = 10;
            dropedBlock.transform.SetParent(WorldGeneratorInit.Inst.transform);

            var xOffset = Random.Range(-3f, 3f);
            var yOffset = Random.Range(0.1f, 3f);
            var zOffset = Random.Range(-3f, 3f);
            var randomOffset = new Vector3(xOffset, yOffset, zOffset);

            var dir = randomOffset.normalized;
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
