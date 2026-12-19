using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// A single dynamic batch for all shots. The third UV selects the shader shape.
internal sealed class ShotMesh
{
    readonly Mesh mesh = new Mesh { name = "Shot feedback" };
    readonly Material material;
    readonly MeshRenderer renderer;
    readonly List<Vector3> points = new List<Vector3>(8192);
    readonly List<Vector4> uv = new List<Vector4>(8192);
    readonly List<Color32> colors = new List<Color32>(8192);
    readonly List<int> indices = new List<int>(12288);
    Vector3 right, up, eye, forward;
    float viewUnit;
    float pixelScale;

    public ShotMesh(Transform owner)
    {
        // Positions are world coordinates. Keep the batch at the scene origin.
        var go = new GameObject("Shot feedback batch", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(owner, true);
        renderer = go.GetComponent<MeshRenderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        renderer.allowOcclusionWhenDynamic = false;
        renderer.enabled = false;
        mesh.MarkDynamic();
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        material = new Material(Resources.Load<Shader>("LegacyShotFX"));
        material.SetTexture("_Density", Resources.Load<Texture2D>("TrailDensity"));
        material.SetTexture("_Volume", Resources.Load<Texture2D>("TrailVolume"));
        renderer.sharedMaterial = material;
    }

    public void Begin(Camera camera)
    {
        puffBudget = 192;
        var t = camera.transform;
        eye = t.position;
        right = t.right;
        up = t.up;
        forward = t.forward;
        pixelScale = 2 * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f) / Mathf.Max(1, camera.pixelHeight);
        viewUnit = pixelScale * camera.pixelHeight / 900f;
        points.Clear();
        colors.Clear();
        indices.Clear();
        uv.Clear();
    }

    public void Draw()
    {
        if (points.Count == 0)
        {
            if (renderer.enabled) renderer.enabled = false;
            return;
        }
        mesh.Clear();
        mesh.SetVertices(points);
        mesh.SetColors(colors);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(indices, 0);
        if (!renderer.enabled) renderer.enabled = true;
    }

    public void Dispose()
    {
        if (renderer) Object.Destroy(renderer.gameObject);
        Object.Destroy(mesh);
        Object.Destroy(material);
    }

    public void Ribbon(Vector3 start, Vector3 end, float width, Color color, bool ember = false, bool mine = false)
    {
        if (ember && mine && ShoulderWeight(end - start) > .5f)
        {
            float z0 = Vector3.Dot(start - eye, forward);
            float z1 = Vector3.Dot(end - eye, forward);
            if (z0 > .3f && z1 > .3f)
            {
                Vector3 projected = (end - eye) / z1 - (start - eye) / z0;
                Vector3 normal = Vector3.Cross(forward, projected).normalized;
                float size = Mathf.Min(8f * viewUnit, projected.magnitude * .32f);
                Vector3 a = normal * (size * z0);
                Vector3 b = normal * (size * z1);
                // Encode endpoint depths for screen-linear shading without disabling depth testing.
                Quad(start-a, start+a, end+b, end-b, color, -2, new Vector2(0,-1), Vector2.one,
                    startDepth: z0, endDepth: z1);
                return;
            }
        }
        var side = Vector3.Cross(end - start, eye - end).normalized;
        float minWidth = Mathf.Min(.32f, (eye - end).magnitude * pixelScale * 2);
        side *= Mathf.Max(width, minWidth);
        Quad(start - side * .08f, start + side * .08f, end + side, end - side,
            color, ember ? -1 : 0, new Vector2(0, -1), Vector2.one);
    }

    float ShoulderWeight(Vector3 span) =>
        Mathf.InverseLerp(.86f, .975f, Vector3.Dot(span.normalized, forward));

    // Keep the leading point distinct from the fading ribbon at shoulder-camera distances.
    public void MarineHead(Vector3 origin, Vector3 p)
    {
        float depth = Vector3.Dot(p - eye, forward);
        if (depth < .3f) return;
        Vector3 span = p - origin;
        Vector3 tangent = span - (p - eye) * (Vector3.Dot(span, forward) / depth);
        tangent = tangent.sqrMagnitude > .000001f ? tangent.normalized : right;
        float radius = Mathf.Clamp(.16f / (depth * viewUnit), 12f, 16f) * depth * viewUnit;
        float fade = 1 - Mathf.SmoothStep(0, 1, (depth - 55f) / 40f);
        if (fade <= 0) return;
        Face(p, tangent * (radius * 1.48f), Vector3.Cross(forward, tangent) * radius,
            new Color(1f, .29f, .025f, fade), 10, -Vector2.one, Vector2.one);
    }

