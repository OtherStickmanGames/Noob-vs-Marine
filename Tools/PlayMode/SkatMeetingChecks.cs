// Unity Pipeline script eval, fresh «Противостояние», three craft per team, before team selection.
// The trenches, starting positions and opposing tactical goals exist only in this Play Mode match.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

// sharedGoal uses the original ground. Other modes: narrow, singleLane, offset, crater, lateCrater, queue, blocked.
string scenario = "narrow";
bool sharedGoal = scenario == "sharedGoal";
bool singleLane = scenario == "singleLane";
bool swap = false;
bool crater = scenario == "crater" || scenario == "lateCrater";
var game = GameManager.Single;
var world = WorldGeneratorInit.Inst;
float began = Time.realtimeSinceStartup;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}
async Task Until(System.Func<bool> done, string stage)
{
    while (!done())
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - began < 75,
            "Interrupted or timed out during " + stage);
        await Task.Yield();
    }
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Start a fresh Confrontation match before choosing a team.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.At(0) && SkatFleet.At(1) && SkatFleet.At(2), "spawning");
var cars = new[] { SkatFleet.At(swap ? 1 : 0), SkatFleet.At(swap ? 0 : 1) };
var rb = cars.Select(c => c.GetComponent<Rigidbody>()).ToArray();
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var crew = cars.Select(c => bots.Where(q => q.team == c.Team && !q.IsAnig && !q.IsStun && !q.grenkaThrowing).Skip(2).First()).ToArray();
var pedestrian = bots.Last(q => !crew.Contains(q) && !q.IsAnig && !q.IsStun);
var third = SkatFleet.At(2).GetComponent<Rigidbody>();
var queue = new Vector3(265, 17.55f, 263);
var starts = new[] { new Vector3(226,17,259), new Vector3(274,17,259) };
int offset = scenario == "offset" ? 1 : 0;
starts[0].z += offset;
starts[1].z -= offset;
var wait = typeof(SkatDriver).GetField("waitUntil", flags);
var grace = typeof(SkatDriver).GetField("firstPickAt", flags);

