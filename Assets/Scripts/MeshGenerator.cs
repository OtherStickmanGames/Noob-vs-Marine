using UnityEngine;

public class MeshGenerator : MonoBehaviour
{
    public static MeshGenerator Singlton;

    private void Awake()
    {
        if (Singlton == null)
            Singlton = this;
    }

    private void Start()
    {
        Singlton = this;
    }

    public void Init()
    {
    }

    public void AddChunckToUpdate(Chunck chunck)
    {
        if (chunck != null && WorldGeneratorInit.Inst != null)
            WorldGeneratorInit.Inst.QueueChunkUpdate(chunck);
    }

    internal Mesh UpdateMesh(Chunck chunck)
    {
        if (chunck == null || WorldGeneratorInit.Inst == null)
            return null;

        return WorldGeneratorInit.Inst.RebuildChunkImmediate(chunck);
    }

    private void OnDestroy()
    {
        if (Singlton == this)
            Singlton = null;
    }
}