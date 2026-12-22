// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo.Atlas;

internal enum AtlasQueryStatus
{
    Success,
    Empty,
    Unsupported,
    Unavailable,
    Failed,
    Cancelled
}

internal sealed record AtlasSymbolLocation(string FilePath, int Line, int Character, string? Name = null, int EndLine = 0, int EndCharacter = 0, int SymbolKind = 0);

internal sealed record AtlasReferencesResult(AtlasQueryStatus Status, IReadOnlyList<AtlasSymbolLocation> Locations, string? Detail = null)
{
    public static AtlasReferencesResult Unavailable(string detail) => new(AtlasQueryStatus.Unavailable, [], detail);

    public static AtlasReferencesResult Unsupported(string detail) => new(AtlasQueryStatus.Unsupported, [], detail);

    public static AtlasReferencesResult Failed(string detail) => new(AtlasQueryStatus.Failed, [], detail);

    public static AtlasReferencesResult Empty { get; } = new(AtlasQueryStatus.Empty, []);
}

internal sealed record AtlasCallItem(
    string Name,
    int SymbolKind,
    string FilePath,
    int Line,
    int Character,
    int EndLine,
    int EndCharacter,
    int FromLine,
    int FromCharacter,
    JsonElement Raw);

internal sealed record AtlasCallResult(AtlasQueryStatus Status, IReadOnlyList<AtlasCallItem> Items, string? Detail = null)
{
    public static AtlasCallResult Empty { get; } = new(AtlasQueryStatus.Empty, []);
}

internal readonly record struct AtlasResolvedLocation(
    string FilePath,
    int Line,
    int Character,
    string Name,
    int SymbolKind,
    int EndLine,
    int EndCharacter,
    AtlasProvenance Provenance);

internal interface IAtlasRelationshipHost
{
    bool AnalysisAvailable { get; }

    bool Supports(string capability, string filePath);

    Task<AtlasReferencesResult> FindReferencesAsync(string filePath, int line, int character, bool includeDeclaration, CancellationToken cancellationToken);

    Task<AtlasReferencesResult> FindDefinitionAsync(string filePath, int line, int character, CancellationToken cancellationToken);

    Task<AtlasCallResult> PrepareCallHierarchyAsync(string filePath, int line, int character, CancellationToken cancellationToken);

    Task<AtlasCallResult> IncomingCallsAsync(AtlasCallItem item, CancellationToken cancellationToken);

    Task<AtlasCallResult> OutgoingCallsAsync(AtlasCallItem item, CancellationToken cancellationToken);
}

internal sealed class AtlasRelationshipService(IAtlasRelationshipHost host)
{
    public const string ReferencesCapability = "textDocument/references";

    public const string CallHierarchyCapability = "textDocument/prepareCallHierarchy";

    public bool CanFindReferences(string filePath) => host.AnalysisAvailable && host.Supports(ReferencesCapability, filePath);

    public bool CanFindCalls(string filePath) => host.AnalysisAvailable && host.Supports(CallHierarchyCapability, filePath);

