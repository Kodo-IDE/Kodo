// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Kodo;

public enum QuickAccessHintKind { Discovery, Workflow, Diagnostic, Insight, NextTime }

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
    bool Immediate = false,
    bool Fresh = false,
    bool Purposeful = true);

public sealed record QuickAccessHintSelection(string Id, string Text, double Score, string ShortcutId = "", string CommandId = "");

public sealed record QuickAccessHintPolicy(
    bool CanInterrupt,
    int Priority);

public static class QuickAccessHintPolicies
{
    public static QuickAccessHintPolicy For(QuickAccessHintKind kind) => kind switch
    {
        QuickAccessHintKind.Diagnostic => new(true, 90),
        QuickAccessHintKind.Insight => new(false, 60),
        QuickAccessHintKind.NextTime => new(false, 50),
        QuickAccessHintKind.Discovery => new(false, 30),
        _ => new(false, 20),
    };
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
    public bool TerminalSupported { get; init; } = true;
    public int TerminalSessionCount { get; init; }
    public IReadOnlyList<InsightQuickActionPreference> QuickActionPreferences { get; init; } = Array.Empty<InsightQuickActionPreference>();
    public IReadOnlyList<InsightPaletteCommandPreference> PalettePreferences { get; init; } = Array.Empty<InsightPaletteCommandPreference>();
    public IReadOnlyList<InsightQueryAssociation> QueryAssociations { get; init; } = Array.Empty<InsightQueryAssociation>();
    public IReadOnlyDictionary<string, string> Shortcuts { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, QuickAccessHintCommand> Commands { get; init; } = new Dictionary<string, QuickAccessHintCommand>(StringComparer.Ordinal);
}

public static class QuickAccessHintScoring
{
    public const int MinimumUsefulness = 48;
    public const double RelevanceWeight = 0.42;
    public const double BenefitWeight = 0.38;
    public const double DiscoveryWeight = 0.12;
    public const double WorkflowWeight = 0.08;
    public const int DiscoveredShortcutBonus = 8;
    public const double ImmediatePriority = 1000;
    public const double SuppressedScore = -1000;
    public static readonly TimeSpan InefficientUseRecency = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan LearnedPreferenceRecency = TimeSpan.FromDays(30);
    public static readonly TimeSpan RecentExposureWindow = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RecentDismissalWindow = TimeSpan.FromHours(2);
    public const double RecentExposurePenalty = 8;
    public const double RecentDismissalPenalty = 4;
    public const double DismissRatePenalty = 10;
    public const double ActionableNotificationBonus = 120;
    public const double FreshNotificationBonus = 10;

    public static bool IsActionable(QuickAccessHintCandidate candidate) =>
        candidate.Immediate || candidate.Urgent || candidate.Fresh ||
        candidate.Kind is QuickAccessHintKind.Diagnostic or QuickAccessHintKind.Insight or QuickAccessHintKind.NextTime;

    public static string? SuppressionReason(QuickAccessHintCandidate candidate, QuickAccessHintState? state, DateTime utcNow)
    {
        if (candidate.Text.Length == 0) return "empty";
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
    private QuickAccessHintKind? _activeKind;
    private string? _lastLoggedDecision;
    private readonly Dictionary<string, string> _eventStates = new(StringComparer.Ordinal);
    private bool _eventStatesInitialized;
    private bool _introShown;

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
        var candidates = QuickAccessHintCatalog.Build(context)
            .Concat(extraCandidates ?? Array.Empty<QuickAccessHintCandidate>())
            .Where(candidate => candidate.Id.Length > 0 && candidate.Text.Length > 0)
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

        if (context.ShowIntroHint && !_introShown && SelectBest(
                candidates.Where(candidate => string.Equals(candidate.Id, "hint-intro", StringComparison.Ordinal)).ToList(),
                candidates, context) is { } intro)
            return Activate(intro.Candidate, intro.Score, context.UtcNow);

        if (_activeId is { } activeId)
        {
            var active = candidates.FirstOrDefault(candidate => string.Equals(candidate.Id, activeId, StringComparison.Ordinal));
            if (active is not null && !IsBlockedByLifecycle(active, candidates, context.UtcNow))
            {
                if (!active.Immediate && SelectImmediate(candidates, context) is { } immediate)
                    return Activate(immediate.Candidate, immediate.Score, context.UtcNow);
                if (SelectInterrupting(candidates, context) is { } interruption)
                    return Activate(interruption.Candidate, interruption.Score, context.UtcNow);
                _activeText = active.Text;
                return new QuickAccessHintSelection(active.Id, active.Text, 0, active.ShortcutId, active.CommandId);
            }
            if (SelectImmediate(candidates, context) is { } replacement)
                return Activate(replacement.Candidate, replacement.Score, context.UtcNow);
            ClearActive();
        }

        var rejections = KodoDiagnostics.VerboseLoggingEnabled ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
        var best = SelectBest(candidates, candidates, context, rejections);
        if (best is { } choice) return Activate(choice.Candidate, choice.Score, context.UtcNow);
        if (rejections is { Count: > 0 }) LogDecision(DescribeRejections(rejections));
        return null;
    }

