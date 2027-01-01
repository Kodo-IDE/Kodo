// Licensed under the GNU GPL-v3.0
using Kodo.Atlas;
using Kodo.Models;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using Xunit;

namespace Kodo.Tests;

public sealed class QuickActionIdentityTests
{
    [Theory]
    [InlineData("cmd.quick-fix", "QuickFix")]
    [InlineData("cmd.rename-symbol", "Rename")]
    [InlineData("cmd.go-to-definition", "Definition")]
    [InlineData("cmd.find-in-project", "ProjectSearch")]
    [InlineData("ToggleLineComment", "ToggleComment")]
    [InlineData("NewTerminalSession", "cmd.new-terminal")]
    public void ForCommand_MapsKnownAliases(string commandId, string expected)
    {
        Assert.Equal(expected, QuickActionIdentity.ForCommand(commandId));
    }

    [Fact]
    public void ForCommand_TrimsAndPassesThroughUnknownIds()
    {
        Assert.Equal("cmd.custom", QuickActionIdentity.ForCommand("  cmd.custom  "));
        Assert.Equal(string.Empty, QuickActionIdentity.ForCommand(null));
        Assert.Equal(string.Empty, QuickActionIdentity.ForCommand("   "));
    }

    [Fact]
    public void IsAliased_RequiresExactTrimmedMatch()
    {
        Assert.True(QuickActionIdentity.IsAliased("cmd.quick-fix"));
        Assert.True(QuickActionIdentity.IsAliased(" cmd.quick-fix "));
        Assert.False(QuickActionIdentity.IsAliased("cmd.new-terminal"));
        Assert.False(QuickActionIdentity.IsAliased("cmd.unknown"));
        Assert.False(QuickActionIdentity.IsAliased(null));
    }

