using Legacy.Voxel;
using UnityEngine;

namespace Legacy.Vehicles
{
    public enum SkatOrder { None, Advance, Patrol, Support, Defend, Regroup }

    // Drivers choose a region, not an individual. Counts are sampled once per
    // second, and route repairs are independent of tactical decisions.
    internal sealed class SkatOrders
    {
        readonly SkatArena arena;
        readonly SkatCraft craft;
        readonly int opening;
        readonly float[] visited, blocked;
        readonly int[] allies, opponents;
        int active = -1, supportRuns;
        Vector3? recoveryStop;
        float reviewAt, committedUntil, alertUntil, defenseRetry, returnRetry;
        public SkatOrder Current { get; private set; }
        public int Issued { get; private set; }
        public Vector3 Goal => recoveryStop ?? (Current switch
        {
            SkatOrder.Defend => arena.Defense,
            SkatOrder.Regroup => craft.Pilot.Home - Vector3.up * SkatMotor.Clearance,
            _ => arena.Zones[active < 0 ? opening : active]
        });

        public SkatOrders(SkatCraft craft, SkatArena arena)
        {
            this.craft = craft;
            this.arena = arena;
            int n = arena.Zones.Length;
            // Gorge zones already start in the corridor of this depot. On
            // Glacier keep the nearer squad on the cave side and split the bays.
            opening = arena.Style switch
            {
                MapTerrainStyle.NoVariantsGorge => 0,
                MapTerrainStyle.ColdGlacier => !arena.Remote ? 4 : arena.Slot == 2 ? 1 : 0,
                _ => arena.Slot % n
            };
            visited = new float[n];
            blocked = new float[n];
            allies = new int[n];
            opponents = new int[n];
        }

        public void Reset()
        {
            recoveryStop = null;
            active = -1;
            supportRuns = 0;
            Current = SkatOrder.None;
            committedUntil = reviewAt = alertUntil = 0;
        }

        public void Reject()
        {
            if (active >= 0) blocked[active] = Time.time + 25;
            if (Current == SkatOrder.Defend) defenseRetry = Time.time + 12;
            if (Current == SkatOrder.Regroup) returnRetry = Time.time + 12;
            Reset();
        }

        void Observe()
        {
            System.Array.Clear(allies, 0, allies.Length);
            System.Array.Clear(opponents, 0, opponents.Length);
            int intruders = 0;
            foreach (var actor in GameManager.Single.allPlayers)
            {
                if (!actor || !actor.isActiveAndEnabled || actor.IsAnig || actor.IsStun ||
                    actor == craft.Driver.Occupant || actor == craft.Operator.Occupant) continue;
                if ((!actor.characterController || !actor.characterController.isGrounded) && !VehicleSeat.For(actor)) continue;
                var pos = actor.transform.position;
                bool friendly = actor.team == craft.Team;
                float radius = Current == SkatOrder.Defend ? 65 : 55;
                if (!friendly && (pos - arena.Spawn).sqrMagnitude < radius * radius) intruders++;
                int nearest = -1;
                float range = 46f * 46;
                for (int i = 0; i < arena.Zones.Length; i++)
                {
                    var delta = pos - arena.Zones[i];
                    if (Mathf.Abs(delta.y) > 6 || delta.sqrMagnitude >= range) continue;
                    nearest = i;
                    range = delta.sqrMagnitude;
                }
                if (nearest >= 0)
                {
                    if (friendly) allies[nearest]++;
                    else opponents[nearest]++;
                }
            }
            // Do not reverse course when someone briefly leaves the ground.
            if (intruders >= 2) alertUntil = Time.time + 4;
        }

        bool Contested(int i) => opponents[i] > 0 && allies[i] > 0;
        float Pressure(int i) => Contested(i)
            ? 35 + Mathf.Min(5, opponents[i]) * 6 - Mathf.Min(6, allies[i]) * 2
            : Mathf.Min(3, opponents[i]) * 4;

        // Zone indices can differ by depot. Compare actual destinations instead.
        bool Assigned(Vector3 point, bool defenseOnly = false)
        {
            for (int i = 0; i < SkatFleet.Count; i++)
            {
                var other = SkatFleet.At(i);
                if (!other || other == craft || other.Team != craft.Team || !other.Pilot.Driving ||
                    other.Driver.Exiting || other.Pilot.Order == SkatOrder.None ||
                    (defenseOnly && other.Pilot.Order != SkatOrder.Defend)) continue;
                if ((point - other.Pilot.Destination).sqrMagnitude < 20f * 20f) return true;
            }
            return false;
        }

