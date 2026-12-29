// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Kodo.Kale;

public enum InsightExplanationSection
{
    Today,
    Overview,
    History,
    Personalization,
}

public enum InsightTrendDirection
{
    Insufficient = 0,
    Rising = 1,
    Stable = 2,
    Falling = 3,
}

public interface IKaleInsightExplanationContext
{
    InsightExplanationSection Section { get; }
    string CacheKey { get; }
    string Prompt { get; }
    string Fallback { get; }
    bool CanGenerate { get; }
    bool TryValidateAndDecode(string rawText, out string text);
}

public sealed record InsightTodayExplanationContext(
    bool LoadFailed,
    bool SafeModeActive,
    bool InsightEnabled,
    bool LearningEnabled,
    bool AnalysisComplete,
    int NewCount,
    int UpdatedCount,
    int CategoriesCount) : IKaleInsightExplanationContext
{
    public InsightExplanationSection Section => InsightExplanationSection.Today;

    public int NewCountValue => Math.Max(0, NewCount);

    public int UpdatedCountValue => Math.Max(0, UpdatedCount);

    public int CategoriesCountValue => Math.Max(0, CategoriesCount);

    public bool CanGenerate =>
        !LoadFailed && !SafeModeActive && InsightEnabled && LearningEnabled && AnalysisComplete &&
        (NewCountValue > 0 || UpdatedCountValue > 0);

    public string CacheKey =>
        $"today:{NewCountValue}:{UpdatedCountValue}:{CategoriesCountValue}:{LoadFailed}:{SafeModeActive}:{InsightEnabled}:{LearningEnabled}:{AnalysisComplete}";

    public string Prompt =>
        $"[D today n{(NewCountValue > 0 ? 1 : 0)} u{(UpdatedCountValue > 0 ? 1 : 0)} c{(CategoriesCountValue > 0 ? 1 : 0)}] ";

    public string Fallback
    {
        get
        {
            if (LoadFailed) return "Today's learning data could not be read, so Insight cannot describe today's activity.";
            if (SafeModeActive) return "Learning is paused in Safe Mode, so no new learning is recorded today.";
            if (!InsightEnabled) return "Insight is disabled, so no new learning is recorded today.";
            if (!LearningEnabled) return "Learning is turned off, so no new learning is recorded today.";
            if (!AnalysisComplete) return "Insight is still in its Analysis Period, so today's details are not shown yet.";
            var newCount = NewCountValue;
            var updatedCount = UpdatedCountValue;
            if (newCount == 0 && updatedCount == 0) return "Insight hasn't learned anything new today.";
            var parts = new List<string>(2);
            if (newCount > 0) parts.Add(newCount == 1 ? "1 new preference was established" : $"{newCount} new preferences were established");
            if (updatedCount > 0) parts.Add(updatedCount == 1 ? "1 existing preference was updated" : $"{updatedCount} existing preferences were updated");
            return string.Join(" and ", parts) + " today.";
        }
    }

    public bool TryValidateAndDecode(string rawText, out string text) =>
        InsightDashboardText.ValidateToday(this, rawText, out text);
}

