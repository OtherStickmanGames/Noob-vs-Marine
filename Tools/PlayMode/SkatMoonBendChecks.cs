// Fresh Moonlit Valley. Recreate B1's detour from the intact apron and
// let the production route search, turn controller and motor handle the climb.
using UnityEngine;
using Unity.Collections;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

const int pad=1;
var start = new Vector3(244.06f,9,397.2f);
var goal = new Vector3(247,12,450);
var axis = Vector3.forward;
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
var game = GameManager.Single;
var began = Time.realtimeSinceStartup;
var trace = new System.Text.StringBuilder();
void Check(bool ok, string why)
{
    if (!ok) throw new System.InvalidOperationException(why + trace);
}
async Task Tick(string stage)
{
    await Task.Yield();
    Check(Application.isPlaying && game && !game.GameComplete && Time.timeScale == 1 &&
        Time.realtimeSinceStartup-began < 80, "Interrupted or timed out during " + stage);
}
Check(Application.isPlaying && WorldGeneratorInit.MapIdx == 6 && game && !game.player,
    "Expected fresh Moon in Play Mode.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
    game.allPlayers.Count < size*2 || !SkatFleet.At(pad)) await Tick("world generation");
var nav = Pathfinder.Single.Navigator;
var revision = nav.Revision;
var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasEnabled = ai.enabled;
var bots = game.allPlayers.Where(c=>c && c.isActiveAndEnabled && c.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var driver = bots.First(c=>c.team == craft.Team && !c.IsAnig && !c.IsStun && !c.grenkaThrowing);
var walk = driver.GetComponent<MoveComponent>();
var agent = driver.GetComponent<PathfinderAgent>();
var others = Enumerable.Range(0, SkatFleet.Count).Select(i=>SkatFleet.At(i))
    .Where(c=>c && c!=craft && c.Pilot.enabled).Select(c=>c.Pilot).ToArray();
var orders = typeof(SkatDriver).GetField("orders", flags).GetValue(pilot);
var arena = orders.GetType().GetField("arena", flags).GetValue(orders);
var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
var saved = (Vector3[])zones.Clone();

int ground = 1<<9;
async Task<string> StageBot(SkatCraft c, Character actor, Vector3 axis)
{
    var motion=actor.GetComponent<MoveComponent>();
    var cc=actor.characterController;
    var scale=actor.transform.lossyScale;
    float radius=cc.radius*Mathf.Max(scale.x,scale.z);
    float height=cc.height*scale.y;
    var side=Vector3.Cross(Vector3.up,axis);
    foreach(float offset in new[]{.45f,.25f,.55f})
    foreach(float sign in new[]{1f,-1f})
    {
        var door=c.Driver.EntryPoint(c.transform.position+side*(sign*6));
        var origin=door+side*(offset*sign)+Vector3.up*1.45f;
        if(!Physics.Raycast(origin,Vector3.down,out var hit,3.1f,ground,QueryTriggerInteraction.Ignore) || hit.normal.y<.8f)continue;
        var baseAt=hit.point+Vector3.up*.05f;
        if(Physics.CheckCapsule(baseAt+Vector3.up*radius,baseAt+Vector3.up*(height-radius),radius,ground,QueryTriggerInteraction.Ignore))continue;
        actor.GetComponent<PathfinderAgent>().StopNavigation();
        actor.IsShot=false;
        motion.Jump=false;
        motion.Brake();
        cc.enabled=false;
        actor.transform.position=baseAt+Vector3.up*(height*.5f-cc.center.y*scale.y+.12f);
        cc.enabled=true;
        Physics.SyncTransforms();
        float placed=Time.time;
        do { await Tick("feet"); } while((!motion.HasFooting || !cc.isGrounded) && Time.time-placed<.8f);
        if(!motion.HasFooting || !cc.isGrounded || c.Driver.CheckEntry(actor)!=VehicleSeat.Entry.Walk)continue;
        return actor.transform.position.ToString();
    }
    throw new System.Exception("No supported boarding side at "+c.transform.position);
}
try
{
    ai.enabled=false;
    foreach (var p in others) p.enabled=false;
    foreach (var b in bots) if(b!=driver) b.gameObject.SetActive(false);
    for(int i=0;i<zones.Length;i++) zones[i]=goal;
    rb.position=start+Vector3.up*.55f;
    rb.rotation=Quaternion.LookRotation(axis);
    Physics.SyncTransforms();
    float settle=Time.time;
    while(Time.time-settle<.5f)await Tick("settling");
    string pose=rb.position.ToString();
    string feet=await StageBot(craft,driver,axis);
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    float since=Time.time;
    while (!craft.Driver.Seated && Time.time-since<12) await Tick("boarding");
    Check(craft.Driver.Seated,"No one boarded, start="+pose+" feet="+feet);
    while(pilot.PlanCount==0) await Tick("dispatch");
    var first=rb.position;
    int plans=pilot.PlanCount;
    typeof(SkatDriver).GetMethod("Avoid",flags).Invoke(pilot,new object[]{new Vector3(244.06f,9f,402.2f)});
    var phase=typeof(SkatDriver).GetField("crossing",flags);
    float t0=Time.time,at=0,peak=0,minX=first.x, last=-1;
    bool sawBend=false,reversed=false;
    while(Time.time-t0<20 && rb.position.z<406.8f)
    {
        await Tick("bend");
        var pos=rb.position;
        float t=Time.time-t0;
        string state=phase.GetValue(pilot).ToString();
        if(t-last>.8f){last=t;trace.Append($"\n{t:F1}s {pos} {state} {craft.Motor.Speed:F2}");}
        Check(craft.Driver.Seated && craft.Driver.Occupant==driver && nav.Revision==revision,"Lost driver or intact terrain");
        minX=Mathf.Min(minX,pos.x);
        sawBend|=pos.x<231 && Mathf.Abs(pos.z-397.5f)<1f;
        if(sawBend && state=="Reverse")reversed=true;
        if(pos.z>398.95f && at==0)at=pos.x;
        peak=Mathf.Max(peak,craft.Motor.Speed);
    }
    Check(sawBend && rb.position.z>=406.8f && !reversed,"No clean climb, x at lip "+at+" goal "+pilot.Destination);
    return new {first=first.ToString(),finish=rb.position.ToString(),at,minX,elapsed=Time.time-t0,peak,reversed,plans=pilot.PlanCount-plans,revision};
}
finally
{
    saved.CopyTo(zones,0);
    foreach (var b in bots) if(b && !b.gameObject.activeSelf) b.gameObject.SetActive(true);
    foreach (var p in others) if(p) p.enabled=true;
    if(ai) ai.enabled=wasEnabled;
}
