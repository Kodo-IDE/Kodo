// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kodo.Insight;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Kodo;

public sealed record InsightLearningRow(string Title, string Detail, string StrengthText, object Key);

public sealed record InsightTodayLearningRow(string CategoryLabel, string Title, string Detail, string ChangeLabel);

public sealed record InsightLearningHistoryBar(string DayLabel, string DateLabel, string CountLabel, double BarHeight, string Tooltip);

public sealed record InsightStreakMilestoneRow(string Label, bool IsReached);

public partial class MainWindow
{
    private static readonly (string Key, string ControlName)[] InsightSections =
    [
        ("overview", "InsightSectionOverview"),
        ("today", "InsightSectionToday"),
        ("streaks", "InsightSectionStreaks"),
        ("personalization", "InsightSectionPersonalization"),
        ("analysis", "InsightSectionAnalysis"),
        ("data", "InsightSectionData"),
    ];
    private static readonly IBrush StreakSaveTileBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.1, 0.0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.9, 1.0, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#E2F7FF"), 0),
            new GradientStop(Color.Parse("#7ED4FC"), 0.45),
            new GradientStop(Color.Parse("#2F9FE0"), 1),
        },
    };
    private static readonly IBrush StreakSaveTileBorderBrush = new SolidColorBrush(Color.Parse("#6ECBF7"));
    private int _insightNavigationRequestId;
    private double? _insightNavigationTargetOffset;
    private Dictionary<string, string>? _insightCommandTitles;
    private int _insightQuickActionCount;
    private int _insightPaletteCount;
    private int _insightQueryCount;
    private string _insightOperationStatus = string.Empty;
    private InsightActivityStore? _insightActivity;
    private InsightActivityStore ActivityStore =>
        _insightActivity ??= InsightActivityStore.Load(KodoPaths.SettingsWritePath("insight-activity.json"));
    private InsightActivitySnapshot? _insightActivitySnapshot;
    private int _lastInsightActivityLocalDay = -1;
    private int _insightTodayNewCount;
    private int _insightTodayUpdatedCount;
    private bool _hasInsightLearningHistory;
    private InsightKaleModelStats? _insightKaleStats;
    private string _insightStreakMilestoneProgressText = "Next milestone: 3 days";

    public ObservableCollection<InsightLearningRow> InsightQuickActionRows { get; } = new();

    public ObservableCollection<InsightLearningRow> InsightCommandPaletteRows { get; } = new();

    public ObservableCollection<InsightLearningRow> InsightQueryRows { get; } = new();

    public ObservableCollection<InsightTodayLearningRow> InsightTodayLearningRows { get; } = new();

    public ObservableCollection<InsightLearningHistoryBar> InsightLearningHistoryRows { get; } = new();

    public ObservableCollection<InsightStreakMilestoneRow> InsightStreakMilestones { get; } = new();

    public bool HasInsightQuickActionRows => InsightQuickActionRows.Count > 0;

    public bool HasInsightCommandPaletteRows => InsightCommandPaletteRows.Count > 0;

    public bool HasInsightQueryRows => InsightQueryRows.Count > 0;

    public bool HasInsightTodayLearningRows => InsightTodayLearningRows.Count > 0;

    public bool HasInsightLearningHistory => _hasInsightLearningHistory;

    public bool HasInsightActivityData => ActivityStore.HasActivity;

    public int InsightTotalLearnedPreferencesCount =>
        CalculateInsightLearnedTotal(_insightQuickActionCount, _insightPaletteCount, _insightQueryCount);

    public string InsightTotalLearnedPreferencesText =>
        InsightTotalLearnedPreferencesCount.ToString(CultureInfo.InvariantCulture);

    public string InsightQuickActionCountText =>
        Math.Max(0, _insightQuickActionCount).ToString(CultureInfo.InvariantCulture);

    public string InsightPaletteCountText =>
        Math.Max(0, _insightPaletteCount).ToString(CultureInfo.InvariantCulture);

    public string InsightQueryCountText =>
        Math.Max(0, _insightQueryCount).ToString(CultureInfo.InvariantCulture);

    public string InsightTodayLearningStatusText
    {
        get
        {
            if (UserInsight.LoadFailed)
                return "Saved learning data could not be read, so today's learning cannot be shown.";

            var newCount = Math.Max(0, _insightTodayNewCount);
            var updatedCount = Math.Max(0, _insightTodayUpdatedCount);
            var total = newCount + updatedCount;

            if (SafeModeSession.IsActive)
                return total > 0
                    ? $"Learning is paused in Safe Mode. {FormatInsightLearningCounts(newCount, updatedCount)} No new learning is recorded this session."
                    : "Learning is paused in Safe Mode. No new learning is recorded this session.";
            if (!IsInsightEnabled)
                return total > 0
                    ? $"Insight is disabled. {FormatInsightLearningCounts(newCount, updatedCount)} No new learning is recorded while it stays off."
                    : "Insight is disabled. No new learning is recorded today.";
            if (!IsInsightLearningEnabled)
                return total > 0
                    ? $"Learning is turned off. {FormatInsightLearningCounts(newCount, updatedCount)} No new learning is recorded while it stays off."
                    : "Learning is turned off. No new learning is recorded today.";
            if (!UserInsight.IsAnalysisComplete)
            {
                var remaining = RemainingAnalysisDays;
                return $"Insight is still in its Analysis Period. {FormatInsightLearningCounts(newCount, updatedCount)} Details appear after {remaining} more qualifying coding {(remaining == 1 ? "day" : "days")}.";
            }

            return FormatInsightTodayLearningSummary(newCount, updatedCount);
        }
    }

    public string InsightCurrentStreakText => FormatInsightStreakDays(_insightActivitySnapshot?.CurrentStreak ?? 0);

    public bool HasInsightCurrentStreak => (_insightActivitySnapshot?.CurrentStreak ?? 0) > 0;

    public string InsightLongestStreakText => FormatInsightStreakDays(_insightActivitySnapshot?.LongestStreak ?? 0);

    public string InsightActiveDaysText =>
        Math.Max(0, _insightActivitySnapshot?.ActiveDaysInRange ?? 0).ToString(CultureInfo.InvariantCulture);

    public string InsightTodayActivityText => _insightActivitySnapshot?.IsActiveToday == true ? "Active" : "Not yet active";

    public string InsightStreakMilestoneProgressText => _insightStreakMilestoneProgressText;

    public string InsightStreakRangeText
    {
        get
        {
            if (_insightActivitySnapshot is not { } snapshot) return "Most recent year";
            return $"Last 53 weeks, {snapshot.RangeStart.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} to {snapshot.Today.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
        }
    }

    public string InsightStreakStatusText
    {
        get
        {
            var store = ActivityStore;
            if (store.LoadFailed)
                return "Saved activity history could not be read. Existing streaks are unavailable.";
            if (SafeModeSession.IsActive)
                return "Activity recording is paused in Safe Mode. Existing activity history is unchanged.";
            if (!IsInsightEnabled)
                return "Activity recording is off while Insight is disabled. Existing activity history is unchanged.";
            if (!IsInsightLearningEnabled)
                return "Activity recording is off while learning is disabled. Existing activity history is unchanged.";
            if (!store.HasActivity)
                return "No active days recorded yet. Type in the editor or save a file to record your first active day. You earn one streak save every 14 days of a streak, and a save protects one missed day.";
            return "An active day is recorded when you type in the editor or save a file. Only one mark is kept per local calendar day. You earn one streak save every 14 days of a streak, and a save protects one missed day.";
        }
    }

    public bool HasInsightLearningData => UserInsight.HasAnyLearningData;

    public bool HasInsightQueryAssociations => UserInsight.HasQueryAssociationData;

    public string InsightKaleStatusText
    {
        get
        {
            if (UserInsight.LoadFailed) return "Unavailable";
            var stats = _insightKaleStats;
            if (stats is null || stats.Updates == 0) return "Not trained yet";
            var domains = stats.Domains == 1 ? "1 active task" : $"{stats.Domains} active tasks";
            var updates = stats.Updates == 1 ? "1 update" : $"{stats.Updates} updates";
            return $"{domains} · {updates}";
        }
    }

    public string InsightKaleStatusDetail
    {
        get
        {
            if (UserInsight.LoadFailed)
                return "Saved KALE data could not be read. Kodo is using defaults.";
            if (!IsInsightLearningEnabled)
                return "Learning is off. Existing KALE weights are kept and still rank your choices.";
            if (SafeModeSession.IsActive)
                return "KALE is paused in Safe Mode.";
            var stats = _insightKaleStats;
            if (stats is null || stats.Updates == 0)
                return "KALE (Kodo Adaptive Learning Engine) is a multi-layer on-device neural network that trains from your choices in Quick Actions, the Command Palette, completions and hints. It uses no network and no external service.";
            var accuracy = stats.Decisions > 0
                ? $" {Math.Round(stats.TopOneAccuracy * 100, MidpointRounding.AwayFromZero):0}% top-choice accuracy across {stats.Decisions} ranked decisions."
                : string.Empty;
            return $"{stats.Parameters} local network weights learned from {stats.Updates} choices and {stats.Dismissals} dismissals.{accuracy} Everything stays on this device.";
        }
    }

    public string InsightQuickActionSummary => Summary(InsightQuickActionRows.Count, "Quick Actions preference", "Quick Actions preferences");

    public string InsightCommandPaletteSummary => Summary(InsightCommandPaletteRows.Count, "command preference", "command preferences");

    public string InsightQuerySummary => Summary(InsightQueryRows.Count, "search association", "search associations");

    public string InsightQuickActionStatusText => InsightCategoryStatus(
        InsightQuickActionRows.Count,
        "Quick Actions preference",
        "Quick Actions preferences",
        "No Quick Actions preferences learned yet.",
        "Quick Actions preferences appear after the Analysis Period.");

    public string InsightCommandPaletteStatusText => InsightCategoryStatus(
        InsightCommandPaletteRows.Count,
        "command preference",
        "command preferences",
        "No Command Palette preferences learned yet.",
        "Command Palette preferences appear after the Analysis Period.");

    public string InsightQueryStatusText => InsightCategoryStatus(
        InsightQueryRows.Count,
        "search association",
        "search associations",
        "No search associations learned yet.",
        "Search associations appear after the Analysis Period.");

    public string InsightLearningSummary
    {
        get
        {
            if (UserInsight.LoadFailed)
                return "Saved learning data could not be read. Kodo is using defaults.";

            var total = _insightQuickActionCount + _insightPaletteCount + _insightQueryCount;
            var kaleUpdates = _insightKaleStats?.Updates ?? 0;
            if (total == 0 && kaleUpdates == 0)
                return "Nothing learned yet.";
            var kaleText = kaleUpdates > 0
                ? $" KALE has {kaleUpdates} training {(kaleUpdates == 1 ? "update" : "updates")}."
                : string.Empty;
            if (!UserInsight.IsAnalysisComplete)
                return $"{total} learning {(total == 1 ? "record" : "records")} stored locally.{kaleText} Details appear when the Analysis Period ends.";
            if (total == 0)
                return $"KALE has {kaleUpdates} training {(kaleUpdates == 1 ? "update" : "updates")} stored locally on this device.";
            return $"{total} learned {(total == 1 ? "item" : "items")} stored locally on this device.{kaleText}";
        }
    }

    public string InsightStorageSummary => UserInsight.LoadFailed
        ? "Saved learning data could not be read. Kodo is using defaults until you save new data."
        : $"Stored locally in {Path.GetFileName(UserInsight.FilePath)}. Insight uses KALE, a multi-layer on-device neural network, and never connects to the network.";

    public double InsightAnalysisProgress => CalculateInsightAnalysisProgress(
        UserInsight.AnalysisCompletedDays,
        UserInsight.AnalysisRequiredDays,
        UserInsight.IsAnalysisComplete);

    public string InsightAnalysisProgressPercentText =>
        $"{Math.Round(InsightAnalysisProgress * 100, MidpointRounding.AwayFromZero)}%";

    public string InsightAnalysisProgressText => FormatInsightAnalysisProgressText(
        UserInsight.AnalysisCompletedDays,
        UserInsight.AnalysisRequiredDays,
        UserInsight.IsAnalysisComplete,
        UserInsight.SkipAnalysisPeriod);

    public string InsightAnalysisStatusText =>
        UserInsight.SkipAnalysisPeriod ? "Skipped" :
        UserInsight.IsAnalysisComplete ? "Complete" :
        "In progress";

    public string InsightAnalysisCompactStatus
    {
        get
        {
            var required = Math.Max(1, UserInsight.AnalysisRequiredDays);
            var completed = Math.Clamp(UserInsight.AnalysisCompletedDays, 0, required);
            if (UserInsight.SkipAnalysisPeriod)
                return "The Analysis Period is skipped in Developer Options.";
            if (UserInsight.IsAnalysisComplete)
                return $"All {required} qualifying coding days are recorded.";
            var remaining = Math.Max(0, required - completed);
            return $"{completed} of {required} qualifying coding days recorded. {remaining} {(remaining == 1 ? "day" : "days")} to go.";
        }
    }

    public string InsightAnalysisDetailText =>
        "Only qualifying coding days of actual Kodo use count, so time away does not move the count. Insight details appear after the period ends. Completion ranking and Quick Access Hints use KALE immediately, and established Quick Actions preferences can still guide suggestions before then. Clearing learning data starts the Analysis Period again.";

    public string InsightHintsStatusText => SafeModeSession.IsActive
        ? "Paused in Safe Mode"
        : IsQuickAccessHintsEnabled ? "Enabled" : "Disabled";

    public string InsightHintsStatusDetail => SafeModeSession.IsActive
        ? "Hints are off for this session. Restart Kodo normally to use them."
        : IsQuickAccessHintsEnabled
            ? "Context hints are ranked by KALE and appear immediately. They clear after 8 seconds, or later when the text needs more pages."
            : "Turn on Quick Access Hints in Settings to see context hints.";

    public string InsightAnalysisEnabledStatusText => SafeModeSession.IsActive
        ? "Disabled in Safe Mode"
        : IsInsightEnabled ? "Enabled" : "Disabled";

    public string InsightAnalysisEnabledStatusDetail => SafeModeSession.IsActive
        ? "Insight analysis is off for this session. Restart Kodo normally to use it."
        : IsInsightEnabled
            ? "Code suggestions and optional analyses follow this setting."
            : "Turn on Enable Insight in Settings to use analysis and suggestions.";

    public string InsightLearningStatusText => SafeModeSession.IsActive
        ? "Paused in Safe Mode"
        : IsInsightLearningEnabled ? "Enabled" : "Disabled";

    public string InsightLearningStatusDetail => SafeModeSession.IsActive
        ? RegionalSpelling.Apply("Learning and personalization are paused. Restart Kodo normally to use them.")
        : IsInsightLearningEnabled
            ? "KALE, the Kodo Adaptive Learning Engine, uses a multi-layer on-device neural network that learns from your choices and never connects to the network."
            : "New interactions are not recorded. Existing learning data is kept.";

    public string InsightPreferencesStatusText
    {
        get
        {
            if (UserInsight.LoadFailed)
                return "Unavailable";
            if (!UserInsight.IsAnalysisComplete)
                return "Not ready yet";
            return HasInsightLearningData || HasInsightQueryAssociations ? "Available" : "None yet";
        }
    }

    public string InsightPreferencesAvailabilityText
    {
        get
        {
            if (UserInsight.LoadFailed)
                return "Saved learning data could not be read; defaults are in use.";
            if (!UserInsight.IsAnalysisComplete)
            {
                var remaining = Math.Max(0, UserInsight.AnalysisRequiredDays - UserInsight.AnalysisCompletedDays);
                return $"Learned details appear after {remaining} more qualifying coding {(remaining == 1 ? "day" : "days")}.";
            }
            if (!IsInsightLearningEnabled)
                return HasInsightLearningData || HasInsightQueryAssociations
                    ? "Learning is off. Existing learned details are listed below."
                    : "Learning is off. Turn it on in Settings to build preferences.";
            if (!HasInsightLearningData && !HasInsightQueryAssociations)
                return "Use Kodo and its learning features to build preferences.";
            return "Learned preferences and search associations are listed below.";
        }
    }

    public string InsightBackupStatusText => HasInsightBackupFile
        ? $"A backup file is available: {Path.GetFileName(UserInsight.BackupFilePath)}."
        : "No backup file exists yet.";

    private bool _isInsightLearningEnabled = true;

    public bool IsInsightLearningEnabled
    {
        get => _isInsightLearningEnabled;
        set
        {
            if (value && !SafeModeSession.Policy.AllowPersonalization)
            {
                ShowStatusBarMessage(RegionalSpelling.Apply("Personalization is paused in Safe Mode. Restart Kodo normally to use it."));
                return;
            }
            if (_isInsightLearningEnabled == value) return;
            _isInsightLearningEnabled = value;
            if (_userInsight is not null) _userInsight.IsLearningEnabled = value;
            OnPropertyChanged();
            SaveSettings();
            RefreshQuickActions();
            RefreshOpenCommandPaletteRanking();
            RefreshInsightDashboard();
            RefreshQuickAccessHintsAfterSettingsChange();
            RefreshWelcomeMessageAfterStreakChange();
            ShowStatusBarMessage(value
                ? "Insight learning enabled."
                : "Insight learning disabled. Existing learning is kept.");
        }
    }

    private bool _hasInsightBackupFile;

    public bool HasInsightBackupFile
    {
        get => _hasInsightBackupFile;
        private set
        {
            if (_hasInsightBackupFile == value) return;
            _hasInsightBackupFile = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InsightBackupStatusText));
        }
    }

    public string InsightOperationStatus
    {
        get => _insightOperationStatus;
        private set
        {
            if (string.Equals(_insightOperationStatus, value, StringComparison.Ordinal)) return;
            _insightOperationStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasInsightOperationStatus));
        }
    }

    public bool HasInsightOperationStatus => !string.IsNullOrWhiteSpace(_insightOperationStatus);

    private void SetInsightOperationStatus(string message) => InsightOperationStatus = message;

    private void ReportInsightOperation(string message)
    {
        SetInsightOperationStatus(message);
        ShowStatusBarMessage(message);
    }

    private void RefreshInsightBackupState()
    {
        HasInsightBackupFile = UserInsight.HasBackup;
        OnPropertyChanged(nameof(InsightBackupStatusText));
    }

    private static string Summary(int count, string singular, string plural) => count switch
    {
        0 => string.Empty,
        1 => $"1 {singular}.",
        _ => $"{count} {plural}.",
    };

    private int RemainingAnalysisDays =>
        Math.Max(0, UserInsight.AnalysisRequiredDays - UserInsight.AnalysisCompletedDays);

    private string InsightCategoryStatus(
        int count,
        string singular,
        string plural,
        string emptyText,
        string pendingText)
    {
        if (UserInsight.LoadFailed)
            return "Saved learning data could not be read.";
        if (!UserInsight.IsAnalysisComplete)
        {
            var remaining = RemainingAnalysisDays;
            return $"{pendingText} {remaining} qualifying coding {(remaining == 1 ? "day remains" : "days remain")}.";
        }
        return count == 0 ? emptyText : Summary(count, singular, plural);
    }

    internal static double CalculateInsightAnalysisProgress(int completedDays, int requiredDays, bool analysisComplete)
    {
        if (analysisComplete) return 1d;
        if (requiredDays <= 0) return 0d;
        return Math.Clamp((double)Math.Max(0, completedDays) / requiredDays, 0d, 1d);
    }

    internal static string FormatInsightAnalysisProgressText(
        int completedDays,
        int requiredDays,
        bool analysisComplete,
        bool skipAnalysisPeriod)
    {
        if (skipAnalysisPeriod)
            return "The Analysis Period is skipped, so results are available now.";

        var required = Math.Max(1, requiredDays);
        var completed = Math.Clamp(completedDays, 0, required);
        if (analysisComplete)
            return $"Analysis Period complete: {completed} of {required} qualifying coding days recorded.";
        if (completed == 0)
            return $"No coding days recorded yet. Insight shows its first results after {required} qualifying coding days of use.";

        var remaining = Math.Max(0, required - completed);
        return $"{completed} of {required} coding days completed, {remaining} {(remaining == 1 ? "day" : "days")} to go.";
    }

    private void RefreshInsightDashboard()
    {
        InsightQuickActionRows.Clear();
        InsightCommandPaletteRows.Clear();
        InsightQueryRows.Clear();
        InsightTodayLearningRows.Clear();
        InsightLearningHistoryRows.Clear();

        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now.ToLocalTime());
        var snapshot = UserInsight.GetSnapshot(now);
        _insightKaleStats = UserInsight.GetKaleStats(now);
        var recentLearning = UserInsight.GetRecentLearningActivity(now, 7);
        _insightQuickActionCount = snapshot.QuickActions.Count;
        _insightPaletteCount = snapshot.CommandPalette.Count;
        _insightQueryCount = snapshot.QueryAssociations.Count;
        var todayLearning = recentLearning.Count > 0 ? recentLearning[^1] : null;
        _insightTodayNewCount = todayLearning?.NewCount ?? 0;
        _insightTodayUpdatedCount = todayLearning?.UpdatedCount ?? 0;

        if (UserInsight.IsAnalysisComplete)
        {
            foreach (var entry in snapshot.QuickActions)
                InsightQuickActionRows.Add(new InsightLearningRow(
                    HumanizeIdentifier(entry.ActionId),
                    ContextLabel(entry.ContextKey),
                    StrengthLabel(entry.Strength),
                    entry));

            foreach (var entry in snapshot.CommandPalette)
                InsightCommandPaletteRows.Add(new InsightLearningRow(
                    CommandTitle(entry.CommandId),
                    "Chosen in the Command Palette",
                    StrengthLabel(entry.Strength),
                    entry));

            foreach (var entry in snapshot.QueryAssociations)
                InsightQueryRows.Add(new InsightLearningRow(
                    $"“{entry.Query}” leads to {CommandTitle(entry.CommandId)}",
                    "Learned search association",
                    StrengthLabel(entry.Strength),
                    entry));

            var todayRows = new List<(InsightTodayLearningRow Row, int CategoryOrder, bool IsNew)>();
            foreach (var entry in snapshot.QuickActions)
                AddInsightTodayLearningRow(todayRows, "Quick Actions", 0,
                    HumanizeIdentifier(entry.ActionId),
                    $"Chosen more often in {ContextLabel(entry.ContextKey)}.",
                    entry.LastUsedUtc, entry.FirstUsedUtc, today);
            foreach (var entry in snapshot.CommandPalette)
                AddInsightTodayLearningRow(todayRows, "Command Palette", 1,
                    CommandTitle(entry.CommandId),
                    "Chosen more often in the Command Palette.",
                    entry.LastUsedUtc, entry.FirstUsedUtc, today);
            foreach (var entry in snapshot.QueryAssociations)
                AddInsightTodayLearningRow(todayRows, RegionalSpelling.Apply("Personalized Search"), 2,
                    $"“{entry.Query}” leads to {CommandTitle(entry.CommandId)}",
                    "Search association learned for this query.",
                    entry.LastUsedUtc, entry.FirstUsedUtc, today);

            foreach (var item in todayRows
                         .OrderBy(item => item.CategoryOrder)
                         .ThenByDescending(item => item.IsNew)
                         .ThenBy(item => item.Row.Title, StringComparer.Ordinal))
                InsightTodayLearningRows.Add(item.Row);

            _insightTodayNewCount = todayRows.Count(item => item.IsNew);
            _insightTodayUpdatedCount = todayRows.Count - _insightTodayNewCount;
        }

        var maximumHistoryCount = recentLearning.Count == 0 ? 0 : recentLearning.Max(day => day.TotalCount);
        _hasInsightLearningHistory = maximumHistoryCount > 0;
        foreach (var day in recentLearning)
        {
            var barHeight = day.TotalCount <= 0 || maximumHistoryCount <= 0
                ? 0d
                : 6d + 26d * day.TotalCount / maximumHistoryCount;
            var dayLabel = day.Date.ToString("ddd", CultureInfo.InvariantCulture);
            var dateLabel = day.Date.ToString("MMM d", CultureInfo.InvariantCulture);
            var countLabel = day.TotalCount.ToString(CultureInfo.InvariantCulture);
            var tooltip = $"{day.Date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)}: {day.NewCount} new, {day.UpdatedCount} updated";
            InsightLearningHistoryRows.Add(new InsightLearningHistoryBar(dayLabel, dateLabel, countLabel, barHeight, tooltip));
        }

        var activitySnapshot = ActivityStore.GetSnapshot(now);
        _insightActivitySnapshot = activitySnapshot;
        BuildInsightStreakMilestones(activitySnapshot);
        BuildInsightStreakChart(activitySnapshot);

        RefreshInsightBackupState();
        OnPropertyChanged(nameof(HasQuickActionLearningData));
        OnPropertyChanged(nameof(HasPaletteLearningData));
        OnPropertyChanged(nameof(HasQuickAccessHintData));

        KodoDiagnostics.LogDebug($"Insight dashboard refreshed: analysisDays={UserInsight.AnalysisCompletedDays} analysisComplete={UserInsight.IsAnalysisComplete} quickActions={InsightQuickActionRows.Count} palette={InsightCommandPaletteRows.Count} queries={InsightQueryRows.Count} todayLearning={InsightTodayLearningRows.Count}");

        RaiseMany(
            nameof(HasInsightQuickActionRows),
            nameof(HasInsightCommandPaletteRows),
            nameof(HasInsightQueryRows),
            nameof(HasInsightTodayLearningRows),
            nameof(HasInsightLearningHistory),
            nameof(HasInsightActivityData),
            nameof(HasInsightLearningData),
            nameof(HasInsightQueryAssociations),
            nameof(InsightQuickActionSummary),
            nameof(InsightCommandPaletteSummary),
            nameof(InsightQuerySummary),
            nameof(InsightQuickActionStatusText),
            nameof(InsightCommandPaletteStatusText),
            nameof(InsightQueryStatusText),
            nameof(InsightLearningSummary),
            nameof(InsightKaleStatusText),
            nameof(InsightKaleStatusDetail),
            nameof(InsightStorageSummary),
            nameof(InsightTotalLearnedPreferencesCount),
            nameof(InsightTotalLearnedPreferencesText),
            nameof(InsightQuickActionCountText),
            nameof(InsightPaletteCountText),
            nameof(InsightQueryCountText),
            nameof(InsightTodayLearningStatusText),
            nameof(InsightCurrentStreakText),
            nameof(HasInsightCurrentStreak),
            nameof(InsightLongestStreakText),
            nameof(InsightActiveDaysText),
            nameof(InsightTodayActivityText),
            nameof(InsightStreakRangeText),
            nameof(InsightStreakStatusText),
            nameof(InsightStreakMilestoneProgressText),
            nameof(InsightAnalysisProgress),
            nameof(InsightAnalysisProgressPercentText),
            nameof(InsightAnalysisProgressText),
            nameof(InsightAnalysisStatusText),
            nameof(InsightAnalysisCompactStatus),
            nameof(InsightAnalysisDetailText),
            nameof(InsightHintsStatusText),
            nameof(InsightHintsStatusDetail),
            nameof(InsightAnalysisEnabledStatusText),
            nameof(InsightAnalysisEnabledStatusDetail),
            nameof(InsightLearningStatusText),
            nameof(InsightLearningStatusDetail),
            nameof(InsightPreferencesStatusText),
            nameof(InsightPreferencesAvailabilityText),
            nameof(InsightBackupStatusText));
    }

    private static void AddInsightTodayLearningRow(
        List<(InsightTodayLearningRow Row, int CategoryOrder, bool IsNew)> rows,
        string categoryLabel,
        int categoryOrder,
        string title,
        string detail,
        DateTime lastUsedUtc,
        DateTime? firstUsedUtc,
        DateOnly today)
    {
        if (DateOnly.FromDateTime(lastUsedUtc.ToLocalTime()) != today) return;
        var isNew = firstUsedUtc is { } firstUsed && DateOnly.FromDateTime(firstUsed.ToLocalTime()) == today;
        rows.Add((new InsightTodayLearningRow(categoryLabel, title, detail, isNew ? "New" : "Updated"), categoryOrder, isNew));
    }

    internal static string FormatInsightTodayLearningSummary(int newCount, int updatedCount)
    {
        newCount = Math.Max(0, newCount);
        updatedCount = Math.Max(0, updatedCount);
        if (newCount == 0 && updatedCount == 0)
            return RegionalSpelling.Apply("Insight hasn't learned anything new today. Your existing preferences are still helping personalize Kodo.");

        var parts = new List<string>(2);
        if (newCount > 0) parts.Add(newCount == 1 ? "1 new preference established" : $"{newCount} new preferences established");
        if (updatedCount > 0) parts.Add(updatedCount == 1 ? "1 existing preference updated" : $"{updatedCount} existing preferences updated");
        return string.Join(" and ", parts) + " today.";
    }

    internal static string FormatInsightLearningCounts(int newCount, int updatedCount)
    {
        newCount = Math.Max(0, newCount);
        updatedCount = Math.Max(0, updatedCount);
        if (newCount == 0 && updatedCount == 0) return "No learning changes recorded today.";

        var parts = new List<string>(2);
        if (newCount > 0) parts.Add(newCount == 1 ? "1 new preference" : $"{newCount} new preferences");
        if (updatedCount > 0) parts.Add(updatedCount == 1 ? "1 existing preference" : $"{updatedCount} existing preferences");
        return string.Join(" and ", parts) + " recorded today.";
    }

    internal static string FormatInsightStreakDays(int days) =>
        days == 1 ? "1 day" : $"{Math.Max(0, days)} days";

    internal static int CalculateInsightLearnedTotal(int quickActions, int palette, int queries) =>
        Math.Max(0, quickActions) + Math.Max(0, palette) + Math.Max(0, queries);

    private void BuildInsightStreakMilestones(InsightActivitySnapshot snapshot)
    {
        InsightStreakMilestones.Clear();
        foreach (var milestone in InsightActivityStore.MilestoneDays)
            InsightStreakMilestones.Add(new InsightStreakMilestoneRow(
                FormatInsightStreakDays(milestone),
                snapshot.LongestStreak >= milestone));

        var next = InsightActivityStore.MilestoneDays.FirstOrDefault(milestone => snapshot.CurrentStreak < milestone);
        if (next == 0)
        {
            _insightStreakMilestoneProgressText = "All streak milestones reached.";
            return;
        }

        var remaining = Math.Max(1, next - snapshot.CurrentStreak);
        _insightStreakMilestoneProgressText =
            $"Next milestone: {FormatInsightStreakDays(next)} ({remaining} {(remaining == 1 ? "day" : "days")} to go)";
    }

    private void BuildInsightStreakChart(InsightActivitySnapshot snapshot)
    {
        if (FindSettingsControl<StackPanel>("InsightStreakChartHost") is not { } host) return;
        host.Children.Clear();
        var cells = snapshot.Cells;
        if (cells.Count == 0) return;

        var weeks = cells.Count / 7;
        var chart = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            RowDefinitions = new RowDefinitions(),
            ColumnDefinitions = new ColumnDefinitions(),
        };
        chart.RowDefinitions.Add(new RowDefinition(new GridLength(16)));
        for (var row = 0; row < 7; row++) chart.RowDefinitions.Add(new RowDefinition(new GridLength(14)));
        chart.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(30)));
        for (var week = 0; week < weeks; week++) chart.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(14)));
        chart.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(14)));

        for (var dayOfWeek = 0; dayOfWeek < 7; dayOfWeek++)
        {
            if (dayOfWeek is not (1 or 3 or 5)) continue;
            var label = new TextBlock
            {
                Text = StreakWeekdayLabel(dayOfWeek),
                FontSize = KodoDesignTokens.MicroFontSize,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.Bind(TextBlock.ForegroundProperty, new Binding(nameof(MutedTextBrush)) { Source = this });
            Grid.SetColumn(label, 0);
            Grid.SetRow(label, dayOfWeek + 1);
            chart.Children.Add(label);
        }

        var monthLabels = new List<(int Week, DateOnly Date)>();
        var lastMonth = -1;
        for (var week = 0; week < weeks; week++)
        {
            DateOnly? monthDate = null;
            for (var dayOfWeek = 0; dayOfWeek < 7; dayOfWeek++)
            {
                var cell = cells[week * 7 + dayOfWeek];
                if (cell.Date.Day == 1)
                {
                    monthDate = cell.Date;
                    break;
                }
            }
            if (week == 0 && monthDate is null) monthDate = cells[0].Date;
            if (monthDate is not { } date || date.Month == lastMonth) continue;
            lastMonth = date.Month;
            while (monthLabels.Count > 0 && week - monthLabels[^1].Week < 2)
                monthLabels.RemoveAt(monthLabels.Count - 1);
            monthLabels.Add((week, date));
        }

        for (var index = 0; index < monthLabels.Count; index++)
        {
            var (week, date) = monthLabels[index];
            var nextWeek = index + 1 < monthLabels.Count ? monthLabels[index + 1].Week : weeks + 1;
            var monthLabel = new TextBlock
            {
                Text = date.ToString("MMM", CultureInfo.InvariantCulture),
                FontSize = KodoDesignTokens.MicroFontSize,
                TextTrimming = TextTrimming.None,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            monthLabel.Bind(TextBlock.ForegroundProperty, new Binding(nameof(MutedTextBrush)) { Source = this });
            Grid.SetColumn(monthLabel, week + 1);
            Grid.SetColumnSpan(monthLabel, Math.Max(1, nextWeek - week));
            Grid.SetRow(monthLabel, 0);
            chart.Children.Add(monthLabel);
        }

        for (var index = 0; index < cells.Count; index++)
        {
            var cellInfo = cells[index];
            var week = index / 7;
            var dayOfWeek = index % 7;
            var border = new Border
            {
                Width = 11,
                Height = 11,
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 3, 2),
            };

            if (cellInfo.IsFuture)
            {
                border.Background = Brushes.Transparent;
                border.Opacity = 0;
                border.IsHitTestVisible = false;
                Avalonia.Automation.AutomationProperties.SetName(border, "Future date");
            }
            else
            {
                border.BorderThickness = new Thickness(1);
                if (cellInfo.IsActive)
                {
                    border.Bind(Border.BackgroundProperty, new Binding(nameof(AccentBrush)) { Source = this });
                    border.Bind(Border.BorderBrushProperty, new Binding(nameof(AccentBrush)) { Source = this });
                }
                else if (cellInfo.IsGrace)
                {
                    border.Background = StreakSaveTileBrush;
                    border.BorderBrush = StreakSaveTileBorderBrush;
                }
                else
                {
                    border.Bind(Border.BackgroundProperty, new Binding(nameof(ButtonBrush)) { Source = this });
                    border.Bind(Border.BorderBrushProperty, new Binding(nameof(SurfaceBorderBrush)) { Source = this });
                }

                var detail = $"{cellInfo.Date.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)}: {(cellInfo.IsActive ? "active day" : cellInfo.IsGrace ? "streak save (grace day)" : "no recorded activity")}";
                ToolTip.SetTip(border, detail);
                Avalonia.Automation.AutomationProperties.SetName(border, detail);
            }

            Grid.SetColumn(border, week + 1);
            Grid.SetRow(border, dayOfWeek + 1);
            chart.Children.Add(border);
        }

        host.Children.Add(chart);
    }

    private static string StreakWeekdayLabel(int dayOfWeek) => dayOfWeek switch
    {
        1 => "Mon",
        3 => "Wed",
        5 => "Fri",
        _ => string.Empty,
    };

    internal static bool CanRecordInsightActivity(
        bool safeModeActive,
        bool allowPersonalization,
        bool insightEnabled,
        bool learningEnabled) =>
        !safeModeActive && allowPersonalization && insightEnabled && learningEnabled;

    private void RecordInsightActivity()
    {
        if (!CanRecordInsightActivity(
                SafeModeSession.IsActive,
                SafeModeSession.Policy.AllowPersonalization,
                IsInsightEnabled,
                IsInsightLearningEnabled))
            return;
        var now = DateTime.UtcNow;
        var localDay = DateOnly.FromDateTime(now.ToLocalTime()).DayNumber;
        if (_lastInsightActivityLocalDay == localDay) return;

        try
        {
            var store = ActivityStore;
            if (!store.RecordActivity(now))
            {
                _lastInsightActivityLocalDay = localDay;
                return;
            }
            _lastInsightActivityLocalDay = localDay;
            store.Save();
            RefreshWelcomeMessageAfterStreakChange();
            if (IsInsightPageVisible) RefreshInsightDashboard();
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("MainWindow.RecordInsightActivity", ex, "Insight activity could not be recorded");
        }
    }

    private async void ResetInsightActivityButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmationDialogAsync(
                "Reset activity history?",
                "All recorded active days for Streaks will be removed. Insight learning preferences and backups are not changed. This cannot be undone.",
                "Reset", "Cancel", isDestructive: true))
            return;

        try
        {
            var store = ActivityStore;
            store.Reset();
            store.Save();
            _lastInsightActivityLocalDay = -1;
            RefreshWelcomeMessageAfterStreakChange();
            RefreshInsightDashboard();
            ReportInsightOperation("Activity history reset. Insight learning data is unchanged.");
        }
        catch (Exception ex)
        {
            RefreshInsightDashboard();
            ReportInsightOperation($"Could not reset activity history: {ex.Message}");
            KodoDiagnostics.LogWarning("MainWindow.ResetInsightActivityButton", ex, "Insight activity reset failed");
        }
    }

    private void RefreshWelcomeMessageAfterStreakChange()
    {
        var milestone = ResolveWelcomeStreakMilestone();
        if (milestone == _welcomeMilestoneDays) return;
        _welcomeMilestoneDays = milestone;
        _welcomeMessagesCache = null;
        _selectedWelcomeMessage = null;
        RaiseWelcomeMessageChanged();
    }

    private static string StrengthLabel(double strength) => $"{Math.Round(Math.Clamp(strength, 0, 1) * 100)}% influence";

    private string CommandTitle(string commandId)
    {
        _insightCommandTitles ??= BuildCommandPaletteCommands()
            .Where(command => command.Id.Length > 0)
            .GroupBy(command => command.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Title, StringComparer.Ordinal);

        return _insightCommandTitles.TryGetValue(commandId, out var title) ? title : HumanizeIdentifier(commandId);
    }

    private static string ContextLabel(string contextKey)
    {
        if (!QuickActionContext.TryParse(contextKey, out var info)) return "Any context";
        var labels = new List<string> { HumanizeIdentifier(info.Category) };
        if (!string.Equals(info.Extension, QuickActionContext.AnyExtension, StringComparison.Ordinal))
            labels.Add(info.Extension);
        if (!string.IsNullOrWhiteSpace(info.Focus) && !string.Equals(info.Focus, "app", StringComparison.Ordinal))
            labels.Add(HumanizeIdentifier(info.Focus));
        if (info.FolderOpen == true) labels.Add("folder open");
        if (info.TerminalSupported == true) labels.Add("terminal");
        return string.Join(" · ", labels);
    }

    private static string HumanizeIdentifier(string identifier)
    {
        var builder = new StringBuilder(identifier.Length + 4);
        foreach (var character in identifier.Replace("cmd.", string.Empty, StringComparison.Ordinal))
        {
            if (character is '.' or '-' or '_')
            {
                if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
                continue;
            }

            if (char.IsUpper(character) && builder.Length > 0 && builder[^1] != ' ' && char.IsLower(builder[^1]))
                builder.Append(' ');

            builder.Append(character);
        }

        var label = builder.ToString().Trim();
        return label.Length == 0 ? identifier : char.ToUpperInvariant(label[0]) + label[1..];
    }

    private void AfterInsightLearningChanged(string message)
    {
        _insightSaveTimer.Stop();
        RefreshQuickActions();
        RefreshOpenCommandPaletteRanking();
        RefreshInsightDashboard();
        RefreshQuickAccessHintsAfterSettingsChange();
        ReportInsightOperation(message);
        _ = SaveInsightAsync();
    }

    private void RemoveInsightQuickActionPreference_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InsightQuickActionPreference preference }) return;
        if (!UserInsight.RemoveQuickActionPreference(preference))
        {
            RefreshInsightDashboard();
            ReportInsightOperation("That Quick Actions preference is no longer present.");
            return;
        }
        AfterInsightLearningChanged("Quick Actions preference removed.");
    }

    private void RemoveInsightCommandPalettePreference_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InsightPaletteCommandPreference preference }) return;
        if (!UserInsight.RemovePaletteCommandPreference(preference))
        {
            RefreshInsightDashboard();
            ReportInsightOperation("That Command Palette preference is no longer present.");
            return;
        }
        AfterInsightLearningChanged("Command Palette preference removed.");
    }

    private void RemoveInsightQueryAssociation_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InsightQueryAssociation association }) return;
        if (!UserInsight.RemoveQueryAssociation(association))
        {
            RefreshInsightDashboard();
            ReportInsightOperation("That search association is no longer present.");
            return;
        }
        AfterInsightLearningChanged("Search association removed.");
    }

    private async void ResetPersonalizedSearchLearningButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmationDialogAsync(
                RegionalSpelling.Apply("Reset Personalized Search learning"),
                "Learned search terms and the commands they lead to will be removed. Command Palette command preferences are kept.",
                "Reset", "Cancel", isDestructive: true))
            return;

        UserInsight.ResetQueryAssociationLearning();
        RestartInsightAnalysisAfterClear();
        AfterInsightLearningChanged(RegionalSpelling.Apply("Personalized Search learning reset."));
    }

    private async void ResetAllInsightLearningButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmationDialogAsync(
                "Reset all Insight learning",
                RegionalSpelling.Apply("Quick Actions, Command Palette, completion and hint KALE training, preferences and Personalized Search associations will all be removed. Streaks activity history is kept separately. This cannot be undone."),
                "Reset", "Cancel", isDestructive: true))
            return;

        UserInsight.ResetAllLearning();
        RestartInsightAnalysisAfterClear();
        AfterInsightLearningChanged("All Insight learning reset.");
    }

    private void BackupInsightDataButton_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            UserInsight.CreateBackup();
            RefreshInsightDashboard();
            ReportInsightOperation($"Insight data backed up to {Path.GetFileName(UserInsight.BackupFilePath)}.");
        }
        catch (Exception ex)
        {
            ReportInsightOperation($"Could not back up Insight data: {ex.Message}");
            KodoDiagnostics.LogWarning("MainWindow.BackupInsightDataButton", ex, "Insight data backup failed");
        }
    }

    private async void RestoreInsightBackupButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var confirmed = await ShowConfirmationDialogAsync(
            "Restore Insight backup?",
            "This overwrites your current Insight learning data with the last backup (quick-actions-learning.json.bak) and relaunches Kodo. Streaks activity history is separate and is not changed. Your current Insight data is not backed up first. This can't be undone.",
            confirmLabel: "Restore",
            isDestructive: true);

        if (!confirmed) return;

        _insightSaveTimer.Stop();
        try
        {
            UserInsight.RestoreBackup();
        }
        catch (Exception ex)
        {
            ReportInsightOperation($"Could not restore Insight backup: {ex.Message}");
            KodoDiagnostics.LogWarning("MainWindow.RestoreInsightBackupButton", ex, "Insight data backup restore failed");
            return;
        }

        _isConfirmedClose = true;
        _suppressSettingsSave = true;
        _settingsSaveDebounceTimer.Stop();

        var exeFileName = OperatingSystem.IsWindows() ? "Kodo.exe" : "Kodo";
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            exePath = Path.Combine(AppContext.BaseDirectory, exeFileName);
        if (File.Exists(exePath))
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--relaunch",
                    UseShellExecute = true,
                });
                Environment.Exit(0);
            }
            catch { }
        }

        _isConfirmedClose = false;
        _suppressSettingsSave = false;
        ReportInsightOperation("Insight backup restored. Relaunch Kodo manually to load it.");
    }

    private async void ClearInsightBackupButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var confirmed = await ShowConfirmationDialogAsync(
            "Clear Insight backup?",
            "This permanently deletes quick-actions-learning.json.bak. You will no longer be able to restore Insight data from this backup.",
            confirmLabel: "Clear Backup",
            isDestructive: true);

        if (!confirmed) return;

        try
        {
            UserInsight.DeleteBackup();
            RefreshInsightDashboard();
            ReportInsightOperation("Insight backup cleared.");
        }
        catch (Exception ex)
        {
            ReportInsightOperation($"Could not clear Insight backup: {ex.Message}");
            KodoDiagnostics.LogWarning("MainWindow.ClearInsightBackupButton", ex, "Insight data backup deletion failed");
        }
    }

    private void RestartInsightAnalysisAfterClear()
    {
        if (!UserInsight.IsLearningEnabled) return;
        UserInsight.RestartAnalysisPeriod();
    }

    private void InsightSectionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section }) return;
        ActivateInsightSection(section);
    }

    private void ActivateInsightSection(string section)
    {
        var targetSection = InsightSections.FirstOrDefault(entry =>
            string.Equals(entry.Key, section, StringComparison.OrdinalIgnoreCase));
        if (targetSection.Key is null) return;
        SetActiveInsightNavigation(targetSection.Key);
        if (FindSettingsControl<Control>(targetSection.ControlName) is not { } target ||
            FindSettingsControl<ScrollViewer>("InsightScrollViewer") is not { } scrollViewer)
            return;

        var requestId = ++_insightNavigationRequestId;
        Dispatcher.UIThread.Post(() =>
        {
            if (requestId != _insightNavigationRequestId || !target.IsVisible) return;
            var position = target.TranslatePoint(new Point(0, 0), scrollViewer);
            if (position is not { } point) return;
            var targetOffset = Math.Max(0, scrollViewer.Offset.Y + point.Y - 12);
            _insightNavigationTargetOffset = targetOffset;
            scrollViewer.Offset = new Vector(scrollViewer.Offset.X, targetOffset);
        }, DispatcherPriority.Loaded);
    }

    private void InsightScrollViewer_OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer || Math.Abs(e.OffsetDelta.Y) < 0.1) return;

        var activeSection = InsightSections
            .Select(section => (section.Key, Target: FindSettingsControl<Control>(section.ControlName)))
            .Where(section => section.Target is { IsVisible: true })
            .Select(section => (section.Key, Position: section.Target!.TranslatePoint(new Point(0, 0), scrollViewer)?.Y ?? double.MaxValue))
            .Where(section => section.Position <= 160)
            .LastOrDefault();
        var scrollableHeight = scrollViewer.Extent.Height - scrollViewer.Viewport.Height;
        if (scrollableHeight > 0 && scrollViewer.Offset.Y >= scrollableHeight - 4)
        {
            var lastVisible = InsightSections.LastOrDefault(section =>
                FindSettingsControl<Control>(section.ControlName) is { IsVisible: true });
            if (!string.IsNullOrEmpty(lastVisible.Key)) activeSection = (lastVisible.Key, 0.0);
        }
        if (activeSection.Key is not null) SetActiveInsightNavigation(activeSection.Key);

        if (_insightNavigationTargetOffset is { } targetOffset &&
            Math.Abs(scrollViewer.Offset.Y - targetOffset) < 1)
        {
            _insightNavigationTargetOffset = null;
            return;
        }

        _insightNavigationTargetOffset = null;
        if (FindSettingsControl<StackPanel>("InsightSectionNavPanel") is { } navPanel &&
            TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button focusedButton &&
            navPanel.Children.OfType<Button>().Contains(focusedButton))
        {
            _insightPageRoot?.Focus();
        }
    }

    private void SetActiveInsightNavigation(string section)
    {
        if (FindSettingsControl<StackPanel>("InsightSectionNavPanel") is not { } navPanel) return;
        foreach (var button in navPanel.Children.OfType<Button>())
        {
            if (string.Equals(button.Tag as string, section, StringComparison.OrdinalIgnoreCase))
            {
                if (!button.Classes.Contains("active")) button.Classes.Add("active");
            }
            else
            {
                button.Classes.Remove("active");
            }
        }
    }
}

