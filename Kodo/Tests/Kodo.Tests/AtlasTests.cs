// Licensed under the GNU GPL-v3.0
using Kodo.Atlas;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Xunit;

namespace Kodo.Tests;

public sealed class AtlasGraphTests
{
    [Fact]
    public void UpsertNode_ReplacesWithoutDuplicatingChildren()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var fileId = AtlasIds.File("root/a.cs");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", rootId, 1));
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", rootId, 1));

        Assert.Equal(2, graph.NodeCount);
        Assert.Single(graph.GetChildren(rootId));
        Assert.Equal(1, graph.FileCount);
        Assert.Equal(1, graph.FolderCount);
    }

    [Fact]
    public void GetChildren_OrdersFoldersFilesAndSymbols()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(AtlasIds.File("root/z.cs"), AtlasNodeKind.File, "z.cs", "root/z.cs", rootId, 1));
        graph.UpsertNode(new AtlasNode(AtlasIds.Symbol("root/z.cs", "0:Thing"), AtlasNodeKind.Symbol, "Thing", "root/z.cs", AtlasIds.File("root/z.cs")));
        graph.UpsertNode(new AtlasNode(AtlasIds.Directory("root/alpha"), AtlasNodeKind.Folder, "alpha", "root/alpha", rootId, 1));

        var children = graph.GetChildren(rootId);

        Assert.Equal(2, children.Count);
        Assert.Equal(AtlasNodeKind.Folder, children[0].Kind);
        Assert.Equal(AtlasNodeKind.File, children[1].Kind);
        Assert.Equal(1, graph.SymbolCount);
    }

    [Fact]
    public void RemoveSubtree_RemovesNestedNodesAndKeepsCountsConsistent()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var folderId = AtlasIds.Directory("root/lib");
        var fileId = AtlasIds.File("root/lib/a.cs");
        var symbolId = AtlasIds.Symbol("root/lib/a.cs", "0:A");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(folderId, AtlasNodeKind.Folder, "lib", "root/lib", rootId, 1));
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/lib/a.cs", folderId, 2));
        graph.UpsertNode(new AtlasNode(symbolId, AtlasNodeKind.Symbol, "A", "root/lib/a.cs", fileId));

        var removed = graph.RemoveSubtree(folderId);

        Assert.Equal(3, removed);
        Assert.Equal(1, graph.NodeCount);
        Assert.Equal(0, graph.FileCount);
        Assert.Equal(0, graph.SymbolCount);
        Assert.Empty(graph.GetChildren(rootId));
    }

    [Fact]
    public void AddRelationship_RequiresKnownEndpointsAndRejectsContainment()
    {
        var graph = new AtlasGraph();
        var fileId = AtlasIds.File("root/a.cs");
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", null));
        graph.UpsertNode(new AtlasNode(AtlasIds.File("root/b.cs"), AtlasNodeKind.File, "b.cs", "root/b.cs", null));

        Assert.True(graph.AddRelationship(new AtlasEdge(fileId, AtlasIds.File("root/b.cs"), AtlasEdgeKind.References, AtlasProvenance.LanguageServer)));
        Assert.False(graph.AddRelationship(new AtlasEdge(fileId, "file:missing", AtlasEdgeKind.References, AtlasProvenance.LanguageServer)));
        Assert.False(graph.AddRelationship(new AtlasEdge(fileId, AtlasIds.File("root/b.cs"), AtlasEdgeKind.Contains, AtlasProvenance.Structural)));

        var relationships = graph.Edges.Where(edge => edge.Kind == AtlasEdgeKind.References).ToArray();
        Assert.Single(relationships);
        Assert.Equal(AtlasProvenance.LanguageServer, relationships[0].Provenance);
    }
}

internal sealed class AtlasInlineProgress<T>(List<T> reports) : IProgress<T>
{
    public void Report(T value) => reports.Add(value);
}

public sealed class AtlasIndexerTests
{
    [Fact]
    public void BuildGraph_WalksNestedDirectories()
    {
        using var temp = new TempDirectory();
        temp.Write("README.md", "readme");
        temp.Write("src/main.cs", "class Program {}");
        temp.Write("src/util/helper.cs", "class Helper {}");
        var rules = SearchIgnoreRules.Load(temp.Path);

        var outcome = AtlasProjectIndexer.BuildGraph(temp.Path, rules, new AtlasIndexOptions(), CancellationToken.None);

        Assert.Equal(3, outcome.Summary.Files);
        Assert.Equal(3, outcome.Summary.Folders);
        Assert.Equal(6, outcome.Graph.NodeCount);
        Assert.False(outcome.Summary.Truncated);
    }

