// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Kodo.Atlas;

internal enum AtlasNodeKind
{
    Folder,
    File,
    Symbol
}

internal enum AtlasEdgeKind
{
    Contains,
    Declares,
    References,
    Calls,
    DependsOn
}

internal enum AtlasProvenance
{
    Structural,
    LanguageServer,
    Analyzer
}

internal sealed record AtlasNode(
    string Id,
    AtlasNodeKind Kind,
    string Label,
    string? FullPath,
    string? ParentId,
    int Depth = 0,
    int SymbolKind = 0,
    int Line = 0,
    int Character = 0,
    int EndLine = 0,
    int EndCharacter = 0,
    AtlasProvenance Provenance = AtlasProvenance.Structural)
{
    public bool HasSourceRange => Kind == AtlasNodeKind.Symbol;
}

internal sealed record AtlasEdge(string SourceId, string TargetId, AtlasEdgeKind Kind, AtlasProvenance Provenance);

internal static class AtlasIds
{
    public static string Directory(string fullPath) => "dir:" + Normalize(fullPath);

    public static string File(string fullPath) => "file:" + Normalize(fullPath);

    public static string Symbol(string filePath, string symbolPath) => "sym:" + Normalize(filePath) + "#" + symbolPath;

    private static string Normalize(string path) => path.Replace('\\', '/');
}

internal sealed class AtlasGraph
{
    private readonly Dictionary<string, AtlasNode> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _children = new(StringComparer.Ordinal);
    private readonly HashSet<AtlasEdge> _relationships = [];
    private readonly Dictionary<string, AtlasRelationship> _relationshipData = new(StringComparer.Ordinal);
    private int _folderCount;
    private int _fileCount;
    private int _symbolCount;

    public IReadOnlyDictionary<string, AtlasNode> Nodes => _nodes;

    public IReadOnlyCollection<AtlasRelationship> Relationships => _relationshipData.Values;

    public int RelationshipCount => _relationshipData.Count;

    public int NodeCount => _nodes.Count;

    public int FolderCount => _folderCount;

    public int FileCount => _fileCount;

    public int SymbolCount => _symbolCount;

    public IEnumerable<AtlasEdge> Edges
    {
        get
        {
            foreach (var node in _nodes.Values)
                if (!string.IsNullOrEmpty(node.ParentId))
                    yield return new AtlasEdge(node.ParentId!, node.Id, AtlasEdgeKind.Contains, AtlasProvenance.Structural);
            foreach (var edge in _relationships)
                yield return edge;
        }
    }

    public void Clear()
    {
        _nodes.Clear();
        _children.Clear();
        _relationships.Clear();
        _relationshipData.Clear();
        _folderCount = 0;
        _fileCount = 0;
        _symbolCount = 0;
    }

    public bool TryGetNode(string? id, out AtlasNode node)
    {
        if (string.IsNullOrEmpty(id))
        {
            node = null!;
            return false;
        }

        return _nodes.TryGetValue(id, out node!);
    }

    public void UpsertNode(AtlasNode node)
    {
        if (_nodes.TryGetValue(node.Id, out var existing))
        {
            if (existing.Kind != node.Kind)
            {
                AdjustKindCount(existing.Kind, -1);
                AdjustKindCount(node.Kind, 1);
            }

            if (!string.Equals(existing.ParentId, node.ParentId, StringComparison.Ordinal))
            {
                DetachFromParent(existing.ParentId, node.Id);
                AttachToParent(node.ParentId, node.Id);
            }
        }
        else
        {
            AdjustKindCount(node.Kind, 1);
            AttachToParent(node.ParentId, node.Id);
        }

        _nodes[node.Id] = node;
    }

