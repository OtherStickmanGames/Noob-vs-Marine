using System.Collections.Generic;
using UnityEngine;

namespace Legacy.Vehicles
{
    internal sealed partial class SkatRoute
    {
        // The marker belongs to the incoming edge. +/-1 shifts its centre to
        // the middle of an odd-width strip, 2 uses the unshifted grid line.
        readonly List<sbyte> lanes = new List<sbyte>(96);
        public bool IsPassage(int end) => end > 0 && end < Count && lanes[end] != 0;

        static Vector3 Shift(int dx, int dz, int lane)
        {
            if (lane == 2) return Vector3.zero;
            return new Vector3(-dz, 0, dx) * (lane * .5f / (dx*dx + dz*dz));
        }

        public void Passage(int end, out Vector3 entry, out Vector3 exit)
        {
            Vector3 delta = points[end] - points[end-1];
            Vector3 shift = Shift(System.Math.Sign(delta.x), System.Math.Sign(delta.z), lanes[end]);
            entry = points[end-1] + shift;
            exit = points[end] + shift;
        }

        // Cache the grid columns intersecting the oriented 3 x 6 hull. For
        // diagonals test both local axes and both world axes. Mere edge contact
        // has zero area and does not require a fourth column under a 3-wide hull.
        static readonly Vector2Int[][] footprints = Footprints();
        static int Key(int dx, int dz, int lane) => ((dz+1)*3 + dx+1)*3 + (lane == 2 ? 0 : lane > 0 ? 1 : 2);

        static Vector2Int[][] Footprints()
        {
            var result = new Vector2Int[27][];
            var cells = new List<Vector2Int>(36);
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (dx == 0 && dz == 0) continue;
                var f = new Vector3(dx, 0, dz).normalized;
                float half = (Mathf.Abs(f.x) + Mathf.Abs(f.z)) * .5f;
                foreach (int lane in new[] { 2, 1, -1 })
                {
                    cells.Clear();
                    Vector3 shift = Shift(dx, dz, lane);
                    for (int x = -4; x < 4; x++)
                    for (int z = -4; z < 4; z++)
                    {
                        float a = x + .5f - shift.x, b = z + .5f - shift.z;
                        if (Mathf.Abs(a) >= 3*Mathf.Abs(f.x) + 1.5f*Mathf.Abs(f.z) + .5f ||
                            Mathf.Abs(b) >= 3*Mathf.Abs(f.z) + 1.5f*Mathf.Abs(f.x) + .5f ||
                            Mathf.Abs(a*f.x + b*f.z) >= 3 + half ||
                            Mathf.Abs(a*f.z - b*f.x) >= 1.5f + half) continue;
                        cells.Add(new Vector2Int(x, z));
                    }
                    result[Key(dx, dz, lane)] = cells.ToArray();
                }
            }
            return result;
        }

        static bool Fits(SurfaceField field, int x, int z, Vector2Int[] cells, ref int y)
        {
            if (x < 4 || z < 4 || x + 4 >= field.width || z + 4 > field.depth) return false;
            ulong levels = SurfaceField.Range(y - 1, y + 2), occupied = 0;
            foreach (var cell in cells)
            {
                ulong b = field.Blocks(x + cell.x, z + cell.y);
                occupied |= b;
                levels &= (b << 1) | (b << 2);
                if (levels == 0) return false;
            }
            return Floor(levels, occupied, ref y);
        }

