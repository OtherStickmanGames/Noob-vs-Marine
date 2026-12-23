// Unity Pipeline script eval, fresh «Противостояние» before team selection.
// Uses a disposable match. Leaves two deep cuts beside the first base's Skat.
// For the other avatar set testTeam to Character.Team.Two in a fresh match.
using UnityEngine;
using Legacy.Vehicles;
using Legacy.Voxel;
using StarterAssets;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

void Expect(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}

float start = Time.realtimeSinceStartup;
async Task Until(System.Func<bool> ready, string stage)
{
    while (!ready())
    {
        Expect(Application.isPlaying && Time.realtimeSinceStartup - start < 55f, "Timeout: " + stage);
        await Task.Yield();
    }
}
Task Delay(float seconds)
{
    float end = Time.time + seconds;
    return Until(() => Time.time >= end, "physics settling");
}

const Character.Team testTeam = Character.Team.One;
var game = GameManager.Single;
Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player &&
    !game.GameComplete && Time.timeScale > 0, "Use a fresh Confrontation match before joining a team.");
// Each team spawns over many frames. A late bot can push the test actor off the ledge.
int teamSize = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= 2 * teamSize && SkatFleet.At(0) && SkatFleet.At(1), "map, fleet and bots");
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
var bots = game.allPlayers.Where(c => c && c.isActiveAndEnabled && c.TryGetComponent<PathfinderAgent>(out _)).ToArray();
bool active = ai.enabled;
var input = UnityEngine.Object.FindFirstObjectByType<StarterAssetsInputs>();
var world = WorldGeneratorInit.Inst;
var craft = SkatFleet.At(0);
var rb = craft.GetComponent<Rigidbody>();
var ground = LayerMask.GetMask("Ground");
var floorY = DesertConfrontationTerrain.BaseArenaY + 1f;
var origin = new Vector3(Mathf.Round(rb.position.x), floorY, Mathf.Round(rb.position.z));
var facing = Quaternion.Euler(0, rb.rotation.eulerAngles.y, 0);
Vector3 Pad(float x, float z) => origin + facing * new Vector3(x, 0, z);
float Height(Vector3 p) => Physics.Raycast(p + Vector3.up, Vector3.down, out var hit, 8, ground,
    QueryTriggerInteraction.Ignore) ? hit.point.y : float.NegativeInfinity;
bool Stable() => SkatFleet.At(0) == craft && craft.Body.LiftCount == 4 && craft.Body.CanDrive &&
    rb.linearVelocity.sqrMagnitude < .1f && Vector3.Distance(rb.position, origin + Vector3.up * .55f) < .15f;

