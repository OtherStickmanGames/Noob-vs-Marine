// Pipeline script eval --timeout 90. Fresh Game, Confrontation (3), before joining.
// Obstruct the approach, then the turn, with an unoccupied fleet vehicle.
using UnityEngine;
using Unity.Collections;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

const int pad = 1, floor = 17, z = 259;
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
Check(Application.isPlaying && WorldGeneratorInit.MapIdx == 3 && game && !game.player,
    "Expected fresh Confrontation in Play Mode.");
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
    game.allPlayers.Count < size*2 || !SkatFleet.At(pad)) await Tick("world generation");
var nav = Pathfinder.Single.Navigator;
var revision = nav.Revision;
var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var parked = SkatFleet.At(0);
var other = parked.GetComponent<Rigidbody>();
var home = other.position;
var rotation = other.rotation;
var interpolation = other.interpolation;
var hull = craft.GetComponentsInChildren<BoxCollider>();
var barrier = parked.GetComponentsInChildren<BoxCollider>();
var start = new Vector3(225, floor, z);
var goal = new Vector3(275, floor, z);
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
var route = typeof(SkatDriver).GetField("route", flags).GetValue(pilot);
var phase = typeof(SkatDriver).GetField("crossing", flags);
var blocked = typeof(SkatDriver).GetProperty("RouteBlocked", flags | BindingFlags.Public);
string Phase() => phase.GetValue(pilot).ToString();
bool Locked() => (bool)blocked.GetValue(pilot);
Check(revision==0 && blocked!=null && craft.Team==Character.Team.Two && !craft.Occupied &&
    !parked.Occupied, "Unexpected test setup.");

// Only the synchronous lane finder sees the shoulderless strip. It stores two
// waypoints, not a reference to the temporary column copy. PassageClear and
// the entire physical drive, including the detour, use the actual level.
void SeedPassage()
{
    var field = nav.field;
    field.solid = new NativeArray<ulong>(nav.field.solid, Allocator.Temp);
    try
    {
        for (int x=238; x<262; x++)
        for (int k=z-6; k<z+6; k++)
            if (k<z-2 || k>=z+2) field.solid[k*field.width+x+1]=0;
        object[] args = {field,new Vector3(250,floor,z),Vector3.right,false};
        bool found = (bool)route.GetType().GetMethod("EscapeStrip").Invoke(route,args);
        Check(found && !(bool)args[3] && pilot.PointCount==2 && pilot.Point(0).x<236 && pilot.Point(1).x>264,
            "Could not stage the narrow link.");
    }
    finally { field.solid.Dispose(); }
    typeof(SkatDriver).GetField("next", flags).SetValue(pilot,0);
    typeof(SkatDriver).GetMethod("BeginCrossing", flags).Invoke(pilot,new object[]{nav});
}

