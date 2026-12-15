// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using System;
using System.Collections.Generic;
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
    bool Immediate = false);

public sealed record QuickAccessHintSelection(string Id, string Text, double Score, string ShortcutId = "", string CommandId = "");

public sealed record QuickAccessHintPolicy(
    TimeSpan MinimumInterval,
    TimeSpan RepeatCooldown,
    bool CanInterrupt,
    int Priority,
    int MaximumShows);

public static class QuickAccessHintPolicies
{
    public static QuickAccessHintPolicy For(QuickAccessHintKind kind) => kind switch
    {
        QuickAccessHintKind.Diagnostic => new(TimeSpan.FromMinutes(3), TimeSpan.FromHours(3), true, 90, 6),
        QuickAccessHintKind.Insight => new(TimeSpan.FromMinutes(6), TimeSpan.FromDays(15), false, 60, 1),
        QuickAccessHintKind.NextTime => new(TimeSpan.FromMinutes(12), TimeSpan.FromDays(7), false, 50, 2),
        QuickAccessHintKind.Discovery => new(TimeSpan.FromMinutes(12), TimeSpan.FromDays(1.5), false, 30, 3),
        _ => new(TimeSpan.FromMinutes(8), TimeSpan.FromHours(6), false, 20, 4),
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
    public bool TerminalVisible { get; init; }
    public bool ExplorerVisible { get; init; } = true;
    public bool CaretLineHasText { get; init; }
    public string ReturnKeyLabel { get; init; } = "Enter";
    public int DirtyTabCount { get; init; }
    public int CaretLineCount { get; init; }
    public int CaretIndentLevel { get; init; }
    public string DiagnosticsText { get; init; } = string.Empty;
    public bool LearningEnabled { get; init; }
    public bool PaletteLearningEnabled { get; init; }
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
    public static readonly TimeSpan PassiveIgnoreCooldown = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan ImmediateRepeatCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DiscoveredQuietPeriod = TimeSpan.FromDays(3);

    public static string? SuppressionReason(QuickAccessHintCandidate candidate, QuickAccessHintState? state, DateTime utcNow)
    {
        if (candidate.Text.Length == 0) return "empty";
        if (state is null) return null;
        if (state.LearnedAtUtc is not null) return "learned";
        if (state.DismissedAtUtc is { } ignoredAt && utcNow - ignoredAt < PassiveIgnoreCooldown) return "ignored";
        if (state.DiscoveredAtUtc is { } discoveredAt &&
            candidate.ShortcutId.Length == 0 && utcNow - discoveredAt < DiscoveredQuietPeriod)
            return "discovered";
        var policy = QuickAccessHintPolicies.For(candidate.Kind);
        if (state.ShownCount >= policy.MaximumShows) return "limit";
        if (state.LastShownAtUtc is { } shownAt &&
            utcNow - shownAt < (candidate.Immediate ? ImmediateRepeatCooldown : policy.RepeatCooldown))
            return "cooldown";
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
            if (state.DiscoveredAtUtc is not null)
                score += candidate.ShortcutId.Length > 0 ? DiscoveredShortcutBonus : -10;
        }

        return Math.Round(score + QuickAccessHintPolicies.For(candidate.Kind).Priority * 0.01, 3);
    }
}

public sealed class QuickAccessHintEngine
{
    public static readonly TimeSpan RelatedHintInterval = TimeSpan.FromHours(1);
    public static readonly TimeSpan CrossCategoryQuietPeriod = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan HintDisplayLifetime = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan InterruptGracePeriod = TimeSpan.FromSeconds(4);

    private readonly IQuickAccessHintStateStore _store;
    private readonly Dictionary<string, HashSet<string>> _shortcutHints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _commandHints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _shortcutIdOfHint = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _groupShownAtUtc = new(StringComparer.Ordinal);
    private readonly Dictionary<QuickAccessHintKind, DateTime> _lastShownAtUtcByKind = new();
    private readonly Dictionary<string, int> _recentShortcutMisses = new(StringComparer.Ordinal);
    private string? _activeId;
    private string _activeText = string.Empty;
    private QuickAccessHintKind? _activeKind;
    private DateTime _activeShownAtUtc = DateTime.MinValue;
    private DateTime _lastAnyShownAtUtc = DateTime.MinValue;
    private string? _lastLoggedDecision;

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

