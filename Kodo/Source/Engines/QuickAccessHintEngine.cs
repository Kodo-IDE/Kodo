// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.Kale;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Kodo;

public enum QuickAccessHintKind { Discovery, Workflow, Diagnostic, Insight, NextTime }

public enum QuickAccessHintClass { Standard, Guidance, GeneralNotification, UrgentDiagnostic }

public sealed record QuickAccessHintState
{
    public string Id { get; init; } = string.Empty;
    public int ShownCount { get; init; }
    public DateTime? LastShownAtUtc { get; init; }
    public int DismissCount { get; init; }
    public DateTime? DismissedAtUtc { get; init; }
    public DateTime? DiscoveredAtUtc { get; init; }
    public DateTime? LearnedAtUtc { get; init; }
}

public sealed record QuickAccessHintInputs(
    string Intent,
    string Shortcut = "",
    string Action = "",
    string Query = "",
    string Detail = "",
    string Extension = "",
    int Count = 0,
    string Name = "",
    string Reason = "");

public sealed record QuickAccessHintCandidate(
    string Id,
    string Group,
    QuickAccessHintKind Kind,
    int Benefit,
    int Relevance,
    int Discovery,
    string Text,
    bool WorkflowEvidence = false,
    bool Urgent = false,
    string ShortcutId = "",
    string CommandId = "",
    QuickAccessHintInputs? Inputs = null,
    bool Fresh = false,
    bool Purposeful = true,
    QuickAccessHintClass Class = QuickAccessHintClass.Standard,
    string TriggerId = "",
    string EventKey = "",
    string ActionIdentity = "")
{
    public bool AppNotification => Class == QuickAccessHintClass.GeneralNotification;

    public bool Guidance => Class == QuickAccessHintClass.Guidance;
}

public sealed record QuickAccessHintSelection(string Id, string Text, double Score, string ShortcutId = "", string CommandId = "");

public sealed record QuickAccessHintPolicy(int Priority);

public static class QuickAccessHintPolicies
{
    public static QuickAccessHintPolicy For(QuickAccessHintKind kind) => new(kind switch
    {
        QuickAccessHintKind.Diagnostic => 90,
        QuickAccessHintKind.Insight => 60,
        QuickAccessHintKind.NextTime => 50,
        QuickAccessHintKind.Discovery => 30,
        _ => 20,
    });
}

public sealed record QuickAccessHintCommand(
    string Id,
    string Title,
    string Category,
    string ShortcutId,
    string ShortcutText);

public interface IQuickAccessHintStateStore
{
    QuickAccessHintState? GetQuickAccessHintState(string id);
    void RecordQuickAccessHintShown(string id, DateTime utcNow);
    void RecordQuickAccessHintIgnored(string id, DateTime utcNow);
    void RecordQuickAccessHintDiscovered(string id, DateTime utcNow);
    void RecordQuickAccessHintLearned(string id, DateTime utcNow);
    bool SupportsKale => false;
    double GetHintKaleAdjustment(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context) => 0;
    void RecordHintKaleChoice(QuickAccessHintCandidate chosen, IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context) { }
    void RecordHintKaleAcceptance(QuickAccessHintCandidate chosen, IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context) =>
        RecordHintKaleChoice(chosen, candidates, context);
    void RecordHintKaleRejection(QuickAccessHintCandidate rejected, QuickAccessHintContext context) { }
    string GenerateHintText(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context) =>
        candidate.Inputs is null ? candidate.Text : InsightKaleHintText.GenerateFallback(candidate.Inputs, InsightKaleHintText.ToneFor(candidate));
}

public sealed record QuickAccessHintContext
{
    public DateTime UtcNow { get; init; } = DateTime.UtcNow;
    public bool EditorFocused { get; init; }
    public bool TerminalFocused { get; init; }
    public bool HomeVisible { get; init; }
    public bool AtlasVisible { get; init; }
    public bool FolderOpen { get; init; }
    public bool HasSelection { get; init; }
    public bool HasDiagnostics { get; init; }
    public bool AutoSaveEnabled { get; init; }
    public bool SplitVisible { get; init; }
    public bool HasMultipleOpenEditors { get; init; }
    public bool StickyScrollEnabled { get; init; }
    public bool HasBookmarks { get; init; }
    public int TotalBookmarkCount { get; init; }
    public int ActiveFileBookmarkCount { get; init; }
    public bool CaretLineHasBookmark { get; init; }
    public bool BookmarksPanelVisible { get; init; }
    public bool CaretOnIdentifier { get; init; }
    public int HiddenTerminalSessionCount { get; init; }
    public string ActiveFileName { get; init; } = string.Empty;
    public bool PaletteOpen { get; init; }
    public bool HintsEnabled { get; init; } = true;
    public bool HasHintHistory { get; init; } = true;
    public bool ShowIntroHint { get; init; }
    public bool TerminalVisible { get; init; }
    public bool ExplorerVisible { get; init; } = true;
    public bool CaretLineHasText { get; init; }
    public int DirtyTabCount { get; init; }
    public int CaretLineCount { get; init; }
    public int CaretIndentLevel { get; init; }
    public string DiagnosticsText { get; init; } = string.Empty;
    public bool LearningEnabled { get; init; }
    public bool PaletteLearningEnabled { get; init; }
    public bool QuickActionsLearningEnabled { get; init; }
    public string Focus { get; init; } = string.Empty;
    public string Extension { get; init; } = string.Empty;
    public bool SearchVisible { get; init; }
    public bool SourceControlVisible { get; init; }
    public bool MarketplaceVisible { get; init; }
    public int ExtensionUpdatesAvailable { get; init; }
    public string ExtensionUpdateName { get; init; } = string.Empty;
    public int CompilerUpdatesAvailable { get; init; }
    public string CompilerUpdateName { get; init; } = string.Empty;
    public bool AppUpdateAvailable { get; init; }
    public string AppUpdateVersion { get; init; } = string.Empty;
    public bool BuildAvailable { get; init; }
    public bool RunAvailable { get; init; }
    public string CompilerName { get; init; } = string.Empty;
    public int SourceControlChangeCount { get; init; }
    public int SourceControlStagedCount { get; init; }
    public int SourceControlUnstagedCount { get; init; }
    public int SourceControlAhead { get; init; }
    public int SourceControlBehind { get; init; }
    public bool TerminalSupported { get; init; } = true;
    public int TerminalSessionCount { get; init; }
    public bool TerminalHasSelection { get; init; }
    public bool TerminalHasOutput { get; init; }
    public bool TerminalHasLiveProcess { get; init; }
    public IReadOnlyList<InsightQuickActionPreference> QuickActionPreferences { get; init; } = Array.Empty<InsightQuickActionPreference>();
    public IReadOnlyList<InsightPaletteCommandPreference> PalettePreferences { get; init; } = Array.Empty<InsightPaletteCommandPreference>();
    public IReadOnlyList<InsightQueryAssociation> QueryAssociations { get; init; } = Array.Empty<InsightQueryAssociation>();
    public IReadOnlyDictionary<string, string> Shortcuts { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, QuickAccessHintCommand> Commands { get; init; } = new Dictionary<string, QuickAccessHintCommand>(StringComparer.Ordinal);
}

public static class QuickAccessGuidance
{
    public const string Selection = "selection";
    public const string CaretLineText = "caret-line-text";
    public const string CaretIdentifier = "caret-identifier";
    public const string LongFile = "long-file";
    public const string LargeFile = "large-file";
    public const string DeepIndent = "deep-indent";
    public const string SplitHidden = "split-hidden";
    public const string SplitVisible = "split-visible";
    public const string HiddenTerminal = "hidden-terminal";
    public const string EmptyTerminal = "empty-terminal";
    public const string TerminalSelection = "terminal-selection";
    public const string TerminalOutput = "terminal-output";
    public const string TerminalReady = "terminal-ready";
    public const string ActiveFileBookmarks = "active-file-bookmarks";
    public const string NoFolder = "no-folder";

    private static readonly Dictionary<string, Func<QuickAccessHintContext, bool>> Triggers = new(StringComparer.Ordinal)
    {
        [Selection] = context => context.EditorFocused && context.HasSelection,
        [CaretLineText] = context => context.EditorFocused && context.CaretLineHasText,
        [CaretIdentifier] = context => context.EditorFocused && context.CaretOnIdentifier,
        [LongFile] = context => context.EditorFocused && context.CaretLineCount > 300,
        [LargeFile] = context => context.EditorFocused && context.CaretLineCount >= 500,
        [DeepIndent] = context => context.EditorFocused && context.CaretLineCount >= 150 && context.CaretIndentLevel >= 3 && !context.StickyScrollEnabled,
        [SplitHidden] = context => context.EditorFocused && !context.SplitVisible && context.HasMultipleOpenEditors,
        [SplitVisible] = context => context.EditorFocused && context.SplitVisible && context.HasMultipleOpenEditors,
        [HiddenTerminal] = context => context.EditorFocused && context.FolderOpen && !context.TerminalVisible && context.HiddenTerminalSessionCount > 0,
        [EmptyTerminal] = context => !context.TerminalFocused && context.TerminalVisible && context.TerminalSessionCount == 0,
        [TerminalSelection] = context => context.TerminalFocused && context.TerminalHasSelection,
        [TerminalOutput] = context => context.TerminalFocused && context.TerminalHasOutput,
        [TerminalReady] = context => context.TerminalFocused && context.TerminalSupported && context.TerminalSessionCount > 0 && context.TerminalHasLiveProcess,
        [ActiveFileBookmarks] = context => context.FolderOpen && context.EditorFocused && !context.BookmarksPanelVisible && context.ActiveFileBookmarkCount > 0,
        [NoFolder] = context => !context.FolderOpen && context.HomeVisible && !context.TerminalFocused,
    };

    public static bool Exists(string triggerId) => triggerId.Length > 0 && Triggers.ContainsKey(triggerId);

    public static bool IsSatisfied(string triggerId, QuickAccessHintContext context) =>
        Triggers.TryGetValue(triggerId, out var trigger) && trigger(context);

