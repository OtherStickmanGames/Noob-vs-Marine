// Unity Pipeline script eval --timeout 90 in a fresh Jungle Shrine, before team selection.
// Three isolated autonomous drivers, same start points and goals as SkatGradeChecks.
// Repeat in another fresh match with climbing=true to test the opposite direction.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;

bool climbing = false;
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
        Time.realtimeSinceStartup - began < 80, "Interrupted or timed out in grade check.");
    await Task.Yield();
}
Require(Application.isPlaying && game && world && index == 7 && !game.player,
    "Use a fresh Game scene on Jungle Shrine before choosing a team.");
int size = (int)typeof(GameManager).GetField("teamSize",flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready || game.allPlayers.Count < 2*size) await Tick();
var nav = Pathfinder.Single.Navigator;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasActive = ai.enabled;
var map = world.maps[index];
var bots = game.allPlayers.Where(a => a && a.isActiveAndEnabled && a.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var drivers = bots.Where(a => a.team==Character.Team.One && !a.IsAnig && !a.IsStun && !a.grenkaThrowing).Take(3).ToArray();
Require(drivers.Length==3 && nav.Revision==0 && world.StructuralIntegrity.ActiveFragmentCount==0, "Need intact terrain and three bots.");
var label = new[]{"stair","west","east"};
var upper = new[]{new Vector3(250,23,140),new Vector3(216,23,106),new Vector3(284,23,106)};
var lower = new[]{new Vector3(250,15,189),new Vector3(166,19,106),new Vector3(334,19,106)};
var start = climbing ? lower : upper;
var goal = climbing ? upper : lower;
var paths = new Vector3[3][];
var saved = new Vector3[3][];
var ids = new[]{0,1,2};
var orders = typeof(SkatDriver).GetField("orders",flags);
var arena = orders.FieldType.GetField("arena",flags);
var zones = arena.FieldType.GetField("Zones");
var crossing = typeof(SkatDriver).GetField("crossing",flags);
var arrival = typeof(SkatDriver).GetField("arrivedAt",flags);
int ground = LayerMask.GetMask("Ground");
bool Pad(Vector3 p) => Physics.Raycast(p+Vector3.up*2,Vector3.down,out var hit,4,ground,QueryTriggerInteraction.Ignore)
    && Mathf.Abs(hit.point.y-p.y)<.05f;
try
{
    ai.enabled=false;
    foreach(var actor in bots) if(!drivers.Contains(actor)) actor.gameObject.SetActive(false);
    if(SkatFleet.Count!=6)
    {
        int old=map.vehiclesPerTeam;
        try {map.vehiclesPerTeam=3;SkatFleet.Install(world,map,map.terrainStyle);}
        finally {map.vehiclesPerTeam=old;}
    }
    while(Enumerable.Range(0,6).Any(i=>!SkatFleet.At(i))) await Tick();
    var fleet=ids.Select(i=>SkatFleet.At(2*i)).ToArray();
    var bodies=fleet.Select(c=>c.GetComponent<Rigidbody>()).ToArray();
    var movement=drivers.Select(a=>a.GetComponent<MoveComponent>()).ToArray();
    var axis=ids.Select(i=>Vector3.ProjectOnPlane(goal[i]-start[i],Vector3.up).normalized).ToArray();
    foreach(int i in ids)
    {
        var vehicle=fleet[i];
        Require(vehicle.Team==Character.Team.One && Pad(start[i]) && Pad(goal[i]),"Unexpected team or surface on "+label[i]);
        var values=(Vector3[])zones.GetValue(arena.GetValue(orders.GetValue(vehicle.Pilot)));
        paths[i]=values;
        saved[i]=(Vector3[])values.Clone();
        for(int j=0;j<values.Length;j++) values[j]=goal[i];
        var rb=bodies[i];
        rb.linearVelocity=rb.angularVelocity=Vector3.zero;
        rb.position=start[i]+Vector3.up*.55f;
        rb.rotation=Quaternion.LookRotation(axis[i]);
        var actor=drivers[i];
        actor.GetComponent<PathfinderAgent>().StopNavigation();
        actor.IsShot=false;
        movement[i].Jump=false;
        movement[i].Brake();
        actor.characterController.enabled=false;
        actor.transform.position=start[i]+Vector3.Cross(Vector3.up,axis[i])*4+Vector3.up*.2f;
        actor.characterController.enabled=true;
    }
    Physics.SyncTransforms();
    while(movement.Any(m=>!m.HasFooting)) await Tick();
    // Only from this point may the three pilots recruit and issue steering commands.
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.Two);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    float joined=Time.time;
    var seatedAt=new float[3];
    var best=ids.Select(i=>Vector3.Distance(start[i],goal[i])).ToArray();
    var side=new float[3];
    var speed=new float[3];
    var atTime=new float[3];
    var end=new string[3];
    var pose=new string[3];
    var phase=new string[3];
    var trace=ids.Select(i=>new System.Text.StringBuilder()).ToArray();
    var frames=new float[3];
    var plans=new int[3];
    while(end.Any(s=>s==null))
    {
        await Tick();
        float t=Time.time-joined;
        foreach(int i in ids)
        {
            if(end[i]!=null)continue;
            var c=fleet[i];
            Require(c && c==SkatFleet.At(2*i) && c.Body.CanDrive && !drivers[i].IsAnig,"Driver or machine lost on "+label[i]);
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
            }
        }
    }
    Require(nav.Revision==0 && world.StructuralIntegrity.ActiveFragmentCount==0,"Map changed during test.");
    return new {index,climbing,revision=nav.Revision,results=ids.Select(i=>new{
        name=label[i],from=start[i].ToString(),to=goal[i].ToString(),result=end[i],position=pose[i],
        closest=best[i],maxLateral=side[i],peak=speed[i],boardedAt=seatedAt[i],finishedAt=atTime[i],
        plans=plans[i],phase=phase[i],failureTrace=end[i]=="arrived"?null:trace[i].ToString()
    }).ToArray()};
}
finally
{
    foreach(int i in ids) if(saved[i]!=null) saved[i].CopyTo(paths[i],0);
    foreach(var bot in bots) if(bot && !bot.gameObject.activeSelf) bot.gameObject.SetActive(true);
    if(ai) ai.enabled=wasActive;
}
