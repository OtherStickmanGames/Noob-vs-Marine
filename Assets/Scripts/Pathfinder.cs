using System;
using System.Collections;
using Legacy.Voxel;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Random = UnityEngine.Random;

public sealed class Pathfinder : MonoBehaviour
{
    public static Pathfinder Single;
    public Action onAvailable;
    public NavigationSettings Settings { get; private set; }
    public SurfaceNavigator Navigator { get; private set; }
    public bool Ready { get; private set; }
    public int Completed { get; private set; }
    public int Unreachable { get; private set; }
    public int Pending => queue.Length + (active ? 1 : 0);

    public struct Personality
    {
        public RouteStyle style;
        public JumpHabit habit;
        public int side;
    }

    struct Report
    {
        public long edge;
        public int agent;
        public float expiry;
    }

    NativeHashMap<FixedString128Bytes, Personality> personalities;
    NativeList<Report> reports;
    NativeList<int> queue;
    NativeList<float3> spawnColumns;
    NativeReference<float3> spawnResult;
    AIOptimizator registry;
    int spawnFrame = -1;
    WorldGeneratorInit world;
    FragmentNavigation fragments;
    public double FragmentMilliseconds => fragments?.LastMilliseconds ?? 0;
    PathfinderAgent active;
    Character destination;
    int revision;
    FrameWork searchWork;

    void Awake()
    {
        Single = this;
        searchWork = new FrameWork("PathSearch", SearchPack);
        personalities = new NativeHashMap<FixedString128Bytes, Personality>(32, Allocator.Persistent);
        reports = new NativeList<Report>(64, Allocator.Persistent);
        queue = new NativeList<int>(32, Allocator.Persistent);
        spawnColumns = new NativeList<float3>(32, Allocator.Persistent);
        spawnResult = new NativeReference<float3>(Allocator.Persistent);
        Settings = Resources.Load<NavigationSettings>("NavigationSettings");
    }

    void Start()
    {
        registry = FindFirstObjectByType<AIOptimizator>();
        world = WorldGeneratorInit.Inst;
        world.worldCreated += Init;
    }

    public void Init() => StartCoroutine(Build());

    IEnumerator Build()
    {
        if (world.heightMap > 63) throw new InvalidOperationException("Navigation supports maps up to 63 blocks tall.");
        var nav = Navigator = new SurfaceNavigator(world.MapWidth, world.MapDepth, Settings.fineStep, Settings.adaptive);
        if (world.StructuralIntegrity != null)
            fragments = new FragmentNavigation(nav, world.StructuralIntegrity.Settings.maxActiveFragments);
        world.BlockRemoved += BlockRemoved;
        double deadline = Time.realtimeSinceStartupAsDouble + Settings.startupMilliseconds * .001;
        foreach (var pair in world.chuncks)
        {
            var chunk = pair.Value;
            if (!chunk || !chunk.blocks.IsCreated || chunk.pos.y < 0) continue;
            new PackNavigationChunk
            {
                blocks = chunk.blocks,
                solid = nav.field.solid,
                size = chunk.size,
                width = nav.field.width,
                depth = nav.field.depth,
                height = world.heightMap,
                origin = (int3)(float3)chunk.pos
            }.Run();
            if (Time.realtimeSinceStartupAsDouble >= deadline)
            {
                yield return null;
                deadline = Time.realtimeSinceStartupAsDouble + Settings.startupMilliseconds * .001;
            }
        }
        for (int i = 0; i < nav.field.floors.Length; i += 512)
        {
            nav.Sample(i, math.min(512, nav.field.floors.Length - i));
            if (Time.realtimeSinceStartupAsDouble >= deadline)
            {
                yield return null;
                deadline = Time.realtimeSinceStartupAsDouble + Settings.startupMilliseconds * .001;
            }
        }
        Ready = true;
        FrameBudget.Add(searchWork);
        onAvailable?.Invoke();
    }