public sealed record InsightOverviewExplanationContext(
    bool LoadFailed,
    bool SafeModeActive,
    bool InsightEnabled,
    bool LearningEnabled,
    bool AnalysisComplete,
    int QuickActions,
    int Palette,
    int Queries,
    int KaleUpdates) : IKaleInsightExplanationContext
{
    public InsightExplanationSection Section => InsightExplanationSection.Overview;

    public int QuickActionsValue => Math.Max(0, QuickActions);

    public int PaletteValue => Math.Max(0, Palette);

    public int QueriesValue => Math.Max(0, Queries);

    public int TotalLearned => QuickActionsValue + PaletteValue + QueriesValue;

    public int KaleUpdatesValue => Math.Max(0, KaleUpdates);

    public bool CanGenerate =>
        !LoadFailed && !SafeModeActive && InsightEnabled && LearningEnabled && AnalysisComplete &&
        (TotalLearned > 0 || KaleUpdatesValue > 0);

    public string CacheKey =>
        $"overview:{QuickActionsValue}:{PaletteValue}:{QueriesValue}:{KaleUpdatesValue}:{LoadFailed}:{SafeModeActive}:{InsightEnabled}:{LearningEnabled}:{AnalysisComplete}";

    public string Prompt =>
        $"[D overview t{(TotalLearned > 0 ? 1 : 0)} k{(KaleUpdatesValue > 0 ? 1 : 0)}] ";

    public string Fallback
    {
        get
        {
            if (LoadFailed) return "Saved Insight data could not be read, so learning totals are unavailable.";
            if (SafeModeActive) return "Insight learning is paused in Safe Mode; stored totals are unchanged.";
            if (!InsightEnabled) return "Insight is disabled; stored learning totals are unchanged.";
            if (!LearningEnabled) return "Learning is turned off; stored learning totals are unchanged.";
            if (!AnalysisComplete) return "Insight is still in its Analysis Period, so learned details are not shown yet.";
            var total = TotalLearned;
            var updates = KaleUpdatesValue;
            if (total == 0 && updates == 0) return "Nothing is stored in Insight learning yet.";
            var totalText = total == 1 ? "1 learned item" : $"{total} learned items";
            var updateText = updates == 1 ? "1 training update" : $"{updates} training updates";
            if (total > 0 && updates > 0)
                return $"Insight stores {totalText} locally on this device, and KALE has {updateText}.";
            if (total > 0) return $"Insight stores {totalText} locally on this device.";
            return $"KALE has {updateText} stored locally on this device.";
        }
    }

    public bool TryValidateAndDecode(string rawText, out string text) =>
        InsightDashboardText.ValidateOverview(this, rawText, out text);
}

public sealed record InsightHistoryExplanationContext(
    bool LoadFailed,
    bool SafeModeActive,
    bool InsightEnabled,
    bool LearningEnabled,
    bool AnalysisComplete,
    IReadOnlyList<int> LastSevenDayCounts,
    InsightTrendDirection Trend) : IKaleInsightExplanationContext
{
    public InsightExplanationSection Section => InsightExplanationSection.History;

    public IReadOnlyList<int> Counts => LastSevenDayCounts ?? [];

    public int TotalChanges => Counts.Sum(count => Math.Max(0, count));

    public int ActiveDays => Counts.Count(count => Math.Max(0, count) > 0);

    public InsightTrendDirection TrendValue => Trend;

    public bool CanGenerate =>
        !LoadFailed && !SafeModeActive && InsightEnabled && LearningEnabled && AnalysisComplete && TotalChanges > 0;

    public string CacheKey =>
        $"history:{string.Join(',', Counts.Select(count => Math.Max(0, count)))}:{(int)TrendValue}:{LoadFailed}:{SafeModeActive}:{InsightEnabled}:{LearningEnabled}:{AnalysisComplete}";

    public string Prompt =>
        $"[D history e{(TotalChanges == 0 ? 1 : 0)} a{(ActiveDays > 0 ? 1 : 0)} t0 r{(int)TrendValue}] ";

    public string Fallback
    {
        get
        {
            if (LoadFailed) return "Saved learning history could not be read.";
            if (SafeModeActive) return "Learning is paused in Safe Mode, so the last 7 days have no new activity in this session.";
            if (!InsightEnabled) return "Insight is disabled, so no new learning changes are recorded.";
            if (!LearningEnabled) return "Learning is turned off, so no new learning changes are recorded.";
            if (!AnalysisComplete) return "Insight is still in its Analysis Period, so the 7-day summary is not shown yet.";
            var total = TotalChanges;
            if (total == 0) return "No learning changes were recorded in the last 7 days.";
            var activeDays = ActiveDays;
            var text = $"Insight recorded {total} learning {(total == 1 ? "change" : "changes")} across {activeDays} active {(activeDays == 1 ? "day" : "days")} in the last 7 days.";
            return TrendValue switch
            {
                InsightTrendDirection.Rising => text + " Activity was higher later in the week.",
                InsightTrendDirection.Stable => text + " Activity was steady across the week.",
                InsightTrendDirection.Falling => text + " Activity was lower later in the week.",
                _ => text,
            };
        }
    }

    public bool TryValidateAndDecode(string rawText, out string text) =>
        InsightDashboardText.ValidateHistory(this, rawText, out text);
}