    public static bool IsValid(QuickAccessHintCandidate candidate, QuickAccessHintContext context) =>
        candidate.Class == QuickAccessHintClass.Guidance && Exists(candidate.TriggerId) && IsSatisfied(candidate.TriggerId, context);
}

public static class QuickAccessHintScoring
{
    public const int MinimumUsefulness = 48;
    public const double RelevanceWeight = 0.42;
    public const double BenefitWeight = 0.38;
    public const double DiscoveryWeight = 0.12;
    public const double WorkflowWeight = 0.08;
    public const int DiscoveredShortcutBonus = 8;
    public const double SuppressedScore = -1000;
    public static readonly TimeSpan InefficientUseRecency = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan LearnedPreferenceRecency = TimeSpan.FromDays(30);
    public static readonly TimeSpan RecentExposureWindow = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RecentDismissalWindow = TimeSpan.FromHours(2);
    public const double RecentExposurePenalty = 8;
    public const double RecentDismissalPenalty = 4;
    public const double DismissRatePenalty = 10;
    public static readonly TimeSpan FirstHintCooldown = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan SecondHintCooldown = TimeSpan.FromMinutes(60);
    public static readonly TimeSpan ThirdHintCooldown = TimeSpan.FromHours(6);
    public static readonly TimeSpan RepeatHintCooldown = TimeSpan.FromHours(24);

    public static bool IsInCooldown(QuickAccessHintState? state, DateTime utcNow)
    {
        if (state?.LastShownAtUtc is not { } shownAt) return false;
        var age = utcNow.ToUniversalTime() - shownAt.ToUniversalTime();
        if (age < TimeSpan.Zero) return false;
        var cooldown = state.ShownCount <= 1 ? FirstHintCooldown :
            state.ShownCount == 2 ? SecondHintCooldown :
            state.ShownCount == 3 ? ThirdHintCooldown : RepeatHintCooldown;
        return age < cooldown;
    }

    public static bool IsActionable(QuickAccessHintCandidate candidate) =>
        candidate.Urgent || candidate.Fresh || candidate.AppNotification || candidate.Guidance ||
        candidate.Kind is QuickAccessHintKind.Diagnostic or QuickAccessHintKind.Insight or QuickAccessHintKind.NextTime;

    public static int StageOrder(QuickAccessHintCandidate candidate)
    {
        if (candidate.Class == QuickAccessHintClass.UrgentDiagnostic) return 0;
        if (candidate.Class == QuickAccessHintClass.GeneralNotification) return 1;
        if (candidate.Class == QuickAccessHintClass.Guidance) return 2;
        if (candidate.Kind == QuickAccessHintKind.NextTime) return 4;
        return 3;
    }

    public static string? SuppressionReason(QuickAccessHintCandidate candidate, QuickAccessHintState? state, DateTime utcNow)
    {
        if (candidate.Text.Length == 0 && candidate.Inputs is null) return "empty";
        if (state?.LearnedAtUtc is not null) return "learned";
        return null;
    }

    public static double Score(QuickAccessHintCandidate candidate, QuickAccessHintState? state, DateTime utcNow)
    {
        if (SuppressionReason(candidate, state, utcNow) is not null) return SuppressedScore;

        var score =
            candidate.Relevance * RelevanceWeight +
            candidate.Benefit * BenefitWeight +
            candidate.Discovery * DiscoveryWeight +
            (candidate.WorkflowEvidence ? 100 : 0) * WorkflowWeight;

        if (state is not null)
        {
            if (state.ShownCount > 0) score -= Math.Min(24, state.ShownCount * 6);
            if (state.ShownCount > 0 && state.DismissCount > 0)
                score -= Math.Min(DismissRatePenalty, state.DismissCount / (double)state.ShownCount * DismissRatePenalty);
            if (state.LastShownAtUtc is { } shownAt)
            {
                var age = utcNow.ToUniversalTime() - shownAt.ToUniversalTime();
                if (age >= TimeSpan.Zero && age < RecentExposureWindow)
                    score -= RecentExposurePenalty * (1 - age.TotalMilliseconds / RecentExposureWindow.TotalMilliseconds);
            }
            if (state.DismissedAtUtc is { } dismissedAt)
            {
                var age = utcNow.ToUniversalTime() - dismissedAt.ToUniversalTime();
                if (age >= TimeSpan.Zero && age < RecentDismissalWindow)
                    score -= RecentDismissalPenalty * (1 - age.TotalMilliseconds / RecentDismissalWindow.TotalMilliseconds);
            }
            if (state.DiscoveredAtUtc is not null)
                score += candidate.ShortcutId.Length > 0 ? DiscoveredShortcutBonus : -10;
        }

        return Math.Round(score + QuickAccessHintPolicies.For(candidate.Kind).Priority * 0.01, 3);
    }
}

public sealed class QuickAccessHintEngine
{
    public static readonly TimeSpan HintDisplayLifetime = TimeSpan.FromSeconds(8);
    private const int MaximumPendingRewards = 8;
    private static readonly TimeSpan PendingRewardLifetime = TimeSpan.FromMinutes(10);
    private readonly IQuickAccessHintStateStore _store;
    private readonly Dictionary<string, HashSet<string>> _shortcutHints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _commandHints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _shortcutIdOfHint = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _recentShortcutMisses = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inefficientCommands = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _lastInefficientUseUtc = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _commandsByShortcut = new(StringComparer.Ordinal);
    private string? _activeId;
    private string _activeText = string.Empty;
    private QuickAccessHintCandidate? _activeCandidate;
    private QuickAccessHintContext? _activeContext;
    private readonly Dictionary<string, QuickAccessHintCandidate> _candidatesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _actionIdentityOfHint = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sessionNotificationsShown = new(StringComparer.Ordinal);
    private IReadOnlyList<QuickAccessHintCandidate> _lastCandidates = Array.Empty<QuickAccessHintCandidate>();
    private QuickAccessHintContext? _lastContext;
    private string? _lastLoggedDecision;
    private readonly Dictionary<string, PendingHintReward> _pendingRewards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _eventStates = new(StringComparer.Ordinal);
    private bool _eventStatesInitialized;
    private bool _introShown;

    private readonly record struct PendingHintReward(
        QuickAccessHintCandidate Candidate,
        IReadOnlyList<QuickAccessHintCandidate> Candidates,
        QuickAccessHintContext Context,
        DateTime ShownAtUtc);

    public QuickAccessHintEngine(IQuickAccessHintStateStore store) => _store = store;

    public bool HasActiveHint => _activeId is not null;

    public string? ActiveHintId => _activeId;

    public string ActiveHintText => _activeText;

    public QuickAccessHintSelection? Evaluate(QuickAccessHintContext context, IEnumerable<QuickAccessHintCandidate>? extraCandidates = null)
    {
        if (!context.HintsEnabled)
        {
            ClearActive();
            LogDecision("hint=none reason=disabled");
            return null;
        }

        PruneUnavailableLearning(context);
        PrunePendingRewards(context.UtcNow);
        var candidates = QuickAccessHintCatalog.Build(context)
            .Concat(extraCandidates ?? Array.Empty<QuickAccessHintCandidate>())
            .Where(candidate => candidate.Id.Length > 0 && HasResolvableText(candidate))
            .Where(candidate => !_introShown ||
                                !string.Equals(candidate.Id, "hint-intro", StringComparison.Ordinal) ||
                                string.Equals(_activeId, "hint-intro", StringComparison.Ordinal))
            .GroupBy(candidate => candidate.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();

        if (context.PaletteOpen)
        {
            ClearActive();
            LogDecision("hint=none reason=palette-open");
            return null;
        }

        candidates = ApplyFreshness(candidates, context);
        UpdateLearningIndex(candidates);
        _lastContext = context;

        if (context.ShowIntroHint && !_introShown && SelectBest(
                candidates.Where(candidate => string.Equals(candidate.Id, "hint-intro", StringComparison.Ordinal)).ToList(),
                candidates, context) is { } intro)
            return Activate(intro.Candidate, intro.Score, context.UtcNow, context);

        if (_activeId is { } activeId)
        {
            var active = candidates.FirstOrDefault(candidate => string.Equals(candidate.Id, activeId, StringComparison.Ordinal));
            if (active is not null &&
                IsCandidateValid(active, context) &&
                !IsBlockedByLifecycle(active, candidates, context.UtcNow))
            {
                if (SelectHigherPriorityReplacement(candidates, active, context) is { } replacement)
                    return Activate(replacement.Candidate, replacement.Score, context.UtcNow, context);
                var activeText = ResolveHintText(active, context, reuseActive: true);
                if (activeText.Length > 0)
                {
                    _activeText = activeText;
                    return new QuickAccessHintSelection(active.Id, activeText, 0, active.ShortcutId, active.CommandId);
                }
            }
            ClearActive();
        }

        var rejections = KodoDiagnostics.VerboseLoggingEnabled ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
        var rejectedText = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var pool = rejectedText.Count == 0
                ? candidates
                : candidates.Where(candidate => !rejectedText.Contains(candidate.Id)).ToList();
            var best = SelectBest(pool, candidates, context, rejections);
            if (best is not { } choice) break;
            var activated = Activate(choice.Candidate, choice.Score, context.UtcNow, context);
            if (activated is not null) return activated;
            rejectedText.Add(choice.Candidate.Id);
        }
        if (rejections is { Count: > 0 }) LogDecision(DescribeRejections(rejections));
        return null;
    }

    public bool NoteIgnored(DateTime utcNow)
    {
        if (_activeId is not { } id) return false;
        var candidate = _activeCandidate;
        var context = _activeContext;
        _pendingRewards.Remove(id);
        _store.RecordQuickAccessHintIgnored(id, utcNow);
        if (candidate is not null && context is not null && _store.SupportsKale)
            _store.RecordHintKaleRejection(candidate, context with { UtcNow = utcNow });
        CompleteActiveNotification();
        _activeId = null;
        _activeText = string.Empty;
        _activeCandidate = null;
        _activeContext = null;
        return true;
    }

    public bool NoteExpired(DateTime utcNow)
    {
        if (_activeId is not { } id) return false;
        _pendingRewards.Remove(id);
        CompleteActiveNotification();
        _activeId = null;
        _activeText = string.Empty;
        _activeCandidate = null;
        _activeContext = null;
        return true;
    }

    public void ClearActive()
    {
        _activeId = null;
        _activeText = string.Empty;
        _activeCandidate = null;
        _activeContext = null;
    }

    private void CompleteActiveNotification()
    {
        if (_activeCandidate is { Class: QuickAccessHintClass.GeneralNotification } notification && notification.EventKey.Length > 0)
            _sessionNotificationsShown.Add(notification.EventKey);
    }

