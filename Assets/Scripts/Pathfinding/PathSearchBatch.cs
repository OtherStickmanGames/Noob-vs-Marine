using System;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

// Пачка поисков пути, которые запускаются параллельно и завершаются в том же кадре.
// Буферы выделяются один раз на всё время жизни, поэтому сам поиск не создаёт мусора для GC
public class PathSearchBatch : IDisposable
{
    readonly PathGrid grid;
    readonly Slot[] slots;
    readonly JobHandle[] handles;

    int scheduledCount;

    public int Capacity => slots.Length;
    public int ScheduledCount => scheduledCount;

    public PathSearchBatch(PathGrid grid, int capacity)
    {
        this.grid = grid;

        slots = new Slot[capacity];
        handles = new JobHandle[capacity];
        for (int i = 0; i < capacity; i++)
        {
            slots[i] = new Slot(grid);
        }
    }

    public void Schedule(Vector3 agentPos, Vector3 targetPos)
    {
        var slot = slots[scheduledCount];

        var job = new FindPathJob
        {
            solid = grid.solid,
            neighbourOffsets = grid.neighbourOffsets,
            bucketOfLayer = grid.bucketOfLayer,
            bucketStart = grid.bucketStart,
            size = grid.size,
            origin = grid.origin,
            step = grid.step,
            agentPos = agentPos,
            targetPos = targetPos,
            state = slot.state,
            previous = slot.previous,
            queue = slot.queue,
            bucketHead = slot.bucketHead,
            bucketTail = slot.bucketTail,
            path = slot.path,
            pathLength = slot.pathLength,
        };

        handles[scheduledCount] = job.Schedule();
        scheduledCount++;
    }

    public void Complete()
    {
        JobHandle.ScheduleBatchedJobs();

        for (int i = 0; i < scheduledCount; i++)
        {
            handles[i].Complete();
        }
    }

    public int GetPathLength(int search)
    {
        return slots[search].pathLength[0];
    }

    public int GetPathIndex(int search, int i)
    {
        return slots[search].path[i];
    }

    public Vector3 GetPathPoint(int search, int i)
    {
        return grid.GetPosition(slots[search].path[i]);
    }

    public void Clear()
    {
        scheduledCount = 0;
    }

    public void Dispose()
    {
        foreach (var slot in slots)
        {
            slot.Dispose();
        }
    }

    class Slot : IDisposable
    {
        public NativeArray<byte> state;
        public NativeArray<int> previous;
        public NativeArray<int> queue;
        public NativeArray<int> bucketHead;
        public NativeArray<int> bucketTail;
        public NativeArray<int> path;
        public NativeArray<int> pathLength;

        public Slot(PathGrid grid)
        {
            state = new NativeArray<byte>(grid.count, Allocator.Persistent);
            previous = new NativeArray<int>(grid.count, Allocator.Persistent);
            queue = new NativeArray<int>(grid.count, Allocator.Persistent);
            bucketHead = new NativeArray<int>(grid.bucketCount, Allocator.Persistent);
            bucketTail = new NativeArray<int>(grid.bucketCount, Allocator.Persistent);
            path = new NativeArray<int>(grid.count, Allocator.Persistent);
            pathLength = new NativeArray<int>(1, Allocator.Persistent);
        }

        public void Dispose()
        {
            state.Dispose();
            previous.Dispose();
            queue.Dispose();
            bucketHead.Dispose();
            bucketTail.Dispose();
            path.Dispose();
            pathLength.Dispose();
        }
    }
}
