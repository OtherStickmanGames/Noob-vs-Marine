using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

// Поиск пути по сетке точек. Порядок тот же, что был в Pathfinder.CalculatePath:
// начинаем от точки у цели, первой раскрываем самую дешёвую из найденных (стоимость y*y),
// среди равных по стоимости — в порядке, в котором их нашли. Заканчиваем на точке у бота
[BurstCompile(CompileSynchronously = true)]
public struct FindPathJob : IJob
{
    [ReadOnly] public NativeArray<byte> solid;
    [ReadOnly] public NativeArray<int3> neighbourOffsets;
    [ReadOnly] public NativeArray<int> bucketOfLayer;
    [ReadOnly] public NativeArray<int> bucketStart;
    public int3 size;
    public float3 origin;
    public float3 step;
    public float3 agentPos;
    public float3 targetPos;

    // Рабочие буферы, у каждого параллельного поиска свои
    public NativeArray<byte> state;
    public NativeArray<int> previous;
    public NativeArray<int> queue;
    public NativeArray<int> bucketHead;
    public NativeArray<int> bucketTail;

    // Результат: индексы точек от точки у бота в сторону цели, без самой точки у цели
    public NativeArray<int> path;
    public NativeArray<int> pathLength;

    const byte NotFound = 0;
    const byte InQueue = 1;
    const byte Explored = 2;

    public void Execute()
    {
        var count = solid.Length;

        // Начало — доступная точка ближе всех к цели, конец — ближе всех к боту.
        // Строгое сравнение оставляет первую из равных, как раньше OrderBy().First()
        var startIdx = -1;
        var endIdx = -1;
        var startDist = float.MaxValue;
        var endDist = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            if (!PathGridMath.IsAvailable(solid, size, i))
                continue;

            var pos = PathGridMath.GetPosition(i, size, origin, step);

            var toTarget = math.distance(targetPos, pos);
            if (toTarget < startDist)
            {
                startDist = toTarget;
                startIdx = i;
            }

            var toAgent = math.distance(agentPos, pos);
            if (toAgent < endDist)
            {
                endDist = toAgent;
                endIdx = i;
            }
        }

        // Ни одной доступной точки
        if (startIdx < 0)
        {
            pathLength[0] = 0;
            return;
        }

        for (int i = 0; i < count; i++)
        {
            state[i] = NotFound;
        }
        for (int b = 0; b < bucketHead.Length; b++)
        {
            bucketHead[b] = bucketStart[b];
            bucketTail[b] = bucketStart[b];
        }

        var node = startIdx;
        while (node >= 0 && node != endIdx)
        {
            state[node] = Explored;
            ExploreAdjacents(node);
            node = PopCheapest();
        }

        BuildPath(startIdx, endIdx);
    }

    void ExploreAdjacents(int node)
    {
        var cell = PathGridMath.GetCell(node, size);

        for (int o = 0; o < neighbourOffsets.Length; o++)
        {
            var adjacentCell = cell + neighbourOffsets[o];
            if (math.any(adjacentCell < 0) || math.any(adjacentCell >= size))
                continue;

            var adjacent = PathGridMath.GetIndex(adjacentCell, size);
            if (state[adjacent] != NotFound || !PathGridMath.IsAvailable(solid, size, adjacent))
                continue;

            // Предыдущая запоминается при первом обнаружении, как раньше
            state[adjacent] = InQueue;
            previous[adjacent] = node;

            var bucket = bucketOfLayer[adjacentCell.y];
            queue[bucketTail[bucket]] = adjacent;
            bucketTail[bucket]++;
        }
    }

    int PopCheapest()
    {
        for (int b = 0; b < bucketHead.Length; b++)
        {
            if (bucketHead[b] < bucketTail[b])
            {
                var node = queue[bucketHead[b]];
                bucketHead[b]++;
                return node;
            }
        }

        return -1;
    }

    void BuildPath(int startIdx, int endIdx)
    {
        var length = 0;
        var goal = endIdx;
        while (goal != startIdx)
        {
            path[length] = goal;
            length++;

            // До конца так и не дошли — у него нет предыдущей, как null в старом BuildPath
            if (state[goal] == NotFound)
                break;

            goal = previous[goal];
        }

        pathLength[0] = length;
    }
}