public sealed class StreakFlame : Control
{
    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<StreakFlame, IBrush?>(nameof(AccentBrush));

    public static readonly StyledProperty<IBrush?> MutedBrushProperty =
        AvaloniaProperty.Register<StreakFlame, IBrush?>(nameof(MutedBrush));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<StreakFlame, bool>(nameof(IsActive), true);

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _phase;
    private bool _attached;

    public StreakFlame()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) =>
        {
            if (AnimationKit.ReduceMotion)
            {
                _timer.Stop();
                InvalidateVisual();
                return;
            }
            _phase += 0.11;
            if (_phase > Math.PI * 2) _phase -= Math.PI * 2;
            InvalidateVisual();
        };
        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            UpdateAnimation();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            _timer.Stop();
        };
    }

    public IBrush? AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public IBrush? MutedBrush
    {
        get => GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AccentBrushProperty
            || change.Property == MutedBrushProperty
            || change.Property == IsActiveProperty)
        {
            InvalidateVisual();
            return;
        }
        if (change.Property != IsVisibleProperty) return;
        UpdateAnimation();
        InvalidateVisual();
    }

    private void UpdateAnimation()
    {
        if (_attached && IsVisible && !AnimationKit.ReduceMotion)
        {
            if (!_timer.IsEnabled) _timer.Start();
            return;
        }
        _timer.Stop();
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0) return;
        var accent = (AccentBrush as ISolidColorBrush)?.Color ?? KodoDesignTokens.AccentColor;
        var color = IsActive
            ? accent
            : (MutedBrush as ISolidColorBrush)?.Color ?? Color.Parse("#8C8C8C");
        var phase = AnimationKit.ReduceMotion ? 0.4 : _phase;
        var bounds = new Rect(0, 0, width, height);
        context.DrawGeometry(new SolidColorBrush(color), null, BuildFlameGeometry(bounds, 1, phase, 1));
        context.DrawGeometry(new SolidColorBrush(Mix(color, Colors.White, 0.45)), null, BuildFlameGeometry(bounds, 0.68, phase + 1.1, 1.4));
        context.DrawGeometry(new SolidColorBrush(Mix(color, Colors.White, 0.82)), null, BuildFlameGeometry(bounds, 0.4, phase + 2.3, 1.8));
    }

    private static StreamGeometry BuildFlameGeometry(Rect bounds, double scale, double phase, double sway)
    {
        var wobble = Math.Sin(phase) * sway;
        var tipX = 0.5 + 0.06 * wobble;
        var tipY = 0.04 + 0.018 * Math.Sin(phase * 1.7 + 0.5);
        var rightSide = 0.84 + 0.02 * Math.Sin(phase + 1.2);
        var leftSide = 0.16 + 0.02 * Math.Sin(phase + 2.1);
        var shoulderX = 0.37 + 0.025 * Math.Sin(phase * 1.3);
        var shoulderY = 0.25 + 0.03 * Math.Sin(phase * 1.1 + 0.8);

        Point Map(double x, double y) => new(
            bounds.X + (0.5 + (x - 0.5) * scale) * bounds.Width,
            bounds.Y + (0.88 + (y - 0.88) * scale) * bounds.Height);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var start = Map(tipX, tipY);
            ctx.BeginFigure(start, true);
            ctx.CubicBezierTo(
                Map(0.56 + 0.04 * wobble, 0.18),
                Map(0.83 + 0.015 * wobble, 0.35),
                Map(rightSide, 0.63));
            ctx.CubicBezierTo(Map(0.84, 0.83), Map(0.69, 0.97), Map(0.5, 0.97));
            ctx.CubicBezierTo(Map(0.31, 0.97), Map(0.16, 0.83), Map(leftSide, 0.63));
            ctx.CubicBezierTo(Map(0.16, 0.46), Map(0.30, 0.39), Map(shoulderX, shoulderY));
            ctx.CubicBezierTo(Map(0.40, 0.33), Map(0.46, 0.32), start);
            ctx.EndFigure(true);
        }
        return geometry;
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(from.A + (to.A - from.A) * amount),
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));
    }
}
