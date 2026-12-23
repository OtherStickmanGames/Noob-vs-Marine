// Unity Pipeline script eval --timeout 120. Fresh Game maps 0–6, before choosing a team.
// For map 7 use SkatGradeChecks. Both endpoints use the same ground and the
// same start pose for the driver planner and the independent player run.
// These are samples of the intact map, not a reconstruction of old craters.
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
        Time.realtimeSinceStartup-started < 110, "Match interrupted or test timeout.");
    await Task.Yield();
}
Require(Application.isPlaying && game && !game.player && world && map >= 0 && map < 7,
    "Select map 0 through 6, then start a fresh scene.");
int teamSize = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
    game.allPlayers.Count < 2*teamSize || SkatFleet.Count==0 || Enumerable.Range(0,SkatFleet.Count).Any(i=>!SkatFleet.At(i))) await Tick();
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
// Remove parked traffic from the control lane, including the two remote bays.
// Nothing in the terrain is disabled, destroyed, or rebuilt by the scenario.
var parked = Enumerable.Range(1,SkatFleet.Count-1).Select(i=>SkatFleet.At(i))
    .Where(c=>c).SelectMany(c=>c.GetComponentsInChildren<Collider>())
    .Where(b=>b && b.enabled && !b.isTrigger).ToArray();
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
var skipped = new List<string>();

// Endpoints are world coordinates near the expected deck, which may be below
// another surface. Correct only their height by sampling the actual deck.
bool Surface(ref Vector3 p,Vector3 direction)
{
    float top=float.NegativeInfinity,bottom=float.PositiveInfinity;
    Vector3 right=Vector3.Cross(Vector3.up,direction);
    for(int i=-1;i<=1;i++)
    for(int j=-1;j<=1;j++)
    {
        var origin=p+direction*i*2.8f+right*j*1.25f+Vector3.up*3.5f;
        if(!Physics.Raycast(origin,Vector3.down,out var hit,7f,ground,QueryTriggerInteraction.Ignore) ||
            hit.normal.y<.8f) return false;
        top=Mathf.Max(top,hit.point.y);
        bottom=Mathf.Min(bottom,hit.point.y);
    }
    if(top-bottom>3.05f)return false;
    p.y=top;
    return !Physics.CheckBox(p+Vector3.up*1.56f,new Vector3(1.48f,1.03f,2.96f),
        Quaternion.LookRotation(direction),ground,QueryTriggerInteraction.Ignore);
}
void Pair(string name,Vector3 a,Vector3 b)
{
    var forward=Vector3.ProjectOnPlane(b-a,Vector3.up).normalized;
    if(!Surface(ref a,forward) || !Surface(ref b,forward))
    {
        skipped.Add(name+" (unsafe endpoint)");
        return;
    }
    segments.Add((name+"+",a,b));
    segments.Add((name+"-",b,a));
}
switch(map)
{
    case 0:
        Pair("tunnel",new Vector3(192,7,100),new Vector3(192,7,161));
        Pair("gallery",new Vector3(208,7,109),new Vector3(208,23,164));
        break;
    case 1:
        Pair("cave",new Vector3(162,8,130),new Vector3(198,8,130));
        Pair("temple",new Vector3(224,25,266),new Vector3(224,8,299));
        break;
    case 2:
        Pair("depot",new Vector3(141,11,63),new Vector3(182,11,104));
        Pair("viaduct",new Vector3(215,11,96),new Vector3(215,19,140));
        break;
    case 3:
        Pair("citadel",new Vector3(178,17,238),new Vector3(231,29,238));
        Pair("plain",new Vector3(250,17,173),new Vector3(296,17,173));
        break;
    case 4:
        Pair("depot",new Vector3(219,7,426),new Vector3(219,7,386));
        Pair("shelf",new Vector3(187,7,99),new Vector3(187,19,144));
        Pair("bridge",new Vector3(195,23,165),new Vector3(228,23,165));
        break;
    case 5:
        Pair("portico",new Vector3(270,15,116),new Vector3(270,15,157));
        Pair("side",new Vector3(292,15,160),new Vector3(327,21,160));
        Pair("temple",new Vector3(250,15,155),new Vector3(250,20,185));
        break;
    case 6:
        Pair("depot",new Vector3(249,12,75),new Vector3(249,9,115));
        Pair("bank",new Vector3(260,9,150),new Vector3(244,11,150));
        Pair("ice",new Vector3(242,9,206),new Vector3(242,9,239));
        break;
}
Require(segments.Count>0,"No safe endpoints on map "+map+": "+string.Join(",",skipped));
var throttle=.7f;
var plans = new List<object>();
var runs = new List<object>();
var planned = new bool[segments.Count];
var misses = new List<string>();
StarterAssets.StarterAssetsInputs controls = null;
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
    foreach(var b in parked) b.enabled=false;
    foreach(var bot in bots) bot.gameObject.SetActive(false);
    Require(initialRevision==0 && world.StructuralIntegrity.ActiveFragmentCount==0 && boxes.Length>0,
        "Need intact terrain and an undamaged vehicle.");
    for(int i=0;i<segments.Count;i++)
    {
        var path=segments[i];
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

    // Board on the original, fully supported vehicle pad before staging the independent runs.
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
    float placed=Time.time;
    while(!cc.isGrounded && Time.time-placed<2f) await Tick();
    Require(controls && craft.Driver.TryEnter(driver),"Driver boarding failed.");
    while(!craft.Driver.Seated) await Tick();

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
        if(Vector3.Distance(rb.position,path.from+Vector3.up*.55f)>.25f)
        {
            skipped.Add(path.name+" (unstable start)");
            continue;
        }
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
                reached=side<1f && Mathf.Abs(rb.position.y-.55f-path.to.y)<1.25f;
                break;
            }
            if(Time.time-advanced>2f || minY<Mathf.Min(path.from.y,path.to.y)-5 || side>1f)break;
        }
        controls.MoveInput(Vector2.zero);
        Require(samples>0,"No samples recorded for "+path.name);
        if(reached && !planned[i])misses.Add(path.name+"@"+throttle);
        runs.Add(new {path.name,throttle,reached,at=rb.position.ToString(),seconds=Time.time-t0,peak,
            side,minY,nearGround=contacts,samples,firstContact});
    }
    Require(nav.Revision==initialRevision && world.StructuralIntegrity.ActiveFragmentCount==0,
        "Terrain changed while comparing drives.");
    return new {map,revision=nav.Revision,plans,runs,misses,skipped};
}
finally
{
    if(controls) controls.MoveInput(Vector2.zero);
    reset();
    foreach(var bot in bots)if(bot && !bot.gameObject.activeSelf)bot.gameObject.SetActive(true);
    foreach(var b in parked) if(b) b.enabled=true;
    if(ai)ai.enabled=previouslyEnabled;
}
