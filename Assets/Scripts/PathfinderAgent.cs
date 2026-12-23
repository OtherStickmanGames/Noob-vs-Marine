using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Random = UnityEngine.Random;

public sealed partial class PathfinderAgent : MonoBehaviour
{
    public GameObject hip;
    [ReadOnlyField] public Character target;
    [ReadOnlyField] public Character character;
    [ReadOnlyField] public State state;
    [ReadOnlyField] public float lifetime;
    [ReadOnlyField] public RouteStyle style;
    [ReadOnlyField] public JumpHabit habit;
    public enum State { Idle, Finding, Found, Move }

    // Stored in reverse travel order, so consuming a waypoint is O(1).
    NativeList<RoutePoint> route;
    public NativeArray<RoutePoint>.ReadOnly Route => route.AsArray().AsReadOnly();
    internal NativeArray<RoutePoint> RouteBuffer => route.AsArray();
    public int Team => (int)character.team;
    public bool WantsPath => character && !character.IsAnig && !character.IsStun && Valid(target) && waiting;
    public bool CanBeginSearch => WantsPath && motor.HasFooting && !inFlight;
    public int OptionalJumps { get; private set; }
    public int RequiredJumps { get; private set; }
    public int Recoveries { get; private set; }

    Pathfinder planner;
    NavigationSettings settings;
    MoveComponent motor;
    NavBody body;
    SurfaceField Field => planner.Navigator.field;
    float3 Feet
    {
        get
        {
            float3 p = transform.position;
            p.y = math.round(p.y + footOffset);
            return p;
        }
    }

    float footOffset;
    bool hunter, waiting, reserved;
    int side, routeRevision;
    float nextPlan, nextCheck, earliestRequest;
    int failures;
    Character deferred, nearby;
    float retryAt;
    float yieldingSince = -1f, retryYieldAt;

    public static NavBody BodyFor(CharacterController controller, MoveComponent motor)
    {
        var scale = controller.transform.lossyScale;
        return new NavBody
        {
            radius = controller.radius * math.max(scale.x, scale.z),
            height = controller.height * scale.y,
            step = controller.stepOffset,
            speed = motor.Sprint ? motor.SprintSpeed : motor.MoveSpeed,
            gravity = math.abs(motor.Gravity),
            jumpHeight = motor.JumpHeight
        };
    }

    void Awake() => route = new NativeList<RoutePoint>(128, Allocator.Persistent);

    void OnDestroy()
    {
        if (route.IsCreated) route.Dispose();
    }

    void Start()
    {
        planner = Pathfinder.Single;
        settings = planner.Settings;
        motor = GetComponent<MoveComponent>();
        // The prefab's terrain probe must also recognize the detached collider under the controller.
        motor.GroundLayers |= 1 << Legacy.Voxel.VoxelFragment.FragmentLayer;
        character = GetComponent<Character>();
        var controller = GetComponent<CharacterController>();
        var scale = transform.lossyScale;
        body = BodyFor(controller, motor);
        footOffset = controller.center.y * scale.y - body.height * .5f;
        var profile = planner.Profile(character.nickname ?? name);
        style = profile.style;
        habit = profile.habit;
        side = profile.side;
        var player = GameManager.Single.player;
        hunter = player && player.Character.team != character.team && Random.value < .3f;
        nextCheck = Time.time + Random.Range(0, .35f);
        ScheduleHop();
        EventsHolder.aiSpawned?.Invoke(this);
    }

    bool Valid(Character other) => other && !other.IsAnig && !other.IsStun && other.team != character.team;

    bool InSight(Character other)
    {
        if (!Valid(other)) return false;
        float3 p = transform.position, q = other.transform.position;
        float range = character.distanceToAtttack;
        return math.distancesq(p, q) < range * range &&
            Field.Visible(p + new float3(0, body.height * .78f, 0), q + new float3(0, 1.4f, 0));
    }

    // Spawned characters fall from well above the reachable terrain. Only
    // acquire a new destination on contact. An existing target can still jump.
    bool CanAcquire(Character other) =>
        Valid(other) && other != deferred && other.characterController &&
        (other.characterController.isGrounded || Legacy.Vehicles.VehicleSeat.For(other));

    Character Choose()
    {
        var player = GameManager.Single.player;
        if (hunter && player && CanAcquire(player.Character)) return player.Character;
        Character choice = null;
        int count = 0;
        var all = GameManager.Single.allPlayers;
        for (int i = 0; i < all.Count; i++)
        {
            var other = all[i];
            if (CanAcquire(other) && Random.Range(0, ++count) == 0) choice = other;
        }
        return choice;
    }

    void ChangeTarget(Character next)
    {
        StopNavigation();
        target = next;
        nextPlan = 0;
        avoid = 0;
        ResetProgress();
    }