    public async Task<AtlasReferencesResult> FindReferencesAsync(string filePath, int line, int character, bool includeDeclaration, CancellationToken cancellationToken)
    {
        if (!host.AnalysisAvailable) return AtlasReferencesResult.Unavailable("language services are off");
        if (!host.Supports(ReferencesCapability, filePath)) return AtlasReferencesResult.Unsupported(AtlasRelationshipText.ReferencesUnsupported);

        try
        {
            return await host.FindReferencesAsync(filePath, line, character, includeDeclaration, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new AtlasReferencesResult(AtlasQueryStatus.Cancelled, []);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas reference query failed for '{filePath}'", ex);
            return AtlasReferencesResult.Failed(AtlasRelationshipText.RequestFailed);
        }
    }

    public async Task<AtlasCallResult> FindCallersAsync(string filePath, int line, int character, CancellationToken cancellationToken) =>
        await FindCallsAsync(filePath, line, character, incoming: true, cancellationToken).ConfigureAwait(false);

    public async Task<AtlasCallResult> FindCallsAsync(string filePath, int line, int character, bool incoming, CancellationToken cancellationToken)
    {
        if (!host.AnalysisAvailable) return new AtlasCallResult(AtlasQueryStatus.Unavailable, [], "language services are off");
        if (!host.Supports(CallHierarchyCapability, filePath))
            return new AtlasCallResult(AtlasQueryStatus.Unsupported, [], AtlasRelationshipText.CallsUnsupported);

        try
        {
            var prepared = await host.PrepareCallHierarchyAsync(filePath, line, character, cancellationToken).ConfigureAwait(false);
            if (prepared.Status != AtlasQueryStatus.Success) return prepared;

            var results = new List<AtlasCallItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in prepared.Items.Take(AtlasRelationshipLimits.MaximumHierarchyRoots))
            {
                var callResult = incoming
                    ? await host.IncomingCallsAsync(item, cancellationToken).ConfigureAwait(false)
                    : await host.OutgoingCallsAsync(item, cancellationToken).ConfigureAwait(false);
                if (callResult.Status is AtlasQueryStatus.Failed or AtlasQueryStatus.Unavailable or AtlasQueryStatus.Unsupported)
                    return callResult;

                foreach (var call in callResult.Items)
                {
                    var key = string.Concat(call.FilePath, "\u001f", call.Line, "\u001f", call.Character, "\u001f", call.Name);
                    if (!seen.Add(key)) continue;
                    results.Add(call);
                }
            }

            return results.Count == 0
                ? AtlasCallResult.Empty
                : new AtlasCallResult(AtlasQueryStatus.Success, results);
        }
        catch (OperationCanceledException)
        {
            return new AtlasCallResult(AtlasQueryStatus.Cancelled, []);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas call hierarchy query failed for '{filePath}'", ex);
            return new AtlasCallResult(AtlasQueryStatus.Failed, [], AtlasRelationshipText.RequestFailed);
        }
    }
}

internal static class AtlasRelationshipLimits
{
    public const int MaximumHierarchyRoots = 4;

    public const int MaximumExpandedNodes = 80;

    public const int MaximumDepth = 2;

    public const int MaximumDependencySymbols = 16;

    public const int MaximumCodebaseMapIdentifiersPerFile = 32;

    public const int MaximumIdentifiersPerFile = 48;
}

internal static class AtlasRelationshipText
{
    public const string ReferencesUnsupported = "this file type has no reference support from the active language server";

    public const string CallsUnsupported = "this file type has no call hierarchy support from the active language server";

    public const string RequestFailed = "the language server request did not complete";

}

internal sealed class AtlasRelationshipCache<T> where T : class
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private readonly TimeSpan _ttl;

    public AtlasRelationshipCache(int capacity = 256, TimeSpan? ttl = null)
    {
        _capacity = Math.Max(1, capacity);
        _ttl = ttl ?? TimeSpan.FromMinutes(2);
    }

    public int Count => _entries.Count;

    public bool TryGet(string key, out T value)
    {
        value = null!;
        if (!_entries.TryGetValue(key, out var entry)) return false;
        if (DateTime.UtcNow - entry.StoredUtc > _ttl)
        {
            _entries.Remove(key);
            return false;
        }

        value = entry.Value;
        return true;
    }

    public void Set(string key, T value, string? filePath = null)
    {
        if (_entries.Count >= _capacity) TrimOldest();
        _entries[key] = new Entry(value, DateTime.UtcNow, filePath);
    }

    public int InvalidateFile(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return 0;

        var removed = 0;
        foreach (var pair in _entries.ToArray())
        {
            if (pair.Value.FilePath is null || !FileSystemPaths.Equals(pair.Value.FilePath, fullPath)) continue;
            _entries.Remove(pair.Key);
            removed++;
        }

        return removed;
    }

    public void Clear() => _entries.Clear();

    private void TrimOldest()
    {
        string? oldestKey = null;
        var oldest = DateTime.MaxValue;
        foreach (var pair in _entries)
        {
            if (pair.Value.StoredUtc >= oldest) continue;
            oldest = pair.Value.StoredUtc;
            oldestKey = pair.Key;
        }

        if (oldestKey is not null) _entries.Remove(oldestKey);
    }

    private sealed record Entry(T Value, DateTime StoredUtc, string? FilePath);
}

