// Unity Pipeline script eval --timeout 90, fresh «Противостояние» before team selection.
// Use a disposable match for each pad. The script never assigns a destination or steers.
using UnityEngine;
using Legacy.Vehicles;
using Legacy.Voxel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

const int pad = 0;
bool destroyZones = false;
var game = GameManager.Single;
float started = Time.realtimeSinceStartup;
SkatCraft craft = null;
Character driver = null;
bool underway = false;

void Expect(bool ok, string message)
{
    if (ok) return;
    if (craft && craft.Pilot)
        message += $" Vehicle {craft.transform.position}, speed {craft.Motor.Speed:F1}, " +
            $"seated {craft.Driver.Seated}, order {craft.Pilot.Order} #{craft.Pilot.OrdersIssued}, " +
            $"goal {craft.Pilot.Destination}, plans {craft.Pilot.PlanCount}.";
    throw new System.InvalidOperationException(message);
}

async Task Until(System.Func<bool> done, string stage)
{
    for (;;)
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - started < 85f,
            "Interrupted or timed out during " + stage + ".");
        if (underway)
            Expect(SkatFleet.At(pad) == craft && craft && craft.Body.CanDrive && craft.Driver.Seated &&
                craft.Driver.Occupant == driver && VehicleSeat.For(driver) == craft.Driver,
                "The original driver left the working vehicle during " + stage + ".");
        if (done()) return;
        await Task.Yield();
    }
}

float Distance(Vector3 a, Vector3 b) => Vector3.ProjectOnPlane(a - b, Vector3.up).magnitude;
int ground = LayerMask.GetMask("Ground");
void Stage(Character bot, Vector3 point)
{
    // Place only pedestrians. Ground height can differ on opposite sides of the map.
    point.y = DesertConfrontationTerrain.BaseArenaY + 6f;
    Expect(Physics.Raycast(point, Vector3.down, out var floor, 12f, ground,
        QueryTriggerInteraction.Ignore), "Could not place a pedestrian above the ground.");
    bot.gameObject.SetActive(true);
    bot.GetComponent<PathfinderAgent>().StopNavigation();
    bot.IsShot = false;
    var walker = bot.GetComponent<MoveComponent>();
    walker.Jump = false;
    walker.Brake();
    bot.characterController.enabled = false;
    bot.transform.position = floor.point + Vector3.up * .18f;
    bot.characterController.enabled = true;
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Start a fresh Confrontation match before choosing a team.");
int size = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.At(0) && SkatFleet.At(1), "spawning both teams");
craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
Expect(pilot && pilot.enabled && !craft.Occupied, "Expected a parked Skat with an empty driver's seat.");
var map = WorldGeneratorInit.Inst.maps[WorldGeneratorInit.MapIdx];
var home = (pad == 0 ? map.spawnTeamOne : map.spawnTeamTwo).position;
var other = (pad == 0 ? map.spawnTeamTwo : map.spawnTeamOne).position;
var axis = Vector3.ProjectOnPlane(other - home, Vector3.up).normalized;
var side = Vector3.Cross(Vector3.up, axis);
var team = craft.Team;
var opposite = team == Character.Team.One ? Character.Team.Two : Character.Team.One;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var available = bots.Where(q => q.characterController && !q.IsAnig && !q.IsStun && !q.grenkaThrowing).ToArray();
driver = available.First(q => q.team == team);
var group = available.Where(q => q.team == opposite).Take(3).ToArray();
var ally = available.First(q => q.team == team && q != driver);
Expect(group.Length == 3, "Missing opposing infantry.");

