// Unity Pipeline script eval, --timeout 90. Fresh Game, «Противостояние», before team selection.
// Only B1's runtime zone array is changed. The terrain, spawns, seat and controls stay live.
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;
using Legacy.Vehicles;

const int pad = 1; // Opposing team's base slot, no grace period for the player.
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
var game = GameManager.Single;
float began = Time.realtimeSinceStartup;
void Require(bool ok,string reason)
{
    if (!ok) throw new System.InvalidOperationException(reason);
}
async Task Next(string stage)
{
    await Task.Yield();
    Require(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup-began < 80,
        "Interrupted or timed out at "+stage);
}
Require(Application.isPlaying && WorldGeneratorInit.MapIdx==3 && game && !game.player &&
    !game.GameComplete && Time.timeScale==1, "Use a new Confrontation match at 1x before selecting a team.");
int size = (int)typeof(GameManager).GetField("teamSize",flags).GetValue(game);
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
    game.allPlayers.Count < 2*size || !SkatFleet.At(pad))
    await Next("world, infantry and base pad");

var craft = SkatFleet.At(pad);
var pilot = craft.Pilot;
var rb = craft.GetComponent<Rigidbody>();
var start = rb.position;
var ai = UnityEngine.Object.FindFirstObjectByType<AIOptimizator>();
var wasEnabled = ai.enabled;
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
var reachable = saved[0]; // B1's ordinary forward objective on the central road.
var unreachable = new Vector3(1000,reachable.y,1000);
var blocked = typeof(SkatDriver).GetProperty("RouteBlocked",flags|BindingFlags.Public);
Require(blocked!=null && pilot.enabled && !craft.Occupied && craft.Team==Character.Team.Two && !pilot.Remote,
    "Expected an empty vehicle, B1 base pilot and RouteBlocked property.");
bool Locked() => (bool)blocked.GetValue(pilot);
float Distance(Vector3 a,Vector3 b) => Vector3.ProjectOnPlane(a-b,Vector3.up).magnitude;
Require(Distance(start,reachable)>60, "The control goal must require a real trip.");
try
{
    // Keep the only eligible candidate on the pad. No alternative driver can take him.
    ai.enabled = false;
    foreach (var other in others) other.enabled = false;
    foreach (var member in bots) if (member!=bot) member.gameObject.SetActive(false);
    agent.StopNavigation();
    bot.IsShot = false;
    walker.Jump = false;
    walker.Brake();
    var right = rb.rotation*Vector3.right;
    var entry = craft.Driver.EntryPoint(start+right*5);
    capsule.enabled = false;
    bot.transform.position = entry+right*4+Vector3.up*.2f;
    capsule.enabled = true;
    Physics.SyncTransforms();
    while (!walker.HasFooting) await Next("standing beside the vehicle");
    Require(agent.enabled && !walker.Sleep && !VehicleSeat.For(bot) && craft.Body.CanDrive && !craft.Stuck,
        "The driver or vehicle is not ready.");

    for (int i=0;i<zones.Length;i++) zones[i]=unreachable;
    int revision = Pathfinder.Single.Navigator.Revision;
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    while (!game.player || !game.player.Character)
    {
        Require(!craft.Occupied, "A seat was taken before the player spawned.");
        await Next("player spawning");
    }
    float joined = Time.time, lockedAt = -1;
    int watched = 0;
    // Wait longer than the old 12 s give-up timer and observe every game frame.
    while (Time.time-joined < 18)
    {
        float age = Time.time-joined;
        Require(craft && SkatFleet.At(pad)==craft && craft.Body.CanDrive && !craft.Stuck &&
            Distance(start,rb.position)<.5f, "Vehicle was displaced, stranded or replaced.");
        Require(!craft.Occupied && !VehicleSeat.For(bot) && !craft.Driver.Boarding,
            $"The candidate claimed a seat at {age:F2}s despite all objectives being unavailable.");
        Require(pilot.Order!=SkatOrder.Defend && pilot.Order!=SkatOrder.Regroup,
            "Unexpected fallback target invalidates this control.");
        if (Locked() && lockedAt<0) lockedAt=age;
        Require(lockedAt>=0 || age<10, "RouteBlocked was not observed in the first 10 seconds.");
        if (age>11) Require(agent.enabled && capsule.enabled && !walker.Sleep,
            "The blocked vehicle retained its pedestrian candidate.");
        Require(Pathfinder.Single.Navigator.Revision==revision, "Terrain changed during the control.");
        watched++;
        await Next("no boarding");
    }
    Require(Locked() && !craft.Occupied, "Unchanged inaccessible goals must keep the vehicle blocked.");
    var botAtUnlock = bot.transform.position;
    float changedAt = Time.time;
    for (int i=0;i<zones.Length;i++) zones[i]=reachable;
    float unlockedAt=-1, boardedAt=-1;
    int plansBefore=pilot.PlanCount;
    while (Distance(start,rb.position)<12 || pilot.PlanCount<=plansBefore)
    {
        float age=Time.time-changedAt;
        Require(craft && SkatFleet.At(pad)==craft && craft.Body.CanDrive && !craft.Stuck,
            "Expected the same working vehicle after changing only its targets.");
        Require(Pathfinder.Single.Navigator.Revision==revision, "Unexpected terrain edit.");
        if (!Locked() && unlockedAt<0) unlockedAt=age;
        if (craft.Driver.Occupant)
        {
            Require(craft.Driver.Occupant==bot && !Locked(), "Occupied while blocked or by the wrong driver.");
            if (boardedAt<0) boardedAt=age;
        }
        Require(age<30, $"No departure in 30 s. blocked={Locked()} occupant={craft.Driver.Occupant} plans={pilot.PlanCount} goal={pilot.Destination}");
        await Next("automatic recruitment and departure");
    }
    Require(unlockedAt>=0 && boardedAt>=unlockedAt && craft.Driver.Seated && craft.Driver.Occupant==bot &&
        Distance(rb.position,reachable)<Distance(start,reachable)-6 &&
        pilot.Order!=SkatOrder.Defend && pilot.Order!=SkatOrder.Regroup,
        "The driver did not leave for the restored forward objective.");
    return new {pad,lockedAt,watched,noBoardingSeconds=changedAt-joined,unlockedAt,boardedAt,
        departedAfter=Time.time-changedAt,blocks=Distance(start,rb.position),plans=pilot.PlanCount-plansBefore,
        botAtUnlock=botAtUnlock.ToString(),goal=reachable.ToString(),revision};
}
finally
{
    System.Array.Copy(saved,zones,saved.Length);
    foreach (var member in bots) if (member && !member.gameObject.activeSelf) member.gameObject.SetActive(true);
    foreach (var other in others) if (other) other.enabled=true;
    if (ai) ai.enabled=wasEnabled;
}
