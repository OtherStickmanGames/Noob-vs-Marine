// Fresh Jungle Shrine (7) in Play Mode, before choosing a team.
// Keep 1, 2 or 6 searches in flight. SkatFleet.LateUpdate runs the real batch.
using UnityEngine;
using Legacy.Vehicles;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;

var g = GameManager.Single;
var w = WorldGeneratorInit.Inst;
if (!Application.isPlaying || WorldGeneratorInit.MapIdx != 7 || !g || g.player || !w || g.GameComplete)
    throw new System.Exception("Expected a fresh Jungle Shrine in Play Mode.");
var started = Time.realtimeSinceStartup;
async Task Tick()
{
    if (!Application.isPlaying || !g || g.player || g.GameComplete || Time.realtimeSinceStartup - started > 180)
        throw new System.Exception("Route budget diagnostic interrupted.");
    await Task.Yield();
}
while (!g.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready) await Tick();
var map = w.maps[7];
if (SkatFleet.Count != 6)
{
    int old = map.vehiclesPerTeam;
    try { map.vehiclesPerTeam = 3; SkatFleet.Install(w, map, map.terrainStyle); }
    finally { map.vehiclesPerTeam = old; }
}
var slots = Enumerable.Range(0, 6).ToArray();
while (slots.Any(i => !SkatFleet.At(i))) await Tick();
var nav = Pathfinder.Single.Navigator;
var flags = BindingFlags.NonPublic | BindingFlags.Instance;
var field = typeof(SkatDriver).GetField("route", flags);
var type = field.FieldType;
var routes = slots.Select(i => field.GetValue(SkatFleet.At(i).Pilot)).ToArray();
var starts = slots.Select(i => SkatFleet.At(i).transform.position).ToArray();
var orders = typeof(SkatDriver).GetField("orders", flags);
var arena = orders.FieldType.GetField("arena", flags);
var zones = slots.Select(i => (Vector3[])arena.FieldType.GetField("Zones")
    .GetValue(arena.GetValue(orders.GetValue(SkatFleet.At(i).Pilot)))).ToArray();
var begin = routes.Select(r => (System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>)type.GetMethod("Begin")
    .CreateDelegate(typeof(System.Action<SurfaceNavigator,Vector3,Vector3,Vector3>), r)).ToArray();
var busy = routes.Select(r => (System.Func<bool>)type.GetProperty("Searching").GetMethod
    .CreateDelegate(typeof(System.Func<bool>), r)).ToArray();
var advance = routes.Select(r => (System.Action<SurfaceNavigator>)type.GetMethod("Advance")
    .CreateDelegate(typeof(System.Action<SurfaceNavigator>), r)).ToArray();
var queued = type.GetField("queued", flags);
var reset = type.GetMethod("Reset");
var batch = typeof(SkatFleet).GetProperty("Routes", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
var elapsed = (System.Func<double>)batch.GetType().GetProperty("LastMilliseconds").GetMethod
    .CreateDelegate(typeof(System.Func<double>), batch);
const int warmup = 24, frames = 240;
var results = new List<object>();
try
{
    foreach (int count in new[] { 1, 2, 6 })
    {
        var samples = new double[frames];
        var attempts = new int[count];
        int found = 0, failed = 0;
        for (int frame = -warmup; ; frame++)
        {
            int lastQueued = -1;
            for (int i = 0; i < count; i++)
            {
                if (busy[i]())
                {
                    advance[i](nav);
                    if (!busy[i]())
                    {
                        if (SkatFleet.At(i).Pilot.PointCount > 0) found++;
                        else failed++;
                    }
                }
                // Replace a completed search before the same LateUpdate. Drain
                // the last requests after sampling to check every result.
                if (!busy[i]() && frame < frames)
                {
                    var goal = zones[i][(i + attempts[i]++) % zones[i].Length];
                    begin[i](nav, starts[i], goal, Vector3.zero);
                    if (!busy[i]()) throw new System.Exception($"Route {i} rejected goal {goal}.");
                    advance[i](nav);
                }
                if (busy[i]())
                {
                    if (!(bool)queued.GetValue(routes[i])) throw new System.Exception("Missing route submission.");
                    lastQueued = i;
                }
            }
            if (lastQueued < 0) break;
            // LastMilliseconds retains the previous value on idle frames.
            // Read only after the batch actually released this frame's queue.
            do { await Tick(); } while ((bool)queued.GetValue(routes[lastQueued]));
            if (frame >= 0 && frame < frames) samples[frame] = elapsed();
        }
        System.Array.Sort(samples);
        results.Add(new {
            requests = count, frames, meanMs = samples.Average(),
            p95Ms = samples[Mathf.CeilToInt(.95f * frames) - 1],
            p99Ms = samples[Mathf.CeilToInt(.99f * frames) - 1],
            maxMs = samples[frames - 1], overBudget = samples.Count(ms => ms > .65),
            routes = attempts.Sum(), found, failed
        });
    }
    return new { map = 7, warmup, results };
}
finally { foreach (var r in routes) reset.Invoke(r, null); }
