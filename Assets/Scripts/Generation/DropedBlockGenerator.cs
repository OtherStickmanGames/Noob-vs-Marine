using System.Collections.Generic;
using UnityEngine;

public class DropedBlockGenerator
{
    readonly Dictionary<BlockSide, List<Vector3>> blockVerticesSet;
    readonly Dictionary<BlockSide, List<int>> blockTrianglesSet;

    readonly List<Vector3> vertices = new List<Vector3>(24);
    readonly List<Vector3> normals = new List<Vector3>(24);
    readonly List<int> triangulos = new List<int>(36);
    readonly List<Vector2> uvs = new List<Vector2>(24);
    readonly List<Vector2> uvTiles = new List<Vector2>(24);
    readonly List<Color32> colors = new List<Color32>(24);

    static readonly Dictionary<byte, Mesh> CachedCenteredMeshes = new Dictionary<byte, Mesh>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetCache()
    {
        CachedCenteredMeshes.Clear();
    }

    public static void ClearMeshCache()
    {
        foreach (var kv in CachedCenteredMeshes)
        {
            if (kv.Value != null)
            {
                if (Application.isPlaying) Object.Destroy(kv.Value);
                else Object.DestroyImmediate(kv.Value);
            }
        }
        CachedCenteredMeshes.Clear();
    }

    public DropedBlockGenerator()
    {
        blockVerticesSet = new Dictionary<BlockSide, List<Vector3>>();
        blockTrianglesSet = new Dictionary<BlockSide, List<int>>();

        DictionaryInits();
        InitTriangulos();
    }

    /// <summary>
    /// Returns a cached centered debris cube mesh for the given block ID so grenade explosions do not leak GPU meshes.
    /// </summary>
    public Mesh GetSharedCenteredMesh(byte blockID)
    {
        if (CachedCenteredMeshes.TryGetValue(blockID, out Mesh cached) && cached != null)
            return cached;

        Mesh mesh = GenerateMesh(blockID);
        CachedCenteredMeshes[blockID] = mesh;
        return mesh;
    }

    internal Mesh GenerateMesh(byte blockID)
    {
        return BuildCubeMesh(blockID, 0.5f, -0.5f, -0.5f);
    }

    internal Mesh GenerateMeshBlock(byte blockID)
    {
        return BuildCubeMesh(blockID, 0f, 0f, 0f);
    }

    Mesh BuildCubeMesh(byte blockID, float offsetX, float offsetY, float offsetZ)
    {
        Mesh mesh = new Mesh { name = $"Block_{blockID}" };

        triangulos.Clear();
        vertices.Clear();
        normals.Clear();
        uvs.Clear();
        uvTiles.Clear();
        colors.Clear();

        BlockUVS b = BlockUVS.GetBlock(blockID);

        CreateBlockSide(BlockSide.Front, offsetX, offsetY, offsetZ, b);
        CreateBlockSide(BlockSide.Back, offsetX, offsetY, offsetZ, b);
        CreateBlockSide(BlockSide.Right, offsetX, offsetY, offsetZ, b);
        CreateBlockSide(BlockSide.Left, offsetX, offsetY, offsetZ, b);
        CreateBlockSide(BlockSide.Top, offsetX, offsetY, offsetZ, b);
        CreateBlockSide(BlockSide.Bottom, offsetX, offsetY, offsetZ, b);

        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetUVs(3, uvTiles);
        mesh.SetColors(colors);
        mesh.SetTriangles(triangulos, 0, true);
        return mesh;
    }

