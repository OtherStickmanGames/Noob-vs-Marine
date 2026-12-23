// Unity Pipeline script eval --timeout 60. Set three vehicles per team for the
// selected map before Play Mode. Use a fresh disposable match before joining a team.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}

const int slots = 6;
var indices = Enumerable.Range(0, slots).ToArray();
float started = Time.realtimeSinceStartup;
var game = GameManager.Single;
async Task Until(System.Func<bool> ready, string stage)
{
    while (!ready())
    {
        Expect(Application.isPlaying && game && !game.player && !game.GameComplete &&
            Time.realtimeSinceStartup - started < 55f, "Interrupted or timed out during " + stage + ".");
        await Task.Yield();
    }
}

Task Settle()
{
    int frame = Time.frameCount;
    return Until(() => Time.frameCount >= frame + 3, "parking updates");
}

float Distance(Vector3 a, Vector3 b) => Vector3.ProjectOnPlane(a - b, Vector3.up).magnitude;
Expect(Application.isPlaying && game && !game.player && !game.GameComplete && Time.timeScale > 0,
    "Start a fresh match before choosing a team.");
int mapIndex = WorldGeneratorInit.MapIdx;
var map = WorldGeneratorInit.Inst.maps[mapIndex];
var spawns = new[] { map.spawnTeamOne.position, map.spawnTeamTwo.position };
int teamSize = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= 2 * teamSize, "map and infantry spawning");
var fleet = UnityEngine.Object.FindFirstObjectByType<SkatFleet>();
Expect(fleet && SkatFleet.Count == slots, "This check requires three parking slots per team on a supported map.");
Expect(SkatFleet.ReturnDelay == 90f && SkatFleet.RespawnDelay == 45f, "Unexpected parking delays.");

