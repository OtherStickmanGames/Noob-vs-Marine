// Unity Pipeline script eval. Play Mode, fresh Confrontation, three vehicles per team.
// The second vehicle always runs full connectivity, collision and surface rebuilds.
using UnityEngine;
using Legacy.Vehicles;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

void Require(bool ok, string error)
{
    if (!ok) throw new System.InvalidOperationException(error);
}
var game = GameManager.Single;
Require(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player, "Start a fresh match.");
var deadline = Time.realtimeSinceStartup + 25;
var slots = Enumerable.Range(0, 6).ToArray();
while (!game.mapGenerated || SkatFleet.Count != slots.Length || slots.Any(i => !SkatFleet.At(i)))
{
    Require(Application.isPlaying && Time.realtimeSinceStartup < deadline, "Waiting for all six craft.");
    await Task.Yield();
}
var live = SkatFleet.At(0);
var control = SkatFleet.At(2);
var a = live.Body;
var b = control.Body;
Require(!a.HasDamage && !b.HasDamage && live.Team == control.Team, "Expected two pristine craft.");
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
var type = typeof(SkatVoxels);
var rebuild = type.GetMethod("Rebuild", flags);
var cells = type.GetField("cells", flags);
var verified = type.GetField("verified", flags);
var bounds = type.GetProperty("ChangedSections", flags);
var all = new[] { "hull", "station" };
var aBoxes = a.transform.Find("Hull").GetComponents<BoxCollider>();
var bBoxes = b.transform.Find("Hull").GetComponents<BoxCollider>();
var grid = System.Collections.StructuralComparisons.StructuralEqualityComparer;
var uvA = new List<Vector3>();
var uvB = new List<Vector3>();
int rounds = 0, hits = 0, vertices = 0;
void Compare()
{
    rounds++;
    foreach (var name in all)
    {
        type.GetField(name + "Dirty", flags).SetValue(b, true);
        var cache = type.GetField(name + "Cache", flags).GetValue(b);
        cache.GetType().GetField("lights").SetValue(cache, -1);
    }
    bounds.SetValue(b, 0x1ff);
    control.Motor.RefreshShape();
    rebuild.Invoke(a, null);
    rebuild.Invoke(b, null);
    Require(grid.Equals(cells.GetValue(a), cells.GetValue(b)) && a.Remaining == b.Remaining &&
        a.CanDrive == b.CanDrive && a.CanOperate == b.CanOperate && a.LiftCount == b.LiftCount,
        "Different surviving voxels or modules after round " + rounds);
    for (int i = 0; i < aBoxes.Length; i++)
    {
        var u = aBoxes[i];
        var v = bBoxes[i];
        Require(u.enabled == v.enabled && (!u.enabled || (u.center == v.center && u.size == v.size)),
            $"Collision section {i} differs after round {rounds}");
    }
    foreach (var name in all)
    {
        var f = type.GetField(name + "Mesh", flags);
        var u = (Mesh)f.GetValue(a);
        var v = (Mesh)f.GetValue(b);
        u.GetUVs(3, uvA);
        v.GetUVs(3, uvB);
        Require(u.vertices.SequenceEqual(v.vertices) && u.triangles.SequenceEqual(v.triangles) &&
            u.normals.SequenceEqual(v.normals) && u.colors32.SequenceEqual(v.colors32) &&
            u.uv.SequenceEqual(v.uv) && uvA.SequenceEqual(uvB), $"{name} mesh differs after round {rounds}");
        vertices += u.vertexCount;
    }
}
void Cut(Vector3 p, float radius)
{
    verified.SetValue(b, false);
    live.Damage(a.transform.TransformPoint(p), radius);
    control.Damage(b.transform.TransformPoint(p), radius);
    hits++;
}
Vector3 Cell(int x, int y, int z) => SkatVoxels.Origin +
    new Vector3(x + .5f, y + .5f, z + .5f) * SkatVoxels.Unit;
for (int i = 0; i < 12; i++)
{
    Cut(Cell(i % 2 == 0 ? 3 : 20, 2, 14 + i), 0);
    Cut(Cell(i % 2 == 1 ? 0 : 23, 3, (i < 6 ? 37 : 4) + i % 6), .13f);
    Cut(Cell(9 + i % 6, 14, 4 + i / 6), 0);
    Compare();
}
Cut(new Vector3(-1.125f,.44f,2.0625f),.38f);
Compare();
Cut(new Vector3(-1.125f,.44f,2.0625f),.66f);
Compare();
Cut(new Vector3(0,.75f,-2.2f),.8f);
Compare();
Require(!a.Powered && !a.CanDrive && !a.CanOperate, "Expected loss of power.");
Cut(new Vector3(0,.30f,0),1.04f);
Compare();
Require(SkatVoxels.Fragments.Count > 0 && aBoxes.Length == 9, "Expected a split and nine collider sections.");
var paint = a.transform.Find("Skat hull").GetComponent<MeshRenderer>().sharedMaterial;
Require(paint && paint != WorldGeneratorInit.Inst.mat &&
    SkatVoxels.Fragments.All(p => p.Turret.GetComponent<MeshRenderer>().sharedMaterial == paint) &&
    slots.All(i => SkatFleet.At(i).Body.Turret.GetComponent<MeshRenderer>().sharedMaterial == paint),
    "Expected one material for both teams and the debris.");
return new { rounds, hits, vertices, colliders = aBoxes.Length, fragments = SkatVoxels.Fragments.Count,
    sharedPaint = true, identical = true };
