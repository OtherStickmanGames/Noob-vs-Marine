// Fresh Moon Valley, slot B1. Recreate the decision at the end of a reverse
// on the intact map. Preserve the real home, terrain, aiming and motor.
using UnityEngine;
using Unity.Collections;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

const int pad=1;
var start = new Vector3(245f,12,427.88f);
var goal = new Vector3(244,9,354);
var axis = Vector3.back;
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
    float distance=Vector3.Distance(first,pilot.Home);
    Check(distance>22 && distance<25,"Unexpected pad "+pilot.Home+" from "+first);
    // Restore the blocked direction and lack of progress at the apron.
    typeof(SkatDriver).GetMethod("Replan",flags).Invoke(pilot,null);
    void Set(string key, object value) => typeof(SkatDriver).GetField(key,flags).SetValue(pilot,value);
    Set("avoid",new Vector3(245,11,403));
    Set("avoidUntil",Time.time+5);
    Set("progressPoint",first);
    Set("progressAt",Time.time-5.1f);
    Set("launchUntil",0f);
    Set("triedRecovery",false);
    float t0=Time.time, moving=-1;
    while(Time.time-t0<13 && craft.Driver.Seated && Vector3.Distance(rb.position,pilot.Home)>6.5f)
    {
        await Tick("return");
        if(moving<0 && Vector3.Distance(first,rb.position)>1) moving=Time.time-t0;
    }
    float left=Vector3.Distance(rb.position,pilot.Home);
    Check(craft.Driver.Seated && pilot.Order==SkatOrder.Regroup && left<=6.5f && nav.Revision==revision,
        $"Did not return home. Order {pilot.Order}, goal {pilot.Destination}, left {left}, position {rb.position}, revision {nav.Revision}.");
    return new {pose,feet,first=first.ToString(),after=rb.position.ToString(),home=pilot.Home.ToString(),
        distance,left,moving,elapsed=Time.time-t0,pilot.PlanCount,revision};
}
finally
{
    saved.CopyTo(zones,0);
    foreach (var b in bots) if(b && !b.gameObject.activeSelf) b.gameObject.SetActive(true);
    foreach (var p in others) if(p) p.enabled=true;
    if(ai) ai.enabled=wasEnabled;
}