    public bool NoteIgnored(DateTime utcNow)
    {
        if (_activeId is not { } id) return false;
        _store.RecordQuickAccessHintIgnored(id, utcNow);
        _activeId = null;
        _activeText = string.Empty;
        _activeKind = null;
        return true;
    }

    public void ClearActive()
    {
        _activeId = null;
        _activeText = string.Empty;
        _activeKind = null;
    }

    public void NoteShortcutUsed(string shortcutId, DateTime utcNow)
    {
        if (shortcutId.Length == 0) return;
        _store.RecordQuickAccessHintLearned($"shortcut:{shortcutId}", utcNow);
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
        if (!_shortcutHints.TryGetValue(shortcutId, out var ids)) return;
        foreach (var id in ids)
            _store.RecordQuickAccessHintLearned(id, utcNow);
        if (_activeId is not null && ids.Contains(_activeId)) ClearActive();
    }

    public void NoteCommandUsed(string commandId, DateTime utcNow, bool inefficient = true)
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
        }
        if (!_commandHints.TryGetValue(commandId, out var ids)) return;
        foreach (var id in ids)
        {
            _store.RecordQuickAccessHintDiscovered(id, utcNow);
            if (inefficient && _shortcutIdOfHint.TryGetValue(id, out var shortcutId) && shortcutId.Length > 0)
                _recentShortcutMisses[shortcutId] = Math.Min(5, MissedCount(shortcutId) + 1);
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

    private (QuickAccessHintCandidate Candidate, double Score)? SelectInterrupting(
        IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context)
    {
        if (_activeKind is not { } activeKind) return null;
        var interrupting = candidates
            .Where(candidate => candidate.Kind != activeKind &&
                                QuickAccessHintPolicies.For(candidate.Kind).CanInterrupt &&
                                candidate.Urgent)
            .ToList();
        return interrupting.Count == 0 ? null : SelectBest(interrupting, candidates, context);
    }

    private (QuickAccessHintCandidate Candidate, double Score)? SelectImmediate(
        IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context)
    {
        var immediate = candidates
            .Where(candidate => candidate.Immediate &&
                                !string.Equals(candidate.Id, _activeId, StringComparison.Ordinal) &&
                                !IsBlockedByLifecycle(candidate, candidates, context.UtcNow))
            .ToList();
        return immediate.Count == 0 ? null : SelectBest(immediate, candidates, context);
    }

    private (QuickAccessHintCandidate Candidate, double Score)? SelectBest(
        IReadOnlyList<QuickAccessHintCandidate> pool, IReadOnlyList<QuickAccessHintCandidate> allCandidates,
        QuickAccessHintContext context, Dictionary<string, int>? rejections = null)
    {
        var best = default(QuickAccessHintCandidate);
        var bestScore = double.NegativeInfinity;
        var bestRank = double.NegativeInfinity;
        foreach (var candidate in pool.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            if (IsSuppressedByLearning(candidate, allCandidates, context.UtcNow))
            {
                NoteRejection(rejections, "learned");
                continue;
            }
            if (candidate.Kind == QuickAccessHintKind.NextTime && !IsInefficientlyUsed(candidate, context.UtcNow))
            {
                NoteRejection(rejections, "inefficient-use");
                continue;
            }
            var state = StateOf(candidate.Id);
            if (QuickAccessHintScoring.SuppressionReason(candidate, state, context.UtcNow) is { } reason)
            {
                NoteRejection(rejections, reason);
                continue;
            }
            if (!candidate.Purposeful)
            {
                NoteRejection(rejections, "unfounded");
                continue;
            }
            var score = QuickAccessHintScoring.Score(candidate, state, context.UtcNow);
            score += ShortcutPressure(candidate);
            if (QuickAccessHintScoring.IsActionable(candidate))
                score += QuickAccessHintScoring.ActionableNotificationBonus;
            if (candidate.Fresh) score += QuickAccessHintScoring.FreshNotificationBonus;
            if (!candidate.Immediate && score < QuickAccessHintScoring.MinimumUsefulness)
            {
                NoteRejection(rejections, "threshold");
                continue;
            }
            var rank = candidate.Immediate ? score + QuickAccessHintScoring.ImmediatePriority : score;
            if (rank <= bestRank) continue;
            best = candidate;
            bestScore = score;
            bestRank = rank;
        }

        return best is null ? null : (best, bestScore);
    }

    private QuickAccessHintSelection Activate(QuickAccessHintCandidate candidate, double score, DateTime utcNow)
    {
        _store.RecordQuickAccessHintShown(candidate.Id, utcNow);
        if (string.Equals(candidate.Id, "hint-intro", StringComparison.Ordinal)) _introShown = true;
        if (candidate.Kind == QuickAccessHintKind.NextTime && candidate.CommandId.Length > 0)
        {
            _inefficientCommands.Remove(candidate.CommandId);
            _lastInefficientUseUtc.Remove(candidate.CommandId);
        }
        _activeId = candidate.Id;
        _activeText = candidate.Text;
        _activeKind = candidate.Kind;
        LogDecision($"hint=selected id={candidate.Id} kind={candidate.Kind} score={score:0.###}");
        return new QuickAccessHintSelection(candidate.Id, candidate.Text, score, candidate.ShortcutId, candidate.CommandId);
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
            ["terminal"] = context.TerminalVisible && context.TerminalSessionCount == 0 ? "1" : string.Empty,
        };
    }

