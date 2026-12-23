// Unity Pipeline script eval. Disposable «Противостояние» match, before team selection.
// The six cuts stay in this session. Only the individual pad timer is backdated.
using UnityEngine;
using Legacy.Vehicles;
using Legacy.Voxel;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}

float start = Time.realtimeSinceStartup;
async Task Until(System.Func<bool> ready, string stage)
{
    while (!ready())
    {
        Expect(Application.isPlaying && Time.realtimeSinceStartup - start < 20f, "Timeout: " + stage);
        await Task.Yield();
    }
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3, "Use Confrontation in Play Mode.");
var game = GameManager.Single;
Expect(game && !game.player && !game.GameComplete && Time.timeScale > 0, "Start before team selection.");
int teamSize = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= 2 * teamSize && SkatFleet.Count > 0 &&
    Enumerable.Range(0, SkatFleet.Count).All(i => SkatFleet.At(i)), "map and parking pads");
var world = WorldGeneratorInit.Inst;
var map = world.maps[WorldGeneratorInit.MapIdx];
int expectedCount = 2 * map.vehiclesPerTeam;
Expect(SkatFleet.Count == expectedCount, "Wrong number of slots before damage.");
var centre = map.spawnTeamOne.position;
var facing = Quaternion.LookRotation(Vector3.ProjectOnPlane(map.spawnTeamTwo.position - centre, Vector3.up));
centre.y = DesertConfrontationTerrain.BaseArenaY + 1f;
var primary = centre + facing * new Vector3(5, .55f, 8);
var craft = SkatFleet.At(0);
var other = SkatFleet.At(1);
var rb = craft.GetComponent<Rigidbody>();
Expect(Vector3.Distance(rb.position, primary) < .1f, "Unexpected primary parking spot: " + rb.position);
Expect(SkatFleet.ReturnDelay == 90f && SkatFleet.RespawnDelay == 45f, "Unexpected parking delays.");

