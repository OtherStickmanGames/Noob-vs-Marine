using System.Collections.Generic;
using Legacy.Vehicles;
using UnityEngine;

public class Projectile : MonoBehaviour
{
    public int damage = 1;
    public int destructionRadius = 3;
    public float speed = 50;
    public bool Mine { get; private set; }
    public Character.Team Team { get; private set; }
    public Vector3 Origin { get; private set; }
    public Vector3 Direction { get; private set; }
    public float SmokeSeed { get; private set; }

    Character owner;
    SkatCraft source;
    Legacy.Voxel.VoxelFragment roadTarget;
    int roadGeneration;
    Vector3 previous;
    float lifetime;
    static readonly RaycastHit[] Hits = new RaycastHit[32];
    static readonly List<DestructedBlockData> Blocks = new List<DestructedBlockData>(32);

    public void Init(Vector3 dir, Character player, SkatCraft vehicle = null)
    {
        source = vehicle;
        roadTarget = vehicle && vehicle.Pilot ? vehicle.Pilot.RoadTarget : null;
        roadGeneration = roadTarget ? roadTarget.PoolGeneration : 0;
        lifetime = 0;
        SmokeSeed = Mathf.Repeat(Time.time * 7.31f + (GetInstanceID() & 255) * .618034f, 1f);
        owner = player;
        Mine = GameManager.Single.player && GameManager.Single.player.Character == player;
        Team = player.team;
        Direction = dir;
        previous = Origin = transform.position;
        if (player.characterController.enabled)
            transform.position += player.characterController.velocity * .05f;
        ShotFeedback.Instance.Launch(this, vehicle ? vehicle.Body : null);
    }

    void Update()
    {
        if (Time.deltaTime <= 0) return;
        lifetime += Time.deltaTime;
        if (lifetime > 10)
        {
            Release(transform.position);
            return;
        }

        Vector3 end = transform.position + speed * Time.deltaTime * Direction;
        Vector3 segment = end - previous;
        int count = Physics.RaycastNonAlloc(previous, segment, Hits, segment.magnitude);
        // A faster shot can cross multiple surfaces in one frame. Unity returns unordered hits.
        var hits = Hits;
        if (count == Hits.Length)
        {
            hits = Physics.RaycastAll(previous, segment, segment.magnitude);
            count = hits.Length;
        }
        int nearest = -1;
        for (int i = 0; i < count; ++i)
        {
            if (owner && hits[i].collider.transform.IsChildOf(owner.transform)) continue;
            if (source && source.IsCrewCollider(hits[i].collider.transform)) continue;
            if (DroppedWeapon.IsDroppedWeaponCollider(hits[i].collider)) continue;
            if (nearest < 0 || hits[i].distance < hits[nearest].distance) nearest = i;
        }
        var voxels = SkatFleet.Trace(previous, nearest < 0 ? end : hits[nearest].point, source, out var impact);
        if (voxels)
        {
            voxels.Damage(impact.point, .26f);
            ShotFeedback.Instance.BlockImpact(this, impact, (byte)BlockID.IRON);
            Release(impact.point);
            return;
        }
        if (nearest < 0)
        {
            transform.position = previous = end;
            return;
        }

        var hit = hits[nearest];
        Resolve(hit);
        Release(hit.point);
    }

    void Resolve(RaycastHit hit)
    {
        var fx = ShotFeedback.Instance;
        switch (hit.transform.gameObject.layer)
        {
            case 8:
                var health = hit.transform.GetComponentInParent<HealthComponent>();
                if (!health) return;
                var target = health.GetComponent<Character>();
                bool alive = health.Value > 0;
                health.LastDamager = owner;
                health.LastDamageInfo = CharacterDeathInfo.FromProjectile(
                    hit.point, Direction, speed, source != null);
                health.Value -= damage;
                if (alive) fx.CharacterImpact(this, hit, target, health.Value <= 0);
                if (health.Value <= 0) PhysicsExplosioner.Boom(hit.point, 1.1f, 380);
                break;
            case 9:
                var center = hit.point - hit.normal * .5f;
                Blocks.Clear();
                if (WorldGeneratorInit.Inst)
                    WorldGeneratorInit.Inst.DestroySphere(center, destructionRadius, Blocks, rebuildImmediate: false,
                        shot: new Legacy.Voxel.VoxelProjectileHit(hit.point, Direction, speed, damage, source != null));
                // The first voxel in a sphere can be a neighbour. Storage X is offset by one.
                Vector3 cell = Vector3Int.FloorToInt(center) + Vector3Int.right;
                byte block = 0;
                foreach (var removed in Blocks)
                {
                    if (removed.pos != cell) continue;
                    block = removed.ID;
                    break;
                }
                fx.BlockImpact(this, hit, block);
                break;
            case 10:
            case 11:
                var fragment = hit.collider.GetComponentInParent<Legacy.Voxel.VoxelFragment>();
                if (fragment != null)
                {
                    Blocks.Clear();
                    // Only the struck, designated obstacle receives the wider cut.
                    // Never change the pooled projectile's terrain or blast radius.
                    bool clearing = fragment == roadTarget && fragment.PoolGeneration == roadGeneration &&
                        fragment.SolidCount <= Legacy.Voxel.FragmentNavigation.SmashableLimit;
                    int cut = clearing ? Mathf.Max(1, destructionRadius) : destructionRadius;
                    byte hitId = fragment.DestroySphereAtHit(hit.point, hit.normal, cut, Blocks);
                    if (fragment.IsActiveFragment)
                    {
                        var si = WorldGeneratorInit.Inst ? WorldGeneratorInit.Inst.StructuralIntegrity : null;
                        if (si != null)
                        {
                            var s = si.Settings;
                            fragment.ApplyProjectileImpulse(hit.point, Direction, speed, damage, source != null, s.shotImpulse, s.maxLinearSpeed, s.maxAngularSpeed);
                            if (destructionRadius >= 2)
                                si.ApplyExplosionImpulseToFragments(hit.point, destructionRadius);
                        }
                        else
                        {
                            fragment.ApplyProjectileImpulse(hit.point, Direction, speed, damage, source != null);
                        }
                    }
                    if (hitId != 0)
                        fx.BlockImpact(this, hit, hitId);
                    break;
                }
                var debris = hit.transform;
                if (!Grenka.TryRemoveDebris(debris.gameObject, out byte id)) break;
                fx.BlockImpact(this, hit, id, debris);
                break;
        }
    }

    void Release(Vector3 end)
    {
        ShotFeedback.Instance.Stop(this, end);
        owner = null;
        source = null;
        roadTarget = null;
        gameObject.SetActive(false);
    }
}
