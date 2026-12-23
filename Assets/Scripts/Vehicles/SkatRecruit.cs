using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Owns only the walk to an empty driver's seat. The seat owns the animation
    // and the driver takes over when boarding has finished.
    internal sealed class SkatRecruit
    {
        static readonly ProfilerMarker ApproachMarker = new("Skat.Recruit.Approach");
        static readonly ProfilerMarker FindDriverMarker = new("Skat.Recruit.FindDriver");

        const float Range = 35f;
        const float Arrival = .65f;
        readonly SkatCraft craft;
        readonly SkatWalk walk = new SkatWalk();
        PathfinderAgent agent;
        MoveComponent motor;
        Character skipped;
        Vector3 entry, corner;
        bool roundingHull, remote;
        float nextSearch, retryAt, deadline, progressAt, remaining, health;

        public SkatRecruit(SkatCraft craft) => this.craft = craft;
        public Character Candidate => agent ? agent.character : null;

        public void Tick(bool waitForPlayer)
        {
            if (!craft || !craft.isActiveAndEnabled || !GameManager.Single || GameManager.Single.GameComplete ||
                craft.Occupied || craft.Stuck || !craft.Body.CanDrive || !craft.Driver.AvailableToBot || craft.Motor.Speed > .5f)
            {
                Cancel();
                return;
            }
            if (SkatCraft.InputBlocked) return;
            if (!agent)
            {
                // A destroyed candidate can take the motor with it while a local
                // navigation window is still allocated.
                if (!ReferenceEquals(agent, null)) Cancel();
                if (Time.time < nextSearch) return;
                nextSearch = Time.time + .35f;
                // Infantry can leave the spawn area before team selection. If
                // no dispatch is possible, accept an ally already near the pad.
                if (craft.Pilot.Remote && (craft.transform.position - craft.Pilot.Home).sqrMagnitude <= 12f * 12f)
                    FindDriver(true);
                if (!agent) FindDriver(false);
                if (!agent) return;
            }

            using var sample = ApproachMarker.Auto();
            var actor = Candidate;
            if (!actor || !actor.isActiveAndEnabled || actor.IsStun || actor.IsAnig || actor.grenkaThrowing ||
                !motor || motor.Sleep || !motor.isActiveAndEnabled || !actor.characterController ||
                !actor.characterController.enabled || VehicleSeat.For(actor) || actor.IsShot || !actor.healthComponent ||
                actor.healthComponent.Value < health || Time.time >= deadline)
            {
                Skip(actor);
                return;
            }
            if (remote)
            {
                var state = walk.Approach(craft, actor, motor, out entry);
                if (state == RouteState.Running) return;
                if (state != RouteState.Found) { Skip(actor); return; }
                walk.Reset();
                remote = false;
                progressAt = Time.time;
                deadline = Time.time + 8f;
            }
            // The live field changes as soon as a block is removed, before the
            // corresponding chunk collider is replaced. Recheck both legs.
            if (!motor.HasFooting || (craft.Driver.EntryPoint(entry) - entry).sqrMagnitude > 1f ||
                !SkatCompanion.ClearApproach(actor, motor, roundingHull ? corner : entry) ||
                (roundingHull && !SkatCompanion.ClearApproach(actor, motor, entry, corner)))
            {
                Skip(actor);
                return;
            }

            var delta = (roundingHull ? corner : entry) - actor.transform.position;
            delta.y = 0;
            float distance = delta.magnitude;
            // The first infantry wave can leave the base while the player is
            // still dropping. Wait beside the vehicle, leaving both seats free.
            if (waitForPlayer && !roundingHull && distance <= 3f)
            {
                motor.Brake();
                deadline = Time.time + 8f;
                progressAt = Time.time;
                return;
            }
            if (distance < remaining - .2f)
            {
                remaining = distance;
                progressAt = Time.time;
            }
            if (Time.time - progressAt > .8f)
            {
                Skip(actor);
                return;
            }

            if (roundingHull && distance <= Arrival && SkatCompanion.ClearApproach(actor, motor, entry))
            {
                roundingHull = false;
                remaining = float.PositiveInfinity;
                delta = entry - actor.transform.position;
                delta.y = 0;
                distance = delta.magnitude;
                if (waitForPlayer) return;
            }
            if (!roundingHull && distance <= Arrival)
            {
                // Restore the agent first. VehicleSeat remembers whether it should
                // resume pedestrian navigation on cancellation or dismount.
                Cancel();
                if (!craft.Driver.TryEnter(actor)) Skip(actor);
                return;
            }
            motor.MoveLimit = distance;
            motor.Movenment = new Vector2(delta.x, delta.z).normalized;
        }

        void FindDriver(bool dispatch)
        {
            using var sample = FindDriverMarker.Auto();
            float shortest = float.PositiveInfinity;
            var hull = craft.transform;
            // Dispatch a single infantryman from his own drop zone only while
            // the distant vehicle is still parked at home. Field pickups stay local.
            remote = dispatch;
            var centre = remote ? craft.Pilot.InfantrySpawn : hull.position;
            float range = remote ? BotSpawnPoints.Radius + 6f : Range;
            foreach (var actor in GameManager.Single.allPlayers)
            {
                if (!actor || actor.team != craft.Team || actor.IsShot ||
                    (actor == skipped && Time.time < retryAt) ||
                    Vector3.ProjectOnPlane(actor.transform.position - centre, Vector3.up).sqrMagnitude > range * range ||
                    !actor.TryGetComponent(out PathfinderAgent bot) || !bot.isActiveAndEnabled ||
                    bot.character != actor || !actor.TryGetComponent(out MoveComponent movement) ||
                    !SkatCompanion.OnFoot(actor, movement)) continue;

                var from = actor.transform.position;
                if (remote)
                {
                    float distance = (from - hull.position).sqrMagnitude;
                    if (distance >= shortest) continue;
                    shortest = distance;
                    agent = bot;
                    motor = movement;
                    roundingHull = false;
                    continue;
                }
                var near = craft.Driver.EntryPoint(from);
                var far = craft.Driver.EntryPoint(2f * hull.position - near);
                for (int i = 0; i < 2; i++)
                {
                    if (i == 1 && near == far) break;
                    var door = i == 0 ? near : far;
                    float length = Vector3.Distance(from, door);
                    if (length >= shortest) continue;
                    bool detour = !SkatCompanion.ClearApproach(actor, movement, door);
                    var via = Vector3.zero;
                    if (detour)
                    {
                        // The infantry field does not contain moving vehicles. Try
                        // one corner outside the 3 x 6 hull, including body clearance.
                        float side = Mathf.Sign(hull.InverseTransformPoint(door).x);
                        float end = Mathf.Sign(hull.InverseTransformPoint(from).z);
                        via = hull.TransformPoint(side * 3f, -.5f, end * 4.25f);
                        via.y = Mathf.Round(from.y);
                        length = Vector3.Distance(from, via) + Vector3.Distance(via, door);
                        if (length >= shortest || !SkatCompanion.ClearApproach(actor, movement, via) ||
                            !SkatCompanion.ClearApproach(actor, movement, door, via)) continue;
                    }
                    shortest = length;
                    agent = bot;
                    motor = movement;
                    entry = door;
                    roundingHull = detour;
                    corner = via;
                }
            }
            if (!agent) return;
            // PathfinderAgent.OnDisable releases reservations and pending searches.
            // Keep MoveComponent active for footsteps, gravity and collisions.
            agent.enabled = false;
            motor.Jump = false;
            health = Candidate.healthComponent.Value;
            remaining = float.PositiveInfinity;
            progressAt = Time.time;
            deadline = Time.time + (remote ? 30f : 8f);
        }

        void Skip(Character actor)
        {
            skipped = actor;
            retryAt = Time.time + 2f;
            Cancel();
        }

        public void Cancel()
        {
            walk.Reset();
            if (motor)
            {
                motor.Brake();
                motor.MoveLimit = float.PositiveInfinity;
            }
            if (agent) agent.enabled = true;
            agent = null;
            motor = null;
        }
    }
}
