using Unity.Collections;
using Unity.Mathematics;

// Общие формулы сетки точек пути. Вызываются и из Burst-задачи, и с главного потока
public static class PathGridMath
{
    // Порядок индексов тот же, что был у списка точек в Pathfinder.Init: x снаружи, потом y, потом z
    public static int GetIndex(int3 cell, int3 size)
    {
        return (cell.x * size.y + cell.y) * size.z + cell.z;
    }

    public static int3 GetCell(int index, int3 size)
    {
        int z = index % size.z;
        int rest = index / size.z;
        int y = rest % size.y;
        int x = rest / size.y;
        return new int3(x, y, z);
    }

    public static float3 GetPosition(int index, int3 size, float3 origin, float3 step)
    {
        return origin + (float3)GetCell(index, size) * step;
    }

    // Точка доступна, если её куб не задевает блоки и она стоит в нижнем слое
    // или прямо над занятой точкой. Свободные точки в воздухе недоступны
    public static bool IsAvailable(NativeArray<byte> solid, int3 size, int index)
    {
        if (solid[index] != 0)
            return false;

        int y = index / size.z % size.y;
        return y == 0 || solid[index - size.z] != 0;
    }
}
