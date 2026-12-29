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
            if (!tokens.Contains(token, StringComparer.Ordinal)) tokens.Add(token);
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
    public void Prompt_UsesIntentToneAndRejectsUnknownIntents()
    {
        var inputs = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+S", Action: "Save All", Count: 2);

        Assert.Equal("[H save-all calm] ", KaleHintTextGenerator.BuildPrompt(inputs, "unknown"));
        Assert.Equal("[H save-all urgent] ", KaleHintTextGenerator.BuildPrompt(inputs, "urgent"));
        Assert.True(KaleHintTextGenerator.IsKnownIntent("save-all"));
        Assert.False(KaleHintTextGenerator.IsKnownIntent("invented-intent"));
        Assert.False(KaleHintTextGenerator.IsKnownIntent(""));
        Assert.False(KaleHintTextGenerator.IsKnownIntent(null));
    }

    [Fact]
    public void ValidateAndDecode_ResolvesAuthoritativeInputsForRepresentativeIntents()
    {
        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("shortcut", Shortcut: "Ctrl+Shift+L", Action: "renames every match"),
            "calm",
            "Press <SHORTCUT>: it <ACTION>.",
            out var shortcut));
        Assert.Equal("Press Ctrl+Shift+L: it renames every match.", shortcut);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 3),
            "urgent",
            "<COUNT> files are unsaved: <SHORTCUT> then <ACTION>.",
            out var saveAll));
        Assert.Equal("3 files are unsaved: Ctrl+Shift+P then Save All.", saveAll);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("next-time-query-shortcut", Shortcut: "Ctrl+Shift+P", Action: "Run Task", Query: "deploy"),
            "calm",
            "Next time: press <SHORTCUT> to <ACTION> without searching for <QUERY>.",
            out var nextTime));
        Assert.Equal("Next time: press Ctrl+Shift+P to Run Task without searching for deploy.", nextTime);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("problems", Shortcut: "F8", Detail: "2 problems"),
            "urgent",
            "<DETAIL>: press <SHORTCUT> for the next problem.",
            out var problems));
        Assert.Equal("2 problems: press F8 for the next problem.", problems);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("symbols-large-file", Count: 1200),
            "calm",
            "Type @ in the palette to jump to a symbol in this <COUNT>-line file.",
            out var symbols));
        Assert.Equal("Type @ in the palette to jump to a symbol in this 1200-line file.", symbols);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("extension-update-one-marketplace", Name: "Markdown Tools"),
            "calm",
            "Extension update available for <NAME>. Open the Marketplace to update it.",
            out var extension));
        Assert.Equal("Extension update available for Markdown Tools. Open the Marketplace to update it.", extension);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("compiler-updates-all", Count: 2),
            "calm",
            "<COUNT> compiler updates are available. Open the Compilers tab to update them.",
            out var compilers));
        Assert.Equal("2 compiler updates are available. Open the Compilers tab to update them.", compilers);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("favourite-shortcut", Shortcut: "Ctrl+.", Action: "Format Document"),
            "calm",
            "Insight noticed you often <ACTION>. <SHORTCUT> runs it directly.",
            out var favourite));
        Assert.Equal("Insight noticed you often Format Document. Ctrl+. runs it directly.", favourite);

        Assert.True(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("intro"),
            "calm",
            "Quick Access Hints appear here as you work.",
            out var intro));
        Assert.Equal("Quick Access Hints appear here as you work.", intro);
    }

    [Fact]
    public void ValidateAndDecode_RejectsInventedFeaturesShortcutsAndPlaceholders()
    {
        var saveAll = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 2);
        var shortcut = new QuickAccessHintInputs("shortcut", Shortcut: "Ctrl+Shift+L", Action: "renames every match");

        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", null!, out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", "", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", "<COUNT> files are unsaved.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(saveAll, "urgent", "<COUNT> files are unsaved: <SHORTCUT>.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            saveAll, "urgent", "<COUNT> files are unsaved: <SHORTCUT> then <ACTION> <ACTION>.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            saveAll, "urgent", "2 files are unsaved: Ctrl+Shift+P then Save All.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            saveAll, "urgent", "<COUNT> files are unsaved: <SHORTCUT> then <ACTION> in the terminal.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            saveAll, "urgent", "<COUNT> files are unsaved: <SHORTCUT> then <ACTION> in the settings.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            shortcut, "calm", "Press Ctrl+Shift+L: it <ACTION>.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            shortcut, "calm", "Press <SHORTCUT>: it opens the terminal.", out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("compiler-updates-all", Count: 2),
            "calm",
            "<COUNT> compiler updates are available. Open the Marketplace to update them.",
            out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("extension-updates-all", Count: 2),
            "calm",
            "<COUNT> extension updates are available. Open the Compilers tab to update them.",
            out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("shortcut", Shortcut: "", Action: "renames every match"),
            "calm",
            "Press <SHORTCUT>: it <ACTION>.",
            out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("shortcut", Shortcut: "Ctrl+L", Action: "renames\nevery match"),
            "calm",
            "Press <SHORTCUT>: it <ACTION>.",
            out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(
            new QuickAccessHintInputs("intro"),
            "calm",
            "Hints hints hints hints appear here.",
            out _));
        Assert.False(KaleHintTextGenerator.ValidateAndDecode(new QuickAccessHintInputs("unknown"), "calm", "Anything here.", out _));
    }

    [Fact]
    public void Generate_ProducesValidatedNovelTextFromTheModelInputs()
    {
        const string prompt = "[H save-all calm] ";
        const string response = "<COUNT> files are unsaved: <SHORTCUT> then <ACTION>.";
        var model = CreateFixedResponseModel(prompt, response);
        var inputs = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 2);

        var generated = KaleHintTextGenerator.Generate(inputs, "calm", model, FixedResponseOptions());
        var repeated = KaleHintTextGenerator.Generate(inputs, "calm", model, FixedResponseOptions());

        Assert.Equal("2 files are unsaved: Ctrl+Shift+P then Save All.", generated);
        Assert.Equal(generated, repeated);
        Assert.Equal("2 files are unsaved: Ctrl+Shift+P then Save All.", KaleHintTextGenerator.Generate(
            inputs, "calm", model, FixedResponseOptions(), CancellationToken.None));

        const string introPrompt = "[H intro calm] ";
        const string introResponse = "Helpful hints show up while you edit.";
        var introModel = CreateFixedResponseModel(introPrompt, introResponse);
        var intro = KaleHintTextGenerator.Generate(
            new QuickAccessHintInputs("intro"), "calm", introModel, FixedResponseOptions());

        Assert.Equal(introResponse, intro);
        Assert.NotEqual(InsightKaleHintText.GenerateFallback(new QuickAccessHintInputs("intro"), "calm"), intro);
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
        var store = new FakeHintStore
        {
            Generator = (candidate, state, context) =>
                KaleHintTextGenerator.Generate(
                    candidate.Inputs!,
                    InsightKaleHintText.ToneFor(candidate),
                    CreateFixedResponseModel(
                        KaleHintTextGenerator.BuildPrompt(candidate.Inputs!, InsightKaleHintText.ToneFor(candidate)),
                        "Helpful hints show up while you edit."),
                    FixedResponseOptions()),
        };
        var engine = new QuickAccessHintEngine(store);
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

        var selection = engine.Evaluate(Context(), [candidate]);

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
    public void HintHistoryReset_ClearsHintStateAndHintModelDataButKeepsOtherLearning()
    {
        using var temp = new TempDirectory();
        var store = new InsightLearningStore(temp.Combine("quick-actions-learning.json"));
        store.RecordQuickAccessHintShown("save-all", Now);
        Assert.True(store.RecordQueryAssociation("deploy", "cmd.deploy", Now, learningEnabled: true));
        Assert.NotEmpty(store.GetQueryAssociations(Now));

        var inputs = new QuickAccessHintInputs("save-all", Shortcut: "Ctrl+Shift+P", Action: "Save All", Count: 2);
        var generated = store.GenerateHintText(inputs, Now, "urgent");
        Assert.NotEmpty(generated);
        Assert.Contains("Ctrl+Shift+P", generated, StringComparison.Ordinal);
        Assert.Contains("Save All", generated, StringComparison.Ordinal);
        Assert.Contains("2", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("<", generated, StringComparison.Ordinal);

        store.ResetHintStates();

        Assert.Null(store.GetQuickAccessHintState("save-all"));
        Assert.False(store.HasKaleData(InsightKaleTasks.Hints));
        Assert.False(store.HasKaleData(InsightKaleTasks.HintText));
        Assert.NotEmpty(store.GetQueryAssociations(Now));
        Assert.NotEmpty(store.GenerateHintText(inputs, Now, "urgent"));
    }
}
