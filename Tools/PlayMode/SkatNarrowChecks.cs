// Unity Pipeline script eval --timeout 90. Fresh «Противостояние», before team selection.
// Compare straight player input with an autonomous crossing of the same surviving strip.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

int width = 3; // 3–6 valid, 2 too narrow, 0 fully cut
int offset = 0; // Also run with 7 for a laterally displaced approach under AI control.
bool swap = false;
bool playerControl = false;
bool cutUnder = false; // Use width 4, offset 0. The road narrows while already on it.
bool cutAgain = false; // Remove the far end after entry, requiring a reverse to the apron.
bool diagonal = false; // Use width 7. This counts voxel columns along Z on every row.
const int x0 = 250, z0 = 154, floor = 13;
int sign = swap ? -1 : 1, pad = swap ? 1 : 0;
int low = z0 - width/2 + sign*offset;
float lane = low + width*.5f;
float origin = lane - sign*offset;
var start = new Vector3(x0 - sign * 48, floor, origin);
var goal = new Vector3(x0 + sign * 48, floor, origin);
bool Inside(int x, int z)
{
    int first = low + (diagonal ? x - x0 : 0);
    return z >= first && z < first + width;
}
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
Expect(width >= 0 && width <= 8 && Mathf.Abs(offset) <= 7 && (!playerControl || (offset == 0 && width >= 3)),
    "Use player control only for a centred road that fits the hull.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= size * 2 && SkatFleet.At(pad), "initialising fleet");
var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
StarterAssets.StarterAssetsInputs controls = null;
Character driver = playerControl ? null : bots.Where(q => q.team == craft.Team && !q.IsAnig && !q.IsStun && !q.grenkaThrowing).Skip(2).First();
var walker = driver ? driver.GetComponent<MoveComponent>() : null;
var world = WorldGeneratorInit.Inst;
int ground = LayerMask.GetMask("Ground");
float Along() => (rb.position.x - x0) * sign;
bool DeckReady()
{
    for (int x = -52; x <= 52; x += 4)
    foreach (float z in new[] { origin, lane })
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
    Physics.SyncTransforms();
    if (!playerControl)
    {
        driver.GetComponent<PathfinderAgent>().StopNavigation();
        driver.IsShot = false;
        walker.Jump = false;
        walker.Brake();
        driver.characterController.enabled = false;
        driver.transform.position = start + new Vector3(0, .2f, 5);
        driver.characterController.enabled = true;
        Physics.SyncTransforms();
        await Until(() => walker.HasFooting, "placing infantry");
    }
    var opposite = swap ? Character.Team.One : Character.Team.Two;
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(playerControl ? craft.Team : opposite);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    if (playerControl)
    {
        await Until(() => game.player && game.player.Character && game.player.Character.characterController, "joining");
        controls = UnityEngine.Object.FindFirstObjectByType<StarterAssets.StarterAssetsInputs>();
        driver = game.player.Character;
        var cc = driver.characterController;
        cc.enabled = false;
        driver.transform.position = craft.Driver.EntryPoint(start + Vector3.forward * 5) + Vector3.up * .18f;
        cc.enabled = true;
        Physics.SyncTransforms();
        await Until(() => cc.isGrounded, "placing player at the footboard");
        Expect(controls && craft.Driver.TryEnter(driver), "Player could not take the wheel.");
        await Until(() => craft.Driver.Seated, "player boarding");
        controls.MoveInput(Vector2.up);
    }
    await Until(() => craft.Driver.Seated && (playerControl || pilot.PlanCount > 0) &&
        Along() > (cutUnder ? -4 : -40) && craft.Motor.Speed > 6, "boarding and departure");
    var cutAt = rb.position;
    int before = pilot.PlanCount;
    Expect(craft.Driver.Occupant == driver && Along() < (cutUnder ? -2 : -27) && Mathf.Abs(cutAt.z - origin) < 1 &&
        (playerControl || pilot.Destination == goal), $"Unexpected initial trip at {cutAt} to {pilot.Destination}.");

    // Odd-width strips have a half-integer centre. Check the live navigation
    // columns immediately, even while Unity is still refreshing chunk meshes.
    for (int x = x0-7; x < x0+7; x++)
    for (int z = z0-18; z < z0+18; z++)
        if (!Inside(x,z))
            world.DestroyCylinder(new Vector3(x+.5f, floor-.5f, z+.5f), 0, 4);
    var field = Pathfinder.Single.Navigator.field;
    for (int x = x0-7; x < x0+7; x++)
    for (int z = z0-18; z < z0+18; z++)
        Expect(((field.Blocks(x,z) & (1UL << (floor-1))) != 0) == Inside(x,z),
            $"Unexpected road at {x}/{z}.");

    float cut = Time.time, sampleAt = 0, longest = 0, last = 0, best = Along(), crossed = -1;
    bool safeExit = false, severed = false, backedOut = false;
    float maxDeviation = 0, maxProjectedWidth = 0, leastMargin = float.PositiveInfinity;
    await Until(() =>
    {
        float t = Time.time - cut;
        Expect(craft && SkatFleet.At(pad) == craft && craft.Body.CanDrive && rb.position.y >= floor,
            "Vehicle lost, disabled or fell into the trench.");
        float progress = Along();
        if (cutAgain && !severed && progress > -5)
        {
            severed = true;
            for (int z = low; z < low + width; z++)
                world.DestroyCylinder(new Vector3(x0 + sign * 4, floor-.5f, z+.5f), 1, 4);
        }
        if (progress > best + 1) { best = progress; last = t; }
        longest = Mathf.Max(longest, t - last);
        if (t >= sampleAt)
        {
            sampleAt = t + 1;
            trace.Append($"\n{t:F1}s {rb.position} v{craft.Motor.Speed:F1} {pilot.Order}->{pilot.Destination}" +
                $" plans={pilot.PlanCount} points={pilot.PointCount} next={pilot.NextPoint} seated={craft.Driver.Seated}");
        }
        Expect(t < 35, "No resolution within 35 seconds.");
        if (width < 3)
        {
            Expect(progress < -7, "Entered the collapsed span.");
            safeExit = !craft.Driver.Occupant && driver && !driver.IsAnig && driver.characterController.enabled &&
                walker.HasFooting && driver.transform.position.y > floor - .5f;
            return safeExit;
        }
        Expect(craft.Driver.Seated && craft.Driver.Occupant == driver && !driver.IsAnig,
            $"Driver left a working vehicle {t:F1}s after the cut despite a passage at Z={lane}.");
        var f = rb.rotation * Vector3.forward;
        var r = rb.rotation * Vector3.right;
        // Project the complete 3 x 6 hull throughout entry, crossing and exit.
        float halfLengthX = 3 * Mathf.Abs(f.x) + 1.5f * Mathf.Abs(r.x);
        if (Mathf.Abs(progress) < (diagonal ? 7 - halfLengthX : 7 + halfLengthX))
        {
            var normal = diagonal ? new Vector3(-1,0,1).normalized : Vector3.forward;
            var centre = new Vector3(x0, floor, diagonal ? lane - .5f : lane);
            float deviation = Mathf.Abs(Vector3.Dot(rb.position - centre, normal));
            float projected = 6 * Mathf.Abs(Vector3.Dot(f,normal)) + 3 * Mathf.Abs(Vector3.Dot(r,normal));
            float available = diagonal ? (width - 1) / Mathf.Sqrt(2) : width;
            float margin = (available - projected) * .5f - deviation;
            maxDeviation = Mathf.Max(maxDeviation, deviation);
            maxProjectedWidth = Mathf.Max(maxProjectedWidth, projected);
            leastMargin = Mathf.Min(leastMargin, margin);
            Expect(margin >= -.05f, $"Hull overhang {-margin:F3} at {rb.position}, width {projected:F3}, lane {lane}.");
        }
        if (cutAgain)
        {
            Expect(progress < 0, "Drove onto the second cut.");
            backedOut = severed && progress < -10.5f;
            return backedOut;
        }
        if (crossed < 0 && Mathf.Abs(progress) < 1) crossed = t;
        return progress > 30;
    }, "routing around the cut");
    Expect(width < 3 ? safeExit : (backedOut || crossed >= 0) && !float.IsInfinity(leastMargin), "Did not clear the crossing.");
    return new { width, offset, swap, playerControl, cutUnder, backedOut, diagonal, lane, cutAt = cutAt.ToString(), crossed, elapsed = Time.time-cut,
        longest, maxDeviation, maxProjectedWidth, leastMargin = safeExit ? 0 : leastMargin,
        before, plans = pilot.PlanCount, safeExit, trace = trace.ToString() };
}
finally
{
    if (playerControl && controls) controls.MoveInput(Vector2.zero);
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
