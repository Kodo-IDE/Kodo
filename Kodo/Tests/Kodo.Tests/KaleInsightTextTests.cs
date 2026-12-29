// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.Kale;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

public sealed class KaleInsightTextTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);

    private sealed class FakeContext : IKaleInsightExplanationContext
    {
        public InsightExplanationSection Section { get; init; } = InsightExplanationSection.Today;
        public string CacheKey { get; init; } = "key-1";
        public string Prompt { get; init; } = "[D today n1 u0 c1] ";
        public string Fallback { get; init; } = "Fallback explanation.";
        public bool CanGenerate { get; init; } = true;
        public Func<string, string?>? Validator { get; init; }

        public bool TryValidateAndDecode(string rawText, out string text)
        {
            var result = Validator?.Invoke(rawText);
            if (result is null)
            {
                text = string.Empty;
                return false;
            }
            text = result;
            return true;
        }
    }

    private static InsightLearningSnapshot Snapshot(int quickActions, int palette, int queries, string queryText = "private query") =>
        new(
            true,
            true,
            true,
            Enumerable.Range(0, quickActions)
                .Select(index => new InsightQuickActionPreference($"action-{index}", "context", 0.8, Now))
                .ToList(),
            Enumerable.Range(0, palette)
                .Select(index => new InsightPaletteCommandPreference($"command-{index}", 0.8, Now))
                .ToList(),
            Enumerable.Range(0, queries)
                .Select(index => new InsightQueryAssociation(queryText, $"command-{index}", 0.8, Now))
                .ToList());

    private static InsightLearningDayActivity Activity(int total) => total switch
    {
        <= 0 => new InsightLearningDayActivity(new DateOnly(2026, 6, 15), 0, 0, 0, 0, 0, 0),
        _ => new InsightLearningDayActivity(new DateOnly(2026, 6, 15), total, 0, 0, 0, 0, 0),
    };

    private static InsightKaleModelStats Stats(int updates) =>
        new(1, 10, updates, 0, 0, 0, 0, new Dictionary<string, int>());

    [Fact]
    public void BuildTodayContext_UsesActualRecentLearningCounts()
    {
        var recent = new List<InsightLearningDayActivity>
        {
            new(new DateOnly(2026, 6, 9), 0, 0, 0, 0, 0, 0),
            new(new DateOnly(2026, 6, 15), 2, 1, 0, 0, 1, 0),
        };

        var context = InsightDashboardText.BuildTodayContext(
            Snapshot(3, 1, 1), recent, false, false, true, true, true);

        Assert.Equal(3, context.NewCountValue);
        Assert.Equal(1, context.UpdatedCountValue);
        Assert.Equal(2, context.CategoriesCountValue);
        Assert.True(context.CanGenerate);
        Assert.Equal("[D today n1 u1 c1] ", context.Prompt);
        Assert.Equal("3 new preferences were established and 1 existing preference was updated today.", context.Fallback);
        Assert.Contains("3 new preferences", InsightDashboardText.GenerateExplanation(context, null, null), StringComparison.Ordinal);
    }

    [Fact]
    public void BuildContexts_UseCountsWithoutLeakingRawQueriesOrPaths()
    {
        var snapshot = Snapshot(1, 2, 3, "secret-project-path-and-query");
        var overview = InsightDashboardText.BuildOverviewContext(
            snapshot, Stats(4), false, false, true, true, true);
        var personalization = InsightDashboardText.BuildPersonalizationContext(
            snapshot, false, false, true, true, true);
        var history = InsightDashboardText.BuildHistoryContext(
            [Activity(1), Activity(1), Activity(0), Activity(0), Activity(0), Activity(2), Activity(2)],
            false, false, true, true, true);

        Assert.Equal(6, overview.TotalLearned);
        Assert.Equal(4, overview.KaleUpdatesValue);
        Assert.Equal("[D overview t1 k1] ", overview.Prompt);
        Assert.DoesNotContain("secret-project-path-and-query", overview.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-project-path-and-query", overview.Fallback, StringComparison.Ordinal);
        Assert.Equal("[D personalization q1 p1 s1] ", personalization.Prompt);
        Assert.DoesNotContain("secret-project-path-and-query", personalization.Fallback, StringComparison.Ordinal);
        Assert.Equal("[D history e0 a1 t0 r1] ", history.Prompt);
        Assert.Equal(InsightTrendDirection.Rising, history.Trend);
        Assert.Equal(6, history.TotalChanges);
        Assert.Equal(4, history.ActiveDays);
        Assert.Contains("6 learning changes", history.Fallback, StringComparison.Ordinal);
        Assert.Contains("4 active days", history.Fallback, StringComparison.Ordinal);
    }

    [Fact]
    public void Contexts_DisableGenerationForMissingPausedOrInsufficientData()
    {
        var empty = Snapshot(0, 0, 0);
        var noDays = Array.Empty<InsightLearningDayActivity>();
        var today = InsightDashboardText.BuildTodayContext(empty, noDays, false, false, true, true, true);
        var overview = InsightDashboardText.BuildOverviewContext(empty, null, false, false, true, true, true);
        var history = InsightDashboardText.BuildHistoryContext(noDays, false, false, true, true, true);
        var personalization = InsightDashboardText.BuildPersonalizationContext(empty, false, false, true, true, true);

        Assert.False(today.CanGenerate);
        Assert.Equal("Insight hasn't learned anything new today.", today.Fallback);
        Assert.False(overview.CanGenerate);
        Assert.Equal("Nothing is stored in Insight learning yet.", overview.Fallback);
        Assert.False(history.CanGenerate);
        Assert.Equal("No learning changes were recorded in the last 7 days.", history.Fallback);
        Assert.False(personalization.CanGenerate);
        Assert.Equal("No personalized preferences are stored yet.", personalization.Fallback);

        var loaded = Snapshot(1, 0, 0);
        var failed = InsightDashboardText.BuildTodayContext(loaded, [Activity(1)], true, false, true, true, true);
        var paused = InsightDashboardText.BuildTodayContext(loaded, [Activity(1)], false, true, true, true, false);
        var disabled = InsightDashboardText.BuildOverviewContext(loaded, null, false, false, false, true, true);
        var learningOff = InsightDashboardText.BuildHistoryContext([Activity(1)], false, false, true, false, true);
        var analysis = InsightDashboardText.BuildPersonalizationContext(loaded, false, false, true, true, false);

        Assert.False(failed.CanGenerate);
        Assert.Contains("could not be read", failed.Fallback, StringComparison.OrdinalIgnoreCase);
        Assert.False(paused.CanGenerate);
        Assert.Contains("Safe Mode", paused.Fallback, StringComparison.OrdinalIgnoreCase);
        Assert.False(disabled.CanGenerate);
        Assert.Contains("disabled", disabled.Fallback, StringComparison.OrdinalIgnoreCase);
        Assert.False(learningOff.CanGenerate);
        Assert.Contains("turned off", learningOff.Fallback, StringComparison.OrdinalIgnoreCase);
        Assert.False(analysis.CanGenerate);
        Assert.Contains("Analysis Period", analysis.Fallback, StringComparison.OrdinalIgnoreCase);

        var model = KaleTestModels.CreateCharModel([0f, 0f, 0f, 10f, 0f]);
        Assert.Null(InsightDashboardText.TryGenerateExplanation(today, model, InsightDashboardText.DefaultOptions));
        Assert.Null(InsightDashboardText.TryGenerateExplanation(paused, model, InsightDashboardText.DefaultOptions));
        Assert.Null(InsightDashboardText.TryGenerateExplanation(history, model, InsightDashboardText.DefaultOptions));
        Assert.Equal(today.Fallback, InsightDashboardText.GenerateExplanation(today, model, null));
    }

    [Fact]
    public void History_ClassifiesTrendsOnlyWithSufficientComparableData()
    {
        Assert.Equal(InsightTrendDirection.Insufficient, InsightDashboardText.ClassifyTrend([]));
        Assert.Equal(InsightTrendDirection.Insufficient, InsightDashboardText.ClassifyTrend([10, 10, 10, 10, 10, 10]));
        Assert.Equal(InsightTrendDirection.Insufficient, InsightDashboardText.ClassifyTrend([1, 0, 0, 0, 0, 0, 0]));
        Assert.Equal(InsightTrendDirection.Insufficient, InsightDashboardText.ClassifyTrend([1, 0, 0, 0, 0, 0, 2]));
        Assert.Equal(InsightTrendDirection.Insufficient, InsightDashboardText.ClassifyTrend([1, 1, 1, 0, 0, 0, 0]));
        Assert.Equal(InsightTrendDirection.Insufficient, InsightDashboardText.ClassifyTrend([0, 0, 0, 0, 0, 0, 3]));
        Assert.Equal(InsightTrendDirection.Rising, InsightDashboardText.ClassifyTrend([1, 1, 0, 0, 0, 2, 2]));
        Assert.Equal(InsightTrendDirection.Falling, InsightDashboardText.ClassifyTrend([2, 2, 0, 0, 0, 1, 1]));
        Assert.Equal(InsightTrendDirection.Stable, InsightDashboardText.ClassifyTrend([1, 1, 1, 0, 1, 1, 1]));
        Assert.Equal(InsightTrendDirection.Rising, InsightDashboardText.ClassifyTrend([0, 1, 1, 0, 1, 2, 5]));
        Assert.Equal(InsightTrendDirection.Falling, InsightDashboardText.ClassifyTrend([5, 2, 1, 0, 1, 1, 0]));
    }

    [Fact]
    public void History_FallbackUsesActualCountsAndTrendState()
    {
        var rising = InsightDashboardText.BuildHistoryContext(
            [Activity(1), Activity(1), Activity(0), Activity(0), Activity(0), Activity(2), Activity(2)],
            false, false, true, true, true);
        var falling = InsightDashboardText.BuildHistoryContext(
            [Activity(2), Activity(2), Activity(0), Activity(0), Activity(0), Activity(1), Activity(1)],
            false, false, true, true, true);
        var steady = InsightDashboardText.BuildHistoryContext(
            [Activity(1), Activity(1), Activity(1), Activity(0), Activity(1), Activity(1), Activity(1)],
            false, false, true, true, true);
        var insufficient = InsightDashboardText.BuildHistoryContext(
            [Activity(1), Activity(0), Activity(0), Activity(0), Activity(0), Activity(0), Activity(0)],
            false, false, true, true, true);

        Assert.Contains("higher later in the week", rising.Fallback, StringComparison.Ordinal);
        Assert.Contains("lower later in the week", falling.Fallback, StringComparison.Ordinal);
        Assert.Contains("steady across the week", steady.Fallback, StringComparison.Ordinal);
        Assert.DoesNotContain("higher", insufficient.Fallback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lower", insufficient.Fallback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("steady", insufficient.Fallback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(rising.Fallback, InsightDashboardText.GenerateExplanation(rising, null, null));
        Assert.Equal(insufficient.Fallback, InsightDashboardText.GenerateExplanation(insufficient, null, null));
    }

    [Fact]
    public void ValidateToday_RejectsUnsupportedClaimsAndPlaceholderMismatches()
    {
        var context = InsightDashboardText.BuildTodayContext(
            Snapshot(1, 0, 0),
            [new InsightLearningDayActivity(new DateOnly(2026, 6, 15), 2, 0, 1, 0, 0, 0)],
            false, false, true, true, true);

        Assert.True(context.TryValidateAndDecode("Insight recorded <NEW> new preferences today.", out var resolved));
        Assert.Equal("Insight recorded 3 new preferences today.", resolved);
        Assert.False(context.TryValidateAndDecode("Insight learned that you prefer dark mode.", out _));
        Assert.False(context.TryValidateAndDecode("Insight improved your workflow with <NEW> new preferences.", out _));
        Assert.False(context.TryValidateAndDecode("Insight recorded <UPDATED> existing preferences today.", out _));
        Assert.False(context.TryValidateAndDecode("Insight recorded new preferences today.", out _));
        Assert.False(context.TryValidateAndDecode("Insight recorded <NEW> new preferences <NEW> today.", out _));
        Assert.False(context.TryValidateAndDecode("Insight recorded 3 new preferences today.", out _));
        Assert.False(context.TryValidateAndDecode("Insight recorded <NEW> new preferences by KALE today.", out _));
        Assert.False(context.TryValidateAndDecode("Insight recorded <NEW> new preferences last week.", out _));
        Assert.False(context.TryValidateAndDecode("Insight recorded <NEW> new preferences today. More changes are coming.", out _));

        Assert.False(context.TryValidateAndDecode("Insight established <NEW> new preferences were updated today.", out _));

        var updated = InsightDashboardText.BuildTodayContext(
            Snapshot(1, 0, 0),
            [new InsightLearningDayActivity(new DateOnly(2026, 6, 15), 0, 2, 0, 0, 0, 0)],
            false, false, true, true, true);
        Assert.True(updated.TryValidateAndDecode("Insight updated <UPDATED> existing preferences today.", out var updatedText));
        Assert.Equal("Insight updated 2 existing preferences today.", updatedText);
        Assert.False(updated.TryValidateAndDecode("Insight recorded <NEW> new preferences today.", out _));

        var both = InsightDashboardText.BuildTodayContext(
            Snapshot(1, 0, 0),
            [new InsightLearningDayActivity(new DateOnly(2026, 6, 15), 2, 0, 0, 0, 0, 2)],
            false, false, true, true, true);
        Assert.True(both.TryValidateAndDecode(
            "Insight established <NEW> new preferences and updated <UPDATED> existing preferences today.",
            out var bothText));
        Assert.Equal("Insight established 2 new preferences and updated 2 existing preferences today.", bothText);
        Assert.False(both.TryValidateAndDecode("Insight established <NEW> new preferences today.", out _));

        var singleNew = InsightDashboardText.BuildTodayContext(
            Snapshot(1, 0, 0),
            [new InsightLearningDayActivity(new DateOnly(2026, 6, 15), 1, 0, 0, 0, 0, 0)],
            false, false, true, true, true);
        Assert.False(singleNew.TryValidateAndDecode("Insight recorded <NEW> new preferences today.", out _));
        Assert.True(singleNew.TryValidateAndDecode("Insight recorded <NEW> new preference today.", out var singleText));
        Assert.Equal("Insight recorded 1 new preference today.", singleText);
    }

    [Fact]
    public void ValidateOverview_RequiresGroundedPlaceholdersAndRejectsInventedTrends()
    {
        var both = InsightDashboardText.BuildOverviewContext(
            Snapshot(2, 1, 3), Stats(4), false, false, true, true, true);
        var totalOnly = InsightDashboardText.BuildOverviewContext(
            Snapshot(2, 0, 0), null, false, false, true, true, true);
        var updatesOnly = InsightDashboardText.BuildOverviewContext(
            Snapshot(0, 0, 0), Stats(2), false, false, true, true, true);

        Assert.True(both.TryValidateAndDecode(
            "Insight stores <TOTAL> learned items locally, and KALE has <UPDATES> training updates.",
            out var resolved));
        Assert.Equal("Insight stores 6 learned items locally, and KALE has 4 training updates.", resolved);
        Assert.False(both.TryValidateAndDecode("Insight stores <TOTAL> learned items locally on this device.", out _));
        Assert.False(both.TryValidateAndDecode("Insight stores more than <TOTAL> learned items with <UPDATES> training updates.", out _));
        Assert.False(both.TryValidateAndDecode("Insight stores <TOTAL> learned items today with <UPDATES> training updates.", out _));
        Assert.False(both.TryValidateAndDecode("Insight stores <TOTAL> Quick Actions preferences with <UPDATES> training updates.", out _));
        Assert.False(both.TryValidateAndDecode("Insight stores 6 learned items with 4 training updates.", out _));
        Assert.False(both.TryValidateAndDecode("KALE stores <UPDATES> training updates for <TOTAL> learned items because usage improved.", out _));
        Assert.True(totalOnly.TryValidateAndDecode("Insight stores <TOTAL> learned items locally on this device.", out var totalText));
        Assert.Equal("Insight stores 2 learned items locally on this device.", totalText);
        Assert.False(totalOnly.TryValidateAndDecode("Insight stores <TOTAL> KALE <UPDATES> training updates.", out _));
        Assert.True(updatesOnly.TryValidateAndDecode("KALE stores <UPDATES> training updates locally on this device.", out var updateText));
        Assert.Equal("KALE stores 2 training updates locally on this device.", updateText);

        var empty = InsightDashboardText.BuildOverviewContext(Snapshot(0, 0, 0), null, false, false, true, true, true);
        Assert.True(empty.TryValidateAndDecode("Nothing is stored in Insight learning yet.", out _));
        Assert.False(empty.TryValidateAndDecode("Insight stores <TOTAL> learned items locally.", out _));
    }

    [Fact]
    public void ValidateHistory_RejectsMismatchedTrendsAndUnsupportedClaims()
    {
        var rising = InsightDashboardText.BuildHistoryContext(
            [Activity(1), Activity(1), Activity(0), Activity(0), Activity(0), Activity(2), Activity(2)],
            false, false, true, true, true);
        var insufficient = InsightDashboardText.BuildHistoryContext(
            [Activity(1), Activity(1), Activity(0), Activity(0), Activity(0), Activity(0), Activity(0)],
            false, false, true, true, true);
        var empty = InsightDashboardText.BuildHistoryContext([], false, false, true, true, true);

        Assert.True(rising.TryValidateAndDecode(
            "The last seven days show more activity later in the week, with <TOTAL> changes on <ACTIVE_DAYS> days.",
            out var resolved));
        Assert.Equal("The last seven days show more activity later in the week, with 6 changes on 4 days.", resolved);
        Assert.False(rising.TryValidateAndDecode(
            "Learning changes decreased later in the week: <TOTAL> changes across <ACTIVE_DAYS> days.", out _));
        Assert.False(rising.TryValidateAndDecode(
            "Learning changes improved later in the week: <TOTAL> changes across <ACTIVE_DAYS> days.", out _));
        Assert.False(rising.TryValidateAndDecode(
            "Learning changes increased later in the week: 6 changes across 4 days.", out _));
        Assert.False(rising.TryValidateAndDecode(
            "Insight stored <TOTAL> learning changes across <ACTIVE_DAYS> days.", out _));
        Assert.False(rising.TryValidateAndDecode(
            "Learning changes increased today: <TOTAL> changes across <ACTIVE_DAYS> days.", out _));
        Assert.False(rising.TryValidateAndDecode(
            "Learning changes increased later in the week: <TOTAL> changes on <NEW> days.", out _));
        Assert.False(rising.TryValidateAndDecode(
            "Learning changes increased later in the week: <TOTAL> changes across <ACTIVE_DAYS> days. <TOTAL>", out _));

        Assert.True(insufficient.TryValidateAndDecode(
            "Insight recorded <TOTAL> learning changes across <ACTIVE_DAYS> active days.",
            out var generic));
        Assert.Equal("Insight recorded 2 learning changes across 2 active days.", generic);
        Assert.False(insufficient.TryValidateAndDecode(
            "Learning changes appeared later in the week: <TOTAL> changes across <ACTIVE_DAYS> active days.", out _));
        Assert.False(insufficient.TryValidateAndDecode(
            "Activity was higher later in the week, with <TOTAL> changes across <ACTIVE_DAYS> days.", out _));
        Assert.False(insufficient.TryValidateAndDecode(
            "The last seven days were steady, with <TOTAL> changes on <ACTIVE_DAYS> days.", out _));

        Assert.True(empty.TryValidateAndDecode("No learning changes were recorded in the last seven days.", out _));
        Assert.True(empty.TryValidateAndDecode("No learning changes were recorded.", out _));
        Assert.False(empty.TryValidateAndDecode("Insight recorded <TOTAL> learning changes across <ACTIVE_DAYS> days.", out _));
        Assert.False(empty.TryValidateAndDecode("Insight recorded learning changes today.", out _));
    }

    [Fact]
    public void ValidatePersonalization_RequiresActualCategoriesAndRejectsPersonalClaims()
    {
        var all = InsightDashboardText.BuildPersonalizationContext(
            Snapshot(2, 2, 3), false, false, true, true, true);
        var quickOnly = InsightDashboardText.BuildPersonalizationContext(
            Snapshot(2, 0, 0), false, false, true, true, true);
        var single = InsightDashboardText.BuildPersonalizationContext(
            Snapshot(1, 0, 0), false, false, true, true, true);
        var none = InsightDashboardText.BuildPersonalizationContext(
            Snapshot(0, 0, 0), false, false, true, true, true);

        Assert.True(all.TryValidateAndDecode(
            "Insight has learned <QUICK> Quick Actions preferences, <PALETTE> Command Palette preferences, and <QUERIES> search associations.",
            out var resolved));
        Assert.Equal("Insight has learned 2 Quick Actions preferences, 2 Command Palette preferences, and 3 search associations.", resolved);
        Assert.False(single.TryValidateAndDecode("Insight has learned <QUICK> Quick Actions preferences.", out _));
        Assert.Equal("Insight has learned 1 Quick Actions preference.", single.Fallback);
        Assert.False(all.TryValidateAndDecode("Insight learned that you prefer dark mode.", out _));
        Assert.False(all.TryValidateAndDecode("Insight has learned <QUICK> Quick Actions preferences.", out _));
        Assert.False(all.TryValidateAndDecode(
            "Insight has learned <QUICK> Quick Actions preferences and <PALETTE> Command Palette preferences.", out _));
        Assert.False(all.TryValidateAndDecode(
            "Insight has learned <QUICK> Quick Actions preferences, <PALETTE> Command Palette preferences, and <QUERIES> search queries.",
            out _));
        Assert.False(all.TryValidateAndDecode(
            "Insight has learned 1 Quick Actions preferences, 2 Command Palette preferences, and 3 search associations.", out _));
        Assert.True(quickOnly.TryValidateAndDecode("There are <QUICK> learned Quick Actions preferences.", out var quickText));
        Assert.Equal("There are 2 learned Quick Actions preferences.", quickText);
        Assert.False(quickOnly.TryValidateAndDecode("There are <QUICK> learned search associations.", out _));
        Assert.False(quickOnly.TryValidateAndDecode(
            "Insight has learned <QUICK> Quick Actions preferences and <PALETTE> Command Palette preferences.", out _));
        Assert.True(none.TryValidateAndDecode("No personalized preferences are stored yet.", out _));
        Assert.False(none.TryValidateAndDecode("Insight has learned <QUICK> Quick Actions preferences.", out _));
        Assert.False(none.TryValidateAndDecode("Insight has learned that you prefer Quick Actions.", out _));
    }

    [Fact]
    public void TryGenerateExplanation_ReturnsNullForMissingModelInvalidOutputAndCancellation()
    {
        var context = InsightDashboardText.BuildOverviewContext(
            Snapshot(2, 1, 1), Stats(1), false, false, true, true, true);
        var tiny = KaleTestModels.CreateCharModel([0f, 0f, 0f, 10f, 0f]);
        var options = new KaleGenerationOptions
        {
            Deterministic = true,
            MaxTokens = 24,
            MaxCharacters = 100,
        };

        Assert.Null(InsightDashboardText.TryGenerateExplanation(context, null, options));
        Assert.Null(InsightDashboardText.TryGenerateExplanation(context, tiny, options));
        Assert.Equal(context.Fallback, InsightDashboardText.GenerateExplanation(context, tiny, options));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Null(InsightDashboardText.TryGenerateExplanation(context, tiny, options, cancellation.Token));
        Assert.Equal(context.Fallback, InsightDashboardText.GenerateExplanation(context, tiny, options, cancellation.Token));
    }

    [Fact]
    public async Task Coordinator_CachesGeneratedTextAndInvalidatesWhenKeyChanges()
    {
        var coordinator = new InsightDashboardTextCoordinator();
        var first = new FakeContext { CacheKey = "key-1", Fallback = "Fallback 1." };
        var second = new FakeContext { CacheKey = "key-2", Fallback = "Fallback 2." };
        var firstDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.Equal("Fallback 1.", coordinator.GetOrFallback(first));
        coordinator.Request(first, (context, token) => "Generated 1.", text => firstDone.TrySetResult(text));
        Assert.Equal("Generated 1.", await firstDone.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("Generated 1.", coordinator.GetOrFallback(first));
        Assert.True(coordinator.TryGetCached(InsightExplanationSection.Today, "key-1", out var cached));
        Assert.Equal("Generated 1.", cached);

        Assert.Equal("Fallback 2.", coordinator.GetOrFallback(second));
        coordinator.Request(second, (context, token) => "Generated 2.", text => secondDone.TrySetResult(text));
        Assert.Equal("Generated 2.", await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("Generated 2.", coordinator.GetOrFallback(second));
        Assert.False(coordinator.TryGetCached(InsightExplanationSection.Today, "key-1", out _));
        Assert.True(coordinator.TryGetCached(InsightExplanationSection.Today, "key-2", out _));
    }

    [Fact]
    public async Task Coordinator_CancelsInFlightWorkAndDiscardsStaleResults()
    {
        var coordinator = new InsightDashboardTextCoordinator();
        var first = new FakeContext { CacheKey = "old-key", Fallback = "Old fallback." };
        var second = new FakeContext { CacheKey = "new-key", Fallback = "New fallback." };
        using var firstStarted = new ManualResetEventSlim();
        using var firstGate = new ManualResetEventSlim();
        using var firstCanceled = new ManualResetEventSlim();
        using var firstReturned = new ManualResetEventSlim();
        var firstCallback = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCallback = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        coordinator.Request(first, (context, token) =>
        {
            firstStarted.Set();
            using var registration = token.Register(() => firstCanceled.Set());
            firstGate.Wait(TimeSpan.FromSeconds(5));
            firstReturned.Set();
            return "Stale generated text.";
        }, text => firstCallback.TrySetResult(text));
        Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));

        coordinator.Request(second, (context, token) => "Fresh generated text.", text => secondCallback.TrySetResult(text));
        Assert.True(firstCanceled.Wait(TimeSpan.FromSeconds(5)));
        firstGate.Set();
        Assert.True(firstReturned.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal("Fresh generated text.", await secondCallback.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(50);
        Assert.False(firstCallback.Task.IsCompleted);
        Assert.Equal("Fresh generated text.", coordinator.GetOrFallback(second));
        Assert.False(coordinator.TryGetCached(InsightExplanationSection.Today, "old-key", out _));
    }

    [Fact]
    public void Coordinator_CancelAllSuppressesCompletionAndClearsCache()
    {
        var coordinator = new InsightDashboardTextCoordinator();
        var context = new FakeContext { CacheKey = "cancel-key", Fallback = "Cancel fallback." };
        using var started = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        var callback = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        coordinator.Request(context, (item, token) =>
        {
            started.Set();
            gate.Wait(TimeSpan.FromSeconds(5));
            returned.Set();
            return "Too late.";
        }, text => callback.TrySetResult(text));
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        coordinator.CancelAll();
        gate.Set();
        Assert.True(returned.Wait(TimeSpan.FromSeconds(5)));
        Thread.Sleep(100);

        Assert.False(callback.Task.IsCompleted);
        Assert.False(coordinator.TryGetCached(InsightExplanationSection.Today, "cancel-key", out _));
        Assert.Equal("Cancel fallback.", coordinator.GetOrFallback(context));
    }

    [Fact]
    public async Task Coordinator_UsesFallbackForFailedOrEmptyGeneration()
    {
        var coordinator = new InsightDashboardTextCoordinator();
        var failing = new FakeContext { CacheKey = "fail", Fallback = "Failure fallback." };
        var empty = new FakeContext { CacheKey = "empty", Fallback = "Empty fallback.", Section = InsightExplanationSection.Overview };
        var failedDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var emptyDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        coordinator.Request(failing, (context, token) => throw new InvalidOperationException("boom"), text => failedDone.TrySetResult(text));
        coordinator.Request(empty, (context, token) => null, text => emptyDone.TrySetResult(text));

        Assert.Equal("Failure fallback.", await failedDone.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("Empty fallback.", await emptyDone.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("Failure fallback.", coordinator.GetOrFallback(failing));
        Assert.Equal("Empty fallback.", coordinator.GetOrFallback(empty));
        Assert.False(coordinator.TryGetCached(InsightExplanationSection.Today, "fail", out _));
        Assert.False(coordinator.TryGetCached(InsightExplanationSection.Overview, "empty", out _));
    }

    [Fact]
    public void Coordinator_DoesNotRunGeneratorWhenContextDisallowsGeneration()
    {
        var coordinator = new InsightDashboardTextCoordinator();
        var context = new FakeContext { CanGenerate = false, Fallback = "Paused fallback." };
        var calls = 0;
        string? callbackText = null;

        coordinator.Request(context, (item, token) =>
        {
            Interlocked.Increment(ref calls);
            return "Should not run.";
        }, text => callbackText = text);

        Assert.Equal(0, calls);
        Assert.Equal("Paused fallback.", callbackText);
        Assert.Equal("Paused fallback.", coordinator.GetOrFallback(context));
        Assert.False(coordinator.TryGetCached(InsightExplanationSection.Today, context.CacheKey, out _));
    }

    [Fact]
    public async Task Coordinator_DeduplicatesAnInFlightRequestWithTheSameKey()
    {
        var coordinator = new InsightDashboardTextCoordinator();
        var context = new FakeContext { CacheKey = "same-key", Fallback = "Fallback." };
        using var started = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        var calls = 0;
        var callbacks = 0;
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        coordinator.Request(context, (item, token) =>
        {
            Interlocked.Increment(ref calls);
            started.Set();
            gate.Wait(TimeSpan.FromSeconds(5));
            return "One result.";
        }, text =>
        {
            Interlocked.Increment(ref callbacks);
            done.TrySetResult(text);
        });
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        coordinator.Request(context, (item, token) =>
        {
            Interlocked.Increment(ref calls);
            return "Second result.";
        }, text =>
        {
            Interlocked.Increment(ref callbacks);
            done.TrySetResult(text);
        });
        gate.Set();

        Assert.Equal("One result.", await done.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, calls);
        Assert.Equal(1, callbacks);
        Assert.Equal("One result.", coordinator.GetOrFallback(context));
    }
}