try
{
    // The player starts on the far base to activate the match. Keep every other
    // pedestrian absent until the driver has made two independent decisions.
    ai.enabled = false;
    foreach (var bot in bots) if (bot != driver) bot.gameObject.SetActive(false);
    var right = craft.transform.right;
    Stage(driver, craft.Driver.EntryPoint(rb.position + right * 5f) + right * 4f);
    Physics.SyncTransforms();
    await Until(() => driver.GetComponent<MoveComponent>().HasFooting, "staging the driver");
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(opposite);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player && game.player.Character.team == opposite && craft.Driver.Seated,
        "autonomous boarding");
    underway = true;
    await Until(() => pilot.OrdersIssued > 0 && pilot.PlanCount > 0 && craft.Motor.Speed > 3f, "first departure");
    int first = pilot.OrdersIssued;
    string firstOrder = pilot.Order.ToString();
    var firstGoal = pilot.Destination;
    await Until(() => Distance(rb.position, firstGoal) < 7f && craft.Motor.Speed < 1.5f, "first arrival");
    var arrived = rb.position;
    if (destroyZones)
    {
        // Leave the approach road intact. Break the supporting ground at every
        // prospective patrol stop, including each of its alternative positions.
        var orders = typeof(SkatDriver).GetField("orders", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(pilot);
        var arena = orders.GetType().GetField("arena", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(orders);
        var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
        var world = WorldGeneratorInit.Inst;
        foreach (var zone in zones.Skip(1))
            for (int x = -10; x <= 10; x += 10)
                world.DestroyCylinder(zone + Vector3.right * x - Vector3.up, 2, 6);
        await Until(() => pilot.Order.ToString() == "Regroup" && Distance(pilot.Destination, pilot.Home) < 12,
            "choosing the depot when the patrol stops are lost");
        await Until(() => Distance(rb.position, pilot.Home) < 12, "returning to the depot without dismounting");
        return new { team = team.ToString(), onBoard = craft.Driver.Seated, order = pilot.Order.ToString(),
            distance = Distance(rb.position, arrived), pilot.OrdersIssued, elapsed = Time.realtimeSinceStartup - started };
    }
    await Until(() => pilot.OrdersIssued > first && Distance(pilot.Destination, firstGoal) > 15f &&
        Distance(rb.position, arrived) > 8f && craft.Motor.Speed > 3f, "leaving for another objective");
    int second = pilot.OrdersIssued;
    string secondOrder = pilot.Order.ToString();
    var secondGoal = pilot.Destination;
    // Put both teams near an outpost away from the current patrol. No vehicle
    // command is issued and the combatants need not stand at the exact anchor.
    var outpost = home + axis * 87;
    Stage(ally, outpost + side * 7f);
    for (int i = 0; i < group.Length; i++)
        Stage(group[i], outpost + side * ((i - 1) * 3f));
    Physics.SyncTransforms();
    await Until(() => pilot.OrdersIssued > second && pilot.Order.ToString() == "Support" &&
        Distance(pilot.Destination, outpost) < 15f, "supporting a contested outpost");
    var supportGoal = pilot.Destination;
    int support = pilot.OrdersIssued;
    var startDistance = Distance(rb.position, supportGoal);
    await Until(() => Distance(rb.position, supportGoal) < startDistance - 10,
        "making progress towards allies");
    var reactingFrom = rb.position;
    Expect(Distance(reactingFrom, home) > 70f, "Driver still too close to home to check a tactical return.");

    // Stimulate the decision through real actors in GameManager.allPlayers. The
    // infantry spawn, not the vehicle pad, defines the location of the intrusion.
    for (int i = 0; i < group.Length; i++)
        Stage(group[i], home + axis * 30f + side * ((i - 1) * 3f));
    Physics.SyncTransforms();
    float alert = Time.time;
    await Until(() => group.All(q => q.characterController.isGrounded), "group landing at the base");
    await Until(() => pilot.OrdersIssued > support && pilot.Order.ToString() == "Defend" &&
        Distance(pilot.Destination, home) <= 60f,
        "switching to base defense");
    string defenseOrder = pilot.Order.ToString();
    var defenseGoal = pilot.Destination;
    float reaction = Time.time - alert;
    Expect(defenseOrder != secondOrder && Distance(secondGoal, defenseGoal) > 20f,
        "No tactical order change in response to the group.");
    await Until(() => Distance(rb.position, home) <= 60f && Distance(rb.position, defenseGoal) < 22f,
        "returning to cover the home base");
    return new { team = team.ToString(), firstOrder, firstGoal = firstGoal.ToString(), arrived = arrived.ToString(),
        secondOrder, secondGoal = secondGoal.ToString(), supportGoal = supportGoal.ToString(),
        reactingFrom = reactingFrom.ToString(), defenseOrder,
        defenseGoal = defenseGoal.ToString(), reaction, returned = rb.position.ToString(), pilot.OrdersIssued,
        sameDriver = true, elapsed = Time.realtimeSinceStartup - started };
}
finally
{
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
