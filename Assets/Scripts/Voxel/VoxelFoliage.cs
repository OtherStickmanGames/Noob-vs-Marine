using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    public enum FoliageAtlasKind : byte
    {
        Jungle = 0,
        Dry = 1
    }

    public readonly struct FoliageBiomeProfile
    {
        public readonly FoliageAtlasKind atlasKind;
        public readonly string atlasResource;
        public readonly Color baseColor;
        public readonly float fadeStart;
        public readonly float drawDistance;
        public readonly float cutoff;
        public readonly float windStrength;
        public readonly int minX;
        public readonly int maxX;
        public readonly int minY;
        public readonly int maxY;
        public readonly int minZ;
        public readonly int maxZ;

        public FoliageBiomeProfile(
            FoliageAtlasKind atlasKind,
            string atlasResource,
            Color baseColor,
            float fadeStart,
            float drawDistance,
            float cutoff,
            float windStrength,
            int minX,
            int maxX,
            int minY,
            int maxY,
            int minZ,
            int maxZ)
        {
            this.atlasKind = atlasKind;
            this.atlasResource = atlasResource;
            this.baseColor = baseColor;
            this.fadeStart = fadeStart;
            this.drawDistance = drawDistance;
            this.cutoff = cutoff;
            this.windStrength = windStrength;
            this.minX = minX;
            this.maxX = maxX;
            this.minY = minY;
            this.maxY = maxY;
            this.minZ = minZ;
            this.maxZ = maxZ;
        }
    }

    public enum FoliageKind : byte
    {
        None = 0,
        Grass = 1,
        Fern = 2,
        Reed = 3,
        HangingVine = 4
    }

    public struct FoliagePlacement
    {
        public FoliageKind kind;
        /// <summary>For HangingVine: 0=+Z wall, 1=-Z wall, 2=+X wall, 3=-X wall.</summary>
        public byte face;
        /// <summary>Scale multiplier quantized in hundredths (e.g. 100 = 1.0).</summary>
        public byte scaleQ;
        /// <summary>Horizontal width multiplier quantized in hundredths.</summary>
        public byte widthQ;
        /// <summary>Random tint shade quantized 0..255 (128 = neutral).</summary>
        public byte shade;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FoliageSpawnRecord
    {
        public int x;
        public int y;
        public int z;
        public int supportX;
        public int supportY;
        public int supportZ;
        public FoliagePlacement placement;
        /// <summary>Bits 0..3: floor solid at wy-1 (+Z,-Z,+X,-X). Bits 4..7: wall solid at wy (+Z,-Z,+X,-X).</summary>
        public byte neighborMask;
    }

    /// <summary>
    /// Burst-compiled per-chunk foliage scanner reading raw NativeArray&lt;byte&gt; buffers directly
    /// (zero Dictionary lookups, zero managed allocations, cache-friendly sequential Y column iteration).
    /// </summary>
    [BurstCompile]
    public struct BuildChunkFoliageJob : IJob
    {
        public int originX;
        public int originY;
        public int originZ;
        public int chunkSize;
        public int mapWidth;
        public int mapHeight;
        public int heightMap;
        public int minX;
        public int maxX;
        public int minY;
        public int maxY;
        public int minZ;
        public int maxZ;
        public byte terrainStyle;
        public uint seed;

        public byte hasCenter;
        public byte hasBelow;
        public byte hasPosZ;
        public byte hasNegZ;
        public byte hasPosX;
        public byte hasNegX;
        public byte hasBelowPosZ;
        public byte hasBelowNegZ;
        public byte hasBelowPosX;
        public byte hasBelowNegX;

        [ReadOnly] public NativeArray<byte> centerBlocks;
        [ReadOnly] public NativeArray<byte> belowBlocks;
        [ReadOnly] public NativeArray<byte> posZBlocks;
        [ReadOnly] public NativeArray<byte> negZBlocks;
        [ReadOnly] public NativeArray<byte> posXBlocks;
        [ReadOnly] public NativeArray<byte> negXBlocks;
        [ReadOnly] public NativeArray<byte> belowPosZBlocks;
        [ReadOnly] public NativeArray<byte> belowNegZBlocks;
        [ReadOnly] public NativeArray<byte> belowPosXBlocks;
        [ReadOnly] public NativeArray<byte> belowNegXBlocks;

        public NativeList<FoliageSpawnRecord> results;

        public void Execute()
        {
            results.Clear();
            int s = chunkSize;
            int s2 = s * s;

            int lxStart = math.max(0, minX - originX);
            int lxEnd = math.min(s - 1, math.min(maxX, mapWidth - 1) - originX);
            int lzStart = math.max(0, minZ - originZ);
            int lzEnd = math.min(s - 1, math.min(maxZ, mapHeight - 1) - originZ);
            int lyStart = math.max(0, minY - originY);
            int lyEnd = math.min(s - 1, math.min(maxY, heightMap - 1) - originY);

            if (lxStart > lxEnd || lzStart > lzEnd || lyStart > lyEnd)
                return;

            // If this chunk is pure air and has no side neighbors, only ly == 0 can sit on belowBlocks.
            if (hasCenter == 0 && hasPosZ == 0 && hasNegZ == 0 && hasPosX == 0 && hasNegX == 0)
            {
                if (hasBelow == 0 || lyStart > 0)
                    return;
                lyEnd = 0;
            }

            MapTerrainStyle style = (MapTerrainStyle)terrainStyle;

            for (int lx = lxStart; lx <= lxEnd; lx++)
            {
                int wx = originX + lx;
                int xOff = lx * s2;

                for (int lz = lzStart; lz <= lzEnd; lz++)
                {
                    int wz = originZ + lz;
                    int xzOff = xOff + (lz * s);

                    for (int ly = lyStart; ly <= lyEnd; ly++)
                    {
                        if (hasCenter != 0 && centerBlocks[xzOff + ly] != 0)
                            continue;

                        int wy = originY + ly;

                        byte below = 0;
                        if (ly > 0)
                        {
                            if (hasCenter != 0)
                                below = centerBlocks[xzOff + ly - 1];
                        }
                        else if (wy > 0 && hasBelow != 0)
                        {
                            below = belowBlocks[xzOff + (s - 1)];
                        }

                        ReadHorizontalNeighbors(
                            lx, lz, ly, s, s2,
                            hasCenter, hasPosZ, hasNegZ, hasPosX, hasNegX,
                            in centerBlocks, in posZBlocks, in negZBlocks, in posXBlocks, in negXBlocks,
                            out byte posZ, out byte negZ, out byte posX, out byte negX);

                        if ((below | posZ | negZ | posX | negX) == 0)
                            continue;

                        FoliagePlacement p = SamplePlacement(style, wx, wy, wz, below, posZ, negZ, posX, negX, seed);
                        if (p.kind == FoliageKind.None)
                            continue;

                        byte wallMask = (byte)(
                            (posZ != 0 ? 0x10 : 0)
                            | (negZ != 0 ? 0x20 : 0)
                            | (posX != 0 ? 0x40 : 0)
                            | (negX != 0 ? 0x80 : 0));

                        byte floorMask = 0;
                        if (p.kind != FoliageKind.HangingVine && wy > 0)
                        {
                            byte fPosZ, fNegZ, fPosX, fNegX;
                            if (ly > 0)
                            {
                                ReadHorizontalNeighbors(
                                    lx, lz, ly - 1, s, s2,
                                    hasCenter, hasPosZ, hasNegZ, hasPosX, hasNegX,
                                    in centerBlocks, in posZBlocks, in negZBlocks, in posXBlocks, in negXBlocks,
                                    out fPosZ, out fNegZ, out fPosX, out fNegX);
                            }
                            else
                            {
                                ReadHorizontalNeighbors(
                                    lx, lz, s - 1, s, s2,
                                    hasBelow, hasBelowPosZ, hasBelowNegZ, hasBelowPosX, hasBelowNegX,
                                    in belowBlocks, in belowPosZBlocks, in belowNegZBlocks, in belowPosXBlocks, in belowNegXBlocks,
                                    out fPosZ, out fNegZ, out fPosX, out fNegX);
                            }

                            floorMask = (byte)(
                                (fPosZ != 0 ? 1 : 0)
                                | (fNegZ != 0 ? 2 : 0)
                                | (fPosX != 0 ? 4 : 0)
                                | (fNegX != 0 ? 8 : 0));
                        }

                        int supX = wx;
                        int supY = wy;
                        int supZ = wz;
                        if (p.kind == FoliageKind.HangingVine)
                        {
                            switch (p.face)
                            {
                                case 0: supZ = wz + 1; break;
                                case 1: supZ = wz - 1; break;
                                case 2: supX = wx + 1; break;
                                default: supX = wx - 1; break;
                            }
                        }
                        else
                        {
                            supY = wy - 1;
                        }

                        results.Add(new FoliageSpawnRecord
                        {
                            x = wx,
                            y = wy,
                            z = wz,
                            supportX = supX,
                            supportY = supY,
                            supportZ = supZ,
                            placement = p,
                            neighborMask = (byte)(floorMask | wallMask)
                        });
                    }
                }
            }
        }

        static void ReadHorizontalNeighbors(
            int lx,
            int lz,
            int targetLy,
            int s,
            int s2,
            byte hasCenter,
            byte hasPosZ,
            byte hasNegZ,
            byte hasPosX,
            byte hasNegX,
            in NativeArray<byte> centerBlocks,
            in NativeArray<byte> posZBlocks,
            in NativeArray<byte> negZBlocks,
            in NativeArray<byte> posXBlocks,
            in NativeArray<byte> negXBlocks,
            out byte posZ,
            out byte negZ,
            out byte posX,
            out byte negX)
        {
            int xOff = lx * s2;
            int xzOff = xOff + (lz * s);

            posZ = 0;
            if (lz < s - 1)
            {
                if (hasCenter != 0)
                    posZ = centerBlocks[xzOff + s + targetLy];
            }
            else if (hasPosZ != 0)
            {
                posZ = posZBlocks[xOff + targetLy];
            }

            negZ = 0;
            if (lz > 0)
            {
                if (hasCenter != 0)
                    negZ = centerBlocks[xzOff - s + targetLy];
            }
            else if (hasNegZ != 0)
            {
                negZ = negZBlocks[xOff + ((s - 1) * s) + targetLy];
            }

            posX = 0;
            if (lx < s - 1)
            {
                if (hasCenter != 0)
                    posX = centerBlocks[xzOff + s2 + targetLy];
            }
            else if (hasPosX != 0)
            {
                posX = posXBlocks[(lz * s) + targetLy];
            }

            negX = 0;
            if (lx > 0)
            {
                if (hasCenter != 0)
                    negX = centerBlocks[xzOff - s2 + targetLy];
            }
            else if (hasNegX != 0)
            {
                negX = negXBlocks[((s - 1) * s2) + (lz * s) + targetLy];
            }
        }

        static FoliagePlacement SamplePlacement(MapTerrainStyle style, int wx, int wy, int wz, byte below, byte posZ, byte negZ, byte posX, byte negX, uint seed)
        {
            switch (style)
            {
                case MapTerrainStyle.JungleShrine:
                    return JungleShrineTerrain.SampleFoliage(wx, wy, wz, below, posZ, negZ, posX, negX, seed);
                case MapTerrainStyle.Tomb:
                    return BiomeFoliageRules.SampleTomb(wx, wy, wz, below, posZ, negZ, posX, negX, seed);
                case MapTerrainStyle.MoonlitValley:
                    return BiomeFoliageRules.SampleMoonlitValley(wx, wy, wz, below, posZ, negZ, posX, negX, seed);
                case MapTerrainStyle.DesertCanyonConfrontation:
                    return BiomeFoliageRules.SampleDesertCanyon(wx, wy, wz, below, posZ, negZ, posX, negX, seed);
                case MapTerrainStyle.RedRockCanyon:
                    return BiomeFoliageRules.SampleRedRockCanyon(wx, wy, wz, below, posZ, negZ, posX, negX, seed);
                case MapTerrainStyle.MiniPylons:
                    return BiomeFoliageRules.SampleMiniPylons(wx, wy, wz, below, posZ, negZ, posX, negX, seed);
                default:
                    return default;
            }
        }
    }

    /// <summary>
    /// Reusable, collider-free decorative vegetation layer rendered via GPU Instancing
    /// (<see cref="Graphics.RenderMeshInstanced"/>) using two tiny shared prototype meshes
    /// (grounded cross-quad and wall-attached hanging vine). Built incrementally through
    /// Burst-compiled <see cref="BuildChunkFoliageJob"/> packs under <see cref="FrameBudget"/>
    /// with zero main-thread stalls. Performs bucket-level distance + frustum culling on CPU
    /// and smooth vertex distance-sink fade on GPU. Automatically removes vegetation and emits
    /// destruction FX in O(1) when supporting blocks break.
    /// </summary>
    public sealed class VoxelFoliageLayer : IDisposable
    {
        // Keep each Props UBO under OpenGL ES 3.0 / WebGL 2.0's guaranteed 16 KB uniform block limit
        // (500 * (sizeof(float4) * 2) = 16,000 bytes).
        public const int MaxInstancesPerBatch = 500;
        public const float DefaultDrawDistance = 98f;
        public const float DefaultFadeStartDistance = 68f;
        public const float DefaultShadowDrawDistance = 44f;
        public const float DefaultShadowFadeStartDistance = 28f;

        const float BucketBoundsPadXZ = 1.1f;
        const float BucketBoundsPadY = 1.8f;

        struct FoliageEntry
        {
            public int x;
            public int y;
            public int z;
            public FoliagePlacement placement;
            public byte neighborMask;
            /// <summary>World-space coordinates of the solid block this plant or vine attaches to.</summary>
            public int supportX;
            public int supportY;
            public int supportZ;
            public Vector3 anchorWS;
            public Matrix4x4 matrix;
            public Vector4 tileAndMode;
            public Vector4 color;
            public Matrix4x4 shadowMatrix;
            public Vector4 shadowParams;
        }

        sealed class ChunkBucket
        {
            public readonly Vector3Int key;
            public readonly List<FoliageEntry> entries = new List<FoliageEntry>();
            public Bounds bounds;
            public Vector3 center;
            public float boundingRadius;
            public bool boundsInitialized;

            public ChunkBucket(Vector3Int key)
            {
                this.key = key;
            }

            public void ExpandBounds(Vector3 anchorWS)
            {
                if (!boundsInitialized)
                {
                    bounds = new Bounds(anchorWS, Vector3.zero);
                    boundsInitialized = true;
                }
                else
                {
                    bounds.Encapsulate(anchorWS);
                }
            }

            public void FinalizeBounds()
            {
                if (!boundsInitialized)
                {
                    center = Vector3.zero;
                    boundingRadius = 0f;
                    return;
                }

                bounds.Expand(new Vector3(BucketBoundsPadXZ * 2f, BucketBoundsPadY * 2f, BucketBoundsPadXZ * 2f));
                center = bounds.center;
                boundingRadius = bounds.extents.magnitude;
            }
        }

        sealed class InstanceBatchPool
        {
            public readonly Mesh mesh;
            readonly bool isShadowPool;
            readonly List<InstanceBatch> batches = new List<InstanceBatch>(4);
            int batchIndex;
            int countInBatch;
            Bounds batchBounds;
            bool hasBounds;

            public int LastSubmittedCount { get; private set; }

            public InstanceBatchPool(Mesh mesh, bool isShadowPool = false)
            {
                this.mesh = mesh;
                this.isShadowPool = isShadowPool;
            }

            public void Reset()
            {
                batchIndex = 0;
                countInBatch = 0;
                hasBounds = false;
                LastSubmittedCount = 0;
            }

            public void Add(in FoliageEntry entry)
            {
                if (isShadowPool)
                    AddInternal(entry.anchorWS, in entry.shadowMatrix, in entry.shadowParams, default);
                else
                    AddInternal(entry.anchorWS, in entry.matrix, in entry.tileAndMode, in entry.color);
            }

            void AddInternal(Vector3 anchorWS, in Matrix4x4 matrix, in Vector4 propA, in Vector4 propB)
            {
                EnsureBatch(batchIndex);
                var b = batches[batchIndex];
                b.matrices[countInBatch] = matrix;
                b.propA[countInBatch] = propA;
                if (!isShadowPool)
                    b.propB[countInBatch] = propB;

                if (!hasBounds)
                {
                    batchBounds = new Bounds(anchorWS, Vector3.zero);
                    hasBounds = true;
                }
                else
                {
                    batchBounds.Encapsulate(anchorWS);
                }

                countInBatch++;
                if (countInBatch >= MaxInstancesPerBatch)
                {
                    b.count = countInBatch;
                    b.worldBounds = PaddedBounds(batchBounds);
                    batchIndex++;
                    countInBatch = 0;
                    hasBounds = false;
                }
            }

            public int Flush(Material material, Camera targetCamera, int layer)
            {
                if (mesh == null || material == null)
                    return 0;

                if (countInBatch > 0)
                {
                    var last = batches[batchIndex];
                    last.count = countInBatch;
                    last.worldBounds = PaddedBounds(batchBounds);
                    batchIndex++;
                    countInBatch = 0;
                    hasBounds = false;
                }

                int drawCalls = 0;
                int submitted = 0;
                for (int i = 0; i < batchIndex; i++)
                {
                    var b = batches[i];
                    if (b.count <= 0)
                        continue;

                    if (isShadowPool)
                    {
                        b.mpb.SetVectorArray(InstanceShadowParamsId, b.propA);
                    }
                    else
                    {
                        b.mpb.SetVectorArray(InstanceTileId, b.propA);
                        b.mpb.SetVectorArray(InstanceColorId, b.propB);
                    }

                    var rparams = new RenderParams(material)
                    {
                        camera = targetCamera,
                        layer = layer,
                        matProps = b.mpb,
                        worldBounds = b.worldBounds,
                        shadowCastingMode = ShadowCastingMode.Off,
                        receiveShadows = false,
                        lightProbeUsage = LightProbeUsage.Off,
                        reflectionProbeUsage = ReflectionProbeUsage.Off
                    };

                    Graphics.RenderMeshInstanced(in rparams, mesh, 0, b.matrices, b.count);
                    submitted += b.count;
                    drawCalls++;
                }

                LastSubmittedCount = submitted;
                return drawCalls;
            }

            void EnsureBatch(int index)
            {
                while (batches.Count <= index)
                    batches.Add(new InstanceBatch(isShadowPool));
            }

            static Bounds PaddedBounds(Bounds raw)
            {
                raw.Expand(new Vector3(BucketBoundsPadXZ * 2f, BucketBoundsPadY * 2f, BucketBoundsPadXZ * 2f));
                return raw;
            }
        }

        sealed class InstanceBatch
        {
            public readonly Matrix4x4[] matrices = new Matrix4x4[MaxInstancesPerBatch];
            public readonly Vector4[] propA = new Vector4[MaxInstancesPerBatch];
            public readonly Vector4[] propB;
            public readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();
            public Bounds worldBounds;
            public int count;

            public InstanceBatch(bool isShadowPool)
            {
                propB = isShadowPool ? null : new Vector4[MaxInstancesPerBatch];
            }
        }

        const string JungleAtlasResource = "JungleFoliageAtlas";
        const string DryAtlasResource = "DryFoliageAtlas";
        const string ShaderResource = "VoxelFoliage";
        const string AoShaderResource = "VoxelFoliageAO";

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int CutoffId = Shader.PropertyToID("_Cutoff");
        static readonly int WindStrengthId = Shader.PropertyToID("_WindStrength");
        static readonly int InstanceTileId = Shader.PropertyToID("_InstanceTileAndMode");
        static readonly int InstanceColorId = Shader.PropertyToID("_InstanceColor");
        static readonly int InstanceShadowParamsId = Shader.PropertyToID("_InstanceShadowParams");
        static readonly int FadeStartId = Shader.PropertyToID("_FadeStart");
        static readonly int FadeEndId = Shader.PropertyToID("_FadeEnd");
        static readonly int ShadowFadeStartId = Shader.PropertyToID("_ShadowFadeStart");
        static readonly int ShadowFadeEndId = Shader.PropertyToID("_ShadowFadeEnd");

        readonly WorldGeneratorInit owner;
        readonly MapTerrainStyle style;
        readonly FoliageBiomeProfile biomeProfile;
        readonly bool hasProfile;
        readonly int chunkSize;
        readonly uint seed;
        readonly Transform root;

        readonly Dictionary<Vector3Int, ChunkBucket> buckets = new Dictionary<Vector3Int, ChunkBucket>();
        readonly List<ChunkBucket> activeBuckets = new List<ChunkBucket>();
        // Reverse index: support block coordinate -> list of foliage bucket keys attached to it (O(1) explosion cleanup).
        readonly Dictionary<Vector3Int, List<Vector3Int>> supportIndex = new Dictionary<Vector3Int, List<Vector3Int>>();
        readonly List<Vector3Int> buildQueue = new List<Vector3Int>();
        readonly Plane[] frustumPlanes = new Plane[6];

        NativeArray<byte> emptyBlocksDummy;
        NativeList<FoliageSpawnRecord> jobResultsScratch;

        int buildQueueIndex;
        int buildMapWidth;
        int buildMapHeight;
        int buildHeightMap;

        Material material;
        Material aoMaterial;
        Mesh crossQuadMesh;
        Mesh vineQuadMesh;
        Mesh aoQuadMesh;
        InstanceBatchPool crossPool;
        InstanceBatchPool vinePool;
        InstanceBatchPool aoPool;
        VoxelFoliageFx fx;

        int totalEntryCount;
        float drawDistance = DefaultDrawDistance;
        float fadeStartDistance = DefaultFadeStartDistance;
        float shadowDrawDistance = DefaultShadowDrawDistance;
        float shadowFadeStartDistance = DefaultShadowFadeStartDistance;
        bool shadowsEnabled = true;
        bool disposed;

        public int ActiveChunkCount => activeBuckets.Count;
        public int TotalEntryCount => totalEntryCount;
        public int ActiveFxCount => fx?.Count ?? 0;
        public VoxelFoliageFx Fx => fx;
        public Material Material => material;
        public Material ShadowMaterial => aoMaterial;
        public Mesh CrossQuadMesh => crossQuadMesh;
        public Mesh VineQuadMesh => vineQuadMesh;
        public Mesh ShadowQuadMesh => aoQuadMesh;
        public bool IsBuildComplete => buildQueueIndex >= buildQueue.Count;
        public int PendingChunkCount => Mathf.Max(0, buildQueue.Count - buildQueueIndex);

        public int LastVisibleInstanceCount { get; private set; }
        public int LastDrawCallCount { get; private set; }
        public int LastCulledBucketCount { get; private set; }
        public int LastShadowInstanceCount { get; private set; }
        public int LastShadowDrawCallCount { get; private set; }

        public bool ShadowsEnabled
        {
            get => shadowsEnabled;
            set => shadowsEnabled = value;
        }

        public float ShadowDrawDistance
        {
            get => shadowDrawDistance;
            set => shadowDrawDistance = Mathf.Max(4f, value);
        }

        public float ShadowFadeStartDistance
        {
            get => shadowFadeStartDistance;
            set => shadowFadeStartDistance = Mathf.Max(0f, value);
        }

        public float DrawDistance
        {
            get => drawDistance;
            set => drawDistance = Mathf.Max(4f, value);
        }

        public float FadeStartDistance
        {
            get => fadeStartDistance;
            set => fadeStartDistance = Mathf.Max(0f, value);
        }

        public static bool SupportsStyle(MapTerrainStyle style)
        {
            return TryGetBiomeProfile(style, out _);
        }

        public static bool TryGetBiomeProfile(MapTerrainStyle style, out FoliageBiomeProfile profile)
        {
            switch (style)
            {
                case MapTerrainStyle.JungleShrine:
                    profile = new FoliageBiomeProfile(
                        FoliageAtlasKind.Jungle, JungleAtlasResource,
                        Color.white, 68f, 98f, 0.42f, 0.085f,
                        JungleShrineTerrain.CenterX - 106, JungleShrineTerrain.CenterX + 106,
                        JungleShrineTerrain.ChasmY + 3, 49,
                        JungleShrineTerrain.CenterZ - 186, JungleShrineTerrain.CenterZ + 186);
                    return true;
                case MapTerrainStyle.Tomb:
                    profile = new FoliageBiomeProfile(
                        FoliageAtlasKind.Jungle, JungleAtlasResource,
                        new Color(0.76f, 0.90f, 0.80f, 1f), 62f, 92f, 0.42f, 0.065f,
                        TombTerrain.CenterX - 96, TombTerrain.CenterX + 96,
                        TombTerrain.Crypt, 47,
                        TombTerrain.CenterZ - 175, TombTerrain.CenterZ + 175);
                    return true;
                case MapTerrainStyle.MoonlitValley:
                    profile = new FoliageBiomeProfile(
                        FoliageAtlasKind.Dry, DryAtlasResource,
                        new Color(0.70f, 0.79f, 0.90f, 1f), 62f, 90f, 0.38f, 0.075f,
                        MoonlitValleyTerrain.CenterX - 92, MoonlitValleyTerrain.CenterX + 92,
                        MoonlitValleyTerrain.IceY, 35,
                        MoonlitValleyTerrain.CenterZ - 192, MoonlitValleyTerrain.CenterZ + 192);
                    return true;
                case MapTerrainStyle.DesertCanyonConfrontation:
                    profile = new FoliageBiomeProfile(
                        FoliageAtlasKind.Dry, DryAtlasResource,
                        new Color(0.98f, 0.85f, 0.60f, 1f), 76f, 112f, 0.38f, 0.080f,
                        DesertConfrontationTerrain.ArenaCenterX - 135, DesertConfrontationTerrain.ArenaCenterX + 135,
                        10, 35,
                        DesertConfrontationTerrain.ArenaCenterZ - 215, DesertConfrontationTerrain.ArenaCenterZ + 215);
                    return true;
                case MapTerrainStyle.RedRockCanyon:
                    profile = new FoliageBiomeProfile(
                        FoliageAtlasKind.Dry, DryAtlasResource,
                        new Color(0.92f, 0.76f, 0.54f, 1f), 72f, 108f, 0.38f, 0.075f,
                        RedRockCanyonTerrain.ArenaCenterX - 135, RedRockCanyonTerrain.ArenaCenterX + 135,
                        5, 35,
                        RedRockCanyonTerrain.ArenaCenterZ - 215, RedRockCanyonTerrain.ArenaCenterZ + 215);
                    return true;
                case MapTerrainStyle.MiniPylons:
                    profile = new FoliageBiomeProfile(
                        FoliageAtlasKind.Dry, DryAtlasResource,
                        new Color(0.94f, 0.84f, 0.62f, 1f), 72f, 108f, 0.38f, 0.070f,
                        MiniPylonsTerrain.ArenaCenterX - 155, MiniPylonsTerrain.ArenaCenterX + 155,
                        8, 35,
                        MiniPylonsTerrain.ArenaCenterZ - 145, MiniPylonsTerrain.ArenaCenterZ + 145);
                    return true;
                default:
                    profile = default;
                    return false;
            }
        }

        public VoxelFoliageLayer(WorldGeneratorInit owner, Transform parent, MapTerrainStyle style, int chunkSize, uint seed)
        {
            this.owner = owner;
            this.style = style;
            this.chunkSize = Mathf.Max(1, chunkSize);
            this.seed = seed;

            var go = new GameObject("VoxelFoliageLayer");
            if (parent != null)
                go.transform.SetParent(parent, false);
            root = go.transform;

            hasProfile = TryGetBiomeProfile(style, out biomeProfile);
            if (hasProfile)
            {
                drawDistance = biomeProfile.drawDistance;
                fadeStartDistance = biomeProfile.fadeStart;

                var shader = Resources.Load<Shader>(ShaderResource);
                var atlas = Resources.Load<Texture2D>(biomeProfile.atlasResource);
                if (shader != null && shader.isSupported && atlas != null)
                {
                    material = new Material(shader)
                    {
                        name = $"VoxelFoliage_{style}_Instanced"
                    };
                    material.SetTexture("_BaseMap", atlas);
                    material.SetColor(BaseColorId, biomeProfile.baseColor);
                    material.SetFloat(CutoffId, biomeProfile.cutoff);
                    material.SetFloat(WindStrengthId, biomeProfile.windStrength);
                    material.enableInstancing = true;

                    crossQuadMesh = BuildCrossQuadPrototypeMesh();
                    vineQuadMesh = BuildVineQuadPrototypeMesh();
                    crossPool = new InstanceBatchPool(crossQuadMesh);
                    vinePool = new InstanceBatchPool(vineQuadMesh);

                    var aoShader = Resources.Load<Shader>(AoShaderResource);
                    if (aoShader != null && aoShader.isSupported)
                    {
                        aoMaterial = new Material(aoShader)
                        {
                            name = $"VoxelFoliageAO_{style}_Instanced",
                            enableInstancing = true
                        };
                        aoQuadMesh = BuildAOQuadPrototypeMesh();
                        aoPool = new InstanceBatchPool(aoQuadMesh, isShadowPool: true);
                    }

                    emptyBlocksDummy = new NativeArray<byte>(1, Allocator.Persistent);
                    jobResultsScratch = new NativeList<FoliageSpawnRecord>(256, Allocator.Persistent);

                    fx = new VoxelFoliageFx(owner, root, material, this.chunkSize, seed, biomeProfile.atlasKind);
                }
            }

            if (owner != null)
                owner.BlockRemoved += OnBlockRemoved;
        }

        /// <summary>
        /// Queues candidate chunks overlapping the biome's active bounds for progressive Burst generation
        /// under <see cref="FrameBudget"/>. Completes in &lt;1 ms with zero frame stall.
        /// </summary>
        public void BeginBuildAll(int mapWidth, int mapHeight, int heightMap)
        {
            if (disposed || !hasProfile || material == null || owner == null)
                return;

            ClearAllBuckets();
            buildQueue.Clear();
            buildQueueIndex = 0;
            buildMapWidth = mapWidth;
            buildMapHeight = mapHeight;
            buildHeightMap = heightMap;

            int cxStart = Mathf.Max(0, FloorDiv(biomeProfile.minX, chunkSize));
            int cxEnd = Mathf.Min((mapWidth - 1) / chunkSize, FloorDiv(Mathf.Min(biomeProfile.maxX, mapWidth - 1), chunkSize));
            int czStart = Mathf.Max(0, FloorDiv(biomeProfile.minZ, chunkSize));
            int czEnd = Mathf.Min((mapHeight - 1) / chunkSize, FloorDiv(Mathf.Min(biomeProfile.maxZ, mapHeight - 1), chunkSize));
            int cyStart = Mathf.Max(0, FloorDiv(biomeProfile.minY, chunkSize));
            int cyEnd = Mathf.Min((heightMap - 1) / chunkSize, FloorDiv(Mathf.Min(biomeProfile.maxY, heightMap - 1), chunkSize));

            for (int cy = cyStart; cy <= cyEnd; cy++)
            {
                for (int cz = czStart; cz <= czEnd; cz++)
                {
                    for (int cx = cxStart; cx <= cxEnd; cx++)
                    {
                        if (!HasPotentialSupport(cx, cy, cz))
                            continue;

                        buildQueue.Add(new Vector3Int(cx, cy, cz));
                    }
                }
            }
        }

        /// <summary>
        /// Processes one candidate chunk with Burst-compiled <see cref="BuildChunkFoliageJob"/>.
        /// Designed to be called repeatedly by <see cref="FrameBudget"/>. Returns true if work was performed.
        /// </summary>
        public bool BuildNextChunk()
        {
            if (disposed || material == null || owner == null || buildQueueIndex >= buildQueue.Count)
                return false;

            if (!jobResultsScratch.IsCreated || !emptyBlocksDummy.IsCreated)
                return false;

            Vector3Int key = buildQueue[buildQueueIndex++];
            RunChunkFoliageJob(key);
            return true;
        }

        /// <summary>
        /// Synchronously builds all queued foliage chunks via Burst (used by EditMode tests and tooling).
        /// For runtime world generation, prefer <see cref="BeginBuildAll"/> + <see cref="BuildNextChunk"/> under <see cref="FrameBudget"/>.
        /// </summary>
        public void BuildAll(int mapWidth, int mapHeight, int heightMap)
        {
            BeginBuildAll(mapWidth, mapHeight, heightMap);
            while (BuildNextChunk()) { }
        }

        bool HasPotentialSupport(int cx, int cy, int cz)
        {
            if (owner.TryGetChunk(new int3(cx, cy, cz), out _))
                return true;
            if (cy > 0 && owner.TryGetChunk(new int3(cx, cy - 1, cz), out _))
                return true;
            return owner.TryGetChunk(new int3(cx + 1, cy, cz), out _)
                || owner.TryGetChunk(new int3(cx - 1, cy, cz), out _)
                || owner.TryGetChunk(new int3(cx, cy, cz + 1), out _)
                || owner.TryGetChunk(new int3(cx, cy, cz - 1), out _);
        }

        NativeArray<byte> GetChunkBlocksOrDummy(int cx, int cy, int cz, out byte exists)
        {
            if (owner.TryGetChunk(new int3(cx, cy, cz), out Chunck chunk) && chunk != null && chunk.blocks.IsCreated)
            {
                exists = 1;
                return chunk.blocks;
            }
            exists = 0;
            return emptyBlocksDummy;
        }

        void RunChunkFoliageJob(Vector3Int key)
        {
            var centerBlocks = GetChunkBlocksOrDummy(key.x, key.y, key.z, out byte hasCenter);
            byte hasBelow = 0;
            byte hasBelowPosZ = 0, hasBelowNegZ = 0, hasBelowPosX = 0, hasBelowNegX = 0;
            var belowBlocks = emptyBlocksDummy;
            var belowPosZBlocks = emptyBlocksDummy;
            var belowNegZBlocks = emptyBlocksDummy;
            var belowPosXBlocks = emptyBlocksDummy;
            var belowNegXBlocks = emptyBlocksDummy;
            if (key.y > 0)
            {
                belowBlocks = GetChunkBlocksOrDummy(key.x, key.y - 1, key.z, out hasBelow);
                belowPosZBlocks = GetChunkBlocksOrDummy(key.x, key.y - 1, key.z + 1, out hasBelowPosZ);
                belowNegZBlocks = GetChunkBlocksOrDummy(key.x, key.y - 1, key.z - 1, out hasBelowNegZ);
                belowPosXBlocks = GetChunkBlocksOrDummy(key.x + 1, key.y - 1, key.z, out hasBelowPosX);
                belowNegXBlocks = GetChunkBlocksOrDummy(key.x - 1, key.y - 1, key.z, out hasBelowNegX);
            }
            var posZBlocks = GetChunkBlocksOrDummy(key.x, key.y, key.z + 1, out byte hasPosZ);
            var negZBlocks = GetChunkBlocksOrDummy(key.x, key.y, key.z - 1, out byte hasNegZ);
            var posXBlocks = GetChunkBlocksOrDummy(key.x + 1, key.y, key.z, out byte hasPosX);
            var negXBlocks = GetChunkBlocksOrDummy(key.x - 1, key.y, key.z, out byte hasNegX);

            if ((hasCenter | hasBelow | hasPosZ | hasNegZ | hasPosX | hasNegX) == 0)
                return;

            new BuildChunkFoliageJob
            {
                originX = key.x * chunkSize,
                originY = key.y * chunkSize,
                originZ = key.z * chunkSize,
                chunkSize = chunkSize,
                mapWidth = buildMapWidth,
                mapHeight = buildMapHeight,
                heightMap = buildHeightMap,
                minX = biomeProfile.minX,
                maxX = biomeProfile.maxX,
                minY = biomeProfile.minY,
                maxY = biomeProfile.maxY,
                minZ = biomeProfile.minZ,
                maxZ = biomeProfile.maxZ,
                terrainStyle = (byte)style,
                seed = seed,
                hasCenter = hasCenter,
                hasBelow = hasBelow,
                hasPosZ = hasPosZ,
                hasNegZ = hasNegZ,
                hasPosX = hasPosX,
                hasNegX = hasNegX,
                hasBelowPosZ = hasBelowPosZ,
                hasBelowNegZ = hasBelowNegZ,
                hasBelowPosX = hasBelowPosX,
                hasBelowNegX = hasBelowNegX,
                centerBlocks = centerBlocks,
                belowBlocks = belowBlocks,
                posZBlocks = posZBlocks,
                negZBlocks = negZBlocks,
                posXBlocks = posXBlocks,
                negXBlocks = negXBlocks,
                belowPosZBlocks = belowPosZBlocks,
                belowNegZBlocks = belowNegZBlocks,
                belowPosXBlocks = belowPosXBlocks,
                belowNegXBlocks = belowNegXBlocks,
                results = jobResultsScratch
            }.Run();

            int count = jobResultsScratch.Length;
            if (count == 0)
                return;

            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = new ChunkBucket(key);
                buckets.Add(key, bucket);
                activeBuckets.Add(bucket);
            }

            for (int i = 0; i < count; i++)
            {
                FoliageSpawnRecord rec = jobResultsScratch[i];
                BuildInstanceTransform(
                    rec.x, rec.y, rec.z, rec.placement, rec.neighborMask,
                    out Vector3 anchorWS, out Matrix4x4 matrix, out Vector4 tileAndMode, out Vector4 color,
                    out Matrix4x4 shadowMatrix, out Vector4 shadowParams);

                bucket.entries.Add(new FoliageEntry
                {
                    x = rec.x,
                    y = rec.y,
                    z = rec.z,
                    placement = rec.placement,
                    neighborMask = rec.neighborMask,
                    supportX = rec.supportX,
                    supportY = rec.supportY,
                    supportZ = rec.supportZ,
                    anchorWS = anchorWS,
                    matrix = matrix,
                    tileAndMode = tileAndMode,
                    color = color,
                    shadowMatrix = shadowMatrix,
                    shadowParams = shadowParams
                });
                bucket.ExpandBounds(anchorWS);
                totalEntryCount++;

                var supKey = new Vector3Int(rec.supportX, rec.supportY, rec.supportZ);
                if (!supportIndex.TryGetValue(supKey, out var list))
                {
                    list = new List<Vector3Int>(2);
                    supportIndex.Add(supKey, list);
                }
                if (!list.Contains(key))
                    list.Add(key);
            }

            bucket.FinalizeBounds();
        }

        // Exact block coordinates from GenerateChunkMeshJob: block (wx,wy,wz) spans [wx-1, wx] x [wy, wy+1] x [wz, wz+1].
        void BuildInstanceTransform(
            int wx, int wy, int wz, FoliagePlacement p, byte neighborMask,
            out Vector3 anchorWS, out Matrix4x4 matrix, out Vector4 tileAndMode, out Vector4 color,
            out Matrix4x4 shadowMatrix, out Vector4 shadowParams)
        {
            Vector2 tile = GetTileCoord(p.kind);
            float hScale = p.scaleQ * 0.01f;
            float wScale = p.widthQ * 0.01f;
            float shadeMul = 0.80f + (p.shade * (0.36f / 255f));
            float creviceAO = ComputeCreviceAO(p.kind, neighborMask);

            if (p.kind == FoliageKind.HangingVine)
            {
                const float wallOffset = 0.06f;
                Vector3 basePos = new Vector3(wx - 0.5f, wy + 1.02f, wz + 0.5f);
                float yawDeg;
                switch (p.face)
                {
                    case 0: // +Z wall, normal (0,0,-1)
                        anchorWS = basePos + new Vector3(0f, 0f, 0.5f - wallOffset);
                        yawDeg = 0f;
                        break;
                    case 1: // -Z wall, normal (0,0,+1)
                        anchorWS = basePos + new Vector3(0f, 0f, -0.5f + wallOffset);
                        yawDeg = 180f;
                        break;
                    case 2: // +X wall, normal (-1,0,0)
                        anchorWS = basePos + new Vector3(0.5f - wallOffset, 0f, 0f);
                        yawDeg = 90f;
                        break;
                    default: // -X wall, normal (+1,0,0)
                        anchorWS = basePos + new Vector3(-0.5f + wallOffset, 0f, 0f);
                        yawDeg = -90f;
                        break;
                }

                matrix = Matrix4x4.TRS(anchorWS, Quaternion.Euler(0f, yawDeg, 0f), new Vector3(wScale, hScale, 1f));
                tileAndMode = new Vector4(tile.x, tile.y, creviceAO, 0f); // w=0 => hanging vine anchored at uv.y=1
                color = new Vector4(
                    Mathf.Clamp01(shadeMul * (238f / 255f)),
                    Mathf.Clamp01(shadeMul * (245f / 255f)),
                    Mathf.Clamp01(shadeMul * (226f / 255f)),
                    1f);
                shadowMatrix = Matrix4x4.identity;
                shadowParams = Vector4.zero;
            }
            else
            {
                uint h = DesertConfrontationTerrain.Hash3(wx, wy, wz, seed ^ 0xF011u);
                float jitterX = (((h & 255u) / 255f) - 0.5f) * 0.34f;
                float jitterZ = ((((h >> 8) & 255u) / 255f) - 0.5f) * 0.34f;
                float baseAngleDeg = (((h >> 16) & 255u) / 255f) * 180f;

                anchorWS = new Vector3(wx - 0.5f + jitterX, wy - 0.02f, wz + 0.5f + jitterZ);
                matrix = Matrix4x4.TRS(anchorWS, Quaternion.Euler(0f, baseAngleDeg, 0f), new Vector3(wScale, hScale, wScale));
                tileAndMode = new Vector4(tile.x, tile.y, creviceAO, 1f); // w=1 => grounded vegetation anchored at uv.y=0
                color = new Vector4(shadeMul, shadeMul, shadeMul, 1f);

                BuildGroundShadowTransform(
                    wx, wy, wz, anchorWS.x, anchorWS.z, wScale, shadeMul, p.kind, neighborMask,
                    out shadowMatrix, out shadowParams);
            }
        }

        internal static float ComputeCreviceAO(FoliageKind kind, byte neighborMask)
        {
            int wallCount = CountWallBits(neighborMask);
            if (kind == FoliageKind.HangingVine)
            {
                int extraWalls = Mathf.Max(0, wallCount - 1);
                return extraWalls >= 2 ? 0.80f : extraWalls == 1 ? 0.90f : 1.00f;
            }
            return wallCount >= 3 ? 0.72f : wallCount == 2 ? 0.79f : wallCount == 1 ? 0.89f : 1.00f;
        }

        static int CountWallBits(byte neighborMask)
        {
            return ((neighborMask >> 4) & 1)
                 + ((neighborMask >> 5) & 1)
                 + ((neighborMask >> 6) & 1)
                 + ((neighborMask >> 7) & 1);
        }

        internal static void BuildGroundShadowTransform(
            int wx, int wy, int wz,
            float anchorX, float anchorZ,
            float wScale, float shadeMul,
            FoliageKind kind, byte neighborMask,
            out Matrix4x4 shadowMatrix, out Vector4 shadowParams)
        {
            float baseRadius;
            float kindStrength;
            switch (kind)
            {
                case FoliageKind.Fern:
                    baseRadius = 0.54f * Mathf.Clamp(wScale, 0.85f, 1.45f);
                    kindStrength = 0.92f;
                    break;
                case FoliageKind.Reed:
                    baseRadius = 0.38f * Mathf.Clamp(wScale, 0.80f, 1.25f);
                    kindStrength = 0.86f;
                    break;
                default: // Grass
                    baseRadius = 0.48f * Mathf.Clamp(wScale, 0.85f, 1.35f);
                    kindStrength = 1.00f;
                    break;
            }

            float minX = anchorX - baseRadius;
            float maxX = anchorX + baseRadius;
            float minZ = anchorZ - baseRadius;
            float maxZ = anchorZ + baseRadius;

            // Clamp quad boundaries inside supporting block [wx-1, wx] x [wz, wz+1] whenever an adjacent floor drops off.
            const float edgePad = 0.02f;
            if ((neighborMask & 1) == 0) maxZ = Mathf.Min(maxZ, wz + 1f - edgePad);
            if ((neighborMask & 2) == 0) minZ = Mathf.Max(minZ, wz + edgePad);
            if ((neighborMask & 4) == 0) maxX = Mathf.Min(maxX, wx - edgePad);
            if ((neighborMask & 8) == 0) minX = Mathf.Max(minX, wx - 1f + edgePad);

            float sizeX = Mathf.Max(0.08f, maxX - minX);
            float sizeZ = Mathf.Max(0.08f, maxZ - minZ);
            float centerX = 0.5f * (minX + maxX);
            float centerZ = 0.5f * (minZ + maxZ);

            // Preserve peak contact AO directly beneath the plant stem even when one side is cliff-clamped.
            float stemOffsetX = Mathf.Clamp((anchorX - centerX) / (0.5f * sizeX), -0.85f, 0.85f);
            float stemOffsetZ = Mathf.Clamp((anchorZ - centerZ) / (0.5f * sizeZ), -0.85f, 0.85f);

            int wallCount = CountWallBits(neighborMask);
            float wallAtten = wallCount >= 2 ? 0.84f : wallCount == 1 ? 0.92f : 1.00f;
            float shadeFactor = Mathf.Lerp(0.92f, 1.08f, Mathf.InverseLerp(0.80f, 1.16f, shadeMul));
            float strength = Mathf.Clamp01(kindStrength * wallAtten * shadeFactor);

            shadowMatrix = Matrix4x4.TRS(
                new Vector3(centerX, wy + 0.004f, centerZ),
                Quaternion.identity,
                new Vector3(sizeX, 1f, sizeZ));
            shadowParams = new Vector4(strength, stemOffsetX, stemOffsetZ, 0f);
        }

        public void BeginBlast(Vector3 worldCenter)
        {
            if (!disposed)
                fx?.BeginBlast(worldCenter);
        }

        public void EndBlast()
        {
            if (!disposed)
                fx?.EndBlast();
        }

        /// <summary>
        /// Immediately removes any foliage resting on or hanging from the destroyed block in O(1) swap-remove
        /// (no mesh rebuild required), emits destruction FX, and updates adjacent plants' cliff/crevice AO.
        /// </summary>
        public void OnBlockRemoved(int wx, int wy, int wz)
        {
            if (disposed)
                return;

            var supKey = new Vector3Int(wx, wy, wz);
            if (supportIndex.TryGetValue(supKey, out var bucketKeys))
            {
                for (int c = 0; c < bucketKeys.Count; c++)
                {
                    var bk = bucketKeys[c];
                    if (!buckets.TryGetValue(bk, out var bucket))
                        continue;

                    var entries = bucket.entries;
                    for (int i = entries.Count - 1; i >= 0; i--)
                    {
                        var e = entries[i];
                        if (e.supportX == wx && e.supportY == wy && e.supportZ == wz)
                        {
                            fx?.Emit(e.x, e.y, e.z, e.placement);
                            int last = entries.Count - 1;
                            entries[i] = entries[last];
                            entries.RemoveAt(last);
                            totalEntryCount--;
                        }
                    }

                    if (entries.Count == 0)
                    {
                        buckets.Remove(bk);
                        RemoveActiveBucket(bucket);
                    }
                }

                supportIndex.Remove(supKey);
            }

            // Refresh neighboring plants when an adjacent floor block (cliff drop-off) or wall block disappears.
            RefreshNeighborMaskBit(wx, wy, wz - 1, wy, 1);     // neighbor at -Z lost its +Z floor
            RefreshNeighborMaskBit(wx, wy, wz + 1, wy, 2);     // neighbor at +Z lost its -Z floor
            RefreshNeighborMaskBit(wx - 1, wy, wz, wy, 4);     // neighbor at -X lost its +X floor
            RefreshNeighborMaskBit(wx + 1, wy, wz, wy, 8);     // neighbor at +X lost its -X floor

            RefreshNeighborMaskBit(wx, wy - 1, wz - 1, wy - 1, 0x10); // plant at -Z lost its +Z wall
            RefreshNeighborMaskBit(wx, wy - 1, wz + 1, wy - 1, 0x20); // plant at +Z lost its -Z wall
            RefreshNeighborMaskBit(wx - 1, wy - 1, wz, wy - 1, 0x40); // plant at -X lost its +X wall
            RefreshNeighborMaskBit(wx + 1, wy - 1, wz, wy - 1, 0x80); // plant at +X lost its -X wall
        }

        void RefreshNeighborMaskBit(int supX, int supY, int supZ, int targetSupportY, byte clearBit)
        {
            if (supY < 0)
                return;

            var key = new Vector3Int(supX, supY, supZ);
            if (!supportIndex.TryGetValue(key, out var bucketKeys))
                return;

            byte keepMask = (byte)~clearBit;
            for (int c = 0; c < bucketKeys.Count; c++)
            {
                if (!buckets.TryGetValue(bucketKeys[c], out var bucket))
                    continue;

                var entries = bucket.entries;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e.supportX != supX || e.supportY != targetSupportY || e.supportZ != supZ)
                        continue;

                    byte nextMask = (byte)(e.neighborMask & keepMask);
                    if (nextMask == e.neighborMask)
                        continue;

                    e.neighborMask = nextMask;
                    e.tileAndMode.z = ComputeCreviceAO(e.placement.kind, nextMask);
                    if (e.placement.kind != FoliageKind.HangingVine)
                    {
                        float wScale = e.placement.widthQ * 0.01f;
                        BuildGroundShadowTransform(
                            e.x, e.y, e.z, e.anchorWS.x, e.anchorWS.z, wScale, e.color.x, e.placement.kind, nextMask,
                            out e.shadowMatrix, out e.shadowParams);
                    }
                    entries[i] = e;
                }
            }
        }

        void RemoveActiveBucket(ChunkBucket bucket)
        {
            int idx = activeBuckets.IndexOf(bucket);
            if (idx < 0)
                return;
            int last = activeBuckets.Count - 1;
            activeBuckets[idx] = activeBuckets[last];
            activeBuckets.RemoveAt(last);
        }

        public void Tick(float deltaTime)
        {
            if (disposed)
                return;

            fx?.Tick(deltaTime);
            SubmitDrawCalls(GetActiveCamera(), targetOnlyThisCamera: false);
        }

        /// <summary>
        /// Kept for API compatibility; GPU instanced foliage no longer maintains dirty chunk meshes.
        /// </summary>
        public void FlushDirty()
        {
        }

        /// <summary>
        /// Performs zero-allocation bucket distance + frustum culling and submits instanced draw calls for the frame.
        /// </summary>
        public bool SubmitDrawCalls(Camera cullCamera = null, bool targetOnlyThisCamera = false)
        {
            LastVisibleInstanceCount = 0;
            LastDrawCallCount = 0;
            LastCulledBucketCount = 0;
            LastShadowInstanceCount = 0;
            LastShadowDrawCallCount = 0;

            if (disposed || material == null || crossPool == null || vinePool == null || activeBuckets.Count == 0)
                return false;

            if (cullCamera == null)
                cullCamera = GetActiveCamera();
            if (cullCamera == null)
                return false;

            float maxDist = Mathf.Max(4f, drawDistance);
            float fadeStart = Mathf.Clamp(fadeStartDistance, 0f, maxDist - 0.5f);
            float maxDistSq = maxDist * maxDist;

            material.SetFloat(FadeStartId, fadeStart);
            material.SetFloat(FadeEndId, maxDist);

            bool drawShadows = shadowsEnabled && aoMaterial != null && aoPool != null;
            float shadowMaxDist = drawShadows ? Mathf.Min(maxDist, Mathf.Max(4f, shadowDrawDistance)) : 0f;
            float shadowFadeStart = drawShadows ? Mathf.Clamp(shadowFadeStartDistance, 0f, shadowMaxDist - 0.5f) : 0f;
            float shadowMaxDistSq = shadowMaxDist * shadowMaxDist;
            if (drawShadows)
            {
                aoMaterial.SetFloat(FadeStartId, shadowFadeStart);
                aoMaterial.SetFloat(FadeEndId, shadowMaxDist);
                material.SetFloat(ShadowFadeStartId, shadowFadeStart);
                material.SetFloat(ShadowFadeEndId, shadowMaxDist);
                aoPool.Reset();
            }
            else
            {
                material.SetFloat(ShadowFadeStartId, 0f);
                material.SetFloat(ShadowFadeEndId, 0f);
            }

            Vector3 camPos = cullCamera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(cullCamera, frustumPlanes);

            crossPool.Reset();
            vinePool.Reset();

            int visible = 0;
            int culledBuckets = 0;

            for (int b = 0; b < activeBuckets.Count; b++)
            {
                var bucket = activeBuckets[b];
                if (!bucket.boundsInitialized || bucket.entries.Count == 0)
                {
                    culledBuckets++;
                    continue;
                }

                float radius = bucket.boundingRadius;
                float distMax = maxDist + radius;
                float bucketDistSq = (bucket.center - camPos).sqrMagnitude;
                if (bucketDistSq > distMax * distMax)
                {
                    culledBuckets++;
                    continue;
                }

                if (!GeometryUtility.TestPlanesAABB(frustumPlanes, bucket.bounds))
                {
                    culledBuckets++;
                    continue;
                }

                float inner = maxDist - radius;
                bool checkIndividual = inner <= 0f || bucketDistSq >= inner * inner;

                float shadowBucketMax = shadowMaxDist + radius;
                bool bucketInShadowRange = drawShadows && bucketDistSq <= shadowBucketMax * shadowBucketMax;
                float shadowInner = shadowMaxDist - radius;
                bool checkShadowIndividual = bucketInShadowRange && (shadowInner <= 0f || bucketDistSq >= shadowInner * shadowInner);

                var entries = bucket.entries;

                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    float distSq = (checkIndividual || checkShadowIndividual) ? (e.anchorWS - camPos).sqrMagnitude : 0f;
                    if (checkIndividual && distSq > maxDistSq)
                        continue;

                    if (e.placement.kind == FoliageKind.HangingVine)
                    {
                        vinePool.Add(in e);
                    }
                    else
                    {
                        crossPool.Add(in e);
                        if (bucketInShadowRange && (!checkShadowIndividual || distSq <= shadowMaxDistSq))
                            aoPool.Add(in e);
                    }
                    visible++;
                }
            }

            Camera target = targetOnlyThisCamera ? cullCamera : null;
            int shadowDrawCalls = drawShadows ? aoPool.Flush(aoMaterial, target, 0) : 0;
            int drawCalls = crossPool.Flush(material, target, 0) + vinePool.Flush(material, target, 0);

            LastVisibleInstanceCount = visible;
            LastDrawCallCount = drawCalls;
            LastCulledBucketCount = culledBuckets;
            LastShadowInstanceCount = drawShadows ? aoPool.LastSubmittedCount : 0;
            LastShadowDrawCallCount = shadowDrawCalls;
            return drawCalls > 0;
        }

        static Mesh BuildAOQuadPrototypeMesh()
        {
            var mesh = new Mesh { name = "VoxelFoliageAOQuadProto" };
            var verts = new Vector3[4]
            {
                new Vector3(-0.5f, 0f, -0.5f),
                new Vector3(-0.5f, 0f,  0.5f),
                new Vector3( 0.5f, 0f,  0.5f),
                new Vector3( 0.5f, 0f, -0.5f)
            };
            var normals = new Vector3[4] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            var uvs = new Vector2[4]
            {
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
                new Vector2(1f, 0f)
            };
            var tris = new int[6] { 0, 1, 2, 0, 2, 3 };

            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }

        static Mesh BuildCrossQuadPrototypeMesh()
        {
            var mesh = new Mesh { name = "VoxelFoliageCrossQuadProto" };
            var verts = new Vector3[8]
            {
                new Vector3(-0.5f, 0f, 0f),
                new Vector3( 0.5f, 0f, 0f),
                new Vector3( 0.5f, 1f, 0f),
                new Vector3(-0.5f, 1f, 0f),
                new Vector3(0f, 0f, -0.5f),
                new Vector3(0f, 0f,  0.5f),
                new Vector3(0f, 1f,  0.5f),
                new Vector3(0f, 1f, -0.5f),
            };
            var normals = new Vector3[8]
            {
                Vector3.up, Vector3.up, Vector3.up, Vector3.up,
                Vector3.up, Vector3.up, Vector3.up, Vector3.up
            };
            var uvs = new Vector2[8]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f)
            };
            var cRoot = new Color32(212, 217, 204, 255);
            var cTip = new Color32(255, 255, 245, 255);
            var colors = new Color32[8] { cRoot, cRoot, cTip, cTip, cRoot, cRoot, cTip, cTip };
            var tris = new int[12]
            {
                0, 1, 2, 0, 2, 3,
                4, 5, 6, 4, 6, 7
            };

            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.colors32 = colors;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }

        static Mesh BuildVineQuadPrototypeMesh()
        {
            var mesh = new Mesh { name = "VoxelFoliageVineQuadProto" };
            var verts = new Vector3[4]
            {
                new Vector3(-0.5f, -1f, 0f),
                new Vector3( 0.5f, -1f, 0f),
                new Vector3( 0.5f,  0f, 0f),
                new Vector3(-0.5f,  0f, 0f)
            };
            var n = new Vector3(0f, 0f, -1f);
            var normals = new Vector3[4] { n, n, n, n };
            var uvs = new Vector2[4]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f)
            };
            var cTip = new Color32(255, 255, 255, 0);
            var cTop = new Color32(217, 224, 209, 0);
            var colors = new Color32[4] { cTip, cTip, cTop, cTop };
            var tris = new int[6] { 0, 1, 2, 0, 2, 3 };

            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.colors32 = colors;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }

        static Vector2 GetTileCoord(FoliageKind kind)
        {
            switch (kind)
            {
                case FoliageKind.Grass: return new Vector2(0f, 1f);
                case FoliageKind.Fern: return new Vector2(1f, 1f);
                case FoliageKind.Reed: return new Vector2(0f, 0f);
                case FoliageKind.HangingVine: return new Vector2(1f, 0f);
                default: return Vector2.zero;
            }
        }

        static Camera GetActiveCamera()
        {
            if (GameManager.Single != null && GameManager.Single.MainCamera != null)
                return GameManager.Single.MainCamera;
            return Camera.main;
        }

        static int FloorDiv(int a, int b)
        {
            return a >= 0 ? a / b : (a - b + 1) / b;
        }

        void ClearAllBuckets()
        {
            buckets.Clear();
            activeBuckets.Clear();
            supportIndex.Clear();
            totalEntryCount = 0;
            LastVisibleInstanceCount = 0;
            LastDrawCallCount = 0;
            LastCulledBucketCount = 0;
            LastShadowInstanceCount = 0;
            LastShadowDrawCallCount = 0;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            if (owner != null)
                owner.BlockRemoved -= OnBlockRemoved;

            ClearAllBuckets();
            buildQueue.Clear();
            buildQueueIndex = 0;

            if (jobResultsScratch.IsCreated)
                jobResultsScratch.Dispose();
            if (emptyBlocksDummy.IsCreated)
                emptyBlocksDummy.Dispose();

            if (fx != null)
            {
                fx.Dispose();
                fx = null;
            }

            bool immediate = !Application.isPlaying;
            if (crossQuadMesh != null)
            {
                DestroyUnityObject(crossQuadMesh, immediate);
                crossQuadMesh = null;
            }
            if (vineQuadMesh != null)
            {
                DestroyUnityObject(vineQuadMesh, immediate);
                vineQuadMesh = null;
            }
            if (aoQuadMesh != null)
            {
                DestroyUnityObject(aoQuadMesh, immediate);
                aoQuadMesh = null;
            }
            if (material != null)
            {
                DestroyUnityObject(material, immediate);
                material = null;
            }
            if (aoMaterial != null)
            {
                DestroyUnityObject(aoMaterial, immediate);
                aoMaterial = null;
            }
            if (root != null)
                DestroyUnityObject(root.gameObject, immediate);

            crossPool = null;
            vinePool = null;
            aoPool = null;
        }

        static void DestroyUnityObject(UnityEngine.Object obj, bool immediate)
        {
            if (obj == null)
                return;
            if (immediate)
                UnityEngine.Object.DestroyImmediate(obj);
            else
                UnityEngine.Object.Destroy(obj);
        }
    }
}