GameObject wall = null;
try
{
    ai.enabled = false;
    foreach (var bot in bots) bot.gameObject.SetActive(false);
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(testTeam);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player && game.player.Character.characterController && Stable(), "Player and stationary Skat");
    var actor = game.player.Character;
    var capsule = actor.characterController;
    var walker = actor.GetComponent<ThirdPersonController>();
    var hud = UnityEngine.Object.FindFirstObjectByType<SkatPlayer>()
        .transform.Find("Skat HUD/Crew/Interaction").GetComponent<UnityEngine.UI.Text>();
    Expect(walker && actor.team == testTeam && !craft.Occupied, "Expected player on foot.");

    async Task Hint(string russian, string english)
    {
        await Delay(.22f); // allow a full HUD refresh after the last movement
        Expect(hud.isActiveAndEnabled && (hud.text.Contains(russian) || hud.text.Contains(english)),
            "Missing " + english + " hint at " + craft.transform.InverseTransformPoint(actor.transform.position) +
            ", active=" + hud.isActiveAndEnabled + ", HUD: " + hud.text);
        Expect(hud.preferredWidth <= hud.rectTransform.rect.width && hud.preferredHeight <= hud.rectTransform.rect.height,
            "Clipped prompt: " + hud.text);
    }

    async Task Stand(float x, float z)
    {
        var point = Pad(x, z);
        point.y = Height(point);
        Expect(float.IsFinite(point.y) && !VehicleSeat.For(actor), "Missing staging surface or occupied seat.");
        capsule.enabled = false;
        actor.transform.position = point + Vector3.up * .2f;
        capsule.enabled = true;
        Physics.SyncTransforms();
        int frame = Time.frameCount;
        await Until(() => Time.frameCount >= frame + 2 && capsule.isGrounded, "footing at " + point);
        Expect(!actor.IsStun && !actor.IsAnig && Mathf.Abs(actor.transform.position.y - point.y) < .4f,
            "Player failed to stand on the intended ledge or crater floor.");
    }

    void Reject(VehicleSeat seat, VehicleSeat.Entry expected, string reason)
    {
        var entry = seat.CheckEntry(actor);
        Expect(entry == expected, reason + " returned " + entry + " instead of " + expected);
        Expect(!seat.TryEnter(actor) && !VehicleSeat.For(actor) && capsule.enabled && walker.enabled,
            reason + " reserved the seat or disabled walking.");
    }

    await Stand(2.22f, .9f);
    Expect(craft.Driver.CheckEntry(actor) == VehicleSeat.Entry.Walk, "Expected a normal walk on the intact pad.");
    await Stand(6, .9f);
    Reject(craft.Driver, VehicleSeat.Entry.TooFar, "Far approach");

    // Excavate cells individually to preserve the keel and the outer dismount
    // ledge. Queue the edits together, then wait for the real mesh colliders.
    var removed = new List<DestructedBlockData>();
    var probes = new List<Vector3>();
    foreach (int sign in new[] { -1, 1 })
    {
        foreach (float z in new[] { .9f, -.875f })
        foreach (float offset in new[] { 0f, 1.15f, -1.15f })
            probes.Add(Pad(sign * 2.22f, z + offset));
        for (int x = 1; x <= 2; x++)
        for (int z = -3; z < 3; z++)
        for (int depth = 0; depth < 4; depth++)
            world.DestroySphere(Pad(sign * (x + .5f), z + .5f) - Vector3.up * (depth + .5f), 0, removed, false);
        if (sign < 0)
        {
            await Until(() => probes.All(p => Mathf.Abs(Height(p) - (floorY - 4)) < .05f), "one-sided crater");
            await Stand(-3.65f, .9f);
            Expect(craft.Driver.CheckEntry(actor) == VehicleSeat.Entry.Climb, "Cannot grab from the broken side.");
            await Hint("Подтянуться", "Climb");
            await Stand(2.22f, .9f);
            Expect(craft.Driver.CheckEntry(actor) == VehicleSeat.Entry.Walk, "Lost access from the intact side.");
            await Hint("Сесть", "Board");
            await Stand(6, .9f);
        }
    }
    Expect(removed.Count > 0, "No live terrain cells were removed.");
    await Until(() => probes.All(p => Mathf.Abs(Height(p) - (floorY - 4)) < .05f), "12 deep entry probes");
    await Delay(.35f);
    Expect(Stable() && Mathf.Abs(Height(origin) - floorY) < .05f, "The craft lost support or left its pad.");

    await Stand(-2, -.875f);
    Expect(actor.transform.position.y < floorY - 3, "Deep approach did not start inside the crater.");
    Reject(craft.Operator, VehicleSeat.Entry.TooLow, "Crater bottom");
    await Hint("Подпрыгните", "Jump");
    Expect(hud.text.Contains("E   ") && hud.text.Contains("F   "), "Missing keys before jumping.");
    await Stand(3.65f, .9f);
    wall = new GameObject("Temporary boarding obstruction") { layer = LayerMask.NameToLayer("Ground") };
    wall.transform.SetPositionAndRotation(Pad(2.4f, .9f) + Vector3.up * 2, facing);
    wall.AddComponent<BoxCollider>().size = new Vector3(.25f, 4, 4);
    Physics.SyncTransforms();
    Reject(craft.Driver, VehicleSeat.Entry.Obstructed, "Tall obstacle");
    await Hint("Проход перекрыт", "Path blocked");
    wall.SetActive(false);
    Physics.SyncTransforms();

    async Task Board(VehicleSeat seat, float side, bool jumping, bool descending = false, bool fromPit = false)
    {
        string stage = (seat.IsDriver ? "driver" : "operator") + " side " + side + (jumping ? " jump" : " ledge");
        float z = seat.IsDriver ? .9f : -.875f;
        await Stand(side * (fromPit ? 2.22f : 3.65f), z);
        if (fromPit) await Hint("Подпрыгните", "Jump");
        else
        {
            await Hint("Подтянуться", "Climb");
            Expect(hud.text.Contains(seat.IsDriver ? "E    " : "F    "), stage + " missing seat key at " +
                craft.transform.InverseTransformPoint(actor.transform.position) + ", input=" + input.move +
                ", offered=" + seat.CheckEntry(actor) + ", HUD: " + hud.text);
        }
        if (jumping)
        {
            await Delay(walker.JumpTimeout + .12f);
            input.JumpInput(true);
            await Until(() => !capsule.isGrounded && actor.transform.position.y > floorY + .25f, stage + " takeoff");
            input.JumpInput(false);
            if (descending)
            {
                await Until(() => capsule.velocity.y <= 0, stage + " jump apex");
                // Game overrides jump heights to 7–8 blocks. The seat should only
                // become reachable again as the player drops back toward the vehicle.
                Reject(seat, VehicleSeat.Entry.TooHigh, "Above the roof");
                await Until(() => actor.transform.position.y < floorY + 2.9f, stage + " descent");
            }
            // Approach the edge independently of the Cinemachine view.
            var grab = Pad(side * 2.16f, z);
            capsule.Move(Vector3.ProjectOnPlane(grab - actor.transform.position, Vector3.up));
            Expect(!capsule.isGrounded && Vector3.ProjectOnPlane(actor.transform.position - grab, Vector3.up).magnitude < .2f,
                stage + " missed the step.");
        }
        Expect(Stable() && capsule.isGrounded != jumping, stage + " has the wrong starting state.");
        var offered = seat.CheckEntry(actor);
        Expect(offered == VehicleSeat.Entry.Climb, stage + " offered " + offered + " at " +
            craft.transform.InverseTransformPoint(actor.transform.position) + " jump height=" + walker.JumpHeight +
            " feet above pad=" + (actor.transform.position.y - floorY));
        Expect(seat.TryEnter(actor) && seat.Boarding && seat.EntrySide == side && VehicleSeat.For(actor) == seat,
            stage + " did not reserve the requested seat.");
        await Until(() => seat.Seated || !seat.Occupant, stage + " seating");
        Expect(seat.Seated && seat.Occupant == actor && !walker.enabled && !capsule.enabled,
            stage + " did not complete.");
        Expect(seat.TryExit(), stage + " could not find the intact outer ledge.");
        await Until(() => !seat.Occupant && capsule.enabled && capsule.isGrounded, stage + " exit");
        await Delay(.22f);
        Expect(!actor.IsStun && !actor.IsAnig && walker.enabled && !VehicleSeat.For(actor) &&
            Vector3.Distance(actor.transform.position, Pad(side * 3.37f, z)) < .45f && Stable(),
            stage + " unsafe dismount at " + craft.transform.InverseTransformPoint(actor.transform.position));
    }

    await Board(craft.Driver, 1, false);
    await Board(craft.Operator, -1, false);
    await Board(craft.Driver, -1, true);
    await Board(craft.Operator, 1, true, true);
    await Board(craft.Driver, 1, true, fromPit: true);

    // Remove the front footholds and inner rail ends. The outer cells are
    // attached to the uprights and should still support the player.
    void Cut(float x, float y, float z) => craft.Body.Damage(craft.transform.TransformPoint(x, y, z), 0);
    foreach (int sign in new[] { -1, 1 })
    {
        Cut(sign * .9375f, .3125f, 1.0625f);
        Cut(sign * .5625f, 1.1875f, .4375f);
    }
    await Board(craft.Driver, 1, false);
    Cut(.6875f, 1.1875f, .4375f);
    Reject(craft.Driver, VehicleSeat.Entry.OtherSide, "Right handhold lost");
    await Hint("другого борта", "opposite side");
    await Board(craft.Driver, -1, false);
    Cut(-.6875f, 1.1875f, .4375f);
    Reject(craft.Driver, VehicleSeat.Entry.NoHold, "Both handholds lost");
    await Hint("Поручни и подножки", "Steps and handholds");
    Expect(!craft.Driver.Available && craft.Operator.Available, "Damage spread to the wrong seat.");
    return new { avatar = actor.name, removed = removed.Count, halfSupported = true, deepProbes = probes.Count,
        ledgeEntries = 2, jumpEntries = 3, railOnly = 2,
        hudHints = true, rejected = "far, crater bottom, too high, tall wall, missing holds", safeExits = 7,
        elapsed = Time.realtimeSinceStartup - start };
}
finally
{
    if (wall) UnityEngine.Object.Destroy(wall);
    if (input) input.JumpInput(false);
    foreach (var bot in bots) if (bot) bot.gameObject.SetActive(true);
    if (ai) ai.enabled = active;
}
