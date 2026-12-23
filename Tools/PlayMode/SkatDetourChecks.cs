// Unity Pipeline script eval --timeout 90. Fresh «Противостояние», before team selection.
// Keep the original bot in control while the direct road collapses after departure.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

bool swap = false;
bool blocked = false;
bool lostStop = false; // The goal and both normal drop-offs are also cratered.
const int x0 = 250, z0 = 154, floor = 13;
int sign = swap ? -1 : 1, pad = swap ? 1 : 0;
int lane = z0 + sign * 7;
var start = new Vector3(x0 - sign * 48, floor, z0);
var goal = new Vector3(x0 + sign * 48, floor, z0);
var game = GameManager.Single;
float began = Time.realtimeSinceStartup;
var trace = new System.Text.StringBuilder();
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
void Expect(bool ok, string reason)
{
    if (!ok) throw new System.InvalidOperationException(reason + trace);
}
async Task Until(System.Func<bool> done, string stage)
{
    while (!done())
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - began < 80,
            "Interrupted or timed out during " + stage);
        await Task.Yield();
    }
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Expected a fresh Confrontation match.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.At(pad), "initialising fleet");
var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var driver = bots.Where(q => q.team == craft.Team && !q.IsAnig && !q.IsStun && !q.grenkaThrowing).Skip(2).First();
var walker = driver.GetComponent<MoveComponent>();
var world = WorldGeneratorInit.Inst;
int ground = LayerMask.GetMask("Ground");
float Along() => (rb.position.x - x0) * sign;
bool DeckReady()
{
    for (int x = -52; x <= 52; x += 4)
    foreach (int z in new[] { z0, lane })
        if (!Physics.Raycast(new Vector3(x0+x, floor+8, z), Vector3.down, out var hit, 12, ground,
            QueryTriggerInteraction.Ignore) || Mathf.Abs(hit.point.y - floor) > .05f) return false;
    return true;
}
try
{
    ai.enabled = false;
    foreach (var bot in bots) if (bot != driver) bot.gameObject.SetActive(false);
    // The surrounding moat rules out a path around the ends or back to the home pad.
    for (int x = -64; x < 64; x++)
    for (int z = -24; z < 24; z++)
    {
        bool edge = x < -58 || x >= 58 || z < -18 || z >= 18;
        world.DestroyCylinder(new Vector3(x0+x+.5f, floor+2.5f, z0+z+.5f), 0, edge ? 7 : 2);
    }
    await Until(DeckReady, "levelling the road");
    var orders = typeof(SkatDriver).GetField("orders", flags).GetValue(pilot);
    var arena = orders.GetType().GetField("arena", flags).GetValue(orders);
    var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
    for (int i = 0; i < zones.Length; i++) zones[i] = goal;
    rb.position = start + Vector3.up * .55f;
    rb.rotation = Quaternion.LookRotation(Vector3.right * sign);
    driver.GetComponent<PathfinderAgent>().StopNavigation();
    driver.IsShot = false;
    walker.Jump = false;
    walker.Brake();
    driver.characterController.enabled = false;
    driver.transform.position = start + new Vector3(0, .2f, 5);
    driver.characterController.enabled = true;
    Physics.SyncTransforms();
    await Until(() => walker.HasFooting, "placing infantry");
    var opposite = swap ? Character.Team.One : Character.Team.Two;
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(opposite);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => craft.Driver.Seated && pilot.PlanCount > 0 && Along() > -40 && craft.Motor.Speed > 6,
        "autonomous boarding and departure");
    var cutAt = rb.position;
    int before = pilot.PlanCount;
    Expect(craft.Driver.Occupant == driver && Along() < -27 && Mathf.Abs(cutAt.z - z0) < .5f &&
        pilot.Destination == goal, $"Unexpected initial trip at {cutAt} to {pilot.Destination}.");

    // The eight surviving columns admit one integer centre, seven blocks off the
    // original line. A search stepping three blocks from Z=154 cannot sample it.
    for (int x = x0-7; x < x0+7; x++)
    for (int z = z0-18; z < z0+18; z++)
        if (blocked || z < lane-4 || z >= lane+4)
            world.DestroyCylinder(new Vector3(x+.5f, floor-.5f, z+.5f), 0, 4);
    if (lostStop)
        for (int dx = -10; dx <= 10; dx += 10)
            world.DestroyCylinder(goal + Vector3.right * dx - Vector3.up * .5f, 3, 4);
    var field = Pathfinder.Single.Navigator.field;
    for (int x = x0-7; x < x0+7; x++)
    for (int z = z0-18; z < z0+18; z++)
        Expect(((field.Blocks(x,z) & (1UL << (floor-1))) != 0) == (!blocked && z >= lane-4 && z < lane+4),
            $"Unexpected road at {x}/{z}.");

    float cut = Time.time, sampleAt = 0, longest = 0, last = 0, best = Along(), crossed = -1;
    bool safeExit = false;
    await Until(() =>
    {
        float t = Time.time - cut;
        Expect(craft && SkatFleet.At(pad) == craft && craft.Body.CanDrive && rb.position.y >= floor,
            "Vehicle lost, disabled or fell into the trench.");
        float progress = Along();
        if (progress > best + 1) { best = progress; last = t; }
        longest = Mathf.Max(longest, t - last);
        if (t >= sampleAt)
        {
            sampleAt = t + 1;
            trace.Append($"\n{t:F1}s {rb.position} v{craft.Motor.Speed:F1} {pilot.Order}->{pilot.Destination}" +
                $" plans={pilot.PlanCount} points={pilot.PointCount} next={pilot.NextPoint} seated={craft.Driver.Seated}");
        }
        Expect(t < 35, "No resolution within 35 seconds.");
        if (blocked)
        {
            Expect(progress < -7, "Entered the collapsed span.");
            safeExit = !craft.Driver.Occupant && driver && !driver.IsAnig && driver.characterController.enabled &&
                walker.HasFooting && driver.transform.position.y > floor - .5f;
            return safeExit;
        }
        Expect(craft.Driver.Seated && craft.Driver.Occupant == driver && !driver.IsAnig,
            $"Driver left a working vehicle {t:F1}s after the cut despite a passage at Z={lane}.");
        if (Mathf.Abs(progress) < 7)
            Expect(Mathf.Abs(rb.position.z - lane) <= 1, "Departed the surviving road.");
        if (crossed < 0 && Mathf.Abs(progress) < 1) crossed = t;
        if (lostStop)
            return progress > 35 && Vector3.Distance(rb.position, goal) < 13 &&
                craft.Motor.Speed < .5f && pilot.Order == SkatOrder.Patrol;
        return progress > 30;
    }, "routing around the cut");
    Expect(blocked ? safeExit : crossed >= 0 && pilot.PlanCount > before,
        "Missing safe dismount or no replanned route through the offset crossing.");
    return new { swap, blocked, lostStop, lane, cutAt = cutAt.ToString(), crossed, elapsed = Time.time-cut, longest,
        before, plans = pilot.PlanCount, safeExit, trace = trace.ToString() };
}
finally
{
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
