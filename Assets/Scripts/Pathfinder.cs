using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System;

public class Pathfinder : MonoBehaviour
{
    [SerializeField] bool visiblePoints;
    [SerializeField] OverlapType overlapType = OverlapType.Cube;
    [SerializeField] int startY = 10;
    [SerializeField] int widthMap = 32;
    [SerializeField] int heightMap = 32;
    [SerializeField] int pointWidth = 8;
    [SerializeField] int pointheight = 8;

    [Header("PERFORMANCE")]
    [Tooltip("—колько точек пути перепровер€ть на пересечение с блоками за кадр")]
    [SerializeField] int overlapChecksPerFrame = 300;
    [Tooltip("—колько поисков пути запускать за кадр. ќстальные ждут следующих кадров")]
    [SerializeField] int maxSearchesPerFrame = 2;

    public Action onAvailable;

    public static Pathfinder Single;

    readonly List<PathRequest> requests = new List<PathRequest>();
    readonly List<Vector3> pathBuffer = new List<Vector3>();// No Alloc

    PathGrid grid;
    PathSearchBatch batch;
    int overlapCheckIdx;


    private void Awake()
    {
        Single = this;

        grid = new PathGrid(widthMap, heightMap, startY, pointWidth, pointheight);
        batch = new PathSearchBatch(grid, maxSearchesPerFrame);
    }

    private void Start()
    {
        WorldGeneratorInit.Inst.worldCreated += Init;
    }

    public void Init()
    {
        for (int i = 0; i < grid.count; i++)
        {
            CheckOverlap(i);
        }

        onAvailable?.Invoke();

        StartCoroutine(RecalculateOverlap());
    }

    // «апрос копитс€ до LateUpdate, там все запросы кадра считаютс€ параллельно
    public void RequestPath(PathfinderAgent agent, Vector3 targetPos)
    {
        requests.Add(new PathRequest
        {
            agent = agent,
            agentPos = agent.transform.position,
            targetPos = targetPos
        });
    }

    private void LateUpdate()
    {
        var count = Mathf.Min(requests.Count, batch.Capacity);

        for (int i = 0; i < count; i++)
        {
            batch.Schedule(requests[i].agentPos, requests[i].targetPos);
        }

        // ∆дЄм в этом же кадре, поэтому бот не может исчезнуть, пока дл€ него ищетс€ путь
        batch.Complete();

        for (int i = 0; i < count; i++)
        {
            pathBuffer.Clear();

            var length = batch.GetPathLength(i);
            for (int p = 0; p < length; p++)
            {
                pathBuffer.Add(batch.GetPathPoint(i, p));
            }

            requests[i].agent.SetPath(pathBuffer);
        }

        requests.RemoveRange(0, count);
        batch.Clear();
    }

    // ѕерепровер€ем точки по кругу понемногу каждый кадр,
    // чтобы разрушенные блоки открывали проходы, а новые закрывали
    IEnumerator RecalculateOverlap()
    {
        while (true)
        {
            for (int i = 0; i < overlapChecksPerFrame; i++)
            {
                CheckOverlap(overlapCheckIdx);
                overlapCheckIdx = (overlapCheckIdx + 1) % grid.count;
            }

            yield return null;
        }
    }

    void CheckOverlap(int index)
    {
        var pos = grid.GetPosition(index);
        var length = (pointheight / 2) - 1;

        grid.SetSolid(index, IsOverlap(pos, length));
    }

    bool IsOverlap(Vector3 pos, int length)
    {
        switch (overlapType)
        {
            case OverlapType.Sphere:

                return !IsEmptyBlock(pos + (Vector3.right * length))
                    || !IsEmptyBlock(pos + (Vector3.left * length))
                    || !IsEmptyBlock(pos + (Vector3.forward * length))
                    || !IsEmptyBlock(pos + (Vector3.back * length))
                    || !IsEmptyBlock(pos + (Vector3.up * length))
                    || !IsEmptyBlock(pos + (Vector3.down * length));

            case OverlapType.Cube:

                // ѕровер€ем углы куба “очки ѕути, и если хот€ бы
                // в одном есть блок, то помечаем еЄ как зан€тую
                for (int x = -length; x <= length; x += length * 2)
                {
                    for (int y = -length; y <= length; y += length * 2)
                    {
                        for (int z = -length; z <= length; z += length * 2)
                        {
                            if (!IsEmptyBlock(pos + new Vector3(x, y, z)))
                                return true;
                        }
                    }
                }

                return false;
        }

        throw new ArgumentOutOfRangeException(nameof(overlapType), overlapType, null);
    }

    bool IsEmptyBlock(Vector3 globalPos)
    {
        var chunck = WorldGeneratorInit.Inst.GetChunck(globalPos);
        if (!chunck || !chunck.blocks.IsCreated)
            return true;

        var localblockPos = globalPos - chunck.pos;
        int xIdx = Mathf.FloorToInt(localblockPos.x);
        int yIdx = Mathf.FloorToInt(localblockPos.y);
        int zIdx = Mathf.FloorToInt(localblockPos.z);
        if (xIdx < 0 || xIdx >= chunck.size || yIdx < 0 || yIdx >= chunck.size || zIdx < 0 || zIdx >= chunck.size)
            return true;

        return chunck.GetBlock(xIdx, yIdx, zIdx) == 0;
    }

    private void OnDrawGizmos()
    {
        if (!visiblePoints || !Application.isPlaying)
            return;

        Gizmos.color = Color.green;
        var size = new Vector3(pointWidth, pointheight, pointWidth) * 0.15f;
        for (int i = 0; i < grid.count; i++)
        {
            if (grid.IsAvailable(i))
            {
                Gizmos.DrawCube(grid.GetPosition(i), size);
            }
        }
    }

    private void OnDestroy()
    {
        batch.Dispose();
        grid.Dispose();
    }

    struct PathRequest
    {
        public PathfinderAgent agent;
        public Vector3 agentPos;
        public Vector3 targetPos;
    }

    public enum OverlapType
    {
        Sphere, Cube
    }
}
