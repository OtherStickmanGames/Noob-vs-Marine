// Unity Pipeline script eval in a fresh Game scene. Use map 1 (Cold) or 6 (Moonlit Valley).
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Unity.Collections;
using Unity.Mathematics;
using Legacy.Voxel;
using LeTai.Asset.TranslucentImage;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

void Check(bool ok, string why)
{
    if (!ok) throw new System.InvalidOperationException(why);
}
var world = WorldGeneratorInit.Inst;
var game = GameManager.Single;
int map = WorldGeneratorInit.MapIdx;
Check(Application.isPlaying && world && game && !game.player && (map==1 || map==6), "Use a fresh Cold or Moonlit Valley match.");
float start = Time.realtimeSinceStartup;
async Task Frames(int n)
{
    for (int i=0;i<n;i++)
    {
        await Task.Yield();
        Check(Application.isPlaying && game && !game.GameComplete && Time.realtimeSinceStartup-start<50, "Interrupted.");
    }
}
while (!game.mapGenerated || !game.MainCamera) await Frames(1);
await Frames(3);

var camera = game.MainCamera;
var settings = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
var distances = world.DrawDistanceController;
float fog = 0, maxShadow = 0;
int culled = 0;
try
{
    distances.ForceSetDistancesForTest(230,130,95,camera.transform.position);
    Check(settings.shadowDistance==130,"Medium shadows changed");
    distances.ForceSetDistancesForTest(float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity,camera.transform.position);
    fog = RenderSettings.fogEndDistance;
    maxShadow = settings.shadowDistance;
    Check(maxShadow==fog && fog==(map==1?460:178) && settings.shadowCascadeCount==3,"Fog limit "+fog+" / "+maxShadow);
    if (map==1)
    {
        var volume=GameObject.Find("ConfrontationAtmosphereVolume");
        var groups=volume.GetComponentsInChildren<ParticleSystemRenderer>();
        Check(groups.Length==11 && groups.All(r=>r.sharedMaterial.shader.isSupported),"Atmosphere shader or group missing");
        var probe=new GameObject("Culling test");
        var view=probe.AddComponent<Camera>();
        view.enabled=false;
        try
        {
            view.transform.position=new Vector3(1200,60,1200);
            distances.UpdateVisibility(0,view);
            culled=groups.Count(r=>!r.enabled);
            Check(culled==groups.Length,"Invisible groups were submitted");
            foreach(var group in groups)
            {
                view.transform.position=group.transform.position;
                distances.UpdateVisibility(0,view);
                Check(group.enabled && group.GetComponent<ParticleSystem>().isPlaying,"Lost "+group.name);
            }
        }
        finally { UnityEngine.Object.Destroy(probe); }
    }
}
finally { distances.ApplyCurrentProfileImmediate(camera); }

