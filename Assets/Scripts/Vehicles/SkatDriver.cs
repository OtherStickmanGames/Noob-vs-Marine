using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // After pedestrian decisions, before the companion and SkatCraft consume input.
    [DefaultExecutionOrder(-6)]
    public sealed partial class SkatDriver : MonoBehaviour
    {
        const float PlayerGrace = 12f;
        const float Cruise = 14f;
        const float Arrival = 2.1f;
        static readonly ProfilerMarker UpdateMarker = new("Skat.Driver.Update");
        static readonly ProfilerMarker DriveMarker = new("Skat.Driver.Drive");
        static readonly ProfilerMarker PlanRouteMarker = new("Skat.Driver.PlanRoute");
        static readonly ProfilerMarker RecoveryMarker = new("Skat.Driver.Recovery");
        static readonly ProfilerMarker ReverseMarker = new("Skat.Driver.Reverse");
        static readonly ProfilerMarker TrafficMarker = new("Skat.Driver.TrafficAhead");
        static readonly ProfilerMarker TurnClearanceMarker = new("Skat.Driver.TurnClearance");

        readonly SkatRoute route = new SkatRoute();
        readonly Collider[] traffic = new Collider[32];
        SkatCraft craft;
        SkatRecruit recruit;
        SkatOrders orders;
        Character driver;
        Vector3 progressPoint, avoid;
        int next, failures;
        bool started, departing, leaving;
        bool recovering, triedRecovery, aligning;
        float launchUntil;
        Vector3 tunnelMouth;
        float availableAt, firstPickAt, waitUntil, arrivedAt, checkAt, progressAt, blockedAt, exitAt, avoidUntil;
        float reverseUntil, nextReverse, orderAt;

        public Vector3 Destination { get; private set; }
        public Vector3 Home { get; private set; }
        public Vector3 InfantrySpawn { get; private set; }
        public bool Remote { get; private set; }
        internal Vector3 DepotGuide(Vector3 from)
        {
            if (tunnelMouth != Vector3.zero && Mathf.Abs(from.z - tunnelMouth.z) > 7f &&
                Mathf.Abs(from.x - InfantrySpawn.x) < 26f)
                return tunnelMouth;
            return Home;
        }
        public SkatOrder Order => orders?.Current ?? SkatOrder.None;
        public int OrdersIssued => orders?.Issued ?? 0;
        public int PlanCount { get; private set; }
        public int PointCount => route.Count;
        public Vector3 Point(int index) => route[index];
        public Vector3 NextPoint => route.Count > 0 ? route[next] : transform.position;
        internal bool Recruiting => recruit != null && recruit.Candidate;
        internal bool Driving => driver && craft.Driver.Occupant == driver;
        internal bool Braking { get; private set; }

        internal void Initialize(SkatCraft vehicle)
        {
            craft = vehicle;
            recruit = new SkatRecruit(craft);
        }

        internal void SetHome(SkatArena arena, Vector3 home)
        {
            slot = arena.Slot * 2 + (craft.Team == Character.Team.One ? 0 : 1);
            recruit.Cancel();
            ResetDispatch();
            Home = home;
            Remote = arena.Remote;
            InfantrySpawn = arena.Spawn;
            tunnelMouth = Remote && arena.Style == Legacy.Voxel.MapTerrainStyle.NoVariantsGorge
                ? new Vector3(Home.x < InfantrySpawn.x ? 228 : 272, InfantrySpawn.y,
                    InfantrySpawn.z < Legacy.Voxel.NoVariantsGorgeTerrain.ArenaCenterZ ? 97 : 421)
                : Vector3.zero;
            orders = new SkatOrders(craft, arena);
            Destination = orders.Goal;
        }

        static float Distance(Vector3 a, Vector3 b)
        {
            var d = a - b;
            return Mathf.Sqrt(d.x * d.x + d.z * d.z);
        }

        internal bool CanYield(Character actor) => Driving && !leaving && actor && driver.team == actor.team &&
            !VehicleSeat.For(actor) && (actor.transform.position - transform.position).sqrMagnitude <= 36f &&
            !Physics.Linecast(actor.transform.position + Vector3.up, transform.position + Vector3.up,
                1 << 9, QueryTriggerInteraction.Ignore);

        internal void YieldSeat()
        {
            leaving = true;
            availableAt = Time.time + PlayerGrace;
        }

        internal void RequestStop() => waitUntil = Time.time + 5f;

        void Update()
        {
            using var sample = UpdateMarker.Auto();
            var game = GameManager.Single;
            if (!craft || !craft.isActiveAndEnabled || !game || game.GameComplete || orders == null)
            {
                meeting?.End();
                recruit?.Cancel();
                if (Driving) Stop();
                return;
            }
            if (SkatCraft.InputBlocked) return;
            var actor = game.player ? game.player.Character : null;
            if (!started)
            {
                if (!actor) return;
                started = true;
                if (actor.team == craft.Team) firstPickAt = Time.time + (Remote ? 17f : PlayerGrace);
            }

            if (!Driving)
            {
                if (!ReferenceEquals(driver, null)) ResetTrip();
                if (craft.Stuck || !Pathfinder.Single || !Pathfinder.Single.Ready || Time.time < availableAt ||
                    (actor && !actor.IsAnig && !VehicleSeat.For(actor) && actor.team == craft.Team &&
                        Distance(actor.transform.position, transform.position) < 7f))
                {
                    recruit.Cancel();
                    return;
                }
                if (!CanDispatch(Pathfinder.Single.Navigator))
                {
                    recruit.Cancel();
                    return;
                }
                // Only claim a seat that this recruiter actually booked. A player
                // or another script may have taken the wheel in the same frame.
                var previous = craft.Driver.Occupant;
                recruit.Tick(Time.time < firstPickAt);
                if (previous || !craft.Driver.Occupant) return;
                driver = craft.Driver.Occupant;
                Stop();
            }
            if (meeting != null && !CanPass) meeting.End();
            if (craft.Driver.Exiting) { Stop(); return; }
            if (!craft.Body.CanDrive || leaving)
            {
                Leave();
                return;
            }
            if (!craft.Driver.Seated || !Pathfinder.Single || !Pathfinder.Single.Ready)
            {
                Stop();
                return;
            }

            if (!departing)
            {
                departing = true;
                Launch(Pathfinder.Single.Navigator);
                craft.Companion.Call();
                progressPoint = transform.position;
                progressAt = Time.time;
            }
            if (Time.time < waitUntil || craft.Companion.Approaching ||
                craft.Operator.Boarding || craft.Operator.Exiting)
            {
                Stop();
                progressAt = Time.time;
                return;
            }
            if (HandleFragments(Pathfinder.Single.Navigator)) return;
            if (meeting != null && meeting.Tick(this, Pathfinder.Single.Navigator)) return;
            if (crossing != Crossing.None)
            {
                Cross(Pathfinder.Single.Navigator);
                return;
            }
            if (Distance(transform.position, progressPoint) > 2f)
            {
                progressPoint = transform.position;
                progressAt = Time.time;
                triedRecovery = false;
                launchUntil = 0;
            }
            float idle = Time.time - progressAt;
            bool noPath = route.Count == 0 && !route.Searching && (failures >= 2 || Order == SkatOrder.None);
            if (meeting == null && arrivedAt == 0 && (recovering || idle > (noPath ? 2.5f : 5f)) &&
                Recover(Pathfinder.Single.Navigator, idle)) return;
            if (meeting == null && !route.Searching && Time.time >= launchUntil &&
                orders.Choose(arrivedAt > 0 && Time.time - arrivedAt >= 3.5f, arrivedAt == 0 && idle > 7))
            {
                orderAt = Time.time;
                if (arrivedAt > 0) { progressAt = Time.time; triedRecovery = false; }
                // A new order does not remove a stationary hull in front of us.
                if (arrivedAt > 0) avoidUntil = 0;
                arrivedAt = blockedAt = reverseUntil = 0;
                failures = 0;
                Destination = orders.Goal;
                Replan();
            }
            if (arrivedAt > 0 || Order == SkatOrder.None)
            {
                Stop();
                // If every order and the recovery search failed, there is no
                // pending path to wait for. Let dispatch retry after a change.
                bool outOfOptions = triedRecovery && failures >= 3 && !route.Searching && Time.time >= avoidUntil;
                if (arrivedAt == 0 && (idle > 12f || outOfOptions) && Time.time >= launchUntil) BlockAndLeave();
                return;
            }
            Drive(Pathfinder.Single.Navigator);
        }

        // One bounded search for any usable stop before leaving a healthy
        // vehicle. Only real movement rearms it, never another failed plan.
        bool Recover(SurfaceNavigator nav, float idle)
        {
            using var sample = RecoveryMarker.Auto();
            if (!recovering)
            {
                if (triedRecovery || (route.Searching && idle < 8)) return false;
                if (Time.time < avoidUntil && route.Count != 0 && idle < 6) return false;
                Stop();
                if (craft.Motor.Speed > .8f) return idle < 12;
                triedRecovery = recovering = true;
                route.ClearSmall = CanClearFragments;
                route.StartForward = transform.forward;
                route.BeginRecovery(nav, transform.position, orders, Time.time < avoidUntil ? avoid : Vector3.zero);
            }
            Stop();
            route.Advance(nav);
            if (route.Searching && idle < 12) return true;
            recovering = false;
            if (route.Count == 0)
            {
                // A normal destination and the search over all alternatives
                // both failed from this position. Recheck changes off-seat.
                if (route.Exhausted && (failures >= 2 || Order == SkatOrder.None))
                {
                    BlockAndLeave();
                    return true;
                }
                Replan();
                return false;
            }
            Destination = route[route.Count - 1];
            orders.AcceptRecovery(route.ReachedZone, Destination);
            aligning = false;
            next = route.IsPassage(1) ? 0 : 1;
            PlanCount++;
            failures = 0;
            blockedAt = reverseUntil = 0;
            orderAt = Time.time;
            launchUntil = Time.time + 3;
            return true;
        }

        void Drive(SurfaceNavigator nav)
        {
            using var sample = DriveMarker.Auto();
            var pos = transform.position;
            var ground = pos - Vector3.up * SkatMotor.Clearance;
            float speed = craft.Motor.Speed;
            if (Time.time - progressAt > 12f && Time.time >= launchUntil) { BlockAndLeave(); return; }

            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            if (Time.time < reverseUntil)
            {
                using var reverseSample = ReverseMarker.Auto();
                // A short reverse only needs room for the stern and the
                // current stopping distance. Check again before every input.
                float rear = 3.8f + speed * .15f + speed * speed / 84f;
                if (route.Clear(nav.field, ground, ground - forward * 2f) &&
                    !TrafficAhead(pos, -forward, rear, out _))
                {
                    Braking = false;
                    // In a short gap, full reverse reaches its braking limit
                    // before the nose has cleared the obstacle. Creep instead.
                    float throttle = TrafficAhead(pos, -forward, 5.5f, out _) ? .14f : .35f;
                    craft.Steer(new Vector2(0, -throttle));
                    return;
                }
                reverseUntil = 0;
                Stop();
                return;
            }
            if (route.Count > 0 && !route.Valid(nav, next))
            {
                if (ContinueOnStrip(nav, ground, forward)) return;
                Replan();
            }
            if (route.Count == 0)
            {
                Stop();
                if (Time.time < checkAt || speed > .8f) return;
                using var planSample = PlanRouteMarker.Auto();
                if (!route.Searching)
                {
                    route.ClearSmall = CanClearFragments;
                    if (ContinueOnStrip(nav, ground, forward)) return;
                    Destination = orders.Approach(failures);
                    route.StartForward = transform.forward;
                    route.Begin(nav, pos, Destination, Time.time < avoidUntil ? avoid : Vector3.zero);
                }
                route.Advance(nav);
                if (route.Searching) return;
                if (route.Count == 0)
                {
                    if (++failures >= 3) orders.Reject();
                    checkAt = Time.time + .45f;
                    return;
                }
                next = route.IsPassage(1) ? 0 : Mathf.Min(1, route.Count - 1);
                PlanCount++;
                orderAt = Time.time;
            }

            if (next == 0 && route.AlignedStart)
            {
                BeginCrossing(nav);
                SetCrossing(Crossing.Align);
                return;
            }
            int last = route.Count - 1;
            while (next < last && !route.IsPassage(next + 1) &&
                Distance(pos, route[next]) < (route.TightTurn(next) ? .25f : 2.3f) &&
                route.Clear(nav.field, ground, route[next + 1], following: true))
            {
                aligning |= route.TightTurn(next);
                next++;
            }
            float remaining = Distance(pos, route[last]);
            if (remaining < Arrival)
            {
                Stop();
                if (speed < .5f)
                {
                    arrivedAt = Time.time;
                    ResetCrossingRecovery();
                }
                return;
            }

            // Cut a corner only if the whole turning envelope fits. Recheck the
            // immediate segment from the actual (possibly displaced) rigidbody.
            int aim = next;
            if (!route.Clear(nav.field, ground, route[next], following: true))
            {
                Replan();
                return;
            }
            while (aim < last && !route.IsPassage(aim + 1) && !route.TightTurn(aim) &&
                Distance(pos, route[aim + 1]) <= 9f &&
                route.Clear(nav.field, ground, route[aim + 1])) aim++;
            next = aim;
            if (route.IsPassage(next + 1) && Distance(pos, route[next]) < 3)
            {
                BeginCrossing(nav);
                return;
            }

            Vector3 direction = route[aim] - pos;
            direction.y = 0;
            float angle = Vector3.SignedAngle(forward, direction, Vector3.up);
            if (Mathf.Abs(angle) < 3) aligning = false;
            if (Mathf.Abs(angle) < 25 && TryMeet(pos, forward, speed)) return;
            // Parking decelerates at 42 blocks/s². Include the nose, input lag
            // and one physics step in the look-ahead.
            float horizon = 4.6f + speed * .15f + speed * speed / 84f;
            if (TrafficAhead(pos, forward, horizon, out Vector3 obstacle))
            {
                // A safe turn away from an obstacle need not wait for a new
                // plan. Check the sweep again each frame before steering.
                if (speed < .3f && Mathf.Abs(angle) > 12f && !TurnBlocked(pos, forward, angle))
                {
                    blockedAt = 0;
                    Braking = false;
                    craft.Steer(new Vector2(Mathf.Clamp(angle / 30f, -1, 1), 0));
                    return;
                }
                Stop();
                if (blockedAt == 0) blockedAt = Time.time;
                if (Time.time - blockedAt > 1.8f)
                {
                    if (speed < .3f && Time.time >= nextReverse &&
                        (PivotBlocked(pos) || Time.time < avoidUntil))
                    {
                        reverseUntil = Time.time + .8f;
                        nextReverse = Time.time + 5;
                    }
                    Avoid(obstacle);
                }
                return;
            }
            blockedAt = 0;
            if (Time.time - Mathf.Max(progressAt, orderAt) > 4f && Time.time >= avoidUntil)
            {
                Avoid(pos + forward * 5);
                return;
            }
            if (speed > 2f && !route.Clear(nav.field, ground, ground + forward * (horizon - 3f), following: true))
            {
                Stop();
                return;
            }

            float turn = Mathf.Clamp(angle / 30f, -1, 1);
            float desired = Mathf.Min(Cruise, Mathf.Sqrt(Mathf.Max(0, remaining - 1) * 15f));
            // When a corner cannot be cut, slow down before the turn so the
            // hull reaches the clear part of the junction before pivoting.
            if (route.IsPassage(aim + 1))
            {
                desired = Mathf.Min(desired, Distance(pos, route[aim]) * 1.4f);
                if (speed > desired + .8f) { Stop(); return; }
            }
            else if (aligning || route.TightTurn(aim))
            {
                desired = Mathf.Min(desired, Mathf.Clamp(Distance(pos, route[aim]) * 2.5f, .7f, 6));
                if (aligning || Mathf.Abs(angle) > 6f) desired = 0;
                if (speed > desired + .8f) { Stop(); return; }
            }
            else if (aim < last && Distance(pos, route[aim]) < 5f)
            {
                desired = Mathf.Min(desired, Mathf.Max(1f, Distance(pos, route[aim]) * 1.8f));
                if (Mathf.Abs(angle) > 30f) desired = 0;
            }
            desired *= Mathf.Clamp01(1f - Mathf.Abs(angle) / 55f);
            if (Time.time < avoidUntil && Mathf.Abs(angle) > 25f) desired = 0;
            if (speed > desired + 3f) { Stop(); return; }
            Braking = false;
            craft.Steer(new Vector2(turn, desired / SkatMotor.TopSpeed));
        }

        bool TrafficAhead(Vector3 pos, Vector3 forward, float through, out Vector3 obstacle, bool hullsOnly = false)
        {
            using var sample = TrafficMarker.Auto();
            var centre = pos + Vector3.up * .8f + forward * ((through + 2f) * .5f);
            int count = Physics.OverlapBoxNonAlloc(centre, new Vector3(1.75f, 1.12f, (through - 2f) * .5f),
                traffic, Quaternion.LookRotation(forward), hullsOnly ? 1 << 2 : ~(1 << 9), QueryTriggerInteraction.Ignore);
            obstacle = pos + forward * through;
            return Blocked(count, ref obstacle);
        }

        // At full yaw, braking takes about seven degrees plus a physics
        // step. Enclose the next 14 degrees around their midpoint, including
        // the outer corners. A bystander behind a straight approach need not
        // clear the entire circumscribed circle.
        bool TurnBlocked(Vector3 pos, Vector3 forward, float angle)
        {
            using var sample = TurnClearanceMarker.Auto();
            float half = Mathf.Clamp(angle * .5f, -7f, 7f);
            float sweep = Mathf.Abs(half) * Mathf.Deg2Rad;
            var mid = Quaternion.AngleAxis(half, Vector3.up) * Quaternion.LookRotation(forward);
            var center = pos + Vector3.up * .8f;
            var extent = new Vector3(1.54f + 3 * sweep, 1.12f, 3.04f + 1.5f * sweep);
            int count = Physics.OverlapBoxNonAlloc(center, extent, traffic, mid, ~(1 << 9), QueryTriggerInteraction.Ignore);
            if (!Blocked(count, ref center)) return false;
            // The enclosing box has corners outside the full turning circle.
            // A parked car just beyond that circle cannot prevent this turn.
            count = Physics.OverlapCapsuleNonAlloc(pos - Vector3.up * .32f, pos + Vector3.up * 1.92f,
                3.4f, traffic, ~(1 << 9), QueryTriggerInteraction.Ignore);
            return Blocked(count, ref pos);
        }

        bool PivotBlocked(Vector3 pos)
        {
            using var sample = TurnClearanceMarker.Auto();
            int count = Physics.OverlapSphereNonAlloc(pos + Vector3.up * .8f, 3.4f,
                traffic, ~(1 << 9), QueryTriggerInteraction.Ignore);
            return Blocked(count, ref pos);
        }

        bool Blocked(int count, ref Vector3 obstacle)
        {
            for (int i = 0; i < count; i++)
            {
                var t = traffic[i].transform;
                if (t.IsChildOf(transform) || craft.IsCrewCollider(t)) continue;
                if (t.gameObject.layer != 2 && !t.GetComponentInParent<Character>()) continue;
                // A hull has nine moving colliders but is one obstacle.
                var other = t.GetComponentInParent<SkatCraft>();
                obstacle = other ? other.transform.position : traffic[i].bounds.center;
                return true;
            }
            return count == traffic.Length;
        }

        void Avoid(Vector3 obstacle)
        {
            avoid = obstacle;
            avoidUntil = Time.time + 5;
            blockedAt = 0;
            Replan();
        }

        void Replan()
        {
            Stop();
            crossing = Crossing.None;
            aligning = false;
            route.Reset();
            next = 0;
            checkAt = Time.time + .2f;
        }

        void Stop()
        {
            Braking = true;
            craft.Steer(Vector2.zero);
        }

        void Leave()
        {
            Stop();
            leaving = true;
            if (craft.Motor.Speed > .5f) return;
            if (craft.Driver.TryExit()) return;
            if (exitAt == 0) exitAt = Time.time;
            else if (Time.time - exitAt > 4f) craft.Driver.Release();
        }

        void ResetTrip()
        {
            ResetCrossingRecovery();
            dispatch = Dispatch.Idle;
            ResetFragments();
            crossing = Crossing.None;
            meeting?.End();
            lastPartner = null;
            nextMeeting = 0;
            recovering = triedRecovery = aligning = false;
            launchUntil = 0;
            route.Reset();
            orders.Reset();
            driver = null;
            departing = leaving = Braking = false;
            waitUntil = arrivedAt = checkAt = blockedAt = exitAt = avoidUntil = 0;
            reverseUntil = nextReverse = 0;
            failures = next = 0;
            availableAt = Mathf.Max(availableAt, Time.time + 8f);
        }

        void OnDisable()
        {
            dispatch = Dispatch.Idle;
            ResetFragments();
            route.Dispose();
            meeting?.End();
            recruit?.Cancel();
            if (Driving) Stop();
        }
    }
}
