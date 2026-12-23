// Play Mode, fresh Cold (1), before choosing a team. Recreate B1 at the logged
// position. Two stationary infantry leave a short, safe reversing distance.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

const int pad=1;
var start = new Vector3(357.64f,7f,200.43f);
var goal = new Vector3(362,7,136);
var axis = new Vector3(-.8f,0,.61f).normalized;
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
Check(Application.isPlaying && WorldGeneratorInit.MapIdx == 1 && game && !game.player,
    "Expected fresh Cold in Play Mode.");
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
var pedestrian = bots.First(c=>c!=driver && c.team==craft.Team && !c.IsAnig && !c.IsStun &&
    c.characterController.enabled && !c.grenkaThrowing);
var rear = bots.First(c=>c!=driver && c!=pedestrian && c.team==craft.Team && !c.IsAnig && !c.IsStun &&
    c.characterController.enabled && !c.grenkaThrowing);
var standing=new[]{pedestrian,rear};
var savedPedestrians=standing.Select(c=>new {actor=c,pos=c.transform.position,
    walk=c.GetComponent<MoveComponent>().enabled,think=c.GetComponent<PathfinderAgent>().enabled}).ToArray();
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
    Check(craft.Driver.Seated && craft.Driver.Occupant==driver,"No driver, start="+pose+" feet="+feet);
    var first=rb.position;
    var forward=Vector3.ProjectOnPlane(rb.rotation * Vector3.forward,Vector3.up).normalized;
    Check(Vector3.Dot(axis,forward)>.99f && Vector3.Distance(first,start+Vector3.up*.55f)<.25f,
        $"Unexpected staging pose {first} facing {forward}.");

    var hits=new Collider[32];
    var fixedPositions=new Vector3[2];
    for(int i=0;i<standing.Length;i++)
    {
        var actor=standing[i];
        var cc=actor.characterController;
        var scale=actor.transform.lossyScale;
        float radius=cc.radius*Mathf.Max(scale.x,scale.z);
        var ahead=first+forward*(i==0?Mathf.Max(3.48f,3.08f+radius):-5.32f);
        Check(Physics.Raycast(ahead+Vector3.up*1.5f,Vector3.down,out var floor,3.5f,ground,QueryTriggerInteraction.Ignore),
            $"No ground at {ahead}.");
        actor.GetComponent<PathfinderAgent>().enabled=false;
        actor.GetComponent<MoveComponent>().enabled=false;
        actor.IsShot=false;
        var center=floor.point+Vector3.up*(cc.height*scale.y*.5f+.03f);
        actor.transform.position=fixedPositions[i]=center-actor.transform.TransformVector(cc.center);
        actor.gameObject.SetActive(true);
        Physics.SyncTransforms();
        Check(cc.enabled && Physics.OverlapBox(first+Vector3.up*.8f+forward*(i==0?3.1f:-3.75f),
            new Vector3(1.75f,1.12f,i==0?1.1f:1.75f),Quaternion.LookRotation(forward),~(1<<9),QueryTriggerInteraction.Ignore)
            .Any(hit=>hit.GetComponentInParent<Character>()==actor), $"No pedestrian at {center}.");
    }
    float t0=Time.time, reverseAt=-1, reverseDistance=0, clearAt=-1, sampleAt=0;
    int initialPlans=pilot.PlanCount;
    do
    {
        for(int i=0;i<standing.Length;i++)
        {
            var actor=standing[i];
            var cc=actor.characterController;
            var s=actor.transform.lossyScale;
            float radius=cc.radius*Mathf.Max(s.x,s.z);
            var leg=Vector3.up*(cc.height*s.y*.5f-radius);
            var center=actor.transform.TransformPoint(cc.center);
            int count=Physics.OverlapCapsuleNonAlloc(center-leg,center+leg,radius,hits,1<<2,QueryTriggerInteraction.Ignore);
            Check(count<hits.Length,"Hull contact buffer full at "+rb.position);
            for(int j=0;j<count;j++)
                Check(!hits[j].transform.IsChildOf(craft.transform),$"Hull hit pedestrian at {center} from {rb.position}.");
            Check(!actor.IsStun && !actor.IsAnig && cc.enabled && Vector3.Distance(actor.transform.position,fixedPositions[i])<.02f,
                $"Pedestrian moved at {rb.position}.");
        }
        Check(craft.Driver.Occupant==driver && craft.Driver.Seated && nav.Revision==revision,
            $"Driver or terrain changed at {rb.position}, reverse {reverseDistance:F2}.");
        if(clearAt<0 && Vector3.ProjectOnPlane(rb.position-first,Vector3.up).magnitude>2f) clearAt=Time.time-t0;
        if (Time.time-t0>=sampleAt)
        {
            trace.Append($"\n{sampleAt:F1} {rb.position} {rb.rotation*Vector3.forward} #{pilot.PlanCount} {pilot.NextPoint}");
            sampleAt+=.5f;
        }
        if(Vector3.Dot(rb.linearVelocity,rb.rotation*Vector3.forward)<-.3f)
        {
            if(reverseAt<0) reverseAt=Time.time-t0;
            reverseDistance=Mathf.Max(reverseDistance,Vector3.Dot(first-rb.position,forward));
        }
        if(Vector3.Distance(first,goal)-Vector3.Distance(rb.position,goal)>10) break;
        Check(Time.time-t0<13,$"No departure from {first}, at {rb.position}, reverse {reverseDistance:F2}, plans {pilot.PlanCount}.");
        await Tick("departure");
    } while(true);
    Check(clearAt>0 && clearAt<7,"No progress within 7s.");
    return new {pose,feet,clearAt,reverseAt,reverseDistance,departed=true,after=rb.position.ToString(),
        progress=Vector3.Distance(first,goal)-Vector3.Distance(rb.position,goal),elapsed=Time.time-t0,
        newPlans=pilot.PlanCount-initialPlans,revision};
}
finally
{
    foreach(var c in savedPedestrians)
    {
        c.actor.gameObject.SetActive(false);
        c.actor.transform.position=c.pos;
        c.actor.GetComponent<MoveComponent>().enabled=c.walk;
        c.actor.GetComponent<PathfinderAgent>().enabled=c.think;
    }
    saved.CopyTo(zones,0);
    foreach (var b in bots) if(b && !b.gameObject.activeSelf) b.gameObject.SetActive(true);
    foreach (var p in others) if(p) p.enabled=true;
    if(ai) ai.enabled=wasEnabled;
}