    [Fact]
    public void BuildGraph_SkipsDefaultIgnoredAndHiddenDirectories()
    {
        using var temp = new TempDirectory();
        temp.Write("keep.cs", "class Keep {}");
        temp.Write("bin/Debug/app.dll", "binary");
        temp.Write("node_modules/pkg/index.js", "module");
        temp.Write(".hidden/secret.cs", "class Secret {}");
        temp.Write("ignored/generated.cs", "class Generated {}");
        temp.Write(".gitignore", "ignored/\n");
        var rules = SearchIgnoreRules.Load(temp.Path);

        var outcome = AtlasProjectIndexer.BuildGraph(temp.Path, rules, new AtlasIndexOptions(), CancellationToken.None);

        Assert.Equal(1, outcome.Summary.Files);
        var labels = outcome.Graph.Nodes.Values.Where(node => node.Kind == AtlasNodeKind.File).Select(node => node.Label).ToArray();
        Assert.Single(labels);
        Assert.Equal("keep.cs", labels[0]);
        Assert.True(outcome.Summary.SkippedDirectories >= 3);
    }

    [Fact]
    public void BuildGraph_RespectsCancellation()
    {
        using var temp = new TempDirectory();
        temp.Write("a.cs", "class A {}");
        var rules = SearchIgnoreRules.Load(temp.Path);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            AtlasProjectIndexer.BuildGraph(temp.Path, rules, new AtlasIndexOptions(), cancellation.Token));
    }

    [Fact]
    public void BuildGraph_StopsAtFileLimit()
    {
        using var temp = new TempDirectory();
        for (var index = 0; index < 5; index++)
            temp.Write($"f{index}.cs", "class F {}");
        var rules = SearchIgnoreRules.Load(temp.Path);
        var options = new AtlasIndexOptions { MaxFiles = 2 };

        var outcome = AtlasProjectIndexer.BuildGraph(temp.Path, rules, options, CancellationToken.None);

        Assert.Equal(2, outcome.Summary.Files);
        Assert.True(outcome.Summary.Truncated);
    }

    [Fact]
    public void BuildGraph_ReportsProgressWhileIndexing()
    {
        using var temp = new TempDirectory();
        temp.Write("a.cs", "class A {}");
        temp.Write("src/b.cs", "class B {}");
        temp.Write("src/deep/c.cs", "class C {}");
        var rules = SearchIgnoreRules.Load(temp.Path);
        var reports = new List<AtlasIndexProgress>();

        var outcome = AtlasProjectIndexer.BuildGraph(
            temp.Path,
            rules,
            new AtlasIndexOptions(),
            CancellationToken.None,
            new AtlasInlineProgress<AtlasIndexProgress>(reports));

        Assert.NotEmpty(reports);
        var last = reports[^1];
        Assert.Equal(outcome.Summary.Files, last.Files);
        Assert.Equal(outcome.Summary.Folders, last.Folders);
        Assert.Equal(last.Folders, last.DirectoriesProcessed);
        Assert.Equal(0, last.DirectoriesQueued);
        for (var index = 1; index < reports.Count; index++)
            Assert.True(reports[index].Files >= reports[index - 1].Files);
    }

    [Fact]
    public void ApplyListing_AddsAndRemovesChildren()
    {
        using var temp = new TempDirectory();
        temp.Write("a.txt", "a");
        var rules = SearchIgnoreRules.Load(temp.Path);
        var outcome = AtlasProjectIndexer.BuildGraph(temp.Path, rules, new AtlasIndexOptions(), CancellationToken.None);
        var rootId = AtlasIds.Directory(temp.Path);
        Assert.Single(outcome.Graph.GetChildren(rootId));

        File.Delete(temp.Combine("a.txt"));
        temp.Write("b.txt", "b");
        var listing = AtlasProjectIndexer.ReadDirectory(temp.Path, rules);
        var update = AtlasProjectIndexer.ApplyListing(outcome.Graph, listing, rootId, 1);

        Assert.Equal(1, update.Added);
        Assert.Equal(1, update.Removed);
        var children = outcome.Graph.GetChildren(rootId);
        Assert.Single(children);
        Assert.Equal("b.txt", children[0].Label);
        Assert.Equal(rootId, children[0].ParentId);
    }

    [Fact]
    public async System.Threading.Tasks.Task ReadSubtreesAsync_ListsParentBeforeChildren()
    {
        using var temp = new TempDirectory();
        temp.Write("src/main.cs", "class Program {}");
        var rules = SearchIgnoreRules.Load(temp.Path);

        var listings = await AtlasProjectIndexer.ReadSubtreesAsync(
            [temp.Path],
            new HashSet<string>(StringComparer.Ordinal),
            rules,
            new AtlasIndexOptions(),
            maximumDirectories: 10,
            CancellationToken.None);

        Assert.NotNull(listings);
        Assert.Equal(temp.Path, listings![0].DirectoryPath);
        Assert.Contains(listings, listing => string.Equals(Path.GetFileName(listing.DirectoryPath), "src", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task ReadSubtreesAsync_ReturnsNullWhenBudgetIsExceeded()
    {
        using var temp = new TempDirectory();
        temp.Write("a/one.txt", "one");
        temp.Write("b/two.txt", "two");
        var rules = SearchIgnoreRules.Load(temp.Path);

        var listings = await AtlasProjectIndexer.ReadSubtreesAsync(
            [temp.Path],
            new HashSet<string>(StringComparer.Ordinal),
            rules,
            new AtlasIndexOptions(),
            maximumDirectories: 1,
            CancellationToken.None);

        Assert.Null(listings);
    }

    [Fact]
    public async System.Threading.Tasks.Task ReadSubtreesAsync_SkipsKnownSubdirectories()
    {
        using var temp = new TempDirectory();
        temp.Write("src/main.cs", "class Program {}");
        var rules = SearchIgnoreRules.Load(temp.Path);
        var known = new HashSet<string>(StringComparer.Ordinal) { temp.Combine("src") };

        var listings = await AtlasProjectIndexer.ReadSubtreesAsync(
            [temp.Path],
            known,
            rules,
            new AtlasIndexOptions(),
            maximumDirectories: 10,
            CancellationToken.None);

        Assert.NotNull(listings);
        Assert.Single(listings!);
        Assert.Equal(temp.Path, listings[0].DirectoryPath);
    }
}

public sealed class AtlasLayoutTests
{
    [Fact]
    public void Compute_CentersParentOverItsChildren()
    {
        var (graph, rootId) = BuildFlatGraph(["a.cs", "b.cs", "c.cs"]);
        var expanded = new HashSet<string>(StringComparer.Ordinal) { rootId };

        var layout = AtlasLayoutEngine.Compute(graph, rootId, expanded);

        Assert.Equal(4, layout.Entries.Count);
        var root = layout.ById[rootId];
        var leaves = layout.Entries.Where(entry => entry.ParentId == rootId).OrderBy(entry => entry.X).ToArray();
        Assert.Equal((leaves[0].X + leaves[1].X + leaves[2].X) / 3, root.X, 3);
        Assert.True(leaves[0].Y > root.Y);
    }

    [Fact]
    public void Compute_HidesChildrenOfCollapsedFolders()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var folderId = AtlasIds.Directory("root/src");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(folderId, AtlasNodeKind.Folder, "src", "root/src", rootId, 1));
        graph.UpsertNode(new AtlasNode(AtlasIds.File("root/src/a.cs"), AtlasNodeKind.File, "a.cs", "root/src/a.cs", folderId, 2));
        var expanded = new HashSet<string>(StringComparer.Ordinal) { rootId };

        var collapsed = AtlasLayoutEngine.Compute(graph, rootId, expanded);
        Assert.Equal(2, collapsed.Entries.Count);

        expanded.Add(folderId);
        var opened = AtlasLayoutEngine.Compute(graph, rootId, expanded);
        Assert.Equal(3, opened.Entries.Count);
    }

    [Fact]
    public void Compute_IsDeterministic()
    {
        var (graph, rootId) = BuildFlatGraph(["x.cs", "y.cs"]);
        var expanded = new HashSet<string>(StringComparer.Ordinal) { rootId };

        var first = AtlasLayoutEngine.Compute(graph, rootId, expanded);
        var second = AtlasLayoutEngine.Compute(graph, rootId, expanded);

        Assert.Equal(first.Entries.Count, second.Entries.Count);
        foreach (var entry in first.Entries)
            Assert.Equal(entry.X, second.ById[entry.Id].X, 6);
    }

    [Fact]
    public void Compute_ReturnsEmptyForUnknownRoot()
    {
        var graph = new AtlasGraph();
        var layout = AtlasLayoutEngine.Compute(graph, AtlasIds.Directory("missing"), new HashSet<string>());

        Assert.Empty(layout.Entries);
    }

    private static (AtlasGraph Graph, string RootId) BuildFlatGraph(IReadOnlyList<string> fileNames)
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        foreach (var name in fileNames)
        {
            var path = "root/" + name;
            graph.UpsertNode(new AtlasNode(AtlasIds.File(path), AtlasNodeKind.File, name, path, rootId, 1));
        }

        return (graph, rootId);
    }
}

