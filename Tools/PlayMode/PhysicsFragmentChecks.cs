// Pipeline script eval on Confrontation (3), prior to choosing a team.
using UnityEngine;
using Unity.Mathematics;
using Unity.Collections;
using Unity.Jobs;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Legacy.Voxel;
using Legacy.Vehicles;
var game = GameManager.Single;
var world = WorldGeneratorInit.Inst;
void Check(bool condition,string message)
{
    if(!condition) throw new System.InvalidOperationException(message);
}
Check(Application.isPlaying && game && !game.player && world && WorldGeneratorInit.MapIdx==3,"Expected fresh Confrontation scene.");
float start=Time.realtimeSinceStartup;
async Task Frames(int n)
{
    for(int i=0;i<n;i++)
    {
        await Task.Yield();
        Check(Application.isPlaying && game && Time.realtimeSinceStartup-start<50,"Interrupted.");
    }
}
while(!game.mapGenerated || !SkatFleet.At(0)) await Frames(1);
const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
var rand=new System.Random(411);
int tested=0;
for(int n=0;n<48;n++)
{
    var d=new int3(rand.Next(1,6),rand.Next(1,5),rand.Next(1,6));
    byte[] original=new byte[d.x*d.y*d.z];
    for(int i=0;i<original.Length;i++) original[i]=(byte)rand.Next(2);
    using var bytes=new NativeArray<byte>(original,Allocator.TempJob);
    using var boxes=new NativeList<FragmentBoxDesc>(128,Allocator.TempJob);
    new BuildFragmentCollidersJob {dims=d,blocks=bytes,outBoxes=boxes,maxColliders=128}.Schedule().Complete();
    var copy=new byte[original.Length];
    for(int b=0;b<boxes.Length;b++)
    {
        var box=boxes[b];
        Check(math.all(box.min>=0)&&math.all(box.size>0)&&math.all(box.min+box.size<=d),"Collider outside grid");
        for(int x=0;x<box.size.x;x++) for(int y=0;y<box.size.y;y++) for(int z=0;z<box.size.z;z++)
        {
            var p=box.min+new int3(x,y,z);
            copy[(p.x*d.z+p.z)*d.y+p.y]++;
        }
    }
    Check(copy.SequenceEqual(original),"Wrong cell coverage on "+d);
    tested++;
}

var craft=SkatFleet.At(0);
var actor=game.allPlayers.First(c=>c && !c.IsAnig && !c.IsStun && !VehicleSeat.For(c));
actor.characterController.enabled=false;
actor.transform.position=craft.transform.position+Vector3.up*12;
Physics.SyncTransforms();
actor.EnableDisableRagdoll(true);
float until=Time.time+.34f;
while(Time.time<until) await Frames(1);
Check(actor.bodyparts.All(b=>!b.isKinematic),"Rig reduced by vehicle");

var pool=typeof(WorldGeneratorInit).GetProperty("GrenadeDebris",flags).GetValue(world);
var spawn=(System.Action<byte,Vector3,Vector3,float>)pool.GetType().GetMethod("Spawn")
    .CreateDelegate(typeof(System.Action<byte,Vector3,Vector3,float>),pool);
var org=new Vector3(225.5f,25,259.5f);
Check(Physics.Raycast(org,Vector3.down,out var floor,20,1<<9),"No support.");
var at=floor.point+Vector3.up*.51f;
spawn(3,at-Vector3.forward,Vector3.forward,0);
var block=world.transform.Find("Grenade Debris").Cast<Transform>().First(t=>t.gameObject.activeSelf && (t.position-at).sqrMagnitude<.01f);
var rb=block.GetComponent<Rigidbody>();
await Frames(5);
rb.Sleep();
float top=rb.position.y;
world.DestroySphere(floor.point-Vector3.up*.5f,2,null,true);
await Frames(12);
Check(!rb.IsSleeping() && rb.position.y<top-.02f,"Sleeping block remained floating");
var si=world.StructuralIntegrity;
var f=(VoxelFragment)si.GetType().GetMethod("AcquireFragment",flags).Invoke(si,new object[]{null});
try
{
    using var grid=new NativeArray<byte>(new byte[]{3,3},Allocator.Temp);
    f.SetGridFromBuffer(new int3(2,1,1),Vector3.zero,2,2,grid,2);
    f.ApplyPose(org+Vector3.up*10,Quaternion.identity);
    f.gameObject.SetActive(true);
    f.body.isKinematic=false;
    f.body.Sleep();
    f.ApplyProjectileImpulse(f.transform.position,Vector3.right,80,5,false);
    Check(!f.body.IsSleeping(),"Shot did not wake fragment");
    f.body.Sleep();
    f.ApplyExplosionImpulse(f.transform.position+Vector3.up*2,4);
    Check(!f.body.IsSleeping(),"Explosion did not wake fragment");
}
finally {si.ReleaseFragment(f);}
var fx=ShotFeedback.Instance;
var fragments=fx.GetType().GetField("fragments",flags).GetValue(fx);
var settings=Resources.Load<BlockImpactSettings>("BlockImpactSettings");
fragments.GetType().GetMethod("EmitRubble").Invoke(fragments,new object[]{org,Vector3.up,(byte)3,settings.stone,96,1f,false});
await Frames(6);
Check(Physics.GetIgnoreLayerCollision(10,10),"Debris self collision enabled");
return new {tested, supportRemoved=true, vehicleGuard=true, shotWake=true, blastWake=true, ui=Physics.GetIgnoreLayerCollision(5,10),rubble=96};