    public bool TrySpawnPosition(Vector3 centre, Character prefab, out Vector3 position)
    {
        if (spawnFrame != Time.frameCount)
        {
            spawnColumns.Clear();
            foreach (var other in GameManager.Single.allPlayers)
                if (other && !other.IsAnig) spawnColumns.Add(other.transform.position);
            spawnFrame = Time.frameCount;
        }
        var body = PathfinderAgent.BodyFor(prefab.GetComponent<CharacterController>(), prefab.GetComponent<MoveComponent>());
        new BotSpawnPoints
        {
            field = Navigator.field, body = body, centre = centre,
            offset = Random.insideUnitCircle * BotSpawnPoints.Radius,
            occupied = spawnColumns.AsArray(), result = spawnResult
        }.Run();
        position = spawnResult.Value;
        if (!math.all(math.isfinite(spawnResult.Value)) || Legacy.Vehicles.SkatFleet.AboveVehicle(position)) return false;
        // Start() registers the instance only next frame. Reserve this column now.
        spawnColumns.Add(position);
        return true;
    }

    public Personality Profile(string nickname)
    {
        FixedString128Bytes key = nickname;
        if (!personalities.TryGetValue(key, out var p))
        {
            p.style = (RouteStyle)NavigationSettings.Pick(Settings.routeWeights, Random.value);
            p.habit = (JumpHabit)NavigationSettings.Pick(Settings.jumpWeights, Random.value);
            if (p.style == RouteStyle.Flank) p.side = Random.value < .5f ? -1 : 1;
            personalities.Add(key, p);
        }
        return p;
    }

    public void Request(PathfinderAgent agent, bool urgent)
    {
        int id = agent.GetInstanceID();
        if (agent == active || queue.IndexOf(id) >= 0) return;
        if (urgent)
        {
            queue.InsertRangeWithBeginEnd(0, 1);
            queue[0] = id;
        }
        else queue.Add(id);
    }

    public void Cancel(PathfinderAgent agent)
    {
        if (!queue.IsCreated) return;
        int index = queue.IndexOf(agent.GetInstanceID());
        if (index >= 0) queue.RemoveAt(index);
        if (active == agent) active = null;
    }

    public void ReportBlocked(long edge, int agent)
    {
        if (edge == 0) return;
        for (int i = 0; i < reports.Length; i++)
        {
            var report = reports[i];
            if (report.edge != edge) continue;
            if (report.agent != agent) Navigator.job.trouble.TryAdd(edge, 1);
            report.expiry = Time.time + Settings.memorySeconds;
            reports[i] = report;
            return;
        }
        reports.Add(new Report { edge = edge, agent = agent, expiry = Time.time + Settings.memorySeconds });
    }

    void BlockRemoved(int x, int y, int z)
    {
        Navigator.RemoveBlock(x, y, z);
        for (int i = reports.Length - 1; i >= 0; i--)
        {
            long key = reports[i].edge;
            float3 a = Navigator.field.Position((int)(key >> 32)), b = Navigator.field.Position((int)key);
            float2 p = new float2(x - .5f, z + .5f);
            if (math.all(p >= math.min(a.xz, b.xz) - 2) && math.all(p <= math.max(a.xz, b.xz) + 2))
                Forget(i);
        }
    }

    void Forget(int i)
    {
        Navigator.job.trouble.Remove(reports[i].edge);
        reports.RemoveAt(i);
    }

    public void ExecuteFragmentAvoidance(NativeArray<AgentFrame> inputs, NativeArray<AgentDecision> output)
    {
        if (world && world.StructuralIntegrity != null)
            fragments?.Tick(Time.frameCount, world.StructuralIntegrity, inputs, output);
    }

    void LateUpdate()
    {
        if (!Ready || Time.deltaTime <= 0 || GameManager.IsGameplayInputBlocked) return;
        if (fragments != null && world && world.StructuralIntegrity != null)
            fragments.Tick(Time.frameCount, world.StructuralIntegrity);
    }

