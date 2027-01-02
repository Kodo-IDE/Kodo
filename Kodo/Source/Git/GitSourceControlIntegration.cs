// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Kodo;
using Kodo.Insight;
using Kodo.Models;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitSourceControl;

internal sealed partial class GitSourceControlIntegration
{
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private MainWindow? _window;
    private Border? _sourcePanel;
    private readonly List<Button> _remoteActionButtons = new();
    private bool _panelOpen;
    private bool _sidebarViewAvailable;
    private string? _repositoryRoot;
    private string? _branchName;
    private string _upstreamStatus = string.Empty;
    private List<GitChange> _changes = [];
    private readonly List<IDisposable> _dynamicThemeSyncs = [];
    private readonly List<IDisposable> _fixedThemeSyncs = [];
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _decorationTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool _decorationRefreshing;
    private bool _decorationRefreshRequested;
    private string _decorationSignature = string.Empty;
    private string? _decorationCandidate;
    private string? _decorationRoot;
    private CancellationTokenSource? _lifetime;
    private bool _refreshing;
    private bool _refreshRequested;
    private TaskCompletionSource<bool>? _refreshCompletion;
    private bool _operationRunning;
    private bool _lastOperationSucceeded;
    private bool _hasHead;
    private bool _hasRemote;
    private int _diffRequest;
    private int _commitRequest;

    private const int CommitHistoryCount = 15;
    private const int DefaultRowLimit = 300;
    private GitStatusSnapshot? _snapshot;
    private List<string> _remotes = [];
    private List<GitCommit> _commits = [];
    private int _stashCount;
    private string? _repositoryProblem;
    private string? _lastOid;

