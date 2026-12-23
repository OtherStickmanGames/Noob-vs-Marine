using System;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using Legacy.Voxel;
using Object = UnityEngine.Object;

namespace Legacy.Vehicles
{
    public sealed partial class SkatVoxels
    {
        static readonly ProfilerMarker CreatePaintMarker = new("Skat.Mesh.CreatePaint");
        static readonly ProfilerMarker CreateMarker = new("Skat.Mesh.Create");
        static readonly ProfilerMarker RebuildMarker = new("Skat.Mesh.Rebuild");
        static readonly ProfilerMarker BuildHullMarker = new("Skat.Mesh.BuildHull");
        static readonly ProfilerMarker BuildStationMarker = new("Skat.Mesh.BuildStation");
        static readonly ProfilerMarker UploadMarker = new("Skat.Mesh.Upload");
        static readonly ProfilerMarker SetDataMarker = new("Skat.Mesh.SetData");
        static readonly ProfilerMarker UpdateChipsMarker = new("Skat.Mesh.UpdateChips");

        Material finish;
        bool ownsFinish;
        Mesh hullMesh, stationMesh, chipMesh;
        bool hullDirty, stationDirty;
        // Mesh builds and chip uploads are synchronous. Only the baked faces
        // and finished Unity meshes belong to an individual craft.
        struct Face
        {
            public Vector3 p, u, v, normal, tile;
            public Vector2 uv, du, dv;
            public Color32 color;
            public byte a, b, c, d;
            public bool flip;
        }
        static Face[] faces = new Face[2048];
        static int faceCount;
        static Vector3[] vertices = new Vector3[8192], normals = new Vector3[8192], tiles = new Vector3[8192];
        static Vector2[] surfaceUVs = new Vector2[8192];
        static Color32[] colors = new Color32[8192];
        static int[] indices = new int[12288];
        // 4 bits for the faulty light group, 4 for paint + 1, 8 for corner AO.
        static readonly ushort[] mask = new ushort[Width * Length];
        static readonly int[] Extents = { Width, Height, Length };
        static readonly int[] Strides = { 1, Width, Plane };
        static readonly Vector3[] Axes = { Vector3.right, Vector3.up, Vector3.forward };
        sealed class Surface
        {
            public Face[] baked;
            public readonly int[] lengths = new int[2 * (Width + Height + Length)];
            public readonly ulong[] dirty = new ulong[3];
            public int lights = -1;

            public void Invalidate(int index)
            {
                // Both the removed face and the AO of the neighbouring planes change.
                dirty[0] |= (7UL << (index % Width)) >> 1;
                dirty[1] |= (7UL << (index / Width % Height)) >> 1;
                dirty[2] |= (7UL << (index / Plane)) >> 1;
            }
        }
        Surface hullCache, stationCache;

        int LightState(Part part) => !Works(part) ? 0 : Integrity(part) <= .8f ? 1 : 2;

        internal static Material CreatePaint()
        {
            using var sample = CreatePaintMarker.Auto();
            // The map material stays untouched. Both teams tint the same grey tiles.
            var world = WorldGeneratorInit.Inst;
            var finish = world && world.mat ? new Material(world.mat) :
                new Material(Shader.Find("Legacy/Voxel Atlas Simple Lit"));
            finish.name = "Skat paint";
            finish.SetTexture("_BaseMap", Resources.Load<Texture2D>("SkatTiles"));
            finish.SetColor("_BaseColor", Color.white);
            return finish;
        }

        void CreateMeshes()
        {
            using var sample = CreateMarker.Auto();
            // Fleet-owned paint survives individual despawns and fragment expiry.
            var fleet = GetComponentInParent<SkatFleet>();
            ownsFinish = !fleet;
            finish = fleet ? fleet.Paint : CreatePaint();
            hullMesh = NewMesh("Skat hull");
            stationMesh = NewMesh("Skat station");
            Child(hullMesh);
            Turret = Child(stationMesh);
            Turret.localPosition = Pivot;
        }

