// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

internal enum GitHubApiHealth
{
    Operational,
    DegradedPerformance,
    PartialOutage,
    MajorOutage,
    Unmapped,
}

internal sealed record GitHubStatusComponent(string ComponentId, string ComponentName, string BannerId);

internal static class GitHubApiStatus
{
    internal const string ComponentsUrl = "https://www.githubstatus.com/api/v2/components.json";
    internal const string StatusPageUrl = "https://www.githubstatus.com/";
    internal const string BannerButtonText = "View GitHub Status";
    internal const string BannerType = "Banner-Crit";

    internal const string ApiRequestsComponentId = "brv1bkgrwx7q";
    internal const string ApiRequestsComponentName = "API Requests";
    internal const string ApiRequestsBannerId = "github-api-requests-status";

    internal const string GitOperationsComponentId = "8l4ygp009s5s";
    internal const string GitOperationsComponentName = "Git Operations";
    internal const string GitOperationsBannerId = "github-git-operations-status";

    internal static GitHubStatusComponent ApiRequests { get; } =
        new(ApiRequestsComponentId, ApiRequestsComponentName, ApiRequestsBannerId);

    internal static GitHubStatusComponent GitOperations { get; } =
        new(GitOperationsComponentId, GitOperationsComponentName, GitOperationsBannerId);

    internal static bool TryReadComponentHealths(
        string? json,
        out GitHubApiHealth? apiRequests,
        out GitHubApiHealth? gitOperations)
    {
        apiRequests = null;
        gitOperations = null;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("components", out var components) ||
                components.ValueKind != JsonValueKind.Array)
                return false;

            foreach (var component in components.EnumerateArray())
            {
                if (component.ValueKind != JsonValueKind.Object)
                    continue;
                if (IsComponent(component, ApiRequests))
                {
                    apiRequests ??= ReadHealth(component);
                }
                else if (IsComponent(component, GitOperations))
                {
                    gitOperations ??= ReadHealth(component);
                }
            }
        }

        return true;
    }

    internal static GitHubApiHealth Classify(string? reportedStatus) =>
        reportedStatus?.Trim().ToLowerInvariant() switch
        {
            "operational" => GitHubApiHealth.Operational,
            "degraded_performance" => GitHubApiHealth.DegradedPerformance,
            "partial_outage" => GitHubApiHealth.PartialOutage,
            "major_outage" => GitHubApiHealth.MajorOutage,
            _ => GitHubApiHealth.Unmapped,
        };

    internal static NewsItem? CreateBanner(GitHubStatusComponent component, GitHubApiHealth health)
    {
        if (Describe(component, health) is not { } text)
            return null;

        return new NewsItem
        {
            Title = text.Title,
            Body = text.Body,
            Type = BannerType,
            Id = component.BannerId,
            ButtonText = BannerButtonText,
            ButtonLink = StatusPageUrl,
        };
    }

    internal static (string Title, string Body)? Describe(GitHubStatusComponent component, GitHubApiHealth health) =>
        string.Equals(component.BannerId, GitOperationsBannerId, StringComparison.Ordinal)
            ? DescribeGitOperations(health)
            : string.Equals(component.BannerId, ApiRequestsBannerId, StringComparison.Ordinal)
                ? DescribeApiRequests(health)
                : null;

    internal static bool SyncActiveBanners(ObservableCollection<NewsItem> activeBanners, string bannerId, NewsItem? banner)
    {
        var existingIndex = -1;
        for (var index = 0; index < activeBanners.Count; index++)
        {
            if (!string.Equals(activeBanners[index].Id, bannerId, StringComparison.Ordinal))
                continue;
            existingIndex = index;
            break;
        }

        if (banner is null)
        {
            if (existingIndex < 0)
                return false;
            activeBanners.RemoveAt(existingIndex);
            return true;
        }

        if (existingIndex < 0)
        {
            activeBanners.Insert(0, banner);
            return true;
        }

        var existing = activeBanners[existingIndex];
        if (string.Equals(existing.Title, banner.Title, StringComparison.Ordinal) &&
            string.Equals(existing.Body, banner.Body, StringComparison.Ordinal) &&
            string.Equals(existing.Type, banner.Type, StringComparison.Ordinal) &&
            string.Equals(existing.ButtonText, banner.ButtonText, StringComparison.Ordinal) &&
            string.Equals(existing.ButtonLink, banner.ButtonLink, StringComparison.Ordinal))
            return false;

        activeBanners[existingIndex] = banner;
        return true;
    }

    private static (string Title, string Body)? DescribeApiRequests(GitHubApiHealth health) => health switch
    {
        GitHubApiHealth.Operational => null,
        GitHubApiHealth.DegradedPerformance => (
            "GitHub API Requests Degraded",
            "GitHub API Requests is experiencing degraded performance. Kodo's Marketplace and live panels may respond slowly or experience intermittent issues."),
        GitHubApiHealth.PartialOutage => (
            "GitHub API Requests Partial Outage",
            "GitHub API Requests is experiencing a partial outage. Some Kodo Marketplace and live panel functionality may be unavailable."),
        GitHubApiHealth.MajorOutage => (
            "GitHub API Requests Major Outage",
            "GitHub API Requests is experiencing a major outage. Kodo's Marketplace and live panels may be significantly affected or unavailable."),
        _ => (
            "GitHub API Requests Issue",
            "GitHub API Requests is reporting an issue. Kodo's Marketplace and live panels may be affected."),
    };

    private static (string Title, string Body)? DescribeGitOperations(GitHubApiHealth health) => health switch
    {
        GitHubApiHealth.Operational => null,
        GitHubApiHealth.DegradedPerformance => (
            "Git Source Control Degraded",
            "GitHub Git Operations is experiencing degraded performance. Kodo's Git Source Control may experience slower push, pull, and fetch operations when working with GitHub repositories."),
        GitHubApiHealth.PartialOutage => (
            "Git Source Control Partial Outage",
            "GitHub Git Operations is experiencing a partial outage. Some push, pull, and fetch operations in Kodo's Git Source Control may fail when working with GitHub repositories."),
        GitHubApiHealth.MajorOutage => (
            "Git Source Control Major Outage",
            "GitHub Git Operations is experiencing a major outage. Push, pull, and fetch operations in Kodo's Git Source Control may be significantly affected or unavailable when working with GitHub repositories."),
        _ => (
            "Git Source Control Status Warning",
            "GitHub Git Operations is reporting an unexpected service status. Kodo's Git Source Control may experience issues when working with GitHub repositories."),
    };

    private static bool IsComponent(JsonElement component, GitHubStatusComponent definition) =>
        MatchesString(component, "id", definition.ComponentId) ||
        MatchesString(component, "name", definition.ComponentName);

    private static GitHubApiHealth? ReadHealth(JsonElement component)
    {
        if (!component.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String)
            return null;
        var reported = status.GetString();
        if (string.IsNullOrWhiteSpace(reported))
            return null;
        return Classify(reported);
    }

    private static bool MatchesString(JsonElement element, string propertyName, string expected)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
            return false;
        return string.Equals(value.GetString()?.Trim(), expected, StringComparison.Ordinal);
    }
}

