using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

public struct FragmentColumn
{
    public ulong solid, support, smashable;

    // Only cells occupied exclusively by small pieces are clearable. A second
    // body can share a rasterized cell even when the colliders don't intersect.
    internal void Merge(FragmentColumn other)
    {
        ulong blocked = (solid & ~smashable) | (other.solid & ~other.smashable);
        solid |= other.solid;
        support |= other.support;
        smashable = solid & ~blocked;
    }
}

// Keep one contribution per (column, fragment). Each fragment links its own columns
// so moving or recycling a body never requires rescanning the world or its old bounds.
struct FragmentContribution
{
    public int owner, next;
    public FragmentColumn mask;
}

struct FragmentCursor
{
    public int offset;
    public bool changed, done;
}

public sealed class FragmentOverlay : IDisposable
{
    readonly SurfaceNavigator navigator;
    NativeParallelMultiHashMap<int, FragmentContribution> columns;
    NativeHashMap<int, int> heads;
    NativeReference<FragmentCursor> cursor;

    public FragmentOverlay(SurfaceNavigator navigator)
    {
        this.navigator = navigator;
        columns = new NativeParallelMultiHashMap<int, FragmentContribution>(4096, Allocator.Persistent);
        heads = new NativeHashMap<int, int>(32, Allocator.Persistent);
        cursor = new NativeReference<FragmentCursor>(Allocator.Persistent);
    }

    public bool AddBox(int owner, FragmentBox box, ref int offset, int count, bool smashable = false)
    {
        navigator.ApplyFragments(new FragmentColumnsJob
        {
            owner = owner, box = box, offset = offset, count = count, smashable = smashable,
            columns = columns, heads = heads, cursor = cursor
        });
        var result = cursor.Value;
        offset = result.offset;
        return result.done;
    }

    public bool Remove(int owner, int count)
    {
        if (!heads.ContainsKey(owner)) return true;
        navigator.ApplyFragments(new FragmentColumnsJob
        {
            owner = owner, removing = true, count = count,
            columns = columns, heads = heads, cursor = cursor
        });
        return cursor.Value.done;
    }

    public void Dispose()
    {
        columns.Dispose();
        heads.Dispose();
        cursor.Dispose();
    }
}

[BurstCompile(CompileSynchronously = true)]
struct FragmentColumnsJob : IJob
{
    public SurfaceField field;
    public NativeArray<int> editedAt;
    public NativeArray<byte> dirty;
    public NativeQueue<int> pending;
    public int revision, owner, offset, count;
    public FragmentBox box;
    public bool removing, smashable;
    public NativeParallelMultiHashMap<int, FragmentContribution> columns;
    public NativeHashMap<int, int> heads;
    public NativeReference<FragmentCursor> cursor;

    public void Execute()
    {
        if (!heads.TryGetValue(owner, out int head)) head = -1;
        var result = new FragmentCursor();
        if (removing)
        {
            while (head >= 0 && count-- > 0)
            {
                int index = head;
                head = Erase(index, out var remaining);
                Store(index, remaining, ref result);
            }
            result.done = head < 0;
        }
        else
        {
            int2 lo = math.max(box.min, 0);
            int2 hi = math.min(box.max, new int2(field.width - 2, field.depth - 1));
            int2 size = math.max(0, hi - lo + 1);
            int area = size.x * size.y;
            // Count misses too. A diagonal beam may span many empty columns.
            while (offset < area && count-- > 0)
            {
                int x = lo.x + offset % size.x, z = lo.y + offset / size.x;
                offset++;
                box.Sample(x, z, out ulong solid, out ulong support);
                if (solid == 0) continue;
                int index = z * field.width + x + 1;
                var contribution = new FragmentColumn
                {
                    solid = solid, support = support, smashable = smashable ? solid : 0
                };
                Add(index, contribution, ref head);
                var combined = field.fragments[index];
                combined.Merge(contribution);
                Store(index, combined, ref result);
            }
            result.offset = offset;
            result.done = offset >= area;
        }
        if (head < 0) heads.Remove(owner);
        else heads[owner] = head;
        cursor.Value = result;
    }

    void Add(int index, FragmentColumn mask, ref int head)
    {
        if (columns.TryGetFirstValue(index, out var item, out var it))
        {
            do
            {
                if (item.owner != owner) continue;
                item.mask.Merge(mask);
                columns.SetValue(item, it);
                return;
            } while (columns.TryGetNextValue(out item, ref it));
        }
        columns.Add(index, new FragmentContribution
        {
            owner = owner, next = head, mask = mask
        });
        head = index;
    }

    int Erase(int index, out FragmentColumn remaining)
    {
        remaining = default;
        int next = -1;
        if (columns.TryGetFirstValue(index, out var item, out var it))
        {
            var remove = it;
            do
            {
                if (item.owner == owner)
                {
                    remove = it;
                    next = item.next;
                }
                else remaining.Merge(item.mask);
            } while (columns.TryGetNextValue(out item, ref it));
            columns.Remove(remove);
        }
        return next;
    }

    void Store(int index, FragmentColumn value, ref FragmentCursor result)
    {
        var old = field.fragments[index];
        if (old.solid == value.solid && old.support == value.support && old.smashable == value.smashable) return;
        field.fragments[index] = value;
        result.changed = true;
        SurfaceNavigator.MarkColumn(field, index % field.width, index / field.width, revision, editedAt, dirty, pending);
    }
}
