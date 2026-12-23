// Unity Pipeline script eval --timeout 90. Fresh Confrontation before team selection.
// B1 must reject the isolated gate roof before recruitment and reach the road
// beyond it. Only the in-memory tactical destinations are replaced.
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;
using Legacy.Vehicles;

const int pad = 1;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
var game = GameManager.Single;
float began = Time.realtimeSinceStartup;
void Require(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}
async Task Next(string stage)
{
    await Task.Yield();
    Require(Application.isPlaying && game && !game.GameComplete && Time.timeScale == 1 &&
        Time.realtimeSinceStartup - began < 80, "Interrupted or timed out during " + stage);
}
Require(Application.isPlaying && game && !game.player && !game.GameComplete &&
    WorldGeneratorInit.MapIdx == 3, "Expected a fresh Confrontation match before team selection.");
int size = (int)typeof(GameManager).GetField("teamSize",flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
    game.allPlayers.Count < 2*size || !SkatFleet.At(pad)) await Next("world and fleet startup");

var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
Vector3 start = rb.position;
var nav = Pathfinder.Single.Navigator;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
bool wasEnabled = ai.enabled;
var others = Enumerable.Range(0,SkatFleet.Count).Select(i=>SkatFleet.At(i))
    .Where(c=>c && c!=craft && c.Pilot.enabled).Select(c=>c.Pilot).ToArray();
var bots = game.allPlayers.Where(c=>c && c.isActiveAndEnabled && c.TryGetComponent<PathfinderAgent>(out _)).ToArray();
var bot = bots.First(c=>c.team==craft.Team && !c.IsAnig && !c.IsStun && !c.grenkaThrowing);
var agent = bot.GetComponent<PathfinderAgent>();
var walker = bot.GetComponent<MoveComponent>();
var capsule = bot.characterController;
var orders = typeof(SkatDriver).GetField("orders",flags).GetValue(pilot);
var arena = orders.GetType().GetField("arena",flags).GetValue(orders);
var zones = (Vector3[])arena.GetType().GetField("Zones").GetValue(arena);
var saved = (Vector3[])zones.Clone();
var route = typeof(SkatDriver).GetField("route",flags).GetValue(pilot);
var searching = (System.Func<bool>)route.GetType().GetProperty("Searching").GetMethod
    .CreateDelegate(typeof(System.Func<bool>),route);
var drop = route.GetType().GetMethod("HasDropOff",BindingFlags.Static | BindingFlags.NonPublic);
var arrival = typeof(SkatDriver).GetField("arrivedAt",flags);
var blocked = typeof(SkatDriver).GetProperty("RouteBlocked",flags|BindingFlags.Public);
var roof = new Vector3(250,28,387);
var road = new Vector3(245,17,354);
var from = Vector3Int.RoundToInt(start - Vector3.up*.55f);
bool CanLand(Vector3 stop) => (bool)drop.Invoke(null,new object[]{nav.field,from,stop,true});
Require(craft.Team==Character.Team.Two && !pilot.Remote && pilot.enabled && !craft.Occupied &&
    nav.Revision==0 && zones.Length>=2 && blocked!=null, "Expected B1 on the intact map.");

// This is a real, locally valid landing on top of solid masonry, eleven
// blocks above the driving surface below. Verify the surrounding isolated
// outpost has no intermediate surface connecting its roof to the plain.
ulong layers = nav.field.Blocks(250,387);
Require((layers & (1UL<<27))!=0 && (layers & (1UL<<16))!=0 &&
    (layers & SurfaceField.Range(17,26))==0 && CanLand(roof) && CanLand(road),
    "Gate roof, lower road or local parking test changed.");
