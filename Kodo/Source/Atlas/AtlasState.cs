// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Kodo.Atlas;

internal sealed class AtlasSymbolRefreshQueue
{
    private readonly List<string> _order = [];
    private readonly HashSet<string> _paths = new(FileSystemPaths.Comparer);
    private readonly int _maximumPending;
    private bool _overflowed;

    public AtlasSymbolRefreshQueue(int maximumPending) => _maximumPending = Math.Max(1, maximumPending);

    public int Count => _order.Count;

    public bool EnqueueIfLoaded(AtlasGraph? graph, string? fullPath, bool requestInFlight = false)
    {
        if (graph is null || string.IsNullOrWhiteSpace(fullPath)) return false;
        if (AtlasStateGuard.FindNode(graph, AtlasIds.File(fullPath)) is not { } file) return false;
        if (!requestInFlight && !graph.HasChildren(file.Id)) return false;

        Enqueue(fullPath);
        return true;
    }

    public void Enqueue(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        if (!_paths.Add(fullPath)) return;

        if (_order.Count >= _maximumPending)
        {
            var oldest = _order[0];
            _order.RemoveAt(0);
            _paths.Remove(oldest);
            _overflowed = true;
        }

        _order.Add(fullPath);
    }

    public IReadOnlyList<string> TakeBatch(int maximum)
    {
        if (maximum <= 0 || _order.Count == 0) return [];

        var count = Math.Min(maximum, _order.Count);
        var batch = new List<string>(count);
        for (var index = 0; index < count; index++)
            batch.Add(_order[index]);

        _order.RemoveRange(0, count);
        foreach (var path in batch)
            _paths.Remove(path);

        return batch;
    }

    public bool TakeOverflowed()
    {
        var value = _overflowed;
        _overflowed = false;
        return value;
    }

    public void Clear()
    {
        _order.Clear();
        _paths.Clear();
        _overflowed = false;
    }
}

internal sealed class AtlasSymbolRequestTracker
{
    private readonly Dictionary<string, int> _revisions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _inFlight = new(StringComparer.Ordinal);

    public int Begin(string id)
    {
        var revision = _revisions.TryGetValue(id, out var current) ? current + 1 : 1;
        _revisions[id] = revision;
        _inFlight[id] = revision;
        return revision;
    }

    public bool IsCurrent(string id, int revision) =>
        _revisions.TryGetValue(id, out var current) && current == revision;

    public bool IsInFlight(string id, out int revision) => _inFlight.TryGetValue(id, out revision);

    public void Complete(string id, int revision)
    {
        if (_inFlight.TryGetValue(id, out var current) && current == revision)
            _inFlight.Remove(id);
    }

    public void Forget(string id)
    {
        _revisions.Remove(id);
        _inFlight.Remove(id);
    }

    public void Clear()
    {
        _revisions.Clear();
        _inFlight.Clear();
    }
}

internal readonly record struct AtlasBounds(double MinX, double MaxX, double MinY, double MaxY)
{
    public static AtlasBounds Empty => new(double.NaN, double.NaN, double.NaN, double.NaN);

    public bool HasValue => !double.IsNaN(MinX) && !double.IsNaN(MinY) && MinX <= MaxX && MinY <= MaxY;

    public double Width => HasValue ? MaxX - MinX : 0;

    public double Height => HasValue ? MaxY - MinY : 0;
}

internal static class AtlasLayoutFocus
{
    public static AtlasBounds SubtreeBounds(AtlasLayoutResult layout, string? id)
    {
        if (string.IsNullOrEmpty(id) || layout.Entries.Count == 0) return AtlasBounds.Empty;

        var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var entry in layout.Entries)
        {
            if (string.IsNullOrEmpty(entry.ParentId)) continue;
            if (!children.TryGetValue(entry.ParentId!, out var list))
            {
                list = [];
                children[entry.ParentId!] = list;
            }

            list.Add(entry.Id);
        }

        var included = new HashSet<string>(StringComparer.Ordinal) { id };
        var pending = new Queue<string>();
        pending.Enqueue(id);
        while (pending.Count > 0)
        {
            if (!children.TryGetValue(pending.Dequeue(), out var list)) continue;
            foreach (var childId in list)
                if (included.Add(childId))
                    pending.Enqueue(childId);
        }

        var minX = double.MaxValue;
        var maxX = double.MinValue;
        var minY = double.MaxValue;
        var maxY = double.MinValue;
        var found = false;
        foreach (var entry in layout.Entries)
        {
            if (!included.Contains(entry.Id)) continue;
            found = true;
            if (entry.X < minX) minX = entry.X;
            if (entry.X > maxX) maxX = entry.X;
            if (entry.Y < minY) minY = entry.Y;
            if (entry.Y > maxY) maxY = entry.Y;
        }

        return found ? new AtlasBounds(minX, maxX, minY, maxY) : AtlasBounds.Empty;
    }
}

internal static class AtlasStateGuard
{
    public static AtlasNode? FindNode(AtlasGraph? graph, string? id) =>
        graph is not null && !string.IsNullOrEmpty(id) && graph.TryGetNode(id, out var node) ? node : null;

    public static int PruneMissing(AtlasGraph? graph, HashSet<string> ids)
    {
        if (graph is null) return 0;

        var removed = 0;
        foreach (var id in ids.ToArray())
        {
            if (graph.TryGetNode(id, out _)) continue;
            ids.Remove(id);
            removed++;
        }

        return removed;
    }
}
