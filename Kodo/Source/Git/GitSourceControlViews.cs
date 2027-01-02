// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kodo;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitSourceControl;

internal sealed partial class GitSourceControlIntegration
{
    private enum GitViewTab { Changes, History, Branches, Stashes, Remotes, Tags, Worktrees, Command }

    private GitViewTab _activeView = GitViewTab.Changes;
    private StackPanel? _viewContent;
    private ScrollViewer? _viewScroll;
    private StackPanel? _commitPanel;
    private StackPanel? _operationBannerHost;
    private GitRepository? _repository;
    private string? _gitDirectory;
    private GitOperationState _operationState = GitOperationState.Idle;
    private int _viewRenderVersion;
    private bool _viewDataLoaded;
    private string? _viewError;
    private readonly List<Button> _tabButtons = [];
    private readonly Dictionary<GitViewTab, Button> _tabButtonMap = new();
    private readonly Dictionary<GitViewTab, TextBlock> _tabLabelMap = new();
    private readonly Dictionary<GitViewTab, Border> _tabUnderlineMap = new();

    private List<GitCommit> _historyCommits = [];
    private string _historySearch = string.Empty;
    private string _historyAuthor = string.Empty;
    private string _historyPath = string.Empty;
    private string _historyRevision = string.Empty;
    private string _historySince = string.Empty;
    private string _historyUntil = string.Empty;
    private bool _historyFollow;
    private bool _historyShowFilters;
    private int _historyLimit = 50;

    private List<GitBranch> _viewBranches = [];
    private List<GitStash> _viewStashes = [];
    private string? _selectedStashRef;
    private List<GitChangedFile> _stashFiles = [];
    private string _stashPatch = string.Empty;
    private bool _stashApplyIndex;
    private CheckBox? _allowEmptyCheck;
    private CheckBox? _amendMessageOnlyCheck;
    private CheckBox? _commitSignCheck;
    private Button? _fixupButton;
    private StackPanel? _commitOptionsPanel;
    private Button? _commitOptionsToggle;
    private bool _commitOptionsExpanded;
    private bool _allowEmptyCommit;
    private bool _amendMessageOnly;
    private bool _signCommit;
    private string? _templateLoadedFor;
    private List<GitRemote> _viewRemotes = [];
    private List<GitTag> _viewTags = [];
    private List<GitWorktree> _viewWorktrees = [];
    private List<GitSubmodule> _viewSubmodules = [];

    private string _commandInput = string.Empty;
    private string _commandDirectory = string.Empty;
    private string _commandOutput = string.Empty;
    private string _commandStatus = string.Empty;
    private bool _commandRunning;
    private string _lastOperationOutput = string.Empty;
    private CancellationTokenSource? _commandCts;
    private TextBox? _commandInputBox;
    private TextBox? _commandOutputBox;
    private TextBlock? _commandStatusLabel;
    private TextBlock? _commandRiskLabel;
    private Button? _commandRunButton;
    private Button? _commandCancelButton;
    private Button? _commandTerminalButton;
    private Control? _commandCancelHost;

    private void ForgetViewControls()
    {
        _viewContent = null;
        _viewScroll = null;
        _commitPanel = null;
        _operationBannerHost = null;
        _tabButtons.Clear();
        _tabButtonMap.Clear();
        _tabLabelMap.Clear();
        _tabUnderlineMap.Clear();
        _commandInputBox = null;
        _commandOutputBox = null;
        _commandStatusLabel = null;
        _commandRiskLabel = null;
        _commandRunButton = null;
        _commandCancelButton = null;
        _commandTerminalButton = null;
        _commandCancelHost = null;
        _allowEmptyCheck = null;
        _amendMessageOnlyCheck = null;
        _commitSignCheck = null;
        _fixupButton = null;
        _commitOptionsPanel = null;
        _commitOptionsToggle = null;
    }

    private void ResetViewData()
    {
        _historyCommits = [];
        _viewBranches = [];
        _viewStashes = [];
        _viewRemotes = [];
        _viewTags = [];
        _viewWorktrees = [];
        _viewSubmodules = [];
        _selectedStashRef = null;
        _stashFiles = [];
        _stashPatch = string.Empty;
        _viewDataLoaded = false;
        _viewError = null;
        _viewRenderVersion++;
    }

