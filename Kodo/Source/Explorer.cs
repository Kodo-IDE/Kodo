// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using GitSourceControl;
using Kodo.Editor;
using Kodo.Insight;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shared = Kodo.HotfixShared.HotfixShared;

namespace Kodo;

public partial class MainWindow
{
    private const int MaximumQueuedProjectFolderChanges = 4096;
    private const int MaximumFileTreeDepth = 64;
    private const double MaxAutoFitSidebarWidth = 360;
    private readonly object _projectFolderChangeLock = new();
    private readonly HashSet<string> _pendingProjectFolderChangedPaths = new(FileSystemPaths.Comparer);
    private bool _projectFolderChangeDispatchPending;
    private bool _projectFolderChangesNeedFullRecheck;
    private int _fileTreeLoadGeneration;
    private Dictionary<string, string>? _fileTreeExtensionIcons;
    private Dictionary<string, GitFileDecoration> _gitFileDecorations = new(FileSystemPaths.Comparer);
    private string? _gitDecorationRoot;

    private void InvalidateFileTreeExtensionIcons() => _fileTreeExtensionIcons = null;

    private IReadOnlyDictionary<string, string> GetFileTreeExtensionIcons()
    {
        if (_fileTreeExtensionIcons is { } cached)
            return cached;
        LoadedExtension[] snapshot;
        lock (LoadedExtensionsLock) snapshot = LoadedExtensions.ToArray();
        _fileTreeExtensionIcons = SmartFileIcons.BuildExtensionIcons(snapshot);
        return _fileTreeExtensionIcons;
    }

    private static double NormalizeExplorerPanelWidth(double value) =>
        double.IsFinite(value)
            ? Math.Clamp(value, MinExplorerPanelWidth, MaxExplorerPanelWidth)
            : AppSettings.DefaultExplorerPanelWidth;

