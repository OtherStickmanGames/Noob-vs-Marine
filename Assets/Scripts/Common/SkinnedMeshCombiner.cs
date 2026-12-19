using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Combines active SkinnedMeshRenderers and bone-attached rigid MeshRenderers on a
/// character prefab into a single SkinnedMeshRenderer baked once into a runtime template.
/// </summary>
public static class SkinnedMeshCombiner
{
    private const float BoundsPadding = 0.8f;

    private struct RigidSource
    {
        public MeshRenderer renderer;
        public MeshFilter filter;
        public Transform bone;
    }

    private sealed class ScratchBuffers
    {
        public readonly List<Vector3> vertices = new List<Vector3>(2560);
        public readonly List<Vector3> normals = new List<Vector3>(2560);
        public readonly List<Vector4> tangents = new List<Vector4>(2560);
        public readonly List<Vector2> uvs = new List<Vector2>(2560);
        public readonly List<Color32> colors = new List<Color32>(2560);
        public readonly List<BoneWeight> boneWeights = new List<BoneWeight>(2560);
        public readonly List<Matrix4x4> bindposes = new List<Matrix4x4>(16);
        public readonly List<int> triangles = new List<int>(4096);
    }

    /// <summary>
    /// Instantiates <paramref name="sourcePrefab"/> without triggering Awake/OnEnable,
    /// combines its active SkinnedMeshRenderers (and eligible bone-attached MeshRenderers)
    /// into one mesh/renderer, and outputs an inactive runtime template.
    /// </summary>
    public static bool TryBakePrefab(
        Character sourcePrefab,
        Transform templateContainer,
        out Character bakedTemplate,
        out Mesh bakedMesh)
    {
        bakedTemplate = null;
        bakedMesh = null;
        if (!sourcePrefab)
            return false;

        GameObject tempHolder = null;
        Transform spawnParent = templateContainer;
        if (!spawnParent || spawnParent.gameObject.activeInHierarchy)
        {
            tempHolder = new GameObject("SkinnedMeshBakeHolder");
            tempHolder.SetActive(false);
            spawnParent = tempHolder.transform;
        }

        Character instance = Object.Instantiate(sourcePrefab, Vector3.zero, Quaternion.identity, spawnParent);
        instance.gameObject.SetActive(false);

        if (tempHolder)
        {
            instance.transform.SetParent(templateContainer, false);
            Object.DestroyImmediate(tempHolder);
        }

        instance.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);

        if (!CombineActiveSkinnedMeshes(instance.gameObject, out bakedMesh))
        {
            Object.DestroyImmediate(instance.gameObject);
            return false;
        }

