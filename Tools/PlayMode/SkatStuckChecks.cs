// Unity Pipeline script eval --timeout 90. Fresh «Противостояние» before team selection.
// The disposable match keeps both pits and the ramp. Use --timeout 120 for a full delay.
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
bool fullDelay = false;
var game = GameManager.Single;
Expect(Application.isPlaying && game && !game.player && WorldGeneratorInit.MapIdx == 3 &&
    !game.GameComplete && Time.timeScale > 0, "Start a fresh Confrontation match before joining a team.");
async Task Until(System.Func<bool> ready, string stage)
{
    while (!ready())
    {
        Expect(Application.isPlaying && game && !game.GameComplete &&
            Time.realtimeSinceStartup - start < (fullDelay ? 110f : 80f), "Interrupted or timed out during " + stage);
        await Task.Yield();
    }
}
Task Delay(float seconds)
{
    float end = Time.time + seconds;
    return Until(() => Time.time >= end, "physics and parking updates");
}

int teamSize = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= 2 * teamSize && SkatFleet.Count >= 2 &&
    Enumerable.Range(0, SkatFleet.Count).All(i => SkatFleet.At(i)), "map, vehicles and infantry");
var fleet = UnityEngine.Object.FindFirstObjectByType<SkatFleet>();
var pads = (System.Array)typeof(SkatFleet).GetField("pads", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fleet);
var timer = pads.GetValue(0).GetType().GetField("abandonedSince",
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
float Since(int index = 0) => (float)timer.GetValue(pads.GetValue(index));
void Age(float seconds)
{
    float stamp = Time.time - seconds;
    timer.SetValue(pads.GetValue(0), stamp == -1f ? stamp - .01f : stamp);
}

var world = WorldGeneratorInit.Inst;
var roster = Enumerable.Range(0, SkatFleet.Count).Select(SkatFleet.At).ToArray();
var craft = roster[0];
var rb = craft.GetComponent<Rigidbody>();
int original = craft.Body.Remaining;
int ground = LayerMask.GetMask("Ground");
var spawn = Vector3Int.RoundToInt(world.maps[WorldGeneratorInit.MapIdx].spawnTeamOne.position);
spawn.y = DesertConfrontationTerrain.BaseArenaY + 1;
const int radius = 6, depth = 5, tread = 7;
const float hover = .55f;
var removed = new List<DestructedBlockData>();
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool active = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();

float Height(Vector3 floor) => Physics.Raycast(floor + Vector3.up * 2f, Vector3.down, out var hit,
    depth + 3f, ground, QueryTriggerInteraction.Ignore) ? hit.point.y : float.NaN;
bool Resting(Vector3 floor) => Vector3.Distance(rb.position, floor + Vector3.up * hover) < .12f &&
    rb.linearVelocity.sqrMagnitude < .01f;
void CheckIntact()
{
    Expect(SkatFleet.At(0) == craft && craft && craft.isActiveAndEnabled && !craft.Occupied &&
        craft.Body.CanDrive && craft.Body.LiftCount == 4 && craft.Driver.Available &&
        craft.Body.Remaining == original, "The stuck state must be independent of damage and occupancy.");
}
void CheckNeighbours()
{
    for (int i = 1; i < roster.Length; i++)
        Expect(SkatFleet.At(i) == roster[i] && roster[i] && !roster[i].Stuck && Since(i) == -1f,
            "An unrelated slot changed or started a timer: " + i);
}
void Excavate(Vector3 top, int width, int cutDepth)
{
    for (int x = 0; x < width; x++)
    for (int z = -radius; z < radius; z++)
    for (int d = 0; d < cutDepth; d++)
        world.DestroySphere(top + new Vector3(x + .5f, -d - .5f, z + .5f), 0, removed, false);
}
async Task Sink(Vector3 top)
{
    Expect(Vector3.Distance(top, spawn) < 24f && Mathf.Abs(Height(top) - top.y) < .05f,
        "Pit must start on flat, undamaged ground inside the normal no-return radius.");
    rb.position = top + Vector3.up * hover;
    rb.WakeUp();
    Physics.SyncTransforms();
    await Delay(.3f);
    Expect(Resting(top) && !craft.Stuck && Since() == -1f, "Bad initial staging at " + top);
    int before = removed.Count;
    int revision = Pathfinder.Single.Navigator.Revision;
    Excavate(top - Vector3.right * radius, 2 * radius, depth);
    Expect(removed.Count - before == 4 * radius * radius * depth && Pathfinder.Single.Navigator.Revision > revision,
        "The pit did not remove the intended five layers from the live navigation field.");
    rb.WakeUp();
    var bottom = top - Vector3.up * depth;
    await Until(() => Mathf.Abs(Height(top) - bottom.y) < .05f && Resting(bottom), "fall into the pit at " + top);
    CheckIntact();
    await Until(() => craft.Stuck && Since() != -1f, "confirmed immobilization at " + bottom);
    CheckIntact();
    CheckNeighbours();
    Expect(Resting(bottom), "A moving craft was classified as stuck.");
}

try
{
    ai.enabled = false;
    foreach (var bot in bots) bot.gameObject.SetActive(false);
    await Delay(5f);
    CheckIntact();
    Expect(!craft.Pilot.Remote && !craft.Stuck && Since() == -1f && SkatFleet.RespawnDelay == 45f,
        "A healthy vehicle parked near its base should stay idle.");

    // Both pits are within the radius-22 flat courtyard. The first escape lane
    // runs west across the courtyard and never intersects the second pit.
    Vector3 east = (Vector3)spawn + Vector3.right * 15;
    await Sink(east);
    float firstTimer = Since();
    for (int i = 1; i < depth; i++)
        Excavate(east - Vector3.right * (radius + i * tread), tread, depth - i);
    await Until(() => Enumerable.Range(1, depth - 1).All(i =>
        Mathf.Abs(Height(east - Vector3.right * (radius + (i - .5f) * tread)) - (east.y - depth + i)) < .05f),
        "colliders for the stepped exit");
    await Until(() => !craft.Stuck && Since() == -1f, "cancellation after the ramp opened");
    await Delay(5f);
    CheckIntact();
    Expect(Resting(east - Vector3.up * depth) && !craft.Stuck && Since() == -1f,
        "A reachable exit must clear the timer even if the craft has not moved.");

    Vector3 south = (Vector3)spawn - Vector3.forward * 14;
    await Sink(south);
    Expect(Since() > firstTimer, "The second pit reused the cancelled timer.");
    // A player may take the wheel while recovery is pending. Both the flag and
    // the current timer must clear even though the terrain is unchanged.
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player && game.player.Character.characterController, "player spawn");
    var player = game.player.Character;
    var controller = player.characterController;
    controller.enabled = false;
    player.transform.position = craft.Driver.EntryPoint(rb.position + Vector3.right * 4) + Vector3.up * .2f;
    controller.enabled = true;
    Physics.SyncTransforms();
    await Until(() => controller.isGrounded, "player on pit floor");
    float cancelled = Since();
    Expect(craft.Driver.TryEnter(player), "A player could not take over the trapped craft.");
    await Until(() => craft.Driver.Seated, "driver boarding");
    Expect(!craft.Stuck && Since() == -1f && craft.Driver.TryExit(), "Occupancy did not cancel recovery.");
    await Until(() => !craft.Occupied && craft.Stuck && Since() > cancelled, "new recovery after dismount");
    if (!fullDelay) Age(43f);
    else await Delay(43f);
    await Delay(.25f);
    CheckIntact();
    Expect(craft.Stuck && Time.time - Since() < 45f, "Unexpected timer before the 45 second boundary.");
    if (!fullDelay) Age(45.1f);
    float began = Since();
    await Until(() => SkatFleet.At(0) && SkatFleet.At(0) != craft, "fresh replacement near the base");
    float replacedAt = Time.time - began;
    Expect(replacedAt >= 45f, "The replacement was early.");
    var replacement = SkatFleet.At(0);
    await Delay(.3f);
    Expect((!craft || !craft.enabled) && replacement.Team == Character.Team.One && replacement.Body.CanDrive &&
        replacement.Body.Remaining == original && !replacement.Stuck && !replacement.Occupied && Since() == -1f &&
        Vector3.Distance(replacement.transform.position, spawn) <= 24f &&
        Mathf.Abs(Height(replacement.transform.position) - spawn.y) < .05f, "Invalid new vehicle or parking site.");
    CheckNeighbours();
    return new { depth, width = 2 * radius, cut = removed.Count, rampCleared = true, occupancyCleared = true,
        replaced = true, fullDelay, replacedAt,
        replacement = replacement.transform.position.ToString(), unchanged = roster.Length - 1,
        elapsed = Time.realtimeSinceStartup - start };
}
finally
{
    foreach (var bot in bots) if (bot) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = active;
}
