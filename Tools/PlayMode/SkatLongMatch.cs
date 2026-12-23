// Unity Pipeline script eval in a fresh Game scene before choosing a team.
// Choose a separate Library folder for each series to preserve older samples.
using UnityEngine;
using Legacy.Vehicles;
using Legacy.Voxel;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using System.Collections.Generic;
using System.IO;
using System.Globalization;

const int seconds = 300;
const int warmup = 10;
const string series = "SkatTurnFinal";
var game = GameManager.Single;
var world = WorldGeneratorInit.Inst;
int map = WorldGeneratorInit.MapIdx;
if (!Application.isPlaying || !game || !world || game.GameComplete || game.player ||
    Time.timeScale != 1 || WorldGeneratorInit.EditorMapIndex != map)
    throw new System.Exception("Expected a fresh selected map, pace 1, before joining.");
var desc = world.maps[map];
var flags = BindingFlags.Instance | BindingFlags.NonPublic;
int bots = 2 * (int)typeof(GameManager).GetField("teamSize",flags).GetValue(game);
if (bots<=0) throw new System.Exception("Expected configured teams.");
float init = Time.realtimeSinceStartup;
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready || game.allPlayers.Count < bots)
{
    if (Time.realtimeSinceStartup-init>60) throw new System.Exception("Map / infantry not ready.");
    await Task.Yield();
}
int saved = desc.vehiclesPerTeam;
if (SkatFleet.Count != 6)
{
    try
    {
        desc.vehiclesPerTeam = 3;
        SkatFleet.Install(world,desc,desc.terrainStyle);
    }
    finally { desc.vehiclesPerTeam = saved; }
}
float padsAt = Time.realtimeSinceStartup;
while (SkatFleet.Count != 6 || Enumerable.Range(0,6).Any(i => !SkatFleet.At(i)))
{
    if (Time.realtimeSinceStartup-padsAt>25)
        throw new System.Exception("Not all six vehicles spawned on "+map+" : "+string.Join(",",Enumerable.Range(0,6).Select(i=>SkatFleet.At(i)?"ready":"missing")));
    await Task.Yield();
}