    public int RemoveSubtree(string id)
    {
        if (!_nodes.ContainsKey(id)) return 0;

        var pending = new Stack<string>();
        var collected = new List<string>();
        pending.Push(id);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!_nodes.ContainsKey(current)) continue;
            collected.Add(current);
            if (!_children.TryGetValue(current, out var children)) continue;
            foreach (var child in children) pending.Push(child);
        }

        foreach (var nodeId in collected)
        {
            if (_nodes.Remove(nodeId, out var node))
            {
                AdjustKindCount(node.Kind, -1);
                DetachFromParent(node.ParentId, nodeId);
            }

            _children.Remove(nodeId);
        }

        _relationships.RemoveWhere(edge => !_nodes.ContainsKey(edge.SourceId) || !_nodes.ContainsKey(edge.TargetId));
        PruneRelationshipData();
        return collected.Count;
    }

    public bool AddRelationship(AtlasEdge edge) => AddRelationship(edge, null);

    public bool AddRelationship(AtlasEdge edge, AtlasRelationship? data)
    {
        if (edge.Kind == AtlasEdgeKind.Contains) return false;
        if (string.Equals(edge.SourceId, edge.TargetId, StringComparison.Ordinal)) return false;
        if (!_nodes.ContainsKey(edge.SourceId) || !_nodes.ContainsKey(edge.TargetId)) return false;

        var relationship = data ?? new AtlasRelationship(edge.SourceId, edge.TargetId, AtlasRelationKinds.FromEdgeKind(edge.Kind), edge.Provenance);
        if (!AtlasRelationKinds.IsSemantic(edge.Kind)) return false;

        if (_relationshipData.TryGetValue(relationship.Key, out var existing))
        {
            _relationshipData[relationship.Key] = existing.Merge(relationship);
            return false;
        }

        _relationshipData[relationship.Key] = relationship;
        return _relationships.Add(edge);
    }

    public bool SetRelationship(AtlasEdge edge, AtlasRelationship? data)
    {
        if (edge.Kind == AtlasEdgeKind.Contains) return false;
        if (string.Equals(edge.SourceId, edge.TargetId, StringComparison.Ordinal)) return false;
        if (!_nodes.ContainsKey(edge.SourceId) || !_nodes.ContainsKey(edge.TargetId)) return false;
        if (!AtlasRelationKinds.IsSemantic(edge.Kind)) return false;

        var relationship = data ?? new AtlasRelationship(edge.SourceId, edge.TargetId, AtlasRelationKinds.FromEdgeKind(edge.Kind), edge.Provenance);
        var isNew = !_relationshipData.ContainsKey(relationship.Key);
        _relationshipData[relationship.Key] = relationship;
        return isNew && _relationships.Add(edge);
    }

    public IReadOnlyList<AtlasRelationship> GetRelationships(string? id)
    {
        if (string.IsNullOrEmpty(id)) return [];

        var results = new List<AtlasRelationship>();
        foreach (var relationship in _relationshipData.Values)
            if (string.Equals(relationship.SourceId, id, StringComparison.Ordinal) ||
                string.Equals(relationship.TargetId, id, StringComparison.Ordinal))
                results.Add(relationship);

        return results;
    }

    public int RemoveRelationshipsForFile(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return 0;

        var removed = 0;
        foreach (var relationship in _relationshipData.Values.ToArray())
        {
            var touchesFile = AtlasRelationshipTouchesFile(relationship, fullPath!);
            if (!touchesFile) continue;

            _relationshipData.Remove(relationship.Key);
            _relationships.RemoveWhere(edge => string.Equals(edge.SourceId, relationship.SourceId, StringComparison.Ordinal) &&
                                               string.Equals(edge.TargetId, relationship.TargetId, StringComparison.Ordinal) &&
                                               AtlasRelationKinds.FromEdgeKind(edge.Kind) == relationship.Kind);
            removed++;
        }

        return removed;
    }

    private bool AtlasRelationshipTouchesFile(AtlasRelationship relationship, string fullPath) =>
        (!string.IsNullOrEmpty(relationship.SourceFile) && FileSystemPaths.Equals(relationship.SourceFile, fullPath)) ||
        (!string.IsNullOrEmpty(relationship.TargetFile) && FileSystemPaths.Equals(relationship.TargetFile, fullPath)) ||
        NodeTouchesFile(relationship.SourceId, fullPath) ||
        NodeTouchesFile(relationship.TargetId, fullPath);

    private bool NodeTouchesFile(string nodeId, string fullPath) =>
        _nodes.TryGetValue(nodeId, out var node) && !string.IsNullOrEmpty(node.FullPath) && FileSystemPaths.Equals(node.FullPath, fullPath);

    private void PruneRelationshipData()
    {
        if (_relationshipData.Count == 0) return;

        foreach (var relationship in _relationshipData.Values.ToArray())
            if (!_nodes.ContainsKey(relationship.SourceId) || !_nodes.ContainsKey(relationship.TargetId))
                _relationshipData.Remove(relationship.Key);
    }

    public void RemoveAllRelationships()
    {
        _relationships.Clear();
        _relationshipData.Clear();
    }

    public int RemoveRelationshipsFrom(string sourceId) => RemoveRelationshipsWhere(edge => string.Equals(edge.SourceId, sourceId, StringComparison.Ordinal));

    public int RemoveRelationshipsTo(string targetId) => RemoveRelationshipsWhere(edge => string.Equals(edge.TargetId, targetId, StringComparison.Ordinal));

    private int RemoveRelationshipsWhere(Predicate<AtlasEdge> predicate)
    {
        var removed = _relationships.RemoveWhere(predicate);
        if (removed > 0) PruneRelationshipData();
        return removed;
    }

    public bool HasChildren(string? id) =>
        !string.IsNullOrEmpty(id) && _children.TryGetValue(id, out var childIds) && childIds.Count > 0;

    public AtlasNode? FindContainingSymbol(string fileId, int line, int character)
    {
        if (!_nodes.ContainsKey(fileId)) return null;

        AtlasNode? best = null;
        foreach (var child in GetChildren(fileId))
        {
            if (child.Kind != AtlasNodeKind.Symbol) continue;
            if (child.Line > line || (child.EndLine > 0 && child.EndLine < line)) continue;
            if (child.Line == line && child.Character > character) continue;
            if (best is null || child.Line > best.Line || (child.Line == best.Line && child.Character > best.Character))
                best = child;
        }

        return best;
    }

    public AtlasNode? FindSymbolAt(string fileId, int line, int character)
    {
        if (!_nodes.ContainsKey(fileId)) return null;
        return FindSymbolAtCore(fileId, line, character, depth: 0);
    }

    private AtlasNode? FindSymbolAtCore(string parentId, int line, int character, int depth)
    {
        if (depth > 64) return null;

        foreach (var child in GetChildren(parentId))
        {
            if (child.Kind != AtlasNodeKind.Symbol) continue;
            if (child.Line == line && child.Character == character) return child;

            if (child.Line <= line && child.EndLine >= line)
                if (FindSymbolAtCore(child.Id, line, character, depth + 1) is { } nested)
                    return nested;
        }

        return null;
    }

    public int CountFilesWithSymbols()
    {
        var count = 0;
        foreach (var node in _nodes.Values)
            if (node.Kind == AtlasNodeKind.File && HasChildren(node.Id))
                count++;

        return count;
    }

    public IReadOnlyList<AtlasNode> GetChildren(string? id)
    {
        if (string.IsNullOrEmpty(id) || !_children.TryGetValue(id, out var childIds) || childIds.Count == 0)
            return [];

        var children = new List<AtlasNode>(childIds.Count);
        foreach (var childId in childIds)
            if (_nodes.TryGetValue(childId, out var child))
                children.Add(child);

        children.Sort(CompareChildren);
        return children;
    }

    private static int CompareChildren(AtlasNode? x, AtlasNode? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        var kindComparison = ((int)x.Kind).CompareTo((int)y.Kind);
        if (kindComparison != 0) return kindComparison;

        var labelComparison = NaturalSortComparer.OrdinalIgnoreCase.Compare(x.Label, y.Label);
        return labelComparison != 0 ? labelComparison : string.CompareOrdinal(x.Id, y.Id);
    }

    private void AttachToParent(string? parentId, string childId)
    {
        if (string.IsNullOrEmpty(parentId)) return;
        if (!_children.TryGetValue(parentId, out var children))
        {
            children = [];
            _children[parentId] = children;
        }

        if (!children.Contains(childId, StringComparer.Ordinal))
            children.Add(childId);
    }

    private void DetachFromParent(string? parentId, string childId)
    {
        if (string.IsNullOrEmpty(parentId)) return;
        if (!_children.TryGetValue(parentId, out var children)) return;
        children.RemoveAll(candidate => string.Equals(candidate, childId, StringComparison.Ordinal));
        if (children.Count == 0) _children.Remove(parentId);
    }

    private void AdjustKindCount(AtlasNodeKind kind, int delta)
    {
        switch (kind)
        {
            case AtlasNodeKind.Folder:
                _folderCount += delta;
                break;
            case AtlasNodeKind.File:
                _fileCount += delta;
                break;
            case AtlasNodeKind.Symbol:
                _symbolCount += delta;
                break;
        }
    }
}
