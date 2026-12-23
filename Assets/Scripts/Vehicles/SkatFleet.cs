using UnityEngine;
using System.Collections.Generic;
using Unity.Mathematics;
using Unity.Profiling;
using Legacy.Voxel;

namespace Legacy.Vehicles
{
    // A pad owns one vehicle for its entire lifetime, even if the opposing team takes it.
    public sealed class SkatFleet : MonoBehaviour
    {
        static readonly ProfilerMarker InstallMarker = new("Skat.Fleet.Install");
        static readonly ProfilerMarker UpdateMarker = new("Skat.Fleet.Update");
        static readonly ProfilerMarker SpawnMarker = new("Skat.Fleet.Spawn");
        static readonly ProfilerMarker ReturnMarker = new("Skat.Fleet.Return");
        static readonly ProfilerMarker FindPadMarker = new("Skat.Fleet.FindPad");
        static readonly ProfilerMarker SpawnCheckMarker = new("Skat.Fleet.CheckDropZone");
        static readonly ProfilerMarker TraceMarker = new("Skat.Fleet.Trace");
        static readonly ProfilerMarker DamageMarker = new("Skat.Fleet.AreaDamage");

        sealed class Pad
        {
            public SkatArena arena;
            public Character.Team team;
            public SkatCraft craft;
            public Rigidbody body;
            public readonly SkatEscape escape = new SkatEscape();
            public float retryAt, abandonedSince = -1f;
            public int nextSite;
            public bool lost;

            public void ResetSearch()
            {
                abandonedSince = -1f;
                retryAt = 0;
                nextSite = 0;
            }
        }

        public const int MaxVehicles = 6;
        Pad[] pads;
        public static int Count => current ? current.pads.Length : 0;
        readonly List<SkatCraft> wrecks = new();
        static SkatFleet current;
        public const float RespawnDelay = 45f;
        public const float ReturnDelay = 90f;
        const float HomeRadius = 24f, KeepNearby = 24f;
        const int SitesPerPadPerFrame = 4;
        static readonly List<Vector3> sites = ParkingSites();
        WorldGeneratorInit world;
        int ground;
        Material finish;
        internal Material Paint
        {
            get
            {
                if (!finish) finish = SkatVoxels.CreatePaint();
                return finish;
            }
        }

        public static void Install(WorldGeneratorInit world, WorldGeneratorInit.MapData map, MapTerrainStyle style)
        {
            if (!GameManager.Single || !map.spawnTeamOne || !map.spawnTeamTwo) return;
            if (style == MapTerrainStyle.HeightmapDefault) return;
            using var sample = InstallMarker.Auto();
            Shutdown();
            var root = new GameObject("Skat fleet");
            root.transform.SetParent(world.transform, false);
            current = root.AddComponent<SkatFleet>();
            current.world = world;
            current.ground = LayerMask.GetMask("Ground");
            int count = Mathf.Clamp(map.vehiclesPerTeam, 1, MaxVehicles / 2);
            current.pads = new Pad[count * 2];
            for (int i = 0; i < current.pads.Length; i++)
            {
                bool first = (i & 1) == 0;
                var spawn = first ? map.spawnTeamOne : map.spawnTeamTwo;
                current.pads[i] = new Pad
                {
                    arena = new SkatArena(style, spawn.position, first, i / 2, count),
                    team = first ? Character.Team.One : Character.Team.Two
                };
            }
            root.AddComponent<SkatPlayer>();
        }

        public static void Shutdown()
        {
            if (!current) return;
            current.gameObject.SetActive(false);
            Destroy(current.gameObject);
            current = null;
        }

        void OnDestroy()
        {
            routes.Dispose();
            if (finish) Destroy(finish);
            if (current == this) current = null;
        }

        readonly SkatRoute.Batch routes = new();
        internal static SkatRoute.Batch Routes => current ? current.routes : null;
        void LateUpdate() => routes.Flush();

        public static SkatCraft At(int index) => (uint)index < (uint)Count ? current.pads[index].craft : null;

        void Update()
        {
            if (SkatCraft.InputBlocked) return;
            using var sample = UpdateMarker.Auto();
            for (int i = wrecks.Count - 1; i >= 0; --i)
                if (!wrecks[i]) wrecks.RemoveAt(i);
            foreach (var pad in pads)
            {
                if (pad.craft && !ReadyToReturn(pad)) continue;
                if (Time.time < pad.retryAt || !TryPad(pad, out var pos, out var rot)) continue;
                pad.ResetSearch();
                pad.escape.Reset();
                if (pad.craft)
                {
                    using var returning = ReturnMarker.Auto();
                    // Return the same surviving grid without repairing it or creating
                    // another vehicle while this one is still available in the field.
                    var body = pad.body;
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                    body.position = pos;
                    body.rotation = rot;
                    pad.craft.Pilot.SetHome(pad.arena, pos);
                    continue;
                }
                using var spawn = SpawnMarker.Auto();
                var go = new GameObject($"Skat {pad.team} {pad.arena.Slot + 1}");
                go.transform.SetParent(transform, false);
                go.transform.SetPositionAndRotation(pos, rot);
                pad.craft = go.AddComponent<SkatCraft>();
                pad.craft.Initialize(pad.team);
                pad.body = go.GetComponent<Rigidbody>();
                pad.craft.Pilot.SetHome(pad.arena, pos);
                // Limit the larger mesh and physics setup to one craft per frame.
                break;
            }
        }