    void CreateBlockSide(BlockSide side, float x, float y, float z, BlockUVS b)
    {
        List<Vector3> vrtx = blockVerticesSet[side];
        List<int> trngls = blockTrianglesSet[side];
        int vStart = vertices.Count;

        for (int i = 0; i < 6; i++)
            triangulos.Add(trngls[i] - 1 + vStart);

        for (int i = 0; i < 4; i++)
            vertices.Add(new Vector3(x + vrtx[i].x, y + vrtx[i].y, z + vrtx[i].z));

        Vector3 normal;
        byte shade;
        switch (side)
        {
            case BlockSide.Front:
                normal = Vector3.forward;
                shade = 224;
                break;
            case BlockSide.Back:
                normal = Vector3.back;
                shade = 224;
                break;
            case BlockSide.Right:
                normal = Vector3.right;
                shade = 240;
                break;
            case BlockSide.Left:
                normal = Vector3.left;
                shade = 240;
                break;
            case BlockSide.Top:
                normal = Vector3.up;
                shade = 255;
                break;
            default:
                normal = Vector3.down;
                shade = 184;
                break;
        }

        Color32 faceColor = new Color32(shade, shade, shade, 255);
        for (int i = 0; i < 4; i++)
        {
            normals.Add(normal);
            colors.Add(faceColor);
        }

        AddUVS(side, b);
    }

    void AddUVS(BlockSide side, BlockUVS b)
    {
        int texX;
        int texY;
        switch (side)
        {
            case BlockSide.Top:
                texX = b.TextureX;
                texY = b.TextureY;
                break;
            case BlockSide.Bottom:
                texX = b.TextureXBottom;
                texY = b.TextureYBottom;
                break;
            default:
                texX = b.TextureXSide;
                texY = b.TextureYSide;
                break;
        }

        uvs.Add(new Vector2(0f, 0f));
        uvs.Add(new Vector2(1f, 0f));
        uvs.Add(new Vector2(1f, 1f));
        uvs.Add(new Vector2(0f, 1f));

        var tile = new Vector2(texX, texY);
        uvTiles.Add(tile);
        uvTiles.Add(tile);
        uvTiles.Add(tile);
        uvTiles.Add(tile);
    }

    void DictionaryInits()
    {
        blockVerticesSet[BlockSide.Front] = new List<Vector3>
        {
            new Vector3(0, 0, 1),
            new Vector3(-1, 0, 1),
            new Vector3(-1, 1, 1),
            new Vector3(0, 1, 1),
        };
        blockVerticesSet[BlockSide.Back] = new List<Vector3>
        {
            new Vector3(0, 0, 0),
            new Vector3(-1, 0, 0),
            new Vector3(-1, 1, 0),
            new Vector3(0, 1, 0),
        };
        blockVerticesSet[BlockSide.Right] = new List<Vector3>
        {
            new Vector3(0, 0, 0),
            new Vector3(0, 0, 1),
            new Vector3(0, 1, 1),
            new Vector3(0, 1, 0),
        };
        blockVerticesSet[BlockSide.Left] = new List<Vector3>
        {
            new Vector3(-1, 0, 0),
            new Vector3(-1, 0, 1),
            new Vector3(-1, 1, 1),
            new Vector3(-1, 1, 0),
        };
        blockVerticesSet[BlockSide.Top] = new List<Vector3>
        {
            new Vector3(0, 1, 0),
            new Vector3(-1, 1, 0),
            new Vector3(-1, 1, 1),
            new Vector3(0, 1, 1),
        };
        blockVerticesSet[BlockSide.Bottom] = new List<Vector3>
        {
            new Vector3(0, 0, 0),
            new Vector3(-1, 0, 0),
            new Vector3(-1, 0, 1),
            new Vector3(0, 0, 1),
        };
    }

    void InitTriangulos()
    {
        blockTrianglesSet[BlockSide.Front] = new List<int> { 3, 2, 1, 4, 3, 1 };
        blockTrianglesSet[BlockSide.Back] = new List<int> { 1, 2, 3, 1, 3, 4 };
        blockTrianglesSet[BlockSide.Right] = new List<int> { 1, 3, 2, 4, 3, 1 };
        blockTrianglesSet[BlockSide.Left] = new List<int> { 2, 3, 1, 1, 3, 4 };
        blockTrianglesSet[BlockSide.Top] = new List<int> { 1, 2, 3, 1, 3, 4 };
        blockTrianglesSet[BlockSide.Bottom] = new List<int> { 3, 2, 1, 4, 3, 1 };
    }
}