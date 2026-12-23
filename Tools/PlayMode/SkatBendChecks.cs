// Unity Pipeline script eval --timeout 120. Fresh «Противостояние», before team selection.
// Each run edits the world. Use a new Play Mode session for the next variant.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Clock = System.Diagnostics.Stopwatch;

bool swap = false;         // Approach from the opposite end.
bool pinched = false;      // A two-column link cannot support a three-block hull.
bool cutAfterTurn = false; // Remove the far road while the driver is between the turns.
bool measureFleet = false; // Six real route instances before boarding, not six moving vehicles.
bool severed = false;
const int x0 = 250, z0 = 157, floor = 13, halfDepth = 14, moat = 6;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
int sign = swap ? -1 : 1, pad = swap ? 1 : 0;
var start = new Vector3(x0 - sign * 48, floor, z0);
var goal = new Vector3(x0 + sign * 48, floor, z0);
var game = GameManager.Single;
var trace = new System.Text.StringBuilder();
float began = Time.realtimeSinceStartup;
void Expect(bool ok, string reason)
{
    if (!ok) throw new System.InvalidOperationException(reason + trace);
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
// Cell (0,0) has its centre at (250.5,157.5). Straight runs are 5 wide.
// Each 7x7 elbow fits an in-place pivot (diameter sqrt(45)), but no 8x8
// turning square fits anywhere between the two aprons.
bool Road(int x, int z)
{
    if (x < -58 || x >= 58 || z < -halfDepth || z >= halfDepth) return false;
    if (Mathf.Abs(x) > 18) return true;
    if (severed && x*sign >= 9 && x*sign <= 11) return false;
    if (Mathf.Abs(x) <= 3 && Mathf.Abs(Mathf.Abs(z) - 6) <= 3) return true;
    if (Mathf.Abs(z) <= 2) return pinched ? x == -1 || x == 0 : Mathf.Abs(x) <= 2;
    return x < 0 && Mathf.Abs(z + 6) <= 2 || x > 0 && Mathf.Abs(z - 6) <= 2;
}
double Percentile(System.Collections.Generic.List<double> samples, float p)
{
    samples.Sort();
    return samples[Mathf.CeilToInt(samples.Count * p) - 1];
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Expected a fresh Confrontation match.");
Expect(!cutAfterTurn || (!pinched && !measureFleet), "The second collapse requires an initially passable road and a driver.");
Expect(!measureFleet || SkatFleet.Count == 0 || SkatFleet.Count == 6, "Use three Skats per team for timing.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.At(pad) &&
    (!measureFleet || (SkatFleet.Count == 6 && Enumerable.Range(0, 6).All(i => SkatFleet.At(i)))), "initialising fleet");
var world = WorldGeneratorInit.Inst;
var nav = Pathfinder.Single.Navigator;
int ground = LayerMask.GetMask("Ground");
bool DeckReady()
{
    for (int x = -52; x <= 52; x += 4)
    for (int z = -6; z <= 6; z += 6)
        if (!Physics.Raycast(new Vector3(x0+x, floor+8, z0+z), Vector3.down, out var hit, 12, ground,
            QueryTriggerInteraction.Ignore) || Mathf.Abs(hit.point.y - floor) > .05f) return false;
    return true;
}
void CutRoad()
{
    for (int x = -18; x <= 18; x++)
    for (int z = -halfDepth; z < halfDepth; z++)
        if (!Road(x,z)) world.DestroyCylinder(new Vector3(x0+x+.5f, floor-.5f, z0+z+.5f), 0, 4);
    for (int x = -18; x <= 18; x++)
    for (int z = -halfDepth; z < halfDepth; z++)
    {
        bool supported = (nav.field.Blocks(x0+x,z0+z) & (1UL << (floor-1))) != 0;
        if (supported != Road(x,z)) Expect(false, $"Unexpected terrain at {x0+x}/{z0+z}.");
    }
}

var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var driver = bots.Where(q => q.team == craft.Team && !q.IsAnig && !q.IsStun && !q.grenkaThrowing).Skip(2).First();
var walker = driver.GetComponent<MoveComponent>();
float Along() => (rb.position.x - x0 - .5f) * sign;
try
{
    ai.enabled = false;
    foreach (var bot in bots) if (measureFleet || bot != driver) bot.gameObject.SetActive(false);
    // The moat prevents alternate routes. Keep cuts at Z=137..176 so the
    // gatehouse at 126..136 and the ruins at 180..188 do not fall onto the road.
    for (int x = -64; x < 64; x++)
    {
        for (int z = -halfDepth-moat; z < halfDepth+moat; z++)
        {
            bool edge = x < -58 || x >= 58 || z < -halfDepth || z >= halfDepth;
            world.DestroyCylinder(new Vector3(x0+x+.5f, floor+2.5f, z0+z+.5f), 0, edge ? 7 : 2);
        }
        if ((x & 7) == 7) await Task.Yield();
    }
    await Until(DeckReady, "levelling the deck");
    if (measureFleet)
    {
        CutRoad();
        var field = typeof(SkatDriver).GetField("route", flags);
        var routes = Enumerable.Range(0, 6).Select(i => field.GetValue(SkatFleet.At(i).Pilot)).ToArray();
        var type = field.FieldType;
        var begin = routes.Select(r => (System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>)
            type.GetMethod("Begin").CreateDelegate(typeof(System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>), r)).ToArray();
        var advance = routes.Select(r => (System.Action<SurfaceNavigator>)
            type.GetMethod("Advance").CreateDelegate(typeof(System.Action<SurfaceNavigator>), r)).ToArray();
        var busy = routes.Select(r => (System.Func<bool>)
            type.GetProperty("Searching").GetMethod.CreateDelegate(typeof(System.Func<bool>), r)).ToArray();
        var count = type.GetProperty("Count");
        var reset = type.GetMethod("Reset");
        var mainMs = new System.Collections.Generic.List<double>(512);
        var frameMs = new System.Collections.Generic.List<double>(512);
        var batchMs = new System.Collections.Generic.List<double>(512);
        var batch = typeof(SkatFleet).GetProperty("Routes", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var lastMs = (System.Func<double>)batch.GetType().GetProperty("LastMilliseconds")
            .GetMethod.CreateDelegate(typeof(System.Func<double>),batch);
        var frames = new int[4];
        var points = new int[6];
        try
        {
            for (int pass = 0; pass < frames.Length; pass++)
            {
                await Task.Yield();
                int frame = Time.frameCount;
                bool work;
                do
                {
                    long t0 = Clock.GetTimestamp();
                    work = false;
                    for (int i = 0; i < routes.Length; i++)
                    {
                        bool reverse = (i & 1) != 0;
                        if (frames[pass] == 0)
                            begin[i](nav, (reverse ? goal : start) + Vector3.up * .55f, reverse ? start : goal, Vector3.zero);
                        if (busy[i]()) advance[i](nav);
                        work |= busy[i]();
                    }
                    double ms = (Clock.GetTimestamp() - t0) * (1000.0 / Clock.Frequency);
                    frames[pass]++;
                    await Until(() => Time.frameCount > frame, "stepping the fleet");
                    frame = Time.frameCount;
                    if (pass == 0) continue; // warm-up, including first-use work
                    if (work) batchMs.Add(lastMs());
                    mainMs.Add(ms);
                    frameMs.Add(Time.unscaledDeltaTime * 1000.0);
                } while (work);
                for (int i = 0; i < routes.Length; i++)
                {
                    points[i] = (int)count.GetValue(routes[i]);
                    Expect(pinched ? points[i] == 0 : points[i] > 1, $"Unexpected route length {points[i]} for slot {i}, pass {pass}.");
                    reset.Invoke(routes[i], null);
                }
            }
            Expect(batchMs.Count > 0 && batchMs.Max()>0, "No Skat.RouteBatch samples.");
            return new { pinched, framesIncludingWarmup = frames, points, samples = mainMs.Count,
                batchMedianMs = Percentile(batchMs,.5f), batchP95Ms = Percentile(batchMs,.95f), batchMaxMs = batchMs.Max(),
                mainMedianMs = Percentile(mainMs,.5f), mainP95Ms = Percentile(mainMs,.95f), mainMaxMs = mainMs.Max(),
                frameMedianMs = Percentile(frameMs,.5f), frameP95Ms = Percentile(frameMs,.95f), frameMaxMs = frameMs.Max() };
        }
        finally { foreach (var route in routes) reset.Invoke(route, null); }
    }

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
    int before = pilot.PlanCount;
    Expect(craft.Driver.Occupant == driver && Along() < -30 && Mathf.Abs(rb.position.z - z0) < .5f &&
        pilot.Destination == goal, $"Unexpected initial trip at {rb.position} to {pilot.Destination}.");
    CutRoad();
    float cut = Time.time, sampleAt = 0, margin = float.PositiveInfinity;
    int gates = 0, reverseGates = 0;
    await Until(() =>
    {
        float t = Time.time - cut;
        Expect(craft && SkatFleet.At(pad) == craft && craft.Body.CanDrive && rb.position.y >= floor,
            "Vehicle lost, disabled or fell into the trench.");
        var f = rb.rotation * Vector3.forward;
        var r = rb.rotation * Vector3.right;
        float px = rb.position.x - x0, pz = rb.position.z - z0;
        if (t >= sampleAt)
        {
            sampleAt = t + .5f;
            trace.Append($"\n{t:F1}s {rb.position} f{f} v{craft.Motor.Speed:F1} {pilot.Order}->{pilot.Destination}" +
                $" plans={pilot.PlanCount} points={pilot.PointCount} next={pilot.NextPoint}");
        }
        Expect(t < 50, "No resolution within 50 seconds.");
        Expect(Mathf.Abs(px) < 58 && Mathf.Abs(pz) < halfDepth, "Left the test deck.");
        // Independent separating-axis check of the physical pose against each missing
        // unit square. Edge contact is valid. Allow 0.05 blocks of tracking error.
        int cx = Mathf.FloorToInt(px), cz = Mathf.FloorToInt(pz);
        float spanX = 3*Mathf.Abs(f.x) + 1.5f*Mathf.Abs(r.x) + .5f;
        float spanZ = 3*Mathf.Abs(f.z) + 1.5f*Mathf.Abs(r.z) + .5f;
        float cell = (Mathf.Abs(f.x) + Mathf.Abs(f.z)) * .5f;
        for (int x = cx-4; x <= cx+4; x++)
        for (int z = cz-4; z <= cz+4; z++)
        {
            if (Road(x,z)) continue;
            float a = x+.5f-px, b = z+.5f-pz;
            float gap = Mathf.Max(Mathf.Max(Mathf.Abs(a)-spanX, Mathf.Abs(b)-spanZ),
                Mathf.Max(Mathf.Abs(a*f.x+b*f.z)-3-cell, Mathf.Abs(a*r.x+b*r.z)-1.5f-cell));
            margin = Mathf.Min(margin, gap);
            if (gap < -.05f) Expect(false, $"Hull overlaps cut at {x0+x}/{z0+z} by {-gap:F3}, pose {rb.position}, forward {f}.");
        }
        if (pinched)
        {
            Expect(Along() < -18, "Entered a dead end with a two-column bottleneck.");
            return !craft.Driver.Occupant && driver && !driver.IsAnig && driver.characterController.enabled && walker.HasFooting;
        }
        Expect(craft.Driver.Seated && craft.Driver.Occupant == driver && !driver.IsAnig, "Driver abandoned the vehicle.");
        if (gates == 0 && Mathf.Abs(Along()+10) < 3 && f.x*sign > .85f) gates++;
        if (gates == 1 && Mathf.Abs(pz-.5f) < 2 && Mathf.Abs(px-.5f) < 2 && f.z*sign > .85f) gates++;
        if (cutAfterTurn)
        {
            if (!severed && gates == 2 && (pz-.5f)*sign >= 0)
            {
                Expect(Mathf.Abs(px-.5f) < 2 && (pz-.5f)*sign < 3 && f.z*sign > .85f,
                    "Missed the second collapse window between the two bends.");
                // Remove only the far horizontal road. The vehicle and both
                // pivot footprints are still fully supported when this fires.
                for (int x = 9; x <= 11; x++)
                for (int z = 4; z <= 8; z++)
                {
                    int wx = x0 + sign*x, wz = z0 + sign*z;
                    world.DestroyCylinder(new Vector3(wx+.5f, floor-.5f, wz+.5f), 0, 4);
                    Expect((nav.field.Blocks(wx,wz) & (1UL << (floor-1))) == 0, "Far road still supported.");
                }
                severed = true;
                trace.Append($"\n{t:F1}s far road cut at {rb.position}");
            }
            if (!severed) return false;
            Expect(Along() < 8.5f, "Continued onto the severed road.");
            // Witness reverse travel on both sides of the first elbow. A
            // U-turn or a forward return must not satisfy either gate.
            var velocity = rb.linearVelocity;
            if (reverseGates == 0 && Mathf.Abs(pz-.5f) < 3 && Mathf.Abs(px-.5f) < 2 &&
                f.z*sign > .85f && velocity.z*sign < -.5f) reverseGates++;
            if (reverseGates == 1 && Mathf.Abs(Along()+10) < 3 &&
                f.x*sign > .85f && velocity.x*sign < -.5f) reverseGates++;
            return Along() < -21.5f; // full 6-block hull back on the original apron
        }
        if (gates == 2 && Mathf.Abs(Along()-10) < 3 && f.x*sign > .85f) gates++;
        return Along() > 30;
    }, "crossing both bends");
    Expect(pinched || (pilot.PlanCount > before && (cutAfterTurn ? severed && reverseGates == 2 : gates == 3)),
        "Missing replan or required direction of travel.");
    return new { swap, pinched, cutAfterTurn, gates, reverseGates, elapsed = Time.time - cut, before, plans = pilot.PlanCount,
        leastGap = float.IsInfinity(margin) ? (float?)null : margin, trace = trace.ToString() };
}
finally
{
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
