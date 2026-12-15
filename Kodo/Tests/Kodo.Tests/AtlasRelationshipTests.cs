// Licensed under the GNU GPL-v3.0
using Avalonia;
using Kodo.Atlas;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

internal sealed class AtlasRelationshipGraphFixture
{
    public AtlasGraph Graph { get; } = new();

    public string RootId { get; } = AtlasIds.Directory("root");

    public string FileAId { get; } = AtlasIds.File("root/a.cs");

    public string FileBId { get; } = AtlasIds.File("root/b.cs");

    public AtlasRelationshipGraphFixture()
    {
        Graph.UpsertNode(new AtlasNode(RootId, AtlasNodeKind.Folder, "root", "root", null));
        Graph.UpsertNode(new AtlasNode(FileAId, AtlasNodeKind.File, "a.cs", "root/a.cs", RootId, 1));
        Graph.UpsertNode(new AtlasNode(FileBId, AtlasNodeKind.File, "b.cs", "root/b.cs", RootId, 1));
    }

    public AtlasNode AddSymbol(string fileId, string filePath, string name, int line, int character, int endLine = 0, int endCharacter = 0, string? parentId = null, int symbolPathIndex = 0)
    {
        var id = AtlasIds.Symbol(filePath, $"{symbolPathIndex}:{name}");
        var node = new AtlasNode(
            id,
            AtlasNodeKind.Symbol,
            name,
            filePath,
            parentId ?? fileId,
            parentId is null ? 2 : 3,
            SymbolKind: 6,
            Line: line,
            Character: character,
            EndLine: endLine,
            EndCharacter: endCharacter,
            Provenance: AtlasProvenance.LanguageServer);
        Graph.UpsertNode(node);
        return node;
    }
}

