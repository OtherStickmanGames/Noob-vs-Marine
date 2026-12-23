// Unity Pipeline script eval, fresh «Противостояние» match before choosing a team.
// Leaves the first craft chipped and the second split for inspection.
using UnityEngine;
using UnityEngine.Rendering;
using Legacy.Vehicles;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}

var game = GameManager.Single;
Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player && !game.GameComplete,
    "Open a fresh confrontation match in Play Mode without joining a team.");
float deadline = Time.realtimeSinceStartup + 45;
async Task Until(System.Func<bool> done)
{
    while (!done())
    {
        Expect(Application.isPlaying && Time.realtimeSinceStartup < deadline, "Timed out waiting for Skat surfaces.");
        await Task.Yield();
    }
}
await Until(() => game.mapGenerated && SkatFleet.At(0) && SkatFleet.At(1));
var first = SkatFleet.At(0).Body;
var second = SkatFleet.At(1).Body;
Expect(first.Powered && second.Powered && SkatVoxels.Fragments.Count == 0, "Start with both craft intact.");
var atlas = Resources.Load<Texture2D>("SkatTiles");
Expect(atlas && atlas.width == atlas.height*2 && atlas.width % 4 == 0 && atlas.mipmapCount > 1 &&
    atlas.filterMode == FilterMode.Point && atlas.wrapMode == TextureWrapMode.Clamp, "Expected the point-sampled 4x2 SkatTiles atlas.");
Expect(WorldGeneratorInit.Inst.mat.GetTexture("_BaseMap") != atlas, "Vehicle atlas replaced the map texture.");

var cut = new Vector2(18, 0);
var metal = new Vector2(18, 1);
var glow = new Vector2(-3.8f, .08f);
var lamp = new Vector2(-2.4f, 0);
var amber = new Vector2(-3, 0);
var surfaces = new HashSet<Vector2> { new Vector2(16,1), new Vector2(17,1), metal, new Vector2(19,1),
    new Vector2(16,0), new Vector2(19,0), glow, lamp, amber };
const float unit = SkatVoxels.Unit;
int merged = 0, luminous = 0, chipQuads = 0;
int aoCorners = 0, mergedCorners = 0, changedCorners = 0, fragmentShadows = 0, varyingQuads = 0;
var intensities = new[] { .48f, .66f, .84f, 1f };
var seenLevels = new HashSet<int>();
var initialCorners = new Dictionary<Vector3Int, Color32>();
bool afterDamage = false;

// Reconstruct occupancy solely from the negative and positive X boundaries of
// this mesh. Each row can enter and leave solid material multiple times.
HashSet<Vector3Int> Occupancy(Vector3[] points, Vector3[] normals, Vector3 origin)
{
    var boundary = new int[SkatVoxels.Width+1, SkatVoxels.Height, SkatVoxels.Length];
    for (int i = 0; i < points.Length; i += 4)
    {
        if (normals[i].x == 0) continue;
        var lo = Vector3Int.RoundToInt((Vector3.Min(points[i],points[i+2])-origin)/unit);
        var hi = Vector3Int.RoundToInt((Vector3.Max(points[i],points[i+2])-origin)/unit);
        for (int z = lo.z; z < hi.z; z++)
        for (int y = lo.y; y < hi.y; y++)
            boundary[lo.x,y,z] -= (int)normals[i].x;
    }
    var result = new HashSet<Vector3Int>();
    for (int z = 0; z < SkatVoxels.Length; z++)
    for (int y = 0; y < SkatVoxels.Height; y++)
    {
        int inside = 0;
        for (int x = 0; x <= SkatVoxels.Width; x++)
        {
            inside += boundary[x,y,z];
            Expect(inside == 0 || inside == 1, "Overlapping or reversed X faces.");
            if (inside == 1) result.Add(new Vector3Int(x,y,z));
        }
        Expect(inside == 0, "Open surface in the reconstructed rest grid.");
    }
    return result;
}

// Expected axes as viewed from outside each face. The top points towards the nose.
Vector2 ExpectedUV(Vector3 p, Vector3 normal, Vector2 tile)
{
    float cells = tile.x < 0 || tile == new Vector2(16, 0) ? 2 :
        tile == cut || tile == new Vector2(17, 1) || tile == new Vector2(19, 1) ? 4 : 6;
    Vector2 plane = normal.x != 0 ? new Vector2(normal.x*p.z, p.y) :
        normal.z != 0 ? new Vector2(-normal.z*p.x, p.y) : new Vector2(p.x, normal.y*p.z);
    return plane / (unit * cells);
}