var folder = Path.Combine(Application.dataPath,"../Library",series);
Directory.CreateDirectory(folder);
string file = Path.Combine(folder,"map"+map);
var fleetBatch = typeof(SkatFleet).GetProperty("Routes",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
var lastBatch = (System.Func<double>)fleetBatch.GetType().GetProperty("LastMilliseconds").GetMethod.CreateDelegate(typeof(System.Func<double>),fleetBatch);
var requests = fleetBatch.GetType().GetField("count",flags);
FieldInfo Field(string name) => typeof(SkatDriver).GetField(name,flags);
var fArr = Field("arrivedAt");
var fBlock = Field("blockedAt");
var fMeet = Field("meeting");
var fPhase = Field("crossing");
var fFail = Field("failures");
var fWait = Field("waitUntil");
var fRecovery = Field("recovering");
var fTried = Field("triedRecovery");
var fLeave = Field("leaving");
var fProgress = Field("progressAt");
var fClear = Field("clearingFrame");
var fAvoid = Field("avoidUntil");
var fRoute = Field("route");
var routeBlockedProperty = typeof(SkatDriver).GetProperty("RouteBlocked", flags | BindingFlags.Public);
var routeBlockedField = typeof(SkatDriver).GetField("RouteBlocked", flags | BindingFlags.Public);
if (routeBlockedProperty==null && routeBlockedField==null)
    throw new System.Exception("Expected SkatDriver.RouteBlocked in the pilot under test.");
bool RouteBlocked(SkatDriver p) => (bool)(routeBlockedProperty!=null ?
    routeBlockedProperty.GetValue(p) : routeBlockedField.GetValue(p));
var fSearch = fRoute.FieldType.GetField("search",flags);
var fVisits = fSearch.FieldType.GetField("visits");
var fLength = fVisits.FieldType.GetProperty("Length");
var fCreated = fVisits.FieldType.GetProperty("IsCreated");
var fSearching = fRoute.FieldType.GetProperty("Searching");
var fRefine = fSearch.FieldType.GetField("refining");
var fMulti = fSearch.FieldType.GetField("recovery");
var fHeap = fSearch.FieldType.GetField("heap");
var fRoad = fSearch.FieldType.GetField("road");
var fProfile = fRoad.FieldType.GetMethod("Profile");
var fHeapLength = fHeap.FieldType.GetProperty("Length");
var driverIds = new HashSet<int>();
var driven = new bool[6];
var away = new bool[6];
var tripDriver = new int[6];
var tripCraft = new int[6];
var tripOrigin = new Vector3[6];
int routeBlockedSlots=0;
var ci = CultureInfo.InvariantCulture;
int scoreCap = game.needAnniged;
int missed=0, n=0, batches=0;
var times = new List<float>(65536);
var jobs = new List<double>(8192);
var si = world.StructuralIntegrity;
try
{
    game.needAnniged = 10000;
    var ui = UnityEngine.Object.FindFirstObjectByType<UI>();
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    ui.SendMessage("ChooseConfirm_Clicked");
    var hits = new Collider[48];
    float joined = Time.time, tick = 0, checkpoint = 10;
    int pausedFrames = 0;
    int frame = Time.frameCount, pending=0;
    double prevMs = lastBatch();
    using var frames = new BinaryWriter(new FileStream(file+".bin",FileMode.Create,FileAccess.Write,FileShare.Read,65536));
    using var log = new StreamWriter(file+".tsv",false,new System.Text.UTF8Encoding(false),65536);
    log.WriteLine("time\tslot\tcar\tdriver\tstate\tx\ty\tz\tspeed\torder\tgx\tgy\tgz\tnx\tny\tnz\tplans\tpoints\torders\tfailed\tsearching\trecover\ttried\tphase\tmeeting\ttraffic\tavoid\tclearing\tidle\tcrew\tlifts\tgun\tstuck\tvisits\theap\tfine\tmulti\tfx\tfz\tfragments\twide\tnearby\trouteBlocked");
    while (Time.time-joined < seconds && !game.GameComplete)
    {
        await Task.Yield();
        if (!Application.isPlaying || !game || !world || game!=GameManager.Single || SkatFleet.Count!=6 ||
            WorldGeneratorInit.MapIdx != map || (Time.timeScale!=1 && Time.timeScale!=0))
            throw new System.Exception($"Match interrupted at {Time.time-joined}, playing={Application.isPlaying}, game={game==GameManager.Single}, world={world!=null}, fleet={SkatFleet.Count}, map={WorldGeneratorInit.MapIdx}, scale={Time.timeScale}");
        if (Time.frameCount==frame) continue;
        int gap = Time.frameCount-frame;
        frame=Time.frameCount;
        if (Time.timeScale==0 || Time.deltaTime==0)
        {
            pausedFrames++;
            pending=0;
            prevMs=lastBatch();
            continue;
        }
        float t=Time.time-joined;
        double batch=lastBatch();
        if (t>=warmup)
        {
            missed+=gap-1;
            n++;
            float ms = Time.unscaledDeltaTime*1000f;
            times.Add(ms);
            // LastMilliseconds is retained on idle frames. Store both the queued
            // request count and the measured batch so reporting can check timing.
            bool busy = pending>0 || batch!=prevMs;
            if (busy) { batches++; jobs.Add(batch); }
            frames.Write(t);
            frames.Write(ms);
            frames.Write((float)FrameBudget.LastMainThreadMs);
            frames.Write((float)FrameBudget.LastWorkMs);
            frames.Write((float)(busy ? batch : 0));
            frames.Write((float)(si?.LastSpentMs ?? 0));
            frames.Write((float)Pathfinder.Single.FragmentMilliseconds);
            frames.Write(si?.ActiveFragmentCount ?? 0);
            frames.Write(pending);
            frames.Write(gap);
        }
        prevMs=batch;
        pending=(int)requests.GetValue(fleetBatch);
        if (t<tick) continue;
        tick = t+.245f;
        routeBlockedSlots=0;
        for(int i=0;i<6;i++)
        {
            var c=SkatFleet.At(i);
            if(!c) { tripDriver[i]=0; log.WriteLine(t.ToString("F3",ci)+"\t"+i+"\t0\t0\tmissing"); continue; }
            var p=c.Pilot;
            var seat=c.Driver;
            var o=seat.Occupant;
            bool seated=seat.Seated;
            var v=c.transform.position;
            var dest=p.Destination;
            var next=p.NextPoint;
            var fwd=c.transform.forward;
            var r=fRoute.GetValue(p);
            float idle=Time.time-(float)fProgress.GetValue(p);
            string state=!c.Body.CanDrive?"disabled":!o?"empty":seat.Exiting?"exit":seat.Boarding?"boarding":
                (bool)fLeave.GetValue(p)?"leaving":(float)fArr.GetValue(p)>0?"arrived":
                c.Companion.Approaching || c.Operator.Boarding || c.Operator.Exiting?"crew":
                (float)fWait.GetValue(p)>Time.time?"waiting":"active";
            int id=o?o.GetInstanceID():0;
            bool routeBlocked=RouteBlocked(p);
            if(routeBlocked) routeBlockedSlots++;
            if(seated) {driverIds.Add(id); if(c.Motor.Speed>2) driven[i]=true;}
            // Keep the old speed criterion but also record departure by net
            // displacement. Never join separate drivers, replacements or returns.
            if(!seated || !c.Body.CanDrive) tripDriver[i]=0;
            else if (tripDriver[i]!=id || tripCraft[i]!=c.GetInstanceID())
            {
                tripDriver[i]=id;
                tripCraft[i]=c.GetInstanceID();
                tripOrigin[i]=v;
            }
            else
            {
                var offset=v-tripOrigin[i];
                if(offset.x*offset.x+offset.z*offset.z>=12*12) away[i]=true;
            }
            int visits=-1,heap=-1,fine=0,multi=0;
            if(o && (idle>=5 || seat.Exiting || (bool)fLeave.GetValue(p)))
            {
                var search=fSearch.GetValue(r);
                var list=fVisits.GetValue(search);
                if((bool)fCreated.GetValue(list))
                {
                    visits=(int)fLength.GetValue(list);
                    heap=(int)fHeapLength.GetValue(fHeap.GetValue(search));
                    fine=(bool)fRefine.GetValue(search)?1:0;
                    multi=(bool)fMulti.GetValue(search)?1:0;
                }
            }
            // Only sample obstructions on an idle vehicle. "wide" is the 8x8
            // navigation envelope, not a verdict on narrow lane reachability.
            int wide=-1, nearby=0;
            if (o && (idle >= 5 || seat.Exiting) && state!="arrived")
            {
                var at=Vector3Int.RoundToInt(v-Vector3.up*.55f);
                if (visits>0)
                {
                    var road=fRoad.GetValue(fSearch.GetValue(r));
                    wide=(bool)fProfile.Invoke(road,new object[]{at.x,at.z,at.y})?1:0;
                }
                int count=Physics.OverlapBoxNonAlloc(v+Vector3.up*.8f+fwd*4.5f,new Vector3(1.75f,1.12f,2.5f),
                    hits,Quaternion.LookRotation(fwd),~0,QueryTriggerInteraction.Ignore);
                for(int j=0;j<count;j++)
                {
                    var a=hits[j].transform;
                    if (a.IsChildOf(c.transform) || c.IsCrewCollider(a)) continue;
                    if (a.GetComponentInParent<SkatCraft>()) nearby|=1;
                    else if (a.GetComponentInParent<Character>()) nearby|=2;
                    else if (a.GetComponentInParent<VoxelFragment>()) nearby|=4;
                    else if (a.gameObject.layer==9) nearby|=8;
                    else if (a.gameObject.layer==2) nearby|=16;
                }
            }
            string flagsText=string.Join("\t",p.PlanCount,p.PointCount,p.OrdersIssued,fFail.GetValue(p),
                (bool)fSearching.GetValue(r)?1:0,(bool)fRecovery.GetValue(p)?1:0,(bool)fTried.GetValue(p)?1:0,
                fPhase.GetValue(p),fMeet.GetValue(p)!=null?1:0,(float)fBlock.GetValue(p)>0?1:0,
                (float)fAvoid.GetValue(p)>Time.time?1:0,(int)fClear.GetValue(p)==frame?1:0);
            log.WriteLine(string.Format(ci,"{0:F3}\t{1}\t{2}\t{3}\t{4}\t{5:F2}\t{6:F2}\t{7:F2}\t{8:F2}\t{9}\t{10:F1}\t{11:F1}\t{12:F1}\t{13:F1}\t{14:F1}\t{15:F1}\t{16}\t{17:F2}\t{18}\t{19}\t{20}\t{21}\t{22}\t{23}\t{24}\t{25}\t{26:F2}\t{27:F2}\t{28}\t{29}\t{30}\t{31}",
                t,i,c.GetInstanceID(),id,state,v.x,v.y,v.z,c.Motor.Speed,p.Order,dest.x,dest.y,dest.z,next.x,next.y,next.z,
                flagsText,idle,c.Operator.Seated?1:0,c.Body.LiftCount,c.Body.CanOperate?1:0,c.Stuck?1:0,visits,heap,fine,multi,fwd.x,fwd.z,si?.ActiveFragmentCount??0,wide,nearby,routeBlocked?1:0));
        }
        if(t>=checkpoint)
        {
            log.Flush();
            frames.Flush();
            File.WriteAllText(file+".status",string.Format(ci,"map={0} t={1:F1} frames={2} departed={3} score={4}/{5} batch={6} missed={7} away12={8} routeBlocked={9}",
                map,t,n,driven.Count(x=>x),game.GetEnemyTeamAnniged(),game.GetPlayerTeamAnniged(),batches,missed,away.Count(x=>x),routeBlockedSlots));
            checkpoint+=10;
        }
    }
    frames.Flush(); log.Flush();
    float elapsed=Time.time-joined;
    if(elapsed<seconds || n==0) throw new System.Exception("Incomplete match: "+elapsed.ToString("F2",ci)+" seconds.");
    times.Sort(); jobs.Sort();
    var report = new { map, arena=desc.name, seconds=elapsed, warmup, bots, slots=SkatFleet.Count,
        departed=driven.Count(x=>x), away12=away.Count(x=>x), drivers=driverIds.Count, scoreA=game.GetEnemyTeamAnniged(),scoreB=game.GetPlayerTeamAnniged(),
        frames=n,missed,pausedFrames,batches, median=times[n/2],p95=times[(int)(n*.95)],p99=times[(int)(n*.99)],max=times[n-1],
        batch95=jobs.Count==0 ? 0 : jobs[(int)(jobs.Count*.95)], budget=FrameBudget.TargetMs,
        width=Screen.width,height=Screen.height,quality=QualitySettings.names[QualitySettings.GetQualityLevel()] };
    File.WriteAllText(file+".status",report.ToString());
    return report;
}
finally {if(game)game.needAnniged=scoreCap;}
