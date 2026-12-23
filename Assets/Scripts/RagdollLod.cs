using UnityEngine;

// The visual skeleton and original joints are left intact. A reduced rig carries
// the same hit shapes as compound colliders, with fewer simulated bodies.
internal sealed class RagdollLod
{
    // Both Legacy rigs use the same pelvis, leg, chest, arm and head ordering.
    static readonly int[] Parents = { -1, 0, 1, 0, 3, 0, 5, 6, 5, 5, 9 };
    static readonly int[] Five = { 0, 1, 3, 6, 9 };
    static readonly int[] Three = { 0, 5, 8 };
    static readonly int[] One = { 0 };

    readonly GameObject root = new("Reduced ragdoll");
    readonly Rigidbody[] bodies = new Rigidbody[5];
    readonly CharacterJoint[] joints = new CharacterJoint[5];
    readonly Collider[] shapes = new Collider[11];
    readonly int[] groups = new int[11];
    readonly Vector3[] momentum = new Vector3[5];
    readonly Vector3[] spin = new Vector3[5];
    readonly float[] mass = new float[5];
    Character actor;
    int[] drivers;
    int quietSamples;

    public int Count => drivers.Length;
    public Vector3 Position => bodies[0].position;

    public static bool Supports(Rigidbody[] parts)
    {
        if (parts == null || parts.Length != Parents.Length || !parts[0] || !parts[0].CompareTag("Pelvis")) return false;
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (!part || !part.TryGetComponent(out Collider c) || c.isTrigger || !c.enabled ||
                c is not (BoxCollider or CapsuleCollider or SphereCollider)) return false;
            if (i != 0 && (!part.TryGetComponent(out CharacterJoint j) || j.connectedBody != parts[Parents[i]] ||
                !part.transform.IsChildOf(parts[Parents[i]].transform))) return false;
        }
        return true;
    }

    public RagdollLod(Transform storage)
    {
        root.SetActive(false);
        root.transform.SetParent(storage, false);
        for (int i = 0; i < bodies.Length; i++)
        {
            var go = new GameObject("Mass") { layer = 8 };
            go.transform.SetParent(root.transform, false);
            bodies[i] = go.AddComponent<Rigidbody>();
            go.AddComponent<RigidbodyCollisionCallback>().onCollision += Contact;
            if (i > 0) joints[i] = go.AddComponent<CharacterJoint>();
        }
        // Most combatants use boxes. Prepare these in the startup frame budget.
        for (int i = 0; i < shapes.Length; i++)
        {
            var go = new GameObject("Hit shape") { layer = 8 };
            go.transform.SetParent(bodies[0].transform, false);
            shapes[i] = go.AddComponent<BoxCollider>();
        }
    }

    void Contact(Collision collision)
    {
        if (actor) actor.BodyPart_Collisioned(collision);
    }

    void CopyShape(int i, Collider original, Transform parent)
    {
        var dst = shapes[i];
        if (!dst || dst.GetType() != original.GetType())
        {
            if (dst) { dst.gameObject.SetActive(false); Object.Destroy(dst.gameObject); }
            var go = new GameObject("Hit shape") { layer = 8 };
            go.transform.SetParent(parent, false);
            shapes[i] = dst = (Collider)go.AddComponent(original.GetType());
        }
        var t = dst.transform;
        t.SetParent(parent, false);
        t.SetPositionAndRotation(original.transform.position, original.transform.rotation);
        var s = original.transform.lossyScale;
        var p = parent.lossyScale;
        t.localScale = new Vector3(s.x / p.x, s.y / p.y, s.z / p.z);
        dst.sharedMaterial = original.sharedMaterial;
        dst.excludeLayers = original.excludeLayers;
        if (original is BoxCollider box)
        {
            var copy = (BoxCollider)dst;
            copy.size = box.size;
            copy.center = box.center;
        }
        else if (original is CapsuleCollider capsule)
        {
            var copy = (CapsuleCollider)dst;
            copy.direction = capsule.direction;
            copy.center = capsule.center;
            copy.radius = capsule.radius;
            copy.height = capsule.height;
        }
        else if (original is SphereCollider sphere)
        {
            ((SphereCollider)dst).center = sphere.center;
            ((SphereCollider)dst).radius = sphere.radius;
        }
    }

    public void Bind(Character owner, int count)
    {
        actor = owner;
        quietSamples = 0;
        var parts = owner.bodyparts;
        drivers = count == 5 ? Five : count == 3 ? Three : One;
        root.transform.SetParent(owner.transform, false);
        for (int g = 0; g < bodies.Length; g++)
        {
            var b = bodies[g];
            b.gameObject.SetActive(g < Count);
            if (g >= Count) continue;
            var source = parts[drivers[g]];
            b.transform.SetPositionAndRotation(source.position, source.rotation);
            momentum[g] = spin[g] = Vector3.zero;
            mass[g] = 0;
            b.linearDamping = source.linearDamping;
            b.angularDamping = source.angularDamping;
            b.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            if (g == 0) continue;
            var j = joints[g];
            var original = source.GetComponent<CharacterJoint>();
            j.connectedBody = bodies[count == 3 && g == 2 ? 1 : 0];
            j.anchor = original.anchor;
            j.axis = original.axis;
            j.swingAxis = original.swingAxis;
            // Joint limits are relative to the current pose on reactivation.
            var limit = new SoftJointLimit { limit = 24 };
            j.swing1Limit = j.swing2Limit = j.highTwistLimit = limit;
            limit.limit = -24;
            j.lowTwistLimit = limit;
            j.enableProjection = true;
        }

        for (int i = 0; i < parts.Length; i++)
        {
            int g = System.Array.IndexOf(drivers, i);
            if (g < 0) g = groups[Parents[i]];
            groups[i] = g;
            var part = parts[i];
            CopyShape(i, part.GetComponent<Collider>(), bodies[g].transform);
            mass[g] += part.mass;
            momentum[g] += part.linearVelocity * part.mass;
            spin[g] += part.angularVelocity * part.mass;
            part.detectCollisions = false;
            part.isKinematic = true;
        }
        root.SetActive(true);
        for (int g = 0; g < Count; g++)
        {
            var b = bodies[g];
            b.mass = mass[g];
            b.ResetCenterOfMass();
            b.ResetInertiaTensor();
            b.linearVelocity = momentum[g] / mass[g];
            b.angularVelocity = spin[g] / mass[g];
        }
    }

    public void SyncPose()
    {
        for (int g = 0; g < Count; g++)
            actor.bodyparts[drivers[g]].transform.SetPositionAndRotation(bodies[g].position, bodies[g].rotation);
    }

    public float Motion()
    {
        // Keep the original eleven-point scale for stun and disappearance timers.
        float sum = 0;
        for (int i = 0; i < groups.Length; i++)
            sum += bodies[groups[i]].GetPointVelocity(shapes[i].transform.position).sqrMagnitude;
        return sum;
    }

    public void SleepIfSettled()
    {
        for (int g = 0; g < Count; g++)
            if (!PhysicsDetail.Still(bodies[g])) { quietSamples = 0; return; }
        if (++quietSamples < 3) return;
        for (int g = 0; g < Count; g++)
            if (!bodies[g].IsSleeping()) bodies[g].Sleep();
    }

    public void Dispose()
    {
        if (actor && root) Release(null);
        if (root) Object.Destroy(root);
    }

    public void Release(Transform storage)
    {
        SyncPose();
        var parts = actor.bodyparts;
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var b = bodies[groups[i]];
            var t = part.transform;
            part.position = t.position;
            part.rotation = t.rotation;
            part.isKinematic = false;
            part.detectCollisions = true;
            part.linearVelocity = b.GetPointVelocity(part.worldCenterOfMass);
            part.angularVelocity = b.angularVelocity;
        }
        root.SetActive(false);
        if (storage) root.transform.SetParent(storage, false);
        actor = null;
    }
}