public sealed class AtlasRelationshipModelTests
{
    [Fact]
    public void AddRelationship_KeepsDirectionAndMergesDuplicates()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var caller = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "Caller", 3, 4);
        var callee = fixture.AddSymbol(fixture.FileBId, "root/b.cs", "Callee", 8, 2);

        var edge = new AtlasRelationship(caller.Id, callee.Id, AtlasRelationKind.Calls, AtlasProvenance.LanguageServer, "root/a.cs", 3, 4, "root/b.cs", 8, 2, Revision: 1);
        Assert.True(fixture.Graph.AddRelationship(edge.ToEdge(), edge));
        Assert.False(fixture.Graph.AddRelationship(edge.ToEdge(), edge with { Revision = 2 }));

        var stored = Assert.Single(fixture.Graph.Relationships);
        Assert.Equal(caller.Id, stored.SourceId);
        Assert.Equal(callee.Id, stored.TargetId);
        Assert.Equal(AtlasRelationKind.Calls, stored.Kind);
        Assert.Equal(2, stored.Occurrences);
        Assert.Equal(2, stored.Revision);
        Assert.Single(fixture.Graph.GetRelationships(callee.Id));
        Assert.Equal(caller.Id, fixture.Graph.GetRelationships(callee.Id)[0].SourceId);
    }

    [Fact]
    public void AddRelationship_RejectsSelfEdgesAndMissingEndpoints()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var symbol = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "Self", 1, 1);

        Assert.False(fixture.Graph.AddRelationship(new AtlasEdge(symbol.Id, symbol.Id, AtlasEdgeKind.Calls, AtlasProvenance.LanguageServer)));
        Assert.False(fixture.Graph.AddRelationship(new AtlasEdge(symbol.Id, "sym:missing", AtlasEdgeKind.Calls, AtlasProvenance.LanguageServer)));
        Assert.Equal(0, fixture.Graph.RelationshipCount);
    }

    [Fact]
    public void RemoveSubtree_PrunesRelationshipsThatLoseAnEndpoint()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var caller = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "Caller", 3, 4);
        var callee = fixture.AddSymbol(fixture.FileBId, "root/b.cs", "Callee", 8, 2);
        fixture.Graph.AddRelationship(new AtlasEdge(caller.Id, callee.Id, AtlasEdgeKind.Calls, AtlasProvenance.LanguageServer));

        fixture.Graph.RemoveSubtree(callee.Id);

        Assert.Equal(0, fixture.Graph.RelationshipCount);
        Assert.Empty(fixture.Graph.GetRelationships(caller.Id));
    }

    [Fact]
    public void RemoveRelationshipsForFile_RemovesIncomingAndOutgoingEdges()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var a = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "A", 1, 1);
        var b = fixture.AddSymbol(fixture.FileBId, "root/b.cs", "B", 2, 2);
        fixture.Graph.AddRelationship(new AtlasEdge(a.Id, b.Id, AtlasEdgeKind.Calls, AtlasProvenance.LanguageServer));
        fixture.Graph.AddRelationship(new AtlasEdge(b.Id, a.Id, AtlasEdgeKind.References, AtlasProvenance.LanguageServer));

        Assert.Equal(2, fixture.Graph.RemoveRelationshipsForFile("root/b.cs"));
        Assert.Equal(0, fixture.Graph.RelationshipCount);
        Assert.Equal(0, fixture.Graph.RemoveRelationshipsForFile("root/b.cs"));
    }

    [Fact]
    public void GetRelationships_KeepsBothDirectionsSeparate()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var a = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "A", 1, 1);
        var b = fixture.AddSymbol(fixture.FileBId, "root/b.cs", "B", 2, 2);
        fixture.Graph.AddRelationship(new AtlasEdge(a.Id, b.Id, AtlasEdgeKind.References, AtlasProvenance.LanguageServer));
        fixture.Graph.AddRelationship(new AtlasEdge(b.Id, a.Id, AtlasEdgeKind.References, AtlasProvenance.LanguageServer));

        Assert.Equal(2, fixture.Graph.RelationshipCount);
        Assert.Equal(2, fixture.Graph.GetRelationships(a.Id).Count);
        Assert.Equal(2, fixture.Graph.GetRelationships(b.Id).Count);
    }

    [Fact]
    public void RemoveAllRelationships_KeepsStructuralNodes()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var a = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "A", 1, 1);
        var b = fixture.AddSymbol(fixture.FileBId, "root/b.cs", "B", 2, 2);
        fixture.Graph.AddRelationship(new AtlasEdge(a.Id, b.Id, AtlasEdgeKind.DependsOn, AtlasProvenance.LanguageServer));

        fixture.Graph.RemoveAllRelationships();

        Assert.Equal(0, fixture.Graph.RelationshipCount);
        Assert.Equal(2, fixture.Graph.SymbolCount);
        Assert.True(fixture.Graph.TryGetNode(a.Id, out _));
    }

    [Fact]
    public void RelationshipFilter_HidesOnlyTheChosenKind()
    {
        var filter = new AtlasRelationshipFilter(true, true, false, true);

        Assert.False(filter.IsVisible(AtlasRelationKind.Calls));
        Assert.True(filter.IsVisible(AtlasRelationKind.References));
        Assert.True(filter.IsVisible(AtlasRelationKind.DependsOn));
        Assert.True(filter.IsVisible(AtlasEdgeKind.Contains));
        Assert.Equal(1, filter.HiddenCount);
        Assert.True(filter.With(AtlasRelationKind.Calls, true).IsEverythingVisible);
    }

    [Fact]
    public void Labels_UseDirectionWordForIncomingEdges()
    {
        Assert.Equal("Calls", AtlasRelationKinds.Label(AtlasRelationKind.Calls, outgoing: true));
        Assert.Equal("Called by", AtlasRelationKinds.Label(AtlasRelationKind.Calls, outgoing: false));
        Assert.Equal("References", AtlasRelationKinds.Label(AtlasRelationKind.References, outgoing: true));
        Assert.Equal("Referenced by", AtlasRelationKinds.Label(AtlasRelationKind.References, outgoing: false));
        Assert.Equal("Depends on", AtlasRelationKinds.Label(AtlasRelationKind.DependsOn, outgoing: true));
    }
}

