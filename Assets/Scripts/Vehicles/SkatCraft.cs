using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed class SkatCraft : MonoBehaviour
    {
        static readonly ProfilerMarker InitializeMarker = new("Skat.Craft.Initialize");
        static readonly ProfilerMarker GeometryMarker = new("Skat.Craft.RefreshGeometry");
        static readonly ProfilerMarker UpdateMarker = new("Skat.Craft.Update");
        static readonly ProfilerMarker ScanMarker = new("Skat.Turret.TargetScan");
        static readonly ProfilerMarker AimMarker = new("Skat.Turret.Aim");
        static readonly ProfilerMarker FireMarker = new("Skat.Turret.Fire");

        public static event System.Action<Character, SkatCraft> OnTurretShotFired;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetAnalyticsEvents()
        {
            OnTurretShotFired = null;
        }

        public Character.Team Team { get; private set; }
        public bool Stuck { get; internal set; }
        public SkatVoxels Body { get; private set; }
        public SkatMotor Motor { get; private set; }
        public VehicleSeat Driver { get; private set; }
        public VehicleSeat Operator { get; private set; }
        public SkatCompanion Companion { get; private set; }
        public SkatDriver Pilot { get; private set; }
        public bool Occupied => Driver.Occupant || Operator.Occupant;
        // A pause can start after Update and before Cinemachine updates the camera.
        // deltaTime can still hold the previous value for that last render pass.
        internal static bool InputBlocked => Time.timeScale <= 0f || Time.deltaTime <= 0f ||
            GameManager.IsGameplayInputBlocked || !GameManager.Single || GameManager.Single.GameComplete;

        // Reserving a seat does not transfer control. The operator takes over
        // on sitting down and yields control as soon as dismount starts.
        public Character TurretController
        {
            get
            {
                if (retired || !Body || !Body.CanOperate) return null;
                if (Operator.Seated) return Operator.Occupant;
                return Driver.Seated ? Driver.Occupant : null;
            }
        }

        public bool IsCrewCollider(Transform part) =>
            (Driver.Occupant && part.IsChildOf(Driver.Occupant.transform)) ||
            (Operator.Occupant && part.IsChildOf(Operator.Occupant.transform));

        float nextAction, nextScan;
        Character target, lastOperator;
        Vector2 steering;
        bool retired;

        public void Initialize(Character.Team team)
        {
            using var sample = InitializeMarker.Auto();
            Team = team;
            Body = gameObject.AddComponent<SkatVoxels>();
            Body.Initialize(team);
            Motor = gameObject.AddComponent<SkatMotor>();
            Motor.Initialize(Body);
            Driver = gameObject.AddComponent<VehicleSeat>();
            Driver.Initialize(Body, true);
            Operator = gameObject.AddComponent<VehicleSeat>();
            Operator.Initialize(Body, false);
            Body.GeometryChanged += RefreshGeometry;
            Companion = gameObject.AddComponent<SkatCompanion>();
            Companion.Initialize(this);
            Pilot = gameObject.AddComponent<SkatDriver>();
            Pilot.Initialize(this);
            gameObject.AddComponent<SkatAudio>();
        }

        public bool CanBoard(Character actor, VehicleSeat seat)
        {
            if (retired || !actor || !seat || !seat.Available || Motor.Speed > 1.5f) return false;
            if ((Stuck || (seat == Driver && Pilot && Pilot.RouteBlocked)) &&
                actor.TryGetComponent<PathfinderAgent>(out _)) return false;
            if (seat != Driver && seat != Operator) return false;
            if (seat == Driver ? !Body.CanDrive : !Body.CanOperate) return false;
            var other = seat == Driver ? Operator : Driver;
            return !other.Occupant || other.Occupant.team == actor.team;
        }

        public void Retire()
        {
            retired = true;
            enabled = false;
            Motor.Parking = true;
        }

        public void Damage(Vector3 point, float radius)
        {
            if ((point - transform.position).sqrMagnitude > (radius + 4f) * (radius + 4f)) return;
            Body.Damage(point, radius);
        }

        void RefreshGeometry()
        {
            using var sample = GeometryMarker.Auto();
            Motor.RefreshShape();
            if (!Body.DriverSeat && Driver.Occupant) Driver.Release();
            if (!Body.OperatorSeat && Operator.Occupant) Operator.Release();
        }

        public void Steer(Vector2 axes) => steering = Vector2.ClampMagnitude(axes, 1);

        void Update()
        {
            if (InputBlocked) return;
            using var sample = UpdateMarker.Auto();
            Motor.Parking = !Driver.Seated || Operator.Boarding || Operator.Exiting || Pilot.Braking;
            Motor.InputAxes = Motor.Parking ? Vector2.zero : steering;
            if (!Driver.Seated) steering = Vector2.zero;
            if (transform.position.y < -10f && Occupied)
            {
                Driver.Release();
                Operator.Release();
                return;
            }

            var actor = TurretController;
            if (lastOperator != actor)
            {
                lastOperator = actor;
                target = null;
                nextScan = 0;
            }
            // The driver requested this frame's turret action before normal target acquisition.
            if (!actor || !Operator.Seated || Pilot.ClearingRoad || actor.TryGetComponent<Player>(out _)) return;
            if (Time.time >= nextScan)
            {
                using var scan = ScanMarker.Auto();
                nextScan = Time.time + .3f;
                target = null;
                float best = actor.distanceToAtttack * actor.distanceToAtttack;
                foreach (var candidate in GameManager.Single.allPlayers)
                {
                    if (!candidate || !candidate.isActiveAndEnabled || candidate.IsAnig || candidate.team == actor.team) continue;
                    Vector3 p = candidate.transform.position + Vector3.up;
                    float distance = (p - transform.position).sqrMagnitude;
                    if (distance >= best || Physics.Linecast(StationOrigin, p, 1 << 9)) continue;
                    target = candidate;
                    best = distance;
                }
            }
            if (target && target.isActiveAndEnabled && !target.IsAnig)
                Operate(actor, target.transform.position + Vector3.up, true);
        }

        internal Vector3 StationOrigin => Body.Turret.position + transform.up * .8f;
        internal const float ShotSpeed = 110f;
        internal bool StationReady => Time.time >= nextAction;

        // Route the fictional station through the existing game effect and scoring pipeline.
        public void Operate(Character actor, Vector3 focus, bool active)
        {
            if (InputBlocked || !actor || actor != TurretController || actor.IsAnig || actor.IsStun) return;
            using var sample = AimMarker.Auto();
            Vector3 delta = focus - StationOrigin;
            var horizontal = Vector3.ProjectOnPlane(delta, transform.up);
            if (horizontal.sqrMagnitude < .001f) return;
            var station = Body.Turret;
            var rotation = Quaternion.LookRotation(horizontal, transform.up);
            station.rotation = Quaternion.RotateTowards(station.rotation, rotation, 220f * Time.deltaTime);
            if (!active || Time.time < nextAction || Quaternion.Angle(station.rotation, rotation) > 6f) return;
            using var fire = FireMarker.Auto();
            nextAction = Time.time + .22f;
            var effect = Pool.GetShot(StationOrigin);
            effect.transform.up = delta.normalized;
            effect.speed = ShotSpeed;
            effect.Init(delta.normalized, actor, this);
            OnTurretShotFired?.Invoke(actor, this);
        }
    }
}
