// Licensed under the GNU GPL-v3.0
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
        if (!SafeModeSession.Policy.AllowStartupNetwork)
        {
            SafeModeSession.LogSkipped("GitHub status monitoring", "GitHub status monitoring needs network access.");
            return;
        }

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

        var visible = banner is not null && IsDismissedGitHubStatusBanner(bannerId, banner) ? null : banner;
        if (GitHubApiStatus.SyncActiveBanners(ActiveNewsBanners, bannerId, visible))
            OnPropertyChanged(nameof(HasActiveNewsBanners));
    }

    internal void DismissGitHubStatusBanner(string bannerId)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => DismissGitHubStatusBanner(bannerId));
            return;
        }

        if (!_githubStatusBanners.TryGetValue(bannerId, out var banner))
            return;

        _dismissedGitHubStatusBanners[bannerId] = banner.Title;

        if (GitHubApiStatus.SyncActiveBanners(ActiveNewsBanners, bannerId, null))
            OnPropertyChanged(nameof(HasActiveNewsBanners));
    }

    private bool IsDismissedGitHubStatusBanner(string bannerId, NewsItem banner) =>
        _dismissedGitHubStatusBanners.TryGetValue(bannerId, out var dismissedTitle) &&
        string.Equals(dismissedTitle, banner.Title, StringComparison.Ordinal);

    private static bool IsGitHubStatusBanner(NewsItem item) =>
        string.Equals(item.Id, GitHubApiStatus.GitOperationsBannerId, StringComparison.Ordinal) ||
        string.Equals(item.Id, GitHubApiStatus.ApiRequestsBannerId, StringComparison.Ordinal);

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
