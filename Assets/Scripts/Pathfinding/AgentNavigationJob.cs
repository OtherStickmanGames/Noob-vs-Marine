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
    public float2 fragmentNormal;
}

public struct AgentDecision
{
    public int visibleNeighbour, waypoint;
    public bool targetVisible, supported, hop, avoidFragment, replanFragment;
    public Passage arrival;
    public float2 direction, evade, waypointXZ;
    public float jumpDelay, escapeDistance;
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
            result.arrival = point.arrival;
            result.waypointXZ = point.position.xz;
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

// Swept bounds over a short prediction interval. Moving objects never provide footing.
public struct MovingFragment
{
    public float3 min, max;
}

// Run after crowd steering, on slices charged to the fragment navigation budget.
[BurstCompile(CompileSynchronously = true)]
public struct FragmentAvoidanceJob : IJob
{
    public const int MaxObstacles = 32;
    [ReadOnly] public SurfaceField field;
    [ReadOnly] public NativeArray<MovingFragment> moving;
    [ReadOnly] public NativeArray<AgentFrame> inputs;
    public NativeArray<AgentDecision> output;
    public int first, count;

    public void Execute()
    {
        int end = math.min(inputs.Length, first + count);
        for (int i = first; i < end; i++)
        {
            var a = inputs[i];
            var decision = output[i];
            if (!a.steer) continue;
            // A rounded fragment cell may cover the current feet. A* cannot even
            // seed a walk in that case. This must work without a route or target.
            bool hit = math.lengthsq(a.fragmentNormal) > 0;
            if (a.grounded && (hit || !field.Clear(a.feet, a.body)) &&
                !(decision.arrival == Passage.Jump && decision.jumpDelay >= 0))
            {
                bool retreat = Escape(a, out float2 exit, out float distance);
                if (retreat || (hit && a.length > 0))
                {
                    decision.direction = exit;
                    decision.escapeDistance = distance;
                    decision.replanFragment = !retreat;
                    decision.hop = false;
                    decision.jumpDelay = -1;
                    output[i] = decision;
                    continue;
                }
            }
            if (moving.Length == 0 || !decision.supported || a.length == 0) continue;
            float2 forward = decision.direction;
            float probe = math.min(math.distance(a.feet.xz, decision.waypointXZ), math.clamp(a.body.speed * .2f, 1f, 2f));
            bool blocked = Blocked(a, forward, probe, out float2 centre, out bool overhead);
            if (!blocked && !overhead) continue;

            decision.hop = false;
            decision.jumpDelay = -1;
            if (!blocked && decision.arrival != Passage.Jump)
            {
                output[i] = decision;
                continue;
            }

            // Prefer the nearer side. Both alternatives must have continuous support
            // and clear the rest of the moving debris as well as the first obstruction.
            float2 side = new float2(-forward.y, forward.x);
            if (math.dot(side, centre - a.feet.xz) > 0) side = -side;
            decision.avoidFragment = true;
            decision.evade = default;
            // A jump or drop requires its original take-off point. Wait there until clear.
            decision.direction = decision.arrival != Passage.Walk ? float2.zero :
                SafeStep(a, side) ? side : SafeStep(a, -side) ? -side : float2.zero;
            output[i] = decision;
        }
    }

    bool Escape(AgentFrame a, out float2 direction, out float distance)
    {
        direction = default;
        distance = 0;
        float radius = a.body.radius + .025f;
        ulong mask = SurfaceField.Range((int)a.feet.y, (int)math.ceil(a.feet.y + a.body.height - .01f));
        bool contact = math.lengthsq(a.fragmentNormal) > 0;
        if (!contact && !TouchesFragment(a.feet.xz, radius, mask)) return false;

        // Allow only the initial overlap, never a step through terrain or a
        // different piece. Prefer the shortest exit, biased toward the hit normal.
        float best = float.MaxValue;
        for (int k = 0; k < 8; k++)
        {
            float2 d = math.normalize((float2)RouteSearchJob.Direction(k));
            float alignment = math.dot(d, a.fragmentNormal);
            if (contact && alignment < .35f) continue;
            for (int j = 1; j <= 7; j++)
            {
                float length = j * .25f;
                float cost = length - .2f * alignment;
                if (cost >= best) break;
                float3 p = a.feet + new float3(d.x, 0, d.y) * length;
                if (!field.Supported(p) || !CanRetreat(a.feet.xz, p.xz, radius, mask)) break;
                if (!field.Clear(p, a.body)) continue;
                if (Blocked(a, d, length, out _, out _)) break;
                best = cost;
                direction = d;
                distance = length;
                break;
            }
        }
        return distance > 0;
    }