        public bool Choose(bool arrived, bool stuck)
        {
            float now = Time.time;
            if (now < reviewAt) return false;
            reviewAt = now + 1;
            Observe();
            if (stuck && Current != SkatOrder.Regroup && CanReturn())
            {
                if (active >= 0) blocked[active] = now + 20;
                defenseRetry = now + 8;
                return Assign(-1, SkatOrder.Regroup);
            }
            if (now < alertUntil && now >= defenseRetry)
            {
                if (Current == SkatOrder.Defend) return false;
                if (!Assigned(arena.Defense, true)) return Assign(-1, SkatOrder.Defend);
            }
            if (Current == SkatOrder.Regroup && !arrived) return false;
            bool fresh = Current == SkatOrder.None;
            bool released = Current == SkatOrder.Defend || Current == SkatOrder.Regroup;
            if (!fresh && !arrived && now < committedUntil) return false;

            int selected = -1;
            float best = float.NegativeInfinity;
            for (int i = 0; i < arena.Zones.Length; i++)
            {
                if (i == active || now < blocked[i]) continue;
                float distance = Vector3.Distance(craft.transform.position, arena.Zones[i]);
                if (distance < 15) continue;
                // Prefer an unvisited flank to following a crowded infantry lane.
                float recent = visited[i] > 0 ? Mathf.Max(0, 42 - (now - visited[i])) : 0;
                float score = Pressure(i) - distance * .075f - recent;
                if (!Contested(i))
                {
                    score -= Mathf.Min(allies[i], 8) * 2;
                    if (arrived && supportRuns >= 2 && recent == 0) score += 72;
                }
                if (fresh && i == opening) score += 30;
                if (Assigned(arena.Zones[i])) score -= 55;
                if (score <= best) continue;
                // The map may be heavily cratered. Reject missing destination
                // surfaces before committing a moving crew to a new task.
                if (!CanStop(i)) { blocked[i] = now + 8; continue; }
                selected = i;
                best = score;
            }
            if (selected < 0) return (fresh || arrived || released) && CanReturn() &&
                Assign(-1, SkatOrder.Regroup);
            // A new engagement can interrupt a patrol, but small changes in the
            // number of nearby characters should not make the driver oscillate.
            if (!fresh && !released && !arrived &&
                (!Contested(selected) || Pressure(selected) < Pressure(active) + 12)) return false;
            return Assign(selected, Contested(selected) ? SkatOrder.Support :
                fresh && selected == opening ? SkatOrder.Advance : SkatOrder.Patrol);
        }

        bool CanReturn() => Time.time >= returnRetry &&
            (craft.transform.position - craft.Pilot.Home).sqrMagnitude > 25 * 25;

        // Last chance after a long standstill. Rate every reachable cell against
        // all zones together, including cells beside a destroyed drop-off. A
        // temporary tactical rejection must not hide the only surviving road.
        internal float RecoveryDistance(Vector3 start, Vector3 point, out int zone)
        {
            var home = craft.Pilot.Home - Vector3.up * SkatMotor.Clearance;
            zone = -1;
            float best = (start - home).sqrMagnitude > 25 * 25
                ? (point - home).sqrMagnitude : float.PositiveInfinity;
            for (int i = 0; i < arena.Zones.Length; i++)
            {
                var goal = arena.Zones[i];
                if ((goal - start).sqrMagnitude < 20 * 20) continue;
                float distance = (point - goal).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                zone = i;
            }
            return Mathf.Sqrt(best);
        }

        internal void AcceptRecovery(int zone, Vector3 stop)
        {
            if (zone >= 0) blocked[zone] = 0;
            Assign(zone, zone < 0 ? SkatOrder.Regroup : Contested(zone) ? SkatOrder.Support : SkatOrder.Patrol);
            // A repair of the route must still lead to the surviving landing.
            recoveryStop = stop;
        }

        bool CanStop(int index)
        {
            var field = Pathfinder.Single.Navigator.field;
            var start = Vector3Int.RoundToInt(craft.transform.position - Vector3.up * SkatMotor.Clearance);
            for (int i = 0; i < 3; i++)
                if (SkatRoute.HasDropOff(field, start, Approach(arena.Zones[index], index, i))) return true;
            return false;
        }

        bool Assign(int index, SkatOrder order)
        {
            recoveryStop = null;
            if (active >= 0) visited[active] = Time.time;
            active = index;
            Current = order;
            supportRuns = order == SkatOrder.Support ? supportRuns + 1 : 0;
            Issued++;
            committedUntil = Time.time + 8;
            return true;
        }

        public Vector3 Approach(int attempt) => Approach(Goal, active, attempt);

        Vector3 Approach(Vector3 destination, int index, int attempt)
        {
            if (attempt == 0) return destination;
            if (arena.Style == MapTerrainStyle.DesertCanyonConfrontation && index == 0)
                return destination + arena.Facing * (attempt == 1 ? Vector3.left * 10 : Vector3.back * 27);
            // Vary along the galleries rather than placing alternates inside rock.
            var offset = arena.Style == MapTerrainStyle.NoVariantsGorge ? Vector3.forward : Vector3.right;
            return destination + offset * (attempt == 1 ? 10 : -10);
        }
    }
}
