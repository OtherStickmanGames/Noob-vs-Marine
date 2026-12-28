using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // A distant parking pad is a pedestrian destination, not an enemy target.
    // Use the infantry search on a bounded window so this trip never takes over
    // an in-progress search in Pathfinder.Single.Navigator.
    internal sealed class SkatWalk
    {
        static readonly ProfilerMarker BuildWindowMarker = new("Skat.Walk.BuildWindow");
        static readonly ProfilerMarker ApproachMarker = new("Skat.Walk.Approach");
        static readonly ProfilerMarker AdvanceMarker = new("Skat.Walk.Advance");
        static readonly ProfilerMarker ValidateMarker = new("Skat.Walk.Validate");
        static readonly ProfilerMarker SampleFloorsMarker = new("Skat.Walk.SampleFloors");

        internal readonly struct Step
        {
            public readonly RouteState State;
            public readonly Vector2 Direction;
            public readonly float Limit;
            public readonly bool Jump;

            public Step(RouteState state, Vector2 direction = default, float limit = float.PositiveInfinity, bool jump = false)
            {
                State = state;
                Direction = direction;
                Limit = limit;
                Jump = jump;
            }
        }

        SurfaceNavigator search;
        Vector3 offset, door, hullAnchor;
        NavBody body;
        int revision, attempts;
        bool crossing, opposite;
        float launched, verticalUntil, lastProgress, remaining;

        public void Reset()
        {
            search?.Dispose();
            search = null;
            attempts = 0;
            crossing = opposite = false;
        }

        bool Begin(VehicleSeat seat, Character actor, in NavBody navBody, SurfaceNavigator world, Vector3 feet)
        {
            if (++attempts > 5) return false;
            var hull = seat.transform;
            if (!seat.TryGetApproachDoors(actor, feet, out var near, out var far))
            {
                near = seat.EntryPoint(feet);
                far = seat.EntryPoint(2f * hull.position - near);
            }
            if (opposite && near == far) return false;
            door = opposite ? far : near;
            hullAnchor = hull.position;
            body = navBody;
            var side = Vector3.ProjectOnPlane(hull.right, Vector3.up).normalized;
            var goal = door + side * (2f * Mathf.Sign(Vector3.Dot(door - hull.position, side)));
            goal.y = Mathf.Round(door.y);
            float range = 1.5f;
            if (!SkatCompanion.ClearApproach(actor, body, door, goal))
            {
                goal = door;
                goal.y = Mathf.Round(door.y);
                range = 1.2f;
            }

            using var sample = BuildWindowMarker.Auto();
            var field = world.field;
            const int margin = 18;
            int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(feet.x, goal.x)) - margin);
            int z0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(feet.z, goal.z)) - margin);
            int width = Mathf.Min(field.width, Mathf.CeilToInt(Mathf.Max(feet.x, goal.x)) + margin) - x0;
            int depth = Mathf.Min(field.depth, Mathf.CeilToInt(Mathf.Max(feet.z, goal.z)) + margin) - z0;
            offset = new Vector3(x0, 0, z0);
            revision = world.Revision;
            search = new SurfaceNavigator(width, depth, 2, false);
            var solid = search.field.solid;
            for (int row = 0; row < depth; row++)
            {
                NativeArray<ulong>.Copy(field.solid, (row + z0) * field.width + x0, solid, row * width, width);
                NativeArray<FragmentColumn>.Copy(field.fragments, (row + z0) * field.width + x0,
                    search.field.fragments, row * width, width);
            }

            // A driver heading for a remote depot may walk past the vehicle
            // parked at base. Include stationary hulls in the private snapshot.
            // Moving ones are handled by the capsule casts during the walk.
            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var parked = SkatFleet.At(i);
                if (!parked || parked.Motor.Speed > .5f) continue;
                var tr = parked.transform;
                var centre = Vector3Int.RoundToInt(tr.position - offset);
                if (centre.x < -4 || centre.x >= width + 4 || centre.z < -4 || centre.z >= depth + 4) continue;
                // Fill to the top so the planner cannot invent a jump onto
                // the roof. Other levels below the vehicle remain accessible.
                ulong mask = SurfaceField.Range(centre.y - 1, 64);
                for (int z = Mathf.Max(0, centre.z - 4); z <= centre.z + 4 && z < depth; z++)
                for (int x = Mathf.Max(0, centre.x - 4); x <= centre.x + 4 && x < width; x++)
                {
                    var p = tr.InverseTransformPoint(offset + new Vector3(x - .5f, tr.position.y, z + .5f));
                    if (Mathf.Abs(p.x) <= 1.65f && Mathf.Abs(p.z) <= 3.15f)
                        solid[z * width + x] |= mask;
                }
            }
            using (SampleFloorsMarker.Auto())
                search.Sample(0, search.field.floors.Length);
            Vector3 localGoal = goal - offset;
            if (!TrySnapFloor(search.field, ref localGoal))
            {
                localGoal = door - offset;
                if (!TrySnapFloor(search.field, ref localGoal))
                {
                    search.Dispose();
                    search = null;
                    return false;
                }
                door = localGoal + offset;
                range = 1.2f;
            }
            var costs = Pathfinder.Single.Settings.Costs((int)RouteStyle.Direct);
            costs.jump = Mathf.Max(18f, costs.jump);
            search.Begin(new RouteQuery
            {
                start = feet - offset, target = localGoal, body = body, range = range, costs = costs
            }, (int)actor.team);
            return true;
        }

        static bool TrySnapFloor(in SurfaceField field, ref Vector3 p, float maxOffset = 2.5f)
        {
            int2 cell = field.NearestCell(p);
            if (!field.Inside(cell)) return false;
            ulong floors = field.floors[field.Index(cell.x, cell.y)];
            int bestY = -1;
            float bestDiff = maxOffset + .01f;
            for (int y = 0; y < 63; y++)
            {
                if ((floors & (1UL << y)) == 0) continue;
                float diff = Mathf.Abs(y - p.y);
                if (diff < bestDiff) { bestDiff = diff; bestY = y; }
            }
            if (bestY < 0) return false;
            p.y = bestY;
            return true;
        }

        Step Retry(bool tryOther = false)
        {
            search?.Dispose();
            search = null;
            crossing = false;
            if (tryOther && opposite) return new Step(RouteState.Unreachable);
            if (tryOther) opposite = true;
            return new Step(attempts >= 5 ? RouteState.Unreachable : RouteState.Running);
        }

        public RouteState Approach(SkatCraft craft, Character actor, MoveComponent motor, out Vector3 entry)
        {
            var navBody = PathfinderAgent.BodyFor(actor.characterController, motor);
            var step = Approach(craft.Driver, actor, navBody, motor.HasFooting, motor.CanJump, out entry);
            motor.Jump = step.Jump;
            if (step.State != RouteState.Running || step.Direction == Vector2.zero)
                motor.Brake();
            else
            {
                motor.MoveLimit = step.Limit;
                motor.Movenment = step.Direction;
            }
            return step.State;
        }

        internal Step Approach(VehicleSeat seat, Character actor, in NavBody navBody, bool hasFooting, bool canJump, out Vector3 entry)
        {
            entry = default;
            var planner = Pathfinder.Single;
            if (!planner || !planner.Ready || !seat)
                return new Step(RouteState.Unreachable);
            if (!hasFooting && !crossing)
                return new Step(RouteState.Running);
            using var sample = ApproachMarker.Auto();
            var world = planner.Navigator;
            var controller = actor.characterController;
            var feet = actor.transform.position;
            feet.y = Mathf.Round(feet.y + controller.center.y * actor.transform.lossyScale.y - navBody.height * .5f);
            if (search == null && !Begin(seat, actor, navBody, world, feet)) return Retry(true);
            if (!seat.HasApproachHold || (seat.transform.position - hullAnchor).sqrMagnitude > 1f)
                return new Step(RouteState.Unreachable);
            if (search.State != RouteState.Found)
            {
                using var advance = AdvanceMarker.Auto();
                var state = search.Advance(40);
                if (state == RouteState.Unreachable) return Retry(true);
                if (state != RouteState.Found) return new Step(RouteState.Running);
                // RouteSearchJob returns points from goal to start. Translate
                // once, then follow and revalidate them against the LIVE field.
                var result = search.job.result;
                for (int i = 0; i < result.Length; i++)
                {
                    var point = result[i];
                    point.position = (Vector3)point.position + offset;
                    result[i] = point;
                }
                remaining = float.PositiveInfinity;
                lastProgress = Time.time;
            }

            var route = search.job.result;
            if (crossing && world.Revision != revision && !world.field.Supported(route[route.Length - 1].position))
                return new Step(RouteState.Unreachable);
            if (crossing && hasFooting && Time.time > launched + .2f)
            {
                crossing = false;
                lastProgress = Time.time;
                var landing = route[route.Length - 1];
                if (!world.field.Walk(feet, landing.position, body)) return Retry();
                landing.arrival = Passage.Walk;
                route[route.Length - 1] = landing;
            }
            if (!crossing && world.Revision != revision)
            {
                using var validate = ValidateMarker.Auto();
                if (world.Validate(route.AsArray(), feet, body, revision, true, false).length == 0)
                    return Retry();
                revision = world.Revision;
            }

            while (route.Length > 0)
            {
                var next = route[route.Length - 1];
                Vector3 point = next.position;
                Vector3 delta = point - feet;
                float distance = new Vector2(delta.x, delta.z).magnitude;
                if (!crossing && distance < .12f && Mathf.Abs(delta.y) < .4f)
                {
                    route.RemoveAt(route.Length - 1);
                    remaining = float.PositiveInfinity;
                    continue;
                }
                bool jumpNow = false;
                if (!crossing)
                {
                    if (distance < remaining - .2f) { remaining = distance; lastProgress = Time.time; }
                    if (Time.time - lastProgress > 1.25f) return Retry();
                    if (next.arrival == Passage.Walk)
                    {
                        if (!SkatCompanion.ClearApproach(actor, body, point)) return Retry();
                    }
                    else
                    {
                        float delay = 0;
                        if (next.arrival == Passage.Jump)
                        {
                            if (!canJump) return new Step(RouteState.Running);
                            delay = world.field.JumpDelay(feet, point, body);
                            if (delay < 0) return Retry();
                            jumpNow = true;
                        }
                        else if (world.field.Transition(feet, point, body) != Passage.Drop) return Retry();
                        crossing = true;
                        launched = Time.time;
                        verticalUntil = Time.time + delay;
                    }
                }
                if ((crossing && Time.time < verticalUntil) || distance < .06f)
                    return new Step(RouteState.Running, jump: jumpNow);
                return new Step(RouteState.Running, new Vector2(delta.x, delta.z).normalized, distance, jumpNow);
            }

            if (!SkatCompanion.ClearApproach(actor, body, door)) return Retry(true);
            entry = door;
            return new Step(RouteState.Found);
        }
    }
}