internal sealed class AtlasRelationshipPlan
{
    private readonly List<AtlasNode> _nodes = [];
    private readonly List<AtlasRelationship> _relationships = [];
    private readonly Dictionary<string, int> _relationshipIndexes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expand = new(StringComparer.Ordinal);
    private readonly HashSet<string> _created = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AtlasNode> _pending = new(StringComparer.Ordinal);

    public IReadOnlyList<AtlasNode> Nodes => _nodes;

    public IReadOnlyList<AtlasRelationship> Relationships => _relationships;

    public IReadOnlyCollection<string> ExpandIds => _expand;

    public IReadOnlyCollection<string> CreatedNodeIds => _created;

    public int CreatedNodeCount => _created.Count;

    public bool Contains(string sourceId, string targetId, AtlasRelationKind kind) =>
        _relationshipIndexes.ContainsKey(AtlasRelationship.RelationshipKey(sourceId, targetId, kind));

    public AtlasNode? ResolveSymbol(
        AtlasGraph graph,
        string? filePath,
        int line,
        int character,
        string name,
        int symbolKind,
        int endLine,
        int endCharacter,
        AtlasProvenance provenance)
    {
        if (graph is null || string.IsNullOrWhiteSpace(filePath)) return null;

        var fileId = AtlasIds.File(filePath);
        if (!graph.TryGetNode(fileId, out var fileNode) || fileNode.Kind != AtlasNodeKind.File) return null;

        if (graph.FindSymbolAt(fileId, line, character) is { } existing)
        {
            var refreshed = RefreshNode(existing, name, symbolKind, line, character, endLine, endCharacter, existing.Provenance);
            if (!ReferenceEquals(refreshed, existing)) graph.UpsertNode(refreshed);
            ExpandPath(graph, refreshed);
            return refreshed;
        }

        var id = AtlasIds.Symbol(filePath, $"rel:{line}:{character}");
        if (_pending.TryGetValue(id, out var pending))
        {
            var refreshed = RefreshNode(pending, name, symbolKind, line, character, endLine, endCharacter, provenance);
            if (!ReferenceEquals(refreshed, pending)) TrackNode(refreshed, isPending: true);
            ExpandPath(graph, refreshed);
            return refreshed;
        }

        if (graph.TryGetNode(id, out var known))
        {
            var refreshed = RefreshNode(known, name, symbolKind, line, character, endLine, endCharacter, provenance);
            if (!ReferenceEquals(refreshed, known)) TrackNode(refreshed, isPending: false);
            ExpandPath(graph, refreshed);
            return refreshed;
        }

        var container = graph.FindContainingSymbol(fileId, line, character) ?? graph.FindSymbolAt(fileId, line, character);
        var parentId = container?.Id ?? fileId;
        var depth = container is not null ? container.Depth + 1 : fileNode.Depth + 1;
        var node = new AtlasNode(
            id,
            AtlasNodeKind.Symbol,
            string.IsNullOrWhiteSpace(name) ? "symbol" : name,
            filePath,
            parentId,
            depth,
            SymbolKind: symbolKind,
            Line: Math.Max(0, line),
            Character: Math.Max(0, character),
            EndLine: Math.Max(endLine, line),
            EndCharacter: Math.Max(endCharacter, character),
            Provenance: provenance);

        _pending[id] = node;
        _nodes.Add(node);
        _created.Add(id);
        ExpandPath(graph, node);
        return node;
    }

