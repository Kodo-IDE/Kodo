// Licensed under the GNU GPL-v3.0
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{

    private void EnsureExtensionsFolder()
    {
        if (!Directory.Exists(ExtensionsFolderPath))
            Directory.CreateDirectory(ExtensionsFolderPath);
    }

    private void SetupExtensionFolderWatchers()
    {
        DisposeExtensionFolderWatchers();
        if (!SafeModeSession.Policy.AllowExtensionPlugins)
        {
            SafeModeSession.LogSkipped("extension folder watchers", "Safe Mode does not watch the extensions folder.");
            return;
        }
        _extensionsFolderWatcher = CreateExtensionFolderWatcher(ExtensionsFolderPath);

        if (Directory.Exists(ProjectExtensionsFolderPath) &&
            !FileSystemPaths.Equals(ProjectExtensionsFolderPath, ExtensionsFolderPath))
        {
            _projectExtensionsFolderWatcher = CreateExtensionFolderWatcher(ProjectExtensionsFolderPath);
        }
    }

    private FileSystemWatcher CreateExtensionFolderWatcher(string path)
    {
        var watcher = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime
        };

        watcher.Created += ExtensionFolderWatcher_OnChanged;
        watcher.Deleted += ExtensionFolderWatcher_OnChanged;
        watcher.Renamed += ExtensionFolderWatcher_OnRenamed;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void DisposeExtensionFolderWatchers()
    {
        DisposeExtensionFolderWatcher(_extensionsFolderWatcher);
        DisposeExtensionFolderWatcher(_projectExtensionsFolderWatcher);
        _extensionsFolderWatcher = null;
        _projectExtensionsFolderWatcher = null;
    }

    private void ExtensionFolderWatcher_OnChanged(object sender, FileSystemEventArgs e)
    {
        if (!IsExtensionFilePath(e.FullPath))
            return;

        QueueExtensionsRefresh();
    }

    private void QueueExtensionsRefresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _extensionsRefreshDebounceTimer.Stop();
            _extensionsRefreshDebounceTimer.Start();
        });
    }

    private async Task RefreshExtensionsDataAsync(bool force = false, bool suppressWatchdog = false, bool showLoadingIndicator = true, bool skipInstalledScan = false, bool staggerLoadStages = false)
    {
        if (_isRefreshingExtensions)
            return;

        if (!force && DateTime.UtcNow - _lastExtensionsRefreshUtc < ExtensionsRefreshCooldown)
            return;

        using var loading = showLoadingIndicator ? BeginAppLoading("Refreshing extensions") : null;

        if (!force && DateTime.UtcNow - _lastExtensionsRefreshUtc < ExtensionsRefreshCooldown)
            return;

        IsRefreshingExtensions = true;
        ExtensionsStatusText = "Refreshing extensions...";
        loading?.Report(0.05);

        using var watchdogCts = new CancellationTokenSource();
        var watchdogToken = watchdogCts.Token;
        if (!suppressWatchdog)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(GitHubOperationTimeout, watchdogToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                var timeoutEx = new TimeoutException(
                    $"Marketplace refresh did not complete within " +
                    $"{GitHubOperationTimeout.TotalSeconds:0} seconds. " +
                    "This may indicate a slow or stalled network connection, " +
                    "a slow disk scan, or a hung extension operation.");

                KodoDiagnostics.LogWarning(
                    source: "MainWindow.RefreshExtensionsDataAsync.Watchdog",
                    exception: timeoutEx,
                    operation: "Marketplace refresh watchdog");

                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    ExtensionsStatusText = "Marketplace refresh is taking too long. Check your connection.";
                    await ShowWarningDialogAsync("Marketplace refresh", timeoutEx);
                });
            }, watchdogToken);
        }

        BeginExtensionFilterBatch();
        try
        {
            if (!skipInstalledScan)
            {
                var extensionScan = await Task.Run(ScanInstalledExtensions);
                await InvokeExtensionUiAsync(() => ApplyLoadedExtensionsResult(extensionScan));
            }
            loading?.Report(skipInstalledScan ? 0.15 : 0.3);

            var stageErrors = new List<string>();
            if (staggerLoadStages) await Task.Delay(150);
            await RunExtensionLoadStageAsync("marketplace extensions", LoadMarketplaceExtensionsAsync, stageErrors);
            loading?.Report(0.5);
            if (SafeModeSession.Policy.AllowExtensionPlugins)
            {
                if (staggerLoadStages) await Task.Delay(150);
                await RunExtensionLoadStageAsync("plugins", LoadPluginsIndexAsync, stageErrors);
            }
            else
            {
                SafeModeSession.LogSkipped("plugin index", "The marketplace plugin index is not fetched in Safe Mode.");
            }
            loading?.Report(0.7);
            if (staggerLoadStages) await Task.Delay(150);
            await RunExtensionLoadStageAsync("compilers", () => LoadCompilerExtensionsAsync(forceResolve: force), stageErrors);
            loading?.Report(0.85);
            if (stageErrors.Count > 0)
            {
                await InvokeExtensionUiAsync(() =>
                {
                    SyncObservableCollection(
                        ExtensionLoadErrors,
                        ExtensionLoadErrors.Concat(stageErrors).Distinct().ToList(),
                        error => error);
                    OnPropertyChanged(nameof(ExtensionLoadErrors));
                });
            }

            var actions = TakeDeferredExtensionUiActions();
            if (actions.Count > 0)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var a in actions) a();
                }, DispatcherPriority.Background);
            }
            _extensionFilterBatchDepth--;
            if (_pendingExtensionFilterNotify)
            {
                _pendingExtensionFilterNotify = false;
                NotifyExtensionFiltersChangedCore();
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!string.Equals(CurrentThemeName, _requestedThemeName, StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(_requestedThemeName, "Light", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(_requestedThemeName, "Dark", StringComparison.OrdinalIgnoreCase) ||
                     ThemeExtensions.Any(t => string.Equals(t.ThemeDefinition!.ThemeId, _requestedThemeName, StringComparison.OrdinalIgnoreCase))))
                {
                    ApplyTheme(_requestedThemeName);
                }
                var updateCount = MarketplaceExtensions.Count(e => e.IsUpdateAvailable);
                var installedCount = VisibleLoadedExtensions.Count();
                var marketplaceCount = MarketplaceExtensions.Count;
                var installedWord = installedCount == 1 ? "extension" : "extensions";
                var marketplaceWord = marketplaceCount == 1 ? "extension" : "extensions";
                var updateWord = updateCount == 1 ? "update" : "updates";
                ExtensionsStatusText = updateCount > 0
                    ? $"Found {installedCount} installed {installedWord} and {marketplaceCount} in the marketplace. {updateCount} {updateWord} available."
                    : $"Found {installedCount} installed {installedWord} and {marketplaceCount} in the marketplace.";
                _lastExtensionsRefreshUtc = DateTime.UtcNow;
            });
        }
        catch (Exception ex)
        {
            ClearDeferredExtensionUiActions();
            _extensionFilterBatchDepth = 0;
            _pendingExtensionFilterNotify = false;
            if (IsOfflineException(ex))
            {
                KodoDiagnostics.LogDebug("Marketplace refresh offline - suppressing modal, using banner.", ex);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    ExtensionsStatusText = "Marketplace is offline. Using cached extensions if available.";
                    RefreshMarketplaceConnectivityState("Marketplace fetch", ex);
                });
            }
            else
            {
                await Dispatcher.UIThread.InvokeAsync(() => ExtensionsStatusText = "Couldn't refresh extensions. Check your connection and try again.");
                await Dispatcher.UIThread.InvokeAsync(async () => await ShowWarningDialogAsync("Marketplace fetch", ex));
            }
        }
        finally
        {
            if (_extensionFilterBatchDepth > 0)
            {
                ClearDeferredExtensionUiActions();
                _extensionFilterBatchDepth = 0;
                _pendingExtensionFilterNotify = false;
            }
            await watchdogCts.CancelAsync();
            await Dispatcher.UIThread.InvokeAsync(() => IsRefreshingExtensions = false);
        }
        loading?.Report(1);
    }

    private static async Task RunExtensionLoadStageAsync(string name, Func<Task> load, List<string> errors)
    {
        try
        {
            await load();
        }
        catch (Exception ex)
        {
            errors.Add($"Failed to load {name}: {ex.Message}");
            KodoDiagnostics.LogDebug($"Staggered load failed for {name}", ex);
        }
    }

    private void LoadExtensions()
    {
        ApplyLoadedExtensionsResult(ScanInstalledExtensions());
    }

    private ExtensionScanResult ScanInstalledExtensions()
    {
        var loadedExtensions = new List<LoadedExtension>();
        var extensionLoadErrors = new List<string>();
        var searchPaths = GetExtensionSearchPaths().ToList();

        var anyFolderFound = false;
        foreach (var searchPath in searchPaths)
        {
            if (!Directory.Exists(searchPath)) continue;
            anyFolderFound = true;

            foreach (var koxFile in EnumerateKoxFiles(searchPath))
            {
                try
                {
                    foreach (var ext in LoadExtensionsFromKox(koxFile))
                    {
                        AddOrReplaceLoadedExtension(loadedExtensions, ext);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Extensions] Failed to load '{Path.GetFileName(koxFile)}': {ex.Message}");
                    extensionLoadErrors.Add($"Failed to load '{Path.GetFileName(koxFile)}': {ex.Message}");
                }
            }

            foreach (var dir in Directory.GetDirectories(searchPath))
            {
                try
                {
                    if (File.Exists(Path.Combine(dir, "manifest.json")))
                    {
                        foreach (var ext in LoadExtensionsFromFolder(dir))
                        {
                            AddOrReplaceLoadedExtension(loadedExtensions, ext);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Extensions] Failed to load folder extension '{Path.GetFileName(dir)}': {ex.Message}");
                    extensionLoadErrors.Add($"Failed to load folder extension '{Path.GetFileName(dir)}': {ex.Message}");
                }
            }
        }

        if (!anyFolderFound)
            extensionLoadErrors.Add($"Extensions folder not found. Expected: {ExtensionsFolderPath}");

        foreach (var extension in loadedExtensions)
            extension.IsDisabled = IsExtensionDisabled(extension.Id);

        var result = new ExtensionScanResult(loadedExtensions, extensionLoadErrors);
        SaveInstalledThemeCache(result.Extensions, ComputeInstalledThemeFingerprint());
        return result;
    }

    private ExtensionScanResult ScanInstalledThemeExtensions()
    {
        var loadedExtensions = new List<LoadedExtension>();
        var extensionLoadErrors = new List<string>();
        var searchPaths = GetExtensionSearchPaths().ToList();

        foreach (var searchPath in searchPaths)
        {
            if (!Directory.Exists(searchPath)) continue;

            foreach (var koxFile in EnumerateKoxFiles(searchPath))
            {
                try
                {
                    if (!IsThemeKox(koxFile)) continue;
                    foreach (var ext in LoadExtensionsFromKox(koxFile))
                    {
                        if (ext.Type == "theme" || ext.ThemeDefinition != null)
                            AddOrReplaceLoadedExtension(loadedExtensions, ext);
                    }
                }
                catch { }
            }

            foreach (var dir in Directory.GetDirectories(searchPath))
            {
                try
                {
                    if (!File.Exists(Path.Combine(dir, "manifest.json"))) continue;
                    if (!IsThemeExtensionFolder(dir)) continue;
                    foreach (var ext in LoadExtensionsFromFolder(dir))
                    {
                        if (ext.Type == "theme" || ext.ThemeDefinition != null)
                            AddOrReplaceLoadedExtension(loadedExtensions, ext);
                    }
                }
                catch { }
            }
        }

        return new ExtensionScanResult(loadedExtensions, extensionLoadErrors);
    }

    private sealed class InstalledThemeCache
    {
        public int Version { get; set; }
        public string Fingerprint { get; set; } = string.Empty;
        public List<CachedThemeEntry> Themes { get; set; } = [];
    }

    private sealed class CachedThemeEntry
    {
        public string Id { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string SourcePath { get; set; } = string.Empty;
        public bool IsDirectorySource { get; set; }
        public bool IsThemeSubEntry { get; set; }
        public ExtensionThemeDefinition Theme { get; set; } = new();
    }

    private const int InstalledThemeCacheVersion = 1;
    private static string InstalledThemeCachePath => KodoPaths.CacheFile("installed-themes.json");

    private void LoadOrScanStartupThemes()
    {
        if (!Directory.Exists(ExtensionsFolderPath) || !Directory.EnumerateFileSystemEntries(ExtensionsFolderPath).Any())
            return;
        var fingerprint = ComputeInstalledThemeFingerprint();
        List<LoadedExtension>? themes = null;
        try
        {
            if (File.Exists(InstalledThemeCachePath))
            {
                var cache = JsonSerializer.Deserialize<InstalledThemeCache>(File.ReadAllText(InstalledThemeCachePath));
                if (cache?.Version == InstalledThemeCacheVersion && cache.Fingerprint == fingerprint)
                    themes = cache.Themes.Select(CreateCachedThemeExtension).ToList();
            }
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Unable to read installed theme cache", ex);
        }

        if (themes is null)
        {
            try
            {
                themes = ScanInstalledThemeExtensions().Extensions;
                SaveInstalledThemeCache(themes, fingerprint);
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("Theme preload failed", ex);
                return;
            }
        }

        foreach (var theme in themes)
        {
            theme.IsDisabled = IsExtensionDisabled(theme.Id);
            LoadedExtensions.Add(theme);
        }
    }

    private static LoadedExtension CreateCachedThemeExtension(CachedThemeEntry entry) => new()
    {
        Id = entry.Id,
        Version = entry.Version,
        Name = entry.Name,
        Type = entry.Type,
        SourcePath = entry.SourcePath,
        IsDirectorySource = entry.IsDirectorySource,
        IsThemeSubEntry = entry.IsThemeSubEntry,
        ThemeDefinition = entry.Theme,
    };

    private static void SaveInstalledThemeCache(IEnumerable<LoadedExtension> themes, string fingerprint)
    {
        try
        {
            var cache = new InstalledThemeCache
            {
                Version = InstalledThemeCacheVersion,
                Fingerprint = fingerprint,
                Themes = themes
                    .Where(extension => extension.ThemeDefinition is not null)
                    .Select(extension => new CachedThemeEntry
                    {
                        Id = extension.Id,
                        Version = extension.Version,
                        Name = extension.Name,
                        Type = extension.Type,
                        SourcePath = extension.SourcePath,
                        IsDirectorySource = extension.IsDirectorySource,
                        IsThemeSubEntry = extension.IsThemeSubEntry,
                        Theme = extension.ThemeDefinition!,
                    })
                    .ToList(),
            };

            var path = InstalledThemeCachePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(cache));
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Unable to save installed theme cache", ex);
        }
    }

    private string ComputeInstalledThemeFingerprint()
    {
        var sources = new List<string>();
        foreach (var searchPath in GetExtensionSearchPaths())
        {
            try
            {
                sources.Add($"root:{Path.GetFullPath(searchPath)}:{Directory.Exists(searchPath)}");
                if (!Directory.Exists(searchPath))
                    continue;

                foreach (var packagePath in EnumerateKoxFiles(searchPath).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    AddFileFingerprint(sources, packagePath);

                foreach (var folderPath in Directory.EnumerateDirectories(searchPath).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    sources.Add($"folder:{Path.GetFullPath(folderPath)}");
                    AddFileFingerprint(sources, Path.Combine(folderPath, "manifest.json"));
                    AddFileFingerprint(sources, Path.Combine(folderPath, "theme.json"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                sources.Add($"unavailable-root:{searchPath}");
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', sources))));
    }

    private static void AddFileFingerprint(List<string> sources, string path)
    {
        try
        {
            var info = new FileInfo(path);
            sources.Add(info.Exists
                ? $"file:{Path.GetFullPath(path)}:{info.Length}:{info.LastWriteTimeUtc.Ticks}"
                : $"missing:{Path.GetFullPath(path)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            sources.Add($"unavailable:{path}");
        }
    }

    private static bool IsThemeKox(string koxPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(koxPath);
            var manifestEntry = GetKoxEntry(archive, "manifest.json");
            if (manifestEntry is null) return false;
            using var stream = manifestEntry.Open();
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("type", out var type) && string.Equals(type.GetString(), "theme", StringComparison.OrdinalIgnoreCase))
                return true;
            return GetKoxEntry(archive, "theme.json") != null;
        }
        catch { return false; }
    }

    private static ZipArchiveEntry? GetKoxEntry(ZipArchive archive, string name)
    {
        var exact = archive.GetEntry(name);
        if (exact is not null) return exact;
        return archive.Entries.FirstOrDefault(e =>
            string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> EnumerateKoxFiles(string searchPath)
    {
        foreach (var file in Directory.EnumerateFiles(searchPath))
        {
            if (file.EndsWith(".kox", StringComparison.OrdinalIgnoreCase))
                yield return file;
        }
    }

    private static bool IsThemeExtensionFolder(string folderPath)
    {
        try
        {
            var manifestPath = Path.Combine(folderPath, "manifest.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (doc.RootElement.TryGetProperty("type", out var type) && string.Equals(type.GetString(), "theme", StringComparison.OrdinalIgnoreCase))
                return true;
            return File.Exists(Path.Combine(folderPath, "theme.json"));
        }
        catch { return false; }
    }

    private static readonly object LoadedExtensionsLock = new();

    private void ApplyLoadedExtensionsResult(ExtensionScanResult result)
    {
        var fingerprint = string.Join('\u001F', result.Extensions
            .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
            .Select(e => e.Id + "@" + (e.Version ?? string.Empty) + (e.IsDisabled ? "!disabled" : string.Empty)));
        if (fingerprint.Equals(_lastAppliedExtensionFingerprint, StringComparison.Ordinal))
        {
            DisposeScanLangRules(result.Extensions);
            return;
        }
        _lastAppliedExtensionFingerprint = fingerprint;
        var applyWatch = System.Diagnostics.Stopwatch.StartNew();
        var stageWatch = System.Diagnostics.Stopwatch.StartNew();
        _highlightingCache.Clear();
        InvalidateFileTreeExtensionIcons();
        _compiledSyntaxProfileCache.Clear();
        _contentSniffCache.Clear();
        _appliedSyntaxExtension = null;
        InvalidateEffectiveLanguageExtensionCache();
        InvalidateFenceLanguageCache();
        InvalidateLspResolutionCaches();
        InvalidateDotnetProjectCache();
        AdoptLiveLangRules(result.Extensions);
        stageWatch.Restart();
        lock (LoadedExtensionsLock)
        {
            SyncObservableCollection(LoadedExtensions, result.Extensions, ext => ext.Id);
        }
        InsightWorkerGateway.Default.MarkRegistryDirty();
        SyncObservableCollection(ExtensionLoadErrors, result.LoadErrors, error => error);
        stageWatch.Stop();
        KodoDiagnostics.ReportSlowStage("apply/sync collections", stageWatch.ElapsedMilliseconds, 250, $"extensions={result.Extensions.Count}");

        var pngExtensions = new List<LoadedExtension>();
        foreach (var ext in LoadedExtensions)
        {
            if (ext.IconImage is null && ext.SvgData is null && ext.IconBytes is not null)
            {
                if (IsSvgContent(ext.IconBytes))
                {
                    try { ext.SvgData = System.Text.Encoding.UTF8.GetString(ext.IconBytes); }
                    catch { }
                    ext.IconImage = null;
                    ext.IconBytes = null;
                    ext.NotifyIconChanged();
                }
                else
                {
                    pngExtensions.Add(ext);
                }
            }
        }

        if (pngExtensions.Count > 0)
        {
            _ = Task.Run(async () =>
            {
                const int batchSize = 4;
                for (var i = 0; i < pngExtensions.Count; i += batchSize)
                {
                    var batch = pngExtensions.Skip(i).Take(batchSize).ToList();
                    var decoded = new List<(LoadedExtension ext, Bitmap? bmp)>();
                    foreach (var ext in batch)
                    {
                        var bytes = ext.IconBytes;
                        if (bytes is null) continue;
                        try
                        {
                            using var ms = new MemoryStream(bytes);
                            var bmp = new Bitmap(ms);
                            if (bmp.PixelSize.Width != bmp.PixelSize.Height)
                            {
                                bmp.Dispose();
                                bmp = null;
                            }
                            decoded.Add((ext, bmp));
                        }
                        catch { decoded.Add((ext, null)); }
                    }

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        foreach (var (ext, bmp) in decoded)
                        {
                            if (ext.HasIcon)
                            {
                                bmp?.Dispose();
                                ext.IconBytes = null;
                                continue;
                            }
                            ext.IconImage = bmp;
                            ext.IconBytes = null;
                            ext.NotifyIconChanged();
                        }
                    }, DispatcherPriority.Background);

                    await Task.Delay(16);
                }
            });
        }

        foreach (var ext in ThemeExtensions)
            ext.IsActiveTheme = string.Equals(ext.ThemeCardThemeId, _currentThemeName, StringComparison.OrdinalIgnoreCase);

        OnPropertyChanged(nameof(ExtensionLoadErrors));
        OnPropertyChanged(nameof(VisibleLoadedExtensions));
        OnPropertyChanged(nameof(IsNoExtensionsVisible));
        OnPropertyChanged(nameof(ThemeExtensions));
        OnPropertyChanged(nameof(HasThemeExtensions));
        OnPropertyChanged(nameof(StandaloneThemeExtensions));
        OnPropertyChanged(nameof(HasStandaloneThemeExtensions));
        OnPropertyChanged(nameof(MultiThemeExtensionGroups));
        OnPropertyChanged(nameof(HasMultiThemeExtensionGroups));
        OnPropertyChanged(nameof(HasGroupedThemeExtensions));
        stageWatch.Restart();
        RefreshExtensionTheme();
        SyncMarketplaceInstallStates();
        SyncActivePlugins();
        stageWatch.Stop();
        KodoDiagnostics.ReportSlowStage("apply/theme+marketplace+plugins", stageWatch.ElapsedMilliseconds, 250);

        stageWatch.Restart();
        LspProviderRegistry.RefreshFromLoadedExtensions(LoadedExtensions.Where(extension => !extension.IsDisabled));
        stageWatch.Stop();
        KodoDiagnostics.ReportSlowStage("apply/lsp provider registry", stageWatch.ElapsedMilliseconds, 250, $"extensions={LoadedExtensions.Count}");

        if (PrimaryEditorTextBox is not null)
            ApplyPaneSyntaxHighlighting(_editorPane, PrimaryEditorTextBox, _editorPane.ActiveTab);
        if (SecondaryEditorTextBox is not null)
            ApplyPaneSyntaxHighlighting(_secondaryEditorPane, SecondaryEditorTextBox, _secondaryEditorPane.ActiveTab);
        CurrentLanguageExtension = string.IsNullOrWhiteSpace(_currentFilePath)
            ? null
            : GetLanguageExtension(_currentFilePath);
        if (IsFolderOpen)
            Dispatcher.UIThread.Post(() => _ = RefreshFileTreePreservingExpansionAsync(), DispatcherPriority.Background);
        RefreshRunBuildState();
        _ = EnsureVisiblePaneLspDocumentsOpenAsync();

        applyWatch.Stop();
        KodoDiagnostics.ReportSlowStage("extension scan apply", applyWatch.ElapsedMilliseconds, 1000, $"extensions={result.Extensions.Count}");
    }

    private void AdoptLiveLangRules(List<LoadedExtension> incoming)
    {
        var live = new Dictionary<string, LoadedExtension>(StringComparer.OrdinalIgnoreCase);
        foreach (var ext in LoadedExtensions)
        {
            if (ext.LangRules is not null && !live.ContainsKey(ext.Id))
                live[ext.Id] = ext;
        }

        foreach (var ext in incoming)
        {
            if (ext.LangRules is not { } loaded) continue;
            if (!live.TryGetValue(ext.Id, out var previous) || previous.LangRules is not { } reusable) continue;
            if (!string.Equals(ext.Version, previous.Version, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(ext.PluginAssemblyFileName, previous.PluginAssemblyFileName, StringComparison.OrdinalIgnoreCase)) continue;
            ext.LangRules = reusable;
            loaded.Dispose();
        }
    }

    private static void DisposeScanLangRules(IEnumerable<LoadedExtension> scanned)
    {
        foreach (var ext in scanned)
        {
            var rules = ext.LangRules;
            if (rules is null) continue;
            ext.LangRules = null;
            rules.Dispose();
        }
    }

    private IEnumerable<LoadedExtension> LoadExtensionsFromFolder(string folderPath)
    {
        var manifestPath = Path.Combine(folderPath, "manifest.json");
        if (!File.Exists(manifestPath)) yield break;

        using var manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var baseExt = ParseManifest(manifestDoc.RootElement);
        baseExt = baseExt with { Version = GetBestKnownExtensionVersion(baseExt.Version, folderPath) };
        baseExt.SourcePath = folderPath;
        baseExt.IsDirectorySource = true;
        baseExt.InstalledOnUtc = GetExtensionSourceActivityUtc(folderPath, isDirectory: true);
        if (!IsExtensionDisabled(baseExt.Id) &&
            SafeModeSession.Policy.AllowExtensionPlugins &&
            baseExt.PluginAssemblyFileName is not null &&
            File.Exists(Path.Combine(folderPath, baseExt.PluginAssemblyFileName)))
        {
            baseExt.PluginFolderPath = folderPath;
            baseExt.LangRules = LangRulesAdapter.TryLoad(folderPath, baseExt.PluginAssemblyFileName);
        }
        if (!IsExtensionDisabled(baseExt.Id) &&
            SafeModeSession.Policy.AllowExtensionPlugins &&
            baseExt.LanguagePluginAssemblyFileName is not null &&
            File.Exists(Path.Combine(folderPath, baseExt.LanguagePluginAssemblyFileName)))
        {
            baseExt.LanguagePluginFolderPath = folderPath;
        }

        foreach (var languageFileName in EnumerateLanguageProfileNames())
        {
            var langPath = Path.Combine(folderPath, languageFileName);
            if (!File.Exists(langPath)) continue;

            using var langDoc = JsonDocument.Parse(File.ReadAllText(langPath));
            ParseLanguage(langDoc.RootElement, baseExt);
        }

        var iconPath = Path.Combine(folderPath, "icon.png");
        if (File.Exists(iconPath))
        {
            using var iconStream = File.OpenRead(iconPath);
            baseExt.IconBytes = ReadIconBytesFromStream(iconStream);
        }
        else
        {
            var svgIconPath = Path.Combine(folderPath, "icon.svg");
            if (File.Exists(svgIconPath))
            {
                using var iconStream = File.OpenRead(svgIconPath);
                baseExt.IconBytes = ReadIconBytesFromStream(iconStream);
            }
        }

        var themePath = Path.Combine(folderPath, "theme.json");
        if (!File.Exists(themePath))
        {
            yield return baseExt;
            yield break;
        }

        using var themeDoc = JsonDocument.Parse(File.ReadAllText(themePath));
        var root = themeDoc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var themeElement in root.EnumerateArray())
            {
                var def = ParseTheme(themeElement, baseExt);
                var entry = CloneBaseExtension(baseExt);
                entry.ThemeDefinition = def;
                if (index > 0)
                    entry = entry with { Id = $"{baseExt.Id}_{def.ThemeId}", IsThemeSubEntry = true };
                yield return entry;
                index++;
            }
        }
        else
        {
            baseExt.ThemeDefinition = ParseTheme(root, baseExt);
            yield return baseExt;
        }
    }

    private IEnumerable<LoadedExtension> LoadExtensionsFromKox(string koxPath)
    {
        using var archive = ZipFile.OpenRead(koxPath);
        var manifestEntry = GetKoxEntry(archive, "manifest.json");
        if (manifestEntry is null) yield break;

        using var manifestStream = manifestEntry.Open();
        using var manifestDoc = JsonDocument.Parse(manifestStream);
        var baseExt = ParseManifest(manifestDoc.RootElement);
        baseExt = baseExt with { Version = GetBestKnownExtensionVersion(baseExt.Version, koxPath) };
        baseExt.SourcePath = koxPath;
        baseExt.IsDirectorySource = false;
        baseExt.InstalledOnUtc = GetExtensionSourceActivityUtc(koxPath, isDirectory: false);
        if (!IsExtensionDisabled(baseExt.Id) &&
            SafeModeSession.Policy.AllowExtensionPlugins &&
            baseExt.PluginAssemblyFileName is not null &&
            GetKoxEntry(archive, baseExt.PluginAssemblyFileName) is not null)
        {
            baseExt.PluginFolderPath = ExtractKoxPluginFiles(archive, baseExt.Id, baseExt.Version);
            baseExt.LangRules = LangRulesAdapter.TryLoad(baseExt.PluginFolderPath, baseExt.PluginAssemblyFileName);
        }
        if (!IsExtensionDisabled(baseExt.Id) &&
            SafeModeSession.Policy.AllowExtensionPlugins &&
            baseExt.LanguagePluginAssemblyFileName is not null &&
            GetKoxEntry(archive, baseExt.LanguagePluginAssemblyFileName) is not null)
        {
            if (baseExt.PluginFolderPath is not null)
            {
                var destPath = Path.GetFullPath(Path.Combine(baseExt.PluginFolderPath, baseExt.LanguagePluginAssemblyFileName));
                if (FileSystemPaths.IsPrefixOf(destPath, Path.GetFullPath(baseExt.PluginFolderPath)))
                {
                    if (!File.Exists(destPath))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                        var entry = GetKoxEntry(archive, baseExt.LanguagePluginAssemblyFileName)!;
                        using var entryStream = entry.Open();
                        using var destStream = File.Create(destPath);
                        entryStream.CopyTo(destStream);
                    }
                    baseExt.LanguagePluginFolderPath = baseExt.PluginFolderPath;
                }
            }
            else
            {
                baseExt.LanguagePluginFolderPath = ExtractKoxPluginFiles(archive, baseExt.Id + "_lp", baseExt.Version);
            }
        }

        foreach (var languageFileName in EnumerateLanguageProfileNames())
        {
            var langEntry = GetKoxEntry(archive, languageFileName);
            if (langEntry is null) continue;

            using var langStream = langEntry.Open();
            using var langDoc = JsonDocument.Parse(langStream);
            ParseLanguage(langDoc.RootElement, baseExt);
        }

        var iconEntry = GetKoxEntry(archive, "icon.png") ?? GetKoxEntry(archive, "icon.svg");
        if (iconEntry is not null)
        {
            using var iconStream = iconEntry.Open();
            baseExt.IconBytes = ReadIconBytesFromStream(iconStream);
        }

        var themeEntry = GetKoxEntry(archive, "theme.json");
        if (themeEntry is null)
        {
            yield return baseExt;
            yield break;
        }

        using var themeStream = themeEntry.Open();
        using var ms = new MemoryStream();
        themeStream.CopyTo(ms);
        ms.Position = 0;
        using var themeDoc = JsonDocument.Parse(ms);
        var root = themeDoc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var themeElement in root.EnumerateArray())
            {
                var def = ParseTheme(themeElement, baseExt);
                var entry = CloneBaseExtension(baseExt);
                entry.ThemeDefinition = def;
                if (index > 0)
                    entry = entry with { Id = $"{baseExt.Id}_{def.ThemeId}", IsThemeSubEntry = true };
                yield return entry;
                index++;
            }
        }
        else
        {
            baseExt.ThemeDefinition = ParseTheme(root, baseExt);
            yield return baseExt;
        }
    }

    private static LoadedExtension ParseManifest(JsonElement manifest)
    {
        var linkedPlugins = ReadLinkedIds(manifest, "linkedPlugins", "linkedPluginIds");
        var linkedLanguageExtensions = ReadLinkedIds(manifest, "linkedLanguageExtensions", "linkedLanguageExtensionIds", "languageExtensions");
        var linkedExtensions = ReadLinkedIds(manifest, "linkedExtensions", "linkedExtensionIds");
        var extension = new LoadedExtension
        {
            Id = manifest.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
            Version = manifest.TryGetProperty("version", out var ver) ? ver.GetString() ?? "" : "",
            Name = manifest.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
            Type = manifest.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "",
            Author = manifest.TryGetProperty("author", out var auth) ? auth.GetString() ?? "" : "",
            Description = manifest.TryGetProperty("description", out var desc) ? desc.GetString() ?? "" : "",
            EnableSemanticDiagnostics = manifest.TryGetProperty("enableSemanticDiagnostics", out var semantic) &&
                semantic.ValueKind == JsonValueKind.True,
            Extensions = manifest.TryGetProperty("extensions", out var exts) && exts.ValueKind == JsonValueKind.Array
                ? exts.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : string.Empty)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToArray()
                : [],
            Dependencies = manifest.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array
                ? deps.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : string.Empty)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToArray()
                : [],
            LinkedPlugins = linkedPlugins,
            LinkedLanguageExtensions = linkedLanguageExtensions,
            LinkedExtensions = linkedExtensions,
            LangRulesOptions = ReadStringDictionary(manifest, "langRulesOptions"),
            PluginAssemblyFileName = manifest.TryGetProperty("plugin", out var plugin) ? plugin.GetString() : null,
            LanguagePluginAssemblyFileName = manifest.TryGetProperty("languagePlugin", out var langPlugin) ? langPlugin.GetString() : null
        };
        if (manifest.TryGetProperty("overrides", out var overridesEl) && overridesEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in overridesEl.EnumerateObject())
            {
                if (prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    extension.FeatureOverrides[prop.Name] = prop.Value.GetBoolean();
                else if (prop.Value.ValueKind == JsonValueKind.String && bool.TryParse(prop.Value.GetString(), out var bVal))
                    extension.FeatureOverrides[prop.Name] = bVal;
            }
        }

        if (manifest.TryGetProperty("externalTools", out var tools) && tools.ValueKind == JsonValueKind.Array)
        {
            foreach (var tool in tools.EnumerateArray())
            {
                var command = tool.TryGetProperty("command", out var commandValue) ? commandValue.GetString() : null;
                if (string.IsNullOrWhiteSpace(command)) continue;
                extension.ExternalTools.Add(new ExternalLanguageTool
                {
                    Id = tool.TryGetProperty("id", out var toolId) ? toolId.GetString() ?? command : command,
                    Command = command,
                    Arguments = tool.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Array
                        ? arguments.EnumerateArray().Select(argument => argument.GetString() ?? string.Empty).ToArray()
                        : ["{file}"],
                    Format = tool.TryGetProperty("format", out var format) ? format.GetString() ?? "compiler" : "compiler",
                    Enabled = !tool.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False,
                    ProjectFiles = tool.TryGetProperty("projectFiles", out var projectFiles) && projectFiles.ValueKind == JsonValueKind.Array
                        ? projectFiles.EnumerateArray().Select(file => file.GetString() ?? string.Empty).Where(file => !string.IsNullOrWhiteSpace(file)).ToArray()
                        : [],
                    RequiresProject = tool.TryGetProperty("requiresProject", out var requiresProject) && requiresProject.ValueKind == JsonValueKind.True,
                });
            }
        }

        if (manifest.TryGetProperty("lsps", out var lspsElement) && lspsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in lspsElement.EnumerateArray())
            {
                try
                {
                    var lsp = ParseLspConfiguration(item, extension.Extensions);
                    if (lsp is not null)
                    {
                        extension.Lsps.Add(lsp);
                        extension.Lsp ??= lsp;
                    }
                    else
                    {
                        KodoDiagnostics.LogDebug($"Skipped malformed lsp entry for '{extension.Id}': lsp must have a non-empty command.");
                    }
                }
                catch (Exception ex)
                {
                    KodoDiagnostics.LogDebug($"Invalid lsp configuration for '{extension.Id}' (lsps array): {ex.Message}");
                }
            }
        }
        else if (manifest.TryGetProperty("lsp", out var lspElement))
        {
            try
            {
                var lsp = ParseLspConfiguration(lspElement, extension.Extensions);
                if (lsp is not null)
                {
                    extension.Lsp = lsp;
                    extension.Lsps.Add(lsp);
                }
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"Invalid lsp configuration for '{extension.Id}': {ex.Message}");
            }
        }
        if (extension.Lsps.Count == 0 && manifest.TryGetProperty("languageServers", out var langServersEl) && langServersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in langServersEl.EnumerateArray())
            {
                try
                {
                    var lsp = ParseLspConfiguration(item, extension.Extensions);
                    if (lsp is not null)
                    {
                        extension.Lsps.Add(lsp);
                        extension.Lsp ??= lsp;
                    }
                }
                catch (Exception ex) { KodoDiagnostics.LogDebug($"Invalid languageServers entry for '{extension.Id}': {ex.Message}"); }
            }
        }

        return extension;
    }

    internal static LspConfiguration? ParseLspConfiguration(JsonElement lspElement, string[] fallbackExtensions)
    {
        if (lspElement.ValueKind != JsonValueKind.Object)
        {
            KodoDiagnostics.LogDebug($"lsp must be an object, got {lspElement.ValueKind}");
            return null;
        }

        if (!lspElement.TryGetProperty("command", out var commandEl) || string.IsNullOrWhiteSpace(commandEl.GetString()))
            return null;

        var command = commandEl.GetString()!.Trim();

        string[] arguments = [];
        if (lspElement.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.Array)
            arguments = ReadStringArray(argsEl);
        else if (lspElement.TryGetProperty("args", out var args2) && args2.ValueKind == JsonValueKind.Array)
            arguments = ReadStringArray(args2);

        string[] languages = [];
        if (lspElement.TryGetProperty("languages", out var langEl) && langEl.ValueKind == JsonValueKind.Array)
            languages = ReadStringArray(langEl);
        else if (lspElement.TryGetProperty("languageIds", out var lang2) && lang2.ValueKind == JsonValueKind.Array)
            languages = ReadStringArray(lang2);
        else if (lspElement.TryGetProperty("language", out var langSingle) && langSingle.ValueKind == JsonValueKind.String)
            languages = [langSingle.GetString()!];

        string[] fileExtensions = [];
        if (lspElement.TryGetProperty("fileExtensions", out var fe) && fe.ValueKind == JsonValueKind.Array)
            fileExtensions = ReadStringArray(fe);
        else if (lspElement.TryGetProperty("extensions", out var fe2) && fe2.ValueKind == JsonValueKind.Array)
            fileExtensions = ReadStringArray(fe2);

        if (fileExtensions.Length == 0 && fallbackExtensions.Length > 0)
            fileExtensions = fallbackExtensions;

        fileExtensions = fileExtensions.Select(e => e.StartsWith(".") ? e : "." + e).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        languages = languages.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (lspElement.TryGetProperty("env", out var envEl) && envEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in envEl.EnumerateObject())
                env[prop.Name] = prop.Value.GetString() ?? prop.Value.ToString();
        }

        string? workingDirectory = null;
        if (lspElement.TryGetProperty("cwd", out var cwdEl) && cwdEl.ValueKind == JsonValueKind.String)
            workingDirectory = cwdEl.GetString();
        else if (lspElement.TryGetProperty("workingDirectory", out var wdEl) && wdEl.ValueKind == JsonValueKind.String)
            workingDirectory = wdEl.GetString();

        JsonElement? initOptions = null;
        if (lspElement.TryGetProperty("initializationOptions", out var initEl) && initEl.ValueKind != JsonValueKind.Undefined && initEl.ValueKind != JsonValueKind.Null)
            initOptions = initEl.Clone();
        else if (lspElement.TryGetProperty("initialization_options", out var init2) && init2.ValueKind != JsonValueKind.Undefined && init2.ValueKind != JsonValueKind.Null)
            initOptions = init2.Clone();

        string[] rootMarkers = [];
        if (lspElement.TryGetProperty("rootMarkers", out var rmEl) && rmEl.ValueKind == JsonValueKind.Array)
            rootMarkers = ReadStringArray(rmEl);
        else if (lspElement.TryGetProperty("rootPatterns", out var rpEl) && rpEl.ValueKind == JsonValueKind.Array)
            rootMarkers = ReadStringArray(rpEl);

        string providerId = "";
        if (lspElement.TryGetProperty("providerId", out var pidEl) && pidEl.ValueKind == JsonValueKind.String)
            providerId = pidEl.GetString() ?? "";
        else if (lspElement.TryGetProperty("provider", out var provEl) && provEl.ValueKind == JsonValueKind.String)
            providerId = provEl.GetString() ?? "";
        else if (lspElement.TryGetProperty("id", out var idEl2) && idEl2.ValueKind == JsonValueKind.String)
            providerId = idEl2.GetString() ?? "";

        string? displayName = null;
        if (lspElement.TryGetProperty("displayName", out var dnEl) && dnEl.ValueKind == JsonValueKind.String)
            displayName = dnEl.GetString();
        string? version = null;
        if (lspElement.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.String)
            version = verEl.GetString();
        string? installMethod = null;
        if (lspElement.TryGetProperty("installMethod", out var imEl) && imEl.ValueKind == JsonValueKind.String)
            installMethod = imEl.GetString();
        else if (lspElement.TryGetProperty("installationMethod", out var im2) && im2.ValueKind == JsonValueKind.String)
            installMethod = im2.GetString();
        string? packageName = null;
        if (lspElement.TryGetProperty("packageName", out var pnEl) && pnEl.ValueKind == JsonValueKind.String)
            packageName = pnEl.GetString();
        else if (lspElement.TryGetProperty("package", out var pkgEl) && pkgEl.ValueKind == JsonValueKind.String)
            packageName = pkgEl.GetString();
        var packageVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (lspElement.TryGetProperty("packageVersions", out var pvEl) && pvEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var pvProp in pvEl.EnumerateObject())
            {
                if (pvProp.Value.ValueKind != JsonValueKind.String) continue;
                var pvValue = pvProp.Value.GetString();
                if (string.IsNullOrWhiteSpace(pvValue)) continue;
                packageVersions[pvProp.Name.Trim()] = pvValue.Trim();
            }
        }
        string? downloadUrl = null;
        if (lspElement.TryGetProperty("downloadUrl", out var duEl) && duEl.ValueKind == JsonValueKind.String)
            downloadUrl = duEl.GetString();
        else if (lspElement.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
            downloadUrl = urlEl.GetString();
        else if (lspElement.TryGetProperty("downloadSource", out var dsEl) && dsEl.ValueKind == JsonValueKind.String)
            downloadUrl = dsEl.GetString();
        string? sha256 = null;
        if (lspElement.TryGetProperty("sha256", out var shaEl) && shaEl.ValueKind == JsonValueKind.String)
            sha256 = shaEl.GetString();
        else if (lspElement.TryGetProperty("checksum", out var csEl) && csEl.ValueKind == JsonValueKind.String)
            sha256 = csEl.GetString();
        else if (lspElement.TryGetProperty("sha256Checksum", out var sha2) && sha2.ValueKind == JsonValueKind.String)
            sha256 = sha2.GetString();
        string? runtime = null;
        if (lspElement.TryGetProperty("runtime", out var rtEl) && rtEl.ValueKind == JsonValueKind.String)
            runtime = rtEl.GetString();
        else if (lspElement.TryGetProperty("requiresRuntime", out var rrEl) && rrEl.ValueKind == JsonValueKind.String)
            runtime = rrEl.GetString();
        string? runtimeMinVersion = null;
        if (lspElement.TryGetProperty("runtimeMinVersion", out var rmvEl) && rmvEl.ValueKind == JsonValueKind.String)
            runtimeMinVersion = rmvEl.GetString();
        else if (lspElement.TryGetProperty("runtimeVersion", out var rvEl) && rvEl.ValueKind == JsonValueKind.String)
            runtimeMinVersion = rvEl.GetString();
        bool allowAutoInstall = true;
        if (lspElement.TryGetProperty("allowAutoInstall", out var aaiEl) && aaiEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            allowAutoInstall = aaiEl.GetBoolean();
        else if (lspElement.TryGetProperty("autoInstall", out var aiEl) && aiEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            allowAutoInstall = aiEl.GetBoolean();
        bool allowSystem = true;
        if (lspElement.TryGetProperty("allowSystem", out var asEl) && asEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            allowSystem = asEl.GetBoolean();
        else if (lspElement.TryGetProperty("allowSystemInstall", out var asiEl) && asiEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            allowSystem = asiEl.GetBoolean();
        string[] versionArgs = [];
        if (lspElement.TryGetProperty("versionArgs", out var vaEl) && vaEl.ValueKind == JsonValueKind.Array)
            versionArgs = ReadStringArray(vaEl);
        else if (lspElement.TryGetProperty("versionArgument", out var va2) && va2.ValueKind == JsonValueKind.String)
            versionArgs = new[] { va2.GetString()! };

        return new LspConfiguration
        {
            Command = command,
            Arguments = arguments,
            Languages = languages,
            FileExtensions = fileExtensions,
            Env = env,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory,
            InitializationOptions = initOptions,
            RootMarkers = rootMarkers,
            ProviderId = providerId ?? "",
            DisplayName = displayName,
            Version = version,
            InstallMethod = installMethod,
            PackageName = packageName,
            PackageVersions = packageVersions,
            DownloadUrl = downloadUrl,
            Sha256 = sha256,
            Runtime = runtime,
            RuntimeMinVersion = runtimeMinVersion,
            AllowAutoInstall = allowAutoInstall,
            AllowSystem = allowSystem,
            VersionArgs = versionArgs
        };
    }

    private static IEnumerable<string> EnumerateLanguageProfileNames()
    {
        yield return "language.json";
        yield return "language1.json";
        yield return "language2.json";
        yield return "language3.json";
        yield return "language4.json";
        yield return "language5.json";
    }

    private static void ParseLanguage(JsonElement lang, LoadedExtension ext)
    {
        var profile = ParseLanguageProfile(lang);
        if (profile.Extensions.Length > 0)
        {
            ext.SyntaxProfiles.Add(profile);
            return;
        }

        ApplyLanguageProfile(ext, profile);
        if (!string.IsNullOrWhiteSpace(profile.FileIcon) || profile.FileIcons.Count > 0)
            ext.SyntaxProfiles.Add(profile);
    }

    private static string? ReadCommentMarker(JsonElement lang, string name) =>
        lang.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? NormalizeSyntaxToken(value.GetString()) ?? string.Empty
            : null;

    private static LanguageSyntaxProfile ParseLanguageProfile(JsonElement lang)
    {
        var profile = new LanguageSyntaxProfile
        {
            Extensions = ReadStringArray(lang, "extensions"),
            FileIcon = lang.TryGetProperty("fileIcon", out var fileIcon) ? NormalizeSyntaxToken(fileIcon.GetString()) : null,
            FileIcons = ReadStringDictionary(lang, "fileIcons"),
            Keywords = ReadStringArray(lang, "keywords"),
            Types = ReadStringArray(lang, "types"),
            Functions = ReadStringArray(lang, "functions"),
            Properties = ReadStringArray(lang, "properties"),
            Namespaces = ReadStringArray(lang, "namespaces"),
            Blacklist = ReadStringArray(lang, "blacklist"),
            DeadCodeIgnore = ReadStringArray(lang, "deadCodeIgnore"),
            DeadCodeEntryPoints = ReadStringArray(lang, "deadCodeEntryPoints"),
            CommentLine = ReadCommentMarker(lang, "commentLine"),
            CommentBlockStart = ReadCommentMarker(lang, "commentBlockStart"),
            CommentBlockEnd = ReadCommentMarker(lang, "commentBlockEnd"),
            StringDelimiters = lang.TryGetProperty("stringDelimiters", out var sd) ? ReadStringArray(sd) : null,
            MultiLineStringDelimiters = lang.TryGetProperty("multiLineStringDelimiters", out var msd) ? ReadStringArray(msd) : null,
            DisableSingleQuoteStrings = lang.TryGetProperty("disableSingleQuoteStrings", out var dsqs) && dsqs.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? dsqs.GetBoolean()
                : null,
            ColorTokens = ReadColorTokens(lang)
        };

        return profile;
    }

    private static string[] ReadLinkedIds(JsonElement root, params string[] propertyNames)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var propertyName in propertyNames)
        {
            foreach (var id in ReadStringArray(root, propertyName))
            {
                var trimmed = id.Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed)) ids.Add(trimmed);
            }
        }
        return ids.ToArray();
    }

    private static Dictionary<string, string> ReadStringDictionary(JsonElement root, string propertyName)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.Object)
            return values;

        foreach (var property in value.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                values[property.Name] = property.Value.GetString()!.Trim();
        }

        return values;
    }

    private static ExtensionThemeDefinition ParseTheme(JsonElement theme, LoadedExtension ext) => new()
    {
        ThemeId = theme.TryGetProperty("themeId", out var themeId) ? themeId.GetString() ?? ext.Id : ext.Id,
        DisplayName = theme.TryGetProperty("displayName", out var displayName) ? displayName.GetString() ?? ext.Name : ext.Name,
        BaseTheme = theme.TryGetProperty("baseTheme", out var baseTheme) ? baseTheme.GetString() ?? "Dark" : "Dark",
        WindowBackground = GetThemeColor(theme, "windowBackground", "#000000"),
        TopBar = GetThemeColor(theme, "topBar", "#0E0E0E"),
        Sidebar = GetThemeColor(theme, "sidebar", "#0E0E0E"),
        Button = GetThemeColor(theme, "button", "#242424"),
        ButtonHover = GetThemeColor(theme, "buttonHover", "#343434"),
        EditorBackground = GetThemeColor(theme, "editorBackground", "#000000"),
        Card = GetThemeColor(theme, "card", "#121212"),
        PrimaryText = GetThemeColor(theme, "primaryText", "#FFFFFF"),
        MutedText = GetThemeColor(theme, "mutedText", "#BDBDBD"),
        SurfaceBorder = GetThemeColor(theme, "surfaceBorder", "#4A4A4A"),
        Accent = GetThemeColor(theme, "accent", KodoDesignTokens.DefaultAccentHex),
        PreviewBackground = GetThemeColor(theme, "previewBackground", GetThemeColor(theme, "editorBackground", "#000000")),
        PreviewBorder = GetThemeColor(theme, "previewBorder", GetThemeColor(theme, "surfaceBorder", "#4A4A4A"))
    };

    private void RefreshExtensionTheme()
    {
        foreach (var ext in LoadedExtensions)
        {
            ext.AccentBrush = AccentBrush;
            ext.CardBrush = CardBrush;
            ext.PrimaryTextBrush = PrimaryTextBrush;
            ext.SurfaceBorderBrush = SurfaceBorderBrush;
            ext.MutedTextBrush = MutedTextBrush;
            ext.NotifyAllBrushesChanged();
        }

        foreach (var ext in ThemeExtensions)
            ext.IsActiveTheme = string.Equals(ext.ThemeCardThemeId, _currentThemeName, StringComparison.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, LoadedExtension?> _effectiveLanguageExtensionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object EffectiveLanguageCacheLock = new();

    private void InvalidateEffectiveLanguageExtensionCache()
    {
        lock (EffectiveLanguageCacheLock) _effectiveLanguageExtensionCache.Clear();
    }

    private LoadedExtension? GetLanguageExtension(string filePath)
    {
        if (IsPlainTextFile(filePath))
            return null;

        var fileExt = Path.GetExtension(filePath).ToLowerInvariant();

        lock (EffectiveLanguageCacheLock)
        {
            if (_effectiveLanguageExtensionCache.TryGetValue(fileExt, out var cached)) return cached;
        }

        var extension = LoadedExtensions.FirstOrDefault(e =>
            !e.IsDisabled &&
            e.Type == "language" &&
            e.Extensions.Any(ex => ex.Equals(fileExt, StringComparison.OrdinalIgnoreCase)));

        if (extension is null)
        {
            lock (ContentSniffCacheLock)
            {
                if (_contentSniffCache.TryGetValue(filePath, out var cachedSniffed)) return cachedSniffed;
            }
            var sniffed = TryDetectLanguageFromContent(filePath);
            lock (ContentSniffCacheLock)
            {
                if (_contentSniffCache.Count >= 512) _contentSniffCache.Clear();
                _contentSniffCache[filePath] = sniffed;
            }
            return sniffed;
        }

        var resolved = ApplyMatchingSyntaxProfiles(extension, fileExt);

        lock (EffectiveLanguageCacheLock)
        {
            if (_effectiveLanguageExtensionCache.Count >= 512) _effectiveLanguageExtensionCache.Clear();
            _effectiveLanguageExtensionCache[fileExt] = resolved;
        }

        return resolved;
    }

    private static LoadedExtension? ApplyMatchingSyntaxProfiles(LoadedExtension extension, string fileExt)
    {
        var matchingProfiles = extension.SyntaxProfiles
            .Where(profile => profile.Extensions.Any(ex => ex.Equals(fileExt, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (matchingProfiles.Count == 0)
            return extension;

        var effectiveExtension = CloneBaseExtension(extension);
        if (matchingProfiles.Any(profile => profile.Keywords.Length > 0))
            effectiveExtension.Keywords = [];
        if (matchingProfiles.Any(profile => profile.Types.Length > 0))
            effectiveExtension.Types = [];
        if (matchingProfiles.Any(profile => profile.Functions.Length > 0))
            effectiveExtension.Functions = [];
        if (matchingProfiles.Any(profile => profile.Properties.Length > 0))
            effectiveExtension.Properties = [];
        if (matchingProfiles.Any(profile => profile.Namespaces.Length > 0))
            effectiveExtension.Namespaces = [];

        foreach (var profile in matchingProfiles)
            ApplyLanguageProfile(effectiveExtension, profile);

        return effectiveExtension;
    }

    private static JsonElement ReadManifestFromFolder(string folderPath)
    {
        using var manifestDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folderPath, "manifest.json")));
        return manifestDoc.RootElement.Clone();
    }

    private static bool ExtensionSourceMatchesId(string path, string extensionId, bool isDirectory)
    {
        try
        {
            var manifest = isDirectory
                ? ReadManifestFromFolder(path)
                : ReadManifestFromKox(path);

            return manifest.TryGetProperty("id", out var id) &&
                   string.Equals(id.GetString(), extensionId, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeGitHubUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return url;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var segments = uri.AbsolutePath.TrimStart('/').Split('/');
            if (segments.Length >= 5 &&
                segments[2].Equals("blob", StringComparison.OrdinalIgnoreCase) &&
                IsKodoExtensionsRepo(segments[0], segments[1]))
            {
                var owner = segments[0];
                var repo = segments[1];
                var branch = segments[3];
                var path = string.Join("/", segments, 4, segments.Length - 4);
                return $"https://raw.githubusercontent.com/{owner}/{repo}/{branch}/{path}";
            }
            return url;
        }

        if (uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        return url;
    }

    private static int CompareExtensionVersions(string left, string right)
    {
        var leftParts = ParseVersionNumbers(left);
        var rightParts = ParseVersionNumbers(right);
        return VersionNumberSequenceComparer.Instance.Compare(leftParts, rightParts);
    }

    private static string GetHighestKnownExtensionVersion(string declaredVersion, params string[] fileNameCandidates)
    {
        var bestVersion = declaredVersion ?? string.Empty;

        foreach (var candidate in fileNameCandidates)
        {
            var extractedVersion = ExtractVersionFromName(candidate);
            if (string.IsNullOrWhiteSpace(extractedVersion))
                continue;

            if (CompareExtensionVersions(extractedVersion, bestVersion) > 0)
                bestVersion = extractedVersion;
        }

        return bestVersion;
    }

    private static string GetBestKnownExtensionVersion(string manifestVersion, string sourcePath)
    {
        var inferredVersion = ExtractVersionFromName(Path.GetFileName(sourcePath));
        return CompareExtensionVersions(inferredVersion, manifestVersion) > 0
            ? inferredVersion
            : manifestVersion;
    }

    private static DateTime? GetExtensionSourceActivityUtc(string path, bool isDirectory)
    {
        try
        {
            var createdUtc = isDirectory ? Directory.GetCreationTimeUtc(path) : File.GetCreationTimeUtc(path);
            var modifiedUtc = isDirectory ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path);
            var activityUtc = createdUtc > modifiedUtc ? createdUtc : modifiedUtc;
            return activityUtc == DateTime.MinValue ? null : activityUtc;
        }
        catch
        {
            return null;
        }
    }

    private void AddOrReplaceLoadedExtension(IList<LoadedExtension> extensions, LoadedExtension extension)
    {
        var existingIndex = extensions
            .Select((item, index) => new { item, index })
            .FirstOrDefault(x => x.item.Id.Equals(extension.Id, StringComparison.OrdinalIgnoreCase));

        if (existingIndex is null)
        {
            extensions.Add(extension);
            return;
        }

        if (ShouldReplaceLoadedExtension(existingIndex.item, extension))
            extensions[existingIndex.index] = extension;
    }

    private void DeleteInstalledExtensionSources(string extensionId, string? pathToKeep = null)
    {
        foreach (var source in EnumerateInstalledExtensionSources(extensionId))
        {
            var resolvedPath = Path.GetFullPath(source.Path);
            if (!string.IsNullOrWhiteSpace(pathToKeep) &&
                string.Equals(resolvedPath, Path.GetFullPath(pathToKeep), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!IsPathInsideDirectory(resolvedPath, ExtensionsFolderPath) &&
                !IsPathInsideDirectory(resolvedPath, ProjectExtensionsFolderPath))
            {
                continue;
            }

            if (source.IsDirectory)
            {
                if (Directory.Exists(resolvedPath))
                    Directory.Delete(resolvedPath, recursive: true);
            }
            else
            {
                if (File.Exists(resolvedPath))
                    File.Delete(resolvedPath);
            }
        }
    }

    private string ResolveExtensionInstallPath(MarketplaceExtension marketplaceExtension, LoadedExtension? installedExtension)
    {
        if (installedExtension is not null &&
            !installedExtension.IsDirectorySource &&
            !string.IsNullOrWhiteSpace(installedExtension.SourcePath))
        {
            var sourcePath = Path.GetFullPath(installedExtension.SourcePath);
            if (IsPathInsideDirectory(sourcePath, ExtensionsFolderPath) ||
                IsPathInsideDirectory(sourcePath, ProjectExtensionsFolderPath))
            {
                return sourcePath;
            }
        }

        var fileName = string.IsNullOrWhiteSpace(marketplaceExtension.FileName)
            ? TryGetFileNameFromUrl(marketplaceExtension.DownloadUrl)
            : marketplaceExtension.FileName;

        fileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = $"{marketplaceExtension.Id}.kox";
        return Path.Combine(ExtensionsFolderPath, fileName);
    }

    private void DisposeExtensionFolderWatcher(FileSystemWatcher? watcher)
    {
        if (watcher is null)
            return;

        watcher.EnableRaisingEvents = false;
        watcher.Created -= ExtensionFolderWatcher_OnChanged;
        watcher.Deleted -= ExtensionFolderWatcher_OnChanged;
        watcher.Renamed -= ExtensionFolderWatcher_OnRenamed;
        watcher.Dispose();
    }

    private static bool IsExtensionFilePath(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".kox", StringComparison.OrdinalIgnoreCase) ||
               string.IsNullOrWhiteSpace(extension);
    }

    private void ExtensionFolderWatcher_OnRenamed(object sender, RenamedEventArgs e)
    {
        if (!IsExtensionFilePath(e.OldFullPath) && !IsExtensionFilePath(e.FullPath))
            return;

        QueueExtensionsRefresh();
    }

    private async void ExtensionsRefreshDebounceTimer_OnTick(object? sender, EventArgs e)
    {
        _extensionsRefreshDebounceTimer.Stop();
        await RefreshExtensionsDataAsync();
    }

    private static void ReplaceLoadedExtensionIcon(LoadedExtension extension, IconResult icon)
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
        extension.NotifyIconChanged();
    }

    private LoadedExtension? GetPreferredLoadedExtension(string extensionId) =>
        LoadedExtensions
            .Where(ext => ext.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(GetLoadedExtensionSourcePriority)
            .ThenByDescending(ext => ParseVersionNumbers(ext.Version), VersionNumberSequenceComparer.Instance)
            .FirstOrDefault();

    private bool ShouldReplaceLoadedExtension(LoadedExtension current, LoadedExtension candidate)
    {
        var currentPriority = GetLoadedExtensionSourcePriority(current);
        var candidatePriority = GetLoadedExtensionSourcePriority(candidate);
        if (candidatePriority != currentPriority)
            return candidatePriority > currentPriority;

        return CompareExtensionVersions(candidate.Version, current.Version) > 0;
    }

    private int GetLoadedExtensionSourcePriority(LoadedExtension extension)
    {
        if (!string.IsNullOrWhiteSpace(extension.SourcePath))
        {
            var sourcePath = Path.GetFullPath(extension.SourcePath);
            if (IsPathInsideDirectory(sourcePath, ExtensionsFolderPath))
                return 2;

            if (IsPathInsideDirectory(sourcePath, ProjectExtensionsFolderPath))
                return 1;
        }

        return 0;
    }

    private static string PrefixExtensionPath(string folderName, string suffix)
    {
        suffix = suffix.Replace('\\', '/').TrimStart('/');
        return string.IsNullOrWhiteSpace(suffix) ? folderName : $"{folderName}/{suffix}";
    }

    private IEnumerable<string> GetExtensionSearchPaths()
    {
        yield return ExtensionsFolderPath;

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var legacy = Path.Combine(KodoPaths.LegacyDataRoot, "Extensions");
            if (!FileSystemPaths.Equals(legacy, ExtensionsFolderPath) && Directory.Exists(legacy))
                yield return legacy;
        }

        foreach (var devSource in EnumerateDevelopmentExtensionSources())
            if (!FileSystemPaths.Equals(devSource, ExtensionsFolderPath) && Directory.Exists(devSource))
                yield return devSource;
    }

    private static IEnumerable<string> EnumerateDevelopmentExtensionSources()
    {
        var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        if (string.IsNullOrWhiteSpace(baseDirectory)) yield break;

        string? projectDirectory = null;
        var candidateDirectory = baseDirectory;
        for (var level = 0; level < 8; level++)
        {
            if (IsDevelopmentProjectDirectory(candidateDirectory))
            {
                projectDirectory = candidateDirectory;
                break;
            }

            var parent = Path.GetDirectoryName(candidateDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(parent) || FileSystemPaths.Equals(parent, candidateDirectory)) break;
            candidateDirectory = parent;
        }

        if (projectDirectory is null) yield break;

        var normalizedBase = TryGetFullDirectoryPath(baseDirectory);
        var normalizedProject = TryGetFullDirectoryPath(projectDirectory);
        var srcPath = TryGetFullDirectoryPath(Path.Combine(projectDirectory, "Extensions"));
        if (normalizedBase is null || normalizedProject is null || srcPath is null) yield break;

        if (FileSystemPaths.Equals(srcPath, normalizedProject)) yield break;
        if (!FileSystemPaths.IsPrefixOf(srcPath, normalizedProject)) yield break;
        if (FileSystemPaths.IsPrefixOf(normalizedBase, srcPath)) yield break;
        if (FileSystemPaths.Equals(srcPath, TryGetFullDirectoryPath(Path.GetPathRoot(srcPath)))) yield break;

        yield return srcPath;
    }

    private static bool IsDevelopmentProjectDirectory(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return false;
            if (!Directory.EnumerateFiles(directory, "*.csproj", SearchOption.TopDirectoryOnly).Any()) return false;
            return Directory.EnumerateDirectories(directory, "bin", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            return false;
        }
    }

    private static string? TryGetFullDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return null;
        }
    }

    private IEnumerable<(string Path, bool IsDirectory)> EnumerateInstalledExtensionSources(string extensionId)
    {
        foreach (var searchPath in GetExtensionSearchPaths())
        {
            if (!Directory.Exists(searchPath))
                continue;

            foreach (var koxFile in Directory.EnumerateFiles(searchPath).Where(f => f.EndsWith(".kox", StringComparison.OrdinalIgnoreCase)))
            {
                if (ExtensionSourceMatchesId(koxFile, extensionId, isDirectory: false))
                    yield return (koxFile, false);
            }

            foreach (var dir in Directory.GetDirectories(searchPath))
            {
                if (ExtensionSourceMatchesId(dir, extensionId, isDirectory: true))
                    yield return (dir, true);
            }
        }
    }

    private static LoadedExtension CloneBaseExtension(LoadedExtension src)
    {
        var clone = new LoadedExtension
        {
            Id = src.Id,
            Version = src.Version,
            Name = src.Name,
            Type = src.Type,
            Author = src.Author,
            Description = src.Description,
            Extensions = src.Extensions,
            LinkedPlugins = src.LinkedPlugins.ToArray(),
            LinkedLanguageExtensions = src.LinkedLanguageExtensions.ToArray(),
            LinkedExtensions = src.LinkedExtensions.ToArray(),
            LangRulesOptions = new Dictionary<string, string>(src.LangRulesOptions, StringComparer.OrdinalIgnoreCase),
            Keywords = src.Keywords,
            Types = src.Types,
            Functions = src.Functions,
            Properties = src.Properties,
            Namespaces = src.Namespaces,
            Blacklist = src.Blacklist,
            DeadCodeIgnore = src.DeadCodeIgnore,
            DeadCodeEntryPoints = src.DeadCodeEntryPoints,
            CommentLine = src.CommentLine,
            CommentBlockStart = src.CommentBlockStart,
            CommentBlockEnd = src.CommentBlockEnd,
            StringDelimiters = src.StringDelimiters.ToArray(),
            MultiLineStringDelimiters = src.MultiLineStringDelimiters.ToArray(),
            DisableSingleQuoteStrings = src.DisableSingleQuoteStrings,
            ColorTokens = new Dictionary<string, string>(src.ColorTokens),
            SourcePath = src.SourcePath,
            IsDirectorySource = src.IsDirectorySource,
            InstalledOnUtc = src.InstalledOnUtc,
            PluginAssemblyFileName = src.PluginAssemblyFileName,
            LanguagePluginAssemblyFileName = src.LanguagePluginAssemblyFileName,
            EnableSemanticDiagnostics = src.EnableSemanticDiagnostics,
            PluginFolderPath = src.PluginFolderPath,
            LanguagePluginFolderPath = src.LanguagePluginFolderPath,
            Lsp = src.Lsp,
            LspStatus = src.LspStatus,
            LspStatusMessage = src.LspStatusMessage,
            IconImage = src.IconImage,
            IconBytes = src.IconBytes,
        };
        clone.Lsps.AddRange(src.Lsps);
        foreach (var kv in src.FeatureOverrides) clone.FeatureOverrides[kv.Key] = kv.Value;
        foreach (var kv in src.LspProviderStatuses) clone.LspProviderStatuses[kv.Key] = kv.Value;
        clone.ExternalTools.AddRange(src.ExternalTools.Select(tool => new ExternalLanguageTool
        {
            Id = tool.Id,
            Command = tool.Command,
            Arguments = tool.Arguments.ToArray(),
            Format = tool.Format,
            Enabled = tool.Enabled,
            ProjectFiles = tool.ProjectFiles.ToArray(),
            RequiresProject = tool.RequiresProject,
        }));
        return clone;
    }

    private static void ApplyLanguageProfile(LoadedExtension ext, LanguageSyntaxProfile profile)
    {
        ext.Keywords = ext.Keywords.Union(profile.Keywords).ToArray();
        ext.Types = ext.Types.Union(profile.Types).ToArray();
        ext.Functions = ext.Functions.Union(profile.Functions).ToArray();
        ext.Properties = ext.Properties.Union(profile.Properties).ToArray();
        ext.Namespaces = ext.Namespaces.Union(profile.Namespaces).ToArray();
        ext.Blacklist = ext.Blacklist.Union(profile.Blacklist).ToArray();
        ext.DeadCodeIgnore = ext.DeadCodeIgnore.Union(profile.DeadCodeIgnore).ToArray();
        ext.DeadCodeEntryPoints = ext.DeadCodeEntryPoints.Union(profile.DeadCodeEntryPoints).ToArray();

        if (profile.CommentLine is not null)
            ext.CommentLine = profile.CommentLine;
        if (profile.CommentBlockStart is not null)
            ext.CommentBlockStart = profile.CommentBlockStart;
        if (profile.CommentBlockEnd is not null)
            ext.CommentBlockEnd = profile.CommentBlockEnd;
        if (profile.StringDelimiters is not null)
            ext.StringDelimiters = profile.StringDelimiters.ToArray();
        if (profile.MultiLineStringDelimiters is not null)
            ext.MultiLineStringDelimiters = profile.MultiLineStringDelimiters.ToArray();
        if (profile.DisableSingleQuoteStrings.HasValue)
            ext.DisableSingleQuoteStrings = profile.DisableSingleQuoteStrings.Value;

        foreach (var (key, value) in profile.ColorTokens)
            ext.ColorTokens[key] = value;
    }

    private LoadedExtension? TryDetectLanguageFromContent(string filePath)
    {
        try
        {
            string? firstLine = null;
            using (var reader = new StreamReader(filePath, detectEncodingFromByteOrderMarks: true))
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length > 0)
                    {
                        firstLine = trimmed;
                        break;
                    }
                }
            }

            if (firstLine is null)
                return null;

            string? syntheticExt = null;

            if (firstLine.StartsWith("<Project", StringComparison.OrdinalIgnoreCase))
                syntheticExt = ".csproj";
            else if (firstLine.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) ||
                     firstLine.StartsWith("<", StringComparison.OrdinalIgnoreCase))
                syntheticExt = ".xml";

            if (syntheticExt is null)
                return null;

            return LoadedExtensions.FirstOrDefault(e =>
                !e.IsDisabled &&
                e.Type == "language" &&
                e.Extensions.Any(ex => ex.Equals(syntheticExt, StringComparison.OrdinalIgnoreCase)));
        }
        catch
        {
            return null;
        }
    }

    private void ApplySyntaxHighlighting(LoadedExtension ext)
    {
        if (EditorTextBox is null) return;

        if (ReferenceEquals(_appliedSyntaxExtension, ext))
            return;

        var syntaxWatch = System.Diagnostics.Stopwatch.StartNew();
        var syntaxProfile = ResolveCompiledSyntaxProfile(ext);
        KodoHighlightingDefinition definition;
        lock (_highlightingCacheLock)
        {
            if (!_highlightingCache.TryGetValue(ext, out definition!))
            {
                definition = new KodoHighlightingDefinition(ext, syntaxProfile);
                _highlightingCache[ext] = definition;
            }
        }
        syntaxWatch.Stop();
        KodoDiagnostics.ReportSlowStage("syntax profile compile", syntaxWatch.ElapsedMilliseconds, 500, $"ext={ext.Id}");

        _appliedSyntaxExtension = ext;
        _highlightedPath = _currentFilePath;
        KodoDiagnostics.LogDebug($"ApplySyntaxHighlighting ext={ext.Id} path={_currentFilePath}");
        EditorTextBox.SyntaxHighlighting = definition;
        ArmLayoutProbe("layout/after syntax apply");
        ConfigureRainbowBrackets(ext);
        ConfigureInterpolatedStrings(syntaxProfile);
        ConfigureHtmlEmbeddedHighlighting(ext);
        ConfigureMarkdownHighlighting(ext);

        EditorTextBox.TextArea.TextView.InvalidateLayer(KnownLayer.Text);
    }

    private void ApplyPaneSyntaxHighlighting(EditorPaneState pane, TextEditor editor, EditorTab? tab)
    {
        var isSecondary = ReferenceEquals(pane, _secondaryEditorPane);
        var extension = tab is null || tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path)
            ? null
            : GetLanguageExtension(tab.Path);
        var definition = extension is null || tab is null ? null : GetSyntaxHighlightingForPath(tab.Path);
        editor.SyntaxHighlighting = definition;
        if (isSecondary)
            _secondaryAppliedSyntaxExtension = extension;
        else
            _primaryAppliedSyntaxExtension = extension;

        var isMarkdown = KodoExtensionIds.IsMarkdown(extension?.Id);
        (isSecondary ? _secondaryRainbowBracketColorizer : _primaryRainbowBracketColorizer)
            .UpdateSyntax(isMarkdown ? null : extension);
        (isSecondary ? _secondaryInterpolatedStringColorizer : _primaryInterpolatedStringColorizer)
            .UpdateSyntax(extension is null ? null : ResolveCompiledSyntaxProfile(extension));
        (isSecondary ? _secondaryHtmlEmbeddedColorizer : _primaryHtmlEmbeddedColorizer)
            .UpdateSyntax(extension, ResolveHtmlEmbeddedSyntaxProfile);
        (isSecondary ? _secondaryMarkdownColorizer : _primaryMarkdownColorizer)
            .UpdateSyntax(extension, ResolveFenceLanguageSyntaxProfile, ResolveInlineCodeLanguageExtension);
        (isSecondary ? _secondaryIndentGuideRenderer : _primaryIndentGuideRenderer).IsEnabled = extension is not null;
        editor.TextArea.TextView.InvalidateLayer(KnownLayer.Text);
        editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    public KodoHighlightingDefinition? GetSyntaxHighlightingForPath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var extension = GetLanguageExtension(filePath);
        if (extension is null) return null;
        lock (_highlightingCacheLock)
        {
            if (_highlightingCache.TryGetValue(extension, out var cached)) return cached;
            var created = new KodoHighlightingDefinition(extension, ResolveCompiledSyntaxProfile(extension));
            if (_highlightingCache.Count >= 256) _highlightingCache.Clear();
            _highlightingCache[extension] = created;
            return created;
        }
    }

    private CompiledSyntaxProfile ResolveCompiledSyntaxProfile(LoadedExtension extension)
    {
        if (_compiledSyntaxProfileCache.Count > 256)
            _compiledSyntaxProfileCache.Clear();
        var profile = _compiledSyntaxProfileCache.GetOrAdd(
            extension,
            static item => new Lazy<CompiledSyntaxProfile>(
                () => CompiledSyntaxProfile.Create(item),
                LazyThreadSafetyMode.ExecutionAndPublication));
        return profile.Value;
    }

    private void ConfigureHtmlEmbeddedHighlighting(LoadedExtension? extension)
    {
        _htmlEmbeddedColorizer.UpdateSyntax(extension, ResolveHtmlEmbeddedSyntaxProfile);
    }

    private void ConfigureMarkdownHighlighting(LoadedExtension? extension)
    {
        _markdownColorizer.UpdateSyntax(extension, ResolveFenceLanguageSyntaxProfile, ResolveInlineCodeLanguageExtension);
    }

    private CompiledSyntaxProfile? FindLanguageSyntaxProfileForFileExtension(string extension)
    {
        List<LoadedExtension> snapshot;
        lock (LoadedExtensionsLock) snapshot = LoadedExtensions.ToList();
        var loadedExtension = snapshot.FirstOrDefault(loadedExtension =>
            string.Equals(loadedExtension.Type, "language", StringComparison.OrdinalIgnoreCase) &&
            loadedExtension.Extensions.Any(ext => string.Equals(ext, extension, StringComparison.OrdinalIgnoreCase)));

        return loadedExtension is null ? null : ResolveCompiledSyntaxProfile(loadedExtension);
    }

    private readonly Dictionary<string, LoadedExtension?> _fenceLanguageCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object FenceLanguageCacheLock = new();

    private void InvalidateFenceLanguageCache()
    {
        lock (FenceLanguageCacheLock) _fenceLanguageCache.Clear();
    }

    private LoadedExtension? ResolveFenceLanguageExtension(string fenceLanguage)
    {
        if (string.IsNullOrWhiteSpace(fenceLanguage))
            return null;

        lock (FenceLanguageCacheLock)
        {
            if (_fenceLanguageCache.TryGetValue(fenceLanguage, out var cached)) return cached;
        }

        var resolved = ResolveFenceLanguageExtensionUncached(fenceLanguage);

        lock (FenceLanguageCacheLock)
        {
            if (_fenceLanguageCache.Count >= 256) _fenceLanguageCache.Clear();
            _fenceLanguageCache[fenceLanguage] = resolved;
        }

        return resolved;
    }

    private LoadedExtension? ResolveFenceLanguageExtensionUncached(string fenceLanguage)
    {
        List<LoadedExtension> snapshot;
        lock (LoadedExtensionsLock) snapshot = LoadedExtensions.ToList();
        return FenceLanguageResolver.Resolve(snapshot, fenceLanguage);
    }

    private LoadedExtension? ResolveInlineCodeLanguageExtension(string codeSnippet) =>
        InlineCodeLanguageDetector.Resolve(LoadedExtensions, codeSnippet);

    private void ConfigureRainbowBrackets(LoadedExtension? ext)
    {
        var isMarkdown = KodoExtensionIds.IsMarkdown(ext?.Id);
        _rainbowBracketColorizer.UpdateSyntax(isMarkdown ? null : ext);
    }

    private void SetSelectedExtensionsTab(string tab)
    {
        if (string.Equals(_selectedExtensionsTab, tab, StringComparison.Ordinal)) return;
        _selectedExtensionsTab = tab;
        RecordPassiveAction(tab switch
        {
            ExtensionsTabModes.Installed => "cmd.marketplace-tab-installed",
            ExtensionsTabModes.Languages => "cmd.marketplace-tab-languages",
            ExtensionsTabModes.Themes => "cmd.marketplace-tab-themes",
            ExtensionsTabModes.Plugins => "cmd.marketplace-tab-plugins",
            ExtensionsTabModes.Compilers => "cmd.marketplace-tab-compilers",
            _ => "cmd.open-marketplace",
        });
        SelectedMarketplaceExtension = null;
        OnPropertyChanged(nameof(IsInstalledTabSelected));
        OnPropertyChanged(nameof(IsLanguagesTabSelected));
        OnPropertyChanged(nameof(IsThemesTabSelected));
        OnPropertyChanged(nameof(IsPluginsTabSelected));
        OnPropertyChanged(nameof(IsCompilersTabSelected));
        OnPropertyChanged(nameof(IsMarketplaceSectionTabSelected));
        OnPropertyChanged(nameof(SelectedExtensionSort));
        NotifyExtensionFiltersChanged();
    }

}