        bool ReadyToReturn(Pad pad)
        {
            var craft = pad.craft;
            var position = craft.transform.position;
            bool lost = !craft.Body.CanDrive || !craft.Driver.Available || position.y < -10f;
            if (craft.Occupied || lost)
            {
                pad.escape.Reset();
                craft.Stuck = false;
            }
            else if (!pad.escape.Update(craft, pad.body.linearVelocity)) return false;
            lost |= craft.Stuck;
            Vector3 home = position - (pad.arena.Remote ? craft.Pilot.Home : pad.arena.Spawn);
            home.y = 0;
            if (craft.Occupied || (!lost && home.sqrMagnitude <= HomeRadius * HomeRadius))
            {
                pad.ResetSearch();
                return false;
            }

            // A new breakdown starts its own timer, even during a pending return.
            if (pad.abandonedSince == -1f || pad.lost != lost)
            {
                pad.ResetSearch();
                pad.lost = lost;
                pad.abandonedSince = Time.time;
            }
            if (Time.time - pad.abandonedSince < (lost ? RespawnDelay : ReturnDelay)) return false;

            if (!lost)
            {
                // Check again every search frame. The player may be approaching
                // while the pad is blocked, including during a drop from above.
                var player = GameManager.Single.player;
                if (!player || !player.Character || player.Character.IsAnig) return true;
                var delta = (player.PelvisBone ? player.PelvisBone.position : player.transform.position) - position;
                delta.y = 0;
                return delta.sqrMagnitude > KeepNearby * KeepNearby;
            }

            craft.Retire();
            wrecks.Add(craft);
            Destroy(craft.gameObject, 15f);
            pad.craft = null;
            pad.body = null;
            return true;
        }

        static List<Vector3> ParkingSites()
        {
            var result = new List<Vector3>(820);
            for (int k = 0; k < 6; k++)
                result.Add(new Vector3((k % 2 == 0 ? 1 : -1) * (5 + 4 * (k / 2)), 0, 8));

            // Square rings on the voxel grid, clipped to the flat radius-22 pad.
            // Keep the centre clear for the player and a five-block margin at the rim.
            for (int r = 6; r <= 17; r++)
            for (int d = -r; d < r; d++)
            {
                if (r * r + d * d > 17 * 17) continue;
                result.Add(new Vector3(d, 0, r));
                result.Add(new Vector3(-d, 0, -r));
                result.Add(new Vector3(r, 0, -d));
                result.Add(new Vector3(-r, 0, d));
            }
            return result;
        }