    private static bool IsNumericEvent(string key) => string.Equals(key, "dirty", StringComparison.Ordinal);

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
                yield return "selection";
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
        foreach (var candidate in candidates)
        {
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
        if (StateOf(candidate.Id)?.LearnedAtUtc is not null) return true;
        return IsSuppressedByLearning(candidate, candidates, utcNow);
    }

    private bool IsSuppressedByLearning(QuickAccessHintCandidate candidate, IReadOnlyList<QuickAccessHintCandidate> candidates, DateTime utcNow)
    {
        if (candidate.ShortcutId.Length > 0 && StateOf($"shortcut:{candidate.ShortcutId}")?.LearnedAtUtc is not null)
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
            if (candidate is { Text.Length: > 0 }) candidates.Add(candidate);
        }

        Add(HomeHint(context, "home-new-file", "new-file", "NewFile", "{0} starts a new file", 55, 90, 60, purposeful: false));
        Add(HomeHint(context, "home-open-file", "open-file", "OpenFile", "{0} opens a file", 52, 85, 55, purposeful: false));
        if (!context.FolderOpen)
            Add(HomeHint(context, "home-open-folder", "open-folder", "OpenFolder", "{0} opens a folder", 60, 92, 70));

        if (context.AtlasVisible)
        {
            Add(AtlasHint(context, "atlas-filter", "AtlasFilter", "{0} narrows the map", 62, 95, 70) ??
                new QuickAccessHintCandidate("atlas-filter", "atlas-filter", QuickAccessHintKind.Discovery,
                    55, 90, 60, "Type in the filter box to narrow the map"));
            Add(new QuickAccessHintCandidate(
                "atlas-activate", "atlas-activate", QuickAccessHintKind.Discovery,
                52, 85, 55, "Double-click a file to open it, or a folder to expand it", Purposeful: false));
            Add(AtlasHint(context, "atlas-fit", "AtlasFit", "{0} fits the map in the view", 58, 90, 60, purposeful: false));
            Add(new QuickAccessHintCandidate(
                "atlas-zoom", "atlas-zoom", QuickAccessHintKind.Discovery,
                50, 85, 55, "Scroll to zoom the map, drag to pan", Purposeful: false));
            Add(AtlasHint(context, "atlas-reveal", "AtlasRevealActiveFile", "{0} reveals the active file", 58, 90, 70));
            Add(AtlasHint(context, "atlas-rebuild", "AtlasRebuild", "{0} rebuilds the map", 50, 80, 50, purposeful: false));
            Add(AtlasHint(context, "atlas-collapse", "AtlasCollapse", "{0} collapses to the project root", 50, 80, 50, purposeful: false));
            Add(AtlasHint(context, "atlas-expand", "AtlasExpand", "{0} expands every folder", 50, 80, 50, purposeful: false));
        }
        else if (context.FolderOpen && !context.HomeVisible && context.EditorFocused)
        {
            Add(AtlasHint(context, "atlas-open", "OpenAtlas", "{0} opens the project map", 60, 75, 70, purposeful: false));
        }