    internal GitStatusSnapshot? CurrentStatusSnapshot => _snapshot;
    internal bool AmendActive => _amend;
    private string? _cachedCandidate;
    private bool _forceFullRefresh = true;
    private DateTime _lastFullRefreshUtc = DateTime.MinValue;
    private string _lastSignature = string.Empty;
    private int _themeVersion;
    private bool _statusFromPoll = true;
    private bool _amend;
    private bool _actionsExpanded;
    private bool _operationIsNetwork;
    private string _lastOperationError = string.Empty;
    private string _commitMessageDraft = string.Empty;
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal) { "commits" };
    private readonly Dictionary<string, int> _rowLimits = new(StringComparer.Ordinal);
    private CancellationTokenSource? _operationCts;
    private readonly DispatcherTimer _themeTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private ScrollViewer? _contentScroll;
    private StackPanel? _actionsPanel;
    private Button? _pullButton;
    private Button? _pushButton;
    private Button? _amendButton;
    private Button? _cancelButton;
    private Button? _stashButton;
    private Button? _popStashButton;
    private Button? _undoCommitButton;
    private Button? _discardAllButton;

    private StackPanel? _groupsPanel;
    private string? _pushContentKey;
    private bool? _amendContentKey;
    private bool? _commitContentKey;
    private int? _popStashContentKey;
    private TextBlock? _repositoryLabel;
    private TextBlock? _syncLabel;
    private TextBlock? _statusLabel;
    private TextBox? _commitMessage;
    private Button? _commitButton;
    private Window? _fallbackWindow;
    private readonly Dictionary<TextEditor, GitDiffLineColorizer> _diffColorizers = new();
    private readonly Dictionary<TextEditor, bool> _readOnlyBeforeDiff = new();
    private readonly Dictionary<string, string> _diffPreviewPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _diffPreviewSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _diffPreviewNames = new(StringComparer.OrdinalIgnoreCase);

    public void OnLoad(MainWindow window)
    {
        _window = window;
        _sidebarViewAvailable = window.IsEditorPageVisible;
        _lifetime = new CancellationTokenSource();
        ((INotifyPropertyChanged)window).PropertyChanged += Window_OnPropertyChanged;
        window.OpenTabs.CollectionChanged += OpenTabs_OnCollectionChanged;
        window.AddHandler(InputElement.KeyDownEvent, Window_OnKeyDown, RoutingStrategies.Tunnel);
        _refreshTimer.Tick += RefreshTimer_OnTick;
        _refreshTimer.Start();
        _decorationTimer.Tick += DecorationTimer_OnTick;
        _themeTimer.Tick += ThemeTimer_OnTick;
        CleanupStalePreviewFiles();
        _ = RefreshFileDecorationsAsync();
    }

    public void OnUnload()
    {
        _refreshTimer.Stop();
        _refreshTimer.Tick -= RefreshTimer_OnTick;
        _decorationTimer.Stop();
        _decorationTimer.Tick -= DecorationTimer_OnTick;
        _themeTimer.Stop();
        _themeTimer.Tick -= ThemeTimer_OnTick;
        if (_window is not null)
        {
            ((INotifyPropertyChanged)_window).PropertyChanged -= Window_OnPropertyChanged;
            _window.OpenTabs.CollectionChanged -= OpenTabs_OnCollectionChanged;
            _window.RemoveHandler(InputElement.KeyDownEvent, Window_OnKeyDown);
        }
        try { _operationCts?.Cancel(); } catch { }
        try { _lifetime?.Cancel(); } catch { }
        _lifetime?.Dispose();
        _lifetime = null;
        CloseAuxiliaryWindows();
        CloseSourcePanel();
        DisposeThemeSyncs(_dynamicThemeSyncs);
        DisposeThemeSyncs(_fixedThemeSyncs);
        RestoreEditorAfterDiff();
        _window?.ClearDiffPreviewFiles();
        _window?.SetDiffPreviewState(false, null);
        _window?.ApplyGitFileDecorations(null, []);
        _window = null;
    }

    private Image BuildGlyphImage(string svg, Color color, double size)
    {
        var tinted = svg.Replace("currentColor", $"#{color.R:X2}{color.G:X2}{color.B:X2}", StringComparison.Ordinal);
        return new Image
        {
            Source = new Avalonia.Svg.Skia.SvgImage
            {
                Source = Avalonia.Svg.Skia.SvgSource.LoadFromSvg(tinted)!,
            },
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
        };
    }

    private Image BuildGlyphImage(string svg, string brushName, double size)
    {
        var brush = GetWindowBrush(brushName) as ISolidColorBrush;
        return BuildGlyphImage(svg, brush?.Color ?? Colors.White, size);
    }

    private StackPanel BuildGlyphText(string svg, string text, double textFontSize = 12, FontWeight? weight = null, string foregroundBrush = "PrimaryTextBrush")
    {
        var image = BuildGlyphImage(svg, foregroundBrush, 16);
        var label = new TextBlock
        {
            Text = text,
            FontSize = textFontSize,
            FontWeight = weight ?? FontWeight.Normal,
            Foreground = GetWindowBrush(foregroundBrush),
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { image, label },
        };
    }

    private static void CleanupStalePreviewFiles()
    {
        _ = Task.Run(() =>
        {
            try
            {
                var directory = Path.Combine(Path.GetTempPath(), "Kodo", "GitDiffPreviews");
                if (!Directory.Exists(directory)) return;
                var cutoff = DateTime.UtcNow.AddDays(-1);
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    try { if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file); } catch { }
                }
            }
            catch { }
        });
    }

    private void Window_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindow.ActiveEditorTab) or nameof(MainWindow.IsSplitScreenVisible))
            Dispatcher.UIThread.Post(UpdateDiffEditorState, DispatcherPriority.Background);
        if (e.PropertyName is nameof(MainWindow.ActiveEditorTab) or nameof(MainWindow.WorkspaceFolderPath) or nameof(MainWindow.IsFolderOpen))
        {
            if (e.PropertyName is nameof(MainWindow.WorkspaceFolderPath) or nameof(MainWindow.IsFolderOpen))
            {
                _decorationCandidate = null;
                _decorationRoot = null;
            }
            if (_panelOpen) _ = RefreshRepositoryAsync();
            else if (e.PropertyName is nameof(MainWindow.WorkspaceFolderPath) or nameof(MainWindow.IsFolderOpen) ||
                     (e.PropertyName == nameof(MainWindow.ActiveEditorTab) && !_window!.IsFolderOpen))
                _ = RefreshFileDecorationsAsync();
        }
        else if (e.PropertyName is nameof(MainWindow.IsHomePageVisible) or nameof(MainWindow.IsEditorPageVisible)
                 or nameof(MainWindow.IsSettingsPageVisible) or nameof(MainWindow.IsMarketplacePageVisible)
                 or nameof(MainWindow.IsTutorialPageVisible) or nameof(MainWindow.IsWhatsNewPageVisible)
                 or nameof(MainWindow.IsAtlasPageVisible))
        {
            SyncWithHostPage();
        }
        else if (e.PropertyName == "IsFileExplorerVisible" && _panelOpen && _fallbackWindow is null)
        {
            _window?.SyncSidebarSplitLayout();
        }
        else if (e.PropertyName == "ExplorerPanelWidth" && _panelOpen)
        {
            UpdateSidebarWidth();
        }
        else if (e.PropertyName is null || e.PropertyName.EndsWith("Brush", StringComparison.Ordinal))
        {
            if (_panelOpen)
            {
                _themeTimer.Stop();
                _themeTimer.Start();
            }
        }
    }

    private void OpenTabs_OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems is not null)
        {
            var removedPreview = false;
            foreach (var item in e.OldItems.OfType<EditorTab>())
            {
                _window?.UnregisterDiffPreviewFile(item.Path);
                var keys = _diffPreviewPaths
                    .Where(pair => string.Equals(pair.Value, item.Path, StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key)
                    .ToList();
                if (keys.Count == 0) continue;
                foreach (var key in keys) _diffPreviewPaths.Remove(key);
                _diffPreviewNames.Remove(item.Path);
                _diffPreviewSources.Remove(item.Path);
                removedPreview = true;
                try { File.Delete(item.Path); } catch { }
            }
            if (removedPreview) Dispatcher.UIThread.Post(UpdateDiffEditorState, DispatcherPriority.Background);
        }
        _window?.RefreshGitDecorationsForTabs();
        if (_panelOpen) _ = RefreshRepositoryAsync();
    }

    private void Window_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _window is null || !_window.MatchesKeybind(e, "GitSourceControl", record: false))
            return;

        var focused = TopLevel.GetTopLevel(_window)?.FocusManager?.GetFocusedElement();
        if (focused is TextBox || focused?.GetType().Name.Contains("TextArea", StringComparison.Ordinal) == true)
            return;
        if (focused is Visual focusedVisual && FindNamedControl(_window, "TerminalHostControl") is { } terminal &&
            (ReferenceEquals(focusedVisual, terminal) || focusedVisual.GetSelfAndVisualAncestors().Any(v => ReferenceEquals(v, terminal))))
            return;

        ToggleSourcePanel();
        e.Handled = true;
    }

    private void RefreshTimer_OnTick(object? sender, EventArgs e)
    {
        if (_window is null || !HostIsActive()) return;
        if (_panelOpen && _sidebarViewAvailable)
        {
            _ = RefreshRepositoryAsync(fromPoll: true);
            return;
        }
        _ = RefreshFileDecorationsAsync();
    }

    private void DecorationTimer_OnTick(object? sender, EventArgs e)
    {
        _decorationTimer.Stop();
        if (_window is null || !HostIsActive()) return;
        if (_panelOpen && _sidebarViewAvailable) _ = RefreshRepositoryAsync();
        else _ = RefreshFileDecorationsAsync();
    }

    internal void RequestDecorationRefresh()
    {
        if (_window is null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RequestDecorationRefresh);
            return;
        }
        _decorationTimer.Stop();
        _decorationTimer.Start();
    }

    private void ThemeTimer_OnTick(object? sender, EventArgs e)
    {
        _themeTimer.Stop();
        if (!_panelOpen) return;
        _themeVersion++;
        _lastSignature = string.Empty;
        RefreshPanelContent();
    }

    private bool HostIsActive()
    {
        try { return HostIsActiveCore(); }
        catch { return true; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool HostIsActiveCore() => _window?.IsActive ?? true;

    internal void ToggleSourcePanelFromHost(string usageSource = "") => ToggleSourcePanel(usageSource);

    private void ToggleSourcePanel(string usageSource = "")
    {
        _window?.RecordPassiveAction("cmd.toggle-source-control", source: usageSource);
        if (_fallbackWindow is not null)
        {
            _fallbackWindow.Close();
            return;
        }
        if (_panelOpen)
        {
            CloseSourcePanel();
            return;
        }
        OpenSourcePanel();
    }

    private void OpenSourcePanel()
    {
        if (_window is null || _panelOpen) return;
        if (!_sidebarViewAvailable)
        {
            _window.ShowEditorPage();
            SyncWithHostPage();
        }
        if (!_sidebarViewAvailable) return;
        if (FindNamedControl(_window, "GitSourcePanelHost") is not ContentControl host)
        {
            ShowFallbackWindow();
            return;
        }

        _sourcePanel = CreateSourcePanel();
        host.Content = _sourcePanel;
        UpdateSidebarWidth();
        _panelOpen = true;
        SetActivitySelected(true);
        SetOperationBusy(_operationRunning);
        _lastSignature = string.Empty;
        _forceFullRefresh = true;
        RefreshPanelContent();
        _window.SyncSidebarSplitLayout();
        _ = RefreshRepositoryAsync();
    }

    private void CloseSourcePanel()
    {
        if (_fallbackWindow is not null)
        {
            try { _fallbackWindow.Close(); } catch { }
            _fallbackWindow = null;
        }
        if (_sourcePanel is not null)
        {
            try { if (_window is not null && FindNamedControl(_window, "GitSourcePanelHost") is ContentControl host) host.Content = null; } catch { }
        }
        _sourcePanel = null;
        ForgetPanelControls();
        UpdateDiffEditorState();
        _panelOpen = false;
        SetActivitySelected(false);
        DisposeThemeSyncs(_dynamicThemeSyncs);
        DisposeThemeSyncs(_fixedThemeSyncs);
        _window?.SyncSidebarSplitLayout();
    }

    private void ForgetPanelControls()
    {
        if (_commitMessage is not null) _commitMessageDraft = _commitMessage.Text ?? string.Empty;
        _groupsPanel = null;
        _contentScroll = null;
        _repositoryLabel = null;
        _syncLabel = null;
        _statusLabel = null;
        _commitMessage = null;
        _commitButton = null;
        _branchButton = null;
        _pushContentKey = null;
        _amendContentKey = null;
        _commitContentKey = null;
        _popStashContentKey = null;
        _pullButton = null;
        _pushButton = null;
        _amendButton = null;
        _cancelButton = null;
        _actionsPanel = null;
        _stashButton = null;
        _popStashButton = null;
        _undoCommitButton = null;
        _discardAllButton = null;
        _remoteActionButtons.Clear();
        ForgetViewControls();
    }

    private void UpdateSidebarWidth()
    {
        if (_window is null || _sourcePanel is null) return;
        _sourcePanel.Width = _window.ExplorerPanelWidth;
        _sourcePanel.MinWidth = 180;
        _sourcePanel.MaxWidth = 600;
    }

    internal double ComputeAutoFitSidebarWidth()
    {
        if (!_panelOpen || _sourcePanel is null) return 0;

        const double panelBorder = 1;
        const double fitSafetyMargin = 16;
        const double headerChrome = 24 + 3 + 18 + 28 + 28;
        var width = panelBorder + fitSafetyMargin + headerChrome
            + MainWindow.MeasureSidebarTextWidth("SOURCE CONTROL", 11, semiBold: true);

        var repositoryName = _repositoryRoot is null
            ? "No repository"
            : Path.GetFileName(_repositoryRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var branchText = _snapshot?.BranchDisplay ?? "Select branch";
        var syncText = !string.IsNullOrWhiteSpace(_upstreamStatus)
            ? _upstreamStatus
            : _repositoryRoot is null ? string.Empty : _hasRemote ? "No upstream branch configured" : "No remote configured";
        var branchButtonWidth = 20 + 16 + 7 + MainWindow.MeasureSidebarTextWidth(branchText, 12, semiBold: true);
        var fetchWidth = 16 + MainWindow.MeasureSidebarTextWidth("Fetch", 11, semiBold: true);
        var pullWidth = 16 + MainWindow.MeasureSidebarTextWidth("Pull", 11, semiBold: true);
        var pushWidth = 16 + MainWindow.MeasureSidebarTextWidth(_pushContentKey ?? "Push", 11, semiBold: true);
        var remoteActionsWidth = fetchWidth + pullWidth + pushWidth + 10;
        var repositoryCardWidth = 46 + Math.Max(
            Math.Max(MainWindow.MeasureSidebarTextWidth(repositoryName, 12, semiBold: true), branchButtonWidth),
            Math.Max(remoteActionsWidth, MainWindow.MeasureSidebarTextWidth(syncText, 11)));
        width = Math.Max(width, panelBorder + fitSafetyMargin + repositoryCardWidth);

        if (_activeView == GitViewTab.Changes && _repositoryRoot is not null)
        {
            var amendWidth = 12 + 16 + 7 + MainWindow.MeasureSidebarTextWidth("Amend last commit", 11) + 2;
            var fixupWidth = 12 + 16 + 7 + MainWindow.MeasureSidebarTextWidth("Fixup…", 11) + 2;
            var commitButtonLabel = _amend ? "Amend Commit" : "Commit Changes";
            var commitButtonWidth = 18 + 16 + 7 + MainWindow.MeasureSidebarTextWidth(commitButtonLabel, 12, semiBold: true) + 2;
            var commitWidth = Math.Max(amendWidth + 6 + fixupWidth, commitButtonWidth);
            if (_commitOptionsPanel?.IsVisible == true)
            {
                commitWidth = Math.Max(commitWidth, 24 + 20 + MainWindow.MeasureSidebarTextWidth("Allow empty commit", 11));
                if (_amend)
                    commitWidth = Math.Max(commitWidth, 24 + 20 + MainWindow.MeasureSidebarTextWidth("Amend message only (keep tree)", 11));
                commitWidth = Math.Max(commitWidth, 24 + 20 + MainWindow.MeasureSidebarTextWidth("Sign commit (-S)", 11));
            }
            width = Math.Max(width, panelBorder + fitSafetyMargin + 24 + commitWidth);
        }

        if (_activeView == GitViewTab.Changes)
        {
            foreach (var change in _changes)
            {
                var (fileName, directory) = GitCommands.SplitPath(change.Path);
                var suffix = change.IsRenameOrCopy && !string.IsNullOrEmpty(change.OriginalPath)
                    ? $"  ← {change.OriginalPath.Replace('\\', '/')}"
                    : directory.Length > 0 ? $"  {directory}" : string.Empty;
                var labelWidth = 12 + 7
                    + MainWindow.MeasureSidebarTextWidth(fileName, 12)
                    + MainWindow.MeasureSidebarTextWidth(suffix, 11);
                var actionCount = 0;
                if (change.IsConflicted)
                {
                    actionCount = 2;
                }
                else
                {
                    if (change.IsStaged) actionCount = Math.Max(actionCount, 3);
                    if (change.IsUnstaged) actionCount = Math.Max(actionCount, change.IsDeletedInWorktree ? 3 : 4);
                }
                var actionsWidth = actionCount > 0 ? actionCount * 24 + 8 : 0;
                var rowWidth = 12 + 2 + 16 + labelWidth + actionsWidth;
                width = Math.Max(width, panelBorder + fitSafetyMargin + rowWidth);
            }

            foreach (var commit in _commits)
            {
                var rowWidth = 12 + 2 + 16 + 8
                    + MainWindow.MeasureSidebarMonoTextWidth(commit.ShortHash, 11)
                    + MainWindow.MeasureSidebarTextWidth(commit.Subject, 12)
                    + MainWindow.MeasureSidebarTextWidth($"  {commit.RelativeDate}", 11);
                width = Math.Max(width, panelBorder + fitSafetyMargin + rowWidth);
            }
        }
        else
        {
            width = Math.Max(width, panelBorder + fitSafetyMargin + ComputeAutoFitViewWidth());
        }

        return width;
    }

    private void SetActivitySelected(bool selected) => _window?.SetGitSourceControlPanelOpen(selected);

    private void SyncWithHostPage()
    {
        if (_window is null) return;
        _sidebarViewAvailable = _window.IsEditorPageVisible;
        if (!_sidebarViewAvailable && _panelOpen)
            CloseSourcePanel();
        if (!_sidebarViewAvailable && _fallbackWindow is not null)
            _fallbackWindow.Close();
    }

    private Border CreateSourcePanel()
    {
        _remoteActionButtons.Clear();
        var dock = new DockPanel { Background = GetWindowBrush("SidebarBrush") };
        TrackTheme(dock, Panel.BackgroundProperty, "SidebarBrush", _fixedThemeSyncs);

        var header = new Border
        {
            Padding = new Thickness(12, 8),
            Background = GetWindowBrush("SidebarBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        TrackTheme(header, Border.BackgroundProperty, "SidebarBrush", _fixedThemeSyncs);
        TrackTheme(header, Border.BorderBrushProperty, "SurfaceBorderBrush", _fixedThemeSyncs);
        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 6
        };
        var accentMark = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(2),
            Background = GetWindowBrush("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        TrackTheme(accentMark, Border.BackgroundProperty, "AccentBrush", _fixedThemeSyncs);
        headerGrid.Children.Add(accentMark);
        var title = new TextBlock
        {
            Text = "SOURCE CONTROL",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetWindowBrush("MutedTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetColumn(title, 1);
        TrackTheme(title, TextBlock.ForegroundProperty, "MutedTextBrush", _fixedThemeSyncs);
        headerGrid.Children.Add(title);
        var more = CreateSmallButton(KodoIcons.EllipsisHorizontal, "More actions: stash, undo last commit, discard all", ToggleActionsAsync, _fixedThemeSyncs);
        more.Width = 28;
        more.Height = 28;
        more.Classes.Add("activity");
        Grid.SetColumn(more, 2);
        headerGrid.Children.Add(more);
        var refresh = CreateSmallButton(KodoIcons.ArrowPath, "Refresh Git status", async () =>
        {
            _window?.RecordPassiveAction("cmd.git-refresh");
            _forceFullRefresh = true;
            await RefreshRepositoryAsync();
        }, _fixedThemeSyncs);
        refresh.Width = 28;
        refresh.Height = 28;
        refresh.Classes.Add("activity");
        Grid.SetColumn(refresh, 3);
        headerGrid.Children.Add(refresh);
        header.Child = headerGrid;
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        var repositoryCard = new Border
        {
            Margin = new Thickness(12, 12, 12, 6),
            Padding = new Thickness(10),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Background = GetWindowBrush("CardBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(1)
        };
        TrackTheme(repositoryCard, Border.BackgroundProperty, "CardBrush", _fixedThemeSyncs);
        TrackTheme(repositoryCard, Border.BorderBrushProperty, "SurfaceBorderBrush", _fixedThemeSyncs);
        var repositoryHeader = new StackPanel { Spacing = 7 };
        _repositoryLabel = new TextBlock
        {
            Text = "No repository",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetWindowBrush("PrimaryTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        TrackTheme(_repositoryLabel, TextBlock.ForegroundProperty, "PrimaryTextBrush", _fixedThemeSyncs);
        repositoryHeader.Children.Add(_repositoryLabel);

        var branchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*") };
        var branch = new Button
        {
            Content = BuildGlyphText(KodoIcons.Branch, "Select branch", 12, FontWeight.SemiBold),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(9, 8),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Cursor = HandCursor
        };
        branch.Click += BranchButton_OnClick;
        TrackButton(branch, _fixedThemeSyncs);
        _branchButton = branch;
        ToolTip.SetTip(branch, "Switch or create a branch");
        branchRow.Children.Add(DialogHeader.WithDepth(branch));
        repositoryHeader.Children.Add(branchRow);

        var remoteActions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 5
        };
        var fetch = CreateViewActionButton(null, "Fetch", "Fetch remote refs", async () =>
        {
            _window?.RecordPassiveAction("cmd.git-fetch");
            await RunGitOperationAsync(["fetch", "--prune"], "Fetched from remote.");
        }, compact: true, syncs: _fixedThemeSyncs);
        _remoteActionButtons.Add(fetch);
        var fetchHost = DialogHeader.WithDepth(fetch);
        Grid.SetColumn(fetchHost, 0);
        remoteActions.Children.Add(fetchHost);
        var pull = CreateViewActionButton(null, "Pull", "Pull with fast-forward only", async () =>
        {
            _window?.RecordPassiveAction("cmd.git-pull");
            await RunGitOperationAsync(["pull", "--ff-only"], "Pulled changes.");
        }, compact: true, syncs: _fixedThemeSyncs);
        _pullButton = pull;
        var pullHost = DialogHeader.WithDepth(pull);
        Grid.SetColumn(pullHost, 1);
        remoteActions.Children.Add(pullHost);
        var push = CreateViewActionButton(null, "Push", "Push to remote", PushAsync, compact: true, syncs: _fixedThemeSyncs);
        _pushButton = push;
        _remoteActionButtons.Add(push);
        var pushHost = DialogHeader.WithDepth(push);
        Grid.SetColumn(pushHost, 2);
        remoteActions.Children.Add(pushHost);
        repositoryHeader.Children.Add(remoteActions);

        _syncLabel = new TextBlock
        {
            Text = string.Empty,
            FontSize = 11,
            Foreground = GetWindowBrush("MutedTextBrush"),
            Margin = new Thickness(2, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        TrackTheme(_syncLabel, TextBlock.ForegroundProperty, "MutedTextBrush", _fixedThemeSyncs);
        repositoryHeader.Children.Add(_syncLabel);
        repositoryCard.Child = repositoryHeader;
        DockPanel.SetDock(repositoryCard, Dock.Top);
        dock.Children.Add(repositoryCard);

        var tabStrip = CreateViewTabStrip();
        DockPanel.SetDock(tabStrip, Dock.Top);
        dock.Children.Add(tabStrip);

        _operationBannerHost = new StackPanel();
        DockPanel.SetDock(_operationBannerHost, Dock.Top);
        dock.Children.Add(_operationBannerHost);

        var actionsCard = new Border
        {
            Margin = new Thickness(12, 0, 12, 6),
            Padding = new Thickness(8),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Background = GetWindowBrush("CardBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(1),
            IsVisible = false
        };
        TrackTheme(actionsCard, Border.BackgroundProperty, "CardBrush", _fixedThemeSyncs);
        TrackTheme(actionsCard, Border.BorderBrushProperty, "SurfaceBorderBrush", _fixedThemeSyncs);
        var actionsRows = new StackPanel { Spacing = 5 };
        _stashButton = CreateViewActionButton(KodoIcons.ArchiveBox, "Stash", "Stash all changes, including untracked files", StashAsync, compact: false, syncs: _fixedThemeSyncs);
        _popStashButton = CreateViewActionButton(KodoIcons.ArrowUpTray, "Pop Stash", "Apply and remove the most recent stash", PopStashAsync, compact: false, syncs: _fixedThemeSyncs);
        _undoCommitButton = CreateViewActionButton(KodoIcons.ArrowUturnLeft, "Undo Last Commit", "Undo the last commit but keep its changes staged", UndoLastCommitAsync, compact: false, syncs: _fixedThemeSyncs);
        _discardAllButton = CreateViewActionButton(KodoIcons.Trash, "Discard All…", "Discard all unstaged changes and delete untracked files", DiscardAllAsync, danger: true, compact: false, syncs: _fixedThemeSyncs);
        actionsRows.Children.Add(DialogHeader.WithDepth(_stashButton));
        actionsRows.Children.Add(DialogHeader.WithDepth(_popStashButton));
        actionsRows.Children.Add(DialogHeader.WithDepth(_undoCommitButton));
        actionsRows.Children.Add(DialogHeader.WithDepth(_discardAllButton));
        actionsCard.Child = actionsRows;
        DockPanel.SetDock(actionsCard, Dock.Top);
        _actionsPanel = new StackPanel { Children = { actionsCard } };
        DockPanel.SetDock(_actionsPanel, Dock.Top);
        dock.Children.Add(_actionsPanel);

        var commitPanel = new StackPanel { Spacing = 7, Margin = new Thickness(12, 6, 12, 10) };
        var commitHeading = new TextBlock
        {
            Text = "Commit",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetWindowBrush("PrimaryTextBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        TrackTheme(commitHeading, TextBlock.ForegroundProperty, "PrimaryTextBrush", _fixedThemeSyncs);
        var commitHeadingRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        commitHeadingRow.Children.Add(commitHeading);
        _commitOptionsToggle = CreateSmallButton(KodoIcons.EllipsisHorizontal, "Show commit options: allow empty, amend message only, sign", () =>
        {
            _commitOptionsExpanded = !_commitOptionsExpanded;
            ApplyControlStates();
            return Task.CompletedTask;
        }, _fixedThemeSyncs);
        Grid.SetColumn(_commitOptionsToggle, 1);
        commitHeadingRow.Children.Add(_commitOptionsToggle);
        commitPanel.Children.Add(commitHeadingRow);
        _commitMessage = new TextBox
        {
            PlaceholderText = BuildCommitMessagePlaceholder(),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 72,
            MaxHeight = 120,
            Padding = new Thickness(10),
            CornerRadius = KodoDesignTokens.ControlRadius,
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Top,
            Text = _commitMessageDraft
        };
        _commitMessage.KeyDown += CommitMessage_OnKeyDown;
        TrackTheme(_commitMessage, TextBox.BackgroundProperty, "ButtonBrush", _fixedThemeSyncs);
        TrackTheme(_commitMessage, TextBox.ForegroundProperty, "PrimaryTextBrush", _fixedThemeSyncs);
        TrackTheme(_commitMessage, TextBox.BorderBrushProperty, "SurfaceBorderBrush", _fixedThemeSyncs);
        commitPanel.Children.Add(_commitMessage);
        _amendButton = new Button
        {
            Content = BuildGlyphText(KodoIcons.Square, "Amend last commit", 11, null, "MutedTextBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 3),
            FontSize = 11,
            CornerRadius = KodoDesignTokens.CompactRadius,
            Cursor = HandCursor
        };
        _amendButton.Click += async (_, _) => await ToggleAmendAsync();
        ToolTip.SetTip(_amendButton, "Replace the previous commit instead of creating a new one");
        TrackQuietButton(_amendButton, _fixedThemeSyncs, "MutedTextBrush");
        _fixupButton = new Button
        {
            Content = BuildGlyphText(KodoIcons.Plus, "Fixup…", 11, null, "MutedTextBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 3),
            FontSize = 11,
            CornerRadius = KodoDesignTokens.CompactRadius,
            Cursor = HandCursor
        };
        _fixupButton.Click += async (_, _) => await ShowFixupDialogAsync();
        ToolTip.SetTip(_fixupButton, "Create a fixup! or squash! commit from staged changes");
        TrackQuietButton(_fixupButton, _fixedThemeSyncs, "MutedTextBrush");
        var amendRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _amendButton, _fixupButton } };
        commitPanel.Children.Add(amendRow);
        var commitOptions = new StackPanel { Spacing = 1, IsVisible = false };
        _allowEmptyCheck = new CheckBox
        {
            Content = "Allow empty commit",
            IsChecked = _allowEmptyCommit,
            FontSize = 11,
            Foreground = GetWindowBrush("PrimaryTextBrush")
        };
        _allowEmptyCheck.IsCheckedChanged += (_, _) => _allowEmptyCommit = _allowEmptyCheck.IsChecked == true;
        TrackTheme(_allowEmptyCheck, CheckBox.ForegroundProperty, "PrimaryTextBrush", _fixedThemeSyncs);
        commitOptions.Children.Add(_allowEmptyCheck);
        _amendMessageOnlyCheck = new CheckBox
        {
            Content = "Amend message only (keep tree)",
            IsChecked = _amendMessageOnly,
            FontSize = 11,
            Foreground = GetWindowBrush("PrimaryTextBrush"),
            IsVisible = false
        };
        _amendMessageOnlyCheck.IsCheckedChanged += (_, _) => _amendMessageOnly = _amendMessageOnlyCheck.IsChecked == true;
        TrackTheme(_amendMessageOnlyCheck, CheckBox.ForegroundProperty, "PrimaryTextBrush", _fixedThemeSyncs);
        commitOptions.Children.Add(_amendMessageOnlyCheck);
        _commitSignCheck = new CheckBox
        {
            Content = "Sign commit (-S)",
            IsChecked = _signCommit,
            FontSize = 11,
            Foreground = GetWindowBrush("PrimaryTextBrush")
        };
        ToolTip.SetTip(_commitSignCheck, "Pass -S explicitly. Git still respects commit.gpgsign when this is unchecked.");
        _commitSignCheck.IsCheckedChanged += (_, _) => _signCommit = _commitSignCheck.IsChecked == true;
        TrackTheme(_commitSignCheck, CheckBox.ForegroundProperty, "PrimaryTextBrush", _fixedThemeSyncs);
        commitOptions.Children.Add(_commitSignCheck);
        _commitOptionsPanel = commitOptions;
        commitPanel.Children.Add(commitOptions);
        _commitButton = new Button
        {
            Content = BuildGlyphText(KodoIcons.Check, "Commit Changes", 12, FontWeight.SemiBold, "AccentForegroundBrush"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(9, 8),
            CornerRadius = KodoDesignTokens.ControlRadius,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Cursor = HandCursor
        };
        _commitButton.Click += CommitButton_OnClick;
        TrackButton(_commitButton, _fixedThemeSyncs, "AccentBrush", "AccentForegroundBrush");
        commitPanel.Children.Add(DialogHeader.WithDepth(_commitButton));
        _commitPanel = commitPanel;
        DockPanel.SetDock(commitPanel, Dock.Top);
        dock.Children.Add(commitPanel);

        var statusBorder = new Border
        {
            Padding = new Thickness(10, 6),
            Background = GetWindowBrush("TopBarBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            [DockPanel.DockProperty] = Dock.Bottom
        };
        TrackTheme(statusBorder, Border.BackgroundProperty, "TopBarBrush", _fixedThemeSyncs);
        TrackTheme(statusBorder, Border.BorderBrushProperty, "SurfaceBorderBrush", _fixedThemeSyncs);
        _statusLabel = new TextBlock
        {
            Text = "Ready",
            FontSize = 11,
            Foreground = GetWindowBrush("MutedTextBrush"),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        TrackTheme(_statusLabel, TextBlock.ForegroundProperty, "MutedTextBrush", _fixedThemeSyncs);
        var statusGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        statusGrid.Children.Add(_statusLabel);
        _cancelButton = CreateTextButton(null, "Cancel", "Cancel the running Git operation", CancelOperationAsync, _fixedThemeSyncs);
        _cancelButton.Padding = new Thickness(8, 2);
        _cancelButton.FontSize = 11;
        _cancelButton.IsVisible = false;
        Grid.SetColumn(_cancelButton, 1);
        statusGrid.Children.Add(_cancelButton);
        statusBorder.Child = statusGrid;
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        dock.Children.Add(statusBorder);

        var contentHost = new Grid();
        _contentScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        _groupsPanel = new StackPanel { Spacing = 1, Margin = new Thickness(0, 3, 0, 12) };
        _contentScroll.Content = _groupsPanel;
        _viewScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            IsVisible = false
        };
        _viewContent = new StackPanel { Spacing = 1, Margin = new Thickness(0, 3, 0, 14) };
        _viewScroll.Content = _viewContent;
        contentHost.Children.Add(_contentScroll);
        contentHost.Children.Add(_viewScroll);
        dock.Children.Add(contentHost);

        var sourcePanel = new Border
        {
            Background = GetWindowBrush("SidebarBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = dock
        };
        TrackTheme(sourcePanel, Border.BackgroundProperty, "SidebarBrush", _fixedThemeSyncs);
        TrackTheme(sourcePanel, Border.BorderBrushProperty, "SurfaceBorderBrush", _fixedThemeSyncs);
        return sourcePanel;
    }

    private void SetOperationBusy(bool busy)
    {
        if (_sourcePanel is not null) _sourcePanel.IsHitTestVisible = !busy;
        if (_fallbackWindow?.Content is Control fallbackPanel)
            fallbackPanel.IsHitTestVisible = !busy;
    }

    private Button? _branchButton;

    private void UpdatePanel()
    {
        if (_activeView != GitViewTab.Changes)
        {
            var viewSignature = BuildViewSignature();
            if (_viewContent is not null && string.Equals(viewSignature, _lastSignature, StringComparison.Ordinal)) return;
            _lastSignature = viewSignature;
            RefreshPanelContent();
            return;
        }
        var signature = BuildSignature();
        if (_groupsPanel is not null && string.Equals(signature, _lastSignature, StringComparison.Ordinal)) return;
        _lastSignature = signature;
        RefreshPanelContent();
    }

    private string BuildSignature()
    {
        var sb = new StringBuilder(256 + _changes.Count * 48);
        void Part(string? value) => sb.Append(value).Append('\u0001');
        Part(_repositoryRoot);
        Part(_repositoryProblem);
        Part(_repositoryRoot is null ? GetWorkspaceCandidate() : null);
        Part(_snapshot?.BranchDisplay);
        Part(_snapshot?.Oid);
        Part(_upstreamStatus);
        Part(_snapshot?.HasUpstream == true ? "u" : "-");
        Part(_hasRemote ? "r" : "-");
        Part(_operationRunning ? "busy" : "idle");
        Part(_operationIsNetwork ? "net" : "-");
        Part(_amend ? "amend" : "-");
        Part(_actionsExpanded ? "actions" : "-");
        Part(_stashCount.ToString());
        Part(_themeVersion.ToString());
        Part(_activeView.ToString());
        Part(_viewRenderVersion.ToString());
        Part(_operationState.Kind.ToString());
        Part(_operationState.Detail);
        Part(string.Join(",", _collapsedGroups.OrderBy(g => g, StringComparer.Ordinal)));
        Part(string.Join(",", _rowLimits.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Value}")));
        foreach (var change in _changes)
        {
            sb.Append(change.Path).Append('|').Append(change.IndexStatus).Append(change.WorktreeStatus).Append('|').Append(change.OriginalPath).Append('\u0002');
        }
        sb.Append('\u0001');
        foreach (var commit in _commits) sb.Append(commit.Hash).Append(',');
        return sb.ToString();
    }

    private void ApplyControlStates()
    {
        var repositoryAvailable = _repositoryRoot is not null && !_operationRunning;
        var hasConflicts = _changes.Any(c => c.IsConflicted);
        var hasStaged = _changes.Any(c => c.IsStaged);
        var hasUpstream = _snapshot?.HasUpstream == true;
        var canPublish = _hasRemote && _snapshot is { HasUpstream: false, IsDetached: false } && !string.IsNullOrEmpty(_snapshot.Branch);

        if (_branchButton is not null) _branchButton.IsEnabled = repositoryAvailable;
        foreach (var action in _remoteActionButtons) action.IsEnabled = repositoryAvailable && _hasRemote;
        if (_pullButton is not null)
        {
            _pullButton.IsEnabled = repositoryAvailable && _hasRemote && hasUpstream;
            ToolTip.SetTip(_pullButton, _hasRemote && !hasUpstream ? "This branch has no upstream to pull from. Publish it first." : "Pull with fast-forward only");
        }
        if (_pushButton is not null)
        {
            var pushLabel = canPublish ? "Publish" : "Push";
            if (!string.Equals(_pushContentKey, pushLabel, StringComparison.Ordinal))
            {
                _pushButton.Content = pushLabel;
                _pushContentKey = pushLabel;
            }
            ToolTip.SetTip(_pushButton, canPublish ? "Publish this branch to the remote and set its upstream" : "Push to remote");
        }
        if (_commitMessage is not null) _commitMessage.IsEnabled = _repositoryRoot is not null && !(_operationRunning && !_operationIsNetwork);
        if (_amendButton is not null)
        {
            if (_amendContentKey != _amend)
            {
                _amendButton.Content = BuildGlyphText(_amend ? KodoIcons.CheckSquare : KodoIcons.Square, "Amend last commit", 11, null, "MutedTextBrush");
                _amendContentKey = _amend;
            }
            _amendButton.IsEnabled = repositoryAvailable && _hasHead;
        }
        if (_commitButton is not null)
        {
            if (_commitContentKey != _amend)
            {
                _commitButton.Content = BuildGlyphText(KodoIcons.Check, _amend ? "Amend Commit" : "Commit Changes", 12, FontWeight.SemiBold, "AccentForegroundBrush");
                _commitContentKey = _amend;
            }
            _commitButton.IsEnabled = repositoryAvailable && !hasConflicts && (hasStaged || (_amend && _hasHead) || (_allowEmptyCommit && _hasHead));
            ToolTip.SetTip(_commitButton, hasConflicts ? "Resolve merge conflicts and stage the resolved files before committing" : null);
        }
        if (_commitOptionsPanel is not null) _commitOptionsPanel.IsVisible = _commitOptionsExpanded && repositoryAvailable;
        if (_commitOptionsToggle is not null) ToolTip.SetTip(_commitOptionsToggle, _commitOptionsExpanded ? "Hide commit options" : "Show commit options: allow empty, amend message only, sign");
        if (_amendMessageOnlyCheck is not null) _amendMessageOnlyCheck.IsVisible = _amend;
        if (_allowEmptyCheck is not null) _allowEmptyCheck.IsEnabled = repositoryAvailable && (!_amend || _amendMessageOnly);
        if (_commitSignCheck is not null) _commitSignCheck.IsEnabled = repositoryAvailable;
        if (_fixupButton is not null) _fixupButton.IsEnabled = repositoryAvailable && hasStaged;
        if (_cancelButton is not null) _cancelButton.IsVisible = _operationRunning && _operationIsNetwork;
        if (_stashButton is not null) _stashButton.IsEnabled = repositoryAvailable && _hasHead && _changes.Count > 0;
        if (_popStashButton is not null)
        {
            _popStashButton.IsEnabled = repositoryAvailable && _stashCount > 0;
            if (_popStashContentKey != _stashCount)
            {
                _popStashButton.Content = BuildGlyphText(KodoIcons.ArrowUpTray, _stashCount > 0 ? $"Pop Stash ({_stashCount})" : "Pop Stash", 12, FontWeight.SemiBold);
                _popStashContentKey = _stashCount;
            }
        }
        if (_undoCommitButton is not null) _undoCommitButton.IsEnabled = repositoryAvailable && _hasHead;
        if (_discardAllButton is not null) _discardAllButton.IsEnabled = repositoryAvailable && _changes.Any(c => c.IsUnstaged);
        if (_actionsPanel is not null) _actionsPanel.IsVisible = _actionsExpanded && _repositoryRoot is not null && _activeView == GitViewTab.Changes;
    }

    private void RefreshPanelContent()
    {
        if (!_panelOpen || _window is null || _groupsPanel is null) return;
        _lastSignature = _activeView != GitViewTab.Changes ? BuildViewSignature() : BuildSignature();
        var previousOffset = _contentScroll?.Offset ?? default;
        DisposeThemeSyncs(_dynamicThemeSyncs);
        _groupsPanel.Children.Clear();
        if (_repositoryLabel is not null)
        {
            _repositoryLabel.Text = _repositoryRoot is null ? "No repository" : Path.GetFileName(_repositoryRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            ToolTip.SetTip(_repositoryLabel, _repositoryRoot ?? "No Git repository detected");
        }
        if (_branchButton is not null)
        {
            var text = _snapshot?.BranchDisplay ?? "Select branch";
            _branchButton.Content = BuildGlyphText(KodoIcons.Branch, text, 12, FontWeight.SemiBold);
        }
        if (_syncLabel is not null)
        {
            var syncSummary = string.IsNullOrWhiteSpace(_upstreamStatus)
                ? _repositoryRoot is null ? string.Empty : _hasRemote ? "No upstream branch configured" : "No remote configured"
                : _upstreamStatus;
            _syncLabel.Text = syncSummary;
            ToolTip.SetTip(_syncLabel, syncSummary);
        }
        ApplyControlStates();
        UpdateViewChrome();
        if (_activeView != GitViewTab.Changes)
        {
            RenderActiveViewContent();
            return;
        }

        if (_repositoryRoot is null)
        {
            if (!string.IsNullOrWhiteSpace(_repositoryProblem))
            {
                AddEmptyState(_repositoryProblem!, showInitialize: false);
                return;
            }
            AddEmptyState(GetWorkspaceCandidate() is null
                ? "Open a folder or a file inside a Git repository."
                : "This folder is not a Git repository.", showInitialize: GetWorkspaceCandidate() is not null);
            return;
        }

        static int ByPath(GitChange a, GitChange b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
        var conflicts = _changes.Where(c => c.IsConflicted).ToList();
        var staged = _changes.Where(c => c.IsStaged).ToList();
        var working = _changes.Where(c => c.IsUnstaged).ToList();
        conflicts.Sort(ByPath);
        staged.Sort(ByPath);
        working.Sort(ByPath);
        AddChangeGroup("Merge Conflicts", "conflicts", conflicts, ChangeGroupKind.Conflicts);
        AddChangeGroup("Staged Changes", "staged", staged, ChangeGroupKind.Staged);
        AddChangeGroup("Changes", "working", working, ChangeGroupKind.Unstaged);
        if (conflicts.Count == 0 && staged.Count == 0 && working.Count == 0)
            AddEmptyState("There are no changes to commit.", showInitialize: false);
        AddCommitsSection();

        var scroll = _contentScroll;
        if (scroll is not null && previousOffset.Y > 0)
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(scroll, _contentScroll)) scroll.Offset = previousOffset;
            }, DispatcherPriority.Background);
    }

    private void AddEmptyState(string text, bool showInitialize)
    {
        if (_groupsPanel is null || _window is null) return;
        var content = new StackPanel
        {
            Spacing = 9,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconKey = showInitialize ? KodoIcons.Branch : KodoIcons.Check;
        var icon = BuildGlyphImage(iconKey, "AccentBrush", 32);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(icon);
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = GetWindowBrush("MutedTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 240
        };
        TrackTheme(label, TextBlock.ForegroundProperty, "MutedTextBrush", _dynamicThemeSyncs);
        content.Children.Add(label);
        if (showInitialize)
        {
            var initialize = CreateViewActionButton(null, "Initialize Repository", "Create a Git repository in the current folder", async () => await InitializeRepositoryAsync(), accent: true, compact: false);
            initialize.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(DialogHeader.WithDepth(initialize));
        }
        var panel = new Border
        {
            Margin = new Thickness(12, 22, 12, 12),
            Padding = new Thickness(18, 20),
            CornerRadius = KodoDesignTokens.CardRadius,
            Background = GetWindowBrush("CardBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = content
        };
        TrackTheme(panel, Border.BackgroundProperty, "CardBrush", _dynamicThemeSyncs);
        TrackTheme(panel, Border.BorderBrushProperty, "SurfaceBorderBrush", _dynamicThemeSyncs);
        _groupsPanel.Children.Add(panel);
    }

    private enum ChangeGroupKind { Conflicts, Staged, Unstaged }

    private Button CreateGroupToggle(string title, string key)
    {
        var collapsed = _collapsedGroups.Contains(key);
        var toggle = new Button
        {
            Content = BuildGlyphText(collapsed ? KodoIcons.ChevronRight : KodoIcons.ChevronDown, title.ToUpperInvariant(), 10, FontWeight.SemiBold, "MutedTextBrush"),
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(6, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            CornerRadius = KodoDesignTokens.CompactRadius,
            Cursor = HandCursor
        };
        ToolTip.SetTip(toggle, collapsed ? $"Expand {title}" : $"Collapse {title}");
        toggle.Click += (_, _) => ToggleGroup(key);
        TrackQuietButton(toggle, _dynamicThemeSyncs, "MutedTextBrush");
        return toggle;
    }

    private void ToggleGroup(string key)
    {
        if (!_collapsedGroups.Remove(key)) _collapsedGroups.Add(key);
        _lastSignature = string.Empty;
        RefreshPanelContent();
    }

    private void AddChangeGroup(string title, string key, List<GitChange> changes, ChangeGroupKind kind)
    {
        if (_groupsPanel is null || _window is null || changes.Count == 0) return;
        var collapsed = _collapsedGroups.Contains(key);

        var heading = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
            Margin = new Thickness(6, 10, 10, 4)
        };
        heading.Children.Add(CreateGroupToggle(title, key));
        var count = new TextBlock
        {
            Text = changes.Count.ToString(),
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetWindowBrush(kind == ChangeGroupKind.Conflicts ? "WarningBrush" : "MutedTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        };
        TrackTheme(count, TextBlock.ForegroundProperty, kind == ChangeGroupKind.Conflicts ? "WarningBrush" : "MutedTextBrush", _dynamicThemeSyncs);
        Grid.SetColumn(count, 1);
        heading.Children.Add(count);

        if (kind == ChangeGroupKind.Staged)
        {
            var unstageAll = CreateSmallButton(KodoIcons.Minus, "Unstage all changes", async () =>
            {
                _window?.RecordPassiveAction("cmd.git-unstage-all");
                await RunGitOperationAsync(GitCommands.UnstageAll(_hasHead), "All changes unstaged.");
            });
            Grid.SetColumn(unstageAll, 3);
            heading.Children.Add(unstageAll);
        }
        else if (kind == ChangeGroupKind.Unstaged)
        {
            var discardAll = CreateSmallButton(KodoIcons.ArrowUturnLeft, "Discard all changes…", DiscardAllAsync);
            Grid.SetColumn(discardAll, 2);
            heading.Children.Add(discardAll);
            var stageAll = CreateSmallButton(KodoIcons.Plus, "Stage all changes", async () =>
            {
                _window?.RecordPassiveAction("cmd.git-stage-all");
                await RunGitOperationAsync(GitCommands.StageAll(), "All changes staged.");
            });
            Grid.SetColumn(stageAll, 3);
            heading.Children.Add(stageAll);
        }
        _groupsPanel.Children.Add(heading);
        if (collapsed) return;

        var limit = _rowLimits.TryGetValue(key, out var stored) ? stored : DefaultRowLimit;
        foreach (var change in changes.Take(limit))
            _groupsPanel.Children.Add(CreateChangeRow(change, kind));
        if (changes.Count > limit)
        {
            var hidden = changes.Count - limit;
            var more = new Button
            {
                Content = $"Show {Math.Min(500, hidden)} more…  ({hidden} hidden)",
                FontSize = 11,
                Margin = new Thickness(6, 2, 6, 2),
                Padding = new Thickness(8, 5),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = KodoDesignTokens.CompactRadius,
                Cursor = HandCursor
            };
            more.Click += (_, _) =>
            {
                _rowLimits[key] = limit + 500;
                _lastSignature = string.Empty;
                RefreshPanelContent();
            };
            TrackQuietButton(more, _dynamicThemeSyncs, "MutedTextBrush");
            _groupsPanel.Children.Add(more);
        }
    }

    private Control CreateChangeRow(GitChange change, ChangeGroupKind kind)
    {
        var staged = kind == ChangeGroupKind.Staged;
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto"),
            Margin = new Thickness(6, 1, 6, 1),
            ColumnSpacing = 2
        };

        var open = new Button
        {
            Content = CreateFileLabel(change, staged),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 5),
            CornerRadius = KodoDesignTokens.CompactRadius,
            Cursor = HandCursor
        };
        var rename = change.IsRenameOrCopy && !string.IsNullOrEmpty(change.OriginalPath) ? $"\n{change.OriginalPath}  →  {change.Path}" : string.Empty;
        ToolTip.SetTip(open, kind == ChangeGroupKind.Conflicts
            ? $"{change.Path}\nMerge conflict. Click to open the file and resolve it"
            : $"{change.Path}{rename}\nClick to view the diff");
        open.Click += async (_, _) =>
        {
            if (kind == ChangeGroupKind.Conflicts)
            {
                _window?.RecordPassiveAction("cmd.open-file");
                await OpenWorkingFileAsync(change);
            }
            else
            {
                await ShowDiffAsync(change, staged);
            }
        };
        AttachChangeContextMenu(open, change, kind);
        TrackQuietButton(open, _dynamicThemeSyncs);
        row.Children.Add(open);

        if (kind != ChangeGroupKind.Conflicts && !change.IsDeletedInWorktree)
        {
            var openFile = CreateSmallButton(KodoIcons.ArrowTopRightOnSquare, "Open file", async () =>
            {
                _window?.RecordPassiveAction("cmd.open-file");
                await OpenWorkingFileAsync(change);
            });
            Grid.SetColumn(openFile, 1);
            row.Children.Add(openFile);
        }

        Button primary;
        if (staged)
        {
            primary = CreateSmallButton(KodoIcons.Minus, "Unstage", async () =>
            {
                _window?.RecordPassiveAction("cmd.git-unstage");
                await RunGitOperationAsync(GitCommands.Unstage(change, _hasHead), "Change unstaged.");
            });
        }
        else
        {
            var tip = kind == ChangeGroupKind.Conflicts ? "Mark as resolved (stage)" : "Stage";
            primary = CreateSmallButton(KodoIcons.Plus, tip, async () =>
            {
                _window?.RecordPassiveAction("cmd.git-stage");
                await RunGitOperationAsync(GitCommands.Stage(change), kind == ChangeGroupKind.Conflicts ? "Marked as resolved." : "Change staged.");
            });
        }
        Grid.SetColumn(primary, 2);
        row.Children.Add(primary);

        if (kind == ChangeGroupKind.Unstaged)
        {
            var discard = change.IsUntracked
                ? CreateSmallButton(KodoIcons.Trash, "Delete untracked file…", async () => await DeleteUntrackedAsync(change))
                : CreateSmallButton(KodoIcons.ArrowUturnLeft, "Discard changes…", async () => await DiscardChangeAsync(change));
            Grid.SetColumn(discard, 3);
            row.Children.Add(discard);
        }

        var more = CreateSmallButton(KodoIcons.EllipsisHorizontal, "More actions", async () => await ShowChangeActionsDialogAsync(change, kind));
        Grid.SetColumn(more, 4);
        row.Children.Add(more);
        return row;
    }

    private Control CreateFileLabel(GitChange change, bool staged)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 7
        };
        var status = change.DisplayStatus(staged);
        var statusBrushName = GetStatusBrushName(status);
        var statusText = new TextBlock
        {
            Text = status.ToString(),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Width = 12,
            Foreground = GetWindowBrush(statusBrushName),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        TrackTheme(statusText, TextBlock.ForegroundProperty, statusBrushName, _dynamicThemeSyncs);
        grid.Children.Add(statusText);

        var (fileName, directory) = GitCommands.SplitPath(change.Path);
        var name = new TextBlock
        {
            FontSize = 12,
            Foreground = GetWindowBrush("PrimaryTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.Inlines!.Add(new Run(fileName));
        var suffix = change.IsRenameOrCopy && !string.IsNullOrEmpty(change.OriginalPath)
            ? $"  ← {change.OriginalPath.Replace('\\', '/')}"
            : directory.Length > 0 ? $"  {directory}" : string.Empty;
        if (suffix.Length > 0)
            name.Inlines.Add(new Run(suffix) { Foreground = GetWindowBrush("MutedTextBrush"), FontSize = 11 });
        TrackTheme(name, TextBlock.ForegroundProperty, "PrimaryTextBrush", _dynamicThemeSyncs);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        return grid;
    }

    private void AddCommitsSection()
    {
        if (_groupsPanel is null || _window is null || _commits.Count == 0) return;
        var heading = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(6, 14, 10, 4)
        };
        heading.Children.Add(CreateGroupToggle("Recent Commits", "commits"));
        _groupsPanel.Children.Add(heading);
        if (_collapsedGroups.Contains("commits")) return;

        foreach (var commit in _commits)
        {
            var captured = commit;
            var label = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
            var hash = new TextBlock
            {
                Text = commit.ShortHash,
                FontSize = 11,
                FontFamily = KodoFonts.MonoFamily,
                Foreground = GetWindowBrush("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            TrackTheme(hash, TextBlock.ForegroundProperty, "AccentBrush", _dynamicThemeSyncs);
            label.Children.Add(hash);
            var subject = new TextBlock
            {
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            subject.Inlines!.Add(new Run(commit.Subject) { Foreground = GetWindowBrush("PrimaryTextBrush") });
            subject.Inlines.Add(new Run($"  {commit.RelativeDate}") { Foreground = GetWindowBrush("MutedTextBrush"), FontSize = 11 });
            Grid.SetColumn(subject, 1);
            label.Children.Add(subject);

            var button = new Button
            {
                Content = label,
                Margin = new Thickness(6, 1, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5),
                CornerRadius = KodoDesignTokens.CompactRadius,
                Cursor = HandCursor
            };
            ToolTip.SetTip(button, $"{commit.Subject}\n{commit.Author} · {commit.RelativeDate}\n{commit.Hash}\nClick to view this commit");
            button.Click += async (_, _) => await ShowCommitAsync(captured);
            TrackQuietButton(button, _dynamicThemeSyncs);
            _groupsPanel.Children.Add(button);
        }
    }

    private async Task RefreshRepositoryAsync(bool fromPoll = false)
    {
        if (_window is null || !_panelOpen) return;
        if (_refreshing)
        {
            _refreshRequested = true;
            if (_refreshCompletion is not null)
                await _refreshCompletion.Task;
            return;
        }
        _refreshing = true;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _refreshCompletion = completion;
        try
        {
            do
            {
                _refreshRequested = false;
                await RefreshRepositoryCoreAsync(fromPoll);
            }
            while (_refreshRequested && _panelOpen && _lifetime?.IsCancellationRequested != true);
        }
        finally
        {
            _refreshing = false;
            _refreshCompletion = null;
            completion.TrySetResult(true);
        }
    }

    private void ClearRepositoryState(string? problem = null)
    {
        _repositoryRoot = null;
        _snapshot = null;
        _hasRemote = false;
        _branchName = null;
        _upstreamStatus = string.Empty;
        _changes = [];
        _remotes = [];
        _commits = [];
        _stashCount = 0;
        _hasHead = false;
        _lastOid = null;
        _repositoryProblem = problem;
        _repository = null;
        _gitDirectory = null;
        _operationState = GitOperationState.Idle;
        ResetViewData();
        ApplyFileDecorations(null, []);
        _window?.RefreshQuickAccessHintsAfterContextChange();
    }

    private static string DecorationSignature(string? repositoryRoot, IReadOnlyList<GitChange> changes)
    {
        if (string.IsNullOrEmpty(repositoryRoot)) return string.Empty;
        var builder = new StringBuilder(repositoryRoot);
        foreach (var change in changes)
            builder.Append('|').Append(change.Path).Append(':').Append(change.IndexStatus).Append(change.WorktreeStatus).Append(':').Append(change.OriginalPath);
        return builder.ToString();
    }

    private void ApplyFileDecorations(string? repositoryRoot, IReadOnlyList<GitChange> changes)
    {
        var signature = DecorationSignature(repositoryRoot, changes);
        if (string.Equals(signature, _decorationSignature, StringComparison.Ordinal))
        {
            _window?.RefreshGitDecorationsForTabs();
            return;
        }
        _decorationSignature = signature;
        _window?.ApplyGitFileDecorations(repositoryRoot, changes);
    }

    private async Task RefreshFileDecorationsAsync()
    {
        if (_window is null) return;
        if (_decorationRefreshing)
        {
            _decorationRefreshRequested = true;
            return;
        }
        _decorationRefreshing = true;
        var token = _lifetime?.Token ?? CancellationToken.None;
        try
        {
            do
            {
                _decorationRefreshRequested = false;
                await RefreshFileDecorationsCoreAsync(token);
            }
            while (_decorationRefreshRequested && _lifetime?.IsCancellationRequested != true);
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            _decorationRefreshing = false;
        }
    }

    private async Task RefreshFileDecorationsCoreAsync(CancellationToken token)
    {
        if (_window is null) return;
        var candidate = GetWorkspaceCandidate();
        if (candidate is null)
        {
            _decorationCandidate = null;
            _decorationRoot = null;
            ApplyFileDecorations(null, []);
            return;
        }

        string root;
        if (!string.IsNullOrEmpty(_decorationRoot) && !string.IsNullOrEmpty(_decorationCandidate) &&
            string.Equals(_decorationCandidate, candidate, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(_decorationRoot))
        {
            root = _decorationRoot;
        }
        else
        {
            var rootResult = await GitProcess.RunAsync(candidate, ["rev-parse", "--show-toplevel"], TimeSpan.FromSeconds(10), token);
            if (!rootResult.Success)
            {
                _decorationCandidate = candidate;
                _decorationRoot = null;
                ApplyFileDecorations(null, []);
                return;
            }
            var discovered = rootResult.Output.Trim();
            if (discovered.Length == 0) discovered = candidate;
            try { discovered = Path.GetFullPath(discovered); }
            catch { }
            _decorationCandidate = candidate;
            _decorationRoot = discovered;
            root = discovered;
        }

        var status = await GitProcess.RunAsync(root, GitCommands.StatusArgs, TimeSpan.FromSeconds(30), token);
        if (!status.Success || status.Output.Contains("[Output truncated]", StringComparison.Ordinal))
            return;
        var snapshot = GitStatusParser.Parse(status.Output);
        ApplyFileDecorations(root, snapshot.Changes);
    }

    private static string ContextSignature(GitStatusSnapshot? snapshot) =>
        snapshot is null
            ? string.Empty
            : $"{snapshot.Branch}|{snapshot.Ahead}|{snapshot.Behind}|{snapshot.Changes.Count}|{snapshot.Changes.Count(change => change.IsStaged)}|{snapshot.Changes.Count(change => change.IsUnstaged)}";

    private async Task RefreshRepositoryCoreAsync(bool fromPoll)
    {
        var token = _lifetime?.Token ?? CancellationToken.None;
        try
        {
            var candidate = GetWorkspaceCandidate();
            if (candidate is null)
            {
                ClearRepositoryState();
                UpdatePanel();
                SetStatus("Open a folder or file to start.", fromPoll);
                return;
            }

            string repository;
            if (_repositoryRoot is not null
                && string.Equals(_cachedCandidate, candidate, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(_repositoryRoot))
            {
                repository = _repositoryRoot;
                if (_repository is null)
                {
                    _repository = await GitRepository.DiscoverAsync(candidate, token);
                    _gitDirectory = _repository?.GitDirectory ?? Path.Combine(repository, ".git");
                }
            }
            else
            {
                _repository = null;
                _gitDirectory = null;
                var rootResult = await GitProcess.RunAsync(candidate, ["rev-parse", "--show-toplevel"], TimeSpan.FromSeconds(10), token);
                if (!rootResult.Success)
                {
                    var notRepository = rootResult.Error.Contains("not a git repository", StringComparison.OrdinalIgnoreCase);
                    var message = notRepository ? "No Git repository found in this folder or its parents." : FormatGitError(rootResult);
                    ClearRepositoryState(notRepository ? null : message);
                    UpdatePanel();
                    SetStatus(message, fromPoll);
                    return;
                }
                repository = rootResult.Output.Trim();
                if (!Directory.Exists(repository))
                {
                    ClearRepositoryState("The Git repository path is no longer available.");
                    UpdatePanel();
                    SetStatus("The Git repository path is no longer available.", fromPoll);
                    return;
                }
                _cachedCandidate = candidate;
                _forceFullRefresh = true;
                _repository = await GitRepository.DiscoverAsync(candidate, token);
                _gitDirectory = _repository?.GitDirectory ?? Path.Combine(repository, ".git");
            }

            var status = await GitProcess.RunAsync(repository, GitCommands.StatusArgs, TimeSpan.FromSeconds(30), token);
            if (!status.Success || status.Output.Contains("[Output truncated]", StringComparison.Ordinal))
            {
                _repositoryRoot = repository;
                _repositoryProblem = null;
                _snapshot = null;
                _branchName = null;
                _upstreamStatus = string.Empty;
                _changes = [];
                _remotes = [];
                _commits = [];
                _stashCount = 0;
                _hasRemote = false;
                _hasHead = false;
                _lastOid = null;
                ApplyFileDecorations(null, []);
                UpdatePanel();
                SetStatus(status.Success ? "Too many changes to display." : FormatGitError(status), fromPoll);
                _window?.RefreshQuickAccessHintsAfterContextChange();
                return;
            }

            var snapshot = GitStatusParser.Parse(status.Output);

            var full = _forceFullRefresh
                       || !string.Equals(_repositoryRoot, repository, StringComparison.Ordinal)
                       || !string.Equals(snapshot.Oid, _lastOid, StringComparison.Ordinal)
                       || DateTime.UtcNow - _lastFullRefreshUtc > TimeSpan.FromSeconds(60);
            if (full)
            {
                var remotesTask = GitProcess.RunAsync(repository, GitCommands.Remotes, TimeSpan.FromSeconds(10), token);
                var stashTask = GitProcess.RunAsync(repository, GitCommands.StashList, TimeSpan.FromSeconds(10), token);
                var logTask = snapshot.HasCommits
                    ? GitProcess.RunAsync(repository, GitCommands.Log(CommitHistoryCount), TimeSpan.FromSeconds(15), token)
                    : Task.FromResult(new GitResult(0, string.Empty, string.Empty));
                await Task.WhenAll(new Task[] { remotesTask, stashTask, logTask });
                var remotes = await remotesTask;
                var stash = await stashTask;
                var log = await logTask;
                _remotes = remotes.Success ? GitCommands.ParseRemotes(remotes.Output) : [];
                _stashCount = stash.Success ? GitCommands.CountLines(stash.Output) : 0;
                _commits = log.Success ? GitCommands.ParseLog(log.Output) : [];
                _lastOid = snapshot.Oid;
                _lastFullRefreshUtc = DateTime.UtcNow;
                _forceFullRefresh = false;
            }

            var previousOperation = _operationState;
            var previousContextSignature = ContextSignature(_snapshot);
            _operationState = GitOperationState.Detect(_gitDirectory ?? Path.Combine(repository, ".git"));
            _repositoryRoot = repository;
            _repositoryProblem = null;
            _snapshot = snapshot;
            _hasRemote = _remotes.Count > 0;
            _branchName = snapshot.Branch;
            _upstreamStatus = snapshot.UpstreamSummary;
            _changes = snapshot.Changes.ToList();
            ApplyFileDecorations(repository, _changes);
            _hasHead = snapshot.HasCommits;
            if (!string.Equals(previousContextSignature, ContextSignature(snapshot), StringComparison.Ordinal))
                _window?.RefreshQuickAccessHintsAfterContextChange();
            if (_repository is not null && !string.Equals(_templateLoadedFor, repository, StringComparison.Ordinal))
            {
                _templateLoadedFor = repository;
                try
                {
                    var template = await _repository.GetCommitTemplateAsync(token);
                    if (!string.IsNullOrWhiteSpace(template))
                    {
                        if (string.IsNullOrWhiteSpace(_commitMessageDraft) && _commitMessage is null or { Text.Length: 0 })
                            _commitMessageDraft = template;
                        if (_commitMessage is not null && string.IsNullOrWhiteSpace(_commitMessage.Text))
                            _commitMessage.Text = template;
                    }
                }
                catch (OperationCanceledException) { }
            }
            if (_activeView != GitViewTab.Changes && (full || !_viewDataLoaded || previousOperation.Kind != _operationState.Kind || !string.Equals(previousOperation.Detail, _operationState.Detail, StringComparison.Ordinal)))
                await LoadActiveViewDataAsync(token);
            UpdatePanel();

            if (!_operationRunning && (!fromPoll || _statusFromPoll))
            {
                var conflicts = _changes.Count(c => c.IsConflicted);
                var summary = _changes.Count == 0
                    ? "Working tree clean."
                    : conflicts > 0
                        ? $"{_changes.Count} changed file(s), {conflicts} with merge conflicts."
                        : $"{_changes.Count} changed file(s).";
                SetStatus(summary, fromPoll: true);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetStatus($"Git status failed: {ex.Message}", fromPoll);
        }
    }

    private async Task InitializeRepositoryAsync()
    {
        var candidate = GetWorkspaceCandidate();
        if (candidate is null) return;
        await RunGitOperationAsync(["init"], "Initialized a Git repository.", candidate);
    }

    private static bool IsNetworkCommand(IReadOnlyList<string> arguments)
        => arguments.Count > 0 && arguments[0] is "fetch" or "pull" or "push" or "clone";

    internal async Task<IReadOnlyList<GitBranch>> LoadBranchesForPaletteAsync()
    {
        var candidate = GetWorkspaceCandidate();
        if (candidate is null) return [];
        var rootResult = await GitProcess.RunAsync(candidate, ["rev-parse", "--show-toplevel"], TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
        if (!rootResult.Success) return [];
        var root = rootResult.Output.Trim().TrimEnd('\n').Trim();
        if (root.Length == 0) root = candidate;
        var result = await GitProcess.RunAsync(root, GitCommands.BranchList, TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);
        return result.Success ? GitCommands.ParseBranches(result.Output) : [];
    }

    internal Task SwitchGitBranchAsync(GitBranch branch)
    {
        _window?.RecordPassiveAction(QuickActionIdentity.GitBranchCommandId(branch.Name));
        return RunGitOperationAsync(GitCommands.SwitchTo(branch), $"Checked out {branch.Name}.");
    }

    internal Task RefreshFromHostAsync()
    {
        _forceFullRefresh = true;
        return RefreshRepositoryAsync();
    }

    internal Task FetchFromHostAsync() =>
        RunGitOperationAsync(["fetch", "--prune"], "Fetched from remote.");

    internal Task PullFromHostAsync() =>
        RunGitOperationAsync(["pull", "--ff-only"], "Pulled changes.");

    internal Task PushFromHostAsync() => PushAsync();

    internal Task StashFromHostAsync() => StashAsync();

    internal Task PopStashFromHostAsync() => PopStashAsync();

    internal Task UndoLastCommitFromHostAsync() => UndoLastCommitAsync();

    internal Task ToggleAmendFromHostAsync() => ToggleAmendAsync();

    internal async Task CommitFromHostAsync() => await CommitAsync();

    internal async Task<string?> CommitFromPaletteAsync(string message)
    {
        if (_operationRunning) return "Another Git operation is still running.";
        if (_repository is null) return "No Git repository is open.";
        return await CommitAsync(message);
    }

    private GitChange? FindChange(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || _repositoryRoot is null) return null;
        return _changes.FirstOrDefault(change =>
            FileSystemPaths.Equals(Path.GetFullPath(Path.Combine(_repositoryRoot, change.Path)), filePath));
    }

    internal bool CanStageFile(string? filePath) => FindChange(filePath) is { IsUnstaged: true };

    internal bool CanUnstageFile(string? filePath) => FindChange(filePath) is { IsStaged: true };

    internal Task StageCurrentFileFromHostAsync() =>
        FindChange(_window?.ActiveFilePath) is { IsUnstaged: true } change ? StageChangeFromViewAsync(change, true) : Task.CompletedTask;

    internal Task UnstageCurrentFileFromHostAsync() =>
        FindChange(_window?.ActiveFilePath) is { IsStaged: true } change ? StageChangeFromViewAsync(change, false) : Task.CompletedTask;

    internal bool CanOperationContinue => _operationState is { IsActive: true, CanContinue: true };

    internal bool CanOperationSkip => _operationState is { IsActive: true, CanSkip: true };

    internal bool CanOperationAbort => _operationState is { IsActive: true, CanAbort: true };

    internal Task ContinueOperationFromHostAsync() =>
        CanOperationContinue ? ContinueOperationFromViewAsync(_operationState.Kind) : Task.CompletedTask;

    internal Task SkipOperationFromHostAsync() =>
        CanOperationSkip ? SkipOperationFromViewAsync(_operationState.Kind) : Task.CompletedTask;

    internal Task AbortOperationFromHostAsync() =>
        CanOperationAbort ? AbortOperationFromViewAsync(_operationState.Kind, confirm: true) : Task.CompletedTask;

    internal async Task<string?> CreateBranchFromPaletteAsync(string name)
    {
        if (_operationRunning) return "Another Git operation is still running.";
        if (_repository is null) return "No Git repository is open.";
        var created = await RunRepositoryOperationAsync(ct => _repository!.BranchCreateAsync(name, null, true, ct), $"Created branch {name}.", "Create Branch Error");
        return created ? null : _lastOperationError.Length > 0 ? _lastOperationError : "The branch was not created.";
    }

    internal async Task<string?> StashFromPaletteAsync(string message)
    {
        if (_operationRunning) return "Another Git operation is still running.";
        if (_repository is null) return "No Git repository is open.";
        if (_changes.Count == 0) return "There are no changes to stash.";
        var options = new GitStashOptions(Message: message, IncludeUntracked: true);
        var stashed = await RunRepositoryOperationAsync(ct => _repository!.StashPushAsync(options, ct), "Changes stashed.", "Stash Error");
        return stashed ? null : _lastOperationError.Length > 0 ? _lastOperationError : "The changes were not stashed.";
    }

    internal Task StageAllFromHostAsync() =>
        _changes.Count > 0 ? RunGitOperationAsync(GitCommands.StageAll(), "All changes staged.") : Task.CompletedTask;

    internal Task UnstageAllFromHostAsync() =>
        _changes.Count > 0 ? RunGitOperationAsync(GitCommands.UnstageAll(_hasHead), "All changes unstaged.") : Task.CompletedTask;

    internal Task DiscardAllFromHostAsync() => DiscardAllAsync();

    private Task RunGitOperationAsync(IReadOnlyList<string> arguments, string successMessage, string? workingDirectory = null)
        => RunGitSequenceAsync([arguments], successMessage, workingDirectory);

    private async Task RunGitSequenceAsync(IReadOnlyList<IReadOnlyList<string>> commands, string successMessage, string? workingDirectory = null)
    {
        if (_operationRunning)
        {
            SetStatus("Another Git operation is still running…");
            return;
        }
        var directory = workingDirectory ?? _repositoryRoot;
        if (string.IsNullOrWhiteSpace(directory))
        {
            SetStatus("No Git repository is open.");
            return;
        }

        var network = commands.Any(IsNetworkCommand);
        _operationRunning = true;
        _operationIsNetwork = network;
        _lastOperationSucceeded = false;
        _lastOperationError = string.Empty;
        if (!network) SetOperationBusy(true);
        ApplyControlStates();
        SetStatus(network ? "Working…  (Cancel to abort)" : "Working…");
        var operationStatus = string.Empty;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime?.Token ?? CancellationToken.None);
        _operationCts = cts;
        try
        {
            var failed = false;
            foreach (var command in commands)
            {
                var timeout = IsNetworkCommand(command) ? TimeSpan.FromMinutes(10.0) : TimeSpan.FromSeconds(90);
                var result = await GitProcess.RunAsync(directory, command, timeout, cts.Token);
                if (result.Success) continue;
                var errorInfo = GitErrorClassifier.Classify(result);
                operationStatus = string.IsNullOrWhiteSpace(errorInfo.Guidance) ? errorInfo.Message : errorInfo.Message + " " + errorInfo.Guidance;
                _lastOperationError = operationStatus;
                failed = true;
                break;
            }
            if (!failed)
            {
                _lastOperationSucceeded = true;
                operationStatus = successMessage;
                if (_statusLabel is { } pulseTarget)
                    AnimationKit.PulseAccent(pulseTarget, 520);
            }
        }
        catch (OperationCanceledException)
        {
            operationStatus = _lifetime?.IsCancellationRequested == true ? string.Empty : RegionalSpelling.Cancelled + ".";
        }
        catch (Exception ex) { operationStatus = $"Git operation failed: {ex.Message}"; }
        finally
        {
            _operationRunning = false;
            _operationIsNetwork = false;
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            _forceFullRefresh = true;
            _lastSignature = string.Empty;
            await RefreshRepositoryAsync();
            SetOperationBusy(false);
            ApplyControlStates();
            if (!string.IsNullOrWhiteSpace(operationStatus)) SetStatus(operationStatus);
        }
    }

    private Task CancelOperationAsync()
    {
        try { _operationCts?.Cancel(); } catch { }
        return Task.CompletedTask;
    }

    private Task ToggleActionsAsync()
    {
        _actionsExpanded = !_actionsExpanded;
        _lastSignature = string.Empty;
        RefreshPanelContent();
        return Task.CompletedTask;
    }

    private async Task PushAsync()
    {
        _window?.RecordPassiveAction("cmd.git-push");
        var arguments = GitCommands.Push(_snapshot, _remotes);
        var publishing = arguments.Count > 1;
        await RunGitOperationAsync(arguments, publishing ? "Branch published." : "Pushed changes.");
    }

    private async Task StashAsync()
    {
        if (_changes.Count == 0)
        {
            SetStatus("There are no changes to stash.");
            return;
        }
        _window?.RecordPassiveAction("cmd.git-stash");
        await RunGitOperationAsync(GitCommands.StashPush, "Changes stashed.");
    }

    private Task PopStashAsync()
    {
        _window?.RecordPassiveAction("cmd.git-pop-stash");
        return RunGitOperationAsync(GitCommands.StashPop, "Stash applied.");
    }

    private Task UndoLastCommitAsync()
    {
        _window?.RecordPassiveAction("cmd.git-undo-last-commit");
        return RunGitOperationAsync(GitCommands.UndoLastCommit, "Last commit undone. Its changes are staged.");
    }

    private async Task ToggleAmendAsync()
    {
        if (_operationRunning || _repositoryRoot is null) return;
        if (!_amend && !_hasHead)
        {
            SetStatus("There is no commit to amend yet.");
            return;
        }
        _amend = !_amend;
        if (!_amend) _amendMessageOnly = false;
        _window?.RecordPassiveAction(_amend ? "cmd.git-amend" : "cmd.git-commit");
        if (_amend && string.IsNullOrWhiteSpace(_commitMessage?.Text))
        {
            try
            {
                var token = _lifetime?.Token ?? CancellationToken.None;
                var last = await GitProcess.RunAsync(_repositoryRoot, GitCommands.LastCommitMessage, TimeSpan.FromSeconds(10), token);
                if (last.Success && _commitMessage is not null && string.IsNullOrWhiteSpace(_commitMessage.Text))
                    _commitMessage.Text = last.Output.Trim();
            }
            catch (OperationCanceledException) { }
        }
        _lastSignature = string.Empty;
        ApplyControlStates();
    }

    private async Task<string?> CommitAsync(string? messageOverride = null)
    {
        if (_operationRunning)
        {
            const string busy = "Another Git operation is still running.";
            SetStatus(busy);
            return busy;
        }
        if (_repository is null)
        {
            const string unavailable = "No Git repository is open.";
            SetStatus(unavailable);
            return unavailable;
        }
        _lastOperationSucceeded = false;
        _lastOperationError = string.Empty;
        if (_changes.Any(c => c.IsConflicted))
        {
            const string conflicts = "Resolve the merge conflicts (and stage the resolved files) before committing.";
            SetStatus(conflicts);
            return conflicts;
        }
        var message = messageOverride ?? _commitMessage?.Text ?? string.Empty;
        if (messageOverride is not null)
        {
            _commitMessageDraft = messageOverride;
            if (_commitMessage is not null) _commitMessage.Text = messageOverride;
        }
        var amend = _amend;
        var amendMessageOnly = amend && _amendMessageOnly;
        var allowEmpty = _allowEmptyCommit;
        if (!amend && string.IsNullOrWhiteSpace(message))
        {
            const string missingMessage = "Enter a commit message first.";
            SetStatus(missingMessage);
            _commitMessage?.Focus();
            return missingMessage;
        }
        if (!amendMessageOnly && !_changes.Any(c => c.IsStaged) && !(allowEmpty && !amend))
        {
            const string nothingStaged = "Stage some changes first.";
            SetStatus(nothingStaged);
            return nothingStaged;
        }
        if (amend && !_hasHead)
        {
            const string nothingToAmend = "There is no commit to amend yet.";
            SetStatus(nothingToAmend);
            return nothingToAmend;
        }
        _window?.RecordPassiveAction("cmd.git-commit");
        var options = new GitCommitOptions(amend, amendMessageOnly, allowEmpty, _signCommit);
        await RunRepositoryOperationAsync(ct => _repository!.CommitAsync(message, options, ct), amend ? "Commit amended." : "Commit created.", "Commit Error");
        if (_lastOperationSucceeded)
        {
            _commitMessageDraft = string.Empty;
            if (_commitMessage is not null) _commitMessage.Text = string.Empty;
            if (_amendMessageOnly && _amendMessageOnlyCheck is not null) _amendMessageOnlyCheck.IsChecked = false;
            _amendMessageOnly = false;
            if (amend)
            {
                _amend = false;
                _lastSignature = string.Empty;
                ApplyControlStates();
            }
            return null;
        }
        return _lastOperationError.Length > 0 ? _lastOperationError : "Commit failed.";
    }

    private async Task DiscardChangeAsync(GitChange change)
    {
        if (_window is null || change.IsUntracked) return;
        var confirmed = await ShowConfirmationAsync(
            "Discard Changes",
            $"Discard the unstaged changes to '{change.Path}'? This cannot be undone.",
            "Discard");
        if (confirmed)
        {
            _window?.RecordPassiveAction("cmd.git-discard");
            await RunGitOperationAsync(GitCommands.DiscardTracked(change), "Unstaged changes discarded.");
        }
    }

    private async Task DeleteUntrackedAsync(GitChange change)
    {
        if (_window is null || !change.IsUntracked) return;
        var confirmed = await ShowConfirmationAsync(
            "Delete Untracked File",
            $"Permanently delete '{change.Path}'? It is not tracked by Git, so this cannot be undone.",
            "Delete");
        if (confirmed)
        {
            _window?.RecordPassiveAction("cmd.git-delete-untracked");
            await RunGitOperationAsync(GitCommands.DeleteUntracked([change.Path]), "Untracked file deleted.");
        }
    }

    private async Task DiscardAllAsync()
    {
        if (_window is null || _operationRunning) return;
        var unstaged = _changes.Where(c => c.IsUnstaged && !c.IsConflicted).ToList();
        if (unstaged.Count == 0)
        {
            SetStatus("There are no unstaged changes to discard.");
            return;
        }
        var tracked = unstaged.Where(c => !c.IsUntracked).ToList();
        var untracked = unstaged.Where(c => c.IsUntracked).Select(c => c.Path).ToList();
        var parts = new List<string>();
        if (tracked.Count > 0) parts.Add($"restore {tracked.Count} modified or deleted file(s)");
        if (untracked.Count > 0) parts.Add($"permanently delete {untracked.Count} untracked file(s)");
        var confirmed = await ShowConfirmationAsync(
            "Discard All Changes",
            $"This will {string.Join(" and ", parts)}. Staged changes are kept. This cannot be undone.",
            "Discard All");
        if (!confirmed) return;
        _window?.RecordPassiveAction("cmd.git-discard-all");

        var commands = new List<IReadOnlyList<string>>();
        foreach (var batch in GitCommands.Chunk(tracked.SelectMany(c => c.Pathspecs).Distinct().ToList(), 100))
            commands.Add(["restore", "--worktree", "--", .. batch]);
        foreach (var batch in GitCommands.Chunk(untracked, 100))
            commands.Add(GitCommands.DeleteUntracked(batch));
        await RunGitSequenceAsync(commands, "Discarded all unstaged changes.");
    }

    private async Task<bool> ShowConfirmationAsync(string title, string message, string confirmText)
    {
        var result = await ShowFormDialogAsync(title, message, [], confirmText, KodoIcons.Trash, danger: true);
        return result is not null;
    }

    private string BuildCommitMessagePlaceholder()
    {
        var shortcut = _window?.ShortcutDisplayText("GitCommit") ?? string.Empty;
        return shortcut.Length > 0 ? $"Message ({shortcut} to commit)" : "Message";
    }

    internal void RefreshKeybindDisplay()
    {
        if (_commitMessage is not null)
            _commitMessage.PlaceholderText = BuildCommitMessagePlaceholder();
    }

    private void CommitMessage_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_window?.MatchesKeybind(e, "GitCommit", record: false) == true)
        {
            _ = CommitAsync();
            e.Handled = true;
        }
    }

    private void CommitButton_OnClick(object? sender, RoutedEventArgs e) => _ = CommitAsync();

    private void BranchButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _window?.RecordPassiveAction("cmd.git-switch-branch");
        _window?.OpenBranchPalette();
    }

    private sealed class GitDiffLineColorizer : DocumentColorizingTransformer
    {
        private static readonly IBrush AddedLineBrush = new SolidColorBrush(KodoDesignTokens.SuccessColor, 0.18);
        private static readonly IBrush RemovedLineBrush = new SolidColorBrush(KodoDesignTokens.DangerColor, 0.18);
        private static readonly IBrush HunkBrush = KodoDesignTokens.ChangedHunkBrush;
        private static readonly IBrush MetaBrush = KodoDesignTokens.ChangedMetaBrush;

        protected override void ColorizeLine(DocumentLine line)
        {
            if (line.Length == 0) return;
            try
            {
                var document = CurrentContext.Document;
                var text = document.GetText(line.Offset, line.Length);
                var kind = Classify(document, line, text);
                IBrush? background = kind switch
                {
                    DiffLineKind.Added => AddedLineBrush,
                    DiffLineKind.Removed => RemovedLineBrush,
                    _ => null
                };
                IBrush? foreground = kind switch
                {
                    DiffLineKind.Hunk => HunkBrush,
                    DiffLineKind.FileHeader or DiffLineKind.Meta => MetaBrush,
                    _ => null
                };
                if (background is null && foreground is null) return;

                ChangeLinePart(line.Offset, line.EndOffset, element =>
                {
                    var properties = element.TextRunProperties.Clone();
                    if (background is not null) properties.SetBackgroundBrush(background);
                    if (foreground is not null) properties.SetForegroundBrush(foreground);
                    VisualLineElementAccess.SetTextRunProperties(element, properties);
                });
            }
            catch
            {
            }
        }

        private static DiffLineKind Classify(AvaloniaEdit.Document.TextDocument document, DocumentLine line, string text)
        {
            if (!text.StartsWith("--- ", StringComparison.Ordinal) && !text.StartsWith("+++ ", StringComparison.Ordinal))
                return GitDiffClassifier.Classify(text, null, null);
            try
            {
                var previous = line.LineNumber > 1 ? document.GetLineByNumber(line.LineNumber - 1) : null;
                var next = line.LineNumber < document.LineCount ? document.GetLineByNumber(line.LineNumber + 1) : null;
                var previousText = previous is null ? null : document.GetText(previous.Offset, previous.Length);
                var nextText = next is null ? null : document.GetText(next.Offset, next.Length);
                return GitDiffClassifier.Classify(text, previousText, nextText);
            }
            catch
            {
                return GitDiffClassifier.ClassifyWithoutNeighbours(text);
            }
        }
    }

    private static string NullDevice => OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    private async Task ShowDiffAsync(GitChange change, bool staged)
    {
        if (_window is null || _repositoryRoot is null) return;
        if (change.IsConflicted)
        {
            await OpenWorkingFileAsync(change);
            return;
        }
        _window.RecordPassiveAction("cmd.git-view-diff");
        var request = ++_diffRequest;
        var result = await GitProcess.RunAsync(_repositoryRoot, GitCommands.DiffArgs(change, staged, NullDevice), TimeSpan.FromSeconds(20), _lifetime?.Token ?? CancellationToken.None);
        if (request != _diffRequest || _window is null) return;
        var content = result.ExitCode is 0 or 1
            ? string.IsNullOrWhiteSpace(result.Output) ? "No textual diff is available for this file." : result.Output
            : FormatGitError(result);
        var sourcePath = Path.GetFullPath(Path.Combine(_repositoryRoot, change.Path));
        await OpenDiffPreviewAsync(
            $"diff|{change.Path}|{(staged ? "staged" : "working")}",
            Path.GetExtension(change.Path),
            change.Path,
            $"{change.Path} ({(staged ? "Staged" : "Working Tree")})",
            content,
            sourcePath: sourcePath,
            workspacePath: _repositoryRoot);
    }

    private async Task ShowCommitAsync(GitCommit commit)
    {
        if (_window is null || _repositoryRoot is null) return;
        _window.RecordPassiveAction("cmd.git-view-commit");
        var request = ++_commitRequest;
        string content;
        if (_repository is not null)
        {
            try
            {
                content = await _repository.GetCommitPatchAsync(commit.Hash, _lifetime?.Token ?? CancellationToken.None);
            }
            catch (GitCommandException ex)
            {
                content = ex.Message + Environment.NewLine + Environment.NewLine + ex.Error.Guidance;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        else
        {
            var result = await GitProcess.RunAsync(_repositoryRoot, GitCommands.ShowCommit(commit.Hash), TimeSpan.FromSeconds(30), _lifetime?.Token ?? CancellationToken.None);
            content = result.Success ? result.Output : FormatGitError(result);
        }
        if (request != _commitRequest || _window is null) return;
        if (string.IsNullOrWhiteSpace(content)) content = "This commit has no changes to show.";
        await OpenDiffPreviewAsync(
            $"commit|{commit.Hash}",
            ".diff",
            $"commit-{commit.ShortHash}",
            $"Commit {commit.ShortHash}",
            content,
            workspacePath: _repositoryRoot);
    }

    private async Task OpenDiffPreviewAsync(string key, string? extension, string? nameHint, string displayName, string content, string? sourcePath = null, string? workspacePath = null)
    {
        var previewPath = GetPreviewPath(key, extension, nameHint);
        _diffPreviewNames[previewPath] = displayName;
        if (!string.IsNullOrWhiteSpace(sourcePath)) _diffPreviewSources[previewPath] = sourcePath;
        else if (!string.IsNullOrWhiteSpace(workspacePath)) _diffPreviewSources[previewPath] = workspacePath;
        else if (_repositoryRoot is not null) _diffPreviewSources[previewPath] = _repositoryRoot;
        await OpenPreviewAsync(previewPath, content);
    }

    private async Task OpenPreviewAsync(string previewPath, string content)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(previewPath)!);
            await File.WriteAllTextAsync(previewPath, content, new UTF8Encoding(false), _lifetime?.Token ?? CancellationToken.None);
            await Dispatcher.UIThread.InvokeAsync(async () => await OpenDiffPreviewInEditorAsync(previewPath));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetStatus($"Couldn't open preview: {ex.Message}");
        }
    }

    private async Task OpenWorkingFileAsync(GitChange change)
    {
        if (_window is null || _repositoryRoot is null) return;
        var path = Path.GetFullPath(Path.Combine(_repositoryRoot, change.Path));
        if (!File.Exists(path))
        {
            SetStatus($"'{change.Path}' no longer exists on disk.");
            return;
        }
        try
        {
            await _window.OpenFileFromPathAsync(path);
            _window.ShowEditorPage();
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't open file: {ex.Message}");
        }
    }

    private string GetPreviewPath(string key, string? extension, string? nameHint)
    {
        if (_diffPreviewPaths.TryGetValue(key, out var existing)) return existing;
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        if (string.IsNullOrWhiteSpace(extension)) extension = ".diff";
        var name = SanitizePreviewName(nameHint);
        var path = Path.Combine(Path.GetTempPath(), "Kodo", "GitDiffPreviews", $"{name}-{id}{extension}");
        _diffPreviewPaths[key] = path;
        return path;
    }

    private static string SanitizePreviewName(string? value)
    {
        var name = Path.GetFileNameWithoutExtension(value ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name)) return "git-preview";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '-' : c).ToArray();
        var clean = new string(chars).Trim('-');
        if (clean.Length == 0) return "git-preview";
        return clean[..Math.Min(clean.Length, 48)];
    }

    private string GetPreviewTitle(string path)
        => _diffPreviewNames.TryGetValue(path, out var title) && !string.IsNullOrWhiteSpace(title) ? title : Path.GetFileName(path);

    private async Task OpenDiffPreviewInEditorAsync(string path)
    {
        if (_window is null) return;
        _window.RegisterDiffPreviewFile(path);
        var freshContent = await File.ReadAllTextAsync(path, _lifetime?.Token ?? CancellationToken.None);
        var existingTab = _window.OpenTabs.FirstOrDefault(tab => string.Equals(tab.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existingTab is not null)
        {
            var isDisplayedInActiveEditor = ReferenceEquals(_window.ActiveEditorTab, existingTab) &&
                existingTab.Document is not null &&
                ReferenceEquals(_window.EditorTextBox?.Document, existingTab.Document);
            existingTab.Content = freshContent;
            existingTab.Document = null;
            existingTab.IsDirty = false;
            if (isDisplayedInActiveEditor)
            {
                _window.SetEditorContent(freshContent);
                _window.UpdateCurrentDocumentPresentation();
            }
            else
            {
                _window.ActivateTab(existingTab, preserveOtherPaneMembership: true);
            }
        }
        else
        {
            await _window.OpenFileFromPathAsync(path);
            existingTab = _window.OpenTabs.FirstOrDefault(tab => string.Equals(tab.Path, path, StringComparison.OrdinalIgnoreCase));
        }
        existingTab?.SetDisplayName(GetPreviewTitle(path));
        UpdateDiffEditorState();
        _window.ShowEditorPage();
    }

    private void UpdateDiffEditorState()
    {
        if (_window is null) return;
        UpdateDiffEditorStateForEditor(_window.PrimaryPaneEditor, visible: true);
        UpdateDiffEditorStateForEditor(_window.SecondaryPaneEditor, visible: _window.IsSplitScreenVisible);
        var activePath = _window.ActiveEditorTab?.Path;
        if (activePath is not null && _window.IsDiffPreviewFile(activePath))
        {
            var sourceFile = _diffPreviewSources.TryGetValue(activePath, out var source) && File.Exists(source) ? source : null;
            _window.SetDiffPreviewState(true, sourceFile);
        }
        else
        {
            _window.SetDiffPreviewState(false, null);
        }
    }

    private void UpdateDiffEditorStateForEditor(TextEditor? editor, bool visible)
    {
        if (editor is null || _window is null) return;
        var tab = _window.GetActiveTabForPaneEditor(editor);
        var path = tab?.Path;
        var isDiff = visible && path is not null && tab?.Document is not null &&
            ReferenceEquals(editor.Document, tab.Document) &&
            _window.IsDiffPreviewFile(path);
        if (isDiff)
        {
            _window.ClearDiffPreviewDiagnosticsForEditor(editor);
            if (!_readOnlyBeforeDiff.ContainsKey(editor))
                _readOnlyBeforeDiff[editor] = editor.IsReadOnly;
            editor.IsReadOnly = true;
            if (!_diffColorizers.TryGetValue(editor, out var colorizer))
            {
                colorizer = new GitDiffLineColorizer();
                editor.TextArea.TextView.LineTransformers.Add(colorizer);
                _diffColorizers[editor] = colorizer;
            }
            editor.SyntaxHighlighting = _window.GetSyntaxHighlightingForPath(path!);
            if (editor.TextArea?.TextView is { } view)
            {
                view.InvalidateLayer(KnownLayer.Text);
                view.Redraw();
            }
            return;
        }
        DetachDiffColorizer(editor);
        if (_readOnlyBeforeDiff.Remove(editor, out var wasReadOnly))
            editor.IsReadOnly = wasReadOnly;
    }

    private void DetachDiffColorizer(TextEditor editor)
    {
        if (!_diffColorizers.Remove(editor, out var colorizer)) return;
        editor.TextArea.TextView.LineTransformers.Remove(colorizer);
        editor.TextArea?.TextView?.InvalidateLayer(KnownLayer.Text);
    }

    private void RestoreEditorAfterDiff()
    {
        foreach (var editor in _diffColorizers.Keys.ToList())
            DetachDiffColorizer(editor);
        foreach (var pair in _readOnlyBeforeDiff.ToList())
        {
            pair.Key.IsReadOnly = pair.Value;
            pair.Key.TextArea?.TextView?.InvalidateLayer(KnownLayer.Text);
        }
        _readOnlyBeforeDiff.Clear();
    }

    private Button CreateSmallButton(string glyph, string tip, Func<Task> action, List<IDisposable>? themeSyncs = null, string foregroundBrush = "MutedTextBrush")
    {
        var button = new Button
        {
            Content = BuildGlyphImage(glyph, foregroundBrush, 15),
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Cursor = HandCursor,
            CornerRadius = KodoDesignTokens.CompactRadius,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => AnimationKit.PulseAccent(button, 320);
        button.Click += async (_, _) => await action();
        TrackQuietButton(button, themeSyncs ?? _dynamicThemeSyncs, foregroundBrush);
        return button;
    }

    private Button CreateTextButton(
        string? glyph,
        string text,
        string tip,
        Func<Task> action,
        List<IDisposable>? themeSyncs = null,
        string backgroundBrush = "ButtonBrush",
        string foregroundBrush = "PrimaryTextBrush")
    {
        var button = new Button
        {
            Content = glyph is null
                ? text
                : BuildGlyphText(glyph, text, 12, null, foregroundBrush),
            Padding = new Thickness(12, 8),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Cursor = HandCursor,
            CornerRadius = KodoDesignTokens.ControlRadius,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => AnimationKit.PulseAccent(button, 320);
        button.Click += async (_, _) => await action();
        TrackButton(button, themeSyncs ?? _dynamicThemeSyncs, backgroundBrush, foregroundBrush);
        return button;
    }

    private void TrackButton(Button button, List<IDisposable> collection, string backgroundBrush = "ButtonBrush", string foregroundBrush = "PrimaryTextBrush")
    {
        if (_window is null) return;
        button.BorderThickness = new Thickness(1);
        TrackTheme(button, Button.BackgroundProperty, backgroundBrush, collection);
        TrackTheme(button, Button.BorderBrushProperty, "SurfaceBorderBrush", collection);
        TrackTheme(button, Button.ForegroundProperty, foregroundBrush, collection);
        button.PointerEntered += (_, _) => button.Background = backgroundBrush == "ButtonBrush"
            ? GetWindowBrush("ButtonHoverBrush")
            : GetWindowBrush(backgroundBrush);
        button.PointerExited += (_, _) => button.Background = GetWindowBrush(backgroundBrush);
    }

    private void TrackQuietButton(Button button, List<IDisposable> collection, string foregroundBrush = "PrimaryTextBrush", bool selected = false)
    {
        if (_window is null) return;
        button.BorderThickness = new Thickness(0);
        button.BorderBrush = Brushes.Transparent;
        button.Background = selected ? GetWindowBrush("ButtonBrush") : Brushes.Transparent;
        TrackTheme(button, Button.ForegroundProperty, foregroundBrush, collection);
        if (selected)
            TrackTheme(button, Button.BackgroundProperty, "ButtonBrush", collection);
        button.PointerEntered += (_, _) => button.Background = GetWindowBrush("ButtonHoverBrush");
        button.PointerExited += (_, _) => button.Background = selected ? GetWindowBrush("ButtonBrush") : Brushes.Transparent;
    }

    private void TrackTheme(AvaloniaObject? target, AvaloniaProperty property, string brushName, List<IDisposable> collection)
    {
        if (target is null || _window is not { } window) return;
        collection.Add(ThemeBrushSync.Track(target, property, window, brushName, () => WindowBrush(window, brushName)));
    }

    private static void DisposeThemeSyncs(List<IDisposable> collection)
    {
        foreach (var subscription in collection)
        {
            try { subscription.Dispose(); } catch { }
        }
        collection.Clear();
    }

    private IBrush? GetWindowBrush(string name) => _window is null ? null : WindowBrush(_window, name);

    private static IBrush? WindowBrush(MainWindow window, string name) => name switch
    {
        "SidebarBrush" => window.SidebarBrush,
        "TopBarBrush" => window.TopBarBrush,
        "SurfaceBorderBrush" => window.SurfaceBorderBrush,
        "CardBrush" => window.CardBrush,
        "WindowBackgroundBrush" => window.WindowBackgroundBrush,
        "PrimaryTextBrush" => window.PrimaryTextBrush,
        "MutedTextBrush" => window.MutedTextBrush,
        "AccentBrush" => window.AccentBrush,
        "AccentForegroundBrush" => window.AccentForegroundBrush,
        "ButtonBrush" => window.ButtonBrush,
        "ButtonHoverBrush" => window.ButtonHoverBrush,
        "EditorBackgroundBrush" => window.EditorBackgroundBrush,
        "DangerBrush" => window.DangerBrush,
        "DangerForegroundBrush" => window.DangerForegroundBrush,
        "WarningBrush" => window.WarningBrush,
        "WarningSurfaceBrush" => window.WarningSurfaceBrush,
        "WarningBorderBrush" => window.WarningBorderBrush,
        _ => ThemeBrushSync.ReadBrush(window, name),
    };

    private static string GetStatusBrushName(char status) => status switch
    {
        'A' or '?' or 'R' or 'C' => "AccentBrush",
        'D' => "DangerBrush",
        'U' => "WarningBrush",
        _ => "MutedTextBrush"
    };

    private void SetStatus(string text, bool fromPoll = false)
    {
        _statusFromPoll = fromPoll;
        if (_statusLabel is null) return;
        _statusLabel.Text = text;
        ToolTip.SetTip(_statusLabel, text);
    }

    private static string FormatGitError(GitResult result)
    {
        var message = string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error;
        message = message.Trim();
        return string.IsNullOrWhiteSpace(message) ? $"Git exited with code {result.ExitCode}." : message;
    }

    private string? GetWorkspaceCandidate()
    {
        if (_window is null) return null;
        var folder = _window.WorkspaceFolderPath;
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)) return Path.GetFullPath(folder);
        var file = _window.ActiveEditorTab?.Path;
        if (file is not null && _diffPreviewSources.TryGetValue(file, out var sourcePath)) file = sourcePath;
        if (string.IsNullOrWhiteSpace(file) || _window.ActiveEditorTab?.IsUntitled == true) return null;
        try
        {
            if (Directory.Exists(file)) return Path.GetFullPath(file);
            if (File.Exists(file)) return Path.GetDirectoryName(Path.GetFullPath(file));
            var parent = Path.GetDirectoryName(Path.GetFullPath(file));
            return Directory.Exists(parent) ? parent : null;
        }
        catch { return null; }
    }

    private static Control? FindNamedControl(Visual root, string name)
    {
        try
        {
            return root.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == name);
        }
        catch { return null; }
    }

    private Window CreateDialogWindow(string title, double width, double? height = null)
    {
        var dialog = new Window
        {
            Title = title,
            Width = width,
            MinWidth = Math.Min(width, height is null ? 420 : 320),
            MaxWidth = 780,
            MinHeight = height is null ? 200 : Math.Min(height.Value, 220),
            MaxHeight = 720,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = GetWindowBrush("WindowBackgroundBrush") ?? GetWindowBrush("CardBrush")
        };
        if (height is { } fixedHeight) dialog.Height = fixedHeight;
        else dialog.SizeToContent = SizeToContent.Height;
        return dialog;
    }

    private Border CreateDialogSurface(Control content, List<IDisposable> themeSyncs)
    {
        var surface = DialogHeader.CreateSurface(
            content,
            GetWindowBrush("CardBrush") ?? Brushes.Transparent,
            GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent,
            KodoDesignTokens.DialogPadding,
            new Thickness(16));
        AnimationKit.PresetFade(surface, 14);
        surface.AttachedToVisualTree += (_, _) => AnimationKit.FadeIn(surface, 170, 14);
        TrackTheme(surface, Border.BackgroundProperty, "CardBrush", themeSyncs);
        TrackTheme(surface, Border.BorderBrushProperty, "SurfaceBorderBrush", themeSyncs);
        return surface;
    }

    private Control CreateDialogButton(
        string text,
        string tip,
        Func<Task> action,
        List<IDisposable> syncs,
        string backgroundBrush = "ButtonBrush",
        string foregroundBrush = "PrimaryTextBrush",
        string? borderBrush = null,
        bool isDefault = false)
    {
        var resolvedBorder = borderBrush ?? (backgroundBrush is "AccentBrush" or "DangerBrush" ? backgroundBrush : "SurfaceBorderBrush");
        var button = new Button
        {
            Content = text,
            Background = GetWindowBrush(backgroundBrush),
            BorderBrush = GetWindowBrush(resolvedBorder),
            BorderThickness = new Thickness(1),
            Foreground = GetWindowBrush(foregroundBrush),
            Padding = KodoDesignTokens.ButtonPadding,
            CornerRadius = KodoDesignTokens.ControlRadius,
            MinWidth = 86,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsDefault = isDefault
        };
        if (!string.IsNullOrWhiteSpace(tip)) ToolTip.SetTip(button, tip);
        button.Click += (_, _) => AnimationKit.Pulse(button, 0.42, 360);
        button.Click += async (_, _) => await action();
        TrackTheme(button, Button.BackgroundProperty, backgroundBrush, syncs);
        TrackTheme(button, Button.BorderBrushProperty, resolvedBorder, syncs);
        TrackTheme(button, Button.ForegroundProperty, foregroundBrush, syncs);
        return DialogHeader.WithDepth(button);
    }

    private void ShowFallbackWindow()
    {
        if (_window is null) return;
        if (_fallbackWindow is not null)
        {
            _fallbackWindow.Activate();
            return;
        }
        var fallback = CreateDialogWindow("Source Control", 360, 640);
        fallback.Content = CreateSourcePanel();
        _panelOpen = true;
        _fallbackWindow = fallback;
        SetOperationBusy(_operationRunning);
        SetActivitySelected(true);
        fallback.Closed += (_, _) =>
        {
            if (ReferenceEquals(_fallbackWindow, fallback)) _fallbackWindow = null;
            _panelOpen = false;
            ForgetPanelControls();
            SetActivitySelected(false);
            DisposeThemeSyncs(_fixedThemeSyncs);
            DisposeThemeSyncs(_dynamicThemeSyncs);
        };
        _lastSignature = string.Empty;
        fallback.Show(_window);
        _ = RefreshRepositoryAsync();
    }

    private void CloseAuxiliaryWindows()
    {
        try { _fallbackWindow?.Close(); } catch { }
        _fallbackWindow = null;
    }
}