    private void ExplorerPanelSplitter_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not InputElement element) return;
        if (!e.GetCurrentPoint(element).Properties.IsLeftButtonPressed) return;

        _isResizingExplorerPanel = true;
        _explorerPanelDragStartPointerX = e.GetPosition(this).X;
        _explorerPanelDragStartWidth = ExplorerPanelWidth;
        e.Pointer.Capture(element);
        e.Handled = true;
    }

    private void ExplorerPanelSplitter_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingExplorerPanel) return;

        var deltaX = e.GetPosition(this).X - _explorerPanelDragStartPointerX;
        ExplorerPanelWidth = _explorerPanelDragStartWidth + deltaX;
        e.Handled = true;
    }

    private void ExplorerPanelSplitter_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingExplorerPanel) return;

        _isResizingExplorerPanel = false;
        e.Pointer.Capture(null);
        SaveSettings(immediate: true);
        e.Handled = true;
    }

    private void ExplorerPanelSplitter_OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isResizingExplorerPanel) return;

        _isResizingExplorerPanel = false;
        SaveSettings(immediate: true);
    }

    private void ExplorerPanelSplitter_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        ExplorerPanelWidth = ComputeAutoFitSidebarPanelWidth();
        SaveSettings(immediate: true);
        e.Handled = true;
    }

    private async void ToolbarRefreshOpenEditorsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.refresh-open-editors");
        await RefreshOpenEditorsAsync();
    }

    private async Task RefreshOpenEditorsAsync()
    {
        if (OpenTabs.Count == 0) return;

        SaveCurrentEditorStateIntoTab();
        var skipped = new List<string>();
        var failures = new List<string>();

        foreach (var tab in OpenTabs.ToList())
        {
            var result = await ReloadOpenTabFromDiskAsync(tab, automatic: false);
            switch (result.Outcome)
            {
                case OpenTabReloadOutcome.SkippedDirty:
                    skipped.Add($"{tab.DisplayName} (unsaved changes)");
                    break;
                case OpenTabReloadOutcome.SkippedNoFile:
                    skipped.Add($"{tab.DisplayName} (no file on disk)");
                    break;
                case OpenTabReloadOutcome.SkippedChanged:
                    skipped.Add($"{tab.DisplayName} (changed while refreshing)");
                    break;
                case OpenTabReloadOutcome.Failed:
                    failures.Add($"{tab.DisplayName}: {result.FailureMessage ?? "The file could not be refreshed."}");
                    break;
            }
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            SetFileCorrupted(ActiveEditorTab is not null && _corruptedTabs.Contains(ActiveEditorTab));
            RefreshState(fullRefresh: true);
            QueueLspPresentationRefresh(immediate: true);
        });

        if (skipped.Count > 0 || failures.Count > 0)
            await ShowRefreshOpenEditorsSummaryDialogAsync(skipped, failures);
    }

    private static readonly Typeface SidebarUiTypeface = new("Inter,Segoe UI,sans-serif");
    private static readonly Typeface SidebarUiSemiBoldTypeface = new("Inter,Segoe UI,sans-serif", weight: FontWeight.SemiBold);
    private static readonly Typeface SidebarMonoTypeface = new("JetBrains Mono,DejaVu Sans Mono,Ubuntu Mono,Noto Sans Mono,Cascadia Code,Consolas,Menlo,Noto Color Emoji,Segoe UI Emoji,Apple Color Emoji,Monospace");

    internal static double MeasureSidebarTextWidth(string? text, double fontSize, bool semiBold = false)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            semiBold ? SidebarUiSemiBoldTypeface : SidebarUiTypeface,
            fontSize,
            Brushes.Black).Width;
    }

    internal static double MeasureSidebarMonoTextWidth(string? text, double fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            SidebarMonoTypeface,
            fontSize,
            Brushes.Black).Width;
    }

    private double ComputeAutoFitSidebarPanelWidth()
    {
        var preferred = 0d;
        if (IsFileExplorerVisible)
            preferred = Math.Max(preferred, ComputeAutoFitExplorerPanelWidth());
        if (IsBookmarksPanelOpen)
            preferred = Math.Max(preferred, ComputeAutoFitBookmarksPanelWidth());
        if (IsGitSourceControlPanelOpen && _gitSourceControlIntegration is { } gitIntegration)
            preferred = Math.Max(preferred, gitIntegration.ComputeAutoFitSidebarWidth());
        if (preferred <= 0)
            return AppSettings.DefaultExplorerPanelWidth;
        var minimum = ExplorerPanelMinWidth;
        var maximum = Math.Max(MaxAutoFitSidebarWidth, minimum);
        return NormalizeExplorerPanelWidth(Math.Min(Math.Max(preferred, minimum), maximum));
    }

    private double ComputeAutoFitExplorerPanelWidth()
    {
        if (FileTreeItems.Count == 0) return AppSettings.DefaultExplorerPanelWidth;

        var widest = 0.0;
        foreach (var item in FileTreeItems)
        {
            var total = item.IndentWidth + MeasureSidebarMonoTextWidth(item.Name, 12);
            if (total > widest) widest = total;
        }

        const double filenameFitSafetyMargin = 32;
        return NormalizeExplorerPanelWidth(widest + FileTreeRowFixedOverhead + filenameFitSafetyMargin);
    }

    private void FileTreeItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressExplorerWidthRefresh)
            OnPropertyChanged(nameof(ExplorerPanelWidth));
    }

    private void SaveCurrentEditorStateIntoTab()
    {
        if (ActiveEditorTab is null || EditorTextBox?.Document is null)
            return;

        if (HasImagePreview)
        {
            var activeImageTab = ActiveEditorTab;
            activeImageTab.IsDirty = false;
            if (!activeImageTab.IsUntitled && !string.IsNullOrWhiteSpace(_currentFilePath))
                activeImageTab.Path = _currentFilePath;
            return;
        }

        var tab = ActiveEditorTab;
        var document = EditorTextBox.Document;

        if (OpenTabs.FirstOrDefault(candidate => ReferenceEquals(candidate.Document, document)) is { } ownerTab &&
            !ReferenceEquals(ownerTab, tab))
        {
            if (ReferenceEquals(ownerTab, _editorPane.ActiveTab) || ReferenceEquals(ownerTab, _secondaryEditorPane.ActiveTab))
                ownerTab.IsDirty = ownerTab.IsDirty || _isDirty;
            SavePaneViewState(_activeEditorPane, EditorTextBox);
            return;
        }
        if (!ReferenceEquals(tab.Document, document))
        {
            SavePaneViewState(_activeEditorPane, EditorTextBox);
            return;
        }
        var viewState = tab.GetViewState(_activeEditorPane.Id);
        tab.Document = document;
        tab.Content = string.Empty;
        ActiveEditorTab.IsDirty = _isDirty;
        ActiveEditorTab.LineEnding = _currentLineEnding;
        var scrollOffset = EditorTextBox.TextArea.TextView.ScrollOffset;
        viewState.TopLineNumber = EditorTextBox.TextArea.TextView.GetDocumentLineByVisualTop(
            scrollOffset.Y)?.LineNumber ?? 1;
        viewState.ScrollOffsetX = scrollOffset.X;
        viewState.ScrollOffsetY = scrollOffset.Y;
        viewState.CaretOffset = EditorTextBox.TextArea.Caret.Offset;
        viewState.HasTextViewState = true;
        if (!ActiveEditorTab.IsUntitled && !string.IsNullOrWhiteSpace(_currentFilePath))
            ActiveEditorTab.Path = _currentFilePath;
    }

    private EditorTab CreateUntitledTab()
    {
        var displayName = $"untitled-{_nextUntitledTabNumber++}.txt";
        var defaultEnding = Environment.NewLine == "\r\n" ? Kodo.Models.LineEnding.CRLF : Kodo.Models.LineEnding.LF;
        return new EditorTab(displayName, displayName, string.Empty, isUntitled: true, lineEnding: defaultEnding)
        {
            Encoding = EditorTab.DefaultEncoding
        };
    }

    internal void ActivateTab(EditorTab tab, bool focusEditor = true, bool preserveCurrentState = true, bool scheduleContentLoad = true, bool preserveOtherPaneMembership = false)
    {
        CancelInactiveTabDiagnosticScan(tab);
        if (IsSplitScreenVisible && !CanDisplayInEditorPane(tab))
            CloseSplitEditor();
        if (preserveCurrentState)
            SaveCurrentEditorStateIntoTab();
        MoveTabToActivePane(tab, preserveOtherPaneMembership);
        AddTabToPane(_activeEditorPane, tab);
        var activateWatch = System.Diagnostics.Stopwatch.StartNew();

        if (_inlineTabRenameFocusPending is { } renaming && !ReferenceEquals(renaming, tab))
        {
            renaming.IsRenaming = false;
            renaming.RenameText = renaming.DisplayName;
            _inlineTabRenameFocusPending = null;
        }

        if (ReferenceEquals(ActiveEditorTab, tab))
        {
            EnsurePaneEditorShowsActiveTab(_activeEditorPane, EditorTextBox);
            if (scheduleContentLoad && !IsImagePreviewFile(tab.Path) &&
                (tab.Document is null || !ReferenceEquals(EditorTextBox.Document, tab.Document) ||
                 tab.Document.TextLength == 0))
            {
                _ = SetEditorTabContentSafelyAsync(tab, _activeTabVersion, _activeEditorPane);
            }
            NavigateTo(AppPage.Editor);
            RefreshState(fullRefresh: true);
            Dispatcher.UIThread.Post(() =>
            {
                var sv2 = this.FindControl<ScrollViewer>("EditorTabScrollViewer");
                if (sv2 is null) return;
                var active2 = sv2.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("active") && b.Classes.Contains("tabwrap"));
                active2?.BringIntoView();
            }, DispatcherPriority.Background);
            if (focusEditor)
                FocusEditor();
            return;
        }

        CloseCompletionWindow();
        ClosePendingSmartSyntaxUndoGroups();
        ActiveEditorTab = tab;
        EnsurePaneEditorShowsActiveTab(_activeEditorPane, EditorTextBox);
        ImageZoomLevel = tab.GetViewState(_activeEditorPane.Id).ImageZoomLevel;
        _activeTabVersion++;
        _currentFilePath = tab.IsUntitled ? null : tab.Path;
        EditorSession.SetFilePath(_currentFilePath);
        ResetLspFoldingState();
        _hasUntitledDocument = tab.IsUntitled;
        _isDirty = tab.IsDirty;
        OnPropertyChanged(nameof(IsDocumentDirty));
        _currentLineEnding = tab.LineEnding;
        _currentFileEncoding = tab.Encoding;
        _autoSaveTimer.Stop();
        ClearAutoSaveStatus();
        SetFileCorrupted(_corruptedTabs.Contains(tab));
        var activationVersion = _activeTabVersion;
        var activationPane = _activeEditorPane;
        var activationQueuedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (scheduleContentLoad)
        {
            Dispatcher.UIThread.Post(() =>
            {
                KodoDiagnostics.ReportSlowStage(
                    "tab content activation dispatch",
                    (long)System.Diagnostics.Stopwatch.GetElapsedTime(activationQueuedAt).TotalMilliseconds,
                    50,
                    $"path={tab.Path}");
                _ = SetEditorTabContentSafelyAsync(tab, activationVersion, activationPane);
            }, DispatcherPriority.Normal);
        }
        var savedViewState = tab.GetViewState(_activeEditorPane.Id);
        var targetTabForScroll = tab;
        var targetPaneForScroll = _activeEditorPane;
        var targetEditorForScroll = EditorTextBox;
        var savedOffsetVersion = _activeTabVersion;
        if (savedViewState.ScrollOffsetX > 0.0 || savedViewState.ScrollOffsetY > 0.0)
            RestorePaneScrollOffset(targetPaneForScroll, targetTabForScroll, targetEditorForScroll, savedOffsetVersion);
        UpdateCurrentDocumentPresentation();

        NavigateTo(AppPage.Editor);
        RefreshState(fullRefresh: true);

        Dispatcher.UIThread.Post(() =>
        {
            var sv = this.FindControl<ScrollViewer>("EditorTabScrollViewer");
            if (sv is null) return;
            var active = sv.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("active") && b.Classes.Contains("tabwrap"));
            active?.BringIntoView();
        }, DispatcherPriority.Background);

        if (focusEditor)
            FocusEditor();
        activateWatch.Stop();
        KodoDiagnostics.ReportSlowStage("tab activation", activateWatch.ElapsedMilliseconds, 1000, $"path={tab.Path} len={tab.Document?.TextLength ?? tab.Content.Length}");
        RestartAutoSaveTimerIfNeeded();
    }

    private async Task SetEditorTabContentSafelyAsync(EditorTab tab, int activationVersion, EditorPaneState activationPane)
    {
        var activationStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await SetEditorTabContentAsync(tab, activationVersion, activationPane);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Tab content activation failed for '{tab.Path}'", ex);
            Dispatcher.UIThread.Post(() =>
            {
                if (_activeTabVersion == activationVersion && ReferenceEquals(_activeEditorPane, activationPane) &&
                    ReferenceEquals(activationPane.ActiveTab, tab))
                    ExtensionsStatusText = $"Unable to finish opening {Path.GetFileName(tab.Path)}: {ex.Message}";
            });
        }
        finally
        {
            RecoverBlankActiveTabContent(tab, activationVersion, activationPane);
            KodoDiagnostics.ReportSlowStage(
                "tab content activation total",
                (long)System.Diagnostics.Stopwatch.GetElapsedTime(activationStartedAt).TotalMilliseconds,
                100,
                $"path={tab.Path} len={tab.Document?.TextLength ?? tab.Content.Length}");
        }
    }

    private void RecoverBlankActiveTabContent(EditorTab tab, int activationVersion, EditorPaneState activationPane)
    {
        if (tab.IsUntitled || tab.IsDirty || _corruptedTabs.Contains(tab) || IsImagePreviewFile(tab.Path)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsTabActivationCurrent(tab, activationVersion, activationPane)) return;
            if (GetEditorForPane(activationPane).Document is not { TextLength: 0 }) return;
            if (TryGetFileLength(tab.Path) <= 0) return;
            KodoDiagnostics.LogDebug($"Recovering blank active editor for '{tab.Path}'");
            _ = EnsurePaneDocumentHasContentAsync(activationPane, tab);
        }, DispatcherPriority.Background);
    }

    private async Task SetEditorTabContentAsync(EditorTab tab, int activationVersion, EditorPaneState activationPane)
    {
        if (!IsTabActivationCurrent(tab, activationVersion, activationPane)) return;
        await ClearLspFoldingsAsync();
        if (!IsTabActivationCurrent(tab, activationVersion, activationPane)) return;

        var tabDocument = IsImagePreviewFile(tab.Path) ? null : tab.Document;
        if (tabDocument is not null)
            SetEditorContent(tabDocument, preserveUndoHistory: true);
        else
            await SetEditorContentAsync(IsImagePreviewFile(tab.Path) ? string.Empty : tab.Content, activationVersion, activationPane, tab);
        if (!IsTabActivationCurrent(tab, activationVersion, activationPane)) return;
        if (!tab.IsUntitled && !IsImagePreviewFile(tab.Path))
            await EnsurePaneDocumentHasContentAsync(activationPane, tab);
        if (!IsTabActivationCurrent(tab, activationVersion, activationPane)) return;
        var activeDocument = EditorTextBox.Document;
        tab.Document = activeDocument;
        tab.Content = string.Empty;
        UpdateFindHighlights();
        var documentVersion = activeDocument.Version;
        string? contentSnapshot = null;
        if (!ReferenceEquals(tab.IndentationDetectionVersion, documentVersion))
        {
            var snapshot = EditorTextSnapshotStore.GetSnapshot(activeDocument);
            var indentationSample = await snapshot.GetTextPrefixAsync(1_048_576, EditorSession.RevisionCancellationToken);
            if (!IsTabActivationCurrent(tab, activationVersion, activationPane) ||
                !ReferenceEquals(EditorTextBox.Document, activeDocument) || !ReferenceEquals(activeDocument.Version, documentVersion)) return;
            tab.DetectedIndentation = await Task.Run(() => DetectIndentation(indentationSample));
            if (!IsTabActivationCurrent(tab, activationVersion, activationPane) ||
                !ReferenceEquals(EditorTextBox.Document, activeDocument) || !ReferenceEquals(activeDocument.Version, documentVersion)) return;
            tab.IndentationDetectionVersion = documentVersion;
        }
        if (!tab.IsUntitled && !IsImagePreviewFile(tab.Path))
            ApplyIndentationForContent(tab.DetectedIndentation);
        var viewState = tab.GetViewState(_activeEditorPane.Id);
        EditorTextBox.TextArea.Caret.Offset = Math.Clamp(viewState.CaretOffset, 0, EditorTextBox.Document.TextLength);
        EditorTextBox.ScrollToLine(Math.Clamp(viewState.TopLineNumber, 1, EditorTextBox.Document.LineCount));
        RestorePaneScrollOffset(activationPane, tab, EditorTextBox, activationVersion);
        QueueLspPresentationRefresh(immediate: true);
        if (!tab.IsUntitled && !IsImagePreviewFile(tab.Path) && !IsLspDocumentOpenOrOpening(tab.Path) &&
            activeDocument is { } lspDocument && ShouldSyncLspDocument(tab.Path, lspDocument.TextLength))
        {
            contentSnapshot ??= await EditorTextSnapshotStore.GetSnapshot(lspDocument).GetTextAsync();
            if (IsTabActivationCurrent(tab, activationVersion, activationPane) &&
                ReferenceEquals(EditorTextBox.Document, lspDocument))
                _ = LspNotifyDidOpenAsync(tab.Path, contentSnapshot);
        }
    }

    private bool IsTabActivationCurrent(EditorTab tab, int activationVersion, EditorPaneState activationPane) =>
        _activeTabVersion == activationVersion &&
        ReferenceEquals(_activeEditorPane, activationPane) &&
        ReferenceEquals(activationPane.ActiveTab, tab);

    private async Task<string> GetEditorTabContentAsync(EditorTab tab, CancellationToken cancellationToken = default)
    {
        var document = await Dispatcher.UIThread.InvokeAsync(() => tab.Document);
        if (document is null) return tab.Content ?? string.Empty;
        return await EditorTextSnapshotStore.GetSnapshot(document).GetTextAsync(cancellationToken).ConfigureAwait(false);
    }

    private void CloseTab(EditorTab tab)
    {
        CloseTabCore(tab);
        CollapseEmptyEditorPanes();
    }

    private void CloseTabCore(EditorTab tab)
    {
        CancelInactiveTabDiagnosticScan(tab);
        var closingActiveTab = ReferenceEquals(tab, ActiveEditorTab);
        var index = OpenTabs.IndexOf(tab);
        if (index < 0)
            return;

        var otherPane = ReferenceEquals(_activeEditorPane, _editorPane)
            ? _secondaryEditorPane
            : _editorPane;
        var activePane = _activeEditorPane;
        var otherPaneAlsoUsesTab = ReferenceEquals(otherPane.ActiveTab, tab);
        var activePaneTabIndex = activePane.Tabs.IndexOf(tab);
        var otherPaneTabIndex = otherPane.Tabs.IndexOf(tab);

        if (closingActiveTab)
            CloseCompletionWindow();
        if (!tab.IsUntitled) _ = LspNotifyDidCloseAsync(tab.Path);
        _ = InsightWorkerGateway.Default.ForgetAsync(_insightEngine, tab.Path);
        UnregisterDiffPreviewFile(tab.Path);
        OpenTabs.RemoveAt(index);
        RemoveTabFromPanes(tab);
        _corruptedTabs.Remove(tab);

        if (!closingActiveTab)
        {
            RefreshState(fullRefresh: true);
            return;
        }

        if (otherPaneAlsoUsesTab)
        {
            var nextIndex = Math.Min(Math.Max(0, otherPaneTabIndex), otherPane.Tabs.Count - 1);
            var replacementTab = otherPane.Tabs.Count > 0 ? otherPane.Tabs[nextIndex] : null;
            SetOtherPaneTab(otherPane, replacementTab);
        }

        if (activePane.Tabs.Count > 0)
        {
            var nextIndex = Math.Min(Math.Max(0, activePaneTabIndex), activePane.Tabs.Count - 1);
            var replacementTab = activePane.Tabs[nextIndex];
            ActivateTab(replacementTab, focusEditor: true, preserveCurrentState: false);
            return;
        }

        if (IsSplitScreenVisible && otherPane.Tabs.Count > 0)
        {
            var replacement = otherPane.ActiveTab ?? otherPane.Tabs[0];
            CloseSplitEditor();
            if (!ReferenceEquals(ActiveEditorTab, replacement))
                ActivateTab(replacement, focusEditor: false, preserveCurrentState: false);
            return;
        }

        if (IsSplitScreenVisible)
        {
            CloseSplitEditor();
            if (OpenTabs.Count > 0)
            {
                var replacement = OpenTabs[Math.Min(index, OpenTabs.Count - 1)];
                ActivateEditorPane(_editorPane, focusEditor: false);
                ActivateTab(replacement, focusEditor: false, preserveCurrentState: false);
                return;
            }
        }

        if (OpenTabs.Count > 0)
        {
            ClearActivePaneAfterLastTabClosed();
            return;
        }

        ClearActivePaneAfterLastTabClosed();
    }

    private void ClearActivePaneAfterLastTabClosed()
    {
        ActiveEditorTab = null;
        _currentFilePath = null;
        EditorSession.SetFilePath(null);
        _hasUntitledDocument = false;
        _isDirty = false;
        OnPropertyChanged(nameof(IsDocumentDirty));
        CurrentLanguageExtension = null;
        CurrentImagePreview = null;
        SetFileCorrupted(false);
        ClearEditorSyntaxState();
        ConfigureRainbowBrackets(null);
        SetEditorContent(string.Empty);
        OnPropertyChanged(nameof(LineEndingDisplayText));
        OnPropertyChanged(nameof(IsLineEndingVisible));
        OnPropertyChanged(nameof(IndentationDisplayText));
        OnPropertyChanged(nameof(IsIndentationVisible));
        OnPropertyChanged(nameof(EncodingDisplayText));

        if (_currentFolderPath is null)
            IsFileExplorerVisible = false;

        RefreshState(fullRefresh: true);
    }

    private void SetOtherPaneTab(EditorPaneState pane, EditorTab? tab)
    {
        var editor = ReferenceEquals(pane, _secondaryEditorPane)
            ? SecondaryEditorTextBox
            : PrimaryEditorTextBox;

        if (pane.ActiveTab is { } currentActive && ReferenceEquals(editor.Document, currentActive.Document))
            SavePaneViewState(pane, editor);
        if (tab is not null && !pane.Tabs.Contains(tab))
            AddTabToPane(pane, tab);
        pane.ActiveTab = tab;
        RefreshPanePreviewState(pane);
        RestorePaneImageScrollOffset(pane, tab);
        RefreshPaneTabSelection();

        if (tab is null)
        {
            AssignPaneDocumentWithoutDirtyTracking(editor, new AvaloniaEdit.Document.TextDocument(string.Empty));
            ApplyPaneSyntaxHighlighting(pane, editor, null);
            OnPropertyChanged(nameof(PrimaryPaneBreadcrumbText));
            OnPropertyChanged(nameof(SecondaryPaneBreadcrumbText));
            OnPropertyChanged(nameof(SecondaryPaneSelectedTab));
            QueueLspPresentationRefresh();
            return;
        }

        EnsurePaneTabDocument(tab);
        AssignPaneDocumentWithoutDirtyTracking(editor, tab.Document ?? new AvaloniaEdit.Document.TextDocument(string.Empty));
        if (IsSplitScreenVisible && !ReferenceEquals(pane, _activeEditorPane) && !tab.IsUntitled && !tab.IsDirty &&
            !IsImagePreviewFile(tab.Path) && (tab.Document is null || tab.Document.TextLength == 0) &&
            TryGetFileLength(tab.Path) > 0)
            _ = RestoreInactivePaneDocumentAsync(pane, editor, tab);
        ApplyPaneSyntaxHighlighting(pane, editor, tab);
        SyncPaneCaretAndScroll(pane, editor, tab);
        RestorePaneScrollOffset(pane, tab, editor);
        if (!tab.IsUntitled && !tab.IsDirty && !_corruptedTabs.Contains(tab) && !IsImagePreviewFile(tab.Path) &&
            IsEffectivelyEmptyRestoredDocument(editor.Document))
            _ = EnsurePaneDocumentHasContentAsync(pane, tab);
        OnPropertyChanged(nameof(PrimaryPaneBreadcrumbText));
        OnPropertyChanged(nameof(SecondaryPaneBreadcrumbText));
        OnPropertyChanged(nameof(SecondaryPaneSelectedTab));
        QueueLspPresentationRefresh();
        if (!tab.IsUntitled && !string.IsNullOrWhiteSpace(tab.Path) && !ReferenceEquals(tab, ActiveEditorTab))
            UpdateInactiveTabDiagnosticsForFile(tab.Path);
    }

    private static EditorTab? NearestPaneTab(EditorPaneState pane, int index)
    {
        if (pane.Tabs.Count == 0)
            return null;
        return pane.Tabs[Math.Clamp(index, 0, pane.Tabs.Count - 1)];
    }

    private async Task RestoreInactivePaneDocumentAsync(EditorPaneState pane, AvaloniaEdit.TextEditor editor, EditorTab tab)
    {
        var observedDocument = editor.Document;
        try
        {
            TextDocument document;
            var fileLength = await Task.Run(() => TryGetFileLength(tab.Path)).ConfigureAwait(false);
            if (fileLength > MaxFileSizeForFullLoad)
            {
                document = (await Task.Run(() => ReadLargeFileDocument(tab.Path, tab.Encoding)).ConfigureAwait(false)).Document;
            }
            else
            {
                var content = await File.ReadAllTextAsync(tab.Path, tab.Encoding).ConfigureAwait(false);
                document = await Task.Run(() => CreateOffThreadDocument(content)).ConfigureAwait(false);
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsSplitScreenVisible || !ReferenceEquals(pane.ActiveTab, tab) || tab.IsDirty ||
                    !ReferenceEquals(editor.Document, observedDocument) ||
                    (tab.Document is not null && tab.Document.TextLength > 0))
                    return;
                tab.Document = document;
                tab.Content = string.Empty;
                AssignPaneDocumentWithoutDirtyTracking(editor, document);
                ApplyPaneSyntaxHighlighting(pane, editor, tab);
                var mirrorPane = ReferenceEquals(pane, _editorPane) ? _secondaryEditorPane : _editorPane;
                var mirrorEditor = GetEditorForPane(mirrorPane);
                if (ReferenceEquals(mirrorPane.ActiveTab, tab) &&
                    ReferenceEquals(mirrorEditor.Document, observedDocument))
                {
                    AssignPaneDocumentWithoutDirtyTracking(mirrorEditor, document);
                    var mirrorState = tab.GetViewState(mirrorPane.Id);
                    mirrorEditor.TextArea.Caret.Offset = Math.Clamp(mirrorState.CaretOffset, 0, document.TextLength);
                    mirrorEditor.ScrollToLine(Math.Clamp(mirrorState.TopLineNumber, 1, document.LineCount));
                }
                var state = tab.GetViewState(pane.Id);
                editor.TextArea.Caret.Offset = Math.Clamp(state.CaretOffset, 0, document.TextLength);
                editor.ScrollToLine(Math.Clamp(state.TopLineNumber, 1, document.LineCount));
                QueueLspPresentationRefresh();
            });
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Unable to restore split pane content for '{tab.Path}'", ex);
        }
    }

    private static long TryGetFileLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    private async Task<bool> RequestCloseTabAsync(EditorTab tab)
    {
        if (tab.IsDirty && IsConfirmBeforeClosingUnsavedTabsEnabled)
        {
            var originalPane = _activeEditorPane;
            var originalActiveTab = ActiveEditorTab;
            var action = await ShowUnsavedTabDialogAsync(tab);
            switch (action)
            {
                case UnsavedTabAction.Cancel:
                    return false;
                case UnsavedTabAction.Save:
                    var savePane = ReferenceEquals(_editorPane.ActiveTab, tab)
                        ? _editorPane
                        : ReferenceEquals(_secondaryEditorPane.ActiveTab, tab)
                            ? _secondaryEditorPane
                            : _activeEditorPane;
                    if (!ReferenceEquals(_activeEditorPane, savePane))
                        ActivateEditorPane(savePane, focusEditor: false);
                    if (!ReferenceEquals(savePane.ActiveTab, tab))
                        ActivateTab(tab, focusEditor: false, scheduleContentLoad: false);

                    var saveActivationVersion = _activeTabVersion;
                    if (!IsImagePreviewFile(tab.Path) &&
                        (!ReferenceEquals(tab.Document, EditorTextBox.Document) || tab.Document is null))
                    {
                        await SetEditorTabContentSafelyAsync(tab, saveActivationVersion, savePane);
                        if (!ReferenceEquals(EditorTextBox.Document, tab.Document))
                        {
                            RestoreAfterClosePrompt(savePane, originalPane, originalActiveTab, tab);
                            return false;
                        }
                    }

                    await SaveAsync();
                    if (tab.IsDirty)
                    {
                        RestoreAfterClosePrompt(savePane, originalPane, originalActiveTab, tab);
                        return false;
                    }

                    RestoreAfterClosePrompt(savePane, originalPane, originalActiveTab, tab);
                    break;
            }
        }

        RecordClosedTab(tab);
        CloseTab(tab);
        return true;
    }

    private readonly List<ClosedEditorTabEntry> _closedEditorTabs = new();

    private sealed class ClosedEditorTabEntry
    {
        public string Path { get; init; } = string.Empty;
        public EditorPaneState Pane { get; init; } = null!;
    }

    private void RecordClosedTab(EditorTab tab)
    {
        if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path)) return;
        var pane = IsSplitScreenVisible && ReferenceEquals(_secondaryEditorPane.ActiveTab, tab)
            ? _secondaryEditorPane
            : _editorPane;
        _closedEditorTabs.RemoveAll(entry => FileSystemPaths.Equals(entry.Path, tab.Path));
        _closedEditorTabs.Add(new ClosedEditorTabEntry { Path = tab.Path, Pane = pane });
        if (_closedEditorTabs.Count > 12) _closedEditorTabs.RemoveAt(0);
    }

    private async void ReopenClosedTabMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_closedEditorTabs.Count == 0)
        {
            NotifyQuickAccessMessage("No recently closed files.");
            return;
        }

        var pane = GetPaneForContextMenu(sender) ?? _activeEditorPane;
        var index = _closedEditorTabs.FindLastIndex(entry => ReferenceEquals(entry.Pane, pane));
        if (index < 0) index = _closedEditorTabs.Count - 1;

        var entry = _closedEditorTabs[index];
        _closedEditorTabs.RemoveAt(index);
        if (!File.Exists(entry.Path))
        {
            NotifyQuickAccessMessage($"{Path.GetFileName(entry.Path)} no longer exists.");
            return;
        }

        await OpenFileFromPathAsync(entry.Path, entry.Pane);
    }

    private void RestoreAfterClosePrompt(EditorPaneState savePane, EditorPaneState originalPane, EditorTab? originalTab, EditorTab closingTab)
    {
        if (!ReferenceEquals(_activeEditorPane, savePane) || !ReferenceEquals(savePane.ActiveTab, closingTab))
            return;

        if (originalTab is null || !OpenTabs.Contains(originalTab))
            return;

        ActivateEditorPane(originalPane, focusEditor: false);
        if (!ReferenceEquals(originalPane.ActiveTab, originalTab))
            ActivateTab(originalTab, focusEditor: false);
    }

    private async Task OpenFileAsync(string usageSource = "", bool recordUsage = true)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            AllowMultiple = false
        });

        var file = files.Count > 0 ? files[0] : null;
        if (file is null) return;

        var path = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        await OpenFileFromPathAsync(path, usageSource: usageSource, recordUsage: recordUsage);
    }

    private const long MaxFileSizeForFullLoad = 5_000_000;

    internal async Task OpenFileFromPathAsync(string path, EditorPaneState? requestedPane = null, bool preserveExistingPaneMembership = false, bool recordUsage = true, string usageSource = "")
    {
        var destinationPane = ResolveEditorPaneForOpen(requestedPane ?? _activeEditorPane);
        EnsureCurrentDocumentHasTab();

        var existingTab = OpenTabs.FirstOrDefault(tab =>
            !tab.IsUntitled &&
            FileSystemPaths.Equals(tab.Path, path));
        if (existingTab is not null)
        {
            AddRecentFile(path);
            NavigateTo(AppPage.Editor);
            destinationPane = ResolveEditorPaneForOpen(destinationPane);
            if (!_editorPane.Tabs.Contains(existingTab) && !_secondaryEditorPane.Tabs.Contains(existingTab))
                AddTabToPane(destinationPane, existingTab);
            if (!ReferenceEquals(_activeEditorPane, destinationPane))
                ActivateEditorPane(destinationPane, focusEditor: false);
            if (!ReferenceEquals(destinationPane.ActiveTab, existingTab))
                ActivateTab(existingTab, scheduleContentLoad: false, preserveOtherPaneMembership: preserveExistingPaneMembership);
            else
                EnsurePaneEditorShowsActiveTab(destinationPane, GetEditorForPane(destinationPane));
            var activationVersion = _activeTabVersion;
            var targetEditor = GetEditorForPane(destinationPane);
            var needsContentReload = !IsImagePreviewFile(path) &&
                (existingTab.Document is null ||
                 !ReferenceEquals(targetEditor.Document, existingTab.Document) ||
                 (existingTab.Document.TextLength == 0 && TryGetFileLength(path) > 0));
            if (needsContentReload)
                await SetEditorTabContentSafelyAsync(existingTab, activationVersion, destinationPane);
            else
                RedrawPaneEditor(targetEditor);
            if (recordUsage) RecordPassiveAction("cmd.open-file", source: usageSource);
            return;
        }

        using var loading = BeginAppLoading($"Opening {Path.GetFileName(path)}");
        loading.Report(0.05);

        var content = string.Empty;
        bool isCorrupted;
        TextDocument? prebuiltDocument = null;
        var fileEncoding = System.Text.Encoding.UTF8;
        var lineEndingForTab = Environment.NewLine == "\r\n" ? Kodo.Models.LineEnding.CRLF : Kodo.Models.LineEnding.LF;
        try
        {
            if (IsImagePreviewFile(path))
            {
                isCorrupted = false;
            }
            else
            {
                var (encoding, corrupted) = await Task.Run(() =>
                {
                    if (IsBinaryContent(path))
                        return (System.Text.Encoding.UTF8, true);
                    return (SearchEngine.DetectFileEncoding(path), false);
                });

                isCorrupted = corrupted;
                fileEncoding = encoding;

                if (File.Exists(path) && new FileInfo(path).Length > MaxFileSizeForFullLoad && !isCorrupted)
                {
                    var loaded = await Task.Run(() => ReadLargeFileDocument(path, encoding));
                    prebuiltDocument = loaded.Document;
                    lineEndingForTab = loaded.LineEnding;
                }
                else
                {
                    content = isCorrupted ? string.Empty : await File.ReadAllTextAsync(path, encoding);
                }
            }
        }
        catch (Exception ex)
        {
            await ShowWarningDialogAsync("Open file", ex);
            return;
        }

        loading.Report(0.7);
        if (prebuiltDocument is null && !IsImagePreviewFile(path) && !isCorrupted && !string.IsNullOrEmpty(content))
            lineEndingForTab = await Task.Run(() => DetectLineEnding(content));
        loading.Report(0.85);

        var loadedExistingTab = OpenTabs.FirstOrDefault(tab =>
            !tab.IsUntitled && FileSystemPaths.Equals(tab.Path, path));
        if (loadedExistingTab is not null)
        {
            AddRecentFile(path);
            NavigateTo(AppPage.Editor);
            destinationPane = ResolveEditorPaneForOpen(destinationPane);
            if (!_editorPane.Tabs.Contains(loadedExistingTab) && !_secondaryEditorPane.Tabs.Contains(loadedExistingTab))
                AddTabToPane(destinationPane, loadedExistingTab);
            if (!ReferenceEquals(_activeEditorPane, destinationPane))
                ActivateEditorPane(destinationPane, focusEditor: false);
            ActivateTab(loadedExistingTab, preserveOtherPaneMembership: preserveExistingPaneMembership);
            loading.Report(1);
            if (recordUsage) RecordPassiveAction("cmd.open-file", source: usageSource);
            return;
        }

        NavigateTo(AppPage.Editor);

        var tab = new EditorTab(path, Path.GetFileName(path), content, lineEnding: lineEndingForTab)
        {
            Encoding = fileEncoding,
            Document = prebuiltDocument
        };
        if (isCorrupted)
            _corruptedTabs.Add(tab);
        CaptureTabDiskState(tab);
        OpenTabs.Add(tab);
        AddRecentFile(path);
        destinationPane = ResolveEditorPaneForOpen(destinationPane);
        if (!ReferenceEquals(_activeEditorPane, destinationPane))
            ActivateEditorPane(destinationPane, focusEditor: false);
        ActivateTab(tab);
        if (!isCorrupted && !IsImagePreviewFile(path))
        {
            if (prebuiltDocument is null)
            {
                if (ShouldSyncLspDocument(path, content.Length))
                    _ = LspNotifyDidOpenAsync(path, content);
            }
            else if (ShouldSyncLspDocument(path, prebuiltDocument.TextLength))
            {
                _ = LspNotifyActiveDocumentDidOpenAsync(path);
            }
        }
        loading.Report(1);
        if (recordUsage) RecordPassiveAction("cmd.open-file", source: usageSource);
    }

    private static (TextDocument Document, Kodo.Models.LineEnding LineEnding) ReadLargeFileDocument(string path, System.Text.Encoding encoding)
    {
        var document = new TextDocument();
        var undoSizeLimit = document.UndoStack.SizeLimit;
        document.UndoStack.SizeLimit = 0;
        document.BeginUpdate();
        var crlf = 0;
        var lf = 0;
        var cr = 0;
        var pendingCarriageReturn = false;
        var buffer = new char[256 * 1024];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false);
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    var current = buffer[i];
                    if (pendingCarriageReturn)
                    {
                        if (current == '\n')
                        {
                            crlf++;
                            pendingCarriageReturn = false;
                            continue;
                        }
                        cr++;
                        pendingCarriageReturn = false;
                    }
                    if (current == '\r') pendingCarriageReturn = true;
                    else if (current == '\n') lf++;
                }
                document.Insert(document.TextLength, new string(buffer, 0, read));
            }
            if (pendingCarriageReturn) cr++;
        }
        finally
        {
            document.EndUpdate();
        }
        var defaultLineEnding = Environment.NewLine == "\r\n" ? Kodo.Models.LineEnding.CRLF : Kodo.Models.LineEnding.LF;
        var lineEnding = crlf == 0 && lf == 0 && cr == 0
            ? defaultLineEnding
            : crlf > lf && crlf > cr ? Kodo.Models.LineEnding.CRLF
            : lf > crlf && lf > cr ? Kodo.Models.LineEnding.LF
            : cr > crlf && cr > lf ? Kodo.Models.LineEnding.CR
            : defaultLineEnding;
        document.UndoStack.SizeLimit = undoSizeLimit;
        document.SetOwnerThread(UiThread);
        return (document, lineEnding);
    }

    private static async Task<string> ReadLargeFileAsync(string path, System.Text.Encoding encoding)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        using var reader = new StreamReader(fs, encoding, detectEncodingFromByteOrderMarks: false);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private async Task OpenFolderAsync(string usageSource = "", bool recordUsage = true)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Folder",
            AllowMultiple = false
        });

        var folder = folders.Count > 0 ? folders[0] : null;
        if (folder is null) return;

        var path = folder.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;

        await OpenFolderFromPathAsync(path, usageSource: usageSource, recordUsage: recordUsage);
        NavigateTo(AppPage.Editor);
    }

    private async Task PopulateFileTreeAsync(string folderPath)
    {
        var generation = ++_fileTreeLoadGeneration;
        var items = await CreateFileTreeItemsAsync(folderPath, depth: 0);
        if (generation != _fileTreeLoadGeneration || !FileSystemPaths.Equals(_currentFolderPath, folderPath))
            return;
        ReplaceFileTreeItems(items);
    }

    private void SetupProjectFolderWatcher(string folderPath)
    {
        DisposeProjectFolderWatcher();

        try
        {
            var watcher = new FileSystemWatcher(folderPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };

            watcher.Created += ProjectFolderWatcher_OnChanged;
            watcher.Deleted += ProjectFolderWatcher_OnChanged;
            watcher.Renamed += ProjectFolderWatcher_OnChanged;
            watcher.Changed += ProjectFolderWatcher_OnChanged;
            watcher.Error += ProjectFolderWatcher_OnError;
            watcher.EnableRaisingEvents = true;

            _projectFolderWatcher = watcher;
        }
        catch
        {
        }
    }

    private void DisposeProjectFolderWatcher()
    {
        _fileTreeRefreshTimer.Stop();

        if (_projectFolderWatcher is null) return;

        _projectFolderWatcher.Created -= ProjectFolderWatcher_OnChanged;
        _projectFolderWatcher.Deleted -= ProjectFolderWatcher_OnChanged;
        _projectFolderWatcher.Renamed -= ProjectFolderWatcher_OnChanged;
        _projectFolderWatcher.Changed -= ProjectFolderWatcher_OnChanged;
        _projectFolderWatcher.Error -= ProjectFolderWatcher_OnError;
        _projectFolderWatcher.Dispose();
        _projectFolderWatcher = null;
    }

    private void ProjectFolderWatcher_OnChanged(object sender, FileSystemEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentFolderPath))
        {
            SmartFileIcons.InvalidatePath(e.FullPath, _currentFolderPath);
            if (e is RenamedEventArgs changedName)
                SmartFileIcons.InvalidatePath(changedName.OldFullPath, _currentFolderPath);
        }

        NotifyAtlasPathChanged(e.FullPath, e.ChangeType, (e as RenamedEventArgs)?.OldFullPath);
        QueueOpenDocumentWatcherEvent(e.FullPath, e.ChangeType, (e as RenamedEventArgs)?.OldFullPath);
        _gitSourceControlIntegration?.RequestDecorationRefresh();

        lock (_projectFolderChangeLock)
        {
            QueueProjectFolderChangePath(e.FullPath);
            if (e is RenamedEventArgs renamed)
                QueueProjectFolderChangePath(renamed.OldFullPath);

            if (_projectFolderChangeDispatchPending)
                return;

            _projectFolderChangeDispatchPending = true;
        }

        Dispatcher.UIThread.Post(ProcessProjectFolderChanges);
    }

    private void QueueProjectFolderChangePath(string path)
    {
        if (_projectFolderChangesNeedFullRecheck)
            return;

        _pendingProjectFolderChangedPaths.Add(path);
        if (_pendingProjectFolderChangedPaths.Count <= MaximumQueuedProjectFolderChanges)
            return;

        _pendingProjectFolderChangedPaths.Clear();
        _projectFolderChangesNeedFullRecheck = true;
    }

    private void ProcessProjectFolderChanges()
    {
        string[] changedPaths;
        bool needsFullRecheck;
        lock (_projectFolderChangeLock)
        {
            changedPaths = _pendingProjectFolderChangedPaths.ToArray();
            _pendingProjectFolderChangedPaths.Clear();
            needsFullRecheck = _projectFolderChangesNeedFullRecheck;
            _projectFolderChangesNeedFullRecheck = false;
            _projectFolderChangeDispatchPending = false;
        }

        if (needsFullRecheck)
            RecheckDirtyTabsForExternalChanges();
        else
            foreach (var path in changedPaths)
                MarkExternallyChangedTab(path);

        RestartFileTreeRefreshTimer();
    }

    private void MarkExternallyChangedTab(string path)
    {
        if (_isSaving) return;

        foreach (var tab in OpenTabs)
        {
            if (tab.IsUntitled || !tab.IsDirty || tab.IsModifiedExternally || tab.Path is null) continue;
            if (!FileSystemPaths.Equals(tab.Path, path)) continue;
            if (!IsTabDiskStateChanged(tab)) continue;
            tab.IsModifiedExternally = true;
            if (ReferenceEquals(tab, ActiveEditorTab))
            {
                _autoSaveStatusTimer.Stop();
                _autoSaveStatusMessage = $"{Path.GetFileName(tab.Path)} changed on disk.";
                OnPropertyChanged(nameof(FileSummaryText));
            }
        }
    }

    private void RecheckDirtyTabsForExternalChanges()
    {
        if (_isSaving) return;

        foreach (var tab in OpenTabs)
        {
            if (tab.IsUntitled || !tab.IsDirty || tab.IsModifiedExternally || tab.Path is null)
                continue;
            if (!IsTabDiskStateChanged(tab))
                continue;

            tab.IsModifiedExternally = true;
            if (ReferenceEquals(tab, ActiveEditorTab))
            {
                _autoSaveStatusTimer.Stop();
                _autoSaveStatusMessage = $"{Path.GetFileName(tab.Path)} changed on disk.";
                OnPropertyChanged(nameof(FileSummaryText));
            }
        }
    }

    private static void CaptureTabDiskState(EditorTab tab)
    {
        if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path))
        {
            tab.LastKnownWriteTimeUtc = DateTime.MinValue;
            tab.LastKnownLength = -1;
            return;
        }

        try
        {
            var info = new FileInfo(tab.Path);
            tab.LastKnownWriteTimeUtc = info.LastWriteTimeUtc;
            tab.LastKnownLength = info.Exists ? info.Length : -1;
        }
        catch
        {
            tab.LastKnownWriteTimeUtc = DateTime.MinValue;
            tab.LastKnownLength = -1;
        }
    }

    private static bool IsTabDiskStateChanged(EditorTab tab)
    {
        if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path)) return false;
        if (tab.LastKnownLength < 0) return false;

        try
        {
            var info = new FileInfo(tab.Path);
            if (!info.Exists) return true;
            return info.LastWriteTimeUtc != tab.LastKnownWriteTimeUtc || info.Length != tab.LastKnownLength;
        }
        catch
        {
            return false;
        }
    }

    private void RestartFileTreeRefreshTimer()
    {
        _fileTreeRefreshTimer.Stop();
        _fileTreeRefreshTimer.Start();
    }

    private async void FileTreeRefreshTimer_OnTick(object? sender, EventArgs e)
    {
        _fileTreeRefreshTimer.Stop();
        if (!IsActive) { _fileTreeRefreshTimer.Start(); return; }
        _searchFileCache = null;
        if (_newEntryInlineRenameItem?.IsRenaming == true)
        {
            RestartFileTreeRefreshTimer();
            return;
        }
        await RefreshFileTreePreservingExpansionAsync();
    }

    private async Task RefreshFileTreePreservingExpansionAsync()
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath) || !Directory.Exists(_currentFolderPath))
            return;

        var folderPath = _currentFolderPath;
        var generation = ++_fileTreeLoadGeneration;
        var expandedPaths = FileTreeItems
            .Where(i => i.IsDirectory && i.IsExpanded)
            .Select(i => i.FullPath)
            .ToHashSet(FileSystemPaths.Comparer);

        var items = await BuildFileTreeItemsAsync(folderPath, depth: 0, expandedPaths);
        if (generation != _fileTreeLoadGeneration || !FileSystemPaths.Equals(_currentFolderPath, folderPath))
            return;
        ReplaceFileTreeItems(items);
    }

    private async Task<List<FileTreeItem>> BuildFileTreeItemsAsync(
        string dirPath, int depth, HashSet<string> expandedPaths)
    {
        var result = new List<FileTreeItem>();
        foreach (var item in await CreateFileTreeItemsAsync(dirPath, depth))
        {
            result.Add(item);
            if (item.IsDirectory && expandedPaths.Contains(item.FullPath))
            {
                item.IsExpanded = true;
                result.AddRange(await BuildFileTreeItemsAsync(item.FullPath, depth + 1, expandedPaths));
            }
        }
        return result;
    }

    private void ReplaceFileTreeItems(IReadOnlyList<FileTreeItem> items)
    {
        _suppressExplorerWidthRefresh = true;
        try
        {
            MergeFileTreeItems(items);
            OnPropertyChanged(nameof(FileTreeItems));
        }
        finally
        {
            _suppressExplorerWidthRefresh = false;
            OnPropertyChanged(nameof(ExplorerPanelWidth));
        }
        UpdateFileTreeErrorCountsForOpenTabs();
        UpdateFileTreeGitDecorations();
    }

    private void MergeFileTreeItems(IReadOnlyList<FileTreeItem> items)
    {
        var existing = new Dictionary<string, FileTreeItem>(FileSystemPaths.Comparer);
        foreach (var item in FileTreeItems)
            existing[item.FullPath] = item;

        var desired = new FileTreeItem[items.Count];
        var retained = new HashSet<FileTreeItem>();
        var reused = 0;

        for (var i = 0; i < items.Count; i++)
        {
            var incoming = items[i];
            if (existing.TryGetValue(incoming.FullPath, out var current) &&
                current.IsDirectory == incoming.IsDirectory &&
                current.Depth == incoming.Depth)
            {
                current.Name = incoming.Name;
                current.IconText = incoming.IconText;
                if (current.IsExpanded != incoming.IsExpanded)
                    current.IsExpanded = incoming.IsExpanded;
                desired[i] = current;
                reused++;
            }
            else
            {
                desired[i] = incoming;
            }

            retained.Add(desired[i]);
        }

        if (reused == 0)
        {
            FileTreeItems.Clear();
            foreach (var item in desired)
                FileTreeItems.Add(item);
            return;
        }

        for (var i = FileTreeItems.Count - 1; i >= 0; i--)
        {
            if (!retained.Contains(FileTreeItems[i]))
                FileTreeItems.RemoveAt(i);
        }

        for (var i = 0; i < desired.Length; i++)
        {
            if (i < FileTreeItems.Count && ReferenceEquals(FileTreeItems[i], desired[i]))
                continue;

            var index = FileTreeItems.IndexOf(desired[i]);
            if (index >= 0)
                FileTreeItems.Move(index, i);
            else
                FileTreeItems.Insert(i, desired[i]);
        }

        while (FileTreeItems.Count > desired.Length)
            FileTreeItems.RemoveAt(FileTreeItems.Count - 1);
    }

    private void UpdateFileTreeErrorCount(string? filePath, int errors)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        foreach (var item in FileTreeItems)
        {
            if (!item.IsDirectory && FileSystemPaths.Equals(item.FullPath, filePath))
                item.UpdateErrorCount(errors);
        }
    }

    private void UpdateFileTreeErrorCountsForOpenTabs()
    {
        foreach (var tab in OpenTabs)
        {
            if (!tab.IsUntitled)
                UpdateFileTreeErrorCount(tab.Path, tab.ErrorCount);
        }
    }

    internal void ApplyGitFileDecorations(string? repositoryRoot, IReadOnlyList<GitChange> changes)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            var rootCopy = repositoryRoot;
            var changesCopy = changes.ToArray();
            Dispatcher.UIThread.Post(() => ApplyGitFileDecorations(rootCopy, changesCopy));
            return;
        }

        var map = new Dictionary<string, GitFileDecoration>(FileSystemPaths.Comparer);
        string? normalizedRoot = null;
        if (!string.IsNullOrWhiteSpace(repositoryRoot))
        {
            normalizedRoot = NormalizeGitDecorationPath(repositoryRoot) ?? repositoryRoot;
            foreach (var change in changes)
            {
                if (string.IsNullOrWhiteSpace(change.Path)) continue;
                var relative = change.Path.Replace('/', Path.DirectorySeparatorChar);
                var fullPath = NormalizeGitDecorationPath(Path.Combine(normalizedRoot, relative));
                if (fullPath is null) continue;
                map[fullPath] = GitFileDecorations.ForChange(change);
            }
        }

        _gitDecorationRoot = normalizedRoot;
        _gitFileDecorations = map;
        UpdateFileTreeGitDecorations();
        RefreshGitDecorationsForTabs();
    }

    internal void RefreshGitDecorationsForTabs()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshGitDecorationsForTabs);
            return;
        }

        foreach (var tab in OpenTabs)
        {
            var decoration = tab.IsUntitled ? null : FindGitDecoration(tab.Path);
            if (decoration is not null)
                tab.UpdateGitStatus(decoration.Badge.ToString(), decoration.Description, decoration.Brush);
            else
                tab.UpdateGitStatus(null, null, null);
        }
    }

    private GitFileDecoration? FindGitDecoration(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (_gitFileDecorations.TryGetValue(path, out var decoration)) return decoration;
        var normalized = NormalizeGitDecorationPath(path);
        return normalized is not null && _gitFileDecorations.TryGetValue(normalized, out decoration) ? decoration : null;
    }

    private static string? NormalizeGitDecorationPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch { return null; }
    }

    private void UpdateFileTreeGitDecorations()
    {
        var directorySummary = new Dictionary<string, (GitFileDecoration Decoration, int Count)>(FileSystemPaths.Comparer);
        var root = _gitDecorationRoot;
        if (_gitFileDecorations.Count > 0 && root is not null)
        {
            foreach (var pair in _gitFileDecorations)
            {
                var directory = Path.GetDirectoryName(pair.Key);
                for (var depth = 0; !string.IsNullOrEmpty(directory) && depth < 128; depth++)
                {
                    if (!FileSystemPaths.IsPrefixOf(directory, root)) break;
                    if (directorySummary.TryGetValue(directory, out var existing))
                    {
                        var best = pair.Value.Priority > existing.Decoration.Priority ? pair.Value : existing.Decoration;
                        directorySummary[directory] = (best, existing.Count + 1);
                    }
                    else
                    {
                        directorySummary[directory] = (pair.Value, 1);
                    }
                    var parent = Path.GetDirectoryName(directory);
                    if (string.Equals(parent, directory, StringComparison.Ordinal)) break;
                    directory = parent;
                }
            }
        }

        foreach (var item in FileTreeItems)
        {
            if (item.IsDirectory)
            {
                if (directorySummary.TryGetValue(item.FullPath, out var summary))
                {
                    var tooltip = summary.Count == 1 ? "1 change" : $"{summary.Count} changes";
                    item.UpdateGitStatus(null, tooltip, summary.Decoration.Brush, directoryChanges: true);
                }
                else
                {
                    item.UpdateGitStatus(null, null, null);
                }
                continue;
            }

            var decoration = FindGitDecoration(item.FullPath);
            if (decoration is not null)
                item.UpdateGitStatus(decoration.Badge.ToString(), decoration.Description, decoration.Brush);
            else
                item.UpdateGitStatus(null, null, null);
        }
    }

    private Task<List<FileTreeItem>> CreateFileTreeItemsAsync(string dirPath, int depth)
    {
        var workspaceRoot = _currentFolderPath ?? dirPath;
        var extensionIcons = GetFileTreeExtensionIcons();
        return Task.Run(() =>
        {
            var items = new List<FileTreeItem>();
            foreach (var entry in GetSortedEntries(dirPath))
            {
                try
                {
                    var name = Path.GetFileName(entry);
                    var isDirectory = (File.GetAttributes(entry) & FileAttributes.Directory) != 0;
                    items.Add(new FileTreeItem
                    {
                        Name = name,
                        FullPath = entry,
                        IsDirectory = isDirectory,
                        Depth = depth,
                        IconText = SmartFileIcons.ResolveIcon(name, entry, isDirectory, workspaceRoot, extensionIcons),
                    });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return items;
        });
    }

    private async Task ToggleDirectoryExpansionAsync(FileTreeItem dirItem)
    {
        var index = FileTreeItems.IndexOf(dirItem);
        if (index < 0) return;

        if (!dirItem.IsExpanded && dirItem.Depth >= MaximumFileTreeDepth)
        {
            ExtensionsStatusText = $"Folders deeper than {MaximumFileTreeDepth} levels cannot be expanded.";
            return;
        }

        if (dirItem.IsExpanded)
        {
            dirItem.ExpansionRequestVersion++;
            MutateFileTreeItems(() =>
            {
                dirItem.IsExpanded = false;
                var endIndex = index + 1;
                while (endIndex < FileTreeItems.Count && FileTreeItems[endIndex].Depth > dirItem.Depth)
                    endIndex++;
                for (var i = endIndex - 1; i > index; i--)
                    FileTreeItems.RemoveAt(i);
            });
            return;
        }

        var generation = _fileTreeLoadGeneration;
        var expansionRequestVersion = ++dirItem.ExpansionRequestVersion;
        dirItem.IsExpanded = true;
        var items = await CreateFileTreeItemsAsync(dirItem.FullPath, dirItem.Depth + 1);
        if (generation != _fileTreeLoadGeneration ||
            dirItem.ExpansionRequestVersion != expansionRequestVersion || !dirItem.IsExpanded ||
            (index = FileTreeItems.IndexOf(dirItem)) < 0)
            return;

        MutateFileTreeItems(() =>
        {
            for (var i = 0; i < items.Count; i++)
                FileTreeItems.Insert(index + 1 + i, items[i]);
        });
        UpdateFileTreeGitDecorations();
    }

    private void MutateFileTreeItems(Action mutation)
    {
        _suppressExplorerWidthRefresh = true;
        FileTreeItems.CollectionChanged -= FileTreeItems_CollectionChanged;
        try
        {
            mutation();
        }
        finally
        {
            FileTreeItems.CollectionChanged += FileTreeItems_CollectionChanged;
            _suppressExplorerWidthRefresh = false;
            FileTreeItems_CollectionChanged(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            OnPropertyChanged(nameof(FileTreeItems));
            OnPropertyChanged(nameof(ExplorerPanelWidth));
        }
    }

    public RecentFileItem? MostRecentFileItem => RecentFiles.OrderByDescending(item => item.LastOpened).FirstOrDefault();
    public bool HasMostRecentFileItem => MostRecentFileItem is not null;

    public IEnumerable<RecentFileItem> PinnedRecentFiles => RecentFiles.Where(item => item.IsPinned);
    public bool HasPinnedRecentFiles => RecentFiles.Any(item => item.IsPinned);

    private void NotifyRecentFilesChanged() => RaiseMany(
        nameof(HasRecentFiles), nameof(MostRecentFileItem), nameof(HasMostRecentFileItem),
        nameof(PinnedRecentFiles), nameof(HasPinnedRecentFiles));

    private void LoadRecentFiles(IEnumerable<RecentFileEntry>? recentFiles)
    {
        RecentFiles.Clear();

        foreach (var entry in (recentFiles ?? [])
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Path))
            .OrderByDescending(entry => entry.IsPinned)
            .ThenByDescending(entry => entry.LastOpened))
        {
            RecentFiles.Add(new RecentFileItem(entry.Path, entry.IsFolder, entry.LastOpened, entry.IsPinned));
        }

        NotifyRecentFilesChanged();
    }

    private void AddRecentFile(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) &&
            !string.IsNullOrWhiteSpace(_currentFolderPath) &&
            IsPathInsideDirectory(path, _currentFolderPath))
        {
            AddRecentFolder(_currentFolderPath);
            return;
        }

        AddRecentPath(path, isFolder: false);
    }

    private void AddRecentFolder(string? path) =>
        AddRecentPath(path, isFolder: true);

    private void AddRecentPath(string? path, bool isFolder)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        var existing = RecentFiles.FirstOrDefault(item =>
            FileSystemPaths.Equals(item.Path, path));

        if (existing is not null)
        {
            RecentFiles.Remove(existing);
            RecentFiles.Add(new RecentFileItem(path, isFolder, DateTime.Now, existing.IsPinned));
        }
        else
        {
            RecentFiles.Add(new RecentFileItem(path, isFolder, DateTime.Now));
        }

        ReorderRecentFiles();
        SaveSettings();
        NotifyRecentFilesChanged();
    }

    private void TogglePinnedRecentFile(string path)
    {
        var existing = RecentFiles.FirstOrDefault(item =>
            FileSystemPaths.Equals(item.Path, path));
        if (existing is null) return;

        existing.IsPinned = !existing.IsPinned;
        ReorderRecentFiles();
        SaveSettings();
        NotifyRecentFilesChanged();
    }

    private void RemoveRecentFile(string path)
    {
        var existing = RecentFiles.FirstOrDefault(f => FileSystemPaths.Equals(f.Path, path));
        if (existing is null) return;
        RecentFiles.Remove(existing);
        SaveSettings();
        NotifyRecentFilesChanged();
    }

    private void ReorderRecentFiles()
    {
        var ordered = RecentFiles
            .OrderByDescending(item => item.IsPinned)
            .ThenByDescending(item => item.LastOpened)
            .ToList();

        RecentFiles.Clear();
        foreach (var item in ordered)
            RecentFiles.Add(item);

        while (RecentFiles.Count(item => !item.IsPinned) > MaxRecentFiles)
        {
            var removable = RecentFiles.LastOrDefault(item => !item.IsPinned);
            if (removable is null)
                break;

            RecentFiles.Remove(removable);
        }
    }

    private void ZoomInButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.zoom-in");
        ActivateImagePaneForControl(sender);
        ZoomImageIn();
    }

    private void ZoomOutButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.zoom-out");
        ActivateImagePaneForControl(sender);
        ZoomImageOut();
    }

    private void ZoomResetButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.reset-zoom");
        ActivateImagePaneForControl(sender);
        ZoomImageReset();
    }

    private void ActivateImagePaneForControl(object? sender)
    {
        if (sender is not Visual visual) return;
        var controls = visual.GetSelfAndVisualAncestors().ToArray();
        if (controls.Any(control => ReferenceEquals(control, SecondaryEditorPane)))
            ActivateEditorPane(_secondaryEditorPane, focusEditor: false);
        else if (controls.Any(control => ReferenceEquals(control, PrimaryEditorPane)))
            ActivateEditorPane(_editorPane, focusEditor: false);
    }

    private void ZoomImageIn()
    {
        if (ActiveEditorTab is { } tab)
            tab.GetViewState(_activeEditorPane.Id).HasImageViewState = true;
        ImageZoomLevel = SnapToNiceZoom(_imageZoomLevel + ImageZoomStep);
    }

    private void ZoomImageOut()
    {
        if (ActiveEditorTab is { } tab)
            tab.GetViewState(_activeEditorPane.Id).HasImageViewState = true;
        ImageZoomLevel = SnapToNiceZoom(_imageZoomLevel - ImageZoomStep);
    }

    private void ZoomImageReset()
    {
        if (ActiveEditorTab is { } tab)
            tab.GetViewState(_activeEditorPane.Id).HasImageViewState = true;
        ImageZoomLevel = 1.0;
    }

    private static double SnapToNiceZoom(double zoom)
    {
        var snapped = Math.Round(zoom / ImageZoomStep) * ImageZoomStep;
        return Math.Clamp(snapped, ImageZoomMin, ImageZoomMax);
    }

    private void ImageScrollViewer_OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        ActivateImagePaneForControl(sender);
        if (!HasImagePreview) return;
        var hasControl = (e.KeyModifiers & KeyModifiers.Control) == KeyModifiers.Control;
        if (!hasControl) return;

        if (e.Delta.Y > 0)
            ZoomImageIn();
        else if (e.Delta.Y < 0)
            ZoomImageOut();

        e.Handled = true;
    }

    private void CollapseExplorerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsFirstRunTutorialActive || !IsFolderOpen) return;
        IsFileExplorerVisible = !IsFileExplorerVisible;
        RecordPassiveAction("cmd.toggle-file-explorer", source: InsightPaletteCommandSources.ActivityBar);
    }

    private async void FileTreeItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileTreeItem item })
        {
            if (item.IsDirectory)
            {
                RecordPassiveAction("cmd.toggle-explorer-expand");
                await ToggleDirectoryExpansionAsync(item);
            }
            else
            {
                await OpenFileFromPathAsync(item.FullPath);
            }
        }
    }

    private async void RecentFileButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RecentFileItem item }) return;
        await OpenRecentItemAsync(item);
    }

    private async Task OpenRecentItemAsync(RecentFileItem item)
    {
        if (item.IsFolder)
        {
            if (!Directory.Exists(item.Path))
            {
                await ShowNotFoundDialogAsync(item.Path, isFolder: true);
                return;
            }
            await OpenFolderFromPathAsync(item.Path);
            NavigateTo(AppPage.Editor);
        }
        else
        {
            if (!File.Exists(item.Path))
            {
                await ShowNotFoundDialogAsync(item.Path, isFolder: false);
                return;
            }
            await OpenFileFromPathAsync(item.Path);
        }
    }

    private async void RecentContextOpen_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<RecentFileItem>(sender) is not { } item) return;
        await OpenRecentItemAsync(item);
    }

    private async void RecentContextRevealInExplorer_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<RecentFileItem>(sender) is not { } item) return;
        if (!File.Exists(item.Path) && !Directory.Exists(item.Path))
        {
            await ShowNotFoundDialogAsync(item.Path, item.IsFolder);
            return;
        }
        await OpenPathInSystemExplorer(item.Path, selectItem: !item.IsFolder);
    }

    private async void RecentContextRevealInAtlas_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<RecentFileItem>(sender) is not { } item) return;
        if (!File.Exists(item.Path) && !Directory.Exists(item.Path))
        {
            await ShowNotFoundDialogAsync(item.Path, item.IsFolder);
            return;
        }

        var folder = item.IsFolder ? item.Path : Path.GetDirectoryName(item.Path);
        var insideOpenFolder = !string.IsNullOrWhiteSpace(_currentFolderPath) &&
                               IsPathInsideDirectory(item.Path, _currentFolderPath!);
        if (!insideOpenFolder && !string.IsNullOrWhiteSpace(folder))
            await OpenFolderFromPathAsync(folder);

        await RevealInAtlasAsync(item.Path);
    }

    private void RecentContextCopyPath_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<RecentFileItem>(sender) is not { } item) return;
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(item.Path);
        ShowStatusBarMessage($"Copied path: {item.Path}");
    }

    private void RecentContextOpenInTerminal_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<RecentFileItem>(sender) is not { } item) return;
        var directory = item.IsFolder ? item.Path : Path.GetDirectoryName(item.Path);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            _ = ShowNotFoundDialogAsync(item.Path, item.IsFolder);
            return;
        }
        if (!CreateTerminalSession(workingDirectoryOverride: directory))
            ShowStatusBarMessage("The integrated terminal is not available.");
        else
            RecordPassiveAction("cmd.open-active-file-folder-in-terminal");
    }

    private void RecentContextTogglePin_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<RecentFileItem>(sender) is not { } item) return;
        TogglePinnedRecentFile(item.Path);
        ShowStatusBarMessage(item.IsPinned ? $"Pinned: {item.Path}" : $"Unpinned: {item.Path}");
    }

    private void RecentContextRemove_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<RecentFileItem>(sender) is not { } item) return;
        RemoveRecentFile(item.Path);
        ShowStatusBarMessage($"Removed from Recent: {item.Path}");
    }

    private void TogglePinnedRecentFileButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path }) return;
        TogglePinnedRecentFile(path);
        e.Handled = true;
    }

    private void OpenEditorTabButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_tabDragSuppressClick) return;
        if (sender is Button { Tag: EditorTab tab })
        {
            RecordPassiveAction("cmd.open-file");
            ActivateTab(tab);
        }
    }

    private async void CloseEditorTabButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<EditorTab>(sender) is { } tab)
        {
            RecordPassiveAction("cmd.close-active-tab");
            await RequestCloseTabAsync(tab);
        }
    }

    private string GetRelativePathOrFullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath))
            return path;

        try
        {
            return Path.GetRelativePath(_currentFolderPath, path);
        }
        catch
        {
            return path;
        }
    }

    private string GetExplorerTargetDirectory(FileTreeItem item) =>
        item.IsDirectory
            ? item.FullPath
            : Path.GetDirectoryName(item.FullPath) ?? _currentFolderPath ?? item.FullPath;

    private string GetExplorerRootDirectory()
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath))
            throw new InvalidOperationException("No folder is currently open in the explorer.");

        return _currentFolderPath;
    }

    private static string CreateUniqueSiblingPath(string path, bool isDirectory)
    {
        var directory = Path.GetDirectoryName(path) ?? string.Empty;
        var fileName = Path.GetFileName(path);
        string extension;
        string baseName;

        if (isDirectory || (fileName.StartsWith('.') && fileName.Count(ch => ch == '.') == 1))
        {
            extension = string.Empty;
            baseName = fileName;
        }
        else
        {
            extension = Path.GetExtension(fileName);
            baseName = Path.GetFileNameWithoutExtension(fileName);
        }

        for (var index = 1; ; index++)
        {
            var suffix = index == 1 ? " - Copy" : $" - Copy ({index})";
            var candidate = Path.Combine(directory, $"{baseName}{suffix}{extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
    }

    private static void CopyDirectoryRecursive(string sourceDirectory, string destinationDirectory)
    {
        var visited = new HashSet<string>(FileSystemPaths.Comparer);
        visited.Add(NormalizeDirectoryIdentity(sourceDirectory));
        CopyDirectoryRecursiveCore(sourceDirectory, destinationDirectory, visited, 0);
    }

    private static void CopyDirectoryRecursiveCore(string sourceDirectory, string destinationDirectory, HashSet<string> visited, int depth)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (var file in Directory.GetFiles(sourceDirectory))
        {
            var destinationFile = Path.Combine(destinationDirectory, Path.GetFileName(file));
            File.Copy(file, destinationFile, overwrite: false);
        }

        foreach (var directory in Directory.GetDirectories(sourceDirectory))
        {
            if (!TryEnterCopiedDirectory(directory, sourceDirectory, visited, depth)) continue;
            var destinationChild = Path.Combine(destinationDirectory, Path.GetFileName(directory));
            CopyDirectoryRecursiveCore(directory, destinationChild, visited, depth + 1);
        }
    }

    private static async Task CopyDirectoryRecursiveAsync(string sourceDirectory, string destinationDirectory, CancellationToken ct = default)
    {
        var visited = new HashSet<string>(FileSystemPaths.Comparer);
        visited.Add(NormalizeDirectoryIdentity(sourceDirectory));
        await CopyDirectoryRecursiveAsyncCore(sourceDirectory, destinationDirectory, ct, visited, 0).ConfigureAwait(false);
    }

    private static async Task CopyDirectoryRecursiveAsyncCore(string sourceDirectory, string destinationDirectory, CancellationToken ct, HashSet<string> visited, int depth)
    {
        Directory.CreateDirectory(destinationDirectory);
        foreach (var file in Directory.GetFiles(sourceDirectory))
        {
            ct.ThrowIfCancellationRequested();
            var destinationFile = Path.Combine(destinationDirectory, Path.GetFileName(file));
            await using (var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            await using (var dst = new FileStream(destinationFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(destinationFile, File.GetUnixFileMode(file)); }
                catch (Exception ex) { KodoDiagnostics.LogDebug($"Could not preserve permissions on {destinationFile}", ex); }
            }
        }
        foreach (var directory in Directory.GetDirectories(sourceDirectory))
        {
            ct.ThrowIfCancellationRequested();
            if (!TryEnterCopiedDirectory(directory, sourceDirectory, visited, depth)) continue;
            var destinationChild = Path.Combine(destinationDirectory, Path.GetFileName(directory));
            await CopyDirectoryRecursiveAsyncCore(directory, destinationChild, ct, visited, depth + 1).ConfigureAwait(false);
        }
    }

    private const int MaxDirectoryCopyDepth = 64;

    private static bool TryEnterCopiedDirectory(string directory, string parentDirectory, HashSet<string> visited, int depth)
    {
        if (depth >= MaxDirectoryCopyDepth)
        {
            KodoDiagnostics.LogDebug($"Stopped copying '{directory}' - the directory tree is deeper than {MaxDirectoryCopyDepth} levels.");
            return false;
        }

        if (IsDirectoryLink(directory))
        {
            KodoDiagnostics.LogDebug($"Skipped linked directory '{directory}' while copying '{parentDirectory}'.");
            return false;
        }

        string identity;
        try
        {
            identity = NormalizeDirectoryIdentity(directory);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Skipped '{directory}' while copying '{parentDirectory}' - the path could not be resolved.", ex);
            return false;
        }

        if (visited.Add(identity))
            return true;

        KodoDiagnostics.LogDebug($"Skipped '{directory}' while copying '{parentDirectory}' - it was already copied.");
        return false;
    }

    private static bool IsDirectoryLink(string directory)
    {
        try
        {
            return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeDirectoryIdentity(string directory)
    {
        var resolved = new DirectoryInfo(directory).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory;
        return Path.GetFullPath(resolved).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private async Task OpenPathInSystemExplorer(string path, bool selectItem)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var startInfo = selectItem && File.Exists(path)
                    ? new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{path}\"",
                        UseShellExecute = true
                    }
                    : new ProcessStartInfo
                    {
                        FileName = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path,
                        UseShellExecute = true
                    };

                Process.Start(startInfo);
                return;
            }

            if (OperatingSystem.IsMacOS())
            {
                var target = selectItem && (File.Exists(path) || Directory.Exists(path)) ? path
                    : Directory.Exists(path) ? path
                    : Path.GetDirectoryName(path) ?? path;

                Process.Start(new ProcessStartInfo
                {
                    FileName = "open",
                    Arguments = $"-R \"{target}\"",
                    UseShellExecute = false
                });
                return;
            }

            if (OperatingSystem.IsLinux() && selectItem && File.Exists(path))
            {
                var fileManagers = new[]
                {
                    ("nautilus", $"--select \"{path}\""),
                    ("dolphin",  $"--select \"{path}\""),
                    ("nemo",     $"\"{path}\""),
                    ("thunar",   $"\"{Path.GetDirectoryName(path)}\""),
                };

                foreach (var (binary, args) in fileManagers)
                {
                    if (!IsExecutableOnPath(binary)) continue;

                    Process.Start(new ProcessStartInfo
                    {
                        FileName = binary,
                        Arguments = args,
                        UseShellExecute = false
                    });
                    return;
                }
            }

            var fallbackDir = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = OperatingSystem.IsMacOS() ? "open" : "xdg-open",
                    Arguments = $"\"{fallbackDir}\"",
                    UseShellExecute = false
                });
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = fallbackDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ExtensionsStatusText = $"Could not open path: {ex.Message}";
            await ShowWarningDialogAsync("Open in system explorer", ex);
        }
    }

    private static bool IsExecutableOnPath(string name)
    {
        try
        {
            var pathVar = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathVar)) return false;
            foreach (var raw in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var dir = raw.Trim().Trim('"');
                    if (dir.Length == 0) continue;
                    var candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate)) return true;
                }
                catch { }
            }
            return false;
        }
        catch { return false; }
    }

    private async Task RefreshExplorerTreeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_currentFolderPath) && Directory.Exists(_currentFolderPath))
        {
            var folderPath = _currentFolderPath;
            var expandedPaths = FileTreeItems
                .Where(i => i.IsDirectory && i.IsExpanded)
                .Select(i => i.FullPath)
                .ToHashSet(FileSystemPaths.Comparer);

            var populateTask = PopulateFileTreeAsync(folderPath);
            var generation = _fileTreeLoadGeneration;
            await populateTask;
            if (generation != _fileTreeLoadGeneration || !FileSystemPaths.Equals(_currentFolderPath, folderPath))
                return;

            if (expandedPaths.Count > 0)
                await RestoreExpandedPathsAsync(expandedPaths, generation);
        }
    }

    private void CloseTabsWithoutPrompt(IEnumerable<EditorTab> tabs)
    {
        foreach (var tab in tabs.ToList())
            CloseTab(tab);
    }

    private async void CloseTabsToTheRightMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<EditorTab>(sender) is not { } pivotTab) return;
        RecordPassiveAction("cmd.close-tabs-to-the-right");
        var pane = GetPaneForContextMenu(sender);
        if (pane is not null)
        {
            var paneIndex = pane.Tabs.IndexOf(pivotTab);
            if (paneIndex < 0) return;
            foreach (var tab in pane.Tabs.Skip(paneIndex + 1).ToArray())
                if (!await RequestClosePaneTabAsync(pane, tab)) break;
            return;
        }
        var pivotIndex = OpenTabs.IndexOf(pivotTab);
        if (pivotIndex < 0) return;

        var toClose = OpenTabs.Skip(pivotIndex + 1).ToList();
        foreach (var tab in toClose)
        {
            if (!await RequestCloseTabAsync(tab))
                break;
        }
    }

    private async void RevealEditorTabInExplorerMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<EditorTab>(sender) is not { IsUntitled: false } tab) return;
        RecordPassiveAction("cmd.reveal-active-file-in-file-manager");
        await OpenPathInSystemExplorer(tab.Path, selectItem: true);
    }

    private void EditorTabContextMenu_OnOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu contextMenu ||
            contextMenu.DataContext is not EditorTab pivotTab)
            return;

        var placementTarget = contextMenu.PlacementTarget as Control;
        var contextControls = placementTarget is null
            ? Enumerable.Empty<Control>()
            : placementTarget.GetVisualAncestors().OfType<Control>().Prepend(placementTarget);
        var isSecondaryPaneContext = contextControls.Any(control => ReferenceEquals(control, SecondaryEditorPane));
        var isPrimaryPaneContext = contextControls.Any(control => ReferenceEquals(control, PrimaryEditorPane));

        var paneContext = IsSplitScreenVisible && (isPrimaryPaneContext || isSecondaryPaneContext);
        var contextTabs = paneContext
            ? (isSecondaryPaneContext ? _secondaryEditorPane.Tabs : _editorPane.Tabs)
            : OpenTabs;
        var pivotIndex = contextTabs.IndexOf(pivotTab);
        var hasTabsToRight = pivotIndex >= 0 && pivotIndex < contextTabs.Count - 1;
        var hasOtherTabs = contextTabs.Count > 1;

        EnsureTabShowInAtlasMenuItem(contextMenu);

        foreach (var item in contextMenu.Items.OfType<MenuItem>())
        {
            switch (item.Header?.ToString())
            {
                case "Close Other Files":
                case "Close Others":
                    item.IsVisible = hasOtherTabs;
                    break;
                case "Close Files Below":
                case "Close Tabs to the Right":
                    item.IsVisible = hasTabsToRight;
                    break;
                case "Rename...":
                    item.IsVisible = !pivotTab.IsUntitled;
                    break;
                case "Pin Tab":
                case "Unpin Tab":
                    item.Header = pivotTab.IsPinned ? "Unpin Tab" : "Pin Tab";
                    break;
            }
        }
    }

    private void OpenEditorTabInTerminalMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<EditorTab>(sender) is not { IsUntitled: false } tab) return;

        var directory = Path.GetDirectoryName(tab.Path);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;

        if (CreateTerminalSession(workingDirectoryOverride: directory))
            RecordObservedAction("cmd.open-active-file-folder-in-terminal");
    }

    private async Task CreateExplorerEntryAsync(string directory, string baseName, string? ext, bool isFile)
    {
        RecordPassiveAction(isFile ? "cmd.new-file-in-workspace" : "cmd.new-folder-in-workspace");
        try
        {
            var path = CreateUniqueChildPath(directory, baseName, ext ?? string.Empty);

            if (isFile) await File.WriteAllTextAsync(path, string.Empty); else Directory.CreateDirectory(path);
            await RefreshExplorerTreeAsync();
            var newItem = FileTreeItems.FirstOrDefault(item => FileSystemPaths.Equals(item.FullPath, path));
            if (newItem is null && !FileSystemPaths.Equals(directory, _currentFolderPath))
            {
                var parentItem = FileTreeItems.FirstOrDefault(item => item.IsDirectory && FileSystemPaths.Equals(item.FullPath, directory));
                if (parentItem is { IsExpanded: false })
                {
                    await ToggleDirectoryExpansionAsync(parentItem);
                    newItem = FileTreeItems.FirstOrDefault(item => FileSystemPaths.Equals(item.FullPath, path));
                }
            }
            if (newItem is not null)
            {
                _newEntryInlineRenameItem = newItem;
                BeginInlineRename(newItem);
            }
        }
        catch (Exception ex)
        {
            var op = isFile ? "file" : "folder";
            ExtensionsStatusText = $"New {op} failed: {ex.Message}";
            await ShowWarningDialogAsync($"New {op} in explorer", ex);
        }
    }
    private async void NewFileInExplorerMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        await CreateExplorerEntryAsync(GetExplorerTargetDirectory(item), "new-file", ".txt", true);
    }
    private async void ExplorerHeaderNewFileButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        await CreateExplorerEntryAsync(GetExplorerRootDirectory(), "new-file", ".txt", true);
    }
    private async void NewFolderInExplorerMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        await CreateExplorerEntryAsync(GetExplorerTargetDirectory(item), "New Folder", null, false);
    }
    private async void ExplorerHeaderNewFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        await CreateExplorerEntryAsync(GetExplorerRootDirectory(), "New Folder", null, false);
    }

    private async void OpenExplorerItemMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;

        if (item.IsDirectory)
            await ToggleDirectoryExpansionAsync(item);
        else
            await OpenFileFromPathAsync(item.FullPath);
    }

    private async void OpenExplorerItemToSideMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { IsDirectory: false } item)
            return;

        RecordPassiveAction("cmd.open-active-file-to-the-side");
        var sourcePane = _activeEditorPane;
        if (!IsSplitScreenVisible)
            ShowSplitEditor();

        if (!IsSplitScreenVisible)
            return;

        if (sourcePane.ActiveTab is null && ActiveEditorTab is { } currentTab)
        {
            AddTabToPane(sourcePane, currentTab);
            SetOtherPaneTab(sourcePane, currentTab);
        }

        var destinationPane = ReferenceEquals(sourcePane, _editorPane)
            ? _secondaryEditorPane
            : _editorPane;
        var existingTab = OpenTabs.FirstOrDefault(tab => !tab.IsUntitled && FileSystemPaths.Equals(tab.Path, item.FullPath));
        if (existingTab is not null && !ReferenceEquals(sourcePane, destinationPane) && sourcePane.Tabs.Contains(existingTab))
        {
            OpenEditorTabToSide(existingTab, sourcePane, moveFromSourcePane: true);
            return;
        }
        await OpenFileFromPathAsync(item.FullPath, destinationPane);
    }

    private async void RevealExplorerItemMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        RecordPassiveAction("cmd.reveal-active-file-in-file-manager");
        await OpenPathInSystemExplorer(item.FullPath, selectItem: !item.IsDirectory);
    }

    private void OpenExplorerItemInTerminalMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;

        var directory = item.IsDirectory ? item.FullPath : Path.GetDirectoryName(item.FullPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;

        if (CreateTerminalSession(workingDirectoryOverride: directory))
            RecordObservedAction("cmd.open-active-file-folder-in-terminal");
    }

    private void CopyFileNameMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(item.Name);
    }

    private void CopyFilePathMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is { } item)
            TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(item.FullPath);
    }

    private async void DuplicateExplorerItemMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        RecordPassiveAction("cmd.explorer-duplicate");

        try
        {
            var sourcePath = item.FullPath;
            var duplicatePath = CreateUniqueSiblingPath(sourcePath, item.IsDirectory);
            if (item.IsDirectory)
                await Task.Run(() => CopyDirectoryRecursiveAsync(sourcePath, duplicatePath));
            else
                await Task.Run(() => File.Copy(sourcePath, duplicatePath, overwrite: false));

            await RefreshExplorerTreeAsync();
        }
        catch (Exception ex)
        {
            ExtensionsStatusText = $"Duplicate failed: {ex.Message}";
            await ShowWarningDialogAsync("Duplicate file", ex);
        }
    }

    private async void DeleteFileMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        try
        {
            var kind = item.IsDirectory ? "folder" : "file";
            var confirmed = await ShowConfirmationDialogAsync(
                $"Delete {kind}?",
                item.IsDirectory
                    ? $"This permanently deletes '{item.Name}' and everything inside it from disk. This can't be undone."
                    : $"This permanently deletes '{item.Name}' from disk. This can't be undone.",
                confirmLabel: "Delete",
                isDestructive: true);
            if (confirmed) RecordPassiveAction("cmd.explorer-delete");

            if (!confirmed) return;

            var matchingTabs = OpenTabs
                .Where(tab => !tab.IsUntitled && (
                    FileSystemPaths.Equals(tab.Path, item.FullPath) ||
                    (item.IsDirectory && FileSystemPaths.IsPrefixOf(tab.Path, item.FullPath))))
                .ToList();

            if (!await EnsureTabsReadyForDeletionAsync(matchingTabs))
                return;

            if (item.IsDirectory)
                await Task.Run(() => Directory.Delete(item.FullPath, recursive: true));
            else
                await Task.Run(() => File.Delete(item.FullPath));

            CloseTabsWithoutPrompt(matchingTabs);
            await RefreshExplorerTreeAsync();
        }
        catch (Exception ex)
        {
            ExtensionsStatusText = $"Delete failed: {ex.Message}";
            await ShowWarningDialogAsync("Delete file", ex);
        }
    }

    private void SetClipboard(FileTreeItem item, bool isCut) { _clipboardItemPath = item.FullPath; _clipboardItemIsDirectory = item.IsDirectory; _clipboardIsCut = isCut; ExtensionsStatusText = $"{(isCut ? "Cut" : "Copied")}: {item.Name}"; }
    private void CutFileMenuItem_OnClick(object? sender, RoutedEventArgs e) { if (TryGetTaggedData<FileTreeItem>(sender) is { } item) SetClipboard(item, true); }
    private void CopyFileMenuItem_OnClick(object? sender, RoutedEventArgs e) { if (TryGetTaggedData<FileTreeItem>(sender) is { } item) SetClipboard(item, false); }

    private async void PasteFileMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } target) return;

        var destDir = target.IsDirectory ? target.FullPath : Path.GetDirectoryName(target.FullPath);
        if (string.IsNullOrWhiteSpace(destDir)) return;
        await PasteExplorerClipboardIntoAsync(destDir);
    }

    private async Task PasteExplorerClipboardIntoAsync(string destDir)
    {
        if (_clipboardItemPath is null) return;
        var itemName = Path.GetFileName(_clipboardItemPath.TrimEnd(Path.DirectorySeparatorChar));
        var destPath = CreateUniqueSiblingPath(Path.Combine(destDir, itemName), _clipboardItemIsDirectory);

        if (_clipboardItemIsDirectory)
        {
            var normalizedSrc = Path.GetFullPath(_clipboardItemPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var normalizedDest = Path.GetFullPath(destPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (FileSystemPaths.Equals(normalizedDest, normalizedSrc) ||
                FileSystemPaths.IsPrefixOf(normalizedDest, normalizedSrc) ||
                (_clipboardIsCut && FileSystemPaths.IsPrefixOf(normalizedSrc, normalizedDest)))
            {
                ExtensionsStatusText = "Paste failed: cannot paste a folder inside itself.";
                await ShowWarningDialogAsync("Paste file", new InvalidOperationException("Cannot paste a folder into itself or its descendant."));
                return;
            }
        }

        try
        {
            if (_clipboardIsCut)
            {
                var cutSource = _clipboardItemPath;
                await Task.Run(() =>
                {
                    if (_clipboardItemIsDirectory)
                    {
                        Shared.MoveOrCopyDirectory(cutSource, destPath);
                    }
                    else
                    {
                        try { File.Move(cutSource, destPath); }
                        catch (IOException)
                        {
                            File.Copy(cutSource, destPath, overwrite: false);
                            File.Delete(cutSource);
                        }
                    }
                });

                RetargetTabPaths(_clipboardItemPath, destPath, _clipboardItemIsDirectory);
                _clipboardItemPath = null;
            }
            else
            {
                var copySource = _clipboardItemPath;
                if (_clipboardItemIsDirectory)
                    await Task.Run(() => CopyDirectoryRecursiveAsync(copySource, destPath));
                else
                    await Task.Run(() => File.Copy(copySource, destPath, overwrite: false));
            }

            await RefreshExplorerTreeAsync();
        }
        catch (Exception ex)
        {
            ExtensionsStatusText = $"Paste failed: {ex.Message}";
            await ShowWarningDialogAsync("Paste file", ex);
        }
    }

    private void ExplorerItemContextMenu_OnOpening(object? sender, CancelEventArgs e)
    {
        if (sender is ContextMenu menu) UpdateExplorerPasteMenuState(menu);
    }

    private void ExplorerEmptyContextMenu_OnOpening(object? sender, CancelEventArgs e)
    {
        if (sender is ContextMenu menu) UpdateExplorerPasteMenuState(menu);
    }

    private void UpdateExplorerPasteMenuState(ContextMenu menu)
    {
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (string.Equals(item.Header?.ToString(), "Paste", StringComparison.Ordinal))
                item.IsEnabled = _clipboardItemPath is not null;
        }
    }

    private async void ExplorerEmptyNewFileMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        await CreateExplorerEntryAsync(GetExplorerRootDirectory(), "new-file", ".txt", true);
    }

    private async void ExplorerEmptyNewFolderMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        await CreateExplorerEntryAsync(GetExplorerRootDirectory(), "New Folder", null, false);
    }

    private async void ExplorerEmptyPasteMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen || _clipboardItemPath is null) return;
        await PasteExplorerClipboardIntoAsync(GetExplorerRootDirectory());
    }

    private async void ExplorerEmptyRefreshMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        RecordPassiveAction("cmd.refresh-file-explorer");
        await RefreshExplorerTreeAsync();
    }

    private async void ExplorerEmptyCollapseAllMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        _isFileTreeExpanded = false;
        await PopulateFileTreeAsync(GetExplorerRootDirectory());
    }

    private void ExplorerEmptyOpenInTerminalMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        var directory = GetExplorerRootDirectory();
        if (!Directory.Exists(directory)) return;
        if (CreateTerminalSession(workingDirectoryOverride: directory))
            RecordObservedAction("cmd.open-active-file-folder-in-terminal");
        else
            ShowStatusBarMessage("The integrated terminal is not available.");
    }

    private async void ExplorerEmptyRevealInFileManagerMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        RecordPassiveAction("cmd.reveal-active-file-in-file-manager");
        await OpenPathInSystemExplorer(GetExplorerRootDirectory(), selectItem: false);
    }

    private void ExplorerEmptyCopyFolderPathMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen) return;
        var path = GetExplorerRootDirectory();
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(path);
        ShowStatusBarMessage($"Copied path: {path}");
    }

    private async void ClearRecentFilesButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!HasRecentFiles) return;

        var clearable = RecentFiles.Where(f => !f.IsPinned).ToList();
        if (clearable.Count == 0) return;

        var confirmed = await ShowConfirmationDialogAsync(
            "Clear Recent Files?",
            "This removes every non-pinned entry from your Recent Files list. Pinned entries and files are kept. This can't be undone.",
            confirmLabel: "Clear",
            isDestructive: true);

        if (!confirmed) return;

        foreach (var item in clearable)
            RecentFiles.Remove(item);

        SaveSettings();
        NotifyRecentFilesChanged();
    }

    public string HomeQuickSearchPlaceholderText => IsFolderOpen ? "Jump to file..." : "Open a folder to search files...";

    private bool _isHomeNewsTabActive = true;
    private int _activeTabVersion;

    public bool IsHomeUpdatesTabActive => !_isHomeNewsTabActive;
    public bool IsHomeNewsTabActive => _isHomeNewsTabActive;

    private void HomeUpdatesTabButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _isHomeNewsTabActive = false;
        RaiseMany(nameof(IsHomeUpdatesTabActive), nameof(IsHomeNewsTabActive));
    }

    private void HomeNewsTabButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _isHomeNewsTabActive = true;
        RaiseMany(nameof(IsHomeUpdatesTabActive), nameof(IsHomeNewsTabActive));
    }

}
