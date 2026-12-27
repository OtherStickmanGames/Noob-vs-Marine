// Unity Pipeline script eval in a fresh Game scene, before joining a team. Takes about 40 seconds.
// Checks shots, poses and visibility of one bot at each distance, then the cost of a distant crowd.
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Profiling;
using Legacy.Voxel;
using System;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;

var log = new StringBuilder();
var game = GameManager.Single;
float started = Time.realtimeSinceStartup;
void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why + "\n" + log); }
Check(Application.isPlaying && game && !game.player, "Use a fresh match.");
async Task Tick()
{
    int frame = Time.frameCount;
    do
    {
        await Task.Yield();
        Check(Application.isPlaying && game && Time.realtimeSinceStartup - started < 75, "Interrupted.");
    } while (frame == Time.frameCount);
}
while (!game.mapGenerated || !game.MainCamera || game.allPlayers.Count < 12) await Tick();
for (int i = 0; i < 30; i++) await Tick();

const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
var type = typeof(Character).Assembly.GetType("CharacterDetail");
var detail = (MonoBehaviour)WorldGeneratorInit.Inst.GetComponent(type);
var bodies = (System.Collections.IList)type.GetField("bodies", any).GetValue(detail);
object BodyOf(Character a) { foreach (var b in bodies) if (object.ReferenceEquals(b.GetType().GetField("actor").GetValue(b), a)) return b; return null; }
string LevelOf(Character a) { var b = BodyOf(a); return b == null ? "none" : b.GetType().GetField("level").GetValue(b).ToString(); }

var view = game.MainCamera.transform;
var brain = game.MainCamera.GetComponent<Cinemachine.CinemachineBrain>();
brain.enabled = false;
float near = WorldGeneratorInit.Inst.DrawDistanceController.CharacterDistance, fog = RenderSettings.fogEndDistance;
log.AppendLine($"tracked={bodies.Count} near={near} fogEnd={fog} fov={game.MainCamera.fieldOfView}");

// One bot of each model stands still and fires while the camera backs off.
foreach (var team in new[] { Character.Team.One, Character.Team.Two })
{
    var actor = game.allPlayers.First(a => a && a.team == team && !a.IsAnig && !a.IsStun && !Legacy.Vehicles.VehicleSeat.For(a));
    actor.GetComponent<PathfinderAgent>().enabled = false;
    var animator = actor.GetComponentInChildren<Animator>();
    var hand = actor.RightHandBone;
    int shots = 0;
    Action count = () => shots++;
    actor.onShot += count;
    foreach (float step in new[] { 15f, near + 15f, near * 2 + 15f, -15f })
    {
        // The quality tier may change the fog during the check.
        near = WorldGeneratorInit.Inst.DrawDistanceController.CharacterDistance;
        fog = RenderSettings.fogEndDistance;
        float distance = step < 0 ? fog + 15f : Mathf.Min(step, fog - 10f);
        actor.shotRay = new Ray(actor.transform.position + Vector3.up * 40, Vector3.up);
        for (int i = 0; i < 25; i++) { actor.IsShot = true; Place(); await Tick(); }
        shots = 0;
        int poses = 0, frames = 0, off = 0, disabled = 0;
        var last = hand.localRotation;
        float end = Time.time + 1.5f, began = Time.time;
        while (Time.time < end)
        {
            actor.IsShot = true;
            Place();
            await Tick();
            if (!actor || actor.IsAnig || actor.IsStun) break;
            frames++;
            if (hand.localRotation != last) poses++;
            last = hand.localRotation;
            if (!animator.enabled) disabled++;
            if (actor.GetComponentInChildren<SkinnedMeshRenderer>().forceRenderingOff) off++;
        }
        log.AppendLine($"{team} {distance:F0}m {LevelOf(actor)}: shots/s={shots / (Time.time - began):F1} poses={poses}/{frames} hidden={off} pausedSeen={disabled} speed={animator.speed}");
        string level = LevelOf(actor);
        bool interrupted = !actor || actor.IsAnig || actor.IsStun;
        Check(interrupted || shots > 1, "The bot stopped shooting.");
        Check(interrupted || poses > 0, "Shots leave a stale pose.");
        Check(interrupted || level == (distance <= near ? "Full" : distance < fog ? "Reduced" : "Hidden"), "Wrong level " + level);
        void Place()
        {
            view.position = actor.transform.position + new Vector3(0, 1.5f + distance * .1f, -distance);
            view.LookAt(actor.transform.position + Vector3.up);
        }
    }
    // Nobody shoots beyond the fog: the bones must rest.
    actor.IsShot = false;
    for (int i = 0; i < 40; i++) await Tick();
    int moved = 0; var rest = hand.localRotation;
    for (int i = 0; i < 30; i++) { await Tick(); if (hand.localRotation != rest) moved++; rest = hand.localRotation; }
    log.AppendLine($"{team} idle beyond fog {LevelOf(actor)}: culling={animator.cullingMode} poses={moved}/30");
    Check(!actor || actor.IsAnig || actor.IsStun || moved == 0, "Hidden bones still move.");
    actor.onShot -= count;
    actor.GetComponent<PathfinderAgent>().enabled = true;
}

// Cost of the same distant crowd with the feature on and off, alternating to cancel out drift.
var names = new[] { "PreLateUpdate.DirectorUpdateAnimationBegin", "PreLateUpdate.DirectorUpdateAnimationEnd", "PostLateUpdate.UpdateAllSkinnedMeshes" };
foreach (float distance in new[] { near + 25f, fog + 60f })
{
    var sum = new double[2]; var own = new double[2]; var n = new int[2]; var reduced = 0;
    var recorders = names.Select(x => ProfilerRecorder.StartNew(ProfilerCategory.Internal, x)).ToArray();
    if (!recorders.All(r => r.Valid)) { foreach (var r in recorders) r.Dispose(); recorders = names.Select(x => ProfilerRecorder.StartNew(new ProfilerCategory("PlayerLoop"), x)).ToArray(); }
    for (int round = 0; round < 6; round++)
    {
        int on = round & 1;
        detail.enabled = on == 1;
        // The component forgets everyone when disabled.
        if (on == 1) foreach (var a in game.allPlayers) if (a) type.GetMethod("Track", any).Invoke(detail, new object[] { a });
        for (int i = 0; i < 70; i++)
        {
            var center = game.allPlayers.Where(a => a).Aggregate(Vector3.zero, (s, a) => s + a.transform.position) / game.allPlayers.Count;
            view.position = center + new Vector3(0, distance, 0);
            view.rotation = Quaternion.Euler(90, 0, 0);
            await Tick();
            if (i < 10) continue;
            foreach (var r in recorders) sum[on] += r.LastValue / 1e6;
            n[on]++;
        }
        if (on == 1) reduced = game.allPlayers.Count(a => LevelOf(a) != "Full");
    }
    foreach (var r in recorders) r.Dispose();
    log.AppendLine($"crowd from {distance:F0}m: animation+skinning off={sum[0] / n[0]:F2}ms on={sum[1] / n[1]:F2}ms, simplified {reduced}/{game.allPlayers.Count}");
}
brain.enabled = true;
return log.ToString();
