using System.Collections.Generic;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Incremental A* over the live solid columns. Infantry owns the navigator's
    // search job, so a driver shares only the terrain and its edit history.
    internal sealed partial class SkatRoute
    {
        const int Step = 3, MaxVisits = 4096;
        const int Radius = 4; // 3.36-block turning radius plus centre rounding
        static readonly Vector3 Margin = new Vector3(Radius, 0, Radius);
        struct Visit
        {
            public Vector3Int cell;
            public int parent;
            public float cost, rank;
            public sbyte lane;
        }

        readonly List<Visit> visits = new List<Visit>(512);
        readonly Dictionary<Vector3Int, float> best = new Dictionary<Vector3Int, float>(512);
        readonly List<int> heap = new List<int>(256);
        readonly List<Vector3> points = new List<Vector3>(96);
        Vector3 goal, avoid, departure;
        SkatOrders recovery;
        bool refining;
        Vector3Int damagedStart;
        int revision;
        public int Count => points.Count;
        public Vector3 this[int index] => points[index];
        public bool Searching => heap.Count != 0;
        public int ReachedZone { get; private set; }

        // A one-block adjustment just before a turn can be the only line
        // through a gap. Do not smooth that turn back across the missing floor.
        public bool TightTurn(int i)
        {
            if (i <= 0 || i + 1 >= Count) return false;
            var a = points[i] - points[i - 1];
            var b = points[i + 1] - points[i];
            return (a.sqrMagnitude < 5 || b.sqrMagnitude < 5) && Mathf.Abs(a.x*b.z - a.z*b.x) > .1f;
        }

        public void Reset()
        {
            heap.Clear();
            points.Clear();
            lanes.Clear();
            visits.Clear();
            best.Clear();
            damagedStart = default;
            recovery = null;
        }

        // A possible deck elevation must be supported at every column within
        // one step, with three free blocks above it. Combining bit masks keeps
        // separate levels under bridges and roofs instead of taking the top.
        static bool Profile(SurfaceField field, int x, int z, ref int y)
        {
            if (x < Radius || z < Radius || x + Radius >= field.width || z + Radius > field.depth)
                return false;
            ulong levels = SurfaceField.Range(y - 1, y + 2);
            ulong occupied = 0;
            for (int k = z - Radius; k < z + Radius; k++)
            for (int i = x - Radius; i < x + Radius; i++)
            {
                ulong b = field.Blocks(i, k);
                occupied |= b;
                levels &= (b << 1) | (b << 2);
                if (levels == 0) return false;
            }
            return Floor(levels, occupied, ref y);
        }

        static bool Floor(ulong levels, ulong occupied, ref int y)
        {
            levels &= (occupied << 1) & ~(occupied | (occupied >> 1) | (occupied >> 2));
            if (levels == 0) return false;
            if ((levels & (1UL << y)) == 0)
                y += (levels & (1UL << (y + 1))) != 0 ? 1 : -1;
            return true;
        }

        public void Begin(SurfaceNavigator nav, Vector3 position, Vector3 destination, Vector3 obstacle)
            => Start(nav, position, destination, obstacle, null);

        public void BeginRecovery(SurfaceNavigator nav, Vector3 position, SkatOrders orders)
            => Start(nav, position, default, Vector3.zero, orders);

        void Start(SurfaceNavigator nav, Vector3 position, Vector3 destination, Vector3 obstacle, SkatOrders alternatives)
        {
            Reset();
            recovery = alternatives;
            refining = recovery != null;
            goal = destination;
            avoid = obstacle;
            revision = nav.Revision;
            departure = position - Vector3.up * SkatMotor.Clearance;
            var p = Vector3Int.RoundToInt(departure);
            int y = p.y;
            if (Profile(nav.field, p.x, p.z, ref y)) p.y = y;
            else if (!nav.field.Supported((Vector3)p)) return;
            else damagedStart = p;
            if (recovery == null && !HasDropOff(nav.field, p, goal)) return;
            if (recovery != null && float.IsInfinity(recovery.RecoveryDistance(departure, departure, out _))) return;
            Push(p, -1, 0);
        }

        // Try the cheap coarse samples first. A surviving landing can sit
        // entirely between two rows of the original three-block lattice.
        internal static bool HasDropOff(SurfaceField field, Vector3Int start, Vector3 goal)
        {
            int nearX = start.x + Step * Mathf.RoundToInt((goal.x - start.x) / Step);
            int nearZ = start.z + Step * Mathf.RoundToInt((goal.z - start.z) / Step);
            for (int x = nearX - Step; x <= nearX + Step; x += Step)
            for (int z = nearZ - Step; z <= nearZ + Step; z += Step)
            {
                int y = Mathf.RoundToInt(goal.y);
                if (Profile(field, x, z, ref y) && (new Vector3(x, y, z) - goal).sqrMagnitude <= 16f)
                    return true;
            }
            var centre = Vector3Int.RoundToInt(goal);
            for (int x = centre.x - 4; x <= centre.x + 4; x++)
            for (int z = centre.z - 4; z <= centre.z + 4; z++)
            {
                int y = centre.y;
                if ((new Vector3(x, goal.y, z) - goal).sqrMagnitude <= 16f &&
                    Profile(field, x, z, ref y) && (new Vector3(x, y, z) - goal).sqrMagnitude <= 16f)
                    return true;
            }
            return false;
        }

        // A hole opened under the parked corner. Permit only the pre-existing
        // unsupported area behind the direction of retreat, never a new gap.
        bool Retreat(SurfaceField field, int x, int z, int y)
        {
            int dx = x - damagedStart.x, dz = z - damagedStart.z;
            if (damagedStart == default || y != damagedStart.y ||
                Mathf.Abs(dx) >= 2 * Radius || Mathf.Abs(dz) >= 2 * Radius) return false;
            ulong solid = SurfaceField.Range(y - 2, y);
            ulong clear = SurfaceField.Range(y, y + 3);
            for (int k = z - Radius; k < z + Radius; k++)
            for (int i = x - Radius; i < x + Radius; i++)
            {
                ulong column = field.Blocks(i, k);
                if ((column & clear) != 0) return false;
                if ((column & solid) != 0) continue;
                float rx = i + .5f - damagedStart.x, rz = k + .5f - damagedStart.z;
                if (Mathf.Abs(rx) > Radius || Mathf.Abs(rz) > Radius ||
                    rx * dx + rz * dz >= 0 || (i == x && k == z)) return false;
            }
            return true;
        }

        // Check every intervening column, including on diagonals and shortcuts.
        bool AwayFromTraffic(Vector3 a, Vector3 b, bool following)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            // Moving bodies are not voxels. Measure the continuous segment
            // against the obstruction, reserving extra space when planning.
            // Following allows tracking error but keeps two full turning radii.
            if (avoid != Vector3.zero)
            {
                float rx = a.x - avoid.x, rz = a.z - avoid.z;
                float dot = rx * dx + rz * dz;
                if (dot < 0)
                {
                    float t = Mathf.Min(1f, -dot / (dx * dx + dz * dz));
                    float distance = following ? 7f : 8.5f;
                    rx += t * dx;
                    rz += t * dz;
                    if (rx * rx + rz * rz < distance * distance) return false;
                }
            }
            return true;
        }

        bool Trace(SurfaceField field, Vector3 a, Vector3 b, out int y, bool following = false)
        {
            y = default;
            return AwayFromTraffic(a, b, following) && LaneClear(field, a, b, out y, this);
        }

        // A pull-off needs full support, without a stale obstacle or the A* exception
        // for a damaged departure point. Both paths sample the same turning envelope.
        internal static bool LaneClear(SurfaceField field, Vector3 a, Vector3 b, out int y, SkatRoute route = null)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            int n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz))));
            y = Mathf.RoundToInt(a.y);
            for (int i = 1; i <= n; i++)
            {
                float t = (float)i / n;
                int x = Mathf.RoundToInt(a.x + t * dx), z = Mathf.RoundToInt(a.z + t * dz);
                if (!Profile(field, x, z, ref y) && (route == null || !route.Retreat(field, x, z, y))) return false;
            }
            return true;
        }

        public bool Clear(SurfaceField field, Vector3 start, Vector3 end, bool following = false) =>
            Trace(field, start, end, out int y, following) && Mathf.Abs(y - end.y) <= 1;

        public bool Valid(SurfaceNavigator nav, int next)
        {
            if (revision == nav.Revision) return true;
            for (int i = Mathf.Max(1, next); i < Count; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                if (nav.Changed(Vector3.Min(a, b) - Margin, Vector3.Max(a, b) + Margin, revision) &&
                    !(IsPassage(i) ? PassageClear(nav.field, i) : Clear(nav.field, a, b))) return false;
            }
            revision = nav.Revision;
            return true;
        }

        public void Advance(SurfaceNavigator nav)
        {
            double until = Time.realtimeSinceStartupAsDouble + .00085;
            for (int n = 0; Searching && n < 24; n++)
            {
                if (n > 0 && Time.realtimeSinceStartupAsDouble >= until) break;
                if (visits.Count >= MaxVisits) { heap.Clear(); break; }
                int index = Pop();
                var node = visits[index];
                var p = node.cell;
                if (node.cost > best[p]) continue;
                int zone = -1;
                bool reached = recovery == null ? ((Vector3)p - goal).sqrMagnitude <= 16f :
                    recovery.RecoveryDistance(departure, p, out zone) <= (zone < 0 ? 4 : 10);
                if (reached)
                {
                    ReachedZone = zone;
                    for (int i = index; i >= 0; i = visits[i].parent)
                    {
                        points.Add(visits[i].cell);
                        lanes.Add(visits[i].lane);
                    }
                    points.Reverse();
                    lanes.Reverse();
                    if (points.Count > 1 && !IsPassage(1)) points[0] = departure;
                    heap.Clear();
                    if (!Valid(nav, 1)) points.Clear();
                    return;
                }

                // Near a broken edge the centre may have to move just one
                // column sideways to find the only supported crossing.
                if (!Expand(nav.field, index, Step) && refining) Expand(nav.field, index, 1);
            }

            // Keep the normal search budget for long roads and tunnels. Mixing in
            // all one-block offsets up front can exhaust it along an intact wall.
            // Only retry an exhausted search, once, with the same clearance rules.
            if (!Searching && !refining && visits.Count > 0)
            {
                var start = visits[0].cell;
                visits.Clear();
                best.Clear();
                refining = true;
                Push(start, -1, 0);
            }
        }

        bool Expand(SurfaceField field, int index, int step)
        {
            var node = visits[index];
            var p = node.cell;
            // Rounding the origin can invent a free diagonal on the first turn.
            Vector3 from = node.parent < 0 ? departure : (Vector3)p;
            var previous = node.parent >= 0 ? visits[node.parent].cell : p;
            bool open = true;
            for (int dz = -step; dz <= step; dz += step)
            for (int dx = -step; dx <= step; dx += step)
            {
                if (dx == 0 && dz == 0) continue;
                // Do not cross a missing corner on a single diagonal sample.
                // Align with the surviving row before entering the narrow span.
                var q = new Vector3Int(p.x + dx, p.y, p.z + dz);
                if (step == 1 && dx != 0 && dz != 0)
                {
                    int height = p.y;
                    if (!Profile(field, q.x, q.z, ref height)) TryPassage(field, index, dx, dz);
                    continue;
                }
                if (!Trace(field, from, q, out int y))
                {
                    if (step == 1) TryPassage(field, index, dx, dz);
                    open = false;
                    continue;
                }
                q.y = y;
                float cost = node.cost + (dx == 0 || dz == 0 ? step : step * 1.414214f);
                if (node.parent >= 0 && (System.Math.Sign(p.x - previous.x) != System.Math.Sign(dx) ||
                    System.Math.Sign(p.z - previous.z) != System.Math.Sign(dz))) cost += 1.1f;
                cost += Mathf.Abs(y - p.y) * .4f;
                if (best.TryGetValue(q, out float known) && known <= cost) continue;
                Push(q, index, cost);
            }
            return open;
        }

        // Store parent indices, not copies of entire paths. Reuse all buffers
        // between edits and skip stale heap entries on removal.
        void Push(Vector3Int cell, int parent, float cost, sbyte lane = 0)
        {
            best[cell] = cost;
            int index = visits.Count;
            float distance = recovery == null ? Vector3.Distance(cell, goal) :
                recovery.RecoveryDistance(departure, cell, out _);
            float rank = cost + 1.15f * distance;
            visits.Add(new Visit { cell = cell, parent = parent, cost = cost, rank = rank, lane = lane });
            int i = heap.Count;
            heap.Add(index);
            while (i > 0)
            {
                int up = (i - 1) / 2;
                if (visits[heap[up]].rank <= rank) break;
                heap[i] = heap[up];
                i = up;
            }
            heap[i] = index;
        }

        int Pop()
        {
            int first = heap[0], last = heap[heap.Count - 1];
            heap.RemoveAt(heap.Count - 1);
            if (heap.Count == 0) return first;
            int i = 0;
            while (2 * i + 1 < heap.Count)
            {
                int child = 2 * i + 1;
                if (child + 1 < heap.Count && visits[heap[child + 1]].rank < visits[heap[child]].rank)
                    child++;
                if (visits[last].rank <= visits[heap[child]].rank) break;
                heap[i] = heap[child];
                i = child;
            }
            heap[i] = last;
            return first;
        }
    }
}
