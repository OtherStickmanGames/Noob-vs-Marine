// Unity Pipeline script eval --timeout 60. Fresh «Без Вариантов» or «Холод» before choosing a team.
// Both bots start at the infantry spawns. No seat requests, route overrides or terrain edits.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

float started = Time.realtimeSinceStartup;
int mapIndex = WorldGeneratorInit.MapIdx;
var game = GameManager.Single;
void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}

async Task Until(System.Func<bool> done, string stage)
{
    while (!done())
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - started < 55f,
            "Interrupted or timed out during " + stage + ".");
        await Task.Yield();
    }
}

float Distance(Vector3 a, Vector3 b) => Vector3.ProjectOnPlane(a - b, Vector3.up).magnitude;
Expect(Application.isPlaying && (mapIndex == 0 || mapIndex == 1) && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Use a fresh Gorge or Glacier match before joining a team.");
int size = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.Count > 0 &&
    Enumerable.Range(0, SkatFleet.Count).All(i => SkatFleet.At(i)), "spawning teams and remote vehicles");
var map = WorldGeneratorInit.Inst.maps[mapIndex];
var spawns = new[] { map.spawnTeamOne.position, map.spawnTeamTwo.position };
int offset = SkatFleet.Count > 2 ? 2 : 0;
var craft = new[] { SkatFleet.At(offset), SkatFleet.At(offset + 1) };
var otherPilots = Enumerable.Range(0, SkatFleet.Count).Select(SkatFleet.At)
    .Where(c => !craft.Contains(c) && c.Pilot.enabled).Select(c => c.Pilot).ToArray();
var bodies = craft.Select(c => c.GetComponent<Rigidbody>()).ToArray();
var parked = bodies.Select(b => b.position).ToArray();
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var drivers = new Character[2];
var spacing = new float[2];
var walked = new float[2];
var drove = new float[2];
var seatedAt = new float[2];
var peakSpeed = new float[2];
var midway = new bool[2];
var boarding = new bool[2];
var previous = new Vector3[2];
var initialGoal = new Vector3[2];
var leftFirstStop = new bool[2];
for (int i = 0; i < 2; i++)
{
    var team = i == 0 ? Character.Team.One : Character.Team.Two;
    var pilot = craft[i].Pilot;
    Expect(craft[i].Team == team && !craft[i].Occupied && pilot && pilot.enabled && pilot.Remote,
        "Missing remote vehicle for " + team);
    spacing[i] = Distance(parked[i], spawns[i]);
    Expect(Distance(pilot.InfantrySpawn, spawns[i]) < 1f && Distance(pilot.Home, parked[i]) < 1f &&
        spacing[i] > 35f, $"Bad depot for {team}: spawn {spawns[i]}, home {pilot.Home}, actual {parked[i]}.");
    drivers[i] = bots.First(q => q.team == team && q.characterController && !q.IsStun && !q.IsAnig && !q.grenkaThrowing);
}

