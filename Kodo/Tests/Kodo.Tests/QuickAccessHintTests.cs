// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Kodo.Insight;
using Kodo.Models;
using Xunit;

namespace Kodo.Tests;

public sealed class QuickAccessHintEngineTests
{
    private static readonly DateTime Now = new(2026, 6, 2, 9, 0, 0, DateTimeKind.Utc);

    private sealed class FakeStateStore : IQuickAccessHintStateStore
    {
        private readonly Dictionary<string, QuickAccessHintState> _states = new(StringComparer.Ordinal);

        public QuickAccessHintState? GetQuickAccessHintState(string id) =>
            _states.TryGetValue(id, out var state) ? state : null;

        public void RecordQuickAccessHintShown(string id, DateTime utcNow) => Update(id, state => state with
        {
            ShownCount = state.ShownCount + 1,
            IntroducedAtUtc = state.IntroducedAtUtc ?? utcNow,
            LastShownAtUtc = utcNow,
        });

        public void RecordQuickAccessHintDismissed(string id, DateTime utcNow) => Update(id, state => state with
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
        ["TerminalSearch"] = "Ctrl+F",
        ["NewTerminalSession"] = "Ctrl+Shift+`",
        ["ToggleTerminal"] = "Ctrl+J",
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
        TerminalSupported = true,
        HasMultipleOpenEditors = false,
        Shortcuts = StandardShortcuts(),
        Commands = StandardCommands(),
        LearningEnabled = true,
        PaletteLearningEnabled = true,
    };

    private static QuickAccessHintCandidate Candidate(
        string id, string group, int benefit = 90, int relevance = 95, int discovery = 80, string shortcutId = "", string commandId = "") =>
        new(id, group, QuickAccessHintKind.Insight, benefit, relevance, discovery, $"{id} text",
            ShortcutId: shortcutId, CommandId: commandId);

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

        Assert.Null(second);
        Assert.Null(third);
    }

    [Fact]
    public void RecentExposure_SuppressesRepetition()
    {
        var store = new FakeStateStore();
        var engine = new QuickAccessHintEngine(store);
        var candidate = Candidate("repeat", "repeat");

        Assert.NotNull(engine.Evaluate(Context(Now), [candidate]));
        engine.ClearActive();

        var later = engine.Evaluate(Context(Now.AddMinutes(31)), [candidate]);
        var muchLater = engine.Evaluate(Context(Now.AddHours(2)), [candidate]);

        Assert.Null(later);
        Assert.Null(muchLater);
        Assert.Equal(1, store.GetQuickAccessHintState("repeat")!.ShownCount);
    }

    [Fact]
    public void ExplicitDismissal_SuppressesLongerThanPassiveExposure()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var candidateA = Candidate("a", "a");
        var candidateB = Candidate("b", "b");
        Assert.NotNull(engine.Evaluate(Context(Now), [candidateA]));
        Assert.True(engine.DismissActive(Now.AddSeconds(2)));

        var afterRepeatWindow = engine.Evaluate(Context(Now.AddHours(13)), [candidateA, candidateB]);

        Assert.NotNull(afterRepeatWindow);
        Assert.Equal("b", afterRepeatWindow!.Id);
        var afterDismissal = engine.Evaluate(Context(Now.AddDays(8)), [candidateA]);
        Assert.Equal("a", afterDismissal!.Id);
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

        Assert.Null(later);
        Assert.Null(relatedLater);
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

        var selection = engine.Evaluate(context);

        Assert.NotNull(selection);
        Assert.StartsWith("insight-query:", selection!.Id, StringComparison.Ordinal);
        Assert.Contains("Shift+Alt+F", selection.Text, StringComparison.Ordinal);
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
    public void DismissedGroup_SuppressesRelatedHints()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var first = Candidate("group-a", "shared-group");
        var second = Candidate("group-b", "shared-group");
        Assert.NotNull(engine.Evaluate(Context(Now), [first]));
        engine.DismissActive(Now.AddSeconds(1));

        var selection = engine.Evaluate(Context(Now.AddMinutes(31)), [first, second]);

        Assert.Null(selection);
    }

    [Fact]
    public void DiscoveredCommand_SuppressesItsShortcutHintTemporarily()
    {
        var engine = new QuickAccessHintEngine(new FakeStateStore());
        var suggestion = Candidate("insight-query:cmd.editor-command", "shortcut:FormatDocument",
            shortcutId: "FormatDocument", commandId: "cmd.editor-command");
        Assert.NotNull(engine.Evaluate(Context(Now), [suggestion]));
        engine.ClearActive();

        engine.NoteCommandUsed("cmd.editor-command", Now.AddSeconds(5));
        var later = engine.Evaluate(Context(Now.AddMinutes(31)), [suggestion]);
        var afterCooldown = engine.Evaluate(Context(Now.AddDays(4)), [suggestion]);

        Assert.Null(later);
        Assert.NotNull(afterCooldown);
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
        Assert.Null(state.IntroducedAtUtc);
        Assert.Null(state.LastShownAtUtc);
        Assert.Null(store.GetQuickAccessHintState(string.Empty));
        Assert.Null(store.GetQuickAccessHintState("nul"));
    }

    [Fact]
    public void HintStates_RoundTripThroughTheLearningStore()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("quick-actions-learning.json");
        var store = new InsightLearningStore(path);
        store.RecordQuickAccessHintShown("hint", Now);
        store.RecordQuickAccessHintDismissed("hint", Now.AddMinutes(1));
        store.Save();

        var reloaded = InsightLearningStore.Load(path);
        var state = reloaded.GetQuickAccessHintState("hint");

        Assert.NotNull(state);
        Assert.Equal(1, state!.ShownCount);
        Assert.Equal(1, state.DismissCount);
        Assert.Equal(Now, state.IntroducedAtUtc);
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
    public void CatalogBuild_IsCheapEnoughForTheUiThread()
    {
        var context = Context(Now, editorFocused: true) with { CaretLineCount = 900, CaretIndentLevel = 4 };
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 500; i++) QuickAccessHintCatalog.Build(context);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Catalog build took {watch.Elapsed}.");
    }
}