    public void NoteShortcutUsed(string shortcutId, DateTime utcNow)
    {
        if (shortcutId.Length == 0) return;
        _store.RecordQuickAccessHintLearned($"shortcut:{shortcutId}", utcNow);
        var actionIdentity = CanonicalActionForShortcut(shortcutId);
        if (actionIdentity.Length > 0)
            _store.RecordQuickAccessHintLearned($"action:{actionIdentity}", utcNow);
        _recentShortcutMisses.Remove(shortcutId);
        var mappedCommand = QuickActionIdentity.PaletteCommandForShortcut(shortcutId);
        if (mappedCommand.Length > 0)
        {
            _inefficientCommands.Remove(mappedCommand);
            _lastInefficientUseUtc.Remove(mappedCommand);
        }
        if (_commandsByShortcut.TryGetValue(shortcutId, out var shortcutCommands))
        {
            foreach (var commandId in shortcutCommands)
            {
                _inefficientCommands.Remove(commandId);
                _lastInefficientUseUtc.Remove(commandId);
            }
        }
        var pending = MatchPendingReward(string.Empty, shortcutId, utcNow);
        if (!_shortcutHints.TryGetValue(shortcutId, out var ids))
        {
            if (pending is { } shortcutReward)
            {
                _pendingRewards.Remove(shortcutReward.Candidate.Id);
                RewardPending(shortcutReward, utcNow);
            }
            return;
        }
        foreach (var id in ids)
        {
            _store.RecordQuickAccessHintLearned(id, utcNow);
            if (_actionIdentityOfHint.TryGetValue(id, out var idAction) && idAction.Length > 0)
                _store.RecordQuickAccessHintLearned($"action:{idAction}", utcNow);
        }
        var acceptedId = _activeId is { } activeId && ids.Contains(activeId) ? activeId : string.Empty;
        if (acceptedId.Length == 0 && pending is { } shortcutPending && ids.Contains(shortcutPending.Candidate.Id))
            acceptedId = shortcutPending.Candidate.Id;
        RecordHintUse(ids, utcNow, acceptedId);
        if (pending is { } consumedShortcutReward)
        {
            _pendingRewards.Remove(consumedShortcutReward.Candidate.Id);
            if (acceptedId.Length == 0) RewardPending(consumedShortcutReward, utcNow);
        }
        if (_activeId is not null && ids.Contains(_activeId)) ClearActive();
    }

    public void NoteCommandUsed(string commandId, DateTime utcNow, bool inefficient = true, string acceptedHintId = "")
    {
        if (commandId.Length == 0) return;
        if (inefficient)
        {
            _inefficientCommands.Add(commandId);
            _lastInefficientUseUtc[commandId] = utcNow;
        }
        else
        {
            _inefficientCommands.Remove(commandId);
            _lastInefficientUseUtc.Remove(commandId);
            var actionIdentity = InsightSignalPolicy.IdentityOf(commandId);
            if (actionIdentity.Length > 0)
                _store.RecordQuickAccessHintLearned($"action:{actionIdentity}", utcNow);
        }
        var pending = MatchPendingReward(commandId, string.Empty, utcNow);
        if (!_commandHints.TryGetValue(commandId, out var ids))
        {
            if (pending is { } commandReward)
            {
                _pendingRewards.Remove(commandReward.Candidate.Id);
                RewardPending(commandReward, utcNow);
            }
            return;
        }
        foreach (var id in ids)
        {
            _store.RecordQuickAccessHintDiscovered(id, utcNow);
            if (!inefficient) _store.RecordQuickAccessHintLearned(id, utcNow);
            if (inefficient && _shortcutIdOfHint.TryGetValue(id, out var shortcutId) && shortcutId.Length > 0)
                _recentShortcutMisses[shortcutId] = Math.Min(5, MissedCount(shortcutId) + 1);
        }
        var acceptedCandidateId = acceptedHintId.Length > 0 ? acceptedHintId : _activeId ?? string.Empty;
        if (acceptedCandidateId.Length == 0 && pending is { } commandPending) acceptedCandidateId = commandPending.Candidate.Id;
        var acceptedId = ids.Contains(acceptedCandidateId) ? acceptedCandidateId : string.Empty;
        RecordHintUse(ids, utcNow, acceptedId);
        if (pending is { } consumedCommandReward)
        {
            _pendingRewards.Remove(consumedCommandReward.Candidate.Id);
            if (acceptedId.Length == 0) RewardPending(consumedCommandReward, utcNow);
        }
        if (_activeId is not null && ids.Contains(_activeId)) ClearActive();
    }

    private int MissedCount(string shortcutId) =>
        _recentShortcutMisses.TryGetValue(shortcutId, out var count) ? count : 0;

    private double ShortcutPressure(QuickAccessHintCandidate candidate) =>
        candidate.ShortcutId.Length == 0 ? 0 : Math.Min(18, MissedCount(candidate.ShortcutId) * 6);

    private bool IsInefficientlyUsed(QuickAccessHintCandidate candidate, DateTime utcNow) =>
        candidate.CommandId.Length > 0 &&
        _inefficientCommands.Contains(candidate.CommandId) &&
        _lastInefficientUseUtc.TryGetValue(candidate.CommandId, out var usedAt) &&
        utcNow - usedAt <= QuickAccessHintScoring.InefficientUseRecency;

    private void PruneUnavailableLearning(QuickAccessHintContext context)
    {
        foreach (var commandId in _inefficientCommands.Where(id => !context.Commands.ContainsKey(id)).ToList())
        {
            _inefficientCommands.Remove(commandId);
            _lastInefficientUseUtc.Remove(commandId);
        }
        foreach (var shortcutId in _recentShortcutMisses.Keys.ToList())
        {
            var mappedCommand = QuickActionIdentity.PaletteCommandForShortcut(shortcutId);
            if (mappedCommand.Length > 0 && !context.Commands.ContainsKey(mappedCommand))
                _recentShortcutMisses.Remove(shortcutId);
        }
    }

    private (QuickAccessHintCandidate Candidate, double Score)? SelectHigherPriorityReplacement(
        IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintCandidate active, QuickAccessHintContext context)
    {
        var activeStage = QuickAccessHintScoring.StageOrder(active);
        if (activeStage == 0) return null;
        var pool = candidates
            .Where(candidate => !string.Equals(candidate.Id, active.Id, StringComparison.Ordinal))
            .Where(candidate => QuickAccessHintScoring.StageOrder(candidate) < activeStage &&
                                QuickAccessHintScoring.StageOrder(candidate) <= 1)
            .ToList();
        return pool.Count == 0 ? null : SelectBest(pool, candidates, context);
    }

    private bool IsCandidateValid(QuickAccessHintCandidate candidate, QuickAccessHintContext context)
    {
        if (candidate.Class == QuickAccessHintClass.Guidance) return QuickAccessGuidance.IsValid(candidate, context);
        if (candidate.Class == QuickAccessHintClass.GeneralNotification)
            return candidate.EventKey.Length > 0 && !_sessionNotificationsShown.Contains(candidate.EventKey);
        return true;
    }

    private (QuickAccessHintCandidate Candidate, double Score)? SelectBest(
        IReadOnlyList<QuickAccessHintCandidate> pool, IReadOnlyList<QuickAccessHintCandidate> allCandidates,
        QuickAccessHintContext context, Dictionary<string, int>? rejections = null)
    {
        var best = default(QuickAccessHintCandidate);
        var bestScore = double.NegativeInfinity;
        var bestStage = int.MaxValue;
        foreach (var candidate in pool.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            if (!IsCandidateValid(candidate, context))
            {
                NoteRejection(rejections, candidate.Class == QuickAccessHintClass.Guidance ? "guidance-trigger" : "notification-state");
                continue;
            }
            var isNotification = candidate.Class == QuickAccessHintClass.GeneralNotification;
            var isGuidance = candidate.Class == QuickAccessHintClass.Guidance;
            if (!isNotification && IsSuppressedByLearning(candidate, allCandidates, context.UtcNow))
            {
                NoteRejection(rejections, "learned");
                continue;
            }
            if (candidate.Kind == QuickAccessHintKind.NextTime && !IsInefficientlyUsed(candidate, context.UtcNow))
            {
                NoteRejection(rejections, "inefficient-use");
                continue;
            }
            var state = isNotification ? null : StateOf(candidate.Id);
            if (!isNotification && QuickAccessHintScoring.SuppressionReason(candidate, state, context.UtcNow) is { } reason)
            {
                NoteRejection(rejections, reason);
                continue;
            }
            if (!isNotification && QuickAccessHintScoring.IsInCooldown(state, context.UtcNow))
            {
                NoteRejection(rejections, "cooldown");
                continue;
            }
            var baseScore = QuickAccessHintScoring.Score(candidate, state, context.UtcNow);
            baseScore += ShortcutPressure(candidate);
            var kaleAdjustment = !isNotification && _store.SupportsKale
                ? Math.Clamp(_store.GetHintKaleAdjustment(candidate, state, context), -24, 36)
                : 0;
            if (!isNotification && !isGuidance && !candidate.Purposeful && (!_store.SupportsKale || kaleAdjustment <= 0))
            {
                NoteRejection(rejections, "kale-unfounded");
                continue;
            }
            var score = baseScore + kaleAdjustment;
            if (!isNotification && !isGuidance && score < QuickAccessHintScoring.MinimumUsefulness)
            {
                NoteRejection(rejections, "threshold");
                continue;
            }
            var stage = QuickAccessHintScoring.StageOrder(candidate);
            if (stage > bestStage) continue;
            if (stage == bestStage && score <= bestScore) continue;
            best = candidate;
            bestScore = score;
            bestStage = stage;
        }

        return best is null ? null : (best, bestScore);
    }

