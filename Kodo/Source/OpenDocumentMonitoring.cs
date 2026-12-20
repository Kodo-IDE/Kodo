// Licensed under the GNU GPL-v3.0
using Avalonia.Threading;
using AvaloniaEdit.Document;
using Kodo.Editor;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{
    private const int MaximumExternalOpenDocumentWatchers = 64;
    private const int OpenDocumentChangeDebounceMilliseconds = 250;
    private const int OpenDocumentReconcileIntervalMilliseconds = 2000;
    private const int OpenDocumentWatcherRetrySeconds = 30;
    private const int OpenDocumentSelfSaveReconcileSeconds = 10;
    private readonly object _openDocumentEventLock = new();
    private readonly HashSet<string> _openDocumentMonitorPaths = new(FileSystemPaths.Comparer);
    private readonly HashSet<string> _openDocumentMonitorAncestors = new(FileSystemPaths.Comparer);
    private readonly HashSet<string> _pendingOpenDocumentChangedPaths = new(FileSystemPaths.Comparer);
    private readonly HashSet<string> _pendingOpenDocumentDeletedPaths = new(FileSystemPaths.Comparer);
    private readonly Dictionary<string, string> _pendingOpenDocumentRenames = new(FileSystemPaths.Comparer);
    private readonly Dictionary<string, FileSystemWatcher> _externalOpenDocumentWatchers = new(FileSystemPaths.Comparer);
    private readonly Dictionary<string, DateTime> _openDocumentWatcherRetryTimes = new(FileSystemPaths.Comparer);
    private readonly Dictionary<string, (DateTime WriteTimeUtc, long Length, DateTime ExpiresUtc)> _recentOpenDocumentSelfSaves = new(FileSystemPaths.Comparer);
    private readonly HashSet<EditorTab> _openTabsReloading = new();
    private DispatcherTimer? _openDocumentChangeDebounceTimer;
    private DispatcherTimer? _openDocumentReconcileTimer;
    private bool _openDocumentEventDispatchPending;
    private bool _openDocumentProcessingInProgress;
    private bool _openDocumentMonitoringDisposed;

    private enum OpenTabReloadOutcome
    {
        Ready,
        Reloaded,
        Reused,
        SkippedDirty,
        SkippedNoFile,
        SkippedChanged,
        Failed
    }

    private readonly record struct OpenTabReloadResult(OpenTabReloadOutcome Outcome, string? FailureMessage = null);

    private readonly record struct OpenTabReloadCapture(
        OpenTabReloadOutcome Outcome,
        bool CanRefresh,
        string Path,
        bool IsImage,
        Encoding Encoding,
        LineEnding LineEnding,
        TextDocument? Document,
        ITextSourceVersion? Version,
        string Content,
        EditorTextSnapshot? Snapshot);

    private sealed record OpenTabDiskRead(
        string Content,
        Encoding Encoding,
        LineEnding LineEnding,
        bool IsImage,
        bool IsCorrupted,
        DateTime LastWriteTimeUtc,
        long Length,
        bool ChangedDuringRead = false);

    private void EnsureOpenDocumentMonitorTimers()
    {
        if (_openDocumentMonitoringDisposed)
            return;

        if (_openDocumentChangeDebounceTimer is null)
        {
            _openDocumentChangeDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(OpenDocumentChangeDebounceMilliseconds)
            };
            _openDocumentChangeDebounceTimer.Tick += OpenDocumentChangeDebounceTimer_OnTick;
        }

        if (_openDocumentReconcileTimer is null)
        {
            _openDocumentReconcileTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(OpenDocumentReconcileIntervalMilliseconds)
            };
            _openDocumentReconcileTimer.Tick += OpenDocumentReconcileTimer_OnTick;
        }
    }

    private void RefreshOpenDocumentMonitoring()
    {
        if (_openDocumentMonitoringDisposed)
            return;

        EnsureOpenDocumentMonitorTimers();
        UpdateOpenDocumentMonitorSnapshot();
        UpdateExternalOpenDocumentWatchers();

        if (!HasMonitorableOpenDocuments())
        {
            _openDocumentReconcileTimer?.Stop();
            _openDocumentChangeDebounceTimer?.Stop();
            ClearPendingOpenDocumentEvents();
            DisposeAllExternalOpenDocumentWatchers();
            _openDocumentWatcherRetryTimes.Clear();
            return;
        }

        if (_openDocumentReconcileTimer is { IsEnabled: false } reconcileTimer)
            reconcileTimer.Start();
    }

    private bool HasMonitorableOpenDocuments() =>
        OpenTabs.Any(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path));

    private void UpdateOpenDocumentMonitorSnapshot()
    {
        var paths = new HashSet<string>(FileSystemPaths.Comparer);
        var ancestors = new HashSet<string>(FileSystemPaths.Comparer);

        foreach (var tab in OpenTabs)
        {
            if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
                continue;

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(tab.Path);
            }
            catch
            {
                continue;
            }

            paths.Add(fullPath);
            var directory = Path.GetDirectoryName(fullPath);
            while (!string.IsNullOrWhiteSpace(directory))
            {
                var trimmed = Path.TrimEndingDirectorySeparator(directory);
                if (string.IsNullOrWhiteSpace(trimmed) || !ancestors.Add(trimmed))
                    break;

                var parent = Path.GetDirectoryName(trimmed);
                if (string.IsNullOrWhiteSpace(parent) || FileSystemPaths.Equals(parent, trimmed))
                    break;
                directory = parent;
            }
        }

        lock (_openDocumentEventLock)
        {
            _openDocumentMonitorPaths.Clear();
            _openDocumentMonitorPaths.UnionWith(paths);
            _openDocumentMonitorAncestors.Clear();
            _openDocumentMonitorAncestors.UnionWith(ancestors);
        }
    }

    private void UpdateExternalOpenDocumentWatchers()
    {
        var desiredDirectories = new HashSet<string>(FileSystemPaths.Comparer);
        var hasProjectWatcher = _projectFolderWatcher is not null && !string.IsNullOrWhiteSpace(_currentFolderPath);

        foreach (var tab in OpenTabs)
        {
            if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
                continue;

            string? directory;
            try
            {
                directory = Path.GetDirectoryName(Path.GetFullPath(tab.Path));
            }
            catch
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(directory))
                continue;
            if (hasProjectWatcher && IsPathInsideDirectory(directory, _currentFolderPath!))
                continue;
            desiredDirectories.Add(directory);
        }

        foreach (var existingDirectory in _externalOpenDocumentWatchers.Keys.ToList())
        {
            if (!desiredDirectories.Contains(existingDirectory))
                RemoveExternalOpenDocumentWatcher(existingDirectory);
        }

        var now = DateTime.UtcNow;
        foreach (var directory in desiredDirectories)
        {
            if (_externalOpenDocumentWatchers.ContainsKey(directory))
                continue;
            if (_externalOpenDocumentWatchers.Count >= MaximumExternalOpenDocumentWatchers)
                break;
            if (_openDocumentWatcherRetryTimes.TryGetValue(directory, out var retryAt) && retryAt > now)
                continue;

            try
            {
                var watcher = new FileSystemWatcher(directory)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 16 * 1024,
                };
                watcher.Created += ExternalOpenDocumentWatcher_OnChanged;
                watcher.Deleted += ExternalOpenDocumentWatcher_OnChanged;
                watcher.Renamed += ExternalOpenDocumentWatcher_OnChanged;
                watcher.Changed += ExternalOpenDocumentWatcher_OnChanged;
                watcher.Error += ExternalOpenDocumentWatcher_OnError;
                watcher.EnableRaisingEvents = true;
                _externalOpenDocumentWatchers[directory] = watcher;
                _openDocumentWatcherRetryTimes.Remove(directory);
            }
            catch (Exception ex)
            {
                _openDocumentWatcherRetryTimes[directory] = now.AddSeconds(OpenDocumentWatcherRetrySeconds);
                KodoDiagnostics.LogDebug($"Open-document watcher unavailable for '{directory}'", ex);
            }
        }
    }

    private void RemoveExternalOpenDocumentWatcher(string directory)
    {
        if (!_externalOpenDocumentWatchers.Remove(directory, out var watcher))
            return;

        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= ExternalOpenDocumentWatcher_OnChanged;
            watcher.Deleted -= ExternalOpenDocumentWatcher_OnChanged;
            watcher.Renamed -= ExternalOpenDocumentWatcher_OnChanged;
            watcher.Changed -= ExternalOpenDocumentWatcher_OnChanged;
            watcher.Error -= ExternalOpenDocumentWatcher_OnError;
            watcher.Dispose();
        }
        catch
        {
        }
    }

    private void DisposeAllExternalOpenDocumentWatchers()
    {
        foreach (var directory in _externalOpenDocumentWatchers.Keys.ToList())
            RemoveExternalOpenDocumentWatcher(directory);
    }

    private void DisposeOpenDocumentMonitoring()
    {
        _openDocumentMonitoringDisposed = true;
        if (_openDocumentChangeDebounceTimer is not null)
        {
            _openDocumentChangeDebounceTimer.Tick -= OpenDocumentChangeDebounceTimer_OnTick;
            _openDocumentChangeDebounceTimer.Stop();
            _openDocumentChangeDebounceTimer = null;
        }
        if (_openDocumentReconcileTimer is not null)
        {
            _openDocumentReconcileTimer.Tick -= OpenDocumentReconcileTimer_OnTick;
            _openDocumentReconcileTimer.Stop();
            _openDocumentReconcileTimer = null;
        }
        DisposeAllExternalOpenDocumentWatchers();
        _openDocumentWatcherRetryTimes.Clear();
        lock (_openDocumentEventLock)
            _recentOpenDocumentSelfSaves.Clear();
        ClearPendingOpenDocumentEvents();
        lock (_openDocumentEventLock)
        {
            _openDocumentMonitorPaths.Clear();
            _openDocumentMonitorAncestors.Clear();
        }
        _openTabsReloading.Clear();
    }

    private void ExternalOpenDocumentWatcher_OnChanged(object sender, FileSystemEventArgs e) =>
        QueueOpenDocumentWatcherEvent(e.FullPath, e.ChangeType, (e as RenamedEventArgs)?.OldFullPath);

    private void ExternalOpenDocumentWatcher_OnError(object sender, ErrorEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            var removed = false;
            foreach (var pair in _externalOpenDocumentWatchers.ToList())
            {
                if (!ReferenceEquals(pair.Value, sender))
                    continue;
                RemoveExternalOpenDocumentWatcher(pair.Key);
                _openDocumentWatcherRetryTimes[pair.Key] = DateTime.UtcNow.AddSeconds(2);
                removed = true;
            }

            if (!removed)
                return;

            QueueAllOpenDocumentsForReconciliation();
            RefreshOpenDocumentMonitoring();
        });

    private void HandleProjectFolderWatcherError(object sender)
    {
        if (!ReferenceEquals(sender, _projectFolderWatcher))
            return;

        var folderPath = _currentFolderPath;
        if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
            SetupProjectFolderWatcher(folderPath);
        else
            DisposeProjectFolderWatcher();

        QueueAllOpenDocumentsForReconciliation();
        RefreshOpenDocumentMonitoring();
    }

    private void QueueOpenDocumentWatcherEvent(string fullPath, WatcherChangeTypes changeType, string? oldFullPath = null)
    {
        if (_openDocumentMonitoringDisposed || string.IsNullOrWhiteSpace(fullPath))
            return;

        string normalizedPath;
        try
        {
            normalizedPath = Path.GetFullPath(fullPath);
        }
        catch
        {
            return;
        }

        string? normalizedOldPath = null;
        if (!string.IsNullOrWhiteSpace(oldFullPath))
        {
            try
            {
                normalizedOldPath = Path.GetFullPath(oldFullPath);
            }
            catch
            {
                normalizedOldPath = null;
            }
        }

        lock (_openDocumentEventLock)
        {
            if (!IsOpenDocumentWatcherEventRelevantLocked(normalizedPath, normalizedOldPath, changeType))
                return;

            if (changeType == WatcherChangeTypes.Renamed && normalizedOldPath is not null)
                _pendingOpenDocumentRenames[normalizedOldPath] = normalizedPath;
            else if (changeType == WatcherChangeTypes.Deleted)
                _pendingOpenDocumentDeletedPaths.Add(normalizedPath);
            else
                _pendingOpenDocumentChangedPaths.Add(normalizedPath);

            if (_openDocumentEventDispatchPending)
                return;

            _openDocumentEventDispatchPending = true;
        }

        Dispatcher.UIThread.Post(SchedulePendingOpenDocumentProcessing);
    }

    private bool IsOpenDocumentWatcherEventRelevantLocked(string path, string? oldPath, WatcherChangeTypes changeType)
    {
        if (_openDocumentMonitorPaths.Contains(path))
            return true;

        if (changeType == WatcherChangeTypes.Renamed)
        {
            if (oldPath is not null &&
                (_openDocumentMonitorPaths.Contains(oldPath) || _openDocumentMonitorAncestors.Contains(oldPath)))
                return true;
            if (_openDocumentMonitorAncestors.Contains(path))
                return true;
        }

        return changeType == WatcherChangeTypes.Deleted && _openDocumentMonitorAncestors.Contains(path);
    }

    private void SchedulePendingOpenDocumentProcessing()
    {
        if (_openDocumentMonitoringDisposed)
            return;

        EnsureOpenDocumentMonitorTimers();
        if (_openDocumentChangeDebounceTimer is null)
            return;

        _openDocumentChangeDebounceTimer.Stop();
        _openDocumentChangeDebounceTimer.Start();
    }

    private void QueueOpenDocumentChangedPathForProcessing(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        string normalizedPath;
        try
        {
            normalizedPath = Path.GetFullPath(path);
        }
        catch
        {
            return;
        }

        lock (_openDocumentEventLock)
        {
            _pendingOpenDocumentChangedPaths.Add(normalizedPath);
            _openDocumentEventDispatchPending = true;
        }

        SchedulePendingOpenDocumentProcessing();
    }

    private void QueueOpenDocumentsForReconciliation(IEnumerable<string> paths)
    {
        var added = false;
        lock (_openDocumentEventLock)
        {
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                try
                {
                    if (_pendingOpenDocumentChangedPaths.Add(Path.GetFullPath(path)))
                        added = true;
                }
                catch
                {
                }
            }

            if (!added || _openDocumentEventDispatchPending)
                return;

            _openDocumentEventDispatchPending = true;
        }

        Dispatcher.UIThread.Post(SchedulePendingOpenDocumentProcessing);
    }

    private void QueueAllOpenDocumentsForReconciliation()
    {
        var paths = OpenTabs
            .Where(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path))
            .Select(tab => tab.Path)
            .ToList();
        if (paths.Count == 0)
            return;

        QueueOpenDocumentsForReconciliation(paths);
    }

    private void RequeueOpenDocumentChangedPaths(IEnumerable<string> paths)
    {
        lock (_openDocumentEventLock)
        {
            foreach (var path in paths)
                _pendingOpenDocumentChangedPaths.Add(path);
            _openDocumentEventDispatchPending = true;
        }

        SchedulePendingOpenDocumentProcessing();
    }

    private bool HasPendingOpenDocumentEvents()
    {
        lock (_openDocumentEventLock)
            return _pendingOpenDocumentChangedPaths.Count > 0 ||
                   _pendingOpenDocumentDeletedPaths.Count > 0 ||
                   _pendingOpenDocumentRenames.Count > 0;
    }

    private void ClearPendingOpenDocumentEvents()
    {
        lock (_openDocumentEventLock)
        {
            _pendingOpenDocumentChangedPaths.Clear();
            _pendingOpenDocumentDeletedPaths.Clear();
            _pendingOpenDocumentRenames.Clear();
            _openDocumentEventDispatchPending = false;
        }
    }

    private async void OpenDocumentChangeDebounceTimer_OnTick(object? sender, EventArgs e)
    {
        if (_openDocumentChangeDebounceTimer is null)
            return;

        _openDocumentChangeDebounceTimer.Stop();
        if (_openDocumentProcessingInProgress)
        {
            _openDocumentChangeDebounceTimer.Interval = TimeSpan.FromMilliseconds(100);
            _openDocumentChangeDebounceTimer.Start();
            return;
        }

        _openDocumentChangeDebounceTimer.Interval = TimeSpan.FromMilliseconds(OpenDocumentChangeDebounceMilliseconds);
        try
        {
            await ProcessPendingOpenDocumentChangesAsync();
        }
        catch (Exception ex)
        {
            _openDocumentProcessingInProgress = false;
            KodoDiagnostics.LogDebug("Open-document change processing failed", ex);
        }
    }

    private void OpenDocumentReconcileTimer_OnTick(object? sender, EventArgs e)
    {
        if (_openDocumentMonitoringDisposed || _isSaving || _openDocumentProcessingInProgress)
            return;

        try
        {
            RecheckDirtyTabsForExternalChanges();
            var paths = new List<string>();
            foreach (var tab in OpenTabs)
            {
                if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
                    continue;
                if (!tab.IsDirty && (IsTabDiskStateChanged(tab) || tab.IsModifiedExternally))
                {
                    if (File.Exists(tab.Path) || !tab.IsModifiedExternally)
                        paths.Add(tab.Path);
                }
            }

            if (paths.Count > 0)
                QueueOpenDocumentsForReconciliation(paths);

            RefreshOpenDocumentMonitoring();
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Open-document disk reconciliation failed", ex);
        }
    }

    private async Task ProcessPendingOpenDocumentChangesAsync()
    {
        if (_openDocumentMonitoringDisposed)
            return;
        if (_isSaving)
        {
            SchedulePendingOpenDocumentProcessing();
            return;
        }

        List<(string OldPath, string NewPath)> renames;
        List<string> deletions;
        List<string> changed;
        lock (_openDocumentEventLock)
        {
            _openDocumentEventDispatchPending = false;
            if (_pendingOpenDocumentChangedPaths.Count == 0 &&
                _pendingOpenDocumentDeletedPaths.Count == 0 &&
                _pendingOpenDocumentRenames.Count == 0)
                return;

            renames = _pendingOpenDocumentRenames
                .Select(pair => (pair.Key, pair.Value))
                .ToList();
            deletions = _pendingOpenDocumentDeletedPaths.ToList();
            changed = _pendingOpenDocumentChangedPaths.ToList();
            _pendingOpenDocumentRenames.Clear();
            _pendingOpenDocumentDeletedPaths.Clear();
            _pendingOpenDocumentChangedPaths.Clear();
        }

        _openDocumentProcessingInProgress = true;
        var changedToProcess = new HashSet<string>(changed, FileSystemPaths.Comparer);
        var changedApplied = false;
        try
        {
            foreach (var (oldPath, newPath) in renames)
                HandleExternalOpenDocumentRename(oldPath, newPath, changedToProcess);

            foreach (var deletedPath in deletions)
            {
                if (File.Exists(deletedPath) || Directory.Exists(deletedPath))
                {
                    changedToProcess.Add(deletedPath);
                    continue;
                }
                HandleExternalOpenDocumentDeletion(deletedPath, changedToProcess);
            }

            var changedList = changedToProcess.ToList();
            for (var index = 0; index < changedList.Count; index++)
            {
                var path = changedList[index];
                if (_isSaving)
                {
                    RequeueOpenDocumentChangedPaths(changedList.Skip(index));
                    break;
                }

                if (!OpenTabs.Any(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path) &&
                    FileSystemPaths.Equals(tab.Path, path)))
                    continue;
                if (Directory.Exists(path))
                    continue;

                if (!File.Exists(path))
                {
                    HandleExternalOpenDocumentMissingPath(path);
                    continue;
                }

                var matchingTabs = OpenTabs
                    .Where(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path) &&
                        FileSystemPaths.Equals(tab.Path, path))
                    .ToList();
                foreach (var tab in matchingTabs)
                {
                    if (!OpenTabs.Contains(tab))
                        continue;
                    if (tab.IsDirty)
                    {
                        MarkExternallyChangedTab(path);
                        continue;
                    }
                    if (IsOwnSaveReconciliationNoOp(tab))
                        continue;

                    var result = await ReloadOpenTabFromDiskAsync(tab, automatic: true);
                    if (result.Outcome is OpenTabReloadOutcome.Reloaded or OpenTabReloadOutcome.Reused)
                        changedApplied = true;
                }
            }
        }
        finally
        {
            _openDocumentProcessingInProgress = false;
        }

        if (changedApplied)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (OpenTabs.Count == 0)
                    return;
                SetFileCorrupted(ActiveEditorTab is not null && _corruptedTabs.Contains(ActiveEditorTab));
                RefreshState(fullRefresh: true);
                QueueLspPresentationRefresh(immediate: true);
            });
        }

        if (HasPendingOpenDocumentEvents())
            SchedulePendingOpenDocumentProcessing();
        RefreshOpenDocumentMonitoring();
    }

    private void RecordOpenDocumentSelfSave(EditorTab tab)
    {
        if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path) || tab.LastKnownLength < 0)
            return;

        string normalizedPath;
        try
        {
            normalizedPath = Path.GetFullPath(tab.Path);
        }
        catch
        {
            return;
        }

        var now = DateTime.UtcNow;
        lock (_openDocumentEventLock)
        {
            foreach (var expiredPath in _recentOpenDocumentSelfSaves
                .Where(pair => pair.Value.ExpiresUtc <= now)
                .Select(pair => pair.Key)
                .ToList())
                _recentOpenDocumentSelfSaves.Remove(expiredPath);
            _recentOpenDocumentSelfSaves[normalizedPath] =
                (tab.LastKnownWriteTimeUtc, tab.LastKnownLength, now.AddSeconds(OpenDocumentSelfSaveReconcileSeconds));
        }
    }

    private bool IsOwnSaveReconciliationNoOp(EditorTab tab)
    {
        if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path) || tab.IsModifiedExternally)
            return false;

        string normalizedPath;
        try
        {
            normalizedPath = Path.GetFullPath(tab.Path);
        }
        catch
        {
            return false;
        }

        lock (_openDocumentEventLock)
        {
            if (!_recentOpenDocumentSelfSaves.TryGetValue(normalizedPath, out var saved) ||
                saved.ExpiresUtc <= DateTime.UtcNow ||
                saved.WriteTimeUtc != tab.LastKnownWriteTimeUtc ||
                saved.Length != tab.LastKnownLength)
                return false;
        }

        return !IsTabDiskStateChanged(tab);
    }

    private void HandleExternalOpenDocumentRename(string oldPath, string newPath, HashSet<string> changedToProcess)
    {
        var affected = OpenTabs
            .Where(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path) &&
                FileSystemPaths.IsPrefixOf(tab.Path, oldPath))
            .ToList();
        if (affected.Count == 0)
        {
            var newPathMatches = OpenTabs.Any(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path) &&
                FileSystemPaths.IsPrefixOf(tab.Path, newPath));
            if (newPathMatches)
                changedToProcess.Add(newPath);
            return;
        }

        var wasDirectory = affected.Any(tab => !FileSystemPaths.Equals(tab.Path, oldPath));
        RetargetTabPaths(oldPath, newPath, wasDirectory);
        foreach (var tab in affected)
        {
            if (!OpenTabs.Contains(tab) || tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
                continue;
            if (File.Exists(tab.Path))
            {
                if (!tab.IsDirty)
                    changedToProcess.Add(tab.Path);
            }
            else if (!Directory.Exists(tab.Path))
            {
                MarkOpenTabMissingExternally(tab);
            }
        }
    }

    private void HandleExternalOpenDocumentDeletion(string deletedPath, HashSet<string> changedToProcess)
    {
        var affected = OpenTabs
            .Where(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path) &&
                FileSystemPaths.IsPrefixOf(tab.Path, deletedPath))
            .ToList();
        foreach (var tab in affected)
        {
            if (!OpenTabs.Contains(tab))
                continue;
            if (File.Exists(tab.Path) || Directory.Exists(tab.Path))
            {
                changedToProcess.Add(tab.Path);
                continue;
            }
            MarkOpenTabMissingExternally(tab);
        }
    }

    private void HandleExternalOpenDocumentMissingPath(string path)
    {
        var affected = OpenTabs
            .Where(tab => !tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path) &&
                FileSystemPaths.IsPrefixOf(tab.Path, path))
            .ToList();
        foreach (var tab in affected)
        {
            if (!OpenTabs.Contains(tab))
                continue;
            if (File.Exists(tab.Path) || Directory.Exists(tab.Path))
                continue;
            MarkOpenTabMissingExternally(tab);
        }
    }

    private void HandleOpenTabMissingFromReload(EditorTab tab, string path)
    {
        if (!OpenTabs.Contains(tab) || tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
            return;
        if (!FileSystemPaths.Equals(tab.Path, path))
            return;
        MarkOpenTabMissingExternally(tab);
    }

    private void MarkOpenTabMissingExternally(EditorTab tab)
    {
        if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
            return;

        tab.IsModifiedExternally = true;
        if (tab.IsDirty && ReferenceEquals(tab, ActiveEditorTab))
        {
            _autoSaveStatusTimer.Stop();
            _autoSaveStatusMessage = $"{Path.GetFileName(tab.Path)} changed on disk.";
            OnPropertyChanged(nameof(FileSummaryText));
        }
    }

    private async Task<OpenTabReloadResult> ReloadOpenTabFromDiskAsync(EditorTab tab, bool automatic)
    {
        if (!_openTabsReloading.Add(tab))
            return new OpenTabReloadResult(OpenTabReloadOutcome.SkippedChanged);

        try
        {
            var capture = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!OpenTabs.Contains(tab))
                    return new OpenTabReloadCapture(OpenTabReloadOutcome.SkippedChanged, false, string.Empty, false,
                        EditorTab.DefaultEncoding, tab.LineEnding, null, null, string.Empty, null);
                if (tab.IsDirty)
                    return new OpenTabReloadCapture(OpenTabReloadOutcome.SkippedDirty, false, string.Empty, false,
                        EditorTab.DefaultEncoding, tab.LineEnding, tab.Document, tab.Document?.Version, tab.Content ?? string.Empty, null);
                if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
                    return new OpenTabReloadCapture(OpenTabReloadOutcome.SkippedNoFile, false, string.Empty, false,
                        EditorTab.DefaultEncoding, tab.LineEnding, tab.Document, tab.Document?.Version, tab.Content ?? string.Empty, null);

                var document = tab.Document;
                var snapshot = automatic && document is not null
                    ? EditorTextSnapshotStore.GetSnapshot(document)
                    : null;
                return new OpenTabReloadCapture(OpenTabReloadOutcome.Ready, true, tab.Path,
                    IsImagePreviewFile(tab.Path), tab.Encoding ?? EditorTab.DefaultEncoding, tab.LineEnding,
                    document, document?.Version, tab.Content ?? string.Empty, snapshot);
            });

            if (!capture.CanRefresh)
                return new OpenTabReloadResult(capture.Outcome);

            var path = capture.Path;
            OpenTabDiskRead disk;
            try
            {
                disk = await Task.Run(async () =>
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                        throw new FileNotFoundException("The file no longer exists.", path);
                    if (capture.IsImage)
                        return new OpenTabDiskRead(string.Empty, capture.Encoding, capture.LineEnding, true, false,
                            info.LastWriteTimeUtc, info.Length);

                    var beforeWrite = info.LastWriteTimeUtc;
                    var beforeLength = info.Length;
                    var detectedEncoding = SearchEngine.DetectFileEncoding(path);
                    var isBinary = IsBinaryContent(path);
                    var content = string.Empty;
                    if (!isBinary)
                    {
                        content = info.Length > MaxFileSizeForFullLoad
                            ? await ReadLargeFileAsync(path, detectedEncoding).ConfigureAwait(false)
                            : await File.ReadAllTextAsync(path, detectedEncoding).ConfigureAwait(false);
                    }

                    var afterInfo = new FileInfo(path);
                    if (!afterInfo.Exists)
                        throw new FileNotFoundException("The file no longer exists.", path);
                    if (afterInfo.LastWriteTimeUtc != beforeWrite || afterInfo.Length != beforeLength)
                        return new OpenTabDiskRead(string.Empty, detectedEncoding, capture.LineEnding, false, isBinary,
                            beforeWrite, beforeLength, ChangedDuringRead: true);

                    var lineEnding = content.Length > 0 ? DetectLineEnding(content) : capture.LineEnding;
                    return new OpenTabDiskRead(content, detectedEncoding, lineEnding, false, isBinary,
                        afterInfo.LastWriteTimeUtc, afterInfo.Length);
                });
            }
            catch (FileNotFoundException)
            {
                if (automatic)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => HandleOpenTabMissingFromReload(tab, path));
                    return new OpenTabReloadResult(OpenTabReloadOutcome.SkippedNoFile);
                }
                return new OpenTabReloadResult(OpenTabReloadOutcome.Failed, "The file no longer exists.");
            }
            catch (Exception ex)
            {
                if (automatic)
                {
                    KodoDiagnostics.LogDebug($"Automatic reload skipped for '{tab.Path}'", ex);
                    return new OpenTabReloadResult(OpenTabReloadOutcome.Failed);
                }
                return new OpenTabReloadResult(OpenTabReloadOutcome.Failed, ex.Message);
            }

            if (disk.ChangedDuringRead)
            {
                if (automatic)
                {
                    QueueOpenDocumentChangedPathForProcessing(path);
                    return new OpenTabReloadResult(OpenTabReloadOutcome.SkippedChanged);
                }
                return new OpenTabReloadResult(OpenTabReloadOutcome.Failed, "The file changed while it was being read.");
            }

            var reuseDocument = false;
            if (automatic && !disk.IsImage && !disk.IsCorrupted)
            {
                var currentText = capture.Snapshot is not null
                    ? await capture.Snapshot.GetTextAsync()
                    : capture.Content;
                reuseDocument = string.Equals(currentText, disk.Content, StringComparison.Ordinal);
            }

            var applyOutcome = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isSaving || !OpenTabs.Contains(tab) || tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path) ||
                    !FileSystemPaths.Equals(tab.Path, path) || tab.IsDirty ||
                    !ReferenceEquals(tab.Document, capture.Document) ||
                    (capture.Document is not null && !ReferenceEquals(capture.Document.Version, capture.Version)) ||
                    !string.Equals(tab.Content ?? string.Empty, capture.Content, StringComparison.Ordinal))
                    return OpenTabReloadOutcome.SkippedChanged;

                if (automatic && reuseDocument)
                {
                    tab.Encoding = disk.Encoding;
                    tab.LineEnding = disk.LineEnding;
                    tab.DetectedIndentation = null;
                    tab.IndentationDetectionVersion = null;
                    tab.IsModifiedExternally = false;
                    tab.IsDirty = false;
                    if (disk.IsCorrupted)
                        _corruptedTabs.Add(tab);
                    else
                        _corruptedTabs.Remove(tab);
                    tab.LastKnownWriteTimeUtc = disk.LastWriteTimeUtc;
                    tab.LastKnownLength = disk.Length;
                    if (ReferenceEquals(tab, ActiveEditorTab))
                    {
                        _currentFileEncoding = tab.Encoding;
                        _currentLineEnding = tab.LineEnding;
                        SetFileCorrupted(disk.IsCorrupted);
                    }
                    return OpenTabReloadOutcome.Reused;
                }

                ApplyReloadedTabDocument(tab, disk);
                return OpenTabReloadOutcome.Reloaded;
            });

            if (applyOutcome == OpenTabReloadOutcome.SkippedChanged)
                return new OpenTabReloadResult(OpenTabReloadOutcome.SkippedChanged);

            if (applyOutcome == OpenTabReloadOutcome.Reloaded && !disk.IsImage && !disk.IsCorrupted)
            {
                try
                {
                    var canClose = automatic
                        ? await Dispatcher.UIThread.InvokeAsync(() => OpenTabs.Contains(tab) && !tab.IsUntitled &&
                            !string.IsNullOrWhiteSpace(tab.Path) && FileSystemPaths.Equals(tab.Path, path))
                        : true;
                    if (canClose)
                    {
                        await LspNotifyDidCloseAsync(path);
                        var openCapture = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (!OpenTabs.Contains(tab) || tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path) ||
                                !FileSystemPaths.Equals(tab.Path, path))
                                return (CanOpen: false, Snapshot: (EditorTextSnapshot?)null, Text: (string?)null);
                            if (tab.Document is { } document)
                                return (CanOpen: true, Snapshot: (EditorTextSnapshot?)EditorTextSnapshotStore.GetSnapshot(document), Text: (string?)null);
                            return (CanOpen: true, Snapshot: (EditorTextSnapshot?)null, Text: (string?)tab.Content);
                        });
                        if (openCapture.CanOpen)
                        {
                            var contentToOpen = openCapture.Snapshot is not null
                                ? await openCapture.Snapshot.GetTextAsync()
                                : openCapture.Text ?? disk.Content;
                            await LspNotifyDidOpenAsync(path, contentToOpen);
                            await FlushLspDocumentAsync(path, string.Empty);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!automatic)
                        throw;
                    KodoDiagnostics.LogDebug($"LSP synchronization failed after reloading '{path}'", ex);
                }
            }

            return new OpenTabReloadResult(applyOutcome);
        }
        catch (Exception ex)
        {
            if (automatic)
            {
                KodoDiagnostics.LogDebug($"Automatic reload failed for '{tab.Path}'", ex);
                return new OpenTabReloadResult(OpenTabReloadOutcome.Failed);
            }
            return new OpenTabReloadResult(OpenTabReloadOutcome.Failed, ex.Message);
        }
        finally
        {
            _openTabsReloading.Remove(tab);
        }
    }

    private void ApplyReloadedTabDocument(EditorTab tab, OpenTabDiskRead disk)
    {
        var nextDocument = disk.IsImage || disk.IsCorrupted ? null : new TextDocument(disk.Content);
        tab.Document = nextDocument;
        tab.Content = string.Empty;
        tab.Encoding = disk.Encoding;
        tab.LineEnding = disk.LineEnding;
        tab.DetectedIndentation = null;
        tab.IndentationDetectionVersion = null;
        tab.IsModifiedExternally = false;
        tab.IsDirty = false;
        if (disk.IsCorrupted)
            _corruptedTabs.Add(tab);
        else
            _corruptedTabs.Remove(tab);

        foreach (var pane in new[] { _editorPane, _secondaryEditorPane })
        {
            if (!ReferenceEquals(pane.ActiveTab, tab))
                continue;

            var editor = GetEditorForPane(pane);
            SavePaneViewState(pane, editor);
            AssignPaneDocumentWithoutDirtyTracking(editor, nextDocument ?? new TextDocument(string.Empty));
            if (nextDocument is not null)
            {
                var viewState = tab.GetViewState(pane.Id);
                editor.TextArea.Caret.Offset = Math.Clamp(viewState.CaretOffset, 0, nextDocument.TextLength);
                editor.ScrollToLine(Math.Clamp(viewState.TopLineNumber, 1, nextDocument.LineCount));
                RestorePaneScrollOffset(pane, tab, editor);
            }

            if (disk.IsImage)
            {
                pane.ImagePreview?.Dispose();
                pane.ImagePreview = null;
                pane.ImagePreviewPath = null;
                RefreshPanePreviewState(pane);
            }

            if (ReferenceEquals(pane, _activeEditorPane) && ReferenceEquals(tab, ActiveEditorTab))
            {
                SetEditorSessionDocument(nextDocument ?? editor.Document, tab.IsUntitled ? null : tab.Path);
                _currentLineEnding = disk.LineEnding;
                _currentFileEncoding = disk.Encoding;
                SetFileCorrupted(disk.IsCorrupted);
            }
        }

        tab.LastKnownWriteTimeUtc = disk.LastWriteTimeUtc;
        tab.LastKnownLength = disk.Length;
        RefreshSyntaxHighlightingForTabInPanes(tab);
        if (ReferenceEquals(tab, ActiveEditorTab))
        {
            if (disk.IsImage)
                UpdateCurrentDocumentPresentation();
            QueueInsightRefresh();
            QueueLspViewportRefresh();
            ScheduleEditorMinimapRefresh();
        }
    }
}
