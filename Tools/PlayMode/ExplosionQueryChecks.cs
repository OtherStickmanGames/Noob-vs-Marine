// Unity Pipeline script eval. Run in a fresh Game scene before choosing a team.
// Both groups exist only for these synchronous queries. No terrain or live bots are touched.
using UnityEngine;
using System.Collections.Generic;

void Check(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}
Check(Application.isPlaying && GameManager.Single && !GameManager.Single.player,
    "Expected a fresh Game scene in Play Mode.");

const float radius = 5;
var outer = new Vector3(-120, 100, -120);
var inner = outer + Vector3.right * 40;
var root = new GameObject("Explosion query checks");
var stuns = new Dictionary<Character, int>();

Character MakeTarget(Vector3 origin, int index)
{
    var obj = new GameObject("Query target");
    obj.transform.SetParent(root.transform);
    obj.transform.position = origin + new Vector3((index % 3 - 1) * 2, 8, (index / 3 - 1) * 2);
    var actor = obj.AddComponent<Character>();
    actor.enabled = false; // Do not run Start or register as a player.
    actor.characterController = obj.AddComponent<CharacterController>();
    actor.bodyparts = new Rigidbody[16];
    for (int i = 0; i < actor.bodyparts.Length; i++)
    {
        var part = new GameObject("Body part");
        part.transform.SetParent(obj.transform, false);
        part.transform.localPosition = new Vector3((i % 4) * .25f, 0, (i / 4) * .25f);
        part.AddComponent<SphereCollider>().radius = .1f;
        var body = actor.bodyparts[i] = part.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
    }
    stuns.Add(actor, 0);
    actor.onStunChange += enabled => { if (enabled) stuns[actor]++; };
    return actor;
}

HashSet<Character> ReferenceTargets(Vector3 origin, out int count)
{
    // Independent baseline for the same cast, including layer and trigger defaults.
    var hits = Physics.SphereCastAll(origin, radius * 1.3f, Vector3.up);
    var expected = new HashSet<Character>();
    count = 0;
    foreach (var hit in hits)
    {
        if (!hit.collider.TryGetComponent<Rigidbody>(out var body)) continue;
        var target = body.GetComponentInParent<Character>();
        if (!target) continue;
        expected.Add(target);
        count++;
    }
    return expected;
}

void Verify(HashSet<Character> expected, List<Character> actual)
{
    Check(expected.Count == actual.Count && expected.SetEquals(actual), "Missing, duplicate or stale target.");
    foreach (var actor in expected)
    {
        Check(stuns[actor] == 1 && actor.IsStun, "Each target must enter ragdoll exactly once.");
        foreach (var part in actor.bodyparts) Check(!part.isKinematic, "Body part still kinematic.");
    }
}

try
{
    var outside = new List<Character>();
    for (int i = 0; i < 9; i++) outside.Add(MakeTarget(outer, i));
    var nestedTarget = MakeTarget(inner, 4);
    Physics.SyncTransforms();
    var expected = ReferenceTargets(outer, out int hits);
    var nestedExpected = ReferenceTargets(inner, out int nestedHits);
    Check(hits > 128 && expected.SetEquals(outside), "The test must exceed the initial hit capacity.");
    Check(nestedExpected.Count == 1 && nestedExpected.Contains(nestedTarget), "Nested target not isolated.");

    var results = new List<Character> { nestedTarget };
    var nested = new List<Character> { outside[0] };
    bool fired = false;
    foreach (var target in outside)
        target.onStunChange += enabled =>
        {
            if (!enabled || fired) return;
            fired = true;
            PhysicsExplosioner.Boom(inner, radius, 50, nested);
        };

    PhysicsExplosioner.Boom(outer, radius, 50, results);
    Check(fired, "Nested call did not run.");
    Verify(expected, results);
    Verify(nestedExpected, nested);
    PhysicsExplosioner.Boom(outer + Vector3.left * 40, radius, 50, results);
    Check(results.Count == 0, "Empty cast left stale results.");
    Verify(nestedExpected, nested);
    PhysicsExplosioner.Boom(inner, radius);
    Check(stuns[nestedTarget] == 2, "The pooled overload failed to process the target once.");
    return new { hits, targets = expected.Count, nestedHits, nestedTargets = nested.Count, cleared = results.Count == 0 };
}
finally
{
    root.SetActive(false);
    UnityEngine.Object.Destroy(root);
}
