// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kodo.Insight;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{

    private async Task LoadMarketplaceExtensionsAsync()
    {
        var marketplaceExtensions = new List<MarketplaceExtension>();
        var extensionLoadErrors = new List<string>();

        await Dispatcher.UIThread.InvokeAsync(() => RefreshMarketplaceConnectivityState(), DispatcherPriority.Background);

        var cachedEarly = await Task.Run(() => TryReadMarketplaceIndexCache()).ConfigureAwait(false);
        if (cachedEarly is not null)
        {
            var earlyParsed = new List<MarketplaceExtension>();
            var earlyErrors = new List<string>();
            await Task.Run(() => ParseAndApplyMarketplaceIndex(cachedEarly, earlyParsed, earlyErrors)).ConfigureAwait(false);
            if (earlyParsed.Count > 0)
            {
                marketplaceExtensions.AddRange(earlyParsed);
                extensionLoadErrors.AddRange(earlyErrors);
                await InvokeExtensionUiAsync(() =>
                {
                    var combined = earlyParsed.Where(e => !string.Equals(e.Type, "plugin", StringComparison.OrdinalIgnoreCase)).Concat(_pluginsIndexEntries).ToList();
                    if (SyncMarketplaceExtensionCollection(MarketplaceExtensions, combined))
                        NotifyExtensionFiltersChanged();
                });
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500).ConfigureAwait(false);
                    var map = earlyParsed.Where(e => !string.IsNullOrWhiteSpace(e.IconUrl)).GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().IconUrl, StringComparer.OrdinalIgnoreCase);
                    await Dispatcher.UIThread.InvokeAsync(() => { _ = FetchMarketplaceIconsAsync(map); }, DispatcherPriority.Background);
                });
            }
        }

        _marketplaceIndexETag ??= TryReadMarketplaceIndexETag();
        var rateLimitEncountered = false;

        try
        {
            foreach (var indexUrl in MarketplaceIndexUrls)
            {
                using var indexRequest = new HttpRequestMessage(HttpMethod.Get, indexUrl);
                if (indexRequest.RequestUri!.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
                    indexRequest.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
                if (_marketplaceIndexETag is not null)
                    indexRequest.Headers.TryAddWithoutValidation("If-None-Match", _marketplaceIndexETag);

                var (statusCode, remoteJson, newETag) = await RunWithGitHubTimeoutAsync(
                    "Marketplace index fetch",
                    async ct =>
                    {
                        using var indexResponse = await MarketplaceHttpClient.SendAsync(indexRequest, ct);
                        if ((int)indexResponse.StatusCode == 304)
                            return (304, (string?)null, (string?)null);
                        if (!indexResponse.IsSuccessStatusCode)
                        {
                            if (indexResponse.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                                indexResponse.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                                throw new HttpRequestException($"GitHub API rate limit hit ({(int)indexResponse.StatusCode})", null, indexResponse.StatusCode);
                            return ((int)indexResponse.StatusCode, (string?)null, (string?)null);
                        }
                        var body = await indexResponse.Content.ReadAsStringAsync(ct);
                        var etag = indexResponse.Headers.ETag?.Tag;
                        return (200, body, etag);
                    });

                if (statusCode == 304)
                {
                    var cachedJson = await Task.Run(() => TryReadMarketplaceIndexCache()).ConfigureAwait(false);
                    if (cachedJson is not null)
                    {
                        var cachedParsed = new List<MarketplaceExtension>();
                        var cachedErrors = new List<string>();
                        await Task.Run(() => ParseAndApplyMarketplaceIndex(cachedJson, cachedParsed, cachedErrors)).ConfigureAwait(false);
                        marketplaceExtensions.Clear();
                        marketplaceExtensions.AddRange(cachedParsed);
                        extensionLoadErrors.Clear();
                        extensionLoadErrors.AddRange(cachedErrors);
                    }
                    KodoDiagnostics.LogDebug("Marketplace index: 304 Not Modified - reusing cached data.");
                    break;
                }

                if (remoteJson is null)
                    continue;

                var parsedExtensions = new List<MarketplaceExtension>();
                var parsedErrors = new List<string>();
                ParseAndApplyMarketplaceIndex(remoteJson, parsedExtensions, parsedErrors);

                if (parsedExtensions.Count == 0)
                {
                    extensionLoadErrors.Add($"Marketplace index at {indexUrl} did not contain any extensions.");
                    continue;
                }

                marketplaceExtensions.Clear();
                extensionLoadErrors.Clear();
                marketplaceExtensions.AddRange(parsedExtensions);
                extensionLoadErrors.AddRange(parsedErrors);
                TryWriteMarketplaceIndexCache(remoteJson);
                if (newETag is not null)
                {
                    _marketplaceIndexETag = newETag;
                    TryWriteMarketplaceIndexETag(newETag);
                }
                break;
            }
        }
        catch (Exception ex)
        {
            if (IsGitHubRateLimitException(ex))
            {
                rateLimitEncountered = true;
                var diskJson = await Task.Run(() => TryReadMarketplaceIndexCache()).ConfigureAwait(false);
                if (diskJson is not null)
                {
                    var fallbackExtensions = new List<MarketplaceExtension>();
                    var fallbackErrors = new List<string>();
                    await Task.Run(() => ParseAndApplyMarketplaceIndex(diskJson, fallbackExtensions, fallbackErrors)).ConfigureAwait(false);
                    if (fallbackExtensions.Count > 0)
                    {
                        marketplaceExtensions.Clear();
                        marketplaceExtensions.AddRange(fallbackExtensions);
                        extensionLoadErrors.Clear();
                        extensionLoadErrors.AddRange(fallbackErrors);
                        extensionLoadErrors.Add($"Marketplace index fetch rate-limited; using cached copy: {DescribeFetchFailure(ex)}");
                        KodoDiagnostics.LogDebug("Marketplace index fetch rate-limited; using disk cache.", ex);
                    }
                    else
                    {
                        extensionLoadErrors.Add($"Marketplace index fetch rate-limited and cached copy was empty: {DescribeFetchFailure(ex)}");
                    }
                }
                else
                {
                    extensionLoadErrors.Add($"Marketplace index fetch rate-limited and no cached copy available: {DescribeFetchFailure(ex)}");
                }
                await Dispatcher.UIThread.InvokeAsync(() => RefreshMarketplaceConnectivityState("Marketplace fetch", ex));
                if (marketplaceExtensions.Count == 0 && rateLimitEncountered)
                {
                    KodoDiagnostics.LogDebug("Rate limit hit with no usable marketplace cache; marketplace will appear empty with lettered fallback.");
                }
            }
            else if (IsOfflineException(ex))
            {
                var diskJson = await Task.Run(() => TryReadMarketplaceIndexCache()).ConfigureAwait(false);
                if (diskJson is not null)
                {
                    var fallbackExtensions = new List<MarketplaceExtension>();
                    var fallbackErrors = new List<string>();
                    await Task.Run(() => ParseAndApplyMarketplaceIndex(diskJson, fallbackExtensions, fallbackErrors)).ConfigureAwait(false);
                    if (fallbackExtensions.Count > 0)
                    {
                        marketplaceExtensions.Clear();
                        marketplaceExtensions.AddRange(fallbackExtensions);
                        extensionLoadErrors.Clear();
                        extensionLoadErrors.AddRange(fallbackErrors);
                        extensionLoadErrors.Add($"Marketplace offline; using cached copy: {DescribeFetchFailure(ex)}");
                        KodoDiagnostics.LogDebug("Marketplace index fetch offline; using disk cache.", ex);
                    }
                    else
                    {
                        extensionLoadErrors.Add($"Marketplace offline and cached copy was empty: {DescribeFetchFailure(ex)}");
                    }
                }
                else
                {
                    extensionLoadErrors.Add($"Marketplace offline and no cached copy available: {DescribeFetchFailure(ex)}");
                }
                await Dispatcher.UIThread.InvokeAsync(() => RefreshMarketplaceConnectivityState("Marketplace fetch", ex));
            }
            else
            {
                extensionLoadErrors.Add($"Failed to load remote marketplace index: {DescribeFetchFailure(ex)}");
                await Dispatcher.UIThread.InvokeAsync(() => RefreshMarketplaceConnectivityState("Marketplace fetch", ex));
                if (marketplaceExtensions.Count == 0)
                    throw;
            }
        }

        Dictionary<string, string> marketplaceIconMap = [];
        var combinedForIconMap = marketplaceExtensions
            .Where(entry => !string.Equals(entry.Type, "plugin", StringComparison.OrdinalIgnoreCase))
            .Concat(_pluginsIndexEntries)
            .ToList();
        marketplaceIconMap = combinedForIconMap
            .Where(entry => !string.IsNullOrWhiteSpace(entry.IconUrl))
            .GroupBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().IconUrl, StringComparer.OrdinalIgnoreCase);
        await InvokeExtensionUiAsync(() =>
        {
            var marketplaceChanged = SyncMarketplaceExtensionCollection(MarketplaceExtensions, combinedForIconMap);
            SyncObservableCollection(
                ExtensionLoadErrors,
                ExtensionLoadErrors.Concat(extensionLoadErrors).Distinct().ToList(),
                error => error);

            SyncMarketplaceInstallStates();
            RaiseMany(nameof(ExtensionLoadErrors), nameof(IsMarketplaceUnavailableVisible), nameof(IsMarketplacePartialErrorVisible), nameof(IsMarketplaceEmptyVisible));
            if (marketplaceChanged)
                NotifyExtensionFiltersChanged();
        });
        if (_extensionFilterBatchDepth > 0)
        {
            DeferExtensionUiAction(() =>
            {
                _ = FetchMarketplaceIconsAsync(marketplaceIconMap);
                _ = FetchInstalledExtensionIconsAsync(marketplaceIconMap);
            });
        }
        else
        {
            _ = FetchMarketplaceIconsAsync(marketplaceIconMap);
            _ = FetchInstalledExtensionIconsAsync(marketplaceIconMap);
        }
    }

    private async Task LoadPluginsIndexAsync()
    {
        var pluginExtensions = new List<MarketplaceExtension>();
        var pluginLoadErrors = new List<string>();

        await Dispatcher.UIThread.InvokeAsync(() => RefreshMarketplaceConnectivityState(), DispatcherPriority.Background);

        _pluginsIndexETag ??= TryReadPluginsIndexETag();

        try
        {
            foreach (var indexUrl in PluginsIndexUrls)
            {
                using var indexRequest = new HttpRequestMessage(HttpMethod.Get, indexUrl);
                if (indexRequest.RequestUri!.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
                    indexRequest.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
                if (_pluginsIndexETag is not null)
                    indexRequest.Headers.TryAddWithoutValidation("If-None-Match", _pluginsIndexETag);

                var (statusCode, remoteJson, newETag) = await RunWithGitHubTimeoutAsync(
                    "Plugins index fetch",
                    async ct =>
                    {
                        using var indexResponse = await MarketplaceHttpClient.SendAsync(indexRequest, ct);
                        if ((int)indexResponse.StatusCode == 304)
                            return (304, (string?)null, (string?)null);
                        if (!indexResponse.IsSuccessStatusCode)
                        {
                            if (indexResponse.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                                indexResponse.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                                throw new HttpRequestException($"GitHub API rate limit hit ({(int)indexResponse.StatusCode})", null, indexResponse.StatusCode);
                            return ((int)indexResponse.StatusCode, (string?)null, (string?)null);
                        }
                        var body = await indexResponse.Content.ReadAsStringAsync(ct);
                        var etag = indexResponse.Headers.ETag?.Tag;
                        return (200, body, etag);
                    });

                if (statusCode == 304)
                {
                    var cachedJson = await Task.Run(() => TryReadPluginsIndexCache()).ConfigureAwait(false);
                    if (cachedJson is not null)
                    {
                        var cachedParsed = new List<MarketplaceExtension>();
                        var cachedErrors = new List<string>();
                        await Task.Run(() => ParseAndApplyMarketplaceIndex(cachedJson, cachedParsed, cachedErrors)).ConfigureAwait(false);
                        pluginExtensions.Clear();
                        pluginExtensions.AddRange(cachedParsed);
                        pluginLoadErrors.Clear();
                        pluginLoadErrors.AddRange(cachedErrors);
                    }
                    KodoDiagnostics.LogDebug("Plugins index: 304 Not Modified - reusing cached data.");
                    break;
                }

                if (remoteJson is null)
                    continue;

                var parsedErrors = new List<string>();
                ParseAndApplyMarketplaceIndex(remoteJson, pluginExtensions, parsedErrors);

                if (pluginExtensions.Count == 0)
                {
                    pluginLoadErrors.Add($"Plugins index at {indexUrl} did not contain any plugins.");
                    continue;
                }

                TryWritePluginsIndexCache(remoteJson);
                if (newETag is not null)
                {
                    _pluginsIndexETag = newETag;
                    TryWritePluginsIndexETag(newETag);
                }
                break;
            }
        }
        catch (Exception ex)
        {
            if (IsGitHubRateLimitException(ex))
            {
                var diskJson = await Task.Run(() => TryReadPluginsIndexCache()).ConfigureAwait(false);
                if (diskJson is not null)
                {
                    var fallback = new List<MarketplaceExtension>();
                    var fallbackErrors = new List<string>();
                    await Task.Run(() => ParseAndApplyMarketplaceIndex(diskJson, fallback, fallbackErrors)).ConfigureAwait(false);
                    if (fallback.Count > 0)
                    {
                        pluginExtensions.Clear();
                        pluginExtensions.AddRange(fallback);
                        pluginLoadErrors.Clear();
                        pluginLoadErrors.AddRange(fallbackErrors);
                        pluginLoadErrors.Add($"Plugins index fetch rate-limited; using cached copy: {DescribeFetchFailure(ex)}");
                        KodoDiagnostics.LogDebug("Plugins index fetch rate-limited; using disk cache.", ex);
                    }
                    else
                    {
                        pluginLoadErrors.Add($"Plugins index fetch rate-limited and cached copy was empty: {DescribeFetchFailure(ex)}");
                    }
                }
                else
                {
                    pluginLoadErrors.Add($"Plugins index fetch rate-limited and no cached copy available: {DescribeFetchFailure(ex)}");
                }
            }
            else if (IsOfflineException(ex))
            {
                var diskJson = await Task.Run(() => TryReadPluginsIndexCache()).ConfigureAwait(false);
                if (diskJson is not null)
                {
                    var fallback = new List<MarketplaceExtension>();
                    var fallbackErrors = new List<string>();
                    await Task.Run(() => ParseAndApplyMarketplaceIndex(diskJson, fallback, fallbackErrors)).ConfigureAwait(false);
                    if (fallback.Count > 0)
                    {
                        pluginExtensions.Clear();
                        pluginExtensions.AddRange(fallback);
                        pluginLoadErrors.Clear();
                        pluginLoadErrors.AddRange(fallbackErrors);
                        pluginLoadErrors.Add($"Plugins index offline; using cached copy: {DescribeFetchFailure(ex)}");
                        KodoDiagnostics.LogDebug("Plugins index fetch offline; using disk cache.", ex);
                    }
                    else
                    {
                        pluginLoadErrors.Add($"Plugins index offline and cached copy was empty: {DescribeFetchFailure(ex)}");
                    }
                }
                else
                {
                    pluginLoadErrors.Add($"Plugins index offline and no cached copy available: {DescribeFetchFailure(ex)}");
                }
            }
            else
            {
                pluginLoadErrors.Add($"Failed to load remote plugins index: {DescribeFetchFailure(ex)}");
                KodoDiagnostics.LogDebug("Plugins index fetch failed (not rate-limited, cache not used).", ex);
            }
        }

        Dictionary<string, string> pluginIconMap = [];
        await InvokeExtensionUiAsync(() =>
        {
            _pluginsIndexEntries = pluginExtensions;
            var combinedMarketplaceEntries = MarketplaceExtensions
                .Where(entry => !string.Equals(entry.Type, "plugin", StringComparison.OrdinalIgnoreCase))
                .Concat(_pluginsIndexEntries)
                .ToList();

            SyncMarketplaceExtensionCollection(MarketplaceExtensions, combinedMarketplaceEntries);
            SyncObservableCollection(
                ExtensionLoadErrors,
                ExtensionLoadErrors.Concat(pluginLoadErrors).Distinct().ToList(),
                error => error);

            SyncMarketplaceInstallStates();
            RaiseMany(nameof(ExtensionLoadErrors), nameof(IsMarketplaceUnavailableVisible), nameof(IsMarketplacePartialErrorVisible), nameof(IsMarketplaceEmptyVisible));
            NotifyExtensionFiltersChanged();

            pluginIconMap = MarketplaceExtensions
                .Where(entry => string.Equals(entry.Type, "plugin", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry.IconUrl))
                .GroupBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().IconUrl, StringComparer.OrdinalIgnoreCase);
        });

        if (_extensionFilterBatchDepth > 0)
        {
            DeferExtensionUiAction(() =>
            {
                _ = FetchMarketplaceIconsAsync(pluginIconMap);
                _ = FetchInstalledExtensionIconsAsync(pluginIconMap);
            });
        }
        else
        {
            _ = FetchMarketplaceIconsAsync(pluginIconMap);
            _ = FetchInstalledExtensionIconsAsync(pluginIconMap);
        }
    }

    private string? TryReadPluginsIndexCache()
    {
        try { return File.Exists(PluginsIndexCachePath) ? File.ReadAllText(PluginsIndexCachePath, System.Text.Encoding.UTF8) : null; }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Could not read plugins index cache.", ex); return null; }
    }

    private string? TryReadPluginsIndexETag()
    {
        try { return File.Exists(PluginsIndexETagPath) ? File.ReadAllText(PluginsIndexETagPath).Trim() : null; }
        catch { return null; }
    }

    private void TryWritePluginsIndexCache(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PluginsIndexCachePath)!);
            File.WriteAllText(PluginsIndexCachePath, json, System.Text.Encoding.UTF8);
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Could not write plugins index cache.", ex); }
    }

    private void TryWritePluginsIndexETag(string etag)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PluginsIndexETagPath)!);
            File.WriteAllText(PluginsIndexETagPath, etag);
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Could not write plugins index ETag.", ex); }
    }

    private async Task FetchInstalledExtensionIconsAsync(IReadOnlyDictionary<string, string> marketplaceIconMap)
    {
        List<(LoadedExtension ext, string iconUrl)> pending;
        try
        {
            pending = await Dispatcher.UIThread.InvokeAsync(() =>
                LoadedExtensions
                    .Select(ext => (ext, iconUrl: marketplaceIconMap.TryGetValue(ext.Id, out var iconUrl) ? iconUrl : string.Empty))
                    .Where(pair => !string.IsNullOrWhiteSpace(pair.iconUrl))
                    .ToList(), DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Failed to snapshot installed extensions for icon fetch.", ex);
            return;
        }

        if (pending.Count == 0)
        {

            return;
        }

        var successful = new System.Collections.Concurrent.ConcurrentBag<(LoadedExtension ext, IconResult icon)>();
        var needsEmbeddedFallback = new System.Collections.Concurrent.ConcurrentBag<LoadedExtension>();

        var tasks = pending.Select(async pair =>
            {
                try
                {
                    var icon = await GetCachedIconAsync(pair.iconUrl).ConfigureAwait(false);

                    if (icon.HasValue)
                    {
                        successful.Add((pair.ext, icon));
                    }
                    else
                    {
                        KodoDiagnostics.LogDebug($"Icon fetch returned no data for installed extension '{pair.ext.Id}': {pair.iconUrl} - using embedded icon.");
                        needsEmbeddedFallback.Add(pair.ext);
                    }
                }
                catch (OperationCanceledException)
                {
                    needsEmbeddedFallback.Add(pair.ext);
                }
                catch (Exception ex)
                {
                    var isRateLimit = IsGitHubRateLimitException(ex);
                    var reason = isRateLimit ? "rate limit" : !HasActiveInternetConnection() ? "offline" : "network failure";
                    KodoDiagnostics.LogDebug($"Icon fetch failed for installed extension '{pair.ext.Id}' ({reason}): {pair.iconUrl} - falling back to embedded icon.", ex);
                    try { RefreshMarketplaceConnectivityState($"Icon fetch - {pair.ext.Id}", ex); } catch { }
                    needsEmbeddedFallback.Add(pair.ext);
                }
            });

        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Unexpected error during installed icon batch.", ex); }

        if (successful.Count > 0)
        {
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var (ext, icon) in successful)
                    {
                        try { ReplaceLoadedExtensionIcon(ext, icon); }
                        catch (Exception ex) { KodoDiagnostics.LogDebug($"Failed to apply installed icon for '{ext.Id}'.", ex); }
                    }
                }, DispatcherPriority.Background);
            }
            catch (Exception ex) { KodoDiagnostics.LogDebug("Failed to batch-apply installed GitHub icons.", ex); }
        }

        if (needsEmbeddedFallback.Count > 0)
        {
            var fallbackTasks = needsEmbeddedFallback.Select(ext => EnsureInstalledEmbeddedIconAsync(ext));
            try { await Task.WhenAll(fallbackTasks).ConfigureAwait(false); } catch { }
        }
    }

    private async Task EnsureInstalledEmbeddedIconAsync(LoadedExtension extension)
    {
        if (extension.HasIcon)
            return;
        if (extension.IconBytes is null)
            return;

        var bytes = extension.IconBytes;
        if (IsSvgContent(bytes))
        {
            try
            {
                var svg = System.Text.Encoding.UTF8.GetString(bytes);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!extension.HasIcon)
                    {
                        extension.SvgData = svg;
                        extension.IconImage = null;
                        extension.IconBytes = null;
                        extension.NotifyIconChanged();
                    }
                });
            }
            catch { }
        }
        else
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new Bitmap(ms);
                if (bmp.PixelSize.Width != bmp.PixelSize.Height)
                {
                    bmp.Dispose();
                    bmp = null;
                }
                if (bmp is not null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!extension.HasIcon)
                        {
                            extension.IconImage = bmp;
                            extension.SvgData = null;
                            extension.IconBytes = null;
                            extension.NotifyIconChanged();
                        }
                        else
                        {
                            bmp.Dispose();
                        }
                    });
                }
            }
            catch { }
        }
    }

    private async Task FetchMarketplaceIconsAsync(
        IReadOnlyDictionary<string, string> marketplaceIconMap,
        ObservableCollection<MarketplaceExtension>? targetCollection = null)
    {
        var entries = targetCollection ?? MarketplaceExtensions;

        List<MarketplaceExtension> snapshot;
        try
        {
            snapshot = await Dispatcher.UIThread.InvokeAsync(() => entries.ToList(), DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Failed to snapshot marketplace entries for icon fetch.", ex);
            return;
        }

        var pendingEntries = snapshot
            .Where(entry => entry.IconImage is null && entry.SvgData is null && marketplaceIconMap.TryGetValue(entry.Id, out _))
            .ToList();

        if (pendingEntries.Count == 0)
        {
            if (marketplaceIconMap.Count > 0 && snapshot.Count == 0 && entries.Count == 0)
            {
                Dispatcher.UIThread.Post(() => { _ = FetchMarketplaceIconsAsync(marketplaceIconMap, targetCollection); }, DispatcherPriority.Background);
            }
            return;
        }

        var iconFailures = 0;
        var iconAttempts = 0;
        Exception? lastIconException = null;
        var rateLimited = 0;
        var successful = new System.Collections.Concurrent.ConcurrentBag<(MarketplaceExtension entry, IconResult icon)>();
        using var iconGate = new SemaphoreSlim(8);

        var tasks = pendingEntries.Select(async entry =>
            {
                await iconGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    Interlocked.Increment(ref iconAttempts);
                    try
                    {
                        if (!marketplaceIconMap.TryGetValue(entry.Id, out var url) || string.IsNullOrWhiteSpace(url))
                        {
                            Interlocked.Increment(ref iconFailures);
                            return;
                        }

                        var icon = await GetCachedIconAsync(url).ConfigureAwait(false);
                        if (!icon.HasValue)
                        {
                            KodoDiagnostics.LogDebug($"Icon fetch returned no data for marketplace extension '{entry.Id}': {url} - using lettered fallback.");
                            Interlocked.Increment(ref iconFailures);
                            return;
                        }

                        successful.Add((entry, icon));
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref iconFailures);
                    }
                    catch (Exception ex)
                    {
                        if (IsGitHubRateLimitException(ex))
                            Interlocked.Increment(ref rateLimited);
                        KodoDiagnostics.LogDebug($"Icon fetch failed for marketplace extension '{entry.Id}' (will use lettered fallback): {marketplaceIconMap.GetValueOrDefault(entry.Id, string.Empty)}", ex);
                        Interlocked.Increment(ref iconFailures);
                        Interlocked.Exchange(ref lastIconException, ex);
                    }
                }
                finally
                {
                    iconGate.Release();
                }
            });

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Unexpected error during marketplace icon batch.", ex);
        }

        if (successful.Count > 0)
        {
            try
            {
                var iconBatch = successful.ToList();
                const int iconApplyChunkSize = 25;
                for (var start = 0; start < iconBatch.Count; start += iconApplyChunkSize)
                {
                    var end = Math.Min(start + iconApplyChunkSize, iconBatch.Count);
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        for (var i = start; i < end; i++)
                        {
                            var (entry, icon) = iconBatch[i];
                            try { ReplaceMarketplaceIcon(entry, icon); }
                            catch (Exception ex) { KodoDiagnostics.LogDebug($"Failed to apply icon for '{entry.Id}'.", ex); }
                        }
                    }, DispatcherPriority.Background);
                }
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("Failed to batch-apply marketplace icons.", ex);
            }
        }

        if (iconAttempts > 0 && iconFailures == iconAttempts && lastIconException is not null)
        {
            var reason = rateLimited > 0 ? "rate limit" : !HasActiveInternetConnection() ? "offline" : "network failure";
            KodoDiagnostics.LogDebug(
                $"All {iconAttempts} marketplace icon fetch(es) failed due to {reason}; icons will show lettered abbreviations.",
                lastIconException);
            try { RefreshMarketplaceConnectivityState("Marketplace icon fetch", lastIconException); } catch { }
        }
        else if (iconFailures > 0)
        {
            if (lastIconException is not null && (rateLimited > 0 || !HasActiveInternetConnection()))
                try { RefreshMarketplaceConnectivityState("Marketplace icon fetch", lastIconException); } catch { }
        }

        try { RefreshRunBuildState(); } catch { }
    }

    private async Task<IconResult> GetCachedIconAsync(string iconUrl)
    {
        if (string.IsNullOrWhiteSpace(iconUrl))
            return default;

        if (TryReadIconFromDiskCache(iconUrl, out var cachedDiskBytes))
        {
            var diskIcon = await Task.Run(() => DecodeCachedIconBytes(cachedDiskBytes)).ConfigureAwait(false);
            if (diskIcon.HasValue)
            {
                _marketplaceIconBytesCache[iconUrl] = cachedDiskBytes;
                KodoDiagnostics.LogDebug($"Icon cache hit (disk TTL) for '{iconUrl}' - avoiding network.");
                return diskIcon;
            }
        }

        if (ShouldDeferDueToRateLimit())
        {
            if (_marketplaceIconBytesCache.TryGetValue(iconUrl, out var memBytes))
                return await Task.Run(() => DecodeCachedIconBytes(memBytes)).ConfigureAwait(false);
            if (TryReadIconFromDiskCache(iconUrl, out var diskBytes))
            {
                _marketplaceIconBytesCache[iconUrl] = diskBytes;
                return await Task.Run(() => DecodeCachedIconBytes(diskBytes)).ConfigureAwait(false);
            }
            throw new HttpRequestException("GitHub rate limit backoff active - deferring icon fetch", null, System.Net.HttpStatusCode.TooManyRequests);
        }

        if (!HasActiveInternetConnection())
        {
            KodoDiagnostics.LogDebug($"HasActiveInternetConnection false for '{iconUrl}' - attempting fetch anyway (fallback on failure).");
        }

        var fetchTask = _iconFetchInFlight.GetOrAdd(iconUrl, _ => FetchIconWithRetryAsync(iconUrl));
        try
        {
            return await fetchTask.ConfigureAwait(false);
        }
        finally
        {
            _iconFetchInFlight.TryRemove(new KeyValuePair<string, Task<IconResult>>(iconUrl, fetchTask));
        }
    }

    private async Task<IconResult> FetchIconWithRetryAsync(string iconUrl)
    {
        try { await Task.Delay(Random.Shared.Next(20, 80)).ConfigureAwait(false); } catch { }

        await _iconFetchSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ShouldDeferDueToRateLimit())
            {
                if (_marketplaceIconBytesCache.TryGetValue(iconUrl, out var deferMem))
                    return DecodeCachedIconBytes(deferMem);
                if (TryReadIconFromDiskCache(iconUrl, out var deferDisk))
                {
                    _marketplaceIconBytesCache[iconUrl] = deferDisk;
                    return DecodeCachedIconBytes(deferDisk);
                }
                throw new HttpRequestException("Rate limit deferral active", null, System.Net.HttpStatusCode.TooManyRequests);
            }

            Exception? lastRateLimitException = null;
            foreach (var candidateUrl in BuildIconUrlCandidates(iconUrl))
            {
                const int maxAttempts = 3;
                for (var attempt = 0; attempt < maxAttempts; attempt++)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(GitHubOperationTimeout);
                        using var request = new HttpRequestMessage(HttpMethod.Get, candidateUrl);
                        if (IsGitHubContentsApiUrl(candidateUrl))
                            request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");

                        using var response = await MarketplaceHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);

                        UpdateRateLimitStateFromHeaders(response.Headers);
                        if (response.Headers.TryGetValues("Retry-After", out _) || response.Headers.Contains("X-RateLimit-Remaining"))
                            SetRateLimitBackoffFromHeaders(response.Headers);

                        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                            response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                        {
                            SetRateLimitBackoffFromHeaders(response.Headers);
                            var rlEx = new HttpRequestException($"GitHub API rate limit hit ({(int)response.StatusCode})", null, response.StatusCode);
                            KodoDiagnostics.LogDebug($"Icon fetch rate-limited ({(int)response.StatusCode}) for '{candidateUrl}' - trying next candidate if any.", rlEx);
                            lastRateLimitException = rlEx;
                            break;
                        }

                        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                        {
                            KodoDiagnostics.LogDebug($"Icon not found (404) for '{candidateUrl}' - trying next candidate if any.");
                            break;
                        }

                        if (!response.IsSuccessStatusCode)
                        {
                            throw new HttpRequestException($"Icon fetch failed with {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
                        }

                        var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);

                        if (bytes.Length == 0 || bytes.Length > 2 * 1024 * 1024)
                        {
                            KodoDiagnostics.LogDebug($"Icon for '{candidateUrl}' has invalid size {bytes.Length} - discarding.");
                            break;
                        }

                        if (TryExtractIconFromGitHubJsonWrapper(bytes, out var unwrapped))
                            bytes = unwrapped;

                        var icon = DecodeCachedIconBytes(bytes);
                        if (!icon.HasValue)
                        {
                            KodoDiagnostics.LogDebug($"Decoded icon has no value for '{candidateUrl}' (corrupted or unsupported) - not caching.");
                            break;
                        }

                        _marketplaceIconBytesCache[iconUrl] = bytes;
                        TryWriteIconToDiskCache(iconUrl, bytes);
                        if (icon.SvgData is not null)
                        {
                            var svgData = _marketplaceSvgCache.GetOrAdd(iconUrl, icon.SvgData);
                            return new IconResult(null, svgData);
                        }
                        return icon;
                    }
                    catch (Exception ex) when (IsGitHubRateLimitException(ex))
                    {
                        KodoDiagnostics.LogDebug($"Icon fetch rate-limited for '{candidateUrl}' - trying next candidate if any.", ex);
                        lastRateLimitException = ex;
                        break;
                    }
                    catch (Exception ex) when (IsTransientIconFailure(ex) && HasActiveInternetConnection() && attempt < maxAttempts - 1)
                    {
                        var delay = TimeSpan.FromMilliseconds(250 * Math.Pow(2, attempt) + Random.Shared.Next(0, 150));
                        KodoDiagnostics.LogDebug($"Transient icon fetch failure for '{candidateUrl}' (attempt {attempt + 1}/{maxAttempts}): {ex.Message} - retrying in {delay.TotalMilliseconds:F0}ms");
                        await Task.Delay(delay).ConfigureAwait(false);
                        continue;
                    }
                    catch (Exception ex)
                    {
                        KodoDiagnostics.LogDebug($"Icon fetch failed for '{candidateUrl}' (will try next candidate if any): {ex.Message}");
                        break;
                    }
                }
            }
            if (lastRateLimitException != null)
            {
                if (_marketplaceIconBytesCache.TryGetValue(iconUrl, out var cachedBytes))
                {
                    KodoDiagnostics.LogDebug($"All icon candidates rate-limited for '{iconUrl}'; serving from in-memory cache.");
                    return DecodeCachedIconBytes(cachedBytes);
                }
                if (TryReadIconFromDiskCache(iconUrl, out var diskBytes))
                {
                    _marketplaceIconBytesCache[iconUrl] = diskBytes;
                    KodoDiagnostics.LogDebug($"All icon candidates rate-limited for '{iconUrl}'; serving from disk cache.");
                    return DecodeCachedIconBytes(diskBytes);
                }
                throw lastRateLimitException;
            }
            return default;
        }
        finally
        {
            _iconFetchSemaphore.Release();
        }
    }

    private static bool IsTransientIconFailure(Exception ex) =>
        ex is TimeoutException ||
        ex is TaskCanceledException ||
        ex is IOException ||
        (ex is HttpRequestException hre &&
         (hre.StatusCode is null ||
          hre.StatusCode is System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.InternalServerError or System.Net.HttpStatusCode.BadGateway or System.Net.HttpStatusCode.ServiceUnavailable or System.Net.HttpStatusCode.GatewayTimeout)) ||
        (ex is InvalidDataException);

    private static void UpdateRateLimitStateFromHeaders(System.Net.Http.Headers.HttpResponseHeaders headers)
    {
        try
        {
            if (headers.TryGetValues("X-RateLimit-Remaining", out var remainingValues) &&
                int.TryParse(remainingValues.FirstOrDefault(), out var remaining))
            {
                lock (RateLimitLock) GitHubRateLimitRemaining = remaining;
                if (remaining < 10)
                    KodoDiagnostics.LogDebug($"GitHub rate limit low: {remaining} remaining.");
            }
            if (headers.TryGetValues("X-RateLimit-Reset", out var resetValues) &&
                long.TryParse(resetValues.FirstOrDefault(), out var resetUnix))
            {
                var resetUtc = DateTimeOffset.FromUnixTimeSeconds(resetUnix).UtcDateTime;
                lock (RateLimitLock) GitHubRateLimitResetUtc = resetUtc;
            }
        }
        catch { }
    }

    private static bool ShouldDeferDueToRateLimit()
    {
        lock (RateLimitLock)
        {
            if (GitHubRateLimitBackoffUntilUtc > DateTime.UtcNow)
                return true;
            if (GitHubRateLimitRemaining < 5 && GitHubRateLimitResetUtc > DateTime.UtcNow)
                return true;
            return false;
        }
    }

    private static void SetRateLimitBackoffFromHeaders(System.Net.Http.Headers.HttpResponseHeaders headers)
    {
        try
        {
            if (headers.TryGetValues("Retry-After", out var retryValues) &&
                int.TryParse(retryValues.FirstOrDefault(), out var seconds))
            {
                lock (RateLimitLock) GitHubRateLimitBackoffUntilUtc = DateTime.UtcNow.AddSeconds(seconds + 1);
                KodoDiagnostics.LogDebug($"GitHub Retry-After {seconds}s - backing off icon fetches.");
                return;
            }
            if (headers.TryGetValues("X-RateLimit-Reset", out var resetValues) &&
                long.TryParse(resetValues.FirstOrDefault(), out var resetUnix))
            {
                var resetUtc = DateTimeOffset.FromUnixTimeSeconds(resetUnix).UtcDateTime;
                lock (RateLimitLock) GitHubRateLimitBackoffUntilUtc = resetUtc;
            }
        }
        catch { }
    }

    private static string GetIconDiskCachePath(string iconUrl)
    {
        try
        {
            var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(iconUrl));
            var hex = Convert.ToHexString(hash);
            Directory.CreateDirectory(IconDiskCacheDir);
            return Path.Combine(IconDiskCacheDir, hex + ".bin");
        }
        catch { return Path.Combine(IconDiskCacheDir, "fallback.bin"); }
    }

    private static bool TryReadIconFromDiskCache(string iconUrl, out byte[] bytes)
    {
        bytes = [];
        try
        {
            var path = GetIconDiskCachePath(iconUrl);
            if (!File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (DateTime.UtcNow - info.LastWriteTimeUtc > IconDiskCacheTtl)
                return false;
            bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || bytes.Length > 2 * 1024 * 1024) return false;
            return true;
        }
        catch { return false; }
    }

    private static void TryWriteIconToDiskCache(string iconUrl, byte[] bytes)
    {
        try
        {
            var path = GetIconDiskCachePath(iconUrl);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"Failed to write icon disk cache for '{iconUrl}'.", ex); }
    }

    private static bool TryExtractIconFromGitHubJsonWrapper(byte[] bytes, out byte[] unwrapped)
    {
        unwrapped = bytes;
        if (bytes.Length < 2 || bytes[0] != (byte)'{')
            return false;
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (!doc.RootElement.TryGetProperty("content", out var contentProp) ||
                contentProp.ValueKind != JsonValueKind.String)
                return false;
            var b64 = contentProp.GetString();
            if (string.IsNullOrWhiteSpace(b64))
                return false;
            b64 = b64.Replace("\n", string.Empty).Replace("\r", string.Empty).Replace(" ", string.Empty);
            var decoded = Convert.FromBase64String(b64);
            if (decoded.Length > 0 && decoded.Length <= 2 * 1024 * 1024)
            {
                unwrapped = decoded;
                return true;
            }
        }
        catch { }
        return false;
    }

    private static IconResult DecodeCachedIconBytes(byte[] bytes)
    {
        if (IsSvgContent(bytes))
        {
            try
            {
                return new IconResult(null, System.Text.Encoding.UTF8.GetString(bytes));
            }
            catch { return default; }
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            return new IconResult(new Bitmap(ms), null);
        }
        catch { return default; }
    }

    private static bool IsSvgContent(byte[] bytes)
    {
        var header = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512));
        return header.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            || header.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private static void ParseAndApplyMarketplaceIndex(
        string json,
        List<MarketplaceExtension> marketplaceExtensions,
        List<string> extensionLoadErrors,
        string rootPropertyName = "extensions")
    {
        var jsonOptions = new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        };
        using var doc = JsonDocument.Parse(json, jsonOptions);

        JsonElement? extensionsElement = null;
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var fallbackPropertyName = rootPropertyName.Equals("extensions", StringComparison.OrdinalIgnoreCase) ? "plugins" : "extensions";
            foreach (var propertyName in new[] { rootPropertyName, fallbackPropertyName })
            {
                if (doc.RootElement.TryGetProperty(propertyName, out var element) &&
                    element.ValueKind == JsonValueKind.Array)
                {
                    extensionsElement = element;
                    break;
                }
            }
        }

        if (extensionsElement is null)
            return;

        foreach (var item in extensionsElement.Value.EnumerateArray())
        {
            try
            {
                var entry = ParseMarketplaceExtension(item);
                if (string.IsNullOrWhiteSpace(entry.Id) ||
                    marketplaceExtensions.Any(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase)))
                    continue;
                marketplaceExtensions.Add(entry);
            }
            catch (Exception itemEx)
            {
                var entryId = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "?" : "?";
                extensionLoadErrors.Add($"Skipped malformed marketplace entry '{entryId}': {itemEx.Message}");
                KodoDiagnostics.LogDebug($"Skipped malformed marketplace entry '{entryId}'", itemEx);
            }
        }
    }

    private string? TryReadMarketplaceIndexCache()
    {
        try { return File.Exists(MarketplaceIndexCachePath) ? File.ReadAllText(MarketplaceIndexCachePath, System.Text.Encoding.UTF8) : null; }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Could not read marketplace index cache.", ex); return null; }
    }

    private string? TryReadMarketplaceIndexETag()
    {
        try { return File.Exists(MarketplaceIndexETagPath) ? File.ReadAllText(MarketplaceIndexETagPath).Trim() : null; }
        catch { return null; }
    }

    private void TryWriteMarketplaceIndexCache(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MarketplaceIndexCachePath)!);
            File.WriteAllText(MarketplaceIndexCachePath, json, System.Text.Encoding.UTF8);
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Could not write marketplace index cache.", ex); }
    }

    private static MarketplaceExtension ParseMarketplaceExtension(JsonElement item)
    {
        var id = item.TryGetProperty("id", out var idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
        var declaredVersion = item.TryGetProperty("version", out var versionElement) ? versionElement.GetString() ?? string.Empty : string.Empty;
        var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
        var type = item.TryGetProperty("type", out var typeElement) ? typeElement.GetString() ?? string.Empty : string.Empty;
        var author = item.TryGetProperty("author", out var authorElement) ? authorElement.GetString() ?? string.Empty : string.Empty;
        var description = item.TryGetProperty("description", out var descriptionElement) ? descriptionElement.GetString() ?? string.Empty : string.Empty;
        var rawDownloadUrl = NormalizeGitHubBlobViewerUrl(
            item.TryGetProperty("downloadUrl", out var downloadUrlElement) ? downloadUrlElement.GetString() ?? string.Empty : string.Empty);
        var declaredFileName = item.TryGetProperty("fileName", out var fileNameElement) ? fileNameElement.GetString() ?? string.Empty : string.Empty;
        var iconUrl = NormalizeMarketplaceIconUrl(item);
        var urlFileName = TryGetFileNameFromUrl(rawDownloadUrl);
        var bestKnownVersion = GetHighestKnownExtensionVersion(declaredVersion, declaredFileName, urlFileName);
        var canonicalFileName = GetCanonicalMarketplaceFileName(declaredFileName, urlFileName, bestKnownVersion);
        var canonicalDownloadUrl = NormalizeMarketplaceDownloadUrl(rawDownloadUrl, canonicalFileName);

        var dependencies = item.TryGetProperty("dependencies", out var depsEl) && depsEl.ValueKind == JsonValueKind.Array
            ? depsEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
            : [];
        var fileExtensions = item.TryGetProperty("fileExtensions", out var feEl) && feEl.ValueKind == JsonValueKind.Array
            ? feEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
            : [];
        var languageExtensionIds = item.TryGetProperty("languageExtensionIds", out var leEl) && leEl.ValueKind == JsonValueKind.Array
            ? leEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
            : [];
        var linkedPlugins = ReadLinkedIds(item, "linkedPlugins", "linkedPluginIds");
        var linkedLanguageExtensions = ReadLinkedIds(item, "linkedLanguageExtensions", "linkedLanguageExtensionIds");
        var linkedExtensions = ReadLinkedIds(item, "linkedExtensions", "linkedExtensionIds");

        var os = item.TryGetProperty("os", out var osEl) && osEl.ValueKind == JsonValueKind.Array
            ? osEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
            : [];
        if (os.Length == 0 && item.TryGetProperty("platforms", out var platEl) && platEl.ValueKind == JsonValueKind.Array)
            os = platEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        var arch = item.TryGetProperty("arch", out var archEl) && archEl.ValueKind == JsonValueKind.Array
            ? archEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
            : [];
        if (arch.Length == 0 && item.TryGetProperty("architectures", out var archsEl) && archsEl.ValueKind == JsonValueKind.Array)
            arch = archsEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();

        string? sha256 = null;
        foreach (var key in new[] { "sha256", "checksum", "sha256Checksum" })
        {
            if (item.TryGetProperty(key, out var shaEl) && shaEl.ValueKind == JsonValueKind.String)
            {
                var raw = shaEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(raw)) { sha256 = raw; break; }
            }
        }

        return new MarketplaceExtension
        {
            Id = id,
            Version = bestKnownVersion,
            Name = name,
            Type = type,
            Author = author,
            Description = description,
            DownloadUrl = canonicalDownloadUrl,
            FileName = canonicalFileName,
            IconUrl = iconUrl,
            FileExtensions = fileExtensions,
            LanguageExtensionIds = languageExtensionIds,
            Dependencies = dependencies,
            LinkedPlugins = linkedPlugins,
            LinkedLanguageExtensions = linkedLanguageExtensions,
            LinkedExtensions = linkedExtensions,
            Os = os,
            Arch = arch,
            Sha256 = sha256
        };
    }

    internal static bool IsCompatibleWithCurrentOS(MarketplaceExtension ext)
    {
        if (ext.Os.Length > 0)
        {
            var current = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "unknown";
            var match = false;
            var hasKnown = false;
            foreach (var token in ext.Os)
            {
                var t = token.Trim().ToLowerInvariant();
                if (t is "windows" or "win" or "win32" or "win64") { hasKnown = true; if (current == "windows") match = true; }
                else if (t is "linux") { hasKnown = true; if (current == "linux") match = true; }
                else if (t is "macos" or "mac" or "osx" or "darwin") { hasKnown = true; if (current == "macos") match = true; }
                else if (t is "any" or "all" or "cross-platform" or "crossplatform") { hasKnown = true; match = true; }
            }
            if (hasKnown && !match) return false;
        }
        if (ext.Arch.Length > 0)
        {
            var currentArch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var match = false;
            var hasKnown = false;
            foreach (var token in ext.Arch)
            {
                var t = token.Trim().ToLowerInvariant();
                if (t is "x64" or "x86_64" or "amd64") { hasKnown = true; if (currentArch == "x64") match = true; }
                else if (t is "arm64" or "aarch64") { hasKnown = true; if (currentArch == "arm64") match = true; }
                else if (t is "x86" or "i386" or "i686") { hasKnown = true; if (currentArch == "x86") match = true; }
                else if (t is "any" or "all") { hasKnown = true; match = true; }
            }
            if (hasKnown && !match) return false;
        }
        return true;
    }

    private static string NormalizeMarketplaceIconUrl(JsonElement item)
    {
        var rawIcon = string.Empty;
        foreach (var propertyName in new[] { "iconUrl", "icon", "iconPath" })
        {
            if (item.TryGetProperty(propertyName, out var iconElement) &&
                iconElement.ValueKind == JsonValueKind.String)
            {
                rawIcon = iconElement.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(rawIcon))
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(rawIcon))
            return string.Empty;

        if (Uri.TryCreate(rawIcon, UriKind.Absolute, out _))
        {
            var normalized = NormalizeGitHubUrl(rawIcon);
            return TryConvertKodoApiUrlToRaw(normalized, out var raw) ? raw : normalized;
        }

        var relativePath = rawIcon.Trim().TrimStart('/');
        return $"https://raw.githubusercontent.com/{KodoExtensionsOwner}/{KodoExtensionsRepo}/main/{relativePath}";
    }

    private static bool TryConvertKodoApiUrlToRaw(string apiUrl, out string rawUrl)
    {
        rawUrl = apiUrl;
        if (!TryParseGitHubContentsUrl(apiUrl, out var owner, out var repo, out var path))
            return false;
        if (!IsKodoExtensionsRepo(owner, repo))
            return false;
        rawUrl = $"https://raw.githubusercontent.com/{owner}/{repo}/main/{path}";
        return true;
    }

    private void SyncMarketplaceInstallStates()
    {
        foreach (var installedExtension in LoadedExtensions)
            installedExtension.IsUpdateAvailable = false;

        foreach (var entry in MarketplaceExtensions)
        {
            var localExt = GetPreferredLoadedExtension(entry.Id);
            var isUpdateAvailable = localExt is not null && CompareExtensionVersions(entry.Version, localExt.Version) > 0;

            entry.SetOsBlocked(!IsCompatibleWithCurrentOS(entry));
            entry.SetInstalledState(localExt, isUpdateAvailable);
            if (localExt is not null)
                localExt.IsUpdateAvailable = isUpdateAvailable;
        }

        RefreshExtensionLinks();
        RaiseMany(nameof(AvailableExtensionUpdatesCount), nameof(IsExtensionUpdateBannerVisible), nameof(ExtensionUpdatesBannerText), nameof(AutoUpdateExtensionsStatusText));
        NotifyExtensionActionStateChanged();
        NotifyExtensionFiltersChanged();
        RefreshQuickAccessHintsAfterContextChange();
    }

    private void RefreshExtensionLinks()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var connections = new Dictionary<string, List<(string Id, string Kind)>>(StringComparer.OrdinalIgnoreCase);

        void Register(string? id, string? name, string? kind)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            var key = id.Trim();
            if (!string.IsNullOrWhiteSpace(name)) names[key] = name.Trim();
            var normalized = NormalizeLinkedExtensionKind(kind);
            if (normalized.Length > 0) kinds[key] = normalized;
        }

        string LoadedKind(LoadedExtension ext)
        {
            var kind = NormalizeLinkedExtensionKind(ext.Type);
            if (kind.Length > 0) return kind;
            if (ext.HasPlugin) return "plugin";
            if (ext.HasLanguagePlugin || ext.Extensions.Length > 0) return "language";
            return string.Empty;
        }

        void AddEdge(string sourceId, string targetId, string? targetKindHint)
        {
            if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(targetId)) return;
            var source = sourceId.Trim();
            var target = targetId.Trim();
            if (source.Equals(target, StringComparison.OrdinalIgnoreCase)) return;
            var targetKind = kinds.TryGetValue(target, out var knownTarget) && knownTarget.Length > 0
                ? knownTarget
                : NormalizeLinkedExtensionKind(targetKindHint);
            if (targetKind.Length > 0 && !kinds.ContainsKey(target)) kinds[target] = targetKind;
            var sourceKind = kinds.TryGetValue(source, out var knownSource) ? knownSource : string.Empty;
            AddExtensionConnection(connections, source, target, targetKind);
            AddExtensionConnection(connections, target, source, sourceKind);
        }

        foreach (var ext in MarketplaceExtensions)
            Register(ext.Id, ext.Name, ext.Type);
        foreach (var ext in LoadedExtensions)
            Register(ext.Id, ext.Name, LoadedKind(ext));

        foreach (var ext in MarketplaceExtensions)
        {
            foreach (var id in ext.LinkedPlugins) AddEdge(ext.Id, id, "plugin");
            foreach (var id in ext.LinkedLanguageExtensions) AddEdge(ext.Id, id, "language");
            foreach (var id in ext.LinkedExtensions) AddEdge(ext.Id, id, null);
        }
        foreach (var ext in LoadedExtensions)
        {
            foreach (var id in ext.LinkedPlugins) AddEdge(ext.Id, id, "plugin");
            foreach (var id in ext.LinkedLanguageExtensions) AddEdge(ext.Id, id, "language");
            foreach (var id in ext.LinkedExtensions) AddEdge(ext.Id, id, null);
        }

        string DisplayName(string id) => names.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name) ? name : id;
        foreach (var ext in MarketplaceExtensions)
        {
            var pluginIds = new List<string>();
            var languageIds = new List<string>();
            var seenPluginIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenLanguageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (connections.TryGetValue(ext.Id, out var linked))
            {
                foreach (var (id, kind) in linked.OrderBy(entry => DisplayName(entry.Id), StringComparer.OrdinalIgnoreCase))
                {
                    if (kind == "plugin" && seenPluginIds.Add(id)) pluginIds.Add(id);
                    else if (kind == "language" && seenLanguageIds.Add(id)) languageIds.Add(id);
                }
            }
            ext.SetLinkedExtensions(
                pluginIds.ToArray(),
                languageIds.ToArray(),
                string.Join(", ", pluginIds.Select(DisplayName)),
                string.Join(", ", languageIds.Select(DisplayName)));
        }
    }

    private static string NormalizeLinkedExtensionKind(string? kind)
    {
        var value = (kind ?? string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "plugin" or "plugins" => "plugin",
            "language" or "languages" or "language-extension" or "languageextension" => "language",
            _ => string.Empty
        };
    }

    private static void AddExtensionConnection(Dictionary<string, List<(string Id, string Kind)>> connections, string sourceId, string targetId, string kind)
    {
        if (!connections.TryGetValue(sourceId, out var list))
        {
            list = new List<(string Id, string Kind)>();
            connections[sourceId] = list;
        }
        if (!list.Any(entry => string.Equals(entry.Id, targetId, StringComparison.OrdinalIgnoreCase) && string.Equals(entry.Kind, kind, StringComparison.OrdinalIgnoreCase)))
            list.Add((targetId, kind));
    }

    private bool _offlineNoticeShown;

    private MarketplaceExtension? _selectedMarketplaceExtension;

    public MarketplaceExtension? SelectedMarketplaceExtension
    {
        get => _selectedMarketplaceExtension;
        set
        {
            if (ReferenceEquals(_selectedMarketplaceExtension, value)) return;
            if (_selectedMarketplaceExtension is not null) _selectedMarketplaceExtension.IsSelected = false;
            _selectedMarketplaceExtension = value;
            if (value is not null) value.IsSelected = true;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsExtensionDetailOpen));
            OnPropertyChanged(nameof(MarketplaceGridColumns));
        }
    }

    public bool IsExtensionDetailOpen => _selectedMarketplaceExtension is not null;

    public int MarketplaceGridColumns => IsExtensionDetailOpen ? 2 : 3;

    private void ReconcileSelectedMarketplaceExtension()
    {
        var selected = _selectedMarketplaceExtension;
        if (selected is null) return;

        var current = MarketplaceExtensions.FirstOrDefault(e => string.Equals(e.Id, selected.Id, StringComparison.OrdinalIgnoreCase))
                      ?? CompilerExtensions.FirstOrDefault(e => string.Equals(e.Id, selected.Id, StringComparison.OrdinalIgnoreCase));
        if (!ReferenceEquals(current, selected)) SelectedMarketplaceExtension = current;
    }

    private void MarketplaceTile_OnTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Border { Tag: MarketplaceExtension extension } tile) return;
        if (e.Source is Visual source &&
            source.GetSelfAndVisualAncestors().TakeWhile(v => !ReferenceEquals(v, tile)).Any(v => v is Button))
            return;

        SelectedMarketplaceExtension = ReferenceEquals(SelectedMarketplaceExtension, extension) ? null : extension;
    }

    private void CloseExtensionDetailButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.marketplace-close-detail");
        SelectedMarketplaceExtension = null;
    }

    private void ExtensionDetailInstallButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsCompilersTabSelected) InstallCompilerExtensionButton_OnClick(sender, e);
        else InstallMarketplaceExtensionButton_OnClick(sender, e);
    }

    private void NotifyExtensionFiltersChanged()
    {
        if (_extensionFilterBatchDepth > 0)
        {
            _pendingExtensionFilterNotify = true;
            return;
        }
        NotifyExtensionFiltersChangedCore();
    }

    private static bool SyncMarketplaceExtensionCollection(ObservableCollection<MarketplaceExtension> target, IList<MarketplaceExtension> source)
        => SyncObservableCollection(target, source, e => e.Id, (existing, incoming) =>
        {
            if (existing.IconImage is not null && incoming.IconImage is null) incoming.IconImage = existing.IconImage;
            if (existing.SvgData is not null && incoming.SvgData is null) incoming.SvgData = existing.SvgData;
        });

    private async Task InstallMarketplaceExtensionAsync(MarketplaceExtension marketplaceExtension, HashSet<string>? installChain = null, bool showLoadingIndicator = true, bool promptForLinked = true)
    {
        if (marketplaceExtension.IsInstalling || (marketplaceExtension.IsInstalled && !marketplaceExtension.IsUpdateAvailable))
            return;

        installChain ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!installChain.Add(marketplaceExtension.Id))
        {
            ExtensionsStatusText = $"Skipping {marketplaceExtension.Name}: dependency cycle detected ({string.Join(" -> ", installChain)} -> {marketplaceExtension.Id}).";
            return;
        }

        if (!IsCompatibleWithCurrentOS(marketplaceExtension))
        {
            ExtensionsStatusText = $"{marketplaceExtension.Name} is not available for this OS/arch and was skipped.";
            installChain.Remove(marketplaceExtension.Id);
            return;
        }

        RefreshMarketplaceConnectivityState();
        using var loading = showLoadingIndicator
            ? BeginAppLoading($"Installing {marketplaceExtension.Name}")
            : null;
        marketplaceExtension.IsInstalling = true;
        NotifyExtensionActionStateChanged();
        var action = marketplaceExtension.IsUpdateAvailable ? "Updating" : "Installing";
        marketplaceExtension.InstallButtonText = $"{action}...";
        ExtensionsStatusText = $"{action} {marketplaceExtension.Name}...";
        loading?.Report(0.05);

        try
        {
            EnsureExtensionsFolder();
            var wasUpdate = marketplaceExtension.IsUpdateAvailable;
            var installedExtension = GetPreferredLoadedExtension(marketplaceExtension.Id);
            var outputPath = ResolveExtensionInstallPath(marketplaceExtension, installedExtension);

            loading?.Report(0.15);
            var bytes = await RunWithGitHubTimeoutAsync(
                $"Extension download - {marketplaceExtension.Name}",
                async ct =>
                {
                    var downloadUrls = BuildExtensionDownloadUrlCandidates(marketplaceExtension.DownloadUrl);
                    foreach (var downloadUrl in downloadUrls)
                    {

                        using var downloadRequest = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
                        if (IsGitHubContentsApiUrl(downloadUrl))
                            downloadRequest.Headers.Accept.ParseAdd("application/vnd.github.raw+json");

                        using var downloadResponse = await MarketplaceHttpClient.SendAsync(
                            downloadRequest, HttpCompletionOption.ResponseContentRead, ct);
                        if (!downloadResponse.IsSuccessStatusCode)
                            continue;

                        return await downloadResponse.Content.ReadAsByteArrayAsync(ct);
                    }

                    throw new HttpRequestException($"Unable to download extension package from any known location for {marketplaceExtension.Name}.");
                });

            loading?.Report(0.45);
            ValidateDownloadedExtensionPackage(marketplaceExtension, bytes);
            var installPath = Path.GetFullPath(outputPath);
            var stagedPath = await StageExtensionPackageAsync(installPath, bytes);
            try
            {
                File.Move(stagedPath, installPath, overwrite: true);
                DeleteInstalledExtensionSources(marketplaceExtension.Id, installPath);
            }
            finally
            {
                try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
            }
            NormalizeKoxManifestVersion(installPath);
            loading?.Report(0.65);

            await RefreshExtensionsDataAsync(force: true, suppressWatchdog: true, showLoadingIndicator: false);
            ExtensionsStatusText = $"{marketplaceExtension.Name} {(wasUpdate ? "updated" : "installed")}.";
            loading?.Report(0.8);

            if (marketplaceExtension.Dependencies.Length > 0)
            {
                foreach (var depId in marketplaceExtension.Dependencies)
                {
                    var dep = MarketplaceExtensions.FirstOrDefault(m => m.Id.Equals(depId, StringComparison.OrdinalIgnoreCase));
                    if (dep is null) continue;
                    if (dep.IsInstalled) continue;
                    ExtensionsStatusText = $"Installing dependency {dep.Name} for {marketplaceExtension.Name}...";
                    await InstallMarketplaceExtensionAsync(dep, installChain, showLoadingIndicator, promptForLinked: false);
                }
            }

            if (promptForLinked)
                await PromptAndInstallLinkedExtensionsAsync(marketplaceExtension, installChain, showLoadingIndicator);

            var installedExt = GetPreferredLoadedExtension(marketplaceExtension.Id);
            if (installedExt != null && installedExt.HasLsp)
            {
                await EnsureLspDependenciesForExtensionAsync(installedExt).ConfigureAwait(false);
            }
            loading?.Report(1);
        }
        catch (Exception ex)
        {
            marketplaceExtension.SetInstalledState(
                GetPreferredLoadedExtension(marketplaceExtension.Id),
                marketplaceExtension.IsUpdateAvailable);
            RefreshMarketplaceConnectivityState($"Extension install - {marketplaceExtension.Name}", ex);
            ExtensionsStatusText = $"Failed to install {marketplaceExtension.Name}: {ex.Message}";
            await ShowWarningDialogAsync($"Extension install - {marketplaceExtension.Name}", ex);
        }
        finally
        {
            installChain.Remove(marketplaceExtension.Id);
            marketplaceExtension.IsInstalling = false;
            NotifyExtensionActionStateChanged();
            SyncMarketplaceInstallStates();
        }
    }

    private async Task PromptAndInstallLinkedExtensionsAsync(MarketplaceExtension marketplaceExtension, HashSet<string>? installChain, bool showLoadingIndicator)
    {
        var current = MarketplaceExtensions.FirstOrDefault(e => string.Equals(e.Id, marketplaceExtension.Id, StringComparison.OrdinalIgnoreCase)) ?? marketplaceExtension;
        var linkedIds = current.LinkedPluginIds.Concat(current.LinkedLanguageExtensionIds)
            .Where(id => !string.Equals(id, current.Id, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (linkedIds.Count == 0) return;

        var linkedExtensions = new List<MarketplaceExtension>();
        var names = new List<string>();
        foreach (var id in linkedIds)
        {
            var linked = MarketplaceExtensions.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (linked is null || (linked.IsInstalled && !linked.IsUpdateAvailable)) continue;
            if (linkedExtensions.Any(e => string.Equals(e.Id, linked.Id, StringComparison.OrdinalIgnoreCase))) continue;
            linkedExtensions.Add(linked);
            names.Add(linked.Name);
        }
        if (linkedExtensions.Count == 0) return;

        var shouldInstall = await ShowConfirmationDialogAsync(
            "Install linked extensions?",
            $"{current.Name} is linked with the following extension(s):\n\n" +
            $"  {string.Join(", ", names)}\n\n" +
            $"Install the linked extension(s) as well? {current.Name} will still install if you skip.",
            confirmLabel: "Install linked",
            cancelLabel: "Skip");
        if (!shouldInstall) return;

        foreach (var linked in linkedExtensions)
        {
            if (linked.IsInstalled && !linked.IsUpdateAvailable) continue;
            try
            {
                await InstallMarketplaceExtensionAsync(linked, installChain, showLoadingIndicator, promptForLinked: false);
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"Failed to install linked extension '{linked.Id}' for '{current.Name}'.", ex);
            }
        }
    }

    private async Task EnsureLspDependenciesForExtensionAsync(LoadedExtension installed)
    {
        var lspSettings = BuildLspResolverSettings();
        foreach (var cfg in installed.AllLspConfigurations.ToList())
        {
            try
            {
                LspProviderRegistry.RegisterConsumer(cfg.EffectiveProviderId, installed.Id);
                var res = await LspServerResolver.ResolveAsync(cfg, lspSettings, installed.Id).ConfigureAwait(false);
                installed.LspProviderStatuses[cfg.EffectiveProviderId] = (res.ToDependencyStatus(), res.Error);
                installed.LspStatus = res.ToDependencyStatus();
                installed.LspStatusMessage = res.Error;
                LspProviderRegistry.SetStatus(cfg.EffectiveProviderId, res.ToDependencyStatus(), res.Error, res.Version, res.ExecutablePath, res.Source == LspServerSource.Managed);

                if (res.IsReady)
                {
                    KodoDiagnostics.LogDebug($"LSP dependency ready for {installed.Id} provider {cfg.EffectiveProviderId} source={res.Source}");
                    continue;
                }

                if (res.Source == LspServerSource.Incompatible)
                {
                    if (res.CanInstall && cfg.AllowAutoInstall)
                    {
                        if (_lspAutoInstall)
                        {
                            await PromptAndInstallLspAsync(installed, res, autoInstall: true).ConfigureAwait(false);
                        }
                        else
                        {
                            var provider = cfg.DisplayName ?? cfg.EffectiveProviderId;
                            var shouldInstall = await TryShowConfirmationDialogAsync(
                                $"{installed.Name} – language server update required",
                                $"{installed.Name} requires {provider} version {cfg.Version}, but installed {res.Version ?? "unknown"} is incompatible.\n\nInstall compatible version?",
                                confirmLabel: $"Install {provider}",
                                cancelLabel: "Not now").ConfigureAwait(false);
                            if (shouldInstall == true) await PromptAndInstallLspAsync(installed, res, autoInstall: false).ConfigureAwait(false);
                            else if (shouldInstall == false)
                            {
                                installed.LspStatus = LspDependencyStatus.Declined;
                                LspProviderRegistry.SetStatus(cfg.EffectiveProviderId, LspDependencyStatus.Declined, "User declined update");
                                ExtensionsStatusText = $"{installed.Name}: Using incompatible {provider} ({res.Version}). Diagnostics may be inaccurate.";
                            }
                        }
                    }
                    else
                    {
                        ExtensionsStatusText = res.Error ?? $"{installed.Name}: Incompatible {cfg.EffectiveProviderId}";
                        KodoDiagnostics.LogDebug($"LSP incompatible and cannot auto-install for {installed.Id}");
                    }
                    continue;
                }

                if (res.Source == LspServerSource.Installable)
                {
                    if (_lspAutoInstall && cfg.AllowAutoInstall)
                    {
                        await PromptAndInstallLspAsync(installed, res, autoInstall: true).ConfigureAwait(false);
                    }
                    else if (cfg.AllowAutoInstall)
                    {
                        var provider = cfg.DisplayName ?? cfg.EffectiveProviderId;
                        var shouldInstall = await TryShowConfirmationDialogAsync(
                            $"{installed.Name} – language server required",
                            $"{installed.Name} installed, but '{provider}' is missing.\n\nWithout it, Kodo uses embedded diagnostics (may show false positives).\n\nInstall {provider} now?",
                            confirmLabel: $"Install {provider}",
                            cancelLabel: "Use embedded").ConfigureAwait(false);
                        if (shouldInstall == true) await PromptAndInstallLspAsync(installed, res, autoInstall: false).ConfigureAwait(false);
                        else if (shouldInstall == false)
                        {
                            installed.LspStatus = LspDependencyStatus.Declined;
                            LspProviderRegistry.SetStatus(cfg.EffectiveProviderId, LspDependencyStatus.Declined, "User declined");
                            _lspDismissedInstallPrompts.Add(installed.Id);
                            SaveSettings(immediate: true);
                            ExtensionsStatusText = $"{installed.Name}: Using embedded diagnostics.";
                            KodoDiagnostics.LogDebug($"User declined LSP install for {installed.Id} provider {cfg.EffectiveProviderId}");
                        }
                    }
                    else
                    {
                        installed.LspStatus = LspDependencyStatus.Disabled;
                        ExtensionsStatusText = $"{installed.Name}: {cfg.EffectiveProviderId} auto-install disabled; manual install required.";
                    }
                    continue;
                }

                if (res.Source == LspServerSource.RuntimeMissing)
                {
                    installed.LspStatus = LspDependencyStatus.RuntimeMissing;
                    var msg = res.Error ?? $"Runtime '{cfg.Runtime}' is required for {installed.Name}.";
                    KodoDiagnostics.LogDebug($"LSP runtime missing for {installed.Id} provider {cfg.EffectiveProviderId}: {msg}");
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        ExtensionsStatusText = msg;
                        if (!_lspMissingNotified.Add($"{installed.Id}:{cfg.EffectiveProviderId}:runtime"))
                            return;
                        await ShowWarningDialogAsync($"{installed.Name} – runtime required", new InvalidOperationException($"{msg}\n\nPlease install {cfg.Runtime} and restart Kodo."));
                    });
                    continue;
                }

                if (res.Source == LspServerSource.ManualRequired || res.Source == LspServerSource.Missing)
                {
                    ExtensionsStatusText = res.Error ?? $"{installed.Name}: {cfg.EffectiveProviderId} not found";
                    KodoDiagnostics.LogDebug($"LSP manual required/missing for {installed.Id} provider {cfg.EffectiveProviderId}: {res.Error}");
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        await ShowWarningDialogAsync($"{installed.Name} – language server not found", new FileNotFoundException($"{res.Error}\n\nInstall {cfg.DisplayName ?? cfg.EffectiveProviderId} manually and ensure it is on PATH."));
                    });
                    continue;
                }

                if (res.Source == LspServerSource.Disabled)
                {
                    KodoDiagnostics.LogDebug($"LSP disabled for {installed.Id}");
                    continue;
                }
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"EnsureLspDependencies failed for {installed.Id} provider {cfg.EffectiveProviderId}", ex);
                ExtensionsStatusText = $"LSP check failed for {cfg.EffectiveProviderId}: {ex.Message}";
            }
        }
        InvalidateLspResolutionCaches();
        InvalidateDotnetProjectCache();
        LspProviderRegistry.RefreshFromLoadedExtensions(LoadedExtensions);
    }

    private static void ValidateDownloadedExtensionPackage(MarketplaceExtension marketplaceExtension, byte[] packageBytes)
    {
        if (!string.IsNullOrWhiteSpace(marketplaceExtension.Sha256))
        {
            var expected = marketplaceExtension.Sha256!.Trim().ToLowerInvariant().Replace(" ", "").Replace("0x", "");
            var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(packageBytes)).ToLowerInvariant();
            if (!actual.Equals(expected, StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"Checksum mismatch for {marketplaceExtension.Name}. Expected {expected}, got {actual}.");
        }
        using var ms = new MemoryStream(packageBytes, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
        var manifestEntry = archive.GetEntry("manifest.json")
            ?? archive.Entries.FirstOrDefault(e => string.Equals(e.Name, "manifest.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"Downloaded package for {marketplaceExtension.Name} is missing manifest.json.");

        using var manifestStream = manifestEntry.Open();
        using var manifestDoc = JsonDocument.Parse(manifestStream);
        var manifest = manifestDoc.RootElement;
        var manifestId = manifest.TryGetProperty("id", out var idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
        var manifestVersion = manifest.TryGetProperty("version", out var versionElement) ? versionElement.GetString() ?? string.Empty : string.Empty;

        if (!string.Equals(manifestId, marketplaceExtension.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Downloaded package id '{manifestId}' does not match expected id '{marketplaceExtension.Id}'.");
        }

        if (CompareExtensionVersions(manifestVersion, marketplaceExtension.Version) < 0)
        {
            throw new InvalidDataException(
                $"Downloaded package version '{manifestVersion}' is older than the marketplace version '{marketplaceExtension.Version}'.");
        }
    }

    private static async Task<string> StageExtensionPackageAsync(string outputPath, byte[] packageBytes)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new IOException("Extension install path has no parent directory.");
        Directory.CreateDirectory(directory);
        var stagedPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(packageBytes, 0, packageBytes.Length);
                stream.Flush(flushToDisk: true);
            }
            return stagedPath;
        }
        catch
        {
            try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
            throw;
        }
    }

    private static IEnumerable<string> BuildExtensionDownloadUrlCandidates(string downloadUrl)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<string>();

        void Add(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return;
            if (seen.Add(url))
                candidates.Add(url);
        }

        Add(downloadUrl);

        if (TryParseGitHubContentsUrl(downloadUrl, out _, out _, out var path))
        {
            var suffix = GetExtensionPackageRelativePath(path);
            Add(BuildGitHubContentsUrl("Kodo-IDE", "Kodo-Extensions", PrefixExtensionPath("Extensions", suffix)));
        }
        else if (TryParseGitHubRawUrl(downloadUrl, out _, out _, out var rawPath))
        {
            var suffix = GetExtensionPackageRelativePath(rawPath);
            Add(BuildGitHubContentsUrl("Kodo-IDE", "Kodo-Extensions", PrefixExtensionPath("Extensions", suffix)));
        }

        return candidates;
    }

    private static IEnumerable<string> BuildIconUrlCandidates(string iconUrl)
    {
        yield return iconUrl;
        if (TryParseGitHubRawUrl(iconUrl, out var owner, out var repo, out var path))
            yield return BuildGitHubContentsUrl(owner, repo, path);
    }

    private static bool TryParseGitHubContentsUrl(string url, out string owner, out string repo, out string path)
    {
        owner = string.Empty;
        repo = string.Empty;
        path = string.Empty;

        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri.AbsolutePath.TrimStart('/').Split('/');
        if (segments.Length < 5 ||
            !segments[0].Equals("repos", StringComparison.OrdinalIgnoreCase) ||
            !segments[3].Equals("contents", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        owner = segments[1];
        repo = segments[2];
        path = string.Join("/", segments, 4, segments.Length - 4);
        return true;
    }

    private static bool TryParseGitHubRawUrl(string url, out string owner, out string repo, out string path)
    {
        owner = string.Empty;
        repo = string.Empty;
        path = string.Empty;

        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri.AbsolutePath.TrimStart('/').Split('/');
        if (segments.Length < 4)
            return false;

        owner = segments[0];
        repo = segments[1];
        path = string.Join("/", segments, 3, segments.Length - 3);
        return true;
    }

    private static string GetExtensionPackageRelativePath(string path)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        var segments = normalized.Split('/', 2);
        if (segments.Length == 2 &&
            (segments[0].Equals("Extensions", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("Official_Extensions", StringComparison.OrdinalIgnoreCase)))
        {
            return segments[1];
        }

        return normalized;
    }

    private async Task UninstallExtensionAsync(LoadedExtension extension)
    {
        if (string.IsNullOrWhiteSpace(extension.SourcePath))
        {
            ExtensionsStatusText = $"Cannot uninstall {extension.Name}: missing source path.";
            return;
        }

        using var loading = BeginAppLoading($"Uninstalling {extension.Name}");
        loading.Report(0.1);

        try
        {
            var providerIds = extension.AllLspConfigurations.Select(c => c.EffectiveProviderId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var resolvedPath = Path.GetFullPath(extension.SourcePath);
            if (!IsPathInsideDirectory(resolvedPath, ExtensionsFolderPath) &&
                !IsPathInsideDirectory(resolvedPath, ProjectExtensionsFolderPath))
            {
                ExtensionsStatusText = $"Cannot uninstall {extension.Name}: source is outside the Extensions folders.";
                return;
            }

            if (extension.IsDirectorySource)
            {
                if (Directory.Exists(resolvedPath))
                    Directory.Delete(resolvedPath, recursive: true);
            }
            else
            {
                if (File.Exists(resolvedPath))
                    File.Delete(resolvedPath);
            }

            if (_disabledExtensions.Remove(extension.Id))
                SaveSettings();
            loading.Report(0.5);

            await RefreshExtensionsDataAsync(force: true, suppressWatchdog: true, showLoadingIndicator: false);
            loading.Report(0.8);

            foreach (var pid in providerIds)
            {
                LspProviderRegistry.UnregisterConsumer(pid, extension.Id);
                if (LspProviderRegistry.HasOtherConsumers(pid, extension.Id))
                {
                    KodoDiagnostics.LogDebug($"LSP provider '{pid}' stays installed – still required by other extensions.");
                }
                else
                {
                    KodoDiagnostics.LogDebug($"LSP provider '{pid}' now has no consumers but is kept (no auto-cleanup).");
                }
            }
            InvalidateLspResolutionCaches();
            InvalidateDotnetProjectCache();
            LspProviderRegistry.RefreshFromLoadedExtensions(LoadedExtensions);

            ExtensionsStatusText = $"{extension.Name} uninstalled.";
            loading.Report(1);
        }
        catch (Exception ex)
        {
            ExtensionsStatusText = $"Failed to uninstall {extension.Name}: {ex.Message}";
            await ShowWarningDialogAsync($"Extension uninstall - {extension.Name}", ex);
        }
    }

    private async void InstallMarketplaceExtensionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MarketplaceExtension marketplaceExtension })
        {
            RecordPassiveAction("cmd.marketplace-install");
            await InstallMarketplaceExtensionAsync(marketplaceExtension);
        }
    }

    private async void UninstallExtensionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LoadedExtension extension }) return;
        RecordPassiveAction("cmd.marketplace-uninstall");

        var confirmed = await ShowConfirmationDialogAsync(
            "Uninstall extension?",
            $"This removes '{extension.Name}' from disk and disables it immediately. This can't be undone.",
            confirmLabel: "Uninstall",
            isDestructive: true);

        if (!confirmed) return;

        await UninstallExtensionAsync(extension);
    }

    private async void ToggleExtensionEnabledButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LoadedExtension extension }) return;
        RecordPassiveAction("cmd.marketplace-toggle-enabled");
        await SetExtensionEnabledAsync(extension, extension.IsDisabled);
    }

    private async Task SetExtensionEnabledAsync(LoadedExtension extension, bool enabled)
    {
        var updated = new HashSet<string>(_disabledExtensions, StringComparer.OrdinalIgnoreCase);
        if (enabled) updated.Remove(extension.Id);
        else updated.Add(extension.Id);
        _disabledExtensions = updated;

        if (!enabled && extension.ThemeDefinition is not null &&
            string.Equals(extension.ThemeCardThemeId, _currentThemeName, StringComparison.OrdinalIgnoreCase))
        {
            ApplyTheme("Dark");
        }

        SaveSettings();
        await RefreshExtensionsDataAsync(force: true, suppressWatchdog: true, showLoadingIndicator: false);
        ExtensionsStatusText = enabled ? $"{extension.Name} enabled." : $"{extension.Name} disabled.";
    }

    private IEnumerable<LoadedExtension> SortInstalledExtensions(IEnumerable<LoadedExtension> source) =>
        SelectedExtensionSort switch
        {
            ExtensionSortModes.ReverseAlphabetical => source.OrderByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase),
            ExtensionSortModes.RecentlyInstalled => source
                .OrderByDescending(e => e.InstalledOnUtc ?? DateTime.MinValue)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            ExtensionSortModes.UpdatesAvailable => source
                .OrderByDescending(e => e.IsUpdateAvailable)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            _ => source.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
        };

    private IEnumerable<MarketplaceExtension> SortMarketplaceExtensions(IEnumerable<MarketplaceExtension> source) =>
        SelectedExtensionSort switch
        {
            ExtensionSortModes.ReverseAlphabetical => source.OrderByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase),
            ExtensionSortModes.RecentlyInstalled => source
                .OrderByDescending(e => e.InstalledOnUtc.HasValue)
                .ThenByDescending(e => e.InstalledOnUtc ?? DateTime.MinValue)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            ExtensionSortModes.UpdatesAvailable => source
                .OrderBy(GetMarketplaceUpdatePriority)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            _ => source.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
        };

    private static int GetMarketplaceUpdatePriority(MarketplaceExtension extension)
    {
        if (extension.IsUpdateAvailable)
            return 0;
        if (!extension.IsInstalled)
            return 1;
        return 2;
    }

    private static void ReplaceMarketplaceIcon(MarketplaceExtension extension, IconResult icon)
    {
        if (icon.Bitmap is not null)
        {
            if (ReferenceEquals(extension.IconImage, icon.Bitmap)) return;
            extension.IconImage = icon.Bitmap;
            extension.SvgData = null;
        }
        else if (icon.SvgData is not null)
        {
            extension.IconImage = null;
            extension.SvgData = icon.SvgData;
        }
    }

    private void TryWriteMarketplaceIndexETag(string etag)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MarketplaceIndexETagPath)!);
            File.WriteAllText(MarketplaceIndexETagPath, etag);
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Could not write marketplace index ETag.", ex); }
    }

    private void NotifyExtensionActionStateChanged()
    {
        OnPropertyChanged(nameof(CanUpdateAllExtensions));
        OnPropertyChanged(nameof(UpdateAllExtensionsButtonText));
    }

    private MarketplaceExtension? GetMarketplaceExtensionForInstalled(LoadedExtension extension) =>
        MarketplaceExtensions.FirstOrDefault(entry =>
            entry.Id.Equals(extension.Id, StringComparison.OrdinalIgnoreCase));

    private static string GetCanonicalMarketplaceFileName(string declaredFileName, string urlFileName, string bestKnownVersion)
    {
        var baseFileName = !string.IsNullOrWhiteSpace(declaredFileName)
            ? declaredFileName
            : !string.IsNullOrWhiteSpace(urlFileName) && !string.Equals(urlFileName, "extension.kox", StringComparison.OrdinalIgnoreCase)
                ? urlFileName
                : string.Empty;

        if (string.IsNullOrWhiteSpace(baseFileName))
            return string.Empty;

        if (string.IsNullOrWhiteSpace(bestKnownVersion))
            return baseFileName;

        var fileVersion = ExtractVersionFromName(baseFileName);
        if (string.IsNullOrWhiteSpace(fileVersion))
            return baseFileName;

        return string.Equals(fileVersion, bestKnownVersion, StringComparison.OrdinalIgnoreCase)
            ? baseFileName
            : ReplaceVersionInValue(baseFileName, fileVersion, bestKnownVersion);
    }

    private static string NormalizeMarketplaceDownloadUrl(string rawDownloadUrl, string canonicalFileName)
    {
        if (string.IsNullOrWhiteSpace(rawDownloadUrl) || string.IsNullOrWhiteSpace(canonicalFileName))
            return rawDownloadUrl;

        if (!Uri.TryCreate(rawDownloadUrl, UriKind.Absolute, out var uri))
            return rawDownloadUrl;

        var absolutePath = uri.AbsolutePath;
        var lastSlashIndex = absolutePath.LastIndexOf('/');
        if (lastSlashIndex < 0)
            return rawDownloadUrl;

        var pathPrefix = absolutePath[..(lastSlashIndex + 1)];
        var normalizedPath = pathPrefix + Uri.EscapeDataString(canonicalFileName);
        var builder = new UriBuilder(uri) { Path = normalizedPath };
        return builder.Uri.ToString();
    }

    private static bool IsKodoExtensionsRepo(string owner, string repo) =>
        owner.Equals(KodoExtensionsOwner, StringComparison.OrdinalIgnoreCase) &&
        repo.Equals(KodoExtensionsRepo, StringComparison.OrdinalIgnoreCase);

    private static bool SyncObservableCollection<T, TKey>(
        ObservableCollection<T> target,
        IList<T> source,
        Func<T, TKey> keySelector,
        Action<T, T>? merge = null)
        where TKey : notnull
    {
        var changed = false;
        var dedupedSource = source
            .GroupBy(keySelector)
            .Select(group => group.First())
            .ToList();
        var sourceByKey = dedupedSource.ToDictionary(keySelector);

        for (var i = target.Count - 1; i >= 0; i--)
        {
            var key = keySelector(target[i]);
            if (!sourceByKey.ContainsKey(key))
            {
                target.RemoveAt(i);
                changed = true;
            }
        }

        var targetIndexByKey = new Dictionary<TKey, int>();
        for (var i = 0; i < target.Count; i++)
            targetIndexByKey[keySelector(target[i])] = i;

        for (var i = 0; i < dedupedSource.Count; i++)
        {
            var item = dedupedSource[i];
            var key = keySelector(item);
            var existingIndex = targetIndexByKey.TryGetValue(key, out var foundIndex) ? foundIndex : -1;

            if (existingIndex == -1)
            {
                target.Insert(Math.Min(i, target.Count), item);
                changed = true;
                for (var j = i; j < target.Count; j++)
                    targetIndexByKey[keySelector(target[j])] = j;
                continue;
            }

            if (existingIndex != i)
            {
                target.Move(existingIndex, i);
                changed = true;
                var start = Math.Min(existingIndex, i);
                for (var j = start; j < target.Count; j++)
                    targetIndexByKey[keySelector(target[j])] = j;
            }

            if (!ReferenceEquals(target[i], item))
            {
                merge?.Invoke(target[i], item);
                target[i] = item;
                changed = true;
                targetIndexByKey[key] = i;
            }
        }
        return changed;
    }

    private void ExtensionsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsFirstRunTutorialActive) return;
        OpenMarketplacePage(showMarketplaceTab: false, forceRefresh: false, usageSource: InsightPaletteCommandSources.ActivityBar);
    }

    private async void RefreshExtensionsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.marketplace-refresh");
        await RefreshExtensionsDataAsync(force: true);
    }

    private void OpenMarketplaceTab(string tab)
    {
        SetSelectedExtensionsTab(tab);
        RefreshMarketplaceConnectivityState();
        _ = RefreshExtensionsDataAsync();
    }

    private void OpenMarketplaceButton_OnClick(object? sender, RoutedEventArgs e)
    {
        OpenMarketplacePage(showMarketplaceTab: true, forceRefresh: true);
    }

    private void DismissExtensionUpdateBanner_OnClick(object? sender, RoutedEventArgs e)
    {
        _extensionUpdateBannerDismissed = true;
        OnPropertyChanged(nameof(IsExtensionUpdateBannerVisible));
    }

    private void OpenMarketplaceFromBannerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _extensionUpdateBannerDismissed = true;
        OnPropertyChanged(nameof(IsExtensionUpdateBannerVisible));
        OpenMarketplacePage(showMarketplaceTab: true, forceRefresh: false);
    }

    private void OpenMarketplacePage(bool showMarketplaceTab, bool forceRefresh, string usageSource = "")
    {
        NavigateTo(AppPage.Extensions, recordUsage: true, usageSource: usageSource);
        if (showMarketplaceTab) IsLanguagesTabSelected = true;
        RefreshMarketplaceConnectivityState();
        _ = RefreshExtensionsDataAsync(force: forceRefresh);
    }

    private async void OpenExtensionsFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.marketplace-open-folder");
        await OpenExtensionsFolderAsync();
    }

    private async Task OpenExtensionsFolderAsync()
    {
        try
        {
            if (!Directory.Exists(ExtensionsFolderPath))
                Directory.CreateDirectory(ExtensionsFolderPath);

            Process.Start(new ProcessStartInfo
            {
                FileName = ExtensionsFolderPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ExtensionsStatusText = $"Could not open extensions folder: {ex.Message}";
            await ShowWarningDialogAsync("Open extensions folder", ex);
        }
    }

    private async void UpdateAllMarketplaceExtensionsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsUpdatingAllExtensions || _isAutoUpdatingExtensions)
            return;
        RecordPassiveAction("cmd.marketplace-update-all");
        await UpdateAllMarketplaceExtensionsAsync();
    }

    private async Task UpdateAllMarketplaceExtensionsAsync()
    {
        if (IsUpdatingAllExtensions || _isAutoUpdatingExtensions)
            return;

        var pendingUpdateIds = MarketplaceExtensions
            .Where(extension => extension.IsUpdateAvailable && extension.IsInstallEnabled)
            .Select(extension => extension.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (pendingUpdateIds.Count == 0)
        {
            ExtensionsStatusText = "All extensions are up to date.";
            NotifyAppNotice(ExtensionsStatusText);
            return;
        }

        IsUpdatingAllExtensions = true;
        using var loading = BeginAppLoading("Updating extensions");
        var successfulUpdates = 0;
        var failedUpdates = 0;

        try
        {
            for (var index = 0; index < pendingUpdateIds.Count; index++)
            {
                var extensionId = pendingUpdateIds[index];
                var marketplaceExtension = MarketplaceExtensions.FirstOrDefault(entry =>
                    entry.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));

                if (marketplaceExtension is null || !marketplaceExtension.IsUpdateAvailable)
                    continue;

                ExtensionsStatusText = $"Updating {index + 1} of {pendingUpdateIds.Count}: {marketplaceExtension.Name}...";
                loading.Report((double)index / pendingUpdateIds.Count,
                    $"Updating {index + 1} of {pendingUpdateIds.Count}: {marketplaceExtension.Name}");
                await InstallMarketplaceExtensionAsync(marketplaceExtension, showLoadingIndicator: false);

                var refreshedExtension = MarketplaceExtensions.FirstOrDefault(entry =>
                    entry.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));

                if (refreshedExtension is not null && refreshedExtension.IsInstalled && !refreshedExtension.IsUpdateAvailable)
                    successfulUpdates++;
                else
                    failedUpdates++;
                loading.Report((double)(index + 1) / pendingUpdateIds.Count, "Updating extensions");
            }

            ExtensionsStatusText = failedUpdates == 0
                ? $"Updated {successfulUpdates} extension{(successfulUpdates == 1 ? string.Empty : "s")}."
                : $"Updated {successfulUpdates} extension{(successfulUpdates == 1 ? string.Empty : "s")}. {failedUpdates} couldn't be updated.";
            NotifyAppNotice(ExtensionsStatusText);
        }
        finally
        {
            IsUpdatingAllExtensions = false;
        }
    }

    private void UpdateExtensionAutoUpdateLifecycle()
    {
        _extensionAutoUpdateTimer.Stop();
        _marketplaceRefreshTimer.Stop();
        if (IsAutoUpdateExtensionsEnabled)
        {
            _extensionAutoUpdateTimer.Start();
            _marketplaceRefreshTimer.Start();
        }
    }

    private async void ExtensionAutoUpdateTimer_OnTick(object? sender, EventArgs e)
    {
        if (!IsAutoUpdateExtensionsEnabled)
            return;

        await RefreshExtensionsDataAsync(force: true, suppressWatchdog: true);
        await AutoUpdateExtensionsIfEnabledAsync();
    }

    private async void MarketplaceRefreshTimer_OnTick(object? sender, EventArgs e)
    {
        await RefreshExtensionsDataAsync(force: true, suppressWatchdog: true);
    }

    private async Task RunStaggeredStartupLoadingAsync()
    {
        if (!SafeModeSession.Policy.AllowStartupNetwork)
        {
            SafeModeSession.LogSkipped("startup network services", "Marketplace, release notes and announcements are not fetched automatically in Safe Mode.");
            return;
        }
        if (IsAutoUpdateExtensionsEnabled)
            await RefreshExtensionsDataAsync(skipInstalledScan: true, staggerLoadStages: true);
        await Task.Delay(150);
        await RefreshLatestReleaseAsync(forceNetwork: true);
        await Task.Delay(150);
        await FetchAnnouncementsAsync(forceNetwork: true);
        await Task.Delay(150);
        await AutoUpdateExtensionsIfEnabledAsync();
    }

    private async Task AutoUpdateExtensionsIfEnabledAsync()
    {
        if (!SafeModeSession.Policy.AllowExtensionAutoUpdates ||
            !IsAutoUpdateExtensionsEnabled || _isAutoUpdatingExtensions || IsUpdatingAllExtensions)
            return;

        var pendingUpdateIds = MarketplaceExtensions
            .Where(extension => extension.IsUpdateAvailable && extension.IsInstallEnabled)
            .Select(extension => extension.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (pendingUpdateIds.Count == 0)
            return;

        _isAutoUpdatingExtensions = true;
        var successfulUpdates = 0;
        var failedUpdates = 0;

        try
        {
            for (var index = 0; index < pendingUpdateIds.Count; index++)
            {
                var extensionId = pendingUpdateIds[index];
                var marketplaceExtension = MarketplaceExtensions.FirstOrDefault(entry =>
                    entry.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));

                if (marketplaceExtension is null || !marketplaceExtension.IsUpdateAvailable || marketplaceExtension.IsInstalling)
                    continue;

                if (!IsAutoUpdateExtensionsInBackgroundEnabled)
                    ExtensionsStatusText = $"Auto-updating {index + 1} of {pendingUpdateIds.Count}: {marketplaceExtension.Name}...";
                await InstallMarketplaceExtensionAsync(marketplaceExtension);

                var refreshedExtension = MarketplaceExtensions.FirstOrDefault(entry =>
                    entry.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));

                if (refreshedExtension is not null && refreshedExtension.IsInstalled && !refreshedExtension.IsUpdateAvailable)
                    successfulUpdates++;
                else
                    failedUpdates++;
            }

            if (successfulUpdates > 0 || failedUpdates > 0)
            {
                var summary = failedUpdates == 0
                    ? $"Automatically updated {successfulUpdates} extension{(successfulUpdates == 1 ? string.Empty : "s")}."
                    : $"Automatically updated {successfulUpdates} extension{(successfulUpdates == 1 ? string.Empty : "s")}. {failedUpdates} couldn't be updated.";
                if (!IsAutoUpdateExtensionsInBackgroundEnabled)
                    ExtensionsStatusText = summary;
                NotifyAppNotice(summary);
            }
        }
        finally
        {
            _isAutoUpdatingExtensions = false;
        }
    }

    private async void UpdateInstalledExtensionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LoadedExtension extension })
            return;

        var marketplaceExtension = GetMarketplaceExtensionForInstalled(extension);
        if (marketplaceExtension is null)
        {
            ExtensionsStatusText = $"Couldn't find an update source for {extension.Name}.";
            return;
        }

        await InstallMarketplaceExtensionAsync(marketplaceExtension);
    }

    private void RefreshMarketplaceConnectivityState(string? operation = null, Exception? exception = null)
    {
        var hasWirelessConnection = HasActiveWirelessConnection();
        var hasInternetConnection = HasActiveInternetConnection();

        string message = string.Empty;
        var cause = string.Empty;

        if (!hasInternetConnection)
        {
            message = hasWirelessConnection
                ? "No internet connection. Marketplace installs and updates won't work until you're back online."
                : "No Wi-Fi or internet detected. Marketplace installs and updates won't work until you're back online.";
            cause = "offline";
        }
        else if (exception is not null)
        {
            if (IsGitHubRateLimitException(exception))
            {
                message = "GitHub's API rate limit was hit. Marketplace refreshes will resume once it resets.";
                cause = "ratelimit";
            }
            else
            {
                message = hasWirelessConnection
                    ? "Couldn't reach the marketplace. Your connection may be unstable - try again in a moment."
                    : "No Wi-Fi detected. If you're expecting a connection, reconnect first. Marketplace downloads may fail while offline.";
                cause = "unknown";
            }
        }

        if (!string.IsNullOrWhiteSpace(operation) && !string.IsNullOrWhiteSpace(message))
            message = $"{message} (Last issue: {operation})";

        MarketplaceConnectivityMessage = message;
        MarketplaceConnectivityCause = cause;
        IsMarketplaceConnectivityWarningVisible = !string.IsNullOrWhiteSpace(message);

        var isOffline = cause == "offline";
        if (isOffline && !_offlineNoticeShown)
        {
            _offlineNoticeShown = true;
            if (!IsMarketplacePageVisible)
                NotifyAppNotice("You're offline. Marketplace and update checks are paused.");
        }
        else if (!isOffline && hasInternetConnection && _offlineNoticeShown)
        {
            _offlineNoticeShown = false;
            if (!IsMarketplacePageVisible)
                NotifyAppNotice("Back online.");
        }
    }

}
