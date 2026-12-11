using Unity.Collections;
using UnityEngine;

public class Chunck : MonoBehaviour
{
    public new MeshRenderer renderer;
    public MeshFilter meshFilter;
    public new MeshCollider collider;
    public Vector3 pos;

    public NativeArray<byte> blocks;
    public int size;
    public Vector3Int key;
    public Mesh mesh;
    public bool hasSolid;

    public int FlatIndex(int x, int y, int z)
    {
        return (x * size * size) + (z * size) + y;
    }

    public byte GetBlock(int x, int y, int z)
    {
        if (!blocks.IsCreated || x < 0 || x >= size || y < 0 || y >= size || z < 0 || z >= size)
            return 0;

        return blocks[(x * size * size) + (z * size) + y];
    }

    public bool SetBlock(int x, int y, int z, byte id)
    {
        if (!blocks.IsCreated || x < 0 || x >= size || y < 0 || y >= size || z < 0 || z >= size)
            return false;

        int idx = (x * size * size) + (z * size) + y;
        if (blocks[idx] == id)
            return false;

        blocks[idx] = id;
        if (id != 0)
            hasSolid = true;

        return true;
    }

    public Mesh GetOrCreateMesh()
    {
        if (mesh == null)
        {
            mesh = new Mesh
            {
                name = $"ChunkMesh_{key.x}_{key.y}_{key.z}"
            };
        }

        return mesh;
    }

    public void ReleaseResources(bool immediate = false)
    {
        if (blocks.IsCreated)
            blocks.Dispose();

        if (mesh != null)
        {
            if (immediate)
                DestroyImmediate(mesh);
            else
                Destroy(mesh);
            mesh = null;
        }
    }

    private void OnDestroy()
    {
        ReleaseResources(!Application.isPlaying);
    }
}