    [Theory]
    [InlineData("cmd.new-terminal", true)]
    [InlineData("cmd.open-active-file-folder-in-terminal", true)]
    [InlineData("cmd.search-in-current-folder", true)]
    [InlineData("cmd.quick-fix", true)]
    [InlineData("cmd.not-observed", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsObservedByExecution_CoversAliasesAndExecutionCommands(string? commandId, bool expected)
    {
        Assert.Equal(expected, QuickActionIdentity.IsObservedByExecution(commandId));
    }

    [Fact]
    public void CoveredCommandIds_ContainsAliasesAndSuppressedCommands()
    {
        Assert.Contains("cmd.quick-fix", QuickActionIdentity.CoveredCommandIds);
        Assert.Contains("ToggleLineComment", QuickActionIdentity.CoveredCommandIds);
        Assert.Contains("cmd.atlas-rebuild", QuickActionIdentity.CoveredCommandIds);
        Assert.Contains("cmd.atlas-expand-related", QuickActionIdentity.CoveredCommandIds);
        Assert.DoesNotContain("cmd.new-terminal", QuickActionIdentity.CoveredCommandIds);
    }

    [Theory]
    [InlineData("atlas:references", "AtlasReferences")]
    [InlineData("atlas:callers", "AtlasShowCallers")]
    [InlineData("atlas:called-methods", "AtlasShowCalledMethods")]
    [InlineData("atlas:dependencies", "AtlasExploreDependencies")]
    [InlineData("atlas:referencing-files", "AtlasExploreReferencingFiles")]
    [InlineData("cmd.atlas-show-callers", "AtlasShowCallers")]
    public void ActionsForInteraction_MapsSpecificAtlasSignals(string interactionId, string expectedActionId)
    {
        Assert.Equal(new[] { expectedActionId }, QuickActionIdentity.ActionsForInteraction(interactionId));
    }

    [Theory]
    [InlineData("cmd.atlas-find-references", "AtlasReferences")]
    [InlineData("cmd.atlas-show-callers", "AtlasShowCallers")]
    [InlineData("cmd.atlas-show-called-methods", "AtlasShowCalledMethods")]
    [InlineData("cmd.atlas-explore-dependencies", "AtlasExploreDependencies")]
    [InlineData("cmd.atlas-explore-referencing-files", "AtlasExploreReferencingFiles")]
    public void ForCommand_MapsAtlasCommandsToDedicatedActions(string commandId, string expected)
    {
        Assert.Equal(expected, QuickActionIdentity.ForCommand(commandId));
        Assert.DoesNotContain(commandId, QuickActionIdentity.CoveredCommandIds);
        Assert.False(QuickActionIdentity.IsObservedByExecution(commandId));
    }

    [Fact]
    public void IsCoveredByDeclaredAction_SuppressesOnlyPresentMappedActions()
    {
        HashSet<string> declared = ["AtlasShowCallers"];

        Assert.True(QuickActionIdentity.IsCoveredByDeclaredAction("cmd.atlas-show-callers", declared));
        Assert.False(QuickActionIdentity.IsCoveredByDeclaredAction("cmd.atlas-find-references", declared));
        Assert.False(QuickActionIdentity.IsCoveredByDeclaredAction("cmd.custom", declared));
        Assert.False(QuickActionIdentity.IsCoveredByDeclaredAction(null, declared));
    }

    [Fact]
    public void ActionsForInteraction_MapsAtlasDiscoverySignalsToNavigationOnly()
    {
        var actions = QuickActionIdentity.ActionsForInteraction(" activity:atlas ");

        Assert.Equal(new[] { "AtlasRevealFile" }, actions);
        Assert.Equal(actions, QuickActionIdentity.ActionsForInteraction("cmd.open-atlas"));
        Assert.DoesNotContain("AtlasReferences", actions);
        Assert.DoesNotContain("AtlasShowCallers", actions);
        Assert.DoesNotContain("AtlasExploreDependencies", actions);
    }

    [Fact]
    public void ActionsForInteraction_RejectsUnknownOrBlankInput()
    {
        Assert.Empty(QuickActionIdentity.ActionsForInteraction(null));
        Assert.Empty(QuickActionIdentity.ActionsForInteraction("   "));
        Assert.Empty(QuickActionIdentity.ActionsForInteraction("activity:unknown"));
    }
}

public sealed class QuickActionEligibilityTests
{
    [Theory]
    [InlineData("Save", false, true)]
    [InlineData("class", false, false)]
    [InlineData("CLASS", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    [InlineData("Save", true, false)]
    public void IsUsableSymbolWord_FiltersKeywordsAndMaskedText(string? word, bool inCommentOrString, bool expected)
    {
        Assert.Equal(expected, QuickActionIdentity.IsUsableSymbolWord(word, inCommentOrString, ["class", "public"]));
    }

    [Theory]
    [InlineData("var method = 1;", 4, false)]
    [InlineData("// method", 3, true)]
    [InlineData("var s = \"method\";", 9, true)]
    public void MaskedText_DistinguishesCodeFromCommentsAndStrings(string text, int offset, bool expected)
    {
        Assert.Equal(expected, InsightEngine.HasMaskedCharacterBetween(text, offset, offset + 1, null));
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(9, true)]
    [InlineData(12, true)]
    [InlineData(25, true)]
    [InlineData(5, false)]
    [InlineData(13, false)]
    public void AtlasSymbolKinds_IdentifiesCallableSymbols(int kind, bool expected)
    {
        Assert.Equal(expected, AtlasSymbolKinds.IsCallable(kind));
    }
}

public sealed class QuickActionObservationLogTests
{
    [Fact]
    public void SameActionAndExecution_IsRecordedOnce()
    {
        var log = new QuickActionObservationLog();
        var execution = Guid.NewGuid();

        Assert.True(log.TryRecord("QuickFix", execution));
        Assert.False(log.TryRecord("QuickFix", execution));
        Assert.Equal(1, log.Count);
    }

    [Fact]
    public void DistinctExecutions_AreRecordedSeparately()
    {
        var log = new QuickActionObservationLog();

        Assert.True(log.TryRecord("QuickFix", Guid.NewGuid()));
        Assert.True(log.TryRecord("QuickFix", Guid.NewGuid()));
        Assert.True(log.TryRecord("Rename", Guid.NewGuid()));
        Assert.Equal(3, log.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void BlankActionId_IsRejected(string? actionId)
    {
        var log = new QuickActionObservationLog();
        Assert.False(log.TryRecord(actionId!, Guid.NewGuid()));
        Assert.Equal(0, log.Count);
    }

    [Fact]
    public void ActionIds_AreTrimmed()
    {
        var log = new QuickActionObservationLog();
        var execution = Guid.NewGuid();

        Assert.True(log.TryRecord("  QuickFix  ", execution));
        Assert.False(log.TryRecord("QuickFix", execution));
    }

    [Fact]
    public void OldestEntries_AreEvictedAtCapacity()
    {
        var log = new QuickActionObservationLog();
        var executions = new List<Guid>();
        for (var i = 0; i < 300; i++)
        {
            var execution = Guid.NewGuid();
            executions.Add(execution);
            Assert.True(log.TryRecord("Action" + i, execution));
        }

        Assert.Equal(256, log.Count);
        Assert.True(log.TryRecord("Action0", executions[0]));
        Assert.False(log.TryRecord("Action299", executions[299]));
    }

    [Fact]
    public void Clear_ResetsTrackedExecutions()
    {
        var log = new QuickActionObservationLog();
        var execution = Guid.NewGuid();

        Assert.True(log.TryRecord("QuickFix", execution));
        log.Clear();
        Assert.Equal(0, log.Count);
        Assert.True(log.TryRecord("QuickFix", execution));
    }
}

public sealed class QuickActionObservationPoolTests
{
    private static QuickActionItem CreateAction(string id, string title = "Action") => new()
    {
        Id = id,
        Title = title,
        ContextKey = "editor",
        BaseRelevance = 1,
    };

    [Fact]
    public void Update_PublishesActionsForResolution()
    {
        var pool = new QuickActionObservationPool();
        pool.Update("signature", [CreateAction("QuickFix"), CreateAction("Rename")]);

        Assert.Equal("signature", pool.Signature);
        Assert.Equal(2, pool.Count);
        Assert.Equal("Rename", pool.Resolve("Rename")?.Id);
        Assert.Equal("QuickFix", pool.Resolve("  QuickFix  ")?.Id);
    }

    [Fact]
    public void SignatureChange_ClearsPreviousActions()
    {
        var pool = new QuickActionObservationPool();
        pool.Update("one", [CreateAction("QuickFix")]);
        pool.Update("two", [CreateAction("Rename")]);

        Assert.Null(pool.Resolve("QuickFix"));
        Assert.NotNull(pool.Resolve("Rename"));
    }

    [Fact]
    public void SameSignature_KeepsAccumulatedActions()
    {
        var pool = new QuickActionObservationPool();
        pool.Update("one", [CreateAction("QuickFix")]);
        pool.Update("one", [CreateAction("Rename")]);

        Assert.Equal(2, pool.Count);
        Assert.NotNull(pool.Resolve("QuickFix"));
        Assert.NotNull(pool.Resolve("Rename"));
    }

    [Fact]
    public void BlankIds_AreIgnoredAndUnknownIdsReturnNull()
    {
        var pool = new QuickActionObservationPool();
        pool.Update("signature", [CreateAction(""), CreateAction("   "), CreateAction("QuickFix")]);

        Assert.Equal(1, pool.Count);
        Assert.Null(pool.Resolve("missing"));
        Assert.Null(pool.Resolve(null));
        Assert.Null(pool.Resolve("   "));
    }

    [Fact]
    public void Clear_RemovesSignatureAndActions()
    {
        var pool = new QuickActionObservationPool();
        pool.Update("signature", [CreateAction("QuickFix")]);
        pool.Clear();

        Assert.Null(pool.Signature);
        Assert.Equal(0, pool.Count);
        Assert.Null(pool.Resolve("QuickFix"));
    }
}

public sealed class QuickActionObservationWrapperTests
{
    [Fact]
    public void Wrap_InvokesSuccessThenRecordsWithExecutionId()
    {
        var calls = new List<string>();
        var execution = QuickActionExecution.Begin();
        Guid recorded = default;

        var action = QuickActionObservation.Wrap(
            "QuickFix",
            () => calls.Add("success"),
            (actionId, id) =>
            {
                calls.Add("record:" + actionId);
                recorded = id;
            },
            execution);

        action();

        Assert.Equal(new[] { "success", "record:QuickFix" }, calls);
        Assert.Equal(execution.Id, recorded);
    }

    [Fact]
    public void Wrap_WithoutSuccessStillRecords()
    {
        var recordedIds = new List<Guid>();
        var action = QuickActionObservation.Wrap("Rename", null, (_, id) => recordedIds.Add(id));

        action();

        var id = Assert.Single(recordedIds);
        Assert.NotEqual(Guid.Empty, id);
    }

    [Fact]
    public void Wrap_WithoutExecution_MintsIdentityPerInvocation()
    {
        var recordedIds = new List<Guid>();
        var action = QuickActionObservation.Wrap("Rename", null, (_, id) => recordedIds.Add(id));

        action();
        action();

        Assert.Equal(2, recordedIds.Count);
        Assert.NotEqual(recordedIds[0], recordedIds[1]);
    }

    [Fact]
    public void Wrap_WithPropagatedExecution_ReusesIdentity()
    {
        var recordedIds = new List<Guid>();
        var execution = QuickActionExecution.Begin();
        var action = QuickActionObservation.Wrap("Rename", null, (_, id) => recordedIds.Add(id), execution);

        action();
        action();

        Assert.All(recordedIds, id => Assert.Equal(execution.Id, id));
    }

    [Fact]
    public void Wrap_RequiresRecordCallback()
    {
        Assert.Throws<ArgumentNullException>(() => QuickActionObservation.Wrap("QuickFix", null, null!));
    }
}

public sealed class PendingShortcutActionTrackerTests
{
    private static readonly DateTime Now = new(2026, 6, 2, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    [Fact]
    public void Consume_OnlySuppressesTheMatchingCommandOnce()
    {
        var tracker = new PendingShortcutActionTracker(Lifetime);
        tracker.Mark("cmd.save", Now);

        Assert.False(tracker.Consume("cmd.open-folder", Now));
        Assert.True(tracker.Consume("cmd.save", Now));
        Assert.False(tracker.Consume("cmd.save", Now));
    }

    [Fact]
    public void RepeatedAction_IsNotSuppressedAfterTheFirstDuplicate()
    {
        var tracker = new PendingShortcutActionTracker(Lifetime);
        tracker.Mark("cmd.save", Now);

        Assert.True(tracker.Consume("cmd.save", Now));
        Assert.False(tracker.Consume("cmd.save", Now.AddSeconds(1)));
    }

    [Fact]
    public void Mark_RefreshesTheWindowForTheSameCommand()
    {
        var tracker = new PendingShortcutActionTracker(Lifetime);
        tracker.Mark("cmd.save", Now);
        tracker.Mark("cmd.save", Now.AddSeconds(20));

        Assert.True(tracker.Consume("cmd.save", Now.AddSeconds(49)));
        Assert.False(tracker.Consume("cmd.save", Now.AddSeconds(49)));
    }

    [Fact]
    public void Clear_RemovesOldMarkers()
    {
        var tracker = new PendingShortcutActionTracker(Lifetime);
        tracker.Mark("cmd.save", Now);

        tracker.Clear();

        Assert.False(tracker.Consume("cmd.save", Now));
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(31, false)]
    public void Consume_HonorsThePendingWindowBoundary(int elapsedSeconds, bool expected)
    {
        var tracker = new PendingShortcutActionTracker(Lifetime);
        tracker.Mark("cmd.save", Now);

        Assert.Equal(expected, tracker.Consume("cmd.save", Now.AddSeconds(elapsedSeconds)));
    }

    [Fact]
    public void Mark_IgnoresBlankCommandIds()
    {
        var tracker = new PendingShortcutActionTracker(Lifetime);
        tracker.Mark("   ", Now);

        Assert.False(tracker.Consume("", Now));
        Assert.False(tracker.Consume("   ", Now));
    }
}