    private Control CreateViewTabStrip()
    {
        _tabButtons.Clear();
        _tabButtonMap.Clear();
        _tabLabelMap.Clear();
        _tabUnderlineMap.Clear();
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Margin = new Thickness(6, 0, 6, 0) };
        var tabs = new (GitViewTab View, string Label, string Tip)[]
        {
            (GitViewTab.Changes, "Changes", "Working tree, staging, and commits"),
            (GitViewTab.History, "History", "Browse commits, search history, and inspect diffs"),
            (GitViewTab.Branches, "Branches", "Create, switch, merge, rebase, and manage branches"),
            (GitViewTab.Stashes, "Stashes", "Create, inspect, apply, pop, drop, and branch from stashes"),
            (GitViewTab.Remotes, "Remotes", "Fetch, pull, push, and manage remotes"),
            (GitViewTab.Tags, "Tags", "Create, inspect, push, and delete tags"),
            (GitViewTab.Worktrees, "Worktrees", "Worktrees and submodules"),
            (GitViewTab.Command, "Command", "Run Git commands, tools, reflog, bisect, config, and diagnostics")
        };
        foreach (var tab in tabs)
        {
            var view = tab.View;
            var label = new TextBlock
            {
                Text = tab.Label,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 10, 0)
            };
            var underline = new Border
            {
                Height = 2,
                CornerRadius = new CornerRadius(1.5, 1.5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = GetWindowBrush("AccentBrush"),
                IsVisible = false
            };
            TrackTheme(underline, Border.BackgroundProperty, "AccentBrush", _fixedThemeSyncs);
            var content = new Grid
            {
                Height = 32,
                MinWidth = 34,
                Children = { label, underline }
            };
            var button = new Button
            {
                Content = content,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 2, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6, 6, 0, 0),
                Cursor = HandCursor,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            ToolTip.SetTip(button, tab.Tip);
            button.Click += async (_, _) => await SetActiveViewAsync(view);
            button.PointerEntered += (_, _) =>
            {
                if (_activeView != view) button.Background = GetWindowBrush("ButtonHoverBrush");
            };
            button.PointerExited += (_, _) =>
            {
                button.Background = _activeView == view ? GetWindowBrush("ButtonBrush") : Brushes.Transparent;
            };
            panel.Children.Add(button);
            _tabButtons.Add(button);
            _tabButtonMap[view] = button;
            _tabLabelMap[view] = label;
            _tabUnderlineMap[view] = underline;
        }
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel
        };
        scroll.PointerWheelChanged += (_, e) =>
        {
            var delta = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
            if (Math.Abs(delta) < 0.01) return;
            var max = Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width);
            if (max <= 0) return;
            var next = Math.Clamp(scroll.Offset.X - delta * 48, 0, max);
            if (Math.Abs(next - scroll.Offset.X) < 0.01) return;
            scroll.Offset = new Vector(next, 0);
            e.Handled = true;
        };
        var border = new Border
        {
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = GetWindowBrush("TopBarBrush"),
            Child = scroll
        };
        TrackTheme(border, Border.BorderBrushProperty, "SurfaceBorderBrush", _fixedThemeSyncs);
        TrackTheme(border, Border.BackgroundProperty, "TopBarBrush", _fixedThemeSyncs);
        return border;
    }

    private async Task SetActiveViewAsync(GitViewTab view)
    {
        if (_activeView == view)
        {
            if (view != GitViewTab.Changes && _repository is not null)
            {
                _viewDataLoaded = false;
                await LoadActiveViewDataAsync(_lifetime?.Token ?? CancellationToken.None);
            }
            _lastSignature = string.Empty;
            RefreshPanelContent();
            return;
        }
        _activeView = view;
        _viewDataLoaded = false;
        _viewError = null;
        _viewRenderVersion++;
        _lastSignature = string.Empty;
        RefreshPanelContent();
        if (_tabButtonMap.TryGetValue(view, out var selectedTab))
            Dispatcher.UIThread.Post(() => selectedTab.BringIntoView(), DispatcherPriority.Background);
        if (view != GitViewTab.Changes && _repository is not null)
            await ReloadActiveViewAsync();
    }

    private void UpdateViewChrome()
    {
        if (_contentScroll is not null) _contentScroll.IsVisible = _activeView == GitViewTab.Changes;
        if (_viewScroll is not null) _viewScroll.IsVisible = _activeView != GitViewTab.Changes;
        if (_commitPanel is not null) _commitPanel.IsVisible = _activeView == GitViewTab.Changes && _repositoryRoot is not null;
        foreach (var pair in _tabButtonMap)
        {
            var selected = pair.Key == _activeView;
            pair.Value.Background = selected ? GetWindowBrush("ButtonBrush") : Brushes.Transparent;
            if (_tabLabelMap.TryGetValue(pair.Key, out var label))
            {
                label.Foreground = selected ? GetWindowBrush("PrimaryTextBrush") : GetWindowBrush("MutedTextBrush");
                label.FontWeight = selected ? FontWeight.Medium : FontWeight.Normal;
            }
            if (_tabUnderlineMap.TryGetValue(pair.Key, out var underline)) underline.IsVisible = selected;
        }
        UpdateOperationBanner();
    }

    private void UpdateOperationBanner()
    {
        if (_operationBannerHost is null || _window is null) return;
        _operationBannerHost.Children.Clear();
        if (!_operationState.IsActive) return;
        var stack = new StackPanel { Spacing = 6 };
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 7 };
        var icon = BuildGlyphImage(KodoIcons.ExclamationTriangle, "WarningBrush", 15);
        icon.VerticalAlignment = VerticalAlignment.Center;
        titleRow.Children.Add(icon);
        var title = new TextBlock
        {
            Text = _operationState.Title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetWindowBrush("PrimaryTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(title, 1);
        titleRow.Children.Add(title);
        stack.Children.Add(titleRow);
        if (!string.IsNullOrWhiteSpace(_operationState.Detail))
        {
            var detail = new TextBlock
            {
                Text = _operationState.Detail,
                FontSize = 11,
                Foreground = GetWindowBrush("MutedTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                Margin = new Thickness(22, 0, 0, 0)
            };
            stack.Children.Add(detail);
        }
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 0) };
        void AddBannerButton(string label, string tip, Func<Task> action, bool danger = false, bool accent = false)
        {
            var backgroundBrush = danger ? "DangerBrush" : accent ? "AccentBrush" : "ButtonBrush";
            var foregroundBrush = danger ? "DangerForegroundBrush" : accent ? "AccentForegroundBrush" : "PrimaryTextBrush";
            var button = new Button
            {
                Content = label,
                Padding = new Thickness(8, 4),
                FontSize = 11,
                Cursor = HandCursor,
                CornerRadius = KodoDesignTokens.CompactRadius,
                BorderThickness = new Thickness(1),
                BorderBrush = GetWindowBrush(accent ? "AccentBrush" : "SurfaceBorderBrush"),
                Background = GetWindowBrush(backgroundBrush),
                Foreground = GetWindowBrush(foregroundBrush),
                Margin = new Thickness(0, 0, 4, 4)
            };
            ToolTip.SetTip(button, tip);
            button.PointerEntered += (_, _) => button.Background = GetWindowBrush(backgroundBrush == "ButtonBrush" ? "ButtonHoverBrush" : backgroundBrush);
            button.PointerExited += (_, _) => button.Background = GetWindowBrush(backgroundBrush);
            button.Click += async (_, _) => await action();
            buttons.Children.Add(button);
        }
        if (_operationState.Kind == GitOperationKind.Bisect)
        {
            AddBannerButton("Mark Good", "Mark the current revision as good", () => BisectMarkFromViewAsync("good"));
            AddBannerButton("Mark Bad", "Mark the current revision as bad", () => BisectMarkFromViewAsync("bad"));
            AddBannerButton("Skip", "Skip the current revision", () => BisectMarkFromViewAsync("skip"));
            AddBannerButton("Details", "Inspect the bisect log and current revision", ShowBisectDialogAsync);
            AddBannerButton("Reset", "End the bisect session and return to the original branch", ResetBisectFromViewAsync, danger: true);
        }
        else
        {
            if (_operationState.CanContinue) AddBannerButton("Continue", "Continue after resolving conflicts and staging files", () => ContinueOperationFromViewAsync(_operationState.Kind), accent: true);
            if (_operationState.CanSkip) AddBannerButton("Skip", "Skip the current commit and continue", () => SkipOperationFromViewAsync(_operationState.Kind));
            if (_operationState.CanAbort) AddBannerButton("Abort", "Abort the operation and restore the previous state", () => AbortOperationFromViewAsync(_operationState.Kind, _operationState.Kind == GitOperationKind.Rebase), danger: true);
        }
        stack.Children.Add(buttons);
        var border = new Border
        {
            Margin = new Thickness(12, 6, 12, 2),
            Padding = new Thickness(10),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Background = GetWindowBrush("WarningSurfaceBrush"),
            BorderBrush = GetWindowBrush("WarningBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = stack
        };
        _operationBannerHost.Children.Add(border);
    }

    private string BuildViewSignature()
    {
        var parts = new List<string>();
        void Part(string? value) => parts.Add(value ?? string.Empty);
        Part(_activeView.ToString());
        Part(_viewRenderVersion.ToString());
        Part(_repositoryRoot);
        Part(_repositoryProblem);
        Part(_snapshot?.BranchDisplay);
        Part(_snapshot?.Oid);
        Part(_upstreamStatus);
        Part(_snapshot?.HasUpstream == true ? "u" : "-");
        Part(_hasRemote ? "r" : "-");
        Part(_operationState.Kind.ToString());
        Part(_operationState.Detail);
        Part(_operationRunning ? "busy" : "idle");
        Part(_themeVersion.ToString());
        return string.Join('\u0001', parts);
    }

    private async Task ReloadActiveViewAsync()
    {
        if (_repository is null || _activeView == GitViewTab.Changes) return;
        _viewError = null;
        await LoadActiveViewDataAsync(_lifetime?.Token ?? CancellationToken.None);
        _lastSignature = string.Empty;
        RefreshPanelContent();
    }

    private async Task LoadActiveViewDataAsync(CancellationToken token)
    {
        if (_repository is null)
        {
            _viewDataLoaded = true;
            return;
        }
        try
        {
            switch (_activeView)
            {
                case GitViewTab.History:
                    _historyCommits = await _repository.GetLogAsync(new GitHistoryQuery(
                        Skip: 0,
                        Limit: _historyLimit,
                        SearchText: EmptyToNull(_historySearch),
                        Author: EmptyToNull(_historyAuthor),
                        Path: EmptyToNull(_historyPath),
                        Revision: EmptyToNull(_historyRevision),
                        Since: EmptyToNull(_historySince),
                        Until: EmptyToNull(_historyUntil),
                        Follow: _historyFollow), token);
                    break;
                case GitViewTab.Branches:
                    _viewBranches = await _repository.GetBranchesAsync(token);
                    break;
                case GitViewTab.Stashes:
                    _viewStashes = await _repository.GetStashesAsync(token);
                    if (_selectedStashRef is null || !_viewStashes.Any(s => string.Equals(s.Ref, _selectedStashRef, StringComparison.Ordinal)))
                        _selectedStashRef = _viewStashes.FirstOrDefault()?.Ref;
                    await LoadSelectedStashDetailsAsync(token);
                    break;
                case GitViewTab.Remotes:
                    _viewRemotes = await _repository.GetRemotesAsync(token);
                    _viewBranches = await _repository.GetBranchesAsync(token);
                    break;
                case GitViewTab.Tags:
                    _viewTags = await _repository.GetTagsAsync(token);
                    break;
                case GitViewTab.Worktrees:
                    _viewWorktrees = await _repository.GetWorktreesAsync(token);
                    _viewSubmodules = await _repository.GetSubmodulesAsync(token);
                    break;
                case GitViewTab.Command:
                    break;
            }
            _viewDataLoaded = true;
            _viewRenderVersion++;
        }
        catch (OperationCanceledException)
        {
        }
        catch (GitCommandException ex)
        {
            _viewError = ex.Message;
            _viewDataLoaded = true;
            _viewRenderVersion++;
        }
        catch (Exception ex)
        {
            _viewError = ex.Message;
            _viewDataLoaded = true;
            _viewRenderVersion++;
        }
    }

    private async Task LoadSelectedStashDetailsAsync(CancellationToken token)
    {
        _stashFiles = [];
        _stashPatch = string.Empty;
        if (_repository is null || string.IsNullOrEmpty(_selectedStashRef)) return;
        var stash = _viewStashes.FirstOrDefault(s => string.Equals(s.Ref, _selectedStashRef, StringComparison.Ordinal));
        if (stash is null)
        {
            _selectedStashRef = null;
            return;
        }
        try
        {
            _stashFiles = await _repository.GetStashFilesAsync(stash.Ref, token);
            _stashPatch = await _repository.GetStashPatchAsync(stash.Ref, stash.HasUntracked, token);
        }
        catch (GitCommandException ex)
        {
            _viewError = ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static double MeasureSidebarButtonWidth(string label, bool compact = true, bool glyph = false)
    {
        var padding = compact ? 16 : 20;
        return padding
            + (glyph ? 23 : 0)
            + MainWindow.MeasureSidebarTextWidth(label, compact ? 11 : 12, semiBold: true);
    }

    private static double MeasureSidebarFullButtonWidth(string label, bool glyph = true) =>
        24 + MeasureSidebarButtonWidth(label, compact: false, glyph: glyph);

    private double ComputeAutoFitViewWidth()
    {
        return _activeView switch
        {
            GitViewTab.History => ComputeAutoFitHistoryWidth(),
            GitViewTab.Branches => ComputeAutoFitBranchesWidth(),
            GitViewTab.Stashes => ComputeAutoFitStashesWidth(),
            GitViewTab.Remotes => ComputeAutoFitRemotesWidth(),
            GitViewTab.Tags => ComputeAutoFitTagsWidth(),
            GitViewTab.Worktrees => ComputeAutoFitWorktreesWidth(),
            GitViewTab.Command => ComputeAutoFitCommandWidth(),
            _ => 0
        };
    }

    private double ComputeAutoFitHistoryWidth()
    {
        const double rowChrome = 30;
        var placeholder = _historyShowFilters ? "Revision, branch, tag, hash, or range" : "Search commit messages";
        var width = 24 + 18 + MainWindow.MeasureSidebarTextWidth(placeholder, 12);
        width = Math.Max(width, 24 + 4 + MeasureSidebarButtonWidth("Apply Filters") + MeasureSidebarButtonWidth("Clear"));
        width = Math.Max(width, 24 + 4 + MeasureSidebarButtonWidth("Compare") + MeasureSidebarButtonWidth("Cherry-pick"));
        foreach (var commit in _historyCommits)
        {
            var header = MainWindow.MeasureSidebarMonoTextWidth(commit.ShortHash, 11);
            if (commit.IsMerge) header += 6 + MainWindow.MeasureSidebarTextWidth("merge", 10);
            if (!string.IsNullOrWhiteSpace(commit.Refs)) header += 6 + MainWindow.MeasureSidebarTextWidth(commit.Refs, 10);
            var author = MainWindow.MeasureSidebarTextWidth($"{commit.Author} · {commit.RelativeDate}", 11);
            width = Math.Max(width, rowChrome + Math.Max(header, author));
        }
        return width;
    }

    private double ComputeAutoFitBranchesWidth()
    {
        const double rowChrome = 30;
        var width = Math.Max(MeasureSidebarFullButtonWidth("New Branch"), MeasureSidebarFullButtonWidth("Checkout…"));
        foreach (var branch in _viewBranches)
        {
            var title = MainWindow.MeasureSidebarTextWidth(branch.Name, 12, semiBold: branch.IsCurrent);
            if (branch.IsCurrent) title += 5 + MainWindow.MeasureSidebarTextWidth("current", 10, semiBold: true);
            if (branch.IsRemote) title += 5 + MainWindow.MeasureSidebarTextWidth("remote", 10);
            var details = new List<string>();
            if (!string.IsNullOrWhiteSpace(branch.Upstream)) details.Add($"upstream {branch.Upstream}");
            if (branch.Ahead > 0) details.Add($"↑{branch.Ahead}");
            if (branch.Behind > 0) details.Add($"↓{branch.Behind}");
            if (branch.UpstreamGone) details.Add("upstream missing");
            var detail = details.Count > 0 ? MainWindow.MeasureSidebarTextWidth(string.Join("  ", details), 11) : 0;
            var subject = MainWindow.MeasureSidebarTextWidth(branch.Subject, 11);
            width = Math.Max(width, rowChrome + Math.Max(title, Math.Max(detail, subject)));
        }
        return width;
    }

    private double ComputeAutoFitStashesWidth()
    {
        const double rowChrome = 30;
        var width = Math.Max(MeasureSidebarFullButtonWidth("New Stash"), 24 + MeasureSidebarButtonWidth("Clear All", compact: false, glyph: true));
        foreach (var stash in _viewStashes)
        {
            var top = MainWindow.MeasureSidebarMonoTextWidth(stash.Ref, 11);
            if (stash.HasUntracked) top += 5 + MainWindow.MeasureSidebarTextWidth("untracked", 10);
            var detail = MainWindow.MeasureSidebarTextWidth($"{stash.Branch} · {stash.Date}", 11);
            width = Math.Max(width, rowChrome + Math.Max(top, detail));
        }
        foreach (var file in _stashFiles)
        {
            var rowWidth = rowChrome + MainWindow.MeasureSidebarMonoTextWidth(file.Status, 11) + 7 + MainWindow.MeasureSidebarTextWidth(file.Path, 12);
            width = Math.Max(width, rowWidth);
        }
        var actionsColumnOne = Math.Max(MeasureSidebarButtonWidth("Apply", glyph: true), Math.Max(MeasureSidebarButtonWidth("Drop", glyph: true), MeasureSidebarButtonWidth("Diff", glyph: true)));
        var actionsColumnTwo = Math.Max(MeasureSidebarButtonWidth("Pop", glyph: true), Math.Max(MeasureSidebarButtonWidth("Branch", glyph: true), MeasureSidebarButtonWidth("Compare", glyph: true)));
        return Math.Max(width, 24 + 4 + actionsColumnOne + actionsColumnTwo);
    }

    private double ComputeAutoFitRemotesWidth()
    {
        var width = Math.Max(MeasureSidebarFullButtonWidth("Add Remote"), MeasureSidebarFullButtonWidth("Fetch All"));
        width = Math.Max(width, 24 + 4 + MeasureSidebarButtonWidth("Pull…", glyph: true) + MeasureSidebarButtonWidth("Push…", glyph: true));
        var actionColumnOne = Math.Max(MeasureSidebarButtonWidth("Fetch"), Math.Max(MeasureSidebarButtonWidth("Prune"), Math.Max(MeasureSidebarButtonWidth("Rename"), MeasureSidebarButtonWidth("Remove"))));
        var actionColumnTwo = Math.Max(MeasureSidebarButtonWidth("Fetch Branch"), Math.Max(MeasureSidebarButtonWidth("Edit"), MeasureSidebarButtonWidth("Push")));
        var actionGrid = actionColumnOne + actionColumnTwo + 4;
        foreach (var remote in _viewRemotes)
        {
            var content = Math.Max(MainWindow.MeasureSidebarTextWidth(remote.Name, 12, semiBold: true),
                MainWindow.MeasureSidebarTextWidth("fetch: " + remote.DisplayUrl, 11));
            if (remote.HasSeparatePushUrl)
                content = Math.Max(content, MainWindow.MeasureSidebarTextWidth("push: " + GitSecrets.RedactUrl(remote.PushUrl), 11));
            width = Math.Max(width, 46 + Math.Max(content, actionGrid));
        }
        foreach (var branch in _viewBranches.Where(branch => branch.IsRemote))
        {
            var rowWidth = 12 + 2 + 16 + MainWindow.MeasureSidebarTextWidth(branch.Name, 12) + 3 + 24;
            width = Math.Max(width, rowWidth);
        }
        return width;
    }

    private double ComputeAutoFitTagsWidth()
    {
        const double rowChrome = 30;
        var width = MeasureSidebarFullButtonWidth("Create Tag");
        width = Math.Max(width, 24 + 4 + MeasureSidebarButtonWidth("Fetch Tags") + MeasureSidebarButtonWidth("Push Tags"));
        foreach (var tag in _viewTags)
        {
            var top = MainWindow.MeasureSidebarTextWidth(tag.Name, 12, semiBold: true)
                + 5
                + MainWindow.MeasureSidebarTextWidth(tag.IsAnnotated ? "annotated" : "lightweight", 10);
            var target = tag.Target[..Math.Min(7, tag.Target.Length)];
            var detail = $"{target}{(string.IsNullOrEmpty(tag.Tagger) ? string.Empty : " · " + tag.Tagger)}{(string.IsNullOrEmpty(tag.Date) ? string.Empty : " · " + tag.Date)}";
            width = Math.Max(width, rowChrome + Math.Max(top, MainWindow.MeasureSidebarTextWidth(detail, 11)));
        }
        return width;
    }

    private double ComputeAutoFitWorktreesWidth()
    {
        var width = MeasureSidebarFullButtonWidth("New Worktree");
        var worktreeButtons = MeasureSidebarButtonWidth("Lock") + MeasureSidebarButtonWidth("Remove…") + 4;
        var submoduleButtons = Math.Max(MeasureSidebarButtonWidth("Update"), MeasureSidebarButtonWidth("Deinit"))
            + MeasureSidebarButtonWidth("Sync") + 4;
        foreach (var worktree in _viewWorktrees)
        {
            var content = Math.Max(MainWindow.MeasureSidebarTextWidth(worktree.Path, 12, semiBold: true), worktreeButtons);
            if (!string.IsNullOrWhiteSpace(worktree.LockReason))
                content = Math.Max(content, MainWindow.MeasureSidebarTextWidth("Lock: " + worktree.LockReason, 11));
            if (!string.IsNullOrWhiteSpace(worktree.PrunableReason))
                content = Math.Max(content, MainWindow.MeasureSidebarTextWidth("Prunable: " + worktree.PrunableReason, 11));
            width = Math.Max(width, 46 + content);
        }
        foreach (var submodule in _viewSubmodules)
        {
            var content = Math.Max(MainWindow.MeasureSidebarTextWidth(submodule.Path, 12, semiBold: true), submoduleButtons);
            width = Math.Max(width, 46 + content);
        }
        return width;
    }

    private double ComputeAutoFitCommandWidth()
    {
        var width = 24 + 18 + MainWindow.MeasureSidebarTextWidth("Repository or folder path", 12);
        width = Math.Max(width, 24 + 18 + MainWindow.MeasureSidebarTextWidth("status, log --oneline -10, branch -a ...", 12));
        width = Math.Max(width, MeasureSidebarFullButtonWidth("Run in Terminal"));
        var toolsColumnOne = Math.Max(MeasureSidebarButtonWidth("Reflog"), Math.Max(MeasureSidebarButtonWidth("Config"), Math.Max(MeasureSidebarButtonWidth("Diagnostics"), MeasureSidebarButtonWidth("Search Tools"))));
        var toolsColumnTwo = Math.Max(MeasureSidebarButtonWidth("Bisect"), Math.Max(MeasureSidebarButtonWidth("Hooks"), Math.Max(MeasureSidebarButtonWidth("Patches"), MeasureSidebarButtonWidth("Ignore File"))));
        return Math.Max(width, 24 + 4 + toolsColumnOne + toolsColumnTwo);
    }

    private void RenderActiveViewContent()
    {
        if (_viewContent is null || _window is null) return;
        DisposeThemeSyncs(_dynamicThemeSyncs);
        _viewContent.Children.Clear();
        if (!string.IsNullOrWhiteSpace(_viewError))
        {
            AddViewMessage(_viewContent, "Git error", _viewError!, "DangerBrush");
            return;
        }
        if (_repositoryRoot is null)
        {
            AddViewEmptyState(_viewContent, "Open a folder inside a Git repository to use this view.");
            return;
        }
        switch (_activeView)
        {
            case GitViewTab.History:
                RenderHistoryView(_viewContent);
                break;
            case GitViewTab.Branches:
                RenderBranchesView(_viewContent);
                break;
            case GitViewTab.Stashes:
                RenderStashesView(_viewContent);
                break;
            case GitViewTab.Remotes:
                RenderRemotesView(_viewContent);
                break;
            case GitViewTab.Tags:
                RenderTagsView(_viewContent);
                break;
            case GitViewTab.Worktrees:
                RenderWorktreesView(_viewContent);
                break;
            case GitViewTab.Command:
                RenderCommandView(_viewContent);
                break;
        }
    }

    private Button CreateViewActionButton(string? glyph, string text, string tip, Func<Task> action, bool accent = false, bool danger = false, bool compact = true, List<IDisposable>? syncs = null)
    {
        var themeSyncs = syncs ?? _dynamicThemeSyncs;
        var backgroundBrush = danger ? "DangerBrush" : accent ? "AccentBrush" : "ButtonBrush";
        var foregroundBrush = danger ? "DangerForegroundBrush" : accent ? "AccentForegroundBrush" : "PrimaryTextBrush";
        var fontSize = compact ? 11 : 12;
        object content = text;
        if (glyph is not null)
        {
            var glyphContent = BuildGlyphText(glyph, text, fontSize, FontWeight.SemiBold, foregroundBrush);
            foreach (var label in glyphContent.Children.OfType<TextBlock>())
                TrackTheme(label, TextBlock.ForegroundProperty, foregroundBrush, themeSyncs);
            content = glyphContent;
        }
        var button = new Button
        {
            Content = content,
            Padding = compact ? new Thickness(7, 6) : new Thickness(9, 8),
            FontSize = fontSize,
            FontWeight = FontWeight.SemiBold,
            Cursor = HandCursor,
            CornerRadius = KodoDesignTokens.ControlRadius,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => AnimationKit.PulseAccent(button, 320);
        button.Click += async (_, _) => await action();
        TrackButton(button, themeSyncs, backgroundBrush, foregroundBrush);
        return button;
    }

    private Grid AddViewActionGrid(StackPanel host, int rows, double top = 3, double bottom = 4)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows))),
            ColumnSpacing = 4,
            RowSpacing = 4,
            Margin = new Thickness(12, top, 12, bottom)
        };
        host.Children.Add(grid);
        return grid;
    }

    private static void PlaceInGrid(Control control, Grid grid, int row, int column, int columnSpan = 1)
    {
        var target = control is Button button ? DialogHeader.WithDepth(button) : control;
        Grid.SetRow(target, row);
        Grid.SetColumn(target, column);
        if (columnSpan > 1) Grid.SetColumnSpan(target, columnSpan);
        grid.Children.Add(target);
    }

    private Button CreateViewRow(Control content, string tip, Func<Task> action, bool selected = false)
    {
        var row = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6),
            Margin = new Thickness(6, 1, 6, 1),
            CornerRadius = KodoDesignTokens.CompactRadius,
            Cursor = HandCursor
        };
        ToolTip.SetTip(row, tip);
        row.Click += async (_, _) => await action();
        TrackQuietButton(row, _dynamicThemeSyncs, selected: selected);
        return row;
    }

    private void AddViewEmptyState(StackPanel host, string text, string? actionText = null, Func<Task>? action = null)
    {
        var content = new StackPanel { Spacing = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var icon = BuildGlyphImage(KodoIcons.Check, "AccentBrush", 30);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(icon);
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = GetWindowBrush("MutedTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 230
        };
        content.Children.Add(label);
        if (actionText is not null && action is not null)
        {
            var button = CreateViewActionButton(null, actionText, actionText, action, accent: true);
            button.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(DialogHeader.WithDepth(button));
        }
        var card = new Border
        {
            Margin = new Thickness(12, 18, 12, 12),
            Padding = new Thickness(16, 18),
            CornerRadius = KodoDesignTokens.CardRadius,
            Background = GetWindowBrush("CardBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = content
        };
        TrackTheme(card, Border.BackgroundProperty, "CardBrush", _dynamicThemeSyncs);
        TrackTheme(card, Border.BorderBrushProperty, "SurfaceBorderBrush", _dynamicThemeSyncs);
        host.Children.Add(card);
    }

    private void AddViewMessage(StackPanel host, string title, string message, string brushName = "MutedTextBrush")
    {
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = GetWindowBrush(brushName), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = message, FontSize = 12, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap });
        var border = new Border
        {
            Margin = new Thickness(12, 8, 12, 4),
            Padding = new Thickness(10, 11),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Background = GetWindowBrush("CardBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = stack
        };
        TrackTheme(border, Border.BackgroundProperty, "CardBrush", _dynamicThemeSyncs);
        TrackTheme(border, Border.BorderBrushProperty, "SurfaceBorderBrush", _dynamicThemeSyncs);
        host.Children.Add(border);
    }

    private Grid AddViewHeading(StackPanel host, string text, string? tip = null)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 2,
            Margin = new Thickness(6, 10, 8, 4)
        };
        var label = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetWindowBrush("MutedTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (tip is not null) ToolTip.SetTip(label, tip);
        row.Children.Add(label);
        host.Children.Add(row);
        return row;
    }

    private Button AddViewButton(StackPanel host, string? glyph, string text, string tip, Func<Task> action, bool accent = false, bool danger = false)
    {
        var button = CreateViewActionButton(glyph, text, tip, action, accent, danger, compact: false);
        button.Margin = new Thickness(12, 2, 12, 2);
        host.Children.Add(DialogHeader.WithDepth(button));
        return button;
    }

    private TextBox CreateCompactTextBox(string value, string placeholder, Action<string> onChanged, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = value,
            PlaceholderText = placeholder,
            FontSize = 12,
            Padding = multiline ? new Thickness(9, 7) : new Thickness(9, 6),
            CornerRadius = KodoDesignTokens.ControlRadius,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 60 : 34,
            MaxHeight = multiline ? 120 : 38
        };
        box.TextChanged += (_, _) => onChanged(box.Text ?? string.Empty);
        TrackTheme(box, TextBox.BackgroundProperty, "ButtonBrush", _dynamicThemeSyncs);
        TrackTheme(box, TextBox.ForegroundProperty, "PrimaryTextBrush", _dynamicThemeSyncs);
        TrackTheme(box, TextBox.BorderBrushProperty, "SurfaceBorderBrush", _dynamicThemeSyncs);
        return box;
    }

    private CheckBox CreateCompactCheckBox(string text, bool isChecked, Action<bool> onChanged, string? tip = null)
    {
        var box = new CheckBox { Content = text, IsChecked = isChecked, FontSize = 11, Margin = new Thickness(12, 2, 12, 2) };
        box.Foreground = GetWindowBrush("PrimaryTextBrush");
        ToolTip.SetTip(box, tip ?? text);
        box.IsCheckedChanged += (_, _) => onChanged(box.IsChecked == true);
        return box;
    }

    private Border CreateViewCard(Control child, Thickness? margin = null)
    {
        var card = new Border
        {
            Margin = margin ?? new Thickness(12, 3, 12, 3),
            Padding = new Thickness(10),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Background = GetWindowBrush("CardBrush"),
            BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = child
        };
        TrackTheme(card, Border.BackgroundProperty, "CardBrush", _dynamicThemeSyncs);
        TrackTheme(card, Border.BorderBrushProperty, "SurfaceBorderBrush", _dynamicThemeSyncs);
        return card;
    }

    private void RenderHistoryView(StackPanel host)
    {
        var heading = AddViewHeading(host, "History");
        var refresh = CreateSmallButton(KodoIcons.ArrowPath, "Reload history", ReloadActiveViewAsync, _dynamicThemeSyncs);
        Grid.SetColumn(refresh, 1);
        heading.Children.Add(refresh);
        var filterToggle = CreateSmallButton(KodoIcons.EllipsisHorizontal, _historyShowFilters ? "Hide history filters" : "Show history filters", async () =>
        {
            _historyShowFilters = !_historyShowFilters;
            _lastSignature = string.Empty;
            RefreshPanelContent();
            await Task.CompletedTask;
        }, _dynamicThemeSyncs);
        Grid.SetColumn(filterToggle, 2);
        heading.Children.Add(filterToggle);

        var searchPanel = new StackPanel { Spacing = 5, Margin = new Thickness(12, 1, 12, 4) };
        searchPanel.Children.Add(CreateCompactTextBox(_historySearch, "Search commit messages", value => _historySearch = value));
        if (_historyShowFilters)
        {
            searchPanel.Children.Add(CreateCompactTextBox(_historyPath, "Filter by file path (optional)", value => _historyPath = value));
            searchPanel.Children.Add(CreateCompactTextBox(_historyAuthor, "Filter by author", value => _historyAuthor = value));
            searchPanel.Children.Add(CreateCompactTextBox(_historyRevision, "Revision, branch, tag, hash, or range", value => _historyRevision = value));
            searchPanel.Children.Add(CreateCompactTextBox(_historySince, "Since (for example 2 weeks ago or 2026-01-01)", value => _historySince = value));
            searchPanel.Children.Add(CreateCompactTextBox(_historyUntil, "Until (for example yesterday)", value => _historyUntil = value));
            searchPanel.Children.Add(CreateCompactCheckBox("Follow file renames", _historyFollow, value => _historyFollow = value));
        }
        var searchButtons = AddGridTo(searchPanel, 1);
        var apply = CreateViewActionButton(null, "Apply Filters", "Load history with these filters", ApplyHistoryFiltersAsync, accent: true);
        var clear = CreateViewActionButton(null, "Clear", "Clear all history filters", ClearHistoryFiltersAsync);
        PlaceInGrid(apply, searchButtons, 0, 0);
        PlaceInGrid(clear, searchButtons, 0, 1);
        host.Children.Add(searchPanel);
        var historyActions = AddViewActionGrid(host, 1, 0, 4);
        var compare = CreateViewActionButton(null, "Compare", "Compare two revisions", ShowCompareRevisionsDialogAsync);
        var cherry = CreateViewActionButton(null, "Cherry-pick", "Cherry-pick one or more commits", ShowCherryPickMultipleDialogAsync);
        PlaceInGrid(compare, historyActions, 0, 0);
        PlaceInGrid(cherry, historyActions, 0, 1);

        if (_historyCommits.Count == 0)
        {
            AddViewEmptyState(host, _viewDataLoaded ? "No commits match these filters." : "Loading history...");
            return;
        }
        foreach (var commit in _historyCommits)
        {
            var captured = commit;
            var content = new StackPanel { Spacing = 3 };
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 6 };
            var hash = new TextBlock
            {
                Text = commit.ShortHash,
                FontSize = 11,
                FontFamily = KodoFonts.MonoFamily,
                Foreground = GetWindowBrush("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            top.Children.Add(hash);
            var refsColumn = 1;
            if (commit.IsMerge)
            {
                var merge = new TextBlock { Text = "merge", FontSize = 10, Foreground = GetWindowBrush("WarningBrush"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(merge, 1);
                top.Children.Add(merge);
                refsColumn = 2;
            }
            if (!string.IsNullOrWhiteSpace(commit.Refs))
            {
                var refs = new TextBlock
                {
                    Text = commit.Refs,
                    FontSize = 10,
                    Foreground = GetWindowBrush("MutedTextBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(refs, refsColumn);
                top.Children.Add(refs);
            }
            content.Children.Add(top);
            content.Children.Add(new TextBlock
            {
                Text = commit.Subject,
                FontSize = 12,
                Foreground = GetWindowBrush("PrimaryTextBrush"),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3
            });
            content.Children.Add(new TextBlock
            {
                Text = $"{commit.Author} · {commit.RelativeDate}",
                FontSize = 11,
                Foreground = GetWindowBrush("MutedTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var row = CreateViewRow(content, $"Open commit {commit.ShortHash} in an editor tab", () => ShowCommitAsync(captured));
            AttachHistoryContextMenu(row, captured);
            host.Children.Add(row);
        }
        if (_historyCommits.Count >= _historyLimit)
        {
            AddViewButton(host, null, $"Load {50} more commits", "Load the next page of history", LoadMoreHistoryAsync);
        }
    }

    private static Grid AddGridTo(StackPanel host, int rows)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows))),
            ColumnSpacing = 4,
            RowSpacing = 4
        };
        host.Children.Add(grid);
        return grid;
    }

    private void RenderBranchesView(StackPanel host)
    {
        AddViewHeading(host, "Branches");
        AddViewButton(host, KodoIcons.Plus, "New Branch", "Create a local branch", ShowCreateBranchDialogAsync, accent: true);
        AddViewButton(host, KodoIcons.Branch, "Checkout…", "Switch to a branch, tag, or commit (detached HEAD)", ShowCheckoutRevisionDialogAsync);
        if (_viewBranches.Count == 0)
        {
            AddViewEmptyState(host, "No branches to show.");
            return;
        }
        var locals = _viewBranches.Where(b => !b.IsRemote).OrderByDescending(b => b.IsCurrent).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var remotes = _viewBranches.Where(b => b.IsRemote).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
        AddViewHeading(host, "Local");
        foreach (var branch in locals) AddBranchRow(host, branch);
        if (remotes.Count > 0)
        {
            AddViewHeading(host, "Remote-tracking");
            foreach (var branch in remotes) AddBranchRow(host, branch);
        }
    }

    private void AddBranchRow(StackPanel host, GitBranch branch)
    {
        var captured = branch;
        var content = new StackPanel { Spacing = 2 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        titleRow.Children.Add(new TextBlock
        {
            Text = branch.Name,
            FontSize = 12,
            FontWeight = branch.IsCurrent ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = GetWindowBrush("PrimaryTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (branch.IsCurrent)
            titleRow.Children.Add(new TextBlock { Text = "current", FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = GetWindowBrush("AccentBrush"), VerticalAlignment = VerticalAlignment.Center });
        if (branch.IsRemote)
            titleRow.Children.Add(new TextBlock { Text = "remote", FontSize = 10, Foreground = GetWindowBrush("MutedTextBrush"), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(titleRow);
        var detail = new List<string>();
        if (!string.IsNullOrWhiteSpace(branch.Upstream)) detail.Add($"upstream {branch.Upstream}");
        if (branch.Ahead > 0) detail.Add($"↑{branch.Ahead}");
        if (branch.Behind > 0) detail.Add($"↓{branch.Behind}");
        if (branch.UpstreamGone) detail.Add("upstream missing");
        if (detail.Count > 0)
            content.Children.Add(new TextBlock { Text = string.Join("  ", detail), FontSize = 11, Foreground = branch.UpstreamGone ? GetWindowBrush("WarningBrush") : GetWindowBrush("MutedTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrWhiteSpace(branch.Subject))
            content.Children.Add(new TextBlock { Text = branch.Subject, FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        host.Children.Add(CreateViewRow(content, "Click to switch, merge, rebase, rename, delete, or configure this branch", () => ShowBranchActionsAsync(captured)));
    }

    private void RenderStashesView(StackPanel host)
    {
        AddViewHeading(host, "Stashes");
        AddViewButton(host, KodoIcons.ArchiveBox, "New Stash", "Stash changes with options", ShowCreateStashDialogAsync, accent: true);
        var clear = CreateViewActionButton(KodoIcons.Trash, "Clear All", "Drop every stash after confirmation", ClearStashesFromViewAsync, danger: true, compact: false);
        clear.IsEnabled = _viewStashes.Count > 0;
        clear.Margin = new Thickness(12, 2, 12, 2);
        host.Children.Add(DialogHeader.WithDepth(clear));
        host.Children.Add(CreateCompactCheckBox("Restore index when applying or popping", _stashApplyIndex, value => _stashApplyIndex = value, "Uses git stash apply/pop --index"));
        if (_viewStashes.Count == 0)
        {
            AddViewEmptyState(host, "There are no stashes.");
            return;
        }
        foreach (var stash in _viewStashes)
        {
            var captured = stash;
            var selected = string.Equals(stash.Ref, _selectedStashRef, StringComparison.Ordinal);
            var content = new StackPanel { Spacing = 2 };
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            top.Children.Add(new TextBlock { Text = stash.Ref, FontSize = 11, FontFamily = KodoFonts.MonoFamily, Foreground = GetWindowBrush("AccentBrush"), VerticalAlignment = VerticalAlignment.Center });
            if (stash.HasUntracked)
                top.Children.Add(new TextBlock { Text = "untracked", FontSize = 10, Foreground = GetWindowBrush("WarningBrush"), VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(top);
            content.Children.Add(new TextBlock { Text = stash.Message, FontSize = 12, Foreground = GetWindowBrush("PrimaryTextBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 3 });
            content.Children.Add(new TextBlock { Text = $"{stash.Branch} · {stash.Date}", FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            var row = CreateViewRow(content, $"Select {stash.Ref} to inspect it", () => SelectStashAsync(captured), selected);
            host.Children.Add(row);
        }
        var selectedStash = _viewStashes.FirstOrDefault(s => string.Equals(s.Ref, _selectedStashRef, StringComparison.Ordinal));
        if (selectedStash is null) return;
        AddViewHeading(host, "Stash Actions");
        var selectedActions = AddViewActionGrid(host, 3, 2, 4);
        var apply = CreateViewActionButton(KodoIcons.ArrowDownLine, "Apply", "Apply this stash and keep it in the stash list", () => ApplyStashFromViewAsync(selectedStash, pop: false));
        var pop = CreateViewActionButton(KodoIcons.ArrowUpTray, "Pop", "Apply this stash and remove it only if Git succeeds", () => ApplyStashFromViewAsync(selectedStash, pop: true), accent: true);
        var drop = CreateViewActionButton(KodoIcons.Trash, "Drop", "Delete this stash after confirmation", () => DropStashFromViewAsync(selectedStash), danger: true);
        var branch = CreateViewActionButton(KodoIcons.Branch, "Branch", "Create a branch from this stash and restore it", () => StashBranchFromViewAsync(selectedStash));
        var diff = CreateViewActionButton(KodoIcons.DocumentText, "Diff", "Show the patch stored in this stash", () => ShowStashDiffAsync(selectedStash));
        var compare = CreateViewActionButton(KodoIcons.Magnifier, "Compare", "Compare this stash with the current working tree", () => ShowStashCompareAsync(selectedStash));
        PlaceInGrid(apply, selectedActions, 0, 0);
        PlaceInGrid(pop, selectedActions, 0, 1);
        PlaceInGrid(drop, selectedActions, 1, 0);
        PlaceInGrid(branch, selectedActions, 1, 1);
        PlaceInGrid(diff, selectedActions, 2, 0);
        PlaceInGrid(compare, selectedActions, 2, 1);
        if (_stashFiles.Count > 0)
        {
            AddViewHeading(host, "Files in stash");
            foreach (var file in _stashFiles)
            {
                var capturedFile = file;
                var fileContent = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 7 };
                fileContent.Children.Add(new TextBlock
                {
                    Text = file.Status,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    FontFamily = KodoFonts.MonoFamily,
                    Foreground = GetWindowBrush(GetStatusBrushName(string.IsNullOrEmpty(file.Status) ? 'M' : file.Status[0])),
                    VerticalAlignment = VerticalAlignment.Center
                });
                var path = new TextBlock
                {
                    Text = file.Path,
                    FontSize = 12,
                    Foreground = GetWindowBrush("PrimaryTextBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(path, 1);
                fileContent.Children.Add(path);
                host.Children.Add(CreateViewRow(fileContent, "Open this stashed version without overwriting the working tree", () => OpenStashedFileAsync(selectedStash, capturedFile)));
            }
        }
        AddViewHeading(host, "Patch Preview");
        var preview = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(_stashPatch) ? "No textual diff is stored in this stash." : _stashPatch,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontSize = 11,
            FontFamily = KodoFonts.MonoFamily,
            CornerRadius = KodoDesignTokens.ControlRadius,
            MinHeight = 90,
            MaxHeight = 240,
            Margin = new Thickness(12, 0, 12, 4),
            Padding = new Thickness(10)
        };
        TrackTheme(preview, TextBox.BackgroundProperty, "ButtonBrush", _dynamicThemeSyncs);
        TrackTheme(preview, TextBox.ForegroundProperty, "PrimaryTextBrush", _dynamicThemeSyncs);
        TrackTheme(preview, TextBox.BorderBrushProperty, "SurfaceBorderBrush", _dynamicThemeSyncs);
        host.Children.Add(preview);
    }

    private void RenderRemotesView(StackPanel host)
    {
        AddViewHeading(host, "Remotes");
        AddViewButton(host, KodoIcons.Plus, "Add Remote", "Add a new remote", ShowAddRemoteDialogAsync, accent: true);
        AddViewButton(host, KodoIcons.CloudArrowDown, "Fetch All", "Fetch all remotes and prune stale refs", FetchAllRemotesFromViewAsync);
        var actions = AddViewActionGrid(host, 1, 0, 4);
        var pull = CreateViewActionButton(KodoIcons.ArrowDownLine, "Pull…", "Pull with a chosen strategy", ShowPullDialogAsync);
        var push = CreateViewActionButton(KodoIcons.CloudArrowUp, "Push…", "Push branches, tags, upstream, or force options", () => ShowPushDialogAsync());
        PlaceInGrid(pull, actions, 0, 0);
        PlaceInGrid(push, actions, 0, 1);
        if (_viewRemotes.Count == 0)
        {
            AddViewEmptyState(host, "No remotes are configured for this repository.");
            return;
        }
        foreach (var remote in _viewRemotes)
        {
            var captured = remote;
            var content = new StackPanel { Spacing = 3 };
            content.Children.Add(new TextBlock { Text = remote.Name, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = GetWindowBrush("PrimaryTextBrush") });
            content.Children.Add(new TextBlock { Text = "fetch: " + remote.DisplayUrl, FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            if (remote.HasSeparatePushUrl)
                content.Children.Add(new TextBlock { Text = "push: " + GitSecrets.RedactUrl(remote.PushUrl), FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            var remoteActions = AddGridTo(content, 4);
            remoteActions.Margin = new Thickness(0, 4, 0, 0);
            void AddRemoteButton(string? glyph, string label, string tip, Func<Task> action, int row, int column, bool danger = false, int span = 1)
            {
                var b = CreateViewActionButton(glyph, label, tip, action, danger: danger);
                PlaceInGrid(b, remoteActions, row, column, span);
            }
            AddRemoteButton(null, "Fetch", "Fetch this remote", () => FetchRemoteFromViewAsync(captured), 0, 0);
            AddRemoteButton(null, "Fetch Branch", "Fetch selected branches or tags from this remote", () => ShowFetchBranchDialogAsync(captured), 0, 1);
            AddRemoteButton(null, "Prune", "Prune stale remote-tracking branches", () => PruneRemoteFromViewAsync(captured), 1, 0);
            AddRemoteButton(null, "Edit", "Change remote URLs", () => ShowEditRemoteDialogAsync(captured), 1, 1);
            AddRemoteButton(null, "Rename", "Rename this remote", () => ShowRenameRemoteDialogAsync(captured), 2, 0);
            AddRemoteButton(null, "Push", "Push using this remote", () => ShowPushDialogAsync(captured.Name), 2, 1);
            AddRemoteButton(null, "Remove", "Remove this remote after confirmation", () => RemoveRemoteFromViewAsync(captured), 3, 0, danger: true, span: 2);
            host.Children.Add(CreateViewCard(content));

            var remoteBranches = _viewBranches.Where(b => b.IsRemote && b.Name.StartsWith(remote.Name + "/", StringComparison.OrdinalIgnoreCase)).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (remoteBranches.Count > 0)
            {
                AddViewHeading(host, $"{remote.Name} branches");
                foreach (var branch in remoteBranches)
                {
                    var capturedBranch = branch;
                    var shortName = branch.Name[(remote.Name.Length + 1)..];
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 3, Margin = new Thickness(6, 1, 6, 1) };
                    var nameContent = new TextBlock
                    {
                        Text = branch.Name,
                        FontSize = 12,
                        Foreground = GetWindowBrush("PrimaryTextBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var name = new Button
                    {
                        Content = nameContent,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(8, 5),
                        CornerRadius = KodoDesignTokens.CompactRadius,
                        Cursor = HandCursor
                    };
                    ToolTip.SetTip(name, "Switch to this remote branch or inspect actions");
                    name.Click += async (_, _) => await SwitchOrTrackRemoteBranchAsync(capturedBranch);
                    TrackQuietButton(name, _dynamicThemeSyncs);
                    Grid.SetColumn(name, 0);
                    row.Children.Add(name);
                    var del = CreateSmallButton(KodoIcons.Trash, $"Delete remote branch {remote.Name}/{shortName}", () => DeleteRemoteBranchAsync(captured, shortName), _dynamicThemeSyncs, "DangerBrush");
                    Grid.SetColumn(del, 1);
                    row.Children.Add(del);
                    host.Children.Add(row);
                }
            }
        }
    }

    private void RenderTagsView(StackPanel host)
    {
        AddViewHeading(host, "Tags");
        AddViewButton(host, KodoIcons.Tag, "Create Tag", "Create a lightweight, annotated, or signed tag", () => ShowCreateTagDialogAsync(), accent: true);
        var actions = AddViewActionGrid(host, 1, 0, 4);
        var fetch = CreateViewActionButton(null, "Fetch Tags", "Fetch tags from remotes", FetchTagsFromViewAsync);
        var push = CreateViewActionButton(null, "Push Tags", "Push one tag or all tags", ShowPushTagsDialogAsync);
        PlaceInGrid(fetch, actions, 0, 0);
        PlaceInGrid(push, actions, 0, 1);
        if (_viewTags.Count == 0)
        {
            AddViewEmptyState(host, "No tags in this repository.");
            return;
        }
        foreach (var tag in _viewTags.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var captured = tag;
            var content = new StackPanel { Spacing = 2 };
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 5 };
            top.Children.Add(new TextBlock
            {
                Text = tag.Name,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = GetWindowBrush("PrimaryTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            var badge = new TextBlock
            {
                Text = tag.IsAnnotated ? "annotated" : "lightweight",
                FontSize = 10,
                Foreground = GetWindowBrush(tag.IsAnnotated ? "AccentBrush" : "MutedTextBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 1);
            top.Children.Add(badge);
            content.Children.Add(top);
            if (!string.IsNullOrWhiteSpace(tag.Message))
                content.Children.Add(new TextBlock { Text = tag.Message, FontSize = 11, Foreground = GetWindowBrush("PrimaryTextBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
            content.Children.Add(new TextBlock
            {
                Text = $"{tag.Target[..Math.Min(7, tag.Target.Length)]}{(string.IsNullOrEmpty(tag.Tagger) ? string.Empty : " · " + tag.Tagger)}{(string.IsNullOrEmpty(tag.Date) ? string.Empty : " · " + tag.Date)}",
                FontSize = 11,
                Foreground = GetWindowBrush("MutedTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            host.Children.Add(CreateViewRow(content, "Inspect, compare, checkout, push, or delete this tag", () => ShowTagActionsAsync(captured)));
        }
    }

    private void RenderWorktreesView(StackPanel host)
    {
        AddViewHeading(host, "Worktrees");
        AddViewButton(host, KodoIcons.Plus, "New Worktree", "Add a linked working tree", ShowAddWorktreeDialogAsync, accent: true);
        AddViewButton(host, KodoIcons.ArrowPath, "Prune", "Prune stale worktree metadata", PruneWorktreesFromViewAsync);
        foreach (var worktree in _viewWorktrees)
        {
            var captured = worktree;
            var content = new StackPanel { Spacing = 3 };
            content.Children.Add(new TextBlock { Text = worktree.Path, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = GetWindowBrush("PrimaryTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            var info = $"{worktree.BranchDisplay} · {worktree.ShortHead}";
            if (worktree.IsBare) info += " · bare";
            if (worktree.Locked) info += " · locked";
            if (worktree.Prunable) info += " · prunable";
            content.Children.Add(new TextBlock { Text = info, FontSize = 11, Foreground = GetWindowBrush(worktree.Prunable ? "WarningBrush" : "MutedTextBrush"), TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(worktree.LockReason))
                content.Children.Add(new TextBlock { Text = "Lock: " + worktree.LockReason, FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush") });
            if (!string.IsNullOrWhiteSpace(worktree.PrunableReason))
                content.Children.Add(new TextBlock { Text = "Prunable: " + worktree.PrunableReason, FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush") });
            var rowButtons = AddGridTo(content, 1);
            rowButtons.Margin = new Thickness(0, 4, 0, 0);
            var lockButton = CreateViewActionButton(null, worktree.Locked ? "Unlock" : "Lock", "Lock or unlock this worktree", () => ToggleWorktreeLockFromViewAsync(captured));
            var removeButton = CreateViewActionButton(null, "Remove…", "Remove this worktree", () => RemoveWorktreeFromViewAsync(captured), danger: true);
            PlaceInGrid(lockButton, rowButtons, 0, 0);
            PlaceInGrid(removeButton, rowButtons, 0, 1);
            host.Children.Add(CreateViewCard(content));
        }

        AddViewHeading(host, "Submodules");
        AddViewButton(host, KodoIcons.Plus, "Add Submodule", "Add a Git submodule", ShowAddSubmoduleDialogAsync, accent: true);
        AddViewButton(host, KodoIcons.ArrowDownLine, "Update All", "Initialize and update all submodules", () => SubmoduleUpdateFromViewAsync(null));
        if (_viewSubmodules.Count == 0)
        {
            AddViewEmptyState(host, "This repository has no submodules.");
            return;
        }
        foreach (var submodule in _viewSubmodules)
        {
            var captured = submodule;
            var content = new StackPanel { Spacing = 3 };
            content.Children.Add(new TextBlock { Text = submodule.Path, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = GetWindowBrush("PrimaryTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(new TextBlock
            {
                Text = $"{submodule.StatusText} · {submodule.Oid[..Math.Min(10, submodule.Oid.Length)]}{(string.IsNullOrEmpty(submodule.Describe) ? string.Empty : " · " + submodule.Describe)}",
                FontSize = 11,
                Foreground = GetWindowBrush(submodule.Status == 'U' ? "DangerBrush" : submodule.Status is '+' or '-' ? "WarningBrush" : "MutedTextBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            var rowButtons = AddGridTo(content, 2);
            rowButtons.Margin = new Thickness(0, 4, 0, 0);
            var update = CreateViewActionButton(null, "Update", "Initialize and update this submodule", () => SubmoduleUpdateFromViewAsync(captured));
            var sync = CreateViewActionButton(null, "Sync", "Sync this submodule URL", () => SubmoduleSyncFromViewAsync(captured));
            var deinit = CreateViewActionButton(null, "Deinit", "Deinitialize this submodule after confirmation", () => SubmoduleDeinitFromViewAsync(captured), danger: true);
            PlaceInGrid(update, rowButtons, 0, 0);
            PlaceInGrid(sync, rowButtons, 0, 1);
            PlaceInGrid(deinit, rowButtons, 1, 0);
            host.Children.Add(CreateViewCard(content));
        }
    }

    private void RenderCommandView(StackPanel host)
    {
        AddViewHeading(host, "Git Command");
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Run arguments with the installed git executable. No shell expansion is used.", FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Working folder", FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush") });
        var defaultDirectory = _repositoryRoot ?? GetWorkspaceCandidate() ?? string.Empty;
        var directoryBox = CreateCompactTextBox(string.IsNullOrWhiteSpace(_commandDirectory) ? defaultDirectory : _commandDirectory, "Repository or folder path", value => _commandDirectory = value);
        panel.Children.Add(directoryBox);
        panel.Children.Add(new TextBlock { Text = "Command (the leading word git is optional)", FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush") });
        _commandInputBox = CreateCompactTextBox(_commandInput, "status, log --oneline -10, branch -a ...", value =>
        {
            _commandInput = value;
            UpdateCommandRiskLabel();
        }, multiline: true);
        panel.Children.Add(_commandInputBox);
        _commandRiskLabel = new TextBlock { Text = string.Empty, FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(_commandRiskLabel);
        var buttons = new StackPanel { Spacing = 5, Margin = new Thickness(0, 2, 0, 0) };
        _commandRunButton = CreateViewActionButton(KodoIcons.CommandLine, "Run", "Run this Git command", RunCommandFromViewAsync, accent: true, compact: false);
        _commandCancelButton = CreateViewActionButton(null, "Cancel", "Cancel the running command", CancelCommandFromViewAsync, danger: true, compact: false);
        _commandTerminalButton = CreateViewActionButton(KodoIcons.ProjectTerminal, "Run in Terminal", "Execute in the integrated terminal so interactive prompts and credentials work", RunCommandInTerminalFromViewAsync, compact: false);
        _commandCancelHost = DialogHeader.WithDepth(_commandCancelButton);
        buttons.Children.Add(DialogHeader.WithDepth(_commandRunButton));
        buttons.Children.Add(_commandCancelHost);
        buttons.Children.Add(DialogHeader.WithDepth(_commandTerminalButton));
        panel.Children.Add(buttons);
        _commandStatusLabel = new TextBlock { Text = _commandStatus, FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(_commandStatusLabel);
        _commandOutputBox = new TextBox
        {
            Text = _commandOutput,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = KodoFonts.MonoFamily,
            FontSize = 11,
            CornerRadius = KodoDesignTokens.ControlRadius,
            MinHeight = 180,
            MaxHeight = 360,
            Padding = new Thickness(10)
        };
        TrackTheme(_commandOutputBox, TextBox.BackgroundProperty, "ButtonBrush", _dynamicThemeSyncs);
        TrackTheme(_commandOutputBox, TextBox.ForegroundProperty, "PrimaryTextBrush", _dynamicThemeSyncs);
        TrackTheme(_commandOutputBox, TextBox.BorderBrushProperty, "SurfaceBorderBrush", _dynamicThemeSyncs);
        panel.Children.Add(_commandOutputBox);
        host.Children.Add(CreateViewCard(panel));
        UpdateCommandRiskLabel();
        UpdateCommandControls();

        AddViewHeading(host, "Git Tools");
        var tools = AddViewActionGrid(host, 4);
        void AddTool(string label, string tip, Func<Task> action, int row, int column)
        {
            var b = CreateViewActionButton(null, label, tip, action);
            b.Padding = new Thickness(6, 6);
            PlaceInGrid(b, tools, row, column);
        }
        AddTool("Reflog", "Browse reflog entries and recover commits or branches", ShowReflogDialogAsync, 0, 0);
        AddTool("Bisect", "Run a guided bisect session", ShowBisectDialogAsync, 0, 1);
        AddTool("Config", "Inspect and edit Git configuration by scope", ShowConfigDialogAsync, 1, 0);
        AddTool("Hooks", "Inspect hooks, signing, and credential settings", ShowHooksDialogAsync, 1, 1);
        AddTool("Diagnostics", "Check Git version, environment, fsck, and object counts", ShowDiagnosticsDialogAsync, 2, 0);
        AddTool("Patches", "Export, apply, inspect, and import patches or bundles", ShowPatchBundleDialogAsync, 2, 1);
        AddTool("Search Tools", "Describe, blame, grep, archive, clean, and sparse-checkout", ShowSearchToolsDialogAsync, 3, 0);
        AddTool("Ignore File", "Edit .gitignore or the local exclude file", ShowIgnoreEditorAsync, 3, 1);
    }

    private void UpdateCommandRiskLabel()
    {
        if (_commandRiskLabel is null) return;
        if (string.IsNullOrWhiteSpace(_commandInput))
        {
            _commandRiskLabel.Text = "Enter a Git command.";
            _commandRiskLabel.Foreground = GetWindowBrush("MutedTextBrush");
            return;
        }
        try
        {
            var plan = GitCommandLine.BuildPlan(_commandInput);
            _commandRiskLabel.Text = plan.Risk switch
            {
                GitCommandRisk.ReadOnly => "Read-only: this command does not change the repository.",
                GitCommandRisk.Modifying => "Changes repository state: " + plan.Display,
                _ => "Warning: " + plan.Warning + " Command: " + plan.Display
            };
            _commandRiskLabel.Foreground = GetWindowBrush(plan.Risk switch
            {
                GitCommandRisk.ReadOnly => "MutedTextBrush",
                GitCommandRisk.Modifying => "WarningBrush",
                _ => "DangerBrush"
            });
        }
        catch (Exception ex)
        {
            _commandRiskLabel.Text = ex.Message;
            _commandRiskLabel.Foreground = GetWindowBrush("DangerBrush");
        }
    }

    private void UpdateCommandControls()
    {
        if (_commandInputBox is not null) _commandInputBox.IsEnabled = !_commandRunning;
        if (_commandRunButton is not null) _commandRunButton.IsEnabled = !_commandRunning;
        if (_commandTerminalButton is not null) _commandTerminalButton.IsEnabled = !_commandRunning;
        if (_commandCancelButton is not null) _commandCancelButton.IsVisible = _commandRunning;
        if (_commandCancelHost is not null) _commandCancelHost.IsVisible = _commandRunning;
    }
}