    // One FrameBudget pack: half of the former fixed per-frame slice. A busy frame gives the search
    // this one pack, a free frame repeats it while there is time. Returns false when idle.
    bool SearchPack()
    {
        if (!Ready || Time.deltaTime <= 0 || GameManager.IsGameplayInputBlocked) return false;
        // Do not spend the A* budget finishing a deferred fragment refresh.
        if (fragments != null && fragments.RefreshPending) return false;
        double deadline = Time.realtimeSinceStartupAsDouble + Settings.milliseconds * .0005;
        for (int i = reports.Length - 1; i >= 0; i--) if (reports[i].expiry <= Time.time) Forget(i);
        bool worked = false;
        while (Navigator.DirtyCount > 0)
        {
            Navigator.Refresh(24);
            worked = true;
            if (Time.realtimeSinceStartupAsDouble >= deadline) return true;
        }
        int completed = 0;
        do
        {
            if (active && (!active.WantsPath || active.target != destination))
            {
                active.CancelRequest();
                active = null;
            }
            if (!active)
            {
                if (queue.Length == 0) return worked;
                var agent = registry.Resolve(queue[0]);
                queue.RemoveAt(0);
                if (!agent) continue;
                if (!agent.CanBeginSearch)
                {
                    agent.CancelRequest();
                    continue;
                }
                active = agent;
                destination = agent.target;
                revision = Navigator.Revision;
                Navigator.Begin(agent.Query(), agent.Team, agent.RouteBuffer);
            }
            var state = Navigator.Advance(Settings.expansionsPerSlice);
            worked = true;
            if (state == RouteState.Running) continue;
            var recipient = active;
            active = null;
            completed++;
            Completed++;
            if (state == RouteState.Unreachable) Unreachable++;
            recipient.Receive(state, revision);
        } while (completed < Settings.searchesPerPack && Time.realtimeSinceStartupAsDouble < deadline);
        return true;
    }

    void OnDestroy()
    {
        Ready = false;
        FrameBudget.Remove(searchWork);
        if (world)
        {
            world.worldCreated -= Init;
            world.BlockRemoved -= BlockRemoved;
        }
        if (personalities.IsCreated) personalities.Dispose();
        if (reports.IsCreated) reports.Dispose();
        if (queue.IsCreated) queue.Dispose();
        if (spawnColumns.IsCreated) spawnColumns.Dispose();
        if (spawnResult.IsCreated) spawnResult.Dispose();
        fragments?.Dispose();
        fragments = null;
        Navigator?.Dispose();
        Navigator = null;
        if (Single == this) Single = null;
    }

#if UNITY_EDITOR
    void OnDrawGizmos()
    {
        if (!Ready || !Settings || !Camera.current) return;
        var s=Settings;
        if (!(s.drawNodes || s.drawTraffic || s.drawBlocked || s.drawWalk || s.drawJump || s.drawDrop)) return;
        var f=Navigator.field;
        float3 cameraPos=Camera.current.transform.position;
        var body=Navigator.job.query.body;
        for(int col=0;col<f.floors.Length;col++)
        {
            ulong bits=f.floors[col];
            while(bits!=0)
            {
                int id=col*64+math.tzcnt(bits);
                bits &= bits-1;
                float3 p=f.Position(id);
                if(math.distancesq(p,cameraPos)>s.drawRadius*s.drawRadius) continue;
                int load=s.drawTraffic ? Navigator.Load(id) : 0;
                if(s.drawNodes || load>0)
                {
                    Gizmos.color=load>0 ? Color.magenta : Color.green;
                    Gizmos.DrawSphere(p,.16f+.08f*load);
                }
                if (body.speed<=0 || !(s.drawBlocked || s.drawWalk || s.drawJump || s.drawDrop)) continue;
                for(int d=0;d<16;d++)
                {
                    int2 cell=f.Cell(col)+RouteSearchJob.Direction(d);
                    if(!f.Inside(cell)) continue;
                    int other=f.Index(cell.x,cell.y);
                    ulong levels=f.floors[other];
                    while(levels!=0)
                    {
                        float3 q=f.Position(other*64+math.tzcnt(levels));
                        levels &= levels-1;
                        var kind=f.Transition(p,q,body);
                        if (kind==Passage.Walk && s.drawWalk) Gizmos.color=Color.blue;
                        else if (kind==Passage.Jump && s.drawJump) Gizmos.color=Color.yellow;
                        else if (kind==Passage.Drop && s.drawDrop) Gizmos.color=new Color(1,.45f,0);
                        else if (kind==Passage.Blocked && s.drawBlocked) Gizmos.color=Color.red;
                        else continue;
                        Gizmos.DrawLine(p,math.lerp(p,q,.48f));
                    }
                }
            }
        }
    }
#endif
}