    public void ShoulderFlash(Vector3 origin, Vector3 axis, float seed, float age)
    {
        Vector3 p = origin + axis * .23f;
        float depth = Vector3.Dot(p - eye, forward);
        if (depth < .3f) return;
        Vector3 sight = (p - eye) / depth;
        Vector3 tangent = axis - sight * Vector3.Dot(axis, forward);
        float projected = tangent.magnitude;
        tangent = projected > .001f ? tangent / projected : right;
        Vector3 normal = Vector3.Cross(forward, tangent);
        // Limit the halo in screen space so the centre of the reticle stays clear.
        float radius = Mathf.Min(.79f, depth * viewUnit * 115f);
        float energy = 1 - Mathf.SmoothStep(0, 1, (age - .18f) / .82f);
        float size = radius * (.72f + .33f * Mathf.SmoothStep(0, 1, age * 2.4f));
        float reach = Mathf.Clamp01(projected * 5);
        Vector3 center = p + tangent * (size * reach * (.17f + .21f * age));
        Color flash = new Color(age, reach, seed, energy);
        Face(center, tangent * size * 1.12f, normal * size, flash, 9, -Vector2.one, Vector2.one);
        Glow(p, radius * 1.36f, new Color(1f,.38f,.075f,energy * .35f));
    }

    // At a grazing view, evenly spaced world particles pile up behind the reticle.
    // Fix their positions to a reciprocal-depth grid so they stay put as the tip moves.
    void ShoulderSmoke(Vector3 origin, Vector3 axis, float distance, float fullLength,
        float headAge, float seed, float weight, int quality)
    {
        const int samples = 22;
        int stride = quality == 1 ? 2 : 1;
        for (int i = 1; i < samples && puffBudget > 0; i += stride)
        {
            float noise = Mathf.Repeat(seed + i * .618034f, 1);
            float u = (i + .32f * (noise - .5f)) / samples;
            float along = 6f * u / (1 - u);
            if (along >= distance) break;
            float age = headAge + (distance - along) / fullLength;
            if (age >= 1) continue;
            Vector3 p = origin + axis * along;
            float depth = Vector3.Dot(p - eye, forward);
            if (depth < .5f) continue;
            float unit = depth * viewUnit;
            float swirl = Mathf.Repeat(seed * 3.1f + i * .41421f, 1) - .5f;
            float spread = Mathf.SmoothStep(0, 1, age);
            // Leave a broken curl close to the player. The far end dissipates first.
            float curl = Mathf.Sin(u * 13f + seed * 6.28f + age * 2.3f);
            float near = 1 - Mathf.SmoothStep(0, 1, (u - .36f) / .52f);
            float radius = Mathf.Min(.38f, unit * (4 + near * 6 + spread * 10) * (.74f + noise * .54f));
            float fade = Mathf.SmoothStep(0, 1, along / 1.6f) * Mathf.Clamp01((distance - along) * .8f);
            float alpha = weight * fade * (.08f + .41f * near) * (.73f + .27f * curl);
            alpha *= Mathf.SmoothStep(0, 1, age * 5) * (1 - Mathf.SmoothStep(0, 1, (age - .43f) / .57f));
            p += up * (unit * (spread * 16 + curl * (1 + 5 * spread) + swirl * 3));
            p += right * (unit * ((noise - .5f) * (2 + spread * 8) + spread * 6 * curl));
            Vector3 x = (right + up * swirl * (1 + spread)).normalized;
            Vector3 y = Vector3.Cross(forward,x);
            Color c = new Color(1,1,Mathf.Repeat(noise * 4.73f,1),alpha);
            Face(p, x * (radius * (stride == 1 ? 1.3f : 1.8f)), y * radius, c, 7,
                -Vector2.one, Vector2.one, age);
            puffBudget--;
        }
    }

