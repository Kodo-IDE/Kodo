// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.Models;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Kodo.Tests;

public sealed class QuickAccessHintEngineTests
{
    private static readonly DateTime Now = new(2026, 6, 2, 9, 0, 0, DateTimeKind.Utc);

    private sealed class FakeStateStore : IQuickAccessHintStateStore
    {
        private readonly Dictionary<string, QuickAccessHintState> _states = new(StringComparer.Ordinal);

        public bool SupportsKaleValue { get; init; }
        public Func<QuickAccessHintCandidate, double>? Adjustment { get; init; }
        public Func<QuickAccessHintCandidate, QuickAccessHintState?, QuickAccessHintContext, string>? TextGenerator { get; init; }

        public bool SupportsKale => SupportsKaleValue;

        public double GetHintKaleAdjustment(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context) =>
            Adjustment?.Invoke(candidate) ?? 0;

        public string GenerateHintText(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context) =>
            TextGenerator?.Invoke(candidate, state, context) ??
            (candidate.Inputs is null ? candidate.Text : InsightKaleHintText.GenerateFallback(candidate.Inputs, InsightKaleHintText.ToneFor(candidate)));

        public QuickAccessHintState? GetQuickAccessHintState(string id) =>
            _states.TryGetValue(id, out var state) ? state : null;

        public void RecordQuickAccessHintShown(string id, DateTime utcNow) => Update(id, state => state with
        {
            ShownCount = state.ShownCount + 1,
            LastShownAtUtc = utcNow,
        });

        public void RecordQuickAccessHintIgnored(string id, DateTime utcNow) => Update(id, state => state with
        {
            DismissCount = state.DismissCount + 1,
            DismissedAtUtc = utcNow,
        });

        public void RecordQuickAccessHintDiscovered(string id, DateTime utcNow) => Update(id, state => state with
        {
            DiscoveredAtUtc = state.DiscoveredAtUtc ?? utcNow,
        });

        public void RecordQuickAccessHintLearned(string id, DateTime utcNow) => Update(id, state => state with
        {
            LearnedAtUtc = state.LearnedAtUtc ?? utcNow,
        });

        private void Update(string id, Func<QuickAccessHintState, QuickAccessHintState> change)
        {
            var current = GetQuickAccessHintState(id) ?? new QuickAccessHintState { Id = id };
            _states[id] = change(current);
        }
    }

    private static Dictionary<string, string> StandardShortcuts() => new(StringComparer.Ordinal)
    {
        ["Save"] = "Ctrl+S",
        ["CommandPalette"] = "Ctrl+Shift+P",
        ["NextProblem"] = "F8",
        ["ChangeAllOccurrences"] = "Ctrl+Shift+L",
        ["FindInFile"] = "Ctrl+F",
        ["FindInProject"] = "Ctrl+Shift+F",
        ["GoToLine"] = "Ctrl+G",
        ["GoToDefinition"] = "F12",
        ["ToggleSplitEditor"] = "Ctrl+\\",
        ["ToggleBookmark"] = "Ctrl+Alt+B",
        ["ShowBookmarksPanel"] = "Ctrl+Shift+B",
        ["NewFile"] = "Ctrl+N",
        ["OpenFile"] = "Ctrl+O",
        ["OpenFolder"] = "Ctrl+K",
        ["QuickAccess"] = "Ctrl+P",
        ["TerminalCopy"] = "Ctrl+Shift+C",
        ["TerminalPaste"] = "Ctrl+V",
        ["TerminalSearch"] = "Ctrl+F",
        ["NewTerminalSession"] = "Ctrl+Shift+`",
        ["ToggleTerminal"] = "Ctrl+J",
        ["ToggleFileExplorer"] = "Ctrl+Shift+E",
        ["ToggleLineComment"] = "Ctrl+/",
        ["DuplicateLineDown"] = "Shift+Alt+Down",
        ["FocusSecondEditorGroup"] = "Ctrl+2",
        ["QuickActions"] = "Ctrl+.",
        ["OpenAtlas"] = "Ctrl+Shift+A",
        ["AtlasFilter"] = "Ctrl+Alt+F",
        ["AtlasFit"] = "Ctrl+Alt+0",
        ["AtlasRevealActiveFile"] = "Ctrl+Alt+A",
        ["AtlasRebuild"] = "Ctrl+Alt+R",
        ["AtlasCollapse"] = "Ctrl+Alt+C",
        ["AtlasExpand"] = "Ctrl+Alt+E",
    };

    private static Dictionary<string, QuickAccessHintCommand> StandardCommands() => new(StringComparer.Ordinal)
    {
        ["cmd.save-all"] = new("cmd.save-all", "Save All", "File", "", ""),
        ["cmd.open-settings"] = new("cmd.open-settings", "Open Settings", "Preferences", "OpenSettings", "Ctrl+,"),
        ["cmd.editor-command"] = new("cmd.editor-command", "Format Document", "Editor", "FormatDocument", "Shift+Alt+F"),
    };

    private static QuickAccessHintContext Context(DateTime utcNow, bool editorFocused = false) => new()
    {
        UtcNow = utcNow,
        EditorFocused = editorFocused,
        FolderOpen = true,
        HasMultipleOpenEditors = false,
        Shortcuts = StandardShortcuts(),
        Commands = StandardCommands(),
        LearningEnabled = true,
        PaletteLearningEnabled = true,
    };

    private static QuickAccessHintCandidate Candidate(
        string id, string group, int benefit = 90, int relevance = 95, int discovery = 80, string shortcutId = "", string commandId = "",
        QuickAccessHintKind kind = QuickAccessHintKind.Workflow, bool urgent = false, bool appNotification = false,
        bool guidance = false, bool purposeful = true, string triggerId = "", string eventKey = "")
    {
        var hintClass = appNotification
            ? QuickAccessHintClass.GeneralNotification
            : guidance
                ? QuickAccessHintClass.Guidance
                : urgent && kind == QuickAccessHintKind.Diagnostic
                    ? QuickAccessHintClass.UrgentDiagnostic
                    : QuickAccessHintClass.Standard;
        return new(id, group, kind, benefit, relevance, discovery, $"{id} text",
            Urgent: urgent, ShortcutId: shortcutId, CommandId: commandId,
            Purposeful: purposeful, Class: hintClass, TriggerId: triggerId,
            EventKey: eventKey.Length > 0 ? eventKey : appNotification ? id : string.Empty);
    }

    [Fact]
    public void DefaultPlaceholder_IsUnchanged()
    {
        Assert.Equal("Search files (> commands, : line, @ symbol)", MainWindow.DefaultQuickAccessPlaceholder);
    }

