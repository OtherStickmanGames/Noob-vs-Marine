// Unity Pipeline script eval, fresh Game scene in Play Mode, Confrontation (3).
// A normal grenade detonation and projectile hit, followed by explicit pool rollover.
using UnityEngine;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

var game = GameManager.Single;
var world = WorldGeneratorInit.Inst;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
void Check(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}
Check(Application.isPlaying && game && !game.player && world && WorldGeneratorInit.MapIdx == 3,
    "Expected a fresh Confrontation match before team selection.");
float start = Time.realtimeSinceStartup;
while (!game.mapGenerated || !game.allPlayers.Any(c => c && c.grenkaPrefab && c.projectilePrefab))
{
    await Task.Yield();
    Check(Application.isPlaying && Time.realtimeSinceStartup-start < 60, "World did not finish loading.");
}

var original = world.transform.Find("Grenade Debris");
Check(original && original.childCount == 80, "The entire pool must be ready at the start of the match.");
var objects = original.Cast<Transform>().Select(t => t.gameObject).ToArray();
Check(objects.All(o => !o.activeSelf && o.layer == 10 && o.GetComponent<MeshRenderer>() &&
    o.GetComponent<MeshFilter>() && o.GetComponent<BoxCollider>() && o.GetComponent<Rigidbody>()),
    "An initial slot is incomplete or active.");

var owner = game.allPlayers.First(c => c && c.grenkaPrefab && c.projectilePrefab);
var drop = new Vector3(225, 25, 259);
Check(Physics.Raycast(drop, Vector3.down, out var surface, 20, 1 << 9), "No ground for grenade.");
var grenade = UnityEngine.Object.Instantiate(owner.grenkaPrefab, surface.point + Vector3.up * 2, Quaternion.identity);
grenade.Init(owner);
float timeout = Time.realtimeSinceStartup + 8;
while (grenade && Time.realtimeSinceStartup < timeout) await Task.Yield();
int spawned = objects.Count(o => o.activeSelf);
Check(!grenade && spawned == 11, "Expected one detonation and 11 live blocks, got " + spawned);
foreach (var obj in objects.Where(o => o.activeSelf))
{
    var mesh = obj.GetComponent<MeshFilter>().sharedMesh;
    Check(Grenka.TryRemoveDebris(obj, out byte id) && id != 0 && mesh && mesh.name == "Block_" + id,
        "Impact material did not match the terrain block.");
    Check(!obj.activeSelf && !Grenka.TryRemoveDebris(obj, out _), "Returned the same block twice.");
}
Check(!Grenka.TryRemoveDebris(owner.gameObject, out _), "A foreign object entered the pool.");

// Drive the production contact handler with a real ground collision. The test
// character stays disabled so it cannot join the roster or take over a bot.
var probe = new GameObject("Ground impact check");
int groundHits = 0;
try
{
    var actor = probe.AddComponent<Character>();
    actor.enabled = false;
    actor.onGroundCollision = new UnityEngine.Events.UnityEvent();
    actor.onGroundCollision.AddListener(() => groundHits++);
    var callback = probe.AddComponent<RigidbodyCollisionCallback>();
    var onImpact = (System.Action<Collision>)typeof(Character)
        .GetMethod("BodyPart_Collisioned", flags).CreateDelegate(typeof(System.Action<Collision>), actor);
    string contact = "none";
    callback.onCollision = hit =>
    {
        contact = $"layer {hit.gameObject.layer}, contacts {hit.contactCount}, speed {hit.relativeVelocity.magnitude}";
        onImpact(hit);
    };
    Check(Physics.Raycast(new Vector3(275.5f, 25, 259.5f), Vector3.down, out var floor, 20, 1 << 9),
        "Missing terrain for the contact check.");
    probe.layer = LayerMask.NameToLayer("Character");
    probe.transform.position = floor.point + Vector3.up * 2.2f;
    probe.AddComponent<SphereCollider>().radius = .45f;
    var fall = probe.AddComponent<Rigidbody>();
    fall.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
    fall.linearVelocity = Vector3.down * 12;
    timeout = Time.realtimeSinceStartup + 3;
    while (groundHits == 0 && Time.realtimeSinceStartup < timeout) await Task.Yield();
    Check(groundHits == 1, $"Ground hits {groundHits}, {contact}, floor {floor.point}, body {fall.position}.");
}
finally
{
    probe.SetActive(false);
    UnityEngine.Object.Destroy(probe);
}