public sealed class AtlasRelationshipPlanTests
{
    [Fact]
    public void ResolveSymbol_ReusesSymbolLoadedByPhaseOne()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var loaded = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "Loaded", 12, 6);

        var plan = new AtlasRelationshipPlan();
        var resolved = plan.ResolveSymbol(fixture.Graph, "root/a.cs", 12, 6, "Loaded", 6, 14, 12, AtlasProvenance.LanguageServer);

        Assert.NotNull(resolved);
        Assert.Equal(loaded.Id, resolved!.Id);
        Assert.Empty(plan.CreatedNodeIds);
    }

    [Fact]
    public void ResolveSymbol_CreatesDifferentNodesForSameNameInDifferentFiles()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var plan = new AtlasRelationshipPlan();

        var first = plan.ResolveSymbol(fixture.Graph, "root/a.cs", 4, 2, "Save", 6, 6, 8, AtlasProvenance.LanguageServer);
        var second = plan.ResolveSymbol(fixture.Graph, "root/b.cs", 4, 2, "Save", 6, 6, 8, AtlasProvenance.LanguageServer);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.Id, second!.Id);
        Assert.Equal(2, plan.CreatedNodeIds.Count);
        plan.Apply(fixture.Graph);
        Assert.Equal(2, fixture.Graph.SymbolCount);
    }

    [Fact]
    public void ResolveSymbol_AttachesNodeToItsFileAndExpandsAncestors()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var plan = new AtlasRelationshipPlan();

        var node = plan.ResolveSymbol(fixture.Graph, "root/b.cs", 20, 4, "Helper", 12, 22, 10, AtlasProvenance.LanguageServer);
        plan.Apply(fixture.Graph);

        Assert.NotNull(node);
        Assert.Equal(fixture.FileBId, node!.ParentId);
        Assert.Contains(fixture.FileBId, plan.ExpandIds);
        Assert.Contains(fixture.RootId, plan.ExpandIds);
        Assert.Equal(1, fixture.Graph.SymbolCount);
    }

    [Fact]
    public void ResolveSymbol_UsesContainingSymbolAsParent()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var container = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "Worker", 1, 0, endLine: 40, endCharacter: 0);
        var plan = new AtlasRelationshipPlan();

        var node = plan.ResolveSymbol(fixture.Graph, "root/a.cs", 12, 4, "Inner", 6, 13, 9, AtlasProvenance.LanguageServer);

        Assert.NotNull(node);
        Assert.Equal(container.Id, node!.ParentId);
    }

    [Fact]
    public void ResolveSymbol_ReusesTheNodeWhenTheNameChangesAtTheSamePosition()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var first = new AtlasRelationshipPlan();
        var before = first.ResolveSymbol(fixture.Graph, "root/a.cs", 7, 3, "Before", 6, 7, 9, AtlasProvenance.LanguageServer);
        first.Apply(fixture.Graph);

        var second = new AtlasRelationshipPlan();
        var after = second.ResolveSymbol(fixture.Graph, "root/a.cs", 7, 3, "After", 6, 7, 12, AtlasProvenance.LanguageServer);
        second.Apply(fixture.Graph);

        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equal(before!.Id, after!.Id);
        Assert.Empty(second.CreatedNodeIds);
        Assert.Equal(1, fixture.Graph.SymbolCount);
        Assert.Equal("After", fixture.Graph.Nodes[after.Id].Label);
    }

    [Fact]
    public void ResolveSymbol_ReturnsTheSameNodeForRepeatedLocations()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var plan = new AtlasRelationshipPlan();

        var first = plan.ResolveSymbol(fixture.Graph, "root/b.cs", 9, 2, "Same", 6, 9, 4, AtlasProvenance.LanguageServer);
        var second = plan.ResolveSymbol(fixture.Graph, "root/b.cs", 9, 2, "Same", 6, 9, 4, AtlasProvenance.LanguageServer);

        Assert.Same(first, second);
        Assert.Single(plan.Nodes);
        Assert.Single(plan.CreatedNodeIds);
    }

    [Fact]
    public void ResolveSymbol_RejectsFilesOutsideTheMap()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var plan = new AtlasRelationshipPlan();

        var node = plan.ResolveSymbol(fixture.Graph, "elsewhere/c.cs", 1, 1, "Other", 6, 1, 5, AtlasProvenance.LanguageServer);

        Assert.Null(node);
        Assert.Empty(plan.Nodes);
    }

    [Fact]
    public void AddRelationship_DeduplicatesWithinOnePlan()
    {
        var fixture = new AtlasRelationshipGraphFixture();
        var source = fixture.AddSymbol(fixture.FileAId, "root/a.cs", "Source", 1, 1);
        var target = fixture.AddSymbol(fixture.FileBId, "root/b.cs", "Target", 2, 2);
        var plan = new AtlasRelationshipPlan();

        plan.AddRelationship(new AtlasRelationship(source.Id, target.Id, AtlasRelationKind.References, AtlasProvenance.LanguageServer, Occurrences: 1));
        plan.AddRelationship(new AtlasRelationship(source.Id, target.Id, AtlasRelationKind.References, AtlasProvenance.LanguageServer, Occurrences: 1));
        plan.Apply(fixture.Graph);

        var stored = Assert.Single(fixture.Graph.Relationships);
        Assert.Equal(2, stored.Occurrences);
    }
}