    [Fact]
    public void NoQualifyingCandidate_LeavesPaletteAtDefault()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());

        var selection = engine.Evaluate(Context(Now));

        Assert.Null(selection);
        Assert.False(engine.HasActiveHint);
    }

    [Fact]
    public void LowValueCandidate_IsRejected()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("low", "low", benefit: 20, relevance: 20, discovery: 0);

        var selection = engine.Evaluate(Context(Now), [candidate]);

        Assert.Null(selection);
    }

    [Fact]
    public void HighValueCandidate_IsSelected()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("useful", "useful", benefit: 95, relevance: 100, discovery: 90);

        var selection = engine.Evaluate(Context(Now), [candidate]);

        Assert.NotNull(selection);
        Assert.Equal("useful", selection!.Id);
        Assert.True(engine.HasActiveHint);
    }

    [Fact]
    public void HintDoesNotRotate_WhenTheClockMovesOnlySlightly()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with { CaretLineCount = 600 };
        var first = engine.Evaluate(context);
        Assert.NotNull(first);

        engine.ClearActive();
        var second = engine.Evaluate(context with { UtcNow = Now.AddSeconds(12) });
        var third = engine.Evaluate(context with { UtcNow = Now.AddMinutes(5) });

        Assert.NotEqual(first!.Id, second?.Id);
        Assert.NotEqual(first.Id, third?.Id);
    }

    [Fact]
    public void RecentExposure_BlocksUntilTheCooldownEnds()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var candidate = Candidate("repeat", "repeat");

        Assert.NotNull(engine.Evaluate(Context(Now), [candidate]));
        engine.ClearActive();

        Assert.Null(engine.Evaluate(Context(Now.AddMinutes(10)), [candidate]));
        Assert.NotNull(engine.Evaluate(Context(Now.AddMinutes(21)), [candidate]));
        engine.ClearActive();
        Assert.Null(engine.Evaluate(Context(Now.AddMinutes(30)), [candidate]));
        Assert.Equal(2, store.GetQuickAccessHintState("repeat")!.ShownCount);
        Assert.Equal(0, store.GetQuickAccessHintState("repeat")!.DismissCount);
    }

    [Fact]
    public void NextHint_CanFollowImmediately()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var first = Candidate("first", "first");
        Assert.NotNull(engine.Evaluate(Context(Now), [first]));
        engine.ClearActive();

        var second = engine.Evaluate(Context(Now.AddSeconds(8)), [Candidate("second", "second")]);
        var third = engine.Evaluate(Context(Now.AddSeconds(16)), [Candidate("third", "third")]);

        Assert.Equal("second", second!.Id);
        Assert.Equal("third", third!.Id);
    }

    [Fact]
    public void PassiveIgnore_HonoursCooldownButDoesNotBlockOtherHints()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var ignored = Candidate("ignored", "ignored");
        var other = Candidate("other", "other", kind: QuickAccessHintKind.Discovery);
        Assert.Equal("ignored", engine.Evaluate(Context(Now), [ignored])!.Id);
        Assert.True(engine.NoteIgnored(Now.AddSeconds(2)));

        Assert.Null(engine.Evaluate(Context(Now.AddSeconds(20)), [ignored]));
        var otherSelection = engine.Evaluate(Context(Now.AddSeconds(25)), [other]);

        Assert.Equal("other", otherSelection!.Id);
    }

    [Fact]
    public void PassiveIgnore_CanReappearAfterCooldown()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("selection", "selection");
        Assert.Equal("selection", engine.Evaluate(Context(Now), [candidate])!.Id);
        Assert.True(engine.NoteIgnored(Now.AddSeconds(1)));

        Assert.Null(engine.Evaluate(Context(Now.AddSeconds(50)), [candidate]));
        Assert.Equal("selection", engine.Evaluate(Context(Now.AddMinutes(21)), [candidate])!.Id);
    }

    [Fact]
    public void RepeatedPassiveIgnores_ExtendTheCooldown()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var candidate = Candidate("selection", "selection");
        var at = Now;
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal("selection", engine.Evaluate(Context(at), [candidate])!.Id);
            Assert.True(engine.NoteIgnored(at.AddSeconds(1)));
            at = at.AddMinutes(21);
        }

        Assert.Equal(2, store.GetQuickAccessHintState("selection")!.ShownCount);
        Assert.Null(engine.Evaluate(Context(Now.AddMinutes(55)), [candidate]));
    }

    [Fact]
    public void LearnedShortcut_SuppressesRedundantSuggestions()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var save = Candidate("save-one", "save", shortcutId: "Save");
        Assert.NotNull(engine.Evaluate(Context(Now, editorFocused: true) with { FolderOpen = false }, [save]));
        engine.ClearActive();

        engine.NoteShortcutUsed("Save", Now.AddSeconds(3));
        var later = engine.Evaluate(Context(Now.AddMinutes(31), editorFocused: true) with { FolderOpen = false }, [save]);
        var related = Candidate("save-other", "save-other", shortcutId: "Save");
        var relatedLater = engine.Evaluate(Context(Now.AddMinutes(62), editorFocused: true) with { FolderOpen = false }, [related]);

        Assert.NotEqual("save-one", later?.Id);
        Assert.NotEqual("save-other", later?.Id);
        Assert.NotEqual("save-other", relatedLater?.Id);
    }

    [Fact]
    public void RepeatedPaletteQuery_ProducesShortcutSuggestion()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            QueryAssociations = [new InsightQueryAssociation("format document", "cmd.editor-command", 0.9, Now)],
            PalettePreferences = [new InsightPaletteCommandPreference("cmd.editor-command", 0.9, Now)],
        };
        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(1));

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.StartsWith("next-time:query:", selection!.Id, StringComparison.Ordinal);
        Assert.StartsWith("Next time:", selection.Text, StringComparison.Ordinal);
        Assert.Contains("Shift+Alt+F", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LongCommandNames_AreNotTruncatedInQuickAccessHints()
    {
        var longTitle = "Toggle the Secondary Editor Pane Layout";
        var commandId = "cmd.long-command";
        var context = Context(Now, editorFocused: true) with
        {
            Commands = new Dictionary<string, QuickAccessHintCommand>(StringComparer.Ordinal)
            {
                [commandId] = new(commandId, longTitle, "Editor", "", ""),
            },
            PalettePreferences = [new InsightPaletteCommandPreference(commandId, 0.9, Now)],
        };
        var engine = new QuickAccessHintEngine(new FakeStateStore());

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.Contains(longTitle, selection!.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("…", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void NextTimeHint_RequiresAnInefficientAction()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now) with
        {
            QueryAssociations = [new InsightQueryAssociation("format document", "cmd.editor-command", 0.9, Now)],
        };

        Assert.Null(engine.Evaluate(context));

        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(1));

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.StartsWith("next-time:query:", selection!.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void NextTimeHint_IsConsumedAfterItIsShown()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now) with
        {
            QueryAssociations = [new InsightQueryAssociation("format document", "cmd.editor-command", 0.9, Now)],
        };
        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(1));

        Assert.StartsWith("next-time:query:", engine.Evaluate(context)!.Id, StringComparison.Ordinal);
        engine.ClearActive();

        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddSeconds(9) }));

        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(10));
        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddSeconds(11) }));
        Assert.StartsWith("next-time:query:", engine.Evaluate(context with { UtcNow = Now.AddMinutes(22) })!.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void ActiveHint_ChangesWhenItStopsBeingValid()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("volatile", "volatile");
        Assert.NotNull(engine.Evaluate(Context(Now), [candidate]));
        Assert.Equal("volatile", engine.ActiveHintId);

        var next = engine.Evaluate(Context(Now.AddSeconds(3)), []);

        Assert.Null(next);
        Assert.False(engine.HasActiveHint);
    }

    [Fact]
    public void StillValidHint_DoesNotChangeOnEveryStateUpdate()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var candidate = Candidate("stable", "stable");
        var first = engine.Evaluate(Context(Now), [candidate]);
        var second = engine.Evaluate(Context(Now.AddSeconds(4)), [candidate]);
        var third = engine.Evaluate(Context(Now.AddSeconds(7)), [candidate]);

        Assert.Equal("stable", first!.Id);
        Assert.Equal("stable", second!.Id);
        Assert.Equal("stable", third!.Id);
        Assert.Equal(1, store.GetQuickAccessHintState("stable")!.ShownCount);
    }

    [Fact]
    public void MultipleUnsavedFiles_ProduceSaveAllHint()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with { DirtyTabCount = 3, AutoSaveEnabled = false };

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.Equal("save-all", selection!.Id);
        Assert.Contains("3 files are unsaved", selection.Text, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Shift+P", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleUnsavedFile_ProducesUnsavedNotification()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with { DirtyTabCount = 1, AutoSaveEnabled = false };

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.Equal("save-one", selection!.Id);
        Assert.Contains("1 file has unsaved changes", selection.Text, StringComparison.Ordinal);
        Assert.Contains("Ctrl+S", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceControlState_ProducesActionableNotification()
    {
        var commands = StandardCommands();
        commands["cmd.git-push"] = new("cmd.git-push", "Push", "Git", "", "");
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            Commands = commands,
            SourceControlAhead = 2,
        };

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.Equal("git-push", selection!.Id);
        Assert.Contains("2 unpushed commits", selection.Text, StringComparison.Ordinal);
        Assert.Contains("Push", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void GeneralNotification_ShowsOncePerSessionDespiteLearningAndCooldown()
    {
        var store = new FakeStateStore();
        store.RecordQuickAccessHintShown("app-notice", Now.AddMinutes(-1));
        store.RecordQuickAccessHintLearned("app-notice", Now.AddMinutes(-2));
        var engine = new QuickAccessHintEngine(store);
        var candidate = Candidate("app-notice", "app-notice", benefit: 20, relevance: 20, discovery: 0, appNotification: true);

        Assert.True(QuickAccessHintScoring.Score(candidate, null, Now) < QuickAccessHintScoring.MinimumUsefulness);
        Assert.Equal("app-notice", engine.Evaluate(Context(Now), [candidate])!.Id);
        Assert.True(engine.NoteExpired(Now.AddSeconds(8)));
        Assert.Null(engine.Evaluate(Context(Now.AddSeconds(9)), [candidate]));
        Assert.Null(engine.Evaluate(Context(Now.AddHours(1)), [candidate]));

        var nextStartup = new QuickAccessHintEngine(store);
        Assert.Equal("app-notice", nextStartup.Evaluate(Context(Now.AddHours(2)), [candidate])!.Id);
    }

    [Fact]
    public void GeneralNotification_IgnoredDoesNotReturnThisSession()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("app-notice", "app-notice", appNotification: true);
        Assert.Equal("app-notice", engine.Evaluate(Context(Now), [candidate])!.Id);
        Assert.True(engine.NoteIgnored(Now.AddSeconds(1)));

        Assert.Null(engine.Evaluate(Context(Now.AddSeconds(2)), [candidate]));
        Assert.Null(engine.Evaluate(Context(Now.AddHours(1)), [candidate]));
    }

    [Fact]
    public void GeneralNotification_InterruptedByUrgentDiagnosticReturnsForAFullDisplay()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var notice = Candidate("notice", "notice", appNotification: true);
        var urgent = Candidate("problems:1", "problems", kind: QuickAccessHintKind.Diagnostic, urgent: true);
        var context = Context(Now);
        Assert.Equal("notice", engine.Evaluate(context, [notice])!.Id);

        Assert.Equal("problems:1", engine.Evaluate(context with { UtcNow = Now.AddSeconds(2) }, [notice, urgent])!.Id);
        Assert.True(engine.NoteExpired(Now.AddSeconds(10)));
        Assert.Equal("notice", engine.Evaluate(context with { UtcNow = Now.AddSeconds(11) }, [notice])!.Id);
        Assert.True(engine.NoteExpired(Now.AddSeconds(19)));
        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddSeconds(20) }, [notice]));
    }

    [Fact]
    public void GeneralNotifications_EachShowOncePerSession()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var first = Candidate("first-notice", "first-notice", benefit: 90, relevance: 90, discovery: 90, appNotification: true);
        var second = Candidate("second-notice", "second-notice", benefit: 20, relevance: 20, discovery: 0, appNotification: true);
        Assert.Equal("first-notice", engine.Evaluate(Context(Now), [first, second])!.Id);
        Assert.True(engine.NoteExpired(Now.AddSeconds(8)));
        Assert.Equal("second-notice", engine.Evaluate(Context(Now.AddSeconds(9)), [first, second])!.Id);
        Assert.True(engine.NoteExpired(Now.AddSeconds(17)));
        Assert.Null(engine.Evaluate(Context(Now.AddSeconds(18)), [first, second]));
    }

    [Fact]
    public void GeneralNotification_RanksAboveGuidanceAndStandardHints()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with { HasSelection = true };
        var standard = Candidate("standard", "standard", benefit: 100, relevance: 100, discovery: 100);
        var guidance = Candidate("guidance", "guidance", benefit: 20, relevance: 20, discovery: 0,
            guidance: true, purposeful: false, triggerId: QuickAccessGuidance.Selection);
        var notification = Candidate("notice", "notice", benefit: 20, relevance: 20, discovery: 0, appNotification: true);

        Assert.Equal("notice", engine.Evaluate(context, [standard, guidance, notification])!.Id);
    }

    [Fact]
    public void GeneralCatalogHints_AreAppNotifications_ButGuidanceIsNot()
    {
        var commands = StandardCommands();
        commands["cmd.marketplace-update-all"] = new("cmd.marketplace-update-all", "Update All", "Extensions", "", "");
        var context = Context(Now, editorFocused: true) with
        {
            HasSelection = true,
            Commands = commands,
            ExtensionUpdatesAvailable = 1,
        };
        var candidates = QuickAccessHintCatalog.Build(context);

        Assert.True(Assert.Single(candidates, candidate => candidate.Id == "extension-updates").AppNotification);
        Assert.False(Assert.Single(candidates, candidate => candidate.Id == "change-all").AppNotification);
        Assert.True(Assert.Single(candidates, candidate => candidate.Id == "change-all").Guidance);
    }

    [Fact]
    public void Guidance_BypassesThresholdAndPurposefulGateButKeepsCooldownAndLearning()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            HasSelection = true,
            Shortcuts = new Dictionary<string, string>(StringComparer.Ordinal),
        };
        var candidate = Candidate("guidance", "guidance", benefit: 20, relevance: 20, discovery: 0,
            shortcutId: "ChangeAllOccurrences", purposeful: false, guidance: true, triggerId: QuickAccessGuidance.Selection);

        Assert.True(QuickAccessHintScoring.Score(candidate, null, Now) < QuickAccessHintScoring.MinimumUsefulness);
        Assert.Equal("guidance", engine.Evaluate(context, [candidate])!.Id);
        engine.ClearActive();
        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddMinutes(10) }, [candidate]));

        engine.NoteShortcutUsed("ChangeAllOccurrences", Now.AddMinutes(21));
        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddMinutes(22) }, [candidate]));
    }

    [Fact]
    public void GuidanceHints_RequireTheirContextTriggers()
    {
        var noTrigger = Context(Now, editorFocused: true) with
        {
            CaretLineHasText = true,
            HasBookmarks = false,
            ActiveFileBookmarkCount = 2,
            BookmarksPanelVisible = true,
        };
        var noTriggerIds = QuickAccessHintCatalog.Build(noTrigger).Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("definition", noTriggerIds);
        Assert.DoesNotContain("bookmarks-active-file", noTriggerIds);
        Assert.DoesNotContain("bookmarks-open", noTriggerIds);
        Assert.DoesNotContain("terminal-open", noTriggerIds);
        Assert.DoesNotContain("explorer-open", noTriggerIds);
        Assert.Contains("find-in-project", noTriggerIds);
        Assert.Contains("bookmark-toggle", noTriggerIds);

        var triggered = noTrigger with
        {
            CaretOnIdentifier = true,
            BookmarksPanelVisible = false,
            HiddenTerminalSessionCount = 1,
            ExplorerVisible = false,
        };
        var triggeredCandidates = QuickAccessHintCatalog.Build(triggered);
        Assert.True(Assert.Single(triggeredCandidates, candidate => candidate.Id == "definition").Guidance);
        Assert.True(Assert.Single(triggeredCandidates, candidate => candidate.Id == "bookmarks-active-file").Guidance);
        Assert.True(Assert.Single(triggeredCandidates, candidate => candidate.Id == "terminal-open").Guidance);
        Assert.False(Assert.Single(triggeredCandidates, candidate => candidate.Id == "find-in-project").Guidance);
        Assert.False(Assert.Single(triggeredCandidates, candidate => candidate.Id == "bookmark-toggle").Guidance);
        Assert.False(Assert.Single(triggeredCandidates, candidate => candidate.Id == "explorer-open").Guidance);
    }

    [Fact]
    public void GuidanceText_MustMatchItsContextFacts()
    {
        var candidate = new QuickAccessHintCandidate(
            "bookmarks-active-file", "bookmarks-active-file", QuickAccessHintKind.Workflow,
            90, 95, 80, string.Empty, WorkflowEvidence: true, ShortcutId: "ShowBookmarksPanel",
            Inputs: new QuickAccessHintInputs("shortcut", Shortcut: "Ctrl+Shift+B", Action: "open the bookmarks panel"),
            Class: QuickAccessHintClass.Guidance, TriggerId: QuickAccessGuidance.ActiveFileBookmarks);
        var context = Context(Now, editorFocused: true) with
        {
            ActiveFileBookmarkCount = 2,
            Shortcuts = new Dictionary<string, string>(StringComparer.Ordinal),
        };

        var invalidStore = new FakeStateStore
        {
            TextGenerator = (_, _, _) => "Press Ctrl+Shift+B to open the panel.",
        };
        Assert.Null(new QuickAccessHintEngine(invalidStore).Evaluate(context, [candidate]));

        var validStore = new FakeStateStore
        {
            TextGenerator = (_, _, _) => "Press Ctrl+Shift+B to open the bookmarks panel.",
        };
        Assert.Equal("bookmarks-active-file", new QuickAccessHintEngine(validStore).Evaluate(context, [candidate])!.Id);
    }

    [Fact]
    public void CaretOnIdentifier_HandlesBoundaries()
    {
        Assert.True(MainWindow.IsCaretOnIdentifier("foo.", 4));
        Assert.True(MainWindow.IsCaretOnIdentifier("foo", 4));
        Assert.True(MainWindow.IsCaretOnIdentifier("foo_bar + 1", 4));
        Assert.False(MainWindow.IsCaretOnIdentifier("123.", 3));
        Assert.False(MainWindow.IsCaretOnIdentifier("foo + bar", 5));
        Assert.False(MainWindow.IsCaretOnIdentifier(string.Empty, 1));
    }

    [Fact]
    public void GuidanceCandidates_UseRegisteredTriggers()
    {
        var editor = Context(Now, editorFocused: true) with
        {
            HasSelection = true,
            CaretLineHasText = true,
            CaretOnIdentifier = true,
            CaretLineCount = 600,
            CaretIndentLevel = 4,
            SplitVisible = true,
            HasMultipleOpenEditors = true,
            HiddenTerminalSessionCount = 1,
            ActiveFileBookmarkCount = 2,
            TerminalVisible = false,
        };
        var terminal = editor with
        {
            TerminalFocused = true,
            TerminalVisible = true,
            TerminalSessionCount = 1,
            TerminalHasSelection = true,
            TerminalHasOutput = true,
            TerminalHasLiveProcess = true,
        };
        var catalog = QuickAccessHintCatalog.Build(editor).Concat(QuickAccessHintCatalog.Build(terminal)).ToList();
        var guidance = catalog.Where(candidate => candidate.Class == QuickAccessHintClass.Guidance).ToList();

        Assert.NotEmpty(guidance);
        Assert.All(guidance, candidate => Assert.True(QuickAccessGuidance.Exists(candidate.TriggerId)));
        Assert.All(catalog.Where(candidate => candidate.Class == QuickAccessHintClass.GeneralNotification),
            candidate => Assert.False(string.IsNullOrEmpty(candidate.EventKey)));

        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var missingTrigger = Candidate("guidance", "guidance", benefit: 100, relevance: 100, discovery: 100,
            purposeful: false, guidance: true);
        var unknownTrigger = missingTrigger with { TriggerId = "unknown" };
        Assert.Null(engine.Evaluate(Context(Now), [missingTrigger]));
        Assert.Null(engine.Evaluate(Context(Now), [unknownTrigger]));
    }

    [Fact]
    public void ActiveGuidance_ClearsWhenItsTriggerStopsBeingTrue()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("guidance", "guidance", guidance: true, triggerId: QuickAccessGuidance.Selection);
        var active = Context(Now, editorFocused: true) with
        {
            HasSelection = true,
            Shortcuts = new Dictionary<string, string>(StringComparer.Ordinal),
        };
        Assert.Equal("guidance", engine.Evaluate(active, [candidate])!.Id);

        var next = engine.Evaluate(active with { HasSelection = false, UtcNow = Now.AddSeconds(2) }, [candidate]);

        Assert.Null(next);
        Assert.False(engine.HasActiveHint);
    }

    [Fact]
    public void TerminalGuidance_RequiresSelectionOutputLiveProcessAndSession()
    {
        var context = Context(Now) with { TerminalFocused = true, TerminalSupported = true };
        var plain = QuickAccessHintCatalog.Build(context).Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("terminal-copy", plain);
        Assert.DoesNotContain("terminal-search", plain);
        Assert.DoesNotContain("terminal-paste", plain);
        Assert.Contains("terminal-new", plain);

        var deadSession = context with
        {
            TerminalHasSelection = true,
            TerminalHasOutput = true,
            TerminalSessionCount = 1,
        };
        var deadIds = QuickAccessHintCatalog.Build(deadSession).Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("terminal-copy", deadIds);
        Assert.Contains("terminal-search", deadIds);
        Assert.DoesNotContain("terminal-paste", deadIds);

        var ready = deadSession with { TerminalHasLiveProcess = true };
        var candidates = QuickAccessHintCatalog.Build(ready);
        var copy = Assert.Single(candidates, candidate => candidate.Id == "terminal-copy");
        var search = Assert.Single(candidates, candidate => candidate.Id == "terminal-search");
        var paste = Assert.Single(candidates, candidate => candidate.Id == "terminal-paste");
        Assert.Equal(QuickAccessGuidance.TerminalSelection, copy.TriggerId);
        Assert.Equal(QuickAccessGuidance.TerminalOutput, search.TriggerId);
        Assert.Equal(QuickAccessGuidance.TerminalReady, paste.TriggerId);
        Assert.True(copy.Guidance && search.Guidance && paste.Guidance);
    }

    [Fact]
    public void SearchSelection_IsGuidanceWithTheSelectionTrigger()
    {
        var commands = StandardCommands();
        commands["cmd.search-selection"] = new("cmd.search-selection", "Search Selection", "Search", "", "");
        var context = Context(Now, editorFocused: true) with
        {
            HasSelection = true,
            Commands = commands,
        };
        var candidate = Assert.Single(QuickAccessHintCatalog.Build(context), entry => entry.Id == "search-selection");

        Assert.Equal(QuickAccessHintClass.Guidance, candidate.Class);
        Assert.Equal(QuickAccessGuidance.Selection, candidate.TriggerId);
    }

    [Fact]
    public void LearnedActionIdentity_SuppressesRenamedCandidates()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        engine.NoteShortcutUsed("GoToDefinition", Now);
        var renamed = Candidate("definition-renamed", "definition-renamed",
            commandId: "cmd.go-to-definition", purposeful: true);

        Assert.Null(engine.Evaluate(Context(Now, editorFocused: true), [renamed]));
    }

    [Fact]
    public void KaleSignal_CanPromoteAHintFromBelowTheStaticThreshold()
    {
        var store = new FakeStateStore
        {
            SupportsKaleValue = true,
            Adjustment = candidate => string.Equals(candidate.Id, "kale-choice", StringComparison.Ordinal) ? 36 : 0,
        };
        var engine = new QuickAccessHintEngine(store);
        var candidate = Candidate("kale-choice", "kale-choice", benefit: 40, relevance: 50, discovery: 20);

        Assert.True(QuickAccessHintScoring.Score(candidate, null, Now) < QuickAccessHintScoring.MinimumUsefulness);
        var selection = engine.Evaluate(Context(Now), [candidate]);

        Assert.NotNull(selection);
        Assert.Equal("kale-choice", selection!.Id);
    }

    [Fact]
    public void KaleHintText_GeneratesSpecificUrgentWording()
    {
        var inputs = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 3);

        var text = InsightKaleHintText.GenerateFallback(inputs, "urgent");

        Assert.Contains("3 files are unsaved", text, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Shift+P", text, StringComparison.Ordinal);
        Assert.Contains("Save All", text, StringComparison.Ordinal);
        Assert.DoesNotContain("…", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FillerHint_IsNotShownWithoutKaleEvidence()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var filler = Candidate("filler", "filler") with { Purposeful = false };

        Assert.Null(engine.Evaluate(Context(Now), [filler]));
    }

    [Fact]
    public void FillerHint_CanBeShownWhenKaleLearnsIt()
    {
        var store = new FakeStateStore
        {
            SupportsKaleValue = true,
            Adjustment = candidate => string.Equals(candidate.Id, "filler", StringComparison.Ordinal) ? 20 : 0,
        };
        var engine = new QuickAccessHintEngine(store);
        var filler = Candidate("filler", "filler") with { Purposeful = false };

        var selection = engine.Evaluate(Context(Now), [filler]);

        Assert.NotNull(selection);
        Assert.Equal("filler", selection!.Id);
    }

    [Fact]
    public void LearnedHints_ThatContradictCurrentStateAreNotSuggested()
    {
        var commands = StandardCommands();
        commands["cmd.close-folder"] = new("cmd.close-folder", "Close Folder", "File", "CloseFolder", "Ctrl+Shift+W");
        commands["cmd.save"] = new("cmd.save", "Save", "File", "Save", "Ctrl+S");
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            Focus = "editor",
            FolderOpen = false,
            AutoSaveEnabled = true,
            DirtyTabCount = 1,
            Commands = commands,
            PalettePreferences =
            [
                new InsightPaletteCommandPreference("cmd.close-folder", 0.9, Now),
                new InsightPaletteCommandPreference("cmd.save", 0.9, Now),
            ],
        };

        Assert.Null(engine.Evaluate(context));
    }

    [Fact]
    public void SingleExtensionUpdateWithoutAName_UsesSingularWording()
    {
        var commands = StandardCommands();
        commands["cmd.marketplace-update-all"] = new("cmd.marketplace-update-all", "Update All", "Extensions", "", "");
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now) with
        {
            Commands = commands,
            ExtensionUpdatesAvailable = 1,
            ExtensionUpdateName = "",
        };

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.Equal("extension-updates", selection!.Id);
        Assert.Contains("1 extension update", selection.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("1 extension updates", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleStagedChange_UsesSingularWording()
    {
        var commands = StandardCommands();
        commands["cmd.git-commit"] = new("cmd.git-commit", "Commit", "Git", "", "");
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now) with
        {
            Commands = commands,
            SourceControlStagedCount = 1,
        };

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.Equal("git-commit-staged", selection!.Id);
        Assert.Contains("1 ", selection.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("1 changes", selection.Text, StringComparison.Ordinal);
        Assert.Contains("staged", selection.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("commit", selection.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExpiredHint_IsClearedWithoutCountingAsAnIgnore()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var hint = Candidate("expiry", "expiry");
        Assert.Equal("expiry", engine.Evaluate(Context(Now), [hint])!.Id);

        Assert.True(engine.NoteExpired(Now.AddSeconds(8)));

        Assert.False(engine.HasActiveHint);
        var state = store.GetQuickAccessHintState("expiry");
        Assert.NotNull(state);
        Assert.Null(state!.DismissedAtUtc);
        Assert.Equal(1, state.ShownCount);
    }

    [Fact]
    public void UnavailableCommandsAndShortcuts_AreNeverSuggested()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            DirtyTabCount = 3,
            AutoSaveEnabled = false,
            HasSelection = true,
            Commands = new Dictionary<string, QuickAccessHintCommand>(StringComparer.Ordinal),
            Shortcuts = new Dictionary<string, string>(StringComparer.Ordinal),
            QueryAssociations = [new InsightQueryAssociation("save all", "cmd.save-all", 0.9, Now)],
        };

        var selection = engine.Evaluate(context);

        Assert.Null(selection);
    }

    [Fact]
    public void NaturalExpiry_IsNotTreatedAsAnIgnore()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var hint = Candidate("expiry", "expiry");
        Assert.Equal("expiry", engine.Evaluate(Context(Now), [hint])!.Id);

        engine.ClearActive();

        var state = store.GetQuickAccessHintState("expiry");
        Assert.NotNull(state);
        Assert.Null(state!.DismissedAtUtc);
        Assert.Equal(1, state.ShownCount);
    }

    [Fact]
    public void DiscoveredCommand_RaisesItsShortcutHint()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var suggestion = Candidate("insight-query:cmd.editor-command", "shortcut:FormatDocument",
            shortcutId: "FormatDocument", commandId: "cmd.editor-command");
        Assert.NotNull(engine.Evaluate(Context(Now), [suggestion]));
        engine.ClearActive();

        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(5));
        var later = engine.Evaluate(Context(Now.AddHours(13)), [suggestion]);

        Assert.NotNull(later);
        Assert.Equal(suggestion.Id, later!.Id);
    }

    [Fact]
    public void ActiveHint_ExposesTheShortcutAndCommandToRun()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("hinted", "hinted", shortcutId: "FormatDocument", commandId: "cmd.editor-command");

        var selection = engine.Evaluate(Context(Now), [candidate]);

        Assert.NotNull(selection);
        Assert.Equal("FormatDocument", selection!.ShortcutId);
        Assert.Equal("cmd.editor-command", selection.CommandId);
    }

    [Fact]
    public void SelectionHint_WinsWhenTextIsSelected()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with { HasSelection = true, CaretLineHasText = true };

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.Equal("change-all", selection!.Id);
        Assert.Contains("Ctrl+Shift+L", selection.Text, StringComparison.Ordinal);
        Assert.Contains("renames every match", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectionHint_RepeatsOnlyAfterItsCooldown()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with { HasSelection = true };

        Assert.Equal("change-all", engine.Evaluate(context)!.Id);
        engine.ClearActive();
        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddMinutes(10) }));
        Assert.Equal("change-all", engine.Evaluate(context with { UtcNow = Now.AddMinutes(21) })!.Id);
    }

    [Fact]
    public void Hint_CanShowInsideTheCrossCategoryQuietPeriod()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        Assert.Equal("workflow", engine.Evaluate(Context(Now), [Candidate("workflow", "workflow")])!.Id);
        engine.ClearActive();

        var selection = engine.Evaluate(Context(Now.AddSeconds(30)), [Candidate("selection", "selection")]);

        Assert.Equal("selection", selection!.Id);
    }

    [Fact]
    public void GeneralNotification_InterruptsAnActiveHint()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        Assert.Equal("workflow", engine.Evaluate(Context(Now), [Candidate("workflow", "workflow")])!.Id);

        var selection = engine.Evaluate(Context(Now.AddSeconds(1)),
            [Candidate("workflow", "workflow"), Candidate("notice", "notice", appNotification: true)]);

        Assert.Equal("notice", selection!.Id);
    }

    [Fact]
    public void ActiveHint_DoesNotSwitchToOtherCandidates()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var first = Candidate("selection-a", "selection-a");
        var second = Candidate("selection-b", "selection-b");

        var selected = engine.Evaluate(Context(Now), [first, second]);
        var repeated = engine.Evaluate(Context(Now.AddSeconds(2)), [first, second]);

        Assert.NotNull(selected);
        Assert.Equal(selected!.Id, repeated!.Id);
        Assert.Equal(1, store.GetQuickAccessHintState(selected.Id)!.ShownCount);
    }

    [Fact]
    public void TerminalFocus_KeepsOneHintActive()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var context = Context(Now) with { TerminalFocused = true, TerminalSupported = true };

        var selected = engine.Evaluate(context);
        var repeated = engine.Evaluate(context with { UtcNow = Now.AddSeconds(3) });

        Assert.NotNull(selected);
        Assert.StartsWith("terminal-", selected!.Id, StringComparison.Ordinal);
        Assert.Equal(selected.Id, repeated!.Id);
        Assert.Equal(1, store.GetQuickAccessHintState(selected.Id)!.ShownCount);
    }

    [Fact]
    public void Hint_HonoursItsCooldown()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now);
        var candidate = Candidate("selection", "selection");
        Assert.Equal("selection", engine.Evaluate(context, [candidate])!.Id);
        engine.ClearActive();

        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddSeconds(10) }, [candidate]));
        Assert.Equal("selection", engine.Evaluate(context with { UtcNow = Now.AddMinutes(21) }, [candidate])!.Id);
    }

    [Fact]
    public void Hint_StillHonoursLearning()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        engine.NoteShortcutUsed("ChangeAllOccurrences", Now);

        var selection = engine.Evaluate(Context(Now.AddMinutes(1)),
            [Candidate("change-all", "selection", shortcutId: "ChangeAllOccurrences")]);

        Assert.Null(selection);
    }

    [Fact]
    public void Hint_DoesNotRetireAfterRepeatedShows()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("selection", "selection");
        var at = Now;
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal("selection", engine.Evaluate(Context(at), [candidate])!.Id);
            engine.ClearActive();
            at = at.AddHours(25);
        }

        Assert.Equal("selection", engine.Evaluate(Context(at), [candidate])!.Id);
    }

    [Fact]
    public void OpenPalette_ClearsTheActiveHintAndShowsNothing()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var hint = Candidate("workflow", "workflow");
        Assert.Equal("workflow", engine.Evaluate(Context(Now), [hint])!.Id);

        var selection = engine.Evaluate(Context(Now.AddSeconds(3)) with { PaletteOpen = true }, [hint]);

        Assert.Null(selection);
        Assert.False(engine.HasActiveHint);
    }

    [Fact]
    public void DisabledHints_ProduceNothing()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("useful", "useful", benefit: 95, relevance: 100, discovery: 90);

        var selection = engine.Evaluate(Context(Now) with { HintsEnabled = false }, [candidate]);

        Assert.Null(selection);
        Assert.False(engine.HasActiveHint);
    }

    [Fact]
    public void IntroHint_AppearsOnlyWithoutHintHistory()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());

        var intro = engine.Evaluate(Context(Now) with { HasHintHistory = false });
        var withoutIntro = engine.Evaluate(Context(Now) with { HasHintHistory = true });

        Assert.NotNull(intro);
        Assert.Equal("hint-intro", intro!.Id);
        Assert.Equal("Quick Access Hints appear here as you work.", intro.Text);
        Assert.Null(withoutIntro);
    }

    [Fact]
    public void MalformedHintState_LoadsSafely()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("quick-actions-learning.json");
        File.WriteAllText(path, """
        {
          "Version": 6,
          "Hints": {
            "good": { "ShownCount": -4, "DismissCount": -2, "IntroducedUtcTicks": -1, "LastShownUtcTicks": 9223372036854775807 },
            " padded ": { "ShownCount": 2 },
            "": { "ShownCount": 4 },
            "nul": null
          }
        }
        """);

        var store = InsightLearningStore.Load(path);
        var state = store.GetQuickAccessHintState("good");

        Assert.False(store.LoadFailed);
        Assert.NotNull(state);
        Assert.Equal(0, state!.ShownCount);
        Assert.Equal(0, state.DismissCount);
        Assert.Null(state.LastShownAtUtc);
        Assert.Null(store.GetQuickAccessHintState(string.Empty));
        Assert.Null(store.GetQuickAccessHintState("nul"));
        Assert.Equal(2, store.GetQuickAccessHintState("padded")!.ShownCount);
    }

    [Fact]
    public void HintStates_RoundTripThroughTheLearningStore()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("quick-actions-learning.json");
        var store = new InsightLearningStore(path);
        store.RecordQuickAccessHintShown("hint", Now);
        store.RecordQuickAccessHintIgnored("hint", Now.AddMinutes(1));
        store.Save();

        var reloaded = InsightLearningStore.Load(path);
        var state = reloaded.GetQuickAccessHintState("hint");

        Assert.NotNull(state);
        Assert.Equal(1, state!.ShownCount);
        Assert.Equal(1, state.DismissCount);
        Assert.Equal(Now.AddMinutes(1), state.DismissedAtUtc);
    }

    [Fact]
    public void AtlasHints_AppearOnlyOnTheAtlasPage()
    {
        var onAtlas = Context(Now) with { AtlasVisible = true };
        var atlasIds = QuickAccessHintCatalog.Build(onAtlas).Select(candidate => candidate.Id).ToList();

        Assert.Contains("atlas-filter", atlasIds);
        Assert.Contains("atlas-reveal", atlasIds);
        Assert.Contains("atlas-activate", atlasIds);

        var awayIds = QuickAccessHintCatalog.Build(Context(Now, editorFocused: true)).Select(candidate => candidate.Id).ToList();

        Assert.DoesNotContain("atlas-filter", awayIds);
        Assert.Contains("atlas-open", awayIds);
    }

    [Fact]
    public void AtlasPage_SelectsAnAtlasHint()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());

        var selection = engine.Evaluate(Context(Now) with { AtlasVisible = true });

        Assert.NotNull(selection);
        Assert.StartsWith("atlas-", selection!.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void FutureHintTimestamps_AreIgnored()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("quick-actions-learning.json");
        var future = DateTime.UtcNow.AddDays(1).Ticks;
        File.WriteAllText(path, $$"""
        {
          "Version": 6,
          "Hints": {
            "future": { "LastShownUtcTicks": {{future}}, "IntroducedUtcTicks": {{future}} }
          }
        }
        """);

        var state = InsightLearningStore.Load(path).GetQuickAccessHintState("future");

        Assert.NotNull(state);
        Assert.Null(state!.LastShownAtUtc);
    }

    [Fact]
    public void Score_UsesTheFullDocumentedWeightsAndWorkflowEvidence()
    {
        var candidate = Candidate("score", "score", benefit: 100, relevance: 100, discovery: 100);

        Assert.Equal(1.0,
            QuickAccessHintScoring.BenefitWeight + QuickAccessHintScoring.RelevanceWeight +
            QuickAccessHintScoring.DiscoveryWeight + QuickAccessHintScoring.WorkflowWeight, 6);
        Assert.Equal(92.2, QuickAccessHintScoring.Score(candidate, null, Now), 3);
        Assert.Equal(100.2, QuickAccessHintScoring.Score(candidate with { WorkflowEvidence = true }, null, Now), 3);
    }

    [Fact]
    public void Score_RejectsEmptyTextAndHasNoShowLimit()
    {
        var empty = Candidate("empty", "empty") with { Text = string.Empty };
        Assert.Equal(QuickAccessHintScoring.SuppressedScore, QuickAccessHintScoring.Score(empty, null, Now));

        var candidate = Candidate("limit", "limit");
        var state = new QuickAccessHintState { Id = candidate.Id, ShownCount = 4 };
        Assert.True(QuickAccessHintScoring.Score(candidate, state, Now) >= QuickAccessHintScoring.MinimumUsefulness);
    }

    [Fact]
    public void RetiredLowValueCandidates_AreNotBuilt()
    {
        var context = Context(Now, editorFocused: true) with
        {
            HasSelection = true,
            SplitVisible = true,
            HasMultipleOpenEditors = true,
            CaretLineCount = 900,
            CaretIndentLevel = 4,
        };
        var ids = QuickAccessHintCatalog.Build(context).Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var retired in new[]
                 {
                     "move-line", "select-line", "split-close", "terminal-toggle", "quick-access-files", "image-zoom",
                 })
        {
            Assert.DoesNotContain(retired, ids);
        }
    }

    [Fact]
    public void ShortcutHints_CoverMoreOfTheKeymap()
    {
        var context = Context(Now, editorFocused: true) with
        {
            CaretLineHasText = true,
            CaretOnIdentifier = true,
            TerminalVisible = false,
            HiddenTerminalSessionCount = 1,
            ExplorerVisible = false,
            SplitVisible = true,
            HasMultipleOpenEditors = true,
        };
        var ids = QuickAccessHintCatalog.Build(context).Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("comment-line", ids);
        Assert.Contains("duplicate-line", ids);
        Assert.Contains("find-in-project", ids);
        Assert.Contains("definition", ids);
        Assert.Contains("bookmark-toggle", ids);
        Assert.Contains("terminal-open", ids);
        Assert.Contains("explorer-open", ids);
        Assert.Contains("split-focus", ids);
    }

    [Fact]
    public void ShortcutAdoption_DoesNotAffectOtherShortcuts()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        engine.NoteShortcutUsed("Save", Now);

        var other = Candidate("other", "other", shortcutId: "FindInFile");
        var selection = engine.Evaluate(Context(Now), [other]);

        Assert.NotNull(selection);
        Assert.Equal("other", selection!.Id);
    }

    [Fact]
    public void CatalogBuild_IsCheapEnoughForTheUiThread()
    {
        var context = Context(Now, editorFocused: true) with { CaretLineCount = 900, CaretIndentLevel = 4 };
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 500; i++) QuickAccessHintCatalog.Build(context);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Catalog build took {watch.Elapsed}.");
    }

    [Fact]
    public void Policies_UsePriorityOrder()
    {
        Assert.Equal(48, QuickAccessHintScoring.MinimumUsefulness);
        Assert.True(QuickAccessHintPolicies.For(QuickAccessHintKind.Diagnostic).Priority >
                    QuickAccessHintPolicies.For(QuickAccessHintKind.Insight).Priority);
        Assert.True(QuickAccessHintPolicies.For(QuickAccessHintKind.Insight).Priority >
                    QuickAccessHintPolicies.For(QuickAccessHintKind.Workflow).Priority);
    }

    [Fact]
    public void Candidates_JustAboveTheTunedThresholdAreSelected()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var borderline = Candidate("borderline", "borderline", benefit: 50, relevance: 60, discovery: 40);

        Assert.True(QuickAccessHintScoring.Score(borderline, null, Now) >= QuickAccessHintScoring.MinimumUsefulness);
        Assert.Equal("borderline", engine.Evaluate(Context(Now), [borderline])!.Id);
    }

    [Fact]
    public void CandidateKinds_HaveDistinctPolicies()
    {
        var policies = Enum.GetValues<QuickAccessHintKind>().Select(QuickAccessHintPolicies.For).ToList();

        Assert.Equal(policies.Count, policies.Select(policy => policy.Priority).Distinct().Count());
    }

    [Fact]
    public void UrgentHint_InterruptsWithoutWaiting()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var workflow = Candidate("workflow", "workflow");
        Assert.Equal("workflow", engine.Evaluate(Context(Now), [workflow])!.Id);

        var urgent = Candidate("problems:1", "problems", kind: QuickAccessHintKind.Diagnostic, urgent: true);
        var selection = engine.Evaluate(Context(Now.AddSeconds(2)), [workflow, urgent]);

        Assert.NotNull(selection);
        Assert.Equal("problems:1", selection!.Id);
    }

    [Fact]
    public void UrgentHint_CutsThroughTheCrossCategoryQuietPeriod()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var workflow = Candidate("workflow", "workflow");
        Assert.NotNull(engine.Evaluate(Context(Now, editorFocused: true) with { FolderOpen = false }, [workflow]));
        engine.ClearActive();

        var urgent = Candidate("problems:1", "problems", kind: QuickAccessHintKind.Diagnostic, urgent: true);
        var selection = engine.Evaluate(Context(Now.AddMinutes(1)) with { FolderOpen = false }, [urgent]);

        Assert.NotNull(selection);
        Assert.Equal("problems:1", selection!.Id);
    }

    [Fact]
    public void Diagnostic_InterruptsAnActiveWorkflowHint()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var workflow = Candidate("workflow", "workflow");
        Assert.Equal("workflow", engine.Evaluate(Context(Now), [workflow])!.Id);

        var diagnostic = Candidate("urgent", "urgent", kind: QuickAccessHintKind.Diagnostic, urgent: true);
        var selection = engine.Evaluate(Context(Now.AddSeconds(5)), [diagnostic]);

        Assert.NotNull(selection);
        Assert.Equal("urgent", selection!.Id);
    }

    [Fact]
    public void NewUrgentProblem_CanFollowAnEarlierProblemHint()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var first = Candidate("problems:1", "problems", kind: QuickAccessHintKind.Diagnostic, urgent: true);
        Assert.Equal("problems:1", engine.Evaluate(Context(Now), [first])!.Id);
        engine.ClearActive();

        var second = Candidate("problems:2", "problems", kind: QuickAccessHintKind.Diagnostic, urgent: true);
        var selection = engine.Evaluate(Context(Now.AddMinutes(11)), [second]);

        Assert.NotNull(selection);
        Assert.Equal("problems:2", selection!.Id);
    }

    [Fact]
    public void InsightDiscovery_ReappearsAfterItsCooldown()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var insight = Candidate("insight", "insight", kind: QuickAccessHintKind.Insight);
        Assert.NotNull(engine.Evaluate(Context(Now), [insight]));
        engine.ClearActive();

        Assert.Null(engine.Evaluate(Context(Now.AddMinutes(10)), [insight]));
        var later = engine.Evaluate(Context(Now.AddMinutes(21)), [insight]);

        Assert.Equal("insight", later!.Id);
    }

    [Fact]
    public void StrongPalettePreference_ExplainsTheDiscovery()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            PalettePreferences = [new InsightPaletteCommandPreference("cmd.editor-command", 0.9, Now)],
        };

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.StartsWith("insight-favourite:", selection!.Id, StringComparison.Ordinal);
        Assert.Contains("Insight noticed", selection.Text, StringComparison.Ordinal);
        Assert.Contains("Shift+Alt+F", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void DisabledLearning_ProducesNoPersonalizedSuggestions()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now) with
        {
            FolderOpen = false,
            LearningEnabled = false,
            QueryAssociations = [new InsightQueryAssociation("format document", "cmd.editor-command", 0.9, Now)],
            PalettePreferences = [new InsightPaletteCommandPreference("cmd.editor-command", 0.9, Now)],
        };

        Assert.Null(engine.Evaluate(context));
    }

    [Fact]
    public void ActiveHint_RefreshesTextAndKeepsMetadata()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidate = Candidate("hinted", "hinted", shortcutId: "FormatDocument", commandId: "cmd.editor-command");
        Assert.NotNull(engine.Evaluate(Context(Now), [candidate]));

        var updated = candidate with { Text = "updated text", ShortcutId = "Save", CommandId = "cmd.save-all" };
        var selection = engine.Evaluate(Context(Now.AddSeconds(2)), [updated]);

        Assert.NotNull(selection);
        Assert.Equal("hinted", selection!.Id);
        Assert.Equal("updated text", selection.Text);
        Assert.Equal("Save", selection.ShortcutId);
        Assert.Equal("cmd.save-all", selection.CommandId);
    }

    [Fact]
    public void StaleInefficientUse_DoesNotProduceANextTimeHint()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now) with
        {
            QueryAssociations = [new InsightQueryAssociation("format document", "cmd.editor-command", 0.9, Now)],
        };
        engine.NoteCommandUsed("cmd.editor-command", Now);

        Assert.Null(engine.Evaluate(context with { UtcNow = Now.AddHours(1) }));
    }

    [Fact]
    public void InefficientUseRecency_StopsAtThirtyMinutes()
    {
        var context = Context(Now) with
        {
            QueryAssociations = [new InsightQueryAssociation("format document", "cmd.editor-command", 0.9, Now)],
        };
        var atBoundary = new QuickAccessHintEngine(new FakeStateStore());
        atBoundary.NoteCommandUsed("cmd.editor-command", Now);
        Assert.NotNull(atBoundary.Evaluate(context with { UtcNow = Now.AddMinutes(30) }));

        var stale = new QuickAccessHintEngine(new FakeStateStore());
        stale.NoteCommandUsed("cmd.editor-command", Now);
        Assert.Null(stale.Evaluate(context with { UtcNow = Now.AddMinutes(30).AddTicks(1) }));
    }

    [Fact]
    public void UnavailableCommand_DropsItsInefficientState()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now) with
        {
            QueryAssociations = [new InsightQueryAssociation("format document", "cmd.editor-command", 0.9, Now)],
        };
        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(1));

        var unavailable = context with { Commands = new Dictionary<string, QuickAccessHintCommand>(StringComparer.Ordinal) };
        Assert.Null(engine.Evaluate(unavailable));
        Assert.Null(engine.Evaluate(context));
    }

    [Fact]
    public void LearnedPaletteHint_RequiresStrongRecentAndRelevantEvidence()
    {
        var weak = new QuickAccessHintEngine(new FakeStateStore());
        Assert.Null(weak.Evaluate(Context(Now) with
        {
            PalettePreferences = [new InsightPaletteCommandPreference("cmd.editor-command", 0.5, Now)],
        }));

        var old = new QuickAccessHintEngine(new FakeStateStore());
        Assert.Null(old.Evaluate(Context(Now) with
        {
            PalettePreferences = [new InsightPaletteCommandPreference("cmd.editor-command", 0.9, Now.AddDays(-31))],
        }));

        var irrelevant = new QuickAccessHintEngine(new FakeStateStore());
        Assert.Null(irrelevant.Evaluate(Context(Now) with
        {
            Focus = "terminal",
            PalettePreferences = [new InsightPaletteCommandPreference("cmd.editor-command", 0.9, Now)],
        }));
    }

    [Fact]
    public void NextTimeActionHint_DoesNotClaimWildcardExtension()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            Focus = "editor",
            Extension = ".cs",
            QuickActionsLearningEnabled = true,
            QuickActionPreferences = [new InsightQuickActionPreference("cmd.editor-command", QuickActionContext.Key("file", null, "editor", true, true), 0.9, Now)],
        };
        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(1));

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.StartsWith("next-time:action:", selection!.Id, StringComparison.Ordinal);
        Assert.DoesNotContain(".cs files", selection.Text, StringComparison.Ordinal);
        Assert.Contains("here", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void NextTimeActionHint_UsesPreferenceExtension()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var context = Context(Now, editorFocused: true) with
        {
            Focus = "editor",
            Extension = ".cs",
            QuickActionsLearningEnabled = true,
            QuickActionPreferences = [new InsightQuickActionPreference("cmd.editor-command", QuickActionContext.Key("file", ".cs", "editor", true, true), 0.9, Now)],
        };
        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(1));

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.StartsWith("next-time:action:", selection!.Id, StringComparison.Ordinal);
        Assert.Contains("in .cs files", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void CloseFolderHint_UsesPlainActionText()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var commands = StandardCommands();
        commands["cmd.close-folder"] = new("cmd.close-folder", "Close Folder", "File", "CloseFolder", "Ctrl+Shift+W");
        var context = Context(Now, editorFocused: true) with
        {
            Commands = commands,
            QueryAssociations = [new InsightQueryAssociation("close folder", "cmd.close-folder", 0.9, Now)],
        };
        engine.NoteCommandUsed("cmd.close-folder", Now.AddSeconds(1));

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.StartsWith("next-time:query:", selection!.Id, StringComparison.Ordinal);
        Assert.Contains("close the folder", selection.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SplitOpenAndSaveAllHints_RequireEditorFocus()
    {
        var unfocused = Context(Now) with { HasMultipleOpenEditors = true, DirtyTabCount = 3, AutoSaveEnabled = false };
        var unfocusedIds = QuickAccessHintCatalog.Build(unfocused).Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("split-open", unfocusedIds);
        Assert.DoesNotContain("save-all", unfocusedIds);

        var focusedIds = QuickAccessHintCatalog.Build(unfocused with { EditorFocused = true })
            .Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("split-open", focusedIds);
        Assert.Contains("save-all", focusedIds);
    }

    [Fact]
    public void ActiveFileBookmarks_UseTheActiveFileReason()
    {
        var context = Context(Now, editorFocused: true) with
        {
            HasBookmarks = true,
            TotalBookmarkCount = 5,
            ActiveFileBookmarkCount = 2,
            CaretLineHasBookmark = true,
        };
        var candidates = QuickAccessHintCatalog.Build(context);
        var active = Assert.Single(candidates, candidate => candidate.Id == "bookmarks-active-file");

        Assert.True(active.Purposeful);
        Assert.True(active.Guidance);
        Assert.Equal(2, active.Inputs!.Count);
        Assert.Equal("active-file-caret", active.Inputs.Reason);
        Assert.DoesNotContain(candidates, candidate => candidate.Id == "bookmarks-open");
    }

    [Fact]
    public void BookmarksInOtherFiles_NeedKaleEvidence()
    {
        var context = Context(Now, editorFocused: true) with
        {
            HasBookmarks = true,
            TotalBookmarkCount = 5,
            ActiveFileBookmarkCount = 0,
        };
        var candidates = QuickAccessHintCatalog.Build(context);
        var other = Assert.Single(candidates, candidate => candidate.Id == "bookmarks-open");

        Assert.False(other.Purposeful);
        Assert.False(other.Guidance);
        Assert.Equal("other-files", other.Inputs!.Reason);
    }

    [Fact]
    public void ToggleBookmark_UsesOneSignalTierForAddAndRemove()
    {
        Assert.Equal(InsightSignalPolicy.IdentityOf("ToggleBookmark"), InsightSignalPolicy.IdentityOf("cmd.toggle-bookmark"));
        var tier = InsightSignalPolicy.TierOf(InsightSignalPolicy.IdentityOf("ToggleBookmark"));
        var repeat = InsightSignalPolicy.TierOf(InsightSignalPolicy.IdentityOf("cmd.toggle-bookmark"));

        Assert.Equal(InsightSignalTier.Toggle, tier);
        Assert.Equal(tier, repeat);
        Assert.Equal(0.45, InsightSignalPolicy.BaseWeight(tier), 4);
        Assert.Equal(InsightSignalTier.RepeatableStep, InsightSignalPolicy.TierOf("cmd.zoom-in"));
        Assert.Equal(0.25, InsightSignalPolicy.BaseWeight(InsightSignalPolicy.TierOf("cmd.zoom-in")), 4);
    }

    [Fact]
    public void Palette_NoLongerExposesADismissControl()
    {
        Assert.Null(typeof(MainWindow).GetMethod(
            "DismissQuickAccessHintButton_OnClick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.Null(typeof(MainWindow).GetProperty("IsQuickAccessHintVisible"));
    }
}
