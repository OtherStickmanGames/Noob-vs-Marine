using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatVoxels
    {
        static readonly ProfilerMarker BuildMarker = new("Skat.Model.Build");

        enum Paint : byte { Iron, Slate, Steel, Ivory, Team, Accent, Cushion, Lamp, Glow, Amber, Tread, Vent, Cut }
        readonly Color32[] palette =
        {
            new Color32(17, 25, 40, 255),
            new Color32(50, 74, 106, 255),
            new Color32(134, 168, 206, 255),
            new Color32(229, 222, 193, 255),
            default, default,
            new Color32(212, 160, 128, 255),
            new Color32(220, 255, 252, 255),
            new Color32(3, 165, 246, 255),
            new Color32(255, 57, 2, 255),
            new Color32(132, 151, 177, 255),
            new Color32(103, 128, 152, 255),
            new Color32(165, 183, 192, 255)
        };

        // Half-open ranges in grid coordinates. Surface paint never decides which
        // subsystem a cell belongs to, or whether it carries structural loads.
        void Box(Part part, Paint paint, int x0, int x1, int y0, int y1, int z0, int z1)
        {
            for (int z = z0; z < z1; z++)
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = Index(x, y, z);
                cells[i] = part;
                paints[i] = paint;
            }
        }

        void Pair(Part part, Paint paint, int left, int right, int bottom, int top, int back, int front)
        {
            Box(part, paint, left, right, bottom, top, back, front);
            Box(part, paint, Width-right, Width-left, bottom, top, back, front);
        }

        void BuildModel(Character.Team team)
        {
            using var sample = BuildMarker.Auto();
            bool blue = team == Character.Team.One;
            palette[(int)Paint.Team] = blue ? new Color32(3, 65, 255, 255) : new Color32(255, 32, 3, 255);
            palette[(int)Paint.Accent] = blue ? new Color32(6, 162, 255, 255) : new Color32(255, 100, 3, 255);

            // Two longitudinal spars under a shallow continuous deck.
            Pair(Part.Frame, Paint.Iron, 7, 10, 1, 3, 3, 45);
            Box(Part.Frame, Paint.Slate, 6, 18, 2, 4, 2, 46);
            Box(Part.Frame, Paint.Steel, 7, 17, 3, 4, 12, 38);
            for (int z = 14; z < 38; z += 2)
                Box(Part.Frame, Paint.Slate, 8, 16, 3, 4, z, z+1);
            Pair(Part.Frame, Paint.Team, 6, 7, 3, 4, 12, 37);
            for (int i = 0; i < 4; i++) BuildLift(i);
            BuildStep(false);
            BuildStep(true);

            // Swept, stepped bow with running lights and a split racing stripe.
            Box(Part.Frame, Paint.Iron, 7, 17, 2, 5, 46, 47);
            Box(Part.Frame, Paint.Slate, 8, 16, 3, 5, 47, 48);
            Box(Part.Frame, Paint.Ivory, 6, 18, 4, 6, 38, 46);
            Box(Part.Frame, Paint.Team, 7, 17, 6, 7, 38, 45);
            Box(Part.Frame, Paint.Team, 8, 16, 7, 8, 38, 43);
            Box(Part.Frame, Paint.Accent, 9, 15, 8, 9, 38, 41);
            for (int z = 38; z < 46; z++)
            {
                int h = z < 41 ? 9 : z < 43 ? 8 : z < 45 ? 7 : 6;
                Pair(Part.Frame, Paint.Ivory, 10, 11, h-1, h, z, z+1);
            }
            Pair(Part.Trim, Paint.Lamp, 7, 10, 5, 6, 46, 47);
            Pair(Part.Frame, Paint.Iron, 6, 7, 4, 5, 39, 45);
            Pair(Part.Frame, Paint.Glow, 6, 7, 4, 5, 40, 43);
            BuildSeat(Part.Driver, 27);
            BuildSeat(Part.Operator, 13);
            BuildPowerBay();
            BuildStation();
        }

        void BuildStep(bool right)
        {
            Part part = right ? Part.Right : Part.Left;
            int x = right ? 18 : 3;
            Box(part, Paint.Tread, x, x+3, 2, 3, 14, 34);
            Box(part, Paint.Accent, right ? 20 : 3, right ? 21 : 4, 2, 3, 14, 34);
        }

        void BuildLift(int index)
        {
            Part part = (Part)((int)Part.FrontLeft + index);
            bool rear = index >= 2;
            int x = (index & 1) == 0 ? 0 : 18;
            int z = rear ? 1 : 34;
            Box(part, Paint.Iron, x+1, x+5, 0, 1, z+2, z+11);
            Box(part, Paint.Glow, x+1, x+5, 0, 1, z+3, z+10);
            Box(part, Paint.Iron, x+1, x+5, 1, 5, z, z+13);
            Box(part, Paint.Slate, x, x+6, 1, 5, z+2, z+11);
            Box(part, Paint.Glow, x, x+6, 2, 3, z+2, z+11);
            Box(part, Paint.Ivory, x, x+6, 4, 5, z+2, z+11);
            Box(part, Paint.Team, x+1, x+5, 5, 6, z+1, z+12);
            Box(part, Paint.Accent, x+1, x+5, 6, 7, z+3, z+9);
            Box(part, Paint.Vent, x+2, x+4, 6, 7, z+3, z+9);
            Box(part, Paint.Glow, x+2, x+4, 6, 7, z+5, z+6);
            Box(part, Paint.Ivory, x+1, x+5, 5, 6, z+10, z+11);
            int lamp = rear ? z : z+12;
            Box(part, rear ? Paint.Amber : Paint.Lamp, x+2, x+4, 3, 4, lamp, lamp+1);
        }

        void BuildSeat(Part seat, int back)
        {
            Box(seat, Paint.Iron, 8, 16, 4, 6, back, back+7);
            Box(seat, Paint.Cushion, 9, 15, 6, 7, back+1, back+7);
            Box(seat, Paint.Slate, 8, 16, 6, 11, back, back+1);
            Box(seat, Paint.Cushion, 9, 15, 7, 11, back, back+1);
            Box(seat, Paint.Team, 9, 15, 11, 12, back, back+1);
            Pair(seat, Paint.Accent, 9, 10, 7, 11, back, back+1);

            // Handholds are outside the occupant's shoulders. Leave the entire
            // longitudinal opening between supports free for the entry animation.
            Pair(Part.Trim, Paint.Slate, 6, 7, 4, 10, back, back+1);
            Pair(Part.Trim, Paint.Accent, 6, 8, 9, 10, back, back+1);
            int console = back+9;
            Pair(Part.Trim, Paint.Iron, 7, 8, 4, 10, console, console+1);
            Box(Part.Trim, Paint.Slate, 8, 16, 9, 10, console, console+1);
            Box(Part.Trim, Paint.Glow, 11, 13, 9, 10, console, console+1);
            Pair(Part.Trim, Paint.Accent, 9, 10, 10, 11, console, console+1);
        }

        void BuildPowerBay()
        {
            // The centre and rear face of the power pack are exposed between two
            // load-bearing arches. The station sits on the arches, not on the pack.
            Pair(Part.Frame, Paint.Slate, 6, 8, 4, 9, 3, 11);
            Pair(Part.Frame, Paint.Team, 6, 7, 5, 8, 3, 11);
            Box(Part.Frame, Paint.Steel, 6, 18, 9, 10, 4, 10);
            Box(Part.Frame, Paint.Vent, 8, 16, 9, 10, 5, 9);
            Box(Part.Power, Paint.Iron, 8, 16, 3, 9, 3, 11);
            Box(Part.Power, Paint.Slate, 8, 16, 4, 8, 2, 3);
            Box(Part.Power, Paint.Glow, 9, 15, 5, 7, 2, 3);
            Pair(Part.Power, Paint.Ivory, 10, 11, 4, 8, 2, 3);
            Pair(Part.Frame, Paint.Amber, 6, 8, 5, 7, 2, 3);
        }

        void BuildStation()
        {
            // A compact gimballed sensor halo. The swept radius stays behind the seat.
            Box(Part.Station, Paint.Slate, 10, 14, 10, 12, 5, 9);
            Box(Part.Station, Paint.Team, 8, 16, 11, 13, 4, 10);
            Box(Part.Station, Paint.Slate, 9, 15, 13, 15, 4, 10);
            Pair(Part.Station, Paint.Ivory, 7, 9, 12, 15, 5, 9);
            Pair(Part.Station, Paint.Accent, 7, 9, 15, 16, 5, 9);
            Box(Part.Station, Paint.Iron, 10, 14, 12, 15, 10, 11);
            Box(Part.Station, Paint.Glow, 11, 13, 13, 15, 10, 11);
            Box(Part.Station, Paint.Glow, 10, 14, 13, 14, 3, 4);
            Box(Part.Station, Paint.Team, 10, 14, 15, 16, 5, 8);
        }
    }
}
