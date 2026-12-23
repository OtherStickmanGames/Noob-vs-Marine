// Unity Pipeline script eval --timeout 120. Fresh «Противостояние» before team selection.
// Stock pads, tactical zones and player priorities. Only the terrain changes after departure.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

bool homeOnly = false;
const int pad = 0; // Repeat with 1 in a fresh match.
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
var game = GameManager.Single;
float began = Time.realtimeSinceStartup;
var trace = new System.Text.StringBuilder();
void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message + trace);
}
async Task Until(System.Func<bool> ready, string stage)
{
    while (!ready())
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - began < 110,
            "Interrupted or timed out during " + stage);
        await Task.Yield();
    }
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Start a fresh Confrontation match before choosing a team.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.At(pad), "spawning");
var world = WorldGeneratorInit.Inst;
var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var orders = typeof(SkatDriver).GetField("orders", flags).GetValue(pilot);
var arena = orders.GetType().GetField("arena", flags).GetValue(orders);
var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var bot = bots.First(q => q.team == craft.Team && !q.IsAnig && !q.IsStun && !q.grenkaThrowing);
var home = pilot.Home;
var forward = pad == 0 ? Vector3.forward : Vector3.back;
float Along(Vector3 p) => Vector3.Dot(p - home, forward);
float Distance(Vector3 a, Vector3 b) => Vector3.ProjectOnPlane(a - b, Vector3.up).magnitude;
// At 103 blocks from home the cut isolates the citadel but leaves three native outposts.
// At 56 blocks all tactical zones are on the far side, with the depot behind the driver.
int bank = homeOnly ? 56 : 103;
var local = zones.Where(z => Along(z) < bank).ToArray();
Expect(local.Length == (homeOnly ? 0 : 3), "Unexpected layout of tactical zones.");
try
{
    ai.enabled = false;
    foreach (var other in bots) if (other != bot) other.gameObject.SetActive(false);
    bot.GetComponent<PathfinderAgent>().StopNavigation();
    bot.IsShot = false;
    var walker = bot.GetComponent<MoveComponent>();
    walker.Jump = false;
    walker.Brake();
    var right = craft.transform.right;
    bot.characterController.enabled = false;
    bot.transform.position = craft.Driver.EntryPoint(home + right * 5) + right * 4 + Vector3.up * .2f;
    bot.characterController.enabled = true;
    Physics.SyncTransforms();
    await Until(() => walker.HasFooting, "landing near the vehicle");
    var opposite = pad == 0 ? Character.Team.Two : Character.Team.One;
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(opposite);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => craft.Driver.Seated && Along(rb.position) > 32 && craft.Motor.Speed > 3,
        "autonomous departure");
    var cutAt = rb.position;
    var firstGoal = pilot.Destination;
    int plans = pilot.PlanCount;
    Expect(craft.Driver.Occupant == bot && pilot.Order == SkatOrder.Advance &&
        pilot.PointCount > 0 && Along(pilot.Point(pilot.PointCount - 1)) > bank + 8 &&
        Along(cutAt) < bank - 12, "Need a moving driver with a confirmed route across the cut.");

    // Sever the entire map, not just the driver's original road. Terrain block x lives at world x-1.
    var nav = Pathfinder.Single.Navigator;
    int revision = nav.Revision;
    int z0 = Mathf.RoundToInt(home.z) + (pad == 0 ? bank : -bank - 8);
    for (int z = z0; z < z0 + 8; z++)
    for (int x = -1; x < world.MapWidth - 1; x++)
        world.DestroyCylinder(new Vector3(x + .5f, 25.5f, z + .5f), 0, 24);
    if (homeOnly)
    {
        // Remove the target pads and both alternate approaches exactly as in SkatOrdersChecks.
        foreach (var zone in zones)
            for (int dx = -10; dx <= 10; dx += 10)
                world.DestroyCylinder(zone + Vector3.right * dx - Vector3.up, 2, 6);
        world.DestroyCylinder(zones[0] - forward * 27 - Vector3.up, 2, 6);
    }
    Expect(nav.Revision > revision, "The bridge cut did not reach the live terrain.");
    for (int x = 4; x < world.MapWidth - 5; x++)
        Expect((nav.field.Blocks(x, z0 + 4) & SurfaceField.Range(1, 50)) == 0, "A land crossing remains.");

    float cutTime = Time.time, nextSample = 0, resumed = -1, closestEdge = float.PositiveInfinity;
    float parkedAt = -1;
    await Until(() =>
    {
        float t = Time.time - cutTime;
        var p = rb.position;
        float margin = bank - Along(p);
        closestEdge = Mathf.Min(closestEdge, margin);
        if (t >= nextSample)
        {
            nextSample = t + 1;
            trace.Append($"\n{t:F1}s {p} v{craft.Motor.Speed:F1} {pilot.Order} -> {pilot.Destination} #{pilot.PlanCount}");
        }
        Expect(SkatFleet.At(pad) == craft && craft.Body.CanDrive && !craft.Stuck &&
            craft.Driver.Seated && craft.Driver.Occupant == bot && VehicleSeat.For(bot) == craft.Driver,
            "Driver abandoned a working vehicle despite a reachable objective.");
        Expect(margin > 3 && p.y > home.y - 3, "Crossed the cut or fell below the approach.");
        Expect(t < 40, "Did not reach an available goal after the collapse.");
        bool assigned = homeOnly
            ? pilot.Order == SkatOrder.Regroup && Distance(pilot.Destination, home) < 1
            : (pilot.Order == SkatOrder.Patrol || pilot.Order == SkatOrder.Support || pilot.Order == SkatOrder.Advance)
                && local.Any(z => Distance(z, pilot.Destination) < 11);
        if (assigned && pilot.PlanCount > plans && craft.Motor.Speed > 2 && Distance(cutAt, p) > 6 && resumed < 0)
            resumed = t;
        bool stopped = assigned && resumed >= 0 && Distance(p, pilot.Destination) < 7 && craft.Motor.Speed < .5f;
        if (!stopped) parkedAt = -1;
        else if (parkedAt < 0) parkedAt = t;
        return parkedAt >= 0 && t - parkedAt > .4f;
    }, "stopping at the new goal");
    return new { pad, homeOnly, firstGoal = firstGoal.ToString(), cutAt = cutAt.ToString(), bank,
        resumed, elapsed = Time.time - cutTime, closestEdge, order = pilot.Order.ToString(),
        goal = pilot.Destination.ToString(), stopped = rb.position.ToString(), pilot.PlanCount,
        pilot.OrdersIssued, sameDriver = true, trace = trace.ToString() };
}
finally
{
    foreach (var other in bots) if (other && other != bot) other.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
