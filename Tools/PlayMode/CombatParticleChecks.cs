// Unity Pipeline script eval in a fresh Game scene before joining a team.
// Exercise the actual runtime emitters. No prefab, terrain or quality setting changes.
using UnityEngine;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

void Check(bool ok, string why)
{
    if (!ok) throw new System.InvalidOperationException(why);
}
var game = GameManager.Single;
Check(Application.isPlaying && game && !game.player, "Run before joining a team.");
float began = Time.realtimeSinceStartup;
async Task Tick()
{
    await Task.Yield();
    Check(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup-began < 60, "Scene interrupted.");
}
while (!game.mapGenerated || !game.MainCamera || game.allPlayers.Count < 2) await Tick();

const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
var fx = typeof(Pool).GetProperty("Contacts", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
var type = fx.GetType();
var impact = (System.Action<Vector3,Vector3,int,List<DestructedBlockData>>)type.GetMethod("GroundImpact")
    .CreateDelegate(typeof(System.Action<Vector3,Vector3,int,List<DestructedBlockData>>),fx);
var vanish = (System.Action<ParticleSystem,Vector3,Rigidbody[]>)type.GetMethod("Dissolve")
    .CreateDelegate(typeof(System.Action<ParticleSystem,Vector3,Rigidbody[]>),fx);
ParticleSystem SystemFor(string key) => (ParticleSystem)type.GetField(key,instance).GetValue(fx);
var dust = SystemFor("dust");
var chips = SystemFor("chips");
var pool = UnityEngine.Object.FindFirstObjectByType<Pool>();
var original = (ParticleSystem)typeof(Pool).GetField("hitStoneEffectPrefab",instance).GetValue(pool);
var grenade = (ParticleSystem)typeof(Pool).GetField("explosionPrefab",instance).GetValue(pool);
var stone = original.GetComponentsInChildren<ParticleSystem>(true);
foreach(var system in new[]{dust,chips})
{
    var template = stone.Single(p=>p.name==system.name);
    Check(system.main.simulationSpace==ParticleSystemSimulationSpace.World &&
        system.GetComponent<ParticleSystemRenderer>().sharedMaterial==template.GetComponent<ParticleSystemRenderer>().sharedMaterial &&
        system.shape.angle==template.shape.angle && !system.emission.enabled,"Changed original cone or material.");
}
var camera = game.MainCamera;
var blocks = new List<DestructedBlockData>();
var buffer = new ParticleSystem.Particle[1500];
// Sum of squared diameters weighted by material opacity approximates coverage.
// Keep the near cloud dense without prescribing a particular particle count.
float Coverage(int count) => buffer.Take(count).Sum(p => p.startSize * p.startSize);
Vector3 At(float distance) => camera.ViewportToWorldPoint(new Vector3(.5f,.5f,distance));
void Clear()
{
    dust.Clear(false);
    chips.Clear(false);
}
int Hit(float distance)
{
    var pt = At(distance);
    blocks.Clear();
    for(int i=0;i<30;i++)blocks.Add(new DestructedBlockData{pos=pt+Vector3.right*(i-15)*.12f});
    impact(pt,Vector3.up,2,blocks);
    return dust.particleCount + chips.particleCount;
}

Clear();
int near=Hit(9);
Check(near>0 && dust.particleCount>0 && chips.particleCount>0,"Dust and chips must both emit.");
int loaded = dust.GetParticles(buffer);
var properties = new MaterialPropertyBlock();
dust.GetComponent<ParticleSystemRenderer>().GetPropertyBlock(properties);
float opacity = properties.HasColor("_BaseColor") ? properties.GetColor("_BaseColor").a : 1f;
float dustArea = Coverage(loaded) * opacity;
var initial = buffer[0].position;
Check((initial-At(9)).magnitude<6 && buffer[0].velocity.y>0,"Dust missed the crater or flew downwards: "+initial+" "+buffer[0].velocity);
Check(buffer.Take(loaded).Any(p=>Vector3.Distance(p.position,initial)>.35f),"All dust emitted from one spot.");
int stones = chips.GetParticles(buffer);
float chipArea = Coverage(stones);
Check(dustArea > 300 && chipArea > 24, $"Near impact lost coverage: {dustArea}/{chipArea}");
Check(buffer.Take(stones).Any(p=>Vector3.Distance(p.position,At(9))<.3f && p.velocity.y>0),
    "No upward chips at the actual point of contact.");
Hit(12);
dust.GetParticles(buffer);
Check(Vector3.Distance(buffer[0].position,initial)<.001f,"Second impact moved previous particles.");
for(int i=0;i<50;i++)Hit(9);
int crowded=dust.particleCount + chips.particleCount;
Check(crowded>=near && crowded<=600,"Exceeded global impact allowance.");
await Tick();
Clear();
int medium=Hit(27);
await Tick();
Clear();
int far=Hit(55);
await Tick();
Clear();
int hidden=Hit(-20)+Hit(90);
Check(near>medium && medium>=far && far>0 && hidden==0,$"LOD error {near}/{medium}/{far}/{hidden}");

var source=(ParticleSystem)typeof(Character).GetField("simpleDisolveEffectPrefab",instance)
    .GetValue(game.allPlayers.First(c=>c));
var center=At(9);
var right=camera.transform.right;
var parts=new Rigidbody[2];
for (int i=0;i<parts.Length;i++)
{
    var bone=new GameObject("Dissolve test point");
    bone.transform.position=center+right*(i==0?-2:2);
    parts[i]=bone.AddComponent<Rigidbody>();
    parts[i].isKinematic=true;
}
vanish(source,center,parts);
var shared=SystemFor("dissolve");
foreach(var body in parts)UnityEngine.Object.Destroy(body.gameObject);
float first=Time.time;
while(Time.time-first<.5f)await Tick();
int count=shared.GetParticles(buffer);
Check(count>0 && buffer.Take(count).Any(p=>Vector3.Dot(p.position-center,right)<-1f) &&
    buffer.Take(count).Any(p=>Vector3.Dot(p.position-center,right)>1f),"Dissolve lost body shape, count="+count);
vanish(source,center,null);
Check(shared==SystemFor("dissolve") && shared.main.stopAction==ParticleSystemStopAction.None,"New emitter allocated per weapon.");
Check(shared.GetComponent<ParticleSystemRenderer>().sharedMaterial==source.GetComponent<ParticleSystemRenderer>().sharedMaterial,
    "Dissolve material changed.");
var blast=Pool.GetExplossion(At(11));
var actual=blast.GetComponentsInChildren<ParticleSystem>(true);
var expected=grenade.GetComponentsInChildren<ParticleSystem>(true);
Check(actual.Length==expected.Length,"Missing grenade subsystems.");
for(int i=0;i<actual.Length;i++)
{
    var a=actual[i];var b=expected[i];
    Check(a.main.maxParticles==b.main.maxParticles && a.emission.enabled==b.emission.enabled &&
        a.main.simulationSpace==b.main.simulationSpace && a.noise.enabled==b.noise.enabled &&
        a.collision.enabled==b.collision.enabled && a.main.stopAction==b.main.stopAction,"Grenade configuration changed.");
}
blast.Play();
await Tick();
Check(blast.isPlaying,"Grenade effect did not start.");
return new {near,medium,far,hidden,crowded,dustArea,chipArea,bodyParticles=count,grenadeSystems=actual.Length};