// Advance only the relevant slot's clock. Keep lifecycle transitions, pad search,
// physics, retirement and replacement entirely under SkatFleet.Update.
var pads = (System.Array)typeof(SkatFleet).GetField("pads", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(fleet);
var timer = pads.GetValue(0).GetType().GetField("abandonedSince",
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
float Since(int i) => (float)timer.GetValue(pads.GetValue(i));
float Age(int i, float seconds)
{
    float stamp = Time.time - seconds;
    if (stamp == -1f) stamp -= .01f; // -1 is the idle sentinel.
    timer.SetValue(pads.GetValue(i), stamp);
    return stamp;
}

void CheckRoster()
{
    var assigned = indices.Select(SkatFleet.At).ToArray();
    var active = UnityEngine.Object.FindObjectsByType<SkatCraft>(FindObjectsSortMode.None)
        .Where(c => c.isActiveAndEnabled).ToArray();
    Expect(SkatFleet.Count == slots && active.Length == slots && assigned.Distinct().Count() == slots &&
        assigned.All(c => c && active.Contains(c)), "Missing, duplicated or unassigned active vehicle.");
    foreach (int i in indices)
    {
        var c = assigned[i];
        Expect(c.Team == (i % 2 == 0 ? Character.Team.One : Character.Team.Two) && !c.Occupied,
            "Wrong team or unexpected crew in slot " + i);
        Expect(Distance(c.Pilot.InfantrySpawn, spawns[i % 2]) < 1f, "Wrong infantry origin for slot " + i);
    }
}

float[] CheckParking()
{
    CheckRoster();
    var ranges = new float[slots];
    foreach (int i in indices)
    {
        var c = SkatFleet.At(i);
        var p = c.GetComponent<Rigidbody>().position;
        ranges[i] = Distance(p, spawns[i % 2]);
        Expect(c.Body.CanDrive && Since(i) == -1f && Distance(p, c.Pilot.Home) < .5f,
            $"Slot {i} is not parked at its own home. Vehicle {p}, home {c.Pilot.Home}, timer {Since(i)}.");
        Expect(c.Pilot.Remote ? ranges[i] >= 36f : ranges[i] <= 24f,
            $"Unexpected parking distance {ranges[i]:F1} for slot {i}.");
        for (int j = 0; j < i; j++)
            Expect(Distance(p, SkatFleet.At(j).Pilot.Home) >= 6f, $"Overlapping parking sites {i} and {j}.");
    }
    for (int parity = 0; parity < 2; parity++)
        Expect(indices.Count(i => i % 2 == parity && ranges[i] <= 24f) == 1,
            "Each team needs one vehicle at the base and two at remote depots.");
    return ranges;
}

void LoseDrive(SkatCraft c)
{
    foreach (int side in new[] { -1, 1 })
        c.Damage(c.transform.TransformPoint(side * 1.125f, .44f, 2.0625f), .66f);
    Expect(!c.Body.CanDrive && c.Body.DriverSeat && c.Body.LiftCount == 2, "Expected ordinary loss of lift.");
}

var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
try
{
    ai.enabled = false;
    foreach (var bot in bots) bot.gameObject.SetActive(false);
    await Until(() => indices.All(i => SkatFleet.At(i)), "six independent vehicles spawning");
    await Settle();
    var before = CheckParking();
    var original = indices.Select(SkatFleet.At).ToArray();
    var homes = original.Select(c => c.Pilot.Home).ToArray();
    var pristine = original.Select(c => c.Body.Remaining).ToArray();
    int local = indices.Single(i => i % 2 == 0 && !original[i].Pilot.Remote);
    int returning = indices.First(i => i % 2 == 0 && original[i].Pilot.Remote);
    int delayed = indices.First(i => i % 2 == 1 && original[i].Pilot.Remote);
    var expected = original.ToArray();
    void Unchanged()
    {
        CheckRoster();
        foreach (int i in indices)
        {
            Expect(SkatFleet.At(i) == expected[i], "Unexpected replacement in slot " + i);
            if (i == returning || i == local || i == delayed) continue;
            Expect(Since(i) == -1f && expected[i].Body.Remaining == pristine[i] &&
                Distance(expected[i].transform.position, homes[i]) < .5f, "Neighbour changed in slot " + i);
        }
    }

    // Both remote vehicles are now at their respective infantry origins. These are
    // still away from their own depots. A shared team return radius would fail here.
    var mark = new Vector3(.0625f, .4375f, 2.9375f);
    var survivor = original[returning];
    survivor.Damage(survivor.transform.TransformPoint(mark), 0);
    int marked = survivor.Body.Remaining;
    Expect(marked < pristine[returning] && survivor.Body.CanDrive, "Failed to mark a working vehicle.");
    foreach (int i in new[] { returning, delayed })
        original[i].GetComponent<Rigidbody>().position = original[i].Pilot.InfantrySpawn + Vector3.up * 1.2f;
    Physics.SyncTransforms();
    await Until(() => Since(returning) >= 0 && Since(delayed) >= 0, "two independent abandonment timers");
    float returnStamp = Age(returning, SkatFleet.ReturnDelay - 5f);
    Age(delayed, SkatFleet.ReturnDelay - 4f);
    await Settle();
    Expect(Since(local) == -1f && Since(returning) == returnStamp &&
        Distance(survivor.transform.position, homes[returning]) > 24f, "Premature return or shared timer.");
    Unchanged();

    // Start a fresh failure at the base and convert a pending return to a failure
    // on the opposite team. The third vehicle's existing return must continue.
    float failureTime = Time.time;
    LoseDrive(original[local]);
    LoseDrive(original[delayed]);
    await Until(() => Since(local) >= failureTime && Since(delayed) >= failureTime, "resetting only failed slots");
    Expect(Since(returning) == returnStamp, "Unrelated breakdown reset the survivor's timer.");
    float firstStamp = Age(local, SkatFleet.RespawnDelay - 5f);
    float lastStamp = Age(delayed, 10f);
    await Settle();
    Unchanged();
    Age(returning, SkatFleet.ReturnDelay + .1f);
    await Until(() => Since(returning) == -1f && Distance(survivor.transform.position, homes[returning]) < 1f,
        "return without repairs");
    Expect(survivor.Body.Remaining == marked && !survivor.Body.SolidAt(mark) &&
        Since(local) == firstStamp && Since(delayed) == lastStamp, "Return repaired the hull or changed another clock.");
    Unchanged();

    foreach (int i in new[] { local, delayed })
    {
        Age(i, SkatFleet.RespawnDelay + .1f);
        await Until(() => SkatFleet.At(i) && SkatFleet.At(i) != original[i], "replacement in slot " + i);
        expected[i] = SkatFleet.At(i);
        await Settle();
        Expect((!original[i] || !original[i].enabled) && expected[i].Body.CanDrive &&
            expected[i].Body.Remaining == pristine[i] && expected[i].Pilot.Remote == (i == delayed) &&
            Since(i) == -1f, "Incorrect retirement or replacement in slot " + i);
        if (i == local) Expect(Since(delayed) == lastStamp, "First replacement reset the other wreck's timer.");
        Unchanged();
    }
    var after = CheckParking();
    Expect(survivor.Body.Remaining == marked, "A later replacement repaired the returned vehicle.");
    return new { mapIndex, slots, before, after, returned = returning, marked, replaced = new[] { local, delayed },
        unchangedNeighbours = slots - 3, elapsed = Time.realtimeSinceStartup - started };
}
finally
{
    foreach (var bot in bots) if (bot) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