    void DeferTarget()
    {
        deferred = target;
        retryAt = Time.time + settings.targetRetry;
        ChangeTarget(Choose());
        BackOff();
    }

    void BackOff()
    {
        failures = math.min(4, failures + 1);
        earliestRequest = Time.time + .2f * failures;
    }

    void CheckTargets()
    {
        if (!Valid(target)) ChangeTarget(Choose());
        if (deferred && Time.time >= retryAt)
        {
            if (Valid(deferred) && !InSight(target)) ChangeTarget(deferred);
            deferred = null;
        }
    }

    AgentDecision decision;

    public AgentFrame PrepareFrame(NativeList<RoutePoint> points)
    {
        if (!planner || !planner.Ready || !character || character.IsAnig) return default;
        lifetime += Time.deltaTime;
        motor.Jump = false;
        if (character.IsStun) { StopNavigation(); return default; }
        bool grounded = motor.HasFooting;
        bool refresh = Time.time >= nextCheck && !Crossing(grounded);
        if (refresh)
        {
            nextCheck = Time.time + Random.Range(.28f, .5f);
            CheckTargets();
            nearby = null;
        }

        float3 feet = Feet;
        int i = route.Length - 1;
        while (i >= 0 && Reached(i, feet, grounded)) i--;
        bool steer = grounded && !inFlight;
        bool hop = steer && i >= 0 && route[i].arrival == Passage.Walk &&
            habit != JumpHabit.Necessary && motor.CanJump && Time.time >= nextHop;
        float elapsed = Time.time - lastProgress;
        float sign = (GetInstanceID() & 1) == 0 ? -1 : 1;
        int first = points.Length;
        if (hop) points.AddRange(route.AsArray().GetSubArray(0, i + 1));
        else if (i >= 0) points.Add(route[i]);

        return new AgentFrame
        {
            self = character.GetInstanceID(), team = Team,
            position = transform.position, feet = feet, body = body,
            target = target ? target.GetInstanceID() : 0,
            nearby = nearby ? nearby.GetInstanceID() : 0, refreshNearby = refresh,
            range = character.distanceToAtttack, separation = settings.separationRadius,
            strength = settings.separationStrength, first = first, length = points.Length - first,
            grounded = grounded, steer = steer, checkJump = elapsed >= settings.evadeAfter && motor.CanJump,
            fragmentNormal = Time.frameCount - fragmentHitFrame <= 1 ? fragmentNormal : default,
            evadeSign = elapsed < settings.correctAfter ? 0 : elapsed < settings.evadeAfter ? sign : -sign,
            hopRun = hop ? body.speed * (body.FlightTime(0) + motor.JumpTimeout + .15f) : 0
        };
    }

    bool Crossing(bool grounded) => route.Length > 0 && !grounded &&
        (inFlight || route[route.Length - 1].arrival == Passage.Drop);

    public void LogicUpdate(AgentDecision perception, Character visibleNeighbour)
    {
        decision = perception;
        if (visibleNeighbour) nearby = visibleNeighbour;
        bool reached = perception.targetVisible && Valid(target);
        var visible = reached ? target : Valid(visibleNeighbour) ? visibleNeighbour : null;
        // Finish a committed crossing even if the target disappears or a later
        // section of the path changes. Re-evaluate the rest on touchdown.
        if (Crossing(motor.HasFooting))
        {
            if (visible) Engage(visible);
            else character.IsShot = false;
            if (routeRevision != planner.Navigator.Revision && !Field.Supported(route[route.Length - 1].position))
            {
                StopNavigation();
                nextPlan = 0;
                return;
            }
            Follow();
            return;
        }
        if (perception.escapeDistance > 0 && motor.HasFooting && !inFlight && !motor.Sleep)
        {
            if (visible) Engage(visible);
            else character.IsShot = false;
            LeaveFragment(perception);
            return;
        }
        if (perception.supported && !inFlight && !motor.Sleep && Time.time >= retryYieldAt &&
            Legacy.Vehicles.SkatTraffic.Active &&
            Legacy.Vehicles.SkatTraffic.TryStep(Feet, body, Field, out var sidestep))
        {
            if (visible) Engage(visible);
            else character.IsShot = false;
            // If another pedestrian blocks the sidestep, hand control back to
            // normal navigation rather than holding a stalled agent indefinitely.
            if (yieldingSince < 0f) yieldingSince = Time.time;
            if (Time.time - yieldingSince >= .85f) retryYieldAt = Time.time + .6f;
            // Release the old route once. Replan from the new footing when clear
            // instead of steering back to a waypoint underneath a moving craft.
            if (waiting || route.Length > 0) StopNavigation();
            ResetProgress();
            nextPlan = 0;
            motor.MoveLimit = .65f;
            motor.Movenment = sidestep;
            return;
        }
        yieldingSince = -1f;
        if (!Valid(target)) { character.IsShot = false; StopNavigation(); return; }
        if (visible) Engage(visible);
        else character.IsShot = false;
        if (reached && motor.HasFooting)
        {
            StopNavigation();
            ResetProgress();
            return;
        }
        if (route.Length > 0 && routeRevision != planner.Navigator.Revision) CheckEdits();
        if (!waiting && motor.HasFooting && Time.time >= nextPlan && Time.time >= earliestRequest && !inFlight)
        {
            // A destroyed voxel vanishes before the terrain collider is rebuilt.
            // Do not mistake this transient loss of support for an unreachable target.
            if (decision.supported) Request(route.Length == 0);
            else earliestRequest = Time.time + .1f;
        }
        if (route.Length > 0) Follow();
        else { inFlight = false; Brake(); }
    }

