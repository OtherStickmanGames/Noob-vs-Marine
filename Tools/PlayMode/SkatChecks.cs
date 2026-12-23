// Unity Pipeline script eval. Use a fresh Play Mode session on «Противостояние».
// The test takes control of a disposable match and leaves it running for inspection.
using UnityEngine;
using Legacy.Vehicles;
using System.Threading.Tasks;
using System.Linq;
using System.Reflection;

void Expect(bool ok, string description)
{
    if (!ok) throw new System.InvalidOperationException(description);
}

Expect(Application.isPlaying && WorldGeneratorInit.MapIdx == 3, "Select the confrontation map in Play Mode.");
var game = GameManager.Single;
Expect(game && !game.player && !game.GameComplete, "Use a fresh match before choosing a team.");
var timeout = Time.realtimeSinceStartup + 45;
async Task Until(System.Func<bool> done)
{
    while (!done())
    {
        Expect(Application.isPlaying && Time.realtimeSinceStartup < timeout, "Timed out in Play Mode");
        await Task.Yield();
    }
}
Task Delay(float seconds)
{
    float until = Time.time + seconds;
    return Until(() => Time.time >= until);
}

int teamSize = (int)typeof(GameManager).GetField("teamSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= 2 * teamSize && SkatFleet.Count >= 2 &&
    Enumerable.Range(0, SkatFleet.Count).All(i => SkatFleet.At(i)));
var craft = SkatFleet.At(0);
var other = SkatFleet.At(1);
Expect(craft && other, "Both bases must have a hovercraft.");
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
ai.enabled = false;
// This disposable match keeps only one ally for the operator handover.
// Remote depots otherwise recruit that same ally before the player can call.
for (int i = 2; i < SkatFleet.Count; i++)
    if (SkatFleet.At(i).Team == craft.Team) SkatFleet.At(i).Pilot.enabled = false;
UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
await Task.Yield();
var player = game.player.Character;
var bot = game.allPlayers.First(q => q && q != player && q.team == player.team &&
    q.TryGetComponent<PathfinderAgent>(out _) && !q.IsAnig && !q.IsStun);
foreach (var q in game.allPlayers)
    if (q && q != player && q != bot) q.gameObject.SetActive(false);
bot.GetComponent<MoveComponent>().Brake();

void Place(Character actor, Vector3 position)
{
    actor.characterController.enabled = false;
    actor.transform.position = position + Vector3.up * .18f;
    actor.characterController.enabled = true;
}
var spawn = craft.transform.position;
var facing = craft.transform.rotation;
var input = UnityEngine.Object.FindFirstObjectByType<StarterAssets.StarterAssetsInputs>();
var rb = craft.GetComponent<Rigidbody>();
var turret = craft.Body.Turret;
var pivot = turret.localPosition;
var motorAudio = craft.transform.Find("Skat lift").GetComponent<AudioSource>();
var faultAudio = motorAudio.transform.Find("Uneven lift").GetComponent<AudioSource>();
Expect(motorAudio.clip && faultAudio.clip &&
    motorAudio.clip == other.transform.Find("Skat lift").GetComponent<AudioSource>().clip,
    "Both hovercraft should share a valid drive loop.");
bool soundEnabled = AudioListener.volume > 0 && !AudioListener.pause;
var gate = typeof(SkatCraft).GetField("nextAction", BindingFlags.NonPublic | BindingFlags.Instance);
float LastAction() => (float)gate.GetValue(craft);
var field = typeof(Projectile).GetField("source", BindingFlags.NonPublic | BindingFlags.Instance);
var owner = typeof(Projectile).GetField("owner", BindingFlags.NonPublic | BindingFlags.Instance);

Place(player, craft.Driver.EntryPoint(spawn + Vector3.left * 3));
Place(bot, craft.Operator.EntryPoint(spawn + Vector3.right * 3) + Vector3.right * 5);
await Delay(.85f);
Expect(craft.Driver.TryEnter(player) && !craft.TurretController, "No control during driver boarding.");
await Delay(2.2f);
Expect(craft.TurretController == player, "An unoccupied station should follow the driver.");
var initial = turret.eulerAngles.y;
input.LookInput(new Vector2(76, -7));
await Task.Yield();
input.LookInput(Vector2.zero);
await Delay(.7f);
float turn = Mathf.DeltaAngle(initial, turret.eulerAngles.y);
Expect(Mathf.Abs(turn) > 40, "Mouse look did not turn the station: " + turn);
float cameraYaw = game.MainCamera.transform.eulerAngles.y;
var idlePitch = motorAudio.pitch;
var idleGain = motorAudio.volume;
float peakGain = idleGain, peakPitch = idlePitch, travel = 0;
int count = 0;
bool credited = false;
try
{
    float last = LastAction();
    input.ShotInput(true);
    input.MoveInput(new Vector2(-.6f, .8f));
    float until = Time.time + 1.55f;
    while (Time.time < until)
    {
        await Task.Yield();
        travel = Mathf.Max(travel, Vector3.Distance(turret.localPosition, pivot));
        peakGain = Mathf.Max(peakGain, motorAudio.volume);
        peakPitch = Mathf.Max(peakPitch, motorAudio.pitch);
        if (LastAction() == last) continue;
        last = LastAction();
        count++;
        foreach (var fx in UnityEngine.Object.FindObjectsByType<Projectile>(FindObjectsSortMode.None))
            if ((SkatCraft)field.GetValue(fx) == craft && fx.Mine && (Character)owner.GetValue(fx) == player)
                credited = true;
    }
}
finally
{
    input.ShotInput(false);
    input.MoveInput(Vector2.zero);
}
float drift = Mathf.DeltaAngle(cameraYaw, game.MainCamera.transform.eulerAngles.y);
float course = Mathf.DeltaAngle(facing.eulerAngles.y, craft.transform.eulerAngles.y);
float distance = Vector3.Distance(spawn, craft.transform.position);
Expect(count > 1 && credited, "Simultaneous driving and firing should credit the driver.");
Expect(travel > .06f && travel <= SkatVoxels.Unit + .001f, "Missing or excessive station travel.");
if (soundEnabled)
    Expect(peakPitch > idlePitch && peakGain > idleGain, "The drive loop did not follow acceleration.");
