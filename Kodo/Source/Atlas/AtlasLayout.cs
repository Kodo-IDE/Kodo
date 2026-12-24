// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;

namespace Kodo.Atlas;

internal readonly record struct AtlasLayoutNode(string Id, string? ParentId, double X, double Y, int Depth);

internal sealed class AtlasLayoutResult
{
    public static AtlasLayoutResult Empty { get; } = new([], new Dictionary<string, AtlasLayoutNode>(StringComparer.Ordinal), 0, 0, 0, 0);

    private AtlasLayoutResult(
        IReadOnlyList<AtlasLayoutNode> entries,
        IReadOnlyDictionary<string, AtlasLayoutNode> byId,
        double minX,
        double maxX,
        double minY,
        double maxY)
    {
        Entries = entries;
        ById = byId;
        MinX = minX;
        MaxX = maxX;
        MinY = minY;
        MaxY = maxY;
    }

    public IReadOnlyList<AtlasLayoutNode> Entries { get; }

    public IReadOnlyDictionary<string, AtlasLayoutNode> ById { get; }

    public double MinX { get; }

    public double MaxX { get; }

    public double MinY { get; }

    public double MaxY { get; }

    public static AtlasLayoutResult Create(IReadOnlyList<AtlasLayoutNode> entries)
    {
        if (entries.Count == 0) return Empty;

        var byId = new Dictionary<string, AtlasLayoutNode>(entries.Count, StringComparer.Ordinal);
        var minX = double.MaxValue;
        var maxX = double.MinValue;
        var minY = double.MaxValue;
        var maxY = double.MinValue;
        foreach (var entry in entries)
        {
            byId[entry.Id] = entry;
            if (entry.X < minX) minX = entry.X;
            if (entry.X > maxX) maxX = entry.X;
            if (entry.Y < minY) minY = entry.Y;
            if (entry.Y > maxY) maxY = entry.Y;
        }

        return new AtlasLayoutResult(entries, byId, minX, maxX, minY, maxY);
    }
}

internal static class AtlasLayoutEngine
{
    public const double HorizontalSpacing = 288;
    public const double VerticalSpacing = 92;
    private const double LeafGap = 40;

    public static AtlasLayoutResult Compute(AtlasGraph graph, string rootId, ISet<string> expanded) =>
        Compute(graph, rootId, expanded, null, null);

    public static AtlasLayoutResult Compute(AtlasGraph graph, string rootId, ISet<string> expanded, ISet<string>? visibleFilter) =>
        Compute(graph, rootId, expanded, visibleFilter, null);

    public static AtlasLayoutResult Compute(
        AtlasGraph graph,
        string rootId,
        ISet<string> expanded,
        ISet<string>? visibleFilter,
        Func<AtlasNode, double>? nodeWidth)
    {
        if (!graph.TryGetNode(rootId, out _)) return AtlasLayoutResult.Empty;

        var measures = new Dictionary<string, double>(StringComparer.Ordinal);
        var guarded = new HashSet<string>(StringComparer.Ordinal);
        Measure(graph, rootId, rootId, expanded, visibleFilter, measures, guarded);

        var entries = new List<AtlasLayoutNode>(measures.Count);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var cursor = 0.0;
        var lastLeafX = 0.0;
        var lastLeafHalfWidth = 0.0;
        var hasLastLeaf = false;
        Place(graph, rootId, rootId, null, 0, expanded, visibleFilter, measures, nodeWidth,
            ref cursor, ref lastLeafX, ref lastLeafHalfWidth, ref hasLastLeaf, entries, placed);
        return AtlasLayoutResult.Create(entries);
    }

    private static IReadOnlyList<AtlasNode> VisibleChildren(
        AtlasGraph graph,
        string id,
        string rootId,
        ISet<string> expanded,
        ISet<string>? visibleFilter)
    {
        if (visibleFilter is not null)
        {
            var children = graph.GetChildren(id);
            if (children.Count == 0) return children;
            var visible = new List<AtlasNode>(children.Count);
            foreach (var child in children)
                if (visibleFilter.Contains(child.Id))
                    visible.Add(child);
            return visible;
        }

        if (!string.Equals(id, rootId, StringComparison.Ordinal) && !expanded.Contains(id)) return [];
        return graph.GetChildren(id);
    }

    private static double Measure(
        AtlasGraph graph,
        string rootId,
        string id,
        ISet<string> expanded,
        ISet<string>? visibleFilter,
        Dictionary<string, double> measures,
        HashSet<string> guarded)
    {
        if (measures.TryGetValue(id, out var cached)) return cached;
        if (!guarded.Add(id)) return 1;

        var children = VisibleChildren(graph, id, rootId, expanded, visibleFilter);
        var total = 0.0;
        if (children.Count == 0)
        {
            total = 1;
        }
        else
        {
            foreach (var child in children)
                total += Measure(graph, rootId, child.Id, expanded, visibleFilter, measures, guarded);
        }

        guarded.Remove(id);
        measures[id] = total;
        return total;
    }

    private static double Place(
        AtlasGraph graph,
        string rootId,
        string id,
        string? parentId,
        int depth,
        ISet<string> expanded,
        ISet<string>? visibleFilter,
        Dictionary<string, double> measures,
        Func<AtlasNode, double>? nodeWidth,
        ref double cursor,
        ref double lastLeafX,
        ref double lastLeafHalfWidth,
        ref bool hasLastLeaf,
        List<AtlasLayoutNode> entries,
        HashSet<string> placed)
    {
        if (!placed.Add(id)) return cursor;

        var children = VisibleChildren(graph, id, rootId, expanded, visibleFilter);
        double x;
        if (children.Count == 0)
        {
            if (nodeWidth is null)
            {
                x = cursor;
                cursor += HorizontalSpacing;
            }
            else
            {
                var width = graph.TryGetNode(id, out var node) ? nodeWidth(node) : 0;
                var halfWidth = width / 2;
                x = hasLastLeaf
                    ? Math.Max(cursor, lastLeafX + lastLeafHalfWidth + LeafGap + halfWidth)
                    : cursor;
                cursor = x + HorizontalSpacing;
                lastLeafX = x;
                lastLeafHalfWidth = halfWidth;
                hasLastLeaf = true;
            }
        }
        else
        {
            var first = 0.0;
            var last = 0.0;
            for (var i = 0; i < children.Count; i++)
            {
                var childX = Place(graph, rootId, children[i].Id, id, depth + 1, expanded, visibleFilter, measures, nodeWidth,
                    ref cursor, ref lastLeafX, ref lastLeafHalfWidth, ref hasLastLeaf, entries, placed);
                if (i == 0) first = childX;
                last = childX;
            }

            x = (first + last) / 2;
        }

        entries.Add(new AtlasLayoutNode(id, parentId, x, depth * VerticalSpacing, depth));
        return x;
    }
}
