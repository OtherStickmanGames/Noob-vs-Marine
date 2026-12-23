// Unity Pipeline script eval --timeout 110. Fresh Game scene before team selection.
// Replay the exact one-way player successes missed by the old planner on maps 0, 2, 4, 5, 6.
// On 2 and 5 run a second match with reverse=true. On 4 the two routes are independent.
// Staging only. Infantry, reservations, steering, damage and the live map remain unchanged during the run.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;

bool reverse = false;
var game = GameManager.Single;
var world = WorldGeneratorInit.Inst;
int index = WorldGeneratorInit.MapIdx;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
float began = Time.realtimeSinceStartup;
void Require(bool ok, string reason)
{
    if (!ok) throw new System.InvalidOperationException(reason);
}
async Task Tick()
{
    Require(Application.isPlaying && game && !game.GameComplete && Time.timeScale == 1 &&
        Time.realtimeSinceStartup - began < 100, "Interrupted or timed out in grade check.");
    await Task.Yield();
}
Require(Application.isPlaying && game && world && !game.player,
    "Use a fresh Game scene before choosing a team.");
var tests = new List<(string name,int slot,Vector3 from,Vector3 to)>();
void Both(string name, Vector3 a, Vector3 b)
{
    tests.Add((name+(reverse?"-":"+"),0,reverse?b:a,reverse?a:b));
}
switch(index)
{
    case 0: tests.Add(("gallery-",0,new Vector3(208,23,164),new Vector3(208,8,109))); break;
    case 2: Both("viaduct",new Vector3(215,11,96),new Vector3(215,19,140)); break;
    case 4:
        tests.Add(("depot-",0,new Vector3(219,6,386),new Vector3(219,7,426)));
        tests.Add(("shelf-",2,new Vector3(187,19,144),new Vector3(187,8,99)));
        break;
    case 5: Both("temple",new Vector3(250,15,155),new Vector3(250,20,185)); break;
    case 6:
        // Use A2 itself, which would otherwise be parked across the measured lane.
        tests.Add(("depot-",2,new Vector3(249,10,115),new Vector3(249,12,75)));
        break;
    default: throw new System.Exception("Use map 0, 2, 4, 5 or 6.");
}
int n=tests.Count;
var ids=Enumerable.Range(0,n).ToArray();
var label=tests.Select(s=>s.name).ToArray();
var start=tests.Select(s=>s.from).ToArray();
var goal=tests.Select(s=>s.to).ToArray();
int size = (int)typeof(GameManager).GetField("teamSize",flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready || game.allPlayers.Count < 2*size ||
    SkatFleet.Count==0 || Enumerable.Range(0,SkatFleet.Count).Any(i=>!SkatFleet.At(i))) await Tick();
