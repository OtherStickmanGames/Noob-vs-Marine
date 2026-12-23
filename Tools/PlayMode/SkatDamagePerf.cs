// Unity Pipeline script eval --timeout 60. Fresh «Противостояние», three Skats
// per side, before joining a team. This disposable match retains the cuts.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Clock = System.Diagnostics.Stopwatch;

const int count = 6, rounds = 8, hits = 4;
void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}
var game = GameManager.Single;
Expect(Application.isPlaying && game && !game.player && !game.GameComplete &&
    WorldGeneratorInit.MapIdx == 3 && Time.timeScale > 0, "Use a fresh Confrontation match before choosing a team.");
float started = Time.realtimeSinceStartup;
var slots = Enumerable.Range(0, count).ToArray();
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
    SkatFleet.Count != count || slots.Any(i => !SkatFleet.At(i)))
{
    Expect(Application.isPlaying && Time.realtimeSinceStartup - started < 25f,
        "Waiting for six vehicles. Configure three per team before starting Play Mode.");
    await Task.Yield();
}

var fleet = slots.Select(SkatFleet.At).ToArray();
var rebuild = new System.Action[count];
var method = typeof(SkatVoxels).GetMethod("Rebuild", BindingFlags.Instance | BindingFlags.NonPublic);
Expect(method != null, "Expected the deferred parameterless SkatVoxels.Rebuild callback.");
for (int i = 0; i < count; i++)
{
    Expect(!fleet[i].Occupied && fleet[i].Body.Remaining == 4656, "Expected an intact parked fleet.");
    rebuild[i] = (System.Action)System.Delegate.CreateDelegate(typeof(System.Action), fleet[i].Body, method);
}
var counter = typeof(System.GC).GetMethod("GetAllocatedBytesForCurrentThread", System.Type.EmptyTypes);
var allocated = counter != null ? (System.Func<long>)counter.CreateDelegate(typeof(System.Func<long>)) : null;
var damageMs = new double[rounds];
var rebuildMs = new double[rounds];
var damageBytes = new long[rounds];
var rebuildBytes = new long[rounds];
var local = new Vector3[count * hits];
var points = new Vector3[count * hits];
var remaining = new int[count];
var digest = new uint[count];
var vertices = new int[count];
double msPerTick = 1000.0 / Clock.Frequency;
Vector3 Cell(int x, int y, int z) =>
    SkatVoxels.Origin + new Vector3(x + .5f, y + .5f, z + .5f) * SkatVoxels.Unit;

for (int pass = 0; pass <= rounds; pass++)
{
    // Warm up both surfaces, the fragment ring, the callbacks and the counters
    // on pass zero. All subsequent cuts target different, still occupied cells.
    await Task.Yield();
    Expect(Application.isPlaying && game && !game.player && !game.GameComplete, "Interrupted match.");
    for (int i = 0; i < count; i++)
    {
        var craft = fleet[i];
        int k = i * hits, pod = (pass + 2 * i) % 12;
        int side = i % 2 == 0 ? 3 : 20;
        local[k] = Cell(side, 2, 14 + 2 * pass);
        local[k + 1] = Cell(pod % 6 < 3 ? 0 : 23, 3, (pod < 6 ? 37 : 4) + 3 * (pod % 3));
        local[k + 2] = Cell(7 + (pass + i) % 9, 3, 35);
        local[k + 3] = pass % 2 == 0 ? Cell(9 + (i + pass / 2) % 6, 14, 4)
            : Cell(23 - side, 2, 15 + 2 * pass);
        for (int j = k; j < k + hits; j++)
        {
            Expect(craft.Body.SolidAt(local[j]), $"Empty test cell on pass {pass}, vehicle {i}, hit {j - k}.");
            points[j] = craft.transform.TransformPoint(local[j]);
        }
    }

    // No frame boundaries, reflection, input preparation or verification in
    // either timing window. One Rebuild call per vehicle for a four-cut burst.
    long d0 = allocated?.Invoke() ?? 0;
    long t0 = Clock.GetTimestamp();
    for (int i = 0; i < count; i++)
        for (int j = 0; j < hits; j++)
            fleet[i].Damage(points[i * hits + j], j == 1 ? .13f : 0f);
    long t1 = Clock.GetTimestamp();
    long d1 = allocated?.Invoke() ?? 0;
    long t2 = Clock.GetTimestamp();
    for (int i = 0; i < count; i++) rebuild[i]();
    long t3 = Clock.GetTimestamp();
    long d2 = allocated?.Invoke() ?? 0;
    if (pass > 0)
    {
        damageMs[pass - 1] = (t1 - t0) * msPerTick;
        rebuildMs[pass - 1] = (t3 - t2) * msPerTick;
        damageBytes[pass - 1] = d1 - d0;
        rebuildBytes[pass - 1] = d2 - d1;
    }
    for (int i = 0; i < count; i++)
    {
        var b = fleet[i].Body;
        // Three individual cells and a six-cell notch on the outer face.
        int expected = 4656 - (pass + 1) * 9;
        Expect(b.Remaining == expected && b.LiftCount == 4 && b.CanDrive && b.CanOperate,
            $"Unexpected damage on pass {pass}, slot {i}. Expected {expected}, got {b.Remaining}.");
        for (int j = 0; j < hits; j++)
            Expect(!b.SolidAt(local[i * hits + j]), "A cut was missing from the live occupancy grid.");
    }
}

// Fingerprint all 18,432 positions, not just the number of surviving cells.
for (int i = 0; i < count; i++)
{
    var b = fleet[i].Body;
    uint hash = 2166136261u;
    for (int z = 0; z < SkatVoxels.Length; z++)
    for (int y = 0; y < SkatVoxels.Height; y++)
    for (int x = 0; x < SkatVoxels.Width; x++)
    {
        bool occupied = b.SolidAt(Cell(x, y, z));
        if (occupied) remaining[i]++;
        hash = unchecked((hash ^ (occupied ? 1u : 0u)) * 16777619u);
    }
    Expect(remaining[i] == b.Remaining, "Occupancy count mismatch on slot " + i);
    digest[i] = hash;
    vertices[i] = b.transform.Find("Skat hull").GetComponent<MeshFilter>().sharedMesh.vertexCount +
        b.Turret.GetComponent<MeshFilter>().sharedMesh.vertexCount;
    Expect(vertices[i] > 0, "Missing rebuilt geometry.");
}
double Median(double[] samples)
{
    var sorted = samples.OrderBy(x => x).ToArray();
    return (sorted[rounds / 2 - 1] + sorted[rounds / 2]) * .5;
}
return new { rounds, hitsPerRound = count * hits, rebuildsPerRound = count, warmupRounds = 1,
    damageMedianMs = Median(damageMs), rebuildMedianMs = Median(rebuildMs), damageMs, rebuildMs,
    damageManagedBytes = allocated != null ? damageBytes.Sum() : -1L,
    rebuildManagedBytes = allocated != null ? rebuildBytes.Sum() : -1L,
    remaining, digest, vertices };