        // Only wide nodes enter the A* queue. A narrow strip forms a single
        // straight edge, so neither a turn nor a tactical stop can land inside.
        void TryPassage(SurfaceField field, int index, int dx, int dz)
        {
            var node = visits[index];
            var p = node.cell;
            int level = p.y;
            if (!Profile(field, p.x, p.z, ref level)) return;
            for (int variant = 0; variant < 3; variant++)
            {
                sbyte lane = (sbyte)(variant == 0 ? 2 : variant == 1 ? 1 : -1);
                var cells = footprints[Key(dx, dz, lane)];
                var q = p;
                for (int step = 1; step <= 64; step++)
                {
                    q.x += dx;
                    q.z += dz;
                    int y = q.y;
                    if (!Fits(field, q.x, q.z, cells, ref y)) break;
                    q.y = y;
                    if (!Profile(field, q.x, q.z, ref y)) continue;
                    if (step == 1) return;
                    q.y = y;
                    var shift = Shift(dx, dz, lane);
                    if (!AwayFromTraffic((Vector3)p + shift, (Vector3)q + shift, false)) break;
                    // Prefer a wide, equally short route where the pilot can turn.
                    // A half-cell line may fit exactly. Prefer a line with
                    // spare room on both sides when a wider one is nearby.
                    float cost = node.cost + Vector3.Distance(p, q) + (lane == 2 ? 7 : 13);
                    if (!best.TryGetValue(q, out float old) || cost < old) Push(q, index, cost, lane);
                    return;
                }
            }
        }

        // A blast can remove the shoulders of the road the driver is already
        // on. In that case the hull must be aligned already. Find the aprons
        // on that same line without inventing a place to pivot.
        public bool EscapeStrip(SurfaceField field, Vector3 ground, Vector3 forward, out bool reverse)
        {
            reverse = false;
            var centre = Vector3Int.RoundToInt(ground);
            int y = centre.y;
            if (Profile(field, centre.x, centre.z, ref y)) return false;
            int dx = Mathf.RoundToInt(forward.x), dz = Mathf.RoundToInt(forward.z);
            var axis = new Vector3(dx, 0, dz).normalized;
            if (Vector3.Dot(axis, forward) < .999f) return false;
            for (int variant = 0; variant < 3; variant++)
            {
                sbyte lane = (sbyte)(variant == 0 ? 2 : variant == 1 ? 1 : -1);
                var shift = Shift(dx, dz, lane);
                if (Mathf.Abs(Vector3.Cross(axis, ground - (Vector3)centre - shift).y) > .12f) continue;
                var cells = footprints[Key(dx, dz, lane)];
                if (!Fits(field, centre.x, centre.z, cells, ref y)) continue;
                centre.y = y;
                var start = Apron(-1);
                var end = Apron(1);
                if (start == end) continue;
                reverse = end == centre;
                Reset();
                points.Add(start);
                points.Add(end);
                lanes.Add(0);
                lanes.Add(lane);
                return true;

                Vector3Int Apron(int direction)
                {
                    var q = centre;
                    for (int i = 0; i < 64; i++)
                    {
                        q.x += direction * dx;
                        q.z += direction * dz;
                        int h = q.y;
                        if (!Fits(field, q.x, q.z, cells, ref h)) break;
                        q.y = h;
                        if (!Profile(field, q.x, q.z, ref h)) continue;
                        q.y = h;
                        return q;
                    }
                    return centre;
                }
            }
            return false;
        }

        public bool PassageClear(SurfaceField field, int end, Vector3? ground = null, bool reverse = false)
        {
            Vector3Int a = Vector3Int.RoundToInt(points[end-1]), b = Vector3Int.RoundToInt(points[end]);
            if (reverse) (a,b) = (b,a);
            int dx = System.Math.Sign(b.x-a.x), dz = System.Math.Sign(b.z-a.z);
            int lane = lanes[end];
            var cells = footprints[Key(dx, dz, reverse && lane != 2 ? -lane : lane)];
            int n = Mathf.Max(Mathf.Abs(b.x-a.x), Mathf.Abs(b.z-a.z));
            int y = a.y, first = 0;
            if (ground.HasValue)
            {
                var offset = ground.Value - (Vector3)a;
                first = Mathf.Clamp(Mathf.RoundToInt((offset.x*dx + offset.z*dz) / (dx*dx + dz*dz)), 0, n);
                y = Mathf.RoundToInt(ground.Value.y);
            }
            for (int i = first; i <= n; i++)
            {
                if (!Fits(field, a.x + i*dx, a.z + i*dz, cells, ref y)) return false;
            }
            return Profile(field, b.x, b.z, ref y) && Mathf.Abs(y - b.y) <= 1;
        }
    }
}