try
{
    ai.enabled=false;
    foreach (var p in others) p.enabled=false;
    foreach (var b in bots) if(b!=driver) b.gameObject.SetActive(false);
    for(int i=0;i<zones.Length;i++) zones[i]=goal;
    rb.position=start+Vector3.up*.55f;
    rb.rotation=Quaternion.LookRotation(Vector3.right);
    agent.StopNavigation();
    walk.Jump=false;
    walk.Brake();
    driver.IsShot=false;
    driver.characterController.enabled=false;
    driver.transform.position=start+Vector3.forward*5+Vector3.up*.2f;
    driver.characterController.enabled=true;
    Physics.SyncTransforms();
    while (!walk.HasFooting) await Tick("staging infantry");
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    while (!craft.Driver.Seated || pilot.PlanCount==0 || craft.Motor.Speed<.2f)
        await Tick("autonomous boarding and departure");
    Check(craft.Driver.Occupant==driver && rb.position.x<229 && pilot.Order!=SkatOrder.None,
        "Driver not heading out from the intended start.");
    float first=Time.time, last=-1, minDistance=float.PositiveInfinity;
    int plans=pilot.PlanCount;
    Vector3 obstacle=home;

    void ParkAhead()
    {
        obstacle=rb.position+Vector3.right*5.1f;
        other.interpolation=RigidbodyInterpolation.None;
        other.transform.SetPositionAndRotation(obstacle, Quaternion.identity);
        Physics.SyncTransforms();
        object[] inputs={rb.position,Vector3.right,4.2f,Vector3.zero,false};
        bool seen=(bool)typeof(SkatDriver).GetMethod("TrafficAhead",flags).Invoke(pilot,inputs);
        Check(seen && Vector3.Distance((Vector3)inputs[3],obstacle)<.25f,
            $"Parked hull {obstacle} at {other.position}, seen={seen} contact={inputs[3]}.");
    }

    async Task Observe(string label)
    {
        await Tick(label);
        var pos=rb.position;
        float t=Time.time-first;
        if(t-last>.5f)
        {
            last=t;
            trace.Append($"\n{t:F2} {Phase()} {pos} v={craft.Motor.Speed:F2} plans={pilot.PlanCount} blocked={Locked()}");
        }
        Check(craft==SkatFleet.At(pad) && craft.Body.CanDrive && craft.Driver.Seated &&
            craft.Driver.Occupant==driver && !Locked() && !driver.IsAnig && !driver.IsStun &&
            nav.Revision==revision, $"Vehicle={craft==SkatFleet.At(pad)} seated={craft.Driver.Seated} blocked={Locked()} dead={driver.IsAnig} stunned={driver.IsStun} revision={nav.Revision}.");
        Check(parked==SkatFleet.At(0) && !parked.Occupied &&
            Vector3.ProjectOnPlane(other.position-obstacle,Vector3.up).magnitude<.05f,
            "Driver pushed the parked vehicle.");
        float gap=Vector3.Distance(pos,other.position);
        minDistance=Mathf.Min(minDistance,gap);
        if(gap>7) return;
        foreach(var a in hull)
        foreach(var b in barrier)
            if(a.enabled && b.enabled && Physics.ComputePenetration(a,a.transform.position,a.transform.rotation,
                b,b.transform.position,b.transform.rotation,out _,out float depth))
                Check(depth<.02f, "Hull contact during " + label);
    }

    async Task<float> Block(string expected)
    {
        Check(Phase()==expected,"Failed to stage "+expected);
        ParkAhead();
        float t0=Time.time;
        var origin=rb.position;
        do
        {
            await Observe(expected);
            Check(Time.time-t0<=6 && rb.position.x-origin.x<.25f, "Still waiting or driving into traffic in "+expected);
        } while(Phase()==expected);
        Check(Phase()=="None" && pilot.PointCount==0, "Driver kept the obstructed link in "+expected);
        return Time.time-t0;
    }

    SeedPassage();
    float approachWait=await Block("Approach");
    // Begin a new independent attempt before the next planning tick.
    other.position=obstacle=home;
    other.rotation=rotation;
    Physics.SyncTransforms();
    typeof(SkatDriver).GetMethod("ResetCrossingRecovery",flags).Invoke(pilot,null);
    typeof(SkatDriver).GetField("avoidUntil",flags).SetValue(pilot,0f);
    SeedPassage();
    float apron=pilot.Point(0).x;
    float approach=Time.time;
    while(Phase()!="Align")
    {
        Check(Phase()=="Approach" && Time.time-approach<12, "Failed approach to the unobstructed apron.");
        await Observe("approach");
    }
    Check(Mathf.Abs(rb.position.x-apron)<.1f && craft.Motor.Speed<.1f,"Not stationary at the entrance.");
    float alignWait=await Block("Align");
    float startDetour=Time.time, lateral=0;
    while(rb.position.x<obstacle.x+7)
    {
        await Observe("detour");
        lateral=Mathf.Max(lateral,Mathf.Abs(rb.position.z-z));
        Check(Time.time-startDetour<18, "No physical detour around the parked vehicle.");
    }
    Check(pilot.PlanCount>plans && lateral>4, "Did not plan and drive around traffic.");
    return new {approachWait,alignWait,apron,minDistance,lateral,detourSeconds=Time.time-startDetour,
        newPlans=pilot.PlanCount-plans,revision};
}
finally
{
    if(other) { other.position=home; other.rotation=rotation; other.interpolation=interpolation; }
    saved.CopyTo(zones,0);
    foreach (var b in bots) if(b && !b.gameObject.activeSelf) b.gameObject.SetActive(true);
    foreach (var p in others) if(p) p.enabled=true;
    if(ai) ai.enabled=wasEnabled;
}