        static Mesh NewMesh(string label)
        {
            var mesh = new Mesh { name = label };
            mesh.MarkDynamic();
            return mesh;
        }

        Transform Child(Mesh mesh)
        {
            var go = new GameObject(mesh.name) { layer = gameObject.layer };
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = finish;
            return go.transform;
        }

        void OnDestroy()
        {
            Free(hullMesh);
            Free(stationMesh);
            Free(chipMesh);
            if (ownsFinish) Free(finish);
        }

        static void Free(Object resource)
        {
            if (!resource) return;
            if (Application.isPlaying) Destroy(resource);
            else DestroyImmediate(resource);
        }

        void Rebuild()
        {
            using var sample = RebuildMarker.Auto();
            if (hullDirty) BuildSurface(hullMesh, false);
            if (stationDirty) BuildSurface(stationMesh, true);
            hullDirty = stationDirty = false;
        }

        // Merge adjoining exposed faces in each slice. The rotation seam must retain
        // both faces even when the two surfaces touch in the rest pose.
        void BuildSurface(Mesh mesh, bool station)
        {
            using var sample = (station ? BuildStationMarker : BuildHullMarker).Auto();
            Vector3 origin = station ? Origin - Pivot : Origin;
            var cache = station ? stationCache : hullCache;
            int lights = Powered ? 1 : 0;
            for (int part = (int)Part.FrontLeft; part <= (int)Part.Station; part++)
                lights = lights * 3 + LightState((Part)part);
            lights = lights * 3 + LightState(Part.Power);
            int previous = 0, plane = -1;
            bool all = cache == null || cache.baked == null || cache.lights != lights;
            for (int axis = 0; axis < 3; axis++)
            {
                int u = (axis+1) % 3, v = (axis+2) % 3;
                int w = Extents[u], h = Extents[v];
                for (int sign = -1; sign <= 1; sign += 2)
                for (int slice = 0; slice < Extents[axis]; slice++)
                {
                    plane++;
                    int startFace = faceCount;
                    if (cache != null)
                    {
                        int old = previous;
                        int length = cache.lengths[plane];
                        previous += length;
                        if (!all && (cache.dirty[axis] & (1UL << slice)) == 0)
                        {
                            if (length != 0)
                            {
                                ReserveFaces(faceCount + length);
                                Array.Copy(cache.baked, old, faces, faceCount, length);
                                faceCount += length;
                            }
                            continue;
                        }
                        cache.lengths[plane] = 0;
                    }
                    int offset = slice * Strides[axis];
                    int neighbour = sign * Strides[axis];
                    bool edge = (uint)(slice + sign) >= Extents[axis];
                    bool visible = false;
                    for (int y = 0; y < h; y++)
                    {
                        int i = offset + y * Strides[v];
                        for (int x = 0; x < w; x++, i += Strides[u])
                        {
                            if (!Matches(cells[i], station) || (!edge && Matches(cells[i+neighbour], station))) continue;
                            bool cut = !edge && Matches(originalCells[i+neighbour], station);
                            Paint color = cut ? Paint.Cut : paints[i];
                            int fault = 0;
                            if (color == Paint.Glow || color == Paint.Lamp || color == Paint.Amber)
                            {
                                Part module = (int)cells[i] >= (int)Part.FrontLeft ? cells[i] : Part.Power;
                                if (!Powered || !Works(module)) color = Paint.Iron;
                                else if (LightState(module) == 1) fault = (int)module;
                            }
                            int corners = edge ? 255 : CornerMask(i + neighbour, x, y, u, v, station);
                            mask[x + y*w] = (ushort)((fault << 12) | (((int)color + 1) << 8) | corners);
                            visible = true;
                        }
                    }
                    if (!visible) continue;
                    Vector3 start = origin + Axes[axis] * ((slice + (sign > 0 ? 1 : 0)) * Unit);
                    EmitSlice(start, Axes[u] * Unit, Axes[v] * Unit, Axes[axis] * sign, sign, w, h, origin);
                    if (cache != null) cache.lengths[plane] = faceCount - startFace;
                }
            }
            if (cache != null)
            {
                if (cache.baked == null || cache.baked.Length < faceCount)
                    cache.baked = new Face[faceCount + (station ? 96 : 512)];
                Array.Copy(faces, cache.baked, faceCount);
                cache.lights = lights;
                Array.Clear(cache.dirty, 0, 3);
            }
            Upload(mesh);
        }

