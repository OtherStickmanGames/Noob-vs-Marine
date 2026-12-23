using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed class SkatMotor : MonoBehaviour
    {
        static readonly ProfilerMarker InitializeMarker = new("Skat.Motor.Initialize");
        static readonly ProfilerMarker ShapeMarker = new("Skat.Motor.RefreshShape");
        static readonly ProfilerMarker StepMarker = new("Skat.Motor.FixedUpdate");
        static readonly ProfilerMarker SupportMarker = new("Skat.Motor.GroundSupport");
        static readonly ProfilerMarker PreviewMarker = new("Skat.Motor.PreviewSupport");

        internal const float Clearance = .55f;
        const float PreviewSeconds = .14f;
        internal const float TopSpeed = 20f;
        const float ProbeHeight = .8f;
        const float ProbeHalfHeight = .04f;

        // Split at the edges of the lift pods. Each section shrinks to the surviving
        // voxels in the rest grid. The much finer hit tests belong to SkatVoxels.
        static readonly int[] XCuts = { 0, 6, 18, SkatVoxels.Width };
        static readonly int[] ZCuts = { 0, 14, 34, SkatVoxels.Length };
        readonly BoxCollider[] hull = new BoxCollider[(XCuts.Length - 1) * (ZCuts.Length - 1)];
        SkatVoxels voxels;
        Rigidbody motor;
        int ground;
        float turnSpeed, bank;

        public Vector2 InputAxes { get; set; }
        public bool Parking { get; set; } = true;
        public float Speed
        {
            get
            {
                if (!motor) return 0f;
                var v = motor.linearVelocity;
                return Mathf.Sqrt(v.x * v.x + v.z * v.z);
            }
        }

        public void Initialize(SkatVoxels body)
        {
            using var sample = InitializeMarker.Auto();
            voxels = body;
            ground = LayerMask.GetMask("Ground");
            motor = gameObject.AddComponent<Rigidbody>();
            motor.mass = 950f;
            motor.constraints = RigidbodyConstraints.FreezeRotation;
            motor.interpolation = RigidbodyInterpolation.Interpolate;
            motor.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            motor.centerOfMass = new Vector3(0, .5f, 0);

            var proxy = new GameObject("Hull") { layer = 2 }; // Ignore Raycast
            proxy.transform.SetParent(transform, false);
            for (int i = 0; i < hull.Length; i++)
                hull[i] = proxy.AddComponent<BoxCollider>();
            RefreshShape();
        }

        internal static int Section(int x, int z) =>
            (x < XCuts[1] ? 0 : x < XCuts[2] ? 1 : 2) + (z < ZCuts[1] ? 0 : z < ZCuts[2] ? 3 : 6);

        public void RefreshShape()
        {
            using var sample = ShapeMarker.Auto();
            int i = 0;
            for (int z = 1; z < ZCuts.Length; z++)
                for (int x = 1; x < XCuts.Length; x++, i++)
                    if ((voxels.ChangedSections & (1 << i)) != 0)
                        Fit(hull[i], XCuts[x - 1], XCuts[x], ZCuts[z - 1], ZCuts[z]);
            motor.useGravity = !voxels.CanDrive;
            if (!voxels.CanDrive && bank != 0)
            {
                motor.rotation = Quaternion.Euler(0, motor.rotation.eulerAngles.y, 0);
                bank = 0;
            }
        }

        void Fit(BoxCollider box, int x0, int x1, int z0, int z1)
        {
            var min = new Vector3Int(x1, SkatVoxels.Height, z1);
            var max = new Vector3Int(x0, 0, z0);
            for (int z = z0; z < z1; z++)
            for (int y = 0; y < SkatVoxels.Height; y++)
            for (int x = x0; x < x1; x++)
            {
                if (!voxels.Occupied(x, y, z)) continue;
                min = Vector3Int.Min(min, new Vector3Int(x, y, z));
                max = Vector3Int.Max(max, new Vector3Int(x + 1, y + 1, z + 1));
            }

            box.enabled = max.y > min.y;
            if (!box.enabled) return;
            box.center = SkatVoxels.Origin + (Vector3)(min + max) * (.5f * SkatVoxels.Unit);
            box.size = (Vector3)(max - min) * SkatVoxels.Unit;
        }

        void FixedUpdate()
        {
            if (!motor || !voxels || !voxels.CanDrive) return;
            using var sample = StepMarker.Auto();
            float dt = Time.fixedDeltaTime;
            // Ground probes and thrust remain horizontal while the damaged side drops.
            var rotation = Quaternion.Euler(0, motor.rotation.eulerAngles.y, 0);
            var planar = motor.linearVelocity;
            float vertical = planar.y;
            planar.y = 0f;
            float floor;
            using (SupportMarker.Auto())
                floor = Support(motor.position, rotation);
            if (float.IsNegativeInfinity(floor))
            {
                // No surface under the craft. Keep momentum across gaps, without
                // giving the pilot thrust or letting a distant ledge hold it up.
                motor.linearVelocity += Physics.gravity * dt;
                return;
            }

            bool brake = Parking || GameManager.IsGameplayInputBlocked ||
                (GameManager.Single && GameManager.Single.GameComplete);
            var axes = brake ? Vector2.zero : InputAxes;
            float power = voxels.LiftCount == 4 ? 1f : .65f;
            float turn = Mathf.Clamp(axes.x, -1f, 1f) * 1.9f * power;
            turnSpeed = Mathf.MoveTowards(turnSpeed, turn, (brake ? 15f : 8f) * dt);
            bool leftLost = !voxels.LiftIntact(0) || !voxels.LiftIntact(2);
            float targetBank = voxels.LiftCount == 3 ? (leftLost ? 7 : -7) : 0;
            bank = Mathf.MoveTowards(bank, targetBank, 26f * dt);
            float yaw = turnSpeed * Mathf.Rad2Deg;
            motor.MoveRotation(rotation * Quaternion.Euler(0, yaw * dt, bank));

            var forward = rotation * Vector3.forward;
            var right = rotation * Vector3.right;
            float speed = Vector3.Dot(planar, forward);
            float target = Mathf.Clamp(axes.y, -1f, 1f) * (axes.y < 0 ? 9f : TopSpeed) * power;
            float acceleration = brake ? 42f : speed * target < 0 ? 32f : target == 0f ? 10f : 18f;
            speed = Mathf.MoveTowards(speed, target, acceleration * dt);
            float side = Vector3.Dot(planar, right) * Mathf.Exp(-(brake ? 20f : 9f) * dt);
            planar = forward * speed + right * side;

            // Look ahead only for rises. On a drop the trailing pods still provide
            // support, and a wall above the probe origins stays a physical obstacle.
            if (planar.sqrMagnitude > .01f || Mathf.Abs(yaw) > .01f)
            {
                using var preview = PreviewMarker.Auto();
                var ahead = motor.position + Vector3.ClampMagnitude(planar, TopSpeed) * PreviewSeconds;
                var facing = Quaternion.AngleAxis(yaw * PreviewSeconds, Vector3.up) * rotation;
                floor = Mathf.Max(floor, Support(ahead, facing));
            }

            float climb = Mathf.Clamp((floor + Clearance - motor.position.y) * 12f, -6f, 8f);
            vertical = Mathf.MoveTowards(vertical, climb, (climb > vertical ? 110f : 46f) * dt);
            motor.linearVelocity = planar + Vector3.up * vertical;
        }

        float Support(Vector3 position, Quaternion rotation)
        {
            // Catch a narrow ridge passing between the pods before the keel hits it.
            float surface = Probe(position, rotation, .75f, 2.75f);
            for (int i = 0; i < 4; i++)
            {
                if (!voxels.LiftIntact(i)) continue;
                var local = new Vector3((i & 1) == 0 ? -1.05f : 1.05f, 0, i < 2 ? 2.05f : -2.05f);
                surface = Mathf.Max(surface, Probe(position + rotation * local, rotation, .45f, .85f));
            }
            return surface;
        }

        float Probe(Vector3 position, Quaternion rotation, float halfWidth, float halfLength)
        {
            var origin = position + Vector3.up * ProbeHeight;
            var extent = new Vector3(halfWidth, ProbeHalfHeight, halfLength);
            if (!Physics.BoxCast(origin, extent, Vector3.down, out var hit, rotation, 2.65f,
                ground, QueryTriggerInteraction.Ignore) || hit.distance <= .001f || hit.normal.y < .5f)
                return float.NegativeInfinity;
            return origin.y - ProbeHalfHeight - hit.distance;
        }
    }
}
