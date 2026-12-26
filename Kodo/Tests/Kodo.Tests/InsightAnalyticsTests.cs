// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.Models;
using System;
using System.Collections.Generic;
using Xunit;

namespace Kodo.Tests;

public sealed class InsightLearningAnalyticsTests
{
    private static readonly DateTime Day1 = new(2026, 4, 8, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Day2 = Day1.AddDays(1);

    private static InsightLearningStore CreateStore(TempDirectory temp) =>
        new(temp.Combine("quick-actions-learning.json"));

    [Fact]
    public void TodayLearning_DistinguishesNewAndUpdatedPreferences()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionSelection("QuickFix", "editor", Day1, learningEnabled: true);
        var created = Assert.Single(store.GetQuickActionPreferences(Day1));
        Assert.Equal(Day1, created.FirstUsedUtc);
        Assert.Equal(Day1, created.LastUsedUtc);

        store.RecordQuickActionSelection("QuickFix", "editor", Day1.AddHours(1), learningEnabled: true);
        var sameDay = Assert.Single(store.GetQuickActionPreferences(Day1.AddHours(1)));
        Assert.Equal(Day1, sameDay.FirstUsedUtc);
        var sameDayActivity = Assert.Single(store.GetRecentLearningActivity(Day1.AddHours(1), 1));
        Assert.Equal(1, sameDayActivity.QuickActionsNew);
        Assert.Equal(0, sameDayActivity.QuickActionsUpdated);

        store.RecordQuickActionSelection("QuickFix", "editor", Day2, learningEnabled: true);
        var updated = Assert.Single(store.GetQuickActionPreferences(Day2));
        Assert.Equal(Day1, updated.FirstUsedUtc);
        Assert.Equal(Day2, updated.LastUsedUtc);
        var nextDayActivity = Assert.Single(store.GetRecentLearningActivity(Day2, 1));
        Assert.Equal(0, nextDayActivity.QuickActionsNew);
        Assert.Equal(1, nextDayActivity.QuickActionsUpdated);
    }

    [Fact]
    public void TodayLearning_CountsEachCategoryOnceAndTotalsMatchSnapshot()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        var insight = new InsightUserIntelligence(store);

        store.RecordQuickActionSelection("QuickFix", "editor", Day1, learningEnabled: true);
        store.RecordPaletteSelection("cmd.save", Day1, learningEnabled: true);
        store.RecordQueryAssociation("git comm", "cmd.commit", Day1, learningEnabled: true);
        store.RecordQuickActionSelection("QuickFix", "editor", Day1.AddMinutes(5), learningEnabled: true);

        var snapshot = insight.GetSnapshot(Day1.AddMinutes(5));
        Assert.Equal(3, snapshot.TotalCount);
        Assert.Equal(3, MainWindow.CalculateInsightLearnedTotal(
            snapshot.QuickActions.Count,
            snapshot.CommandPalette.Count,
            snapshot.QueryAssociations.Count));

