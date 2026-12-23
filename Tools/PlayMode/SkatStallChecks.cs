// Pipeline script eval --timeout 90. Fresh Game, Confrontation (3), before joining.
// Run twice, once with keepPinned=true. No map, collider or live navigation edits.
using UnityEngine;
using Unity.Collections;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

bool keepPinned = false;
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
var constraints = rb.constraints;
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
    (constraints & RigidbodyConstraints.FreezePositionX)==0, "Unexpected test setup.");

// Only the synchronous lane finder sees the shoulderless strip. It stores two
// waypoints, not a reference to the temporary column copy. PassageClear and
// the entire physical drive, including the reverse, use the actual level.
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
    SeedPassage();
    float t0=Time.time, pin=-1, reverse=-1, cleared=-1, last=-1, pinX=0;
    float apron=pilot.Point(0).x;
    bool retreated=false;
    int checks=0;
    while(true)
    {
        await Tick("obstruction and recovery");
        float t=Time.time-t0;
        Check(craft && craft==SkatFleet.At(pad) && craft.Body.CanDrive && !driver.IsAnig &&
            !driver.IsStun && nav.Revision==revision, "Vehicle, driver or live terrain changed.");
        string step=Phase();
        var pos=rb.position;
        if(t-last>=.5f)
        {
            last=t;
            trace.Append($"\n{t:F2} {step} {pos} v={craft.Motor.Speed:F2} blocked={Locked()} seated={craft.Driver.Seated}");
        }
        if(pin<0)
        {
            Check(t<20 && craft.Driver.Seated && !Locked(), "Could not enter the test strip.");
            if(pos.x<247) continue;
            Check(step=="Forward" && craft.Motor.Speed>3 && pos.x<249, "Not moving on the narrow link.");
            pin=t;
            pinX=pos.x;
            rb.constraints=constraints | RigidbodyConstraints.FreezePositionX;
        }
        if(reverse<0)
        {
            Check(t-pin<5 && craft.Driver.Seated && Mathf.Abs(pos.x-pinX)<.15f,
                "No timely reverse after forward motion stopped.");
            if(step!="Reverse") continue;
            reverse=t;
            Check(reverse-pin>=1.7f && !Locked(), "Reversed before the progress deadline.");
            if (!keepPinned) rb.constraints=constraints;
        }
        if(!keepPinned)
        {
            Check(t-reverse<12 && craft.Driver.Occupant==driver && craft.Driver.Seated &&
                !Locked() && pos.x<=pinX+.2f,"Driver abandoned or missed the return to the apron.");
            if(step=="Reverse" && rb.linearVelocity.x<-.5f && pos.x<pinX-2) retreated=true;
            if(step!="None") continue;
            Check(retreated && Mathf.Abs(pos.x-apron)<.35f && craft.Motor.Speed<.5f,
                "Driver did not back all the way out.");
            break;
        }
        Check(Mathf.Abs(pos.x-pinX)<.15f,"The simulated obstruction moved.");
        if(cleared<0)
        {
            Check(t-reverse<9,"No exit after the reverse was obstructed.");
            if(craft.Driver.Occupant) continue;
            cleared=t;
            Check(cleared-reverse>=1.7f,"Driver abandoned the vehicle before retrying.");
        }
        Check(Locked() && !craft.Occupied && !VehicleSeat.For(driver) && !craft.Stuck,
            "An unchanged, operable vehicle was unlocked or boarded again.");
        if(t-cleared>1) Check(agent.enabled && !walk.Sleep && driver.characterController.enabled,
            "Driver did not return to pedestrian control.");
        checks++;
        if(t-cleared>=15) break;
    }
    return new {keepPinned, pinX, apron, reverseAfter=reverse-pin, retreated,
        exitAfterReverse=cleared<0 ? -1 : cleared-reverse, watchedFrames=checks,
        final=rb.position.ToString(), routeBlocked=Locked(), revision};
}
finally
{
    if(rb) rb.constraints=constraints;
    saved.CopyTo(zones,0);
    foreach (var b in bots) if(b && !b.gameObject.activeSelf) b.gameObject.SetActive(true);
    foreach (var p in others) if(p) p.enabled=true;
    if(ai) ai.enabled=wasEnabled;
}
