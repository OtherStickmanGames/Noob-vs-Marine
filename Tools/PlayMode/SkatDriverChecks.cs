// Unity Pipeline script eval, fresh «Противостояние» before team selection, --timeout 60.
// A disposable match. Set pad to 1 in a second match to test the opposite direction.
using UnityEngine;
using Legacy.Vehicles;
using Legacy.Voxel;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

const int pad = 0;
const int radius = 6;
// Run one scenario per fresh match: crater, damagedEnds, traffic or handoff.
string scenario = "crater";
bool damageEnds = scenario == "damagedEnds";
var started = Time.realtimeSinceStartup;
var game = GameManager.Single;
SkatCraft craft = null;
SkatDriver pilot = null;
Character bot = null;

void Expect(bool ok, string message)
{
    if (ok) return;
    if (craft && pilot)
        message += $" Craft {craft.transform.position}, speed {craft.Motor.Speed:F1}, " +
            $"driver {craft.Driver.Occupant}, bot {(bot ? bot.transform.position.ToString() : "missing")}, " +
            $"plans {pilot.PlanCount}, points {pilot.PointCount}, next {(pilot.PointCount > 0 ? pilot.NextPoint : default)}, goal {pilot.Destination}.";
    throw new System.InvalidOperationException(message);
}

async Task Until(System.Func<bool> ready, string stage)
{
    while (!ready())
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - started < 55f,
            "Interrupted or timed out during " + stage + ".");
        await Task.Yield();
    }
}

Vector2 Flat(Vector3 p) => new Vector2(p.x, p.z);
int ground = LayerMask.GetMask("Ground");
float FloorHeight(Vector3 point) => Physics.Raycast(point + Vector3.up * 6, Vector3.down, out var hit,
    22f, ground, QueryTriggerInteraction.Ignore) ? hit.point.y : float.NaN;

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player && !game.GameComplete &&
    Time.timeScale > 0, "Start a fresh Confrontation match before joining a team.");
int teamSize = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= teamSize * 2 && SkatFleet.At(0) && SkatFleet.At(1), "fleet and both teams spawning");
craft = SkatFleet.At(pad);
pilot = craft.GetComponent<SkatDriver>();
Expect(pilot && pilot.enabled && !craft.Occupied, "Expected an unattended Skat with a driver AI.");
var world = WorldGeneratorInit.Inst;
var rb = craft.GetComponent<Rigidbody>();
var start = rb.position;
var forward = Vector3.ProjectOnPlane(rb.rotation * Vector3.forward, Vector3.up).normalized;
var right = Vector3.Cross(Vector3.up, forward);
float Along(Vector3 p) => Vector3.Dot(p - start, forward);
var team = pad == 0 ? Character.Team.One : Character.Team.Two;
var otherTeam = pad == 0 ? Character.Team.Two : Character.Team.One;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool active = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
bot = bots.First(q => q.team == team && !q.IsAnig && !q.IsStun && !q.grenkaThrowing);
var agent = bot.GetComponent<PathfinderAgent>();
var walker = bot.GetComponent<MoveComponent>();
var capsule = bot.characterController;
var controls = UnityEngine.Object.FindFirstObjectByType<StarterAssets.StarterAssetsInputs>();