        int CornerMask(int outside, int x, int y, int u, int v, bool station)
        {
            // Sample in the plane just outside the face. Do not bake the rotating
            // station into the deck's AO or let samples wrap around a grid edge.
            int sx = Strides[u], sy = Strides[v];
            bool left = x > 0, right = x + 1 < Extents[u];
            bool down = y > 0, up = y + 1 < Extents[v];
            bool l = left && Matches(cells[outside-sx], station);
            bool r = right && Matches(cells[outside+sx], station);
            bool d = down && Matches(cells[outside-sy], station);
            bool t = up && Matches(cells[outside+sy], station);
            int Level(bool a, bool b, bool valid, int diagonal)
            {
                if (a && b) return 0;
                bool c = valid && Matches(cells[diagonal], station);
                return 3 - (a ? 1 : 0) - (b ? 1 : 0) - (c ? 1 : 0);
            }
            return Level(l,d,left && down,outside-sx-sy)
                | (Level(r,d,right && down,outside+sx-sy) << 2)
                | (Level(r,t,right && up,outside+sx+sy) << 4)
                | (Level(l,t,left && up,outside-sx+sy) << 6);
        }

        // X=0..15 belongs to the world atlas. X=16..19 selects a column in
        // SkatTiles. Negative X retains the HDR strength, Y the pulse amplitude.
        static Vector2 Tile(Paint paint) => paint switch
        {
            Paint.Team or Paint.Accent => new Vector2(16, 1),
            Paint.Ivory => new Vector2(17, 1),
            Paint.Iron or Paint.Slate or Paint.Steel => new Vector2(18, 1),
            Paint.Tread => new Vector2(19, 1),
            Paint.Vent => new Vector2(16, 0),
            Paint.Glow => new Vector2(-3.8f, .08f),
            Paint.Lamp => new Vector2(-2.4f, 0),
            Paint.Amber => new Vector2(-3f, 0),
            Paint.Cushion => new Vector2(19, 0),
            _ => new Vector2(18, 0)
        };

        static float Period(Paint paint) => paint switch
        {
            Paint.Vent or Paint.Lamp or Paint.Glow or Paint.Amber => 2 * Unit,
            Paint.Tread or Paint.Ivory or Paint.Cut => 4 * Unit,
            _ => 6 * Unit
        };