internal sealed class GitHubApiStatusMonitor : IDisposable
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private readonly Action<GitHubStatusComponent, NewsItem?> _applyBanner;
    private readonly Func<CancellationToken, Task<string?>> _fetchStatusJson;
    private readonly CancellationTokenSource _cancellation = new();
    private Task? _pollingTask;
    private DateTime? _lastSuccessfulCheckUtc;
    private bool _hasReportedFailure;
    private bool _disposed;

    internal GitHubApiStatusMonitor(HttpClient httpClient, Action<GitHubStatusComponent, NewsItem?> applyBanner)
        : this(applyBanner, cancellationToken => FetchStatusJsonAsync(httpClient, cancellationToken))
    {
    }

    internal GitHubApiStatusMonitor(
        Action<GitHubStatusComponent, NewsItem?> applyBanner,
        Func<CancellationToken, Task<string?>> fetchStatusJson)
    {
        _applyBanner = applyBanner;
        _fetchStatusJson = fetchStatusJson;
    }

    internal void Start()
    {
        if (_disposed || _pollingTask is not null)
            return;
        _pollingTask = PollAsync(_cancellation.Token);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _cancellation.Cancel(); } catch (ObjectDisposedException) { }
        _cancellation.Dispose();
    }

    internal async Task CheckOnceAsync(CancellationToken cancellationToken)
    {
        string? json;
        try
        {
            json = await _fetchStatusJson(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            var timedOut = ex is OperationCanceledException;
            ReportFailure(timedOut ? "the request timed out" : "the request failed", timedOut ? null : ex);
            return;
        }

        if (cancellationToken.IsCancellationRequested)
            return;

        if (json is null)
        {
            ReportFailure("the status endpoint did not return a successful response");
            return;
        }

        if (!GitHubApiStatus.TryReadComponentHealths(json, out var apiRequests, out var gitOperations))
        {
            ReportFailure("the response could not be read");
            return;
        }

        if (apiRequests is null && gitOperations is null)
        {
            ReportFailure("the response did not contain a readable monitored component");
            return;
        }

        _lastSuccessfulCheckUtc = DateTime.UtcNow;
        _hasReportedFailure = false;

        ApplyBanner(GitHubApiStatus.ApiRequests, apiRequests);
        ApplyBanner(GitHubApiStatus.GitOperations, gitOperations);
    }

    private static async Task<string?> FetchStatusJsonAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, GitHubApiStatus.ComponentsUrl);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
    }

    private void ApplyBanner(GitHubStatusComponent component, GitHubApiHealth? health)
    {
        if (health is not { } value)
            return;

        try
        {
            _applyBanner(component, GitHubApiStatus.CreateBanner(component, value));
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"GitHub status banner update failed for {component.ComponentName}.", ex);
        }
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await CheckOnceAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private void ReportFailure(string reason, Exception? exception = null)
    {
        if (_hasReportedFailure)
            return;
        _hasReportedFailure = true;
        var staleSince = _lastSuccessfulCheckUtc is { } lastSuccessful
            ? $" Last successful check was {Math.Max(0, (int)(DateTime.UtcNow - lastSuccessful).TotalMinutes)} minutes ago."
            : string.Empty;
        KodoDiagnostics.LogDebug($"GitHub status check failed: {reason}.{staleSince}", exception);
    }
}
