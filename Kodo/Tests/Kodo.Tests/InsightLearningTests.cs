// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.Models;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Kodo.Tests;

public sealed class QuickAccessInsightHintTests
{
    [Theory]
    [InlineData("qa|editor|.cs|editor|1|1", ".cs", "editor", true, true, 2)]
    [InlineData("qa|symbol|.cs|editor|1|1", ".cs", "editor", true, true, 1)]
    [InlineData("qa|editor|.cs|editor|1|1", ".txt", "editor", true, true, 0)]
    [InlineData("qa|editor|.cs|editor|1|1", ".txt", "terminal", true, true, -1)]
    [InlineData("qa|project|-|-|1|1", ".cs", "editor", true, true, 1)]
    [InlineData("qa|project|-|-|1|1", "", "app", false, false, -1)]
    [InlineData("qa|terminal|-|terminal|1|1", ".cs", "terminal", true, true, 2)]
    [InlineData("editor|.cs", ".cs", "editor", true, true, 1)]
    [InlineData("garbage", ".cs", "editor", true, true, -1)]
    public void QuickActionContext_RanksContextMatches(
        string candidate,
        string extension,
        string focus,
        bool folderOpen,
        bool terminalSupported,
        int expected)
    {
        Assert.Equal(expected, QuickActionContext.Tier(candidate, extension, focus, folderOpen, terminalSupported));
    }
}

public sealed class InsightDashboardFormattingTests
{
    [Fact]
    public void AnalysisProgress_UsesCompletedQualifyingDays()
    {
        Assert.Equal(0d, MainWindow.CalculateInsightAnalysisProgress(0, 3, analysisComplete: false));
        Assert.Equal(2d / 3d, MainWindow.CalculateInsightAnalysisProgress(2, 3, analysisComplete: false), 6);
        Assert.Equal(1d, MainWindow.CalculateInsightAnalysisProgress(3, 3, analysisComplete: true));
        Assert.Equal(1d, MainWindow.CalculateInsightAnalysisProgress(0, 3, analysisComplete: true));
        Assert.Equal(0d, MainWindow.CalculateInsightAnalysisProgress(3, 0, analysisComplete: false));
    }

    [Fact]
    public void AnalysisProgressText_ReportsEmptyInProgressCompleteAndSkippedStates()
    {
        Assert.Contains("No coding days recorded yet", MainWindow.FormatInsightAnalysisProgressText(0, 3, false, false));
        Assert.Equal("2 of 3 coding days completed, 1 day to go.", MainWindow.FormatInsightAnalysisProgressText(2, 3, false, false));
        Assert.Equal("4 of 5 coding days completed, 1 day to go.", MainWindow.FormatInsightAnalysisProgressText(4, 5, false, false));
        Assert.Equal("Analysis Period complete: 3 of 3 qualifying coding days recorded.", MainWindow.FormatInsightAnalysisProgressText(3, 3, true, false));
        Assert.Equal("The Analysis Period is skipped, so results are available now.", MainWindow.FormatInsightAnalysisProgressText(0, 3, true, true));
    }

    [Fact]
    public void LearnedTotal_SumsCategories()
    {
        Assert.Equal(6, MainWindow.CalculateInsightLearnedTotal(1, 2, 3));
        Assert.Equal(0, MainWindow.CalculateInsightLearnedTotal(-1, 0, 0));
    }
}

public sealed class InsightLearningStoreTests
{
    private static readonly DateTime Now = new(2026, 4, 8, 12, 0, 0, DateTimeKind.Utc);

    private static InsightLearningStore CreateStore(TempDirectory temp) =>
        new(temp.Combine("quick-actions-learning.json"));

    private static QuickActionItem Action(string id, double relevance, string context = "editor") => new()
    {
        Id = id,
        Title = id,
        ContextKey = context,
        BaseRelevance = relevance,
    };