public sealed class AtlasRelationshipParsingTests
{
    [Fact]
    public void ParseLocations_ReadsLocationsAndLocationLinksAndDropsDuplicates()
    {
        var json = """
        [
          { "uri": "file:///C:/project/a.cs", "range": { "start": { "line": 3, "character": 4 }, "end": { "line": 3, "character": 9 } } },
          { "uri": "file:///C:/project/a.cs", "range": { "start": { "line": 3, "character": 4 }, "end": { "line": 3, "character": 9 } } },
          { "targetUri": "file:///C:/project/b.cs", "targetSelectionRange": { "start": { "line": 7, "character": 1 }, "end": { "line": 7, "character": 3 } } },
          { "range": { "start": { "line": 1, "character": 1 }, "end": { "line": 1, "character": 2 } } }
        ]
        """;

        using var document = JsonDocument.Parse(json);
        var locations = AtlasRelationshipParsing.ParseLocations(document.RootElement);

        Assert.Equal(2, locations.Count);
        Assert.Equal(3, locations[0].Line);
        Assert.Equal(4, locations[0].Character);
        Assert.Equal(7, locations[1].Line);
        Assert.Contains("b.cs", locations[1].FilePath);
    }

    [Fact]
    public void ParseCallItems_ReadsIncomingCallerAndCallSite()
    {
        var json = """
        [
          {
            "from": { "name": "Caller", "kind": 12, "uri": "file:///C:/project/a.cs",
              "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 9, "character": 0 } },
              "selectionRange": { "start": { "line": 2, "character": 6 }, "end": { "line": 2, "character": 12 } } },
            "fromRanges": [ { "start": { "line": 5, "character": 4 }, "end": { "line": 5, "character": 10 } } ]
          }
        ]
        """;

        using var document = JsonDocument.Parse(json);
        var items = AtlasRelationshipParsing.ParseCallItems(document.RootElement, incoming: true);

        var item = Assert.Single(items);
        Assert.Equal("Caller", item.Name);
        Assert.Equal(2, item.Line);
        Assert.Equal(6, item.Character);
        Assert.Equal(5, item.FromLine);
        Assert.Equal(4, item.FromCharacter);
        Assert.Contains("a.cs", item.FilePath);
    }

    [Fact]
    public void ParseCallItems_ReadsOutgoingCallee()
    {
        var json = """
        [
          {
            "to": { "name": "Callee", "kind": 6, "uri": "file:///C:/project/b.cs",
              "range": { "start": { "line": 4, "character": 0 }, "end": { "line": 8, "character": 0 } },
              "selectionRange": { "start": { "line": 4, "character": 8 }, "end": { "line": 4, "character": 14 } } },
            "fromRanges": [ { "start": { "line": 3, "character": 2 }, "end": { "line": 3, "character": 8 } } ]
          }
        ]
        """;

        using var document = JsonDocument.Parse(json);
        var item = Assert.Single(AtlasRelationshipParsing.ParseCallItems(document.RootElement, incoming: false));

        Assert.Equal("Callee", item.Name);
        Assert.Equal(4, item.Line);
        Assert.Contains("b.cs", item.FilePath);
    }

