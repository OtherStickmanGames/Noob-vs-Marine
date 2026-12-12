using System.Collections.Generic;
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
    Vector3 previous;
    float lifetime;
    static readonly RaycastHit[] Hits = new RaycastHit[32];
    static readonly List<DestructedBlockData> Blocks = new List<DestructedBlockData>(32);

    public void Init(Vector3 dir, Character player)
    {
        lifetime = 0;
        SmokeSeed = Mathf.Repeat(Time.time * 7.31f + (GetInstanceID() & 255) * .618034f, 1f);
        owner = player;
        Mine = GameManager.Single.player && GameManager.Single.player.Character == player;
        Team = player.team;
        Direction = dir;
        previous = Origin = transform.position;
        transform.position += player.characterController.velocity * .05f;
        ShotFeedback.Instance.Launch(this);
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
            if (nearest < 0 || hits[i].distance < hits[nearest].distance) nearest = i;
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
                health.Value -= damage;
                if (alive) fx.Impact(this, hit, null, target, health.Value <= 0);
                if (health.Value <= 0) PhysicsExplosioner.Boom(hit.point, 1.1f, 380);
                break;
            case 9:
                Blocks.Clear();
                if (WorldGeneratorInit.Inst)
                    WorldGeneratorInit.Inst.DestroySphere(hit.point - hit.normal * .5f,
                        destructionRadius, Blocks, rebuildImmediate: false);
                fx.Impact(this, hit, Blocks.Count > 0 ? Blocks[0].ID : (byte)0, null, false);
                break;
            case 10:
                var debris = hit.transform.gameObject;
                if (!Grenka.TryRemoveDebris(debris, out byte id)) break;
                fx.Impact(this, hit, id, null, false, hit.transform);
                Destroy(debris);
                break;
        }
    }

    void Release(Vector3 end)
    {
        ShotFeedback.Instance.Stop(this, end);
        owner = null;
        gameObject.SetActive(false);
    }
}
