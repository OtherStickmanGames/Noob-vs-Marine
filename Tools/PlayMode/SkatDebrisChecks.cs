// Unity Pipeline script eval --timeout 100. Fresh «Противостояние» before team selection.
// The west and east gates of the citadel share a level floor and an unobstructed sightline.
using UnityEngine;
using Legacy.Vehicles;
using Legacy.Voxel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

bool withGunner = false; // Repeat with true in a new match to test the operator's turret.
const int side = 2; // 2 for 8 voxels or 4 for the 32-voxel limit.
const int initial = side * 2 * side;
const int floor = 17, axis = 259, smallX = 235, largeX = 254;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
var start = new Vector3(225, floor, axis);
var goal = new Vector3(275, floor, axis);
var game = GameManager.Single;
float began = Time.realtimeSinceStartup;
var trace = new System.Text.StringBuilder();
void Expect(bool ok, string reason)
{
    if (!ok) throw new System.InvalidOperationException(reason + trace);
}
async Task Until(System.Func<bool> done, string stage)
{
    while (!done())
    {
        Expect(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup - began < 90,
            "Interrupted or timed out during " + stage);
        await Task.Yield();
    }
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Start a fresh Confrontation match.");
int teamSize = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= teamSize * 2 && SkatFleet.At(0), "spawning");
var craft = SkatFleet.At(0);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var world = WorldGeneratorInit.Inst;
var system = world.StructuralIntegrity;
Expect(system != null && system.ActiveFragmentCount == 0, "Expected a clean map with structural integrity enabled.");
var nav = Pathfinder.Single.Navigator;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(q => q && q.isActiveAndEnabled && q.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var crew = bots.Where(q => q.team == craft.Team && !q.IsAnig && !q.IsStun && !q.grenkaThrowing).Take(2).ToArray();
var orders = typeof(SkatDriver).GetField("orders", flags).GetValue(pilot);
var arena = orders.GetType().GetField("arena", flags).GetValue(orders);
var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
var original = (Vector3[])zones.Clone();

// Excavate just the six faces around a solid pocket underground. The normal connectivity
// job, fragment pool, colliders and navigation overlay own both bodies for their entire life.
void Cut(int x0, int width, int height, int depth)
{
    for (int x = -1; x <= width; x++)
    for (int z = -1; z <= depth; z++)
    for (int y = -1; y <= height; y++)
    {
        int faces = (x < 0 || x == width ? 1 : 0) + (z < 0 || z == depth ? 1 : 0) +
            (y < 0 || y == height ? 1 : 0);
        if (faces == 1) world.DestroySphere(new Vector3(x0 + x + .5f, 8.5f + y, 185.5f + z), 0);
    }
}
VoxelFragment Find(int count) => system.ActiveFragments.FirstOrDefault(f => f && f.IsActiveFragment &&
    f.SolidCount == count && f.ActiveColliderCount > 0 && !f.body.isKinematic && f.body.detectCollisions);
void Place(VoxelFragment piece, Vector3 corner)
{
    piece.ApplyPose(corner - piece.GridOriginLocal, Quaternion.identity);
    piece.body.linearVelocity = piece.body.angularVelocity = Vector3.zero;
    piece.body.WakeUp();
}
void Stage(Character bot, Vector3 point)
{
    bot.GetComponent<PathfinderAgent>().StopNavigation();
    bot.IsShot = false;
    var walker = bot.GetComponent<MoveComponent>();
    walker.Jump = false;
    walker.Brake();
    bot.characterController.enabled = false;
    bot.transform.position = point + Vector3.up * .2f;
    bot.characterController.enabled = true;
}
try
{
    ai.enabled = false;
    foreach (var bot in bots)
        if (bot != crew[0] && (!withGunner || bot != crew[1])) bot.gameObject.SetActive(false);
    Cut(270, side, 2, side);
    Cut(280, 4, 3, 6);
    await Until(() => Find(initial) && Find(72), "detaching both pieces of terrain");
    var small = Find(initial);
    var large = Find(72);
    float detached = Time.time;
    int generation = large.PoolGeneration;
    Place(small, new Vector3(smallX - side / 2, floor + .1f, axis - side / 2));
    Place(large, new Vector3(largeX - 2, floor + .1f, axis - 3));
    Physics.SyncTransforms();
    ulong heightBit = 1UL << (floor + 1);
    await Until(() => small.body.IsSleeping() && large.body.IsSleeping() &&
        (nav.field.Blocks(smallX, axis) & heightBit) != 0 &&
        (nav.field.Blocks(largeX, axis) & heightBit) != 0, "resting fragments in the navigation field");
    var fixedCenter = large.ComputeWorldBounds().center;
    for (int i = 0; i < zones.Length; i++) zones[i] = goal;
    rb.position = start + Vector3.up * .55f;
    rb.rotation = Quaternion.LookRotation(Vector3.right);
    Stage(crew[0], start + Vector3.forward * 5);
    if (withGunner) Stage(crew[1], start - Vector3.forward * 8);
    Physics.SyncTransforms();
    await Until(() => crew[0].GetComponent<MoveComponent>().HasFooting &&
        (!withGunner || crew[1].GetComponent<MoveComponent>().HasFooting), "placing the crew");
    // The sole opposing character stays at the distant spawn. Never set a driver input,
    // call Operate, move a fragment or manually reserve a seat after team selection.
    var cooldown = typeof(SkatCraft).GetField("nextAction", flags);
    float previousShot = (float)cooldown.GetValue(craft);
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.Two);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => craft.Driver.Seated && (!withGunner || craft.Operator.Seated), "boarding");
    var shooter = withGunner ? crew[1] : crew[0];
    float seated = Time.time, sampleAt = 0, bypass = -1, firstHit = -1;
    int shots = 0, left = initial;
    var last = rb.position;
    await Until(() =>
    {
        var p = rb.position;
        float t = Time.time - seated;
        Expect(Time.time - detached < 32, "Timeout before fragment expiry.");
        Expect(craft && craft == SkatFleet.At(0) && craft.Driver.Seated && craft.Driver.Occupant == crew[0] &&
            craft.TurretController == shooter && craft.Body.CanDrive && p.y >= floor, "Lost the crew or the vehicle.");
        Expect(large.IsActiveFragment && large.PoolGeneration == generation && large.SolidCount == 72 &&
            (large.ComputeWorldBounds().center - fixedCenter).sqrMagnitude < .04f, "Damaged or pushed the large body.");
        // Include daughter fragments, even if the original pool slot has already been returned.
        left = 0;
        foreach (var part in system.ActiveFragments)
            if (part && part != large && part.IsActiveFragment) left += part.SolidCount;
        float fire = (float)cooldown.GetValue(craft);
        if (fire > previousShot)
        {
            Expect(p.x < largeX - 7, "Unexpected turret fire on the large obstacle approach.");
            previousShot = fire;
            shots++;
        }
        if (firstHit < 0 && left < initial)
        {
            Expect(shots > 0 && p.x < smallX - 3, "The small body changed before a confirmed turret hit.");
            firstHit = t;
        }
        if (t >= sampleAt)
        {
            sampleAt = t + .5f;
            trace.Append($"\n{t:F1}s {p} v{craft.Motor.Speed:F1} shots={shots} small={left} " +
                $"plans={pilot.PlanCount} next={pilot.NextPoint}");
        }
        if (last.x < smallX && p.x >= smallX)
        {
            Expect(firstHit >= 0 && Mathf.Abs(p.z - axis) < 2, "Did not clear and traverse the small obstacle.");
            Expect(!Physics.CheckBox(new Vector3(smallX, floor + 1.5f, axis), new Vector3(1, .9f, 1.4f),
                Quaternion.identity, 1 << VoxelFragment.FragmentLayer, QueryTriggerInteraction.Ignore),
                "A solid fragment still blocks the original lane.");
        }
        if (last.x < largeX && p.x >= largeX)
        {
            bypass = Mathf.Abs(Mathf.Lerp(last.z, p.z, (largeX - last.x) / (p.x - last.x)) - axis);
            Expect(bypass >= 4.4f, "The hull did not clear the side of the large piece.");
        }
        last = p;
        return (p - goal).sqrMagnitude < 7 * 7 && craft.Motor.Speed < 1;
    }, "reaching the eastern gate");
    Expect(shots > 0 && firstHit >= 0 && bypass > 0, "Missing shot, hit or bypass.");
    Expect(left == 0, "The small test fragment was displaced but not destroyed.");
    return new { withGunner, initial, shots, firstHit, smallBlocksLeft = left, largeBlocks = large.SolidCount,
        bypass, elapsed = Time.time - seated, pilot.PlanCount, trace = trace.ToString() };
}
finally
{
    original.CopyTo(zones, 0);
    foreach (var bot in bots) if (bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = wasActive;
}