    [Fact]
    public void SymbolLocator_FindsTheInnermostSymbol()
    {
        var method = new AtlasParsedSymbol("Run", 6,
            new AtlasSymbolRange(1, 0, 30, 0),
            new AtlasSymbolRange(1, 4, 1, 7),
            [
                new AtlasParsedSymbol("Loop", 8,
                    new AtlasSymbolRange(5, 4, 12, 0),
                    new AtlasSymbolRange(5, 8, 5, 12),
                    [])
            ]);

        IReadOnlyList<AtlasParsedSymbol> symbols = [method];

        Assert.Equal("Loop", AtlasSymbolLocator.FindContaining(symbols, 7, 9)?.Name);
        Assert.Equal("Run", AtlasSymbolLocator.FindContaining(symbols, 20, 2)?.Name);
        Assert.Null(AtlasSymbolLocator.FindContaining(symbols, 40, 0));
    }
}

public sealed class AtlasSourceScanTests
{
    [Fact]
    public void FindIdentifiers_ReturnsEachKnownNameOnceInOrder()
    {
        var candidates = new List<AtlasDeclarationCandidate>
        {
            new("Theme", new AtlasResolvedLocation("root/theme.cs", 1, 1, "Theme", 5, 2, 2, AtlasProvenance.LanguageServer)),
            new("Apply", new AtlasResolvedLocation("root/apply.cs", 4, 2, "Apply", 6, 5, 5, AtlasProvenance.LanguageServer))
        };
        const string text = "var x = new Theme();\nTheme.Apply(x);\n";

        var matches = AtlasSourceScan.FindIdentifiers(text, candidates, 10);

        Assert.Equal(2, matches.Count);
        Assert.Equal("Theme", matches[0].Name);
        Assert.Equal("Apply", matches[1].Name);
        Assert.True(matches[0].Offset < matches[1].Offset);
    }

    [Fact]
    public void FindIdentifiers_RespectsTheLimitAndSkipsUnknownNames()
    {
        var candidates = new List<AtlasDeclarationCandidate>
        {
            new("Alpha", new AtlasResolvedLocation("root/a.cs", 0, 0, "Alpha", 6, 0, 0, AtlasProvenance.LanguageServer)),
            new("Beta", new AtlasResolvedLocation("root/b.cs", 0, 0, "Beta", 6, 0, 0, AtlasProvenance.LanguageServer))
        };

        var matches = AtlasSourceScan.FindIdentifiers("Alpha Alpha Beta Gamma", candidates, 2);

        Assert.Equal(2, matches.Count);
        Assert.Equal("Alpha", matches[0].Name);
        Assert.Equal("Beta", matches[1].Name);
    }
}

public sealed class AtlasRelationshipCacheTests
{
    [Fact]
    public void InvalidateFile_RemovesOnlyEntriesForThatFile()
    {
        var cache = new AtlasRelationshipCache<AtlasReferencesResult>();
        cache.Set("a", AtlasReferencesResult.Empty, "root/a.cs");
        cache.Set("b", AtlasReferencesResult.Empty, "root/b.cs");

        Assert.Equal(1, cache.InvalidateFile("root/a.cs"));
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out _));
    }

    [Fact]
    public void ExpiredEntriesAreNotReturned()
    {
        var cache = new AtlasRelationshipCache<AtlasReferencesResult>(ttl: TimeSpan.FromMinutes(-1));
        cache.Set("a", AtlasReferencesResult.Empty, "root/a.cs");

        Assert.False(cache.TryGet("a", out _));
    }

    [Fact]
    public void CapacityKeepsTheEntryCountBounded()
    {
        var cache = new AtlasRelationshipCache<AtlasReferencesResult>(capacity: 2);
        cache.Set("a", AtlasReferencesResult.Empty, "root/a.cs");
        cache.Set("b", AtlasReferencesResult.Empty, "root/b.cs");
        cache.Set("c", AtlasReferencesResult.Empty, "root/c.cs");

        Assert.Equal(2, cache.Count);
    }
}

internal sealed class AtlasFakeRelationshipHost : IAtlasRelationshipHost
{
    public bool AnalysisAvailable { get; set; } = true;

    public bool ReferencesSupported { get; set; } = true;

    public bool CallsSupported { get; set; } = true;

    public AtlasReferencesResult ReferenceResult { get; set; } = new(AtlasQueryStatus.Success, []);

