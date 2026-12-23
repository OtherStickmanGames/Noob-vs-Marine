using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatVoxels
    {
        static readonly ProfilerMarker DetachMarker = new("Skat.Fragments.Detach");
        static readonly ProfilerMarker RefreshMarker = new("Skat.Fragments.Refresh");
        static readonly ProfilerMarker UpdateCollidersMarker = new("Skat.Fragments.UpdateColliders");

        const int FragmentLimit = 6, MinFragmentCells = 32;
        const float FragmentLifetime = 15f;
        static readonly List<SkatVoxels> looseParts = new List<SkatVoxels>(FragmentLimit);

        public static IReadOnlyList<SkatVoxels> Fragments => looseParts;
        public bool IsFragment { get; private set; }

        Rigidbody fragmentBody;
        float expiresAt;
        Bounds[] sections;
        BoxCollider[] shapes;

        void OnDisable()
        {
            if (IsFragment) looseParts.Remove(this);
        }

        void OnEnable()
        {
            if (!IsFragment) return;
            if (looseParts.Count < FragmentLimit) looseParts.Add(this);
            else Destroy(gameObject);
        }

        // The caller's flood queue contains exactly one detached island. Keep its
        // rest coordinates so the visible surface, hit tests and pivot stay aligned.
        bool TryDetach(int count)
        {
            if (count < MinFragmentCells || looseParts.Count >= FragmentLimit) return false;
            using var sample = DetachMarker.Auto();
            var go = new GameObject("Skat fragment") { layer = gameObject.layer };
            go.transform.SetParent(transform.parent, false);
            go.transform.localPosition = transform.localPosition;
            go.transform.localRotation = transform.localRotation;
            go.transform.localScale = transform.localScale;
            var piece = go.AddComponent<SkatVoxels>();
            piece.IsFragment = true;
            piece.originalCells = originalCells;
            piece.paints = paints;
            looseParts.Add(piece);
            Array.Copy(palette, piece.palette, palette.Length);
            for (int j = 0; j < count; j++)
            {
                int i = queue[j];
                piece.cells[i] = cells[i];
                piece.intact[(int)cells[i]]++;
                if (cells[i] == Part.Station) piece.stationDirty = true;
                else piece.hullDirty = true;
            }
            piece.Remaining = count;
            piece.intact[0] = Count - count;
            piece.CreateMeshes();
            piece.Turret.localPosition = Turret.localPosition;
            piece.Turret.localRotation = Turret.localRotation;
            piece.Rebuild();

            var body = piece.fragmentBody = go.AddComponent<Rigidbody>();
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            body.maxDepenetrationVelocity = 2f;
            piece.RefreshFragment();
            if (TryGetComponent(out Rigidbody source))
            {
                body.linearVelocity = source.GetPointVelocity(body.worldCenterOfMass);
                body.angularVelocity = source.angularVelocity;
            }
            // Further splits inherit the original expiry instead of resetting it.
            piece.expiresAt = IsFragment ? expiresAt : Time.time + FragmentLifetime;
            Destroy(go, Mathf.Max(0, piece.expiresAt - Time.time));
            return true;
        }

        // Fit at most nine boxes to the surviving deck and side sections. A tenth,
        // in station space, follows the actual rotation at the time of separation.
        void RefreshFragment()
        {
            if (Remaining == 0)
            {
                fragmentBody.detectCollisions = false;
                fragmentBody.isKinematic = true;
                Destroy(gameObject, .65f); // let the last small chips finish
                return;
            }

            using var sample = RefreshMarker.Auto();
            const int station = 9;
            sections ??= new Bounds[station + 1];
            shapes ??= new BoxCollider[station + 1];
            Array.Clear(sections, 0, sections.Length);
            for (int i = 0; i < Count; i++)
            {
                if (cells[i] == Part.Empty) continue;
                int x = i % Width, y = i / Width % Height, z = i / Plane;
                int slot = cells[i] == Part.Station ? station : SkatMotor.Section(x, z);
                Vector3 center = Origin + new Vector3(x+.5f, y+.5f, z+.5f) * Unit;
                if (slot == station) center -= Pivot;
                var cell = new Bounds(center, Vector3.one * Unit);
                if (sections[slot].size.x == 0) sections[slot] = cell;
                else sections[slot].Encapsulate(cell);
            }
            using var colliders = UpdateCollidersMarker.Auto();
            for (int slot = 0; slot < shapes.Length; slot++)
            {
                var box = shapes[slot];
                if (sections[slot].size.x == 0)
                {
                    if (box) box.enabled = false;
                    continue;
                }
                if (!box)
                {
                    var proxy = new GameObject("Fragment collider") { layer = 2 };
                    proxy.transform.SetParent(slot == station ? Turret : transform, false);
                    shapes[slot] = box = proxy.AddComponent<BoxCollider>();
                }
                box.center = sections[slot].center;
                box.size = sections[slot].size;
                box.enabled = true;
            }
            fragmentBody.mass = Mathf.Max(1f, Remaining * .2f);
            fragmentBody.ResetCenterOfMass();
            fragmentBody.ResetInertiaTensor();
            fragmentBody.WakeUp();
        }
    }
}