    private static AtlasNode RefreshNode(
        AtlasNode node,
        string name,
        int symbolKind,
        int line,
        int character,
        int endLine,
        int endCharacter,
        AtlasProvenance provenance)
    {
        var label = string.IsNullOrWhiteSpace(name) ? node.Label : name;
        var normalizedEndLine = Math.Max(endLine, line);
        var normalizedEndCharacter = Math.Max(endCharacter, character);
        if (string.Equals(node.Label, label, StringComparison.Ordinal) &&
            (symbolKind == 0 || node.SymbolKind == symbolKind) &&
            node.EndLine == normalizedEndLine &&
            node.EndCharacter == normalizedEndCharacter)
            return node;

        return node with
        {
            Label = label,
            SymbolKind = symbolKind == 0 ? node.SymbolKind : symbolKind,
            EndLine = normalizedEndLine,
            EndCharacter = normalizedEndCharacter,
            Provenance = provenance
        };
    }

    private void TrackNode(AtlasNode node, bool isPending)
    {
        if (isPending) _pending[node.Id] = node;
        for (var index = 0; index < _nodes.Count; index++)
        {
            if (!string.Equals(_nodes[index].Id, node.Id, StringComparison.Ordinal)) continue;
            _nodes[index] = node;
            return;
        }

        _nodes.Add(node);
    }

    public void AddRelationship(AtlasRelationship relationship)
    {
        if (relationship is null) return;
        if (string.Equals(relationship.SourceId, relationship.TargetId, StringComparison.Ordinal)) return;

        var key = relationship.Key;
        if (_relationshipIndexes.TryGetValue(key, out var index))
        {
            _relationships[index] = _relationships[index].Merge(relationship);
            return;
        }

        _relationshipIndexes[key] = _relationships.Count;
        _relationships.Add(relationship);
    }

    public int Apply(AtlasGraph graph)
    {
        if (graph is null) return 0;

        foreach (var node in _nodes)
            graph.UpsertNode(node);

        var added = 0;
        foreach (var relationship in _relationships)
            if (graph.SetRelationship(relationship.ToEdge(), relationship))
                added++;

        return added;
    }

    private void ExpandPath(AtlasGraph graph, AtlasNode node)
    {
        var current = node;
        for (var guard = 0; guard < 64; guard++)
        {
            if (string.IsNullOrEmpty(current.ParentId)) break;
            if (!graph.TryGetNode(current.ParentId, out var parent) && !_pending.TryGetValue(current.ParentId!, out parent)) break;
            if (parent.Kind is AtlasNodeKind.Folder or AtlasNodeKind.File) _expand.Add(parent.Id);
            current = parent;
        }
    }
}

internal static class AtlasRelationshipParsing
{
    public static IReadOnlyList<AtlasSymbolLocation> ParseLocations(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array) return [];