public sealed class AtlasAnalyzedSymbolTests
{
    [Fact]
    public void FromAnalyzer_KeepsDeclarationsAndDropsDuplicates()
    {
        var symbols = new List<LangRuleSymbol>
        {
            new("Alpha", "class", 0, 0, 5, true),
            new("Alpha", "class", 0, 0, 5, true),
            new("Beta", "class", 1, 16, 4, false)
        };

        var parsed = AtlasSymbolParser.FromAnalyzer(symbols, offset => (offset / 16, offset % 16), 32);

        var symbol = Assert.Single(parsed);
        Assert.Equal("Alpha", symbol.Name);
        Assert.Equal(5, symbol.Kind);
        Assert.Equal(0, symbol.Range.StartLine);
        Assert.Equal(0, symbol.Range.StartCharacter);
        Assert.Equal(0, symbol.Range.EndLine);
        Assert.Equal(5, symbol.Range.EndCharacter);
    }

    [Fact]
    public void FromAnalyzer_ClampsSymbolsThatRunPastTheText()
    {
        var symbols = new List<LangRuleSymbol> { new("Alpha", "function", 0, 4, 100, true) };

        var parsed = AtlasSymbolParser.FromAnalyzer(symbols, offset => (0, offset), 10);

        var symbol = Assert.Single(parsed);
        Assert.Equal(12, symbol.Kind);
        Assert.Equal(4, symbol.Range.StartCharacter);
        Assert.Equal(10, symbol.Range.EndCharacter);
    }