    public AtlasCallResult PrepareResult { get; set; } = new(AtlasQueryStatus.Success, []);

    public AtlasCallResult CallResult { get; set; } = new(AtlasQueryStatus.Success, []);

    public Exception? ThrowOnReferences { get; set; }

    public int ReferenceCalls { get; private set; }

    public bool Supports(string capability, string filePath) => capability switch
    {
        AtlasRelationshipService.ReferencesCapability => ReferencesSupported,
        AtlasRelationshipService.CallHierarchyCapability => CallsSupported,
        _ => CallsSupported
    };

    public Task<AtlasReferencesResult> FindReferencesAsync(string filePath, int line, int character, bool includeDeclaration, CancellationToken cancellationToken)
    {
        ReferenceCalls++;
        if (ThrowOnReferences is not null) throw ThrowOnReferences;
        return Task.FromResult(ReferenceResult);
    }

    public Task<AtlasReferencesResult> FindDefinitionAsync(string filePath, int line, int character, CancellationToken cancellationToken) =>
        Task.FromResult(ReferenceResult);

    public Task<AtlasCallResult> PrepareCallHierarchyAsync(string filePath, int line, int character, CancellationToken cancellationToken) =>
        Task.FromResult(PrepareResult);

    public Task<AtlasCallResult> IncomingCallsAsync(AtlasCallItem item, CancellationToken cancellationToken) =>
        Task.FromResult(CallResult);

    public Task<AtlasCallResult> OutgoingCallsAsync(AtlasCallItem item, CancellationToken cancellationToken) =>
        Task.FromResult(CallResult);
}

public sealed class AtlasRelationshipServiceTests
{
    [Fact]
    public async Task FindReferences_ReportsUnsupportedWithoutAskingTheHost()
    {
        var host = new AtlasFakeRelationshipHost { ReferencesSupported = false };
        var service = new AtlasRelationshipService(host);

        var result = await service.FindReferencesAsync("root/a.cs", 1, 1, includeDeclaration: false, CancellationToken.None);

        Assert.Equal(AtlasQueryStatus.Unsupported, result.Status);
        Assert.Equal(0, host.ReferenceCalls);
    }