        var locations = new List<AtlasSymbolLocation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in result.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) continue;

            var rawUri = element.TryGetProperty("uri", out var uri) ? uri.GetString()
                : element.TryGetProperty("targetUri", out var targetUri) ? targetUri.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(rawUri)) continue;

            var range = element.TryGetProperty("range", out var directRange) ? directRange
                : element.TryGetProperty("targetSelectionRange", out var selectionRange) ? selectionRange
                : element.TryGetProperty("targetRange", out var targetRange) ? targetRange
                : default;
            if (range.ValueKind != JsonValueKind.Object) continue;

            var filePath = UriToPath(rawUri!);
            if (string.IsNullOrWhiteSpace(filePath)) continue;

            if (!TryReadPosition(range, "start", out var line, out var character)) continue;
            if (!TryReadPosition(range, "end", out var endLine, out var endCharacter))
            {
                endLine = line;
                endCharacter = character;
            }

            var key = string.Concat(filePath, "\u001f", line, "\u001f", character);
            if (!seen.Add(key)) continue;

            locations.Add(new AtlasSymbolLocation(filePath, line, character, null, endLine, endCharacter));
        }

        return locations;
    }

    public static IReadOnlyList<AtlasCallItem> ParseCallItems(JsonElement result, bool incoming)
    {
        if (result.ValueKind != JsonValueKind.Array) return [];

        var items = new List<AtlasCallItem>();
        foreach (var element in result.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) continue;

            var holder = element;
            var fromLine = 0;
            var fromCharacter = 0;
            JsonElement fromElement = default;
            JsonElement toElement = default;
            var hasFrom = element.TryGetProperty("from", out fromElement);
            var hasTo = !hasFrom && element.TryGetProperty("to", out toElement);
            if (hasFrom || hasTo)
            {
                holder = hasFrom ? fromElement : toElement;
                if (element.TryGetProperty("fromRanges", out var ranges) && ranges.ValueKind == JsonValueKind.Array)
                {
                    foreach (var fromRange in ranges.EnumerateArray())
                    {
                        if (!TryReadPosition(fromRange, "start", out fromLine, out fromCharacter)) continue;
                        break;
                    }
                }
            }

            if (holder.ValueKind != JsonValueKind.Object) continue;

            var name = holder.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var uri = holder.TryGetProperty("uri", out var uriElement) ? uriElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(uri)) continue;

            var filePath = UriToPath(uri!);
            if (string.IsNullOrWhiteSpace(filePath)) continue;

            var kind = holder.TryGetProperty("kind", out var kindElement) && kindElement.TryGetInt32(out var parsedKind)
                ? parsedKind
                : 0;

            var range = holder.TryGetProperty("selectionRange", out var selection)
                ? selection
                : holder.TryGetProperty("range", out var fullRange) ? fullRange : default;
            if (!TryReadPosition(range, "start", out var line, out var character)) continue;
            if (!TryReadPosition(range, "end", out var endLine, out var endCharacter))
            {
                endLine = line;
                endCharacter = character;
            }

            items.Add(new AtlasCallItem(name!, kind, filePath, line, character, endLine, endCharacter, fromLine, fromCharacter, holder.Clone()));
        }

        return items;
    }

    public static string? UriToPath(string uri)
    {
        try
        {
            return FileUriToPath(uri);
        }
        catch
        {
            return null;
        }
    }

    private static string FileUriToPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return string.Empty;
        if (!parsed.IsFile) return string.Empty;
        return parsed.LocalPath;
    }

    private static bool TryReadPosition(JsonElement range, string property, out int line, out int character)
    {
        line = 0;
        character = 0;
        if (range.ValueKind != JsonValueKind.Object) return false;
        if (!range.TryGetProperty(property, out var position) || position.ValueKind != JsonValueKind.Object) return false;

        if (position.TryGetProperty("line", out var lineElement) && lineElement.TryGetInt32(out var parsedLine))
            line = Math.Max(0, parsedLine);

        if (position.TryGetProperty("character", out var characterElement) && characterElement.TryGetInt32(out var parsedCharacter))
            character = Math.Max(0, parsedCharacter);

        return true;
    }
}

internal static class AtlasRelationshipLabels
{
    public static string Detail(AtlasGraph graph, AtlasRelationship relationship, bool outgoing)
    {
        var otherId = outgoing ? relationship.TargetId : relationship.SourceId;
        var other = AtlasStateGuard.FindNode(graph, otherId);
        var detail = other switch
        {
            { Kind: AtlasNodeKind.Symbol } symbol => DescribeSymbolLocation(symbol),
            { Kind: AtlasNodeKind.File } file => file.FullPath ?? file.Label,
            _ => other?.Label ?? string.Empty
        };
        if (string.IsNullOrEmpty(detail)) return string.Empty;
        if (relationship.Occurrences <= 1) return detail;

        return $"{detail} - {relationship.Occurrences} uses";
    }

    private static string DescribeSymbolLocation(AtlasNode symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol.FullPath))
            return $"{AtlasSymbolKinds.Label(symbol.SymbolKind)} at line {symbol.Line + 1}";

        return $"{System.IO.Path.GetFileName(symbol.FullPath)} line {symbol.Line + 1}";
    }
}