    private QuickAccessHintSelection? Activate(
        QuickAccessHintCandidate candidate,
        double score,
        DateTime utcNow,
        QuickAccessHintContext? context = null)
    {
        if (context is not null && !IsCandidateValid(candidate, context))
        {
            LogDecision($"hint=none reason=invalid id={candidate.Id}");
            return null;
        }
        var text = ResolveHintText(candidate, context, reuseActive: false);
        if (text.Length == 0)
        {
            ClearActive();
            LogDecision($"hint=none reason=no-text id={candidate.Id}");
            return null;
        }
        _store.RecordQuickAccessHintShown(candidate.Id, utcNow);
        if (string.Equals(candidate.Id, "hint-intro", StringComparison.Ordinal)) _introShown = true;
        if (candidate.Kind == QuickAccessHintKind.NextTime && candidate.CommandId.Length > 0)
        {
            _inefficientCommands.Remove(candidate.CommandId);
            _lastInefficientUseUtc.Remove(candidate.CommandId);
        }
        _activeId = candidate.Id;
        _activeText = text;
        _activeCandidate = candidate;
        _activeContext = context;
        RememberPendingReward(candidate, context, utcNow);
        LogDecision($"hint=selected id={candidate.Id} kind={candidate.Kind} class={candidate.Class} trigger={candidate.TriggerId} score={score:0.###}");
        return new QuickAccessHintSelection(candidate.Id, text, score, candidate.ShortcutId, candidate.CommandId);
    }

    private string ResolveHintText(QuickAccessHintCandidate candidate, QuickAccessHintContext? context, bool reuseActive)
    {
        if (candidate.Inputs is null || context is null) return candidate.Text;
        if (reuseActive && _activeText.Length > 0 && _activeCandidate?.Inputs == candidate.Inputs &&
            string.Equals(_activeId, candidate.Id, StringComparison.Ordinal))
            return _activeText;
        var generated = _store.GenerateHintText(candidate, StateOf(candidate.Id), context);
        if (InsightKaleHintText.IsUsable(generated) && MatchesContextFacts(candidate, generated, context)) return generated.Trim();
        return candidate.Text.Length > 0 && InsightKaleHintText.IsUsable(candidate.Text) && MatchesContextFacts(candidate, candidate.Text, context)
            ? candidate.Text.Trim()
            : string.Empty;
    }

    private static bool MatchesContextFacts(QuickAccessHintCandidate candidate, string text, QuickAccessHintContext context) =>
        candidate.TriggerId switch
        {
            QuickAccessGuidance.ActiveFileBookmarks =>
                !context.BookmarksPanelVisible && ContainsAny(text, "bookmark", "bookmarks") &&
                !ContainsAny(text, "already open", "panel is open"),
            QuickAccessGuidance.HiddenTerminal => !context.TerminalVisible && ContainsAny(text, "terminal"),
            QuickAccessGuidance.EmptyTerminal or QuickAccessGuidance.TerminalSelection or
            QuickAccessGuidance.TerminalOutput or QuickAccessGuidance.TerminalReady => ContainsAny(text, "terminal"),
            QuickAccessGuidance.NoFolder => !context.FolderOpen && ContainsAny(text, "folder"),
            _ => true,
        };

    private static bool ContainsAny(string text, params string[] terms)
    {
        foreach (var term in terms)
            if (text.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool HasResolvableText(QuickAccessHintCandidate candidate) =>
        candidate.Text.Length > 0 ||
        (candidate.Inputs is not null && KaleHintTextGenerator.IsKnownIntent(candidate.Inputs.Intent));

    private void RecordHintUse(IEnumerable<string> ids, DateTime utcNow, string acceptedId = "")
    {
        if (!_store.SupportsKale || _lastContext is null) return;
        var context = _lastContext with { UtcNow = utcNow };
        foreach (var id in ids)
        {
            if (!_candidatesById.TryGetValue(id, out var candidate)) continue;
            if (id.Length > 0 && string.Equals(id, acceptedId, StringComparison.Ordinal))
                _store.RecordHintKaleAcceptance(candidate, _lastCandidates, context);
            else
                _store.RecordHintKaleChoice(candidate, _lastCandidates, context);
        }
    }

    private void RememberPendingReward(QuickAccessHintCandidate candidate, QuickAccessHintContext? context, DateTime utcNow)
    {
        if (context is null || (candidate.CommandId.Length == 0 && candidate.ShortcutId.Length == 0)) return;
        PrunePendingRewards(utcNow);
        _pendingRewards[candidate.Id] = new PendingHintReward(candidate, _lastCandidates, context, utcNow);
        while (_pendingRewards.Count > MaximumPendingRewards)
        {
            var oldest = _pendingRewards.MinBy(pair => pair.Value.ShownAtUtc);
            if (string.IsNullOrEmpty(oldest.Key)) break;
            _pendingRewards.Remove(oldest.Key);
        }
    }

    private PendingHintReward? MatchPendingReward(string commandId, string shortcutId, DateTime utcNow)
    {
        PrunePendingRewards(utcNow);
        PendingHintReward? best = null;
        foreach (var reward in _pendingRewards.Values)
        {
            var matches = commandId.Length > 0 && string.Equals(reward.Candidate.CommandId, commandId, StringComparison.Ordinal) ||
                          shortcutId.Length > 0 && string.Equals(reward.Candidate.ShortcutId, shortcutId, StringComparison.Ordinal);
            if (!matches) continue;
            if (best is null || reward.ShownAtUtc > best.Value.ShownAtUtc) best = reward;
        }
        return best;
    }

    private void RewardPending(PendingHintReward reward, DateTime utcNow)
    {
        if (!_store.SupportsKale) return;
        _store.RecordHintKaleAcceptance(reward.Candidate, reward.Candidates, reward.Context with { UtcNow = utcNow });
    }

    private void PrunePendingRewards(DateTime utcNow)
    {
        if (_pendingRewards.Count == 0) return;
        foreach (var id in _pendingRewards
                     .Where(pair => utcNow - pair.Value.ShownAtUtc > PendingRewardLifetime)
                     .Select(pair => pair.Key)
                     .ToList())
            _pendingRewards.Remove(id);
    }

    private List<QuickAccessHintCandidate> ApplyFreshness(
        List<QuickAccessHintCandidate> candidates, QuickAccessHintContext context)
    {
        var current = CaptureEventStates(context);
        var freshEvents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in current)
        {
            if (pair.Value.Length == 0) continue;
            if (!_eventStatesInitialized ||
                !_eventStates.TryGetValue(pair.Key, out var previous) ||
                previous.Length == 0)
            {
                freshEvents.Add(pair.Key);
                continue;
            }
            if (string.Equals(previous, pair.Value, StringComparison.Ordinal)) continue;
            if (IsNumericEvent(pair.Key) &&
                int.TryParse(previous, NumberStyles.Integer, CultureInfo.InvariantCulture, out var before) &&
                int.TryParse(pair.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var after) &&
                after <= before) continue;
            freshEvents.Add(pair.Key);
        }
        _eventStates.Clear();
        foreach (var pair in current) _eventStates[pair.Key] = pair.Value;
        _eventStatesInitialized = true;
        if (freshEvents.Count == 0) return candidates;
        return candidates
            .Select(candidate => !candidate.Fresh && EventKeys(candidate).Any(freshEvents.Contains)
                ? candidate with { Fresh = true }
                : candidate)
            .ToList();
    }

    private static Dictionary<string, string> CaptureEventStates(QuickAccessHintContext context)
    {
        static string IntState(int value) => value > 0 ? value.ToString(CultureInfo.InvariantCulture) : string.Empty;
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["diagnostics"] = context.HasDiagnostics && context.EditorFocused ? context.DiagnosticsText : string.Empty,
            ["dirty"] = !context.AutoSaveEnabled && context.EditorFocused ? IntState(context.DirtyTabCount) : string.Empty,
            ["selection"] = context.EditorFocused && context.HasSelection ? "1" : string.Empty,
            ["git-ahead"] = IntState(context.SourceControlAhead),
            ["git-behind"] = IntState(context.SourceControlBehind),
            ["git-staged"] = IntState(context.SourceControlStagedCount),
            ["git-unstaged"] = IntState(context.SourceControlUnstagedCount),
            ["extension-updates"] = IntState(context.ExtensionUpdatesAvailable),
            ["compiler-updates"] = IntState(context.CompilerUpdatesAvailable),
            ["app-update"] = context.AppUpdateAvailable ? "1" : string.Empty,
            ["build"] = context.EditorFocused && context.BuildAvailable ? "1" : string.Empty,
            ["run"] = context.EditorFocused && context.RunAvailable ? "1" : string.Empty,
            ["terminal"] = context.TerminalVisible && context.TerminalSessionCount == 0 ? "1" : string.Empty,
        };
    }

    private static bool IsNumericEvent(string key) => key is
        "dirty" or "git-ahead" or "git-behind" or "git-staged" or "git-unstaged" or "extension-updates" or "compiler-updates";

    private static IEnumerable<string> EventKeys(QuickAccessHintCandidate candidate)
    {
        if (candidate.Id.StartsWith("problems:", StringComparison.Ordinal) ||
            string.Equals(candidate.Group, "problems", StringComparison.Ordinal) ||
            string.Equals(candidate.Id, "quick-fix", StringComparison.Ordinal))
            yield return "diagnostics";
        switch (candidate.Id)
        {
            case "save-all":
            case "save-one":
                yield return "dirty";
                break;
            case "change-all":
            case "search-selection":
                yield return "selection";
                break;
            case "git-push":
                yield return "git-ahead";
                break;
            case "git-pull":
                yield return "git-behind";
                break;
            case "git-stage-all":
                yield return "git-unstaged";
                break;
            case "git-commit-staged":
                yield return "git-staged";
                break;
            case "extension-updates":
                yield return "extension-updates";
                break;
            case "compiler-updates":
                yield return "compiler-updates";
                break;
            case "app-update":
                yield return "app-update";
                break;
            case "build-current":
                yield return "build";
                break;
            case "run-current":
                yield return "run";
                break;
            case "terminal-empty":
                yield return "terminal";
                break;
        }
    }

    private QuickAccessHintState? StateOf(string id) => _store.GetQuickAccessHintState(id);