    public void Smoke(Vector3 origin, Vector3 span, float fullLength, float headAge, Color color,
        float seed, int quality, bool local)
    {
        float distance = span.magnitude;
        float visible = Mathf.Min(distance, fullLength * (1 - headAge));
        if (visible < .01f) return;
        Vector3 end = origin + span;
        Vector3 start = end - span * (visible / distance);
        float tailAge = Mathf.Min(1, headAge + visible / fullLength);
        Vector3 axis = span / distance;
        if (local)
        {
            float weight = ShoulderWeight(span);
            if (weight > 0) ShoulderSmoke(origin, axis, distance, fullLength, headAge, seed, weight, quality);
            if (weight >= 1) return;
            color.a *= 1 - weight;
        }
        float nearest = Mathf.Clamp(Vector3.Dot(eye - start, axis), 0, visible);
        float nearDistance = (start + axis * nearest - eye).magnitude;
        float radius = Mathf.Clamp(nearDistance * pixelScale * 7f, .46f, .9f);
        Vector3 side = Vector3.Cross(axis, eye - end).normalized * radius;
        if (Vector3.Dot(side, up) < 0) side = -side;
        start.y += .28f * tailAge * tailAge;
        end.y += .28f * headAge * headAge;
        // The side view spans the full texture. Compress its frequency when looking
        // along the path so dozens of metres don't alias into stripes near the reticle.
        float projection = Vector3.Cross(axis, (origin - eye).normalized).magnitude;
        color.r = Mathf.Max(.045f, projection);
        color.b = seed;
        Quad(start - side, start + side, end + side, end - side, color, 5,
            new Vector2(distance - visible, -1), new Vector2(distance, 1), tailAge, headAge, visible);

        // Anchor the puffs to travelled distance. Variable frame times cannot move or duplicate them.
        int reserve = local ? 0 : 64;
        if ((!local && quality < 2) || nearDistance >= 42 || puffBudget <= reserve) return;
        float density = Mathf.Clamp01((42 - nearDistance) / 18);
        const float spacing = .54f;
        float interval = quality == 3 || (local && quality == 2) ? spacing : spacing * 2;
        float offset = .65f + seed * .65f;
        int first = Mathf.Max(0, Mathf.CeilToInt((distance - visible - offset) / interval));
        Vector3 tangent = Vector3.ProjectOnPlane(axis, forward);
        float across = tangent.magnitude;
        tangent = across < .02f ? right : tangent / across;
        if (Vector3.Dot(tangent, right) < 0) tangent = -tangent;
        Vector3 normal = Vector3.Cross(forward, tangent);
        for (int i = first; puffBudget > reserve; i++)
        {
            float station = i * interval / spacing;
            float noise = Mathf.Repeat(seed + station * .618034f, 1);
            float along = offset + (i + (noise - .5f) * .38f) * interval;
            if (along >= distance) break;
            float age = headAge + (distance - along) / fullLength;
            float fade = Mathf.Clamp01((distance - along) * 1.5f) * Mathf.Clamp01((1 - age) * 3);
            if (fade <= .02f) continue;
            Vector3 pos = origin + axis * along;
            float depth = Vector3.Dot(pos - eye, forward);
            if (depth < .7f || depth > 60) continue;
            // Use the same subset of positions when quality changes.
            float swirl = Mathf.Repeat(seed * 13 + station * .3721f, 1) - .5f;
            pos += Vector3.up * (.28f * age * age + swirl * (.045f + .34f * age));
            pos += side * ((noise - .5f) * (.075f + .64f * age));
            float size = (.14f + .46f * age) * (.91f + .34f * noise);
            Color puff = color;
            puff.b = Mathf.Repeat(noise * 5.73f, 1);
            puff.a *= fade * density * Mathf.Lerp(.17f, .48f, projection) * Mathf.Clamp01((60-depth)/15);
            float spin = swirl * (.29f + age * .8f);
            Vector3 x = (tangent + normal * spin).normalized;
            Vector3 y = Vector3.Cross(forward, x);
            float stretch = size + across * (.33f + .18f * noise);
            Face(pos, x * stretch, y * size, puff, 7, -Vector2.one, Vector2.one, age);
            puffBudget--;
        }
    }