        instance.name = $"{sourcePrefab.name} (Baked)";
        bakedTemplate = instance;
        return true;
    }

    /// <summary>
    /// Combines all active, enabled SkinnedMeshRenderers and eligible bone-attached
    /// MeshRenderers under <paramref name="root"/> into one child SkinnedMeshRenderer
    /// grouped by shared material.
    /// </summary>
    public static bool CombineActiveSkinnedMeshes(GameObject root, out Mesh combinedMesh)
    {
        combinedMesh = null;
        if (!root)
            return false;

        var skinnedSources = CollectActiveSkinnedRenderers(root.transform);
        if (skinnedSources.Count == 0)
            return false;

        var scratch = new ScratchBuffers();
        if (!ValidateSkinnedSources(
                skinnedSources,
                scratch,
                out int totalVertexCount,
                out bool hasNormals,
                out bool hasTangents,
                out bool hasUv0,
                out bool hasColors))
        {
            return false;
        }

        var rigidSources = CollectRigidRenderers(
            root,
            ref totalVertexCount,
            ref hasNormals,
            ref hasTangents,
            ref hasUv0,
            ref hasColors);

        if (skinnedSources.Count + rigidSources.Count < 2)
            return false;

        var uniqueBones = new List<Transform>(32);
        var boneToIndex = new Dictionary<Transform, int>(32);
        var bindposes = new List<Matrix4x4>(32);

        var orderedMaterials = new List<Material>(8);
        var trianglesByMaterial = new Dictionary<Material, List<int>>(8);
        List<int> nullMaterialTriangles = null;

        var vertices = new List<Vector3>(totalVertexCount);
        var normals = hasNormals ? new List<Vector3>(totalVertexCount) : null;
        var tangents = hasTangents ? new List<Vector4>(totalVertexCount) : null;
        var uvs = hasUv0 ? new List<Vector2>(totalVertexCount) : null;
        var colors = hasColors ? new List<Color32>(totalVertexCount) : null;
        var boneWeights = new List<BoneWeight>(totalVertexCount);

        Matrix4x4 rootWorldToLocal = root.transform.worldToLocalMatrix;
        Matrix4x4 rootLocalToWorld = root.transform.localToWorldMatrix;

        for (int sIdx = 0; sIdx < skinnedSources.Count; sIdx++)
        {
            var smr = skinnedSources[sIdx];
            var mesh = smr.sharedMesh;
            var smrBones = smr.bones;
            mesh.GetBindposes(scratch.bindposes);

            var boneMap = new int[smrBones.Length];
            for (int bi = 0; bi < smrBones.Length; bi++)
            {
                boneMap[bi] = smrBones[bi] != null
                    ? GetOrAddBone(smrBones[bi], rootLocalToWorld, uniqueBones, boneToIndex, bindposes)
                    : -1;
            }

            Matrix4x4 localToRoot = smrBones.Length == 1 && scratch.bindposes.Count == 1
                ? rootWorldToLocal * (smrBones[0].localToWorldMatrix * scratch.bindposes[0])
                : rootWorldToLocal * smr.transform.localToWorldMatrix;

            if (!TryAppendMeshGeometry(
                    mesh,
                    localToRoot,
                    scratch,
                    vertices,
                    normals,
                    tangents,
                    uvs,
                    colors,
                    out int baseVertex,
                    out int vCount,
                    out bool flipWinding))
            {
                return false;
            }

            mesh.GetBoneWeights(scratch.boneWeights);
            for (int vi = 0; vi < vCount; vi++)
            {
                var bw = scratch.boneWeights[vi];
                if (bw.weight0 > 0f) bw.boneIndex0 = boneMap[bw.boneIndex0];
                if (bw.weight1 > 0f) bw.boneIndex1 = boneMap[bw.boneIndex1];
                if (bw.weight2 > 0f) bw.boneIndex2 = boneMap[bw.boneIndex2];
                if (bw.weight3 > 0f) bw.boneIndex3 = boneMap[bw.boneIndex3];
                boneWeights.Add(bw);
            }

            AppendSubmeshTriangles(
                mesh,
                smr.sharedMaterials,
                baseVertex,
                flipWinding,
                scratch.triangles,
                orderedMaterials,
                trianglesByMaterial,
                ref nullMaterialTriangles);
        }

        // Resolve attachment bones after skinned sources populate boneToIndex so attached
        // MeshRenderers reuse existing skeleton bones whenever possible.
        var character = root.GetComponent<Character>();
        var animator = root.GetComponentInChildren<Animator>(true);
        var humanBones = CollectHumanBones(animator);

        for (int rIdx = 0; rIdx < rigidSources.Count; rIdx++)
        {
            var src = rigidSources[rIdx];
            var mesh = src.filter.sharedMesh;
            Transform bone = ResolveAttachmentBone(src.renderer.transform, root.transform, character, boneToIndex, humanBones);
            if (!bone)
                continue;

            int boneIndex = GetOrAddBone(bone, rootLocalToWorld, uniqueBones, boneToIndex, bindposes);
            Matrix4x4 localToRoot = rootWorldToLocal * src.renderer.transform.localToWorldMatrix;

            if (!TryAppendMeshGeometry(
                    mesh,
                    localToRoot,
                    scratch,
                    vertices,
                    normals,
                    tangents,
                    uvs,
                    colors,
                    out int baseVertex,
                    out int vCount,
                    out bool flipWinding))
            {
                continue;
            }

            var rigidWeight = new BoneWeight { boneIndex0 = boneIndex, weight0 = 1f };
            for (int vi = 0; vi < vCount; vi++)
                boneWeights.Add(rigidWeight);

            AppendSubmeshTriangles(
                mesh,
                src.renderer.sharedMaterials,
                baseVertex,
                flipWinding,
                scratch.triangles,
                orderedMaterials,
                trianglesByMaterial,
                ref nullMaterialTriangles);

            src.bone = bone;
            rigidSources[rIdx] = src;
        }

        if (uniqueBones.Count == 0 || vertices.Count == 0)
            return false;

        Transform rootBone = ResolveRootBone(character, root.transform, uniqueBones);
        Bounds bounds = ComputeBoundsInBoneSpace(vertices, rootLocalToWorld, rootBone);

        combinedMesh = new Mesh { name = $"{root.name}_CombinedSkinnedMesh" };
        if (vertices.Count > 65535)
            combinedMesh.indexFormat = IndexFormat.UInt32;

        combinedMesh.SetVertices(vertices);
        if (normals != null) combinedMesh.SetNormals(normals);
        if (tangents != null) combinedMesh.SetTangents(tangents);
        if (uvs != null) combinedMesh.SetUVs(0, uvs);
        if (colors != null) combinedMesh.SetColors(colors);
        combinedMesh.boneWeights = boneWeights.ToArray();
        combinedMesh.bindposes = bindposes.ToArray();

        int subMeshTotal = orderedMaterials.Count + (nullMaterialTriangles != null ? 1 : 0);
        combinedMesh.subMeshCount = subMeshTotal;

        var finalMaterials = new Material[subMeshTotal];
        for (int i = 0; i < orderedMaterials.Count; i++)
        {
            finalMaterials[i] = orderedMaterials[i];
            combinedMesh.SetTriangles(trianglesByMaterial[orderedMaterials[i]], i, false);
        }

        if (nullMaterialTriangles != null)
        {
            finalMaterials[orderedMaterials.Count] = null;
            combinedMesh.SetTriangles(nullMaterialTriangles, orderedMaterials.Count, false);
        }

        combinedMesh.bounds = bounds;

        var combinedObject = new GameObject("Combined Skinned Mesh");
        combinedObject.transform.SetParent(root.transform, false);
        combinedObject.layer = skinnedSources[0].gameObject.layer;

        var combinedSmr = combinedObject.AddComponent<SkinnedMeshRenderer>();
        var primary = skinnedSources[0];
        combinedSmr.shadowCastingMode = primary.shadowCastingMode;
        combinedSmr.receiveShadows = primary.receiveShadows;
        combinedSmr.lightProbeUsage = primary.lightProbeUsage;
        combinedSmr.reflectionProbeUsage = primary.reflectionProbeUsage;
        combinedSmr.quality = primary.quality;
        combinedSmr.updateWhenOffscreen = primary.updateWhenOffscreen;
        combinedSmr.skinnedMotionVectors = primary.skinnedMotionVectors;
        combinedSmr.rootBone = rootBone;
        combinedSmr.bones = uniqueBones.ToArray();
        combinedSmr.sharedMaterials = finalMaterials;
        combinedSmr.sharedMesh = combinedMesh;
        combinedSmr.localBounds = bounds;

        for (int i = 0; i < skinnedSources.Count; i++)
        {
            if (skinnedSources[i])
                Object.DestroyImmediate(skinnedSources[i]);
        }

        for (int i = 0; i < rigidSources.Count; i++)
        {
            var src = rigidSources[i];
            if (!src.bone)
                continue;
            if (src.renderer)
                Object.DestroyImmediate(src.renderer);
            if (src.filter)
                Object.DestroyImmediate(src.filter);
        }

        return true;
    }

    private static bool TryAppendMeshGeometry(
        Mesh mesh,
        Matrix4x4 localToRoot,
        ScratchBuffers scratch,
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Vector4> tangents,
        List<Vector2> uvs,
        List<Color32> colors,
        out int baseVertex,
        out int vCount,
        out bool flipWinding)
    {
        baseVertex = vertices.Count;
        vCount = 0;
        flipWinding = false;

        float det = localToRoot.determinant;
        if (Mathf.Abs(det) < 1e-8f)
            return false;

        Matrix4x4 normalMatrix = localToRoot.inverse.transpose;
        flipWinding = det < 0f;

        mesh.GetVertices(scratch.vertices);
        vCount = scratch.vertices.Count;

        for (int vi = 0; vi < vCount; vi++)
            vertices.Add(localToRoot.MultiplyPoint3x4(scratch.vertices[vi]));

        if (normals != null)
        {
            mesh.GetNormals(scratch.normals);
            if (scratch.normals.Count == vCount)
            {
                for (int vi = 0; vi < vCount; vi++)
                    normals.Add(normalMatrix.MultiplyVector(scratch.normals[vi]).normalized);
            }
            else
            {
                for (int vi = 0; vi < vCount; vi++)
                    normals.Add(Vector3.up);
            }
        }

        if (tangents != null)
        {
            mesh.GetTangents(scratch.tangents);
            if (scratch.tangents.Count == vCount)
            {
                for (int vi = 0; vi < vCount; vi++)
                {
                    Vector4 srcT = scratch.tangents[vi];
                    Vector3 dir = localToRoot.MultiplyVector(new Vector3(srcT.x, srcT.y, srcT.z)).normalized;
                    tangents.Add(new Vector4(dir.x, dir.y, dir.z, flipWinding ? -srcT.w : srcT.w));
                }
            }
            else
            {
                for (int vi = 0; vi < vCount; vi++)
                    tangents.Add(new Vector4(1f, 0f, 0f, 1f));
            }
        }

        if (uvs != null)
        {
            mesh.GetUVs(0, scratch.uvs);
            if (scratch.uvs.Count == vCount)
            {
                uvs.AddRange(scratch.uvs);
            }
            else
            {
                for (int vi = 0; vi < vCount; vi++)
                    uvs.Add(Vector2.zero);
            }
        }

        if (colors != null)
        {
            mesh.GetColors(scratch.colors);
            if (scratch.colors.Count == vCount)
            {
                colors.AddRange(scratch.colors);
            }
            else
            {
                var white = new Color32(255, 255, 255, 255);
                for (int vi = 0; vi < vCount; vi++)
                    colors.Add(white);
            }
        }

        return true;
    }

    private static void AppendSubmeshTriangles(
        Mesh mesh,
        Material[] sharedMaterials,
        int baseVertex,
        bool flipWinding,
        List<int> tmpTriangles,
        List<Material> orderedMaterials,
        Dictionary<Material, List<int>> trianglesByMaterial,
        ref List<int> nullMaterialTriangles)
    {
        int subCount = mesh.subMeshCount;
        for (int si = 0; si < subCount; si++)
        {
            Material mat = si < sharedMaterials.Length
                ? sharedMaterials[si]
                : sharedMaterials[sharedMaterials.Length - 1];

            List<int> targetIndices;
            if (mat != null)
            {
                if (!trianglesByMaterial.TryGetValue(mat, out targetIndices))
                {
                    targetIndices = new List<int>(1024);
                    trianglesByMaterial[mat] = targetIndices;
                    orderedMaterials.Add(mat);
                }
            }
            else
            {
                nullMaterialTriangles ??= new List<int>(256);
                targetIndices = nullMaterialTriangles;
            }

            mesh.GetTriangles(tmpTriangles, si);
            for (int ti = 0; ti < tmpTriangles.Count; ti += 3)
            {
                int i0 = baseVertex + tmpTriangles[ti];
                int i1 = baseVertex + tmpTriangles[ti + 1];
                int i2 = baseVertex + tmpTriangles[ti + 2];
                if (flipWinding)
                {
                    targetIndices.Add(i0);
                    targetIndices.Add(i2);
                    targetIndices.Add(i1);
                }
                else
                {
                    targetIndices.Add(i0);
                    targetIndices.Add(i1);
                    targetIndices.Add(i2);
                }
            }
        }
    }

    private static List<SkinnedMeshRenderer> CollectActiveSkinnedRenderers(Transform root)
    {
        var all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var active = new List<SkinnedMeshRenderer>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            var smr = all[i];
            if (!smr || !smr.enabled || !smr.sharedMesh || smr.sharedMaterials.Length == 0)
                continue;
            if (IsActiveRelativeToRoot(smr.transform, root))
                active.Add(smr);
        }
        return active;
    }

    private static List<RigidSource> CollectRigidRenderers(
        GameObject root,
        ref int totalVertexCount,
        ref bool hasNormals,
        ref bool hasTangents,
        ref bool hasUv0,
        ref bool hasColors)
    {
        Transform excludedHand = root.TryGetComponent(out Character character) ? character.RightHandBone : null;
        var all = root.GetComponentsInChildren<MeshRenderer>(true);
        var rigid = new List<RigidSource>(all.Length);

        for (int i = 0; i < all.Length; i++)
        {
            var mr = all[i];
            if (!mr || !mr.enabled || mr.sharedMaterials.Length == 0)
                continue;
            if (!IsActiveRelativeToRoot(mr.transform, root.transform))
                continue;
            // Held weapons under RightHandBone are toggled dynamically when boarding vehicles.
            if (excludedHand && mr.transform.IsChildOf(excludedHand))
                continue;
            if (mr.GetComponent<Collider>() || mr.GetComponent<Rigidbody>() || mr.GetComponent<ParticleSystem>())
                continue;
            if (!mr.TryGetComponent(out MeshFilter mf) || !mf.sharedMesh)
                continue;

            var mesh = mf.sharedMesh;
            if (!IsMeshCombinable(mesh, mr.name))
                continue;

            totalVertexCount += mesh.vertexCount;
            AccumulateVertexAttributes(mesh, ref hasNormals, ref hasTangents, ref hasUv0, ref hasColors);
            rigid.Add(new RigidSource { renderer = mr, filter = mf });
        }

        return rigid;
    }

    private static bool IsActiveRelativeToRoot(Transform target, Transform root)
    {
        for (var t = target; t != null && t != root; t = t.parent)
        {
            if (!t.gameObject.activeSelf)
                return false;
        }
        return true;
    }

    private static bool ValidateSkinnedSources(
        List<SkinnedMeshRenderer> sources,
        ScratchBuffers scratch,
        out int totalVertexCount,
        out bool hasNormals,
        out bool hasTangents,
        out bool hasUv0,
        out bool hasColors)
    {
        totalVertexCount = 0;
        hasNormals = false;
        hasTangents = false;
        hasUv0 = false;
        hasColors = false;

        for (int i = 0; i < sources.Count; i++)
        {
            var smr = sources[i];
            var mesh = smr.sharedMesh;
            if (!IsMeshCombinable(mesh, smr.name))
                return false;

            var bones = smr.bones;
            if (bones == null || bones.Length == 0 || bones.Length != mesh.bindposes.Length)
                return false;

            int vCount = mesh.vertexCount;
            mesh.GetBoneWeights(scratch.boneWeights);
            if (scratch.boneWeights.Count != vCount)
                return false;

            for (int vi = 0; vi < vCount; vi++)
            {
                var bw = scratch.boneWeights[vi];
                if (!ValidBoneRef(bw.weight0, bw.boneIndex0, bones) ||
                    !ValidBoneRef(bw.weight1, bw.boneIndex1, bones) ||
                    !ValidBoneRef(bw.weight2, bw.boneIndex2, bones) ||
                    !ValidBoneRef(bw.weight3, bw.boneIndex3, bones))
                {
                    return false;
                }
            }

            totalVertexCount += vCount;
            AccumulateVertexAttributes(mesh, ref hasNormals, ref hasTangents, ref hasUv0, ref hasColors);
        }

        return totalVertexCount > 0;
    }

    private static bool IsMeshCombinable(Mesh mesh, string ownerName)
    {
        if (!mesh.isReadable)
        {
            Debug.LogWarning($"[SkinnedMeshCombiner] Mesh '{mesh.name}' on '{ownerName}' is not readable; skipping.");
            return false;
        }

        if (mesh.vertexCount == 0 || mesh.subMeshCount == 0)
            return false;

        for (int si = 0; si < mesh.subMeshCount; si++)
        {
            if (mesh.GetTopology(si) != MeshTopology.Triangles)
                return false;
        }

        return true;
    }

    private static void AccumulateVertexAttributes(
        Mesh mesh,
        ref bool hasNormals,
        ref bool hasTangents,
        ref bool hasUv0,
        ref bool hasColors)
    {
        hasNormals |= mesh.HasVertexAttribute(VertexAttribute.Normal);
        hasTangents |= mesh.HasVertexAttribute(VertexAttribute.Tangent);
        hasUv0 |= mesh.HasVertexAttribute(VertexAttribute.TexCoord0);
        hasColors |= mesh.HasVertexAttribute(VertexAttribute.Color);
    }

    private static bool ValidBoneRef(float weight, int boneIndex, Transform[] bones)
    {
        if (weight <= 0f)
            return true;
        return boneIndex >= 0 && boneIndex < bones.Length && bones[boneIndex] != null;
    }

    private static int GetOrAddBone(
        Transform bone,
        Matrix4x4 rootLocalToWorld,
        List<Transform> uniqueBones,
        Dictionary<Transform, int> boneToIndex,
        List<Matrix4x4> bindposes)
    {
        if (boneToIndex.TryGetValue(bone, out int index))
            return index;

        index = uniqueBones.Count;
        uniqueBones.Add(bone);
        boneToIndex[bone] = index;
        bindposes.Add(bone.worldToLocalMatrix * rootLocalToWorld);
        return index;
    }

    private static HashSet<Transform> CollectHumanBones(Animator animator)
    {
        var set = new HashSet<Transform>();
        if (!animator || !animator.isHuman)
            return set;

        for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
        {
            var t = animator.GetBoneTransform((HumanBodyBones)i);
            if (t)
                set.Add(t);
        }
        return set;
    }

    private static Transform ResolveAttachmentBone(
        Transform rendererTransform,
        Transform root,
        Character character,
        Dictionary<Transform, int> boneToIndex,
        HashSet<Transform> humanBones)
    {
        for (var t = rendererTransform.parent; t != null && t != root; t = t.parent)
        {
            if (boneToIndex.ContainsKey(t))
                return t;
        }

        for (var t = rendererTransform.parent; t != null && t != root; t = t.parent)
        {
            if (humanBones.Contains(t))
                return t;
            if (character && character.bodyparts != null)
            {
                for (int i = 0; i < character.bodyparts.Length; i++)
                {
                    if (character.bodyparts[i] && character.bodyparts[i].transform == t)
                        return t;
                }
            }
        }

        return rendererTransform.parent && rendererTransform.parent != root
            ? rendererTransform.parent
            : null;
    }

    private static Transform ResolveRootBone(Character character, Transform root, List<Transform> uniqueBones)
    {
        if (character && character.bodyparts != null)
        {
            for (int i = 0; i < character.bodyparts.Length; i++)
            {
                var part = character.bodyparts[i];
                if (part && part.CompareTag("Pelvis"))
                    return part.transform;
            }
        }

        Transform best = root;
        int bestDepth = int.MaxValue;
        for (int i = 0; i < uniqueBones.Count; i++)
        {
            var bone = uniqueBones[i];
            int depth = GetDepthUnderRoot(bone, root);
            if (depth < bestDepth)
            {
                bestDepth = depth;
                best = bone;
            }
        }
        return best;
    }

    private static int GetDepthUnderRoot(Transform node, Transform root)
    {
        int depth = 0;
        for (var t = node; t != null && t != root; t = t.parent)
            depth++;
        return depth;
    }

    private static Bounds ComputeBoundsInBoneSpace(
        List<Vector3> rootVertices,
        Matrix4x4 rootLocalToWorld,
        Transform rootBone)
    {
        Matrix4x4 rootToBone = rootBone.worldToLocalMatrix * rootLocalToWorld;
        Vector3 first = rootToBone.MultiplyPoint3x4(rootVertices[0]);
        var bounds = new Bounds(first, Vector3.zero);
        for (int i = 1; i < rootVertices.Count; i++)
            bounds.Encapsulate(rootToBone.MultiplyPoint3x4(rootVertices[i]));
        bounds.Expand(BoundsPadding);
        return bounds;
    }
}
