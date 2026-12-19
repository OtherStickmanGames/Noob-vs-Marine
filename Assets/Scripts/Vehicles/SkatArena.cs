using Legacy.Voxel;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Lane anchors identify useful places, not a fixed sequence of waypoints.
    // Y is the walking surface, including under roofs on multilevel maps.
    internal sealed class SkatArena
    {
        public readonly MapTerrainStyle Style;
        public readonly Vector3 Spawn, Depot, Defense;
        public readonly float DropHeight;
        public readonly Quaternion Facing;
        public readonly Vector3[] Zones;
        public readonly int Slot;
        public readonly bool Remote;

        public SkatArena(MapTerrainStyle style, Vector3 infantry, bool first, int slot, int count)
        {
            Style = style;
            Slot = slot;
            // Keep the original single-vehicle layouts. With multiple pads
            // both teams always get the first vehicle at their infantry base.
            Remote = slot > 0 || count == 1 && (style == MapTerrainStyle.NoVariantsGorge ||
                style == MapTerrainStyle.ColdGlacier);
            DropHeight = infantry.y;
            int sign = first ? 1 : -1;
            Facing = Quaternion.LookRotation(Vector3.forward * sign);
            switch (style)
            {
                case MapTerrainStyle.NoVariantsGorge:
                    // Mouths of the two side tunnels. Leave the main floor to infantry.
                    int tube = first != (slot == 2) ? 192 : 312;
                    Spawn = new Vector3(infantry.x, NoVariantsGorgeTerrain.BaseFloorY + 1, infantry.z);
                    Depot = Remote ? new Vector3(tube, Spawn.y, first ? 98 : 421) : Spawn;
                    Defense = new Vector3(tube < 250 ? 234 : 266, Spawn.y, first ? 98 : 421);
                    Zones = new[]
                    {
                        new Vector3(Remote ? tube : 250, 7, first ? 193 : 325),
                        new Vector3(tube, 7, first ? 256 : 262),
                        new Vector3(tube < 250 ? 222 : 278, 7, first ? 194 : 324),
                        new Vector3(tube < 250 ? 231 : 269, 7, 259),
                        new Vector3(250, 7, first ? 247 : 271),
                        new Vector3(tube, 7, first ? 321 : 197)
                    };
                    break;
                case MapTerrainStyle.ColdGlacier:
                    // Both bays open north, while infantry usually heads east/west.
                    Facing = Remote ? Quaternion.identity : Quaternion.LookRotation(Vector3.right * sign);
                    Spawn = new Vector3(infantry.x, 7, infantry.z);
                    Depot = !Remote ? Spawn : slot == 2 ? new Vector3(first ? 73 : 349, 7, 119)
                        : new Vector3(first ? 103 : 389, 7, 96);
                    Defense = new Vector3(first ? 105 : 349, 7, first ? 72 : 80);
                    Zones = new[]
                    {
                        new Vector3(first ? 103 : 389, 7, 252),
                        new Vector3(first ? 136 : 360, 7, 292),
                        new Vector3(first ? 222 : 274, 7, 345),
                        new Vector3(248, 7, 354),
                        new Vector3(first ? 135 : 362, 7, 136),
                        new Vector3(first ? 212 : 281, ColdGlacierTerrain.CaveFloorY + 1, 132)
                    };
                    break;
                case MapTerrainStyle.DesertCanyonConfrontation:
                    int y = DesertConfrontationTerrain.BaseArenaY + 1;
                    Spawn = new Vector3(infantry.x, y, infantry.z);
                    Depot = Remote ? Spawn + Facing * new Vector3(slot == 1 ? 49 : -49, 0, 42) : Spawn;
                    Defense = Spawn + Facing * new Vector3(13, 0, 28);
                    var centre = new Vector3(DesertConfrontationTerrain.ArenaCenterX, y,
                        DesertConfrontationTerrain.ArenaCenterZ);
                    Vector3 Zone(int side, int depth) => centre + Facing * new Vector3(side, 0, depth);
                    Zones = new[]
                    {
                        Zone(5, -13), Zone(50, -49), Zone(-50, -49), Zone(7, 43),
                        Zone(76, -106), Zone(-76, -106), Zone(0, -113)
                    };
                    break;
                default:
                    if (!SkatExtraMaps.Try(style, first, out int level, out var forward,
                        out var depots, out var defense, out var zones))
                        throw new System.ArgumentOutOfRangeException(nameof(style));
                    Spawn = new Vector3(infantry.x, level, infantry.z);
                    Facing = Quaternion.LookRotation(forward);
                    Defense = defense;
                    Zones = zones;
                    Depot = Remote ? depots[slot - 1] : Spawn;
                    break;
            }
        }
    }
}