        AddLearnedHints(context, Add);

        if (context.HasDiagnostics && context.EditorFocused)
        {
            var shortcut = Shortcut(context, "NextProblem");
            if (shortcut is not null && context.DiagnosticsText.Length > 0)
                Add(new QuickAccessHintCandidate(
                    $"problems:{context.DiagnosticsText}", "problems", QuickAccessHintKind.Diagnostic,
                    85, 100, 55, $"{context.DiagnosticsText}: {shortcut} goes to the next problem",
                    Urgent: true, ShortcutId: "NextProblem"));
        }

        if (!context.AutoSaveEnabled && context.DirtyTabCount >= 2 && context.EditorFocused)
        {
            var shortcut = Shortcut(context, "CommandPalette");
            if (shortcut is not null && context.Commands.TryGetValue("cmd.save-all", out var saveAll))
                Add(new QuickAccessHintCandidate(
                    "save-all", "save-all", QuickAccessHintKind.Diagnostic,
                    82, 95, 50, $"{context.DirtyTabCount} files are unsaved: {shortcut} then {saveAll.Title}",
                    WorkflowEvidence: true, Urgent: true, CommandId: saveAll.Id));
        }

        if (!context.AutoSaveEnabled && context.DirtyTabCount == 1 && context.EditorFocused)
        {
            var shortcut = Shortcut(context, "Save");
            if (shortcut is not null)
                Add(new QuickAccessHintCandidate(
                    "save-one", "save", QuickAccessHintKind.Workflow,
                    62, 85, 45, $"{shortcut} saves this file", WorkflowEvidence: true, ShortcutId: "Save"));
        }

        if (context.EditorFocused && context.HasSelection)
        {
            var shortcut = Shortcut(context, "ChangeAllOccurrences");
            if (shortcut is not null)
                Add(new QuickAccessHintCandidate(
                    "change-all", "selection", QuickAccessHintKind.Workflow,
                    72, 85, 50, $"{shortcut} renames every match", WorkflowEvidence: true, ShortcutId: "ChangeAllOccurrences",
                    Immediate: true));
        }

        if (context.EditorFocused && context.CaretLineHasText)
        {
            Add(EditorHint(context, "comment-line", "ToggleLineComment", "{0} comments this line", 58, 80, 45, purposeful: false));
            Add(EditorHint(context, "duplicate-line", "DuplicateLineDown", "{0} duplicates this line", 56, 78, 45, purposeful: false));
        }

        if (context.EditorFocused && context.FolderOpen)
            Add(EditorHint(context, "find-in-project", "FindInProject", "{0} searches the whole folder", 62, 88, 55, purposeful: false));

        if (context.EditorFocused)
        {
            Add(EditorHint(context, "definition", "GoToDefinition", "{0} jumps to a definition", 60, 85, 50, purposeful: false));
            if (!context.HasBookmarks)
                Add(EditorHint(context, "bookmark-toggle", "ToggleBookmark", "{0} bookmarks this line", 50, 72, 45, purposeful: false));
            Add(EditorHint(context, "find-in-file", "FindInFile", "{0} finds text in this file",
                context.CaretLineCount >= 200 ? 50 : 35, context.CaretLineCount >= 200 ? 80 : 45, 35,
                purposeful: context.CaretLineCount >= 200));
            if (context.CaretLineCount > 300)
                Add(EditorHint(context, "go-to-line", "GoToLine", "{0} jumps to a line in this file", 55, 75, 40));
            if (context.CaretLineCount >= 500)
                Add(new QuickAccessHintCandidate(
                    "symbols-large-file", "symbols", QuickAccessHintKind.Discovery,
                    68, 85, 75, $"Type @ in the palette to jump to a symbol in this {context.CaretLineCount}-line file"));
            if (context.CaretLineCount >= 150 && context.CaretIndentLevel >= 3 && !context.StickyScrollEnabled)
                Add(new QuickAccessHintCandidate(
                    "sticky-scroll", "sticky-scroll", QuickAccessHintKind.Discovery,
                    58, 85, 70, "Sticky scroll pins the enclosing scope while you scroll"));
        }