        bool TryPad(Pad pad, out Vector3 pos, out Quaternion rotation)
        {
            using var sample = FindPadMarker.Auto();
            var arena = pad.arena;
            rotation = arena.Facing;
            pos = default;
            for (int n = 0; n < SitesPerPadPerFrame && pad.nextSite < sites.Count; n++)
            {
                int index = pad.nextSite++;
                var offset = sites[index];
                if (arena.Remote && index < 6)
                    offset = Vector3.forward * (((index + 1) / 2) * (index % 2 == 1 ? 6 : -6));
                var point = arena.Depot + rotation * offset;
                var floor = new Vector3(Mathf.Round(point.x), point.y, Mathf.Round(point.z));
                if (arena.Remote && (floor - arena.Spawn).sqrMagnitude < 36 * 36) continue;
                if (arena.Remote && !Separated(pad, floor)) continue;
                if (arena.Remote)
                {
                    // Follow the local terrain, without dropping into a deep
                    // crater or spawning on the roof of a tunnel.
                    if (!Physics.Raycast(floor + Vector3.up * 2.4f, Vector3.down, out var hit,
                        4.8f, ground, QueryTriggerInteraction.Ignore)) continue;
                    floor.y = Mathf.Round(hit.point.y);
                }
                if (!SolidApron(floor)) continue;

                // A tunnel roof is valid overhead cover away from the drop zone.
                // Keep the drop column clear at the original infantry bases.
                float halfHeight = arena.Remote ? 2f : Mathf.Max(2f, (arena.DropHeight + 3f - floor.y) * .5f);
                if (Physics.CheckBox(floor + Vector3.up * (halfHeight + .025f),
                    new Vector3(2.95f, halfHeight, 3.4f), rotation, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (!GroundAt(floor) || !GroundAt(floor + rotation * new Vector3(2.22f, 0, .9f)) ||
                    !GroundAt(floor + rotation * new Vector3(-2.22f, 0, .9f)) ||
                    !GroundAt(floor + rotation * new Vector3(2.22f, 0, -.875f)) ||
                    !GroundAt(floor + rotation * new Vector3(-2.22f, 0, -.875f))) continue;
                pos = floor + Vector3.up * SkatMotor.Clearance;
                return true;
            }
            if (pad.nextSite == sites.Count)
            {
                pad.nextSite = 0;
                pad.retryAt = Time.time + 1;
            }
            return false;
        }

        bool Separated(Pad pad, Vector3 point)
        {
            // A parked vehicle may be across the map. Keep its depot reserved
            // for it when a neighbouring pad looks for a replacement site.
            foreach (var other in pads)
            {
                if (other == pad || !other.arena.Remote) continue;
                var home = other.craft ? other.craft.Pilot.Home : other.arena.Depot;
                var delta = point - home;
                if (delta.x * delta.x + delta.z * delta.z < 18f * 18f) return false;
            }
            return true;
        }

        bool GroundAt(Vector3 floor) =>
            Physics.Raycast(floor + Vector3.up * .3f, Vector3.down, out var hit, .6f, ground,
                QueryTriggerInteraction.Ignore) && hit.normal.y > .95f && Mathf.Abs(hit.point.y - floor.y) < .05f;

        bool SolidApron(Vector3 floor)
        {
            // Mesh colliders can lag a destruction edit. Read every live surface
            // cell under the hull and exits. The terrain meshes shift X by -1.
            int size = world.size, y = Mathf.RoundToInt(floor.y) - 1;
            int x0 = (int)floor.x - 3 + 1, z0 = (int)floor.z - 3;
            for (int x = x0; x < x0 + 6; x++)
            for (int z = z0; z < z0 + 6; z++)
            {
                if (!world.TryGetChunk(new int3(x / size, y / size, z / size), out var chunk) ||
                    !chunk || chunk.GetBlock(x % size, y % size, z % size) == 0) return false;
            }
            return true;
        }

        public static bool AboveVehicle(Vector3 spawn)
        {
            if (!current) return false;
            using var sample = SpawnCheckMarker.Auto();
            foreach (var pad in current.pads)
                if (pad.craft && Overlaps(pad.craft)) return true;
            foreach (var craft in current.wrecks)
                if (craft && Overlaps(craft)) return true;
            var fragments = SkatVoxels.Fragments;
            for (int i = 0; i < fragments.Count; i++)
            {
                var p = fragments[i].transform.position - spawn;
                if (p.x*p.x + p.z*p.z < 25f) return true;
            }
            return false;

            bool Overlaps(SkatCraft vehicle)
            {
                var p = vehicle.transform.InverseTransformPoint(spawn);
                return Mathf.Abs(p.x) < 2.8f && Mathf.Abs(p.z) < 3.7f;
            }
        }

        // The physics hull is on Ignore Raycast. A hole may expose another target further along the segment.
        public static SkatVoxels Trace(Vector3 from, Vector3 to, SkatCraft ignore, out RaycastHit hit)
        {
            hit = default;
            if (!current) return null;
            var segment = to - from;
            float lengthSq = segment.sqrMagnitude;
            if (lengthSq < 1e-12f) return null;
            using var sample = TraceMarker.Auto();
            SkatVoxels nearest = null;
            RaycastHit result = default;
            foreach (var pad in current.pads)
                if (pad.craft && pad.craft != ignore) Check(pad.craft.Body);
            foreach (var old in current.wrecks)
                if (old && old != ignore) Check(old.Body);
            var fragments = SkatVoxels.Fragments;
            for (int i = 0; i < fragments.Count; i++) Check(fragments[i]);
            hit = result;
            return nearest;

            void Check(SkatVoxels body)
            {
                // The original local grid fits a 4-block radius, even when split and rotated.
                var offset = body.transform.position - from;
                float t = Mathf.Clamp01(Vector3.Dot(segment, offset) / lengthSq);
                if ((offset - segment * t).sqrMagnitude > 16f) return;
                if (!body.Trace(from, to, out var point, out var normal)) return;
                to = point;
                nearest = body;
                result = new RaycastHit { point = point, normal = normal, distance = Vector3.Distance(from, point) };
            }
        }

        public static void AreaDamage(Vector3 point, float radius)
        {
            if (!current) return;
            using var sample = DamageMarker.Auto();
            // Newly detached islands already received this cut in the parent grid.
            var fragments = SkatVoxels.Fragments;
            float range = radius + 4f;
            for (int i = fragments.Count - 1; i >= 0; i--)
                if ((fragments[i].transform.position - point).sqrMagnitude <= range*range)
                    fragments[i].Damage(point, radius);
            foreach (var pad in current.pads)
                if (pad.craft) pad.craft.Damage(point, radius);
            foreach (var old in current.wrecks)
                if (old) old.Damage(point, radius);
        }
    }
}
