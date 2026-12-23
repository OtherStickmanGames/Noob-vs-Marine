using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Legacy.Vehicles
{
    internal sealed partial class SkatRoute
    {
        const int MaxVisits = 8192;
        struct Visit
        {
            public int4 p;
            public int parent;
            public float cost, rank;
            public int heading;
            // Offset between the wide node and the centreline of an odd-width lane.
            public int2 offset;
        }

        struct Link
        {
            public float3 point, entry, exit;
            public int heading;
            public bool pivot;
        }

        static bool Away(float3 a, float3 b, float3 avoid, float radius)
        {
            if (math.all(avoid == 0)) return true;
            float2 d = b.xz - a.xz, r = a.xz - avoid.xz;
            float dot = math.dot(r, d);
            if (dot >= 0) return true;
            return math.lengthsq(r + d * math.min(1f, -dot / math.lengthsq(d))) >= radius * radius;
        }

        struct ProfileSample
        {
            public int2 point;
            public int from, deck, slice;
        }

        [BurstCompile]
        struct Search : IJob
        {
            [ReadOnly] public Road road;
            public NativeList<Visit> visits;
            public NativeHashMap<int4, float> best;
            public NativeList<int> heap;
            public NativeList<Link> path;
            public NativeReference<int> result;
            public NativeArray<ProfileSample> profiles;
            public int slice;
            public FixedList512Bytes<float3> goals;
            public float3 departure, avoid;
            public int3 damaged;
            public int4 start;
            public bool refining, recovery, pickup;
            public int budget, entryHeading;

            public void Execute()
            {
                if (visits.Length == 0) Push(start, -1, 0);
                while (heap.Length != 0 && budget > 0)
                {
                    if (visits.Length >= MaxVisits) { heap.Clear(); return; }
                    int index = Pop();
                    var node = visits[index];
                    budget--;
                    if (node.cost > best[node.p]) continue;
                    if (index == 0 && entryHeading != Wide)
                    {
                        // Only an aligned first step is legal without turning
                        // clearance. Subsequent steps use the usual pivot tests.
                        int4 q = node.p;
                        q.w = entryHeading;
                        if (!road.StepMask(q.xz, entryHeading, ref q.y)) continue;
                        q.xz += Dir(entryHeading);
                        if (!road.StepMask(q.xz, entryHeading, ref q.y)) continue;
                        q.xz += Dir(entryHeading);
                        if (Away(departure, World(q), avoid, 8.5f))
                            Push(q, index, 1, entryHeading);
                        continue;
                    }
                    if (node.p.w != Wide)
                    {
                        Narrow(index, node);
                        continue;
                    }
                    float d = DistanceToGoal(World(node.p), out int zone);
                    if (d <= (zone < 0 ? 4 : 10))
                    {
                        result.Value = zone;
                        Finish(index);
                        heap.Clear();
                        return;
                    }
                    if (!Expand(index, node, 3) && refining) Expand(index, node, 1);
                }
            }

            float DistanceToGoal(float3 point, out int zone)
            {
                zone = -1;
                if (!recovery) return math.distance(goals[0], point);
                float d = float.MaxValue;
                for (int i = pickup ? 1 : 0; i < goals.Length; i++)
                {
                    float3 target = goals[i];
                    if (target.x < 0 || target.z < 0 || target.x >= road.width || target.z >= road.depth) continue;
                    // A retreat can end just short of the normal 25 m regroup
                    // radius. A seated driver can still return to the pad.
                    // Pickup searches skip home and never recruit for this.
                    if (math.distancesq(target, departure) < (i == 0 ? 144f : pickup ? 225f : 400f)) continue;
                    float next = math.distancesq(target, point);
                    if (next >= d) continue;
                    d = next;
                    zone = i - 1;
                }
                return math.sqrt(d);
            }

            bool Expand(int index, Visit node, int step)
            {
                int4 p = node.p;
                float3 a = index == 0 ? departure : World(p);
                bool open = true;
                budget -= step == 3 ? 12 : 6;
                for (int h = 0; h < 8; h++)
                {
                    int2 dir = Dir(h);
                    int4 q = p;
                    q.xz += dir * (2 * step);
                    float3 b = World(q);
                    if (!Away(a, b, avoid, 8.5f)) continue;
                    if (!road.Lane(a, b, damaged, out int y, profiles, slice))
                    {
                        open = false;
                        if (step == 1) Enter(index, node, h, dir);
                        continue;
                    }
                    if (step == 1 && (h & 1) != 0) continue;
                    q.y = y;
                    float cost = node.cost + step * ((h&1) == 0 ? 1f : 1.414214f) + math.abs(y - p.y) * .4f;
                    if (index != 0 && math.any(math.sign((float2)(p.xz - visits[node.parent].p.xz)) != dir)) cost += 1.1f;
                    Push(q, index, cost);
                }
                return open;
            }

            // A narrow approach can be centred on a grid line or half a block
            // to either side. From here the heading is part of the search key.
            void Enter(int index, Visit node, int h, int2 dir)
            {
                int4 p = node.p;
                int y = p.y;
                if (!road.Profile(p.x / 2, p.z / 2, ref y)) return;
                int2 side = (h & 1) == 0 ? new int2(-dir.y, dir.x) : new int2(0, 1);
                budget -= 4;
                for (int i = -1; i <= 1; i++)
                {
                    int4 q = p;
                    q.w = h;
                    q.xz += side * i;
                    if (!road.StepMask(q.xz, h, ref q.y)) continue;
                    q.xz += dir;
                    if (!road.StepMask(q.xz, h, ref q.y)) continue;
                    q.xz += dir;
                    Push(q, index, node.cost + 4f + math.abs(i) * .2f, h, side * i);
                }
            }

            void Narrow(int index, Visit node)
            {
                int4 p = node.p;
                int h = p.w;
                int2 centre = (p.xz + 1) >> 1;
                int y = p.y;
                budget -= 4;
                if (road.Profile(centre.x, centre.y, ref y) && math.abs(y - p.y) <= 1)
                {
                    // Link the last half-step directly to the wide landing.
                    int4 wide = new int4(centre.x * 2, y, centre.y * 2, Wide);
                    Push(wide, node.parent, node.cost, node.heading, p.xz - wide.xz);
                    return;
                }

                for (int turn = -3; turn <= 3; turn++)
                {
                    int heading = (h + turn)&7;
                    int4 q = p;
                    if (turn != 0 && !road.Pivot(p.xz, y, h, heading)) continue;
                    if (!road.StepMask(p.xz, heading, ref q.y)) continue;
                    q.w = heading;
                    q.xz += Dir(heading);
                    if (!Away(World(p), World(q), avoid, 8.5f)) continue;
                    float cost = node.cost + ((heading&1) == 0 ? .5f : .707107f) + math.abs(turn) * 1.8f;
                    Push(q, index, cost, heading);
                }
            }

            // Store the reverse chain. Collinear half-steps form one physical
            // manoeuvre. Never smooth across a tested pivot or an apron.
            void Finish(int index)
            {
                while (index >= 0)
                {
                    Visit last = visits[index];
                    int h = last.heading;
                    Link link = new Link { point = World(last.p), heading = h, pivot = last.p.w != Wide };
                    if (h != Wide)
                    {
                        link.exit = link.point;
                        if (last.p.w == Wide) link.exit.xz += .5f * (float2)last.offset;
                        while (visits[last.parent].p.w == h) last = visits[last.parent];
                        link.entry = World(visits[last.parent].p);
                        if (visits[last.parent].p.w == Wide) link.entry.xz += .5f * (float2)last.offset;
                    }
                    path.Add(link);
                    index = last.parent;
                }
            }

            void Push(int4 p, int parent, float cost, int heading = Wide, int2 offset = default)
            {
                if (visits.Length >= MaxVisits || (best.TryGetValue(p, out float old) && old <= cost)) return;
                best[p] = cost;
                float rank = cost + 1.15f * DistanceToGoal(World(p), out _);
                int id = visits.Length;
                visits.Add(new Visit { p = p, parent = parent, cost = cost, rank = rank, heading = heading, offset = offset });
                int i = heap.Length;
                heap.Add(id);
                while (i > 0)
                {
                    int up = (i - 1) / 2;
                    if (visits[heap[up]].rank <= rank) break;
                    heap[i] = heap[up];
                    i = up;
                }
                heap[i] = id;
            }

            int Pop()
            {
                int first = heap[0], last = heap[heap.Length - 1];
                heap.RemoveAt(heap.Length - 1);
                if (heap.Length == 0) return first;
                int i = 0;
                while (2 * i + 1 < heap.Length)
                {
                    int child = 2 * i + 1;
                    if (child + 1 < heap.Length && visits[heap[child + 1]].rank < visits[heap[child]].rank) child++;
                    if (visits[last].rank <= visits[heap[child]].rank) break;
                    heap[i] = heap[child];
                    i = child;
                }
                heap[i] = last;
                return first;
            }
        }
    }
}