        void EmitSlice(Vector3 origin, Vector3 u, Vector3 v, Vector3 normal, int sign, int width, int height,
            Vector3 gridOrigin)
        {
            // Anchor the pattern to rest coordinates, including after a split.
            // Keep vents upright on both sides, regardless of quad winding.
            var up = normal.y == 0 ? Vector3.up : Vector3.forward * normal.y;
            var right = Vector3.Cross(normal, up);
            float shade = normal.y > 0 ? GenerateChunkMeshJob.ShadeTop :
                normal.y < 0 ? GenerateChunkMeshJob.ShadeBottom :
                normal.x != 0 ? GenerateChunkMeshJob.ShadeSideX : GenerateChunkMeshJob.ShadeSideZ;
            Vector2 Project(Vector3 p) => new Vector2(Vector3.Dot(p, right), Vector3.Dot(p, up));
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int pos = x + y*width;
                int key = mask[pos];
                if (key == 0) continue;
                int a = key & 3, b = (key >> 2) & 3, c = (key >> 4) & 3, d = (key >> 6) & 3;
                // Only collapse an edge if the discarded corner samples are constant.
                int w = 1, h = 1;
                if (a == b && d == c)
                    while (x+w < width && mask[pos+w] == key) w++;
                while (a == d && b == c && y+h < height)
                {
                    int n = 0;
                    while (n < w && mask[pos + h*width + n] == key) n++;
                    if (n < w) break;
                    h++;
                }
                for (int row = 0; row < h; row++)
                    for (int i = 0; i < w; i++) mask[pos + row*width + i] = 0;

                Vector3 corner = origin + x*u + y*v;
                int paintIndex = ((key >> 8) & 15) - 1;
                var paint = (Paint)paintIndex;
                Vector3 du = sign > 0 ? w*u : h*v;
                Vector3 dv = sign > 0 ? h*v : w*u;
                float scale = 1f / Period(paint);
                if (sign < 0) (b,d) = (d,b);
                Quad(corner, du, dv, normal, palette[paintIndex], paint,
                    Project(corner-gridOrigin)*scale, Project(du)*scale, Project(dv)*scale,
                    a, b, c, d, shade, key >> 12);
                x += w-1;
            }
        }

        void Quad(Vector3 p, Vector3 u, Vector3 v, Vector3 normal, Color32 color)
        {
            // Tiny chips spin in world space. Keep their pattern attached to the chip.
            Quad(p, u, v, normal, color, Paint.Cut, Vector2.zero, Vector2.right * .25f, Vector2.up * .25f);
        }

        void Quad(Vector3 p, Vector3 u, Vector3 v, Vector3 normal, Color32 color,
            Paint paint, Vector2 uv, Vector2 du, Vector2 dv,
            int a = 3, int b = 3, int c = 3, int d = 3, float shade = 1f, int fault = 0)
        {
            ReserveFaces(faceCount + 1);
            var tile = Tile(paint);
            faces[faceCount++] = new Face
            {
                p = p, u = u, v = v, normal = normal, color = color, tile = new Vector3(tile.x, tile.y, fault),
                uv = uv, du = du, dv = dv, flip = a + c < b + d,
                a = GenerateChunkMeshJob.ShadeCorner(a, shade), b = GenerateChunkMeshJob.ShadeCorner(b, shade),
                c = GenerateChunkMeshJob.ShadeCorner(c, shade), d = GenerateChunkMeshJob.ShadeCorner(d, shade)
            };
        }

        static void ReserveFaces(int count)
        {
            if (faces.Length < count) Array.Resize(ref faces, Mathf.NextPowerOfTwo(count));
        }