public sealed record InsightPersonalizationExplanationContext(
    bool LoadFailed,
    bool SafeModeActive,
    bool InsightEnabled,
    bool LearningEnabled,
    bool AnalysisComplete,
    int QuickActions,
    int Palette,
    int Queries) : IKaleInsightExplanationContext
{
    public InsightExplanationSection Section => InsightExplanationSection.Personalization;

    public int QuickActionsValue => Math.Max(0, QuickActions);

    public int PaletteValue => Math.Max(0, Palette);

    public int QueriesValue => Math.Max(0, Queries);

    public bool CanGenerate =>
        !LoadFailed && !SafeModeActive && InsightEnabled && LearningEnabled && AnalysisComplete &&
        (QuickActionsValue > 0 || PaletteValue > 0 || QueriesValue > 0);

    public string CacheKey =>
        $"personalization:{QuickActionsValue}:{PaletteValue}:{QueriesValue}:{LoadFailed}:{SafeModeActive}:{InsightEnabled}:{LearningEnabled}:{AnalysisComplete}";

    public string Prompt =>
        $"[D personalization q{(QuickActionsValue > 0 ? 1 : 0)} p{(PaletteValue > 0 ? 1 : 0)} s{(QueriesValue > 0 ? 1 : 0)}] ";

    public string Fallback
    {
        get
        {
            if (LoadFailed) return "Saved personalization data could not be read; defaults are in use.";
            if (SafeModeActive) return "Learning and personalization are paused in Safe Mode.";
            if (!InsightEnabled) return "Insight is disabled; stored personalization preferences are unchanged.";
            if (!LearningEnabled) return "Learning is turned off; stored personalization preferences are kept.";
            if (!AnalysisComplete) return "Learned preferences appear after the Analysis Period ends.";
            var parts = new List<string>(3);
            if (QuickActionsValue > 0) parts.Add($"{QuickActionsValue} Quick Actions {(QuickActionsValue == 1 ? "preference" : "preferences")}");
            if (PaletteValue > 0) parts.Add($"{PaletteValue} Command Palette {(PaletteValue == 1 ? "preference" : "preferences")}");
            if (QueriesValue > 0) parts.Add($"{QueriesValue} search {(QueriesValue == 1 ? "association" : "associations")}");
            if (parts.Count == 0) return "No personalized preferences are stored yet.";
            return "Insight has learned " + JoinParts(parts) + ".";
        }
    }

    public bool TryValidateAndDecode(string rawText, out string text) =>
        InsightDashboardText.ValidatePersonalization(this, rawText, out text);

    private static string JoinParts(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => parts[0],
        2 => $"{parts[0]} and {parts[1]}",
        _ => $"{string.Join(", ", parts.Take(parts.Count - 1))}, and {parts[^1]}",
    };
}

public static class InsightDashboardText
{
    private static readonly Regex PlaceholderPattern = new(@"<[A-Z0-9_]+>", RegexOptions.Compiled);
    private static readonly string[] ForbiddenPersonalClaims =
    [
        "you", "your", "yours", "habit", "habits", "personality", "trait", "traits", "intention", "intentions",
        "often", "always", "never", "prefer", "prefers", "preferred", "favorite", "favourite", "likes",
        "dislikes", "behavior", "behaviours", "behavior", "dark mode", "theme", "workflow", "productivity",
        "file", "files", "project", "projects", "code", "path", "paths", "query", "queries", "search term",
        "search terms", "streak", "chart", "next week",
    ];
    private static readonly string[] CausationWords =
    [
        "because", "caused", "cause", "causes", "due", "therefore", "improved", "improves", "improving",
        "improvement", "better", "worse", "boost", "boosted",
    ];
    private static readonly string[] TrendWords =
    [
        "trend", "trending", "increase", "increased", "increases", "increasing", "higher", "more", "rise",
        "rising", "rose", "grow", "growing", "grew", "upward", "decrease", "decreased", "decreases",
        "decreasing", "lower", "less", "fewer", "fall", "falling", "fell", "downward", "decline", "declined", "declining",
        "steady", "stable", "flat", "consistent",
    ];
    private static readonly string[] RisingWords = ["increase", "increased", "increases", "increasing", "higher", "more", "rise", "rising", "rose", "grow", "growing", "grew", "upward"];
    private static readonly string[] FallingWords = ["decrease", "decreased", "decreases", "decreasing", "lower", "less", "fewer", "fall", "falling", "fell", "downward", "decline", "declined", "declining"];
    private static readonly string[] StableWords = ["steady", "stable", "flat", "consistent"];
    private static readonly string[] TodayOnlyTerms = ["today"];

