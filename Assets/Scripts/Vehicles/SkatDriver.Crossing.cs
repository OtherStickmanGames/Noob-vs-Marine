using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatDriver
    {
        static readonly ProfilerMarker CrossingMarker = new("Skat.Driver.Crossing");
        static readonly ProfilerMarker PrepareCrossingMarker = new("Skat.Driver.PrepareCrossing");
        static readonly ProfilerMarker RecoverCrossingMarker = new("Skat.Driver.RecoverCrossing");

        enum Crossing { None, Approach, Align, Forward, Reverse }
        Crossing crossing;
        Vector3 entry, exit, course;
        float crossingIdle, bestRemaining, stalledFor;
        Vector3 crossingAnchor;
        Vector3 shoulderOffset;
        int shoulderStep;
        internal bool PreparingTurn => crossing == Crossing.Approach || crossing == Crossing.Align;
        int crossingRevision, failedCrossings;
        bool escape, backing, retreatingFromStall;
        Vector3 stalledObstacle;

        void ResetCrossingRecovery()
        {
            failedCrossings = 0;
            crossingIdle = 0;
            retreatingFromStall = false;
        }

        void SetCrossing(Crossing phase)
        {
            crossing = phase;
            shoulderStep = -1;
            shoulderOffset = Vector3.zero;
            stalledFor = 0;
            bestRemaining = float.PositiveInfinity;
        }

        // Count only time actually spent trying to drive. A passenger stop,
        // boarding or turret clearance suspends Cross, as does a pause.
        // Count only the best forward progress. Rocking against the same ledge
        // cannot reset the clock. Allow slower convergence near a tight pivot.
        bool Stalled(float remaining)
        {
            if (remaining < bestRemaining - Mathf.Min(.2f, bestRemaining * .5f))
            {
                bestRemaining = remaining;
                stalledFor = 0;
            }
            stalledFor += Time.deltaTime;
            return stalledFor >= 2f;
        }

        void RetryFromApron()
        {
            retreatingFromStall = false;
            // Reversing can cover enough ground to reset the ordinary idle
            // timer repeatedly. Only arrival at a real task clears our limit.
            if (failedCrossings >= 3) BlockAndLeave();
            else Avoid(stalledObstacle);
        }

        void StartReverse()
        {
            Stop();
            backing = true;
            SetCrossing(Crossing.Reverse);
        }

        void RecoverCrossing(SurfaceNavigator nav, Vector3 pos)
        {
            using var sample = RecoverCrossingMarker.Auto();
            Stop();
            // Do not turn around in an unsupported corridor or oscillate
            // between two impassable ends. Preserve the checked pivot chain.
            if (backing) { BlockAndLeave(); return; }
            var obstruction = pos + course * 3f;
            if (failedCrossings > 0 && Distance(stalledObstacle, obstruction) < 4f)
                failedCrossings = 3;
            else failedCrossings++;
            stalledObstacle = obstruction;
            retreatingFromStall = true;
            if (crossing == Crossing.Forward)
            {
                var ground = pos - Vector3.up * SkatMotor.Clearance;
                if (route.PassageClear(nav.field, next + 1, ground, true)) StartReverse();
                else BlockAndLeave();
            }
            else if (!route.IsPivot(next)) RetryFromApron();
            else if (!BackOut(nav)) BlockAndLeave();
        }

        bool ContinueOnStrip(SurfaceNavigator nav, Vector3 ground, Vector3 forward)
        {
            if (!route.EscapeStrip(nav.field, ground, forward, out bool reverse)) return false;
            next = 0;
            BeginCrossing(nav);
            escape = true;
            // EscapeStrip normally favours the nose. If that is the blocked
            // direction, use the verified rear landing on the first attempt.
            if (!reverse && Distance(ground, entry) > .12f &&
                ((Time.time < avoidUntil && Vector3.Dot(avoid - ground, course) > 0) ||
                 TrafficAhead(transform.position, course, 4.2f, out _)) &&
                !TrafficAhead(transform.position, -course, 4.2f, out _) &&
                route.PassageClear(nav.field, 1, ground, true)) reverse = true;
            backing = reverse;
            SetCrossing(reverse ? Crossing.Reverse : Crossing.Forward);
            return true;
        }

        void BeginCrossing(SurfaceNavigator nav)
        {
            if (crossing == Crossing.None) retreatingFromStall = false;
            escape = backing = false;
            route.Passage(next + 1, out entry, out exit);
            course = Vector3.ProjectOnPlane(exit - entry, Vector3.up).normalized;
            crossingRevision = nav.Revision;
            SetCrossing(Crossing.Approach);
            Stop();
        }

        // Adjacent narrow links share a swept, validated pivot. Keep the
        // entire sequence until a wide landing is reached, even in reverse.
        bool BackOut(SurfaceNavigator nav)
        {
            if (backing || !route.IsPivot(next) ||
                !route.PassageClear(nav.field, next, null, true)) return false;
            next--;
            BeginCrossing(nav);
            backing = true;
            SetCrossing(Crossing.Align);
            return true;
        }

        void Cross(SurfaceNavigator nav)
        {
            using var sample = CrossingMarker.Auto();
            var pos = transform.position;
            var forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            float speed = craft.Motor.Speed;
            int end = next + 1;
            if (Distance(pos, progressPoint) > 2f)
            {
                progressAt = Time.time;
                progressPoint = pos;
                triedRecovery = false;
            }
            // Waiting for traffic counts too. A new plan, switching direction
            // or toggling a sensor cannot buy another full wait at this spot.
            if (crossingIdle == 0 || Distance(pos, crossingAnchor) > .6f)
            {
                crossingAnchor = pos;
                crossingIdle = 0;
            }
            crossingIdle += Time.deltaTime;
            if (crossingIdle >= 5.75f && !retreatingFromStall)
            {
                RecoverCrossing(nav, pos);
                return;
            }
            if (PreparingTurn)
            {
                using var prepareSample = PrepareCrossingMarker.Auto();
                if (!backing && !route.Valid(nav, end))
                {
                    if (!BackOut(nav)) Replan();
                    return;
                }
                var toEntry = Vector3.ProjectOnPlane(entry - pos, Vector3.up);
                if (crossing == Crossing.Approach)
                {
                    if (toEntry.magnitude < .01f)
                    {
                        Stop();
                        if (speed < .03f) SetCrossing(Crossing.Align);
                        else if (Stalled(0)) RecoverCrossing(nav, pos);
                        return;
                    }
                    float turn = Vector3.SignedAngle(forward, toEntry, Vector3.up);
                    // Turning in place before entry is progress too.
                    if (Stalled(toEntry.magnitude + Mathf.Abs(turn) / 45f))
                    {
                        RecoverCrossing(nav, pos);
                        return;
                    }
                    if (Mathf.Abs(turn) > 6 ? TurnBlocked(pos, forward, turn) :
                        TrafficAhead(pos, forward, 4.2f, out _))
                    {
                        Stop();
                        return;
                    }
                    float approach = Mathf.Abs(turn) > 6 ? 0 : Mathf.Min(3, toEntry.magnitude * 4);
                    if (speed > approach + .35f) Stop();
                    else Navigate(turn, approach);
                    return;
                }

                float angle = Vector3.SignedAngle(forward, course, Vector3.up);
                if (Mathf.Abs(angle) > .035f)
                {
                    if (Stalled(Mathf.Abs(angle) / 45f)) RecoverCrossing(nav, pos);
                    else if (TurnBlocked(pos, forward, angle)) Stop();
                    else Navigate(angle, 0);
                    return;
                }
                Stop();
                // Reserve the full single lane against other hulls. Pedestrians
                // farther away are handled by the moving braking envelope.
                var axis = backing ? -course : course;
                if (TrafficAhead(pos, axis, 4.2f, out _) ||
                    TrafficAhead(pos, axis, Distance(entry, exit) + 3.5f, out _, hullsOnly: true))
                {
                    if (!backing && !route.IsPassage(next)) MeetAtEntrance();
                    if (crossing == Crossing.Align && Stalled(0)) RecoverCrossing(nav, pos);
                    return;
                }
                if (!route.PassageClear(nav.field, end, null, backing))
                {
                    if (retreatingFromStall) BlockAndLeave();
                    else if (!BackOut(nav)) Replan();
                    return;
                }
                crossingRevision = nav.Revision;
                SetCrossing(backing ? Crossing.Reverse : Crossing.Forward);
                return;
            }

            // React to a new cut before the colliders catch up. If the road
            // ahead is gone, back out along the same line without a U-turn.
            if (crossingRevision != nav.Revision)
            {
                int previous = crossingRevision;
                crossingRevision = nav.Revision;
                shoulderStep = -1;
                if (nav.Changed(Vector3.Min(entry,exit) - Vector3.one * 4,
                    Vector3.Max(entry,exit) + Vector3.one * 4, previous))
                {
                    Vector3 ground = pos - Vector3.up * SkatMotor.Clearance;
                    if (!route.PassageClear(nav.field, end, ground, crossing == Crossing.Reverse))
                    {
                        Stop();
                        if (crossing == Crossing.Forward && route.PassageClear(nav.field, end, ground, true))
                            StartReverse();
                        else if (retreatingFromStall) BlockAndLeave();
                        else Replan();
                        return;
                    }
                }
            }

            bool reverse = crossing == Crossing.Reverse;
            var target = reverse ? entry : exit;
            var direction = reverse ? -course : course;
            float remaining = Vector3.Dot(target - pos, direction);
            bool pivot = route.IsPivot(reverse ? next : end);
            if (remaining < (pivot ? .008f : .12f))
            {
                Stop();
                if (speed > .04f)
                {
                    if (Stalled(0)) RecoverCrossing(nav, pos);
                    return;
                }
                if (pivot)
                {
                    if (!route.PassageClear(nav.field, end, target, reverse))
                    {
                        if (retreatingFromStall) BlockAndLeave();
                        else Replan();
                        return;
                    }
                    next += reverse ? -1 : 1;
                    BeginCrossing(nav);
                    backing = reverse;
                    SetCrossing(Crossing.Align);
                    return;
                }
                progressAt = orderAt = Time.time;
                progressPoint = pos;
                triedRecovery = aligning = false;
                if (retreatingFromStall) RetryFromApron();
                else if (reverse || escape) Replan();
                else { next = end; crossing = Crossing.None; }
                return;
            }

            if (Stalled(remaining))
            {
                RecoverCrossing(nav, pos);
                return;
            }
            if (TrafficAhead(pos, direction, 3.8f + speed * .15f + speed * speed / 84f, out _))
            {
                Stop();
                return;
            }
            var correction = Vector3.ProjectOnPlane(target - pos - direction * remaining, Vector3.up);
            if (!reverse)
            {
                // Sample once per half-block. Ease back onto the tested pivot
                // centre before rotating or joining the next section.
                int step = Mathf.Max(0, Mathf.RoundToInt(Vector3.Dot(pos - entry, course) * 2));
                if (step != shoulderStep)
                {
                    shoulderStep = step;
                    shoulderOffset = route.ShoulderOffset(nav.field, end, step, pos.y - SkatMotor.Clearance);
                }
                correction += shoulderOffset * Mathf.Clamp01((remaining - 2) * .5f);
            }
            float heading = Vector3.SignedAngle(forward, course * 4 + (reverse ? -correction : correction), Vector3.up);
            // At walking speed the front probe can hit the riser before
            // the hull lifts. Keep a run-up on a clear, ascending straight.
            bool climb = !reverse && exit.y > entry.y && remaining > 6 && Mathf.Abs(heading) < 2;
            float desired = Mathf.Min(reverse ? 4 : climb ? Cruise : 7, remaining * 3);
            if (pivot && remaining < 1.5f) desired = Mathf.Min(desired, remaining * 2.4f);
            if (speed > desired + .8f) Stop();
            else Navigate(heading, reverse ? -desired : desired);
        }

        // The aprons may be too far apart for the ordinary braking sensors.
        // Agree on priority here, before either vehicle enters a single lane.
        void MeetAtEntrance()
        {
            if (meeting != null) return;
            using var sample = ScanOncomingMarker.Auto();
            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var vehicle = SkatFleet.At(i);
                if (!vehicle || vehicle == craft) continue;
                var other = vehicle.Pilot;
                if (other.crossing != Crossing.Align || other.meeting != null || !other.CanPass ||
                    (other == lastPartner && Time.time < nextMeeting) ||
                    Vector3.Dot(course, other.course) > -.95f ||
                    (entry - other.exit).sqrMagnitude > 16 || (exit - other.entry).sqrMagnitude > 16 ||
                    Vector3.Dot(other.transform.forward, other.course) < .995f) continue;
                crossing = other.crossing = Crossing.None;
                meeting = new Meeting(this, other);
                return;
            }
        }

        void Navigate(float angle, float speed)
        {
            Braking = false;
            craft.Steer(new Vector2(Mathf.Clamp(angle / 20, -1, 1), speed / (speed < 0 ? 9 : SkatMotor.TopSpeed)));
        }
    }
}
