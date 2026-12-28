using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // After the normal bot decisions, before MoveComponent consumes its steering.
    [DefaultExecutionOrder(-5)]
    public sealed class SkatCompanion : MonoBehaviour
    {
        static readonly ProfilerMarker FindOperatorMarker = new("Skat.Companion.FindOperator");
        static readonly ProfilerMarker UpdateMarker = new("Skat.Companion.Update");
        static readonly ProfilerMarker ApproachMarker = new("Skat.Companion.Approach");

        const float Range = 35f;
        const float Stopped = .5f;
        SkatCraft craft;
        PathfinderAgent recruit;
        MoveComponent motor;
        Character driver;
        int hull;
        float health, deadline, bestDistance, lastProgress, blockedSince;

        public static event System.Action<SkatCraft> OnPlayerCalledCompanion;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            OnPlayerCalledCompanion = null;
        }

        public bool Approaching => recruit;

        public void Initialize(SkatCraft vehicle) => craft = vehicle;

        public bool Call()
        {
            var game = GameManager.Single;
            if (!isActiveAndEnabled || !craft || !craft.isActiveAndEnabled || craft.Stuck || Approaching ||
                !game || !game.player || game.GameComplete || GameManager.IsGameplayInputBlocked ||
                !craft.Driver.Seated || (craft.Driver.Occupant != game.player.Character && !craft.Pilot.Driving) ||
                !craft.Operator.AvailableToBot || !craft.Body.CanOperate || craft.Motor.Speed > Stopped)
                return false;

            using var sample = FindOperatorMarker.Auto();
            driver = craft.Driver.Occupant;
            bestDistance = float.PositiveInfinity;
            foreach (var actor in game.allPlayers)
            {
                if (!actor || actor.team != driver.team || actor == driver || actor.IsShot ||
                    (actor.transform.position - transform.position).sqrMagnitude > Range * Range ||
                    !actor.TryGetComponent(out PathfinderAgent agent) || !agent.isActiveAndEnabled ||
                    !actor.TryGetComponent(out MoveComponent movement) || !OnFoot(actor, movement)) continue;
                var entry = craft.Operator.EntryPoint(actor.transform.position);
                float distance = Vector3.Distance(entry, actor.transform.position);
                if (distance >= bestDistance || !ClearApproach(actor, movement, entry)) continue;
                bestDistance = distance;
                recruit = agent;
                motor = movement;
            }
            if (!recruit) return false;

            // OnDisable cancels the old route and releases its reservations. Keep
            // the normal controller, gravity and running animation in charge.
            recruit.enabled = false;
            health = recruit.character.healthComponent.Value;
            hull = craft.Body.Remaining;
            lastProgress = Time.time;
            deadline = Time.time + 8f;
            if (driver == game.player.Character)
                OnPlayerCalledCompanion?.Invoke(craft);
            return true;
        }

        internal static bool OnFoot(Character actor, MoveComponent movement) =>
            actor && actor.isActiveAndEnabled && !actor.IsAnig && !actor.IsStun &&
            !actor.grenkaThrowing && !VehicleSeat.For(actor) && actor.healthComponent &&
            actor.characterController && actor.characterController.enabled &&
            movement && movement.isActiveAndEnabled && !movement.Sleep && movement.HasFooting;

        internal static bool ClearApproach(Character actor, MoveComponent movement, Vector3 entry, Vector3? from = null)
        {
            if (!actor || !actor.characterController || !movement) return false;
            return ClearApproach(actor, PathfinderAgent.BodyFor(actor.characterController, movement), entry, from);
        }

        internal static bool ClearApproach(Character actor, in NavBody body, Vector3 entry, Vector3? from = null)
        {
            var planner = Pathfinder.Single;
            if (!planner || !planner.Ready || !actor || !actor.characterController) return false;
            var controller = actor.characterController;
            var feet = from ?? actor.transform.position;
            if (!from.HasValue)
                feet.y = Mathf.Round(feet.y + controller.center.y * actor.transform.lossyScale.y - body.height * .5f);
            if (Mathf.Abs(entry.y - feet.y) > 1.4f) return false;
            entry.y = feet.y;
            // The navigation field knows about fresh holes even before the chunk
            // collider is rebuilt. Moving hulls are checked separately.
            if (!planner.Navigator.field.Walk(feet, entry, body)) return false;
            var delta = entry - feet;
            return delta.sqrMagnitude < .001f || !Physics.CapsuleCast(
                feet + Vector3.up * body.radius, feet + Vector3.up * (body.height - body.radius),
                body.radius, delta.normalized, delta.magnitude, 1 << 2, QueryTriggerInteraction.Ignore);
        }

        void Update()
        {
            if (!craft || !craft.isActiveAndEnabled || !GameManager.Single || GameManager.Single.GameComplete)
            {
                Cancel();
                return;
            }
            if (Time.deltaTime <= 0 || GameManager.IsGameplayInputBlocked) return;
            using var sample = UpdateMarker.Auto();
            if (Approaching) Approach();
            else CheckExit();
        }

        bool Interrupted(Character actor) =>
            craft.Stuck || !craft.Driver.Seated || craft.Driver.Occupant != driver || !craft.Body.CanOperate ||
            craft.Motor.Speed > Stopped || craft.Body.Remaining < hull || !actor.healthComponent ||
            actor.healthComponent.Value < health || Time.time >= deadline;

        void Approach()
        {
            using var sample = ApproachMarker.Auto();
            var actor = recruit.character;
            if (!OnFoot(actor, motor) || Interrupted(actor) || !craft.CanBoard(actor, craft.Operator))
            {
                Cancel();
                return;
            }

            var entry = craft.Operator.EntryPoint(actor.transform.position);
            var delta = entry - actor.transform.position;
            delta.y = 0;
            float distance = delta.magnitude;
            if (distance < bestDistance - .2f)
            {
                bestDistance = distance;
                lastProgress = Time.time;
            }
            if (Time.time - lastProgress > .7f || !ClearApproach(actor, motor, entry))
            {
                Cancel();
                return;
            }
            if (distance <= .7f)
            {
                // Restore the agent first so VehicleSeat remembers to resume it
                // after dismount. If the last landing check fails, AI resumes now.
                Cancel();
                craft.Operator.TryEnter(actor);
                return;
            }
            motor.MoveLimit = distance;
            motor.Movenment = new Vector2(delta.x, delta.z).normalized;
        }

        void CheckExit()
        {
            var seat = craft.Operator;
            var actor = seat.Occupant;
            if (!actor || seat.Exiting || !actor.TryGetComponent<PathfinderAgent>(out _) ||
                (seat.Boarding ? !Interrupted(actor) : craft.Driver.Occupant && craft.Body.CanOperate) ||
                (seat.Seated && craft.Motor.Speed > Stopped))
            {
                blockedSince = 0f;
                return;
            }
            if (seat.TryExit()) blockedSince = 0f;
            else if (blockedSince == 0f) blockedSince = Time.time;
            else if (Time.time - blockedSince > 4f) seat.Release();
        }

        void Cancel()
        {
            if (motor)
            {
                motor.Brake();
                motor.MoveLimit = float.PositiveInfinity;
            }
            if (recruit) recruit.enabled = true;
            recruit = null;
            motor = null;
        }

        void OnDisable() => Cancel();
    }
}
