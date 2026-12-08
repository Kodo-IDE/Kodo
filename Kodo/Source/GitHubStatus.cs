// Licensed under the GNU GPL-v3.0
using Avalonia.Interactivity;
using Avalonia.Threading;
using Kodo.Models;
using System;
using System.Collections.Generic;

namespace Kodo;

public partial class MainWindow
{
    private GitHubApiStatusMonitor? _githubStatusMonitor;
    private readonly Dictionary<string, NewsItem> _githubStatusBanners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _dismissedGitHubStatusBanners = new(StringComparer.Ordinal);

    private void StartGitHubStatusMonitor()
    {
        if (_githubStatusMonitor is not null)
            return;

        _githubStatusMonitor = new GitHubApiStatusMonitor(MarketplaceHttpClient, ApplyGitHubStatusBanner);
        _githubStatusMonitor.Start();
    }

    private void StopGitHubStatusMonitor()
    {
        _githubStatusMonitor?.Dispose();
        _githubStatusMonitor = null;
    }

    private void ApplyGitHubStatusBanner(GitHubStatusComponent component, NewsItem? banner)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyGitHubStatusBanner(component, banner));
            return;
        }

        ApplyGitHubStatusBannerOnUiThread(component.BannerId, banner);
    }

    private void ApplyGitHubStatusBannerOnUiThread(string bannerId, NewsItem? banner)
    {
        if (banner is null)
        {
            _githubStatusBanners.Remove(bannerId);
            _dismissedGitHubStatusBanners.Remove(bannerId);
        }
        else
        {
            _githubStatusBanners[bannerId] = banner;
        }

        RaiseGitHubStatusProperties();

        if (GitHubApiStatus.SyncActiveBanners(ActiveNewsBanners, bannerId, ActiveGitHubStatusBanner(bannerId)))
            OnPropertyChanged(nameof(HasActiveNewsBanners));
    }

    private void RaiseGitHubStatusProperties() =>
        RaiseMany(nameof(HasGitOperationsOutage), nameof(GitOperationsOutageTitle), nameof(GitOperationsOutageBody),
            nameof(HasApiRequestsOutage), nameof(ApiRequestsOutageTitle), nameof(ApiRequestsOutageBody));

    internal void DismissGitHubStatusBanner(string bannerId)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => DismissGitHubStatusBanner(bannerId));
            return;
        }

        if (_githubStatusBanners.TryGetValue(bannerId, out var banner))
            _dismissedGitHubStatusBanners[bannerId] = banner.Title;

        if (GitHubApiStatus.SyncActiveBanners(ActiveNewsBanners, bannerId, ActiveGitHubStatusBanner(bannerId)))
            OnPropertyChanged(nameof(HasActiveNewsBanners));

        RaiseGitHubStatusProperties();
    }

    private static bool IsGitHubStatusBanner(NewsItem item) =>
        string.Equals(item.Id, GitHubApiStatus.GitOperationsBannerId, StringComparison.Ordinal) ||
        string.Equals(item.Id, GitHubApiStatus.ApiRequestsBannerId, StringComparison.Ordinal);

    public bool HasGitOperationsOutage => ActiveGitHubStatusBanner(GitHubApiStatus.GitOperationsBannerId) is not null;

    public bool HasApiRequestsOutage => ActiveGitHubStatusBanner(GitHubApiStatus.ApiRequestsBannerId) is not null;

    public string GitOperationsOutageTitle => ActiveGitHubStatusBanner(GitHubApiStatus.GitOperationsBannerId)?.Title ?? string.Empty;

    public string GitOperationsOutageBody => ActiveGitHubStatusBanner(GitHubApiStatus.GitOperationsBannerId)?.Body ?? string.Empty;

    public string ApiRequestsOutageTitle => ActiveGitHubStatusBanner(GitHubApiStatus.ApiRequestsBannerId)?.Title ?? string.Empty;

    public string ApiRequestsOutageBody => ActiveGitHubStatusBanner(GitHubApiStatus.ApiRequestsBannerId)?.Body ?? string.Empty;

    private NewsItem? ActiveGitHubStatusBanner(string bannerId) =>
        _githubStatusBanners.TryGetValue(bannerId, out var banner) && !IsDismissedGitHubStatusBanner(bannerId, banner)
            ? banner
            : null;

    private bool IsDismissedGitHubStatusBanner(string bannerId, NewsItem banner) =>
        _dismissedGitHubStatusBanners.TryGetValue(bannerId, out var dismissedTitle) &&
        string.Equals(dismissedTitle, banner.Title, StringComparison.Ordinal);

    internal void OpenGitHubStatusPage()
    {
        try
        {
            OpenUrl(GitHubApiStatus.StatusPageUrl);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Could not open the GitHub status page.", ex);
        }
    }

    private void OpenGitHubStatusButton_OnClick(object? sender, RoutedEventArgs e) => OpenGitHubStatusPage();

    private void DismissGitOperationsOutageButton_OnClick(object? sender, RoutedEventArgs e) =>
        DismissGitHubStatusBanner(GitHubApiStatus.GitOperationsBannerId);

    private void DismissApiRequestsOutageButton_OnClick(object? sender, RoutedEventArgs e) =>
        DismissGitHubStatusBanner(GitHubApiStatus.ApiRequestsBannerId);

    private void RestoreGitHubStatusBanners()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RestoreGitHubStatusBanners);
            return;
        }
        if (_githubStatusBanners.Count == 0)
            return;

        foreach (var pair in _githubStatusBanners)
            ApplyGitHubStatusBannerOnUiThread(pair.Key, pair.Value);
    }
}