try
{
    // Isolate recruitment from ordinary infantry decisions. Leave gravity, collisions,
    // both approach controllers and the vehicle physics in charge of actual movement.
    ai.enabled = false;
    foreach (var pilot in otherPilots) pilot.enabled = false;
    foreach (var bot in bots) if (bot != drivers[0] && bot != drivers[1]) bot.gameObject.SetActive(false);
    for (int i = 0; i < 2; i++)
    {
        var bot = drivers[i];
        bot.GetComponent<PathfinderAgent>().StopNavigation();
        var motor = bot.GetComponent<MoveComponent>();
        motor.Jump = false;
        motor.Brake();
        bot.IsShot = false;
        bot.characterController.enabled = false;
        bot.transform.position = new Vector3(spawns[i].x, 7.2f, spawns[i].z);
        bot.characterController.enabled = true;
    }
    Physics.SyncTransforms();
    await Until(() => drivers.All(bot => bot.GetComponent<MoveComponent>().HasFooting), "landing both pedestrians");
    for (int i = 0; i < 2; i++)
    {
        previous[i] = drivers[i].transform.position;
        Expect(Distance(previous[i], spawns[i]) < 1f && !craft[i].Occupied, "Unexpected departure before joining.");
    }
    float joinedAt = Time.time;
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player && game.player.Character.team == Character.Team.One, "joining the first team");

    // Observe both sides every frame since the team with a player can wait for them
    // at its vehicle while the other driver has already left the depot.
    while (!leftFirstStop[0] || !leftFirstStop[1])
    {
        for (int i = 0; i < 2; i++)
        {
            if (leftFirstStop[i]) continue;
            var bot = drivers[i];
            var c = craft[i];
            Expect(Application.isPlaying && game && !game.GameComplete && c && SkatFleet.At(i + offset) == c &&
                bot && !bot.IsAnig && !bot.IsStun && c.Body.CanDrive, "Lost the match, vehicle or driver.");
            var seat = c.Driver;
            var p = bot.transform.position;
            if (Time.realtimeSinceStartup - started >= 55f)
                throw new System.InvalidOperationException($"Depot {i} timed out. Bot {p}, walked {walked[i]:F1}, " +
                    $"vehicle {bodies[i].position}, home {parked[i]}, driven {drove[i]:F1}, seated {seat.Seated}, " +
                    $"order {c.Pilot.Order} #{c.Pilot.OrdersIssued}, goal {c.Pilot.Destination}.");
            if (!seat.Occupant)
            {
                Expect(!boarding[i] && bot.characterController.enabled && Distance(parked[i], bodies[i].position) < 1f,
                    "Driver left prematurely or the empty vehicle moved.");
                walked[i] += Distance(previous[i], p);
                previous[i] = p;
                float remaining = Distance(p, parked[i]);
                if (remaining > spacing[i] * .3f && remaining < spacing[i] * .7f) midway[i] = true;
                continue;
            }
            Expect(seat.Occupant == bot && VehicleSeat.For(bot) == seat && !seat.Exiting,
                "Wrong occupant or interrupted boarding.");
            if (!boarding[i])
            {
                Expect(seat.Boarding && midway[i] && walked[i] >= spacing[i] - 5f &&
                    Distance(previous[i], parked[i]) < 5f, "No continuous walk from the infantry spawn to the seat.");
                boarding[i] = true;
            }
            if (!seat.Seated) continue;
            Expect(c.Pilot.Order != SkatOrder.Regroup && c.Pilot.PlanCount <= 10,
                $"Unexpected retreat or repeated replanning on an intact road at {bodies[i].position}.");
            if (seatedAt[i] == 0) seatedAt[i] = Time.time - joinedAt;
            peakSpeed[i] = Mathf.Max(peakSpeed[i], c.Motor.Speed);
            drove[i] = Mathf.Max(drove[i], Distance(bodies[i].position, parked[i]));
            if (c.Pilot.OrdersIssued == 1 && c.Pilot.PointCount > 0)
                initialGoal[i] = c.Pilot.Point(c.Pilot.PointCount - 1);
            if (c.Pilot.OrdersIssued >= 2 && c.Pilot.PointCount > 0 && c.Motor.Speed > 3f &&
                initialGoal[i] != Vector3.zero && Distance(bodies[i].position, initialGoal[i]) > 8f &&
                Distance(c.Pilot.Destination, initialGoal[i]) > 15f && drove[i] >= 30f)
                leftFirstStop[i] = true;
            if (drove[i] >= 30f)
                Expect(c.Pilot.OrdersIssued > 0 && peakSpeed[i] > 3f && !bot.characterController.enabled,
                    "Expected an order and sustained physical driving after boarding.");
        }
        await Task.Yield();
    }
    return new { mapIndex, firstDepot = parked[0].ToString(), secondDepot = parked[1].ToString(),
        spacing, walked, seatedAt, drove, peakSpeed, leftFirstStop, firstOrder = craft[0].Pilot.Order.ToString(),
        secondOrder = craft[1].Pilot.Order.ToString(), elapsed = Time.realtimeSinceStartup - started };
}
finally
{
    foreach (var pilot in otherPilots) if (pilot) pilot.enabled = true;
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
