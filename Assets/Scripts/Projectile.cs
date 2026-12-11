using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class Projectile : MonoBehaviour
{
    public int damage = 1;
    public int destructionRadius = 3;
    public float speed = 50;

    Transform characterTransform;
    Character owner;
    RaycastHit raycastHit;
    Vector3 dir;
    Vector3 raycastDir;
    Vector3 previousPos;

    float characterSpeed;
    float lifetime;
    int raycastHitCount;
    int i;

    static RaycastHit[] hits = new RaycastHit[5];


    public void Init(Vector3 dir, Character player)
    {
        owner = player;
        this.dir = dir;
        characterTransform = player.transform;
        characterSpeed = player.characterController.velocity.magnitude;

        previousPos = transform.position;
        transform.position += player.characterController.velocity * 0.05f;
    }

    private void Update()
    {
        transform.position += speed * Time.deltaTime * dir;
        lifetime += Time.deltaTime;

        if (lifetime > 10)
        {
            Destroy(gameObject);
        }
        else
        {
            CheckCollision();
        }
    }

    void CheckCollision()
    {
        raycastDir = transform.position - previousPos;

        raycastHitCount = Physics.RaycastNonAlloc(previousPos, raycastDir, hits, raycastDir.magnitude);
        for (i = 0; i < raycastHitCount; i++)
        {
            raycastHit = hits[i];
            
            if (raycastHit.collider.transform == characterTransform
             || raycastHit.collider.transform.root == characterTransform)
                continue;

            if (raycastHit.transform.gameObject.layer == 8)
            {
                var health = raycastHit.transform.GetComponent<HealthComponent>();
                if (!health)
                    health = raycastHit.transform.GetComponentInParent<HealthComponent>();
                health.LastDamager = owner;
                health.Value -= damage;

                if (health.Value <= 0)
                {
                    PhysicsExplosioner.Boom(raycastHit.point, 1.1f, 380);
                }
            }

            if (raycastHit.transform.gameObject.layer == 9)
            {
                WorldDestruction(raycastHit);
                var effect = Pool.GetEffect(raycastHit.point);
                effect.Play();
                effect.transform.forward = raycastHit.normal;
            }

            if (raycastHit.transform.gameObject.layer == 10)
            {
                Grenka.debris.Remove(raycastHit.transform.gameObject);
                var effect = Pool.GetEffect(raycastHit.point);
                effect.Play();
                effect.transform.forward = raycastHit.normal;
                Destroy(raycastHit.transform.gameObject);
            }

            Destroy(gameObject);

            break;
        }

        previousPos = transform.position;
    }

    void WorldDestruction(RaycastHit hit)
    {
        if (WorldGeneratorInit.Inst == null)
            return;

        Vector3 center = hit.point - (hit.normal * 0.5f);
        WorldGeneratorInit.Inst.DestroySphere(center, destructionRadius, null, rebuildImmediate: false);
    }
}