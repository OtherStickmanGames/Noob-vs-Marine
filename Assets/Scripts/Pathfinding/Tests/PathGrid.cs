using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

// Сетка точек пути в нативной памяти, чтобы её могли читать Burst-задачи.
// Сами точки больше не GameObject: позиция считается по индексу
public class PathGrid : IDisposable
{
    public readonly int3 size;// Количество точек по x, y, z
    public readonly float3 origin;
    public readonly float3 step;
    public readonly int count;
    public readonly int bucketCount;

    // 1 — куб точки задевает блоки
    public NativeArray<byte> solid;
    // Смещения соседей в порядке длины, как раньше в CalculateAdjacents
    public NativeArray<int3> neighbourOffsets;
    // Очереди поиска: по одной на каждую стоимость y*y, от дешёвой к дорогой
    public NativeArray<int> bucketOfLayer;
    public NativeArray<int> bucketStart;

    public PathGrid(int width, int height, int startY, int pointWidth, int pointHeight)
    {
        // Столько же точек, сколько создавали циклы x <= width, y от startY до height включительно
        size = new int3(width / pointWidth + 1, (height - startY) / pointHeight + 1, width / pointWidth + 1);
        origin = new float3(0, startY, 0);
        step = new float3(pointWidth, pointHeight, pointWidth);
        count = size.x * size.y * size.z;

        solid = new NativeArray<byte>(count, Allocator.Persistent);
        neighbourOffsets = CreateNeighbourOffsets(pointWidth, pointHeight);

        bucketOfLayer = new NativeArray<int>(size.y, Allocator.Persistent);
        bucketCount = InitBuckets(startY, pointHeight, out bucketStart);
    }

    public Vector3 GetPosition(int index)
    {
        return PathGridMath.GetPosition(index, size, origin, step);
    }

    public bool IsAvailable(int index)
    {
        return PathGridMath.IsAvailable(solid, size, index);
    }

    public void SetSolid(int index, bool value)
    {
        solid[index] = value ? (byte)1 : (byte)0;
    }

    NativeArray<int3> CreateNeighbourOffsets(int pointWidth, int pointHeight)
    {
        var offsets = new List<int3>();
        var lengths = new List<float>();

        for (int x = -1; x <= 1; x++)
        {
            for (int y = -1; y <= 1; y++)
            {
                for (int z = -1; z <= 1; z++)
                {
                    if (x == 0 && y == 0 && z == 0)
                        continue;

                    // Пропускаем соседа сверху
                    if (x == 0 && z == 0 && y > 0)
                        continue;

                    var length = new Vector3(x * pointWidth, y * pointHeight, z * pointWidth).magnitude;

                    // Вставка с сохранением порядка равных — так же сортировал OrderBy
                    var idx = offsets.Count;
                    while (idx > 0 && lengths[idx - 1] > length)
                        idx--;

                    offsets.Insert(idx, new int3(x, y, z));
                    lengths.Insert(idx, length);
                }
            }
        }

        return new NativeArray<int3>(offsets.ToArray(), Allocator.Persistent);
    }

    int InitBuckets(int startY, int pointHeight, out NativeArray<int> starts)
    {
        // Стоимость точки — y*y, как в старом CalculatePath. Слои с одинаковой
        // стоимостью делят одну очередь, иначе нарушится порядок обнаружения
        var layerCost = new int[size.y];
        var costs = new List<int>();
        for (int y = 0; y < size.y; y++)
        {
            float posY = startY + y * pointHeight;
            layerCost[y] = (int)(posY * posY);

            if (!costs.Contains(layerCost[y]))
                costs.Add(layerCost[y]);
        }
        costs.Sort();

        starts = new NativeArray<int>(costs.Count, Allocator.Persistent);
        var layerSize = size.x * size.z;
        var offset = 0;
        for (int b = 0; b < costs.Count; b++)
        {
            starts[b] = offset;
            for (int y = 0; y < size.y; y++)
            {
                if (layerCost[y] == costs[b])
                {
                    bucketOfLayer[y] = b;
                    offset += layerSize;
                }
            }
        }

        return costs.Count;
    }

    public void Dispose()
    {
        solid.Dispose();
        neighbourOffsets.Dispose();
        bucketOfLayer.Dispose();
        bucketStart.Dispose();
    }
}