    bool TouchesFragment(float2 p, float r, ulong mask)
    {
        int2 lo = math.max(0, (int2)math.floor(p - r));
        int2 hi = math.min(new int2(field.width - 2, field.depth - 1), (int2)math.floor(p + r));
        for (int z = lo.y; z <= hi.y; z++)
            for (int x = lo.x; x <= hi.x; x++)
                if ((field.fragments[z * field.width + x + 1].solid & mask) != 0) return true;
        return false;
    }

    bool CanRetreat(float2 start, float2 p, float r, ulong mask)
    {
        int2 lo = (int2)math.floor(p - r);
        int2 hi = (int2)math.floor(p + r);
        for (int z = lo.y; z <= hi.y; z++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                if ((field.Blocks(x, z) & mask) == 0) continue;
                float2 centre = new float2(x + .5f, z + .5f);
                float2 delta = math.abs(p - centre) - .5f;
                if (math.lengthsq(math.max(delta, 0)) >= r * r) continue;
                if (x < 0 || x >= field.width - 1 || z < 0 || z >= field.depth ||
                    (field.solid[z * field.width + x + 1] & mask) != 0) return false;
                float2 before = math.abs(start - centre) - .5f;
                float2 away = start - math.clamp(start, centre - .5f, centre + .5f);
                if (math.lengthsq(away) >= r * r || math.dot(away, p - start) < 0 ||
                    math.cmax(delta) < math.min(0f, math.cmax(before))) return false;
            }
        return true;
    }

    bool SafeStep(AgentFrame a, float2 direction)
    {
        const float distance = 1.25f;
        return !Blocked(a, direction, distance, out _, out _) &&
            field.Walk(a.feet, a.feet + new float3(direction.x, 0, direction.y) * distance, a.body);
    }

    bool Blocked(AgentFrame a, float2 direction, float distance, out float2 centre, out bool overhead)
    {
        float radius = a.body.radius + .05f;
        float2 inverse = math.select(new float2(-1f), 1f, direction >= 0) / math.max(math.abs(direction), 1e-6f);
        centre = default;
        overhead = false;
        bool blocked = false;
        float head = a.feet.y + a.body.height;
        for (int j = 0; j < math.min(MaxObstacles, moving.Length); j++)
        {
            var box = moving[j];
            if (box.min.y >= head + a.body.jumpHeight || box.max.y <= a.feet.y + .01f) continue;
            float2 lo = box.min.xz - radius - a.feet.xz;
            float2 hi = box.max.xz + radius - a.feet.xz;
            // Intersect the movement segment with a box expanded by the controller radius.
            float2 near = lo * inverse, far = hi * inverse;
            float enter = math.cmax(math.min(near, far));
            if (enter > distance || math.cmin(math.max(near, far)) < math.max(0f, enter)) continue;
            if (box.min.y >= head) { overhead = true; continue; }
            if (enter < 0)
            {
                // Already touching a swept box. Allow sliding along or out of the nearest face.
                float2 depth = math.min(-lo, hi);
                float2 outward = direction * math.select(new float2(-1f), 1f, hi < -lo);
                if ((depth.x <= depth.y ? outward.x : outward.y) >= 0) continue;
            }
            blocked = true;
            distance = math.max(0f, enter);
            centre = (box.min.xz + box.max.xz) * .5f;
        }
        return blocked;
    }
}
