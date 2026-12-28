using System;
using System.Collections.Generic;
using Legacy.Voxel;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

public sealed class WorldGeneratorInit : MonoBehaviour, ChunkMeshQueue.IOwner, VoxelStructuralIntegritySystem.IWorldHost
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

    [Header("Structural Integrity")]
    public bool enableStructuralIntegrity = true;
    public VoxelStructuralSettings structuralSettings = VoxelStructuralSettings.Default;

    public Dictionary<Vector3, Chunck> chuncks = new Dictionary<Vector3, Chunck>();

    public static WorldGeneratorInit Inst;
    internal GrenadeDebrisPool GrenadeDebris { get; private set; }
    internal PhysicsDetail Detail { get; private set; }

    public Action worldCreated;
    public event Action MapInitialized;
    public event Action<int, int, int> BlockRemoved;
    public int MapWidth => worldRule.mapWidth;
    public int MapDepth => worldRule.mapHeight;
    public VoxelFoliageLayer FoliageLayer => foliageLayer;
    public VoxelStructuralIntegritySystem StructuralIntegrity => structuralIntegrity;
    public ChunkDrawDistanceController DrawDistanceController => chunkDrawDistance;
    public int ActiveMapIndex => activeMapIndex;
    public string ActiveMapName => activeMapData != null ? activeMapData.name : string.Empty;
    public MapTerrainStyle ActiveTerrainStyle => ResolveTerrainStyle(activeMapData);
    public int ActiveVehiclesPerTeam => activeMapData != null ? activeMapData.vehiclesPerTeam : 0;
    public float GenerationStartRealtime { get; private set; }
    public float LastGenerationDurationMs { get; private set; }
    public bool IsMapInitialized { get; private set; }

    int VoxelStructuralIntegritySystem.IWorldHost.ChunkSize => size;
    int VoxelStructuralIntegritySystem.IWorldHost.MapWidth => worldRule.mapWidth;
    int VoxelStructuralIntegritySystem.IWorldHost.MapHeight => worldRule.mapHeight;
    int VoxelStructuralIntegritySystem.IWorldHost.WallTopY => worldRule.wallTopY;
    bool VoxelStructuralIntegritySystem.IWorldHost.AnchorOuterWalls => true;
    Material VoxelStructuralIntegritySystem.IWorldHost.SharedMaterial => mat;
    Transform VoxelStructuralIntegritySystem.IWorldHost.FragmentParent => transform;

    const string MapIdxPrefKey = "mapIdx";
    const string PrevMapIdxPrefKey = "mapPrevIdx";
    static bool sessionMapSelected;

    int activeMapIndex;
    Texture2D map;
    BlockIdSet blockSet;
    MapData activeMapData;
    readonly ConfrontationAtmosphere confrontationAtmosphere = new ConfrontationAtmosphere();
    VoxelFoliageLayer foliageLayer;

    VoxelWorldRule worldRule;
    NativeArray<BlockUVS> uvLookupNative;
    NativeArray<MapColumnData> mapColumnsNative;
    NativeArray<byte> mainIdsNative;
    NativeArray<byte> blueIdsNative;
    NativeArray<byte> paddedBlocksScratch;
    NativeArray<byte> chunkFlagsScratch;

    NativeList<float3> vertsScratch;
    NativeList<float3> normalsScratch;
    NativeList<int> trisScratch;
    NativeList<float2> uvsScratch;
    NativeList<float2> uvTilesScratch;
    NativeList<Color32> colorsScratch;

    ChunkMeshQueue meshQueue;
    VoxelStructuralIntegritySystem structuralIntegrity;
    ChunkDrawDistanceController chunkDrawDistance;
    Camera cachedFallbackCamera;

    readonly List<Vector3Int> chunkBuildQueue = new List<Vector3Int>();
    readonly HashSet<Vector3Int> chunkBuildQueuedKeys = new HashSet<Vector3Int>();
    readonly HashSet<Vector3Int> immediateDirtyKeys = new HashSet<Vector3Int>();
    int chunkBuildIndex;
    bool worldReady;

    bool hasPendingStartupBake;
    JobHandle pendingStartupBakeHandle;
    Chunck pendingStartupBakeChunk;
    Mesh pendingStartupBakeMesh;

    private void Awake()
    {
        if (Inst == null)
            Inst = this;
    }

    private void Start()
    {
        Inst = this;
        Init();
    }

    private void Update()
    {
        structuralIntegrity?.Tick();
        if (worldReady) Detail?.Schedule(GetActiveCamera());
        chunkDrawDistance?.TickAdaptation(FrameBudget.GameDeltaTime, worldReady, GameManager.Single == null || GameManager.Single.mapGenerated);
        FrameBudget.QualityMayDrop = chunkDrawDistance != null && chunkDrawDistance.MayDropTier;
    }

    private void LateUpdate()
    {
        Detail?.Finish();
        var view = GetActiveCamera();
        chunkDrawDistance?.UpdateVisibility(Time.unscaledDeltaTime, view);
        if (view && worldReady && (Time.frameCount & 3) == 0)
        {
            var shadows = new DebrisShadows(view);
            GrenadeDebris?.UpdateShadows(shadows);
            var fragments = structuralIntegrity?.ActiveFragments;
            if (fragments != null)
            {
                for (int i = 0; i < fragments.Count; i++)
                {
                    var fragment = fragments[i];
                    if (fragment.IsActiveFragment && fragment.meshRenderer)
                        shadows.Apply(fragment.meshRenderer, math.cmax(fragment.Dimensions));
                }
            }
        }
        // Rebuild broken foliage chunks and advance leaf shreds in the same frame as ShotFeedback.
        foliageLayer?.Tick(Time.deltaTime);
    }

    private void OnDestroy()
    {
        Shutdown();
    }

    public void Shutdown()
    {
        if (Inst == this) Legacy.Vehicles.SkatFleet.Shutdown();
        CompletePendingStartupBake();
        FrameBudget.Uninstall();
        if (chunkDrawDistance != null)
        {
            chunkDrawDistance.Dispose();
            chunkDrawDistance = null;
        }

        confrontationAtmosphere.Restore();

        if (foliageLayer != null)
        {
            foliageLayer.Dispose();
            foliageLayer = null;
        }

        if (meshQueue != null)
        {
            meshQueue.Dispose();
            meshQueue = null;
        }

        if (structuralIntegrity != null)
        {
            structuralIntegrity.Dispose();
            structuralIntegrity = null;
        }

        foreach (var kv in chuncks)
        {
            if (kv.Value != null)
                kv.Value.ReleaseResources(!Application.isPlaying);
        }
        chuncks.Clear();

        DisposeNativeResources();
        ReleaseDebris();

        if (Inst == this)
            Inst = null;
    }

    void ReleaseDebris()
    {
        Detail?.Dispose();
        Detail = null;
        GrenadeDebris?.Dispose();
        GrenadeDebris = null;
        DropedBlockGenerator.ClearMeshCache();
    }

    public void Init()
    {
        GenerationStartRealtime = Time.realtimeSinceStartup;
        LastGenerationDurationMs = 0f;
        IsMapInitialized = false;
        Legacy.Vehicles.SkatFleet.Shutdown();
        CompletePendingStartupBake();
        DisposeNativeResources();
        ReleaseDebris();
        if (foliageLayer != null)
        {
            foliageLayer.Dispose();
            foliageLayer = null;
        }
        if (meshQueue != null)
        {
            meshQueue.Dispose();
            meshQueue = null;
        }
        if (structuralIntegrity != null)
        {
            structuralIntegrity.Dispose();
            structuralIntegrity = null;
        }
        if (chunkDrawDistance != null)
        {
            chunkDrawDistance.Dispose();
            chunkDrawDistance = null;
        }

        chunkBuildQueue.Clear();
        chunkBuildQueuedKeys.Clear();
        chunkBuildIndex = 0;
        worldReady = false;

        if (!InitMap())
            return;

        if (Application.isPlaying)
        {
            PhysicsExplosioner.WarmBuffers();
            Detail = new PhysicsDetail(this);
            GrenadeDebris = new GrenadeDebrisPool(transform, mat);
            // Brings CharacterDetail along.
            if (!TryGetComponent<CharacterDetailResume>(out _)) gameObject.AddComponent<CharacterDetailResume>();
        }

        size = Mathf.Max(1, map.width / Mathf.Max(1, chunkCount));

        PreparePersistentBuffers();
        PrepareMapColumns();
        EnqueueWorldChunkCoordinates();

        chunkDrawDistance = new ChunkDrawDistanceController(confrontationAtmosphere, Application.isPlaying);
        chunkDrawDistance.ApplyCurrentProfileImmediate(GetActiveCamera());

        meshQueue = new ChunkMeshQueue(this);
        if (enableStructuralIntegrity)
        {
            structuralIntegrity = new VoxelStructuralIntegritySystem(this, structuralSettings);
            structuralIntegrity.FragmentEffectRequested += ShotFeedback.OnFragmentEffect;
        }

        var priorityWorks = new[]
        {
            new FrameWork("ChunkMeshQueue", () => meshQueue != null && meshQueue.MeshPack())
        };
        var otherWorks = new[]
        {
            new FrameWork("WorldBuildChunks", CreateChunkPack),
            new FrameWork("FoliageBuildChunks", BuildFoliagePack)
        };

        FrameBudget.Install(priorityWorks, otherWorks);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSessionMapState()
    {
        sessionMapSelected = false;
    }

    bool InitMap()
    {
        if (maps == null || maps.Length == 0)
            return false;

        if (Application.isPlaying && !sessionMapSelected)
        {
            if (IsEditorPreviewActive)
                sessionMapSelected = true;
            else if (AdvanceMap(maps) < 0)
                return false;
        }

        int safeIdx = Mathf.Clamp(MapIdx, 0, maps.Length - 1);
        var mapData = maps[safeIdx];
        if (!IsValidMap(mapData))
            return false;

        activeMapIndex = safeIdx;
        activeMapData = mapData;
        map = mapData.map;
        blockSet = mapData.blockSet ?? new BlockIdSet();

        if (GameManager.Single != null)
            GameManager.Single.SetSpawnPoints(mapData.spawnTeamOne, mapData.spawnTeamTwo);

        IsMapInitialized = true;
        MapInitialized?.Invoke();
        return true;
    }

    void PreparePersistentBuffers()
    {
        uvLookupNative = new NativeArray<BlockUVS>(256, Allocator.Persistent);
        for (int i = 0; i < 256; i++)
            uvLookupNative[i] = BlockUVS.GetBlock((byte)i);

        int paddedLen = (size + 2) * (size + 2) * (size + 2);
        paddedBlocksScratch = new NativeArray<byte>(paddedLen, Allocator.Persistent);
        chunkFlagsScratch = new NativeArray<byte>(2, Allocator.Persistent);

        vertsScratch = new NativeList<float3>(4096, Allocator.Persistent);
        normalsScratch = new NativeList<float3>(4096, Allocator.Persistent);
        trisScratch = new NativeList<int>(6144, Allocator.Persistent);
        uvsScratch = new NativeList<float2>(4096, Allocator.Persistent);
        uvTilesScratch = new NativeList<float2>(4096, Allocator.Persistent);
        colorsScratch = new NativeList<Color32>(4096, Allocator.Persistent);
    }

    void PrepareMapColumns()
    {
        int mapWidth = map.width;
        int mapHeight = map.height;

        int totalColumns = mapWidth * mapHeight;
        mapColumnsNative = new NativeArray<MapColumnData>(totalColumns, Allocator.Persistent);
        uint seed = 0x9E3779B9u ^ (uint)Mathf.Max(0, activeMapIndex);
        MapTerrainStyle resolvedStyle = ResolveTerrainStyle(activeMapData);

        if (resolvedStyle == MapTerrainStyle.DesertCanyonConfrontation)
        {
            new PrepareDesertConfrontationColumnsJob
            {
                mapWidth = mapWidth,
                mapHeight = mapHeight,
                heightMap = heightMap,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
        }
        else if (resolvedStyle == MapTerrainStyle.NoVariantsGorge)
        {
            new PrepareNoVariantsGorgeColumnsJob
            {
                mapWidth = mapWidth,
                mapHeight = mapHeight,
                heightMap = heightMap,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
        }
        else if (resolvedStyle == MapTerrainStyle.MoonlitValley)
        {
            new PrepareMoonlitValleyColumnsJob
            {
                mapWidth = mapWidth,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
        }
        else if (resolvedStyle == MapTerrainStyle.Tomb)
        {
            new PrepareTombColumnsJob
            {
                mapWidth = mapWidth,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
        }
        else if (resolvedStyle == MapTerrainStyle.RedRockCanyon)
        {
            new PrepareRedRockCanyonColumnsJob
            {
                mapWidth = mapWidth,
                mapHeight = mapHeight,
                heightMap = heightMap,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
        }
        else if (resolvedStyle == MapTerrainStyle.MiniPylons)
        {
            new PrepareMiniPylonsColumnsJob
            {
                mapWidth = mapWidth,
                mapHeight = mapHeight,
                heightMap = heightMap,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
        }
        else if (resolvedStyle == MapTerrainStyle.ColdGlacier)
        {
            Color32[] pixels = map.GetPixels32();
            var rawPixels = new NativeArray<Color32>(pixels.Length, Allocator.TempJob);
            rawPixels.CopyFrom(pixels);

            new PrepareColdGlacierColumnsJob
            {
                mapPixels = rawPixels,
                mapWidth = mapWidth,
                mapHeight = mapHeight,
                heightMap = heightMap,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
            rawPixels.Dispose();
        }
        else if (resolvedStyle == MapTerrainStyle.JungleShrine)
        {
            new PrepareJungleShrineColumnsJob
            {
                mapWidth = mapWidth,
                mapHeight = mapHeight,
                heightMap = heightMap,
                seed = seed,
                columns = mapColumnsNative
            }.Schedule(totalColumns, 256).Complete();
        }
        else
        {
            Color32[] pixels = map.GetPixels32();
            var rawPixels = new NativeArray<Color32>(pixels.Length, Allocator.TempJob);
            rawPixels.CopyFrom(pixels);

            new PrepareMapColumnsJob
            {
                mapPixels = rawPixels,
                heightMap = heightMap,
                columns = mapColumnsNative
            }.Schedule(pixels.Length, 256).Complete();
            rawPixels.Dispose();
        }

        confrontationAtmosphere.ApplyForStyle(transform, resolvedStyle);

        byte[] mainManaged = ConvertBlockIds(blockSet.mainIDs, (byte)blockSet.bottom);
        byte[] blueManaged = ConvertBlockIds(blockSet.bluePixelBlocks, (byte)blockSet.bottom);

        mainIdsNative = new NativeArray<byte>(mainManaged, Allocator.Persistent);
        blueIdsNative = new NativeArray<byte>(blueManaged, Allocator.Persistent);

        int wallTopY = 0;
        while (wallTopY < heightWalls)
            wallTopY += size;

        worldRule = new VoxelWorldRule
        {
            mapWidth = mapWidth,
            mapHeight = mapHeight,
            heightMap = heightMap,
            heightWalls = heightWalls,
            wallTopY = wallTopY,
            size = size,
            bottomBlock = (byte)blockSet.bottom,
            greenBlock = (byte)blockSet.greenPixel,
            redBlock = (byte)blockSet.redPixel,
            terrainStyle = (byte)resolvedStyle,
            seed = seed
        };
    }

    static byte[] ConvertBlockIds(BlockID[] source, byte fallback)
    {
        if (source == null || source.Length == 0)
            return new[] { fallback };

        byte[] result = new byte[source.Length];
        for (int i = 0; i < source.Length; i++)
            result[i] = (byte)source[i];
        return result;
    }

    void EnqueueWorldChunkCoordinates()
    {
        for (int y = 0; y <= heightMap; y += size)
        {
            for (int x = 0; x < map.width; x += size)
            {
                for (int z = 0; z < map.width; z += size)
                    EnqueueBuildCoordinate(x, y, z);
            }
        }

        int mapWidth = Mathf.FloorToInt((float)map.width / size) * size;

        for (int x = -size; x <= mapWidth; x += size)
        {
            for (int y = 0; y < heightWalls; y += size)
            {
                for (int z = -size; z <= mapWidth; z += mapWidth + size)
                    EnqueueBuildCoordinate(x, y, z);
            }
        }

        for (int x = -size; x <= mapWidth; x += mapWidth + size)
        {
            for (int y = 0; y < heightWalls; y += size)
            {
                for (int z = -size; z <= mapWidth; z += size)
                    EnqueueBuildCoordinate(x, y, z);
            }
        }
    }

    void EnqueueBuildCoordinate(int worldX, int worldY, int worldZ)
    {
        var key = new Vector3Int(
            Mathf.FloorToInt((float)worldX / size),
            Mathf.FloorToInt((float)worldY / size),
            Mathf.FloorToInt((float)worldZ / size));

        if (chunkBuildQueuedKeys.Add(key))
            chunkBuildQueue.Add(key);
    }

    bool CreateChunkPack()
    {
        if (worldReady) return false;
        if (GrenadeDebris != null && GrenadeDebris.WarmBatch()) return true;
        if (Detail != null && Detail.Warm()) return true;
        if (chunkBuildIndex >= chunkBuildQueue.Count)
        {
            FinishWorldGeneration();
            return false;
        }

        CompletePendingStartupBake();

        Vector3Int chunkKey = chunkBuildQueue[chunkBuildIndex++];
        Vector3 dictKey = new Vector3(chunkKey.x, chunkKey.y, chunkKey.z);

        if (!chuncks.ContainsKey(dictKey))
        {
            var blocks = new NativeArray<byte>(size * size * size, Allocator.Persistent);
            int3 origin = new int3(chunkKey.x * size, chunkKey.y * size, chunkKey.z * size);

            new GenerateChunkBlocksJob
            {
                chunkWorldOrigin = origin,
                rule = worldRule,
                columns = mapColumnsNative,
                mainIds = mainIdsNative,
                blueIds = blueIdsNative,
                blocks = blocks,
                flags = chunkFlagsScratch
            }.Run();

            // Skip allocating GameObjects, Meshes, and MeshColliders for empty air chunks.
            if (chunkFlagsScratch[0] == 0)
            {
                blocks.Dispose();
            }
            else
            {
                Chunck chunck = InstantiateChunkObject(chunkKey, origin, blocks);
                chuncks.Add(dictKey, chunck);
                if (chunkDrawDistance != null)
                {
                    chunck.inDrawDistance = chunkDrawDistance.IsChunkInRange(chunck.pos, size, GetActiveCamera());
                    chunkDrawDistance.RegisterChunk(chunck);
                }
                structuralIntegrity?.NotifyChunkCreated(new int3(chunkKey.x, chunkKey.y, chunkKey.z));

                if (BuildAndUploadChunkMesh(chunck, out Mesh builtMesh, out bool hasGeometry) && hasGeometry)
                {
                    chunck.SetGeometryState(true);

                    if (chunck.meshFilter != null)
                        chunck.meshFilter.sharedMesh = builtMesh;

                    if (chunck.collider != null && builtMesh != null)
                    {
                        var bakeJob = new BakeColliderMeshJob
                        {
#if UNITY_6000_5_OR_NEWER
                            meshInstanceId = builtMesh.GetEntityId()
#else
                            meshInstanceId = builtMesh.GetInstanceID()
#endif
                        };

#if UNITY_WEBGL && !UNITY_EDITOR
                        bakeJob.Run();
                        chunck.collider.sharedMesh = builtMesh;
#else
                        pendingStartupBakeChunk = chunck;
                        pendingStartupBakeMesh = builtMesh;
                        pendingStartupBakeHandle = bakeJob.Schedule();
                        hasPendingStartupBake = true;
#endif
                    }
                }
                else
                {
                    chunck.SetGeometryState(false);
                    if (chunck.meshFilter != null)
                        chunck.meshFilter.sharedMesh = null;
                    if (chunck.collider != null)
                        chunck.collider.sharedMesh = null;
                }
            }
        }

        if (chunkBuildIndex >= chunkBuildQueue.Count)
            FinishWorldGeneration();

        return true;
    }

    Chunck InstantiateChunkObject(Vector3Int chunkKey, int3 origin, NativeArray<byte> blocks)
    {
        Vector3 worldOrigin = new Vector3(origin.x, origin.y, origin.z);
        Chunck chunck = Instantiate(chunckPrefab, worldOrigin, Quaternion.identity, transform);
        chunck.name = $"Chunck ({chunkKey.x}, {chunkKey.y}, {chunkKey.z})";
        chunck.size = size;
        chunck.key = chunkKey;
        chunck.pos = worldOrigin;
        chunck.blocks = blocks;
        chunck.hasSolid = true;

        if (chunck.renderer != null)
            chunck.renderer.sharedMaterial = mat;

        return chunck;
    }

    void CompletePendingStartupBake()
    {
        if (!hasPendingStartupBake)
            return;

        pendingStartupBakeHandle.Complete();
        hasPendingStartupBake = false;

        if (pendingStartupBakeChunk != null && pendingStartupBakeChunk.collider != null && pendingStartupBakeMesh != null)
        {
            pendingStartupBakeChunk.collider.sharedMesh = null;
            pendingStartupBakeChunk.collider.sharedMesh = pendingStartupBakeMesh;
        }

        pendingStartupBakeChunk = null;
        pendingStartupBakeMesh = null;
    }

    void FinishWorldGeneration()
    {
        if (worldReady)
            return;

        CompletePendingStartupBake();
        worldReady = true;
        LastGenerationDurationMs = Mathf.Max(0f, (Time.realtimeSinceStartup - GenerationStartRealtime) * 1000f);
        FrameBudget.Loading = false;

        MapTerrainStyle resolvedStyle = ResolveTerrainStyle(activeMapData);
        if (VoxelFoliageLayer.SupportsStyle(resolvedStyle))
        {
            foliageLayer = new VoxelFoliageLayer(this, transform, resolvedStyle, size, worldRule.seed);
            // Only queues candidate chunk coordinates (<1 ms); Burst jobs stream smoothly inside FrameBudget.
            foliageLayer.BeginBuildAll(worldRule.mapWidth, worldRule.mapHeight, heightMap);
            chunkDrawDistance?.AttachFoliageLayer(foliageLayer);
        }

        chunkDrawDistance?.NotifyWorldReady();
        chunkDrawDistance?.UpdateVisibility(0f, GetActiveCamera());

        Legacy.Vehicles.SkatFleet.Install(this, activeMapData, resolvedStyle);
        worldCreated?.Invoke();
        EventsHolder.onWorldGenerated?.Invoke();
    }

    bool BuildFoliagePack()
    {
        return foliageLayer != null && foliageLayer.BuildNextChunk();
    }

    public bool TryGetChunk(int3 key, out Chunck chunk)
    {
        return chuncks.TryGetValue(new Vector3(key.x, key.y, key.z), out chunk);
    }

    public bool BuildAndUploadChunkMesh(Chunck chunk, out Mesh builtMesh, out bool hasGeometry)
    {
        builtMesh = null;
        hasGeometry = false;

        if (chunk == null || !chunk.blocks.IsCreated || !uvLookupNative.IsCreated)
            return false;

        if (hasPendingStartupBake && pendingStartupBakeChunk == chunk)
            CompletePendingStartupBake();

        VoxelMeshUtility.FillPaddedBlocks(
            chunk.blocks,
            new int3(chunk.key.x, chunk.key.y, chunk.key.z),
            size,
            chuncks,
            in worldRule,
            in mapColumnsNative,
            in mainIdsNative,
            in blueIdsNative,
            paddedBlocksScratch);

        new GenerateChunkMeshJob
        {
            size = size,
            paddedBlocks = paddedBlocksScratch,
            uvLookup = uvLookupNative,
            vertices = vertsScratch,
            normals = normalsScratch,
            triangles = trisScratch,
            uvs = uvsScratch,
            uvTiles = uvTilesScratch,
            colors = colorsScratch
        }.Run();

        builtMesh = chunk.GetOrCreateMesh();
        hasGeometry = VoxelMeshUtility.UploadToMesh(
            builtMesh,
            vertsScratch,
            normalsScratch,
            trisScratch,
            uvsScratch,
            uvTilesScratch,
            colorsScratch);

        return true;
    }

    public void QueueChunkUpdate(Chunck chunck)
    {
        if (chunck == null || meshQueue == null)
            return;

        meshQueue.QueueMesh(new int3(chunck.key.x, chunck.key.y, chunck.key.z));
    }

    public Mesh RebuildChunkImmediate(Chunck chunck)
    {
        if (chunck == null || meshQueue == null)
            return null;

        meshQueue.FlushImmediate(chunck);
        return chunck.mesh;
    }

    double previousContactStep = -1;
    Vector3Int previousContact;
    int previousRadius;

    public void DestroySphere(Vector3 center, int radius, List<DestructedBlockData> destroyedBlocks = null,
        bool rebuildImmediate = false, VoxelProjectileHit shot = default, bool groundContact = false)
    {
        if (!uvLookupNative.IsCreated || size <= 0 || radius < 0)
            return;

        if (rebuildImmediate)
            immediateDirtyKeys.Clear();

        // Consecutive limbs often hit the same crater in the same PhysX step.
        // Subtract only the already cleared cells. Keep separate fragment,
        // vehicle, sound and particle events for every actual impact.
        var cell = Vector3Int.FloorToInt(center);
        bool overlap = groundContact && previousContactStep == Time.fixedTimeAsDouble &&
            (previousContact - cell).sqrMagnitude <= (radius + previousRadius) * (radius + previousRadius);
        int radiusSq = radius * radius;
        foliageLayer?.BeginBlast(center);
        structuralIntegrity?.BeginEditBatch();
        try
        {
            for (int xRange = -radius; xRange <= radius; xRange++)
            {
                int xSq = xRange * xRange;
                for (int yRange = -radius; yRange <= radius; yRange++)
                {
                    int xySq = xSq + (yRange * yRange);
                    if (xySq > radiusSq)
                        continue;

                    for (int zRange = -radius; zRange <= radius; zRange++)
                    {
                        if (xySq + (zRange * zRange) > radiusSq)
                            continue;

                        int wy = Mathf.FloorToInt(center.y + yRange);
                        if (wy < 1)
                            continue;

                        int wx = Mathf.FloorToInt(center.x + xRange);
                        int wz = Mathf.FloorToInt(center.z + zRange);
                        if (overlap && (new Vector3Int(wx, wy, wz) - previousContact).sqrMagnitude <= previousRadius * previousRadius)
                            continue;
                        ApplyBlockDestructionAt(wx, wy, wz, destroyedBlocks, rebuildImmediate);
                    }
                }
            }
        }
        finally
        {
            structuralIntegrity?.EndEditBatch(center, radius, recordBlast: radius >= 2, shot: shot);
            foliageLayer?.EndBlast();
        }

        if (groundContact)
        {
            previousContactStep = Time.fixedTimeAsDouble;
            previousContact = cell;
            previousRadius = radius;
        }
        structuralIntegrity?.DamageFragmentsInSphere(center, radius, destroyedBlocks);
        if (radius >= 2)
            structuralIntegrity?.ApplyExplosionImpulseToFragments(center, radius);

        if (rebuildImmediate)
            FlushImmediateDirtyKeys();
    }

    public void DestroyCylinder(Vector3 center, int radius, int height, List<DestructedBlockData> destroyedBlocks = null, bool rebuildImmediate = false)
    {
        if (!uvLookupNative.IsCreated || size <= 0 || radius < 0 || height < 0)
            return;

        if (rebuildImmediate)
            immediateDirtyKeys.Clear();

        int radiusSq = radius * radius;
        foliageLayer?.BeginBlast(center);
        structuralIntegrity?.BeginEditBatch();
        try
        {
            for (int xRange = -radius; xRange <= radius; xRange++)
            {
                int xSq = xRange * xRange;
                for (int zRange = -radius; zRange <= radius; zRange++)
                {
                    if (xSq + (zRange * zRange) > radiusSq)
                        continue;

                    for (int yRange = -height; yRange <= height; yRange++)
                    {
                        int wy = Mathf.FloorToInt(center.y + yRange);
                        if (wy < 1)
                            continue;

                        int wx = Mathf.FloorToInt(center.x + xRange);
                        int wz = Mathf.FloorToInt(center.z + zRange);
                        ApplyBlockDestructionAt(wx, wy, wz, destroyedBlocks, rebuildImmediate);
                    }
                }
            }
        }
        finally
        {
            structuralIntegrity?.EndEditBatch(center, radius, recordBlast: radius >= 2);
            foliageLayer?.EndBlast();
        }

        structuralIntegrity?.DamageFragmentsInCylinder(center, radius, height, destroyedBlocks);
        if (radius >= 2)
            structuralIntegrity?.ApplyExplosionImpulseToFragments(center, radius);

        if (rebuildImmediate)
            FlushImmediateDirtyKeys();
    }

    void ApplyBlockDestructionAt(int wx, int wy, int wz, List<DestructedBlockData> destroyedBlocks, bool rebuildImmediate)
    {
        int blockPosX = wx + 1;
        if (blockPosX < 0 || blockPosX >= worldRule.mapWidth || wz < 0 || wz >= worldRule.mapHeight)
            return;

        int cx = Mathf.FloorToInt((float)blockPosX / size);
        int cy = Mathf.FloorToInt((float)wy / size);
        int cz = Mathf.FloorToInt((float)wz / size);

        if (!chuncks.TryGetValue(new Vector3(cx, cy, cz), out Chunck chunck) || chunck == null || !chunck.blocks.IsCreated)
            return;

        int xLocal = blockPosX - (cx * size);
        int yLocal = wy - (cy * size);
        int zLocal = wz - (cz * size);

        byte blockID = chunck.GetBlock(xLocal, yLocal, zLocal);
        if (blockID == 0)
            return;

        destroyedBlocks?.Add(new DestructedBlockData
        {
            ID = blockID,
            pos = new Vector3(blockPosX, wy, wz)
        });

        chunck.SetBlock(xLocal, yLocal, zLocal, 0);
        structuralIntegrity?.NotifyBlockDestroyed(blockPosX, wy, wz);
        BlockRemoved?.Invoke(blockPosX, wy, wz);

        if (rebuildImmediate)
        {
            int dxMin = xLocal == 0 ? -1 : 0;
            int dxMax = xLocal == size - 1 ? 1 : 0;
            int dyMin = yLocal == 0 ? -1 : 0;
            int dyMax = yLocal == size - 1 ? 1 : 0;
            int dzMin = zLocal == 0 ? -1 : 0;
            int dzMax = zLocal == size - 1 ? 1 : 0;

            for (int ox = dxMin; ox <= dxMax; ox++)
            {
                for (int oy = dyMin; oy <= dyMax; oy++)
                {
                    for (int oz = dzMin; oz <= dzMax; oz++)
                        immediateDirtyKeys.Add(new Vector3Int(cx + ox, cy + oy, cz + oz));
                }
            }
        }
        else if (meshQueue != null)
        {
            meshQueue.QueueBlockEdit(new int3(cx, cy, cz), xLocal, yLocal, zLocal, size);
        }
    }

    public bool ClearBlockFromDetach(int bx, int by, int bz, bool queueMesh)
    {
        if (size <= 0 || by < 1 || bx < 0 || bx >= worldRule.mapWidth || bz < 0 || bz >= worldRule.mapHeight)
            return false;

        int cx = VoxelChunkVolume.FloorDiv(bx, size);
        int cy = VoxelChunkVolume.FloorDiv(by, size);
        int cz = VoxelChunkVolume.FloorDiv(bz, size);

        if (!chuncks.TryGetValue(new Vector3(cx, cy, cz), out Chunck chunk) || chunk == null || !chunk.blocks.IsCreated)
            return false;

        int lx = bx - (cx * size);
        int ly = by - (cy * size);
        int lz = bz - (cz * size);
        if (chunk.GetBlock(lx, ly, lz) == 0)
            return false;

        chunk.SetBlock(lx, ly, lz, 0);
        if (queueMesh && meshQueue != null)
        {
            if (lx > 0 && lx < size - 1 && ly > 0 && ly < size - 1 && lz > 0 && lz < size - 1)
                meshQueue.QueueMesh(new int3(cx, cy, cz));
            else
                meshQueue.QueueBlockEdit(new int3(cx, cy, cz), lx, ly, lz, size);
        }
        return true;
    }

    public bool IsChunkMeshPending(int3 key)
    {
        return meshQueue != null && meshQueue.IsChunkPending(key);
    }

    public void NotifyBlockRemovedEvent(int bx, int by, int bz)
    {
        BlockRemoved?.Invoke(bx, by, bz);
    }

    void FlushImmediateDirtyKeys()
    {
        if (meshQueue == null)
            return;

        foreach (Vector3Int key in immediateDirtyKeys)
        {
            if (chuncks.TryGetValue(new Vector3(key.x, key.y, key.z), out Chunck dirty) && dirty != null)
                meshQueue.FlushImmediate(dirty);
        }

        immediateDirtyKeys.Clear();
    }

    public byte GeneratedBlockID(int x, int y, int z)
    {
        if (!mapColumnsNative.IsCreated)
            return 0;

        return VoxelBlockSampler.SampleProceduralBlock(
            x, y, z,
            in worldRule,
            in mapColumnsNative,
            in mainIdsNative,
            in blueIdsNative);
    }

    public Chunck GetChunck(Vector3 globalBlockpos)
    {
        if (map == null || size <= 0)
            return null;

        if (globalBlockpos.x < 0 || globalBlockpos.x >= map.width || globalBlockpos.z < 0 || globalBlockpos.z >= map.width)
            return null;

        if (globalBlockpos.y >= heightMap || globalBlockpos.y < 0)
            return null;

        int x = Mathf.FloorToInt(globalBlockpos.x / size);
        int y = Mathf.FloorToInt(globalBlockpos.y / size);
        int z = Mathf.FloorToInt(globalBlockpos.z / size);

        chuncks.TryGetValue(new Vector3(x, y, z), out Chunck chunck);
        return chunck;
    }

    public Chunck GetChunckFast(Vector3 globalBlockPos)
    {
        if (size <= 0)
            return null;

        int cx = Mathf.FloorToInt(globalBlockPos.x / size);
        int cy = Mathf.FloorToInt(globalBlockPos.y / size);
        int cz = Mathf.FloorToInt(globalBlockPos.z / size);
        Vector3 dictKey = new Vector3(cx, cy, cz);

        if (chuncks.TryGetValue(dictKey, out Chunck existing) && existing != null)
            return existing;

        if (!mapColumnsNative.IsCreated || chunckPrefab == null)
            return null;

        var chunkKey = new Vector3Int(cx, cy, cz);
        var origin = new int3(cx * size, cy * size, cz * size);
        var blocks = new NativeArray<byte>(size * size * size, Allocator.Persistent);

        new GenerateChunkBlocksJob
        {
            chunkWorldOrigin = origin,
            rule = worldRule,
            columns = mapColumnsNative,
            mainIds = mainIdsNative,
            blueIds = blueIdsNative,
            blocks = blocks,
            flags = chunkFlagsScratch
        }.Run();

        Chunck created = InstantiateChunkObject(chunkKey, origin, blocks);
        chuncks.Add(dictKey, created);
        if (chunkDrawDistance != null)
        {
            created.inDrawDistance = chunkDrawDistance.IsChunkInRange(created.pos, size, GetActiveCamera());
            chunkDrawDistance.RegisterChunk(created);
        }
        structuralIntegrity?.NotifyChunkCreated(new int3(chunkKey.x, chunkKey.y, chunkKey.z));

        if (BuildAndUploadChunkMesh(created, out Mesh builtMesh, out bool hasGeometry) && hasGeometry)
        {
            created.SetGeometryState(true);
            if (created.meshFilter != null)
                created.meshFilter.sharedMesh = builtMesh;
            if (created.collider != null && builtMesh != null)
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                Physics.BakeMesh(builtMesh.GetInstanceID(), false);
#elif UNITY_6000_5_OR_NEWER
                Physics.BakeMesh(builtMesh.GetEntityId(), false);
#else
                Physics.BakeMesh(builtMesh.GetInstanceID(), false);
#endif
                created.collider.sharedMesh = builtMesh;
            }
        }
        else
        {
            created.SetGeometryState(false);
        }

        return created;
    }

    public void RefreshDrawDistance()
    {
        chunkDrawDistance?.ReloadFromSettings(GetActiveCamera());
    }

    Camera GetActiveCamera()
    {
        if (GameManager.Single != null && GameManager.Single.MainCamera != null)
            return GameManager.Single.MainCamera;

        if (cachedFallbackCamera == null || !cachedFallbackCamera.isActiveAndEnabled)
            cachedFallbackCamera = Camera.main;

        return cachedFallbackCamera;
    }

    void DisposeNativeResources()
    {
        if (uvLookupNative.IsCreated) uvLookupNative.Dispose();
        if (mapColumnsNative.IsCreated) mapColumnsNative.Dispose();
        if (mainIdsNative.IsCreated) mainIdsNative.Dispose();
        if (blueIdsNative.IsCreated) blueIdsNative.Dispose();
        if (paddedBlocksScratch.IsCreated) paddedBlocksScratch.Dispose();
        if (chunkFlagsScratch.IsCreated) chunkFlagsScratch.Dispose();

        if (vertsScratch.IsCreated) vertsScratch.Dispose();
        if (normalsScratch.IsCreated) normalsScratch.Dispose();
        if (trisScratch.IsCreated) trisScratch.Dispose();
        if (uvsScratch.IsCreated) uvsScratch.Dispose();
        if (uvTilesScratch.IsCreated) uvTilesScratch.Dispose();
        if (colorsScratch.IsCreated) colorsScratch.Dispose();
    }

    static MapTerrainStyle ResolveTerrainStyle(MapData mapData)
    {
        if (mapData == null)
            return MapTerrainStyle.HeightmapDefault;

        if (mapData.terrainStyle != MapTerrainStyle.HeightmapDefault)
            return mapData.terrainStyle;

        if (string.Equals(mapData.name, "\u041F\u0440\u043E\u0442\u0438\u0432\u043E\u0441\u0442\u043E\u044F\u043D\u0438\u0435", StringComparison.OrdinalIgnoreCase))
            return MapTerrainStyle.DesertCanyonConfrontation;

        if (string.Equals(mapData.name, "\u0411\u0435\u0437 \u0412\u0430\u0440\u0438\u0430\u043D\u0442\u043E\u0432", StringComparison.OrdinalIgnoreCase))
            return MapTerrainStyle.NoVariantsGorge;

        if (string.Equals(mapData.name, "\u041A\u0430\u043D\u044C\u043E\u043D", StringComparison.OrdinalIgnoreCase))
            return MapTerrainStyle.RedRockCanyon;

        if (string.Equals(mapData.name, "\u041C\u0438\u043D\u0438 \u041F\u0438\u043B\u043E\u043D\u044B", StringComparison.OrdinalIgnoreCase))
            return MapTerrainStyle.MiniPylons;

        if (string.Equals(mapData.name, "\u0425\u043E\u043B\u043E\u0434", StringComparison.OrdinalIgnoreCase))
            return MapTerrainStyle.ColdGlacier;

        if (string.Equals(mapData.name, "\u0417\u0430\u0431\u044B\u0442\u043E\u0435 \u0441\u0432\u044F\u0442\u0438\u043B\u0438\u0449\u0435", StringComparison.OrdinalIgnoreCase))
            return MapTerrainStyle.JungleShrine;

        return MapTerrainStyle.HeightmapDefault;
    }

    [Serializable]
    public class MapData
    {
        public string name;
        public MapTerrainStyle terrainStyle = MapTerrainStyle.HeightmapDefault;
        [Range(1, 3), Tooltip("Машин на команду. При двух или трёх одна машина появляется у пехоты.")]
        public int vehiclesPerTeam = 1;
        public Texture2D map;
        public Transform spawnTeamOne;
        public Transform spawnTeamTwo;
        public BlockIdSet blockSet;
    }

    [Serializable]
    public class BlockIdSet
    {
        public BlockID bottom;
        public BlockID[] mainIDs;
        public BlockID redPixel;
        public BlockID greenPixel;
        public BlockID[] bluePixelBlocks;
    }

#if UNITY_EDITOR
    // SessionState survives the domain reload on entering Play Mode.
    public static int EditorMapIndex
    {
        get => UnityEditor.SessionState.GetInt("Legacy.PlayMode.MapIndex", -1);
        set => UnityEditor.SessionState.SetInt("Legacy.PlayMode.MapIndex", value);
    }

    public static int EditorPrevMapIndex
    {
        get => UnityEditor.SessionState.GetInt("Legacy.PlayMode.PrevMapIndex", -1);
        set => UnityEditor.SessionState.SetInt("Legacy.PlayMode.PrevMapIndex", value);
    }

    static bool IsEditorPreviewActive => Application.isPlaying && EditorMapIndex >= 0;
#else
    static bool IsEditorPreviewActive => false;
#endif

    public static int MapIdx
    {
        get
        {
#if UNITY_EDITOR
            if (IsEditorPreviewActive)
                return EditorMapIndex;
#endif
            if (PlayerPrefs.HasKey(MapIdxPrefKey))
                return PlayerPrefs.GetInt(MapIdxPrefKey);
            return 0;
        }
        set
        {
#if UNITY_EDITOR
            // "Play again" advances the preview rotation without changing the save.
            if (IsEditorPreviewActive)
            {
                EditorMapIndex = value;
                return;
            }
#endif
            PlayerPrefs.SetInt(MapIdxPrefKey, value);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// Selects and saves a random playable map without repeating either of the two most recent maps.
    /// </summary>
    public static int AdvanceMap(MapData[] availableMaps)
    {
        if (availableMaps == null || availableMaps.Length == 0)
            return -1;

#if UNITY_EDITOR
        if (IsEditorPreviewActive)
            return AdvanceWithHistory(availableMaps, EditorMapIndex, EditorPrevMapIndex, (next, prev) =>
            {
                EditorPrevMapIndex = prev;
                EditorMapIndex = next;
            });
#endif

        int currentSaved = PlayerPrefs.HasKey(MapIdxPrefKey) ? PlayerPrefs.GetInt(MapIdxPrefKey) : -1;
        int previousSaved = PlayerPrefs.GetInt(PrevMapIdxPrefKey, -1);
        return AdvanceWithHistory(availableMaps, currentSaved, previousSaved, (next, prev) =>
        {
            PlayerPrefs.SetInt(PrevMapIdxPrefKey, prev);
            PlayerPrefs.SetInt(MapIdxPrefKey, next);
            PlayerPrefs.Save();
        });
    }

    static int AdvanceWithHistory(MapData[] availableMaps, int currentRaw, int previousRaw, Action<int, int> save)
    {
        int current = IsValidIndex(availableMaps, currentRaw) ? currentRaw : -1;
        int previous = IsValidIndex(availableMaps, previousRaw) ? previousRaw : -1;
        int next = PickRandomMapIndex(availableMaps, current, previous);
        if (next < 0)
            return -1;

        save(next, current);
        sessionMapSelected = true;
        return next;
    }

    /// <summary>
    /// Picks a random valid map index avoiding <paramref name="previousOne"/> and <paramref name="previousTwo"/> when possible.
    /// </summary>
    public static int PickRandomMapIndex(
        MapData[] availableMaps,
        int previousOne,
        int previousTwo,
        Func<int, int> nextRandom = null)
    {
        if (availableMaps == null || availableMaps.Length == 0)
            return -1;

        nextRandom ??= count => UnityEngine.Random.Range(0, count);

        int chosen = PickNthEligible(availableMaps, previousOne, previousTwo, nextRandom);
        if (chosen >= 0)
            return chosen;

        // With only two valid maps, fall back to avoiding an immediate back-to-back repeat.
        chosen = PickNthEligible(availableMaps, previousOne, -1, nextRandom);
        if (chosen >= 0)
            return chosen;

        return PickNthEligible(availableMaps, -1, -1, nextRandom);
    }

    static int PickNthEligible(MapData[] availableMaps, int avoidA, int avoidB, Func<int, int> nextRandom)
    {
        int eligibleCount = 0;
        for (int i = 0; i < availableMaps.Length; i++)
        {
            if (IsValidMap(availableMaps[i]) && i != avoidA && i != avoidB)
                eligibleCount++;
        }

        if (eligibleCount == 0)
            return -1;

        int choice = Mathf.Clamp(nextRandom(eligibleCount), 0, eligibleCount - 1);
        int seen = 0;
        for (int i = 0; i < availableMaps.Length; i++)
        {
            if (!IsValidMap(availableMaps[i]) || i == avoidA || i == avoidB)
                continue;

            if (seen == choice)
                return i;

            seen++;
        }

        return -1;
    }

    static bool IsValidMap(MapData mapData) => mapData != null && mapData.map != null;

    static bool IsValidIndex(MapData[] availableMaps, int index) =>
        availableMaps != null && index >= 0 && index < availableMaps.Length && IsValidMap(availableMaps[index]);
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
