using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatDriver
    {
        enum Crossing { None, Approach, Align, Forward, Reverse }
        Crossing crossing;
        Vector3 entry, exit, course;
        float crossingAt, waitingSince;
        int crossingRevision;
        bool escape;

        bool ContinueOnStrip(SurfaceNavigator nav, Vector3 ground, Vector3 forward)
        {
            if (!route.EscapeStrip(nav.field, ground, forward, out bool reverse)) return false;
            next = 0;
            BeginCrossing(nav);
            escape = true;
            crossing = reverse ? Crossing.Reverse : Crossing.Forward;
            return true;
        }

        void BeginCrossing(SurfaceNavigator nav)
        {
            escape = false;
            route.Passage(next + 1, out entry, out exit);
            course = Vector3.ProjectOnPlane(exit - entry, Vector3.up).normalized;
            crossingAt = Time.time;
            waitingSince = 0;
            crossingRevision = nav.Revision;
            crossing = Crossing.Approach;
            Stop();
        }

        // Turning room is available at the two ends only. Keep the current
        // route and heading until the entire tail has cleared the strip.
        void Cross(SurfaceNavigator nav)
        {
            var pos = transform.position;
            var forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            float speed = craft.Motor.Speed;
            int end = next + 1;
            if (crossing == Crossing.Approach || crossing == Crossing.Align)
            {
                if (Time.time - crossingAt > 10 || !route.Valid(nav, end))
                {
                    Replan();
                    return;
                }
                var toEntry = Vector3.ProjectOnPlane(entry - pos, Vector3.up);
                if (crossing == Crossing.Approach)
                {
                    if (toEntry.magnitude < .002f)
                    {
                        Stop();
                        if (speed < .03f) crossing = Crossing.Align;
                        return;
                    }
                    float turn = Vector3.SignedAngle(forward, toEntry, Vector3.up);
                    if (PivotBlocked(pos) || (Mathf.Abs(turn) <= 6 && TrafficAhead(pos, forward, 4.2f, out _)))
                    {
                        Stop();
                        return;
                    }
                    float approach = Mathf.Abs(turn) > 6 ? 0 : Mathf.Min(3, toEntry.magnitude * 4);
                    if (speed > approach + .35f) Stop();
                    else Navigate(turn, approach);
                    return;
                }

                if (PivotBlocked(pos)) { Stop(); return; }
                float angle = Vector3.SignedAngle(forward, course, Vector3.up);
                if (Mathf.Abs(angle) > .035f) { Navigate(angle, 0); return; }
                Stop();
                if (TrafficAhead(pos, course, Distance(entry, exit) + 3.5f, out _))
                {
                    MeetAtEntrance();
                    return;
                }
                if (!route.PassageClear(nav.field, end)) { Replan(); return; }
                crossingRevision = nav.Revision;
                crossing = Crossing.Forward;
                return;
            }

            // React to a new cut before the colliders catch up. If the road
            // ahead is gone, back out along the same line without a U-turn.
            if (crossingRevision != nav.Revision)
            {
                int previous = crossingRevision;
                crossingRevision = nav.Revision;
                if (nav.Changed(Vector3.Min(entry,exit) - Vector3.one * 4,
                    Vector3.Max(entry,exit) + Vector3.one * 4, previous))
                {
                    Vector3 ground = pos - Vector3.up * SkatMotor.Clearance;
                    if (!route.PassageClear(nav.field, end, ground, crossing == Crossing.Reverse))
                    {
                        Stop();
                        if (crossing == Crossing.Forward && route.PassageClear(nav.field, end, ground, true))
                            crossing = Crossing.Reverse;
                        else Replan();
                        return;
                    }
                }
            }

            bool reverse = crossing == Crossing.Reverse;
            var target = reverse ? entry : exit;
            var direction = reverse ? -course : course;
            float remaining = Vector3.Dot(target - pos, direction);
            if (remaining < .12f)
            {
                Stop();
                if (speed > .1f) return;
                progressAt = orderAt = Time.time;
                progressPoint = pos;
                triedRecovery = aligning = false;
                if (reverse || escape) Replan();
                else { next = end; crossing = Crossing.None; }
                return;
            }

            if (TrafficAhead(pos, direction, 3.8f + speed * .15f + speed * speed / 84f, out _))
            {
                Stop();
                if (waitingSince == 0) waitingSince = Time.time;
                if (Time.time - waitingSince > 3 && !reverse &&
                    route.PassageClear(nav.field, end, pos - Vector3.up * SkatMotor.Clearance, true))
                    crossing = Crossing.Reverse;
                if (Time.time - waitingSince > 10) Replan();
                return;
            }
            waitingSince = 0;
            var correction = Vector3.ProjectOnPlane(target - pos - direction * remaining, Vector3.up);
            float heading = Vector3.SignedAngle(forward, course * 4 + (reverse ? -correction : correction), Vector3.up);
            float desired = Mathf.Min(reverse ? 4 : 7, remaining * 3);
            if (speed > desired + .8f) Stop();
            else Navigate(heading, reverse ? -desired : desired);
        }

        // The aprons may be too far apart for the ordinary braking sensors.
        // Agree on priority here, before either vehicle enters a single lane.
        void MeetAtEntrance()
        {
            if (meeting != null) return;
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