var nav = Pathfinder.Single.Navigator;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var bots = game.allPlayers.Where(a => a && a.isActiveAndEnabled && a.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var drivers = bots.Where(a => a.team==Character.Team.One && !a.IsAnig && !a.IsStun && !a.grenkaThrowing).Take(n).ToArray();
Require(drivers.Length==n && nav.Revision==0 && world.StructuralIntegrity.ActiveFragmentCount==0, "Need intact terrain and available drivers.");
var paths = new Vector3[n][];
var saved = new Vector3[n][];
var feet = new string[n];
var fleet=tests.Select(s=>SkatFleet.At(s.slot)).ToArray();
Require(fleet.All(c=>c && !c.Occupied && c.Team==Character.Team.One && c.Pilot.enabled),"Use the normal fleet with at least two vehicles per team.");
var otherPilots=Enumerable.Range(0,SkatFleet.Count).Select(i=>SkatFleet.At(i)).Where(c=>!fleet.Contains(c) && c.Pilot.enabled).Select(c=>c.Pilot).ToArray();
var orders = typeof(SkatDriver).GetField("orders",flags);
var arena = orders.FieldType.GetField("arena",flags);
var zones = arena.FieldType.GetField("Zones");
var crossing = typeof(SkatDriver).GetField("crossing",flags);
var arrival = typeof(SkatDriver).GetField("arrivedAt",flags);
int ground = LayerMask.GetMask("Ground");
var blocked = typeof(SkatDriver).GetProperty("RouteBlocked",flags|BindingFlags.Public);
var approach = typeof(SkatCompanion).GetMethod("ClearApproach",BindingFlags.Static|BindingFlags.NonPublic);
bool Pad(Vector3 p,Vector3 direction)
{
    // The player probe used the highest of nine points under the hull, not
    // necessarily the centre column. Use the same convention on a stepped deck.
    float top=float.NegativeInfinity,bottom=float.PositiveInfinity;
    Vector3 lateral=Vector3.Cross(Vector3.up,direction);
    for(int a=-1;a<=1;a++)
    for(int b=-1;b<=1;b++)
    {
        var origin=p+direction*a*2.8f+lateral*b*1.25f+Vector3.up*3.5f;
        if(!Physics.Raycast(origin,Vector3.down,out var hit,7f,ground,QueryTriggerInteraction.Ignore) || hit.normal.y<.8f)
            return false;
        top=Mathf.Max(top,hit.point.y);
        bottom=Mathf.Min(bottom,hit.point.y);
    }
    return Mathf.Abs(top-p.y)<.05f && top-bottom<=3.05f;
}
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
        do { await Tick(); } while((!motion.HasFooting || !cc.isGrounded) && Time.time-placed<.8f);
        if(!motion.HasFooting || !cc.isGrounded || c.Driver.CheckEntry(actor)!=VehicleSeat.Entry.Walk)continue;
        if(!(bool)approach.Invoke(null,new object[]{actor,motion,door,null}))continue;
        return actor.transform.position.ToString();
    }
    throw new System.Exception("No supported boarding side at "+c.transform.position);
}
try
{
    ai.enabled=false;
    foreach(var actor in bots) if(!drivers.Contains(actor)) actor.gameObject.SetActive(false);
    foreach(var pilot in otherPilots) pilot.enabled=false;
    var bodies=fleet.Select(c=>c.GetComponent<Rigidbody>()).ToArray();
    var axis=ids.Select(i=>Vector3.ProjectOnPlane(goal[i]-start[i],Vector3.up).normalized).ToArray();
    foreach(int i in ids)
    {
        var vehicle=fleet[i];
        Require(vehicle.Team==Character.Team.One && Pad(start[i],axis[i]) && Pad(goal[i],axis[i]),"Unexpected team or surface on "+label[i]);
        var values=(Vector3[])zones.GetValue(arena.GetValue(orders.GetValue(vehicle.Pilot)));
        paths[i]=values;
        saved[i]=(Vector3[])values.Clone();
        for(int j=0;j<values.Length;j++) values[j]=goal[i];
        var rb=bodies[i];
        rb.linearVelocity=rb.angularVelocity=Vector3.zero;
        rb.position=start[i]+Vector3.up*.55f;
        rb.rotation=Quaternion.LookRotation(axis[i]);
    }
    Physics.SyncTransforms();
    float settled=Time.time;
    while(Time.time-settled<.35f) await Tick();
    foreach(int i in ids)
    {
        Require(Vector3.Distance(bodies[i].position,start[i]+Vector3.up*.55f)<.25f,"Unstable start "+label[i]);
        feet[i]=await StageBot(fleet[i],drivers[i],axis[i]);
    }
    // Once the team is selected only normal recruitment and driving decide the outcome.
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.Two);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    float joined=Time.time;
    var seatedAt=new float[n];
    var best=ids.Select(i=>Vector3.Distance(start[i],goal[i])).ToArray();
    var side=new float[n];
    var speed=new float[n];
    var atTime=new float[n];
    var end=new string[n];
    var pose=new string[n];
    var phase=new string[n];
    var trace=ids.Select(i=>new System.Text.StringBuilder()).ToArray();
    var frames=new float[n];
    var plans=new int[n];
    var locked=new bool[n];
    while(end.Any(s=>s==null))
    {
        await Tick();
        float t=Time.time-joined;
        foreach(int i in ids)
        {
            if(end[i]!=null)continue;
            var c=fleet[i];
            Require(c && c==SkatFleet.At(tests[i].slot) && c.Body.CanDrive && !drivers[i].IsAnig,"Driver or machine lost on "+label[i]);
            var p=c.Pilot;
            var rb=bodies[i];
            var pos=rb.position;
            bool seated=c.Driver.Seated;
            if(seated)
            {
                Require(c.Driver.Occupant==drivers[i],"Unexpected driver on "+label[i]);
                if(seatedAt[i]==0) seatedAt[i]=t;
            }
            float distance=Vector3.Distance(pos-Vector3.up*.55f,goal[i]);
            best[i]=Mathf.Min(best[i],distance);
            side[i]=Mathf.Max(side[i],Mathf.Abs(Vector3.Dot(pos-start[i],Vector3.Cross(Vector3.up,axis[i]))));
            speed[i]=Mathf.Max(speed[i],c.Motor.Speed);
            if(t>=frames[i])
            {
                frames[i]=t+1;
                trace[i].Append($"\n{t:F1}s {pos} v{c.Motor.Speed:F1} #{p.PlanCount} {crossing.GetValue(p)} {p.Order}->{p.Destination}");
            }
            if(seated && distance<=6.1f && c.Motor.Speed<.55f && (float)arrival.GetValue(p)>0)end[i]="arrived";
            else if(seatedAt[i]>0 && !seated) end[i]="left";
            else if(t>=35f) end[i]=seatedAt[i]==0?"no boarding":"timeout";
            if(end[i]!=null)
            {
                atTime[i]=t;
                pose[i]=pos.ToString();
                phase[i]=crossing.GetValue(p).ToString();
                plans[i]=p.PlanCount;
                locked[i]=blocked!=null && (bool)blocked.GetValue(p);
            }
        }
    }
    Require(nav.Revision==0 && world.StructuralIntegrity.ActiveFragmentCount==0,"Map changed during test.");
    return new {index,reverse,revision=nav.Revision,results=ids.Select(i=>new{
        name=label[i],slot=tests[i].slot,footStart=feet[i],routeBlocked=locked[i],from=start[i].ToString(),to=goal[i].ToString(),result=end[i],position=pose[i],
        closest=best[i],maxLateral=side[i],peak=speed[i],boardedAt=seatedAt[i],finishedAt=atTime[i],
        plans=plans[i],phase=phase[i],failureTrace=end[i]=="arrived"?null:trace[i].ToString()
    }).ToArray()};
}
finally
{
    foreach(int i in ids) if(saved[i]!=null) saved[i].CopyTo(paths[i],0);
    foreach(var bot in bots) if(bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    foreach(var p in otherPilots) if(p) p.enabled=true;
    if(ai) ai.enabled=wasActive;
}
