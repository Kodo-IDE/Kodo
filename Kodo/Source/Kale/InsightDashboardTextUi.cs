// Licensed under the GNU GPL-v3.0
using Avalonia.Threading;
using Kodo.Insight;
using Kodo.Kale;
using System;
using System.Collections.Generic;

namespace Kodo;

public partial class MainWindow
{
    private readonly InsightDashboardTextCoordinator _insightTextCoordinator = new();
    private readonly Dictionary<InsightExplanationSection, IKaleInsightExplanationContext> _insightExplanationContexts = new();
    private readonly Dictionary<InsightExplanationSection, string> _insightExplanationKeys = new();
    private string _insightTodayExplanationText = string.Empty;
    private string _insightOverviewExplanationText = string.Empty;
    private string _insightLearningHistoryExplanationText = string.Empty;
    private string _insightPersonalizationExplanationText = string.Empty;

    public string InsightTodayExplanationText => _insightTodayExplanationText;

    public string InsightOverviewExplanationText => _insightOverviewExplanationText;

    public string InsightLearningHistoryExplanationText => _insightLearningHistoryExplanationText;

    public string InsightPersonalizationExplanationText => _insightPersonalizationExplanationText;

    private void RefreshInsightDashboardExplanations(
        InsightLearningSnapshot snapshot,
        IReadOnlyList<InsightLearningDayActivity> recentLearning,
        InsightKaleModelStats? kaleStats)
    {
        var paused = SafeModeSession.IsActive || !SafeModeSession.Policy.AllowPersonalization;
        var loadFailed = UserInsight.LoadFailed;
        var insightEnabled = IsInsightEnabled;
        var learningEnabled = IsInsightLearningEnabled;
        var analysisComplete = UserInsight.IsAnalysisComplete;
        var contexts = new IKaleInsightExplanationContext[]
        {
            InsightDashboardText.BuildTodayContext(
                snapshot, recentLearning, loadFailed, paused, insightEnabled, learningEnabled, analysisComplete),
            InsightDashboardText.BuildOverviewContext(
                snapshot, kaleStats, loadFailed, paused, insightEnabled, learningEnabled, analysisComplete),
            InsightDashboardText.BuildHistoryContext(
                recentLearning, loadFailed, paused, insightEnabled, learningEnabled, analysisComplete),
            InsightDashboardText.BuildPersonalizationContext(
                snapshot, loadFailed, paused, insightEnabled, learningEnabled, analysisComplete),
        };
        foreach (var context in contexts)
            ScheduleInsightExplanation(context, IsInsightPageVisible && context.CanGenerate);
    }

    private void ScheduleInsightExplanation(IKaleInsightExplanationContext context, bool generationAllowed)
    {
        _insightExplanationContexts[context.Section] = context;
        _insightExplanationKeys[context.Section] = context.CacheKey;
        var initial = generationAllowed ? _insightTextCoordinator.GetOrFallback(context) : context.Fallback;
        SetInsightExplanationText(context.Section, initial);
        if (!generationAllowed)
        {
            _insightTextCoordinator.Cancel(context.Section);
            return;
        }
        if (_insightTextCoordinator.TryGetCached(context.Section, context.CacheKey, out _)) return;
        _insightTextCoordinator.Request(
            context,
            (requestContext, cancellationToken) =>
                InsightDashboardText.TryGenerateExplanation(
                    requestContext,
                    KaleLanguageModelAssets.TryGetModel(),
                    InsightDashboardText.DefaultOptions,
                    cancellationToken),
            generated => Dispatcher.UIThread.Post(() =>
            {
                if (!_insightExplanationKeys.TryGetValue(context.Section, out var currentKey) ||
                    !string.Equals(currentKey, context.CacheKey, StringComparison.Ordinal))
                    return;
                if (!_insightExplanationContexts.TryGetValue(context.Section, out var currentContext) ||
                    !ReferenceEquals(currentContext, context))
                    return;
                SetInsightExplanationText(context.Section, generated);
            }));
    }

    private void SetInsightExplanationText(InsightExplanationSection section, string text)
    {
        switch (section)
        {
            case InsightExplanationSection.Today:
                if (string.Equals(_insightTodayExplanationText, text, StringComparison.Ordinal)) return;
                _insightTodayExplanationText = text;
                OnPropertyChanged(nameof(InsightTodayExplanationText));
                break;
            case InsightExplanationSection.Overview:
                if (string.Equals(_insightOverviewExplanationText, text, StringComparison.Ordinal)) return;
                _insightOverviewExplanationText = text;
                OnPropertyChanged(nameof(InsightOverviewExplanationText));
                break;
            case InsightExplanationSection.History:
                if (string.Equals(_insightLearningHistoryExplanationText, text, StringComparison.Ordinal)) return;
                _insightLearningHistoryExplanationText = text;
                OnPropertyChanged(nameof(InsightLearningHistoryExplanationText));
                break;
            case InsightExplanationSection.Personalization:
                if (string.Equals(_insightPersonalizationExplanationText, text, StringComparison.Ordinal)) return;
                _insightPersonalizationExplanationText = text;
                OnPropertyChanged(nameof(InsightPersonalizationExplanationText));
                break;
        }
    }

    private void CancelInsightExplanationRequests()
    {
        _insightTextCoordinator.CancelAll();
        _insightExplanationContexts.Clear();
        _insightExplanationKeys.Clear();
    }
}
