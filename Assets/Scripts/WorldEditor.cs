using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class WorldEditor : MonoBehaviour
{
    public static void Explosion(Vector3 pos, int radius, List<DestructedBlockData> destroyedBlocks)
    {
        List<Chunck> chuncksForUpdate = new List<Chunck>();

        int length = radius;
        for (int xRange = -length; xRange <= length; xRange++)
        {
            for (int yRange = -length; yRange <= length; yRange++)
            {
                for (int zRange = -length; zRange <= length; zRange++)
                {
                    Vector3 normalPos = pos;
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

                    //print($"{xLocal} === {yLocal} === {zLocal} ### {chunck.transform.position}");
                    var blockID = chunck.blocks[xLocal, yLocal, zLocal];
                    if(blockID > 0)
                    {
                        destroyedBlocks.Add(new DestructedBlockData() { ID = blockID, pos = blockPos });
                    }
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
                        //var worldSize = WorldGeneratorInit.Inst.chunkCount;

                        //int xIdx = Mathf.FloorToInt(blockInOtherChunckPos.x / WorldGeneratorInit.Inst.size);
                        //int yIdx = Mathf.FloorToInt(blockInOtherChunckPos.y / WorldGeneratorInit.Inst.size);
                        //int zIdx = Mathf.FloorToInt(blockInOtherChunckPos.z / WorldGeneratorInit.Inst.size);

                        //if (xIdx < 0 || xIdx >= worldSize || yIdx < 0 || yIdx >= worldSize|| zIdx < 0 || zIdx >= worldSize)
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

        foreach (var chunck in chuncksForUpdate)
        {
            MeshGenerator.Singlton.AddChunckToUpdate(chunck);
            //var mesh = MeshGenerator.Singlton.UpdateMesh(chunck);

            //chunck.meshFilter.mesh = mesh;
            //chunck.collider.sharedMesh = mesh;
        }
    }

    public static void WorldDestruction(RaycastHit hit, int radius)
    {
        List<Chunck> chuncksForUpdate = new List<Chunck>();

        int length = radius;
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
                    int zChucnk = Mathf.FloorToInt(blockPos.z / WorldGeneratorInit.Inst.size);

                    Vector3 key = new Vector3(xChucnk, 0, zChucnk);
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

                    var worldSize = WorldGeneratorInit.Inst.chunkCount;

                    // Чекаем соседние чанки
                    // Чтобы обновить чанк, если вдруг прилегающий блок соседнего
                    // чанка был разрушен и тогда нужно обновить меш, чтобы не было дырки
                    for (int p = 0; p < 6; p++)
                    {
                        var blockLocalPos = new Vector3(xLocal, yLocal, zLocal);

                        Vector3 checkingBlockPos = blockLocalPos + faceChecks[p];
                        var blockInOtherChunckPos = checkingBlockPos + chunckPos;

                        int xIdx = Mathf.FloorToInt(blockInOtherChunckPos.x / WorldGeneratorInit.Inst.size);
                        int zIdx = Mathf.FloorToInt(blockInOtherChunckPos.z / WorldGeneratorInit.Inst.size);

                        if (xIdx < 0 || xIdx >= worldSize || zIdx < 0 || zIdx >= worldSize)
                            continue;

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

        foreach (var chunck in chuncksForUpdate)
        {
            var mesh = MeshGenerator.Singlton.UpdateMesh(chunck);

            chunck.meshFilter.mesh = mesh;
            chunck.collider.sharedMesh = mesh;
        }
    }

    static bool IsBlockChunk(int x, int y, int z)
    {
        var size = WorldGeneratorInit.Inst.size;

        if (x < 0 || x > size - 1 || y < 0 || y > size - 1 || z < 0 || z > size - 1)
            return false;
        else
            return true;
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
}

public struct DestructedBlockData
{
    public byte ID;
    public Vector3 pos;
}
