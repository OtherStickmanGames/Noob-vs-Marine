using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

public class PhysicsExplosioner : MonoBehaviour
{
    static RaycastHit[] hits = new RaycastHit[128];

    internal static void WarmBuffers()
    {
        // A solid radius-five sphere can yield 515 cells, plus loose fragments.
        using var blocks = ListPool<DestructedBlockData>.Get(out var removed);
        using var actors = ListPool<Character>.Get(out var targets);
        if (removed.Capacity < 1024) removed.Capacity = 1024;
        if (targets.Capacity < 32) targets.Capacity = 32;
    }

    public static void Boom(Vector3 pos, float radius, float force = 5000f)
    {
        using var lease = ListPool<Character>.Get(out var results);
        Boom(pos, radius, force, results);
    }

    public static void Boom(Vector3 pos, float radius, float force, List<Character> results)
    {
        results.Clear();

        // A full non-alloc buffer can be truncated. Recast before applying any forces.
        int count;
        while ((count = Physics.SphereCastNonAlloc(pos, radius * 1.3f, Vector3.up, hits)) == hits.Length)
            hits = new RaycastHit[checked(hits.Length * 2)];

        // Finish reading the shared hits first. Stun callbacks can trigger another explosion.
        for (int i = 0; i < count; i++)
        {
            var collider = hits[i].collider;
            if (!collider || !collider.TryGetComponent<Rigidbody>(out var body)) continue;
            var character = body.GetComponentInParent<Character>();
            if (character && !results.Contains(character)) results.Add(character);
        }

        foreach (var character in results)
        {
            if (!character) continue;
            character.EnableDisableRagdoll(true);
            foreach (var body in character.bodyparts)
                body.AddExplosionForce(force, pos, radius * 3);
        }
    }
}