    void Engage(Character other)
    {
        var dir = (other.transform.position - transform.position).normalized;
        hip.transform.forward = dir;
        if (character.grenkaThrowing) return;
        if (Random.Range(0, 100) < 18) character.ThrowGrenka();
        else
        {
            character.IsShot = true;
            character.shotRay = new Ray(transform.position + Vector3.up * 1.8f, dir);
        }
    }

    void Request(bool urgent)
    {
        earliestRequest = Time.time + .18f;
        waiting = true;
        state = State.Finding;
        planner.Request(this, urgent);
    }

    public void CancelRequest()
    {
        waiting = false;
        Reserve(route.Length > 0);
        state = route.Length == 0 ? State.Idle : State.Move;
        nextPlan = 0;
    }

    public RouteQuery Query()
    {
        Reserve(false);
        return new RouteQuery
        {
            start = Feet,
            target = target.transform.position,
            body = body,
            range = math.max(.5f, character.distanceToAtttack - 1),
            costs = settings.Costs((int)style),
            side = side,
            avoid = Time.time < avoidUntil ? avoid : 0
        };
    }

    public void Receive(RouteState status, int revision)
    {
        waiting = false;
        var nav = planner.Navigator;
        if (!motor.HasFooting || inFlight)
        {
            CancelRequest();
            return;
        }
        if (status != RouteState.Found)
        {
            if (revision != nav.Revision && failures == 0) { Reserve(true); BackOff(); return; }
            DeferTarget();
            return;
        }
        var path = nav.job.result.AsArray();
        var connection = nav.Validate(path, Feet, body, revision, true, true);
        if (connection.length == 0)
        {
            Reserve(true);
            BackOff();
            nextPlan = 0;
            return;
        }
        route.Clear();
        route.AddRange(path.GetSubArray(0, connection.length));
        int first = connection.length - 1;
        var start = route[first];
        start.arrival = connection.arrival;
        route[first] = start;
        routeRevision = nav.Revision;
        Reserve(true);
        lastNode = -1;
        state = State.Found;
        nextPlan = Time.time + Interval(settings.replanInterval);
    }

    void Reserve(bool value)
    {
        if (reserved == value) return;
        reserved = value;
        if (!planner || planner.Navigator == null) return;
        for (int i = 0; i < route.Length; i++) planner.Navigator.Reserve(Team, route[i].id, value ? 1 : -1);
    }

    void CheckEdits()
    {
        var nav = planner.Navigator;
        var check = nav.Validate(route.AsArray(), Feet, body, routeRevision, motor.HasFooting, false);
        routeRevision = nav.Revision;
        if (check.length != 0) return;
        StopNavigation();
        earliestRequest = 0;
        nextPlan = 0;
    }

    public void StopNavigation()
    {
        if (!route.IsCreated) return;
        if (waiting && planner) planner.Cancel(this);
        waiting = false;
        Reserve(false);
        route.Clear();
        lastNode = -1;
        inFlight = false;
        state = State.Idle;
        if (motor) Brake();
    }

    void OnDisable() => StopNavigation();

    static float Interval(Vector2 interval) => Random.Range(interval.x, interval.y);

#if UNITY_EDITOR
    void OnDrawGizmos()
    {
        if (settings && settings.showStyles)
            UnityEditor.Handles.Label(transform.position+Vector3.up*3.5f,$"{style} / {habit}");
    }

    void OnDrawGizmosSelected()
    {
        if (!route.IsCreated || !settings || !settings.selectedPath) return;
        Vector3 from=transform.position;
        for(int i=route.Length-1;i>=0;i--)
        {
            var p=route[i];
            Gizmos.color=p.arrival==Passage.Jump ? Color.yellow : p.arrival==Passage.Drop ? new Color(1,.45f,0) : Color.cyan;
            Gizmos.DrawLine(from,p.position);
            Gizmos.DrawSphere(p.position,.2f);
            from=p.position;
        }
    }
#endif
}