    // Follow the vehicle while the pulse fades. The ring uses the same additive
    // quads as the existing glow, without spawning separate renderers or lights.
    public void StationPulse(Transform station, Vector3 axis, Color tint, float t, bool detailed)
    {
        var source = station.position + station.up * .8f;
        if (Vector3.Dot(source - eye, forward) < .2f) return;
        float fade = 1f - t;
        float head = 1f - fade * fade;
        var warm = Color.Lerp(tint, Color.white, .25f);
        warm.a = fade * fade;
        Glow(source, .8f + .45f * head, warm);
        Glow(station.TransformPoint(0, .44f, .53f), .39f, warm);
        if (!detailed) return;

        var across = Vector3.Cross(station.up, axis).normalized;
        var upright = Vector3.Cross(axis, across);
        var middle = source + axis * (.18f + head * .83f);
        float radius = .17f + .48f * head;
        tint.a = fade * .9f;
        const int segments = 12;
        for (int i = 0; i < segments; i++)
        {
            float angle = (i + .5f) * (Mathf.PI * 2f / segments);
            float co = Mathf.Cos(angle), si = Mathf.Sin(angle);
            var radial = co * across + si * upright;
            var tangent = co * upright - si * across;
            Face(middle + radial * radius, tangent * (.4f * radius), radial * (.08f * fade),
                tint, 1, -Vector2.one, Vector2.one);
        }
    }

    public void Glow(Vector3 p, float radius, Color color, bool dust = false)
    {
        Face(p, right * radius, up * radius, color, dust ? 2 : 1, -Vector2.one, Vector2.one);
    }

    public void RubbleDust(Vector3 p, float radius, float seed, float age, Color tint)
    {
        float roll = seed * 6.28f + age * (seed - .5f);
        Vector3 x = right * Mathf.Cos(roll) + up * Mathf.Sin(roll);
        Vector3 y = Vector3.Cross(forward, x);
        x *= radius;
        y *= radius;
        Quad(p-x-y, p-x+y, p+x+y, p+x-y, tint, 11, -Vector2.one, Vector2.one,
            age, age, startDepth: seed, endDepth: seed);
    }

    public void Chip(Vector3 p, float radius, Quaternion rotation, Color color)
    {
        Vector3 x = rotation * Vector3.right * radius;
        Vector3 y = rotation * Vector3.up * radius;
        Vector3 z = rotation * Vector3.forward * radius;
        Vector3 view = eye - p;
        // Only the three faces towards the camera are visible.
        Face(p + x * Mathf.Sign(Vector3.Dot(view,x)), y, z, color * new Color(.67f,.67f,.67f,1), 3, default, default);
        Face(p + y * Mathf.Sign(Vector3.Dot(view,y)), z, x, color, 3, default, default);
        Face(p + z * Mathf.Sign(Vector3.Dot(view,z)), x, y, color * new Color(.44f,.44f,.44f,1), 3, default, default);
    }

    int puffBudget;

    void Face(Vector3 p, Vector3 x, Vector3 y, Color c, int mode, Vector2 lo, Vector2 hi, float age = 0)
    {
        Quad(p-x-y, p-x+y, p+x+y, p+x-y, c, mode, lo, hi, age, age);
    }

    void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 tint, int mode, Vector2 lo, Vector2 hi,
        float tailAge = 0, float headAge = 0, float smokeLength = 0, float startDepth = 0, float endDepth = 0)
    {
        int n = points.Count;
        points.Add(a); points.Add(b); points.Add(c); points.Add(d);
        // Interpolate signed distance across a taper rather than stretching the core diagonally.
        float taper = mode == -2 ? startDepth : mode <= 0 ? .08f : 1;
        // UV.w is the distance back from the head, used to feather the smoke after impact.
        float scale = mode == -2 ? endDepth : 1;
        uv.Add(new Vector4(lo.x, lo.y * taper, mode + tailAge, smokeLength + startDepth));
        uv.Add(new Vector4(lo.x, hi.y * taper, mode + tailAge, smokeLength + startDepth));
        uv.Add(new Vector4(hi.x * scale, hi.y * scale, mode + headAge, endDepth));
        uv.Add(new Vector4(hi.x * scale, lo.y * scale, mode + headAge, endDepth));
        for (int i = 0; i < 4; ++i) colors.Add(tint);
        indices.Add(n); indices.Add(n+1); indices.Add(n+2);
        indices.Add(n); indices.Add(n+2); indices.Add(n+3);
    }
}
