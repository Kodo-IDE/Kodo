// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Kodo.Insight;

public sealed class InsightUserIntelligence : IQuickAccessHintStateStore
{
    private readonly InsightLearningStore _store;

    public InsightUserIntelligence(InsightLearningStore store) => _store = store;

    public static InsightUserIntelligence Load(string filePath) => new(InsightLearningStore.Load(filePath));

    public string FilePath => _store.FilePath;

    public string BackupFilePath => _store.BackupFilePath;

    public bool HasBackup => _store.HasBackup;

    public bool LoadFailed => _store.LoadFailed;

    public void CreateBackup() => _store.CreateBackup();

    public void RestoreBackup() => _store.RestoreBackup();

    public void DeleteBackup() => _store.DeleteBackup();

    public bool IsQuickActionsLearningEnabled { get; set; } = true;

    public bool IsPaletteLearningEnabled { get; set; } = true;

    public bool IsLearningEnabled { get; set; } = true;

    public bool SkipAnalysisPeriod { get; set; }

    public bool HasQuickActionLearningData => _store.HasQuickActionData;

    public bool HasPaletteLearningData => _store.HasPaletteData;

    public bool HasQueryAssociationData => _store.HasQueryAssociationData;

    public bool HasCompletionLearningData => _store.HasKaleData(InsightKaleTasks.Completion);

    public bool HasHintKaleData => _store.HasKaleData(InsightKaleTasks.Hints) || _store.HasKaleData(InsightKaleTasks.HintText);

    public bool HasAnyLearningData => HasQuickActionLearningData || HasPaletteLearningData || HasCompletionLearningData || HasHintKaleData;

    public bool IsAnalysisComplete => SkipAnalysisPeriod || _store.IsAnalysisComplete;

    public int AnalysisCompletedDays => _store.AnalysisCompletedDays;

    public int AnalysisRequiredDays => InsightLearningStore.AnalysisPeriodDays;

    public void RestartAnalysisPeriod() => _store.RestartAnalysisPeriod();

    private bool QuickActionsLearningActive => IsLearningEnabled && IsQuickActionsLearningEnabled;

    private bool PaletteLearningActive => IsLearningEnabled && IsPaletteLearningEnabled;

    public bool QuickActionsInfluenceActive =>
        QuickActionsLearningActive && (IsAnalysisComplete || _store.HasEstablishedQuickActionPersonalization);

    public bool PaletteInfluenceActive => PaletteLearningActive && IsAnalysisComplete;

    public bool CompletionInfluenceActive => IsLearningEnabled;

    public bool HintsInfluenceActive => IsLearningEnabled;

    public static string? NormalizeQuery(string? query) => InsightLearningStore.NormalizeQuery(query);

    public IReadOnlyList<QuickActionItem> RankQuickActions(IEnumerable<QuickActionItem> availableActions, DateTime utcNow, int maximum = 3) =>
        _store.RankQuickActions(availableActions, QuickActionsInfluenceActive, utcNow, maximum);

    public void RecordQuickActionSelection(QuickActionItem selected, DateTime utcNow) =>
        _store.RecordQuickActionSelection(selected.Id, selected.ContextKey, utcNow, QuickActionsLearningActive, selected.LearningFeatures);

    public void RecordQuickActionSelection(QuickActionItem selected, IEnumerable<QuickActionItem>? alternatives, DateTime utcNow) =>
        _store.RecordQuickActionSelection(selected, alternatives, utcNow, QuickActionsLearningActive);

    public bool RecordQuickActionPassive(QuickActionItem selected, DateTime utcNow) =>
        _store.RecordQuickActionPassive(selected.Id, selected.ContextKey, utcNow, QuickActionsLearningActive, selected.LearningFeatures);

    public bool RecordQuickActionPassive(QuickActionItem selected, IEnumerable<QuickActionItem>? alternatives, DateTime utcNow) =>
        _store.RecordQuickActionPassive(selected, alternatives, utcNow, QuickActionsLearningActive);

    public double GetPaletteCommandAdjustment(string commandId, DateTime utcNow) =>
        PaletteInfluenceActive ? _store.GetPaletteAdjustment(commandId, utcNow) : 0;

    public void RecordPaletteCommandSelection(string commandId, DateTime utcNow) =>
        _store.RecordPaletteSelection(commandId, utcNow, PaletteLearningActive);

    public bool RecordPalettePassive(string commandId, DateTime utcNow, string source = "") =>
        _store.RecordPalettePassive(commandId, utcNow, PaletteLearningActive, source);

    public double GetPaletteQueryAdjustment(string? normalizedQuery, string commandId, DateTime utcNow) =>
        PaletteInfluenceActive ? _store.GetQueryAssociationAdjustment(normalizedQuery, commandId, utcNow) : 0;

    public bool RecordPaletteQuerySelection(string? query, string commandId, DateTime utcNow) =>
        _store.RecordQueryAssociation(query, commandId, utcNow, PaletteLearningActive);

