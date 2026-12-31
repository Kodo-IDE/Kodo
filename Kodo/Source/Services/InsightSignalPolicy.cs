// Licensed under the GNU GPL-v3.0
using Kodo.QuickActions;
using System;
using System.Collections.Generic;

namespace Kodo.Insight;

internal enum InsightSignalTier
{
    Deliberate,
    Passive,
    Toggle,
    RepeatableStep,
    ContinuousInput,
    AmbientSwitch,
}

public sealed class InsightSignalHistoryEntry
{
    public InsightSignalHistoryEntry() { }

    public long LastUtcTicks { get; set; }

    public int Streak { get; set; }

    public int DayNumber { get; set; }

    public int DailyCount { get; set; }
}

internal static class InsightSignalPolicy
{
    private const int MaximumSignals = 512;
    private const int MaximumDailyEvents = 500;
    private const double DailyCapWeight = 0.15;

    private static readonly Dictionary<InsightSignalTier, double> TierWeights = new()
    {
        [InsightSignalTier.Deliberate] = 1.0,
        [InsightSignalTier.Passive] = 0.55,
        [InsightSignalTier.Toggle] = 0.45,
        [InsightSignalTier.RepeatableStep] = 0.25,
        [InsightSignalTier.ContinuousInput] = 0.12,
        [InsightSignalTier.AmbientSwitch] = 0.10,
    };

    private static readonly Dictionary<InsightSignalTier, int> DailyCaps = new()
    {
        [InsightSignalTier.Deliberate] = 120,
        [InsightSignalTier.Passive] = 120,
        [InsightSignalTier.Toggle] = 80,
        [InsightSignalTier.RepeatableStep] = 120,
        [InsightSignalTier.ContinuousInput] = 60,
        [InsightSignalTier.AmbientSwitch] = 80,
    };

    private static readonly Dictionary<InsightSignalTier, TimeSpan> Cooldowns = new()
    {
        [InsightSignalTier.Deliberate] = TimeSpan.Zero,
        [InsightSignalTier.Passive] = TimeSpan.Zero,
        [InsightSignalTier.Toggle] = TimeSpan.FromMilliseconds(600),
        [InsightSignalTier.RepeatableStep] = TimeSpan.FromMilliseconds(600),
        [InsightSignalTier.ContinuousInput] = TimeSpan.FromMilliseconds(1200),
        [InsightSignalTier.AmbientSwitch] = TimeSpan.FromMilliseconds(1000),
    };

    private static readonly Dictionary<InsightSignalTier, TimeSpan> BurstWindows = new()
    {
        [InsightSignalTier.Deliberate] = TimeSpan.FromSeconds(30),
        [InsightSignalTier.Passive] = TimeSpan.FromSeconds(30),
        [InsightSignalTier.Toggle] = TimeSpan.FromSeconds(20),
        [InsightSignalTier.RepeatableStep] = TimeSpan.FromSeconds(15),
        [InsightSignalTier.ContinuousInput] = TimeSpan.FromSeconds(10),
        [InsightSignalTier.AmbientSwitch] = TimeSpan.FromSeconds(10),
    };

    private static readonly double[] BurstMultipliers = [1.0, 0.8, 0.6, 0.4, 0.25, 0.15, 0.08];

    private static readonly HashSet<string> SearchCommands = new(StringComparer.Ordinal)
    {
        "cmd.find-in-file", "cmd.find-in-project", "cmd.search-in-current-folder", "cmd.search-file-by-name",
        "cmd.replace", "cmd.replace-all", "cmd.toggle-match-case", "cmd.toggle-whole-word",
        "cmd.toggle-regular-expression-search", "cmd.toggle-search-filters", "cmd.terminal-find",
        "cmd.search-selection", "cmd.search-selection-in-project",
    };

    private static readonly HashSet<string> SearchStepCommands = new(StringComparer.Ordinal)
    {
        "cmd.next-find-match", "cmd.previous-find-match",
    };

    private static readonly HashSet<string> ZoomCommands = new(StringComparer.Ordinal)
    {
        "cmd.zoom-in", "cmd.zoom-out", "cmd.reset-zoom", "cmd.atlas-zoom-in", "cmd.atlas-zoom-out",
        "cmd.atlas-fit-map", "cmd.terminal-zoom-in", "cmd.terminal-zoom-out", "cmd.terminal-zoom-reset",
        "cmd.increase-font-size", "cmd.decrease-font-size",
    };

    private static readonly HashSet<string> FilterCommands = new(StringComparer.Ordinal)
    {
        "cmd.atlas-focus-filter", "cmd.atlas-filter", "cmd.filter-explorer", "cmd.filter-bookmarks",
    };