    [Theory]
    [InlineData("class", 5)]
    [InlineData("function", 12)]
    [InlineData("method", 6)]
    [InlineData("enum member", 22)]
    [InlineData("struct", 23)]
    [InlineData("heading", 3)]
    [InlineData("very custom kind", 0)]
    public void FromLabel_MapsAnalyzerKindsToLanguageServerKinds(string label, int expected) =>
        Assert.Equal(expected, AtlasSymbolKinds.FromLabel(label));
}

public sealed class AtlasSymbolParserTests
{
    [Fact]
    public void Parse_ReadsHierarchicalDocumentSymbols()
    {
        const string json = """
        [
          {
            "name": "Widget",
            "kind": 5,
            "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 20, "character": 1 } },
            "selectionRange": { "start": { "line": 1, "character": 6 }, "end": { "line": 1, "character": 12 } },
            "children": [
              {
                "name": "Render",
                "kind": 6,
                "range": { "start": { "line": 4, "character": 2 }, "end": { "line": 8, "character": 3 } },
                "selectionRange": { "start": { "line": 4, "character": 9 }, "end": { "line": 4, "character": 15 } }
              }
            ]
          }
        ]
        """;
        using var document = JsonDocument.Parse(json);

        var symbols = AtlasSymbolParser.Parse(document.RootElement);

        var widget = Assert.Single(symbols);
        Assert.Equal("Widget", widget.Name);
        Assert.Equal(5, widget.Kind);
        Assert.Equal(1, widget.SelectionRange.StartLine);
        Assert.Equal(6, widget.SelectionRange.StartCharacter);
        Assert.Single(widget.Children);
        Assert.Equal("Render", widget.Children[0].Name);
        Assert.Equal(2, AtlasSymbolParser.CountSymbols(symbols));
    }

    [Fact]
    public void Parse_ReadsFlatSymbolInformation()
    {
        const string json = """
        [
          {
            "name": "Helper",
            "kind": 12,
            "location": {
              "uri": "file:///root/a.cs",
              "range": { "start": { "line": 9, "character": 0 }, "end": { "line": 12, "character": 1 } }
            }
          }
        ]
        """;
        using var document = JsonDocument.Parse(json);

        var symbols = AtlasSymbolParser.Parse(document.RootElement);

        var helper = Assert.Single(symbols);
        Assert.Equal("Helper", helper.Name);
        Assert.Equal(9, helper.Range.StartLine);
        Assert.Equal(12, helper.Range.EndLine);
        Assert.Empty(helper.Children);
    }

    [Fact]
    public void Parse_IgnoresEntriesWithoutNames()
    {
        const string json = """
        [
          { "kind": 5, "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 1 } } },
          { "name": "Kept", "kind": 5, "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 1 } } }
        ]
        """;
        using var document = JsonDocument.Parse(json);

        var symbols = AtlasSymbolParser.Parse(document.RootElement);

        Assert.Single(symbols);
        Assert.Equal("Kept", symbols[0].Name);
    }

    [Fact]
    public void Parse_HandlesNullResponse()
    {
        using var document = JsonDocument.Parse("null");

        Assert.Empty(AtlasSymbolParser.Parse(document.RootElement));
    }
}