    [Fact]
    public void NewStore_StartsEmpty()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        Assert.False(store.LoadFailed);
        Assert.False(store.HasQuickActionData);
        Assert.False(store.HasPaletteData);
        Assert.False(store.HasQueryAssociationData);
        Assert.False(store.IsAnalysisComplete);
        Assert.Equal(0, store.AnalysisCompletedDays);
        Assert.Equal(0, store.GetQuickActionAdjustment("QuickFix", "editor", Now));
        Assert.Equal(0, store.GetPaletteAdjustment("cmd.save", Now));
    }

    [Theory]
    [InlineData("Git Comm", "git comm")]
    [InlineData("  git  commit  ", "git commit")]
    [InlineData("Git--Commit", "git--commit")]
    [InlineData("format?document", "format document")]
    [InlineData("a#b", "a#b")]
    [InlineData("x_y+z", "x_y+z")]
    public void NormalizeQuery_CleansAndLowercases(string input, string expected)
    {
        Assert.Equal(expected, InsightLearningStore.NormalizeQuery(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a")]
    [InlineData("!!")]
    public void NormalizeQuery_RejectsTooShortQueries(string? input)
    {
        Assert.Null(InsightLearningStore.NormalizeQuery(input));
    }

    [Fact]
    public void NormalizeQuery_RejectsOverlongQueries()
    {
        Assert.Null(InsightLearningStore.NormalizeQuery(new string('a', 65)));
        Assert.NotNull(InsightLearningStore.NormalizeQuery(new string('a', 64)));
    }

    [Fact]
    public void RecordingQuickAction_RaisesAdjustment()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);

        Assert.True(store.HasQuickActionData);
        var adjustment = store.GetQuickActionAdjustment("QuickFix", "editor", Now);
        Assert.True(adjustment > 0);
        Assert.True(adjustment <= InsightLearningStore.MaximumQuickActionAdjustment);
    }

    [Fact]
    public void RecordingQuickAction_IsIgnoredWhenLearningDisabled()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: false);

        Assert.False(store.HasQuickActionData);
        Assert.Equal(0, store.GetQuickActionAdjustment("QuickFix", "editor", Now));
    }

    [Fact]
    public void Adjustment_IsScopedToContext()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);

        Assert.True(store.GetQuickActionAdjustment("QuickFix", "editor", Now) > 0);
        Assert.Equal(0, store.GetQuickActionAdjustment("QuickFix", "terminal", Now));
        Assert.Equal(0, store.GetQuickActionAdjustment("Rename", "editor", Now));
    }

    [Fact]
    public void Adjustment_DecaysOverTime()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);

        var fresh = store.GetQuickActionAdjustment("QuickFix", "editor", Now);
        var later = store.GetQuickActionAdjustment("QuickFix", "editor", Now.AddDays(90));

        Assert.True(later < fresh);
        Assert.True(later >= 0);
    }

    [Fact]
    public void Preferences_AreListedAndRemovable()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);

        var preference = Assert.Single(store.GetQuickActionPreferences(Now));
        Assert.Equal("QuickFix", preference.ActionId);
        Assert.Equal("editor", preference.ContextKey);
        Assert.True(preference.Strength > 0);

        Assert.True(store.RemoveQuickActionPreference("QuickFix", "editor"));
        Assert.False(store.RemoveQuickActionPreference("QuickFix", "editor"));
        Assert.Empty(store.GetQuickActionPreferences(Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankIdentifiers_AreIgnored(string identifier)
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionSelection(identifier, "editor", Now, learningEnabled: true);
        store.RecordPaletteSelection(identifier, Now, learningEnabled: true);

        Assert.False(store.HasQuickActionData);
        Assert.False(store.HasPaletteData);
    }

    [Fact]
    public void PaletteLearning_RaisesBoundedAdjustment()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        for (var i = 0; i < 40; i++)
            store.RecordPaletteSelection("cmd.save", Now, learningEnabled: true);

        var adjustment = store.GetPaletteAdjustment("cmd.save", Now);
        Assert.True(adjustment > 0);
        Assert.True(adjustment <= InsightLearningStore.MaximumPaletteAdjustment);
        Assert.Equal(0, store.GetPaletteAdjustment("cmd.other", Now));

        var preference = Assert.Single(store.GetPaletteCommandPreferences(Now));
        Assert.Equal("cmd.save", preference.CommandId);
    }

    [Fact]
    public void PaletteLearning_IsIgnoredWhenDisabled()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordPaletteSelection("cmd.save", Now, learningEnabled: false);

        Assert.False(store.HasPaletteData);
        Assert.Equal(0, store.GetPaletteAdjustment("cmd.save", Now));
    }

    [Fact]
    public void QueryAssociations_AreRecordedAndRemoved()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        Assert.True(store.RecordQueryAssociation("Git Comm", "cmd.commit", Now, learningEnabled: true));
        Assert.True(store.HasQueryAssociationData);
        Assert.True(store.GetQueryAssociationAdjustment("git comm", "cmd.commit", Now) > 0);
        Assert.Equal(0, store.GetQueryAssociationAdjustment("git comm", "cmd.other", Now));
        Assert.Equal(0, store.GetQueryAssociationAdjustment(null, "cmd.commit", Now));

        var association = Assert.Single(store.GetQueryAssociations(Now));
        Assert.Equal("git comm", association.Query);
        Assert.Equal("cmd.commit", association.CommandId);

        Assert.True(store.RemoveQueryAssociation("git comm", "cmd.commit"));
        Assert.False(store.RemoveQueryAssociation("git comm", "cmd.commit"));
        Assert.False(store.HasQueryAssociationData);
    }

    [Fact]
    public void QueryAssociations_AreIgnoredWhenLearningDisabled()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        Assert.False(store.RecordQueryAssociation("git comm", "cmd.commit", Now, learningEnabled: false));
        Assert.False(store.HasQueryAssociationData);
    }

    [Fact]
    public void RankQuickActions_OrdersByRelevanceWithoutLearning()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        var ranked = store.RankQuickActions(
            [Action("Low", 1), Action("High", 9), Action("Mid", 5)],
            learningEnabled: false,
            Now);

        Assert.Equal(new[] { "High", "Mid", "Low" }, ranked.Select(action => action.Id));
    }

    [Fact]
    public void RankQuickActions_RespectsMaximumAndZeroLimit()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        QuickActionItem[] actions = [Action("A", 3), Action("B", 2), Action("C", 1)];

        Assert.Equal(2, store.RankQuickActions(actions, learningEnabled: false, Now, maximum: 2).Count);
        Assert.Empty(store.RankQuickActions(actions, learningEnabled: false, Now, maximum: 0));
    }

    [Fact]
    public void RankQuickActions_KeepsStableOrderForTies()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        var ranked = store.RankQuickActions(
            [Action("First", 5), Action("Second", 5)],
            learningEnabled: false,
            Now);

        Assert.Equal(new[] { "First", "Second" }, ranked.Select(action => action.Id));
    }

    [Fact]
    public void AnalysisPeriod_IsThreeDays()
    {
        Assert.Equal(3, InsightLearningStore.AnalysisPeriodDays);
    }

    [Fact]
    public void AnalysisPeriod_CompletesAfterThreeDistinctDays()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.MarkAnalysisActivity(Now);
        store.MarkAnalysisActivity(Now.AddHours(2));
        Assert.Equal(1, store.AnalysisCompletedDays);

        for (var day = 1; day < InsightLearningStore.AnalysisPeriodDays; day++)
            store.MarkAnalysisActivity(Now.AddDays(day));

        Assert.Equal(InsightLearningStore.AnalysisPeriodDays, store.AnalysisCompletedDays);
        Assert.True(store.IsAnalysisComplete);
    }

    [Fact]
    public void AnalysisPeriod_DoesNotExceedRequiredDays()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        for (var day = 0; day < 20; day++)
            store.MarkAnalysisActivity(Now.AddDays(day));

        Assert.Equal(InsightLearningStore.AnalysisPeriodDays, store.AnalysisCompletedDays);
    }

    [Fact]
    public void RestartAnalysisPeriod_ClearsProgress()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        for (var day = 0; day < InsightLearningStore.AnalysisPeriodDays; day++)
            store.MarkAnalysisActivity(Now.AddDays(day));

        store.RestartAnalysisPeriod();

        Assert.False(store.IsAnalysisComplete);
        Assert.Equal(0, store.AnalysisCompletedDays);
    }

    [Fact]
    public void RecordingLearning_StartsAnalysisActivity()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);

        Assert.Equal(1, store.AnalysisCompletedDays);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsLearningData()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);
        store.RecordPaletteSelection("cmd.save", Now, learningEnabled: true);
        store.RecordQueryAssociation("git comm", "cmd.commit", Now, learningEnabled: true);
        store.MarkAnalysisActivity(Now);
        store.Save();

        var loaded = InsightLearningStore.Load(store.FilePath);

        Assert.False(loaded.LoadFailed);
        Assert.True(loaded.HasQuickActionData);
        Assert.True(loaded.HasPaletteData);
        Assert.True(loaded.HasQueryAssociationData);
        Assert.Equal(1, loaded.AnalysisCompletedDays);
        Assert.True(loaded.GetQuickActionAdjustment("QuickFix", "editor", Now) > 0);
        Assert.True(loaded.GetPaletteAdjustment("cmd.save", Now) > 0);
        Assert.True(loaded.GetQueryAssociationAdjustment("git comm", "cmd.commit", Now) > 0);
    }

    [Fact]
    public void ResetMethods_ClearLearningData()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);
        store.RecordPaletteSelection("cmd.save", Now, learningEnabled: true);
        store.RecordQueryAssociation("git comm", "cmd.commit", Now, learningEnabled: true);

        store.ResetQuickActions();
        Assert.False(store.HasQuickActionData);
        Assert.True(store.HasPaletteData);

        store.ResetPalette();
        Assert.False(store.HasPaletteData);
        Assert.False(store.HasQueryAssociationData);
    }

    [Fact]
    public void CorruptFile_IsReportedAsLoadFailure()
    {
        using var temp = new TempDirectory();
        var path = temp.Write("insight.json", "{ this is not json");
        var store = InsightLearningStore.Load(path);

        Assert.True(store.LoadFailed);
        Assert.False(store.HasQuickActionData);
        Assert.False(store.IsAnalysisComplete);
    }

    [Fact]
    public void MissingFile_LoadsEmptyStore()
    {
        using var temp = new TempDirectory();
        var store = InsightLearningStore.Load(temp.Combine("absent.json"));

        Assert.False(store.LoadFailed);
        Assert.Equal(0, store.AnalysisCompletedDays);
        Assert.False(store.HasQuickActionData);
    }

    [Fact]
    public void UnsupportedDocumentVersion_IsIgnored()
    {
        using var temp = new TempDirectory();
        var path = temp.Write("insight.json", "{\"Version\":99,\"Preferences\":{}}");
        var store = InsightLearningStore.Load(path);

        Assert.False(store.HasQuickActionData);
    }

    [Fact]
    public void Backup_RoundTripsThroughFile()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);

        store.CreateBackup();
        Assert.True(store.HasBackup);
        Assert.True(File.Exists(store.BackupFilePath));

        store.ResetQuickActions();
        Assert.False(store.HasQuickActionData);

        store.RestoreBackup();
        var reloaded = InsightLearningStore.Load(store.FilePath);
        Assert.True(reloaded.HasQuickActionData);

        store.DeleteBackup();
        Assert.False(store.HasBackup);
    }

    [Fact]
    public void RestoreBackup_ThrowsWhenMissingOrInvalid()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        Assert.Throws<FileNotFoundException>(() => store.RestoreBackup());

        File.WriteAllText(store.BackupFilePath, "{ broken");
        Assert.Throws<InvalidDataException>(() => store.RestoreBackup());
    }

    [Fact]
    public void Save_CreatesMissingDirectories()
    {
        using var temp = new TempDirectory();
        var nested = new InsightLearningStore(temp.Combine("nested", "deeper", "learning.json"));

        nested.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);
        nested.Save();

        Assert.True(File.Exists(nested.FilePath));
    }

    [Fact]
    public void PassiveRecording_IsWeakerThanExplicitSelection()
    {
        using var temp = new TempDirectory();
        var passive = CreateStore(temp);
        passive.RecordQuickActionPassive("AtlasShowCallers", "symbol|.cs", Now, learningEnabled: true);
        var passiveAdjustment = passive.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now);

        var explicitStore = new InsightLearningStore(temp.Combine("explicit.json"));
        explicitStore.RecordQuickActionSelection("AtlasShowCallers", "symbol|.cs", Now, learningEnabled: true);
        var explicitAdjustment = explicitStore.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now);

        Assert.True(passiveAdjustment > 0);
        Assert.True(passiveAdjustment < explicitAdjustment);
    }

    [Fact]
    public void PassiveRecording_GrowsWithRepeatedBehavior()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionPassive("AtlasShowCallers", "symbol|.cs", Now, learningEnabled: true);
        var once = store.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now);

        for (var i = 0; i < 9; i++)
            store.RecordQuickActionPassive("AtlasShowCallers", "symbol|.cs", Now, learningEnabled: true);
        var repeated = store.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now);

        Assert.True(repeated > once);
        Assert.True(repeated <= InsightLearningStore.MaximumQuickActionAdjustment);
    }

    [Fact]
    public void PassiveRecording_IsIgnoredWhenLearningDisabled()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionPassive("AtlasShowCallers", "symbol|.cs", Now, learningEnabled: false);

        Assert.False(store.HasQuickActionData);
        Assert.Equal(0, store.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now));
    }

    [Fact]
    public void PassivePreferences_SurviveSaveAndLoad()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        store.RecordQuickActionPassive("AtlasExploreDependencies", "editor|.cs", Now, learningEnabled: true);
        store.Save();

        var loaded = InsightLearningStore.Load(store.FilePath);

        Assert.True(loaded.HasQuickActionData);
        Assert.True(loaded.GetQuickActionAdjustment("AtlasExploreDependencies", "editor|.cs", Now) > 0);
        var preference = Assert.Single(loaded.GetQuickActionPreferences(Now));
        Assert.True(preference.Strength > 0);
    }

    [Fact]
    public void PassiveLearning_CanChangeRanking()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        QuickActionItem[] actions = [Action("AtlasShowCallers", 70), Action("Stable", 72)];

        for (var i = 0; i < 5; i++)
            store.RecordQuickActionPassive("AtlasShowCallers", "editor", Now, learningEnabled: true);

        var ranked = store.RankQuickActions(actions, learningEnabled: true, Now);

        Assert.Equal("AtlasShowCallers", ranked[0].Id);
    }

    [Fact]
    public void PassiveLearning_KeepsOtherActionsUnchanged()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        store.RecordQuickActionPassive("AtlasShowCallers", "symbol|.cs", Now, learningEnabled: true);

        Assert.True(store.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now) > 0);
        Assert.Equal(0, store.GetQuickActionAdjustment("AtlasShowCallers", "editor|.cs", Now));
        Assert.Equal(0, store.GetQuickActionAdjustment("AtlasReferences", "symbol|.cs", Now));
    }

    [Fact]
    public void PassiveRecording_HasNoCooldown()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);

        Assert.True(store.RecordQuickActionPassive("AtlasShowCallers", "symbol|.cs", Now, learningEnabled: true));
        var first = store.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now.AddSeconds(1));
        Assert.True(store.RecordQuickActionPassive("AtlasShowCallers", "symbol|.cs", Now.AddSeconds(1), learningEnabled: true));
        var second = store.GetQuickActionAdjustment("AtlasShowCallers", "symbol|.cs", Now.AddSeconds(1));

        Assert.True(second > first);
    }

    [Fact]
    public void EstablishedPersonalization_RequiresRepeatedHistoryAcrossDays()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        Assert.False(store.HasEstablishedQuickActionPersonalization);

        store.RecordQuickActionSelection("QuickFix", "editor", Now, learningEnabled: true);
        store.RecordQuickActionSelection("Rename", "editor", Now, learningEnabled: true);
        store.RecordQuickActionSelection("Format", "editor", Now, learningEnabled: true);
        Assert.False(store.HasEstablishedQuickActionPersonalization);

        store.RecordQuickActionSelection("QuickFix", "editor", Now.AddDays(1), learningEnabled: true);

        Assert.True(store.HasEstablishedQuickActionPersonalization);
        Assert.False(store.IsAnalysisComplete);
    }

    [Fact]
    public void EstablishedPersonalization_AllowsPassiveInfluenceBeforeAnalysisCompletes()
    {
        using var temp = new TempDirectory();
        var insight = InsightUserIntelligence.Load(temp.Combine("early.json"));
        insight.RecordQuickActionSelection(Action("QuickFix", 1), Now);
        insight.RecordQuickActionSelection(Action("Rename", 1), Now);
        insight.RecordQuickActionSelection(Action("Format", 1), Now);
        insight.RecordQuickActionSelection(Action("QuickFix", 1), Now.AddDays(1));
        Assert.False(insight.IsAnalysisComplete);

        for (var i = 0; i < 5; i++)
            Assert.True(insight.RecordQuickActionPassive(Action("AtlasShowCallers", 70), Now.AddDays(1).AddSeconds(i * 10)));

        var ranked = insight.RankQuickActions(
            [Action("AtlasShowCallers", 70), Action("Stable", 72)],
            Now.AddDays(1).AddMinutes(5));

        Assert.Equal("AtlasShowCallers", ranked[0].Id);
    }

    [Fact]
    public void NewPersonalization_DoesNotInfluenceBeforeAnalysisCompletes()
    {
        using var temp = new TempDirectory();
        var insight = InsightUserIntelligence.Load(temp.Combine("new.json"));
        insight.RecordQuickActionSelection(Action("QuickFix", 1), Now);
        for (var i = 0; i < 9; i++)
            Assert.True(insight.RecordQuickActionPassive(Action("AtlasShowCallers", 70), Now.AddSeconds(i * 10)));

        var ranked = insight.RankQuickActions(
            [Action("AtlasShowCallers", 70), Action("Stable", 72)],
            Now.AddMinutes(10));

        Assert.Equal("Stable", ranked[0].Id);
        Assert.False(insight.IsAnalysisComplete);
    }

    [Fact]
    public void SkipAnalysisPeriod_MarksAnalysisCompleteWithoutRecordedDays()
    {
        using var temp = new TempDirectory();
        var insight = InsightUserIntelligence.Load(temp.Combine("skip.json"));

        insight.SkipAnalysisPeriod = true;

        Assert.True(insight.IsAnalysisComplete);
        Assert.Equal(0, insight.AnalysisCompletedDays);
        insight.SkipAnalysisPeriod = false;
        Assert.False(insight.IsAnalysisComplete);
    }

    [Fact]
    public void SkipAnalysisPeriod_AllowsInfluenceBeforeAnalysisCompletes()
    {
        using var temp = new TempDirectory();
        var insight = InsightUserIntelligence.Load(temp.Combine("skip.json"));
        insight.SkipAnalysisPeriod = true;

        Assert.True(insight.RecordPaletteQuerySelection("git comm", "cmd.git", Now));
        Assert.True(insight.GetPaletteQueryAdjustment("git comm", "cmd.git", Now.AddMinutes(1)) > 0);

        for (var i = 0; i < 9; i++)
            Assert.True(insight.RecordQuickActionPassive(Action("AtlasShowCallers", 70), Now.AddSeconds(i * 10)));

        var ranked = insight.RankQuickActions(
            [Action("AtlasShowCallers", 70), Action("Stable", 72)],
            Now.AddMinutes(10));

        Assert.Equal("AtlasShowCallers", ranked[0].Id);
    }

    [Fact]
    public void PaletteQueryAssociation_RequiresCompletedAnalysisPeriod()
    {
        using var temp = new TempDirectory();
        var insight = InsightUserIntelligence.Load(temp.Combine("query.json"));

        Assert.True(insight.RecordPaletteQuerySelection("git comm", "cmd.git", Now));
        Assert.Equal(0, insight.GetPaletteQueryAdjustment("git comm", "cmd.git", Now.AddMinutes(1)));

        for (var day = 0; day < InsightLearningStore.AnalysisPeriodDays; day++)
            insight.RecordQuickActionSelection(Action("QuickFix", 1), Now.AddDays(day));

        Assert.True(insight.IsAnalysisComplete);
        Assert.True(insight.GetPaletteQueryAdjustment("git comm", "cmd.git", Now) > 0);
        Assert.True(insight.GetPaletteQueryAdjustment("git commit", "cmd.git", Now) > 0);
    }

    [Fact]
    public void SignalPolicy_AppliesActionTiersBurstsCooldownsAndCaps()
    {
        var signals = new Dictionary<string, InsightSignalHistoryEntry>();
        var firstSearch = InsightSignalPolicy.Evaluate(signals, "cmd.find-in-file", Now, out var firstIdentity);
        var duplicate = InsightSignalPolicy.Evaluate(signals, "cmd.find-in-file", Now.AddMilliseconds(500), out _);
        var repeated = InsightSignalPolicy.Evaluate(signals, "cmd.find-in-file", Now.AddSeconds(2), out _);
        var deliberate = InsightSignalPolicy.Evaluate(signals, "cmd.save", Now, out _);
        var passive = InsightSignalPolicy.Evaluate(signals, "cmd.save-all", Now, out _, passive: true);
        var toggle = InsightSignalPolicy.Evaluate(signals, "ToggleBookmark", Now, out _);
        var zoom = InsightSignalPolicy.Evaluate(signals, "cmd.zoom-in", Now, out _);
        var filter = InsightSignalPolicy.Evaluate(signals, "cmd.filter-explorer", Now, out _);
        var switchFile = InsightSignalPolicy.Evaluate(signals, "cmd.open-file", Now, out _);

        Assert.Equal("cmd.find-in-file", firstIdentity);
        Assert.Equal(0.25, firstSearch, 4);
        Assert.Equal(0, duplicate);
        Assert.True(repeated > 0 && repeated < firstSearch);
        Assert.Equal(1.0, deliberate, 4);
        Assert.Equal(0.55, passive, 4);
        Assert.Equal(0.45, toggle, 4);
        Assert.Equal(0.25, zoom, 4);
        Assert.Equal(0.12, filter, 4);
        Assert.Equal(0.10, switchFile, 4);
        Assert.Equal(0.12, InsightSignalPolicy.BaseWeight(InsightSignalPolicy.TierOf("cmd.next-find-match")), 4);
        Assert.Equal(0.45, InsightSignalPolicy.BaseWeight(InsightSignalPolicy.TierOf("cmd.toggle-bookmark")), 4);
        Assert.Equal(0.25, InsightSignalPolicy.BaseWeight(InsightSignalPolicy.TierOf("cmd.toggle-line-comment")), 4);
        Assert.True(InsightSignalPolicy.BaseWeight(InsightSignalTier.Deliberate) >
                    InsightSignalPolicy.BaseWeight(InsightSignalTier.Passive));
        Assert.True(InsightSignalPolicy.BaseWeight(InsightSignalTier.Passive) >
                    InsightSignalPolicy.BaseWeight(InsightSignalTier.Toggle));
        Assert.True(InsightSignalPolicy.BaseWeight(InsightSignalTier.Toggle) >
                    InsightSignalPolicy.BaseWeight(InsightSignalTier.RepeatableStep));
        Assert.True(InsightSignalPolicy.BaseWeight(InsightSignalTier.RepeatableStep) >
                    InsightSignalPolicy.BaseWeight(InsightSignalTier.ContinuousInput));
        Assert.True(InsightSignalPolicy.BaseWeight(InsightSignalTier.ContinuousInput) >
                    InsightSignalPolicy.BaseWeight(InsightSignalTier.AmbientSwitch));
    }

    [Fact]
    public void SignalPolicy_DecaysRepetitionAndCapsDailyFilterTyping()
    {
        var signals = new Dictionary<string, InsightSignalHistoryEntry>();
        var weights = new List<double>();
        var at = Now;
        for (var i = 0; i < 70; i++)
        {
            weights.Add(InsightSignalPolicy.Evaluate(signals, "cmd.filter-explorer", at, out _));
            at = at.AddSeconds(3);
        }

        Assert.True(weights[0] > 0);
        Assert.True(weights[5] < weights[0]);
        Assert.True(weights[65] < weights[5]);
        Assert.True(weights[65] > 0);
    }

    [Fact]
    public void PaletteSelection_TrainsPaletteKaleAndSurvivesSaveLoad()
    {
        using var temp = new TempDirectory();
        var store = CreateStore(temp);
        for (var i = 0; i < 4; i++)
        {
            store.RecordPaletteSelection("cmd.save", Now.AddMinutes(i * 2), learningEnabled: true);
            store.RecordPaletteSelection("cmd.zoom-in", Now.AddMinutes(i * 2), learningEnabled: true);
        }

        Assert.True(store.HasKaleData(InsightKaleTasks.PaletteCommands));
        Assert.True(store.GetPaletteAdjustment("cmd.save", Now.AddMinutes(10)) >
                    store.GetPaletteAdjustment("cmd.zoom-in", Now.AddMinutes(10)));

        var expected = store.GetPaletteAdjustment("cmd.save", Now.AddMinutes(10));
        store.Save();
        var loaded = InsightLearningStore.Load(store.FilePath);
        Assert.False(loaded.LoadFailed);
        var before = loaded.GetPaletteAdjustment("cmd.save", Now.AddMinutes(10));
        Assert.Equal(expected, before, 4);
        Assert.True(before > 0);
        loaded.RecordPaletteSelection("cmd.save", Now.AddMinutes(10).AddMilliseconds(100), learningEnabled: true);
        var after = loaded.GetPaletteAdjustment("cmd.save", Now.AddMinutes(10));

        Assert.Equal(before, after, 4);
        Assert.True(loaded.HasKaleData(InsightKaleTasks.PaletteCommands));
    }
}
