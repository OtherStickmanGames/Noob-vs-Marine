using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

// Independent of the quality-dependent spark and smoke budget.
internal sealed class BlockFragments
{
    struct Fragment
    {
        public Vector3 position, velocity, spinAxis;
        public Vector3 proportions;
        public float gravity, drag, spinRate, angle, simulated;
        public bool landed;
        public int floor;
        public Vector3 faceNormal, faceU;
        public Vector2 quadrant;
        public bool flipV;
        public Vector2 tile;
        public float radius, birth, lifetime;
    }

    NativeList<Fragment> active = new(256, Allocator.Persistent);
    readonly System.Random random = new System.Random(1741);
    readonly Mesh mesh = new Mesh { name = "Block fragments" };
    readonly List<Vector3> vertices = new List<Vector3>(3072);
    readonly List<Vector3> normals = new List<Vector3>(3072);
    readonly List<Vector2> uvs = new List<Vector2>(3072);
    readonly List<Vector2> tiles = new List<Vector2>(3072);
    readonly List<int> indices = new List<int>(4608);
    public int Count => active.Length;

    public BlockFragments() => mesh.MarkDynamic();
    public void Dispose()
    {
        if (active.IsCreated) active.Dispose();
        Object.Destroy(mesh);
    }

    float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());

    static Vector2 Tile(byte block, Vector3 localNormal)
    {
        var uv = BlockUVS.GetBlock(block);
        return localNormal.y > .5f ? new Vector2(uv.TextureX, uv.TextureY)
            : localNormal.y < -.5f ? new Vector2(uv.TextureXBottom, uv.TextureYBottom)
            : new Vector2(uv.TextureXSide, uv.TextureYSide);
    }

    // Loose splinters tumble out of the cut. At ground contact they skip across the surface.
    public void EmitRubble(Vector3 point, Vector3 normal, byte block, BlockImpactSettings.Surface surface,
        int count, float scale, bool landing)
    {
        if (count <= 0) return;
        Vector2 tile = Tile(block, normal);
        Quaternion plane = Quaternion.FromToRotation(Vector3.forward, normal);
        float phase = Range(0, 2 * Mathf.PI);
        float speed = Mathf.Sqrt(surface.speed) * (.95f + .85f * scale);
        float now = Time.time;
        for (int i = 0; i < count; i++)
        {
            float angle = phase + i * 2.399963f + Range(-.24f, .24f);
            Vector3 radial = plane * new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
            float size = (i + Range(0, 1)) / count;
            float radius = surface.radius * Mathf.Lerp(.33f, .93f, size) * (.75f + .5f * scale);
            float lift = landing ? Range(.24f, .57f) : Range(.35f, 1.2f);
            active.Add(new Fragment
            {
                tile = tile, radius = radius, proportions = surface.proportions,
                position = point + radial * Range(.06f, .36f) + normal * radius,
                velocity = (radial + normal * lift).normalized * (speed * Mathf.Lerp(1.25f, .68f, size)),
                gravity = surface.gravity * .7f, drag = surface.drag,
                spinAxis = (Vector3.Cross(radial, normal) + normal * Range(-.5f, .5f)).normalized,
                spinRate = surface.spin * Mathf.Lerp(860, 290, size), angle = Range(0, 360),
                birth = now, lifetime = surface.lifetime * Range(.8f, 1.35f)
            });
        }
    }

    public Vector3 Emit(Vector3 point, Vector3 normal, Vector3 incoming, byte block,
        BlockImpactSettings.Surface surface, int count, Transform looseBlock = null, bool blast = false)
    {
        Vector3 reflected = Vector3.Reflect(incoming.normalized, normal);
        Vector3 axis = blast ? normal : Vector3.Slerp(normal, reflected, .65f);
        if (count <= 0) return axis;
        // Loose cubes rotate independently of the voxel grid. Choose the tile in local space.
        Quaternion rotation = looseBlock ? looseBlock.rotation : Quaternion.identity;
        Vector3 localNormal = Quaternion.Inverse(rotation) * normal;
        Vector2 tile = Tile(block, localNormal);

        Quaternion tilt = Quaternion.FromToRotation(normal, axis);
        // Same U and V directions as GenerateChunkMeshJob, including the underside.
        Vector3 u = rotation * (Mathf.Abs(localNormal.x) > .5f ? Vector3.forward : Vector3.left);
        Vector3 v = rotation * (Mathf.Abs(localNormal.y) > .5f ? Vector3.forward : Vector3.up);
        bool flipV = Vector3.Dot(Vector3.Cross(normal, u), v) < 0;
        float phase = Range(0, 2 * Mathf.PI);
        if (blast)
        {
            u = Vector3.Cross(normal, Mathf.Abs(normal.y) > .9f ? Vector3.right : Vector3.up).normalized;
            v = Vector3.Cross(normal, u);
        }
        // Bias edge hits back onto the removed face. Leave room for the largest chip.
        Vector3 center = blast ? point : looseBlock
            ? looseBlock.position + normal * .5f
            : Vector3Int.FloorToInt(point - normal * .5f) + Vector3.one * .5f + normal * .5f;
        Vector3 source = Vector3.Lerp(center, point, .32f);
        int chips = !blast && surface.splitFace && count >= 4 && block != 36 ? count - 4 : count;
        int core = chips > 0 ? random.Next(chips) : -1;
        int firstCorner = random.Next(4);
        float now = Time.time;
        Vector3 strike = Vector3.ProjectOnPlane(point - center, normal);
        for (int i = 0; i < count; i++)
        {
            // One random size per band guarantees both fine chips and large chunks.
            float size = (i + Range(0, 1)) / count;
            bool splitsFace = i >= chips;
            int corner = (firstCorner + i) % 4;
            Vector2 quadrant = new Vector2(corner % 2, corner / 2);
            Vector3 diagonal = u * (quadrant.x - .5f) + v * (quadrant.y - .5f);
            float angle = phase + i * 2.399963f + Range(-.18f, .18f);
            float cos = i == core ? Range(.95f, .99f) : Range(.7071068f, .88f);
            Vector3 tangent = u * Mathf.Cos(angle) + v * Mathf.Sin(angle);
            if (splitsFace)
            {
                // Crack away from the strike, not along four fixed diagonals.
                Vector3 away = diagonal * .5f - strike + tangent * .14f;
                tangent = Quaternion.AngleAxis(Range(-32, 32), normal) *
                    (away.sqrMagnitude > .001f ? away.normalized : tangent);
                if (!looseBlock && diagonal.y > 0)
                {
                    // A hit above the two upper centres would send both pieces down
                    // into the crater. Break them over the lip on opposite sides.
                    float edge = Mathf.InverseLerp(.05f, .35f, strike.y);
                    Vector3 side = u * Mathf.Sign(quadrant.x - .5f);
                    Vector3 lift = Vector3.Slerp(side, Vector3.up, Range(.59f, .81f));
                    tangent = Vector3.Slerp(tangent, lift, Mathf.Lerp(.43f, 1, edge));
                    cos = Range(.7071068f, .76f);
                }
            }
            float sin = Mathf.Sqrt(1 - cos * cos);
            Vector3 radial = tilt * tangent;
            Vector3 direction = radial * sin + axis * cos;
            if (!looseBlock && splitsFace && diagonal.y > 0 && strike.y > .2f && axis.y < 0)
                direction = Quaternion.FromToRotation(normal, Vector3.ProjectOnPlane(axis, Vector3.up).normalized)
                    * (tangent * sin + normal * cos);
            // Fold the clipped edge of a grazing cone out of the wall.
            float outward = Vector3.Dot(normal, direction);
            if (outward < .08f)
                direction = (direction + normal * (2 * (.08f - outward))).normalized;

            float radius = surface.radius * Mathf.Lerp(.33f, 1, size) * (block == 36 ? .53f : 1);
            Vector3 offset = i == core ? Vector3.zero : Vector3.ProjectOnPlane(radial, normal) * .19f;
            Vector3 origin = splitsFace ? center + diagonal * .5f : source + offset + normal * radius;
            float speed = surface.speed * Mathf.Lerp(1.2f, .82f, size) * Range(.94f, 1.08f);
            float life = surface.lifetime * Range(.74f, .89f) * (1 + .7f * Mathf.Max(0, direction.y));
            Vector3 torque = Vector3.Cross(direction, normal) + new Vector3(Range(-.4f, .4f),
                Range(-.4f, .4f), Range(-.4f, .4f));
            active.Add(new Fragment
            {
                position = origin,
                faceNormal = splitsFace ? normal : Vector3.zero,
                faceU = u,
                quadrant = quadrant,
                flipV = flipV,
                velocity = direction * speed, proportions = surface.proportions,
                gravity = surface.gravity, drag = surface.drag * Mathf.Lerp(1.2f, .8f, size),
                spinAxis = torque.normalized, spinRate = surface.spin * Mathf.Lerp(1150f, 340f, size) * Range(.7f, 1.28f),
                angle = splitsFace ? 0 : Range(0, 360),
                tile = tile, radius = radius, birth = now, lifetime = life
            });
        }
        return axis;
    }

    // Sample only existing terrain as a chip crosses a voxel top. No physics bodies,
    // collider rebuilds or chunk creation. World voxel X is offset by one in storage.
    static bool HasFloor(WorldGeneratorInit world, Vector3 p, int top)
    {
        if (!world) return false;
        Vector3 cell = new Vector3(Mathf.Floor(p.x) + 1, top - 1, Mathf.Floor(p.z));
        var chunk = world.GetChunck(cell);
        if (!chunk) return false;
        Vector3 local = cell - chunk.pos;
        return chunk.GetBlock((int)local.x, (int)local.y, (int)local.z) != 0;
    }

    [BurstCompile]
    struct Flight : IJobParallelFor
    {
        public float now;
        public NativeArray<Fragment> items;
        public void Execute(int index)
        {
            var f = items[index];
            float age = now - f.birth;
            if (age < f.lifetime) f.floor = Advance(ref f, age);
            items[index] = f;
        }
    }

    // Stop at the first possible crossing. Only the sparse voxel lookup needs
    // the managed world. Resume any remaining substeps after resolving it.
    static int Advance(ref Fragment f, float age)
    {
        // Bound the distance between floor checks even on slow frames.
        float gravity = f.gravity;
        while (f.simulated < age)
        {
            bool ballistic = !f.landed;
            float step = ballistic && f.simulated < .1f ? 1f / 120f : 1f / 60f;
            float nextTime = Mathf.Min(age, f.simulated + step);
            float dt = nextTime - f.simulated;
            Vector3 next;
            if (ballistic)
            {
                // Split gravity around the exact quadratic-drag step. Air resistance
                // eases continuously as the fragment loses speed.
                f.velocity.y -= .5f * gravity * dt;
                float loss = f.drag * f.velocity.magnitude * dt;
                float travel = loss > .001f ? Mathf.Log(1 + loss) / loss : 1 - .5f * loss;
                next = f.position + f.velocity * (dt * travel);
                f.velocity /= 1 + loss;
                f.velocity.y -= .5f * gravity * dt;
            }
            else
            {
                float travelTime = (1 - Mathf.Exp(-f.drag * dt)) / f.drag;
                next = f.position + f.velocity * travelTime;
                next.y -= gravity * (dt - travelTime) / f.drag;
                f.velocity -= (f.velocity * f.drag + Vector3.up * gravity) * travelTime;
            }
            f.angle += f.spinRate * dt;
            int top = Mathf.FloorToInt(f.position.y - f.radius + .0001f);
            bool crossing = next.y < f.position.y && next.y - f.radius < top;
            f.position = next;
            f.simulated = nextTime;
            if (crossing) return top;
        }
        return int.MinValue;
    }

    static void ResolveFloor(ref Fragment f, float age, WorldGeneratorInit world)
    {
        while (f.floor != int.MinValue)
        {
            if (HasFloor(world, f.position, f.floor))
            {
                f.position.y = f.floor + f.radius;
                if (!f.landed)
                {
                    // One low skip, then lose the remaining energy sliding on the surface.
                    f.landed = true;
                    f.drag = 7f;
                    f.velocity *= .46f;
                    f.velocity.y = Mathf.Min(1.9f, -f.velocity.y * .48f);
                    f.spinRate *= -.36f;
                    f.lifetime = Mathf.Min(f.lifetime, Mathf.Max(f.simulated + .18f, .4f));
                }
                else
                {
                    f.velocity.y = 0;
                    f.drag = 22;
                    f.spinRate = 0;
                }
            }
            f.floor = Advance(ref f, age);
        }
    }

    public void Draw(Camera camera, Vector3 eye, Vector3 forward)
    {
        if (active.Length == 0) return;
        float now = Time.time;
        var flight = new Flight { now = now, items = active.AsArray() };
        JobHandle handle = default;
        if (active.Length >= 64) handle = flight.Schedule(active.Length, 32);
        else flight.Run(active.Length);
        vertices.Clear();
        normals.Clear();
        uvs.Clear();
        tiles.Clear();
        indices.Clear();
        var world = WorldGeneratorInit.Inst;
        handle.Complete();
        for (int i = active.Length - 1; i >= 0; i--)
        {
            Fragment f = active[i];
            float age = now - f.birth;
            if (age >= f.lifetime)
            {
                active.RemoveAtSwapBack(i);
                continue;
            }
            if (f.floor != int.MinValue)
            {
                ResolveFloor(ref f, age, world);
                active[i] = f;
            }
            Vector3 p = f.position;
            Vector3 toEye = eye - p;
            if (Vector3.Dot(toEye, forward) >= 0) continue;
            float scale = Mathf.SmoothStep(0, 1, (f.lifetime - age) / .065f);
            if (f.landed) p.y -= f.radius * (1 - scale);
            float r = f.radius * scale;
            bool splitsFace = f.faceNormal != Vector3.zero;
            Quaternion rotation = Quaternion.AngleAxis(f.angle, f.spinAxis);
            Vector3 x, y, z;
            Vector3 proportions = f.proportions;
            Vector2 uvStart = Vector2.zero, uvEnd = Vector2.one;
            if (splitsFace)
            {
                // The four pieces start as the actual struck face, then shed their
                // outer material into the dust as they break free of the voxel.
                float shell = 1 - Mathf.SmoothStep(0, 1, age / .07f);
                r = Mathf.Lerp(r, .244f, shell);
                proportions = Vector3.Lerp(proportions, Vector3.one, shell);
                p -= f.faceNormal * (.22f * shell);
                toEye = eye - p;
                x = rotation * f.faceU;
                z = rotation * f.faceNormal;
                y = Vector3.Cross(z, x);
                uvStart = f.quadrant * (.5f * shell);
                uvEnd = uvStart + Vector2.one * (1 - .5f * shell);
                if (f.flipV)
                    (uvStart.y, uvEnd.y) = (uvEnd.y, uvStart.y);
            }
            else
            {
                x = rotation * Vector3.right;
                y = rotation * Vector3.up;
                z = rotation * Vector3.forward;
            }
            Vector3 dx = x * (r * proportions.x);
            Vector3 dy = y * (r * proportions.y);
            Vector3 dz = z * (r * proportions.z);
            Face(p, toEye, x, dx, dy, dz, f.tile, Vector2.zero, Vector2.one);
            Face(p, toEye, y, dy, dz, dx, f.tile, Vector2.zero, Vector2.one);
            Face(p, toEye, z, dz, dx, dy, f.tile, uvStart, uvEnd);
        }

        // Use the terrain's opaque pass, lighting and atlas sampling, including at a distance.
        if (vertices.Count == 0 || !world || !world.mat) return;
        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetUVs(3, tiles);
        mesh.SetTriangles(indices, 0);
        var render = new RenderParams(world.mat) { camera = camera, receiveShadows = true, worldBounds = mesh.bounds };
        Graphics.RenderMesh(render, mesh, 0, Matrix4x4.identity);
    }

    // Only the facing side of each pair is visible. Flip winding with the normal.
    void Face(Vector3 p, Vector3 toEye, Vector3 normal, Vector3 offset, Vector3 u, Vector3 v, Vector2 tile,
        Vector2 lo, Vector2 hi)
    {
        float sign = Mathf.Sign(Vector3.Dot(normal, toEye));
        normal *= sign;
        p += offset * sign;
        u *= sign;
        int n = vertices.Count;
        vertices.Add(p - u - v);
        vertices.Add(p + u - v);
        vertices.Add(p + u + v);
        vertices.Add(p - u + v);
        uvs.Add(lo);
        uvs.Add(new Vector2(hi.x, lo.y));
        uvs.Add(hi);
        uvs.Add(new Vector2(lo.x, hi.y));
        for (int j = 0; j < 4; j++)
        {
            normals.Add(normal);
            tiles.Add(tile);
        }
        indices.Add(n); indices.Add(n + 1); indices.Add(n + 2);
        indices.Add(n); indices.Add(n + 2); indices.Add(n + 3);
    }
}