    private static readonly HashSet<string> SwitchCommands = new(StringComparer.Ordinal)
    {
        "cmd.open-file", "cmd.switch-tab", "cmd.next-tab", "cmd.previous-tab", "cmd.open-recent",
        "cmd.show-open-editors", "cmd.go-to-editor", "cmd.go-to-home", "cmd.open-atlas",
        "cmd.open-marketplace", "cmd.focus-first-editor-group", "cmd.focus-second-editor-group",
    };

    private static readonly string[] RepeatablePatterns =
    [
        "move-line", "duplicate-line", "delete-line", "insert-line", "indent", "comment",
        "problem", "next-bookmark", "previous-bookmark",
    ];

    public static string IdentityOf(string actionId)
    {
        var trimmed = (actionId ?? string.Empty).Trim();
        if (trimmed.Length == 0) return string.Empty;
        var commandId = QuickActionIdentity.PaletteCommandForAction(trimmed);
        var canonical = commandId.Length > 0 ? commandId : QuickActionIdentity.ForCommand(trimmed);
        if (canonical.Length == 0) canonical = trimmed;
        return canonical.ToLowerInvariant();
    }

    public static InsightSignalTier TierOf(string identity, bool passive = false)
    {
        if (passive) return InsightSignalTier.Passive;
        if (identity.Length == 0) return InsightSignalTier.Deliberate;
        foreach (var pattern in RepeatablePatterns)
            if (identity.Contains(pattern, StringComparison.Ordinal))
                return InsightSignalTier.RepeatableStep;
        if (identity.Contains("toggle", StringComparison.Ordinal) ||
            identity.Contains("pin", StringComparison.Ordinal) ||
            identity.Contains("bookmark", StringComparison.Ordinal))
            return InsightSignalTier.Toggle;
        if (FilterCommands.Contains(identity) || identity.Contains("filter", StringComparison.Ordinal) ||
            SearchStepCommands.Contains(identity))
            return InsightSignalTier.ContinuousInput;
        if (ZoomCommands.Contains(identity) || identity.Contains("zoom", StringComparison.Ordinal) ||
            SearchCommands.Contains(identity))
            return InsightSignalTier.RepeatableStep;
        if (SwitchCommands.Contains(identity) ||
            identity.StartsWith("cmd.recent-", StringComparison.Ordinal) ||
            identity.StartsWith("cmd.file-", StringComparison.Ordinal))
            return InsightSignalTier.AmbientSwitch;
        return InsightSignalTier.Deliberate;
    }

    public static double BaseWeight(InsightSignalTier tier) =>
        TierWeights.TryGetValue(tier, out var weight) ? weight : 1.0;

    public static double Evaluate(
        Dictionary<string, InsightSignalHistoryEntry> signals,
        string actionId,
        DateTime utcNow,
        out string identity,
        bool passive = false)
    {
        identity = IdentityOf(actionId);
        if (identity.Length == 0) return 0;
        var tier = TierOf(identity, passive);
        var ticks = utcNow.ToUniversalTime().Ticks;
        var day = DateOnly.FromDateTime(utcNow.ToLocalTime()).DayNumber;
        if (!signals.TryGetValue(identity, out var entry))
        {
            if (signals.Count >= MaximumSignals)
            {
                var oldestKey = string.Empty;
                var oldestTicks = long.MaxValue;
                foreach (var pair in signals)
                {
                    if (pair.Value.LastUtcTicks >= oldestTicks) continue;
                    oldestTicks = pair.Value.LastUtcTicks;
                    oldestKey = pair.Key;
                }
                if (oldestKey.Length > 0) signals.Remove(oldestKey);
            }
            entry = new InsightSignalHistoryEntry();
            signals[identity] = entry;
        }

        var elapsed = entry.LastUtcTicks > 0 && ticks >= entry.LastUtcTicks
            ? TimeSpan.FromTicks(ticks - entry.LastUtcTicks)
            : TimeSpan.MaxValue;
        if (entry.DayNumber != day)
        {
            entry.DayNumber = day;
            entry.DailyCount = 0;
        }
        if (elapsed < Cooldowns[tier]) return 0;
        entry.Streak = elapsed <= BurstWindows[tier] ? Math.Min(entry.Streak + 1, 32) : 0;
        entry.LastUtcTicks = ticks;
        entry.DailyCount = Math.Min(MaximumDailyEvents, entry.DailyCount + 1);

        var multiplier = BurstMultipliers[Math.Min(entry.Streak, BurstMultipliers.Length - 1)];
        var weight = BaseWeight(tier) * multiplier;
        if (entry.DailyCount > DailyCaps[tier]) weight *= DailyCapWeight;
        return Math.Round(Math.Clamp(weight, 0, 1), 4);
    }

    public static double EffectiveWeight(double baseWeight, double signalWeight)
    {
        if (!double.IsFinite(baseWeight) || baseWeight <= 0) return 0;
        if (!double.IsFinite(signalWeight) || signalWeight <= 0) return 0;
        return Math.Round(Math.Clamp(Math.Min(baseWeight, signalWeight), 0, 2), 4);
    }
}
