using System;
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
    [NonSerialized] public bool hasGeometry;
    [NonSerialized] public bool inDrawDistance = true;
    bool removed;
    Vector3Int minRemoved, maxRemoved;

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
        else
        {
            var cell = new Vector3Int(x, y, z);
            minRemoved = removed ? Vector3Int.Min(minRemoved, cell) : cell;
            maxRemoved = removed ? Vector3Int.Max(maxRemoved, cell) : cell;
            removed = true;
        }

        return true;
    }

    internal void WakeUnsupported()
    {
        if (!removed) return;
        removed = false;
        // X is stored one voxel to the right. Include contact offsets just
        // outside the edited cells, after the replacement mesh is installed.
        var center = pos + (Vector3)(minRemoved + maxRemoved) * .5f + new Vector3(-.5f, .5f, .5f);
        var extents = (Vector3)(maxRemoved - minRemoved) * .5f + Vector3.one * .63f;
        PhysicsDetail.WakeOverlapping(center, extents);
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

    public void SetGeometryState(bool hasMeshGeometry)
    {
        hasGeometry = hasMeshGeometry;
        ApplyRendererVisibility();
    }

    public void SetInDrawDistance(bool visible)
    {
        if (inDrawDistance == visible)
            return;

        inDrawDistance = visible;
        ApplyRendererVisibility();
    }

    public void ApplyRendererVisibility()
    {
        bool shouldEnable = hasGeometry && inDrawDistance;
        if (renderer != null && renderer.enabled != shouldEnable)
            renderer.enabled = shouldEnable;
    }

    public void ReleaseResources(bool immediate = false)
    {
        hasGeometry = false;
        inDrawDistance = true;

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