        var candidates = QuickAccessHintCatalog.Build(context)
            .Concat(extraCandidates ?? Array.Empty<QuickAccessHintCandidate>())
            .Where(candidate => candidate.Id.Length > 0 && candidate.Text.Length > 0)
            .GroupBy(candidate => candidate.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
        UpdateLearningIndex(candidates);

        if (context.PaletteOpen)
        {
            ClearActive();
            LogDecision("hint=none reason=palette-open");
            return null;
        }

        if (_activeId is { } activeId)
        {
            var active = candidates.FirstOrDefault(candidate => string.Equals(candidate.Id, activeId, StringComparison.Ordinal));
            if (SelectImmediate(candidates, context) is { } immediate)
                return Activate(immediate.Candidate, immediate.Score, context.UtcNow);
            if (active is not null && !IsBlockedByLifecycle(active, candidates, context.UtcNow))
            {
                if (SelectInterrupting(candidates, context) is { } interruption)
                    return Activate(interruption.Candidate, interruption.Score, context.UtcNow);
                return new QuickAccessHintSelection(active.Id, _activeText, 0);
            }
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
        if (_activeKind is { } kind) _lastShownAtUtcByKind[kind] = utcNow;
        _lastAnyShownAtUtc = utcNow;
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
        if (!_shortcutHints.TryGetValue(shortcutId, out var ids)) return;
        foreach (var id in ids)
            _store.RecordQuickAccessHintLearned(id, utcNow);
        if (_activeId is not null && ids.Contains(_activeId)) ClearActive();
    }

    public void NoteCommandUsed(string commandId, DateTime utcNow)
    {
        if (commandId.Length == 0) return;
        if (!_commandHints.TryGetValue(commandId, out var ids)) return;
        foreach (var id in ids)
        {
            _store.RecordQuickAccessHintDiscovered(id, utcNow);
            if (_shortcutIdOfHint.TryGetValue(id, out var shortcutId) && shortcutId.Length > 0)
                _recentShortcutMisses[shortcutId] = Math.Min(5, MissedCount(shortcutId) + 1);
        }
        if (_activeId is not null && ids.Contains(_activeId)) ClearActive();
    }

    private int MissedCount(string shortcutId) =>
        _recentShortcutMisses.TryGetValue(shortcutId, out var count) ? count : 0;

    private double ShortcutPressure(QuickAccessHintCandidate candidate) =>
        candidate.ShortcutId.Length == 0 ? 0 : Math.Min(18, MissedCount(candidate.ShortcutId) * 6);

    private (QuickAccessHintCandidate Candidate, double Score)? SelectInterrupting(
        IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context)
    {
        if (_activeKind is not { } activeKind) return null;
        if (context.UtcNow - _activeShownAtUtc < InterruptGracePeriod) return null;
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
            if (!candidate.Immediate)
            {
                if (WasGroupShownRecently(candidate.Group, context.UtcNow) &&
                    !(candidate.Kind == QuickAccessHintKind.Diagnostic && candidate.Urgent))
                {
                    NoteRejection(rejections, "group");
                    continue;
                }
                if (WasKindShownTooRecently(candidate.Kind, context.UtcNow))
                {
                    NoteRejection(rejections, "kind");
                    continue;
                }
                if (IsWithinCrossCategoryQuietPeriod(candidate, context.UtcNow))
                {
                    NoteRejection(rejections, "quiet");
                    continue;
                }
            }
            var state = StateOf(candidate.Id);
            if (QuickAccessHintScoring.SuppressionReason(candidate, state, context.UtcNow) is { } reason)
            {
                NoteRejection(rejections, reason);
                continue;
            }
            var score = QuickAccessHintScoring.Score(candidate, state, context.UtcNow);
            score += ShortcutPressure(candidate);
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
        _activeId = candidate.Id;
        _activeText = candidate.Text;
        _activeKind = candidate.Kind;
        _activeShownAtUtc = utcNow;
        _lastShownAtUtcByKind[candidate.Kind] = utcNow;
        _lastAnyShownAtUtc = utcNow;
        _groupShownAtUtc[candidate.Group] = utcNow;
        LogDecision($"hint=selected id={candidate.Id} kind={candidate.Kind} score={score:0.###}");
        return new QuickAccessHintSelection(candidate.Id, candidate.Text, score, candidate.ShortcutId, candidate.CommandId);
    }

    private bool WasKindShownTooRecently(QuickAccessHintKind kind, DateTime utcNow) =>
        _lastShownAtUtcByKind.TryGetValue(kind, out var shownAt) &&
        utcNow - shownAt < QuickAccessHintPolicies.For(kind).MinimumInterval;

    private bool IsWithinCrossCategoryQuietPeriod(QuickAccessHintCandidate candidate, DateTime utcNow) =>
        !(QuickAccessHintPolicies.For(candidate.Kind).CanInterrupt && candidate.Urgent) &&
        utcNow - _lastAnyShownAtUtc < CrossCategoryQuietPeriod;

    private QuickAccessHintState? StateOf(string id) => _store.GetQuickAccessHintState(id);

    private void UpdateLearningIndex(IReadOnlyList<QuickAccessHintCandidate> candidates)
    {
        _shortcutHints.Clear();
        _commandHints.Clear();
        _shortcutIdOfHint.Clear();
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
            }
        }
    }

    private bool IsBlockedByLifecycle(QuickAccessHintCandidate candidate, IReadOnlyList<QuickAccessHintCandidate> candidates, DateTime utcNow)
    {
        var state = StateOf(candidate.Id);
        if (state is not null)
        {
            if (state.LearnedAtUtc is not null) return true;
            if (state.DismissedAtUtc is { } ignoredAt &&
                utcNow - ignoredAt < QuickAccessHintScoring.PassiveIgnoreCooldown)
                return true;
        }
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

    private bool WasGroupShownRecently(string group, DateTime utcNow) =>
        _groupShownAtUtc.TryGetValue(group, out var shownAt) && utcNow - shownAt < RelatedHintInterval;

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
    private const double InsightStrengthFloor = 0.6;

    public static IReadOnlyList<QuickAccessHintCandidate> Build(QuickAccessHintContext context)
    {
        var candidates = new List<QuickAccessHintCandidate>();

        if (!context.HasHintHistory)
            Add(new QuickAccessHintCandidate(
                "hint-intro", "hint-intro", QuickAccessHintKind.Insight,
                55, 95, 90, $"Quick Access Hints appear here as you work. {context.ReturnKeyLabel} runs the one shown."));

        void Add(QuickAccessHintCandidate? candidate)
        {
            if (candidate is { Text.Length: > 0 }) candidates.Add(candidate);
        }

        Add(HomeHint(context, "home-new-file", "new-file", "NewFile", "{0} starts a new file", 55, 90, 60));
        Add(HomeHint(context, "home-open-file", "open-file", "OpenFile", "{0} opens a file", 52, 85, 55));
        if (!context.FolderOpen)
            Add(HomeHint(context, "home-open-folder", "open-folder", "OpenFolder", "{0} opens a folder to get started", 60, 92, 70));

        if (context.AtlasVisible)
        {
            Add(AtlasHint(context, "atlas-filter", "AtlasFilter", "{0} narrows the map", 62, 95, 70) ??
                new QuickAccessHintCandidate("atlas-filter", "atlas-filter", QuickAccessHintKind.Discovery,
                    55, 90, 60, "Type in the filter box to narrow the map"));
            Add(new QuickAccessHintCandidate(
                "atlas-activate", "atlas-activate", QuickAccessHintKind.Discovery,
                52, 85, 55, "Double-click a file to open it, or a folder to expand it"));
            Add(AtlasHint(context, "atlas-fit", "AtlasFit", "{0} fits the map in the view", 58, 90, 60));
            Add(new QuickAccessHintCandidate(
                "atlas-zoom", "atlas-zoom", QuickAccessHintKind.Discovery,
                50, 85, 55, "Scroll to zoom the map, drag to pan"));
            Add(AtlasHint(context, "atlas-reveal", "AtlasRevealActiveFile", "{0} reveals the active file", 58, 90, 70));
            Add(AtlasHint(context, "atlas-rebuild", "AtlasRebuild", "{0} rebuilds the map", 50, 80, 50));
            Add(AtlasHint(context, "atlas-collapse", "AtlasCollapse", "{0} collapses to the project root", 50, 80, 50));
            Add(AtlasHint(context, "atlas-expand", "AtlasExpand", "{0} expands every folder", 50, 80, 50));
        }
        else if (context.FolderOpen && !context.HomeVisible && context.EditorFocused)
        {
            Add(AtlasHint(context, "atlas-open", "OpenAtlas", "{0} opens the project map", 60, 75, 70));
        }

        Add(QueryShortcutHint(context, "next-time:query"));
        Add(FavouriteShortcutHint(context));

        if (context.HasDiagnostics && context.EditorFocused)
        {
            var shortcut = Shortcut(context, "NextProblem");
            if (shortcut is not null && context.DiagnosticsText.Length > 0)
                Add(new QuickAccessHintCandidate(
                    $"problems:{context.DiagnosticsText}", "problems", QuickAccessHintKind.Diagnostic,
                    85, 100, 55, $"{context.DiagnosticsText}: {shortcut} goes to the next problem",
                    Urgent: true, ShortcutId: "NextProblem"));
        }

        if (!context.AutoSaveEnabled && context.DirtyTabCount >= 2)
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
            Add(EditorHint(context, "comment-line", "ToggleLineComment", "{0} comments this line", 58, 80, 45));
            Add(EditorHint(context, "duplicate-line", "DuplicateLineDown", "{0} duplicates this line", 56, 78, 45));
        }

        if (context.EditorFocused && context.FolderOpen)
            Add(EditorHint(context, "find-in-project", "FindInProject", "{0} searches the whole folder", 62, 88, 55));

        if (context.EditorFocused)
        {
            Add(EditorHint(context, "definition", "GoToDefinition", "{0} jumps to a definition", 60, 85, 50));
            if (!context.HasBookmarks)
                Add(EditorHint(context, "bookmark-toggle", "ToggleBookmark", "{0} bookmarks this line", 50, 72, 45));
            Add(EditorHint(context, "find-in-file", "FindInFile", "{0} finds text in this file",
                context.CaretLineCount >= 200 ? 50 : 35, context.CaretLineCount >= 200 ? 80 : 45, 35));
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

        if (!context.SplitVisible && context.HasMultipleOpenEditors)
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
            Add(EditorHint(context, "terminal-open", "ToggleTerminal", "{0} opens the terminal", 58, 80, 55));

        if (context.EditorFocused && context.FolderOpen && !context.ExplorerVisible)
            Add(EditorHint(context, "explorer-open", "ToggleFileExplorer", "{0} shows the file explorer", 55, 78, 50));

        Add(HomeHint(context, "home-extensions", "open-extensions", "OpenExtensions", "{0} opens the Marketplace", 52, 78, 50));

        if (context.TerminalFocused)
        {
            Add(TerminalHint(context, "terminal-copy", "TerminalCopy", "{0} copies terminal output", 55, 90, 40, immediate: true));
            Add(TerminalHint(context, "terminal-search", "TerminalSearch", "{0} searches terminal output", 60, 90, 50, immediate: true));
            Add(TerminalHint(context, "terminal-new", "NewTerminalSession", "{0} starts a new terminal session", 60, 85, 50, immediate: true));
            Add(TerminalHint(context, "terminal-paste", "TerminalPaste", "{0} pastes into the terminal", 50, 85, 40, immediate: true));
        }

        if (context.HasBookmarks && context.FolderOpen)
            Add(EditorHint(context, "bookmarks-open", "ShowBookmarksPanel", "You have bookmarks: {0} opens them", 55, 70, 50));

        return candidates;
    }

    private static QuickAccessHintCandidate? AtlasHint(
        QuickAccessHintContext context, string id, string shortcutId, string template, int benefit, int relevance, int discovery)
    {
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Discovery, benefit, relevance, discovery,
            string.Format(template, shortcut), ShortcutId: shortcutId);
    }

    private static QuickAccessHintCandidate? HomeHint(
        QuickAccessHintContext context, string id, string group, string shortcutId, string template, int benefit, int relevance, int discovery)
    {
        if (!context.HomeVisible || context.TerminalFocused) return null;
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, group, QuickAccessHintKind.Discovery, benefit, relevance, discovery,
            string.Format(template, shortcut), ShortcutId: shortcutId);
    }

    private static QuickAccessHintCandidate? EditorHint(
        QuickAccessHintContext context, string id, string shortcutId, string template, int benefit, int relevance, int discovery)
    {
        if (!context.EditorFocused) return null;
        var shortcut = Shortcut(context, shortcutId);
        return shortcut is null ? null : new QuickAccessHintCandidate(
            id, id, QuickAccessHintKind.Workflow, benefit, relevance, discovery,
            string.Format(template, shortcut), ShortcutId: shortcutId);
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

    private static QuickAccessHintCandidate? QueryShortcutHint(QuickAccessHintContext context, string idPrefix)
    {
        if (!context.LearningEnabled || !context.PaletteLearningEnabled) return null;
        foreach (var association in context.QueryAssociations
                     .Where(entry => entry.Strength >= InsightStrengthFloor)
                     .OrderByDescending(entry => entry.Strength)
                     .Take(6))
        {
            if (!context.Commands.TryGetValue(association.CommandId, out var command)) continue;
            if (command.ShortcutText.Length == 0 || command.ShortcutId.Length == 0) continue;
            var relevance = CommandMatchesFocus(command, context) ? 95 : 65;
            return new QuickAccessHintCandidate(
                $"{idPrefix}:{command.Id}", $"shortcut:{command.ShortcutId}", QuickAccessHintKind.NextTime,
                82, relevance, 88,
                $"Next time: {command.ShortcutText} runs {Shorten(command.Title)} without searching for “{Shorten(association.Query.Trim())}”",
                WorkflowEvidence: true, ShortcutId: command.ShortcutId, CommandId: command.Id);
        }
        return null;
    }

    private static QuickAccessHintCandidate? FavouriteShortcutHint(QuickAccessHintContext context)
    {
        if (!context.LearningEnabled || !context.PaletteLearningEnabled) return null;
        var searchCommands = context.QueryAssociations
            .Where(entry => entry.Strength >= InsightStrengthFloor)
            .Select(entry => entry.CommandId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var preference in context.PalettePreferences
                     .Where(entry => entry.Strength >= InsightStrengthFloor)
                     .Where(entry => !searchCommands.Contains(entry.CommandId))
                     .Take(8))
        {
            if (!context.Commands.TryGetValue(preference.CommandId, out var command)) continue;
            if (command.ShortcutText.Length == 0 || command.ShortcutId.Length == 0) continue;
            var relevance = CommandMatchesFocus(command, context) ? 85 : 55;
            return new QuickAccessHintCandidate(
                $"insight-favourite:{command.Id}", $"shortcut:{command.ShortcutId}", QuickAccessHintKind.Insight,
                66, relevance, 70,
                $"Insight noticed you often open {Shorten(command.Title)} from Quick Access. {command.ShortcutText} runs it directly.",
                WorkflowEvidence: true, ShortcutId: command.ShortcutId, CommandId: command.Id);
        }
        return null;
    }

    private static bool CommandMatchesFocus(QuickAccessHintCommand command, QuickAccessHintContext context) =>
        context.EditorFocused && string.Equals(command.Category, "Editor", StringComparison.OrdinalIgnoreCase) ||
        context.TerminalFocused && string.Equals(command.Category, "Terminal", StringComparison.OrdinalIgnoreCase);

    private static string? Shortcut(QuickAccessHintContext context, string id) =>
        context.Shortcuts.TryGetValue(id, out var shortcut) && shortcut.Length > 0 ? shortcut : null;

    private static string Shorten(string title) =>
        title.Length > 28 ? $"{title[..27].TrimEnd()}…" : title;
}