// Sample every voxel face within a merged quad, not just its corners. The key
// encodes its centre and outward normal in quarter-cell units, in the rest grid.
Dictionary<Vector3Int, Vector4> Read(SkatVoxels body, bool station)
{
    var obj = station ? body.Turret : body.transform.Find("Skat hull");
    var mesh = obj.GetComponent<MeshFilter>().sharedMesh;
    var material = obj.GetComponent<MeshRenderer>().sharedMaterial;
    Expect(material.GetTexture("_BaseMap") == atlas && material.shader.name == "Legacy/Voxel Atlas Simple Lit" &&
        material.shader.isSupported, "Incorrect material or shader on " + obj.name);
    var faces = new Dictionary<Vector3Int, Vector4>();
    if (mesh.vertexCount == 0) return faces;
    var points = mesh.vertices;
    var normals = mesh.normals;
    var uv = mesh.uv;
    var ids = mesh.uv4; // TEXCOORD3
    var colors = mesh.colors32;
    var triangles = mesh.triangles;
    Expect(mesh.HasVertexAttribute(VertexAttribute.TexCoord0) && mesh.HasVertexAttribute(VertexAttribute.TexCoord3) &&
        mesh.HasVertexAttribute(VertexAttribute.Color) && colors.Length == points.Length &&
        uv.Length == points.Length && ids.Length == points.Length && normals.Length == points.Length &&
        points.Length % 4 == 0 && mesh.GetIndexCount(0) == points.Length / 4 * 6, "Incomplete channels on " + obj.name);
    var origin = SkatVoxels.Origin - (station ? body.Turret.localPosition : Vector3.zero);
    var solid = Occupancy(points, normals, origin);
    for (int i = 0; i < points.Length; i += 4)
    {
        Vector3 normal = normals[i], du = points[i+1]-points[i], dv = points[i+3]-points[i];
        Vector2 tile = ids[i];
        Expect(surfaces.Contains(tile) || tile == cut, "Unknown UV3 metadata " + tile);
        Expect(Vector3.Dot(Vector3.Cross(du,dv).normalized, normal) > .999f, "Inverted face on " + obj.name);
        for (int t = i/4*6; t < i/4*6+6; t += 3)
        {
            var ta = points[triangles[t]];
            var tb = points[triangles[t+1]];
            var tc = points[triangles[t+2]];
            Expect(Vector3.Dot(Vector3.Cross(tb-ta,tc-ta), normal) > 0, "Inverted triangle after AO diagonal choice.");
        }
        int w = Mathf.RoundToInt(du.magnitude/unit), h = Mathf.RoundToInt(dv.magnitude/unit);
        Expect(w > 0 && h > 0, "Degenerate greedy quad.");
        var stepU = Vector3Int.RoundToInt(du.normalized);
        var stepV = Vector3Int.RoundToInt(dv.normalized);
        float shade = normal.y > 0 ? 1f : normal.y < 0 ? .72f : normal.x != 0 ? .94f : .88f;
        bool flatU = colors[i].a == colors[i+1].a && colors[i+2].a == colors[i+3].a;
        bool flatV = colors[i].a == colors[i+3].a && colors[i+1].a == colors[i+2].a;
        Expect((w == 1 || flatU) && (h == 1 || flatV), "AO gradient stretched across a merged axis.");
        if (!flatU || !flatV) varyingQuads++;
        if (w*h > 1) merged++;
        if (tile.x < 0) luminous++;
        for (int j = i; j < i+4; j++)
        {
            Expect(ids[j] == tile && normals[j] == normal, "Mixed metadata within a quad.");
            Expect(colors[j].r == colors[i].r && colors[j].g == colors[i].g && colors[j].b == colors[i].b,
                "AO should not be baked into the RGB paint.");
            var expected = ExpectedUV(points[j]-origin, normal, tile);
            Expect((uv[j]-expected).sqrMagnitude < 1e-8f, "Incorrect projection or texel scale on " + obj.name + " at vertex " + j);
        }
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float a = (x+.5f)/w, b = (y+.5f)/h;
            var key = Vector3Int.RoundToInt((points[i]-origin + du*a + dv*b)*(4/unit) + normal);
            var sample = uv[i] + (uv[i+1]-uv[i])*a + (uv[i+3]-uv[i])*b;
            faces.Add(key, new Vector4(sample.x, sample.y, tile.x, tile.y));

            // At a merged edge the shade is constant along the merge direction.
            // Verify even the original interior corners that no longer have vertices.
            var outside = Vector3Int.FloorToInt((points[i]-origin + du*a + dv*b)/unit + normal*.5f);
            for (int k = 0; k < 4; k++)
            {
                var u = k == 1 || k == 2 ? stepU : -stepU;
                var v = k >= 2 ? stepV : -stepV;
                int sides = (solid.Contains(outside+u) ? 1 : 0) + (solid.Contains(outside+v) ? 1 : 0);
                int level = sides == 2 ? 0 : 3 - sides - (solid.Contains(outside+u+v) ? 1 : 0);
                int expectedAlpha = Mathf.RoundToInt(255f * intensities[level] * shade);
                var color = colors[i+k];
                if (color.a != expectedAlpha)
                    throw new System.InvalidOperationException($"AO on {obj.name} at {key}, corner {k}, normal {normal}, {w}x{h}: expected {expectedAlpha}, got {color.a}.");
                seenLevels.Add(level);
                aoCorners++;
                if (w*h > 1) mergedCorners++;
                if (body.IsFragment && level < 3) fragmentShadows++;
                if (body != first) continue;
                var cornerKey = key*4 + new Vector3Int(k, station ? 1 : 0, 0);
                if (!afterDamage) initialCorners.Add(cornerKey, color);
                else if (initialCorners.TryGetValue(cornerKey, out var original))
                {
                    Expect(color.r == original.r && color.g == original.g && color.b == original.b,
                        "A surviving face changed its paint when the shadow changed.");
                    if (original.a != color.a) changedCorners++;
                }
            }
        }
    }
    return faces;
}