int columns = 0;
for (int x=217; x<=282; x++)
for (int z=380; z<=394; z++)
{
    ulong b = nav.field.Blocks(x,z);
    if (x==217 || x==282 || z==380 || z==394)
        Require((b>>17)==0 && (b & (1UL<<16))!=0, "Outpost perimeter is no longer isolated.");
    // A step from the surrounding flat floor would need a surface just
    // above it. Internal tower floors are also separated by vertical walls.
    Require((b & (1UL<<17))==0 || (b & (1UL<<18))!=0, "Found a first riser onto the roof.");
    columns++;
}
try
{
    ai.enabled=false;
    foreach (var p in others) p.enabled=false;
    foreach (var b in bots) if (b!=bot) b.gameObject.SetActive(false);
    agent.StopNavigation();
    bot.IsShot=false;
    walker.Jump=false;
    walker.Brake();
    var side = rb.rotation*Vector3.right;
    capsule.enabled=false;
    bot.transform.position = craft.Driver.EntryPoint(start+side*5)+side*4+Vector3.up*.2f;
    capsule.enabled=true;
    Physics.SyncTransforms();
    while (!walker.HasFooting) await Next("candidate staging");
    zones[0] = roof;
    for (int i=1;i<zones.Length;i++) zones[i]=road;
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    float joined=Time.time, preferredAt=-1, alternateAt=-1, boardingAt=-1;
    var last = rb.position;
    float gateY=-1;
    Vector3 destination=default;
    while (true)
    {
        float age = Time.time-joined;
        Require(craft && SkatFleet.At(pad)==craft && craft.Body.CanDrive && !craft.Stuck &&
            !bot.IsAnig && !bot.IsStun && nav.Revision==0, "Vehicle, driver or world changed.");
        Require(age<42, $"Arrival timeout at {rb.position}, order {pilot.Order}, goal {pilot.Destination}, plans {pilot.PlanCount}.");
        if (pilot.Order==SkatOrder.Advance && pilot.Destination==roof && searching())
        {
            if (preferredAt<0) preferredAt=age;
            Require(!craft.Occupied && !VehicleSeat.For(bot) && agent.enabled && pilot.PointCount==0,
                "A candidate was taken off foot while the preferred route was still pending.");
        }
        if (alternateAt<0 && Vector3.Distance(pilot.Destination,road)<=10.01f && pilot.PointCount>1)
        {
            Require(preferredAt>=0 && !searching() && pilot.OrdersIssued>=2 &&
                Vector3.Distance(pilot.Point(pilot.PointCount-1),road)<=10.01f,
                "Fallback did not select the reachable road with a proven route.");
            alternateAt=age;
            destination=pilot.Destination;
        }
        if (craft.Driver.Occupant)
        {
            Require(alternateAt>=0 && craft.Driver.Occupant==bot && !(bool)blocked.GetValue(pilot),
                "Boarding preceded the fallback or the wrong driver was chosen.");
            if (boardingAt<0) boardingAt=age;
        }
        if (last.z>=387 && rb.position.z<387)
        {
            gateY=rb.position.y;
            Require(gateY<20 && rb.position.x>239 && rb.position.x<261, "Expected passage below the roof.");
        }
        last=rb.position;
        if (boardingAt>=0 && (float)arrival.GetValue(pilot)>0) break;
        await Next("choosing and driving to the alternate");
    }
    Require(craft.Driver.Seated && craft.Driver.Occupant==bot && gateY>0 && pilot.PlanCount>0 &&
        Vector3.Distance(rb.position-Vector3.up*.55f,destination)<3 &&
        Vector3.Distance(rb.position-Vector3.up*.55f,road)<13, "The vehicle did not reach the alternate.");
    return new {pad,columns,roof=roof.ToString(),road=road.ToString(),preferredAt,alternateAt,boardingAt,
        destination=destination.ToString(),gateY,arrival=rb.position.ToString(),elapsed=Time.time-joined,
        orders=pilot.OrdersIssued,plans=pilot.PlanCount,revision=nav.Revision};
}
finally
{
    System.Array.Copy(saved,zones,saved.Length);
    foreach (var b in bots) if (b && !b.gameObject.activeSelf) b.gameObject.SetActive(true);
    foreach (var p in others) if (p) p.enabled=true;
    if (ai) ai.enabled=wasEnabled;
}
