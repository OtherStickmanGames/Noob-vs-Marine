// Unity Pipeline script eval --timeout 180. Fresh Game, before choosing a team.
// Straight, unassisted runs with the player's normal controls. The only
// writes to the rigidbody are staging the start of each independent run.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;

var game = GameManager.Single;
var world = WorldGeneratorInit.Inst;
int map = WorldGeneratorInit.MapIdx;
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
float started = Time.realtimeSinceStartup;
void Require(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}
async Task Tick()
{
    Require(Application.isPlaying && game && !game.GameComplete && Time.timeScale == 1 &&
        Time.realtimeSinceStartup-started < 166, "Match interrupted or test timeout.");
    await Task.Yield();
}
Require(Application.isPlaying && game && !game.player && world && map == 7,
    "Start a fresh Jungle Shrine (7), before choosing a team.");
int teamSize = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
    game.allPlayers.Count < 2*teamSize || !SkatFleet.At(0)) await Tick();
var craft = SkatFleet.At(0);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var nav = Pathfinder.Single.Navigator;
int ground = LayerMask.GetMask("Ground");
int initialRevision = nav.Revision;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool previouslyEnabled = ai.enabled;
var bots = game.allPlayers.Where(a => a && a.isActiveAndEnabled &&
    a.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var boxes = craft.GetComponentsInChildren<BoxCollider>().Where(b => b.attachedRigidbody == rb && !b.isTrigger).ToArray();
var hits = new Collider[4];
var route = typeof(SkatDriver).GetField("route",flags).GetValue(pilot);
var type = route.GetType();
var begin = (System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>)type.GetMethod("Begin")
    .CreateDelegate(typeof(System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>),route);
var step = (System.Action<SurfaceNavigator>)type.GetMethod("Advance")
    .CreateDelegate(typeof(System.Action<SurfaceNavigator>),route);
var busy = (System.Func<bool>)type.GetProperty("Searching").GetMethod
    .CreateDelegate(typeof(System.Func<bool>),route);
var reset = (System.Action)type.GetMethod("Reset").CreateDelegate(typeof(System.Action),route);
var segments = new List<(string name,Vector3 from,Vector3 to)>();
void Pair(string name,Vector3 a,Vector3 b)
{
    segments.Add((name+"-down",a,b));
    segments.Add((name+"-up",b,a));
}
Pair("stair",new Vector3(250,23,140),new Vector3(250,15,189));
Pair("west",new Vector3(216,23,106),new Vector3(166,19,106));
Pair("east",new Vector3(284,23,106),new Vector3(334,19,106));
float[] throttles = { .7f, .35f };
var plans = new List<object>();
var runs = new List<object>();
var planned = new bool[segments.Count];
var misses = new List<string>();
StarterAssets.StarterAssetsInputs controls = null;
bool Pad(Vector3 p) => Physics.Raycast(p+Vector3.up*2,Vector3.down,out var hit,4,ground,
    QueryTriggerInteraction.Ignore) && Mathf.Abs(hit.point.y-p.y)<.05f;
void Stage(Vector3 p,Vector3 forward)
{
    rb.linearVelocity = rb.angularVelocity = Vector3.zero;
    rb.position = p + Vector3.up*.55f;
    rb.rotation = Quaternion.LookRotation(forward);
    Physics.SyncTransforms();
}
// Geometric proximity to ground for the nine physical hull boxes. This is
// sampled once per observed physics tick, not a count of collision callbacks.
bool NearTerrain()
{
    foreach(var b in boxes)
    {
        if (!b.enabled) continue;
        if (Physics.OverlapBoxNonAlloc(rb.position + rb.rotation*b.center,
            b.size*.5f+Vector3.one*.025f,hits,rb.rotation,ground,QueryTriggerInteraction.Ignore)>0)
            return true;
    }
    return false;
}
try
{
    ai.enabled=false;
    foreach(var bot in bots) bot.gameObject.SetActive(false);
    Require(initialRevision==0 && world.StructuralIntegrity.ActiveFragmentCount==0 && boxes.Length>0,
        "Need intact terrain and an undamaged vehicle.");
    for(int i=0;i<segments.Count;i++)
    {
        var path=segments[i];
        Require(Pad(path.from) && Pad(path.to),"Unexpected terrain at endpoints: "+path.name);
        var axis=Vector3.ProjectOnPlane(path.to-path.from,Vector3.up).normalized;
        begin(nav,path.from+Vector3.up*.55f,path.to,Vector3.zero);
        while(busy()){step(nav);await Tick();}
        int count=pilot.PointCount;
        float side=0;
        for(int j=0;j<count;j++)
            side=Mathf.Max(side,Mathf.Abs(Vector3.Dot(Vector3.Cross(Vector3.up,axis),pilot.Point(j)-path.from)));
        planned[i]=count>1 && Vector3.Distance(pilot.Point(count-1),path.to)<=4.01f;
        plans.Add(new {path.name,from=path.from.ToString(),to=path.to.ToString(),count,route=planned[i],maxSide=side});
        reset();
    }

    Stage(segments[0].from,Vector3.forward);
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(craft.Team);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    while(!game.player || !game.player.Character || !game.player.Character.characterController) await Tick();
    controls=UnityEngine.Object.FindFirstObjectByType<StarterAssets.StarterAssetsInputs>();
    var driver=game.player.Character;
    var cc=driver.characterController;
    cc.enabled=false;
    driver.transform.position=craft.Driver.EntryPoint(rb.position+Vector3.right*5)+Vector3.up*.18f;
    cc.enabled=true;
    Physics.SyncTransforms();
    while(!cc.isGrounded) await Tick();
    Require(controls && craft.Driver.TryEnter(driver),"Driver boarding failed.");
    while(!craft.Driver.Seated) await Tick();

    foreach(float throttle in throttles)
    for(int i=0;i<segments.Count;i++)
    {
        var path=segments[i];
        var delta=Vector3.ProjectOnPlane(path.to-path.from,Vector3.up);
        var forward=delta.normalized;
        var right=Vector3.Cross(Vector3.up,forward);
        controls.MoveInput(Vector2.zero);
        await Tick();
        await Tick();
        Stage(path.from,forward);
        float settle=Time.time;
        while(Time.time-settle<.3f) await Tick();
        Require(Vector3.Distance(rb.position,path.from+Vector3.up*.55f)<.15f, "Blocked starting point "+path.name);
        float t0=Time.time,advanced=t0,stamp=Time.fixedTime;
        float best=0,side=0,peak=0,minY=rb.position.y;
        int contacts=0,samples=0;
        string firstContact=null;
        bool reached=false;
        controls.MoveInput(Vector2.up*throttle);
        while(Time.time-t0<12f)
        {
            await Tick();
            Require(craft && craft.Driver.Seated && craft.Driver.Occupant==driver && craft.Body.CanDrive &&
                !driver.IsAnig && !driver.IsStun,"Driver lost during "+path.name);
            if(Time.fixedTime==stamp)continue;
            stamp=Time.fixedTime;
            float along=Vector3.Dot(rb.position-path.from,forward);
            side=Mathf.Max(side,Mathf.Abs(Vector3.Dot(rb.position-path.from,right)));
            peak=Mathf.Max(peak,craft.Motor.Speed);
            minY=Mathf.Min(minY,rb.position.y);
            samples++;
            if(NearTerrain()){contacts++;firstContact??=rb.position.ToString();}
            if(along>best+.25f){best=along;advanced=Time.time;}
            if(along>=delta.magnitude-.25f)
            {
                reached=side<1f && Mathf.Abs(rb.position.y-.55f-path.to.y)<.5f;
                break;
            }
            if(Time.time-advanced>2f || minY<Mathf.Min(path.from.y,path.to.y)-1 || side>1f)break;
        }
        controls.MoveInput(Vector2.zero);
        Require(peak>1 && samples>0,"No player motion recorded for "+path.name);
        if(reached && !planned[i])misses.Add(path.name+"@"+throttle);
        runs.Add(new {path.name,throttle,reached,at=rb.position.ToString(),seconds=Time.time-t0,peak,
            side,minY,nearGround=contacts,samples,firstContact});
    }
    Require(nav.Revision==initialRevision && world.StructuralIntegrity.ActiveFragmentCount==0,
        "Terrain changed while comparing drives.");
    return new {map,revision=nav.Revision,plans,runs,misses};
}
finally
{
    if(controls) controls.MoveInput(Vector2.zero);
    reset();
    foreach(var bot in bots)if(bot && !bot.gameObject.activeSelf)bot.gameObject.SetActive(true);
    if(ai)ai.enabled=previouslyEnabled;
}