int preserved = 0, darkened = 0;
int Compare(Dictionary<Vector3Int, Vector4> before, Dictionary<Vector3Int, Vector4> after, bool powered)
{
    int fresh = 0;
    foreach (var face in after)
    {
        var data = face.Value;
        var id = new Vector2(data.z, data.w);
        if (!powered) Expect(id.x >= 0, "An unpowered face still emits light.");
        if (!before.TryGetValue(face.Key, out var old))
        {
            Expect(id == cut, "Exposed interior must use the non-emissive cut tile.");
            fresh++;
        }
        else if (!powered && old.z < 0)
        {
            Expect(id == metal, "A disconnected light should become dark metal.");
            darkened++;
        }
        else
        {
            Expect((data-old).sqrMagnitude < 1e-8f, "Surface pattern shifted at " + face.Key);
            preserved++;
        }
    }
    return fresh;
}

var hull = Read(first, false);
var station = Read(first, true);
Expect(seenLevels.Count == 4 && varyingQuads > 0 && mergedCorners > 0,
    "Expected all four AO levels, local gradients and merged faces on the intact craft.");
var idsBefore = hull.Values.Concat(station.Values).Select(face => new Vector2(face.z, face.w));
Expect(hull.Count > 0 && station.Count > 0 && merged > 0 && surfaces.SetEquals(idsBefore),
    "The intact craft must expose all surface types and three HDR codes, without cut faces.");
var oppositeHull = Read(second, false);
var oppositeStation = Read(second, true);
Expect(oppositeHull.Count == hull.Count && oppositeStation.Count == station.Count &&
    Compare(hull, oppositeHull, true) == 0 && Compare(station, oppositeStation, true) == 0,
    "Team tint must not change the UV layout.");

// Cut the hood and a single cell in the rotating station's rear luminous strip.
// Adjacent live cells must show a dark exposed cross-section, not a fresh light.
afterDamage = true;
first.Turret.localRotation = Quaternion.Euler(0, 61, 0);
first.Damage(first.transform.TransformPoint(-.0625f, 1.0625f, 1.9375f), .18f);
first.Damage(first.Turret.TransformPoint(-.0625f, .4375f, -.4375f), .09f);
second.Damage(second.transform.TransformPoint(0, .30f, 0), 1.04f);
int frame = Time.frameCount;
await Until(() => Time.frameCount >= frame+2); // coalesced LateUpdate uploads
Expect(first.CanDrive && first.CanOperate, "Small surface cuts disabled the craft.");
var newHull = Read(first, false);
var newStation = Read(first, true);
Expect(changedCorners > 0, "Removing adjacent cells did not update any surviving corner shadows.");
int hullCuts = Compare(hull, newHull, true);
int stationCuts = Compare(station, newStation, true);
Expect(hullCuts > 0 && stationCuts > 0 && newStation.Values.Any(v => v.z < 0), "Missing hull or station cut, or all station lights lost.");
foreach (var body in new[] { first, second })
{
    var chips = body.transform.Find("Skat chips");
    if (!chips) continue;
    var mesh = chips.GetComponent<MeshFilter>().sharedMesh;
    if (mesh.vertexCount == 0) continue; // short-lived chips can expire on a slow frame
    Expect(mesh.uv4.Length == mesh.vertexCount && mesh.uv4.All(t => t == cut) && mesh.uv.Length == mesh.vertexCount,
        "A spinning chip has invalid texture data.");
    chipQuads += mesh.vertexCount/4;
}

var pieces = SkatVoxels.Fragments;
Expect(pieces.Count > 0, "A split hull should leave at least one large section.");
int fragmentCuts = 0, saved = preserved;
foreach (var part in pieces)
{
    Expect(part && part.IsFragment && !part.Powered && part.Remaining > 0, "Expected an independent unpowered island.");
    fragmentCuts += Compare(oppositeHull, Read(part, false), false);
    fragmentCuts += Compare(oppositeStation, Read(part, true), false);
}
Expect(fragmentCuts > 0 && preserved > saved && darkened > 0, "Detached mesh should retain its finish, expose cuts and lose power.");
Expect(fragmentShadows > 0, "Detached sections lost all local ambient occlusion.");
Expect(!game.player, "This check must finish before selecting a team.");
return new { atlas = atlas.width + "x" + atlas.height, mipmaps = atlas.mipmapCount, merged, luminous,
    aoCorners, aoLevels = seenLevels.Count, varyingQuads, mergedCorners, changedCorners, fragmentShadows,
    hullCuts, stationCuts, fragmentCuts, preserved, darkened, fragments = pieces.Count, chipQuads };