Expect(distance > 2 && Mathf.Abs(course) > 25 && Mathf.Abs(drift) < 2,
    "Chassis turn / displacement / camera drift: " + course + " / " + distance + " / " + drift);

// Return to a level pad and arrange a clear, straight approach to the second seat.
await Delay(2);
Expect(turret.localPosition == pivot, "Station did not settle after the last pulse.");
rb.position = spawn;
rb.rotation = facing;
await Delay(.4f);
Place(bot, craft.Operator.EntryPoint(spawn + Vector3.right * 3) + Vector3.right * 4);
await Delay(.6f);
Expect(craft.Companion.Call() && craft.TurretController == player, "Calling a bot must not transfer control.");
await Until(() => !craft.Companion.Approaching);
Expect(craft.Operator.Boarding && craft.TurretController == player, "Control lost during approach.");
await Until(() => !craft.Operator.Boarding);
Expect(craft.TurretController == bot, "Seated operator has priority.");
await Delay(.3f);
float before = LastAction();
var hold = turret.rotation;
try
{
    input.LookInput(new Vector2(85, 0));
    input.ShotInput(true);
    await Task.Yield();
    input.LookInput(Vector2.zero);
    await Delay(.8f);
    Expect(LastAction() == before && Quaternion.Angle(hold, turret.rotation) < 1,
        "Driver input leaked to the occupied station.");
    input.ShotInput(false);
    craft.Operate(bot, turret.position + turret.forward*20, true);
    await Delay(.055f);
    Expect(LastAction() > before && Vector3.Distance(turret.localPosition, pivot) > .02f,
        "A bot-operated station must animate too.");
    await Delay(.24f);
    before = LastAction();
    input.ShotInput(true);
    Expect(craft.Operator.TryExit() && craft.TurretController == player, "No handover on operator exit.");
    await Delay(1.45f);
    Expect(LastAction() > before && craft.Operator.Available, "Driver did not recover control.");
}
finally
{
    input.LookInput(Vector2.zero);
    input.ShotInput(false);
}

// Stop the clock in the middle of a rendered frame. Neither the camera callback
// nor a second command during that frame may trigger a new action.
await Delay(.45f);
var scale = Time.timeScale;
bool paused = false;
try
{
    float previous = LastAction();
    var local = turret.localRotation;
    Time.timeScale = 0;
    input.ShotInput(true);
    input.LookInput(new Vector2(25, 0));
    craft.Operate(player, turret.position + turret.forward * 20, true);
    var end = Time.realtimeSinceStartup + .2f;
    await Until(() => Time.realtimeSinceStartup > end);
    paused = LastAction() == previous && Quaternion.Angle(local, turret.localRotation) < .1f;
    Expect(!motorAudio.isPlaying, "The drive loop continued while paused.");
}
finally
{
    input.LookInput(Vector2.zero);
    input.ShotInput(false);
    Time.timeScale = scale;
}
Expect(paused, "Pause leaked an action or changed the turret rotation.");
await Delay(.32f);
if (soundEnabled) Expect(motorAudio.isPlaying, "Drive loop did not resume.");

// A break must leave an independent unpowered body with its own occupied cells.
other.Damage(other.transform.TransformPoint(0, .30f, 0), 1.04f);
var pieces = SkatVoxels.Fragments;
Expect(pieces.Count > 0, "A severed section should fall away.");
var part = pieces.OrderByDescending(q => q.Remaining).First();
var loose = part.GetComponent<Rigidbody>();
float y = loose.worldCenterOfMass.y;
await Delay(.9f);
float drop = y - loose.worldCenterOfMass.y;
Expect(drop > .1f && !part.Powered && !loose.isKinematic, "Detached island still powered or suspended.");
int hull = other.Body.Remaining, cells = part.Remaining;
for (float z = -2.8f; z < 2.8f; z += .15f)
{
    var start = part.transform.TransformPoint(0, 2.5f, z);
    var end = part.transform.TransformPoint(0, -.2f, z);
    if (SkatFleet.Trace(start, end, null, out var impact) != part) continue;
    part.Damage(impact.point, .34f);
    break;
}
Expect(part.Remaining < cells && other.Body.Remaining == hull, "Cut should affect the loose section alone.");
craft.Damage(craft.transform.TransformPoint(-1.125f, .44f, 2.0625f), .66f);
await Delay(.4f);
Expect(craft.Body.LiftCount == 3 && craft.Body.CanDrive, "One lift module should be lost.");
if (soundEnabled)
    Expect(faultAudio.isPlaying && faultAudio.transform.localPosition.x < 0 &&
        faultAudio.transform.localPosition.z > 0, "The damaged loop is not at the front left pod.");
craft.Damage(craft.transform.TransformPoint(1.125f, .44f, 2.0625f), .66f);
await Delay(.42f);
Expect(!craft.Body.CanDrive && !motorAudio.isPlaying && !faultAudio.isPlaying,
    "Drive audio must stop when the hovercraft settles.");
return new { turn, course, distance, drift, count, credited, paused, handover = craft.TurretController == player,
    pieces = pieces.Count, drop, removed = cells - part.Remaining, travel, soundEnabled, idlePitch, peakPitch, idleGain, peakGain };
