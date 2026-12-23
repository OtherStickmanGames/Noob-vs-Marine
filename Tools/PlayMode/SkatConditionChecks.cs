// Pipeline script eval, fresh Confrontation before choosing a team. Disposable match.
// Set preview to true for the in-game view with one disabled front pod.
using UnityEngine;
using UnityEngine.UI;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;

bool preview = false;
void Expect(bool ok, string description)
{
    if (!ok) throw new System.InvalidOperationException(description);
}
var game = GameManager.Single;
Expect(Application.isPlaying && game && !game.player && WorldGeneratorInit.MapIdx == 3, "Start a fresh match.");
float start = Time.realtimeSinceStartup;
async Task Until(System.Func<bool> done, string stage)
{
    while (!done())
    {
        Expect(Application.isPlaying && Time.realtimeSinceStartup - start < 45, "Timeout " + stage);
        await Task.Yield();
    }
}
Task Delay(float seconds)
{
    float due = Time.time + seconds;
    return Until(() => Time.time >= due, "settling");
}
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
int teamSize = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
await Until(() => game.mapGenerated && Pathfinder.Single && Pathfinder.Single.Ready &&
    game.allPlayers.Count >= 2 * teamSize && SkatFleet.At(0), "spawning");
var craft = SkatFleet.At(0);
var b = craft.Body;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
var bots = game.allPlayers.Where(x => x && x.isActiveAndEnabled && x.TryGetComponent<PathfinderAgent>(out _)).ToArray();
bool enabled = ai.enabled;
var ui = UnityEngine.Object.FindFirstObjectByType<SkatPlayer>();
var panel = ui.transform.Find("Skat HUD/Skat condition");
var feedback = ShotFeedback.Instance;
int FxCount() => (int)typeof(ShotFeedback).GetField("hullCount", flags).GetValue(feedback);
bool HasFx(string kind)
{
    var array = (System.Array)typeof(ShotFeedback).GetField("particles", flags).GetValue(feedback);
    int n = (int)typeof(ShotFeedback).GetField("count", flags).GetValue(feedback);
    var field = array.GetType().GetElementType().GetField("kind");
    for (int i = 0; i < n; i++)
        if (field.GetValue(array.GetValue(i)).ToString() == kind) return true;
    return false;
}
string Label(string child) => panel.Find(child).GetComponent<Text>().text;
bool State(string russian, string english) => Label("State") == (Language.Rus ? russian : english);
var ids = new List<Vector3>();
int Flicker()
{
    craft.transform.Find("Skat hull").GetComponent<MeshFilter>().sharedMesh.GetUVs(3, ids);
    return ids.Count(t => t.z > 0 && t.x < 0);
}
void Damage(float x, float y, float z, float r) => craft.Damage(craft.transform.TransformPoint(x,y,z),r);
bool keep = false;
try
{
    ai.enabled = false;
    foreach (var bot in bots) bot.gameObject.SetActive(false);
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    await Until(() => game.player && game.player.Character.characterController, "player");
    var actor = game.player.Character;
    var cc = actor.characterController;
    async Task Enter(VehicleSeat seat)
    {
        cc.enabled = false;
        actor.transform.position = seat.EntryPoint(craft.transform.position + Vector3.left*3) + Vector3.up * .18f;
        cc.enabled = true;
        Physics.SyncTransforms();
        await Until(() => cc.isGrounded, "player landing");
        Expect(!panel.gameObject.activeInHierarchy && seat.TryEnter(actor), "Boarding from foot");
        await Until(() => seat.Seated && panel.gameObject.activeInHierarchy, "condition UI");
        await Delay(.55f);
        var renderer = panel.GetComponent<CanvasRenderer>();
        Expect(renderer && !renderer.cull && renderer.materialCount > 0 && renderer.GetMesh() &&
            renderer.GetMesh().vertexCount > 200, "Missing HUD background, gauges or vehicle diagram.");
    }
    await Enter(craft.Driver);
    typeof(SkatPlayer).GetField("yaw", flags).SetValue(ui, 75f);
    typeof(SkatPlayer).GetField("pitch", flags).SetValue(ui, 17f);
    await Delay(.7f);
    Expect(!b.HasDamage && State("ИСПРАВЕН","ONLINE") && Label("Value 1") == "4/4" &&
        Label("Value 0") == "100%" && Flicker() == 0 && FxCount() == 0, "Wrong intact state.");
    Damage(-1.125f,.44f,2.0625f,.38f);
    Expect(HasFx("HullSpark"), "No impact sparks at the damaged pod.");
    await Delay(.13f);
    int lamps = Flicker();
    Expect(b.HasDamage && b.LiftCount == 4 && lamps > 0 && State("ПОВРЕЖДЁН","DAMAGED"),
        "Expected a partly damaged live pod, flicker vertices=" + lamps + " lifts=" + b.LiftCount + " HUD=" + Label("State"));
    Expect(HasFx("HullSmoke"), "Partly damaged pod emitted no smoke.");
    Damage(-1.125f,.44f,2.0625f,.66f);
    await Delay(1.1f);
    int effects = FxCount();
    Expect(b.CanDrive && !b.LiftIntact(0) && b.LiftCount == 3 && Label("Value 1") == "3/4" &&
        effects > 0 && effects <= 68, "Single pod failure or FX budget");
    Expect(panel.GetComponentsInChildren<Text>().All(x => x.preferredWidth <= x.rectTransform.rect.width + 1),
        "HUD label too wide.");
    if (preview)
    {
        keep = true;
        return new { preview, lamps, effects, state = Label("State"), lifts = Label("Value 1") };
    }
    var detail = typeof(ShotFeedback).GetMethod("VehicleDetail", flags);
    int Detail(Vector3 p) => (int)detail.Invoke(feedback, new object[] { p });
    var eye = game.MainCamera.transform;
    Expect(Detail(eye.position + eye.forward * 5) > 0 && Detail(eye.position + eye.forward * 76) == 0 &&
        Detail(eye.position - eye.forward * 5) == 0, "Unexpected vehicle FX culling.");
    float previousScale = Time.timeScale;
    try
    {
        Time.timeScale = 0;
        await Until(() => !panel.gameObject.activeInHierarchy, "pause");
        Expect(Detail(eye.position + eye.forward * 5) == 0, "Vehicle effects still emitting while paused.");
    }
    finally { Time.timeScale = previousScale; }
    await Until(() => panel.gameObject.activeInHierarchy && Label("Value 1") == "3/4", "resume");
    Damage(1.125f,.44f,2.0625f,.66f);
    await Delay(.9f);
    Expect(!b.CanDrive && b.CanOperate && State("БЕЗ ХОДА","GROUNDED") && Label("Value 1") == "2/4",
        "Loss of drive should leave the second post online.");
    Expect(craft.Driver.TryExit(), "No driver exit.");
    await Until(() => !VehicleSeat.For(actor) && !panel.gameObject.activeInHierarchy && cc.enabled, "exit");
    await Enter(craft.Operator);
    Expect(State("БЕЗ ХОДА","GROUNDED") && b.CanOperate, "Second seat did not restore the same state.");
    Damage(0,.75f,-2.2f,.8f);
    await Delay(.3f);
    Expect(!b.Powered && !b.CanOperate && State("НЕТ ПИТАНИЯ","NO POWER") && Flicker() == 0,
        "Power loss did not update the diagram and lights: " + Label("State"));
    Expect(craft.Operator.TryExit(), "No operator exit.");
    await Until(() => !VehicleSeat.For(actor) && !panel.gameObject.activeInHierarchy, "exit on foot");
    return new { lamps, effects, damaged = true, powerOff = true, bothSeats = true, hiddenAfterExit = true,
        diagram = true, sparks = true, smoke = true, pause = true, culling = true };
}
finally
{
    if (!keep)
    {
        foreach (var bot in bots) if (bot) bot.gameObject.SetActive(true);
        ai.enabled = enabled;
    }
}
