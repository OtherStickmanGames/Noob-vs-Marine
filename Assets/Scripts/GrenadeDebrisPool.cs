using System.Collections.Generic;
using Legacy.Voxel;
using UnityEngine;

// One pool per generated world. Free slots precede live blocks in spawn order.
// Moving an existing node never allocates or evicts a live block while a free slot exists.
internal sealed class GrenadeDebrisPool
{
    internal const int Capacity = 80;
    const int WarmBatchSize = 8;

    sealed class Piece
    {
        public readonly MeshFilter mesh;
        public readonly MeshRenderer renderer;
        public readonly Rigidbody body;
        public byte blockId;

        public Piece(GameObject obj, Material material)
        {
            renderer = obj.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            mesh = obj.AddComponent<MeshFilter>();
            body = obj.AddComponent<Rigidbody>();
            obj.AddComponent<BoxCollider>().size = Vector3.one;
        }
    }

    readonly GameObject root;
    readonly Material material;
    readonly DropedBlockGenerator generator = new();
    readonly LinkedList<Piece> order = new();
    readonly Dictionary<GameObject, LinkedListNode<Piece>> slots = new(Capacity);

    public GrenadeDebrisPool(Transform parent, Material material)
    {
        this.material = material;
        root = new GameObject("Grenade Debris");
        root.transform.SetParent(parent, false);
    }

    // Called in the startup frame budget, before the world accepts gameplay.
    public bool WarmBatch()
    {
        if (slots.Count == Capacity) return false;
        int end = Mathf.Min(Capacity, slots.Count + WarmBatchSize);
        while (slots.Count < end)
        {
            var obj = new GameObject("Dropped Block") { layer = 10 };
            obj.SetActive(false);
            obj.transform.SetParent(root.transform, false);
            var node = order.AddLast(new Piece(obj, material));
            slots.Add(obj, node);
        }
        return true;
    }

    public void Spawn(byte blockId, Vector3 origin, Vector3 direction, float impulse)
    {
        var node = order.First;
        if (node == null) return;
        order.RemoveFirst();
        order.AddLast(node);

        var piece = node.Value;
        var obj = piece.body.gameObject;
        if (obj.activeSelf) obj.SetActive(false);
        piece.blockId = blockId;
        piece.body.solverIterations = Physics.defaultSolverIterations;
        piece.body.sleepThreshold = Physics.sleepThreshold;
        piece.mesh.sharedMesh = generator.GetSharedCenteredMesh(blockId);
        piece.renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        obj.transform.SetPositionAndRotation(origin + direction, Quaternion.LookRotation(direction));
        obj.SetActive(true);
        piece.body.linearVelocity = Vector3.zero;
        piece.body.angularVelocity = Vector3.zero;
        piece.body.AddForce(direction * impulse, ForceMode.Impulse);
    }

    public void CollectAwake(List<Rigidbody> results)
    {
        for (var node = order.Last; node != null; node = node.Previous)
        {
            var body = node.Value.body;
            if (!body.gameObject.activeSelf) break;
            if (!body.IsSleeping()) results.Add(body);
        }
    }

    public void UpdateShadows(in DebrisShadows shadows)
    {
        // The active suffix ends at the first free slot when walking backwards.
        for (var node = order.Last; node != null; node = node.Previous)
        {
            var piece = node.Value;
            if (!piece.body.gameObject.activeSelf) break;
            shadows.Apply(piece.renderer, 1f);
        }
    }

    public bool TryReturn(GameObject obj, out byte blockId)
    {
        blockId = 0;
        if (!obj || !obj.activeSelf || !slots.TryGetValue(obj, out var node)) return false;
        blockId = node.Value.blockId;
        // BlockImpact reads the hit pose immediately after the release.
        obj.SetActive(false);
        order.Remove(node);
        order.AddFirst(node);
        return true;
    }

    public void Dispose()
    {
        if (!root) return;
        root.SetActive(false);
        Object.Destroy(root);
    }
}