        if (context.EditorFocused && !context.SplitVisible && context.HasMultipleOpenEditors)
        {
            var shortcut = Shortcut(context, "ToggleSplitEditor");
            if (shortcut is not null)
                Add(new QuickAccessHintCandidate(
                    "split-open", "split", QuickAccessHintKind.Discovery,
                    60, 75, 50, $"{shortcut} opens a second editor pane", ShortcutId: "ToggleSplitEditor"));
        }

        if (context.EditorFocused && context.SplitVisible && context.HasMultipleOpenEditors)
            Add(EditorHint(context, "split-focus", "FocusSecondEditorGroup", "{0} focuses the second editor pane", 52, 72, 40));

        if (context.EditorFocused && context.FolderOpen && !context.TerminalVisible)
            Add(EditorHint(context, "terminal-open", "ToggleTerminal", "{0} opens the terminal", 58, 80, 55, purposeful: false));

        if (context.EditorFocused && context.FolderOpen && !context.ExplorerVisible)
            Add(EditorHint(context, "explorer-open", "ToggleFileExplorer", "{0} shows the file explorer", 55, 78, 50, purposeful: false));

        Add(HomeHint(context, "home-extensions", "open-extensions", "OpenExtensions", "{0} opens the Marketplace", 52, 78, 50, purposeful: false));

        if (context.TerminalFocused)
        {
            Add(TerminalHint(context, "terminal-copy", "TerminalCopy", "{0} copies terminal output", 55, 90, 40, immediate: true));
            Add(TerminalHint(context, "terminal-search", "TerminalSearch", "{0} searches terminal output", 60, 90, 50, immediate: true));
            Add(TerminalHint(context, "terminal-new", "NewTerminalSession", "{0} starts a new terminal session", 60, 85, 50, immediate: true));
            Add(TerminalHint(context, "terminal-paste", "TerminalPaste", "{0} pastes into the terminal", 50, 85, 40, immediate: true));
        }
        else if (!context.TerminalFocused && context.TerminalVisible && context.TerminalSessionCount == 0)
            Add(TerminalHint(context, "terminal-empty", "NewTerminalSession", "{0} starts a new terminal session", 55, 82, 50));

        if (context.HasBookmarks && context.FolderOpen)
            Add(EditorHint(context, "bookmarks-open", "ShowBookmarksPanel", "You have bookmarks: {0} opens them", 55, 70, 50));

