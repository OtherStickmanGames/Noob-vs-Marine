using Unity.Mathematics;
using UnityEngine;

public sealed partial class PathfinderAgent
{
    int lastNode = -1;
    long avoid;
    float avoidUntil, nextHop, launchedAt, verticalUntil;
    bool inFlight, optionalFlight, triedReplan;
    float3 anchor;
    float lastProgress;
    float2 fragmentNormal;
    int fragmentHitFrame = -2;

    void OnControllerColliderHit(ControllerColliderHit hit)
    {
        if (!motor || inFlight || hit.normal.y >= .7071f ||
            hit.gameObject.layer != Legacy.Voxel.VoxelFragment.FragmentLayer) return;
        float2 normal = math.normalizesafe(new float2(hit.normal.x, hit.normal.z));
        if (math.dot(normal, (float2)motor.Movenment) > -.25f) return;
        fragmentNormal = normal;
        fragmentHitFrame = Time.frameCount;
    }

    void LeaveFragment(AgentDecision move)
    {
        if (route.Length > 0 && move.waypoint >= 0)
        {
            // Do not immediately plan the same blocked first step after backing out.
            avoid = RouteSearchJob.Edge(-1, move.waypoint);
            avoidUntil = Time.time + settings.replanAfter;
            Recoveries++;
        }
        if (waiting || route.Length > 0) StopNavigation();
        earliestRequest = nextPlan = 0;
        ResetProgress();
        motor.MoveLimit = move.escapeDistance;
        motor.Movenment = move.direction;
        state = State.Move;
    }

    void Brake()
    {
        motor.Jump = false;
        motor.Brake();
    }

    void ResetProgress()
    {
        anchor = Feet;
        lastProgress = Time.time;
        triedReplan = false;
    }

    void ScheduleHop()
    {
        nextHop = Time.time + Interval(habit == JumpHabit.Frequent ? settings.frequentInterval : settings.activeInterval);
    }

    void Launch(bool optional, float delay = 0)
    {
        motor.Jump = true;
        inFlight = true;
        optionalFlight = optional;
        launchedAt = Time.time;
        verticalUntil = launchedAt + delay;
        if (optional) OptionalJumps++;
        else RequiredJumps++;
    }

    bool Reached(int index, float3 here, bool grounded)
    {
        var p = route[index];
        bool overhead = inFlight && optionalFlight && p.arrival == Passage.Walk && p.position.y == anchor.y;
        bool setup = index > 0 && route[index - 1].arrival != Passage.Walk;
        return math.distance(here.xz, p.position.xz) <= (setup ? .095f : .4f)
            && (overhead || (grounded && math.abs(here.y - p.position.y) <= .45f));
    }

    void Follow()
    {
        float3 here = Feet;
        if (inFlight && motor.HasFooting && Time.time > launchedAt + .2f)
        {
            inFlight = false;
            ScheduleHop();
            var landing = route[route.Length - 1];
            if (landing.arrival == Passage.Jump)
            {
                if (!Field.Walk(here, landing.position, body))
                {
                    Recover(landing, true);
                    return;
                }
                // A slight undershoot on the correct floor is a walk, not a new jump.
                landing.arrival = Passage.Walk;
                route[route.Length - 1] = landing;
                ResetProgress();
            }
        }

        while (route.Length > 0)
        {
            var p = route[route.Length - 1];
            if (!Reached(route.Length - 1, here, motor.HasFooting)) break;
            bool overhead = inFlight && optionalFlight;
            if (reserved) planner.Navigator.Reserve(Team, p.id, -1);
            lastNode = p.id;
            route.RemoveAt(route.Length - 1);
            if (math.distance(here, anchor) > .35f) ResetProgress();
            if (overhead) anchor.y = p.position.y;
        }
        if (route.Length == 0)
        {
            Brake();
            nextPlan = 0;
            return;
        }

        var next = route[route.Length - 1];
        float2 direction = math.normalizesafe(next.position.xz - here.xz);
        if (motor.HasFooting && !inFlight)
        {
            if (decision.replanFragment && next.id == decision.waypoint)
            {
                Recover(next, false);
                return;
            }
            bool yielding = decision.avoidFragment && next.id == decision.waypoint;
            if (yielding)
                direction = decision.direction;
            else if (next.arrival == Passage.Jump)
            {
                if (!motor.CanJump) { Brake(); return; }
                // A landing can expose a new edge after this frame's snapshot.
                if (next.id != decision.waypoint) { Brake(); return; }
                float delay = decision.jumpDelay;
                if (delay < 0)
                {
                    Recover(next, true);
                    return;
                }
                Launch(false, delay);
            }
            else if (next.arrival == Passage.Walk)
            {
                if (next.id == decision.waypoint) direction = decision.direction;
                if (habit != JumpHabit.Necessary && motor.CanJump && Time.time >= nextHop)
                {
                    nextHop = Time.time + .25f;
                    if (next.id == decision.waypoint && decision.hop) Launch(true);
                }
            }

            if (!inFlight && !Progress(here, next, ref direction)) return;
            if (yielding && math.lengthsq(direction) < .001f) { Brake(); return; }
        }
        float remaining = math.distance(here.xz, next.position.xz);
        if ((inFlight && Time.time < verticalUntil) || remaining < .06f) motor.Brake();
        else
        {
            motor.MoveLimit = remaining;
            motor.Movenment = direction;
        }
        state = State.Move;
    }

    void Recover(RoutePoint next, bool failedJump)
    {
        if (triedReplan && Time.time - lastProgress >= settings.retargetAfter)
        {
            DeferTarget();
            return;
        }
        // A virtual start is local to this agent. Never report it as a shared edge.
        avoid = RouteSearchJob.Edge(lastNode, next.id);
        avoidUntil = Time.time + settings.memorySeconds;
        if (lastNode >= 0) planner.ReportBlocked(avoid, GetInstanceID());
        triedReplan = true;
        Recoveries++;
        StopNavigation();
        if (failedJump)
        {
            BackOff();
            nextPlan = 0;
        }
        else Request(true);
    }

    bool Progress(float3 pos, RoutePoint next, ref float2 direction)
    {
        if (math.distance(pos, next.position) + .35f < math.distance(anchor, next.position))
        {
            failures = 0;
            ResetProgress();
        }
        float stalled = Time.time - lastProgress;
        if (stalled < settings.correctAfter) return true;
        if (stalled >= settings.retargetAfter)
        {
            DeferTarget();
            return false;
        }
        if (stalled >= settings.replanAfter && !triedReplan)
        {
            Recover(next, false);
            return false;
        }
        if (next.arrival != Passage.Walk) return true;
        if (next.id != decision.waypoint) return true;
        if (stalled >= settings.evadeAfter && motor.CanJump && decision.jumpDelay >= 0)
        {
            Launch(false, decision.jumpDelay);
            return true;
        }
        if (math.lengthsq(decision.evade) > 0) direction = decision.evade;
        return true;
    }
}