try
{
    // Isolate the driver. Do not command the vehicle, reserve a seat or request a route from the test.
    ai.enabled = false;
    foreach (var other in bots) if (other != bot) other.gameObject.SetActive(false);
    agent.StopNavigation();
    bot.IsShot = false;
    walker.Jump = false;
    walker.Brake();
    var footboard = craft.Driver.EntryPoint(start + right * 5);
    capsule.enabled = false;
    bot.transform.position = footboard + right * 4 + Vector3.up * .2f;
    capsule.enabled = true;
    Physics.SyncTransforms();
    await Until(() => walker.HasFooting, "staging on the pad");
    var approach = bot.transform.position;
    var originalDestination = pilot.Destination;
    if (damageEnds)
    {
        world.DestroyCylinder(start - right * 2.4f - forward * 2.4f - Vector3.up, 1, 4);
        world.DestroyCylinder(originalDestination - Vector3.up * .5f, 5, 5);
    }
    Expect(!craft.Occupied && Vector3.Distance(approach, footboard) > 3f, "Unexpected start of approach.");
    var selected = scenario == "handoff" ? team : otherTeam;
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(selected);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player && game.player.Character.team == selected, "joining the selected team");
    if (scenario == "handoff")
    {
        var joined = Time.time;
        await Until(() => Time.time - joined > 9, "player priority");
        Expect(!craft.Occupied, "Bot rushed ahead of the player");
    }
    await Until(() => craft.Driver.Boarding, "driver walking to the footboard");
    float walked = Vector2.Distance(Flat(approach), Flat(bot.transform.position));
    Expect(craft.Driver.Occupant == bot && walked > 1.5f && VehicleSeat.For(bot) == craft.Driver,
        "The selected bot did not approach on foot.");
    await Until(() => craft.Driver.Seated || !craft.Driver.Occupant, "seating");
    Expect(craft.Driver.Seated && !agent.enabled && !capsule.enabled && walker.Sleep,
        "Pedestrian controls remained active in the seat.");
    await Until(() => pilot.PlanCount > 0 && pilot.PointCount > 0 && Along(rb.position) > 3 &&
        craft.Motor.Speed > 3f, "departure under AI control");

    if (scenario == "traffic")
    {
        var traffic = SkatFleet.At(1 - pad).GetComponent<Rigidbody>();
        var place = start + forward * 28;
        place.y = FloorHeight(place) + .55f;
        traffic.position = place;
        float min = float.PositiveInfinity;
        int original = pilot.PlanCount;
        bool stopped = false;
        await Until(() =>
        {
            Expect(craft.Driver.Seated, "Driver gave up in front of parked vehicle");
            min = Mathf.Min(min, Vector2.Distance(Flat(rb.position), Flat(traffic.position)));
            stopped |= craft.Motor.Speed < .5f && Along(rb.position) < 24f;
            return Along(rb.position) > 45f;
        }, "passing another vehicle");
        float shift = Vector2.Distance(Flat(place), Flat(traffic.position));
        Expect(stopped && min > 3.2f && pilot.PlanCount > original && shift < .5f, "Failed to go around traffic");
        Expect(pilot.PlanCount - original <= 3, "Driver repeatedly discarded a valid detour.");
        return new { scenario, min, stopped, pilot.PlanCount, progress = Along(rb.position), shift };
    }
    if (scenario == "handoff")
    {
        var player = game.player.Character;
        int initial = pilot.PlanCount;
        world.DestroyCylinder(start - forward * 15f - right * 7f - Vector3.up, 2, 4);
        await Until(() => Along(rb.position) > 12f, "travel after unrelated edit");
        Expect(pilot.PlanCount == initial, "Unrelated hole interrupted the route.");
        // Invoke the same requests as the HUD without generating OS key events.
        void Request(string action) => typeof(SkatDriver).GetMethod(action,
            BindingFlags.NonPublic | BindingFlags.Instance).Invoke(pilot, null);
        Request("RequestStop");
        await Until(() => craft.Motor.Speed < .2f, "stop request");
        var spot = craft.Driver.EntryPoint(rb.position - right * 5f);
        var cc = player.characterController;
        cc.enabled = false;
        player.transform.position = spot + Vector3.up * .8f;
        cc.enabled = true;
        Physics.SyncTransforms();
        await Until(() => cc.isGrounded, "player ready");
        var text = UnityEngine.Object.FindFirstObjectByType<SkatPlayer>()
            .transform.Find("Skat HUD/Crew/Interaction").GetComponent<UnityEngine.UI.Text>();
        await Until(() => text.isActiveAndEnabled && (text.text.Contains("уступить") ||
            text.text.Contains("Ask the driver")), "yield driver prompt");
        Request("YieldSeat");
        await Until(() => !craft.Driver.Occupant && agent.enabled && !walker.Sleep, "driver yielding");
        Expect(craft.Driver.TryEnter(player), "Failed to take over from AI driver");
        await Until(() => craft.Driver.Seated, "player boarding");
        float began = Time.time;
        var parked = rb.position;
        controls.MoveInput(Vector2.up);
        await Until(() => Time.time - began > 1, "drive");
        float distance = Vector3.Distance(parked, rb.position);
        Expect(distance > 3, "Steering was not handed off");
        return new { scenario, priority = true, noReplan = true, handoff = true, distance };
    }

    // Cut the active route, not a guessed straight line to the objective. Both approaches
    // have open desert before their first gate, with ample braking room on either side.
    if (damageEnds)
        Expect(Vector3.Distance(originalDestination, pilot.Destination) > 5f, "No alternate drop-off.");
    int originalPlan = pilot.PlanCount;
    var end = pilot.Point(pilot.PointCount - 1);
    float ahead = Along(rb.position) + 24f;
    var a = rb.position;
    Vector3 hole = default;
    bool onRoute = false;
    for (int i = 0; i < pilot.PointCount; i++)
    {
        var b = pilot.Point(i);
        if (Along(a) <= ahead && Along(b) >= ahead)
        {
            var p = Vector3.Lerp(a, b, Mathf.InverseLerp(Along(a), Along(b), ahead));
            hole = new Vector3(Mathf.Floor(p.x) + .5f, start.y, Mathf.Floor(p.z) + .5f);
            onRoute = true;
            break;
        }
        a = b;
    }
    Expect(onRoute, "Initial route ended before the test site.");
    float floor = FloorHeight(hole);
    Expect(float.IsFinite(floor), "No terrain under the initial route.");
    hole.y = floor - .5f;
    var removed = new List<DestructedBlockData>();
    var nav = Pathfinder.Single.Navigator;
    int revision = nav.Revision;
    world.DestroyCylinder(hole, radius, 6, removed, false);
    Expect(removed.Count > 0 && nav.Revision > revision, "The cut did not reach the live navigation field.");

    // Follow the physical centre through every frame, including the delay before
    // collider updates. Measure swept segments so a slow frame cannot hide a crossing.
    var previous = Flat(rb.position);
    float nearest = float.MaxValue;
    int detourPlan = 0;
    await Until(() =>
    {
        Expect(SkatFleet.At(pad) == craft && craft.Driver.Seated && craft.Driver.Occupant == bot &&
            craft.Body.CanDrive, "Lost the vehicle or its driver en route.");
        var position = Flat(rb.position);
        var delta = position - previous;
        var t = Mathf.Clamp01(Vector2.Dot(Flat(hole) - previous, delta) / Mathf.Max(.000001f, delta.sqrMagnitude));
        nearest = Mathf.Min(nearest, Vector2.Distance(Flat(hole), previous + delta * t));
        previous = position;
        Expect(nearest >= radius, "The driver crossed the crater.");
        if (pilot.PointCount > 0)
        {
            end = pilot.Point(pilot.PointCount - 1);
            if (detourPlan == 0 && pilot.PlanCount > originalPlan && Along(rb.position) < Along(hole))
                detourPlan = pilot.PlanCount;
        }
        return Along(rb.position) > Along(hole) + radius + 8;
    }, "driving around the new crater");
    float depth = floor - FloorHeight(hole);
    Expect(detourPlan > originalPlan && depth >= 6, "No new route before passing the crater, or collider still intact.");

    await Until(() =>
    {
        Expect(craft.Driver.Seated && craft.Driver.Occupant == bot, "Driver left before reaching the citadel.");
        if (pilot.PointCount > 0) end = pilot.Point(pilot.PointCount - 1);
        return Mathf.Abs(rb.position.z - DesertConfrontationTerrain.ArenaCenterZ) < 48f &&
            Vector2.Distance(Flat(rb.position), Flat(end)) < 5f && craft.Motor.Speed < 1f;
    }, "stopping at the citadel");
    var arrived = rb.position;
    int plans = pilot.PlanCount;

    // Keep the seat intact. Loss of propulsion must make the bot leave voluntarily.
    foreach (int side in new[] { -1, 1 })
        craft.Damage(craft.transform.TransformPoint(side * 1.125f, .44f, 2.0625f), .66f);
    Expect(!craft.Body.CanDrive && craft.Body.DriverSeat && craft.Driver.Occupant == bot,
        "Expected a stranded vehicle with an intact occupied driver's seat.");
    await Until(() => !craft.Driver.Occupant && agent.enabled && capsule.enabled && walker.HasFooting,
        "returning to infantry after loss of propulsion");
    Expect(!VehicleSeat.For(bot) && !bot.IsStun && !bot.IsAnig && !walker.Sleep,
        "The driver did not resume normal movement.");
    return new { team = team.ToString(), damageEnds, walked, originalPlan, detourPlan, plans,
        hole = hole.ToString(), depth, removed = removed.Count, nearest, arrived = arrived.ToString(),
        progress = Along(arrived), dismounted = true, elapsed = Time.realtimeSinceStartup - started };
}
finally
{
    if (controls && scenario == "handoff") controls.MoveInput(Vector2.zero);
    foreach (var other in bots) if (other && other != bot) other.gameObject.SetActive(true);
    if (ai) ai.enabled = active;
}