    public static KaleGenerationOptions DefaultOptions { get; } = new()
    {
        MaxTokens = 96,
        MaxCharacters = 180,
        Temperature = 0.35f,
        TopK = 40,
        TopP = 0.95f,
        RepetitionPenalty = 1.15f,
        Seed = 2606,
    };

    public static string? TryGenerateExplanation(
        IKaleInsightExplanationContext context,
        KaleLanguageModel? model,
        KaleGenerationOptions? options,
        CancellationToken cancellationToken = default)
    {
        if (model is null || !context.CanGenerate) return null;
        return KaleTextGenerator.GenerateAccepted(
            model,
            context.Prompt,
            options ?? DefaultOptions,
            6,
            raw => context.TryValidateAndDecode(raw, out var text) ? text : null,
            cancellationToken);
    }

    public static string GenerateExplanation(
        IKaleInsightExplanationContext context,
        KaleLanguageModel? model,
        KaleGenerationOptions? options,
        CancellationToken cancellationToken = default) =>
        TryGenerateExplanation(context, model, options, cancellationToken) ?? context.Fallback;

    public static InsightTrendDirection ClassifyTrend(IReadOnlyList<int> counts)
    {
        if (counts is null || counts.Count < 7) return InsightTrendDirection.Insufficient;
        var values = counts.Select(count => Math.Max(0, count)).ToArray();
        var total = values.Sum();
        var activeDays = values.Count(value => value > 0);
        if (total < 4 || activeDays < 3) return InsightTrendDirection.Insufficient;
        var firstHalf = values[0] + values[1] + values[2];
        var lastHalf = values[4] + values[5] + values[6];
        if (firstHalf == 0 || lastHalf == 0) return InsightTrendDirection.Insufficient;
        var difference = lastHalf - firstHalf;
        if (difference >= 2) return InsightTrendDirection.Rising;
        if (difference <= -2) return InsightTrendDirection.Falling;
        return InsightTrendDirection.Stable;
    }

    public static InsightTodayExplanationContext BuildTodayContext(
        InsightLearningSnapshot snapshot,
        IReadOnlyList<InsightLearningDayActivity> recent,
        bool loadFailed,
        bool safeModeActive,
        bool insightEnabled,
        bool learningEnabled,
        bool analysisComplete)
    {
        var today = recent is { Count: > 0 } ? recent[^1] : null;
        var newCount = today?.NewCount ?? 0;
        var updatedCount = today?.UpdatedCount ?? 0;
        var categories = 0;
        if (today is not null)
        {
            if (today.QuickActionsNew + today.QuickActionsUpdated > 0) categories++;
            if (today.PaletteNew + today.PaletteUpdated > 0) categories++;
            if (today.SearchNew + today.SearchUpdated > 0) categories++;
        }
        return new InsightTodayExplanationContext(
            loadFailed,
            safeModeActive,
            insightEnabled,
            learningEnabled,
            analysisComplete,
            newCount,
            updatedCount,
            categories);
    }

    public static InsightOverviewExplanationContext BuildOverviewContext(
        InsightLearningSnapshot snapshot,
        InsightKaleModelStats? stats,
        bool loadFailed,
        bool safeModeActive,
        bool insightEnabled,
        bool learningEnabled,
        bool analysisComplete) =>
        new(
            loadFailed,
            safeModeActive,
            insightEnabled,
            learningEnabled,
            analysisComplete,
            snapshot.QuickActions.Count,
            snapshot.CommandPalette.Count,
            snapshot.QueryAssociations.Count,
            stats?.Updates ?? 0);

    public static InsightHistoryExplanationContext BuildHistoryContext(
        IReadOnlyList<InsightLearningDayActivity> recent,
        bool loadFailed,
        bool safeModeActive,
        bool insightEnabled,
        bool learningEnabled,
        bool analysisComplete)
    {
        var counts = new int[7];
        if (recent is { Count: > 0 })
        {
            var source = recent.Skip(Math.Max(0, recent.Count - 7)).Take(7).ToList();
            var offset = 7 - source.Count;
            for (var index = 0; index < source.Count; index++)
                counts[offset + index] = Math.Max(0, source[index].TotalCount);
        }
        return new InsightHistoryExplanationContext(
            loadFailed,
            safeModeActive,
            insightEnabled,
            learningEnabled,
            analysisComplete,
            counts,
            ClassifyTrend(counts));
    }

