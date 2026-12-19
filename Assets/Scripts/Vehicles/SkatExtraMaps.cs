using Legacy.Voxel;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Canonical points use the first team's end of each arena. Rotate the
    // layout by 180 degrees around the same centre as the terrain generator.
    internal static class SkatExtraMaps
    {
        public static bool Try(MapTerrainStyle style, bool first, out int spawnY,
            out Vector3 forward, out Vector3[] remote, out Vector3 defense, out Vector3[] zones)
        {
            int sign = first ? 1 : -1;
            forward = Vector3.forward * sign;
            int cx = 250, cz = 259;
            Vector3 Point(int x, int y, int z) =>
                new Vector3(cx + (x - cx) * sign, y, cz + (z - cz) * sign);

            switch (style)
            {
                case MapTerrainStyle.MiniPylons:
                    cx = MiniPylonsTerrain.ArenaCenterX;
                    cz = MiniPylonsTerrain.ArenaCenterZ;
                    spawnY = MiniPylonsTerrain.BaseFloorY + 1;
                    forward = new Vector3(135, 0, 121).normalized * sign;
                    // Split around the pair of gate towers. Keep the middle
                    // diagonal free for the infantry wave.
                    remote = new[] { Point(137, spawnY, 59), Point(80, spawnY, 115) };
                    defense = Point(101, spawnY, 78);
                    zones = new[]
                    {
                        Point(149, spawnY, 121), Point(200, spawnY, 90),
                        Point(139, spawnY, 157), Point(215, spawnY, 151),
                        Point(188, spawnY, 180), Point(215, spawnY, 207)
                    };
                    return true;
                case MapTerrainStyle.RedRockCanyon:
                    cx = RedRockCanyonTerrain.ArenaCenterX;
                    cz = RedRockCanyonTerrain.ArenaCenterZ;
                    spawnY = RedRockCanyonTerrain.BaseFloorY + 1;
                    // Bottom of the west slot and dry east bank. The central
                    // wash lies two blocks lower and curves under the rock arch.
                    remote = new[] { Point(227, spawnY, 105), Point(283, spawnY, 105) };
                    defense = Point(239, spawnY, 85);
                    zones = new[]
                    {
                        Point(275, spawnY - 2, 157), Point(208, spawnY, 163),
                        Point(222, spawnY, 206), Point(267, spawnY - 2, 211),
                        Point(251, spawnY - 2, 255), Point(274, spawnY - 2, 126)
                    };
                    return true;
                case MapTerrainStyle.Tomb:
                    cx = TombTerrain.CenterX;
                    cz = TombTerrain.CenterZ;
                    spawnY = TombTerrain.Court + 1;
                    // Both parking lanes pass between the tomb walls and
                    // the central plinth, on the lower court under the canopy.
                    remote = new[] { Point(234, spawnY, 113), Point(266, spawnY, 113) };
                    defense = Point(250, spawnY, 88);
                    zones = new[]
                    {
                        Point(250, spawnY, 157), Point(226, spawnY, 147),
                        Point(274, spawnY, 147), Point(239, spawnY, 123),
                        Point(261, spawnY, 123), Point(250, spawnY, 103)
                    };
                    return true;
                case MapTerrainStyle.MoonlitValley:
                    cx = MoonlitValleyTerrain.CenterX;
                    cz = MoonlitValleyTerrain.CenterZ;
                    spawnY = MoonlitValleyTerrain.LandingY + 1;
                    // The wooded banks are steep. Use two bends on the flat
                    // stream, where the terrain generator excludes tree trunks.
                    Vector3 River(int z) => Point(cx + Mathf.RoundToInt(MoonlitValleyTerrain.StreamX(z - cz)),
                        MoonlitValleyTerrain.IceY + 1, z);
                    remote = new[] { Point(250, spawnY - 2, 102), River(136) };
                    defense = Point(250, spawnY, 84);
                    zones = new[]
                    {
                        River(198), River(164), River(224), River(239),
                        Point(232, MoonlitValleyTerrain.IceY + 1, 259),
                        Point(268, MoonlitValleyTerrain.IceY + 1, 259)
                    };
                    return true;
                case MapTerrainStyle.JungleShrine:
                    cx = JungleShrineTerrain.CenterX;
                    cz = JungleShrineTerrain.CenterZ;
                    spawnY = JungleShrineTerrain.UpperY + 1;
                    // Flanking pads on the elevated base terrace keep the center approach open for infantry.
                    remote = new[] { Point(220, spawnY, 84), Point(280, spawnY, 84) };
                    defense = Point(250, spawnY, 108);
                    zones = new[]
                    {
                        Point(170, JungleShrineTerrain.BridgeY + 1, 160),
                        Point(330, JungleShrineTerrain.BridgeY + 1, 160),
                        Point(250, JungleShrineTerrain.CourtY + 1, 194),
                        Point(214, JungleShrineTerrain.CourtY + 1, 259),
                        Point(286, JungleShrineTerrain.CourtY + 1, 259),
                        Point(250, JungleShrineTerrain.CourtY + 1, 232)
                    };
                    return true;
                default:
                    spawnY = 0;
                    remote = zones = null;
                    defense = default;
                    return false;
            }
        }
    }
}
