using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Accumulates root-space procedural bone rotations from multiple motion-noise components
/// and applies/reverts one combined delta per bone so Animator culling never accumulates
/// offsets and overlapping modifiers never suffer non-commutative quaternion drift.
/// </summary>
[DefaultExecutionOrder(140)]
public sealed class CharacterBoneOverlay : MonoBehaviour
{
    struct BoneEntry
    {
        public Transform bone;
        public float pitchDeg;
        public float yawDeg;
        public float rollDeg;
        public bool hasPending;
        public Quaternion lastAppliedDelta;
        public bool hasLastApplied;
    }

    readonly List<BoneEntry> entries = new List<BoneEntry>(10);
    Character character;
    Animator animator;

    public static CharacterBoneOverlay For(GameObject target)
    {
        return target.TryGetComponent(out CharacterBoneOverlay existing)
            ? existing
            : target.AddComponent<CharacterBoneOverlay>();
    }

    void Awake()
    {
        character = GetComponent<Character>();
        animator = GetComponent<Animator>();
        if (!animator)
            animator = GetComponentInChildren<Animator>();
    }

    public void AddRotation(Transform bone, float pitchDeg, float yawDeg, float rollDeg)
    {
        if (!bone)
            return;

        if (Mathf.Abs(pitchDeg) <= 0.0001f && Mathf.Abs(yawDeg) <= 0.0001f && Mathf.Abs(rollDeg) <= 0.0001f)
            return;

        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].bone != bone)
                continue;

            var entry = entries[i];
            entry.pitchDeg += pitchDeg;
            entry.yawDeg += yawDeg;
            entry.rollDeg += rollDeg;
            entry.hasPending = true;
            entries[i] = entry;
            return;
        }

        entries.Add(new BoneEntry
        {
            bone = bone,
            pitchDeg = pitchDeg,
            yawDeg = yawDeg,
            rollDeg = rollDeg,
            hasPending = true,
            lastAppliedDelta = Quaternion.identity
        });
    }

    public void RevertNow()
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.hasLastApplied && entry.bone)
                entry.bone.localRotation *= Quaternion.Inverse(entry.lastAppliedDelta);

            entry.pitchDeg = 0f;
            entry.yawDeg = 0f;
            entry.rollDeg = 0f;
            entry.hasPending = false;
            entry.lastAppliedDelta = Quaternion.identity;
            entry.hasLastApplied = false;
            entries[i] = entry;
        }
    }

    void OnDisable() => RevertNow();

    void Update()
    {
        // Revert before Animator/RigBuilder run so offscreen culling never accumulates bone offsets.
        RevertNow();
    }

    void LateUpdate()
    {
        if (!character || !animator || !animator.enabled ||
            character.IsStun || character.IsGettingUp || character.IsAnig)
        {
            ClearPending();
            return;
        }

        Vector3 rootRight = transform.right;
        Vector3 rootUp = transform.up;
        Vector3 rootForward = transform.forward;

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!entry.hasPending || !entry.bone)
                continue;

            Vector3 localPitch = entry.bone.InverseTransformDirection(rootRight);
            Vector3 localYaw = entry.bone.InverseTransformDirection(rootUp);
            Vector3 localRoll = entry.bone.InverseTransformDirection(rootForward);

            // Negative rotation around root.right pitches forward-aiming torso/barrel upward.
            Quaternion delta = Quaternion.AngleAxis(-entry.pitchDeg, localPitch)
                             * Quaternion.AngleAxis(entry.yawDeg, localYaw)
                             * Quaternion.AngleAxis(entry.rollDeg, localRoll);

            entry.bone.localRotation *= delta;
            entry.lastAppliedDelta = delta;
            entry.hasLastApplied = true;
            entry.pitchDeg = 0f;
            entry.yawDeg = 0f;
            entry.rollDeg = 0f;
            entry.hasPending = false;
            entries[i] = entry;
        }
    }

    void ClearPending()
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.pitchDeg = 0f;
            entry.yawDeg = 0f;
            entry.rollDeg = 0f;
            entry.hasPending = false;
            entries[i] = entry;
        }
    }
}
