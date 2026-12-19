using UnityEngine;
using UnityEngine.Rendering;

namespace Legacy.Voxel
{
    static class ValleySnow
    {
        // One static batch. Vertex positions are repeatable random seeds, not
        // positions in the scene. The shader does all motion and billboarding.
        public static void Create(Transform parent, out Mesh mesh, out Material material)
        {
            mesh = null;
            material = null;
            var shader = Resources.Load<Shader>("ValleySnow");
            if (!shader || !shader.isSupported) return;

            const int count = 3400;
            var random = new Unity.Mathematics.Random(0x1CEBA11u);
            var seeds = new Vector3[count * 4];
            var corners = new Vector2[count * 4];
            var indices = new int[count * 6];
            for (int i = 0; i < count; i++)
            {
                int v = i * 4;
                var seed = (Vector3)random.NextFloat3();
                for (int j = 0; j < 4; j++) seeds[v + j] = seed;
                corners[v] = new Vector2(-1, -1);
                corners[v + 1] = new Vector2(-1, 1);
                corners[v + 2] = new Vector2(1, 1);
                corners[v + 3] = new Vector2(1, -1);
                int t = i * 6;
                indices[t] = v;
                indices[t + 1] = indices[t + 4] = v + 1;
                indices[t + 2] = indices[t + 3] = v + 3;
                indices[t + 5] = v + 2;
            }

            mesh = new Mesh
            {
                name = "Valley Snow",
                vertices = seeds, uv = corners, triangles = indices,
                bounds = new Bounds(new Vector3(256, 60, 256), new Vector3(640, 256, 640))
            };
            mesh.UploadMeshData(true);
            material = new Material(shader) { name = "Valley Snow" };
            var snow = new GameObject("Valley Snow");
            snow.transform.SetParent(parent, false);
            snow.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = snow.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.allowOcclusionWhenDynamic = false;
        }
    }
}
