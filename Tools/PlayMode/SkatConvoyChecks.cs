// Unity Pipeline script eval --timeout 120. Fresh «Противостояние», 3 vehicles/team, before joining.
// Even indices depart west, odd indices east. Each pair is one rank in the opposing columns.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

bool swap = false;
int perSide = 2; // 2 or 3
int spacing = 18; // Centre-to-centre, use 11 to test a close follower.
const int x0 = 250, z0 = 154, floor = 13;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
var game = GameManager.Single;
float began = Time.realtimeSinceStartup;
var trace = new System.Text.StringBuilder();

void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message + trace);
}
async Task Until(System.Func<bool> done, string stage)
{
    while (!done())
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - began < 110,
            "Interrupted or timed out during " + stage);
        await Task.Yield();
    }
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0 && (perSide == 2 || perSide == 3), "Expected fresh Confrontation.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.At(5), "spawning three vehicles per side");
int count = 2 * perSide;
int Pad(int i) => swap ? i ^ 1 : i;
int Sign(int i) => (i & 1) == 0 ? 1 : -1;
var ids = Enumerable.Range(0, count).ToArray();
var cars = ids.Select(i => SkatFleet.At(Pad(i))).ToArray();
var rb = cars.Select(c => c.GetComponent<Rigidbody>()).ToArray();
var hull = cars.Select(c => c.GetComponentsInChildren<BoxCollider>()).ToArray();
var starts = ids.Select(i => new Vector3(x0 - Sign(i) * (24 + spacing * (i/2)), floor, z0)).ToArray();
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var crew = ids.Select(i => bots.Where(q => q.team == cars[i].Team && !q.IsAnig && !q.IsStun &&
    !q.grenkaThrowing).Skip(2 + i/2).First()).ToArray();
var wait = typeof(SkatDriver).GetField("waitUntil", flags);
var grace = typeof(SkatDriver).GetField("firstPickAt", flags);
var meeting = typeof(SkatDriver).GetField("meeting", flags);
var phase = meeting?.FieldType.GetField("phase", flags);

bool DeckReady()
{
    int ground = LayerMask.GetMask("Ground");
    for (int x = -88; x <= 88; x += 4)
        if (!Physics.Raycast(new Vector3(x0+x, floor+9, z0), Vector3.down, out var hit, 12, ground,
            QueryTriggerInteraction.Ignore) || Mathf.Abs(hit.point.y - floor) > .05f) return false;
    return true;
}

