using System;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // The hull and the rotating station share a rest grid. Only the station's transform
    // changes, so turning it never resamples voxels or rebuilds the meshes.
    public sealed partial class SkatVoxels : MonoBehaviour
    {
        static readonly ProfilerMarker InitializeMarker = new("Skat.Model.Initialize");
        static readonly ProfilerMarker TraceMarker = new("Skat.Damage.Trace");
        static readonly ProfilerMarker ApplyMarker = new("Skat.Damage.Apply");
        static readonly ProfilerMarker CutMarker = new("Skat.Damage.Cut");
        static readonly ProfilerMarker CheckAttachmentsMarker = new("Skat.Damage.CheckAttachments");
        static readonly ProfilerMarker ConnectivityMarker = new("Skat.Damage.Connectivity");
        static readonly ProfilerMarker SeparateIslandsMarker = new("Skat.Damage.SeparateIslands");

        public const int Width = 24, Height = 16, Length = 48;
        const int Plane = Width * Height, Count = Plane * Length;
        public const float Unit = .125f;
        public static readonly Vector3 Origin = new Vector3(-1.5f, 0, -3);
        static readonly Vector3 Pivot = new Vector3(0, 1.25f, -2.125f);

        internal enum Part : byte
        {
            Empty, Frame, Trim, Power, Driver, Operator, Left, Right,
            FrontLeft, FrontRight, RearLeft, RearRight, Station, Count
        }

        readonly Part[] cells = new Part[Count];
        // Immutable rest shape, shared by every piece of this vehicle. A face
        // exposed by a cut must keep its finish through all subsequent rebuilds.
        Part[] originalCells;
        Paint[] paints;
        readonly int[] original = new int[(int)Part.Count];
        readonly int[] intact = new int[(int)Part.Count];
        // Synchronous main-thread scratch. A detached piece copies the queue
        // before it starts simulating. Notify listeners only after the flood ends.
        static readonly int[] queue = new int[Count];
        static readonly int[] island = new int[Count];
        static readonly int[] cuts = new int[64];
        int cutCount;
        bool verified;
        internal int ChangedSections { get; private set; }
        public int DamageVersion { get; private set; }

        public Transform Turret { get; private set; }
        float pulseStart = -1f;
        internal const float PulseDuration = .19f;

        internal void BeginPulse() => pulseStart = Time.time;

        void AnimateStation()
        {
            if (pulseStart < 0f) return;
            float t = (Time.time - pulseStart) / PulseDuration;
            if (t >= 1 || !CanOperate)
            {
                pulseStart = -1;
                Turret.localPosition = Pivot;
                return;
            }
            float travel = t < .22f ? Mathf.SmoothStep(0, 1, t / .22f)
                : 1 - Mathf.SmoothStep(0, 1, (t - .22f) / .78f);
            Turret.localPosition = Pivot - Turret.localRotation * Vector3.forward * (Unit * travel);
        }
        internal event Action GeometryChanged;
        public int Remaining { get; private set; }
        public bool HasDamage => !IsFragment && Remaining < Count - original[0];
        public int LiftCount { get; private set; }
        public bool Powered => Works(Part.Power);
        public bool DriverSeat => Works(Part.Driver);
        public bool OperatorSeat => Works(Part.Operator);
        public bool LeftStep => Works(Part.Left);
        public bool RightStep => Works(Part.Right);
        public bool CanDrive => Powered && DriverSeat && LiftCount >= 3;
        public bool CanOperate => Powered && OperatorSeat && Works(Part.Station);

        public bool LiftIntact(int index) =>
            (uint)index < 4 && Works((Part)((int)Part.FrontLeft + index));

        internal bool Works(Part part) => !IsFragment && intact[(int)part] > 0 && 2 * intact[(int)part] >= original[(int)part];
        internal float Integrity(Part part) => original[(int)part] == 0 ? 0 :
            (float)intact[(int)part] / original[(int)part];

        public void Initialize(Character.Team team)
        {
            using var sample = InitializeMarker.Auto();
            Array.Clear(cells, 0, Count);
            paints = new Paint[Count];
            verified = false;
            smoking = 0;
            nextPuff = nextSpark = nextImpact = 0;
            DamageVersion++;
            ChangedSections = 0x1ff;
            BuildModel(team);
            originalCells = (Part[])cells.Clone();
            if (!Turret) CreateMeshes();
            Turret.localPosition = Pivot;
            pulseStart = -1;
            Turret.localRotation = Quaternion.identity;
            Array.Clear(original, 0, original.Length);
            Recount();
            Array.Copy(intact, original, intact.Length);
            hullCache = new Surface();
            stationCache = new Surface();
            hullDirty = stationDirty = true;
            Rebuild();
        }

        void Recount()
        {
            Array.Clear(intact, 0, intact.Length);
            for (int i = 0; i < Count; i++) intact[(int)cells[i]]++;
            Remaining = Count - intact[0];
            CountLifts();
        }

        void CountLifts()
        {
            LiftCount = 0;
            for (int i = 0; i < 4; i++) if (LiftIntact(i)) LiftCount++;
        }

        static int Index(int x, int y, int z) => x + y * Width + z * Plane;
        internal bool Occupied(int x, int y, int z) => cells[Index(x, y, z)] != Part.Empty;
        static bool Inside(int x, int y, int z) =>
            (uint)x < Width && (uint)y < Height && (uint)z < Length;

        public bool SolidAt(Vector3 localPosition)
        {
            if (CheckCell(localPosition, false)) return true;
            return Turret && localPosition.y >= Pivot.y &&
                CheckCell(Quaternion.Inverse(Turret.localRotation) * (localPosition - Turret.localPosition) + Pivot, true);
        }

        bool CheckCell(Vector3 p, bool station)
        {
            var v = Vector3Int.FloorToInt((p - Origin) / Unit);
            return Inside(v.x, v.y, v.z) && Matches(cells[Index(v.x, v.y, v.z)], station);
        }

        static bool Matches(Part p, bool station) => p != Part.Empty && (p == Part.Station) == station;

        // Return the first filled cell along a finite segment, including rays through an
        // existing hole. The coarse movement colliders are never a source of hit data.
        public bool Trace(Vector3 worldStart, Vector3 worldEnd, out Vector3 point, out Vector3 normal)
        {
            point = normal = default;
            if (Remaining == 0 || worldStart == worldEnd) return false;
            using var sample = TraceMarker.Auto();
            float t = 1;
            bool hit = TraceGrid(transform, false, worldStart, worldEnd, ref t, ref normal);
            if (intact[(int)Part.Station] > 0 &&
                TraceGrid(Turret, true, worldStart, worldEnd, ref t, ref normal)) hit = true;
            if (hit) point = Vector3.LerpUnclamped(worldStart, worldEnd, t);
            return hit;
        }

        bool TraceGrid(Transform space, bool station, Vector3 a, Vector3 b, ref float limit, ref Vector3 normal)
        {
            Vector3 start = (space.InverseTransformPoint(a) + (station ? Pivot : Vector3.zero) - Origin) / Unit;
            Vector3 delta = space.InverseTransformVector(b - a) / Unit;
            Vector3 bounds = new Vector3(Width, Height, Length);
            float t = 0, end = limit;
            Vector3 face = -delta.normalized;
            Vector3Int step = default;
            Vector3 next = default, stride = default;
            for (int axis = 0; axis < 3; axis++)
            {
                float d = delta[axis], s = start[axis];
                float low = station && axis == 1 ? Pivot.y / Unit : 0;
                if (Mathf.Abs(d) < 1e-7f)
                {
                    if (s < low || s >= bounds[axis]) return false;
                    next[axis] = float.PositiveInfinity;
                    continue;
                }
                step[axis] = d > 0 ? 1 : -1;
                stride[axis] = 1 / Mathf.Abs(d);
                float entry = ((d > 0 ? low : bounds[axis]) - s) / d;
                if (entry > t)
                {
                    t = entry;
                    face = default;
                    face[axis] = -step[axis];
                }
                end = Mathf.Min(end, ((d > 0 ? bounds[axis] : low) - s) / d);
                if (t > end) return false;
            }

            Vector3Int cell = Vector3Int.FloorToInt(start + delta * t + delta.normalized * .0001f);
            for (int axis = 0; axis < 3; axis++)
                if (step[axis] != 0)
                    next[axis] = (cell[axis] + (step[axis] > 0 ? 1 : 0) - start[axis]) / delta[axis];
            while (t <= end && Inside(cell.x, cell.y, cell.z))
            {
                if (Matches(cells[Index(cell.x, cell.y, cell.z)], station))
                {
                    limit = t;
                    normal = space.TransformDirection(face);
                    return true;
                }
                // Cross tied planes together. Cells touched only at an edge or a
                // corner should not fill a diagonal hole in the model.
                t = Mathf.Min(next.x, Mathf.Min(next.y, next.z));
                if (t > end) break;
                face = default;
                for (int axis = 0; axis < 3; axis++)
                {
                    if (next[axis] > t) continue;
                    next[axis] += stride[axis];
                    cell[axis] += step[axis];
                    if (face == Vector3.zero) face[axis] = -step[axis];
                }
            }
            return false;
        }

        public void Damage(Vector3 worldPoint, float radius)
        {
            if (Remaining == 0 || radius < 0) return;
            using var sample = ApplyMarker.Auto();
            fragmentsLeft = 8;
            bool wasPowered = Powered;
            cutCount = ChangedSections = 0;
            bool changed = Cut(transform.InverseTransformPoint(worldPoint), radius, false);
            changed |= Cut(Turret.InverseTransformPoint(worldPoint) + Pivot, radius, true);
            if (!changed) return;
            // A small cut away from the frame can only isolate pieces of the
            // touched attachments. Splits and frame hits use the full algorithm.
            if (IsFragment || !verified || cutCount > cuts.Length || !AttachmentsSupported())
                RemoveDetached();
            verified = true;
            CountLifts();
            DamageVersion++;
            if (Powered != wasPowered) stationDirty = true;
            if (IsFragment) RefreshFragment();
            else
            {
                DamageFeedback();
                GeometryChanged?.Invoke();
            }
        }

        bool Cut(Vector3 center, float radius, bool station)
        {
            using var sample = CutMarker.Auto();
            Vector3 p = (center - Origin) / Unit - Vector3.one * .5f;
            float r = Mathf.Max(.87f, radius / Unit);
            Vector3Int lo = Vector3Int.Max(Vector3Int.zero, Vector3Int.CeilToInt(p - Vector3.one * r));
            Vector3Int hi = Vector3Int.Min(new Vector3Int(Width-1, Height-1, Length-1),
                Vector3Int.FloorToInt(p + Vector3.one * r));
            bool changed = false;
            for (int z = lo.z; z <= hi.z; z++)
            for (int y = lo.y; y <= hi.y; y++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                int i = Index(x, y, z);
                if (!Matches(cells[i], station) || (new Vector3(x, y, z) - p).sqrMagnitude > r*r) continue;
                if (cutCount < cuts.Length) cuts[cutCount] = i;
                cutCount++;
                RemoveCell(i);
                changed = true;
            }
            return changed;
        }

        bool AttachmentsSupported()
        {
            for (int k = 0; k < cutCount; k++)
                if (originalCells[cuts[k]] == Part.Frame) return false;
            using var sample = CheckAttachmentsMarker.Auto();
            Array.Clear(island, 0, Count);
            for (int k = 0; k < cutCount; k++)
            {
                int i = cuts[k], x = i % Width, y = i / Width % Height;
                Part part = originalCells[i];
                if (x > 0 && !Supported(i - 1, part) || x < Width - 1 && !Supported(i + 1, part) ||
                    y > 0 && !Supported(i - Width, part) || y < Height - 1 && !Supported(i + Width, part) ||
                    i >= Plane && !Supported(i - Plane, part) || i < Count - Plane && !Supported(i + Plane, part))
                    return false;
            }
            return true;
        }

        bool Supported(int index, Part part)
        {
            if (cells[index] != part || island[index] != 0) return true;
            queue[0] = index;
            island[index] = 1;
            // A flood starting on an attachment visits only cells of that part.
            int n = Flood(1, 1, Link.Attachment);
            for (int k = 0; k < n; k++)
            {
                int i = queue[k], x = i % Width, y = i / Width % Height;
                if (x > 0 && cells[i-1] == Part.Frame || x < Width-1 && cells[i+1] == Part.Frame ||
                    y > 0 && cells[i-Width] == Part.Frame || y < Height-1 && cells[i+Width] == Part.Frame ||
                    i >= Plane && cells[i-Plane] == Part.Frame || i < Count-Plane && cells[i+Plane] == Part.Frame)
                    return true;
            }
            return false;
        }

        enum Link { Structure, Attachment, Debris }

        // Start with the largest surviving six-connected frame. Upholstery, footboards
        // and other attachments cannot serve as a bridge between two severed halves.
        void RemoveDetached()
        {
            using var sample = ConnectivityMarker.Auto();
            Array.Clear(island, 0, Count);
            bool loose = IsFragment;
            int best = 0, largest = 0, label = 0;
            for (int i = 0; i < Count; i++)
            {
                if (cells[i] == Part.Empty || island[i] != 0 || (!loose && cells[i] != Part.Frame)) continue;
                queue[0] = i;
                island[i] = ++label;
                int size = Flood(1, label, loose ? Link.Debris : Link.Structure);
                if (size == Remaining) return;
                if (size > largest) { best = label; largest = size; }
            }
            if (!loose && best != 0)
            {
                int n = 0;
                for (int i = 0; i < Count; i++)
                    if (island[i] == best) queue[n++] = i;
                if (Flood(n, best, Link.Attachment) == Remaining) return;
            }

            using var separate = SeparateIslandsMarker.Auto();
            // Keep the largest island marked. Collect the rest by face contact, so a
            // separated pod or seat survives even when it contains no frame cells.
            for (int i = 0; i < Count; i++)
                if (island[i] != best) island[i] = 0;
            for (int i = 0; i < Count; i++)
            {
                if (cells[i] == Part.Empty || island[i] != 0) continue;
                queue[0] = i;
                island[i] = ++label;
                int size = Flood(1, label, Link.Debris);
                bool preserved = TryDetach(size);
                for (int j = 0; j < size; j++) RemoveCell(queue[j], !preserved);
            }
        }

        void RemoveCell(int i, bool chip = true)
        {
            Part part = cells[i];
            (part == Part.Station ? stationCache : hullCache)?.Invalidate(i);
            if (part == Part.Station) stationDirty = true;
            else hullDirty = true;
            ChangedSections |= 1 << SkatMotor.Section(i % Width, i / Plane);
            if (chip) Chip(i);
            intact[(int)part]--;
            intact[0]++;
            Remaining--;
            cells[i] = Part.Empty;
        }

        int Flood(int n, int label, Link link)
        {
            for (int head = 0; head < n; head++)
            {
                int i = queue[head];
                int x = i % Width, y = i / Width % Height;
                Part source = cells[i];
                if (x > 0) Visit(i - 1);
                if (x < Width - 1) Visit(i + 1);
                if (y > 0) Visit(i - Width);
                if (y < Height - 1) Visit(i + Width);
                if (i >= Plane) Visit(i - Plane);
                if (i < Count - Plane) Visit(i + Plane);

                void Visit(int j)
                {
                    Part p = cells[j];
                    if (island[j] != 0 || p == Part.Empty) return;
                    if (link == Link.Structure && p != Part.Frame) return;
                    if (link == Link.Attachment && source != Part.Frame && source != p) return;
                    island[j] = label;
                    queue[n++] = j;
                }
            }
            return n;
        }
    }
}
