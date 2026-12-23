using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Shared by the pedestrian agents. A moving craft does not change the world's
    // navigation voxels, and clearing a door never requires a physics query.
    internal static class SkatTraffic
    {
        static readonly ProfilerMarker SnapshotMarker = new("Skat.Traffic.Snapshot");
        static readonly ProfilerMarker YieldMarker = new("Skat.Traffic.PedestrianYield");

        struct Lane
        {
            public Vector3 centre, right, forward;
            public float front, rear;
            public bool reserveDoor, turning;

            public float Overlap(Vector3 point)
            {
                var d = point - centre;
                if (Mathf.Abs(d.y) > 1.8f) return 0;
                float x = Mathf.Abs(Vector3.Dot(d, right)), z = Vector3.Dot(d, forward);
                float room = Mathf.Min(2.2f - x, 3.6f - Mathf.Abs(z));
                if (reserveDoor) room = Mathf.Max(room, Mathf.Min(3.6f - x, 2.35f - Mathf.Abs(z)));
                if (turning) room = Mathf.Max(room, 4f - Mathf.Sqrt(x * x + z * z));
                if (front > 0) room = Mathf.Max(room, Mathf.Min(2.7f - x, Mathf.Min(front - z, rear + z)));
                return Mathf.Max(0, room);
            }
        }

        static readonly Lane[] lanes = new Lane[SkatFleet.MaxVehicles];
        static int frame = -1, count;

        public static bool Active
        {
            get
            {
                if (frame != Time.frameCount) Snapshot();
                return count > 0;
            }
        }

        static void Snapshot()
        {
            using var sample = SnapshotMarker.Auto();
            frame = Time.frameCount;
            count = 0;
            var game = GameManager.Single;
            if (!game || game.GameComplete) return;
            var actor = game.player ? game.player.Character : null;
            bool onFoot = actor && !actor.IsAnig && !actor.IsStun && !VehicleSeat.For(actor);
            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var craft = SkatFleet.At(i);
                if (!craft || !craft.isActiveAndEnabled) continue;
                var centre = craft.transform.position;
                var forward = Vector3.ProjectOnPlane(craft.transform.forward, Vector3.up).normalized;
                var lane = new Lane { centre = centre, forward = forward, right = Vector3.Cross(Vector3.up, forward) };
                lane.reserveDoor = craft.Occupied || craft.Pilot.Recruiting ||
                    (onFoot && (actor.transform.position - centre).sqrMagnitude <= 7f * 7f &&
                     (craft.Body.CanDrive || craft.Body.CanOperate));
                if (craft.Driver.Occupant && craft.Body.CanDrive)
                {
                    lane.turning = craft.Pilot.PreparingTurn;
                    // Reserve room to set off in either direction. Extend only the
                    // leading end while coasting or reversing, up to eight blocks.
                    float speed = Vector3.Dot(craft.GetComponent<Rigidbody>().linearVelocity, forward);
                    float lead = Mathf.Clamp(speed * .45f, -8f, 8f);
                    lane.front = 4f + Mathf.Max(1.2f, lead);
                    lane.rear = 4f + Mathf.Max(1.2f, -lead);
                }
                lanes[count++] = lane;
            }
        }

        public static bool TryStep(Vector3 feet, NavBody body, SurfaceField field, out Vector2 step)
        {
            for (int i = 0; i < count; i++)
            {
                var lane = lanes[i];
                var delta = feet - lane.centre;
                if (delta.sqrMagnitude > 13f * 13f || lane.Overlap(feet) <= 0) continue;
                using var sample = YieldMarker.Auto();
                float x = Vector3.Dot(delta, lane.right), z = Vector3.Dot(delta, lane.forward);
                if (!field.Visible(feet + Vector3.up, lane.centre + Vector3.up)) continue;

                var outward = lane.right * Mathf.Sign(x);
                var end = lane.forward * Mathf.Sign(z);
                if (Clear(i, outward, out step) || Clear(i, (outward + end).normalized, out step) ||
                    (Mathf.Abs(z) > 3.75f && Mathf.Abs(x) < .55f && Clear(i, -outward, out step)) ||
                    ((Mathf.Abs(x) > 2.15f || Mathf.Abs(z) > 2.95f) && Clear(i, end, out step)))
                    return true;
            }
            step = default;
            return false;

            bool Clear(int yieldingTo, Vector3 direction, out Vector2 movement)
            {
                movement = new Vector2(direction.x, direction.z);
                // Never yield to one vehicle by stepping into the next lane.
                var destination = feet + direction * 1.2f;
                for (int i = 0; i < count; i++)
                    if (i != yieldingTo && lanes[i].Overlap(destination) > lanes[i].Overlap(feet)) return false;
                return field.Walk(feet, destination, body);
            }
        }
    }
}
