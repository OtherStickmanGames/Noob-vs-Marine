using Unity.Collections;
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

        SurfaceNavigator search;
        Vector3 offset, door;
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

        bool Begin(SkatCraft craft, Character actor, MoveComponent motor, SurfaceNavigator world, Vector3 feet)
        {
            if (++attempts > 5 || !motor.HasFooting) return false;
            var hull = craft.transform;
            var near = craft.Driver.EntryPoint(feet);
            var far = craft.Driver.EntryPoint(2f * hull.position - near);
            if (opposite && near == far) return false;
            door = opposite ? far : near;
            var side = Vector3.ProjectOnPlane(hull.right, Vector3.up).normalized;
            var goal = door + side * (2f * Mathf.Sign(Vector3.Dot(door - hull.position, side)));
            goal.y = Mathf.Round(door.y);
            if (!SkatCompanion.ClearApproach(actor, motor, door, goal)) return false;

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
            var costs = Pathfinder.Single.Settings.Costs((int)RouteStyle.Direct);
            costs.jump = Mathf.Max(18f, costs.jump);
            search.Begin(new RouteQuery
            {
                start = feet - offset, target = goal - offset, body = body, range = 1.5f, costs = costs
            }, (int)actor.team);
            return true;
        }

        RouteState Retry(MoveComponent motor, bool tryOther = false)
        {
            motor.Brake();
            search?.Dispose();
            search = null;
            crossing = false;
            if (tryOther && opposite) return RouteState.Unreachable;
            if (tryOther) opposite = true;
            return attempts >= 5 ? RouteState.Unreachable : RouteState.Running;
        }

        public RouteState Approach(SkatCraft craft, Character actor, MoveComponent motor, out Vector3 entry)
        {
            entry = default;
            motor.Jump = false;
            var planner = Pathfinder.Single;
            if (!planner || !planner.Ready || (!motor.HasFooting && !crossing)) return RouteState.Unreachable;
            using var sample = ApproachMarker.Auto();
            var world = planner.Navigator;
            var controller = actor.characterController;
            body = PathfinderAgent.BodyFor(controller, motor);
            var feet = actor.transform.position;
            feet.y = Mathf.Round(feet.y + controller.center.y * actor.transform.lossyScale.y - body.height * .5f);
            if (search == null && !Begin(craft, actor, motor, world, feet)) return Retry(motor, true);
            if ((craft.Driver.EntryPoint(door) - door).sqrMagnitude > 1f) return RouteState.Unreachable;
            if (search.State != RouteState.Found)
            {
                motor.Brake();
                using var advance = AdvanceMarker.Auto();
                var state = search.Advance(40);
                if (state == RouteState.Unreachable) return Retry(motor, true);
                if (state != RouteState.Found) return RouteState.Running;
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
                return RouteState.Unreachable;
            if (crossing && motor.HasFooting && Time.time > launched + .2f)
            {
                crossing = false;
                lastProgress = Time.time;
                var landing = route[route.Length - 1];
                if (!world.field.Walk(feet, landing.position, body)) return Retry(motor);
                landing.arrival = Passage.Walk;
                route[route.Length - 1] = landing;
            }
            if (!crossing && world.Revision != revision)
            {
                using var validate = ValidateMarker.Auto();
                if (world.Validate(route.AsArray(), feet, body, revision, true, false).length == 0)
                    return Retry(motor);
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
                if (!crossing)
                {
                    if (distance < remaining - .2f) { remaining = distance; lastProgress = Time.time; }
                    if (Time.time - lastProgress > 1.25f) return Retry(motor);
                    if (next.arrival == Passage.Walk)
                    {
                        if (!SkatCompanion.ClearApproach(actor, motor, point)) return Retry(motor);
                    }
                    else
                    {
                        float delay = 0;
                        if (next.arrival == Passage.Jump)
                        {
                            if (!motor.CanJump) { motor.Brake(); return RouteState.Running; }
                            delay = world.field.JumpDelay(feet, point, body);
                            if (delay < 0) return Retry(motor);
                            motor.Jump = true;
                        }
                        else if (world.field.Transition(feet, point, body) != Passage.Drop) return Retry(motor);
                        crossing = true;
                        launched = Time.time;
                        verticalUntil = Time.time + delay;
                    }
                }
                if ((crossing && Time.time < verticalUntil) || distance < .06f) motor.Brake();
                else
                {
                    motor.MoveLimit = distance;
                    motor.Movenment = new Vector2(delta.x, delta.z).normalized;
                }
                return RouteState.Running;
            }

            if (!SkatCompanion.ClearApproach(actor, motor, door)) return Retry(motor, true);
            entry = door;
            return RouteState.Found;
        }
    }
}