    private void UpdateLearningIndex(IReadOnlyList<QuickAccessHintCandidate> candidates)
    {
        _shortcutHints.Clear();
        _commandHints.Clear();
        _shortcutIdOfHint.Clear();
        _commandsByShortcut.Clear();
        _candidatesById.Clear();
        _actionIdentityOfHint.Clear();
        _lastCandidates = candidates;
        foreach (var candidate in candidates)
        {
            _candidatesById[candidate.Id] = candidate;
            var actionIdentity = CanonicalActionIdentity(candidate);
            if (actionIdentity.Length > 0) _actionIdentityOfHint[candidate.Id] = actionIdentity;
            if (candidate.ShortcutId.Length > 0)
            {
                _shortcutIdOfHint[candidate.Id] = candidate.ShortcutId;
                if (!_shortcutHints.TryGetValue(candidate.ShortcutId, out var shortcuts))
                    _shortcutHints[candidate.ShortcutId] = shortcuts = new HashSet<string>(StringComparer.Ordinal);
                shortcuts.Add(candidate.Id);
            }
            if (candidate.CommandId.Length > 0)
            {
                if (!_commandHints.TryGetValue(candidate.CommandId, out var commands))
                    _commandHints[candidate.CommandId] = commands = new HashSet<string>(StringComparer.Ordinal);
                commands.Add(candidate.Id);
                if (candidate.ShortcutId.Length > 0)
                {
                    if (!_commandsByShortcut.TryGetValue(candidate.ShortcutId, out var shortcutCommands))
                        _commandsByShortcut[candidate.ShortcutId] = shortcutCommands = new HashSet<string>(StringComparer.Ordinal);
                    shortcutCommands.Add(candidate.CommandId);
                }
            }
        }
    }

    private bool IsBlockedByLifecycle(QuickAccessHintCandidate candidate, IReadOnlyList<QuickAccessHintCandidate> candidates, DateTime utcNow)
    {
        if (candidate.Class == QuickAccessHintClass.GeneralNotification) return false;
        if (StateOf(candidate.Id)?.LearnedAtUtc is not null) return true;
        return IsSuppressedByLearning(candidate, candidates, utcNow);
    }

    private bool IsSuppressedByLearning(QuickAccessHintCandidate candidate, IReadOnlyList<QuickAccessHintCandidate> candidates, DateTime utcNow)
    {
        if (candidate.ShortcutId.Length > 0 && StateOf($"shortcut:{candidate.ShortcutId}")?.LearnedAtUtc is not null)
            return true;
        var actionIdentity = ActionIdentityOf(candidate);
        if (actionIdentity.Length > 0 && StateOf($"action:{actionIdentity}")?.LearnedAtUtc is not null)
            return true;
        foreach (var other in candidates)
        {
            if (!string.Equals(other.Group, candidate.Group, StringComparison.Ordinal)) continue;
            var state = StateOf(other.Id);
            if (state is null) continue;
            if (state.LearnedAtUtc is not null && other.Kind != QuickAccessHintKind.Diagnostic) return true;
        }
        return false;
    }

    private void LogDecision(string decision)
    {
        if (string.Equals(_lastLoggedDecision, decision, StringComparison.Ordinal)) return;
        _lastLoggedDecision = decision;
        KodoDiagnostics.LogDebug($"Quick Access {decision}");
    }

    private static void NoteRejection(Dictionary<string, int>? rejections, string reason)
    {
        if (rejections is null) return;
        rejections[reason] = rejections.TryGetValue(reason, out var count) ? count + 1 : 1;
    }

    private static string DescribeRejections(Dictionary<string, int> rejections) =>
        "hint=none rejected " + string.Join(", ",
            rejections.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}:{pair.Value}"));

    private string ActionIdentityOf(QuickAccessHintCandidate candidate) =>
        candidate.ActionIdentity.Length > 0
            ? InsightSignalPolicy.IdentityOf(candidate.ActionIdentity)
            : _actionIdentityOfHint.TryGetValue(candidate.Id, out var identity) ? identity : CanonicalActionIdentity(candidate);

    private static string CanonicalActionIdentity(QuickAccessHintCandidate candidate)
    {
        if (candidate.ActionIdentity.Length > 0) return InsightSignalPolicy.IdentityOf(candidate.ActionIdentity);
        if (candidate.ShortcutId.Length > 0) return CanonicalActionForShortcut(candidate.ShortcutId);
        if (candidate.CommandId.Length > 0) return InsightSignalPolicy.IdentityOf(candidate.CommandId);
        return string.Empty;
    }

    private static string CanonicalActionForShortcut(string shortcutId)
    {
        var commandId = QuickActionIdentity.PaletteCommandForShortcut(shortcutId);
        return InsightSignalPolicy.IdentityOf(commandId.Length > 0 ? commandId : shortcutId);
    }
}

public static class QuickAccessHintCatalog
{
    public static IReadOnlyList<QuickAccessHintCandidate> Build(QuickAccessHintContext context)
    {
        var candidates = new List<QuickAccessHintCandidate>();

        if (!context.HasHintHistory || context.ShowIntroHint)
            Add(new QuickAccessHintCandidate(
                "hint-intro", "hint-intro", QuickAccessHintKind.Insight,
                55, 95, 90, "Quick Access Hints appear here as you work."));

        void Add(QuickAccessHintCandidate? candidate)
        {
            if (candidate is { Inputs: not null } or { Text.Length: > 0 }) candidates.Add(candidate);
        }

        void AddGuided(QuickAccessHintCandidate? candidate, string triggerId)
        {
            if (candidate is null || !QuickAccessGuidance.IsSatisfied(triggerId, context)) return;
            Add(candidate with { Class = QuickAccessHintClass.Guidance, TriggerId = triggerId });
        }

        Add(HomeHint(context, "home-new-file", "new-file", "NewFile", "starts a new file", 55, 90, 60, purposeful: false));
        Add(HomeHint(context, "home-open-file", "open-file", "OpenFile", "opens a file", 52, 85, 55, purposeful: false));
        AddGuided(HomeHint(context, "home-open-folder", "open-folder", "OpenFolder", "opens a folder", 60, 92, 70), QuickAccessGuidance.NoFolder);

        if (context.AtlasVisible)
        {
            Add(AtlasHint(context, "atlas-filter", "AtlasFilter", "narrows the map", 62, 95, 70) ??
                new QuickAccessHintCandidate("atlas-filter", "atlas-filter", QuickAccessHintKind.Discovery,
                    55, 90, 60, string.Empty, Inputs: new QuickAccessHintInputs("atlas-filter-fallback")));
            Add(new QuickAccessHintCandidate(
                "atlas-activate", "atlas-activate", QuickAccessHintKind.Discovery,
                52, 85, 55, string.Empty, Inputs: new QuickAccessHintInputs("atlas-activate"), Purposeful: false));
            Add(AtlasHint(context, "atlas-fit", "AtlasFit", "fits the map in the view", 58, 90, 60, purposeful: false));
            Add(new QuickAccessHintCandidate(
                "atlas-zoom", "atlas-zoom", QuickAccessHintKind.Discovery,
                50, 85, 55, string.Empty, Inputs: new QuickAccessHintInputs("atlas-zoom"), Purposeful: false));
            Add(AtlasHint(context, "atlas-reveal", "AtlasRevealActiveFile", "reveals the active file", 58, 90, 70));
            Add(AtlasHint(context, "atlas-rebuild", "AtlasRebuild", "rebuilds the map", 50, 80, 50, purposeful: false));
            Add(AtlasHint(context, "atlas-collapse", "AtlasCollapse", "collapses to the project root", 50, 80, 50, purposeful: false));
            Add(AtlasHint(context, "atlas-expand", "AtlasExpand", "expands every folder", 50, 80, 50, purposeful: false));
        }
        else if (context.FolderOpen && !context.HomeVisible && context.EditorFocused)
        {
            Add(AtlasHint(context, "atlas-open", "OpenAtlas", "opens the project map", 60, 75, 70, purposeful: false));
        }

        AddLearnedHints(context, Add);

        if (context.HasDiagnostics && context.EditorFocused)
        {
            var shortcut = Shortcut(context, "NextProblem");
            if (shortcut is not null && context.DiagnosticsText.Length > 0)
                Add(new QuickAccessHintCandidate(
                    $"problems:{context.DiagnosticsText}", "problems", QuickAccessHintKind.Diagnostic,
                    85, 100, 55, string.Empty,
                    Urgent: true, ShortcutId: "NextProblem", Class: QuickAccessHintClass.UrgentDiagnostic,
                    ActionIdentity: "cmd.next-problem",
                    Inputs: new QuickAccessHintInputs("problems", Shortcut: shortcut, Detail: context.DiagnosticsText)));
            if (context.Commands.ContainsKey("cmd.quick-fix"))
                Add(new QuickAccessHintCandidate(
                    "quick-fix", "quick-fix", QuickAccessHintKind.Diagnostic,
                    68, 88, 58, string.Empty,
                    WorkflowEvidence: true,
                    CommandId: "cmd.quick-fix",
                    Inputs: new QuickAccessHintInputs("quick-fix")));
        }

        if (!context.AutoSaveEnabled && context.DirtyTabCount >= 2 && context.EditorFocused)
        {
            var shortcut = Shortcut(context, "CommandPalette");
            if (shortcut is not null && context.Commands.TryGetValue("cmd.save-all", out var saveAll))
                Add(new QuickAccessHintCandidate(
                    "save-all", "save-all", QuickAccessHintKind.Diagnostic,
                    82, 95, 50, string.Empty,
                    WorkflowEvidence: true, Urgent: true, CommandId: saveAll.Id,
                    Class: QuickAccessHintClass.UrgentDiagnostic,
                    Inputs: new QuickAccessHintInputs("save-all", Shortcut: shortcut, Action: saveAll.Title, Count: context.DirtyTabCount)));
        }

        if (!context.AutoSaveEnabled && context.DirtyTabCount == 1 && context.EditorFocused)
        {
            var shortcut = Shortcut(context, "Save");
            if (shortcut is not null)
                Add(new QuickAccessHintCandidate(
                    "save-one", "save", QuickAccessHintKind.Workflow,
                    62, 85, 45, string.Empty, WorkflowEvidence: true, ShortcutId: "Save",
                    Inputs: new QuickAccessHintInputs("save-one", Shortcut: shortcut, Action: "saves this file", Count: 1)));
        }

        var changeAllShortcut = Shortcut(context, "ChangeAllOccurrences");
        if (changeAllShortcut is not null)
            AddGuided(new QuickAccessHintCandidate(
                "change-all", "selection", QuickAccessHintKind.Workflow,
                72, 85, 50, string.Empty, WorkflowEvidence: true, ShortcutId: "ChangeAllOccurrences",
                Inputs: new QuickAccessHintInputs("shortcut", Shortcut: changeAllShortcut, Action: "renames every match")), QuickAccessGuidance.Selection);

        AddGuided(EditorHint(context, "comment-line", "ToggleLineComment", "comments this line", 56, 78, 42, purposeful: false), QuickAccessGuidance.CaretLineText);
        AddGuided(EditorHint(context, "duplicate-line", "DuplicateLineDown", "duplicates this line", 54, 76, 42, purposeful: false), QuickAccessGuidance.CaretLineText);
        if (!context.HasBookmarks && QuickAccessGuidance.IsSatisfied(QuickAccessGuidance.CaretLineText, context))
            Add(EditorHint(context, "bookmark-toggle", "ToggleBookmark", "bookmarks this line", 48, 70, 40, purposeful: false));

        AddGuided(EditorHint(context, "definition", "GoToDefinition", "jumps to a definition", 58, 82, 46, purposeful: false), QuickAccessGuidance.CaretIdentifier);

        if (context.EditorFocused && context.FolderOpen)
            Add(EditorHint(context, "find-in-project", "FindInProject", "searches the whole folder", 62, 88, 55, purposeful: false));

        if (context.EditorFocused)
            Add(EditorHint(context, "find-in-file", "FindInFile", "finds text in this file",
                context.CaretLineCount >= 200 ? 50 : 35, context.CaretLineCount >= 200 ? 80 : 45, 35,
                purposeful: context.CaretLineCount >= 200));

        AddGuided(EditorHint(context, "go-to-line", "GoToLine", "jumps to a line in this file", 55, 75, 40), QuickAccessGuidance.LongFile);
        AddGuided(new QuickAccessHintCandidate(
            "symbols-large-file", "symbols", QuickAccessHintKind.Discovery,
            68, 85, 75, string.Empty,
            Inputs: new QuickAccessHintInputs("symbols-large-file", Count: context.CaretLineCount)), QuickAccessGuidance.LargeFile);
        AddGuided(new QuickAccessHintCandidate(
            "sticky-scroll", "sticky-scroll", QuickAccessHintKind.Discovery,
            58, 85, 70, string.Empty, Inputs: new QuickAccessHintInputs("sticky-scroll")), QuickAccessGuidance.DeepIndent);

        var splitShortcut = Shortcut(context, "ToggleSplitEditor");
        if (splitShortcut is not null)
            AddGuided(new QuickAccessHintCandidate(
                "split-open", "split", QuickAccessHintKind.Discovery,
                60, 75, 50, string.Empty, ShortcutId: "ToggleSplitEditor",
                Inputs: new QuickAccessHintInputs("shortcut", Shortcut: splitShortcut, Action: "opens a second editor pane")), QuickAccessGuidance.SplitHidden);

        AddGuided(EditorHint(context, "split-focus", "FocusSecondEditorGroup", "focuses the second editor pane", 52, 72, 40), QuickAccessGuidance.SplitVisible);
        AddGuided(EditorHint(context, "terminal-open", "ToggleTerminal", "opens the terminal", 58, 80, 55, purposeful: false), QuickAccessGuidance.HiddenTerminal);

        if (context.EditorFocused && context.FolderOpen && !context.ExplorerVisible)
            Add(EditorHint(context, "explorer-open", "ToggleFileExplorer", "shows the file explorer", 55, 78, 50, purposeful: false));

        Add(HomeHint(context, "home-extensions", "open-extensions", "OpenExtensions", "opens the Marketplace", 52, 78, 50, purposeful: false));
        AddContextualHints(context, Add);

        AddGuided(TerminalHint(context, "terminal-copy", "TerminalCopy", "copies terminal output", 55, 90, 40), QuickAccessGuidance.TerminalSelection);
        AddGuided(TerminalHint(context, "terminal-search", "TerminalSearch", "searches terminal output", 60, 90, 50), QuickAccessGuidance.TerminalOutput);
        if (context.TerminalFocused)
            Add(TerminalHint(context, "terminal-new", "NewTerminalSession", "starts a new terminal session", 60, 85, 50));
        AddGuided(TerminalHint(context, "terminal-paste", "TerminalPaste", "pastes into the terminal", 50, 85, 40), QuickAccessGuidance.TerminalReady);
        AddGuided(TerminalHint(context, "terminal-empty", "NewTerminalSession", "starts a new terminal session", 55, 82, 50), QuickAccessGuidance.EmptyTerminal);

        var bookmarksShortcut = Shortcut(context, "ShowBookmarksPanel");
        if (bookmarksShortcut is not null && context.ActiveFileBookmarkCount > 0)
        {
            AddGuided(new QuickAccessHintCandidate(
                "bookmarks-active-file", "bookmarks-active-file", QuickAccessHintKind.Workflow,
                context.CaretLineHasBookmark ? 82 : 74,
                context.CaretLineHasBookmark ? 98 : 88,
                58, string.Empty,
                WorkflowEvidence: true, ShortcutId: "ShowBookmarksPanel",
                Inputs: new QuickAccessHintInputs(
                    "bookmark-open",
                    Shortcut: bookmarksShortcut,
                    Action: "open the bookmarks panel",
                    Count: context.ActiveFileBookmarkCount,
                    Reason: context.CaretLineHasBookmark ? "active-file-caret" : "active-file")), QuickAccessGuidance.ActiveFileBookmarks);
        }
        else if (bookmarksShortcut is not null && context.HasBookmarks &&
                 context.FolderOpen && context.EditorFocused && !context.BookmarksPanelVisible)
        {
            Add(new QuickAccessHintCandidate(
                "bookmarks-open", "bookmarks-open", QuickAccessHintKind.Workflow,
                55, 64, 44, string.Empty, ShortcutId: "ShowBookmarksPanel", Purposeful: false,
                Inputs: new QuickAccessHintInputs(
                    "bookmark-open",
                    Shortcut: bookmarksShortcut,
                    Action: "open the bookmarks panel",
                    Count: context.TotalBookmarkCount,
                    Reason: "other-files")));
        }

        return candidates;
    }

