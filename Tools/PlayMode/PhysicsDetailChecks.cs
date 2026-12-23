// Unity Pipeline script eval in a fresh Confrontation game before choosing a team.
using UnityEngine;
using Legacy.Voxel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;
var w=WorldGeneratorInit.Inst;
var game=GameManager.Single;
const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
void Check(bool value,string message){ if(!value) throw new System.InvalidOperationException(message); }
Check(Application.isPlaying && w && game && !game.player,"Use a fresh match.");
float start=Time.realtimeSinceStartup;
async Task Tick()
{
    await Task.Yield();
    Check(Application.isPlaying && game && Time.realtimeSinceStartup-start<45,"Interrupted.");
}
while(!game.mapGenerated || game.allPlayers.Count<5 || !game.MainCamera) await Tick();
var actors=game.allPlayers.Where(a=>a && !a.IsAnig && !a.IsStun && !Legacy.Vehicles.VehicleSeat.For(a)).Take(4).ToArray();
var eye=game.MainCamera.transform.position;
var lod=typeof(Character).GetField("reduced",flags);
var detail=typeof(WorldGeneratorInit).GetProperty("Detail",flags).GetValue(w);
int Count(Character a)=>a.GetComponentsInChildren<Rigidbody>().Count(b=>!b.isKinematic && b.detectCollisions);
var distances=new[]{12,34,64,132};
var pivot=new Vector3[4];
for(int i=0;i<4;i++)
{
    var a=actors[i];
    Check((bool)typeof(Character).GetField("allowReduced",flags).GetValue(a),"Unsupported rig "+a.name);
    a.characterController.enabled=false;
    a.transform.position=eye+Vector3.up*distances[i];
    Physics.SyncTransforms();
    a.EnableDisableRagdoll(true);
    pivot[i]=a.bodyparts[0].position;
    Check(Count(a)==11,"Launch did not start at full detail");
}
var stop=Time.time+.48f;
int steps=0; double cost=0;
while(Time.time<stop){await Tick();steps+=FrameBudget.PhysicsSteps;cost+=FrameBudget.PhysicsMs;}
var counts=actors.Select(Count).ToArray();
var status=string.Join(",",counts);
Check(counts.SequenceEqual(new[]{11,5,3,1}),"Bodies "+status+" distance "+string.Join(",",actors.Select(a=>(a.bodyparts[0].position-game.MainCamera.transform.position).magnitude)));
Check(steps>0 && cost>0,"Missing physics clock");
for(int i=0;i<actors.Length;i++)
{
    var a=actors[i];
    var p=a.bodyparts[0].position;
    Check(Vector3.Distance(p,pivot[i])<6 && p.y<pivot[i].y,"Pose jumped or pinned "+i+" "+pivot[i]+" -> "+p);
    var bodies=a.GetComponentsInChildren<Rigidbody>().Where(b=>!b.isKinematic).ToArray();
    Check(Mathf.Abs(bodies.Sum(b=>b.mass)-a.bodyparts.Sum(b=>b.mass))<.01f,"Mass changed");
    Check(bodies.All(b=>b.linearVelocity.magnitude<20),"Unstable rig");
    var shapes=Physics.OverlapSphere(p,2,1<<8).Count(c=>c.attachedRigidbody && c.GetComponentInParent<Character>()==a);
    Check(shapes==11,"Hit shapes lost: "+shapes+" for "+counts[i]);
}
var results=new List<Character>();
var point=actors[1].bodyparts[0].position;
PhysicsExplosioner.Boom(point,1.1f,0,results);
Check(results.Count==1 && results[0]==actors[1],"Blast leaked vertically or missed overlapping rig: "+results.Count);
Check(Count(actors[1])==11 && Vector3.Distance(actors[1].bodyparts[0].position,point)<.35f,"Blast did not restore full physics");
actors[2].WakeUp();
Check(!actors[2].IsStun && actors[2].characterController.enabled && Count(actors[2])==0 && actors[2].bodyparts.All(b=>b.detectCollisions),"Wake-up failed");
var observe=detail.GetType().GetMethod("Observe",flags);
var pressure=detail.GetType().GetProperty("Pressure");
void Feed(float frame,float ms,int n) { for(int i=0;i<n;i++)observe.Invoke(detail,new object[]{frame,ms,1}); }
Feed(.016f,.2f,600);
Feed(.035f,.1f,80);
Check((int)pressure.GetValue(detail)==0,"Graphics-only slowdown reduced detail");
Feed(.035f,3,80);
Check((int)pressure.GetValue(detail)==3,"Overload ignored");
// Force the scheduled (>32 inputs) path and check the full solver budget.
var pool=typeof(WorldGeneratorInit).GetProperty("GrenadeDebris",flags).GetValue(w);
var spawn=(System.Action<byte,Vector3,Vector3,float>)pool.GetType().GetMethod("Spawn")
    .CreateDelegate(typeof(System.Action<byte,Vector3,Vector3,float>),pool);
for(int i=0;i<40;i++) spawn(3,eye+Vector3.up*300+Vector3.right*i*2,Vector3.forward,0);
var blocks=w.transform.Find("Grenade Debris").GetComponentsInChildren<Rigidbody>();
stop=Time.time+.18f;
while(Time.time<stop) await Tick();
int cheap=blocks.Count(b=>b.solverIterations==2);
Check(cheap==20 && blocks.All(b=>!b.isKinematic && b.detectCollisions),"Wrong overload budget "+cheap);
Feed(.016f,.2f,600);
Check((int)pressure.GetValue(detail)==0,"Recovery failed");
stop=Time.time+.18f;
while(Time.time<stop) await Tick();
Check(blocks.All(b=>b.solverIterations==Physics.defaultSolverIterations),"Debris detail failed to recover");
return new {status,steps, shapes=11, restored=true, pressure="0-3-0", cheap};