        var activity = Assert.Single(insight.GetRecentLearningActivity(Day1.AddMinutes(5), 1));
        Assert.Equal(1, activity.QuickActionsNew);
        Assert.Equal(1, activity.PaletteNew);
        Assert.Equal(1, activity.SearchNew);
        Assert.Equal(3, activity.NewCount);
        Assert.Equal(0, activity.UpdatedCount);
        Assert.Equal(3, activity.TotalCount);
    }

    [Fact]
    public void ExistingPreferencesWithoutFirstUsed_AreNotGivenInventedCreationDates()
    {
        using var temp = new TempDirectory();
        var path = temp.Write("quick-actions-learning.json",
            $"{{\"Version\":6,\"Preferences\":{{\"editor\\u001fQuickFix\":{{\"Weight\":1.0,\"LastUsedUtcTicks\":{Day1.Ticks}}}}}}}");
        var store = InsightLearningStore.Load(path);

        Assert.False(store.LoadFailed);
        var preference = Assert.Single(store.GetQuickActionPreferences(Day1));
        Assert.Null(preference.FirstUsedUtc);
        Assert.Equal(0, Assert.Single(store.GetRecentLearningActivity(Day1, 1)).TotalCount);

        store.RecordQuickActionSelection("QuickFix", "editor", Day2, learningEnabled: true);
        var updated = Assert.Single(store.GetQuickActionPreferences(Day2));
        Assert.Null(updated.FirstUsedUtc);
        var activity = Assert.Single(store.GetRecentLearningActivity(Day2, 1));
        Assert.Equal(0, activity.QuickActionsNew);
        Assert.Equal(1, activity.QuickActionsUpdated);
    }

    [Fact]
    public void LearningHistoryAndFirstUsed_SurviveSaveAndLoad()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Day1, learningEnabled: true);
        store.RecordPaletteSelection("cmd.save", Day1, learningEnabled: true);
        store.RecordQuickActionSelection("QuickFix", "editor", Day2, learningEnabled: true);
        store.Save();

        var loaded = InsightLearningStore.Load(store.FilePath);

        Assert.False(loaded.LoadFailed);
        var preference = Assert.Single(loaded.GetQuickActionPreferences(Day2));
        Assert.Equal(Day1, preference.FirstUsedUtc);
        Assert.Equal(Day2, preference.LastUsedUtc);
        var recent = loaded.GetRecentLearningActivity(Day2, 2);
        Assert.Equal(2, recent.Count);
        Assert.Equal(2, recent[0].NewCount);
        Assert.Equal(0, recent[0].UpdatedCount);
        Assert.Equal(0, recent[1].NewCount);
        Assert.Equal(1, recent[1].UpdatedCount);
    }

    [Fact]
    public void LearningHistory_IsNotRecordedWhenLearningDisabled()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionSelection("QuickFix", "editor", Day1, learningEnabled: false);
        store.RecordPaletteSelection("cmd.save", Day1, learningEnabled: false);
        store.RecordQueryAssociation("git comm", "cmd.commit", Day1, learningEnabled: false);

        Assert.Equal(0, Assert.Single(store.GetRecentLearningActivity(Day1, 1)).TotalCount);
    }

    [Fact]
    public void WrapperLearningDisabled_PreventsNewLearningHistory()
    {
        using var temp = new TempDirectory();
        var insight = InsightUserIntelligence.Load(temp.Combine("quick-actions-learning.json"));
        insight.IsLearningEnabled = false;
        var action = new QuickActionItem { Id = "QuickFix", Title = "QuickFix", ContextKey = "editor", BaseRelevance = 5 };

        insight.RecordQuickActionSelection(action, Day1);
        insight.RecordPaletteCommandSelection("cmd.save", Day1);
        insight.RecordPaletteQuerySelection("git comm", "cmd.commit", Day1);

        Assert.False(insight.RecordQuickActionPassive(action, Day1));
        Assert.Equal(0, Assert.Single(insight.GetRecentLearningActivity(Day1, 1)).TotalCount);
    }

    [Fact]
    public void CategoryResets_ClearOnlyTheirLearningHistory()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Day1, learningEnabled: true);
        store.RecordPaletteSelection("cmd.save", Day1, learningEnabled: true);
        store.RecordQueryAssociation("git comm", "cmd.commit", Day1, learningEnabled: true);
        store.RecordQuickActionSelection("QuickFix", "editor", Day2, learningEnabled: true);

        store.ResetQuickActions();
        var afterQuickActionReset = store.GetRecentLearningActivity(Day2, 2);
        Assert.Equal(0, afterQuickActionReset[0].QuickActionsNew);
        Assert.Equal(0, afterQuickActionReset[1].QuickActionsUpdated);
        Assert.Equal(1, afterQuickActionReset[0].PaletteNew);
        Assert.Equal(1, afterQuickActionReset[0].SearchNew);

        store.ResetQueryAssociations();
        var afterSearchReset = store.GetRecentLearningActivity(Day2, 2);
        Assert.Equal(0, afterSearchReset[0].SearchNew);
        Assert.Equal(1, afterSearchReset[0].PaletteNew);

        store.ResetPalette();
        Assert.All(store.GetRecentLearningActivity(Day2, 7), day => Assert.Equal(0, day.TotalCount));
    }

    [Fact]
    public void ResetAllLearning_ClearsAllLearningHistory()
    {
        using var temp = new TempDirectory();
        var insight = InsightUserIntelligence.Load(temp.Combine("quick-actions-learning.json"));
        var action = new QuickActionItem { Id = "QuickFix", Title = "QuickFix", ContextKey = "editor", BaseRelevance = 5 };
        insight.RecordQuickActionSelection(action, Day1);
        insight.RecordPaletteCommandSelection("cmd.save", Day1);
        insight.RecordPaletteQuerySelection("git comm", "cmd.commit", Day1);
        Assert.True(insight.GetRecentLearningActivity(Day1, 1)[0].TotalCount > 0);

        insight.ResetAllLearning();

        Assert.All(insight.GetRecentLearningActivity(Day1, 7), day => Assert.Equal(0, day.TotalCount));
    }

    [Fact]
    public void BackupAndRestore_IncludeLearningHistory()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Day1, learningEnabled: true);
        store.CreateBackup();
        store.ResetQuickActions();
        Assert.Equal(0, Assert.Single(store.GetRecentLearningActivity(Day1, 1)).TotalCount);

        store.RestoreBackup();
        var reloaded = InsightLearningStore.Load(store.FilePath);

        Assert.Equal(1, Assert.Single(reloaded.GetRecentLearningActivity(Day1, 1)).NewCount);
        Assert.Equal(Day1, Assert.Single(reloaded.GetQuickActionPreferences(Day1)).FirstUsedUtc);
    }

    [Fact]
    public void MalformedAndOutOfRangeLearningDays_AreIgnored()
    {
        using var temp = new TempDirectory();
        var today = DateOnly.FromDateTime(Day1.ToLocalTime());
        var path = temp.Write("insight.json",
            $"{{\"Version\":7,\"LearningDays\":{{\"{today.DayNumber}\":{{\"QuickActionsNew\":-5,\"PaletteNew\":12,\"SearchUpdated\":1000000}},\"9999999\":{{\"QuickActionsNew\":3}},\"abc\":{{\"QuickActionsNew\":1}}}}}}");
        var store = InsightLearningStore.Load(path);

        Assert.False(store.LoadFailed);
        var activity = Assert.Single(store.GetRecentLearningActivity(Day1, 1));
        Assert.Equal(0, activity.QuickActionsNew);
        Assert.Equal(12, activity.PaletteNew);
        Assert.Equal(10_000, activity.SearchUpdated);
    }
}

