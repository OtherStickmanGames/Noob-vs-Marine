using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;

public class PathPoint : MonoBehaviour
{
    [SerializeField] OverlapType overlapType;
    [SerializeField] Transform sphere;
    [SerializeField] Material selectMaterial;
    [SerializeField] Material pathMaterial;
    
    public new MeshRenderer renderer;

    public List<PathPoint> adjacents = new List<PathPoint>();
    public List<PathPoint> availableAdjacents = new List<PathPoint>();

    [SerializeField] Material defaultMaterial;

    public Dictionary<PathfinderAgent, PathData> paths = new Dictionary<PathfinderAgent, PathData>();

    public bool available = true;

    int size;

    public void Init(int width, int height)
    {
        sphere.localScale = new Vector3(width, height, width);

        size = height;

        EventsHolder.aiAnniged.AddListener(AI_Anniged);

        CheckOverlap();
    }

    private void AI_Anniged(PathfinderAgent agent)
    {
        paths.Remove(agent);
    }

    public void CheckOverlap()
    {
        var length = (size / 2) - 1;
        available = true;

        switch (overlapType)
        {
            case OverlapType.Sphere:

                var right = transform.position + (Vector3.right * length);
                var left = transform.position + (Vector3.left * length);
                var forward = transform.position + (Vector3.forward * length);
                var back = transform.position + (Vector3.back * length);
                var up = transform.position + (Vector3.up * length);
                var down = transform.position + (Vector3.down * length);

                if (!IsEmptyBlock(right))
                {
                    available = false;
                    //name += " -+-";
                    return;
                }

                if (!IsEmptyBlock(left))
                {
                    available = false;
                    return;
                }

                if (!IsEmptyBlock(forward))
                {
                    available = false;
                    return;
                }

                if (!IsEmptyBlock(back))
                {
                    available = false;
                    return;
                }

                if (!IsEmptyBlock(up))
                {
                    available = false;
                    return;
                }

                if (!IsEmptyBlock(down))
                {
                    available = false;
                    return;
                }
                break;

            case OverlapType.Cube:

                for (int x = -length; x <= length; x += length)
                {
                    for (int y = -length; y <= length; y += length)
                    {
                        for (int z = -length; z <= length; z += length)
                        {
                            var offset = new Vector3(x, y, z);

                            if (Mathf.RoundToInt(VectorSum(offset) / length) < 3)
                                continue;

                            //print(offset);

                            // Проверяем каждый блок внутри Точки Пути
                            // и если хотя бы есть один блок, то помечаем
                            // его как недоступный (Хотя надо будет это пересмотреть)
                            if(!IsEmptyBlock(transform.position + offset))
                            {
                                available = false;
                                //print("+-+-+-+-+-+-++-+-+-");
                                return;
                            }
                        }
                    }
                }

                //print("======================");
                break;
        }

        CalculateAvailableAdjacents();
    }

    bool IsEmptyBlock(Vector3 globalPos)
    {
        var chunck = WorldGeneratorInit.Inst.GetChunck(globalPos);
        if (!chunck)
            return true;

        var localblockPos = globalPos - chunck.transform.position;
        int xIdx = Mathf.FloorToInt(localblockPos.x);
        int yIdx = Mathf.FloorToInt(localblockPos.y);
        int zIdx = Mathf.FloorToInt(localblockPos.z);
        //print($"{xIdx}:{yIdx}:{zIdx}");
        return chunck.blocks[xIdx, yIdx, zIdx] == 0;
    }

    public void CalculateAvailableAdjacents()
    {
        foreach (var adjacent in adjacents)
        {
            if (!adjacent.available)
                continue;

            availableAdjacents.Add(adjacent);
        }
    }

    public void CalculateDistanceToA(Transform a, PathfinderAgent agent)
    {
        var pathData = paths[agent];
        pathData.distanceToA = Vector3.Distance(a.position, transform.position);
    }

    public void CalculateDistanceToB(Transform b, PathfinderAgent agent)
    {
        var pathData = paths[agent];
        pathData.distanceToB = Vector3.Distance(b.position, transform.position);
    }

    public void Select()
    {
        renderer.material = selectMaterial;
        //print("выбран, епта");
    }

    public void SelectAsPath()
    {
        renderer.material = pathMaterial;
    }

    public void Clear(PathfinderAgent agent)
    {
        var pathData = paths[agent];

        pathData.previous = null;
        pathData.cost = int.MaxValue;
    }

    public void CheckAvailable()
    {
        if (!available)
        {
            CheckOverlap();
        }
    }

    float VectorSum(Vector3 v)
    {
        return Mathf.Abs(v.x) + Mathf.Abs(v.y) + Mathf.Abs(v.z);
    }

    public enum OverlapType
    {
        Sphere, Cube
    }

    public class PathData
    {
        public int cost = int.MaxValue;
        public bool explored;
        public bool reachableAdded;
        public float distanceToA;
        public float distanceToB;
        public PathPoint previous;
    }
}