try
{
    ai.enabled = false;
    foreach (var bot in bots) if (!crew.Contains(bot)) bot.gameObject.SetActive(false);
    // Keep the turning areas outside the passage in the four-column case.
    int halfWidth = singleLane ? 2 : 4 + offset;
    for (int x = 243; !sharedGoal && x < 257; x++)
    for (int z = 228; z < 290; z++)
        if (z < 259-halfWidth || z >= 259+halfWidth) world.DestroyCylinder(new Vector3(x+.5f,16.5f,z+.5f), 0, 4);
    for (int i = 0; i < 2; i++)
    {
        var pilot = cars[i].Pilot;
        var orders = typeof(SkatDriver).GetField("orders", flags).GetValue(pilot);
        var arena = orders.GetType().GetField("arena", flags).GetValue(orders);
        var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
        var goal = new Vector3(sharedGoal ? 250 : starts[1-i].x, 17, starts[i].z);
        for (int n = 0; n < zones.Length; n++) zones[n] = goal;
        rb[i].position = starts[i] + Vector3.up * .55f;
        rb[i].rotation = Quaternion.LookRotation(goal - starts[i]);
        var bot = crew[i];
        bot.GetComponent<PathfinderAgent>().StopNavigation();
        bot.IsShot = false;
        var walker = bot.GetComponent<MoveComponent>();
        walker.Jump = false;
        walker.Brake();
        bot.characterController.enabled = false;
        bot.transform.position = starts[i] + new Vector3(0,.2f,5);
        bot.characterController.enabled = true;
    }
    Physics.SyncTransforms();
    await Until(() => crew.All(q => q.GetComponent<MoveComponent>().HasFooting), "placing pedestrians");
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player, "joining");
    float joined = Time.time;
    // Synchronise departure only. Recruitment, steering, route repair and dismount belong to the bots.
    await Until(() =>
    {
        if (Time.time - joined > 6) throw new System.Exception(string.Join(" / ", crew.Select((q,i) =>
            q ? $"{q.transform.position} {q.isActiveAndEnabled} {q.IsShot} {q.IsStun} {q.GetComponent<MoveComponent>().HasFooting} {cars[i].Driver.Occupant} {cars[i].Driver.CheckEntry(q)}" : "gone")));
        foreach (var c in cars)
        {
            grace.SetValue(c.Pilot, 0f);
            wait.SetValue(c.Pilot, Time.time + .25f);
        }
        return cars.All(c => c.Driver.Seated);
    }, "boarding both drivers");
    for (int i = 0; i < 2; i++) Expect(cars[i].Driver.Occupant == crew[i], "Wrong driver");
    float departure = Time.time, sampleAt = 0, closest = float.PositiveInfinity;
    if (sharedGoal)
    {
        var meeting = typeof(SkatDriver).GetField("meeting", flags);
        var arrived = typeof(SkatDriver).GetField("arrivedAt", flags);
        var revision = Pathfinder.Single.Navigator.Revision;
        float met = -1, reached = -1;
        int waiting = -1;
        Vector3 bay = Vector3.zero;
        await Until(() =>
        {
            float t = Time.time - departure;
            // Stage the agreement before either driver's destination braking
            // can keep the two hulls outside the normal meeting threshold.
            if (met < 0 && meeting.GetValue(cars[0].Pilot) == null &&
                Vector3.Distance(rb[0].position, rb[1].position) < 16)
                System.Activator.CreateInstance(meeting.FieldType, cars[0].Pilot, cars[1].Pilot);
            bool paired = meeting.GetValue(cars[0].Pilot) != null;
            closest = Mathf.Min(closest, Vector3.Distance(rb[0].position, rb[1].position));
            Expect(cars.All(c => c.Driver.Seated) && Pathfinder.Single.Navigator.Revision == revision &&
                t < 14, $"Interrupted at {t:F2}, met {met:F2}, arrived {reached:F2} positions {rb[0].position} / {rb[1].position}.");
            if (paired && met < 0) met = t;
            for (int i = 0; i < 2 && waiting < 0; i++)
            {
                if (met < 0 || (float)arrived.GetValue(cars[i].Pilot) <= 0) continue;
                reached = t;
                waiting = 1-i;
                bay = rb[waiting].position;
                Expect(Mathf.Abs(bay.z - 259) > 4, "No actual yield before arrival.");
            }
            if (waiting < 0) return false;
            Expect(!paired || t - reached < .3f, "Still waiting for a parked leader.");
            return !paired && Vector3.Distance(rb[waiting].position, bay) > 1;
        }, "release at shared goal");
        Expect(closest > 5.3f, "Unsafe passing distance.");
        return new { scenario, met, reached, closest, waiting, resumedAfter = Time.time - departure - reached };
    }
    float[] best = { 0, 0 }, last = { 0, 0 }, delay = { 0, 0 };
    var log = new System.Text.StringBuilder();
    bool passed = false, staged = false, newHole = false;
    bool[] through = { false, false }, pulledOver = { false, false }, safe = { false, false };
    string[] result = new string[2];
    string Summary(int i) => $"{cars[i].Pilot.Order} {cars[i].Pilot.Destination}, plans {cars[i].Pilot.PlanCount}, longest delay {delay[i]:F1}s";
    await Until(() =>
    {
        float t = Time.time - departure;
        if (!staged && rb[0].position.x >= (singleLane ? 235 : 241) && rb[1].position.x <= (singleLane ? 265 : 259))
        {
            staged = true;
            if (scenario == "blocked")
                for (int x = 249; x < 252; x++)
                for (int z = 255; z < 263; z++)
                    world.DestroyCylinder(new Vector3(x+.5f,16.5f,z+.5f), 0, 4);
            if (scenario == "queue")
            {
                // A stationary third hull behind the east driver, offset to one side.
                // Infantry occupies the opposite shoulder. Keep the actual lane open.
                third.position = queue;
                third.rotation = Quaternion.LookRotation(Vector3.left);
                pedestrian.gameObject.SetActive(true);
                pedestrian.GetComponent<PathfinderAgent>().StopNavigation();
                pedestrian.GetComponent<MoveComponent>().Brake();
                pedestrian.characterController.enabled = false;
                pedestrian.transform.position = new Vector3(261, 17.2f, 253);
                pedestrian.characterController.enabled = true;
                Physics.SyncTransforms();
            }
        }
        if (crater && staged && !newHole && (scenario == "crater" || t > 2.9f))
        {
            world.DestroyCylinder(new Vector3(swap ? 239 : 261, 16.5f, swap ? 253 : 265), 2, 4);
            newHole = true;
        }
        closest = Mathf.Min(closest, Vector3.Distance(rb[0].position, rb[1].position));
        bool sample = t >= sampleAt;
        if (sample) { sampleAt = t + 1; log.Append($"\n{t:F1}s"); }
        for (int i = 0; i < 2; i++)
        {
            var p = rb[i].position;
            var pilot = cars[i].Pilot;
            float progress = (p.x - starts[i].x) * (1 - 2*i);
            if (newHole && i == (swap ? 0 : 1))
                Expect((p.z - 259) * (swap ? -1 : 1) < 1, "Turned into the new crater.");
            through[i] |= Mathf.Abs(p.x - 250) < 1 && Mathf.Abs(p.z - 259) < 1 + offset;
            pulledOver[i] |= Mathf.Abs(p.z - starts[i].z) > 5;
            delay[i] = Mathf.Max(delay[i], t - last[i]);
            if (progress > best[i] + 1) { best[i] = progress; last[i] = t; }
            if (sample) log.Append($"  {p.x:F1},{p.z:F1} v{cars[i].Motor.Speed:F1} {pilot.Order} #{pilot.PlanCount}");
            Expect(SkatFleet.At(swap ? 1-i : i) == cars[i] && !cars[i].Stuck && p.y > 17 && cars[i].Body.CanDrive,
                $"Car {i} fell or was retired at {p}. {log}");
            if (scenario == "blocked" && staged)
            {
                Expect(progress < 23, $"Car {i} crossed a missing deck.");
                if (!cars[i].Driver.Occupant && crew[i].characterController.enabled &&
                    crew[i].GetComponent<MoveComponent>().HasFooting && crew[i].transform.position.y > 16)
                {
                    safe[i] = true;
                    result[i] = "Dismounted on solid ground after closure. " + Summary(i);
                }
                if (pilot.Order == SkatOrder.Regroup && best[i] - progress > 4 && cars[i].Driver.Seated)
                {
                    safe[i] = true;
                    result[i] = "Returning to depot. " + Summary(i);
                }
                continue;
            }
            Expect(cars[i].Driver.Seated && cars[i].Driver.Occupant == crew[i],
                $"Driver {i} left at {p}, goal {pilot.Destination}. {log}");
            if (progress > 36 && result[i] == null) result[i] = Summary(i);
        }
        passed = scenario == "blocked" ? safe.All(b => b) : result.All(s => s != null);
        return passed || t > (singleLane ? 38 : 26);
    }, "crossing");
    Expect(staged && passed && closest > 5.3f && (scenario == "blocked" ||
        (through.All(b => b) && pulledOver[0] != pulledOver[1] && cars.All(c => c.Pilot.PlanCount <= 3))),
        $"Blocked or bypassed, min {closest:F2}. {Summary(0)} / {Summary(1)} {log}");
    if (scenario == "queue") Expect(pulledOver[0] && Vector3.Distance(queue, third.position) < .3f &&
        pedestrian && !pedestrian.IsAnig && pedestrian.transform.position.y > 16, "Queue displaced or wrong driver yielded. " + log);
    return new { scenario, swap, elapsed = Time.time - departure, closest, west = result[0], east = result[1], trace = log.ToString() };
}
finally
{
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
