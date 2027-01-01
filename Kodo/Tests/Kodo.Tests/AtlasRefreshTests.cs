// Licensed under the GNU GPL-v3.0
using Kodo.Atlas;
using System;
using System.Collections.Generic;
using Xunit;

namespace Kodo.Tests;

public sealed class AtlasSymbolRefreshQueueTests
{
    [Fact]
    public void EnqueueIfLoaded_IgnoresFilesWithoutLoadedSymbols()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var fileId = AtlasIds.File("root/a.cs");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", rootId, 1));
        var queue = new AtlasSymbolRefreshQueue(8);

        Assert.False(queue.EnqueueIfLoaded(graph, "root/a.cs"));
        Assert.False(queue.EnqueueIfLoaded(graph, "root/missing.cs"));
        Assert.False(queue.EnqueueIfLoaded(null, "root/a.cs"));
        Assert.False(queue.EnqueueIfLoaded(graph, null));
        Assert.Equal(0, queue.Count);

        graph.UpsertNode(new AtlasNode(AtlasIds.Symbol("root/a.cs", "0:A"), AtlasNodeKind.Symbol, "A", "root/a.cs", fileId, 2));

        Assert.True(queue.EnqueueIfLoaded(graph, "root/a.cs"));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void EnqueueIfLoaded_SkipsFilesRemovedFromTheGraph()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var fileId = AtlasIds.File("root/a.cs");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", rootId, 1));
        graph.UpsertNode(new AtlasNode(AtlasIds.Symbol("root/a.cs", "0:A"), AtlasNodeKind.Symbol, "A", "root/a.cs", fileId, 2));
        var queue = new AtlasSymbolRefreshQueue(8);
        Assert.True(queue.EnqueueIfLoaded(graph, "root/a.cs"));

        graph.RemoveSubtree(fileId);

        Assert.False(queue.EnqueueIfLoaded(graph, "root/a.cs"));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void EnqueueIfLoaded_QueuesFilesWithARequestInFlight()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var fileId = AtlasIds.File("root/a.cs");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", rootId, 1));
        var queue = new AtlasSymbolRefreshQueue(8);

        Assert.False(queue.EnqueueIfLoaded(graph, "root/a.cs"));
        Assert.True(queue.EnqueueIfLoaded(graph, "root/a.cs", requestInFlight: true));
        Assert.False(queue.EnqueueIfLoaded(null, "root/a.cs", requestInFlight: true));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void TakeBatch_ThenRequeueKeepsThePathForALaterBatch()
    {
        var queue = new AtlasSymbolRefreshQueue(4);
        queue.Enqueue("a.cs");
        Assert.Single(queue.TakeBatch(1));
        Assert.Equal(0, queue.Count);

        queue.Enqueue("a.cs");

        Assert.Equal(1, queue.Count);
        Assert.Equal(["a.cs"], queue.TakeBatch(4));
    }

    [Fact]
    public void Enqueue_DeduplicatesAndEvictsTheOldestPath()
    {
        var queue = new AtlasSymbolRefreshQueue(2);
        queue.Enqueue("one.cs");
        queue.Enqueue("one.cs");
        queue.Enqueue("two.cs");

        Assert.Equal(2, queue.Count);
        Assert.False(queue.TakeOverflowed());

        queue.Enqueue("three.cs");

        Assert.Equal(2, queue.Count);
        Assert.True(queue.TakeOverflowed());
        Assert.False(queue.TakeOverflowed());
        Assert.Equal(["two.cs", "three.cs"], queue.TakeBatch(4));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void TakeBatch_LimitsWorkAndKeepsTheRemainderQueued()
    {
        var queue = new AtlasSymbolRefreshQueue(8);
        for (var index = 0; index < 5; index++)
            queue.Enqueue($"f{index}.cs");

        Assert.Equal(["f0.cs", "f1.cs"], queue.TakeBatch(2));
        Assert.Equal(3, queue.Count);

        Assert.Equal(["f2.cs", "f3.cs", "f4.cs"], queue.TakeBatch(10));
        Assert.Equal(0, queue.Count);
        Assert.Empty(queue.TakeBatch(10));
    }

    [Fact]
    public void Clear_DropsPendingPathsAndOverflowFlag()
    {
        var queue = new AtlasSymbolRefreshQueue(1);
        queue.Enqueue("one.cs");
        queue.Enqueue("two.cs");
        Assert.True(queue.TakeOverflowed());

        queue.Clear();

        Assert.Equal(0, queue.Count);
        Assert.False(queue.TakeOverflowed());
    }
}

public sealed class AtlasSymbolRequestTrackerTests
{
    [Fact]
    public void Begin_SupersedesOlderRevisionsForTheSameFile()
    {
        var tracker = new AtlasSymbolRequestTracker();
        var first = tracker.Begin("file:a");

        Assert.True(tracker.IsCurrent("file:a", first));

        var second = tracker.Begin("file:a");

        Assert.False(tracker.IsCurrent("file:a", first));
        Assert.True(tracker.IsCurrent("file:a", second));
    }