var pool = world.GetType().GetProperty("GrenadeDebris", flags).GetValue(world);
var spawn = (System.Action<byte,Vector3,Vector3,float>)pool.GetType().GetMethod("Spawn")
    .CreateDelegate(typeof(System.Action<byte,Vector3,Vector3,float>), pool);
// Projectile.Init offsets the muzzle by the shooter's actual velocity.
// Wait for a stationary actor instead of firing while the squad is falling.
Character shooter = null;
timeout = Time.realtimeSinceStartup + 8;
while (!shooter && Time.realtimeSinceStartup < timeout)
{
    shooter = game.allPlayers.FirstOrDefault(c => c && c.isActiveAndEnabled && !c.IsAnig &&
        c.characterController && c.characterController.enabled && c.characterController.isGrounded &&
        c.characterController.velocity.sqrMagnitude < 4);
    if (!shooter) await Task.Yield();
}
Check(shooter, "No stationary shooter after spawn.");
var order = new GameObject[80];
var basePoint = new Vector3(-200, 100, -200);
for (int i = 0; i < 80; i++)
{
    var point = basePoint + Vector3.right * (3*i);
    spawn(1, point, Vector3.forward, 0);
    order[i] = objects.Single(o => o.activeSelf && Vector3.Distance(o.transform.position, point + Vector3.forward) < .01f);
}
Check(order.Distinct().Count() == 80, "A live slot was reused before the pool was full.");
var oldest = order[0].GetComponent<Rigidbody>();
oldest.linearVelocity = Vector3.right * 40;
oldest.angularVelocity = Vector3.up * 5;
var next = basePoint + Vector3.up * 5;
spawn(2, next, Vector3.right, 8);
Check(Vector3.Distance(oldest.position, next + Vector3.right) < .01f &&
    Vector3.Dot(oldest.transform.forward, Vector3.right) > .999f &&
    oldest.GetComponent<MeshFilter>().sharedMesh.name == "Block_2", "Oldest block did not get the new pose and mesh.");
Check(oldest.linearVelocity.sqrMagnitude < .001f && oldest.angularVelocity.sqrMagnitude < .001f,
    "Old momentum leaked into the new block.");
Physics.SyncTransforms();
var victim = order[17];
var firingPoint = victim.transform.position - Vector3.forward * 2;
Check(Physics.Raycast(firingPoint, Vector3.forward, out var sight, 3) && sight.collider.gameObject == victim,
    $"Expected debris in the line of fire at {victim.transform.position}, got {sight.collider}.");
var shot = Pool.GetShot(firingPoint);
float previousSpeed = shot.speed;
shot.speed = 80;
shot.Init(Vector3.forward, shooter);
timeout = Time.realtimeSinceStartup + 3;
while (victim.activeSelf && shot.gameObject.activeSelf && Time.realtimeSinceStartup < timeout) await Task.Yield();
while (oldest.linearVelocity.x == 0 && Time.realtimeSinceStartup < timeout) await Task.Yield();
await Task.Yield(); // A deferred Destroy would have invalidated the object by now.
shot.speed = previousSpeed;
Check(victim && !victim.activeSelf && objects.Count(o => o.activeSelf) == 79,
    $"Expected one return. Victim {victim} active={victim && victim.activeSelf}, total={objects.Count(o=>o && o.activeSelf)}, shot={shot.transform.position}, origin={firingPoint}, direction={shot.Direction}.");
Check(oldest.linearVelocity.x > 7 && oldest.linearVelocity.x < 9 && oldest.angularVelocity.sqrMagnitude < .001f,
    "The replacement did not receive just the new impulse.");
var secondMesh = oldest.GetComponent<MeshFilter>().sharedMesh;
spawn(2, next, Vector3.back, 0);
Check(victim.activeSelf && victim.GetComponent<MeshFilter>().sharedMesh == secondMesh,
    "The free slot or the shared mesh was not reused.");
spawn(3, next, Vector3.up, 0);
Check(order[1].GetComponent<MeshFilter>().sharedMesh.name == "Block_3", "FIFO changed after the projectile hit.");
Check(Grenka.TryRemoveDebris(order[1], out byte blockId) && blockId == 3, "Block ID not updated.");
Check(original.childCount == 80 && objects.All(o => o), "Pool grew or lost objects.");
return new { capacity = objects.Length, spawned, groundHits, oldestReused = true, shotReturned = true, freeReused = true, blockId };