        static void Upload(Mesh mesh)
        {
            using var sample = UploadMarker.Auto();
            int size = faceCount * 4;
            if (size > vertices.Length)
            {
                int capacity = faces.Length * 4;
                vertices = new Vector3[capacity];
                normals = new Vector3[capacity];
                tiles = new Vector3[capacity];
                surfaceUVs = new Vector2[capacity];
                colors = new Color32[capacity];
                indices = new int[faces.Length * 6];
            }
            for (int i = 0; i < faceCount; i++)
            {
                ref Face f = ref faces[i];
                int n = i * 4, j = i * 6;
                vertices[n] = f.p;
                vertices[n+1] = f.p + f.u;
                vertices[n+2] = f.p + f.u + f.v;
                vertices[n+3] = f.p + f.v;
                surfaceUVs[n] = f.uv;
                surfaceUVs[n+1] = f.uv + f.du;
                surfaceUVs[n+2] = f.uv + f.du + f.dv;
                surfaceUVs[n+3] = f.uv + f.dv;
                var tint = f.color;
                tint.a = f.a; colors[n] = tint;
                tint.a = f.b; colors[n+1] = tint;
                tint.a = f.c; colors[n+2] = tint;
                tint.a = f.d; colors[n+3] = tint;
                normals[n] = normals[n+1] = normals[n+2] = normals[n+3] = f.normal;
                tiles[n] = tiles[n+1] = tiles[n+2] = tiles[n+3] = f.tile;
                indices[j] = n;
                indices[j+1] = n+1;
                indices[j+2] = f.flip ? n+3 : n+2;
                indices[j+3] = f.flip ? n+1 : n;
                indices[j+4] = n+2;
                indices[j+5] = n+3;
            }
            using var setData = SetDataMarker.Auto();
            mesh.Clear();
            if (size > 65535 && mesh.indexFormat != IndexFormat.UInt32) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices, 0, size);
            mesh.SetNormals(normals, 0, size);
            mesh.SetColors(colors, 0, size);
            mesh.SetUVs(0, surfaceUVs, 0, size);
            mesh.SetUVs(3, tiles, 0, size);
            mesh.SetTriangles(indices, 0, faceCount * 6, 0);
            faceCount = 0;
        }

        // Small fragments share one mesh and a bounded ring buffer. Their trajectories
        // remain in world space while the vehicle drives away.
        struct Fragment
        {
            public Vector3 origin, velocity;
            public Color32 color;
            public float birth;
        }

        readonly Fragment[] fragments = new Fragment[24];
        int cursor, fragmentsLeft;
        bool flying;

        void Chip(int index)
        {
            if (fragmentsLeft == 0) return;
            fragmentsLeft--;
            if (!chipMesh)
            {
                chipMesh = NewMesh("Skat chips");
                Child(chipMesh).GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
            }
            Vector3 p = Origin + (new Vector3(index % Width, index / Width % Height, index / Plane) + Vector3.one * .5f) * Unit;
            float angle = index * 2.4f;
            fragments[cursor] = new Fragment
            {
                origin = cells[index] == Part.Station ? Turret.TransformPoint(p - Pivot) : transform.TransformPoint(p),
                velocity = new Vector3(Mathf.Cos(angle), 1 + index % 4 * .4f, Mathf.Sin(angle)) * 2f,
                color = palette[(int)paints[index]],
                birth = Time.time
            };
            cursor = (cursor+1) % fragments.Length;
            flying = true;
        }

        void LateUpdate()
        {
            AnimateStation();
            // Gameplay sees cuts immediately. A burst of hits needs only one visual
            // update per affected mesh, just before the frame is rendered.
            if (hullDirty || stationDirty) Rebuild();
            if (smoking != 0) VentDamage();
            if (!flying) return;
            using var sample = UpdateChipsMarker.Auto();
            flying = false;
            float now = Time.time;
            var gravity = Physics.gravity;
            var local = transform.worldToLocalMatrix;
            for (int i = 0; i < fragments.Length; i++)
            {
                Fragment f = fragments[i];
                float age = now - f.birth;
                if (age >= .65f || f.color.a == 0) continue;
                flying = true;
                Vector3 center = local.MultiplyPoint3x4(f.origin + f.velocity * age + gravity * (.5f * age * age));
                float size = Unit * (1 - age / .65f);
                Quaternion spin = Quaternion.Euler(370*age, i*25, 240*age);
                Vector3 x = spin * Vector3.right, y = spin * Vector3.up, z = spin * Vector3.forward;
                Vector3 p = center - (x+y+z) * (size * .5f);
                Quad(p, z*size, y*size, -x, f.color);
                Quad(p, x*size, z*size, -y, f.color);
                Quad(p, y*size, x*size, -z, f.color);
                Quad(p+x*size, y*size, z*size, x, f.color);
                Quad(p+y*size, z*size, x*size, y, f.color);
                Quad(p+z*size, x*size, y*size, z, f.color);
            }
            Upload(chipMesh);
        }
    }
}
