// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.Kale;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace Kodo.Tests;

public sealed class KaleHintTextTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);

    private sealed class FakeHintStore : IQuickAccessHintStateStore
    {
        private readonly Dictionary<string, QuickAccessHintState> _states = new(StringComparer.Ordinal);

        public Func<QuickAccessHintCandidate, QuickAccessHintState?, QuickAccessHintContext, string>? Generator { get; init; }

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

        public string GenerateHintText(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context) =>
            Generator?.Invoke(candidate, state, context)
            ?? (candidate.Inputs is null ? candidate.Text : InsightKaleHintText.GenerateFallback(candidate.Inputs, InsightKaleHintText.ToneFor(candidate)));

        private void Update(string id, Func<QuickAccessHintState, QuickAccessHintState> change)
        {
            var current = GetQuickAccessHintState(id) ?? new QuickAccessHintState { Id = id };
            _states[id] = change(current);
        }
    }

    private static KaleLanguageModel CreateFixedResponseModel(string prompt, string response)
    {
        var tokens = new List<string> { "<unk>" };
        foreach (var character in prompt)
        {
            var token = character.ToString();
            if (!string.Equals(token, response, StringComparison.Ordinal) && !tokens.Contains(token, StringComparer.Ordinal))
                tokens.Add(token);
        }
        if (!tokens.Contains("\n", StringComparer.Ordinal)) tokens.Add("\n");
        if (!tokens.Contains(response, StringComparer.Ordinal)) tokens.Add(response);
        var responseId = tokens.IndexOf(response);
        var newlineId = tokens.IndexOf("\n");
        var bias = new float[tokens.Count];
        bias[responseId] = 10f;
        bias[newlineId] = 7.5f;
        return KaleTestModels.Load(KaleTestModels.CreatePackage("bpe", tokens, [], bias));
    }

    private static KaleGenerationOptions FixedResponseOptions() => new()
    {
        Deterministic = true,
        MaxTokens = 8,
        MaxCharacters = 300,
        RepetitionPenalty = 2f,
        RepetitionWindow = 8,
    };

    private static QuickAccessHintContext Context() => new()
    {
        UtcNow = Now,
        EditorFocused = true,
        FolderOpen = true,
        HintsEnabled = true,
        HasHintHistory = true,
        LearningEnabled = true,
        PaletteLearningEnabled = true,
    };

    [Fact]
    public void Prompt_UsesContextBriefAndRejectsUnknownIntents()
    {
        var inputs = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+S", Action: "Save All", Count: 2);

        Assert.Equal("[H calm save-all shortcut=Ctrl+S action=Save All count=2] ",
            KaleHintTextGenerator.BuildPrompt(inputs, "unknown"));
        Assert.Equal("[H urgent save-all shortcut=Ctrl+S action=Save All count=2] ",
            KaleHintTextGenerator.BuildPrompt(inputs, "urgent"));
        Assert.True(KaleHintTextGenerator.IsKnownIntent("save-all"));
        Assert.False(KaleHintTextGenerator.IsKnownIntent("invented-intent"));
        Assert.False(KaleHintTextGenerator.IsKnownIntent(""));
        Assert.False(KaleHintTextGenerator.IsKnownIntent(null));

        var bookmark = new QuickAccessHintInputs(
            "bookmark-open",
            Shortcut: "Ctrl+Shift+B",
            Action: "opens the bookmarks panel",
            Count: 2,
            Reason: "active-file-caret");
        var context = Context() with
        {
            ActiveFileBookmarkCount = 2,
            TotalBookmarkCount = 5,
            CaretLineHasBookmark = true,
        };
        var candidate = new QuickAccessHintCandidate(
            "bookmarks-active-file", "bookmarks-active-file", QuickAccessHintKind.Workflow,
            80, 95, 60, string.Empty, Inputs: bookmark);

        var prompt = KaleHintTextGenerator.BuildPrompt(candidate, null, context, "calm");

        Assert.Contains("reason=active-file-caret", prompt, StringComparison.Ordinal);
        Assert.Contains("filebookmarks=2", prompt, StringComparison.Ordinal);
        Assert.Contains("bookmarks=5", prompt, StringComparison.Ordinal);
        Assert.Contains("caretbookmark=yes", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateAndDecode_AcceptsDirectSentencesWithAuthoritativeFacts()
    {
        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("shortcut", Shortcut: "Ctrl+Shift+L", Action: "renames every match"),
            "calm",
            "Press Ctrl+Shift+L, which renames every match.",
            out var shortcut));
        Assert.Equal("Press Ctrl+Shift+L, which renames every match.", shortcut);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 3),
            "urgent",
            "3 files are unsaved. Press Ctrl+Shift+P, then run Save All.",
            out var saveAll));
        Assert.Equal("3 files are unsaved. Press Ctrl+Shift+P, then run Save All.", saveAll);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("bookmark-open", Shortcut: "Ctrl+Shift+B", Action: "open the bookmarks panel", Count: 2, Reason: "active-file-caret"),
            "calm",
            "This file has 2 bookmarks and your caret is on one. Press Ctrl+Shift+B to open the bookmarks panel.",
            out var bookmarks));
        Assert.Contains("2 bookmarks", bookmarks, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Shift+B", bookmarks, StringComparison.Ordinal);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("next-time-query-shortcut", Shortcut: "Ctrl+Shift+P", Action: "Run Task", Query: "deploy"),
            "calm",
            "Next time: press Ctrl+Shift+P to Run Task without searching for deploy.",
            out var nextTime));
        Assert.Equal("Next time: press Ctrl+Shift+P to Run Task without searching for deploy.", nextTime);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("problems", Shortcut: "F8", Detail: "2 problems"),
            "urgent",
            "2 problems are open. Press F8 to go to the next problem.",
            out var problems));
        Assert.Equal("2 problems are open. Press F8 to go to the next problem.", problems);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("symbols-large-file", Count: 1200),
            "calm",
            "Type @ in the palette to jump to a symbol in this 1200-line file.",
            out var symbols));
        Assert.Equal("Type @ in the palette to jump to a symbol in this 1200-line file.", symbols);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("extension-update-one-marketplace", Name: "Markdown Tools"),
            "calm",
            "Extension update available for Markdown Tools. Open the Marketplace to update it.",
            out var extension));
        Assert.Equal("Extension update available for Markdown Tools. Open the Marketplace to update it.", extension);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("favourite-shortcut", Shortcut: "Ctrl+.", Action: "Format Document"),
            "calm",
            "Insight noticed you often Format Document. Press Ctrl+. to run it directly.",
            out var favourite));
        Assert.Equal("Insight noticed you often Format Document. Press Ctrl+. to run it directly.", favourite);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("intro"),
            "calm",
            "Helpful hints show up while you edit.",
            out var intro));
        Assert.Equal("Helpful hints show up while you edit.", intro);
    }

    [Fact]
    public void ValidateAndDecode_RejectsPlaceholdersInventedFactsAndWrongDirections()
    {
        var saveAll = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 2);
        var shortcut = new QuickAccessHintInputs("shortcut", Shortcut: "Ctrl+Shift+L", Action: "renames every match");

        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", null!, out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", "", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", "<COUNT> files are unsaved.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", "2 files are unsaved.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            saveAll, "urgent", "5 files are unsaved. Press Ctrl+Shift+P, then run Save All.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            shortcut, "calm", "Press Ctrl+Shift+L, which opens the terminal.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("compiler-updates-all", Count: 2),
            "calm",
            "2 compiler updates are available. Open the Marketplace to update them.",
            out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("extension-updates-all", Count: 2),
            "calm",
            "2 extension updates are available. Open the Compilers tab to update them.",
            out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("shortcut", Shortcut: "", Action: "renames every match"),
            "calm",
            "Press renames every match.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("shortcut", Shortcut: "Ctrl+L", Action: "renames\nevery match"),
            "calm",
            "Press Ctrl+L, which renames every match.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(new QuickAccessHintInputs("unknown"), "calm", "Anything here.", out _));
    }

    [Fact]
    public void Generate_ProducesValidatedTextWithoutPlaceholders()
    {
        var inputs = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 2);
        var prompt = KaleHintTextGenerator.BuildPrompt(inputs, "calm");
        const string response = "2 files are unsaved. Press Ctrl+Shift+P, then run Save All.";
        var model = CreateFixedResponseModel(prompt, response);

        var generated = KaleHintTextGenerator.Generate(inputs, "calm", model, FixedResponseOptions());
        var repeated = KaleHintTextGenerator.Generate(inputs, "calm", model, FixedResponseOptions());

        Assert.Equal(response, generated);
        Assert.Equal(generated, repeated);
        Assert.DoesNotContain("<", generated, StringComparison.Ordinal);
        Assert.DoesNotContain(">", generated, StringComparison.Ordinal);

        const string introResponse = "Helpful hints show up while you edit.";
        var introInputs = new QuickAccessHintInputs("intro");
        var introModel = CreateFixedResponseModel(KaleHintTextGenerator.BuildPrompt(introInputs, "calm"), introResponse);
        var intro = KaleHintTextGenerator.Generate(introInputs, "calm", introModel, FixedResponseOptions());

        Assert.Equal(introResponse, intro);
        Assert.NotEqual(InsightKaleHintText.GenerateFallback(introInputs, "calm"), intro);
    }

    [Fact]
    public void Generate_FailsSafelyForMissingInvalidAndCanceledModelOutput()
    {
        var inputs = new QuickAccessHintInputs("intro");
        var invalidModel = KaleTestModels.CreateCharModel([0f, 0f, 0f, 10f, 0f]);

        Assert.Equal(string.Empty, KaleHintTextGenerator.Generate(inputs, "calm", null));
        Assert.Equal(string.Empty, KaleHintTextGenerator.Generate(new QuickAccessHintInputs("unknown"), "calm", invalidModel));
        Assert.Equal(string.Empty, KaleHintTextGenerator.Generate(inputs, "calm", invalidModel, KaleGenerationOptions.DeterministicTest));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Equal(string.Empty, KaleHintTextGenerator.Generate(inputs, "calm", invalidModel, null, cancellation.Token));
        Assert.Equal(string.Empty, KaleHintTextGenerator.Generate(
            new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+S", Action: "Save All", Count: 1),
            "urgent",
            invalidModel,
            KaleGenerationOptions.DeterministicTest));
    }

    [Fact]
    public void HintEngine_UsesGeneratedTextAndPreservesEligibilityDismissalAndHistory()
    {
        var context = Context();
        var candidate = new QuickAccessHintCandidate(
            "hint-intro",
            "intro",
            QuickAccessHintKind.Discovery,
            90,
            95,
            80,
            string.Empty,
            Inputs: new QuickAccessHintInputs("intro"))
        {
            Fresh = true,
            Purposeful = true,
        };
        var prompt = KaleHintTextGenerator.BuildPrompt(candidate, null, context, InsightKaleHintText.ToneFor(candidate));
        var store = new FakeHintStore
        {
            Generator = (candidate, state, context) =>
                KaleHintTextGenerator.Generate(
                    candidate,
                    state,
                    context,
                    InsightKaleHintText.ToneFor(candidate),
                    CreateFixedResponseModel(prompt, "Helpful hints show up while you edit."),
                    FixedResponseOptions()),
        };
        var engine = new QuickAccessHintEngine(store);

        var selection = engine.Evaluate(context, [candidate]);

        Assert.NotNull(selection);
        Assert.Equal("hint-intro", selection!.Id);
        Assert.Equal("Helpful hints show up while you edit.", selection.Text);
        Assert.Equal(1, store.GetQuickAccessHintState("hint-intro")!.ShownCount);
        Assert.True(engine.NoteIgnored(Now.AddSeconds(2)));
        Assert.Equal(1, store.GetQuickAccessHintState("hint-intro")!.DismissCount);
        Assert.Null(engine.Evaluate(Context() with { UtcNow = Now.AddSeconds(3), HintsEnabled = false }, [candidate]));
        Assert.Null(engine.Evaluate(Context() with { UtcNow = Now.AddSeconds(4), PaletteOpen = true }, [candidate]));
    }

    [Fact]
    public void HintEngine_ShowsNothingWhenKaleWritesNoValidText()
    {
        var store = new FakeHintStore { Generator = (_, _, _) => string.Empty };
        var engine = new QuickAccessHintEngine(store);
        var candidate = new QuickAccessHintCandidate(
            "hint-intro", "intro", QuickAccessHintKind.Discovery, 90, 95, 80, string.Empty,
            Inputs: new QuickAccessHintInputs("intro"), Fresh: true, Purposeful: true);

        var selection = engine.Evaluate(Context(), [candidate]);

        Assert.Null(selection);
        Assert.False(engine.HasActiveHint);
        Assert.Null(store.GetQuickAccessHintState("hint-intro"));
    }

    [Fact]
    public void HintHistoryReset_ClearsHintStateAndHintModelDataButKeepsOtherLearning()
    {
        using var temp = new TempDirectory();
        var store = new InsightLearningStore(temp.Combine("quick-actions-learning.json"));
        store.RecordQuickAccessHintShown("save-all", Now);
        Assert.True(store.RecordQueryAssociation("deploy", "cmd.deploy", Now, learningEnabled: true));
        Assert.NotEmpty(store.GetQueryAssociations(Now));

        store.TrainKaleChoice(InsightKaleTasks.Hints, new[] { "choice" }, null, Now, enabled: true);
        store.TrainKaleChoice(InsightKaleTasks.HintText, new[] { "hinttext:word" }, null, Now, enabled: true);

        Assert.True(store.HasKaleData(InsightKaleTasks.Hints));
        Assert.True(store.HasKaleData(InsightKaleTasks.HintText));
        store.ResetHintStates();

        Assert.Null(store.GetQuickAccessHintState("save-all"));
        Assert.False(store.HasKaleData(InsightKaleTasks.Hints));
        Assert.False(store.HasKaleData(InsightKaleTasks.HintText));
        Assert.NotEmpty(store.GetQueryAssociations(Now));
    }
}
