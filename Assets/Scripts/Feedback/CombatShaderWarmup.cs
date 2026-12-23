using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

// Submit the actual material variants through the game's URP camera, including
// its fog, light and shadow keywords. No emitter is instantiated or played.
internal sealed class CombatShaderWarmup : MonoBehaviour
{
    static readonly ProfilerMarker Submit = new("CombatFX.Warmup.Submit");
    readonly List<Material> materials = new(8);
    Mesh triangle;
    MeshRenderer target;
    Camera view;
    int next;
    bool rendered;

    internal static void Begin(Camera camera, ParticleSystem explosion, ParticleSystem impact, ParticleSystem dissolve)
    {
        if (!camera || !GameManager.Single || GameManager.Single.mapGenerated) return;
        var go = new GameObject("Combat shader warmup");
        go.transform.SetParent(camera.transform, false);
        var warmup = go.AddComponent<CombatShaderWarmup>();
        warmup.view = camera;
        var sources = new List<ParticleSystemRenderer>(8);
        warmup.Collect(explosion, sources);
        warmup.Collect(impact, sources);
        warmup.Collect(dissolve, sources);
        if (warmup.materials.Count == 0)
        {
            Destroy(go);
            return;
        }

        // A non-empty culling volume keeps the draw in the camera's renderer
        // list. Three identical positions cover zero pixels, including depth.
        go.transform.localPosition = Vector3.forward * (camera.nearClipPlane + .5f);
        var mesh = warmup.triangle = new Mesh { name = "Combat shader warmup" };
        mesh.vertices = new Vector3[3];
        mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back };
        var tangent = new Vector4(1, 0, 0, 1);
        mesh.tangents = new[] { tangent, tangent, tangent };
        mesh.colors32 = new Color32[3];
        mesh.SetUVs(0, new Vector4[3]);
        mesh.SetUVs(1, new Vector4[3]);
        mesh.triangles = new[] { 0, 1, 2 };
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * .2f);
        mesh.UploadMeshData(true);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = warmup.target = go.AddComponent<MeshRenderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.allowOcclusionWhenDynamic = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        renderer.enabled = false;
        RenderPipelineManager.endCameraRendering += warmup.EndCamera;
    }

    void Collect(ParticleSystem prefab, List<ParticleSystemRenderer> sources)
    {
        if (!prefab) return;
        prefab.GetComponentsInChildren(true, sources);
        foreach (var source in sources)
        {
            if (!source.enabled || source.renderMode == ParticleSystemRenderMode.None) continue;
            var material = source.sharedMaterial;
            if (material && !materials.Contains(material)) materials.Add(material);
        }
    }

    void LateUpdate()
    {
        if (!GameManager.Single || GameManager.Single.mapGenerated || next == materials.Count && rendered)
        {
            target.enabled = false;
            Destroy(gameObject);
            return;
        }
        if (next != 0 && !rendered) return;
        using var sample = Submit.Auto();
        rendered = false;
        target.sharedMaterial = materials[next++];
        target.enabled = true;
    }

    void EndCamera(ScriptableRenderContext context, Camera camera)
    {
        if (camera == view && target.enabled) rendered = true;
    }

    void OnDestroy()
    {
        RenderPipelineManager.endCameraRendering -= EndCamera;
        if (triangle) Destroy(triangle);
    }
}
