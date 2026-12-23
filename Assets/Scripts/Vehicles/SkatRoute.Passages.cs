using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    internal sealed partial class SkatRoute
    {
        static readonly ProfilerMarker ShoulderMarker = new("Skat.Route.ShoulderProbe");
        static readonly ProfilerMarker PassageMarker = new("Skat.Route.PassageClear");
        static readonly ProfilerMarker EscapeMarker = new("Skat.Route.EscapeStrip");

        public bool IsPassage(int end) => end > 0 && end < Count && At(end).heading != Wide;
        public bool IsPivot(int i) => i > 0 && i < Count && At(i).pivot;

        public void Passage(int end, out Vector3 entry, out Vector3 exit)
        {
            entry = At(end).entry;
            exit = At(end).exit;
        }

        static int2 Half(float3 p) => (int2)math.round(p.xz * 2);

        // A three-block hull exactly on a column boundary can graze an
        // upright edge with only a centimetre of tracking error. Compare
        // both adjacent half-block sweeps against the planned centreline.
        [BurstCompile]
        struct ShoulderProbe : IJob
        {
            [ReadOnly] public Road road;
            public NativeReference<int> result;
            public int2 start;
            public int heading, height, steps;

            public void Execute()
            {
                result.Value = 0;
                int2 dir = Dir(heading);
                int2 side = new int2(-dir.y, dir.x);
                bool left = true, right = true;
                int level = height;
                for (int i = 0; i < steps; i++)
                {
                    int2 p = start + dir * i;
                    int a = level, b = level;
                    if (!road.StepMask(p, heading, ref level)) return;
                    left = left && road.StepMask(p + side, heading, ref a) && a == level;
                    right = right && road.StepMask(p - side, heading, ref b) && b == level;
                    if (!left && !right) return;
                }
                if (left != right) result.Value = left ? 1 : -1;
            }
        }

        public Vector3 ShoulderOffset(SurfaceField field, int end, int step, float height)
        {
            var link = At(end);
            if ((link.heading & 1) != 0) return Vector3.zero;
            int2 start = Half(link.entry), dir = Dir(link.heading);
            int steps = math.cmax(math.abs(Half(link.exit) - start)) - step;
            if (steps <= 0) return Vector3.zero;
            using var sample = ShoulderMarker.Auto();
            var batch = SkatFleet.Routes;
            var result = batch.Scratch;
            new ShoulderProbe
            {
                road = new Road(field, ClearSmall, batch.Shapes),
                start = start + step * dir, heading = link.heading, height = (int)math.round(height),
                steps = math.min(steps, 8), result = result
            }.Run();
            return new Vector3(-dir.y, 0, dir.x) * (.18f * result.Value);
        }

        public bool PassageClear(SurfaceField field, int end, Vector3? ground = null, bool reverse = false)
        {
            using var sample = PassageMarker.Auto();
            var road = new Road(field, ClearSmall, SkatFleet.Routes.Shapes);
            var link = At(end);
            float3 a = reverse ? link.exit : link.entry;
            float3 b = reverse ? link.entry : link.exit;
            int heading = (link.heading + (reverse ? 4 : 0)) & 7;
            int2 dir = Dir(heading), start = Half(a), finish = Half(b);
            int n = math.cmax(math.abs(finish - start)), first = 0;
            int y = (int)a.y;
            if (ground.HasValue)
            {
                first = math.clamp((int)math.round(math.dot((float2)(Half(ground.Value) - start), dir) /
                    math.lengthsq((float2)dir)), 0, n);
                y = (int)math.round(ground.Value.y);
            }
            for (int i = first; i < n; i++)
                if (!road.StepMask(start + i * dir, heading, ref y)) return false;
            if (math.abs(y - b.y) > 1) return false;
            int adjacent = reverse ? end - 1 : end + 1;
            if (IsPivot(reverse ? end - 1 : end)) return road.Pivot(finish, y, link.heading, At(adjacent).heading);
            Vector3 apron = this[reverse ? end - 1 : end];
            return road.Profile((int)math.round(apron.x), (int)math.round(apron.z), ref y) && math.abs(y - apron.y) <= 1;
        }

        // The shoulders may have disappeared under a moving vehicle. Only
        // return a straight escape that is aligned with its actual heading.
        public bool EscapeStrip(SurfaceField field, Vector3 ground, Vector3 forward, out bool reverse)
        {
            using var sample = EscapeMarker.Auto();
            reverse = false;
            var road = new Road(field, ClearSmall, SkatFleet.Routes.Shapes);
            int2 p = Half(ground);
            int y = (int)math.round(ground.y);
            if (road.Profile(Mathf.RoundToInt(ground.x), Mathf.RoundToInt(ground.z), ref y)) return false;
            int h = Mathf.RoundToInt(Mathf.Atan2(forward.z, forward.x) * 4 / Mathf.PI) & 7;
            var axis = math.normalize((float2)Dir(h));
            if (math.dot(axis, new float2(forward.x, forward.z)) < .999f ||
                math.abs(math.dot(new float2(-axis.y, axis.x), new float2(ground.x, ground.z) - .5f * (float2)p)) > .12f) return false;
            float3 centre = new float3(.5f * p.x, y, .5f * p.y);
            float3 a = Apron((h + 4)&7), b = Apron(h);
            if (math.all(a == b)) return false;
            reverse = math.all(b == centre);
            Reset();
            Allocate();
            search.path.Add(new Link { point = b, entry = a, exit = b, heading = h });
            search.path.Add(new Link { point = a, heading = Wide });
            return true;

            float3 Apron(int heading)
            {
                int2 q = p;
                int level = y;
                for (int i = 0; i < 128; i++)
                {
                    if (!road.StepMask(q, heading, ref level)) break;
                    q += Dir(heading);
                    int2 r = (int2)math.round((float2)q * .5f);
                    if (road.Profile(r.x, r.y, ref level)) return new float3(.5f * q.x, level, .5f * q.y);
                }
                return centre;
            }
        }
    }
}
