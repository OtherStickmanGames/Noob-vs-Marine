using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Probe terrain only. A passing bot, another vehicle or an unreachable
    // tactical objective is not evidence that the hull is trapped.
    internal sealed class SkatEscape
    {
        static readonly ProfilerMarker EscapeMarker = new("Skat.Fleet.EscapeSearch");

        const float Settle = 2f;
        const int Radius = 24, Side = 2 * Radius + 1;
        static readonly Vector3 Margin = new Vector3(Radius + 2, 0, Radius + 2);
        // Search by (x,z,floor). The road below a bridge and its deck are distinct.
        readonly ulong[] seen = new ulong[Side * Side];
        readonly Vector3Int[] stack = new Vector3Int[Side * Side];
        Vector3 origin;
        int revision, remaining, centreX, centreZ;
        float readyAt;
        bool settled, checkedTerrain;

        public void Reset()
        {
            settled = checkedTerrain = false;
            remaining = 0;
        }

        // False means a fresh edit still needs checking. Never retire a hull
        // while its new escape route is being evaluated.
        public bool Update(SkatCraft craft, Vector3 velocity)
        {
            var planner = Pathfinder.Single;
            var position = craft.transform.position;
            if (!planner || !planner.Ready || velocity.sqrMagnitude > .25f ||
                (settled && (position - origin).sqrMagnitude > .25f))
            {
                Reset();
                craft.Stuck = false;
                return true;
            }
            if (!settled)
            {
                settled = true;
                origin = position;
                readyAt = Time.time + Settle;
            }
            if (Time.time < readyAt) return true;
            var nav = planner.Navigator;
            if (revision != nav.Revision)
            {
                if (nav.Changed(origin - Margin, origin + Margin, revision))
                {
                    checkedTerrain = false;
                    remaining = 0;
                }
                revision = nav.Revision;
            }
            if (checkedTerrain) return true;
            using var sample = EscapeMarker.Auto();
            if (remaining == 0)
            {
                System.Array.Clear(seen, 0, seen.Length);
                centreX = Mathf.FloorToInt(position.x);
                centreZ = Mathf.FloorToInt(position.z);
                int y = Mathf.RoundToInt(position.y - SkatMotor.Clearance);
                stack[remaining++] = new Vector3Int(centreX, y, centreZ);
                seen[Side * Radius + Radius] = 1UL << y;
            }

            // Check at most 48 cells per frame. DFS usually reaches an open
            // road in the first slice. Exhaust the search before declaring Stuck.
            for (int i = 0; i < 48 && remaining > 0; i++)
            {
                var p = stack[--remaining];
                if (Mathf.Abs(p.x - centreX) >= Radius || Mathf.Abs(p.z - centreZ) >= Radius ||
                    remaining + 4 > stack.Length)
                {
                    craft.Stuck = false;
                    checkedTerrain = true;
                    return true;
                }
                TryStep(nav.field, p.x - 1, p.y, p.z);
                TryStep(nav.field, p.x + 1, p.y, p.z);
                TryStep(nav.field, p.x, p.y, p.z - 1);
                TryStep(nav.field, p.x, p.y, p.z + 1);
            }
            if (remaining > 0) return false;
            craft.Stuck = true;
            checkedTerrain = true;
            return true;
        }

        void TryStep(SurfaceField field, int x, int y, int z)
        {
            int index = (z - centreZ + Radius) * Side + x - centreX + Radius;
            if ((seen[index] & (1UL << y)) != 0) return;
            // The driver planner reserves extra turning space. For recovery
            // be more permissive: a straight, hull-width ramp is enough.
            ulong blocks = 0;
            for (int k = z - 1; k <= z + 1; k++)
            for (int i = x - 1; i <= x + 1; i++)
                blocks |= field.Blocks(i, k);
            int floor = y + 1;
            while (floor > 0 && (blocks & (1UL << (floor - 1))) == 0) floor--;
            if (floor == 0 || (blocks & SurfaceField.Range(floor, y + 3)) != 0 ||
                (blocks & SurfaceField.Range(floor, floor + 3)) != 0) return;
            ulong bit = 1UL << floor;
            if ((seen[index] & bit) != 0) return;
            seen[index] |= bit;
            stack[remaining++] = new Vector3Int(x, floor, z);
        }
    }
}