    private static void AddContextualHints(QuickAccessHintContext context, Action<QuickAccessHintCandidate?> add)
    {
        if (context.ExtensionUpdatesAvailable > 0 && context.Commands.Count > 0)
        {
            var updateCommand = context.Commands.ContainsKey("cmd.marketplace-update-all")
                ? "cmd.marketplace-update-all"
                : context.Commands.ContainsKey("cmd.open-marketplace") ? "cmd.open-marketplace" : string.Empty;
            if (updateCommand.Length > 0)
            {
                var canUpdateDirectly = string.Equals(updateCommand, "cmd.marketplace-update-all", StringComparison.Ordinal);
                var single = context.ExtensionUpdatesAvailable == 1;
                var named = single && context.ExtensionUpdateName.Length > 0;
                var intent = canUpdateDirectly
                    ? (single ? (named ? "extension-update-one" : "extension-update-one-generic") : "extension-updates-all")
                    : (single ? (named ? "extension-update-one-marketplace" : "extension-update-one-generic-marketplace") : "extension-updates-marketplace");
                var preference = PreferenceStrength(context, updateCommand);
                var relevance = 88 + (context.MarketplaceVisible ? 3 : 0) + (preference > InsightLearningStore.PassiveSignalWeight ? 3 : 0);
                add(new QuickAccessHintCandidate(
                    "extension-updates", "extension-updates", QuickAccessHintKind.Insight,
                    74, Math.Clamp(relevance, 0, 100), 68, string.Empty,
                    WorkflowEvidence: true,
                    CommandId: updateCommand,
                    Class: QuickAccessHintClass.GeneralNotification, EventKey: "extension-updates", ActionIdentity: updateCommand,
                    Inputs: new QuickAccessHintInputs(
                        intent,
                        Name: named ? Clip(context.ExtensionUpdateName, 40) : string.Empty,
                        Count: context.ExtensionUpdatesAvailable)));
            }
        }

        if (context.CompilerUpdatesAvailable > 0 && context.Commands.ContainsKey("cmd.marketplace-tab-compilers"))
        {
            var single = context.CompilerUpdatesAvailable == 1;
            var named = single && context.CompilerUpdateName.Length > 0;
            var preference = PreferenceStrength(context, "cmd.marketplace-tab-compilers");
            var relevance = 80 + (preference > InsightLearningStore.PassiveSignalWeight ? 4 : 0);
            add(new QuickAccessHintCandidate(
                "compiler-updates", "compiler-updates", QuickAccessHintKind.Insight,
                66, Math.Clamp(relevance, 0, 100), 58, string.Empty,
                WorkflowEvidence: true,
                CommandId: "cmd.marketplace-tab-compilers",
                Class: QuickAccessHintClass.GeneralNotification, EventKey: "compiler-updates", ActionIdentity: "cmd.marketplace-tab-compilers",
                Inputs: new QuickAccessHintInputs(
                    single ? (named ? "compiler-update-one" : "compiler-update-one-generic") : "compiler-updates-all",
                    Name: named ? Clip(context.CompilerUpdateName, 40) : string.Empty,
                    Count: context.CompilerUpdatesAvailable)));
        }

        if (context.AppUpdateAvailable)
        {
            var commandId = context.Commands.ContainsKey("cmd.install-update")
                ? "cmd.install-update"
                : context.Commands.ContainsKey("cmd.check-for-updates") ? "cmd.check-for-updates" : string.Empty;
            if (commandId.Length > 0)
            {
                var preference = PreferenceStrength(context, commandId);
                var relevance = 84 + (preference > InsightLearningStore.PassiveSignalWeight ? 4 : 0);
                var version = Clip(context.AppUpdateVersion, 24);
                var intent = string.Equals(commandId, "cmd.install-update", StringComparison.Ordinal)
                    ? (version.Length > 0 ? "app-update-install-version" : "app-update-install")
                    : "app-update-check";
                add(new QuickAccessHintCandidate(
                    "app-update", "app-update", QuickAccessHintKind.Insight,
                    72, Math.Clamp(relevance, 0, 100), 62, string.Empty,
                    WorkflowEvidence: true,
                    CommandId: commandId,
                    Class: QuickAccessHintClass.GeneralNotification, EventKey: "app-update", ActionIdentity: commandId,
                    Inputs: new QuickAccessHintInputs(intent, Detail: version)));
            }
        }

        var sourceControlRelevance = context.SourceControlVisible ? 4 : 0;
        if (context.SourceControlAhead > 0 && context.Commands.ContainsKey("cmd.git-push"))
            add(ContextCommandHint(
                context, "git-push", "git-push", "cmd.git-push",
                context.SourceControlAhead == 1 ? "git-push-one" : "git-push-many",
                64, 82 + sourceControlRelevance, 52, count: context.SourceControlAhead));
        if (context.SourceControlBehind > 0 && context.Commands.ContainsKey("cmd.git-pull"))
            add(ContextCommandHint(
                context, "git-pull", "git-pull", "cmd.git-pull",
                context.SourceControlBehind == 1 ? "git-pull-one" : "git-pull-many",
                64, 82 + sourceControlRelevance, 52, count: context.SourceControlBehind));
        if (context.SourceControlUnstagedCount > 0 && context.Commands.ContainsKey("cmd.git-stage-all"))
            add(ContextCommandHint(
                context, "git-stage-all", "git-stage-all", "cmd.git-stage-all",
                context.SourceControlUnstagedCount == 1 ? "git-stage-one" : "git-stage-many",
                62, 80 + sourceControlRelevance, 48, count: context.SourceControlUnstagedCount));
        if (context.SourceControlStagedCount > 0 && context.Commands.ContainsKey("cmd.git-commit"))
            add(ContextCommandHint(
                context, "git-commit-staged", "git-commit", "cmd.git-commit",
                context.SourceControlStagedCount == 1 ? "git-commit-one" : "git-commit-many",
                66, 84 + sourceControlRelevance, 50, count: context.SourceControlStagedCount));

        if (context.EditorFocused)
        {
            if (context.BuildAvailable && context.Commands.ContainsKey("cmd.build-current-file"))
                add(ContextCommandHint(context, "build-current", "build-current", "cmd.build-current-file", "build-current", 56, 74, 44, detail: Clip(context.CompilerName, 40)));
            if (context.RunAvailable && context.Commands.ContainsKey("cmd.run-current-file"))
                add(ContextCommandHint(context, "run-current", "run-current", "cmd.run-current-file", "run-current", 58, 76, 46, detail: Clip(context.CompilerName, 40)));
            if (QuickAccessGuidance.IsSatisfied(QuickAccessGuidance.Selection, context))
            {
                var projectSearch = context.FolderOpen && context.Commands.ContainsKey("cmd.search-selection-in-project");
                var commandId = projectSearch
                    ? "cmd.search-selection-in-project"
                    : context.Commands.ContainsKey("cmd.search-selection") ? "cmd.search-selection" : string.Empty;
                if (commandId.Length > 0)
                    add(ContextCommandHint(context, "search-selection", "search-selection", commandId,
                        projectSearch ? "search-selection-project" : "search-selection-file", 50, 68, 38) with
                    {
                        Class = QuickAccessHintClass.Guidance,
                        TriggerId = QuickAccessGuidance.Selection,
                        EventKey = string.Empty,
                    });
            }
        }
    }

