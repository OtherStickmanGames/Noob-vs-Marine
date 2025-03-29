using System.Collections;
using System.Collections.Generic;
using UnityEngine;


sealed class WorldGeneratorInit : MonoBehaviour
{
    [SerializeField] public MapData[] maps;
    public Material mat;
    public Chunck chunckPrefab;
    

    public int heightMap = 50;
    public int heightWalls = 50;
    public int chunkCount = 8;// по длинне/ширине карты высот
    public const int worldSize = 5;
    [ReadOnlyField] public int size = 32;
    public const int noiseScale = 100;
    public const float TextureOffset = 1f / 16f;
    public const float landThresold = 0.11f;
    public const float smallRockThresold = 0.8f;

    public Dictionary<Vector3, Chunck> chuncks = new Dictionary<Vector3, Chunck>();

    Dictionary<BlockSide, List<Vector3>> blockVerticesSet;
    Dictionary<BlockSide, List<int>> blockTrianglesSet;

    readonly List<Vector3> vertices = new List<Vector3>();
    readonly List<int> triangulos = new List<int>();
    readonly List<Vector2> uvs = new List<Vector2>();

    [ReadOnlyField] List<Character> allPlayers = new List<Character>();

    public static WorldGeneratorInit Inst;

    public System.Action worldCreated;

    float minValue = float.MaxValue;
    float maxValue = float.MinValue;

    Texture2D map;
    BlockIdSet blockSet;

    private void Start()
    {
        Inst = this;

        Init();

        allPlayers = GameManager.Single.allPlayers;
    }

    private void Update()
    {
        foreach (var character in allPlayers)
        {
            var pos = character.bodyparts[0].transform.position;

            int x = Mathf.FloorToInt(pos.x / size);
            int y = Mathf.FloorToInt(pos.y / size) - (size / 2);
            int z = Mathf.FloorToInt(pos.z / size);

            var key = new Vector3(x, y, z);

            if (!chuncks.ContainsKey(key))
            {
                GetChunckFast(pos);
            }
        }
    }

    public void Init()
    {
        InitMap();

        blockVerticesSet = new Dictionary<BlockSide, List<Vector3>>();
        blockTrianglesSet = new Dictionary<BlockSide, List<int>>();

        DictionaryInits();
        InitTriangulos();

        size = map.width / chunkCount;

        StartCoroutine(Generate());

        IEnumerator Generate()
        {
            for (int x = 0; x < map.width; x += size)
            {
                for (int y = 0; y <= heightMap; y += size)
                {
                    yield return null;

                    for (int z = 0; z < map.width; z += size)
                    {
                        int xIdx = Mathf.FloorToInt((float)x / size);
                        int yIdx = Mathf.FloorToInt((float)y / size);
                        int zIdx = Mathf.FloorToInt((float)z / size);

                        chuncks.Add(new Vector3(xIdx, yIdx, zIdx), CreateChunck(x, y, z));

                        //yield return null;
                    }
                }
            }

            print("Generate Complete");
            worldCreated?.Invoke();
            EventsHolder.onWorldGenerated?.Invoke();

            var startY = Mathf.FloorToInt((float)heightMap / size) * size;
            var mapWidth = Mathf.FloorToInt((float)map.width / size) * size;
            for (int x = -size; x <= mapWidth + size; x += size)
            {
                for (int y = startY; y < heightWalls; y += size)
                {
                    for (int z = -size; z <= mapWidth + size; z += mapWidth + size)
                    {
                        int xIdx = Mathf.FloorToInt((float)x / size);
                        int yIdx = Mathf.FloorToInt((float)y / size);
                        int zIdx = Mathf.FloorToInt((float)z / size);

                        if (!chuncks.ContainsKey(new Vector3(xIdx, yIdx, zIdx)))
                        {
                            chuncks.Add(new Vector3(xIdx, yIdx, zIdx), CreateChunck(x, y, z));
                        }

                        yield return null;
                    }
                }
            }

            for (int x = -size; x <= mapWidth + size; x += mapWidth + size)
            {
                for (int y = startY; y < heightWalls; y += size)
                {
                    for (int z = -size; z <= mapWidth + size; z += size)
                    {
                        int xIdx = Mathf.FloorToInt((float)x / size);
                        int yIdx = Mathf.FloorToInt((float)y / size);
                        int zIdx = Mathf.FloorToInt((float)z / size);

                        if(!chuncks.ContainsKey(new Vector3(xIdx, yIdx, zIdx)))
                        {
                            chuncks.Add(new Vector3(xIdx, yIdx, zIdx), CreateChunck(x, y, z));
                            yield return null;
                        }         
                    }
                }
            }


        }

        //Debug.Log(minValue + " --- " + maxValue);
    }

