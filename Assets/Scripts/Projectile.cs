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
                health.valueChanged += Health_Changed;
            }

            if (raycastHit.transform.gameObject.layer == 9)
            {
                StartCoroutine(WorldDestruction(raycastHit));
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

        //var hits = Physics.RaycastAll(previousPos, dir, dir.magnitude);

        //foreach (var hit in hits)
        //{
        //    if (hit.collider.transform == characterTransform
        //     || hit.collider.transform.root == characterTransform)
        //        continue;

        //    if (hit.transform.gameObject.layer == 8)
        //    {
        //        lastHit = hit;

        //        var health = hit.transform.GetComponent<HealthComponent>();
        //        if (!health)
        //            health = hit.transform.GetComponentInParent<HealthComponent>();
        //        health.Value -= damage;
        //        health.valueChanged += Health_Changed;
        //    }

        //    if (hit.transform.gameObject.layer == 9)
        //        WorldDestruction(hit);

        //    if (hit.transform.gameObject.layer == 10)
        //    {
        //        Destroy(hit.transform.gameObject);
        //    }

        //    Destroy(gameObject);

        //    break;
        //}

        previousPos = transform.position;
    }

    private void Health_Changed(HealthComponent health, Character damager)
    {
        if(health.Value <= 0)
        {
            PhysicsExplosioner.Boom(raycastHit.point, 1.1f, 380);
        }
    }

    public static readonly Vector3[] faceChecks = new Vector3[6]
    {
        new Vector3( 0.0f, 0.0f,-1.0f),
        new Vector3( 0.0f, 0.0f, 1.0f),
        new Vector3( 0.0f, 1.0f, 0.0f),
        new Vector3( 0.0f,-1.0f, 0.0f),
        new Vector3(-1.0f, 0.0f, 0.0f),
        new Vector3( 1.0f, 0.0f, 0.0f),
    };

    IEnumerator WorldDestruction(RaycastHit hit)
    {
        List<Chunck> chuncksForUpdate = new List<Chunck>();

        int length = destructionRadius;
        for (int xRange = -length; xRange <= length; xRange++)
        {
            for (int yRange = -length; yRange <= length; yRange++)
            {
                for (int zRange = -length; zRange <= length; zRange++)
                {
                    Vector3 normalPos = hit.point - (hit.normal / 2);
                    var offset = new Vector3(xRange, yRange, zRange);

                    var dist = Vector3.Distance(normalPos, normalPos + offset);
                    if (dist > length)
                        continue;

                    normalPos += offset;

                    normalPos.y = normalPos.y < 0 ? 0 : normalPos.y;

                    int x = Mathf.FloorToInt(normalPos.x);
                    int y = Mathf.FloorToInt(normalPos.y);
                    int z = Mathf.FloorToInt(normalPos.z);

                    Vector3 blockPos = new Vector3(x, y, z);

                    blockPos += Vector3.right;

                    int xChucnk = Mathf.FloorToInt(blockPos.x / WorldGeneratorInit.Inst.size);
                    int yChucnk = Mathf.FloorToInt(blockPos.y / WorldGeneratorInit.Inst.size);
                    int zChucnk = Mathf.FloorToInt(blockPos.z / WorldGeneratorInit.Inst.size);

                    Vector3 key = new Vector3(xChucnk, yChucnk, zChucnk);
                    Chunck chunck;
                    if (WorldGeneratorInit.Inst.chuncks.ContainsKey(key))
                        chunck = WorldGeneratorInit.Inst.chuncks[key];
                    else
                        continue;

                    //print(chunck.name);

                    var chunckPos = chunck.transform.position;

                    int xLocal = (int)(x - chunckPos.x) + 1;
                    int yLocal = (int)(y - chunckPos.y);
                    int zLocal = (int)(z - chunckPos.z);

                    //print($"{xLocal} === {yLocal} === {zLocal}");
                    chunck.blocks[xLocal, yLocal, zLocal] = 0;

                    if (!chuncksForUpdate.Contains(chunck))
                        chuncksForUpdate.Add(chunck);
                    //var mesh = MeshGenerator.Singlton.UpdateMesh(chunck);

                    //chunck.meshFilter.mesh = mesh;
                    //chunck.collider.sharedMesh = mesh;


                    // Чекаем соседние чанки
                    // Чтобы обновить чанк, если вдруг прилегающий блок соседнего
                    // чанка был разрушен и тогда нужно обновить меш, чтобы не было дырки
                    for (int p = 0; p < 6; p++)
                    {
                        var blockLocalPos = new Vector3(xLocal, yLocal, zLocal);

                        Vector3 checkingBlockPos = blockLocalPos + faceChecks[p];
                        //var blockInOtherChunckPos = checkingBlockPos + chunckPos;

                        //int xIdx = Mathf.FloorToInt(blockInOtherChunckPos.x / WorldGeneratorInit.Inst.size);
                        //int yIdx = Mathf.FloorToInt(blockInOtherChunckPos.y / WorldGeneratorInit.Inst.size);
                        //int zIdx = Mathf.FloorToInt(blockInOtherChunckPos.z / WorldGeneratorInit.Inst.size);

                        //var worldSize = WorldGeneratorInit.Inst.chunkCount;

                        //if (xIdx < 0 || xIdx >= worldSize || zIdx < 0 || zIdx >= worldSize)
                        //    continue;

                        if (!IsBlockChunk((int)checkingBlockPos.x, (int)checkingBlockPos.y, (int)checkingBlockPos.z))
                        {
                            var otherChunck = WorldGeneratorInit.Inst.GetChunckFast(checkingBlockPos + chunckPos);

                            if (!chuncksForUpdate.Contains(otherChunck))
                                chuncksForUpdate.Add(otherChunck);

                            //var otherMesh = MeshGenerator.Singlton.UpdateMesh(otherChunck);
                            //otherChunck.meshFilter.mesh = otherMesh;
                            //otherChunck.collider.sharedMesh = otherMesh;
                        }
                    }
                }
            }
        }

        StartCoroutine(UpdateChuncksMesh(chuncksForUpdate));
        //foreach (var chunck in chuncksForUpdate)
        //{
        //    var mesh = MeshGenerator.Singlton.UpdateMesh(chunck);

        //    chunck.meshFilter.mesh = mesh;
        //    chunck.collider.sharedMesh = mesh;
        //}

        yield return null;
    }

    IEnumerator UpdateChuncksMesh(List<Chunck> chuncks)
    {
        foreach (var chunck in chuncks)
        {
            MeshGenerator.Singlton.AddChunckToUpdate(chunck);
            //var mesh = MeshGenerator.Singlton.UpdateMesh(chunck);

            //chunck.meshFilter.mesh = mesh;
            //chunck.collider.sharedMesh = mesh;
        }

        yield return null;
    }


    bool IsBlockChunk(int x, int y, int z)
    {
        var size = WorldGeneratorInit.Inst.size;
        if (x < 0 || x > size - 1 || y < 0 || y > size - 1 || z < 0 || z > size - 1)
            return false;
        else
            return true;
    }
}
