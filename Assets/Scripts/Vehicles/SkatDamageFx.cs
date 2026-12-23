using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatVoxels
    {
        static readonly ProfilerMarker ImpactFxMarker = new("Skat.Damage.ImpactFx");
        static readonly ProfilerMarker VentFxMarker = new("Skat.Damage.VentFx");

        // Four pods, power bay, rotating post. Damage is read from surviving
        // cells; the effects never modify gameplay or allocate particle objects.
        static readonly Part[] vents =
        {
            Part.FrontLeft, Part.FrontRight, Part.RearLeft, Part.RearRight, Part.Power, Part.Station
        };
        int smoking, source;
        float nextPuff, nextSpark, nextImpact;

        void DamageFeedback()
        {
            smoking = 0;
            if (Remaining == 0) return;
            for (int i = 0; i < vents.Length; i++)
                if (Integrity(vents[i]) <= .8f) smoking |= 1 << i;

            var fx = ShotFeedback.Instance;
            if (!fx || Time.time < nextImpact || cutCount == 0) return;
            using var sample = ImpactFxMarker.Auto();
            nextImpact = Time.time + .065f;
            int cell = cuts[0];
            var local = Origin + new Vector3(cell % Width + .5f, cell / Width % Height + .5f, cell / Plane + .5f) * Unit;
            var contact = originalCells[cell] == Part.Station
                ? Turret.TransformPoint(local - Pivot) : transform.TransformPoint(local);
            fx.HullSparks(contact, (contact - transform.position).normalized, true);
        }

        void VentDamage()
        {
            var fx = ShotFeedback.Instance;
            if (smoking == 0 || !fx || Time.time < nextPuff || SkatCraft.InputBlocked) return;
            using var sample = VentFxMarker.Auto();
            int level = fx.VehicleDetail(transform.position + Vector3.up);
            nextPuff = Time.time + (level == 0 ? .4f : level == 1 ? .28f : level == 2 ? .14f : .095f);
            if (level == 0) return;

            // Round-robin even on a wreck with every pod disabled. The total
            // rate per vehicle is bounded independently of the number of faults.
            for (int n = 0; n < vents.Length; n++)
            {
                source = (source + 1) % vents.Length;
                if ((smoking & (1 << source)) == 0) continue;
                Part part = vents[source];
                if (!TryVent(source, out var pos))
                {
                    smoking &= ~(1 << source);
                    continue;
                }
                bool severe = !Works(part);
                var outwards = (pos - transform.position).normalized;
                fx.HullSmoke(pos, outwards * .27f, severe);
                if (Powered && Time.time >= nextSpark)
                {
                    nextSpark = Time.time + (severe ? .42f : .82f);
                    fx.HullSparks(pos, outwards, false);
                }
                return;
            }
        }

        bool TryVent(int index, out Vector3 worldPoint)
        {
            // Find a surviving exposed cell, walking inwards to the frame if
            // a whole pod broke off. Never leave smoke hovering over empty air.
            int x = index >= 4 ? 11 : index % 2 == 0 ? 2 : 21;
            int z = index < 2 ? 40 : index < 4 ? 7 : index == 4 ? 3 : 6;
            for (int inward = 0; inward <= 6; inward++)
            for (int j = 0; j < 5; j++)
            {
                int xx = x + (x < 12 ? inward : -inward);
                int zz = z + (j % 2 == 0 ? j / 2 : -(j + 1) / 2);
                for (int y = index == 5 ? Height - 1 : 9; y >= 0; y--)
                {
                    Part p = cells[Index(xx, y, zz)];
                    if (p == Part.Empty) continue;
                    var local = Origin + new Vector3(xx + .5f, y + 1f, zz + .5f) * Unit;
                    worldPoint = p == Part.Station ? Turret.TransformPoint(local - Pivot) : transform.TransformPoint(local);
                    return true;
                }
            }
            worldPoint = default;
            return false;
        }
    }
}