    public static InsightPersonalizationExplanationContext BuildPersonalizationContext(
        InsightLearningSnapshot snapshot,
        bool loadFailed,
        bool safeModeActive,
        bool insightEnabled,
        bool learningEnabled,
        bool analysisComplete) =>
        new(
            loadFailed,
            safeModeActive,
            insightEnabled,
            learningEnabled,
            analysisComplete,
            snapshot.QuickActions.Count,
            snapshot.CommandPalette.Count,
            snapshot.QueryAssociations.Count);

    internal static bool ValidateToday(InsightTodayExplanationContext context, string rawText, out string text)
    {
        text = string.Empty;
        if (!ValidateCommon(rawText, 180, out var raw)) return false;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        if (context.NewCountValue > 0) expected.Add("<NEW>");
        if (context.UpdatedCountValue > 0) expected.Add("<UPDATED>");
        if (!ValidatePlaceholderSet(raw, expected, out var found)) return false;
        var lower = raw.ToLowerInvariant();
        if (ContainsAnyWord(raw, lower, CausationWords)) return false;
        if (ContainsAnyWord(raw, lower, TrendWords)) return false;
        if (ContainsForbiddenClaim(raw)) return false;
        if (KaleTextValidation.ContainsWord(raw, "KALE")) return false;
        if (context.NewCountValue == 0 &&
            ContainsAnyWord(raw, lower, ["new", "established", "added", "gained"]))
            return false;
        if (context.UpdatedCountValue == 0 &&
            ContainsAnyWord(raw, lower, ["updated", "update", "updates", "refreshed", "refresh", "revised", "existing"]))
            return false;
        if (ContainsRepeatedWord(raw, "established", "recorded", "updated", "refreshed", "added", "gained", "revised"))
            return false;
        if (ContainsConflictingWords(raw, "established", "recorded", "added", "gained") ||
            ContainsConflictingWords(raw, "updated", "refreshed", "revised"))
            return false;
        if (KaleTextValidation.ContainsWord(raw, "week") || KaleTextValidation.ContainsPhrase(lower, "last 7 days"))
            return false;
        if (context.NewCountValue == 0 || context.UpdatedCountValue == 0)
        {
            if (KaleTextValidation.ContainsPhrase(lower, "last 7 days")) return false;
        }
        if (context.NewCountValue == 0 && KaleTextValidation.ContainsPhrase(lower, "new preference"))
            return false;
        if (context.UpdatedCountValue == 0 && KaleTextValidation.ContainsPhrase(lower, "existing preference"))
            return false;
        var resolved = Resolve(raw, found, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["<NEW>"] = context.NewCountValue.ToString(CultureInfo.InvariantCulture),
            ["<UPDATED>"] = context.UpdatedCountValue.ToString(CultureInfo.InvariantCulture),
        }, context.NewCountValue, context.UpdatedCountValue);
        if (resolved is null) return false;
        if (context.NewCountValue == 1 && KaleTextValidation.ContainsPhrase(resolved, "new preferences"))
            return false;
        if (context.UpdatedCountValue == 1 && KaleTextValidation.ContainsPhrase(resolved, "existing preferences"))
            return false;
        if (context.NewCountValue == 0 && context.UpdatedCountValue == 0 &&
            KaleTextValidation.ContainsWord(resolved, "learned") && !KaleTextValidation.ContainsWord(resolved, "not"))
            return false;
        if (context.NewCountValue > 0 && !KaleTextValidation.ContainsWord(resolved, context.NewCountValue.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (context.UpdatedCountValue > 0 && !KaleTextValidation.ContainsWord(resolved, context.UpdatedCountValue.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (ContainsForbiddenClaim(resolved)) return false;
        text = resolved;
        return true;
    }

    internal static bool ValidateOverview(InsightOverviewExplanationContext context, string rawText, out string text)
    {
        text = string.Empty;
        if (!ValidateCommon(rawText, 190, out var raw)) return false;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        if (context.TotalLearned > 0) expected.Add("<TOTAL>");
        if (context.KaleUpdatesValue > 0) expected.Add("<UPDATES>");
        if (!ValidatePlaceholderSet(raw, expected, out var found)) return false;
        var lower = raw.ToLowerInvariant();
        if (ContainsAnyWord(raw, lower, CausationWords) || ContainsAnyWord(raw, lower, TrendWords)) return false;
        if (ContainsForbiddenClaim(raw)) return false;
        if (KaleTextValidation.ContainsWord(raw, "today") || KaleTextValidation.ContainsWord(raw, "week") ||
            KaleTextValidation.ContainsWord(raw, "days") || KaleTextValidation.ContainsWord(raw, "day"))
            return false;
        if (KaleTextValidation.ContainsPhrase(lower, "quick actions") ||
            KaleTextValidation.ContainsPhrase(lower, "command palette") ||
            KaleTextValidation.ContainsPhrase(lower, "search association") ||
            KaleTextValidation.ContainsPhrase(lower, "search associations"))
            return false;
        if (context.TotalLearned > 0 && !KaleTextValidation.ContainsPhrase(lower, "learned items"))
            return false;
        if (context.KaleUpdatesValue > 0 && !KaleTextValidation.ContainsWord(raw, "KALE"))
            return false;
        if (context.KaleUpdatesValue == 0 && KaleTextValidation.ContainsWord(raw, "KALE"))
            return false;
        var resolved = Resolve(raw, found, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["<TOTAL>"] = context.TotalLearned.ToString(CultureInfo.InvariantCulture),
            ["<UPDATES>"] = context.KaleUpdatesValue.ToString(CultureInfo.InvariantCulture),
        }, context.TotalLearned, context.KaleUpdatesValue);
        if (resolved is null) return false;
        if (context.TotalLearned == 1 && KaleTextValidation.ContainsPhrase(resolved, "learned items"))
            return false;
        if (context.KaleUpdatesValue == 1 && KaleTextValidation.ContainsPhrase(resolved, "training updates"))
            return false;
        if (context.TotalLearned == 0 && context.KaleUpdatesValue == 0 &&
            KaleTextValidation.ContainsWord(resolved, "stored") && !KaleTextValidation.ContainsWord(resolved, "nothing"))
            return false;
        if (context.TotalLearned > 0 && !KaleTextValidation.ContainsWord(resolved, context.TotalLearned.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (context.KaleUpdatesValue > 0 && !KaleTextValidation.ContainsWord(resolved, context.KaleUpdatesValue.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (ContainsForbiddenClaim(resolved)) return false;
        text = resolved;
        return true;
    }

    internal static bool ValidateHistory(InsightHistoryExplanationContext context, string rawText, out string text)
    {
        text = string.Empty;
        if (!ValidateCommon(rawText, 190, out var raw)) return false;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        if (context.TotalChanges > 0)
        {
            expected.Add("<TOTAL>");
            expected.Add("<ACTIVE_DAYS>");
        }
        if (!ValidatePlaceholderSet(raw, expected, out var found)) return false;
        var lower = raw.ToLowerInvariant();
        if (ContainsAnyWord(raw, lower, CausationWords)) return false;
        if (ContainsForbiddenClaim(raw)) return false;
        if (KaleTextValidation.ContainsWord(raw, "today")) return false;
        if (KaleTextValidation.ContainsWord(raw, "stored") || KaleTextValidation.ContainsWord(raw, "locally") ||
            KaleTextValidation.ContainsWord(raw, "device") || KaleTextValidation.ContainsWord(raw, "KALE"))
            return false;
        foreach (var trendWord in TrendWords)
        {
            if (!KaleTextValidation.ContainsWord(raw, trendWord)) continue;
            if (!TrendAllows(context.TrendValue, trendWord)) return false;
        }
        if (context.TrendValue == InsightTrendDirection.Insufficient)
        {
            if (KaleTextValidation.ContainsPhrase(lower, "later in the week")) return false;
        }
        else
        {
            var hasMatchingTrend = TrendWords.Any(word => TrendAllows(context.TrendValue, word) &&
                (KaleTextValidation.ContainsWord(raw, word) || KaleTextValidation.ContainsPhrase(lower, word)));
            if (!hasMatchingTrend) return false;
            if (context.TrendValue is InsightTrendDirection.Rising or InsightTrendDirection.Falling &&
                !KaleTextValidation.ContainsPhrase(lower, "later in the week"))
                return false;
        }
        var resolved = Resolve(raw, found, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["<TOTAL>"] = context.TotalChanges.ToString(CultureInfo.InvariantCulture),
            ["<ACTIVE_DAYS>"] = context.ActiveDays.ToString(CultureInfo.InvariantCulture),
        }, context.TotalChanges, context.ActiveDays);
        if (resolved is null) return false;
        if (context.TotalChanges == 1 && KaleTextValidation.ContainsWord(resolved, "changes"))
            return false;
        if (context.ActiveDays == 1 &&
            (KaleTextValidation.ContainsPhrase(resolved, "1 active days") ||
             KaleTextValidation.ContainsPhrase(resolved, "1 days")))
            return false;
        if (context.TotalChanges > 0 && !KaleTextValidation.ContainsWord(resolved, context.TotalChanges.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (context.TotalChanges > 0 && !KaleTextValidation.ContainsWord(resolved, context.ActiveDays.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (context.TotalChanges == 0 && KaleTextValidation.ContainsWord(resolved, "recorded") &&
            !KaleTextValidation.ContainsWord(resolved, "no"))
            return false;
        text = resolved;
        return true;
    }

    internal static bool ValidatePersonalization(InsightPersonalizationExplanationContext context, string rawText, out string text)
    {
        text = string.Empty;
        if (!ValidateCommon(rawText, 200, out var raw)) return false;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        if (context.QuickActionsValue > 0) expected.Add("<QUICK>");
        if (context.PaletteValue > 0) expected.Add("<PALETTE>");
        if (context.QueriesValue > 0) expected.Add("<QUERIES>");
        if (!ValidatePlaceholderSet(raw, expected, out var found)) return false;
        var lower = raw.ToLowerInvariant();
        if (ContainsAnyWord(raw, lower, CausationWords) || ContainsAnyWord(raw, lower, TrendWords)) return false;
        if (ContainsForbiddenClaim(raw)) return false;
        if (KaleTextValidation.ContainsWord(raw, "today") || KaleTextValidation.ContainsWord(raw, "week"))
            return false;
        if (KaleTextValidation.ContainsPhrase(lower, "quick actions") && context.QuickActionsValue == 0) return false;
        if (KaleTextValidation.ContainsPhrase(lower, "command palette") && context.PaletteValue == 0) return false;
        if ((KaleTextValidation.ContainsPhrase(lower, "search association") ||
             KaleTextValidation.ContainsPhrase(lower, "search associations")) && context.QueriesValue == 0)
            return false;
        if (context.QuickActionsValue > 0 && !KaleTextValidation.ContainsPhrase(lower, "quick actions")) return false;
        if (context.PaletteValue > 0 && !KaleTextValidation.ContainsPhrase(lower, "command palette")) return false;
        if (context.QueriesValue > 0 &&
            !KaleTextValidation.ContainsPhrase(lower, "search association") &&
            !KaleTextValidation.ContainsPhrase(lower, "search associations"))
            return false;
        if (KaleTextValidation.ContainsWord(raw, "KALE")) return false;
        if (ContainsRepeatedWord(raw, "learned", "stored", "recorded", "keeps"))
            return false;
        var resolved = Resolve(raw, found, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["<QUICK>"] = context.QuickActionsValue.ToString(CultureInfo.InvariantCulture),
            ["<PALETTE>"] = context.PaletteValue.ToString(CultureInfo.InvariantCulture),
            ["<QUERIES>"] = context.QueriesValue.ToString(CultureInfo.InvariantCulture),
        }, context.QuickActionsValue, context.PaletteValue, context.QueriesValue);
        if (resolved is null) return false;
        if (context.QuickActionsValue > 0 && !KaleTextValidation.ContainsWord(resolved, context.QuickActionsValue.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (context.PaletteValue > 0 && !KaleTextValidation.ContainsWord(resolved, context.PaletteValue.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (context.QueriesValue > 0 && !KaleTextValidation.ContainsWord(resolved, context.QueriesValue.ToString(CultureInfo.InvariantCulture)))
            return false;
        if (context.QuickActionsValue == 1 && KaleTextValidation.ContainsPhrase(resolved, "Quick Actions preferences"))
            return false;
        if (context.PaletteValue == 1 && KaleTextValidation.ContainsPhrase(resolved, "Command Palette preferences"))
            return false;
        if (context.QueriesValue == 1 && KaleTextValidation.ContainsPhrase(resolved, "search associations"))
            return false;
        if (context.QuickActionsValue == 0 && context.PaletteValue == 0 && context.QueriesValue == 0)
        {
            if (KaleTextValidation.ContainsPhrase(resolved.ToLowerInvariant(), "has learned") &&
                !KaleTextValidation.ContainsWord(resolved, "not"))
                return false;
        }
        text = resolved;
        return true;
    }

    private static bool ValidateCommon(string rawText, int maximumLength, out string raw)
    {
        raw = (rawText ?? string.Empty).Trim();
        if (raw.Length < 8 || raw.Length > maximumLength) return false;
        if (!KaleTextValidation.IsAsciiPrintable(raw)) return false;
        if (KaleTextValidation.HasUnsafeCharacters(raw, out var containsDigit) || containsDigit) return false;
        if (KaleTextValidation.ContainsUnsuitableContent(raw)) return false;
        if (KaleTextValidation.HasRunawayRepetition(raw)) return false;
        if (!KaleTextValidation.HasBalancedParenthesesAndQuotes(raw)) return false;
        if (!KaleTextValidation.EndsWithSentencePunctuation(raw)) return false;
        if (KaleTextValidation.HasSingleWordSentence(raw)) return false;
        if (raw.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) return false;
        return true;
    }

    private static bool ValidatePlaceholderSet(string raw, HashSet<string> expected, out HashSet<string> found)
    {
        found = new HashSet<string>(StringComparer.Ordinal);
        if (!KaleTextValidation.HasOnlyAllowedPlaceholders(raw, expected, out var placeholders)) return false;
        if (placeholders.Distinct(StringComparer.Ordinal).Count() != placeholders.Count) return false;
        foreach (var placeholder in placeholders) found.Add(placeholder);
        return expected.SetEquals(found);
    }

    private static string? Resolve(
        string raw,
        HashSet<string> found,
        Dictionary<string, string> values,
        params int[] allowedNumbers)
    {
        var resolved = raw;
        foreach (var placeholder in found)
        {
            if (!values.TryGetValue(placeholder, out var value)) return null;
            resolved = KaleTextValidation.ReplacePlaceholder(resolved, placeholder, value);
        }
        resolved = KaleTextValidation.CollapseWhitespace(resolved);
        if (resolved.Length == 0 || resolved.Length > 240) return null;
        if (KaleTextValidation.HasLeftoverPlaceholder(resolved)) return null;
        if (KaleTextValidation.ContainsUnsuitableContent(resolved)) return null;
        if (KaleTextValidation.HasRunawayRepetition(resolved)) return null;
        if (!KaleTextValidation.HasBalancedParenthesesAndQuotes(resolved)) return null;
        if (!KaleTextValidation.EndsWithSentencePunctuation(resolved)) return null;
        if (KaleTextValidation.HasUnexpectedNumbers(resolved, allowedNumbers)) return null;
        return resolved;
    }

    private static bool ContainsAnyWord(string text, string lower, IEnumerable<string> words) =>
        words.Any(word => KaleTextValidation.ContainsWord(text, word) || KaleTextValidation.ContainsPhrase(lower, word));

    private static bool ContainsRepeatedWord(string text, params string[] words)
    {
        var withoutPlaceholders = PlaceholderPattern.Replace(text, " ");
        foreach (var word in words)
        {
            if (Regex.Matches(withoutPlaceholders, $@"(?<![A-Za-z0-9]){Regex.Escape(word)}(?![A-Za-z0-9])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count > 1)
                return true;
        }
        return false;
    }

    private static bool ContainsConflictingWords(string text, params string[] words)
    {
        var withoutPlaceholders = PlaceholderPattern.Replace(text, " ");
        var found = words.Count(word => Regex.IsMatch(withoutPlaceholders,
            $@"(?<![A-Za-z0-9]){Regex.Escape(word)}(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        return found > 1;
    }

    private static bool ContainsForbiddenClaim(string text)
    {
        var withoutPlaceholders = PlaceholderPattern.Replace(text, " ");
        return ContainsAnyWord(withoutPlaceholders, withoutPlaceholders.ToLowerInvariant(), ForbiddenPersonalClaims);
    }

    private static bool TrendAllows(InsightTrendDirection trend, string word)
    {
        if (string.Equals(word, "trend", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(word, "trending", StringComparison.OrdinalIgnoreCase))
            return false;
        return trend switch
        {
            InsightTrendDirection.Rising => RisingWords.Contains(word, StringComparer.OrdinalIgnoreCase),
            InsightTrendDirection.Falling => FallingWords.Contains(word, StringComparer.OrdinalIgnoreCase),
            InsightTrendDirection.Stable => StableWords.Contains(word, StringComparer.OrdinalIgnoreCase),
            _ => false,
        };
    }
}