public sealed class InsightActivityStoreTests
{
    private static DateTime LocalUtc(int year, int month, int day, int hour = 12, int minute = 0) =>
        new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Local).ToUniversalTime();

    private static DateOnly LocalDate(int year, int month, int day) => new(year, month, day);

    [Fact]
    public void EmptyStore_ReportsNoActivityAndValidGrid()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));
        var todayUtc = LocalUtc(2026, 4, 8);
        var snapshot = store.GetSnapshot(todayUtc);

        Assert.Equal(LocalDate(2026, 4, 8), snapshot.Today);
        Assert.False(snapshot.IsActiveToday);
        Assert.Equal(0, snapshot.CurrentStreak);
        Assert.Equal(0, snapshot.LongestStreak);
        Assert.Equal(0, snapshot.ActiveDaysInRange);
        Assert.Equal(InsightActivityStore.DisplayWeeks * 7, snapshot.Cells.Count);
        Assert.Equal(DayOfWeek.Sunday, snapshot.RangeStart.DayOfWeek);
        Assert.Equal(DayOfWeek.Saturday, snapshot.RangeEnd.DayOfWeek);
        Assert.True(snapshot.RangeStart <= snapshot.Today && snapshot.Today <= snapshot.RangeEnd);
        Assert.All(snapshot.Cells, cell =>
        {
            Assert.False(cell.IsActive);
            Assert.Equal(cell.Date > snapshot.Today, cell.IsFuture);
        });
    }

    [Fact]
    public void RecordActivity_RecordsAtMostOncePerLocalCalendarDay()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));

        Assert.True(store.RecordActivity(LocalUtc(2026, 4, 8, 9, 0)));
        Assert.False(store.RecordActivity(LocalUtc(2026, 4, 8, 21, 0)));
        Assert.True(store.RecordActivity(LocalUtc(2026, 4, 9, 0, 10)));
        Assert.False(store.RecordActivity(LocalUtc(2026, 4, 9, 23, 30)));

        var snapshot = store.GetSnapshot(LocalUtc(2026, 4, 9, 23, 45));
        Assert.Equal(2, snapshot.ActiveDaysInRange);
        Assert.Equal(2, snapshot.CurrentStreak);
        Assert.Equal(2, snapshot.LongestStreak);
    }

    [Fact]
    public void LocalMidnightBoundary_CreatesTwoSeparateActiveDays()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));

        Assert.True(store.RecordActivity(LocalUtc(2026, 4, 8, 23, 50)));
        Assert.True(store.RecordActivity(LocalUtc(2026, 4, 9, 0, 10)));

        var snapshot = store.GetSnapshot(LocalUtc(2026, 4, 9, 12, 0));
        var first = Assert.Single(snapshot.Cells, cell => cell.Date == LocalDate(2026, 4, 8));
        var second = Assert.Single(snapshot.Cells, cell => cell.Date == LocalDate(2026, 4, 9));
        Assert.True(first.IsActive);
        Assert.True(second.IsActive);
        Assert.Equal(2, snapshot.ActiveDaysInRange);
    }

    [Fact]
    public void CurrentStreak_CountsThroughYesterdayWhenTodayIsInactive()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));
        store.RecordActivity(LocalUtc(2026, 4, 6));
        store.RecordActivity(LocalUtc(2026, 4, 7));

        var beforeTodayActivity = store.GetSnapshot(LocalUtc(2026, 4, 8, 9, 0));
        Assert.False(beforeTodayActivity.IsActiveToday);
        Assert.Equal(2, beforeTodayActivity.CurrentStreak);
        Assert.Equal(2, beforeTodayActivity.LongestStreak);

        store.RecordActivity(LocalUtc(2026, 4, 8, 10, 0));
        var afterTodayActivity = store.GetSnapshot(LocalUtc(2026, 4, 8, 10, 5));
        Assert.True(afterTodayActivity.IsActiveToday);
        Assert.Equal(3, afterTodayActivity.CurrentStreak);
        Assert.Equal(3, afterTodayActivity.LongestStreak);
    }

    [Fact]
    public void CurrentStreak_ExpiresAfterAMissingDay()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));
        store.RecordActivity(LocalUtc(2026, 4, 5));
        store.RecordActivity(LocalUtc(2026, 4, 6));

        var snapshot = store.GetSnapshot(LocalUtc(2026, 4, 8));
        Assert.Equal(0, snapshot.CurrentStreak);
        Assert.Equal(2, snapshot.LongestStreak);
    }

    [Fact]
    public void LongestStreak_UsesActualRecordedHistoryAndMissingDaysBreakRuns()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));
        store.RecordActivity(LocalUtc(2026, 4, 1));
        store.RecordActivity(LocalUtc(2026, 4, 2));
        store.RecordActivity(LocalUtc(2026, 4, 3));
        store.RecordActivity(LocalUtc(2026, 4, 5));
        store.RecordActivity(LocalUtc(2026, 4, 6));

        var snapshot = store.GetSnapshot(LocalUtc(2026, 4, 8));
        Assert.Equal(0, snapshot.CurrentStreak);
        Assert.Equal(3, snapshot.LongestStreak);
        Assert.Equal(5, snapshot.ActiveDaysInRange);
    }

    [Fact]
    public void FutureDates_AreExcludedFromStatsAndCells()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));
        store.RecordActivity(LocalUtc(2026, 4, 8));
        store.RecordActivity(LocalUtc(2026, 4, 9));

        var snapshot = store.GetSnapshot(LocalUtc(2026, 4, 8));
        var futureCell = Assert.Single(snapshot.Cells, cell => cell.Date == LocalDate(2026, 4, 9));
        Assert.True(futureCell.IsFuture);
        Assert.False(futureCell.IsActive);
        Assert.Equal(1, snapshot.ActiveDaysInRange);
        Assert.Equal(1, snapshot.CurrentStreak);
        Assert.Equal(1, snapshot.LongestStreak);
    }

    [Fact]
    public void ActiveDaysInRange_ExcludesDaysOutsideDisplayedWeeks()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));
        store.RecordActivity(LocalUtc(2024, 1, 1));
        store.RecordActivity(LocalUtc(2026, 4, 8));

        var snapshot = store.GetSnapshot(LocalUtc(2026, 4, 8));
        Assert.Equal(1, snapshot.ActiveDaysInRange);
        Assert.Equal(1, snapshot.CurrentStreak);
        Assert.Equal(1, snapshot.LongestStreak);
    }

    [Fact]
    public void Persistence_RoundTripsAndResetClearsHistory()
    {
        using var temp = new TempDirectory();
        var store = new InsightActivityStore(temp.Combine("insight-activity.json"));
        store.RecordActivity(LocalUtc(2026, 4, 7));
        store.RecordActivity(LocalUtc(2026, 4, 8));
        store.Save();

        var loaded = InsightActivityStore.Load(store.FilePath);
        Assert.False(loaded.LoadFailed);
        Assert.True(loaded.HasActivity);
        var snapshot = loaded.GetSnapshot(LocalUtc(2026, 4, 8));
        Assert.Equal(2, snapshot.CurrentStreak);
        Assert.Equal(2, snapshot.ActiveDaysInRange);

        loaded.Reset();
        loaded.Save();
        var reloaded = InsightActivityStore.Load(store.FilePath);
        Assert.False(reloaded.HasActivity);
        Assert.Equal(0, reloaded.GetSnapshot(LocalUtc(2026, 4, 8)).ActiveDaysInRange);
    }

    [Fact]
    public void CorruptAndUnsupportedFiles_FallBackSensibly()
    {
        using var temp = new TempDirectory();
        var corruptPath = temp.Write("corrupt.json", "{ broken");
        var corrupt = InsightActivityStore.Load(corruptPath);
        Assert.True(corrupt.LoadFailed);
        Assert.False(corrupt.HasActivity);
        Assert.Equal(0, corrupt.GetSnapshot(LocalUtc(2026, 4, 8)).ActiveDaysInRange);

        var today = LocalDate(2026, 4, 8);
        var future = LocalDate(2026, 4, 9);
        var malformedPath = temp.Write("malformed.json",
            $"{{\"Version\":1,\"ActiveDays\":[-5,{today.DayNumber},{today.DayNumber},{future.DayNumber},{DateOnly.MaxValue.DayNumber}]}}");
        var loaded = InsightActivityStore.Load(malformedPath);
        Assert.False(loaded.LoadFailed);
        var snapshot = loaded.GetSnapshot(LocalUtc(2026, 4, 8));
        Assert.Equal(1, snapshot.ActiveDaysInRange);
        Assert.Equal(1, snapshot.CurrentStreak);
        Assert.Equal(1, snapshot.LongestStreak);
        Assert.False(Assert.Single(snapshot.Cells, cell => cell.Date == future).IsActive);

        var unsupportedPath = temp.Write("unsupported.json",
            $"{{\"Version\":99,\"ActiveDays\":[{today.DayNumber}]}}");
        var unsupported = InsightActivityStore.Load(unsupportedPath);
        Assert.False(unsupported.LoadFailed);
        Assert.False(unsupported.HasActivity);
    }

    [Fact]
    public void StreakHelpers_HandleTodayYesterdayGapsAndUnsortedInput()
    {
        var days = new HashSet<int> { 10, 11, 12, 15, 16 };
        Assert.Equal(3, InsightActivityStore.CalculateLongestStreak(new[] { 16, 10, 15, 12, 11 }));
        Assert.Equal(2, InsightActivityStore.CalculateCurrentStreak(days, 16));
        Assert.Equal(2, InsightActivityStore.CalculateCurrentStreak(days, 17));
        Assert.Equal(0, InsightActivityStore.CalculateCurrentStreak(days, 18));
        Assert.Equal(0, InsightActivityStore.CalculateCurrentStreak(new HashSet<int>(), 17));
    }
}

