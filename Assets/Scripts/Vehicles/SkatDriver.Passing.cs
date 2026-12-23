using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatDriver
    {
        static readonly ProfilerMarker ScanOncomingMarker = new("Skat.Driver.ScanOncoming");
        static readonly ProfilerMarker PassingMarker = new("Skat.Driver.Passing");
        static readonly ProfilerMarker FindBayMarker = new("Skat.Driver.FindBay");

        Meeting meeting;
        SkatDriver lastPartner;
        int slot;
        float nextMeeting;

        bool CanPass => isActiveAndEnabled && Driving && craft.Driver.Seated && craft.Body.CanDrive &&
            !leaving && Time.time >= waitUntil && !craft.Companion.Approaching &&
            !craft.Operator.Boarding && !craft.Operator.Exiting && Pathfinder.Single && Pathfinder.Single.Ready;

        bool LookingAhead => meeting == null && crossing == Crossing.None && arrivedAt == 0 &&
            Time.time >= reverseUntil && route.Count > 0 && Order != SkatOrder.None;

        bool TryMeet(Vector3 pos, Vector3 forward, float speed)
        {
            if (!LookingAhead) return false;
            using var sample = ScanOncomingMarker.Auto();
            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var vehicle = SkatFleet.At(i);
                if (!vehicle || vehicle == craft) continue;
                var other = vehicle.Pilot;
                if (!other.LookingAhead || !other.CanPass || (lastPartner == other && Time.time < nextMeeting)) continue;
                var delta = vehicle.transform.position - pos;
                if (Mathf.Abs(delta.y) > 2 || delta.sqrMagnitude > 26 * 26) continue;
                delta.y = 0;
                float along = Vector3.Dot(delta, forward);
                var opposite = vehicle.transform.forward;
                if (along < 0 || Vector3.Dot(forward, opposite) > -.85f ||
                    Mathf.Abs(Vector3.Cross(forward, delta).y) > 3.4f ||
                    Mathf.Abs(Vector3.Cross(opposite, delta).y) > 3.4f) continue;

                // Both noses advance during reaction and braking. Leave room to pivot.
                float approaching = vehicle.Motor.Speed;
                float stop = 8 + .15f * (speed + approaching) + (speed * speed + approaching * approaching) / 84;
                if (along > stop || Physics.Linecast(pos + Vector3.up, vehicle.transform.position + Vector3.up,
                    1 << 9, QueryTriggerInteraction.Ignore)) continue;
                meeting = new Meeting(this, other);
                return true;
            }
            return false;
        }

        // One agreement covers both leaders and their approaching teammates.
        // Each vehicle still moves under its own motor and checks its own way out.
        sealed class Meeting
        {
            enum Phase { Brake, PullOver, Pass, Merge }
            Phase phase;
            List<SkatDriver> through, yielding;
            Vector3 axis;
            readonly float deadline;
            float lastMotion;

            public Meeting(SkatDriver a, SkatDriver b)
            {
                lastMotion = Time.time;
                through = Column(a.slot < b.slot ? a : b);
                yielding = Column(a.slot < b.slot ? b : a);
                deadline = Time.time + 16 + 4 * (through.Count + yielding.Count - 2);
            }

            List<SkatDriver> Column(SkatDriver head)
            {
                var line = new List<SkatDriver>(SkatFleet.MaxVehicles / 2);
                var axis = Vector3.ProjectOnPlane(head.transform.forward, Vector3.up).normalized;
                var tail = head;
                while (tail)
                {
                    line.Add(tail);
                    tail.meeting = this;
                    tail.meetingPoint = tail.transform.position;
                    tail.meetingHeading = tail.transform.forward;
                    tail.Stop();
                    var rear = tail.transform.position;
                    tail = null;
                    float nearest = 23;
                    for (int i = 0; i < SkatFleet.Count; i++)
                    {
                        var car = SkatFleet.At(i);
                        if (!car || car.Team != head.craft.Team) continue;
                        var pilot = car.Pilot;
                        if (!pilot.LookingAhead || !pilot.CanPass || Vector3.Dot(axis, car.transform.forward) < .94f)
                            continue;
                        var pos = car.transform.position;
                        var delta = rear - pos;
                        float gap = Vector3.Dot(axis, delta);
                        if (gap < 4 || gap >= nearest || Mathf.Abs(delta.y) > 2 ||
                            Mathf.Abs(Vector3.Cross(axis, delta).y) > 3.4f ||
                            Vector3.Dot(pilot.Destination - rear, axis) <= 0 ||
                            Physics.Linecast(pos + Vector3.up, rear + Vector3.up, 1 << 9, QueryTriggerInteraction.Ignore))
                            continue;
                        nearest = gap;
                        tail = pilot;
                    }
                }
                return line;
            }

            public void End(bool passed = false)
            {
                Release(through, yielding[0], false);
                Release(yielding, through[0], phase != Phase.Brake);

                void Release(List<SkatDriver> line, SkatDriver partner, bool moved)
                {
                    foreach (var pilot in line)
                    {
                        if (!pilot || pilot.meeting != this) continue;
                        pilot.meeting = null;
                        pilot.lastPartner = partner;
                        pilot.nextMeeting = Time.time + (passed ? 1 : 14);
                        if (moved && pilot.Driving) pilot.Replan();
                        // A goal may be immediately beyond the exit. Do not
                        // turn back into the other crew as it rejoins the road.
                        if (passed && pilot.arrivedAt > 0) pilot.arrivedAt = Time.time;
                    }
                }
            }

            static bool Stopped(List<SkatDriver> line)
            {
                foreach (var pilot in line)
                    if (pilot.craft.Motor.Speed > .15f) return false;
                return true;
            }

            static float Retreat(List<SkatDriver> line, SkatDriver other, SurfaceField field)
            {
                float cost = 0;
                for (int i = line.Count - 1; i >= 0; i--)
                {
                    var pilot = line[i];
                    pilot.resume = Vector3.ProjectOnPlane(pilot.transform.forward, Vector3.up).normalized;
                    if (!pilot.FindBay(field, other, out pilot.turnPoint, out pilot.bay))
                    {
                        if (i == line.Count - 1) return float.PositiveInfinity;
                        // A close follower may still be occupying the retreat lane.
                        // Prefer a clear alternative, otherwise let the tail pull off first.
                        pilot.manoeuvre = Move.WaitForRear;
                        cost += 20;
                        continue;
                    }
                    pilot.manoeuvre = Move.BackUp;
                    cost += Distance(pilot.turnPoint, pilot.transform.position);
                }
                return cost;
            }

            static bool Active(List<SkatDriver> line)
            {
                foreach (var member in line)
                    if (!member || !member.CanPass) return false;
                return true;
            }

            public bool Tick(SkatDriver pilot, SurfaceNavigator nav)
            {
                using var sample = PassingMarker.Auto();
                // A driver can arrive at a shared destination before clearing
                // the bay. The yielding column must not wait for a parked leader.
                if (Time.time >= deadline || Time.time - lastMotion > 3.25f ||
                    !Active(through) || !Active(yielding) || through[0].arrivedAt > 0 ||
                    !through[0].route.Valid(nav, through[0].next))
                {
                    End();
                    pilot.Stop();
                    return true;
                }
                if (Distance(pilot.transform.position, pilot.meetingPoint) > .6f ||
                    Vector3.Dot(pilot.transform.forward, pilot.meetingHeading) < .94f)
                {
                    pilot.meetingPoint = pilot.transform.position;
                    pilot.meetingHeading = pilot.transform.forward;
                    lastMotion = Time.time;
                }
                pilot.progressAt = Time.time;
                pilot.progressPoint = pilot.transform.position;
                pilot.blockedAt = 0;
                if (phase == Phase.Brake)
                {
                    pilot.Stop();
                    if (!Stopped(through) || !Stopped(yielding)) return true;
                    float cost = Retreat(yielding, through[0], nav.field);
                    float alternate = Retreat(through, yielding[0], nav.field);
                    if (float.IsInfinity(cost) && float.IsInfinity(alternate)) { End(); return true; }
                    if (alternate + 1 < cost) (through, yielding) = (yielding, through);
                    axis = Vector3.ProjectOnPlane(through[0].transform.forward, Vector3.up).normalized;
                    phase = Phase.PullOver;
                    return true;
                }

                int rank = through.IndexOf(pilot);
                if (rank >= 0)
                {
                    // Keep braking space behind the preceding hull instead of
                    // treating a teammate waiting at the entrance as a parked obstacle.
                    if (phase != Phase.PullOver && (rank == 0 || Vector3.Dot(
                        through[rank-1].transform.position - pilot.transform.position, axis) > 13)) return false;
                    pilot.Stop();
                    return true;
                }

                switch (pilot.manoeuvre)
                {
                    case Move.WaitForRear:
                        pilot.Stop();
                        if (yielding[yielding.IndexOf(pilot) + 1].manoeuvre != Move.Wait) break;
                        if (pilot.FindBay(nav.field, through[0], out pilot.turnPoint, out pilot.bay))
                            pilot.manoeuvre = Move.BackUp;
                        else End();
                        break;
                    case Move.BackUp:
                        if (!pilot.MoveTo(nav.field, pilot.turnPoint, true)) break;
                        // An explosion or pedestrian can take the bay during the retreat.
                        if (!pilot.BayClear(nav.field, pilot.turnPoint, pilot.bay, out _))
                        {
                            if (!pilot.FindBay(nav.field, through[0], out pilot.turnPoint, out pilot.bay)) End();
                            break;
                        }
                        pilot.manoeuvre = Move.PullOver;
                        break;
                    case Move.PullOver:
                        if (!pilot.MoveTo(nav.field, pilot.bay, false)) break;
                        pilot.manoeuvre = Move.Wait;
                        foreach (var member in yielding)
                            if (member.manoeuvre != Move.Wait) return true;
                        phase = Phase.Pass;
                        break;
                    case Move.Wait:
                        pilot.Stop();
                        // Let the last oncoming hull clear THIS pull-off before merging.
                        var rear = through[through.Count - 1].transform.position;
                        if (phase != Phase.PullOver && Vector3.Dot(rear - pilot.turnPoint, axis) > 6.6f)
                        {
                            phase = Phase.Merge;
                            pilot.manoeuvre = Move.Merge;
                        }
                        break;
                    case Move.Merge:
                        if (pilot.MoveTo(nav.field, pilot.turnPoint, true)) pilot.manoeuvre = Move.Align;
                        break;
                    case Move.Align:
                        // Turning under thrust can move the centre off the last usable column.
                        float angle = Vector3.SignedAngle(pilot.transform.forward, pilot.resume, Vector3.up);
                        if (Mathf.Abs(angle) < 2)
                        {
                            pilot.Stop();
                            pilot.manoeuvre = Move.Ready;
                            foreach (var member in yielding)
                                if (member.manoeuvre != Move.Ready) return true;
                            End(true);
                        }
                        else if (pilot.PivotBlocked(pilot.transform.position)) pilot.Stop();
                        else
                        {
                            pilot.Braking = false;
                            pilot.craft.Steer(new Vector2(Mathf.Clamp(angle / 22, -1, 1), 0));
                        }
                        break;
                }
                return true;
            }
        }

        enum Move { WaitForRear, BackUp, PullOver, Wait, Merge, Align, Ready }
        Move manoeuvre;
        Vector3 turnPoint, bay, resume, meetingPoint, meetingHeading;

        // Search the live floor back to the nearest widening. Use the same support
        // and overhead clearance as A*, independently of any earlier avoidance point.
        bool FindBay(SurfaceField field, SkatDriver other, out Vector3 turn, out Vector3 bay)
        {
            using var sample = FindBayMarker.Auto();
            var pos = transform.position - Vector3.up * SkatMotor.Clearance;
            var forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            var side = Vector3.Cross(Vector3.up, forward);
            turn = bay = default;
            var previous = pos;
            var oncoming = Vector3.ProjectOnPlane(other.transform.forward, Vector3.up).normalized;
            for (int back = 0; back <= 18; back++)
            {
                var p = pos - forward * back;
                if (back > 0) p = Vector3Int.RoundToInt(p);
                if (!SkatRoute.LaneClear(field, previous, p, out int y)) break;
                p.y = y;
                previous = p;
                if (back > 0 && TrafficAhead(transform.position, -forward, back + 3.5f, out _)) break;
                for (int sign = 1; sign >= -1; sign -= 2)
                {
                    var end = p + side * (sign * 6);
                    // The other driver's lane can be offset from ours. The parked
                    // hull lies across it, with the whole nose facing the shoulder.
                    if (Mathf.Abs(Vector3.Cross(oncoming, end - other.transform.position).y) < 5.5f ||
                        !BayClear(field, p, end, out int floor)) continue;
                    end.y = floor;
                    turn = p;
                    bay = end;
                    return true;
                }
            }
            return false;
        }

        bool BayClear(SurfaceField field, Vector3 start, Vector3 end, out int floor)
        {
            if (!SkatRoute.LaneClear(field, start, end, out floor)) return false;
            // Include the whole swept hull and room to turn at the mouth.
            end.y = floor;
            var side = Vector3.ProjectOnPlane(end - start, Vector3.up);
            int count = Physics.OverlapBoxNonAlloc((start + end) * .5f + Vector3.up * 1.35f,
                new Vector3(3.4f, 1.2f, 6.4f), traffic, Quaternion.LookRotation(side),
                ~(1 << 9), QueryTriggerInteraction.Ignore);
            return !Blocked(count, ref end);
        }

        bool MoveTo(SurfaceField field, Vector3 target, bool reverse)
        {
            var pos = transform.position;
            var ground = pos - Vector3.up * SkatMotor.Clearance;
            var delta = target - ground;
            delta.y = 0;
            float distance = delta.magnitude, speed = craft.Motor.Speed;
            if (distance <= .16f)
            {
                Stop();
                return speed < .15f;
            }
            var forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            var direction = reverse ? -forward : forward;
            float angle = Vector3.SignedAngle(direction, delta, Vector3.up);
            if (!SkatRoute.LaneClear(field, ground, target, out int y) || Mathf.Abs(y - target.y) > 1 ||
                (Mathf.Abs(angle) > 5 && PivotBlocked(pos)) ||
                TrafficAhead(pos, direction, 3.6f + speed * .15f + speed * speed / 84f, out _))
            {
                Stop();
                return false;
            }
            float desired = Mathf.Min(5, distance * 3);
            if (Mathf.Abs(angle) > 6) desired = 0;
            if (speed > desired + .8f) Stop();
            else
            {
                Braking = false;
                craft.Steer(new Vector2(Mathf.Clamp(angle / 22, -1, 1), desired / (reverse ? -9 : SkatMotor.TopSpeed)));
            }
            return false;
        }
    }
}
