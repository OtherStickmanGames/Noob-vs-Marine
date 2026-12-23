// Pipeline script eval in a fresh Game scene, before joining a team.
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

var game=GameManager.Single;
void Check(bool ok, string message)
{
    if (!ok) throw new System.InvalidOperationException(message);
}
Check(Application.isPlaying && game && !game.player,"Expected a fresh match.");
float started=Time.realtimeSinceStartup;
async Task Tick()
{
    int frame=Time.frameCount;
    do {
        await Task.Yield();
        Check(Application.isPlaying && game && Time.realtimeSinceStartup-started<45,"Interrupted.");
    } while (frame==Time.frameCount);
}
while (!game.mapGenerated || !game.MainCamera || game.allPlayers.Count==0) await Tick();
await Tick();
Check(!game.MainCamera.transform.Find("Combat shader warmup"),"Warmup still present in gameplay.");
var pool=UnityEngine.Object.FindFirstObjectByType<Pool>();
const BindingFlags instance=BindingFlags.NonPublic|BindingFlags.Instance;
ParticleSystem Prefab(string name)=>(ParticleSystem)typeof(Pool).GetField(name,instance).GetValue(pool);
var boom=Prefab("explosionPrefab");
var stone=Prefab("hitStoneEffectPrefab");
var dissolve=(ParticleSystem)typeof(GameManager).GetProperty("DissolvePrefab",instance).GetValue(game);
var expected=new HashSet<Material>(new[]{boom,stone,dissolve}.SelectMany(p=>p.GetComponentsInChildren<ParticleSystemRenderer>(true))
    .Where(r=>r.enabled && r.renderMode!=ParticleSystemRenderMode.None).Select(r=>r.sharedMaterial));
var type=typeof(Pool).Assembly.GetType("CombatShaderWarmup");
var begin=type.GetMethod("Begin",BindingFlags.Static|BindingFlags.NonPublic);
var probe=new GameObject("Warmup test camera");
var camera=probe.AddComponent<Camera>();
camera.enabled=false;
camera.cullingMask=1<<31;
camera.clearFlags=CameraClearFlags.SolidColor;
camera.backgroundColor=new Color(.21f,.39f,.61f,1);
var rt=RenderTexture.GetTemporary(64,64,24);
var tex=new Texture2D(64,64,TextureFormat.RGBA32,false);
var old=RenderTexture.active;
camera.targetTexture=rt;
camera.enabled=true;
Color32[] Pixels()
{
    RenderTexture.active=rt;
    tex.ReadPixels(new Rect(0,0,64,64),0,0);
    RenderTexture.active=old;
    return tex.GetPixels32();
}
var seen=new List<Material>();
int visible=0;
MeshRenderer target=null;
Mesh mesh=null;
void Observe(ScriptableRenderContext context, Camera view)
{
    if(view!=camera || !target || !target.enabled)return;
    seen.Add(target.sharedMaterial);
    if(target.isVisible) visible++;
}
try
{
    for(int i=0;i<3;i++)await Tick();
    var reference=Pixels();
    Check(reference[0].b>0,"No test image");
    // Replay the loading path against an isolated target without reloading the level.
    game.mapGenerated=false;
    begin.Invoke(null,new object[]{camera,boom,stone,dissolve});
    var helper=camera.transform.Find("Combat shader warmup");
    Check(helper && helper.GetComponentsInChildren<ParticleSystem>().Length==0,"Unexpected live particles");
    helper.gameObject.layer=31;
    target=helper.GetComponent<MeshRenderer>();
    mesh=helper.GetComponent<MeshFilter>().sharedMesh;
    RenderPipelineManager.endCameraRendering+=Observe;
    for(int i=0;i<24 && helper;i++)
    {
        await Tick();
        Check(Pixels().SequenceEqual(reference),"Warmup changed the camera image.");
    }
    await Tick();
    Check(!helper && !mesh,"Temporary resources survived.");
    Check(seen.Count==expected.Count && expected.SetEquals(seen),"Material list mismatch: "+string.Join(",",seen.Select(m=>m.name)));
    Check(visible==expected.Count,"Culled warmup draws: "+visible+"/"+expected.Count);
    return new{visible,materials=seen.Select(m=>m.name).ToArray(),compiled=seen.Count(m=>ShaderUtil.IsPassCompiled(m,0)),unchanged=true};
}
finally
{
    RenderPipelineManager.endCameraRendering-=Observe;
    game.mapGenerated=true;
    camera.enabled=false;
    camera.targetTexture=null;
    RenderTexture.active=old;
    RenderTexture.ReleaseTemporary(rt);
    UnityEngine.Object.Destroy(tex);
    UnityEngine.Object.Destroy(probe);
}
