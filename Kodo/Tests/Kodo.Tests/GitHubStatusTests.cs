// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

public sealed class GitHubApiStatusTests
{
    private const string ApiRequestsId = "brv1bkgrwx7q";
    private const string ApiRequestsName = "API Requests";
    private const string GitOperationsId = "8l4ygp009s5s";
    private const string GitOperationsName = "Git Operations";

    [Fact]
    public void PollInterval_IsTwoMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), GitHubApiStatusMonitor.PollInterval);
    }

    [Fact]
    public void BannerIds_AreDistinct()
    {
        Assert.NotEqual(GitHubApiStatus.ApiRequestsBannerId, GitHubApiStatus.GitOperationsBannerId);
        Assert.NotEqual(GitHubApiStatus.ApiRequestsComponentId, GitHubApiStatus.GitOperationsComponentId);
    }

    [Fact]
    public void TryReadComponentHealths_ReadsBothOperationalComponents()
    {
        var json = ComponentsJson(
            (GitOperationsId, GitOperationsName, "operational"),
            ("kr09ddfgbfsf", "Issues", "major_outage"),
            (ApiRequestsId, ApiRequestsName, "operational"));

        Assert.True(GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations));
        Assert.Equal(GitHubApiHealth.Operational, apiRequests);
        Assert.Equal(GitHubApiHealth.Operational, gitOperations);
    }

    [Fact]
    public void TryReadComponentHealths_IsIndependentOfComponentOrder()
    {
        var json = ComponentsJson(
            (ApiRequestsId, ApiRequestsName, "major_outage"),
            (GitOperationsId, GitOperationsName, "degraded_performance"));

        Assert.True(GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations));
        Assert.Equal(GitHubApiHealth.MajorOutage, apiRequests);
        Assert.Equal(GitHubApiHealth.DegradedPerformance, gitOperations);
    }

    [Fact]
    public void TryReadComponentHealths_MatchesStableIdsWhenNamesChange()
    {
        var json = ComponentsJson(
            (ApiRequestsId, "API Requests (renamed)", "partial_outage"),
            (GitOperationsId, "Git Operations (renamed)", "major_outage"));

        Assert.True(GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations));
        Assert.Equal(GitHubApiHealth.PartialOutage, apiRequests);
        Assert.Equal(GitHubApiHealth.MajorOutage, gitOperations);
    }

    [Fact]
    public void TryReadComponentHealths_FallsBackToComponentNames()
    {
        var json = ComponentsJson(
            ("renamed-api-id", ApiRequestsName, "degraded_performance"),
            ("renamed-git-id", GitOperationsName, "partial_outage"));

        Assert.True(GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations));
        Assert.Equal(GitHubApiHealth.DegradedPerformance, apiRequests);
        Assert.Equal(GitHubApiHealth.PartialOutage, gitOperations);
    }

    [Fact]
    public void TryReadComponentHealths_LeavesMissingComponentUnknown()
    {
        var json = ComponentsJson((ApiRequestsId, ApiRequestsName, "degraded_performance"), ("kr09ddfgbfsf", "Issues", "major_outage"));

        Assert.True(GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations));
        Assert.Equal(GitHubApiHealth.DegradedPerformance, apiRequests);
        Assert.Null(gitOperations);
    }

    [Fact]
    public void TryReadComponentHealths_IgnoresUnrelatedComponents()
    {
        var json = ComponentsJson(("vg70hn9s2tyj", "Pages", "major_outage"), ("kr09ddfgbfsf", "Issues", "partial_outage"));

        Assert.True(GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations));
        Assert.Null(apiRequests);
        Assert.Null(gitOperations);
    }

    [Fact]
    public void TryReadComponentHealths_DoesNotTreatUnreadableStatusAsOutage()
    {
        var json = "{\"components\":[" +
                   "{\"id\":\"" + ApiRequestsId + "\",\"name\":\"API Requests\"}," +
                   "{\"id\":\"" + GitOperationsId + "\",\"name\":\"Git Operations\",\"status\":42}]}";

        Assert.True(GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations));
        Assert.Null(apiRequests);
        Assert.Null(gitOperations);
    }

    [Fact]
    public void TryReadComponentHealths_RejectsMalformedJson()
    {
        Assert.False(GitHubApiStatus.TryReadComponentHealths("{ not json", out _, out _));
        Assert.False(GitHubApiStatus.TryReadComponentHealths(string.Empty, out _, out _));
        Assert.False(GitHubApiStatus.TryReadComponentHealths(null, out _, out _));
    }

    [Fact]
    public void TryReadComponentHealths_RejectsUnexpectedShapes()
    {
        Assert.False(GitHubApiStatus.TryReadComponentHealths("{\"components\":{}}", out _, out _));
        Assert.False(GitHubApiStatus.TryReadComponentHealths("[]", out _, out _));
        Assert.False(GitHubApiStatus.TryReadComponentHealths("{\"page\":{}}", out _, out _));
    }

    [Fact]
    public void Classify_MapsKnownStatusesAndFallsBackToUnmapped()
    {
        Assert.Equal(GitHubApiHealth.Operational, GitHubApiStatus.Classify("operational"));
        Assert.Equal(GitHubApiHealth.DegradedPerformance, GitHubApiStatus.Classify(" DEGRADED_PERFORMANCE "));
        Assert.Equal(GitHubApiHealth.PartialOutage, GitHubApiStatus.Classify("partial_outage"));
        Assert.Equal(GitHubApiHealth.MajorOutage, GitHubApiStatus.Classify("major_outage"));
        Assert.Equal(GitHubApiHealth.Unmapped, GitHubApiStatus.Classify("under_maintenance"));
        Assert.Equal(GitHubApiHealth.Unmapped, GitHubApiStatus.Classify("something_new"));
        Assert.Equal(GitHubApiHealth.Unmapped, GitHubApiStatus.Classify(string.Empty));
        Assert.Equal(GitHubApiHealth.Unmapped, GitHubApiStatus.Classify(null));
    }

    [Theory]
    [InlineData("degraded_performance", "Git Source Control Degraded",
        "GitHub Git Operations is experiencing degraded performance. Kodo's Git Source Control may experience slower push, pull, and fetch operations when working with GitHub repositories.")]
    [InlineData("partial_outage", "Git Source Control Partial Outage",
        "GitHub Git Operations is experiencing a partial outage. Some push, pull, and fetch operations in Kodo's Git Source Control may fail when working with GitHub repositories.")]
    [InlineData("major_outage", "Git Source Control Major Outage",
        "GitHub Git Operations is experiencing a major outage. Push, pull, and fetch operations in Kodo's Git Source Control may be significantly affected or unavailable when working with GitHub repositories.")]
    [InlineData("under_maintenance", "Git Source Control Status Warning",
        "GitHub Git Operations is reporting an unexpected service status. Kodo's Git Source Control may experience issues when working with GitHub repositories.")]
    [InlineData("something_new", "Git Source Control Status Warning",
        "GitHub Git Operations is reporting an unexpected service status. Kodo's Git Source Control may experience issues when working with GitHub repositories.")]
    public void CreateBanner_UsesGitSourceControlText(string reportedStatus, string title, string body)
    {
        var banner = GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiStatus.Classify(reportedStatus));

        Assert.NotNull(banner);
        Assert.Equal(title, banner!.Title);
        Assert.Equal(body, banner.Body);
        Assert.Contains("Git Source Control", banner.Body, StringComparison.Ordinal);
        Assert.Equal("Banner-Crit", banner.Type);
        Assert.True(banner.IsCriticalBanner);
        Assert.False(banner.ShowCloseButton);
        Assert.Equal(GitHubApiStatus.GitOperationsBannerId, banner.Id);
        Assert.Equal("View GitHub Status", banner.ButtonText);
        Assert.Equal("https://www.githubstatus.com/", banner.ButtonLink);
        Assert.True(banner.HasButton);
    }

    [Theory]
    [InlineData("degraded_performance", "GitHub API Requests Degraded",
        "GitHub API Requests is experiencing degraded performance. Kodo's Marketplace and live panels may respond slowly or experience intermittent issues.")]
    [InlineData("partial_outage", "GitHub API Requests Partial Outage",
        "GitHub API Requests is experiencing a partial outage. Some Kodo Marketplace and live panel functionality may be unavailable.")]
    [InlineData("major_outage", "GitHub API Requests Major Outage",
        "GitHub API Requests is experiencing a major outage. Kodo's Marketplace and live panels may be significantly affected or unavailable.")]
    [InlineData("under_maintenance", "GitHub API Requests Issue",
        "GitHub API Requests is reporting an issue. Kodo's Marketplace and live panels may be affected.")]
    public void CreateBanner_KeepsApiRequestsText(string reportedStatus, string title, string body)
    {
        var banner = GitHubApiStatus.CreateBanner(GitHubApiStatus.ApiRequests, GitHubApiStatus.Classify(reportedStatus));

        Assert.NotNull(banner);
        Assert.Equal(title, banner!.Title);
        Assert.Equal(body, banner.Body);
        Assert.Equal(GitHubApiStatus.ApiRequestsBannerId, banner.Id);
    }

    [Fact]
    public void CreateBanner_ReturnsNothingWhenOperational()
    {
        Assert.Null(GitHubApiStatus.CreateBanner(GitHubApiStatus.ApiRequests, GitHubApiHealth.Operational));
        Assert.Null(GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.Operational));
    }

    [Fact]
    public void SyncActiveBanners_InsertsBothComponentsWithoutTouchingAnnouncements()
    {
        var announcement = new NewsItem { Title = "Maintenance", Body = "Window tonight", Type = "Banner", Id = "maintenance" };
        var banners = new ObservableCollection<NewsItem> { announcement };
        var apiOutage = GitHubApiStatus.CreateBanner(GitHubApiStatus.ApiRequests, GitHubApiHealth.DegradedPerformance);
        var gitOutage = GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.MajorOutage);

        Assert.True(GitHubApiStatus.SyncActiveBanners(banners, GitHubApiStatus.ApiRequestsBannerId, apiOutage));
        Assert.True(GitHubApiStatus.SyncActiveBanners(banners, GitHubApiStatus.GitOperationsBannerId, gitOutage));

        Assert.Equal(3, banners.Count);
        Assert.Contains(banners, item => ReferenceEquals(item, apiOutage));
        Assert.Contains(banners, item => ReferenceEquals(item, gitOutage));
        Assert.Same(announcement, banners[2]);
    }

    [Fact]
    public void SyncActiveBanners_DoesNotRewriteUnchangedBanner()
    {
        var banners = new ObservableCollection<NewsItem>();
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.DegradedPerformance)));
        var inserted = banners[0];

        Assert.False(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.DegradedPerformance)));

        Assert.Single(banners);
        Assert.Same(inserted, banners[0]);
    }

    [Fact]
    public void SyncActiveBanners_UpdatesGitOperationsSeverityInPlace()
    {
        var banners = new ObservableCollection<NewsItem>();
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.DegradedPerformance)));

        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.PartialOutage)));
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.MajorOutage)));

        Assert.Single(banners);
        Assert.Equal("Git Source Control Major Outage", banners[0].Title);
        Assert.Equal(GitHubApiStatus.GitOperationsBannerId, banners[0].Id);
    }

    [Fact]
    public void SyncActiveBanners_GitRecoveryLeavesApiRequestsBanner()
    {
        var banners = new ObservableCollection<NewsItem>();
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.ApiRequestsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.ApiRequests, GitHubApiHealth.PartialOutage)));
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.MajorOutage)));

        Assert.True(GitHubApiStatus.SyncActiveBanners(banners, GitHubApiStatus.GitOperationsBannerId, null));

        Assert.Single(banners);
        Assert.Equal(GitHubApiStatus.ApiRequestsBannerId, banners[0].Id);
    }

    [Fact]
    public void SyncActiveBanners_ApiRecoveryLeavesGitOperationsBanner()
    {
        var banners = new ObservableCollection<NewsItem>();
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.ApiRequestsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.ApiRequests, GitHubApiHealth.DegradedPerformance)));
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.DegradedPerformance)));

        Assert.True(GitHubApiStatus.SyncActiveBanners(banners, GitHubApiStatus.ApiRequestsBannerId, null));

        Assert.Single(banners);
        Assert.Equal(GitHubApiStatus.GitOperationsBannerId, banners[0].Id);
    }

    [Fact]
    public void SyncActiveBanners_RemovesOnlyTheRequestedBanner()
    {
        var announcement = new NewsItem { Title = "Release", Body = "Notes", Type = "Banner-Crit", Id = "release" };
        var lookalike = new NewsItem { Title = "Git Source Control Major Outage", Body = "Announcement text", Type = "Banner-Crit", Id = "lookalike" };
        var banners = new ObservableCollection<NewsItem> { announcement, lookalike };

        Assert.False(GitHubApiStatus.SyncActiveBanners(banners, GitHubApiStatus.GitOperationsBannerId, null));
        Assert.Equal(2, banners.Count);
    }

    [Fact]
    public void SyncActiveBanners_SupportsRepeatedGitOperationsCycles()
    {
        var banners = new ObservableCollection<NewsItem>();
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.PartialOutage)));
        Assert.True(GitHubApiStatus.SyncActiveBanners(banners, GitHubApiStatus.GitOperationsBannerId, null));
        Assert.Empty(banners);

        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.DegradedPerformance)));
        Assert.Single(banners);
        Assert.Equal("Git Source Control Degraded", banners[0].Title);
    }

    [Fact]
    public void SyncActiveBanners_RestoresBothBannersAfterAnnouncementRefresh()
    {
        var banners = new ObservableCollection<NewsItem>();
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.ApiRequestsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.ApiRequests, GitHubApiHealth.PartialOutage)));
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.PartialOutage)));

        banners.Clear();

        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.ApiRequestsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.ApiRequests, GitHubApiHealth.PartialOutage)));
        Assert.True(GitHubApiStatus.SyncActiveBanners(
            banners,
            GitHubApiStatus.GitOperationsBannerId,
            GitHubApiStatus.CreateBanner(GitHubApiStatus.GitOperations, GitHubApiHealth.PartialOutage)));

        Assert.Equal(2, banners.Count);
    }

    [Fact]
    public async Task CheckOnce_AppliesBothComponentBannersFromOneResponse()
    {
        var json = ComponentsJson(
            (GitOperationsId, GitOperationsName, "major_outage"),
            (ApiRequestsId, ApiRequestsName, "degraded_performance"));
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => Task.FromResult<string?>(json));

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Equal(2, applied.Count);
        Assert.Equal(GitHubApiStatus.ApiRequests, applied[0].Component);
        Assert.Equal("GitHub API Requests Degraded", applied[0].Banner?.Title);
        Assert.Equal(GitHubApiStatus.GitOperations, applied[1].Component);
        Assert.Equal("Git Source Control Major Outage", applied[1].Banner?.Title);
    }

    [Fact]
    public async Task CheckOnce_KeepsConfirmedOutageThroughFailedRequest()
    {
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => Task.FromResult<string?>(null));

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Empty(applied);
    }

    [Fact]
    public async Task CheckOnce_DoesNotReportOnRequestException()
    {
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => throw new HttpRequestException("offline"));

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Empty(applied);
    }

    [Fact]
    public async Task CheckOnce_DoesNotReportOnTimeout()
    {
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => throw new OperationCanceledException());

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Empty(applied);
    }

    [Fact]
    public async Task CheckOnce_DoesNotReportOnMalformedJson()
    {
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => Task.FromResult<string?>("{ not json"));

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Empty(applied);
    }

    [Fact]
    public async Task CheckOnce_DoesNotReportWhenComponentsAreMissing()
    {
        var json = ComponentsJson(("kr09ddfgbfsf", "Issues", "major_outage"));
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => Task.FromResult<string?>(json));

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Empty(applied);
    }

    [Fact]
    public async Task CheckOnce_AppliesReadableComponentWhenOtherIsMissing()
    {
        var json = ComponentsJson((GitOperationsId, GitOperationsName, "partial_outage"));
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => Task.FromResult<string?>(json));

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Single(applied);
        Assert.Equal(GitHubApiStatus.GitOperations, applied[0].Component);
    }

    [Fact]
    public async Task CheckOnce_ContinuesAfterOneBannerUpdateFails()
    {
        var applied = new List<GitHubStatusComponent>();
        var json = ComponentsJson(
            (GitOperationsId, GitOperationsName, "major_outage"),
            (ApiRequestsId, ApiRequestsName, "degraded_performance"));
        using var monitor = new GitHubApiStatusMonitor(
            (component, _) =>
            {
                if (component == GitHubApiStatus.ApiRequests)
                    throw new InvalidOperationException("banner failed");
                applied.Add(component);
            },
            _ => Task.FromResult<string?>(json));

        await monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Single(applied);
        Assert.Equal(GitHubApiStatus.GitOperations, applied[0]);
    }

    [Fact]
    public async Task CheckOnce_IgnoresCancelledCheck()
    {
        var json = ComponentsJson(
            (GitOperationsId, GitOperationsName, "major_outage"),
            (ApiRequestsId, ApiRequestsName, "major_outage"));
        var applied = new List<(GitHubStatusComponent Component, NewsItem? Banner)>();
        using var monitor = new GitHubApiStatusMonitor(
            (component, banner) => applied.Add((component, banner)),
            _ => Task.FromResult<string?>(json));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await monitor.CheckOnceAsync(cancellation.Token);

        Assert.Empty(applied);
    }

    [Fact]
    public async Task Dispose_PreventsFurtherPolling()
    {
        var fetches = 0;
        var monitor = new GitHubApiStatusMonitor(
            (_, _) => { },
            _ =>
            {
                fetches++;
                return Task.FromResult<string?>(null);
            });

        monitor.Dispose();
        monitor.Start();
        await Task.Delay(50);

        Assert.Equal(0, fetches);
    }

    [Fact]
    public async Task Start_DisposeWhilePollingDoesNotApplyBanner()
    {
        var applied = 0;
        var json = ComponentsJson(
            (GitOperationsId, GitOperationsName, "major_outage"),
            (ApiRequestsId, ApiRequestsName, "major_outage"));
        var monitor = new GitHubApiStatusMonitor(
            (_, _) => applied++,
            async cancellationToken =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(120), cancellationToken);
                return json;
            });

        monitor.Start();
        monitor.Dispose();
        await Task.Delay(250);

        Assert.Equal(0, applied);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var monitor = new GitHubApiStatusMonitor(
            (_, _) => { },
            _ => Task.FromResult<string?>(null));

        monitor.Dispose();
        monitor.Dispose();
    }

    private static string ComponentsJson(params (string Id, string Name, string Status)[] components)
    {
        var builder = new StringBuilder("{\"page\":{\"id\":\"kctbh9vrtdwd\",\"name\":\"GitHub\"},\"components\":[");
        for (var index = 0; index < components.Length; index++)
        {
            if (index > 0)
                builder.Append(',');
            builder.Append("{\"id\":\"")
                   .Append(components[index].Id)
                   .Append("\",\"name\":\"")
                   .Append(components[index].Name)
                   .Append("\",\"status\":\"")
                   .Append(components[index].Status)
                   .Append("\"}");
        }
        builder.Append("]}");
        return builder.ToString();
    }
}