try
{
    ai.enabled = false;
    foreach (var bot in bots) if (!crew.Contains(bot)) bot.gameObject.SetActive(false);
    // Cut a level road on the desert approach, with 14-block shoulders and one eight-wide crossing.
    // Leave enough room past both exits for even the last vehicle to clear a returning driver.
    for (int x = -94; x < 94; x++)
    for (int z = -14; z < 14; z++)
    {
        bool trench = x >= -7 && x < 7 && (z < -4 || z >= 4);
        WorldGeneratorInit.Inst.DestroyCylinder(new Vector3(x0+x+.5f, floor+2.5f, z0+z+.5f), 0, trench ? 7 : 2);
    }
    await Until(DeckReady, "waiting for terrain colliders");
    foreach (int i in ids)
    {
        var pilot = cars[i].Pilot;
        var orders = typeof(SkatDriver).GetField("orders", flags).GetValue(pilot);
        var arena = orders.GetType().GetField("arena", flags).GetValue(orders);
        var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
        // The last through driver must pass even the rearmost bay before parking.
        // A* can finish four blocks short and the motor stops another two before that.
        var goal = new Vector3(x0 + Sign(i) * (84 - 14 * (i/2)), floor, z0);
        for (int j = 0; j < zones.Length; j++) zones[j] = goal;
        rb[i].position = starts[i] + Vector3.up * .55f;
        rb[i].rotation = Quaternion.LookRotation(Vector3.right * Sign(i));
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
    await Until(() => crew.All(q => q.GetComponent<MoveComponent>().HasFooting), "placing crews");
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player, "joining");
    float joined = Time.time;
    await Until(() =>
    {
        if (Time.time - joined > 8) throw new System.Exception("Boarding: " + string.Join(" / ", ids.Select(i =>
            $"{i}: {cars[i].Driver.Occupant}, crew {crew[i].transform.position}, entry {cars[i].Driver.CheckEntry(crew[i])}")));
        foreach (var c in cars)
        {
            grace.SetValue(c.Pilot, 0f);
            wait.SetValue(c.Pilot, Time.time + .25f);
        }
        return cars.All(c => c.Driver.Seated);
    }, "boarding");

    // Only observe from here. No scripted steering, stops, reservations, retries or movement.
    float departure = Time.time, sampleAt = 0, closest = float.PositiveInfinity;
    bool movingTogether = false;
    var crossed = new bool[count];
    var best = new float[count];
    var last = new float[count];
    var delay = new float[count];
    var cleared = new float[count];
    await Until(() =>
    {
        float t = Time.time - departure;
        bool sample = t >= sampleAt;
        if (sample) { sampleAt = t + 1; trace.Append($"\n{t:F1}"); }
        bool moving = true, done = true;
        foreach (int i in ids)
        {
            var c = cars[i];
            var p = rb[i].position;
            float along = (p.x - x0) * Sign(i);
            float advance = (p.x - starts[i].x) * Sign(i);
            moving &= advance > 2 && along < 0 && rb[i].linearVelocity.x * Sign(i) > 2;
            crossed[i] |= Mathf.Abs(along) < 1 && Mathf.Abs(p.z - z0) < 1;
            if (cleared[i] == 0)
            {
                delay[i] = Mathf.Max(delay[i], t - last[i]);
                if (advance > best[i] + 1) { best[i] = advance; last[i] = t; }
                if (crossed[i] && along > 14) cleared[i] = t;
            }
            done &= cleared[i] > 0;
            if (sample)
            {
                var pair = meeting?.GetValue(c.Pilot);
                var state = pair == null ? c.Pilot.Order.ToString() : phase?.GetValue(pair)?.ToString() ?? "meeting";
                trace.Append($"  {i}({p.x-x0:F1},{p.z-z0:F1}) {c.Motor.Speed:F1} {state}#{c.Pilot.PlanCount}");
            }
            if (SkatFleet.At(Pad(i)) != c || c.Stuck || p.y < floor || !c.Body.CanDrive ||
                !c.Driver.Seated || c.Driver.Occupant != crew[i])
                throw new System.Exception($"Car {i} lost vehicle or driver at {p}, goal {c.Pilot.Destination}." + trace);
            for (int j = 0; j < i; j++)
            {
                float gap = Vector3.Distance(p, rb[j].position);
                closest = Mathf.Min(closest, gap);
                if (gap > 7) continue;
                foreach (var a in hull[i])
                foreach (var b in hull[j])
                    if (a.enabled && b.enabled && Physics.ComputePenetration(a, a.transform.position,
                        a.transform.rotation, b, b.transform.position, b.transform.rotation, out _, out float depth) &&
                        depth > .05f) throw new System.Exception($"Contact {i}/{j} depth {depth:F2}." + trace);
            }
        }
        movingTogether |= moving;
        return done || t > 45;
    }, "passing");
    Expect(movingTogether && cleared.All(v => v > 0), "Failed departure, deadlock or bypass.");
    return new { perSide, swap, spacing, movingTogether, closest, elapsed = Time.time - departure,
        cars = ids.Select(i => $"{i}: cleared {cleared[i]:F1}s, delay {delay[i]:F1}s, plans {cars[i].Pilot.PlanCount}").ToArray(),
        trace = trace.ToString() };
}
finally
{
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
