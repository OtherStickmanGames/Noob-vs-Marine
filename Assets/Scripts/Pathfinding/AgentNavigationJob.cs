using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

public struct NavigationActor
{
    public float3 position;
    public int id, team;
    public bool stunned;
}

public struct AgentFrame
{
    public NavBody body;
    public float3 position, feet;
    public float range, separation, strength, hopRun;
    public int self, team, target, nearby, first, length;
    public bool refreshNearby, grounded, steer, checkJump;
    public float evadeSign;
}

public struct AgentDecision
{
    public int visibleNeighbour, waypoint;
    public bool targetVisible, supported, hop;
    public float2 direction, evade;
    public float jumpDelay;
}

// No Transform, CharacterController or nested native collections in worker data.
// Skip the flattened route copy for agents that only need the next waypoint.
[BurstCompile(CompileSynchronously = true)]
public struct AgentNavigationJob : IJobParallelFor
{
    [ReadOnly] public SurfaceField field;
    [ReadOnly] public NativeArray<NavigationActor> actors;
    [ReadOnly] public NativeArray<AgentFrame> inputs;
    [ReadOnly] public NativeArray<RoutePoint> routes;
    [WriteOnly] public NativeArray<AgentDecision> output;

    public void Execute(int index)
    {
        var a = inputs[index];
        var result = new AgentDecision { visibleNeighbour = -1, waypoint = -1, jumpDelay = -1 };
        if (a.self == 0)
        {
            output[index] = result;
            return;
        }

        result.supported = a.grounded && field.GroundContact(a.feet, a.body);
        float2 forward = 0;
        RoutePoint point = default;
        if (a.length > 0)
        {
            point = routes[a.first + a.length - 1];
            result.waypoint = point.id;
            forward = math.normalizesafe(point.position.xz - a.feet.xz);
        }
        bool steer = a.steer && a.length > 0 && point.arrival == Passage.Walk &&
            math.distancesq(a.feet.xz, point.position.xz) > 1;
        float2 lateral = new float2(forward.y, -forward.x);
        float2 push = 0;

        for (int i = 0; i < actors.Length; i++)
        {
            var other = actors[i];
            if (other.id == 0 || other.id == a.self) continue;
            bool isTarget = other.id == a.target;
            bool candidate = result.visibleNeighbour < 0 && (a.refreshNearby || other.id == a.nearby);
            if ((isTarget || candidate) && other.team != a.team && !other.stunned &&
                math.distancesq(a.position, other.position) < a.range * a.range &&
                field.Visible(a.position + new float3(0, a.body.height * .78f, 0),
                    other.position + new float3(0, 1.4f, 0)))
            {
                if (isTarget) result.targetVisible = true;
                if (candidate) result.visibleNeighbour = i;
            }

            if (!steer) continue;
            float3 d = a.feet - other.position;
            if (math.abs(d.y) > a.body.height || math.dot(forward, d.xz) > .1f) continue;
            float distance = math.length(d.xz);
            if (distance >= a.separation) continue;
            push += lateral * (math.dot(lateral, d.xz) < -.05f ? -1 : 1) * (1 - distance / a.separation);
        }

        if (math.lengthsq(push) >= .001f)
        {
            float2 proposed = math.normalizesafe(forward + push * a.strength);
            if (field.Walk(a.feet, a.feet + new float3(proposed.x, 0, proposed.y) * 1.4f, a.body))
                forward = proposed;
        }
        result.direction = forward;
        if (a.length > 0 && a.steer)
        {
            if (a.checkJump || point.arrival == Passage.Jump)
                result.jumpDelay = field.JumpDelay(a.feet, point.position, a.body);
            if (point.arrival == Passage.Walk)
            {
                if (a.hopRun > 0) result.hop = CanHop(a, forward);
                if (a.evadeSign != 0)
                {
                    float2 offset = math.normalizesafe(forward * .35f + new float2(-forward.y, forward.x) * a.evadeSign);
                    if (field.Walk(a.feet, a.feet + new float3(offset.x, 0, offset.y) * 1.3f, a.body))
                        result.evade = offset;
                }
            }
        }
        output[index] = result;
    }

    bool CanHop(AgentFrame a, float2 direction)
    {
        var clearance = a.body;
        clearance.height += a.body.jumpHeight + .3f;
        clearance.radius += .35f;
        float3 from = a.feet;
        for (int i = a.first + a.length - 1; i >= a.first; i--)
        {
            var p = routes[i];
            if (p.arrival != Passage.Walk || p.position.y != a.feet.y) return false;
            var delta = p.position.xz - a.feet.xz;
            if (math.dot(math.normalizesafe(delta), direction) < .96f ||
                !field.SafeHopSegment(from, p.position, clearance)) return false;
            if (math.lengthsq(delta) >= a.hopRun * a.hopRun) return true;
            from = p.position;
        }
        return false;
    }

    public void RunBatch()
    {
        if (inputs.Length == 0) return;
#if UNITY_WEBGL && !UNITY_EDITOR
        this.Run(inputs.Length);
#else
        // Consume in the same frame before any terrain edits or actor callbacks.
        this.Schedule(inputs.Length, 4).Complete();
#endif
    }
}