    private static QuickAccessHintCandidate ContextCommandHint(
        QuickAccessHintContext context, string id, string group, string commandId, string intent,
        int benefit, int relevance, int discovery, int count = 0, string detail = "")
    {
        var preference = PreferenceStrength(context, commandId);
        var adjustedRelevance = preference > InsightLearningStore.PassiveSignalWeight ? Math.Min(100, relevance + 4) : relevance;
        return new QuickAccessHintCandidate(
            id, group, QuickAccessHintKind.Workflow, benefit, adjustedRelevance, discovery, string.Empty,
            WorkflowEvidence: true,
            CommandId: commandId,
            Class: QuickAccessHintClass.GeneralNotification, EventKey: id, ActionIdentity: commandId,
            Inputs: new QuickAccessHintInputs(intent, Detail: detail, Count: count));
    }

    private static double PreferenceStrength(QuickAccessHintContext context, string commandId)
    {
        if (!context.LearningEnabled || !context.PaletteLearningEnabled || commandId.Length == 0) return 0;
        var best = 0d;
        foreach (var preference in context.PalettePreferences)
        {
            if (!string.Equals(preference.CommandId, commandId, StringComparison.Ordinal)) continue;
            if (!IsRecent(preference.LastUsedUtc, context.UtcNow)) continue;
            if (preference.Strength > best) best = preference.Strength;
        }
        return best;
    }