    Chunck CreateChunck(int posX, int posY, int posZ)
    {
        vertices?.Clear();
        triangulos?.Clear();
        uvs?.Clear();

        //print($"{posX} {posY} {posZ}");
        var chunck = Instantiate(chunckPrefab, new Vector3(posX, posY, posZ), Quaternion.identity);

        chunck.name += $" {chunck.GetHashCode()}";
        chunck.blocks = new byte[size, size, size];
        chunck.transform.parent = transform;

        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y < size; y++)
            {
                for (int z = 0; z < size; z++)
                {
                    chunck.blocks[x, y, z] = GeneratedBlockID(x + posX, y + posY, z + posZ);                    
                }
            }
        }

        var mesh = GenerateMesh(chunck, posX, posY, posZ);


        chunck.renderer.material = mat;
        chunck.meshFilter.mesh = mesh;
        chunck.collider.sharedMesh = mesh;
        chunck.transform.position = new Vector3(posX, posY, posZ);
        chunck.pos = chunck.transform.position;

        //RaiseChunkInitEvent(chunck);

        return chunck;
        
    }

    //void RaiseChunkInitEvent(ChunckComponent chunck)
    //{
    //    var e = ecsWorld.Value.NewEntity();
    //    var pool = ecsWorld.Value.GetPool<ChunkInited>();
    //    pool.Add(e);
    //    ref var component = ref pool.Get(e);
    //    component.chunck = chunck;
    //}

    public Mesh GenerateMesh(Chunck chunck, int posX, int posY, int posZ)
    {
        Mesh mesh = new Mesh();
        mesh.Clear();

        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y < size; y++)
            {
                for (int z = 0; z < size; z++)
                {
                    if (chunck.blocks[x, y, z] > 0)
                    {
                        BlockUVS b = BlockUVS.GetBlock(chunck.blocks[x, y, z]);

                        if ((z + 1 >= size && GeneratedBlockID(x + posX, y + posY, z + 1 + posZ) == 0) || (!(z + 1 >= size) && chunck.blocks[x, y, z + 1] == 0))
                        {
                            CreateBlockSide(BlockSide.Front, x, y, z, b);
                        }
                        if ((z - 1 < 0 && GeneratedBlockID(x + posX, y + posY, z - 1 + posZ) == 0) || (!(z - 1 < 0) && chunck.blocks[x, y, z - 1] == 0))
                        {
                            CreateBlockSide(BlockSide.Back, x, y, z, b);
                        }
                        if ((x + 1 >= size && GeneratedBlockID(x + 1 + posX, y + posY, z + posZ) == 0) || (!(x + 1 >= size) && chunck.blocks[x + 1, y, z] == 0))
                        {
                            CreateBlockSide(BlockSide.Right, x, y, z, b);
                        }
                        if ((x - 1 < 0 && GeneratedBlockID(x - 1 + posX, y + posY, z + posZ) == 0) || (!(x - 1 < 0) && chunck.blocks[x - 1, y, z] == 0))
                        {
                            CreateBlockSide(BlockSide.Left, x, y, z, b);
                        }
                        if ((y + 1 >= size && GeneratedBlockID(x + posX, y + posY + 1, z + posZ) == 0) || (!(y + 1 >= size) && chunck.blocks[x, y + 1, z] == 0))
                        {
                            CreateBlockSide(BlockSide.Top, x, y, z, b);
                        }
                        if ((y - 1 < 0 && GeneratedBlockID(x + posX, y + posY - 1, z + posZ) == 0) || (!(y - 1 < 0) && chunck.blocks[x, y - 1, z] == 0))
                        {
                            CreateBlockSide(BlockSide.Bottom, x, y, z, b);
                        }
                        //if (!(y + 1 >= heightMap) && chunck.blocks[x, y + 1, z] == 0 || y + 1 >= heightMap)
                        //{
                        //    CreateBlockSide(BlockSide.Top, x, y, z, b);
                        //}
                        //if (!(y - 1 < 0) && chunck.blocks[x, y - 1, z] == 0)
                        //{
                        //    CreateBlockSide(BlockSide.Bottom, x, y, z, b);
                        //}

                        //if (z + 1 >= size || (!(z + 1 >= size) && chunck.blocks[x, y, z + 1] == 0))
                        //{
                        //    CreateBlockSide(BlockSide.Front, x, y, z, b);
                        //}
                        //if (z - 1 < 0 || (!(z - 1 < 0) && chunck.blocks[x, y, z - 1] == 0))
                        //{
                        //    CreateBlockSide(BlockSide.Back, x, y, z, b);
                        //}
                        //if (x + 1 >= size || (!(x + 1 >= size) && chunck.blocks[x + 1, y, z] == 0))
                        //{
                        //    CreateBlockSide(BlockSide.Right, x, y, z, b);
                        //}
                        //if (x - 1 < 0  || (!(x - 1 < 0) && chunck.blocks[x - 1, y, z] == 0))
                        //{
                        //    CreateBlockSide(BlockSide.Left, x, y, z, b);
                        //}
                        //if (!(y + 1 >= heightMap) && chunck.blocks[x, y + 1, z] == 0 || y + 1 >= heightMap)
                        //{
                        //    CreateBlockSide(BlockSide.Top, x, y, z, b);
                        //}
                        //if (!(y - 1 < 0) && chunck.blocks[x, y - 1, z] == 0 || y - 1 < 0)
                        //{
                        //    CreateBlockSide(BlockSide.Bottom, x, y, z, b);
                        //}
                    }
                }
            }
        }

        mesh.vertices = vertices.ToArray();
        mesh.triangles = triangulos.ToArray();
        mesh.uv = uvs.ToArray();

        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.OptimizeReorderVertexBuffer();
        mesh.Optimize();

        return mesh;
    }

    void DictionaryInits()
    {
        List<Vector3> verticesFront = new List<Vector3>
            {
                new Vector3( 0, 0, 1 ),
                new Vector3(-1, 0, 1 ),
                new Vector3(-1, 1, 1 ),
                new Vector3( 0, 1, 1 ),
            };
        List<Vector3> verticesBack = new List<Vector3>
            {
                new Vector3( 0, 0, 0 ),
                new Vector3(-1, 0, 0 ),
                new Vector3(-1, 1, 0 ),
                new Vector3( 0, 1, 0 ),
            };
        List<Vector3> verticesRight = new List<Vector3>
            {
                new Vector3( 0, 0, 0 ),
                new Vector3( 0, 0, 1 ),
                new Vector3( 0, 1, 1 ),
                new Vector3( 0, 1, 0 ),
            };
        List<Vector3> verticesLeft = new List<Vector3>
            {
                new Vector3(-1, 0, 0 ),
                new Vector3(-1, 0, 1 ),
                new Vector3(-1, 1, 1 ),
                new Vector3(-1, 1, 0 ),
            };
        List<Vector3> verticesTop = new List<Vector3>
            {
                new Vector3( 0, 1, 0 ),
                new Vector3(-1, 1, 0 ),
                new Vector3(-1, 1, 1 ),
                new Vector3( 0, 1, 1 ),
            };
        List<Vector3> verticesBottom = new List<Vector3>
            {
                new Vector3( 0, 0, 0 ),
                new Vector3(-1, 0, 0 ),
                new Vector3(-1, 0, 1 ),
                new Vector3( 0, 0, 1 ),
            };

        blockVerticesSet.Add(BlockSide.Front, null);
        blockVerticesSet.Add(BlockSide.Back, null);
        blockVerticesSet.Add(BlockSide.Right, null);
        blockVerticesSet.Add(BlockSide.Left, null);
        blockVerticesSet.Add(BlockSide.Top, null);
        blockVerticesSet.Add(BlockSide.Bottom, null);

        blockVerticesSet[BlockSide.Front] = verticesFront;//.ToNativeArray(Allocator.Persistent);
        blockVerticesSet[BlockSide.Back] = verticesBack;//.ToNativeArray(Allocator.Persistent);
        blockVerticesSet[BlockSide.Right] = verticesRight;//.ToNativeArray(Allocator.Persistent);
        blockVerticesSet[BlockSide.Left] = verticesLeft;//.ToNativeArray(Allocator.Persistent);
        blockVerticesSet[BlockSide.Top] = verticesTop;//.ToNativeArray(Allocator.Persistent);
        blockVerticesSet[BlockSide.Bottom] = verticesBottom;
    }

    void InitTriangulos()
    {
        List<int> trianglesFront = new List<int> { 3, 2, 1, 4, 3, 1 };
        List<int> trianglesBack = new List<int> { 1, 2, 3, 1, 3, 4 };
        List<int> trianglesRight = new List<int> { 1, 3, 2, 4, 3, 1 };
        List<int> trianglesLeft = new List<int> { 2, 3, 1, 1, 3, 4 };
        List<int> trianglesTop = new List<int> { 1, 2, 3, 1, 3, 4 };
        List<int> trianglesBottom = new List<int> { 3, 2, 1, 4, 3, 1 };

        blockTrianglesSet.Add(BlockSide.Front, trianglesFront);
        blockTrianglesSet.Add(BlockSide.Back, trianglesBack);
        blockTrianglesSet.Add(BlockSide.Right, trianglesRight);
        blockTrianglesSet.Add(BlockSide.Left, trianglesLeft);
        blockTrianglesSet.Add(BlockSide.Top, trianglesTop);
        blockTrianglesSet.Add(BlockSide.Bottom, trianglesBottom);
    }


    void CreateBlockSide(BlockSide side, int x, int y, int z, BlockUVS b)
    {
        List<Vector3> vrtx = blockVerticesSet[side];
        List<int> trngls = blockTrianglesSet[side];
        int offset = 1;

        triangulos.Add(trngls[0] - offset + vertices.Count);
        triangulos.Add(trngls[1] - offset + vertices.Count);
        triangulos.Add(trngls[2] - offset + vertices.Count);

        triangulos.Add(trngls[3] - offset + vertices.Count);
        triangulos.Add(trngls[4] - offset + vertices.Count);
        triangulos.Add(trngls[5] - offset + vertices.Count);

        vertices.Add(new Vector3(x + vrtx[0].x, y + vrtx[0].y, z + vrtx[0].z)); // 1
        vertices.Add(new Vector3(x + vrtx[1].x, y + vrtx[1].y, z + vrtx[1].z)); // 2
        vertices.Add(new Vector3(x + vrtx[2].x, y + vrtx[2].y, z + vrtx[2].z)); // 3
        vertices.Add(new Vector3(x + vrtx[3].x, y + vrtx[3].y, z + vrtx[3].z)); // 4

        AddUVS(side, b);
    }

    void AddUVS(BlockSide side, BlockUVS b)
    {
        switch (side)
        {
            case BlockSide.Front:
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, (TextureOffset * b.TextureYSide) + TextureOffset));
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, (TextureOffset * b.TextureYSide) + TextureOffset));
                break;
            case BlockSide.Back:
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, (TextureOffset * b.TextureYSide) + TextureOffset));
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, (TextureOffset * b.TextureYSide) + TextureOffset));
                break;
            case BlockSide.Right:
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, (TextureOffset * b.TextureYSide) + TextureOffset));
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, (TextureOffset * b.TextureYSide) + TextureOffset));

                break;
            case BlockSide.Left:
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, TextureOffset * b.TextureYSide));
                uvs.Add(new Vector2((TextureOffset * b.TextureXSide) + TextureOffset, (TextureOffset * b.TextureYSide) + TextureOffset));
                uvs.Add(new Vector2(TextureOffset * b.TextureXSide, (TextureOffset * b.TextureYSide) + TextureOffset));

                break;
            case BlockSide.Top:
                uvs.Add(new Vector2(TextureOffset * b.TextureX, TextureOffset * b.TextureY));
                uvs.Add(new Vector2((TextureOffset * b.TextureX) + TextureOffset, TextureOffset * b.TextureY));
                uvs.Add(new Vector2((TextureOffset * b.TextureX) + TextureOffset, (TextureOffset * b.TextureY) + TextureOffset));
                uvs.Add(new Vector2(TextureOffset * b.TextureX, (TextureOffset * b.TextureY) + TextureOffset));

                break;
            case BlockSide.Bottom:
                uvs.Add(new Vector2(TextureOffset * b.TextureXBottom, TextureOffset * b.TextureYBottom));
                uvs.Add(new Vector2((TextureOffset * b.TextureXBottom) + TextureOffset, TextureOffset * b.TextureYBottom));
                uvs.Add(new Vector2((TextureOffset * b.TextureXBottom) + TextureOffset, (TextureOffset * b.TextureYBottom) + TextureOffset));
                uvs.Add(new Vector2(TextureOffset * b.TextureXBottom, (TextureOffset * b.TextureYBottom) + TextureOffset));

                break;

        }

    }

    public byte GeneratedBlockID(int x, int y, int z)
    {
        var color = map.GetPixel(x, z);
        var r = color.r;
        var g = color.g;
        var b = color.b;

        var h = (r + g + b) / 3f;
        var value = h * (heightMap - 5);

        if (y < 1)
            return (byte)blockSet.bottom;

        if (x < 0 || x >= map.width || z < 0 || z >= map.width)
        {
            var ids = blockSet.mainIDs;
            var length = ids.Length;
            var idx = Random.Range(0, length);
            //if (y < heightMap - 5)
            //{
                return (byte)ids[idx];
            //}
        }

        if (value > y)
        {
            var ids = blockSet.mainIDs;
            int length;// = ids.Length;
            int idx;

            if (g > r + 0.08f && g > b + 0.08f)
            {
                return (byte)blockSet.greenPixel;
            }

            if (b > r + 0.08f)
            {
                ids = blockSet.bluePixelBlocks;
                length = ids.Length;
                idx = Random.Range(0, length);
                return (byte)blockSet.bluePixelBlocks[idx];
            }

            if(r > b + 0.08f && r > b + 0.08f)
            {
                return (byte)blockSet.redPixel;
            }

            ids = blockSet.mainIDs;
            length = ids.Length;
            idx = Random.Range(0, length);
            return (byte)ids[idx];
        }
        else
            return 0;


        Random.InitState(888);

        // ============== Генерация Гор =============
        var k = 10000000;// чем больше тем реже

        Vector3 offset = new Vector3 (Random.value * k, Random.value * k, Random.value * k);

        float noiseX = Mathf.Abs((float)(x + offset.x) / noiseScale / 2);
        float noiseY = Mathf.Abs((float)(y + offset.y) / noiseScale / 2);
        float noiseZ = Mathf.Abs((float)(z + offset.z) / noiseScale / 2);

        float goraValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        goraValue += (30 - y) / 3000f;// World bump
        //goraValue /= y / 1f;// для воды заебок;

        byte blockID = 0;
        if (goraValue > 0.35f)
        {
            if (goraValue > 0.3517f)
            {
                blockID = 2;
            }
            else
            {
                blockID = 1;
            }
        }
        // ==========================================

        // =========== Основной ландшафт ============
        k = 10000;

        offset = new Vector3 (Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / noiseScale);
        noiseY = Mathf.Abs((float)(y + offset.y) / noiseScale);
        noiseZ = Mathf.Abs((float)(z + offset.z) / noiseScale);

        float noiseValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        noiseValue += (30 - y) / 30f;// World bump
        noiseValue /= y / 8f;

        //cavernas /= y / 19f;
        //cavernas /= 2;
        //Debug.Log($"{noiseValue} --- {y}");

        if (noiseValue > landThresold)
        {
            if (noiseValue > 0.5f)
            {
                blockID = 2;
            }
            else
            {
                blockID = 1;
            }
        }
        // ==========================================

        // =========== Скалы, типа пики =============
        k = 10000;

        offset = new Vector3 (Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / (noiseScale * 2));
        noiseY = Mathf.Abs((float)(y + offset.y) / (noiseScale * 3));
        noiseZ = Mathf.Abs((float)(z + offset.z) / (noiseScale * 2));

        float rockValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        if (rockValue > 0.8f)
        {
            if (rockValue > 0.801f)
                blockID = 2;
            else
                blockID = 1;
        }
        // ==========================================

        // =========== Скалы, типа пики =============
        k = 100;

        offset = new Vector3 (Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / (noiseScale / 2));
        noiseY = Mathf.Abs((float)(y + offset.y) / (noiseScale / 1));
        noiseZ = Mathf.Abs((float)(z + offset.z) / (noiseScale / 2));

        float smallRockValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        if (smallRockValue > smallRockThresold && noiseValue > (landThresold - 0.08f))
        {
            blockID = 2;
            if (smallRockValue < smallRockThresold + 0.01f)
                blockID = 1;
        }
        // ==========================================

        // =========== Гравий ========================
        k = 33333;

        offset = new Vector3(Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / (noiseScale / 9));
        noiseY = Mathf.Abs((float)(y + offset.y) / (noiseScale / 9));
        noiseZ = Mathf.Abs((float)(z + offset.z) / (noiseScale / 9));

        float gravelValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        if (gravelValue > 0.85f && (noiseValue > landThresold))
        {
            blockID = BLOCKS.GRAVEL;
        }
        // ==========================================

        // =========== Уголь ========================
        k = 10;

        offset = new Vector3 (Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / (noiseScale / 9));
        noiseY = Mathf.Abs((float)(y + offset.y) / (noiseScale / 9));
        noiseZ = Mathf.Abs((float)(z + offset.z) / (noiseScale / 9));

        float coalValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        if (coalValue > 0.92f && (noiseValue > landThresold))
        {
            blockID = BLOCKS.ORE_COAL;
        }
        // ==========================================

        // =========== Жэлэзная руда ========================
        k = 700;

        offset = new Vector3(Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / (noiseScale / 9));
        noiseY = Mathf.Abs((float)(y + offset.y) / (noiseScale / 9));
        noiseZ = Mathf.Abs((float)(z + offset.z) / (noiseScale / 9));

        float oreValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        if (oreValue > 0.93f && (noiseValue > landThresold))
        {
            blockID = 30;
        }
        // ==========================================

        // =========== Селитра руда ========================
        k = 635;

        offset = new Vector3(Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / (noiseScale / 9));
        noiseY = Mathf.Abs((float)(y + offset.y) / (noiseScale / 9));
        noiseZ = Mathf.Abs((float)(z + offset.z) / (noiseScale / 9));

        float saltpeterValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        if (saltpeterValue > 0.935f && (noiseValue > landThresold))
        {
            blockID = BLOCKS.SALTPETER;
        }
        // ==========================================

        // =========== Сера ========================
        k = 364789;

        offset = new Vector3(Random.value * k, Random.value * k, Random.value * k);

        noiseX = Mathf.Abs((float)(x + offset.x) / (noiseScale / 9));
        noiseY = Mathf.Abs((float)(y + offset.y) / (noiseScale / 9));
        noiseZ = Mathf.Abs((float)(z + offset.z) / (noiseScale / 9));

        float sulfurValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        if (sulfurValue > 0.93f && (noiseValue > landThresold))
        {
            blockID = BLOCKS.ORE_SULFUR;
        }
        // ==========================================


        // Типа горы
        ////////// Для рек ////////////////////////////////////////////
        //k = 10000000;// чем больше тем реже

        //offset = new(Random.value * k, Random.value * k, Random.value * k);

        //noiseX = Mathf.Abs((float)(x + offset.x) / noiseScale / 2);
        //noiseY = Mathf.Abs((float)(y + offset.y) / noiseScale / 2);
        //noiseZ = Mathf.Abs((float)(z + offset.z) / noiseScale / 2);

        //float goraValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        //goraValue += (30 - y) / 3000f;// World bump
        //goraValue /= y / 80f;// для воды заебок;

        //blockID = 0;
        //if (goraValue > 0.08f && goraValue < 0.3f)
        //{
        //    blockID = 2;
        //}
        ///==============================================



        if (oreValue < minValue)
            minValue = oreValue;
        if (oreValue > maxValue)
            maxValue = oreValue;

        /////////////////////////////////////////////////////////////////////
        //k = 10000000;// чем больше тем реже

        //offset = new(Random.value * k, Random.value * k, Random.value * k);

        //noiseX = Mathf.Abs((float)(x + offset.x) / noiseScale / 2);
        //noiseY = Mathf.Abs((float)(y + offset.y) / noiseScale * 2);
        //noiseZ = Mathf.Abs((float)(z + offset.z) / noiseScale / 2);

        //float goraValue = SimplexNoise.Noise.Generate(noiseX, noiseY, noiseZ);

        //goraValue += (30 - y) / 30000f;// World bump
        //goraValue /= y / 8f;

        ////blockID = 0;
        //if (goraValue > 0.1f && goraValue < 0.3f)
        //{
        //    blockID = 2;
        //}
        ////////////////////////////////////////////////////////////////

        return blockID;
    }


    public Chunck GetChunck(Vector3 globalBlockpos)
    {
        if (globalBlockpos.x < 0 || globalBlockpos.x >= map.width || globalBlockpos.z < 0 || globalBlockpos.z >= map.width)
            return null;

        if (globalBlockpos.y >= heightMap || globalBlockpos.y < 0)
            return null;

        int x = Mathf.FloorToInt(globalBlockpos.x / size);
        int y = Mathf.FloorToInt(globalBlockpos.y / size);
        int z = Mathf.FloorToInt(globalBlockpos.z / size);
       
        return chuncks[new Vector3(x, y, z)];
    }

    Vector3 chunckKey;// No alloc
    public Chunck GetChunckFast(Vector3 globalBlockPos)
    {
        chunckKey.x = Mathf.FloorToInt(globalBlockPos.x / size);
        chunckKey.y = Mathf.FloorToInt(globalBlockPos.y / size);
        chunckKey.z = Mathf.FloorToInt(globalBlockPos.z / size);

        if (!chuncks.ContainsKey(chunckKey))
        {
            var chunck = CreateChunck
            (
                (int)(chunckKey.x * size),
                (int)(chunckKey.y * size),
                (int)(chunckKey.z * size)
            );

            chuncks.Add(chunckKey, chunck);
            //print($"Создал чанк {chunckKey}");
            return chunck;
        }

        return chuncks[chunckKey];
    }

    void InitMap()
    {
        var mapData = maps[MapIdx];
        map = mapData.map;
        blockSet = mapData.blockSet;

        GameManager.Single.SetSpawnPoints(mapData.spawnTeamOne, mapData.spawnTeamTwo);
    }

    [System.Serializable]
    public class MapData
    {
        public string name;
        public Texture2D map;
        public Transform spawnTeamOne;
        public Transform spawnTeamTwo;
        public BlockIdSet blockSet;
    }

    [System.Serializable]
    public class BlockIdSet
    {
        public BlockID bottom;
        public BlockID[] mainIDs;
        public BlockID redPixel;
        public BlockID greenPixel;
        public BlockID[] bluePixelBlocks;
    }

    public static int MapIdx
    {
        get
        {
            if (PlayerPrefs.HasKey("mapIdx"))
            {
                return PlayerPrefs.GetInt("mapIdx");
            }
            return 0;
        }

        set
        {
            PlayerPrefs.SetInt("mapIdx", value);
            PlayerPrefs.Save();
        }
    }
}




public enum BlockSide : byte
{
    Front,
    Back,
    Right,
    Left,
    Top,
    Bottom
}

public enum BlockType : byte
{
    Grass,
    Dirt,
    Stone
}