var hud=UnityEngine.Object.FindFirstObjectByType<ShotHud>(FindObjectsInactive.Include);
var arm=hud.GetComponentInChildren<TranslucentImage>(true);
var source=arm.source;
var full=source.BlurConfig;
var menu=GameObject.Find("UI/Choose Team");
Check(menu && !hud.gameObject.activeSelf,"Expected team menu.");
int width=source.BlurredScreen.width, height=source.BlurredScreen.height, cropped=0;
var settingsUI=UnityEngine.Object.FindFirstObjectByType<GameSettingsMenu>();
var openButton=settingsUI.transform.Find("OpenSettings").gameObject;
bool shown=openButton.activeSelf;
// Compare the two blur passes against identical high-contrast input. Use a
// separate source texture to exclude camera and animation changes between frames.
var input=RenderTexture.GetTemporary(width,height,0);
var pattern=new Texture2D(96,54,TextureFormat.RGB24,false);
var algorithm=new ScalableBlur();
int delta=0;
Color32[] Sample()
{
    var old=RenderTexture.active;
    var tile=new Texture2D(112,112,TextureFormat.RGB24,false);
    try
    {
        algorithm.Init(source.BlurConfig,false);
        using var cmd=new CommandBuffer();
        var data=new BlurExecutor.BlurExecutionData(input,source,algorithm);
        BlurExecutor.ExecuteBlurWithTempTextures(cmd,ref data);
        Graphics.ExecuteCommandBuffer(cmd);
        RenderTexture.active=source.BlurredScreen;
        var pos=(Vector2)hud.transform.position-source.BlurRegion.position*new Vector2(width,height);
        tile.ReadPixels(new Rect(Mathf.Round(pos.x)-56,Mathf.Round(pos.y)-56,112,112),0,0);
        return tile.GetPixels32();
    }
    finally { RenderTexture.active=old; UnityEngine.Object.Destroy(tile); }
}
try
{
    for(int y=0;y<54;y++) for(int x=0;x<96;x++)
        pattern.SetPixel(x,y,(x+2*y)%5<2?Color.black:Color.white);
    pattern.Apply();
    Graphics.Blit(pattern,input);
    menu.SetActive(false);
    hud.gameObject.SetActive(true);
    // The editor is in the background. Simulate the hidden settings button
    // of locked-cursor gameplay without changing the user's mouse capture.
    settingsUI.enabled=false;
    openButton.SetActive(false);
    await Frames(4);
    hud.Kick();
    await Frames(2);
    var rt=source.BlurredScreen;
    cropped=rt.width;
    var rect=source.BlurRegion;
    var controller=typeof(ShotHud).GetField("blur",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(hud);
    var live=string.Join(",",arm.canvas.rootCanvas.GetComponentsInChildren<TranslucentImage>().Where(a=>a.isActiveAndEnabled && a.source==source).Select(a=>a.transform.parent.name+"/"+a.name));
    Check(rt.IsCreated() && cropped<width && rt.height<height && source.BlurConfig!=full,
        $"No blur crop: {rect} {width}x{height} -> {cropped}x{rt.height}, {controller}, {full}, {source.Downsample}, {hud.isActiveAndEnabled}, {live}");
    var corners=new Vector3[4];
    foreach(var a in hud.GetComponentsInChildren<TranslucentImage>())
    {
        a.rectTransform.GetWorldCorners(corners);
        Check(corners.All(v=>rect.Contains(new Vector2(v.x/width,v.y/height))),"Clipped arm "+a.name);
        Check(a.materialForRendering.GetTexture("_BlurTex")==rt,"Stale blur texture");
    }
    await Frames(3);
    Check(source.BlurredScreen==rt,"Reallocated during kick");
    var sampled=Sample();
    openButton.SetActive(true);
    await Frames(2);
    Check(source.BlurConfig==full,"Settings button still cropped");
    var baseline=Sample();
    Check(baseline.Max(c=>c.r)-baseline.Min(c=>c.r)>10,"Empty reference blur");
    for(int i=0;i<sampled.Length;i++)
        delta=Mathf.Max(delta,Mathf.Abs(sampled[i].r-baseline[i].r));
    Check(delta<10,"Blur mismatch, max difference "+delta);
    openButton.SetActive(false);
    await Frames(2);
    Check(source.BlurConfig!=full,"Crop failed to return");
    menu.SetActive(true);
    await Frames(3);
    Check(source.BlurConfig==full && source.BlurredScreen.width==width,"Menu still cropped");
}
finally
{
    hud.gameObject.SetActive(false);
    menu.SetActive(true);
    openButton.SetActive(shown);
    settingsUI.enabled=true;
    RenderTexture.ReleaseTemporary(input);
    UnityEngine.Object.Destroy(pattern);
    var mat=(Material)typeof(ScalableBlur).GetField("material",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(algorithm);
    if (mat) UnityEngine.Object.Destroy(mat);
}

const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
var pool=world.GetType().GetProperty("GrenadeDebris",flags).GetValue(world);
var spawn=(System.Action<byte,Vector3,Vector3,float>)pool.GetType().GetMethod("Spawn")
    .CreateDelegate(typeof(System.Action<byte,Vector3,Vector3,float>),pool);
var root=world.transform.Find("Grenade Debris");
var far=camera.transform.position+Vector3.up*650;
spawn(3,far,Vector3.forward,0);
var block=root.Cast<Transform>().First(t=>t.gameObject.activeSelf && t.position.y>=far.y-1);
var renderer=block.GetComponent<MeshRenderer>();
var system=world.StructuralIntegrity;
VoxelFragment Fragment(int widthBlocks)
{
    var frag=(VoxelFragment)system.GetType().GetMethod("AcquireFragment",flags).Invoke(system,new object[]{null});
    using var grid=new NativeArray<byte>(Enumerable.Repeat((byte)3,widthBlocks).ToArray(),Allocator.Temp);
    frag.SetGridFromBuffer(new int3(widthBlocks,1,1),Vector3.zero,widthBlocks,widthBlocks,grid,widthBlocks);
    frag.ApplyPose(far,Quaternion.identity);
    frag.gameObject.SetActive(true);
    return frag;
}
var small=Fragment(2);
var large=Fragment(5);
try
{
    await Frames(8);
    Check(renderer.shadowCastingMode==ShadowCastingMode.Off && renderer.enabled,"Distant block shadow");
    Check(small.meshRenderer.shadowCastingMode==ShadowCastingMode.Off && large.meshRenderer.shadowCastingMode==ShadowCastingMode.On,"Fragment sizes");
    var close=camera.transform.position+Vector3.up*20;
    block.GetComponent<Rigidbody>().position=close;
    small.ApplyPose(close,Quaternion.identity);
    await Frames(8);
    Check(renderer.shadowCastingMode==ShadowCastingMode.On && small.meshRenderer.shadowCastingMode==ShadowCastingMode.On,"Shadow failed to return");
}
finally
{
    system.ReleaseFragment(small);
    system.ReleaseFragment(large);
    Grenka.TryRemoveDebris(block.gameObject,out _);
}
return new {map, fog,maxShadow,culled,width,height,cropped,delta,shadows="near, far, large OK"};
