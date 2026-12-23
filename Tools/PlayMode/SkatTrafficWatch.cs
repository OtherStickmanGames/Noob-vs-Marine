// Run once in a fresh Game scene in Play Mode before choosing a team (Pipeline script eval).
// Ordinary game AI, combat, pads and goals. Sample gameplay time, not rendering performance.
using Legacy.Vehicles;
using UnityEngine;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;

float seconds = 90, pace = 2;
var game = GameManager.Single;
if (!Application.isPlaying || !game || game.player || game.GameComplete || Time.timeScale <= 0)
    throw new System.Exception("Start in Play Mode before team selection.");
var flags = BindingFlags.NonPublic | BindingFlags.Instance;
var status = typeof(SkatDriver).GetField("meeting", flags);
var arrived = typeof(SkatDriver).GetField("arrivedAt", flags);
var blocked = typeof(SkatDriver).GetField("blockedAt", flags);
var route = typeof(SkatDriver).GetField("route", flags);
var visits = route.FieldType.GetField("visits", flags);
var profile = route.FieldType.GetMethod("Profile", BindingFlags.Static | BindingFlags.NonPublic);
string Road(SkatDriver pilot)
{
    var p = Vector3Int.RoundToInt(pilot.transform.position - Vector3.up * .55f);
    object[] args = { Pathfinder.Single.Navigator.field, p.x, p.z, p.y };
    return $"support={profile.Invoke(null,args)} nodes={((System.Collections.IList)visits.GetValue(route.GetValue(pilot))).Count}";
}
int size = (int)typeof(GameManager).GetField("teamSize", flags).GetValue(game);
float start = Time.realtimeSinceStartup;
while (!game.mapGenerated || !Pathfinder.Single || !Pathfinder.Single.Ready ||
       game.allPlayers.Count < size * 2 || SkatFleet.Count == 0 ||
       Enumerable.Range(0, SkatFleet.Count).Any(i => !SkatFleet.At(i)))
{
    if (Time.realtimeSinceStartup - start > 30) throw new System.Exception("Fleet not ready");
    await Task.Yield();
}
int n = SkatFleet.Count;
var last = new Vector3[n];
var driving = new bool[n];
var driven = new bool[n];
var still = new float[n];
var longest = new float[n];
var travelled = new float[n];
var plans = new int[n];
var pair = new float[n,n];
var peak = new float[n,n];
var exits = new List<string>();
var holds = new List<string>();
var agreements = new HashSet<object>();
var owners = new HashSet<int>();
float nearest = float.PositiveInfinity;
int encounters = 0;
string Tag(int i) => (i % 2 == 0 ? "A" : "B") + (i/2+1);
string Where(Vector3 p) => $"{p.x:F0}/{p.z:F0}";
var previous = Time.timeScale;
try
{
    UnityEngine.Object.FindFirstObjectByType<ChooseTeamLogic>().onTeamSelect.Invoke(Character.Team.One);
    UnityEngine.Object.FindFirstObjectByType<UI>().SendMessage("ChooseConfirm_Clicked");
    Time.timeScale = pace;
    float joined = Time.time, sample = joined, dt;
    while (game && !game.GameComplete && Time.time < joined + seconds)
    {
        await Task.Yield();
        if (!Application.isPlaying || !game || Time.timeScale <= 0 || WorldGeneratorInit.Inst == null)
            throw new System.Exception("Gameplay interrupted");
        dt = Time.time - sample;
        if (dt < .1f) continue;
        sample = Time.time;
        float t = sample - joined;
        for (int i = 0; i < n; i++)
        {
            var c = SkatFleet.At(i);
            bool active = c && c.Driver.Seated;
            if (active)
            {
                var pilot = c.Pilot;
                var pos = c.transform.position;
                var deal = status.GetValue(pilot);
                if (deal != null) agreements.Add(deal);
                owners.Add(c.Driver.Occupant.GetInstanceID());
                plans[i] = Mathf.Max(plans[i], pilot.PlanCount);
                if (driving[i]) travelled[i] += Vector3.Distance(pos, last[i]);
                if (c.Motor.Speed > 2) driven[i] = true;
                last[i] = pos;
                bool waiting = c.Body.CanDrive && c.Motor.Speed < .6f && (float)arrived.GetValue(pilot) == 0 &&
                    (pilot.OrdersIssued > 0 || deal != null);
                still[i] = waiting ? still[i] + dt : 0;
                longest[i] = Mathf.Max(longest[i], still[i]);
                if (still[i] >= 7 && still[i] - dt < 7)
                    holds.Add($"{Tag(i)} t{t:F0} {Where(pos)} {pilot.Order}->{Where(pilot.Destination)} #{pilot.PlanCount} traffic={(float)blocked.GetValue(pilot)>0} meeting={deal!=null} {Road(pilot)}");
            }
            else
            {
                if (driving[i])
                    exits.Add($"{Tag(i)} t{t:F0} {Where(last[i])} after {still[i]:F1}s " +
                        (!c || !c.Body.CanDrive ? "disabled" : c.Driver.Exiting ? "dismount" : "lost driver"));
                still[i] = 0;
            }
            driving[i] = active;
        }
        for (int i=0; i<n; i++)
        for (int j=i+1; j<n; j++)
        {
            float d = driving[i] && driving[j] ? Vector3.Distance(last[i], last[j]) : float.PositiveInfinity;
            nearest = Mathf.Min(nearest, d);
            if (d >= 16) { pair[i,j] = 0; continue; }
            if (pair[i,j] == 0) encounters++;
            pair[i,j] += dt;
            peak[i,j] = Mathf.Max(peak[i,j], Mathf.Min(pair[i,j], Mathf.Min(still[i], still[j])));
        }
    }
    return new { map = WorldGeneratorInit.MapIdx, duration = Time.time - joined, pace, slots = n,
        bots = size*2, drivers = owners.Count, departed = driven.Count(b=>b), encounters,
        nearest = float.IsInfinity(nearest) ? -1 : nearest, agreements = agreements.Count,
        mutualStop = peak.Cast<float>().Max(), holds, exits, complete = game.GameComplete,
        vehicles = Enumerable.Range(0,n).Select(i=>$"{Tag(i)} {travelled[i]:F0}b #{plans[i]} stop {longest[i]:F1}s").ToArray() };
}
finally { Time.timeScale = previous; }