    [Fact]
    public async Task FindReferences_ReportsUnavailableWhenLanguageServicesAreOff()
    {
        var host = new AtlasFakeRelationshipHost { AnalysisAvailable = false };
        var service = new AtlasRelationshipService(host);

        var result = await service.FindReferencesAsync("root/a.cs", 1, 1, includeDeclaration: false, CancellationToken.None);

        Assert.Equal(AtlasQueryStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task FindReferences_DistinguishesEmptyResultsFromFailures()
    {
        var host = new AtlasFakeRelationshipHost { ReferenceResult = AtlasReferencesResult.Empty };
        var service = new AtlasRelationshipService(host);

        Assert.Equal(AtlasQueryStatus.Empty, (await service.FindReferencesAsync("root/a.cs", 1, 1, false, CancellationToken.None)).Status);

        host.ThrowOnReferences = new InvalidOperationException("server crashed");
        Assert.Equal(AtlasQueryStatus.Failed, (await service.FindReferencesAsync("root/a.cs", 1, 1, false, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task FindCalls_ReportsUnsupportedWhenCallHierarchyIsMissing()
    {
        var host = new AtlasFakeRelationshipHost { CallsSupported = false };
        var service = new AtlasRelationshipService(host);

        var result = await service.FindCallersAsync("root/a.cs", 1, 1, CancellationToken.None);

        Assert.Equal(AtlasQueryStatus.Unsupported, result.Status);
    }

    [Fact]
    public async Task FindCalls_ReportsEmptyWhenThePositionHasNoCallableSymbol()
    {
        var host = new AtlasFakeRelationshipHost { PrepareResult = AtlasCallResult.Empty };
        var service = new AtlasRelationshipService(host);

        var result = await service.FindCallsAsync("root/a.cs", 1, 1, incoming: false, CancellationToken.None);

        Assert.Equal(AtlasQueryStatus.Empty, result.Status);
    }

    [Fact]
    public async Task FindCalls_ReportsFailureFromTheHierarchyRequest()
    {
        using var document = JsonDocument.Parse("{}");
        var item = new AtlasCallItem("Call", 6, "root/a.cs", 1, 1, 1, 4, 0, 0, document.RootElement.Clone());
        var host = new AtlasFakeRelationshipHost
        {
            PrepareResult = new AtlasCallResult(AtlasQueryStatus.Success, [item]),
            CallResult = new AtlasCallResult(AtlasQueryStatus.Failed, [])
        };
        var service = new AtlasRelationshipService(host);

        var result = await service.FindCallersAsync("root/a.cs", 1, 1, CancellationToken.None);

        Assert.Equal(AtlasQueryStatus.Failed, result.Status);
    }

    [Fact]
    public async Task FindReferences_ReportsCancellationAsItsOwnStatus()
    {
        var host = new AtlasFakeRelationshipHost { ThrowOnReferences = new OperationCanceledException() };
        var service = new AtlasRelationshipService(host);

        var result = await service.FindReferencesAsync("root/a.cs", 1, 1, includeDeclaration: false, CancellationToken.None);

        Assert.Equal(AtlasQueryStatus.Cancelled, result.Status);
    }

    [Fact]
    public void Capabilities_RequireLanguageServices()
    {
        var host = new AtlasFakeRelationshipHost { AnalysisAvailable = false };
        var service = new AtlasRelationshipService(host);

        Assert.False(service.CanFindReferences("root/a.cs"));
        Assert.False(service.CanFindCalls("root/a.cs"));
    }
}

public sealed class AtlasEdgeGeometryTests
{
    [Fact]
    public void Trim_StopsOutsideTheTargetBounds()
    {
        var bounds = new Rect(-90, -12, 180, 24);

        var bottom = AtlasEdgeGeometry.Trim(new Point(0, 0), new Point(0, 100), bounds, 3);
        Assert.NotNull(bottom);
        Assert.Equal(15, bottom!.Value.Y, 3);
        Assert.Equal(0, bottom.Value.X, 3);

        var left = AtlasEdgeGeometry.Trim(new Point(0, 0), new Point(-100, 0), bounds, 3);
        Assert.NotNull(left);
        Assert.Equal(-93, left!.Value.X, 3);
    }

    [Fact]
    public void Trim_RejectsAPointAtTheCenter()
    {
        Assert.Null(AtlasEdgeGeometry.Trim(new Point(4, 4), new Point(4, 4), new Rect(0, 0, 8, 8), 3));
    }
}

public sealed class AtlasMapLinkTests
{
    [Theory]
    [InlineData(3, (int)AtlasMapLinkKind.Module)]
    [InlineData(5, (int)AtlasMapLinkKind.Type)]
    [InlineData(6, (int)AtlasMapLinkKind.Function)]
    [InlineData(8, (int)AtlasMapLinkKind.Data)]
    [InlineData(22, (int)AtlasMapLinkKind.Data)]
    [InlineData(0, (int)AtlasMapLinkKind.Reference)]
    public void ForSymbolKind_MapsSymbolKindsToLinkKinds(int symbolKind, int expected)
    {
        Assert.Equal((AtlasMapLinkKind)expected, AtlasMapLinkKinds.ForSymbolKind(symbolKind));
    }

    [Fact]
    public void SymbolPriority_PrefersTypesThenFunctions()
    {
        Assert.Equal(0, AtlasMapLinkKinds.SymbolPriority(5));
        Assert.Equal(1, AtlasMapLinkKinds.SymbolPriority(6));
        Assert.Equal(2, AtlasMapLinkKinds.SymbolPriority(8));
        Assert.Equal(3, AtlasMapLinkKinds.SymbolPriority(3));
        Assert.Equal(4, AtlasMapLinkKinds.SymbolPriority(0));
    }

    [Fact]
    public void SavedEdge_FromAnOlderFormat_HasNoVersion()
    {
        const string json = "{\"SourceId\":\"file:a\",\"TargetId\":\"file:b\"}";

        var edge = JsonSerializer.Deserialize<AtlasSavedEdge>(json);

        Assert.NotNull(edge);
        Assert.Equal(0, edge!.Version);
    }
}