        return candidates;
    }

    private static QuickAccessHintCandidate? AtlasHint(
        QuickAccessHintContext context, string id, string shortcutId, string template, int benefit, int relevance, int discovery,
        bool purposeful = true)
    {
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Discovery, benefit, relevance, discovery,
            string.Format(template, shortcut), ShortcutId: shortcutId, Purposeful: purposeful);
    }

    private static QuickAccessHintCandidate? HomeHint(
        QuickAccessHintContext context, string id, string group, string shortcutId, string template, int benefit, int relevance, int discovery,
        bool purposeful = true)
    {
        if (!context.HomeVisible || context.TerminalFocused) return null;
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, group, QuickAccessHintKind.Discovery, benefit, relevance, discovery,
            string.Format(template, shortcut), ShortcutId: shortcutId, Purposeful: purposeful);
    }

    private static QuickAccessHintCandidate? EditorHint(
        QuickAccessHintContext context, string id, string shortcutId, string template, int benefit, int relevance, int discovery,
        bool purposeful = true)
    {
        if (!context.EditorFocused) return null;
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Workflow, benefit, relevance, discovery,
            string.Format(template, shortcut), ShortcutId: shortcutId, Purposeful: purposeful);
    }

    private static QuickAccessHintCandidate? TerminalHint(
        QuickAccessHintContext context, string id, string shortcutId, string template, int benefit, int relevance, int discovery,
        bool immediate = false)
    {
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Workflow, benefit, relevance, discovery,
            string.Format(template, shortcut), ShortcutId: shortcutId, Immediate: immediate);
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
                if (preference.Strength <= InsightLearningStore.PassiveSignalWeight) continue;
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
                var queryText = queryShortcut.Length > 0
                    ? $"Next time: press {queryShortcut} to {commandAction} without searching for “{Shorten(query.Association.Query.Trim())}”"
                    : $"Next time: {commandAction} without searching for “{Shorten(query.Association.Query.Trim())}”";
                add(new QuickAccessHintCandidate(
                    $"next-time:query:{command.Id}",
                    command.ShortcutId.Length > 0 ? $"shortcut:{command.ShortcutId}" : $"command:{command.Id}",
                    QuickAccessHintKind.NextTime,
                    82, Math.Clamp(relevance + 8, 70, 98), 88,
                    queryText,
                    WorkflowEvidence: true,
                    ShortcutId: queryShortcut.Length > 0 ? command.ShortcutId : string.Empty,
                    CommandId: command.Id));
                continue;
            }

            if (actionByCommand.TryGetValue(commandId, out var action))
            {
                var shortcut = command.ShortcutText;
                var actionExtension = PreferenceExtension(action.Preference.ContextKey);
                var text = shortcut.Length > 0
                    ? actionExtension.Length > 0
                        ? $"Next time: press {shortcut} to {commandAction} in {actionExtension} files"
                        : $"Next time: press {shortcut} to {commandAction} here"
                    : $"Next time: {commandAction} from the Command Palette";
                add(new QuickAccessHintCandidate(
                    $"next-time:action:{command.Id}", command.ShortcutId.Length > 0 ? $"shortcut:{command.ShortcutId}" : $"command:{command.Id}",
                    QuickAccessHintKind.NextTime,
                    (int)Math.Clamp(58 + action.Preference.Strength * 30 + action.Tier * 4, 58, 96),
                    Math.Clamp(relevance + action.Tier * 4, 60, 98),
                    (int)Math.Clamp(70 + action.Preference.Strength * 18, 70, 90),
                    text,
                    WorkflowEvidence: true,
                    ShortcutId: shortcut.Length > 0 ? command.ShortcutId : string.Empty,
                    CommandId: command.Id));
                continue;
            }

            if (!paletteByCommand.TryGetValue(commandId, out var palette)) continue;
            var paletteShortcut = command.ShortcutText;
            var paletteText = PaletteHintText(palette, command, paletteShortcut);
            add(new QuickAccessHintCandidate(
                $"insight-favourite:{command.Id}", command.ShortcutId.Length > 0 ? $"shortcut:{command.ShortcutId}" : $"command:{command.Id}",
                QuickAccessHintKind.Insight,
                (int)Math.Clamp(56 + palette.Strength * 26, 56, 90),
                Math.Clamp(relevance + 5, 60, 98),
                (int)Math.Clamp(66 + palette.Strength * 12, 66, 84),
                paletteText,
                WorkflowEvidence: true,
                ShortcutId: paletteShortcut.Length > 0 ? command.ShortcutId : string.Empty,
                CommandId: command.Id));
        }
    }

    private static string PaletteHintText(InsightPaletteCommandPreference palette, QuickAccessHintCommand command, string shortcut)
    {
        var action = CommandAction(command);
        if (palette.Source == InsightPaletteCommandSources.ActivityBar)
            return shortcut.Length > 0
                ? $"Next time: press {shortcut} to {action} instead of the Activity Bar."
                : $"Insight noticed you often use the Activity Bar to {action}. Try it from the Command Palette.";
        if (palette.Source == InsightPaletteCommandSources.CommandPalette)
            return shortcut.Length > 0
                ? $"Insight noticed you often use the Command Palette to {action}. {shortcut} runs it directly."
                : $"Insight noticed you often use the Command Palette to {action}. Try it from the Command Palette.";
        return shortcut.Length > 0
            ? $"Insight noticed you often {action}. {shortcut} runs it directly."
            : $"Insight noticed you often {action}. Try it from the Command Palette.";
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