    public bool RecordPaletteQueryChoice(string? query, string commandId, IEnumerable<string>? alternativeCommandIds, DateTime utcNow) =>
        _store.RecordQueryChoice(query, commandId, alternativeCommandIds, utcNow, PaletteLearningActive);

    public double GetPaletteKaleAdjustment(string task, IEnumerable<string> features, DateTime utcNow, double maximumAdjustment) =>
        _store.GetKaleAdjustment(task, features, utcNow, maximumAdjustment, PaletteInfluenceActive);

    public void TrainPaletteKaleChoice(string task, IEnumerable<string> chosenFeatures, IEnumerable<IEnumerable<string>>? alternativeFeatures, DateTime utcNow) =>
        _store.TrainKaleChoice(task, chosenFeatures, alternativeFeatures, utcNow, PaletteLearningActive);

    public void RankCompletions(IReadOnlyList<InsightSuggestion> suggestions, string prefix, string extension, bool afterDot, DateTime utcNow)
    {
        if (suggestions.Count == 0) return;
        var features = new string[suggestions.Count][];
        for (var index = 0; index < suggestions.Count; index++)
        {
            var suggestion = suggestions[index];
            var view = new InsightKaleFeatures.KaleSuggestionView(
                suggestion.Text,
                suggestion.Kind.ToString(),
                suggestion.Source,
                suggestion.Frequency);
            features[index] = InsightKaleFeatures.Completion(view, prefix, extension, afterDot);
        }

        for (var index = 0; index < suggestions.Count; index++)
        {
            var suggestion = suggestions[index];
            if (!CompletionInfluenceActive)
            {
                suggestion.ApplyRanking(suggestion.Priority, features[index]);
                continue;
            }
            var adjustment = _store.GetKaleAdjustment(InsightKaleTasks.Completion, features[index], utcNow, 12, enabled: true);
            var chosenIndex = index;
            suggestion.ApplyRanking(suggestion.Priority + adjustment, features[index], accepted =>
            {
                if (!CompletionInfluenceActive) return;
                if (string.IsNullOrWhiteSpace(accepted.Text)) return;
                var alternatives = features.Where((_, other) => other != chosenIndex).Take(6).ToList();
                _store.TrainKaleChoice(InsightKaleTasks.Completion, features[chosenIndex], alternatives, DateTime.UtcNow, enabled: true);
            });
        }
    }

    public void RecordCompletionRejection(IEnumerable<InsightSuggestion> suggestions, DateTime utcNow)
    {
        if (!CompletionInfluenceActive) return;
        var rejected = suggestions
            .Where(suggestion => suggestion.LearningFeatures.Length > 0)
            .Take(3)
            .Select(suggestion => (IEnumerable<string>)suggestion.LearningFeatures)
            .ToList();
        if (rejected.Count == 0) return;
        _store.TrainKaleRejection(InsightKaleTasks.Completion, rejected, utcNow, enabled: true);
    }

    public double ScorePaletteCommand(int textualScore, string commandId, string? normalizedQuery, DateTime utcNow, double contextBoost = 0) =>
        textualScore
        + Math.Clamp(GetPaletteCommandAdjustment(commandId, utcNow), 0, InsightLearningStore.MaximumPaletteAdjustment)
        + Math.Clamp(GetPaletteQueryAdjustment(normalizedQuery, commandId, utcNow), 0, InsightLearningStore.MaximumQueryAssociationAdjustment)
        + Math.Clamp(contextBoost, 0, InsightSuggestionEngine.MaximumPaletteContextBoost);

    public InsightLearningSnapshot GetSnapshot(DateTime utcNow) => new(
        IsLearningEnabled,
        IsQuickActionsLearningEnabled,
        IsPaletteLearningEnabled,
        _store.GetQuickActionPreferences(utcNow),
        _store.GetPaletteCommandPreferences(utcNow),
        _store.GetQueryAssociations(utcNow));

    public IReadOnlyList<InsightLearningDayActivity> GetRecentLearningActivity(DateTime utcNow, int days = 7) =>
        _store.GetRecentLearningActivity(utcNow, days);

    public bool RemoveQuickActionPreference(InsightQuickActionPreference entry) =>
        _store.RemoveQuickActionPreference(entry.ActionId, entry.ContextKey);

    public bool RemovePaletteCommandPreference(InsightPaletteCommandPreference entry) =>
        _store.RemovePaletteCommandPreference(entry.CommandId);

    public bool RemoveQueryAssociation(InsightQueryAssociation entry) =>
        _store.RemoveQueryAssociation(entry.Query, entry.CommandId);

    public void ResetQuickActionLearning() => _store.ResetQuickActions();

    public void ResetPaletteLearning() => _store.ResetPalette();

    public void ResetQueryAssociationLearning() => _store.ResetQueryAssociations();

    public void ResetAllLearning()
    {
        _store.ResetQuickActions();
        _store.ResetPalette();
        _store.ResetCompletionLearning();
        _store.ResetHintStates();
    }