[Collection("RegionalSpelling")]
public sealed class InsightAnalyticsFormattingTests
{
    [Fact]
    public void TodayLearningSummary_ReportsEmptyNewAndUpdatedStates()
    {
        using var scope = new RegionalSpellingScope("GB");
        Assert.Equal(
            "Insight hasn't learned anything new today. Your existing preferences are still helping personalise Kodo.",
            MainWindow.FormatInsightTodayLearningSummary(0, 0));
        Assert.Equal("1 new preference established today.", MainWindow.FormatInsightTodayLearningSummary(1, 0));
        Assert.Equal("2 new preferences established today.", MainWindow.FormatInsightTodayLearningSummary(2, 0));
        Assert.Equal("1 existing preference updated today.", MainWindow.FormatInsightTodayLearningSummary(0, 1));
        Assert.Equal("2 new preferences established and 1 existing preference updated today.", MainWindow.FormatInsightTodayLearningSummary(2, 1));
        Assert.Equal("No learning changes recorded today.", MainWindow.FormatInsightLearningCounts(0, 0));
        Assert.Equal("2 new preferences and 3 existing preferences recorded today.", MainWindow.FormatInsightLearningCounts(2, 3));
    }

    [Theory]
    [InlineData(false, true, true, true, true)]
    [InlineData(true, true, true, true, false)]
    [InlineData(false, false, true, true, false)]
    [InlineData(false, true, false, true, false)]
    [InlineData(false, true, true, false, false)]
    public void ActivityRecording_RequiresSafeModeAndLearningGates(
        bool safeModeActive,
        bool allowPersonalization,
        bool insightEnabled,
        bool learningEnabled,
        bool expected)
    {
        Assert.Equal(expected, MainWindow.CanRecordInsightActivity(
            safeModeActive, allowPersonalization, insightEnabled, learningEnabled));
    }

    [Fact]
    public void StreakAndTotalFormatting_IsBoundedAndGrammatical()
    {
        Assert.Equal("0 days", MainWindow.FormatInsightStreakDays(-2));
        Assert.Equal("0 days", MainWindow.FormatInsightStreakDays(0));
        Assert.Equal("1 day", MainWindow.FormatInsightStreakDays(1));
        Assert.Equal("4 days", MainWindow.FormatInsightStreakDays(4));
        Assert.Equal(6, MainWindow.CalculateInsightLearnedTotal(2, 3, 1));
        Assert.Equal(5, MainWindow.CalculateInsightLearnedTotal(-2, 3, 2));
    }
}