    private static string Clip(string? value, int max)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max].TrimEnd();
    }

    private static QuickAccessHintCandidate? AtlasHint(
        QuickAccessHintContext context, string id, string shortcutId, string action, int benefit, int relevance, int discovery,
        bool purposeful = true)
    {
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Discovery, benefit, relevance, discovery,
            string.Empty, ShortcutId: shortcutId, Purposeful: purposeful,
            Inputs: new QuickAccessHintInputs("shortcut", Shortcut: shortcut, Action: action));
    }

    private static QuickAccessHintCandidate? HomeHint(
        QuickAccessHintContext context, string id, string group, string shortcutId, string action, int benefit, int relevance, int discovery,
        bool purposeful = true)
    {
        if (!context.HomeVisible || context.TerminalFocused) return null;
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, group, QuickAccessHintKind.Discovery, benefit, relevance, discovery,
            string.Empty, ShortcutId: shortcutId, Purposeful: purposeful,
            Inputs: new QuickAccessHintInputs("shortcut", Shortcut: shortcut, Action: action));
    }

    private static QuickAccessHintCandidate? EditorHint(
        QuickAccessHintContext context, string id, string shortcutId, string action, int benefit, int relevance, int discovery,
        bool purposeful = true)
    {
        if (!context.EditorFocused) return null;
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Workflow, benefit, relevance, discovery,
            string.Empty, ShortcutId: shortcutId, Purposeful: purposeful,
            Inputs: new QuickAccessHintInputs("shortcut", Shortcut: shortcut, Action: action));
    }

    private static QuickAccessHintCandidate? TerminalHint(
        QuickAccessHintContext context, string id, string shortcutId, string action, int benefit, int relevance, int discovery)
    {
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Workflow, benefit, relevance, discovery,
            string.Empty, ShortcutId: shortcutId,
            Inputs: new QuickAccessHintInputs("shortcut", Shortcut: shortcut, Action: action));
    }

    private static void AddLearnedHints(QuickAccessHintContext context, Action<QuickAccessHintCandidate?> add)
    {
        var suggestion = ToSuggestionContext(context);
        var queryByCommand = new Dictionary<string, (InsightQueryAssociation Association, double Score)>(StringComparer.Ordinal);
        var paletteByCommand = new Dictionary<string, InsightPaletteCommandPreference>(StringComparer.Ordinal);
        var actionByCommand = new Dictionary<string, (InsightQuickActionPreference Preference, int Tier, double Score)>(StringComparer.Ordinal);

        if (context.LearningEnabled && context.PaletteLearningEnabled)
        {
            foreach (var association in context.QueryAssociations.Where(entry => entry.Strength > 0))
            {
                if (!IsRecent(association.LastUsedUtc, context.UtcNow)) continue;
                if (!context.Commands.TryGetValue(association.CommandId, out var command)) continue;
                if (InsightSuggestionEngine.CategoryAffinity(command.Category, suggestion) <= 0) continue;
                var score = association.Strength * 100 + CommandHintRelevance(command, suggestion);
                if (!queryByCommand.TryGetValue(command.Id, out var existing) || score > existing.Score)
                    queryByCommand[command.Id] = (association, score);
            }

            foreach (var preference in context.PalettePreferences.Where(entry => entry.Strength > 0))
            {
                if (preference.Strength <= InsightLearningStore.PassiveSignalWeight + 0.15) continue;
                if (!IsRecent(preference.LastUsedUtc, context.UtcNow)) continue;
                if (!context.Commands.TryGetValue(preference.CommandId, out var command)) continue;
                if (QuickActionIdentity.IsSettingsChangeCommand(command.Id)) continue;
                if (InsightSuggestionEngine.CategoryAffinity(command.Category, suggestion) <= 0) continue;
                if (!paletteByCommand.TryGetValue(command.Id, out var existing) || preference.Strength > existing.Strength)
                    paletteByCommand[command.Id] = preference;
            }
        }

        if (context.LearningEnabled && context.QuickActionsLearningEnabled)
        {
            var focus = FocusOf(context);
            foreach (var preference in context.QuickActionPreferences.Where(entry => entry.Strength > 0))
            {
                if (preference.Strength <= InsightLearningStore.PassiveSignalWeight) continue;
                if (!IsRecent(preference.LastUsedUtc, context.UtcNow)) continue;
                var commandId = QuickActionIdentity.PaletteCommandForAction(preference.ActionId);
                if (commandId.Length == 0 || QuickActionIdentity.IsSettingsChangeCommand(commandId)) continue;
                if (!context.Commands.TryGetValue(commandId, out var command)) continue;
                if (InsightSuggestionEngine.CategoryAffinity(command.Category, suggestion) <= 0) continue;
                var tier = QuickActionContext.Tier(preference.ContextKey, context.Extension, focus, context.FolderOpen, context.TerminalSupported);
                if (tier < 0) continue;
                var score = preference.Strength * 80 + tier * 18 + CommandHintRelevance(command, suggestion);
                if (!actionByCommand.TryGetValue(command.Id, out var existing) || score > existing.Score)
                    actionByCommand[command.Id] = (preference, tier, score);
            }
        }

        var commandIds = queryByCommand.Keys.Concat(paletteByCommand.Keys).Concat(actionByCommand.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal);
        foreach (var commandId in commandIds)
        {
            if (!context.Commands.TryGetValue(commandId, out var command)) continue;
            if (QuickActionIdentity.IsSettingsChangeCommand(command.Id)) continue;
            if (!IsLearnedCommandApplicable(command.Id, context)) continue;
            var relevance = CommandHintRelevance(command, suggestion);

            var commandAction = CommandAction(command);

            if (queryByCommand.TryGetValue(commandId, out var query))
            {
                var queryShortcut = command.ShortcutText;
                var inputs = queryShortcut.Length > 0
                    ? new QuickAccessHintInputs("next-time-query-shortcut", Shortcut: queryShortcut, Action: commandAction, Query: Shorten(query.Association.Query.Trim()))
                    : new QuickAccessHintInputs("next-time-query-no-shortcut", Action: commandAction, Query: Shorten(query.Association.Query.Trim()));
                add(new QuickAccessHintCandidate(
                    $"next-time:query:{command.Id}",
                    command.ShortcutId.Length > 0 ? $"shortcut:{command.ShortcutId}" : $"command:{command.Id}",
                    QuickAccessHintKind.NextTime,
                    82, Math.Clamp(relevance + 8, 70, 98), 88,
                    string.Empty,
                    WorkflowEvidence: true,
                    ShortcutId: queryShortcut.Length > 0 ? command.ShortcutId : string.Empty,
                    CommandId: command.Id,
                    Inputs: inputs));
                continue;
            }

            if (actionByCommand.TryGetValue(commandId, out var action))
            {
                var shortcut = command.ShortcutText;
                var actionExtension = PreferenceExtension(action.Preference.ContextKey);
                var inputs = shortcut.Length > 0
                    ? actionExtension.Length > 0
                        ? new QuickAccessHintInputs("next-time-action-extension", Shortcut: shortcut, Action: commandAction, Extension: actionExtension)
                        : new QuickAccessHintInputs("next-time-action-here", Shortcut: shortcut, Action: commandAction)
                    : new QuickAccessHintInputs("next-time-action-palette", Action: commandAction);
                add(new QuickAccessHintCandidate(
                    $"next-time:action:{command.Id}", command.ShortcutId.Length > 0 ? $"shortcut:{command.ShortcutId}" : $"command:{command.Id}",
                    QuickAccessHintKind.NextTime,
                    (int)Math.Clamp(58 + action.Preference.Strength * 30 + action.Tier * 4, 58, 96),
                    Math.Clamp(relevance + action.Tier * 4, 60, 98),
                    (int)Math.Clamp(70 + action.Preference.Strength * 18, 70, 90),
                    string.Empty,
                    WorkflowEvidence: true,
                    ShortcutId: shortcut.Length > 0 ? command.ShortcutId : string.Empty,
                    CommandId: command.Id,
                    Inputs: inputs));
                continue;
            }

            if (!paletteByCommand.TryGetValue(commandId, out var palette)) continue;
            var paletteShortcut = command.ShortcutText;
            add(new QuickAccessHintCandidate(
                $"insight-favourite:{command.Id}", command.ShortcutId.Length > 0 ? $"shortcut:{command.ShortcutId}" : $"command:{command.Id}",
                QuickAccessHintKind.Insight,
                (int)Math.Clamp(56 + palette.Strength * 26, 56, 90),
                Math.Clamp(relevance + 5, 60, 98),
                (int)Math.Clamp(66 + palette.Strength * 12, 66, 84),
                string.Empty,
                WorkflowEvidence: true,
                ShortcutId: paletteShortcut.Length > 0 ? command.ShortcutId : string.Empty,
                CommandId: command.Id,
                Inputs: FavouriteHintInputs(palette, command, paletteShortcut)));
        }
    }

    private static QuickAccessHintInputs FavouriteHintInputs(InsightPaletteCommandPreference palette, QuickAccessHintCommand command, string shortcut)
    {
        var action = CommandAction(command);
        var hasShortcut = shortcut.Length > 0;
        var intent = palette.Source switch
        {
            InsightPaletteCommandSources.ActivityBar => hasShortcut ? "favourite-activity-bar-shortcut" : "favourite-activity-bar-no-shortcut",
            InsightPaletteCommandSources.CommandPalette => hasShortcut ? "favourite-palette-shortcut" : "favourite-palette-no-shortcut",
            _ => hasShortcut ? "favourite-shortcut" : "favourite-no-shortcut",
        };
        return new QuickAccessHintInputs(intent, Shortcut: hasShortcut ? shortcut : string.Empty, Action: action);
    }

    private static bool IsLearnedCommandApplicable(string commandId, QuickAccessHintContext context) => commandId switch
    {
        "cmd.open-folder" => !context.FolderOpen,
        "cmd.close-folder" => context.FolderOpen,
        "cmd.save" or "cmd.save-all" => !context.AutoSaveEnabled && context.DirtyTabCount > 0,
        "cmd.save-as" => !context.AutoSaveEnabled || context.DirtyTabCount > 0,
        "cmd.quick-fix" or "cmd.next-problem" or "cmd.previous-problem" => context.HasDiagnostics,
        "cmd.show-bookmarks" => context.HasBookmarks,
        "cmd.toggle-terminal" => context.TerminalSupported,
        "cmd.new-terminal" or "cmd.terminal-find" or "cmd.terminal-copy-selection" or "cmd.terminal-paste-selection"
            => context.TerminalSupported && (context.TerminalVisible || context.TerminalFocused),
        "cmd.git-push" => !context.SourceControlVisible || context.SourceControlAhead > 0,
        "cmd.git-pull" => !context.SourceControlVisible || context.SourceControlBehind > 0,
        "cmd.git-stage-all" => !context.SourceControlVisible || context.SourceControlUnstagedCount > 0,
        "cmd.git-commit" => !context.SourceControlVisible || context.SourceControlStagedCount > 0,
        _ => true,
    };

    private static string CommandAction(QuickAccessHintCommand command)
    {
        var title = command.Title;
        return command.Id switch
        {
            "cmd.go-to-home" => "go to Home",
            "cmd.go-to-editor" => "go to the Editor",
            "cmd.go-back" => "go back",
            "cmd.go-forward" => "go forward",
            "cmd.open-atlas" => "open Atlas",
            "cmd.open-insight-dashboard" => "open the Insight Dashboard",
            "cmd.open-marketplace" => "open the Marketplace",
            "cmd.open-settings" => "open Settings",
            "cmd.open-file" => "open a file",
            "cmd.open-folder" => "open a folder",
            "cmd.close-folder" => "close the folder",
            "cmd.new-file" => "start a new file",
            "cmd.toggle-file-explorer" => "toggle the File Explorer",
            "cmd.toggle-source-control" => "toggle Source Control",
            "cmd.toggle-terminal" => "toggle the terminal",
            "cmd.new-terminal" => "start a new terminal",
            "cmd.terminal-copy-selection" => "copy the terminal selection",
            "cmd.terminal-paste-selection" => "paste into the terminal",
            "cmd.terminal-find" => "search the terminal",
            "cmd.format-document" => "format the document",
            "cmd.go-to-definition" => "go to the definition",
            "cmd.go-to-line" => "go to a line",
            "cmd.find-in-file" => "find text in this file",
            "cmd.find-in-project" => "search the whole folder",
            "cmd.toggle-line-comment" => "comment or uncomment the line",
            "cmd.duplicate-line-down" => "duplicate the line",
            "cmd.move-line-up" => "move the line up",
            "cmd.move-line-down" => "move the line down",
            "cmd.delete-line" => "delete the line",
            "cmd.select-current-line" => "select the current line",
            "cmd.toggle-current-line-highlight" => "toggle the current line highlight",
            "cmd.toggle-bookmark" => "bookmark the line",
            "cmd.show-bookmarks" => "show bookmarks",
            "cmd.toggle-split-editor" => "toggle the split editor",
            "cmd.focus-first-editor-group" => "focus the first editor pane",
            "cmd.focus-second-editor-group" => "focus the second editor pane",
            "cmd.focus-other-editor-pane" => "focus the other editor pane",
            "cmd.cut" => "cut the selection",
            "cmd.copy" => "copy the selection",
            "cmd.paste" => "paste at the caret",
            "cmd.quick-fix" => "apply a quick fix",
            "cmd.rename-symbol" => "rename the symbol",
            "cmd.change-all-occurrences" => "rename every match",
            "cmd.save" => "save the file",
            "cmd.save-as" => "save the file as",
            "cmd.save-all" => "save all files",
            "cmd.close-active-tab" => "close the active tab",
            "cmd.scroll-editor-left" => "scroll the editor left",
            "cmd.scroll-editor-right" => "scroll the editor right",
            "cmd.scroll-editor-left-by-page" => "scroll the editor left by a page",
            "cmd.scroll-editor-right-by-page" => "scroll the editor right by a page",
            _ when title.StartsWith("Go to ", StringComparison.Ordinal) => "go to " + title[6..],
            _ when title.StartsWith("Open ", StringComparison.Ordinal) => "open " + title[5..],
            _ when title.StartsWith("Toggle ", StringComparison.Ordinal) => "toggle " + title[7..],
            _ when title.StartsWith("Show ", StringComparison.Ordinal) => "show " + title[5..],
            _ => "run " + title,
        };
    }

    private static InsightSuggestionContext ToSuggestionContext(QuickAccessHintContext context) => new(
        FocusOf(context),
        context.Extension,
        context.FolderOpen,
        context.TerminalSupported,
        context.TerminalVisible,
        context.TerminalFocused,
        context.EditorFocused,
        context.SearchVisible,
        context.SourceControlVisible,
        context.AtlasVisible,
        context.HomeVisible,
        context.SplitVisible,
        context.ExplorerVisible,
        context.HasMultipleOpenEditors ? 2 : context.EditorFocused ? 1 : 0,
        context.DirtyTabCount,
        context.HasSelection,
        context.HasDiagnostics,
        context.AutoSaveEnabled,
        context.HasBookmarks,
        context.TerminalSessionCount);

    private static string FocusOf(QuickAccessHintContext context)
    {
        if (!string.IsNullOrWhiteSpace(context.Focus)) return QuickActionContext.NormalizeFocus(context.Focus);
        return InsightSuggestionEngine.ResolveFocus(
            context.HomeVisible,
            context.AtlasVisible,
            context.TerminalFocused,
            context.SearchVisible,
            context.SourceControlVisible,
            context.EditorFocused);
    }

    private static int CommandHintRelevance(QuickAccessHintCommand command, InsightSuggestionContext suggestion)
    {
        var affinity = InsightSuggestionEngine.CategoryAffinity(command.Category, suggestion);
        return Math.Clamp(58 + (int)Math.Round(Math.Min(32, affinity)), 58, 90);
    }

    private static bool IsRecent(DateTime lastUsedUtc, DateTime utcNow) =>
        utcNow - lastUsedUtc <= QuickAccessHintScoring.LearnedPreferenceRecency;

    private static string PreferenceExtension(string contextKey)
    {
        if (!QuickActionContext.TryParse(contextKey, out var info)) return string.Empty;
        return string.Equals(info.Extension, QuickActionContext.AnyExtension, StringComparison.Ordinal)
            ? string.Empty
            : info.Extension;
    }

    private static string? Shortcut(QuickAccessHintContext context, string id) =>
        context.Shortcuts.TryGetValue(id, out var shortcut) && shortcut.Length > 0 ? shortcut : null;

    private static string Shorten(string title) =>
        title.Length > 28 ? $"{title[..27].TrimEnd()}…" : title;
}