var fleet = UnityEngine.Object.FindFirstObjectByType<SkatFleet>();
var pads = (System.Array)typeof(SkatFleet).GetField("pads", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fleet);
var pad = pads.GetValue(0);
var timer = pad.GetType().GetField("abandonedSince", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
float Since() => (float)timer.GetValue(pad);
void Age(float seconds)
{
    float stamp = Time.time - seconds;
    timer.SetValue(pad, stamp == -1f ? stamp - .01f : stamp);
}

var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool active = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var walker = bots.First(q => q.team == Character.Team.One && !q.IsAnig && !q.IsStun && !q.grenkaThrowing);
void PlaceWalker(Vector3 point)
{
    walker.GetComponent<PathfinderAgent>().StopNavigation();
    walker.IsShot = false;
    walker.characterController.enabled = false;
    walker.transform.position = point + Vector3.up * .18f;
    walker.characterController.enabled = true;
}

try
{
    // Isolate moving pedestrians, leaving the team-selection UI and camera alone.
    ai.enabled = false;
    foreach (var bot in bots) if (bot != walker) bot.gameObject.SetActive(false);
    PlaceWalker(centre);
    int pristine = craft.Body.Remaining;
    var mark = new Vector3(.0625f, .4375f, 2.9375f);
    Expect(craft.Body.SolidAt(mark), "Missing bow voxel used to mark the original hull.");
    craft.Damage(craft.transform.TransformPoint(mark), 0);
    int marked = craft.Body.Remaining;
    Expect(marked < pristine && craft.Body.CanDrive && !craft.Body.SolidAt(mark), "Invalid hull marker.");

    // Use a second position clear of the six parking footprints and the spare rings.
    var away = centre + facing * new Vector3(0, 1.5f, 38);
    rb.position = away;
    await Until(() => Since() >= 0, "start of empty vehicle timer");
    Age(88f);
    int frame = Time.frameCount;
    await Until(() => Time.frameCount >= frame + 2, "before 90 seconds");
    Expect(SkatFleet.At(0) == craft && Vector3.Distance(rb.position, primary) > 24f, "Premature return.");
    Age(90.1f);
    await Until(() => Vector3.Distance(rb.position, primary) < .1f, "return to the primary spot");
    Expect(SkatFleet.At(0) == craft && craft.Body.Remaining == marked && !craft.Body.SolidAt(mark) &&
        Since() == -1f, "Return replaced or repaired the vehicle, or left the timer running.");

    // Keep the old wreck away from the pad so ONLY the six single-cell holes
    // can disqualify the normal positions.
    rb.position = away;
    await Until(() => Since() >= 0 && Vector3.Distance(craft.transform.position, primary) > 24f, "second departure");
    craft.Damage(craft.transform.TransformPoint(0, .75f, -2.2f), .8f);
    Expect(!craft.Body.CanDrive && craft.Body.Remaining > 0, "Expected an immobile wreck.");
    frame = Time.frameCount;
    await Until(() => Time.frameCount >= frame + 2 && Since() >= 0, "start of wreck timer");
    Age(43f);
    frame = Time.frameCount;
    await Until(() => Time.frameCount >= frame + 2, "before 45 seconds");
    Expect(SkatFleet.At(0) == craft && craft.enabled, "Premature replacement.");

    var holes = new List<Vector3>();
    var removed = new List<DestructedBlockData>();
    foreach (int x in new[] { 5, -5, 9, -9, 13, -13 })
    {
        var hole = centre + facing * new Vector3(x + .5f, -.5f, 8.5f);
        world.DestroySphere(hole, 0, removed, true);
        holes.Add(hole);
    }
    Expect(removed.Count == 6, "Expected one destroyed support block per parking spot.");
    Age(45.1f);
    await Until(() => SkatFleet.At(0) && SkatFleet.At(0) != craft, "alternate parking after 45 seconds");
    var replacement = SkatFleet.At(0);
    var fallback = replacement.transform.position;
    var offset = Vector3.ProjectOnPlane(fallback - centre, Vector3.up);
    Expect(!craft.enabled && SkatFleet.At(1) == other && replacement.Body.CanDrive &&
        replacement.Body.Remaining == pristine && UnityEngine.Object.FindObjectsByType<SkatCraft>(
            FindObjectsSortMode.None).Count(c => c.enabled) == expectedCount, "Wrong replacement or duplicate craft.");
    Expect(offset.magnitude >= 6f && offset.magnitude <= 17.01f &&
        Mathf.Abs(fallback.y - primary.y) < .1f, "Alternate site outside the flat pad.");
    foreach (var hole in holes)
    {
        var local = replacement.transform.InverseTransformPoint(hole);
        Expect(Mathf.Abs(local.x) >= 3f || Mathf.Abs(local.z) >= 3f, "Parking footprint overlaps a hole.");
    }

    int clearExits = 0;
    foreach (var seat in new[] { replacement.Driver, replacement.Operator })
    foreach (int sign in new[] { -1, 1 })
    {
        var point = seat.EntryPoint(fallback + replacement.transform.right * (4 * sign));
        Expect(Physics.Raycast(point + Vector3.up, Vector3.down, out var ground, 1.5f,
            LayerMask.GetMask("Ground"), QueryTriggerInteraction.Ignore) &&
            Mathf.Abs(ground.point.y - centre.y) < .05f, "Exit has no level support.");
        Expect(!Physics.CheckCapsule(ground.point + Vector3.up * .64f, ground.point + Vector3.up * 1.84f,
            .6f, ~0, QueryTriggerInteraction.Ignore), "Exit blocked.");
        clearExits++;
    }

    var door = replacement.Driver.EntryPoint(fallback + replacement.transform.right * 4);
    PlaceWalker(door);
    await Until(() => walker.characterController.isGrounded, "walker landing");
    Expect(replacement.Driver.TryEnter(walker), "Cannot board at alternate site.");
    await Until(() => replacement.Driver.Seated, "boarding");
    Expect(replacement.Driver.TryExit(), "No usable exit at alternate site.");
    await Until(() => !replacement.Driver.Occupant && walker.characterController.enabled &&
        walker.characterController.isGrounded, "dismount");
    Expect(!walker.IsStun && !VehicleSeat.For(walker) && Vector3.Distance(walker.transform.position, door) < .7f &&
        !game.player, "Dismount failed or player team changed.");
    return new { returned = true, pristine, marked, removed = removed.Count, alternate = fallback.ToString(),
        clearExits, dismounted = true, elapsed = Time.realtimeSinceStartup - start };
}
finally
{
    foreach (var bot in bots) if (bot && bot != walker) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = active;
}
