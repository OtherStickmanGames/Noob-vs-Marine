using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    /// <summary>
    /// Pooled, zero-allocation dynamic mesh VFX for destroyed decorative foliage (grass, ferns, tall reeds,
    /// and wall-attached hanging vines). Reuses the VoxelFoliage cutout shader with wind disabled so flying
    /// shreds inherit identical lighting, olive-green mood compensation, golden shrine bounce, and fog.
    /// </summary>
    public sealed class VoxelFoliageFx : IDisposable
    {
        public const int MaxFragments = 512;
        const int MaxFragmentsPerBlast = 220;
        const float MaxEmitDistance = 120f;
        const float MaxEmitDistanceSq = MaxEmitDistance * MaxEmitDistance;
        const float MaxFrameDt = 0.05f;
        const float FadeDuration = 0.24f;
        const float VoidKillY = -10f;

        static readonly int WindStrengthId = Shader.PropertyToID("_WindStrength");

        readonly struct ShredCrop
        {
            public readonly float u0, v0, u1, v1;
            public readonly float halfW, halfH;
            public readonly bool isTip;
            public readonly bool isChip;

            public ShredCrop(float u0, float v0, float u1, float v1, float halfW, float halfH, bool isTip = false, bool isChip = false)
            {
                this.u0 = u0;
                this.v0 = v0;
                this.u1 = u1;
                this.v1 = v1;
                this.halfW = halfW;
                this.halfH = halfH;
                this.isTip = isTip;
                this.isChip = isChip;
            }
        }

        // Verified opaque sub-UV rectangles inside JungleFoliageAtlas.png (2x2 layout, matching VoxelFoliageLayer tiles).
        static readonly ShredCrop[] GrassCrops =
        {
            new ShredCrop(0.14f, 0.20f, 0.42f, 0.74f, 0.14f, 0.27f, isTip: true),  // Left tapered blade fan
            new ShredCrop(0.36f, 0.14f, 0.64f, 0.64f, 0.15f, 0.26f, isTip: true),  // Dense middle blades
            new ShredCrop(0.58f, 0.20f, 0.86f, 0.72f, 0.14f, 0.26f, isTip: true),  // Right angled blade tips
            new ShredCrop(0.20f, 0.04f, 0.60f, 0.56f, 0.19f, 0.24f),               // Rooted grass tuft chunk
            new ShredCrop(0.20f, 0.32f, 0.40f, 0.74f, 0.10f, 0.18f, isTip: true, isChip: true),
            new ShredCrop(0.58f, 0.26f, 0.84f, 0.70f, 0.10f, 0.16f, isTip: true, isChip: true),
        };

        static readonly ShredCrop[] FernCrops =
        {
            new ShredCrop(0.32f, 0.46f, 0.68f, 0.88f, 0.20f, 0.23f, isTip: true),  // Arching crown frond
            new ShredCrop(0.06f, 0.26f, 0.46f, 0.68f, 0.21f, 0.22f, isTip: true),  // Left arching spray
            new ShredCrop(0.54f, 0.26f, 0.94f, 0.68f, 0.21f, 0.22f, isTip: true),  // Right arching spray
            new ShredCrop(0.24f, 0.08f, 0.76f, 0.44f, 0.25f, 0.18f),               // Lower leaflet rosette
            new ShredCrop(0.18f, 0.48f, 0.44f, 0.76f, 0.13f, 0.14f, isTip: true, isChip: true),
            new ShredCrop(0.54f, 0.48f, 0.80f, 0.76f, 0.13f, 0.14f, isTip: true, isChip: true),
        };

        static readonly ShredCrop[] ReedCrops =
        {
            new ShredCrop(0.50f, 0.86f, 0.58f, 0.985f, 0.09f, 0.17f, isTip: true), // Tall golden seed plume
            new ShredCrop(0.56f, 0.72f, 0.68f, 0.87f, 0.12f, 0.17f, isTip: true),  // Twin golden seed plumes
            new ShredCrop(0.32f, 0.24f, 0.68f, 0.68f, 0.18f, 0.24f),               // Slender mid stalk cluster
            new ShredCrop(0.24f, 0.04f, 0.76f, 0.44f, 0.23f, 0.18f),               // Lower reed stem tuft
            new ShredCrop(0.36f, 0.04f, 0.52f, 0.18f, 0.10f, 0.10f, isChip: true), // Compact stem snip
            new ShredCrop(0.50f, 0.86f, 0.58f, 0.985f, 0.08f, 0.14f, isTip: true, isChip: true),
        };

        static readonly ShredCrop[] VineCrops =
        {
            new ShredCrop(0.08f, 0.74f, 0.46f, 0.96f, 0.21f, 0.13f),               // Left upper leafy drape
            new ShredCrop(0.50f, 0.74f, 0.88f, 0.96f, 0.21f, 0.13f),               // Right upper leafy drape
            new ShredCrop(0.38f, 0.24f, 0.66f, 0.72f, 0.16f, 0.26f, isTip: true),  // Trailing mid tendril
            new ShredCrop(0.14f, 0.32f, 0.46f, 0.76f, 0.17f, 0.24f, isTip: true),  // Side leafy tendril
            new ShredCrop(0.52f, 0.48f, 0.70f, 0.66f, 0.12f, 0.12f, isTip: true, isChip: true),
            new ShredCrop(0.20f, 0.80f, 0.36f, 0.94f, 0.11f, 0.10f, isChip: true),
        };

        // Verified opaque sub-UV rectangles inside DryFoliageAtlas.png (2x2 layout).
        static readonly ShredCrop[] DryGrassCrops =
        {
            new ShredCrop(0.14f, 0.18f, 0.44f, 0.72f, 0.15f, 0.26f, isTip: true),
            new ShredCrop(0.34f, 0.12f, 0.66f, 0.66f, 0.16f, 0.26f, isTip: true),
            new ShredCrop(0.56f, 0.18f, 0.86f, 0.70f, 0.15f, 0.25f, isTip: true),
            new ShredCrop(0.22f, 0.04f, 0.76f, 0.46f, 0.22f, 0.20f),
            new ShredCrop(0.24f, 0.22f, 0.44f, 0.60f, 0.10f, 0.17f, isTip: true, isChip: true),
            new ShredCrop(0.50f, 0.14f, 0.72f, 0.52f, 0.11f, 0.17f, isTip: true, isChip: true),
        };

        static readonly ShredCrop[] DryScrubCrops =
        {
            new ShredCrop(0.32f, 0.44f, 0.68f, 0.80f, 0.19f, 0.20f, isTip: true),
            new ShredCrop(0.12f, 0.24f, 0.48f, 0.64f, 0.19f, 0.21f, isTip: true),
            new ShredCrop(0.52f, 0.24f, 0.88f, 0.64f, 0.19f, 0.21f, isTip: true),
            new ShredCrop(0.28f, 0.06f, 0.72f, 0.44f, 0.22f, 0.19f),
            new ShredCrop(0.42f, 0.24f, 0.64f, 0.56f, 0.12f, 0.16f, isTip: true, isChip: true),
            new ShredCrop(0.52f, 0.40f, 0.76f, 0.64f, 0.13f, 0.13f, isTip: true, isChip: true),
        };

        static readonly ShredCrop[] DryReedCrops =
        {
            new ShredCrop(0.30f, 0.64f, 0.54f, 0.94f, 0.14f, 0.18f, isTip: true),
            new ShredCrop(0.50f, 0.64f, 0.74f, 0.94f, 0.14f, 0.18f, isTip: true),
            new ShredCrop(0.28f, 0.20f, 0.72f, 0.64f, 0.20f, 0.22f),
            new ShredCrop(0.24f, 0.04f, 0.76f, 0.42f, 0.23f, 0.18f),
            new ShredCrop(0.36f, 0.06f, 0.56f, 0.26f, 0.11f, 0.11f, isChip: true),
            new ShredCrop(0.46f, 0.68f, 0.66f, 0.92f, 0.11f, 0.14f, isTip: true, isChip: true),
        };

        static readonly ShredCrop[] DryRootsCrops =
        {
            new ShredCrop(0.08f, 0.76f, 0.50f, 0.97f, 0.21f, 0.12f),
            new ShredCrop(0.50f, 0.76f, 0.92f, 0.97f, 0.21f, 0.12f),
            new ShredCrop(0.14f, 0.28f, 0.48f, 0.74f, 0.17f, 0.24f, isTip: true),
            new ShredCrop(0.34f, 0.30f, 0.68f, 0.78f, 0.17f, 0.24f, isTip: true),
            new ShredCrop(0.22f, 0.76f, 0.42f, 0.94f, 0.11f, 0.10f, isChip: true),
            new ShredCrop(0.58f, 0.72f, 0.80f, 0.94f, 0.11f, 0.11f, isChip: true),
        };

        struct Shred
        {
            public Vector3 position;
            public Vector3 velocity;
            public Vector3 spinAxis;
            public Vector3 flutterAxis;
            public Vector2 tile;
            public Vector2 uv0;
            public Vector2 uv1;
            public float halfW;
            public float halfH;
            public float angle;
            public float spinRate;
            public float flutterPhase;
            public float flutterFreq;
            public float flutterAmp;
            public float gravity;
            public float drag;
            public float age;
            public float lifetime;
            public float restOffsetY;
            public float yawWhenLanded;
            public Color32 color;
            public bool landed;
        }

        readonly WorldGeneratorInit owner;
        readonly FoliageAtlasKind atlasKind;
        readonly int chunkSize;
        readonly uint plantSeed;
        readonly System.Random rng = new System.Random(4271);

        readonly List<Shred> active = new List<Shred>(MaxFragments);
        readonly List<Vector3> verts = new List<Vector3>(MaxFragments * 4);
        readonly List<Vector3> normals = new List<Vector3>(MaxFragments * 4);
        readonly List<Vector2> uvs = new List<Vector2>(MaxFragments * 4);
        readonly List<Vector2> uvTiles = new List<Vector2>(MaxFragments * 4);
        readonly List<Color32> colors = new List<Color32>(MaxFragments * 4);
        readonly List<int> tris = new List<int>(MaxFragments * 6);

        GameObject go;
        MeshFilter filter;
        MeshRenderer renderer;
        Mesh mesh;
        Material material;

        bool blastActive;
        Vector3 blastCenter;
        int blastPlantsEmitted;
        int blastShredsEmitted;
        int evictCursor;
        bool disposed;

        public int Count => active.Count;
        public Mesh Mesh => mesh;
        public Material Material => material;
        public bool IsRendererEnabled => renderer != null && renderer.enabled;
        public bool DistanceCullingEnabled { get; set; } = true;

        public VoxelFoliageFx(
            WorldGeneratorInit owner,
            Transform parent,
            Material baseMaterial,
            int chunkSize,
            uint plantSeed,
            FoliageAtlasKind atlasKind = FoliageAtlasKind.Jungle)
        {
            this.owner = owner;
            this.atlasKind = atlasKind;
            this.chunkSize = Mathf.Max(1, chunkSize);
            this.plantSeed = plantSeed;

            if (baseMaterial == null || baseMaterial.shader == null || !baseMaterial.shader.isSupported)
                return;

            material = new Material(baseMaterial)
            {
                name = "VoxelFoliage_DestructionFx_Runtime"
            };
            // Destruction FX uses one dynamic combined mesh with per-vertex sub-UVs, not GPU instancing.
            material.enableInstancing = false;
            // Disable wind vertex displacement so tumbling shreds stay crisp and undistorted.
            material.SetFloat(WindStrengthId, 0f);

            mesh = new Mesh { name = "VoxelFoliageDestructionFxMesh" };
            mesh.MarkDynamic();

            go = new GameObject("FoliageDestructionFx");
            if (parent != null)
                go.transform.SetParent(parent, false);

            filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;

            renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.enabled = false;
        }

        public void BeginBlast(Vector3 worldCenter)
        {
            blastActive = true;
            blastCenter = worldCenter;
            blastPlantsEmitted = 0;
            blastShredsEmitted = 0;
        }

        public void EndBlast()
        {
            blastActive = false;
            blastPlantsEmitted = 0;
            blastShredsEmitted = 0;
        }

        public void Emit(int wx, int wy, int wz, FoliagePlacement placement, bool ignoreDistanceCull = false)
        {
            if (disposed || material == null || placement.kind == FoliageKind.None)
                return;

            if (blastActive && blastShredsEmitted >= MaxFragmentsPerBlast)
                return;

            Vector3 origin = ComputePlantOrigin(wx, wy, wz, placement, out Vector3 wallNormal);

            if (!ignoreDistanceCull && DistanceCullingEnabled)
            {
                Camera cam = GetActiveCamera();
                if (cam != null)
                {
                    Vector3 delta = origin - cam.transform.position;
                    if (delta.sqrMagnitude > MaxEmitDistanceSq)
                        return;
                }
            }

            GetKindParams(placement.kind, atlasKind, out ShredCrop[] crops, out Vector2 tile, out int baseCount);
            if (crops == null || crops.Length == 0)
                return;

            int count = baseCount;
            if (blastActive)
            {
                if (blastPlantsEmitted >= 24)
                    count = Mathf.Max(2, baseCount - 4);
                else if (blastPlantsEmitted >= 10)
                    count = Mathf.Max(3, baseCount - 2);
                blastPlantsEmitted++;
            }

            if (active.Count > (MaxFragments * 3) / 4)
                count = Mathf.Min(count, 3);

            float hScale = Mathf.Clamp(placement.scaleQ * 0.01f, 0.45f, 1.85f);
            float wScale = Mathf.Clamp(placement.widthQ * 0.01f, 0.45f, 1.65f);
            float sizeScale = Mathf.Clamp(Mathf.Sqrt(hScale * wScale), 0.78f, 1.32f);
            float shadeMul = 0.80f + (placement.shade * (0.36f / 255f));

            Vector3 pushDir = Vector3.up;
            bool hasBlastPush = false;
            if (blastActive)
            {
                Vector3 away = origin - blastCenter;
                away.y = 0f;
                if (away.sqrMagnitude > 0.0004f)
                {
                    pushDir = away.normalized;
                    hasBlastPush = true;
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (blastActive && blastShredsEmitted >= MaxFragmentsPerBlast)
                    break;

                ShredCrop crop;
                // Reserve the final 2 shreds for crisp small tips/leaf-chips when count allows.
                if (count >= 4 && i >= count - 2)
                    crop = crops[4 + rng.Next(2)];
                else
                    crop = crops[rng.Next(4)];

                float heightFrac = crop.isTip ? Range(0.45f, 0.88f) : Range(0.12f, 0.56f);
                Vector3 pos;
                Vector3 vel;

                if (placement.kind == FoliageKind.HangingVine)
                {
                    Vector3 tangent = Vector3.Cross(Vector3.up, wallNormal);
                    pos = origin
                        + tangent * (Range(-0.42f, 0.42f) * wScale)
                        + Vector3.up * (1.0f - heightFrac * hScale)
                        + wallNormal * Range(0.08f, 0.26f);

                    Vector3 horiz = wallNormal * Range(1.8f, 3.6f) + tangent * Range(-1.8f, 1.8f);
                    if (hasBlastPush)
                        horiz += pushDir * Range(2.4f, 5.6f);

                    vel = horiz + Vector3.up * (hasBlastPush ? Range(1.2f, 4.4f) : Range(-0.3f, 1.8f));
                }
                else
                {
                    float angle = Range(0f, Mathf.PI * 2f);
                    float radialDist = Range(0.04f, 0.34f) * wScale;
                    Vector3 radial = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));

                    pos = origin + radial * radialDist + Vector3.up * (heightFrac * hScale);

                    if (hasBlastPush)
                    {
                        Vector3 lateral = Vector3.Cross(Vector3.up, pushDir) * Range(-2.0f, 2.0f);
                        float speed = crop.isChip ? Range(5.0f, 9.8f) : Range(3.4f, 7.6f);
                        vel = pushDir * speed + lateral + Vector3.up * (crop.isChip ? Range(3.6f, 7.0f) : Range(2.8f, 6.0f));
                    }
                    else
                    {
                        float horizSpeed = crop.isChip ? Range(1.8f, 3.8f) : Range(1.2f, 2.8f);
                        vel = radial * horizSpeed + Vector3.up * (crop.isChip ? Range(2.8f, 5.2f) : Range(2.0f, 4.2f));
                    }
                }

                Vector3 spinAxis = RandomUnitVector();
                Vector3 flutterAxis = Vector3.Cross(Vector3.up, vel.sqrMagnitude > 0.01f ? vel : RandomUnitVector());
                if (flutterAxis.sqrMagnitude < 0.001f)
                    flutterAxis = new Vector3(Range(-1f, 1f), 0f, Range(-1f, 1f));
                flutterAxis.Normalize();

                float tone = crop.isTip ? Range(1.02f, 1.18f) : Range(0.86f, 1.02f);
                float rMul = shadeMul * tone * Range(0.95f, 1.06f);
                float gMul = shadeMul * tone * Range(0.98f, 1.06f);
                float bMul = shadeMul * tone * Range(0.90f, 1.04f);
                // Alpha=255 marks grounded mode in shader (_WindStrength is already 0 on fx material).
                var color = new Color32(
                    ToByte(rMul),
                    ToByte(gMul),
                    ToByte(bMul),
                    255);

                float cropJitter = Range(0.92f, 1.28f) * sizeScale;
                float gravity = crop.isChip ? Range(6.2f, 9.0f) : Range(4.8f, 7.6f);
                float drag = crop.isChip ? Range(2.2f, 3.4f) : Range(2.8f, 4.5f);
                float life = crop.isChip ? Range(0.95f, 1.55f) : Range(1.30f, 2.25f);

                var shred = new Shred
                {
                    position = pos,
                    velocity = vel,
                    spinAxis = spinAxis,
                    flutterAxis = flutterAxis,
                    tile = tile,
                    uv0 = new Vector2(crop.u0, crop.v0),
                    uv1 = new Vector2(crop.u1, crop.v1),
                    halfW = crop.halfW * cropJitter,
                    halfH = crop.halfH * cropJitter,
                    angle = Range(0f, 360f),
                    spinRate = (crop.isChip ? Range(340f, 760f) : Range(180f, 460f)) * (rng.Next(2) == 0 ? 1f : -1f),
                    flutterPhase = Range(0f, Mathf.PI * 2f),
                    flutterFreq = Range(5.5f, 9.5f),
                    flutterAmp = crop.isChip ? Range(3.5f, 6.8f) : Range(4.8f, 9.2f),
                    gravity = gravity,
                    drag = drag,
                    age = 0f,
                    lifetime = life,
                    restOffsetY = Range(0.025f, 0.068f),
                    yawWhenLanded = Range(0f, Mathf.PI * 2f),
                    color = color,
                    landed = false
                };

                InsertShred(in shred);
                if (blastActive)
                    blastShredsEmitted++;
            }
        }

        void InsertShred(in Shred shred)
        {
            if (active.Count < MaxFragments)
            {
                active.Add(shred);
                return;
            }

            // Cap reached: prefer overwriting an already-landed shred over an airborne one so active bursts stay rich.
            int replaceIdx = -1;
            int checks = Mathf.Min(16, active.Count);
            for (int k = 0; k < checks; k++)
            {
                int idx = (evictCursor + k) % active.Count;
                if (active[idx].landed)
                {
                    replaceIdx = idx;
                    evictCursor = (idx + 1) % active.Count;
                    break;
                }
            }

            if (replaceIdx < 0)
            {
                replaceIdx = evictCursor % active.Count;
                evictCursor = (replaceIdx + 1) % active.Count;
            }

            active[replaceIdx] = shred;
        }

        public void Tick(float deltaTime)
        {
            if (disposed || mesh == null || renderer == null)
                return;

            if (active.Count == 0)
            {
                if (renderer.enabled)
                {
                    mesh.Clear();
                    renderer.enabled = false;
                }
                return;
            }

            if (float.IsNaN(deltaTime) || float.IsInfinity(deltaTime) || deltaTime <= 0f)
                return;

            float dt = Mathf.Min(deltaTime, MaxFrameDt);
            StepSimulation(dt);

            if (active.Count == 0)
            {
                mesh.Clear();
                renderer.enabled = false;
                return;
            }

            RebuildMesh();
        }

        /// <summary>Forces a mesh rebuild from current active shreds without advancing physics.</summary>
        public void RebuildMeshNow()
        {
            if (disposed || mesh == null || renderer == null)
                return;
            if (active.Count == 0)
            {
                mesh.Clear();
                renderer.enabled = false;
                return;
            }
            RebuildMesh();
        }

        void StepSimulation(float dt)
        {
            for (int i = active.Count - 1; i >= 0; i--)
            {
                Shred s = active[i];
                s.age += dt;
                if (s.age >= s.lifetime)
                {
                    SwapRemove(i);
                    continue;
                }

                float remaining = dt;
                int subSteps = 0;
                while (remaining > 1e-5f && subSteps < 6)
                {
                    float maxStep = (!s.landed && s.age < 0.14f) ? (1f / 90f) : (1f / 60f);
                    float h = remaining > maxStep && subSteps < 5 ? maxStep : remaining;
                    remaining -= h;
                    subSteps++;

                    float drag = Mathf.Max(0.1f, s.drag);
                    float decay = Mathf.Exp(-drag * h);

                    if (!s.landed)
                    {
                        s.flutterPhase += s.flutterFreq * h;
                        float flutter = Mathf.Sin(s.flutterPhase) * s.flutterAmp;

                        Vector3 accel = s.flutterAxis * flutter;
                        accel.y -= s.gravity;

                        // Analytic exponential drag step prevents oscillation or blowup on any frame time.
                        float travelT = (1f - decay) / drag;
                        Vector3 next = s.position + s.velocity * travelT + accel * ((h - travelT) / drag);
                        s.velocity = s.velocity * decay + accel * travelT;
                        s.angle += s.spinRate * h;

                        if (next.y < VoidKillY)
                        {
                            s.age = s.lifetime;
                            break;
                        }

                        if (s.velocity.y < 0f && next.y < s.position.y)
                        {
                            int top = Mathf.FloorToInt(s.position.y + 0.001f);
                            if (next.y <= top + s.restOffsetY && HasSolidFloor(next, top))
                            {
                                next.y = top + s.restOffsetY;
                                s.landed = true;
                                s.velocity = new Vector3(s.velocity.x * 0.25f, 0f, s.velocity.z * 0.25f);
                                s.drag = 14f;
                                s.spinRate = 0f;
                                s.lifetime = Mathf.Min(s.lifetime, s.age + Range(0.42f, 0.85f));
                            }
                        }

                        s.position = next;
                    }
                    else
                    {
                        float travelT = (1f - decay) / drag;
                        s.position.x += s.velocity.x * travelT;
                        s.position.z += s.velocity.z * travelT;
                        s.velocity.x *= decay;
                        s.velocity.z *= decay;
                    }
                }

                if (s.age >= s.lifetime)
                {
                    SwapRemove(i);
                    continue;
                }

                active[i] = s;
            }
        }

        void SwapRemove(int index)
        {
            int last = active.Count - 1;
            active[index] = active[last];
            active.RemoveAt(last);
        }

        void RebuildMesh()
        {
            verts.Clear();
            normals.Clear();
            uvs.Clear();
            uvTiles.Clear();
            colors.Clear();
            tris.Clear();

            for (int i = 0; i < active.Count; i++)
            {
                Shred s = active[i];
                float scale = 1f;
                float rem = s.lifetime - s.age;
                if (rem < FadeDuration)
                    scale = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(rem / FadeDuration));
                if (scale <= 0.01f)
                    continue;

                float hw = s.halfW * scale;
                float hh = s.halfH * scale;
                Vector3 right, up, normal;

                if (s.landed)
                {
                    float c = Mathf.Cos(s.yawWhenLanded);
                    float sn = Mathf.Sin(s.yawWhenLanded);
                    right = new Vector3(c * hw, 0f, sn * hw);
                    up = new Vector3(-sn * hh, 0f, c * hh);
                    normal = Vector3.up;
                }
                else
                {
                    // Combine 3D tumble with a slight flutter rock so blades catch light while falling.
                    Quaternion tumble = Quaternion.AngleAxis(s.angle, s.spinAxis);
                    float rock = Mathf.Sin(s.flutterPhase) * 18f;
                    Quaternion rot = tumble * Quaternion.AngleAxis(rock, Vector3.right);
                    right = rot * new Vector3(hw, 0f, 0f);
                    up = rot * new Vector3(0f, hh, 0f);
                    normal = Vector3.Lerp(rot * Vector3.forward, Vector3.up, 0.45f).normalized;
                }

                Vector3 p = s.position;
                int start = verts.Count;
                verts.Add(p - right - up);
                verts.Add(p + right - up);
                verts.Add(p + right + up);
                verts.Add(p - right + up);

                normals.Add(normal);
                normals.Add(normal);
                normals.Add(normal);
                normals.Add(normal);

                uvs.Add(new Vector2(s.uv0.x, s.uv0.y));
                uvs.Add(new Vector2(s.uv1.x, s.uv0.y));
                uvs.Add(new Vector2(s.uv1.x, s.uv1.y));
                uvs.Add(new Vector2(s.uv0.x, s.uv1.y));

                uvTiles.Add(s.tile);
                uvTiles.Add(s.tile);
                uvTiles.Add(s.tile);
                uvTiles.Add(s.tile);

                colors.Add(s.color);
                colors.Add(s.color);
                colors.Add(s.color);
                colors.Add(s.color);

                tris.Add(start);
                tris.Add(start + 1);
                tris.Add(start + 2);
                tris.Add(start);
                tris.Add(start + 2);
                tris.Add(start + 3);
            }

            if (verts.Count == 0)
            {
                mesh.Clear();
                renderer.enabled = false;
                return;
            }

            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(1, uvTiles);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0, true);
            renderer.enabled = true;
        }

        // Exact voxel coordinate convention from GenerateChunkMeshJob: block (bx,by,bz) spans [bx-1, bx] x [by, by+1] x [bz, bz+1].
        bool HasSolidFloor(Vector3 p, int top)
        {
            if (owner == null)
                return false;

            int bx = Mathf.FloorToInt(p.x) + 1;
            int by = top - 1;
            int bz = Mathf.FloorToInt(p.z);
            if (by < 0)
                return false;

            int cx = FloorDiv(bx, chunkSize);
            int cy = FloorDiv(by, chunkSize);
            int cz = FloorDiv(bz, chunkSize);
            if (!owner.TryGetChunk(new int3(cx, cy, cz), out Chunck chunk) || chunk == null || !chunk.blocks.IsCreated)
                return false;

            int lx = bx - cx * chunkSize;
            int ly = by - cy * chunkSize;
            int lz = bz - cz * chunkSize;
            if ((uint)lx >= (uint)chunk.size || (uint)ly >= (uint)chunk.size || (uint)lz >= (uint)chunk.size)
                return false;

            return chunk.GetBlock(lx, ly, lz) != 0;
        }

        Vector3 ComputePlantOrigin(int wx, int wy, int wz, FoliagePlacement placement, out Vector3 wallNormal)
        {
            if (placement.kind == FoliageKind.HangingVine)
            {
                const float wallOffset = 0.06f;
                Vector3 basePos = new Vector3(wx - 0.5f, wy, wz + 0.5f);
                switch (placement.face)
                {
                    case 0: // +Z wall
                        wallNormal = new Vector3(0f, 0f, -1f);
                        return basePos + new Vector3(0f, 0f, 0.5f - wallOffset);
                    case 1: // -Z wall
                        wallNormal = new Vector3(0f, 0f, 1f);
                        return basePos + new Vector3(0f, 0f, -0.5f + wallOffset);
                    case 2: // +X wall
                        wallNormal = new Vector3(-1f, 0f, 0f);
                        return basePos + new Vector3(0.5f - wallOffset, 0f, 0f);
                    default: // -X wall
                        wallNormal = new Vector3(1f, 0f, 0f);
                        return basePos + new Vector3(-0.5f + wallOffset, 0f, 0f);
                }
            }

            wallNormal = Vector3.up;
            uint h = DesertConfrontationTerrain.Hash3(wx, wy, wz, plantSeed ^ 0xF011u);
            float jitterX = (((h & 255u) / 255f) - 0.5f) * 0.34f;
            float jitterZ = ((((h >> 8) & 255u) / 255f) - 0.5f) * 0.34f;
            return new Vector3(wx - 0.5f + jitterX, wy, wz + 0.5f + jitterZ);
        }

        static void GetKindParams(FoliageKind kind, FoliageAtlasKind atlasKind, out ShredCrop[] crops, out Vector2 tile, out int count)
        {
            bool dry = atlasKind == FoliageAtlasKind.Dry;
            switch (kind)
            {
                case FoliageKind.Grass:
                    crops = dry ? DryGrassCrops : GrassCrops;
                    tile = new Vector2(0f, 1f);
                    count = 7;
                    break;
                case FoliageKind.Fern:
                    crops = dry ? DryScrubCrops : FernCrops;
                    tile = new Vector2(1f, 1f);
                    count = 9;
                    break;
                case FoliageKind.Reed:
                    crops = dry ? DryReedCrops : ReedCrops;
                    tile = new Vector2(0f, 0f);
                    count = 8;
                    break;
                case FoliageKind.HangingVine:
                    crops = dry ? DryRootsCrops : VineCrops;
                    tile = new Vector2(1f, 0f);
                    count = 8;
                    break;
                default:
                    crops = null;
                    tile = Vector2.zero;
                    count = 0;
                    break;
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

        float Range(float min, float max) => Mathf.Lerp(min, max, (float)rng.NextDouble());

        Vector3 RandomUnitVector()
        {
            float z = Range(-1f, 1f);
            float phi = Range(0f, Mathf.PI * 2f);
            float r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
            return new Vector3(r * Mathf.Cos(phi), z, r * Mathf.Sin(phi));
        }

        static byte ToByte(float value) => (byte)Mathf.Clamp(Mathf.RoundToInt(value * 255f), 0, 255);

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            active.Clear();
            bool immediate = !Application.isPlaying;
            if (mesh != null)
            {
                DestroyUnityObject(mesh, immediate);
                mesh = null;
            }
            if (material != null)
            {
                DestroyUnityObject(material, immediate);
                material = null;
            }
            if (go != null)
            {
                DestroyUnityObject(go, immediate);
                go = null;
            }
            filter = null;
            renderer = null;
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