    [Fact]
    public void IsCurrent_TracksFilesIndependently()
    {
        var tracker = new AtlasSymbolRequestTracker();
        var first = tracker.Begin("file:a");
        var other = tracker.Begin("file:b");
        tracker.Begin("file:a");

        Assert.False(tracker.IsCurrent("file:a", first));
        Assert.True(tracker.IsCurrent("file:b", other));
        Assert.False(tracker.IsCurrent("file:missing", 1));
    }

    [Fact]
    public void Begin_MarksTheRequestInFlightUntilItCompletes()
    {
        var tracker = new AtlasSymbolRequestTracker();
        var revision = tracker.Begin("file:a");

        Assert.True(tracker.IsInFlight("file:a", out var inFlight));
        Assert.Equal(revision, inFlight);

        tracker.Complete("file:a", revision);

        Assert.False(tracker.IsInFlight("file:a", out _));
        Assert.True(tracker.IsCurrent("file:a", revision));
    }

    [Fact]
    public void Complete_DoesNotClearANewerRequest()
    {
        var tracker = new AtlasSymbolRequestTracker();
        var first = tracker.Begin("file:a");
        var second = tracker.Begin("file:a");

        tracker.Complete("file:a", first);

        Assert.True(tracker.IsInFlight("file:a", out var inFlight));
        Assert.Equal(second, inFlight);
    }

    [Fact]
    public void Forget_ClearsTheInFlightRequest()
    {
        var tracker = new AtlasSymbolRequestTracker();
        tracker.Begin("file:a");

        tracker.Forget("file:a");

        Assert.False(tracker.IsInFlight("file:a", out _));
    }

    [Fact]
    public void ForgetAndClear_DropTrackedRevisions()
    {
        var tracker = new AtlasSymbolRequestTracker();
        var revision = tracker.Begin("file:a");
        tracker.Forget("file:a");
        Assert.False(tracker.IsCurrent("file:a", revision));

        var other = tracker.Begin("file:b");
        tracker.Clear();
        Assert.False(tracker.IsCurrent("file:b", other));
        Assert.False(tracker.IsInFlight("file:b", out _));
    }
}

public sealed class AtlasStateGuardTests
{
    [Fact]
    public void FindNode_ReturnsOnlyLiveNodes()
    {
        var graph = new AtlasGraph();
        var fileId = AtlasIds.File("root/a.cs");
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", null));

        Assert.NotNull(AtlasStateGuard.FindNode(graph, fileId));
        Assert.Null(AtlasStateGuard.FindNode(graph, "file:missing"));
        Assert.Null(AtlasStateGuard.FindNode(graph, null));
        Assert.Null(AtlasStateGuard.FindNode(null, fileId));

        graph.RemoveSubtree(fileId);

        Assert.Null(AtlasStateGuard.FindNode(graph, fileId));
    }

    [Fact]
    public void PruneMissing_KeepsLiveExpansionPaths()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var folderId = AtlasIds.Directory("root/src");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(folderId, AtlasNodeKind.Folder, "src", "root/src", rootId, 1));
        var expanded = new HashSet<string>(StringComparer.Ordinal) { rootId, folderId, "dir:gone" };

        var removed = AtlasStateGuard.PruneMissing(graph, expanded);

        Assert.Equal(1, removed);
        Assert.Contains(rootId, expanded);
        Assert.Contains(folderId, expanded);
        Assert.DoesNotContain("dir:gone", expanded);
        Assert.Equal(0, AtlasStateGuard.PruneMissing(null, expanded));
    }
}

public sealed class AtlasGraphChildTests
{
    [Fact]
    public void HasChildren_ReflectsSubtreeRemoval()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        Assert.False(graph.HasChildren(rootId));
        Assert.False(graph.HasChildren(null));

        var fileId = AtlasIds.File("root/a.cs");
        graph.UpsertNode(new AtlasNode(fileId, AtlasNodeKind.File, "a.cs", "root/a.cs", rootId, 1));
        Assert.True(graph.HasChildren(rootId));
        Assert.False(graph.HasChildren(fileId));

        graph.RemoveSubtree(fileId);

        Assert.False(graph.HasChildren(rootId));
        Assert.False(graph.HasChildren("file:missing"));
    }

    [Fact]
    public void CountFilesWithSymbols_TracksFilesThatHaveSymbolChildren()
    {
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory("root");
        var firstFile = AtlasIds.File("root/a.cs");
        var secondFile = AtlasIds.File("root/b.cs");
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, "root", "root", null));
        graph.UpsertNode(new AtlasNode(firstFile, AtlasNodeKind.File, "a.cs", "root/a.cs", rootId, 1));
        graph.UpsertNode(new AtlasNode(secondFile, AtlasNodeKind.File, "b.cs", "root/b.cs", rootId, 1));

        Assert.Equal(0, graph.CountFilesWithSymbols());

        var symbolId = AtlasIds.Symbol("root/a.cs", "0:A");
        graph.UpsertNode(new AtlasNode(symbolId, AtlasNodeKind.Symbol, "A", "root/a.cs", firstFile, 2));

        Assert.Equal(1, graph.CountFilesWithSymbols());

        graph.RemoveSubtree(symbolId);

        Assert.Equal(0, graph.CountFilesWithSymbols());
    }
}