    public void ResetCompletionLearning() => _store.ResetCompletionLearning();

    public void ResetHintKale() => _store.ResetHintKale();


    public InsightKaleModelStats GetKaleStats(DateTime utcNow) => _store.GetKaleStats(utcNow);

    public QuickAccessHintState? GetQuickAccessHintState(string id) => _store.GetHintState(id);

    public bool HasHintData => _store.GetHintStates().Count > 0;

    public bool SupportsKale => IsLearningEnabled;

    public double GetHintKaleAdjustment(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context) =>
        _store.GetKaleAdjustment(InsightKaleTasks.Hints, InsightKaleFeatures.Hint(candidate, state, context), context.UtcNow, 36, HintsInfluenceActive, minimumPositiveDecisions: 3);

    public string GenerateHintText(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context)
    {
        if (candidate.Inputs is null) return candidate.Text;
        var tone = InsightKaleHintText.ToneFor(candidate);
        if (HintsInfluenceActive)
        {
            var generated = _store.GenerateHintText(candidate, state, context, tone);
            if (InsightKaleHintText.IsUsable(generated)) return generated.Trim();
        }
        return string.Empty;
    }

    public void RecordHintKaleChoice(QuickAccessHintCandidate chosen, IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context)
    {
        TrainHintChoice(chosen, candidates, context, 1);
    }

    public void RecordHintKaleAcceptance(QuickAccessHintCandidate chosen, IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context)
    {
        TrainHintChoice(chosen, candidates, context, 2);
        if (HintsInfluenceActive) _store.TrainHintTextChoice(chosen.Id, accepted: true, chosen, context);
    }

    private void TrainHintChoice(QuickAccessHintCandidate chosen, IReadOnlyList<QuickAccessHintCandidate> candidates, QuickAccessHintContext context, double scale)
    {
        if (!HintsInfluenceActive) return;
        var chosenFeatures = InsightKaleFeatures.Hint(chosen, GetQuickAccessHintState(chosen.Id), context);
        var alternatives = candidates
            .Where(candidate => !string.Equals(candidate.Id, chosen.Id, StringComparison.Ordinal))
            .Where(candidate => candidate.Text.Length > 0 || candidate.Inputs is not null)
            .Where(candidate => QuickAccessHintScoring.SuppressionReason(candidate, GetQuickAccessHintState(candidate.Id), context.UtcNow) is null)
            .OrderByDescending(candidate => RankScore(candidate, context))
            .ThenBy(candidate => candidate.Id, StringComparer.Ordinal)
            .Take(6)
            .Select(candidate => (IEnumerable<string>)InsightKaleFeatures.Hint(candidate, GetQuickAccessHintState(candidate.Id), context))
            .ToList();
        _store.TrainKaleChoice(InsightKaleTasks.Hints, chosenFeatures, alternatives, context.UtcNow, enabled: true, scale: scale, markActivity: false);
    }

    private double RankScore(QuickAccessHintCandidate candidate, QuickAccessHintContext context) =>
        QuickAccessHintScoring.Score(candidate, GetQuickAccessHintState(candidate.Id), context.UtcNow) +
        (QuickAccessHintScoring.IsActionable(candidate) ? QuickAccessHintScoring.ActionableNotificationBonus : 0) +
        (candidate.Fresh ? QuickAccessHintScoring.FreshNotificationBonus : 0) +
        (candidate.Urgent ? 15 : 0) + (candidate.Immediate ? QuickAccessHintScoring.ImmediatePriority : 0);

    public void RecordHintKaleRejection(QuickAccessHintCandidate rejected, QuickAccessHintContext context)
    {
        if (!HintsInfluenceActive) return;
        var state = GetQuickAccessHintState(rejected.Id);
        var dismissRate = state is { ShownCount: > 0 }
            ? Math.Clamp(state.DismissCount / (double)state.ShownCount, 0, 1)
            : 0;
        var features = InsightKaleFeatures.Hint(rejected, state, context);
        _store.TrainKaleRejection(InsightKaleTasks.Hints, new[] { (IEnumerable<string>)features }, context.UtcNow, enabled: true, scale: 0.6 + dismissRate * 0.3);
        _store.TrainHintTextChoice(rejected.Id, accepted: false, rejected, context);
    }

    public void ResetHintStates() => _store.ResetHintStates();

    public void RecordQuickAccessHintShown(string id, DateTime utcNow) => _store.RecordQuickAccessHintShown(id, utcNow);

    public void RecordQuickAccessHintIgnored(string id, DateTime utcNow) => _store.RecordQuickAccessHintIgnored(id, utcNow);

    public void RecordQuickAccessHintDiscovered(string id, DateTime utcNow) => _store.RecordQuickAccessHintDiscovered(id, utcNow);

    public void RecordQuickAccessHintLearned(string id, DateTime utcNow) => _store.RecordQuickAccessHintLearned(id, utcNow);

    public void Save() => _store.Save();
}
