// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using GitSourceControl;
using Kodo.Editor;
using Kodo.Insight;
using Kodo.Models;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{
    private enum PaletteMode { Files, Commands, Symbols, Line, Commit, NewBranch, Stash }

    private sealed record PaletteCommand(
        string Title,
        string Category,
        string ShortcutId,
        Func<Task> Execute,
        Func<bool>? IsAvailable = null,
        string Keywords = "",
        string Detail = "",
        string Section = "",
        string Badge = "",
        bool KeepOpen = false,
        string Id = "",
        IReadOnlyList<int>? TitleMatches = null,
        IReadOnlyList<int>? DetailMatches = null,
        Func<string>? Confirm = null,
        string FilePath = "",
        string RelativePath = "",
        string SymbolKind = "",
        int SymbolLine = 0);

    private sealed record QuickAccessFile(string Path, string FileName, string Relative, string Directory);
    private sealed record QuickAccessPage(string Text, double TextWidth, double Overflow);

    private const int PaletteMaxResults = 80;
    private const int PaletteMaxFuzzyGap = 20;
    private const int PaletteMaxRecentCommands = 5;
    private const string PaletteCommitPrefix = "> Commit:";
    private const string PaletteNewBranchPrefix = "> New Branch:";
    private const string PaletteStashPrefix = "> Stash:";
    private const double RarePreviewSeconds = 15;
    internal const string DefaultQuickAccessPlaceholder = "Search files (> commands, : line, @ symbol)";
    private const double QuickAccessWelcomeSeconds = 7;
    private const double QuickAccessPageSeconds = 3;
    private const double QuickAccessScrollHoldSeconds = 0.45;
    private const double QuickAccessScrollPixelsPerSecond = 90;
    private const double QuickAccessScrollMaxExtraSeconds = 2.5;
    private const double QuickAccessTextSlack = 16;
    private static readonly bool RarePreviewEnabledThisSession = Random.Shared.Next(1_000_000) == 0;
    private static readonly TimeSpan QuickAccessIndexLifetime = TimeSpan.FromSeconds(15);
    private static readonly Regex PaletteFileLineSuffix = new(@"^(?<query>.*?):(?<line>\d+)(?::(?<column>\d+))?$", RegexOptions.CultureInvariant);
    private static readonly Regex PaletteLineSpec = new(@"^(?<line>\d+)(?:[:,\s]+(?<column>\d+))?$", RegexOptions.CultureInvariant);
    private static readonly string[] LspSymbolKindNames =
    [
        "", "File", "Module", "Namespace", "Package", "Class", "Method", "Property", "Field", "Constructor", "Enum",
        "Interface", "Function", "Variable", "Constant", "String", "Number", "Boolean", "Array", "Object", "Key",
        "Null", "Enum Member", "Struct", "Event", "Operator", "Type Parameter",
    ];

    private Grid? _commandPaletteOverlay;
    private Border? _commandPaletteCard;
    private ScrollViewer? _commandPaletteScroll;
    private StackPanel? _commandPaletteList;
    private StackPanel? _commandPaletteListHost;
    private readonly Dictionary<PaletteMode, PaletteRowCache> _paletteRowCache = [];
    private TextBlock? _commandPaletteStatus;
    private TextBlock? _commandPalettePreviewText;
    private TextBlock? _quickAccessRarePreviewText;
    private DispatcherTimer? _rarePreviewTimer;
    private bool _rarePreviewExpired;
    private string _quickAccessIdleText = string.Empty;
    private List<QuickAccessPage> _quickAccessPages = [];
    private int _quickAccessPageIndex;
    private DispatcherTimer? _quickAccessPageTimer;
    private DispatcherTimer? _quickAccessScrollTimer;
    private DateTime _quickAccessScrollStartedAtUtc;
    private double _quickAccessPageScrollDistance;
    private int _quickAccessIdlePageVersion;
    private int _quickAccessWelcomeVersion;
    private bool _quickAccessSuppressPagePulse;
    private bool _quickAccessWelcomeActive;
    private Grid? _quickAccessHintHost;
    private Border? _quickAccessPlaceholderClip;
    private TextBlock? _quickAccessPlaceholderText;
    private readonly Dictionary<TextBox, int> _quickAccessPlaceholderVersions = [];
    private string? _quickAccessActiveHintId;
    private string _quickAccessActiveHintText = string.Empty;
    private string _quickAccessActiveHintCommandId = string.Empty;
    private Dictionary<string, string>? _quickAccessShortcutMapCache;
    private DispatcherTimer? _quickAccessHintTimer;
    private QuickAccessHintEngine? _quickAccessHintEngine;
    private InsightLearningSnapshot? _quickAccessInsightSnapshot;
    private TextBlock? _quickAccessWelcomeText;
    private DispatcherTimer? _quickAccessWelcomeTimer;
    private bool _quickAccessWelcomeShown;
    private bool _quickAccessHintsReady;
    private Grid? _paletteCachedOverlay;
    private bool _paletteCachedUsesOverlaySearchBox;
    private Border? _commandPaletteCachedCard;
    private ScrollViewer? _commandPaletteCachedScroll;
    private StackPanel? _commandPaletteCachedList;
    private TextBlock? _commandPaletteCachedStatus;
    private TextBlock? _commandPaletteModeLabel;
    private TextBlock? _commandPaletteCachedPreview;
    private TextBox? _commandPaletteSearchBox;
    private TextBox? _commandPaletteCachedSearchBox;
    private TextBox? _quickAccessSearchBox;
    private bool _commandPaletteUsesOverlaySearchBox;
    private List<PaletteCommand> _commandPaletteCommands = [];
    private List<PaletteCommand> _filteredPaletteCommands = [];
    private readonly List<(Button Row, Border Accent)> _paletteRows = [];
    private readonly List<string> _recentPaletteCommands = [];
    private int _paletteSelectedIndex = -1;
    private Button? _palettePressedRow;
    private bool _palettePointerActivated;
    private bool _paletteShortcutIsCommands;
    private bool _suppressQuickAccessTextChanged;
    private bool _isCommandPaletteRarePreviewVisible = RarePreviewEnabledThisSession;

    internal const double MinCommandPaletteWidth = 320;
    internal const double MinQuickAccessFrameWidth = 140;
    internal const double MaxCommandPaletteWidth = 760;

    internal static double NormalizeCommandPaletteWidth(double value) =>
        double.IsFinite(value)
            ? Math.Clamp(value, MinCommandPaletteWidth, MaxCommandPaletteWidth)
            : AppSettings.DefaultCommandPaletteWidth;

    private double _commandPaletteWidth = AppSettings.DefaultCommandPaletteWidth;
    private Action? _commandPaletteSyncLayout;
    private double _lastQuickAccessFrameWidth;
    private bool _isResizingCommandPalette;
    private bool _commandPaletteResizeFromLeft;
    private double _commandPaletteResizeStartX;
    private double _commandPaletteResizeStartWidth;
    private bool _isResizingQuickAccessSearch;
    private bool _quickAccessResizeFromLeft;
    private double _quickAccessResizeStartX;
    private double _quickAccessResizeStartWidth;

    public double CommandPaletteWidth
    {
        get => _commandPaletteWidth;
        set
        {
            var normalized = NormalizeCommandPaletteWidth(value);
            if (Math.Abs(_commandPaletteWidth - normalized) < 0.5) return;
            _commandPaletteWidth = normalized;
            OnPropertyChanged();
            CenterQuickAccessSearchFrame();
            _commandPaletteSyncLayout?.Invoke();
            SaveSettings(immediate: false);
        }
    }

    private double GetEffectiveCommandPaletteWidth() => GetFrameGeometry().Width;

    private (double Width, double Delta) GetFrameGeometry()
    {
        var frame = this.FindControl<Border>("QuickAccessSearchFrame");
        if (frame?.Parent is not Panel host || host.Bounds.Width <= 0 ||
            Content is not Grid root || root.Bounds.Width <= 0)
            return (CommandPaletteWidth, 0);
        if (host.TranslatePoint(new Point(0, 0), root) is not { } origin)
            return (CommandPaletteWidth, 0);

        var windowCenter = root.Bounds.Width / 2 - origin.X;
        var delta = windowCenter - host.Bounds.Width / 2;
        if (string.Equals(host.Name, "AtlasHeaderPaletteHost", StringComparison.Ordinal))
            return HeaderFrameGeometry(host, windowCenter, delta, "AtlasHeaderBrand", "AtlasHeaderActions");
        if (string.Equals(host.Name, "SettingsHeaderPaletteHost", StringComparison.Ordinal))
            return HeaderFrameGeometry(host, windowCenter, delta, null, "SettingsHeaderActions");
        if (string.Equals(host.Name, "InsightHeaderPaletteHost", StringComparison.Ordinal))
            return HeaderFrameGeometry(host, windowCenter, delta, "InsightHeaderBrand", "InsightHeaderActions");
        if (string.Equals(host.Name, "MarketplaceHeaderPaletteHost", StringComparison.Ordinal))
            return HeaderFrameGeometry(host, windowCenter, delta, "MarketplaceHeaderBrand", "MarketplaceHeaderActions");

        var brandRight = NaturalHorizontalWidth(this.FindControl<StackPanel>("TopBarBrandPanel"));
        var toolbarWidth = NaturalHorizontalWidth(this.FindControl<StackPanel>("TopBarRightToolbarStack"));
        if (brandRight <= 0 || toolbarWidth <= 0)
            return (_lastQuickAccessFrameWidth > 0 ? _lastQuickAccessFrameWidth : CommandPaletteWidth, delta);

        var buttonsLeft = host.Bounds.Width - toolbarWidth;
        var width = CenteredFrameWidth(CommandPaletteWidth, windowCenter, brandRight, buttonsLeft);
        _lastQuickAccessFrameWidth = width;
        return (width, delta);
    }

    private (double Width, double Delta) HeaderFrameGeometry(
        Panel host, double windowCenter, double delta, string? brandName, string actionsName)
    {
        var fallback = Math.Min(CommandPaletteWidth, host.Bounds.Width);
        if (host.Parent is not Grid header)
            return (fallback, 0);

        var actions = FindNamedDescendant<Control>(header, actionsName);
        if (actions is null || actions.Bounds.Width <= 0)
            return (fallback, 0);

        var offset = host.Bounds.X;
        var brandRight = 0.0;
        if (brandName is not null)
        {
            var brand = FindNamedDescendant<Control>(header, brandName);
            if (brand is null || brand.Bounds.Width <= 0)
                return (fallback, 0);
            brandRight = brand.Bounds.Right + header.ColumnSpacing - offset;
        }

        var actionsLeft = actions.Bounds.X - header.ColumnSpacing - offset;
        var width = Math.Min(CenteredFrameWidth(CommandPaletteWidth, windowCenter, brandRight, actionsLeft), host.Bounds.Width);
        if (width < MinQuickAccessFrameWidth)
            return (fallback, 0);
        return (width, delta);
    }

    private double FrameResultsTop(double frameTop, double frameHeight) =>
        frameTop + frameHeight + 20;

    private double TopBarResultsTop(Visual overlay)
    {
        if (this.FindControl<Grid>("ContentRegionGrid") is not { } content) return 0;

        foreach (var child in content.Children)
        {
            if (child is not Control control || Grid.GetRow(control) != 0) continue;
            if (control.TranslatePoint(new Point(0, 0), overlay) is not { } origin) continue;
            return origin.Y + control.Bounds.Height;
        }

        return 0;
    }

    internal static double CenteredFrameWidth(double requested, double windowCenter, double leftEdge, double rightEdge)
    {
        const double gap = 12;
        var leftRoom = (windowCenter - leftEdge - gap) * 2;
        var rightRoom = (rightEdge - windowCenter - gap) * 2;
        return Math.Max(0, Math.Min(requested, Math.Min(leftRoom, rightRoom)));
    }

    private void MoveQuickAccessPaletteToPageHeader(Control? pageRoot, string hostName)
    {
        if (this.FindControl<Border>("QuickAccessSearchFrame") is not { } frame) return;
        if (pageRoot is null) return;
        if (FindNamedDescendant<Panel>(pageRoot, hostName) is not { } host) return;
        if (ReferenceEquals(frame.Parent, host)) return;

        if (frame.Parent is Panel current)
            current.Children.Remove(frame);

        host.Children.Add(frame);
        frame.HorizontalAlignment = HorizontalAlignment.Center;
        CenterQuickAccessSearchFrame();
        RefreshOpenCommandPaletteLayout();
    }

    private void RestoreQuickAccessPaletteHome()
    {
        if (this.FindControl<Border>("QuickAccessSearchFrame") is not { } frame) return;
        if (frame.Parent is not Panel current) return;
        if (Array.IndexOf(PageHeaderPaletteHosts, current.Name) < 0) return;
        if (this.FindControl<Grid>("TopBarGrid") is not { } topBar) return;

        current.Children.Remove(frame);
        topBar.Children.Add(frame);
        Grid.SetColumn(frame, 0);
        Grid.SetColumnSpan(frame, 3);
        frame.HorizontalAlignment = HorizontalAlignment.Center;
        CenterQuickAccessSearchFrame();
        RefreshOpenCommandPaletteLayout();
    }

    private void RefreshOpenCommandPaletteLayout()
    {
        if (_commandPaletteOverlay is not { IsVisible: true })
            return;
        Dispatcher.UIThread.Post(() => _commandPaletteSyncLayout?.Invoke(), DispatcherPriority.Loaded);
    }

    private static readonly string[] PageHeaderPaletteHosts =
    [
        "AtlasHeaderPaletteHost", "SettingsHeaderPaletteHost", "InsightHeaderPaletteHost", "MarketplaceHeaderPaletteHost",
    ];

    private bool IsQuickAccessFramePageVisible =>
        IsHomeOrEditorPageVisible || IsSettingsPageVisible || IsInsightPageVisible || IsMarketplacePageVisible;

    private bool CanUseInlineQuickAccessSearchBox() =>
        IsQuickAccessFramePageVisible && _quickAccessSearchBox is { IsEffectivelyVisible: true };

    private static T? FindNamedDescendant<T>(Control root, string name) where T : Control
    {
        if (root is T match && string.Equals(match.Name, name, StringComparison.Ordinal)) return match;
        foreach (var descendant in root.GetLogicalDescendants())
            if (descendant is T candidate && string.Equals(candidate.Name, name, StringComparison.Ordinal))
                return candidate;
        return null;
    }

    private static double NaturalHorizontalWidth(StackPanel? stack)
    {
        if (stack is null)
            return 0;

        double width = 0;
        double spacingTotal = 0;
        foreach (var child in stack.Children.OfType<Control>())
        {
            width += child.DesiredSize.Width;
            spacingTotal += stack.Spacing;
        }
        return width + Math.Max(0, spacingTotal - stack.Spacing);
    }

    public bool IsCommandPaletteRarePreviewVisible
    {
        get => _isCommandPaletteRarePreviewVisible;
        private set
        {
            if (_isCommandPaletteRarePreviewVisible == value) return;
            _isCommandPaletteRarePreviewVisible = value;
            OnPropertyChanged();
        }
    }

    private void InitializeQuickAccessPlaceholder()
    {
        _quickAccessSearchBox = this.FindControl<TextBox>("QuickAccessSearchBox");
        if (_quickAccessSearchBox is { } searchBox)
        {
            searchBox.SizeChanged -= QuickAccessSearchBox_OnSizeChanged;
            searchBox.SizeChanged += QuickAccessSearchBox_OnSizeChanged;
        }
        _quickAccessHintHost = this.FindControl<Grid>("QuickAccessHintHost");
        _quickAccessRarePreviewText = this.FindControl<TextBlock>("QuickAccessRarePreviewText");
        _quickAccessPlaceholderClip = this.FindControl<Border>("QuickAccessPlaceholderClip");
        _quickAccessPlaceholderText = this.FindControl<TextBlock>("QuickAccessPlaceholderText");
        _quickAccessWelcomeText = this.FindControl<TextBlock>("QuickAccessWelcomeText");
        if (_quickAccessPlaceholderText is not null && _quickAccessSearchBox is { } box)
        {
            _quickAccessPlaceholderText.FontFamily = box.FontFamily;
            _quickAccessPlaceholderText.FontStyle = box.FontStyle;
            _quickAccessPlaceholderText.FontWeight = box.FontWeight;
            _quickAccessPlaceholderText.FontSize = box.FontSize;
        }
        RefreshQuickAccessIdlePlaceholder();
        Dispatcher.UIThread.Post(() =>
        {
            MatchQuickAccessIdleTextStyles();
            ShowQuickAccessWelcome();
        }, DispatcherPriority.Loaded);

        OnPropertyChanged(nameof(IsCommandPaletteRarePreviewVisible));
        StartRarePreviewTimerWhenVisible();
    }
    private string? _quickAccessIndexedFolder;
    private bool _quickAccessIndexing;
    private DateTime _quickAccessIndexedAtUtc = DateTime.MinValue;
    private List<QuickAccessFile> _quickAccessWorkspaceEntries = [];
    private HashSet<string> _quickAccessWorkspacePaths = new(FileSystemPaths.Comparer);
    private List<QuickAccessFile> _quickAccessExtraEntries = [];
    private List<QuickAccessFile> _quickAccessOpenEntries = [];
    private List<QuickAccessFile> _quickAccessRecentEntries = [];
    private Dictionary<string, int> _quickAccessBoosts = new(FileSystemPaths.Comparer);

    private List<(string Name, string Kind, int Offset)>? _paletteSymbols;
    private bool _paletteSymbolsLoading;
    private int _paletteSymbolsVersion;
    private List<GitBranch>? _paletteGitBranches;
    private bool _paletteGitBranchesLoading;
    private int _paletteGitBranchesVersion;
    private bool _paletteCommitRunning;

    private static PaletteMode GetPaletteMode(string? rawText, out string query)
    {
        var raw = (rawText ?? string.Empty).TrimStart();
        if (raw.StartsWith(PaletteCommitPrefix, StringComparison.OrdinalIgnoreCase))
        {
            query = raw[PaletteCommitPrefix.Length..].Trim();
            return PaletteMode.Commit;
        }
        if (raw.StartsWith(PaletteNewBranchPrefix, StringComparison.OrdinalIgnoreCase))
        {
            query = raw[PaletteNewBranchPrefix.Length..].Trim();
            return PaletteMode.NewBranch;
        }
        if (raw.StartsWith(PaletteStashPrefix, StringComparison.OrdinalIgnoreCase))
        {
            query = raw[PaletteStashPrefix.Length..].Trim();
            return PaletteMode.Stash;
        }
        if (raw.StartsWith('>')) { query = raw[1..].Trim(); return PaletteMode.Commands; }
        if (raw.StartsWith('@')) { query = raw[1..].Trim(); return PaletteMode.Symbols; }
        if (raw.StartsWith(':')) { query = raw[1..].Trim(); return PaletteMode.Line; }
        query = raw.Trim();
        return PaletteMode.Files;
    }

    private static bool IsKodoTaglineQuery(string? text)
    {
        var normalized = string.Concat((text ?? string.Empty).Where(char.IsLetterOrDigit));
        return normalized.Equals("Codefaststaylight", StringComparison.OrdinalIgnoreCase);
    }

    private System.Diagnostics.Stopwatch? _paletteTraceWatch;

    private void PaletteTrace(string stage)
    {
        if (_paletteTraceWatch is null) return;
        StartupTrace.Interaction("palette", _paletteTraceWatch.ElapsedMilliseconds, stage);
    }

    private static bool PaletteEntriesMatch(List<PaletteCommand> previous, List<PaletteCommand> current)
    {
        if (previous.Count != current.Count) return false;
        for (var i = 0; i < current.Count; i++)
        {
            var a = previous[i];
            var b = current[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) ||
                !string.Equals(a.Title, b.Title, StringComparison.Ordinal) ||
                !string.Equals(a.Detail, b.Detail, StringComparison.Ordinal) ||
                !string.Equals(a.Section, b.Section, StringComparison.Ordinal) ||
                !string.Equals(a.Badge, b.Badge, StringComparison.Ordinal) ||
                !string.Equals(a.ShortcutId, b.ShortcutId, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private void ShowCommandPalette(bool commandsOnly = false, string? prefix = null)
    {
        NoteQuickAccessHintIgnored();
        DismissQuickAccessWelcome();
        HideQuickAccessPlaceholderOverlay();
        StopQuickAccessPageTimer();
        _paletteTraceWatch = StartupTrace.IsUiTraceEnabled ? System.Diagnostics.Stopwatch.StartNew() : null;
        PaletteTrace("begin");
        _quickAccessSearchBox ??= this.FindControl<TextBox>("QuickAccessSearchBox");
        var useOverlaySearchBox = !CanUseInlineQuickAccessSearchBox();
        var paletteSearchBox = useOverlaySearchBox
            ? new TextBox
            {
                FontSize = 13,
                Padding = new Thickness(10, 8),
                Margin = new Thickness(4, 4, 4, 8),
                Background = ButtonBrush,
                Foreground = PrimaryTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                PlaceholderText = "Search files, commands, symbols, or lines",
            }
            : _quickAccessSearchBox;
        if (paletteSearchBox is null)
            return;

        var initialText = commandsOnly ? ">" : prefix ?? _quickAccessSearchBox?.Text;
        if (_commandPaletteOverlay is { IsVisible: true })
        {
            if (initialText is not null)
                SetPaletteText(initialText);
            _commandPaletteSearchBox?.Focus();
            return;
        }

        if (Content is not Grid root)
            return;

        if (_paletteCachedOverlay is { } cachedOverlay &&
            ReferenceEquals(cachedOverlay.Parent, root) &&
            _paletteCachedUsesOverlaySearchBox == useOverlaySearchBox &&
            (!useOverlaySearchBox || _commandPaletteCachedSearchBox is not null) &&
            _commandPaletteCachedList is { } cachedList)
        {
            if (useOverlaySearchBox && _commandPaletteCachedSearchBox is { } cachedSearchBox)
                paletteSearchBox = cachedSearchBox;
            _commandPaletteOverlay = cachedOverlay;
            _commandPaletteCard = _commandPaletteCachedCard;
            _commandPaletteScroll = _commandPaletteCachedScroll;
            _commandPaletteListHost = cachedList;
            _commandPaletteList = null;
            _commandPaletteStatus = _commandPaletteCachedStatus;
            _commandPalettePreviewText = _commandPaletteCachedPreview;
            _commandPaletteSearchBox = paletteSearchBox;
            _commandPaletteUsesOverlaySearchBox = useOverlaySearchBox;
            if (useOverlaySearchBox)
            {
                paletteSearchBox.TextChanged += CommandPalettePopupSearchBox_OnTextChanged;
                paletteSearchBox.KeyDown += CommandPaletteSearch_OnKeyDown;
            }
            cachedOverlay.IsVisible = true;
            AddHandler(InputElement.PointerPressedEvent, PaletteWindowPointerPressed, RoutingStrategies.Tunnel);
            IsCommandPaletteRarePreviewVisible = IsRarePreviewAvailable;
            var reuseText = commandsOnly ? ">" : prefix ?? string.Empty;
            _suppressQuickAccessTextChanged = true;
            try
            {
                paletteSearchBox.Text = reuseText;
                paletteSearchBox.CaretIndex = reuseText.Length;
            }
            finally { _suppressQuickAccessTextChanged = false; }
            _commandPaletteSyncLayout?.Invoke();
            RefreshCommandPaletteResults();
            PaletteTrace("reused cached overlay");
            Dispatcher.UIThread.Post(() => _commandPaletteSearchBox?.Focus(), DispatcherPriority.Input);
            _paletteTraceWatch = null;
            return;
        }

        _commandPaletteCommands = BuildCommandPaletteCommands();
        PaletteTrace("commands built");
        _paletteSymbols = null;
        _paletteSymbolsLoading = false;
        _paletteSymbolsVersion++;
        _paletteGitBranches = null;
        _paletteGitBranchesLoading = false;
        _paletteGitBranchesVersion++;
        RebuildQuickAccessExtras();
        PaletteTrace("quick access extras rebuilt");
        StartQuickAccessFileIndex();
        PaletteTrace("file index started");

        var listHost = new StackPanel { Orientation = Orientation.Vertical };
        var scroll = new ScrollViewer
        {
            Content = listHost,
            MaxHeight = 460,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var status = new TextBlock
        {
            FontSize = 11,
            Foreground = MutedTextBrush,
            Margin = new Thickness(10, 6, 10, 2),
            IsVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var body = new Grid
        {
            RowDefinitions = useOverlaySearchBox ? new RowDefinitions("Auto,Auto,*,Auto") : new RowDefinitions("*,Auto")
        };
        _commandPaletteModeLabel = null;
        if (useOverlaySearchBox)
        {
            var modeHeader = CreatePaletteModeHeader(out var modeLabel);
            body.Children.Add(modeHeader);
            Grid.SetRow(modeHeader, 0);
            _commandPaletteModeLabel = modeLabel;
            var searchRow = new Grid();
            searchRow.Children.Add(paletteSearchBox);
            _commandPalettePreviewText = CreateRareCommandPalettePreviewText();
            searchRow.Children.Add(_commandPalettePreviewText);
            body.Children.Add(searchRow);
            Grid.SetRow(searchRow, 1);
        }
        body.Children.Add(scroll);
        body.Children.Add(status);
        Grid.SetRow(scroll, useOverlaySearchBox ? 2 : 0);
        Grid.SetRow(status, useOverlaySearchBox ? 3 : 1);

        var card = new Border
        {
            Background = CardBrush,
            BorderBrush = SurfaceBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Padding = new Thickness(6),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 14, Spread = 0, Color = Color.FromArgb(55, 0, 0, 0) }),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            ClipToBounds = true,
            Opacity = AnimationKit.ReduceMotion ? 1d : 0d,
            RenderTransform = AnimationKit.ReduceMotion ? null : AnimationKit.PresetLift(18),
        };
        var cardContent = new Grid();
        cardContent.Children.Add(body);
        cardContent.Children.Add(CreateCommandPaletteResizeGrip(isLeft: true));
        cardContent.Children.Add(CreateCommandPaletteResizeGrip(isLeft: false));
        card.Child = cardContent;
        var overlay = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        overlay.Children.Add(new Border
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        });
        overlay.Children.Add(card);

        void SyncLayout()
        {
            var frame = useOverlaySearchBox ? null : this.FindControl<Border>("QuickAccessSearchFrame");
            if (frame is not { IsEffectivelyVisible: true })
                frame = null;
            var frameWidth = frame is null ? CommandPaletteWidth : GetEffectiveCommandPaletteWidth();
            var available = overlay.Bounds.Width > 0 ? Math.Max(1, overlay.Bounds.Width - 16) : frameWidth;
            card.Width = Math.Max(MinCommandPaletteWidth, Math.Min(frameWidth, available));
            var resultsTop = useOverlaySearchBox ? 64d : Math.Max(8, TopBarResultsTop(overlay) + 20);
            if (frame is not null && overlay.Bounds.Width > 0)
            {
                var frameOrigin = frame.TranslatePoint(new Point(0, 0), overlay);
                if (frameOrigin is { } origin)
                {
                    var left = Math.Clamp(origin.X + frame.Bounds.Width / 2 - card.Width / 2, 8, Math.Max(8, overlay.Bounds.Width - card.Width - 8));
                    resultsTop = Math.Max(8, FrameResultsTop(origin.Y, frame.Bounds.Height));
                    card.Margin = new Thickness(left, resultsTop, 0, 0);
                }
            }
            else if (overlay.Bounds.Width > 0)
            {
                var content = this.FindControl<Grid>("ContentRegionGrid");
                if (content?.TranslatePoint(new Point(0, 0), overlay) is { } contentOrigin)
                {
                    var left = Math.Clamp(
                        contentOrigin.X + (content.Bounds.Width - card.Width) / 2,
                        8,
                        Math.Max(8, overlay.Bounds.Width - card.Width - 8));
                    card.Margin = new Thickness(left, resultsTop, 0, 0);
                }
                else
                {
                    card.Margin = new Thickness(Math.Max(8, (overlay.Bounds.Width - card.Width) / 2), resultsTop, 0, 0);
                }
            }
            if (overlay.Bounds.Height > 0)
                card.MaxHeight = Math.Max(180, overlay.Bounds.Height - resultsTop - 30);
            scroll.MaxHeight = overlay.Bounds.Height > 0 ? Math.Clamp(overlay.Bounds.Height - resultsTop - 30, 120, 460) : 460;
        }
        _commandPaletteSyncLayout = SyncLayout;

        Grid.SetRow(overlay, 1);
        Grid.SetColumnSpan(overlay, Math.Max(1, root.ColumnDefinitions.Count));
        root.Children.Add(overlay);
        PaletteTrace("overlay tree attached");
        overlay.ZIndex = int.MaxValue;
        SyncLayout();
        PaletteTrace("layout synced");
        overlay.SizeChanged += (_, _) => SyncLayout();
        overlay.LayoutUpdated += (_, _) => SyncLayout();

        card.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            _palettePointerActivated = false;
            _palettePressedRow = FindPaletteRow(e.Source as Visual);
            _commandPaletteSearchBox?.Focus();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        card.AddHandler(InputElement.PointerReleasedEvent, async (_, e) =>
        {
            var pressedRow = _palettePressedRow;
            _palettePressedRow = null;
            if (pressedRow is null || e.InitialPressMouseButton != MouseButton.Left) return;
            if (_commandPaletteOverlay is not { IsVisible: true }) return;

            var releasePoint = e.GetPosition(pressedRow);
            if (releasePoint.X < 0 || releasePoint.Y < 0 ||
                releasePoint.X > pressedRow.Bounds.Width || releasePoint.Y > pressedRow.Bounds.Height)
                return;

            var index = _paletteRows.FindIndex(entry => ReferenceEquals(entry.Row, pressedRow));
            if (index < 0) return;
            _palettePointerActivated = true;
            await ActivatePaletteRowAsync(index);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        AddHandler(InputElement.PointerPressedEvent, PaletteWindowPointerPressed, RoutingStrategies.Tunnel);

        _commandPaletteOverlay = overlay;
        _commandPaletteCard = card;
        _commandPaletteScroll = scroll;
        _commandPaletteListHost = listHost;
        _commandPaletteList = null;
        _paletteRowCache.Clear();
        _paletteRows.Clear();
        _commandPaletteStatus = status;
        _commandPaletteSearchBox = paletteSearchBox;
        _commandPaletteCachedSearchBox = useOverlaySearchBox ? paletteSearchBox : null;
        _commandPaletteUsesOverlaySearchBox = useOverlaySearchBox;
        Dispatcher.UIThread.Post(() => AnimationKit.FadeIn(card, 170, 18), DispatcherPriority.Loaded);
        if (useOverlaySearchBox)
        {
            paletteSearchBox.TextChanged += CommandPalettePopupSearchBox_OnTextChanged;
            paletteSearchBox.KeyDown += CommandPaletteSearch_OnKeyDown;
        }

        if (initialText is not null)
        {
            _suppressQuickAccessTextChanged = true;
            try
            {
                _commandPaletteSearchBox.Text = initialText;
                _commandPaletteSearchBox.CaretIndex = initialText.Length;
            }
            finally { _suppressQuickAccessTextChanged = false; }
        }
        RefreshCommandPaletteResults();
        PaletteTrace("results populated");
        _paletteCachedOverlay = overlay;
        _paletteCachedUsesOverlaySearchBox = useOverlaySearchBox;
        _commandPaletteCachedCard = card;
        _commandPaletteCachedScroll = scroll;
        _commandPaletteCachedList = listHost;
        _commandPaletteCachedStatus = status;
        _commandPaletteCachedPreview = _commandPalettePreviewText;
        Dispatcher.UIThread.Post(() => _commandPaletteSearchBox?.Focus(), DispatcherPriority.Input);
        _paletteTraceWatch = null;
    }

    private void ReopenCommandPaletteForLayout()
    {
        var text = _commandPaletteSearchBox?.Text ?? string.Empty;
        Dispatcher.UIThread.Post(() =>
        {
            DismissCommandPalette(restoreFocus: false);
            ShowCommandPalette(prefix: text);
        }, DispatcherPriority.Background);
    }

    private TextBlock CreateRareCommandPalettePreviewText()
    {
        var inlines = new Avalonia.Controls.Documents.InlineCollection
        {
            new Avalonia.Controls.Documents.Run("Code fast, stay "),
            new Avalonia.Controls.Documents.Run("light") { Foreground = AccentBrush },
            new Avalonia.Controls.Documents.Run("."),
        };
        return new TextBlock
        {
            FontSize = 13,
            Margin = new Thickness(2, 0),
            Foreground = _quickAccessSearchBox?.PlaceholderForeground ?? PrimaryTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            IsVisible = IsCommandPaletteRarePreviewVisible,
            Inlines = inlines,
        };
    }

    private bool IsRarePreviewAvailable => RarePreviewEnabledThisSession && !_rarePreviewExpired;

    private static string PlaceholderForMode(PaletteMode mode) => mode switch
    {
        PaletteMode.Commands => "Show and Run Commands",
        PaletteMode.Symbols => "Go to Symbol in File",
        PaletteMode.Line => "Go to Line",
        PaletteMode.Commit => "Commit message (Enter to commit, Esc to cancel)",
        PaletteMode.NewBranch => "Branch name (Enter to create, Esc to cancel)",
        PaletteMode.Stash => "Stash message, optional (Enter to stash, Esc to cancel)",
        _ => "Search files by name (: line, @ symbol, > commands)",
    };

    private void StartRarePreviewTimerWhenVisible()
    {
        if (!IsRarePreviewAvailable || _rarePreviewTimer is not null || _quickAccessSearchBox is not { } box)
            return;
        if (box.IsEffectivelyVisible)
        {
            StartRarePreviewTimer();
            return;
        }

        void OnLayout(object? sender, EventArgs e)
        {
            if (_rarePreviewTimer is not null || _rarePreviewExpired)
            {
                LayoutUpdated -= OnLayout;
                return;
            }
            if (!box.IsEffectivelyVisible)
                return;
            LayoutUpdated -= OnLayout;
            StartRarePreviewTimer();
        }

        LayoutUpdated += OnLayout;
    }

    private void StartRarePreviewTimer()
    {
        if (_rarePreviewTimer is not null || _rarePreviewExpired)
            return;
        _rarePreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(RarePreviewSeconds) };
        _rarePreviewTimer.Tick += (_, _) => ExpireRarePreview();
        _rarePreviewTimer.Start();
    }

    private void ExpireRarePreview()
    {
        if (_rarePreviewExpired)
            return;
        _rarePreviewExpired = true;
        _rarePreviewTimer?.Stop();
        _rarePreviewTimer = null;
        if (_commandPalettePreviewText is { IsVisible: true } preview)
            AnimationKit.Pulse(preview, 0.25, 200);
        if (_quickAccessRarePreviewText is { IsVisible: true } quickAccessPreview)
            AnimationKit.Pulse(quickAccessPreview, 0.25, 200);
        var restoreTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(210) };
        restoreTimer.Tick += (_, _) =>
        {
            restoreTimer.Stop();
            RestorePalettePlaceholder();
        };
        restoreTimer.Start();
    }

    private void RestorePalettePlaceholder()
    {
        IsCommandPaletteRarePreviewVisible = false;
        if (_quickAccessRarePreviewText is { } quickAccessPreview)
            quickAccessPreview.Opacity = 1d;
        if (_commandPalettePreviewText is { } preview)
        {
            preview.IsVisible = false;
            preview.Opacity = 1d;
        }
        RefreshQuickAccessIdlePlaceholder();
        if (_commandPaletteSearchBox is { } paletteSearchBox && !ReferenceEquals(paletteSearchBox, _quickAccessSearchBox))
            ShowQuickAccessPlaceholder(paletteSearchBox, PlaceholderForMode(GetPaletteMode(paletteSearchBox.Text ?? string.Empty, out _)));
    }

    private void RefreshQuickAccessIdlePlaceholder(bool allowNewHint = true)
    {
        if (_quickAccessSearchBox is not { } box) return;
        if (IsRarePreviewAvailable)
        {
            SetQuickAccessIdlePlaceholder(box, string.Empty);
            return;
        }
        if (_commandPaletteOverlay is { IsVisible: true })
        {
            HideQuickAccessPlaceholderOverlay();
            return;
        }

        if (_quickAccessWelcomeActive)
        {
            SetQuickAccessIdlePlaceholder(box, string.Empty);
            return;
        }

        if (!_quickAccessHintsReady)
        {
            if (_quickAccessActiveHintId is not null) ClearQuickAccessHint();
            SetQuickAccessIdlePlaceholder(box, DefaultQuickAccessPlaceholder);
            return;
        }

        if (allowNewHint && EvaluateQuickAccessHint() is { } hint)
        {
            ShowQuickAccessHint(box, hint);
            return;
        }

        _quickAccessActiveHintCommandId = string.Empty;

        if (_quickAccessActiveHintId is not null) ClearQuickAccessHint();
        SetQuickAccessIdlePlaceholder(box, DefaultQuickAccessPlaceholder);
    }

    private QuickAccessHintEngine QuickAccessHintEngine =>
        _quickAccessHintEngine ??= new QuickAccessHintEngine(UserInsight);

    private QuickAccessHintSelection? EvaluateQuickAccessHint() =>
        QuickAccessHintEngine.Evaluate(BuildQuickAccessHintContext());

    private InsightSuggestionContext BuildInsightSuggestionContext()
    {
        var extension = Path.GetExtension(_currentFilePath ?? string.Empty).ToLowerInvariant();
        return new InsightSuggestionContext(
            CurrentInsightFocus(),
            extension,
            IsFolderOpen,
            IsTerminalSupported,
            IsTerminalVisible,
            IsQuickAccessTerminalFocused(),
            IsQuickAccessEditorFocused(),
            IsSearchPanelActive,
            IsGitSourceControlPanelOpen,
            IsAtlasPageVisible,
            IsHomePageVisible,
            IsSplitScreenVisible,
            IsFileExplorerVisible,
            OpenTabs.Count,
            CountDirtyTabs(),
            HasSelection,
            HasDiagnostics,
            IsAutoSaveEnabled,
            HasBookmarks,
            TerminalSessions.Count);
    }

    private QuickAccessHintContext BuildQuickAccessHintContext()
    {
        var editorFocused = IsQuickAccessEditorFocused();
        var terminalFocused = IsQuickAccessTerminalFocused();
        var caret = editorFocused ? QuickAccessCaret() : null;
        var snapshot = QuickAccessInsightSnapshot;
        var suggestion = BuildInsightSuggestionContext();
        var gitStatus = _gitSourceControlIntegration?.CurrentStatusSnapshot;
        var relativePath = ActiveRelativePath();
        var activeFileBookmarks = relativePath is null ? 0 : BookmarkService.ForFile(relativePath).Count;
        var caretLine = caret?.Line ?? 0;
        var caretLineHasBookmark = activeFileBookmarks > 0 && caretLine > 0 &&
            BookmarkService.ForFile(relativePath!).Any(bookmark => bookmark.Line == caretLine);
        var activeFileName = relativePath is null ? string.Empty : Path.GetFileName(relativePath);
        return new QuickAccessHintContext
        {
            UtcNow = DateTime.UtcNow,
            EditorFocused = editorFocused,
            TerminalFocused = terminalFocused,
            HomeVisible = suggestion.HomeVisible,
            AtlasVisible = suggestion.AtlasVisible,
            FolderOpen = suggestion.FolderOpen,
            HasSelection = suggestion.HasSelection,
            HasDiagnostics = suggestion.HasDiagnostics,
            AutoSaveEnabled = suggestion.AutoSaveEnabled,
            SplitVisible = suggestion.SplitVisible,
            HasMultipleOpenEditors = suggestion.OpenEditorCount > 1,
            StickyScrollEnabled = IsStickyScrollEnabled,
            HasBookmarks = suggestion.HasBookmarks,
            TotalBookmarkCount = BookmarkService.GetBookmarks().Count,
            ActiveFileBookmarkCount = activeFileBookmarks,
            CaretLineHasBookmark = caretLineHasBookmark,
            BookmarksPanelVisible = IsBookmarksPanelOpen,
            CaretOnIdentifier = caret?.OnIdentifier == true,
            HiddenTerminalSessionCount = suggestion.TerminalVisible ? 0 : suggestion.TerminalSessionCount,
            ActiveFileName = activeFileName,
            PaletteOpen = _commandPaletteOverlay is { IsVisible: true },
            HintsEnabled = IsQuickAccessHintsEnabled,
            HasHintHistory = UserInsight.HasHintData,
            ShowIntroHint = true,
            TerminalVisible = suggestion.TerminalVisible,
            ExplorerVisible = suggestion.ExplorerVisible,
            CaretLineHasText = caret?.LineHasText == true,
            DirtyTabCount = suggestion.DirtyTabCount,
            CaretLineCount = caret?.LineCount ?? 0,
            CaretIndentLevel = caret?.IndentLevel ?? 0,
            DiagnosticsText = StatusBarDiagnosticsText,
            Focus = suggestion.Focus,
            Extension = suggestion.Extension,
            SearchVisible = suggestion.SearchVisible,
            SourceControlVisible = suggestion.SourceControlVisible,
            MarketplaceVisible = IsMarketplacePageVisible,
            ExtensionUpdatesAvailable = AvailableExtensionUpdatesCount,
            ExtensionUpdateName = MarketplaceExtensions.FirstOrDefault(extension => extension.IsUpdateAvailable)?.Name ?? string.Empty,
            CompilerUpdatesAvailable = AvailableCompilerUpdatesCount,
            CompilerUpdateName = FirstCompilerUpdateName,
            AppUpdateAvailable = IsNewerVersionAvailable,
            AppUpdateVersion = LatestReleaseTag,
            BuildAvailable = IsEditorPageVisible && IsBuildButtonEnabled,
            RunAvailable = IsEditorPageVisible && IsRunButtonEnabled,
            CompilerName = ActiveCompilerDisplayName,
            SourceControlChangeCount = gitStatus?.Changes.Count ?? 0,
            SourceControlStagedCount = gitStatus?.Changes.Count(change => change.IsStaged) ?? 0,
            SourceControlUnstagedCount = gitStatus?.Changes.Count(change => change.IsUnstaged) ?? 0,
            SourceControlAhead = gitStatus?.Ahead ?? 0,
            SourceControlBehind = gitStatus?.Behind ?? 0,
            TerminalSupported = suggestion.TerminalSupported,
            TerminalSessionCount = suggestion.TerminalSessionCount,
            TerminalHasSelection = TerminalHostControl.HasSelection,
            TerminalHasOutput = TerminalHostControl.HasOutput,
            TerminalHasLiveProcess = TerminalHostControl.HasLiveProcess,
            LearningEnabled = snapshot.LearningEnabled,
            PaletteLearningEnabled = snapshot.CommandPaletteLearningEnabled,
            QuickActionsLearningEnabled = snapshot.QuickActionsLearningEnabled,
            QuickActionPreferences = snapshot.QuickActions,
            PalettePreferences = snapshot.CommandPalette,
            QueryAssociations = snapshot.QueryAssociations,
            Shortcuts = BuildQuickAccessShortcutMap(),
            Commands = BuildQuickAccessCommandMap(),
        };
    }

    private Dictionary<string, string> BuildQuickAccessShortcutMap()
    {
        if (_quickAccessShortcutMapCache is { } cached) return cached;
        var shortcuts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in _keybinds.Keys)
        {
            if (!IsKeybindEnabled(id)) continue;
            var text = ShortcutText(id);
            if (text.Length > 0) shortcuts[id] = text;
        }
        _quickAccessShortcutMapCache = shortcuts;
        return shortcuts;
    }

    private Dictionary<string, QuickAccessHintCommand> BuildQuickAccessCommandMap()
    {
        var commands = new Dictionary<string, QuickAccessHintCommand>(StringComparer.Ordinal);
        if (_commandPaletteCommands.Count == 0) _commandPaletteCommands = BuildCommandPaletteCommands();
        foreach (var command in _commandPaletteCommands)
        {
            if (command.Id.Length == 0) continue;
            if (command.IsAvailable?.Invoke() == false) continue;
            var shortcut = command.ShortcutId.Length == 0 || !IsKeybindEnabled(command.ShortcutId)
                ? string.Empty
                : ShortcutText(command.ShortcutId);
            commands[command.Id] = new QuickAccessHintCommand(
                command.Id, command.Title, command.Category, command.ShortcutId, shortcut);
        }
        return commands;
    }

    private void ShowQuickAccessHint(TextBox box, QuickAccessHintSelection selection)
    {
        var changed = !string.Equals(_quickAccessActiveHintId, selection.Id, StringComparison.Ordinal);
        _quickAccessActiveHintId = selection.Id;
        _quickAccessActiveHintText = selection.Text;
        _quickAccessActiveHintCommandId = ResolveQuickAccessHintCommandId(selection);
        SetQuickAccessIdlePlaceholder(box, selection.Text);
        ScheduleInsightSave();
        if (!changed) return;
        OnPropertyChanged(nameof(HasQuickAccessHintData));
        StartQuickAccessHintTimer();
    }

    private string ResolveQuickAccessHintCommandId(QuickAccessHintSelection selection)
    {
        if (selection.CommandId.Length > 0) return selection.CommandId;
        if (selection.ShortcutId.Length == 0) return string.Empty;
        foreach (var command in BuildQuickAccessCommandMap().Values)
        {
            if (string.Equals(command.ShortcutId, selection.ShortcutId, StringComparison.Ordinal))
                return command.Id;
        }
        return string.Empty;
    }

    internal bool HasRunnableQuickAccessHint =>
        _quickAccessActiveHintId is not null && _quickAccessActiveHintCommandId.Length > 0;

    internal bool TryRunActiveQuickAccessHint()
    {
        if (!HasRunnableQuickAccessHint) return false;
        var commandId = _quickAccessActiveHintCommandId;
        var command = _commandPaletteCommands.FirstOrDefault(entry => string.Equals(entry.Id, commandId, StringComparison.Ordinal));
        if (command is null || command.IsAvailable?.Invoke() == false) return false;
        if (QuickActionIdentity.IsSettingsChangeCommand(command.Id)) return false;
        var acceptedHintId = _quickAccessActiveHintId ?? string.Empty;
        ClearQuickAccessHint();
        _quickAccessActiveHintCommandId = string.Empty;
        NoteQuickAccessCommandUsed(command.Id, inefficient: false, acceptedHintId: acceptedHintId);
        if (_quickAccessSearchBox is { } box)
            SetQuickAccessIdlePlaceholder(box, DefaultQuickAccessPlaceholder);
        if (command.Id.Length > 0) RecordPaletteCommandSelection(command.Id);
        _ = RunQuickAccessHintCommandAsync(command);
        return true;
    }

    private async Task RunQuickAccessHintCommandAsync(PaletteCommand command)
    {
        try
        {
            _suppressPassiveLearning++;
            try { await command.Execute(); }
            finally { _suppressPassiveLearning--; }
            if (command.Id.Length > 0)
            {
                _suppressPassiveLearning++;
                try { RecordObservedAction(command.Id, inefficientHintUse: false); }
                finally { _suppressPassiveLearning--; }
            }
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Quick Access Hint command '{command.Id}' failed.", ex);
        }
    }

    internal void NoteQuickAccessHintIgnored()
    {
        if (_quickAccessActiveHintId is null) return;
        if (!QuickAccessHintEngine.NoteIgnored(DateTime.UtcNow)) return;
        ScheduleInsightSave();
        _quickAccessInsightSnapshot = null;
        _quickAccessActiveHintId = null;
        _quickAccessActiveHintText = string.Empty;
        _quickAccessActiveHintCommandId = string.Empty;
        StopQuickAccessHintTimer();
        StopQuickAccessPageTimer();
        HideQuickAccessPlaceholderOverlay();
        _quickAccessPages = [];
        _quickAccessPageIndex = 0;
    }

    private void StartQuickAccessHintTimer()
    {
        StopQuickAccessHintTimer();
        var lifetime = QuickAccessHintEngine.HintDisplayLifetime;
        _quickAccessHintTimer = new DispatcherTimer { Interval = lifetime };
        _quickAccessHintTimer.Tick += (_, _) =>
        {
            StopQuickAccessHintTimer();
            QuickAccessHintEngine.NoteExpired(DateTime.UtcNow);
            ClearQuickAccessHint();
            RefreshQuickAccessIdlePlaceholder(allowNewHint: false);
        };
        _quickAccessHintTimer.Start();
    }

    private void StopQuickAccessHintTimer()
    {
        _quickAccessHintTimer?.Stop();
        _quickAccessHintTimer = null;
    }

    internal void NoteQuickAccessShortcutUsed(string shortcutId)
    {
        QuickAccessHintEngine.NoteShortcutUsed(shortcutId, DateTime.UtcNow);
        ScheduleInsightSave();
        _quickAccessInsightSnapshot = null;
        if (_quickAccessActiveHintId is null || QuickAccessHintEngine.HasActiveHint) return;
        _quickAccessActiveHintId = null;
        _quickAccessActiveHintText = string.Empty;
        StopQuickAccessHintTimer();
        StopQuickAccessPageTimer();
        _quickAccessPages = [];
        _quickAccessPageIndex = 0;
        if (_quickAccessSearchBox is { } box)
            SetQuickAccessIdlePlaceholder(box, DefaultQuickAccessPlaceholder);
    }

    internal void NoteQuickAccessCommandUsed(string commandId, bool inefficient = true, string acceptedHintId = "")
    {
        QuickAccessHintEngine.NoteCommandUsed(commandId, DateTime.UtcNow, inefficient, acceptedHintId);
        ScheduleInsightSave();
        _quickAccessInsightSnapshot = null;
        if (_quickAccessActiveHintId is null || QuickAccessHintEngine.HasActiveHint) return;
        _quickAccessActiveHintId = null;
        _quickAccessActiveHintText = string.Empty;
        StopQuickAccessHintTimer();
        StopQuickAccessPageTimer();
        _quickAccessPages = [];
        _quickAccessPageIndex = 0;
        if (_quickAccessSearchBox is { } box)
            SetQuickAccessIdlePlaceholder(box, DefaultQuickAccessPlaceholder);
    }

    private readonly record struct QuickAccessCaretState(
        int Line,
        int Column,
        int LineCount,
        bool SelectionEmpty,
        bool LineHasText,
        bool AtLineStart,
        int IndentLevel,
        bool OnIdentifier);

    private bool IsQuickAccessEditorFocused()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused is null) return IsTextEditorVisible;
        return IsQuickAccessFocusWithin(focused, PrimaryEditorTextBox) ||
               IsQuickAccessFocusWithin(focused, SecondaryEditorTextBox);
    }

    private bool IsQuickAccessTerminalFocused() =>
        IsTerminalVisible &&
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused &&
        IsQuickAccessFocusWithin(focused, TerminalHostControl);

    private static bool IsQuickAccessFocusWithin(Visual focused, Visual? container) =>
        container is not null &&
        (ReferenceEquals(focused, container) ||
         focused.GetSelfAndVisualAncestors().Any(visual => ReferenceEquals(visual, container)));

    private QuickAccessCaretState? QuickAccessCaret()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        var editor = focused is not null && IsQuickAccessFocusWithin(focused, SecondaryEditorTextBox)
            ? SecondaryEditorTextBox
            : focused is not null && IsQuickAccessFocusWithin(focused, PrimaryEditorTextBox)
                ? PrimaryEditorTextBox
                : EditorTextBox;
        if (editor?.Document is not { } doc) return null;
        if (editor.TextArea is not { } textArea) return null;
        var caret = textArea.Caret;
        var line = Math.Clamp(caret.Line, 1, Math.Max(doc.LineCount, 1));
        var lineText = doc.GetText(doc.GetLineByNumber(line));
        return new QuickAccessCaretState(
            line,
            caret.Column,
            doc.LineCount,
            textArea.Selection.IsEmpty,
            lineText.Trim().Length > 0,
            caret.Column <= 1,
            IndentLevelOf(lineText),
            IsCaretOnIdentifier(lineText, caret.Column));
    }

    internal static bool IsCaretOnIdentifier(string lineText, int column)
    {
        if (lineText.Length == 0) return false;
        var index = Math.Clamp(column - 1, 0, lineText.Length);
        if (index < lineText.Length && StartsIdentifierAt(lineText, index)) return true;
        return index > 0 && StartsIdentifierAt(lineText, index - 1);
    }

    private static bool StartsIdentifierAt(string lineText, int index)
    {
        static bool IsIdentifierPart(char character) => char.IsLetterOrDigit(character) || character == '_';
        if (index < 0 || index >= lineText.Length || !IsIdentifierPart(lineText[index])) return false;
        var start = index;
        while (start > 0 && IsIdentifierPart(lineText[start - 1])) start--;
        var end = index + 1;
        while (end < lineText.Length && IsIdentifierPart(lineText[end])) end++;
        for (var position = start; position < end; position++)
            if (char.IsLetter(lineText[position]) || lineText[position] == '_') return true;
        return false;
    }

    private static int IndentLevelOf(string lineText)
    {
        var indent = 0;
        foreach (var character in lineText)
        {
            if (character == ' ') indent++;
            else if (character == '\t') indent += 4;
            else break;
        }
        return indent / 2;
    }

    private InsightLearningSnapshot QuickAccessInsightSnapshot
    {
        get
        {
            if (_quickAccessInsightSnapshot is { } cached) return cached;
            var snapshot = UserInsight.GetSnapshot(DateTime.UtcNow);
            return _quickAccessInsightSnapshot = snapshot with
            {
                QuickActions = UserInsight.QuickActionsInfluenceActive
                    ? snapshot.QuickActions
                    : Array.Empty<InsightQuickActionPreference>(),
                CommandPalette = UserInsight.PaletteInfluenceActive
                    ? snapshot.CommandPalette
                    : Array.Empty<InsightPaletteCommandPreference>(),
                QueryAssociations = UserInsight.PaletteInfluenceActive
                    ? snapshot.QueryAssociations
                    : Array.Empty<InsightQueryAssociation>(),
            };
        }
    }

    private void ShowQuickAccessWelcome()
    {
        if (_quickAccessWelcomeShown || IsRarePreviewAvailable)
        {
            if (!_quickAccessWelcomeActive) _quickAccessHintsReady = true;
            return;
        }
        if (_commandPaletteOverlay is { IsVisible: true })
        {
            _quickAccessHintsReady = true;
            return;
        }
        _quickAccessWelcomeShown = true;
        _quickAccessWelcomeText = this.FindControl<TextBlock>("QuickAccessWelcomeText");
        if (_quickAccessWelcomeText is not { } welcome || _quickAccessSearchBox is not { } box)
        {
            _quickAccessHintsReady = true;
            return;
        }
        if (!string.IsNullOrEmpty(box.Text))
        {
            _quickAccessHintsReady = true;
            return;
        }
        ClearQuickAccessHint();
        _quickAccessHintsReady = false;
        _quickAccessWelcomeActive = true;
        var version = ++_quickAccessWelcomeVersion;
        _quickAccessIdlePageVersion++;
        StopQuickAccessPageTimer();
        StopQuickAccessScrollTimer();
        MatchQuickAccessPlaceholderStyle(welcome, box);
        AnimationKit.PulseSwap(_quickAccessHintHost ?? (Visual)welcome, () =>
        {
            if (version != _quickAccessWelcomeVersion) return;
            welcome.IsVisible = true;
            HideQuickAccessPlaceholderOverlay();
            NextQuickAccessPlaceholderVersion(box);
            _quickAccessIdleText = string.Empty;
            _quickAccessPages = [];
            _quickAccessPageIndex = 0;
            box.Opacity = 1d;
            box.PlaceholderText = string.Empty;
            _quickAccessWelcomeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(QuickAccessWelcomeSeconds) };
            _quickAccessWelcomeTimer.Tick += (_, _) => HideQuickAccessWelcome();
            _quickAccessWelcomeTimer.Start();
        });
    }

    private void MatchQuickAccessIdleTextStyles()
    {
        if (_quickAccessSearchBox is not { } box) return;
        if (_quickAccessPlaceholderText is { } placeholder)
            MatchQuickAccessPlaceholderStyle(placeholder, box);
        if (_quickAccessWelcomeText is { } welcome)
            MatchQuickAccessPlaceholderStyle(welcome, box);
        if (_quickAccessRarePreviewText is { } rarePreview)
            MatchQuickAccessPlaceholderStyle(rarePreview, box);
    }

    private static void MatchQuickAccessPlaceholderStyle(TextBlock target, TextBox box)
    {
        if (box.PlaceholderForeground is { } brush)
        {
            target.Foreground = brush;
            target.Opacity = 1d;
            return;
        }

        foreach (var child in box.GetVisualDescendants())
        {
            if (child is not TextBlock watermark || watermark.Name is not ("PART_Watermark" or "PART_Placeholder")) continue;
            if (watermark.Foreground is { } watermarkBrush) target.Foreground = watermarkBrush;
            target.Opacity = watermark.Opacity;
            return;
        }
    }

    private void DismissQuickAccessWelcome()
    {
        _quickAccessWelcomeVersion++;
        _quickAccessWelcomeActive = false;
        _quickAccessHintsReady = true;
        _quickAccessWelcomeTimer?.Stop();
        _quickAccessWelcomeTimer = null;
        if (_quickAccessWelcomeText is { } welcome)
            welcome.IsVisible = false;
    }

    private void HideQuickAccessWelcome()
    {
        if (!_quickAccessWelcomeActive || _quickAccessWelcomeText is not { IsVisible: true } welcome) return;
        var version = ++_quickAccessWelcomeVersion;
        _quickAccessIdlePageVersion++;
        StopQuickAccessScrollTimer();
        AnimationKit.PulseSwap(_quickAccessHintHost ?? (Visual)welcome, () =>
        {
            if (version != _quickAccessWelcomeVersion) return;
            DismissQuickAccessWelcome();
            _quickAccessSuppressPagePulse = true;
            try
            {
                RefreshQuickAccessIdlePlaceholder();
            }
            finally
            {
                _quickAccessSuppressPagePulse = false;
            }
        });
    }

    private void ClearQuickAccessHint()
    {
        StopQuickAccessHintTimer();
        StopQuickAccessPageTimer();
        _quickAccessPages = [];
        _quickAccessPageIndex = 0;
        QuickAccessHintEngine.ClearActive();
        _quickAccessActiveHintId = null;
        _quickAccessActiveHintText = string.Empty;
    }

    private int CountDirtyTabs()
    {
        var count = 0;
        foreach (var tab in OpenTabs)
        {
            if (tab.IsDirty) count++;
        }
        return count;
    }

    private void SetQuickAccessIdlePlaceholder(TextBox box, string text)
    {
        var changed = !string.Equals(_quickAccessIdleText, text, StringComparison.Ordinal);
        var overlayHidden = _quickAccessPlaceholderClip is null || !_quickAccessPlaceholderClip.IsVisible;
        _quickAccessIdleText = text;
        if (changed || _quickAccessPages.Count == 0 || overlayHidden)
        {
            if (changed || _quickAccessPages.Count == 0)
                _quickAccessPages = BuildQuickAccessPages(box, text);
            _quickAccessPageIndex = 0;
            StartQuickAccessPageTimer();
        }
        ShowQuickAccessIdlePage(box, forceReset: changed || overlayHidden);
    }

    private void ShowQuickAccessPlaceholder(TextBox box, string text)
    {
        if (ReferenceEquals(box, _quickAccessSearchBox))
            HideQuickAccessPlaceholderOverlay();
        if (string.Equals(box.PlaceholderText, text, StringComparison.Ordinal))
            return;
        if (!string.IsNullOrEmpty(box.Text))
        {
            NextQuickAccessPlaceholderVersion(box);
            box.Opacity = 1d;
            box.PlaceholderText = text;
            return;
        }
        var version = NextQuickAccessPlaceholderVersion(box);
        AnimationKit.PulseSwap(box, () =>
        {
            if (_quickAccessPlaceholderVersions.TryGetValue(box, out var latest) && latest != version) return;
            box.PlaceholderText = text;
        });
    }

    private int NextQuickAccessPlaceholderVersion(TextBox box)
    {
        if (_quickAccessPlaceholderVersions.Count > 8)
            _quickAccessPlaceholderVersions.Clear();
        var version = _quickAccessPlaceholderVersions.TryGetValue(box, out var current) ? current + 1 : 1;
        _quickAccessPlaceholderVersions[box] = version;
        return version;
    }

    private QuickAccessPage? CurrentQuickAccessPage()
    {
        if (_quickAccessPages.Count == 0) return null;
        _quickAccessPageIndex = Math.Clamp(_quickAccessPageIndex, 0, _quickAccessPages.Count - 1);
        return _quickAccessPages[_quickAccessPageIndex];
    }

    private double QuickAccessPageDurationSeconds()
    {
        var count = Math.Max(1, _quickAccessPages.Count);
        if (_quickAccessActiveHintId is not null)
            return Math.Max(0.1, QuickAccessHintEngine.HintDisplayLifetime.TotalSeconds / count);
        var overflow = CurrentQuickAccessPage()?.Overflow ?? 0;
        return QuickAccessPageSeconds + Math.Min(QuickAccessScrollMaxExtraSeconds, overflow / QuickAccessScrollPixelsPerSecond);
    }

    private void StartQuickAccessPageTimer()
    {
        StopQuickAccessPageTimer();
        if (_quickAccessPages.Count == 0) return;
        if (_quickAccessActiveHintId is not null && _quickAccessPages.Count == 1) return;
        if (_quickAccessActiveHintId is null && _quickAccessPages.Count == 1 && _quickAccessPages[0].Overflow <= 0.5) return;
        var interval = TimeSpan.FromSeconds(QuickAccessPageDurationSeconds());
        _quickAccessPageTimer = new DispatcherTimer { Interval = interval };
        _quickAccessPageTimer.Tick += (_, _) =>
        {
            StopQuickAccessPageTimer();
            if (_quickAccessSearchBox is { } box)
                AdvanceQuickAccessPage(box);
        };
        _quickAccessPageTimer.Start();
    }

    private void AdvanceQuickAccessPage(TextBox box)
    {
        if (_quickAccessPages.Count == 0)
        {
            StopQuickAccessPageTimer();
            return;
        }
        if (_quickAccessWelcomeActive) return;
        if (_commandPaletteOverlay is { IsVisible: true }) return;
        if (_quickAccessPages.Count == 1)
        {
            if (_quickAccessActiveHintId is not null)
            {
                StopQuickAccessPageTimer();
                return;
            }
            ShowQuickAccessIdlePage(box, forceReset: true);
            StartQuickAccessPageTimer();
            return;
        }
        if (_quickAccessActiveHintId is not null && _quickAccessPageIndex >= _quickAccessPages.Count - 1)
        {
            StopQuickAccessPageTimer();
            return;
        }
        _quickAccessPageIndex = (_quickAccessPageIndex + 1) % _quickAccessPages.Count;
        ShowQuickAccessIdlePage(box, forceReset: true);
        if (_quickAccessActiveHintId is null || _quickAccessPageIndex < _quickAccessPages.Count - 1)
            StartQuickAccessPageTimer();
    }

    private void StopQuickAccessPageTimer()
    {
        _quickAccessPageTimer?.Stop();
        _quickAccessPageTimer = null;
    }

    private void StopQuickAccessScrollTimer()
    {
        _quickAccessScrollTimer?.Stop();
        _quickAccessScrollTimer = null;
    }

    private void HideQuickAccessPlaceholderOverlay()
    {
        _quickAccessIdlePageVersion++;
        if (_quickAccessPlaceholderText is { } overlay)
            overlay.Opacity = 1d;
        if (_quickAccessPlaceholderClip is not null)
            _quickAccessPlaceholderClip.IsVisible = false;
        ApplyQuickAccessPlaceholderOffset(0);
        _quickAccessPageScrollDistance = 0;
        StopQuickAccessScrollTimer();
    }

    private void ApplyQuickAccessPlaceholderOffset(double offset)
    {
        if (_quickAccessPlaceholderText is null) return;
        if (_quickAccessPlaceholderText.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            _quickAccessPlaceholderText.RenderTransform = transform;
        }
        transform.X = offset;
    }

    private bool CanShowQuickAccessIdleOverlay(TextBox box) =>
        ReferenceEquals(box, _quickAccessSearchBox) &&
        string.IsNullOrEmpty(box.Text) &&
        !_quickAccessWelcomeActive &&
        !IsRarePreviewAvailable &&
        _commandPaletteOverlay is not { IsVisible: true };

    private void ShowQuickAccessIdlePage(TextBox box, bool forceReset)
    {
        var page = CurrentQuickAccessPage();
        if (page is null)
        {
            HideQuickAccessPlaceholderOverlay();
            if (ReferenceEquals(box, _quickAccessSearchBox) && !string.IsNullOrEmpty(box.PlaceholderText))
                box.PlaceholderText = string.Empty;
            return;
        }
        if (!CanShowQuickAccessIdleOverlay(box))
        {
            HideQuickAccessPlaceholderOverlay();
            return;
        }
        if (_quickAccessPlaceholderText is not { } overlay || _quickAccessPlaceholderClip is not { } clip)
        {
            ShowQuickAccessPlaceholder(box, page.Text);
            return;
        }
        if (!forceReset && clip.IsVisible && string.Equals(overlay.Text, page.Text, StringComparison.Ordinal))
        {
            _quickAccessPageScrollDistance = page.Overflow;
            return;
        }
        var version = ++_quickAccessIdlePageVersion;
        if (!_quickAccessSuppressPagePulse && (!clip.IsVisible || !string.Equals(overlay.Text, page.Text, StringComparison.Ordinal)))
        {
            StopQuickAccessScrollTimer();
            MatchQuickAccessPlaceholderStyle(overlay, box);
            AnimationKit.PulseSwap(_quickAccessHintHost ?? (Visual)overlay, () =>
            {
                if (version != _quickAccessIdlePageVersion) return;
                ApplyQuickAccessIdlePage(box, overlay, clip, page);
            });
            return;
        }
        ApplyQuickAccessIdlePage(box, overlay, clip, page);
    }

    private void ApplyQuickAccessIdlePage(TextBox box, TextBlock overlay, Border clip, QuickAccessPage page)
    {
        MatchQuickAccessPlaceholderStyle(overlay, box);
        overlay.Text = page.Text;
        overlay.Width = Math.Max(1, Math.Ceiling(page.TextWidth) + 2);
        clip.IsVisible = true;
        if (!string.IsNullOrEmpty(box.PlaceholderText))
            box.PlaceholderText = string.Empty;
        _quickAccessPageScrollDistance = page.Overflow;
        ApplyQuickAccessPlaceholderOffset(0);
        StartQuickAccessScrollTimer();
    }

    private void StartQuickAccessScrollTimer()
    {
        StopQuickAccessScrollTimer();
        if (_quickAccessPlaceholderText is null || _quickAccessPageScrollDistance <= 0.5 || AnimationKit.ReduceMotion)
        {
            ApplyQuickAccessPlaceholderOffset(0);
            return;
        }
        _quickAccessScrollStartedAtUtc = DateTime.UtcNow;
        _quickAccessScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _quickAccessScrollTimer.Tick += (_, _) => AdvanceQuickAccessScroll();
        _quickAccessScrollTimer.Start();
    }

    private void AdvanceQuickAccessScroll()
    {
        var duration = QuickAccessPageDurationSeconds();
        var elapsed = Math.Max(0, (DateTime.UtcNow - _quickAccessScrollStartedAtUtc).TotalSeconds);
        var progress = QuickAccessScrollProgress(elapsed, duration);
        ApplyQuickAccessPlaceholderOffset(-_quickAccessPageScrollDistance * progress);
        if (progress >= 1)
            StopQuickAccessScrollTimer();
    }

    private static double QuickAccessScrollProgress(double elapsed, double duration)
    {
        if (duration <= 0) return 1;
        var hold = Math.Min(QuickAccessScrollHoldSeconds, duration * 0.12);
        var motion = Math.Max(0.1, duration - hold * 2);
        var t = Math.Clamp((elapsed - hold) / motion, 0, 1);
        const double ramp = 0.15;
        var speed = 1 / (1 - ramp);
        if (t < ramp) return speed * t * t / (2 * ramp);
        if (t > 1 - ramp)
        {
            var remaining = 1 - t;
            return 1 - speed * remaining * remaining / (2 * ramp);
        }
        return speed * (t - ramp / 2);
    }

    private void QuickAccessSearchBox_OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (_quickAccessIdleText.Length == 0) return;
        if (_quickAccessWelcomeActive) return;
        if (_commandPaletteOverlay is { IsVisible: true }) return;
        StopQuickAccessPageTimer();
        _quickAccessPages = BuildQuickAccessPages(box, _quickAccessIdleText);
        _quickAccessPageIndex = 0;
        StartQuickAccessPageTimer();
        ShowQuickAccessIdlePage(box, forceReset: true);
    }

    private List<QuickAccessPage> BuildQuickAccessPages(TextBox box, string text)
    {
        var pages = new List<QuickAccessPage>();
        if (text.Length == 0) return pages;
        var available = QuickAccessAvailableWidth(box);
        if (available <= 0)
        {
            pages.Add(new QuickAccessPage(text, 0, 0));
            return pages;
        }
        var totalWidth = QuickAccessTextWidth(box, text);
        if (totalWidth <= available)
        {
            pages.Add(new QuickAccessPage(text, totalWidth, 0));
            return pages;
        }

        var sentences = new List<string>();
        foreach (var piece in SplitQuickAccessSentences(text))
        {
            if (sentences.Count > 0 && (sentences[^1].Length < 8 || piece.Length < 8))
            {
                var merged = $"{sentences[^1]} {piece}";
                if (QuickAccessTextWidth(box, merged) <= available)
                {
                    sentences[^1] = merged;
                    continue;
                }
            }
            sentences.Add(piece);
        }

        foreach (var sentence in sentences)
        {
            var width = QuickAccessTextWidth(box, sentence);
            if (width <= available)
            {
                pages.Add(new QuickAccessPage(sentence, width, 0));
                continue;
            }
            if (AnimationKit.ReduceMotion)
            {
                foreach (var part in SplitQuickAccessWords(box, sentence, available))
                {
                    var partWidth = QuickAccessTextWidth(box, part);
                    pages.Add(new QuickAccessPage(part, partWidth, 0));
                }
                continue;
            }
            pages.Add(new QuickAccessPage(sentence, width, width - available));
        }
        return pages;
    }

    private static double QuickAccessAvailableWidth(TextBox box)
    {
        var width = box.Bounds.Width - box.Padding.Left - box.Padding.Right - QuickAccessTextSlack;
        return width > 40 ? width : 0;
    }

    private static double QuickAccessTextWidth(TextBox box, string text)
    {
        var layout = new TextLayout(
            text,
            new Typeface(box.FontFamily, box.FontStyle, box.FontWeight),
            box.FontSize,
            null,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            TextTrimming.None);
        return layout.Width;
    }

    private static IEnumerable<string> SplitQuickAccessSentences(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('.' or '!' or '?')) continue;
            if (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])) continue;
            var piece = text[start..(i + 1)].Trim();
            if (piece.Length > 0) yield return piece;
            start = i + 1;
        }
        var tail = text[start..].Trim();
        if (tail.Length > 0) yield return tail;
    }

    private static List<string> SplitQuickAccessWords(TextBox box, string text, double available)
    {
        var pages = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (QuickAccessTextWidth(box, word) > available)
            {
                if (current.Length > 0)
                {
                    pages.Add(current.ToString());
                    current.Clear();
                }
                pages.Add(FitQuickAccessWord(box, word, available));
                continue;
            }
            var candidate = current.Length == 0 ? word : $"{current} {word}";
            if (current.Length > 0 && QuickAccessTextWidth(box, candidate) > available)
            {
                pages.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0) pages.Add(current.ToString());
        return pages;
    }

    private static string FitQuickAccessWord(TextBox box, string word, double available)
    {
        var end = word.Length;
        while (end > 1 && QuickAccessTextWidth(box, $"{word[..end]}…") > available) end--;
        return end >= word.Length ? word : $"{word[..end]}…";
    }

    internal void NotifyQuickAccessMessage(string message)
    {
        var text = message?.Trim() ?? string.Empty;
        if (text.Length == 0) return;
        if (Dispatcher.UIThread.CheckAccess())
        {
            ShowStatusBarMessage(text);
            return;
        }
        Dispatcher.UIThread.Post(() => ShowStatusBarMessage(text));
    }

    private void CommandPalettePopupSearchBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_suppressQuickAccessTextChanged)
            return;
        UpdatePaletteShortcutText();
        if (_commandPaletteOverlay is { IsVisible: true })
            RefreshCommandPaletteResults();
    }

    private void PaletteWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_commandPaletteOverlay is null)
            return;
        if (_isResizingCommandPalette || _isResizingQuickAccessSearch)
            return;
        if (e.Source is Visual source)
        {
            var frame = this.FindControl<Border>("QuickAccessSearchFrame");
            foreach (var visual in source.GetSelfAndVisualAncestors())
            {
                if (ReferenceEquals(visual, _commandPaletteCard) || ReferenceEquals(visual, frame))
                    return;
            }
        }
        DismissCommandPalette(restoreFocus: false);
    }

    private void DismissCommandPalette(bool restoreFocus = true)
    {
        var paletteQuery = (_commandPaletteSearchBox ?? _quickAccessSearchBox)?.Text;
        var overlay = _commandPaletteOverlay;
        var paletteSearchBox = _commandPaletteSearchBox;
        if (_commandPaletteUsesOverlaySearchBox && paletteSearchBox is not null)
        {
            paletteSearchBox.TextChanged -= CommandPalettePopupSearchBox_OnTextChanged;
            paletteSearchBox.KeyDown -= CommandPaletteSearch_OnKeyDown;
            paletteSearchBox.Text = string.Empty;
        }
        _commandPaletteOverlay = null;
        _commandPaletteCard = null;
        _commandPaletteScroll = null;
        _commandPaletteList = null;
        _commandPaletteStatus = null;
        _commandPalettePreviewText = null;
        _paletteSelectedIndex = -1;
        _palettePressedRow = null;
        _palettePointerActivated = false;
        _paletteSymbols = null;
        _paletteSymbolsLoading = false;
        _paletteSymbolsVersion++;
        _paletteGitBranches = null;
        _paletteGitBranchesLoading = false;
        _paletteGitBranchesVersion++;
        IsCommandPaletteRarePreviewVisible = IsRarePreviewAvailable;
        RemoveHandler(InputElement.PointerPressedEvent, PaletteWindowPointerPressed);
        if (overlay is not null && ReferenceEquals(overlay, _paletteCachedOverlay))
            overlay.IsVisible = false;
        else if (overlay is not null && Content is Grid root)
            root.Children.Remove(overlay);

        _suppressQuickAccessTextChanged = true;
        try
        {
            if (_quickAccessSearchBox is not null)
            {
                _quickAccessSearchBox.Text = string.Empty;
                RefreshQuickAccessIdlePlaceholder();
            }
        }
        finally { _suppressQuickAccessTextChanged = false; }
        _commandPaletteSearchBox = _quickAccessSearchBox;
        _commandPaletteUsesOverlaySearchBox = false;
        UpdatePaletteShortcutText();
        if (restoreFocus)
            ReleasePaletteFocus();
        Dispatcher.UIThread.Post(() => RefreshQuickAccessIdlePlaceholder(), DispatcherPriority.Input);
    }

    private void ReleasePaletteFocus()
    {
        if (IsEditorPageVisible && IsTextEditorVisible && EditorTextBox?.TextArea is { } area)
            area.Focus();
        else if (_commandPaletteSearchBox?.IsFocused == true)
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
    }

    private void SetPaletteText(string text)
    {
        if (_commandPaletteSearchBox is null)
            return;
        _suppressQuickAccessTextChanged = true;
        try
        {
            _commandPaletteSearchBox.Text = text;
            _commandPaletteSearchBox.CaretIndex = text.Length;
        }
        finally { _suppressQuickAccessTextChanged = false; }
        _commandPaletteSearchBox.Focus();
        RefreshCommandPaletteResults();
    }

    private void UpdatePaletteShortcutText()
    {
        var isCommands = GetPaletteMode(_commandPaletteSearchBox?.Text, out _) == PaletteMode.Commands;
        if (isCommands == _paletteShortcutIsCommands)
            return;
        _paletteShortcutIsCommands = isCommands;
        OnPropertyChanged(nameof(QuickAccessShortcutText));
    }

    private void QuickAccessSearchBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_suppressQuickAccessTextChanged)
            return;
        if (!string.IsNullOrWhiteSpace((sender as TextBox)?.Text))
        {
            NoteQuickAccessHintIgnored();
            HideQuickAccessPlaceholderOverlay();
            StopQuickAccessPageTimer();
        }
        DismissQuickAccessWelcome();
        UpdatePaletteShortcutText();
        if (_commandPaletteOverlay is { IsVisible: true })
            RefreshCommandPaletteResults();
        else if (sender is TextBox { IsKeyboardFocusWithin: true })
            ShowCommandPalette();
    }

    private void QuickAccessSearchBox_OnGotFocus(object? sender, RoutedEventArgs e)
    {
        IsQuickAccessSearchFocused = true;
        DismissQuickAccessWelcome();
        ShowCommandPalette();
    }

    private void QuickAccessSearchBox_OnLostFocus(object? sender, RoutedEventArgs e)
    {
        IsQuickAccessSearchFocused = false;
        RefreshQuickAccessIdlePlaceholder();
        if (_commandPaletteOverlay is not { IsVisible: true } || !IsActive)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_commandPaletteOverlay is { IsVisible: true } && IsActive &&
                !_isResizingCommandPalette && !_isResizingQuickAccessSearch &&
                _commandPaletteSearchBox?.IsKeyboardFocusWithin != true &&
                _commandPaletteCard?.IsKeyboardFocusWithin != true)
                DismissCommandPalette(restoreFocus: false);
        }, DispatcherPriority.Input);
    }

    private static readonly Cursor CommandPaletteResizeCursor = new(StandardCursorType.SizeWestEast);

    private Border CreateCommandPaletteResizeGrip(bool isLeft)
    {
        var grip = new Border
        {
            Width = 7,
            Background = Brushes.Transparent,
            HorizontalAlignment = isLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = CommandPaletteResizeCursor,
        };
        ToolTip.SetTip(grip, "Drag to resize the command palette · double-click to reset");
        Avalonia.Automation.AutomationProperties.SetName(grip,
            isLeft ? "Resize command palette from the left" : "Resize command palette from the right");
        grip.PointerPressed += (_, e) => BeginCommandPaletteResize(e, grip, isLeft);
        grip.PointerMoved += (_, e) => ContinueCommandPaletteResize(e);
        grip.PointerReleased += (_, e) => EndCommandPaletteResize(e, grip);
        grip.PointerCaptureLost += (_, _) => EndCommandPaletteResize(null, grip);
        grip.DoubleTapped += (_, e) =>
        {
            CommandPaletteWidth = AppSettings.DefaultCommandPaletteWidth;
            SaveSettings(immediate: true);
            e.Handled = true;
        };
        return grip;
    }

    private void BeginCommandPaletteResize(PointerPressedEventArgs e, Border grip, bool isLeft)
    {
        if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        _isResizingCommandPalette = true;
        _commandPaletteResizeFromLeft = isLeft;
        _commandPaletteResizeStartX = e.GetPosition(this).X;
        _commandPaletteResizeStartWidth = CommandPaletteWidth;
        e.Pointer.Capture(grip);
        e.Handled = true;
    }

    private void ContinueCommandPaletteResize(PointerEventArgs e)
    {
        if (!_isResizingCommandPalette) return;
        var delta = e.GetPosition(this).X - _commandPaletteResizeStartX;
        if (_commandPaletteResizeFromLeft) delta = -delta;
        CommandPaletteWidth = _commandPaletteResizeStartWidth + delta * 2;
        e.Handled = true;
    }

    private void EndCommandPaletteResize(PointerReleasedEventArgs? e, Border grip)
    {
        if (!_isResizingCommandPalette) return;
        _isResizingCommandPalette = false;
        e?.Pointer.Capture(null);
        if (_commandPaletteOverlay is { IsVisible: true })
            _commandPaletteSearchBox?.Focus();
        SaveSettings(immediate: true);
        if (e is not null) e.Handled = true;
    }

    private static bool IsNearQuickAccessResizeEdge(Border frame, Point point, out bool fromLeft)
    {
        const double edge = 7;
        fromLeft = point.X <= edge;
        return fromLeft || point.X >= frame.Bounds.Width - edge;
    }

    private void QuickAccessSearchFrame_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border frame &&
            e.GetCurrentPoint(frame).Properties.IsLeftButtonPressed &&
            IsNearQuickAccessResizeEdge(frame, e.GetPosition(frame), out var fromLeft))
        {
            _isResizingQuickAccessSearch = true;
            _quickAccessResizeFromLeft = fromLeft;
            _quickAccessResizeStartX = e.GetPosition(this).X;
            _quickAccessResizeStartWidth = CommandPaletteWidth;
            e.Pointer.Capture(frame);
            e.Handled = true;
            return;
        }

        _commandPaletteSearchBox?.Focus();
    }

    private void QuickAccessSearchFrame_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Border frame) return;

        if (_isResizingQuickAccessSearch)
        {
            var delta = e.GetPosition(this).X - _quickAccessResizeStartX;
            if (_quickAccessResizeFromLeft) delta = -delta;
            CommandPaletteWidth = _quickAccessResizeStartWidth + delta * 2;
            e.Handled = true;
            return;
        }

        frame.Cursor = IsNearQuickAccessResizeEdge(frame, e.GetPosition(frame), out _)
            ? CommandPaletteResizeCursor
            : null;
    }

    private void QuickAccessSearchFrame_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingQuickAccessSearch) return;
        _isResizingQuickAccessSearch = false;
        e.Pointer.Capture(null);
        if (_commandPaletteOverlay is { IsVisible: true })
            _commandPaletteSearchBox?.Focus();
        SaveSettings(immediate: true);
        e.Handled = true;
    }

    private void QuickAccessSearchFrame_OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isResizingQuickAccessSearch) return;
        _isResizingQuickAccessSearch = false;
        if (_commandPaletteOverlay is { IsVisible: true })
            _commandPaletteSearchBox?.Focus();
        SaveSettings(immediate: true);
    }

    private void QuickAccessSearchFrame_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Border frame ||
            !IsNearQuickAccessResizeEdge(frame, e.GetPosition(frame), out _)) return;
        CommandPaletteWidth = AppSettings.DefaultCommandPaletteWidth;
        SaveSettings(immediate: true);
        e.Handled = true;
    }

    private void EncodingStatusBarPaletteButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (HasFileOpen && IsTextEditorVisible)
            ShowCommandPalette(prefix: "> Encoding:");
    }

    private void LineEndingStatusBarPaletteButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (HasFileOpen && IsTextEditorVisible)
            ShowCommandPalette(prefix: "> Line Ending:");
    }

    private void IndentationStatusBarPaletteButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsTextEditorVisible)
            ShowCommandPalette(prefix: "> Indentation:");
    }

    private static QuickAccessFile CreateQuickAccessFile(string path, string? root, bool? insideRoot = null)
    {
        var inside = insideRoot ?? (!string.IsNullOrWhiteSpace(root) && IsPathInsideDirectory(path, root));
        var relative = inside ? Path.GetRelativePath(root!, path) : path;
        return new QuickAccessFile(path, Path.GetFileName(path), relative, Path.GetDirectoryName(relative) ?? string.Empty);
    }

    private void StartQuickAccessFileIndex()
    {
        var folder = WorkspaceFolderPath;
        if (string.IsNullOrWhiteSpace(folder) || _quickAccessIndexing)
            return;

        var sameFolder = FileSystemPaths.Equals(folder, _quickAccessIndexedFolder);
        if (sameFolder && DateTime.UtcNow - _quickAccessIndexedAtUtc < QuickAccessIndexLifetime)
            return;
        if (!sameFolder)
        {

            _quickAccessWorkspaceEntries = [];
            _quickAccessWorkspacePaths = new HashSet<string>(FileSystemPaths.Comparer);
            RebuildQuickAccessExtras();
        }

        _quickAccessIndexing = true;
        _quickAccessIndexedFolder = folder;
        _ = Task.Run(() =>
        {
            var entries = new List<QuickAccessFile>();
            var paths = new HashSet<string>(FileSystemPaths.Comparer);
            try
            {
                var files = new List<string>();
                var rules = SearchIgnoreRules.Load(folder);
                rules.RootSnapshot = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
                SearchEngine.EnumerateProjectFiles(folder, files, rules);
                foreach (var file in files)
                {
                    if (entries.Count >= 100_000) break;
                    if (paths.Add(file))
                        entries.Add(CreateQuickAccessFile(file, folder, insideRoot: true));
                }
                entries.Sort((a, b) => string.Compare(a.Relative, b.Relative, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("Quick access file indexing failed.", ex);
            }

            Dispatcher.UIThread.Post(() =>
            {
                _quickAccessIndexing = false;
                if (!FileSystemPaths.Equals(folder, WorkspaceFolderPath))
                {
                    if (_commandPaletteOverlay is { IsVisible: true })
                        StartQuickAccessFileIndex();
                    return;
                }
                _quickAccessWorkspaceEntries = entries;
                _quickAccessWorkspacePaths = paths;
                _quickAccessIndexedAtUtc = DateTime.UtcNow;
                RebuildQuickAccessExtras();
                if (_commandPaletteOverlay is { IsVisible: true })
                    RefreshCommandPaletteResults();
            });
        });
    }

    private void RebuildQuickAccessExtras()
    {
        var root = IsFolderOpen ? WorkspaceFolderPath : null;
        var boosts = new Dictionary<string, int>(FileSystemPaths.Comparer);
        var open = new List<QuickAccessFile>();
        var recent = new List<QuickAccessFile>();
        var extras = new List<QuickAccessFile>();
        var extraSeen = new HashSet<string>(FileSystemPaths.Comparer);

        foreach (var tab in OpenTabs)
        {
            if (tab.IsUntitled || string.IsNullOrWhiteSpace(tab.Path) || boosts.ContainsKey(tab.Path))
                continue;
            boosts[tab.Path] = 60;
            open.Add(CreateQuickAccessFile(tab.Path, root));
        }
        foreach (var item in RecentFiles)
        {
            if (item.IsFolder || boosts.ContainsKey(item.Path) || !File.Exists(item.Path))
                continue;
            boosts[item.Path] = 30;
            recent.Add(CreateQuickAccessFile(item.Path, root));
        }
        foreach (var file in open.Concat(recent))
        {
            if (!_quickAccessWorkspacePaths.Contains(file.Path) && extraSeen.Add(file.Path))
                extras.Add(file);
        }
        if (_quickAccessWorkspaceEntries.Count == 0)
        {
            foreach (var item in FileTreeItems)
            {
                if (item.IsDirectory || string.IsNullOrWhiteSpace(item.FullPath) || !extraSeen.Add(item.FullPath))
                    continue;
                extras.Add(CreateQuickAccessFile(item.FullPath, root));
            }
        }

        _quickAccessBoosts = boosts;
        _quickAccessOpenEntries = open;
        _quickAccessRecentEntries = recent;
        _quickAccessExtraEntries = extras;
    }

    private void ForgetQuickAccessFile(string path)
    {
        _quickAccessWorkspaceEntries.RemoveAll(entry => FileSystemPaths.Equals(entry.Path, path));
        _quickAccessWorkspacePaths.Remove(path);
        _quickAccessExtraEntries.RemoveAll(entry => FileSystemPaths.Equals(entry.Path, path));
        _quickAccessOpenEntries.RemoveAll(entry => FileSystemPaths.Equals(entry.Path, path));
        _quickAccessRecentEntries.RemoveAll(entry => FileSystemPaths.Equals(entry.Path, path));
    }

    private static bool IsFuzzySubsequence(string text, string term)
    {
        var termIndex = 0;
        for (var i = 0; i < text.Length && termIndex < term.Length; i++)
        {
            if (char.ToUpperInvariant(text[i]) == char.ToUpperInvariant(term[termIndex]))
                termIndex++;
        }
        return termIndex == term.Length;
    }

    private static bool TryPaletteMatch(string term, string text, out int score, out IReadOnlyList<int> indices)
    {
        score = 0;
        indices = Array.Empty<int>();
        if (term.Length == 0 || text.Length == 0 || !IsFuzzySubsequence(text, term))
            return false;
        var (matchScore, matchIndices) = FuzzyMatch.Match(term, text);
        if (matchIndices.Count == 0)
            return false;
        if (matchScore < 1000 && matchIndices.Count > 1 &&
            matchIndices[^1] - matchIndices[0] + 1 - matchIndices.Count > PaletteMaxFuzzyGap)
            return false;
        score = matchScore;
        indices = matchIndices;
        return true;
    }

    private static string[] SplitPaletteTerms(string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int ScoreQuickAccessFile(QuickAccessFile file, string[] terms, List<int>? nameMatches, List<int>? directoryMatches)
    {
        var total = 0;
        foreach (var term in terms)
        {
            if (TryPaletteMatch(term, file.FileName, out var nameScore, out var nameIndices))
            {
                total += nameScore + 300;
                nameMatches?.AddRange(nameIndices);
                continue;
            }
            if (!TryPaletteMatch(term, file.Relative, out var pathScore, out var pathIndices))
                return int.MinValue;
            total += pathScore;
            if (directoryMatches is not null)
            {
                foreach (var index in pathIndices)
                {
                    if (index < file.Directory.Length)
                        directoryMatches.Add(index);
                }
            }
        }
        return total;
    }

    private static int ScorePaletteCommand(PaletteCommand command, string[] terms, List<int>? titleMatches)
    {
        var total = 0;
        foreach (var term in terms)
        {
            if (TryPaletteMatch(term, command.Title, out var titleScore, out var titleIndices))
            {
                total += titleScore + 200;
                titleMatches?.AddRange(titleIndices);
            }
            else if (command.Category.Contains(term, StringComparison.OrdinalIgnoreCase))
                total += 60;
            else if (TryPaletteMetadataMatch(term, command.Keywords, out var keywordScore))
                total += keywordScore + 40;
            else if (TryPaletteMetadataMatch(term, command.Detail, out var detailScore))
                total += detailScore + 20;
            else
                return int.MinValue;
        }
        return total;
    }

    private static bool TryPaletteMetadataMatch(string term, string metadata, out int score)
    {
        score = 0;
        var matched = false;
        foreach (var candidate in metadata.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryPaletteMatch(term, candidate, out var candidateScore, out _))
                continue;
            matched = true;
            score = Math.Max(score, candidateScore);
        }
        if (!matched && metadata.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            matched = true;
            score = 0;
        }
        return matched;
    }

    private async Task OpenPaletteFileAsync(string path, int line = 0, int column = 1)
    {
        if (!File.Exists(path))
        {
            ForgetQuickAccessFile(path);
            await ShowNotFoundDialogAsync(path, isFolder: false);
            return;
        }

        await OpenFileFromPathAsync(path);
        if (line > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (FileSystemPaths.Equals(_currentFilePath, path))
                    GoToLineInActiveEditor(line, column);
            }, DispatcherPriority.Background);
        }
    }

    private async Task OpenPaletteFolderAsync(string path)
    {
        if (!Directory.Exists(path))
        {
            await ShowNotFoundDialogAsync(path, isFolder: true);
            return;
        }
        await OpenFolderFromPathAsync(path);
    }

    private string IndentationConfirmation() =>
        $"Indentation: {(InsertSpaces ? $"{TabSize} spaces" : $"tabs, size {TabSize}")}.";

    private async Task ApplyPaletteFileEncodingAsync(System.Text.Encoding encoding)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        if (!HasFileOpen || !IsTextEditorVisible || ActiveEditorTab is not { IsUntitled: false } tab ||
            EditorTextBox?.Document is not { } document || string.IsNullOrWhiteSpace(tab.Path))
            return;

        var pane = _activeEditorPane;
        var editor = EditorTextBox;
        var path = tab.Path;
        var originalEncoding = tab.Encoding ?? _currentFileEncoding;
        var lineEnding = tab.LineEnding;
        if (encoding.CodePage == originalEncoding.CodePage &&
            encoding.GetPreamble().Length == originalEncoding.GetPreamble().Length)
            return;

        try
        {
            if (IsTabDiskStateChanged(tab))
                throw new IOException($"\"{Path.GetFileName(path)}\" changed on disk and was left untouched.");

            var documentVersion = document.Version;
            var snapshot = EditorTextSnapshotStore.GetSnapshot(document);
            var expectedWriteTimeUtc = tab.LastKnownLength >= 0 ? tab.LastKnownWriteTimeUtc : (DateTime?)null;
            var expectedLength = tab.LastKnownLength >= 0 ? tab.LastKnownLength : (long?)null;
            await Task.Run(() => WriteTextFileAtomicallyAsync(
                path, snapshot, lineEnding, encoding, expectedWriteTimeUtc, expectedLength,
                async () => await Dispatcher.UIThread.InvokeAsync(() => OpenTabs.Contains(tab) && FileSystemPaths.Equals(tab.Path, path))));

            if (!OpenTabs.Contains(tab) || !FileSystemPaths.Equals(tab.Path, path))
                return;

            var documentUnchanged = ReferenceEquals(document.Version, documentVersion);
            tab.Content = string.Empty;
            tab.Encoding = encoding;
            tab.IsDirty = !documentUnchanged;
            tab.IsModifiedExternally = false;
            CaptureTabDiskState(tab);
            RecordOpenDocumentSelfSave(tab);
            if (ReferenceEquals(_activeEditorPane, pane) && ReferenceEquals(EditorTextBox, editor) && ReferenceEquals(pane.ActiveTab, tab))
            {
                _currentFileEncoding = encoding;
                _isDirty = !documentUnchanged;
                OnPropertyChanged(nameof(EncodingDisplayText));
                OnPropertyChanged(nameof(IsDocumentDirty));
            }
            RefreshState(fullRefresh: true);
        }
        catch (Exception ex)
        {
            await ShowWarningDialogAsync("Change encoding", ex);
        }
    }

    private async Task ApplyPaletteLineEndingAsync(Kodo.Models.LineEnding lineEnding)
    {
        if (!HasFileOpen || !IsTextEditorVisible || ActiveEditorTab is not { IsUntitled: false } tab ||
            EditorTextBox?.Document is not { } document || string.IsNullOrWhiteSpace(tab.Path))
            return;

        var pane = _activeEditorPane;
        var editor = EditorTextBox;
        var path = tab.Path;
        var originalLineEnding = tab.LineEnding;
        var encoding = tab.Encoding ?? _currentFileEncoding;
        if (lineEnding == originalLineEnding)
            return;

        try
        {
            if (IsTabDiskStateChanged(tab))
                throw new IOException($"\"{Path.GetFileName(path)}\" changed on disk and was left untouched.");

            var documentVersion = document.Version;
            var snapshot = EditorTextSnapshotStore.GetSnapshot(document);
            var expectedWriteTimeUtc = tab.LastKnownLength >= 0 ? tab.LastKnownWriteTimeUtc : (DateTime?)null;
            var expectedLength = tab.LastKnownLength >= 0 ? tab.LastKnownLength : (long?)null;
            await Task.Run(() => WriteTextFileAtomicallyAsync(
                path, snapshot, lineEnding, encoding, expectedWriteTimeUtc, expectedLength,
                async () => await Dispatcher.UIThread.InvokeAsync(() => OpenTabs.Contains(tab) && FileSystemPaths.Equals(tab.Path, path))));

            if (!OpenTabs.Contains(tab) || !FileSystemPaths.Equals(tab.Path, path))
                return;

            var documentUnchanged = ReferenceEquals(document.Version, documentVersion);
            tab.LineEnding = lineEnding;
            tab.Content = string.Empty;
            tab.IsDirty = !documentUnchanged;
            tab.IsModifiedExternally = false;
            CaptureTabDiskState(tab);
            RecordOpenDocumentSelfSave(tab);
            if (ReferenceEquals(_activeEditorPane, pane) && ReferenceEquals(EditorTextBox, editor) && ReferenceEquals(pane.ActiveTab, tab))
            {
                _currentLineEnding = lineEnding;
                _isDirty = !documentUnchanged;
                OnPropertyChanged(nameof(LineEndingDisplayText));
                OnPropertyChanged(nameof(IsLineEndingVisible));
                OnPropertyChanged(nameof(IsDocumentDirty));
            }
            RefreshState(fullRefresh: true);
        }
        catch (Exception ex)
        {
            await ShowWarningDialogAsync("Change line ending", ex);
        }
    }

    private bool GoToLineInActiveEditor(int line, int column = 1)
    {
        if (!IsTextEditorVisible || EditorTextBox?.Document is not { } doc || EditorTextBox.TextArea is not { } textArea)
            return false;
        var docLine = doc.GetLineByNumber(Math.Clamp(line, 1, doc.LineCount));
        textArea.ClearSelection();
        SetCaretOffsetSafely(textArea.Caret, doc, docLine.Offset + Math.Clamp(column - 1, 0, docLine.Length));
        EditorTextBox.Focus();
        EditorInvalidateEditorLayers();
        return true;
    }

    private bool GoToOffsetInActiveEditor(int offset)
    {
        if (!IsTextEditorVisible || EditorTextBox?.Document is not { } doc || EditorTextBox.TextArea is not { } textArea)
            return false;
        textArea.ClearSelection();
        SetCaretOffsetSafely(textArea.Caret, doc, offset);
        EditorTextBox.Focus();
        EditorInvalidateEditorLayers();
        return true;
    }

    internal void OpenBranchPalette() => ShowCommandPalette(prefix: "> Switch Branch:");

    private List<PaletteCommand> BuildCommandPaletteCommands()
    {
        var lspPath = _currentFilePath;
        bool LspSupports(string method) => LspEnabled && !string.IsNullOrWhiteSpace(lspPath) &&
            GetLspClientForFile(lspPath, method) is { IsInitialized: true };
        var rules = CurrentLanguageExtension?.LangRules;
        var hasDefinitionProvider = rules?.HasDefinitionProvider == true || LspSupports("textDocument/definition");
        var hasFormatter = rules?.HasFormatter == true || LspSupports("textDocument/formatting");
        var hasReferences = rules?.HasReferenceProvider == true || LspSupports("textDocument/references");
        var hasCodeActions = rules?.HasCodeActionProvider == true || LspSupports("textDocument/codeAction");
        var hasWritableTextFile = HasFileOpen && IsTextEditorVisible && ActiveEditorTab is { IsUntitled: false, Path.Length: > 0 };

        bool HasDocument() => IsTextEditorVisible && EditorTextBox?.Document is not null;
        bool CanEditDocument() => HasDocument() && EditorTextBox?.IsReadOnly != true;
        bool HasLspDocument(string method) => HasDocument() && LspSupports(method);
        Task WithEditor(Action<AvaloniaEdit.Document.TextDocument, AvaloniaEdit.Editing.TextArea> action)
        {
            if (EditorTextBox?.Document is { } doc && EditorTextBox.TextArea is { } area)
                action(doc, area);
            return Task.CompletedTask;
        }
        Task RunMenuHandler(Action<object?, RoutedEventArgs> handler)
        {
            handler(null, null!);
            return Task.CompletedTask;
        }
        async Task RunCompilerCommandAsync(bool isBuild) => await ExecuteCurrentCommandAsync(isBuild, extraArgs: null);
        async Task ToggleExplorerExpansionAsync()
        {
            _isFileTreeExpanded = !_isFileTreeExpanded;
            if (!_isFileTreeExpanded)
            {
                if (!string.IsNullOrWhiteSpace(_currentFolderPath))
                    await PopulateFileTreeAsync(_currentFolderPath);
                return;
            }

            var rootDirs = FileTreeItems.Where(item => item.IsDirectory && item.Depth == 0 && !item.IsExpanded).ToList();
            foreach (var directory in rootDirs)
                await ToggleDirectoryExpansionAsync(directory);
        }
        async Task CloseAllTabsAsync()
        {
            foreach (var tab in OpenTabs.Where(candidate => !candidate.IsPinned).ToList())
            {
                if (!await RequestCloseTabAsync(tab))
                    break;
            }
        }
        async Task CloseTabsToRightAsync()
        {
            if (ActiveEditorTab is not { } activeTab) return;
            var index = OpenTabs.IndexOf(activeTab);
            if (index < 0) return;
            foreach (var tab in OpenTabs.Skip(index + 1).ToList())
                if (!await RequestCloseTabAsync(tab)) break;
        }
        void ActivateAdjacentTab(int direction)
        {
            var pane = _activeEditorPane;
            var tabs = pane.Tabs.Count > 0 ? pane.Tabs : OpenTabs;
            if (tabs.Count == 0) return;
            var index = pane.ActiveTab is null ? -1 : tabs.IndexOf(pane.ActiveTab);
            var next = (index + direction + tabs.Count) % tabs.Count;
            ActivateTab(tabs[next]);
        }

        var commands = new List<PaletteCommand>
        {
            new("Go to Home", "Navigation", "GoHome", () => { NavigateTo(AppPage.Home); return Task.CompletedTask; }, Keywords: "welcome start", Id: "cmd.go-to-home"),
            new("Go to Editor", "Navigation", "GoEditor", () => { NavigateTo(AppPage.Editor); FocusEditor(); return Task.CompletedTask; }, Keywords: "code workspace", Id: "cmd.go-to-editor"),
            new("Open Atlas", "Navigation", "", () => { NavigateTo(AppPage.Atlas); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph structure explore", Id: "cmd.open-atlas"),
            new("Open Insight Dashboard", "Navigation", "", () => { NavigateTo(AppPage.Insight); return Task.CompletedTask; }, Keywords: "personalization personalisation learning dashboard preferences", Id: "cmd.open-insight-dashboard"),
            new("Show All Commands", "Navigation", "CommandPalette", () => { ShowCommandPalette(commandsOnly: true); return Task.CompletedTask; }, Keywords: "command palette search actions", Id: "cmd.command-palette"),
            new("Quick Access: Go to File", "Navigation", "QuickAccess", () => { ShowCommandPalette(); return Task.CompletedTask; }, Keywords: "open file quick search", Id: "cmd.quick-access"),
            new("Run Top Quick Action", "Editor", "QuickActions", async () => { if (QuickActions.FirstOrDefault() is { } action) await ExecuteQuickAction(action.Id); }, () => IsQuickActionsEnabled && QuickActions.Count > 0, "quick action suggest", Id: "cmd.run-top-quick-action"),
            new("Close Overlay", "Navigation", "CloseOverlay", () => { CloseActiveOverlay(); return Task.CompletedTask; }, Keywords: "dismiss escape back close panel", Id: "cmd.close-overlay"),
            new("Atlas: Focus Filter", "Navigation", "AtlasFilter", () => { FocusAtlasFilter(); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph search filter", Id: "cmd.atlas-focus-filter"),
            new("Atlas: Reveal Active File", "Navigation", "", async () => { if (ActiveEditorTab?.Path is { Length: > 0 } path) await RevealInAtlasAsync(path); }, () => IsFolderOpen && ActiveEditorTab is { IsUntitled: false }, Keywords: "project map graph locate show find", Id: "cmd.atlas-reveal-active-file"),
            new("Atlas: Rebuild Map", "Navigation", "", () => { UpdateAtlasProject(force: true); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph reindex refresh", Id: "cmd.atlas-rebuild"),
            new("Atlas: Collapse Map", "Navigation", "", () => { CollapseAtlasMap(); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph fold fold all", Id: "cmd.atlas-collapse"),
            new("Atlas: Expand Map", "Navigation", "", () => { ExpandAtlasMap(); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph unfold expand all", Id: "cmd.atlas-expand"),
            new("Atlas: Reveal Active Folder", "Navigation", "", () => RevealAtlasActiveFolderAsync(), () => IsFolderOpen && ActiveEditorTab is { IsUntitled: false }, Keywords: "project map graph locate show directory folder", Id: "cmd.atlas-reveal-active-folder"),
            new("Atlas: Find References", "Navigation", "", () => { _ = ExploreAtlasReferencesAsync(); return Task.CompletedTask; }, () => IsFolderOpen && HasAtlasReferenceAnalysis(_atlasSelectedNode), Keywords: "project map graph references usages callers relationships", Id: "cmd.atlas-find-references"),
            new("Atlas: Show Callers", "Navigation", "", () => { _ = ExploreAtlasCallsAsync(incoming: true); return Task.CompletedTask; }, () => IsFolderOpen && HasAtlasCallAnalysis(_atlasSelectedNode), Keywords: "project map graph call hierarchy incoming callers relationships", Id: "cmd.atlas-show-callers"),
            new("Atlas: Show Called Methods", "Navigation", "", () => { _ = ExploreAtlasCallsAsync(incoming: false); return Task.CompletedTask; }, () => IsFolderOpen && HasAtlasCallAnalysis(_atlasSelectedNode), Keywords: "project map graph call hierarchy outgoing calls relationships", Id: "cmd.atlas-show-called-methods"),
            new("Atlas: Explore Dependencies", "Navigation", "", () => { _ = ExploreAtlasDependenciesAsync(incoming: false); return Task.CompletedTask; }, () => IsFolderOpen && HasAtlasDependencyAnalysis(_atlasSelectedNode, incoming: false), Keywords: "project map graph dependencies imports files relationships", Id: "cmd.atlas-explore-dependencies"),
            new("Atlas: Explore Referencing Files", "Navigation", "", () => { _ = ExploreAtlasDependenciesAsync(incoming: true); return Task.CompletedTask; }, () => IsFolderOpen && HasAtlasDependencyAnalysis(_atlasSelectedNode, incoming: true), Keywords: "project map graph dependants referencing files relationships", Id: "cmd.atlas-explore-referencing-files"),
            new("Atlas: Expand Related Nodes", "Navigation", "", () => { _ = ExploreAtlasRelatedNodesAsync(); return Task.CompletedTask; }, () => IsFolderOpen && HasAtlasRelationshipAnalysis(_atlasSelectedNode), Keywords: "project map graph expand related relationships", Id: "cmd.atlas-expand-related"),
            new("Atlas: Focus Selected Node", "Navigation", "", () => { FocusAtlasSelectedNode(); return Task.CompletedTask; }, () => IsFolderOpen && IsAtlasSelectionVisible, Keywords: "project map graph focus zoom selection", Id: "cmd.atlas-focus-selected"),
            new("Atlas: Return to Project Map", "Navigation", "", () => { ReturnToAtlasProjectMap(); return Task.CompletedTask; }, () => IsFolderOpen && HasAtlasRelationships, Keywords: "project map graph reset relationships clear", Id: "cmd.atlas-return-to-map"),
            new("Atlas: Toggle References", "Navigation", "", () => { IsAtlasReferencesVisible = !IsAtlasReferencesVisible; return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph filter references relationships", Id: "cmd.atlas-toggle-references"),
            new("Atlas: Toggle Calls", "Navigation", "", () => { IsAtlasCallsVisible = !IsAtlasCallsVisible; return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph filter calls relationships", Id: "cmd.atlas-toggle-calls"),
            new("Atlas: Toggle File Dependencies", "Navigation", "", () => { IsAtlasDependenciesVisible = !IsAtlasDependenciesVisible; return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph filter dependencies relationships", Id: "cmd.atlas-toggle-dependencies"),
            new("Atlas: Fit Map in View", "Navigation", "", () => { FitAtlasMap(); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph zoom show all", Id: "cmd.atlas-fit-map"),
            new("Atlas: Zoom In", "Navigation", "", () => { _atlasView?.ZoomIn(); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph closer bigger", Id: "cmd.atlas-zoom-in"),
            new("Atlas: Zoom Out", "Navigation", "", () => { _atlasView?.ZoomOut(); return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph farther smaller", Id: "cmd.atlas-zoom-out"),
            new("Atlas: Copy Selected Path", "Navigation", "", () => CopySelectedAtlasPathAsync(), () => IsFolderOpen && _atlasSelectedNode?.FullPath is { Length: > 0 }, Keywords: "project map graph clipboard location", Id: "cmd.atlas-copy-selected-path"),
            new("Atlas: Map Codebase", "Navigation", "", async () => await MapAtlasCodebaseAsync(), () => IsFolderOpen && _atlasGraph is not null, Keywords: "project map graph dependencies references", Id: "cmd.atlas-map-codebase"),
            new("Atlas: Toggle Dot Grid", "Navigation", "", () => { IsAtlasGridVisible = !IsAtlasGridVisible; return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "project map graph background dots", Id: "cmd.atlas-toggle-grid"),
            new("Atlas: Toggle Tips", "Navigation", "", () => { IsAtlasTipsVisible = !IsAtlasTipsVisible; return Task.CompletedTask; }, Keywords: "project map graph sidebar hints help", Id: "cmd.atlas-toggle-tips"),
            new("Atlas: Open Atlas Settings", "Preferences", "OpenSettings", () =>
            {
                NavigateTo(AppPage.Settings);
                Dispatcher.UIThread.Post(() => ActivateSettingsSection("atlas"), DispatcherPriority.Loaded);
                return Task.CompletedTask;
            }, Keywords: "project map graph configure options preferences", Id: "cmd.atlas-settings"),
            new("Open Settings", "Preferences", "OpenSettings", () => { NavigateTo(AppPage.Settings); return Task.CompletedTask; }, Keywords: "preferences options", Id: "cmd.open-settings"),
            new("Search Settings…", "Preferences", "", () =>
            {
                NavigateTo(AppPage.Settings);
                Dispatcher.UIThread.Post(() => FindSettingsControl<TextBox>("SettingsSearchTextBox")?.Focus(), DispatcherPriority.Input);
                return Task.CompletedTask;
            }, Keywords: "preferences find setting configuration", Id: "cmd.search-settings"),
            new("Open Marketplace", "Extensions", "OpenExtensions", () => { NavigateTo(AppPage.Extensions); RefreshMarketplaceConnectivityState(); _ = RefreshExtensionsDataAsync(); return Task.CompletedTask; }, Keywords: "plugins extensions themes", Id: "cmd.open-marketplace"),
            new("Marketplace: Installed Extensions", "Extensions", "", () => { NavigateTo(AppPage.Extensions); OpenMarketplaceTab(ExtensionsTabModes.Installed); return Task.CompletedTask; }, Keywords: "plugins extensions installed list", Id: "cmd.marketplace-tab-installed"),
            new("Marketplace: Language Extensions", "Extensions", "", () => { NavigateTo(AppPage.Extensions); OpenMarketplaceTab(ExtensionsTabModes.Languages); return Task.CompletedTask; }, Keywords: "plugins extensions languages marketplace", Id: "cmd.marketplace-tab-languages"),
            new("Marketplace: Themes", "Extensions", "", () => { NavigateTo(AppPage.Extensions); OpenMarketplaceTab(ExtensionsTabModes.Themes); return Task.CompletedTask; }, Keywords: "plugins extensions themes marketplace colors colours", Id: "cmd.marketplace-tab-themes"),
            new("Marketplace: Plugins", "Extensions", "", () => { NavigateTo(AppPage.Extensions); OpenMarketplaceTab(ExtensionsTabModes.Plugins); return Task.CompletedTask; }, Keywords: "plugins extensions marketplace", Id: "cmd.marketplace-tab-plugins"),
            new("Marketplace: Compilers", "Extensions", "", () => { NavigateTo(AppPage.Extensions); OpenMarketplaceTab(ExtensionsTabModes.Compilers); return Task.CompletedTask; }, Keywords: "plugins extensions compilers run build", Id: "cmd.marketplace-tab-compilers"),
            new("Extensions: Refresh Marketplace", "Extensions", "", () => RefreshExtensionsDataAsync(force: true), Keywords: "plugins extensions reload update", Id: "cmd.marketplace-refresh"),
            new("Extensions: Open Extensions Folder", "Extensions", "", () => OpenExtensionsFolderAsync(), Keywords: "plugins extensions directory install folder", Id: "cmd.marketplace-open-folder"),
            new("Extensions: Update All", "Extensions", "", () => UpdateAllMarketplaceExtensionsAsync(), () => CanUpdateAllExtensions, Keywords: "plugins extensions upgrade", Id: "cmd.marketplace-update-all"),
            new("Keyboard Shortcuts", "Preferences", "", ShowKeyboardShortcutsAsync, Keywords: "keybind hotkey dialog window", Id: "cmd.keyboard-shortcuts"),
            new("Open Tutorial", "Help", "", () => { NavigateTo(AppPage.Tutorial); return Task.CompletedTask; }, Keywords: "getting started help guide", Id: "cmd.open-tutorial"),
            new("Open What's New", "Help", "", () => { NavigateTo(AppPage.WhatsNew); return Task.CompletedTask; }, Keywords: "release notes updates changelog", Id: "cmd.open-what-s-new"),
            new(IsSplitScreenVisible ? "Close Split Editor" : "Split Editor Right", "View", "ToggleSplitEditor", () => { if (IsSplitScreenVisible) CloseSplitEditor(); else ShowSplitEditor(); return Task.CompletedTask; }, () => CanToggleSplitEditor, "side by side pane group", Id: "cmd.toggle-split-editor"),
            new("Focus First Editor Group", "View", "FocusFirstEditorGroup", () => { FocusEditorPane(_editorPane); return Task.CompletedTask; }, () => IsSplitScreenVisible, "pane group left", Id: "cmd.focus-first-editor-group"),
            new("Focus Second Editor Group", "View", "FocusSecondEditorGroup", () => { FocusEditorPane(_secondaryEditorPane); return Task.CompletedTask; }, () => IsSplitScreenVisible, "pane group right", Id: "cmd.focus-second-editor-group"),
            new("Focus Other Editor Pane", "View", "FocusOtherEditor", () => { FocusOtherEditorPaneButton_OnClick(null, new RoutedEventArgs()); return Task.CompletedTask; }, () => IsSplitScreenVisible && (_editorPane.ActiveTab is not null || _secondaryEditorPane.ActiveTab is not null), "switch group editor", Id: "cmd.focus-other-editor-pane"),
            new("Open Active File to the Side", "View", "OpenActiveFileToSide", () => { OpenActiveFileToSide(); return Task.CompletedTask; }, () => ActiveEditorTab is not null && IsTextEditorVisible, "split move beside", Id: "cmd.open-active-file-to-the-side"),

            new("Go to Line…", "Navigation", "GoToLine", () => { SetPaletteText(":"); return Task.CompletedTask; }, HasDocument, "jump line number", KeepOpen: true, Badge: ":", Id: "cmd.go-to-line"),
            new("Select Current Line", "Editor", "SelectCurrentLine", () => WithEditor((doc, area) => EditorSelectCurrentLine(doc, area)), HasDocument, "select line", Id: "cmd.select-current-line"),
            new("Go to Symbol in File…", "Navigation", "", () => { SetPaletteText("@"); return Task.CompletedTask; }, HasDocument, "outline function method class member", KeepOpen: true, Badge: "@", Id: "cmd.go-to-symbol-in-file"),
            new("Next Tab", "Navigation", "", () => { ActivateAdjacentTab(1); return Task.CompletedTask; }, () => _activeEditorPane.Tabs.Count > 1 || OpenTabs.Count > 1, "editor file cycle", Id: "cmd.next-tab"),
            new("Previous Tab", "Navigation", "", () => { ActivateAdjacentTab(-1); return Task.CompletedTask; }, () => _activeEditorPane.Tabs.Count > 1 || OpenTabs.Count > 1, "editor file cycle", Id: "cmd.previous-tab"),

            new("New File", "File", "NewFile", () => { NewFile(); return Task.CompletedTask; }, Keywords: "create", Id: "cmd.new-file"),
            new("Open File…", "File", "OpenFile", async () => await OpenFileAsync(), Keywords: "browse picker dialog", Id: "cmd.open-file"),
            new("Open Folder…", "File", "OpenFolder", async () => await OpenFolderAsync(), Keywords: "workspace project picker dialog", Id: "cmd.open-folder"),
            new("Close Folder", "File", "CloseFolder", () => { if (IsFolderOpen) CloseFolder(); return Task.CompletedTask; }, () => IsFolderOpen, "workspace project", Id: "cmd.close-folder"),
            new("Save", "File", "Save", async () => { await SaveAsync(); }, () => ActiveEditorTab is not null, "file picker dialog", Id: "cmd.save"),
            new("Save As…", "File", "SaveAs", async () => { await SaveAsAsync(); }, () => ActiveEditorTab is not null, "file picker dialog", Id: "cmd.save-as"),
            new("Save All", "File", "", async () => await SaveAllAsync(), () => OpenTabs.Any(tab => tab.IsDirty), "dialog file", Id: "cmd.save-all"),
            new("Toggle Bookmark", "Navigation", "", () => { ToggleBookmarkAtCaret(); return Task.CompletedTask; }, HasDocument, "bookmark line", Id: "cmd.toggle-bookmark"),
            new("Next Bookmark", "Navigation", "", () => { NextBookmark(); return Task.CompletedTask; }, () => HasDocument() && IsFolderOpen, "bookmark forward", Id: "cmd.next-bookmark"),
            new("Previous Bookmark", "Navigation", "", () => { PreviousBookmark(); return Task.CompletedTask; }, () => HasDocument() && IsFolderOpen, "bookmark backward", Id: "cmd.previous-bookmark"),
            new("Clear File Bookmarks", "Navigation", "", () => { ClearFileBookmarks(); return Task.CompletedTask; }, () => HasDocument() && IsFolderOpen, "remove bookmarks file", Id: "cmd.clear-file-bookmarks"),
            new("Clear All Bookmarks", "Navigation", "", async () => await ClearAllBookmarksAsync(), () => IsFolderOpen && HasBookmarks, "remove bookmarks workspace", Id: "cmd.clear-all-bookmarks"),
            new("Show Bookmarks", "View", "", () => { ShowBookmarks(); return Task.CompletedTask; }, () => IsFolderOpen, "bookmark list panel", Id: "cmd.show-bookmarks"),
            new("Encoding: UTF-8", "File", "", () => ApplyPaletteFileEncodingAsync(new System.Text.UTF8Encoding(false)), () => hasWritableTextFile, "charset no bom", Id: "cmd.encoding-utf-8", Confirm: () => "File encoding: UTF-8."),
            new("Encoding: UTF-8 with BOM", "File", "", () => ApplyPaletteFileEncodingAsync(new System.Text.UTF8Encoding(true)), () => hasWritableTextFile, "charset signature", Id: "cmd.encoding-utf-8-with-bom", Confirm: () => "File encoding: UTF-8 with BOM."),
            new("Encoding: UTF-16 LE", "File", "", () => ApplyPaletteFileEncodingAsync(System.Text.Encoding.Unicode), () => hasWritableTextFile, "charset little endian unicode", Id: "cmd.encoding-utf-16-le", Confirm: () => "File encoding: UTF-16 LE."),
            new("Encoding: UTF-16 BE", "File", "", () => ApplyPaletteFileEncodingAsync(System.Text.Encoding.BigEndianUnicode), () => hasWritableTextFile, "charset big endian unicode", Id: "cmd.encoding-utf-16-be", Confirm: () => "File encoding: UTF-16 BE."),
            new("Encoding: UTF-32", "File", "", () => ApplyPaletteFileEncodingAsync(System.Text.Encoding.UTF32), () => hasWritableTextFile, "charset unicode", Id: "cmd.encoding-utf-32", Confirm: () => "File encoding: UTF-32."),
            new("Encoding: Windows-1252", "File", "", () => ApplyPaletteFileEncodingAsync(System.Text.Encoding.GetEncoding(1252)), () => hasWritableTextFile, "charset ansi", Id: "cmd.encoding-windows-1252", Confirm: () => "File encoding: Windows-1252."),
            new("Encoding: ASCII", "File", "", () => ApplyPaletteFileEncodingAsync(System.Text.Encoding.ASCII), () => hasWritableTextFile, "charset", Id: "cmd.encoding-ascii", Confirm: () => "File encoding: ASCII."),
            new("Line Ending: LF", "File", "", () => ApplyPaletteLineEndingAsync(Kodo.Models.LineEnding.LF), () => hasWritableTextFile, "eol unix macos newline", Id: "cmd.line-ending-lf", Confirm: () => "Line endings: LF."),
            new("Line Ending: CRLF", "File", "", () => ApplyPaletteLineEndingAsync(Kodo.Models.LineEnding.CRLF), () => hasWritableTextFile, "eol windows newline", Id: "cmd.line-ending-crlf", Confirm: () => "Line endings: CRLF."),
            new("Line Ending: CR", "File", "", () => ApplyPaletteLineEndingAsync(Kodo.Models.LineEnding.CR), () => hasWritableTextFile, "eol classic mac newline", Id: "cmd.line-ending-cr", Confirm: () => "Line endings: CR."),
            new("Indentation: Spaces 2", "Editor", "", () => { InsertSpaces = true; TabSize = 2; return Task.CompletedTask; }, () => HasDocument(), "indent tab width", Id: "cmd.indentation-spaces-2", Confirm: () => IndentationConfirmation()),
            new("Indentation: Spaces 4", "Editor", "", () => { InsertSpaces = true; TabSize = 4; return Task.CompletedTask; }, () => HasDocument(), "indent tab width", Id: "cmd.indentation-spaces-4", Confirm: () => IndentationConfirmation()),
            new("Indentation: Spaces 8", "Editor", "", () => { InsertSpaces = true; TabSize = 8; return Task.CompletedTask; }, () => HasDocument(), "indent tab width", Id: "cmd.indentation-spaces-8", Confirm: () => IndentationConfirmation()),
            new("Indentation: Tabs, size 2", "Editor", "", () => { InsertSpaces = false; TabSize = 2; return Task.CompletedTask; }, () => HasDocument(), "indent tab width", Id: "cmd.indentation-tabs-size-2", Confirm: () => IndentationConfirmation()),
            new("Indentation: Tabs, size 4", "Editor", "", () => { InsertSpaces = false; TabSize = 4; return Task.CompletedTask; }, () => HasDocument(), "indent tab width", Id: "cmd.indentation-tabs-size-4", Confirm: () => IndentationConfirmation()),
            new("Indentation: Tabs, size 8", "Editor", "", () => { InsertSpaces = false; TabSize = 8; return Task.CompletedTask; }, () => HasDocument(), "indent tab width", Id: "cmd.indentation-tabs-size-8", Confirm: () => IndentationConfirmation()),
            new("Close Active Tab", "File", "CloseTab", async () => { if (ActiveEditorTab is not null) await RequestCloseTabAsync(ActiveEditorTab); }, () => ActiveEditorTab is not null, Id: "cmd.close-active-tab"),
            new("Close Other Tabs", "File", "", CloseOtherTabsAsync, () => OpenTabs.Count > 1, "close tabs documents", Id: "cmd.close-other-tabs"),
            new("Close Tabs to the Right", "File", "", CloseTabsToRightAsync, () => ActiveEditorTab is not null && OpenTabs.IndexOf(ActiveEditorTab) < OpenTabs.Count - 1, "close tabs below after", Id: "cmd.close-tabs-to-the-right"),
            new("Close All Tabs", "File", "", CloseAllTabsAsync, () => OpenTabs.Any(tab => !tab.IsPinned), "close documents", Id: "cmd.close-all-tabs"),
            new("Copy Active File Path", "File", "", () => CopyActiveFilePathAsync(relative: false), () => ActiveEditorTab is { IsUntitled: false }, "copy location directory", Id: "cmd.copy-active-file-path"),
            new("Copy Active File Relative Path", "File", "", () => CopyActiveFilePathAsync(relative: true), () => ActiveEditorTab is { IsUntitled: false }, "copy location workspace", Id: "cmd.copy-active-file-relative-path"),
            new("Copy Active File Name", "File", "", async () =>
            {
                if (ActiveEditorTab is { IsUntitled: false, Path: { } path } && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(Path.GetFileName(path));
            }, () => ActiveEditorTab is { IsUntitled: false }, "copy basename", Id: "cmd.copy-active-file-name"),
            new("Reveal Active File in File Manager", "File", "", RevealActiveFileAsync, () => ActiveEditorTab is { IsUntitled: false }, "show explorer folder finder", Id: "cmd.reveal-active-file-in-file-manager"),
            new("Open Active File Folder in Terminal", "Terminal", "", () => { OpenActiveFileInTerminal(); return Task.CompletedTask; }, () => ActiveEditorTab is { IsUntitled: false }, "integrated shell directory", Id: "cmd.open-active-file-folder-in-terminal"),
            new("Open Workspace in Integrated Terminal", "Terminal", "", () => { TryOpenWorkspaceInIntegratedTerminal(); return Task.CompletedTask; }, () => IsFolderOpen && IsTerminalSupported, "integrated shell workspace project directory", Id: "cmd.open-workspace-in-terminal"),

            new("Find in File", "Search", "FindInFile", () => { OpenSearchPanel(SearchMode.FindInFile); return Task.CompletedTask; }, () => ActiveEditorTab is not null, Id: "cmd.find-in-file"),
            new("Find in Project", "Search", "FindInProject", () => { OpenSearchPanel(SearchMode.ProjectSearch); return Task.CompletedTask; }, () => IsFolderOpen, "search text files", Id: "cmd.find-in-project"),
            new("Search Selected Text", "Search", "", () => { SearchSelectedText(); return Task.CompletedTask; }, () => HasDocument() && EditorTextBox?.TextArea?.Selection is { IsEmpty: false }, "selection find fill", Id: "cmd.search-selection"),
            new("Search Selection in Project", "Search", "", () => { SearchSelectionInProject(); return Task.CompletedTask; }, () => IsFolderOpen && HasDocument() && EditorTextBox?.TextArea?.Selection is { IsEmpty: false }, "selection project find", Id: "cmd.search-selection-in-project"),
            new("Find Next", "Search", "", () => RunMenuHandler((_, _) => FindInEditor(forward: true)), () => IsSearchPanelActive && IsTextEditorVisible && !string.IsNullOrEmpty(FindText), "next match", Id: "cmd.find-next"),
            new("Find Previous", "Search", "", () => RunMenuHandler((_, _) => FindInEditor(forward: false)), () => IsSearchPanelActive && IsTextEditorVisible && !string.IsNullOrEmpty(FindText), "previous match", Id: "cmd.find-previous"),
            new("Toggle Match Case", "Search", "", () => { IsSearchMatchCaseEnabled = !IsSearchMatchCaseEnabled; return Task.CompletedTask; }, () => IsSearchPanelActive, "search case sensitive", Id: "cmd.toggle-match-case"),
            new("Toggle Whole Word", "Search", "", () => { IsSearchWholeWordEnabled = !IsSearchWholeWordEnabled; return Task.CompletedTask; }, () => IsSearchPanelActive, "search exact word", Id: "cmd.toggle-whole-word"),
            new("Toggle Regular Expression Search", "Search", "", () => { IsSearchRegexEnabled = !IsSearchRegexEnabled; return Task.CompletedTask; }, () => IsSearchPanelActive, "search regex pattern", Id: "cmd.toggle-regular-expression-search"),
            new("Toggle Search Filters", "Search", "", () => RunMenuHandler(SearchFilterButton_OnClick), () => IsSearchPanelActive, "include exclude glob files", Id: "cmd.toggle-search-filters"),
            new("Search Files by Name", "Search", "", () => { OpenSearchPanel(SearchMode.FileByName); return Task.CompletedTask; }, () => CanShowSearchPanelForMode(SearchMode.FileByName), "file name quick open", Id: "cmd.search-file-by-name"),
            new("Replace in File", "Search", "", () => RunMenuHandler((_, _) => ReplaceCurrentMatch()), () => IsFindInFileSearchMode && CanEditDocument(), "find replace current", Id: "cmd.replace"),
            new("Replace All in File", "Search", "", () => RunMenuHandler(ReplaceAllButton_OnClick), () => IsFindInFileSearchMode && CanEditDocument() && !string.IsNullOrEmpty(FindText), "find replace every", Id: "cmd.replace-all"),

            new("Go to Definition", "Editor", "GoToDefinition", () => { GoToDefinitionAtCaret(); return Task.CompletedTask; }, () => HasDocument() && hasDefinitionProvider, "language server navigation", Id: "cmd.go-to-definition"),
            new("Go Back", "Navigation", "EditorGoBack", () => NavigateEditorHistoryAsync(true), HasDocument, "previous location history", Id: "cmd.go-back"),
            new("Go Forward", "Navigation", "EditorGoForward", () => NavigateEditorHistoryAsync(false), HasDocument, "next location history", Id: "cmd.go-forward"),
            new("Next Problem", "Editor", "NextProblem", () => { NavigateEditorDiagnostic(1); return Task.CompletedTask; }, () => HasDocument() && (_errorHighlightRenderer.Spans.Count > 0 || _deadCodeHighlightRenderer.Spans.Count > 0), "diagnostic error warning", Id: "cmd.next-problem"),
            new("Previous Problem", "Editor", "PreviousProblem", () => { NavigateEditorDiagnostic(-1); return Task.CompletedTask; }, () => HasDocument() && (_errorHighlightRenderer.Spans.Count > 0 || _deadCodeHighlightRenderer.Spans.Count > 0), "diagnostic error warning", Id: "cmd.previous-problem"),
            new("Go to Type Definition", "Editor", "", () => RunMenuHandler(EditorTypeDefinitionMenuItem_OnClick), () => HasLspDocument("textDocument/typeDefinition"), "language server", Id: "cmd.go-to-type-definition"),
            new("Go to Implementation", "Editor", "", () => RunMenuHandler(EditorImplementationMenuItem_OnClick), () => HasLspDocument("textDocument/implementation"), "language server", Id: "cmd.go-to-implementation"),
            new("Find All References", "Editor", "", () => RunMenuHandler(EditorFindReferencesMenuItem_OnClick), () => HasDocument() && hasReferences, "usages", Id: "cmd.find-all-references"),
            new("Rename Symbol…", "Editor", "", () => RunMenuHandler(EditorRenameSymbolMenuItem_OnClick), () => CanEditDocument() && LspSupports("textDocument/rename"), "refactor dialog rename input", Id: "cmd.rename-symbol"),
            new("Show Document Symbols", "Editor", "", () => RunMenuHandler(EditorDocumentSymbolsMenuItem_OnClick), () => HasLspDocument("textDocument/documentSymbol"), "outline language server", Id: "cmd.show-document-symbols"),
            new("Show Signature Help", "Editor", "", () => RunMenuHandler(EditorSignatureHelpMenuItem_OnClick), () => HasLspDocument("textDocument/signatureHelp"), "parameters", Id: "cmd.show-signature-help"),
            new("Quick Fix…", "Editor", "", () => RunMenuHandler(EditorQuickFixMenuItem_OnClick), () => CanEditDocument() && hasCodeActions, "code action", Id: "cmd.quick-fix"),
            new("Format Document", "Editor", "", () => RunMenuHandler(EditorFormatDocumentMenuItem_OnClick), () => CanEditDocument() && hasFormatter, "prettify indent", Id: "cmd.format-document"),
            new("Change All Occurrences", "Editor", "ChangeAllOccurrences", () => RunMenuHandler(EditorChangeAllOccurrencesMenuItem_OnClick), () => CanEditDocument() && EditorTextBox?.TextArea?.Selection is { IsEmpty: false }, "multi cursor replace", Id: "cmd.change-all-occurrences"),
            new("Undo", "Editor", "Undo", () => WithEditor((doc, _) => { if (doc.UndoStack.CanUndo) doc.UndoStack.Undo(); }), CanEditDocument, "edit revert", Id: "cmd.undo"),
            new("Redo", "Editor", "Redo", () => WithEditor((doc, _) => { if (doc.UndoStack.CanRedo) doc.UndoStack.Redo(); }), CanEditDocument, "edit repeat", Id: "cmd.redo"),
            new("Select All Text", "Editor", "", () => { EditorTextBox?.SelectAll(); return Task.CompletedTask; }, HasDocument, "highlight document contents", Id: "cmd.select-all-text"),
            new("Cut", "Editor", "Cut", () => RunMenuHandler(EditorCutMenuItem_OnClick), () => CanEditDocument() && EditorTextBox?.TextArea?.Selection is { IsEmpty: false }, "clipboard remove", Id: "cmd.cut"),
            new("Copy", "Editor", "Copy", () => RunMenuHandler(EditorCopyMenuItem_OnClick), () => HasDocument() && EditorTextBox?.TextArea?.Selection is { IsEmpty: false }, "clipboard", Id: "cmd.copy"),
            new("Paste", "Editor", "Paste", () => RunMenuHandler(EditorPasteMenuItem_OnClick), () => CanEditDocument() && EditorTextBox?.TextArea is not null, "clipboard insert", Id: "cmd.paste"),
            new("Scroll Editor Left", "Editor", "ScrollEditorLeft", () => { ScrollEditorHorizontally(-EditorHorizontalScrollStep); return Task.CompletedTask; }, HasDocument, "horizontal view", Id: "cmd.scroll-editor-left"),
            new("Scroll Editor Right", "Editor", "ScrollEditorRight", () => { ScrollEditorHorizontally(EditorHorizontalScrollStep); return Task.CompletedTask; }, HasDocument, "horizontal view", Id: "cmd.scroll-editor-right"),
            new("Scroll Editor Left by Page", "Editor", "ScrollEditorPageLeft", () => { ScrollEditorHorizontallyByPage(-1); return Task.CompletedTask; }, HasDocument, "horizontal view", Id: "cmd.scroll-editor-left-by-page"),
            new("Scroll Editor Right by Page", "Editor", "ScrollEditorPageRight", () => { ScrollEditorHorizontallyByPage(1); return Task.CompletedTask; }, HasDocument, "horizontal view", Id: "cmd.scroll-editor-right-by-page"),
            new("Run Current File", "Run", "", () => RunCompilerCommandAsync(isBuild: false), () => IsRunButtonEnabled, "execute start launch", Id: "cmd.run-current-file"),
            new("Build Current File", "Build", "", () => RunCompilerCommandAsync(isBuild: true), () => IsBuildButtonEnabled, "compile project", Id: "cmd.build-current-file"),
            new("Toggle Line Comment", "Editor", "ToggleLineComment", () => WithEditor((_, _) => ToggleLineCommentForActiveEditor()), () => CanEditDocument() && IsSmartSyntaxEnabled(), "comment uncomment", Id: "cmd.toggle-line-comment"),
            new("Move Line Up", "Editor", "MoveLineUp", () => WithEditor((doc, area) => EditorMoveLines(doc, area, -1)), CanEditDocument, Id: "cmd.move-line-up"),
            new("Move Line Down", "Editor", "MoveLineDown", () => WithEditor((doc, area) => EditorMoveLines(doc, area, 1)), CanEditDocument, Id: "cmd.move-line-down"),
            new("Duplicate Line Up", "Editor", "DuplicateLineUp", () => WithEditor((doc, area) => EditorDuplicateLines(doc, area, -1)), CanEditDocument, "copy", Id: "cmd.duplicate-line-up"),
            new("Duplicate Line Down", "Editor", "DuplicateLineDown", () => WithEditor((doc, area) => EditorDuplicateLines(doc, area, 1)), CanEditDocument, "copy", Id: "cmd.duplicate-line-down"),
            new("Delete Line", "Editor", "DeleteLine", () => WithEditor((doc, area) => EditorDeleteLines(doc, area)), CanEditDocument, "remove", Id: "cmd.delete-line"),
            new("Insert Line Above", "Editor", "InsertLineAbove", () => WithEditor((doc, area) => EditorInsertLine(doc, area, false)), CanEditDocument, Id: "cmd.insert-line-above"),
            new("Insert Line Below", "Editor", "InsertLineBelow", () => WithEditor((doc, area) => EditorInsertLine(doc, area, true)), CanEditDocument, Id: "cmd.insert-line-below"),
            new("Toggle Current Line Highlight", "Editor", "ToggleHighlightCurrentLine", () => { EditorToggleHighlightCurrentLine(); return Task.CompletedTask; }, HasDocument, Id: "cmd.toggle-current-line-highlight"),
            new(IsWordWrapEnabled ? "Disable Word Wrap" : "Enable Word Wrap", "Editor", "", () => { IsWordWrapEnabled = !IsWordWrapEnabled; return Task.CompletedTask; }, Keywords: "toggle wrap lines", Id: "cmd.toggle-word-wrap", Confirm: () => IsWordWrapEnabled ? "Word wrap enabled." : "Word wrap disabled."),
            new(IsInsightEnabled ? "Disable Insight" : "Enable Insight", "Editor", "", () => { IsInsightEnabled = !IsInsightEnabled; return Task.CompletedTask; }, Keywords: "toggle language intelligence completion errors", Id: "cmd.toggle-insight", Confirm: () => IsInsightEnabled ? "Insight enabled." : "Insight disabled."),
            new(LspDiagnosticsEnabled ? "Disable Language Server Diagnostics" : "Enable Language Server Diagnostics", "Editor", "", () => { LspDiagnosticsEnabled = !LspDiagnosticsEnabled; return Task.CompletedTask; }, Keywords: "toggle lsp errors warnings", Id: "cmd.toggle-lsp-diagnostics", Confirm: () => LspDiagnosticsEnabled ? "Language server diagnostics enabled." : "Language server diagnostics disabled."),

            new("Toggle File Explorer", "View", "ToggleFileExplorer", () => { IsFileExplorerVisible = !IsFileExplorerVisible; return Task.CompletedTask; }, () => IsFolderOpen, Keywords: "sidebar", Id: "cmd.toggle-file-explorer"),
            new("New File in Workspace", "File", "", async () => { if (IsFolderOpen) await CreateExplorerEntryAsync(GetExplorerRootDirectory(), "new-file", ".txt", true); }, () => IsFolderOpen, "create explorer", Id: "cmd.new-file-in-workspace"),
            new("New Folder in Workspace", "File", "", async () => { if (IsFolderOpen) await CreateExplorerEntryAsync(GetExplorerRootDirectory(), "New Folder", null, false); }, () => IsFolderOpen, "create directory explorer", Id: "cmd.new-folder-in-workspace"),
            new("Refresh File Explorer", "View", "", async () => await RefreshExplorerTreeAsync(), () => IsFolderOpen, "reload refresh project tree", Id: "cmd.refresh-file-explorer"),
            new(_isFileTreeExpanded ? "Collapse All Folders" : "Expand All Folders", "View", "", ToggleExplorerExpansionAsync, () => IsFolderOpen, "explorer tree directories", Id: "cmd.toggle-explorer-expand"),
            new("Toggle Terminal", "View", "ToggleTerminal", () => { ToggleTerminalPanel(); return Task.CompletedTask; }, Keywords: "panel console", Id: "cmd.toggle-terminal"),
            new(IsMinimapVisible ? "Hide Minimap" : "Show Minimap", "View", "", () => { IsMinimapVisible = !IsMinimapVisible; return Task.CompletedTask; }, Keywords: "toggle overview code map", Id: "cmd.toggle-minimap", Confirm: () => IsMinimapVisible ? "Minimap shown." : "Minimap hidden."),
        new(IsStickyScrollEnabled ? "Hide Sticky Scroll" : "Show Sticky Scroll", "View", "", () => { IsStickyScrollEnabled = !IsStickyScrollEnabled; return Task.CompletedTask; }, Keywords: "toggle sticky scroll scope context header", Id: "cmd.toggle-sticky-scroll", Confirm: () => IsStickyScrollEnabled ? "Sticky scroll shown." : "Sticky scroll hidden."),
            new("Focus Terminal", "Terminal", "", () => { ToggleTerminalPanel(ensureVisible: true); FocusActiveTerminal(); return Task.CompletedTask; }, () => IsTerminalSupported, "activate switch panel", Id: "cmd.focus-terminal"),
            new("Zoom In", "View", "ZoomIn", () => { ZoomImageIn(); return Task.CompletedTask; }, () => HasImagePreview, "image", Id: "cmd.zoom-in"),
            new("Zoom Out", "View", "ZoomOut", () => { ZoomImageOut(); return Task.CompletedTask; }, () => HasImagePreview, "image", Id: "cmd.zoom-out"),
            new("Reset Zoom", "View", "ZoomReset", () => { ZoomImageReset(); return Task.CompletedTask; }, () => HasImagePreview, "image", Id: "cmd.reset-zoom"),
            new("New Terminal", "Terminal", "NewTerminalSession", () => { if (CreateTerminalSession()) RecordObservedAction("cmd.new-terminal"); return Task.CompletedTask; }, () => IsTerminalSupported, "shell console", Id: "cmd.new-terminal"),
            new("Clear Terminal", "Terminal", "", () => { ClearActiveTerminal(); return Task.CompletedTask; }, () => IsTerminalSupported && ActiveTerminalSession is not null, "erase terminal output", Id: "cmd.clear-terminal"),
            new("Restart Terminal", "Terminal", "", () => { RestartActiveTerminal(); return Task.CompletedTask; }, () => IsTerminalSupported && ActiveTerminalSession is not null, "shell relaunch", Id: "cmd.restart-terminal"),
            new("Terminal: Find in Output", "Terminal", "", () => { OpenTerminalFind(); return Task.CompletedTask; }, () => IsTerminalSupported && HasActiveTerminal, "search scrollback output", Id: "cmd.terminal-find"),
            new("Terminal: Find Previous", "Terminal", "", () => { TerminalHostControl.SearchNext(backwards: true); return Task.CompletedTask; }, () => IsTerminalSupported && IsTerminalFindVisible, "search scrollback output", Id: "cmd.terminal-find-previous"),
            new("Terminal: Find Next", "Terminal", "", () => { TerminalHostControl.SearchNext(); return Task.CompletedTask; }, () => IsTerminalSupported && IsTerminalFindVisible, "search scrollback output", Id: "cmd.terminal-find-next"),
            new("Terminal: Copy Selection", "Terminal", "", () => TerminalHostControl.CopySelectionAsync(), () => IsTerminalSupported && HasActiveTerminal, "clipboard copy text output", Id: "cmd.terminal-copy-selection"),
            new("Terminal: Paste", "Terminal", "", () => TerminalHostControl.PasteSelectionAsync(), () => IsTerminalSupported && HasActiveTerminal, "clipboard paste text input", Id: "cmd.terminal-paste-selection"),
            new("Terminal: Select All Output", "Terminal", "", () => { TerminalHostControl.SelectAllOutput(); return Task.CompletedTask; }, () => IsTerminalSupported && HasActiveTerminal, "mark scrollback copy", Id: "cmd.terminal-select-all"),
            new("Terminal: Clear Scrollback", "Terminal", "", () => { TerminalHostControl.ClearScrollback(); return Task.CompletedTask; }, () => IsTerminalSupported && HasActiveTerminal, "erase history output", Id: "cmd.terminal-clear-scrollback"),
            new("Terminal: Scroll to Live Output", "Terminal", "", () => { TerminalHostControl.ScrollToLiveOutput(); return Task.CompletedTask; }, () => IsTerminalSupported && HasActiveTerminal, "bottom latest output", Id: "cmd.terminal-scroll-to-live"),
            new("Terminal: Zoom In", "Terminal", "", () => { ZoomTerminalIn(); return Task.CompletedTask; }, () => IsTerminalSupported, "bigger text font", Id: "cmd.terminal-zoom-in"),
            new("Terminal: Zoom Out", "Terminal", "", () => { ZoomTerminalOut(); return Task.CompletedTask; }, () => IsTerminalSupported, "smaller text font", Id: "cmd.terminal-zoom-out"),
            new("Terminal: Reset Zoom", "Terminal", "", () => { ResetTerminalZoom(); return Task.CompletedTask; }, () => IsTerminalSupported, "default text font", Id: "cmd.terminal-zoom-reset"),
            new("Terminal: Copy Working Directory", "Terminal", "", () => { if (ActiveTerminalSession is { } active) TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(active.WorkingDirectory); return Task.CompletedTask; }, () => IsTerminalSupported && ActiveTerminalSession is not null, "current folder path clipboard", Id: "cmd.terminal-copy-cwd"),
            new("Restart Language Server", "Editor", "", () => RestartLanguageServersAsync(), () => LspEnabled, "lsp relaunch language intelligence", Id: "cmd.restart-language-server"),
            new("Recheck Language Servers", "Editor", "", () => RecheckLanguageServersAsync(), () => LspEnabled, "lsp diagnose status language intelligence", Id: "cmd.recheck-language-servers"),
            new("Refresh Open Editors", "File", "", () => RefreshOpenEditorsAsync(), () => OpenTabs.Count > 0, "reload disk changed files", Id: "cmd.refresh-open-editors"),
            new("Pin or Unpin Active Tab", "View", "", () => { TogglePinActiveTab(); return Task.CompletedTask; }, () => ActiveEditorTab is not null, "keep tab fixed", Id: "cmd.toggle-pin-active-tab"),
            new("Terminal: Pin or Unpin Active Session", "Terminal", "", () => { if (ActiveTerminalSession is { } session) SetTerminalSessionPinned(session, !session.IsPinned); return Task.CompletedTask; }, () => IsTerminalSupported && ActiveTerminalSession is not null, "keep terminal tab fixed", Id: "cmd.toggle-pin-terminal-session"),
            new("Terminal: Rename Session", "Terminal", "", () => { if (ActiveTerminalSession is { } session) BeginTerminalRename(session); return Task.CompletedTask; }, () => IsTerminalSupported && ActiveTerminalSession is not null, "rename label title tab", Id: "cmd.rename-terminal-session"),
            new("Close Terminal Session", "Terminal", "", () => { if (ActiveTerminalSession is { } session) CloseTerminalSession(session); return Task.CompletedTask; }, () => IsTerminalSupported && ActiveTerminalSession is not null, "remove shell", Id: "cmd.close-terminal-session"),
            new("Close All Terminal Sessions", "Terminal", "", () => { CloseAllTerminalSessions(); return Task.CompletedTask; }, () => IsTerminalSupported && TerminalSessions.Any(session => !session.IsPinned), "remove shells", Id: "cmd.close-all-terminal-sessions"),
            new(IsAutoSaveEnabled ? "Disable Auto Save" : "Enable Auto Save", "File", "", () => { IsAutoSaveEnabled = !IsAutoSaveEnabled; return Task.CompletedTask; }, Keywords: "toggle automatic save", Id: "cmd.toggle-auto-save", Confirm: () => IsAutoSaveEnabled ? "Auto save enabled." : "Auto save disabled."),
            new(IsPerformanceModeEnabled ? "Disable Performance Mode" : "Enable Performance Mode", "Preferences", "", () => { IsPerformanceModeEnabled = !IsPerformanceModeEnabled; return Task.CompletedTask; }, Keywords: "toggle speed lag lightweight", Id: "cmd.toggle-performance-mode", Confirm: () => IsPerformanceModeEnabled ? "Performance mode enabled." : "Performance mode disabled."),
            new(IsStatusBarFilePathVisible ? "Show Short File Names in Status Bar" : "Show Full File Paths in Status Bar", "View", "", () => { IsStatusBarFilePathVisible = !IsStatusBarFilePathVisible; return Task.CompletedTask; }, Keywords: "toggle status path location", Id: "cmd.toggle-status-bar-path", Confirm: () => IsStatusBarFilePathVisible ? "Status bar shows full file paths." : "Status bar shows short file names."),
            new("Use Dark Theme", "Appearance", "", () => { ApplyTheme("Dark"); return Task.CompletedTask; }, () => !IsDarkThemeActive, "appearance", Id: "cmd.use-dark-theme", Confirm: () => "Theme: Dark."),
            new("Use Light Theme", "Appearance", "", () => { ApplyTheme("Light"); return Task.CompletedTask; }, () => !IsLightThemeActive, "appearance", Id: "cmd.use-light-theme", Confirm: () => "Theme: Light."),
            new("Use System Theme", "Appearance", "", () => { ApplyTheme("System"); return Task.CompletedTask; }, () => !IsSystemThemeActive, "appearance operating system", Id: "cmd.use-system-theme", Confirm: () => "Theme: System."),
            new(RegionalSpelling.Apply("Accent Color: Kodo"), "Appearance", "", () => RunMenuHandler(AccentKodoButton_OnClick), Keywords: "color colour appearance theme", Id: "cmd.accent-kodo"),
            new(RegionalSpelling.Apply("Accent Color: Theme"), "Appearance", "", () => RunMenuHandler(AccentThemeButton_OnClick), Keywords: "color colour appearance theme", Id: "cmd.accent-theme"),
            new(RegionalSpelling.Apply("Accent Color: Windows"), "Appearance", "", () => RunMenuHandler(AccentWindowsButton_OnClick), Keywords: "color colour appearance system", Id: "cmd.accent-windows"),
            new(RegionalSpelling.Apply("Choose Custom Accent Color"), "Appearance", "", () => RunMenuHandler(AccentColorPickerButton_OnClick), Keywords: "color colour appearance custom", Id: "cmd.accent-custom"),

            new("Install Available Update", "Help", "", async () => await InstallAppUpdateAsync(), () => IsNewerVersionAvailable && !IsDevBuild, Keywords: "update version install download", Id: "cmd.install-update"),
            new("Check for Updates", "Help", "", async () => await CheckForUpdatesManuallyAsync(), Keywords: "update version", Id: "cmd.check-for-updates"),
        };

        void AddSettingToggle(string name, Func<bool> getValue, Action<bool> setValue, string keywords = "", Func<bool>? isAvailable = null)
        {
            var enabled = getValue();
            commands.Add(new PaletteCommand(
                $"{(enabled ? "Disable" : "Enable")} {name}",
                "Settings",
                string.Empty,
                () => { setValue(!getValue()); return Task.CompletedTask; },
                IsAvailable: isAvailable,
                Keywords: $"settings preferences toggle {keywords}",
                Id: QuickActionIdentity.SettingCommandId(name),
                Confirm: () => $"{name} {(getValue() ? "enabled" : "disabled")}."));
        }

        AddSettingToggle("Code Suggestions", () => IsInsightCodeSuggestionsEnabled, value => IsInsightCodeSuggestionsEnabled = value, "insight completion autocomplete");
        AddSettingToggle("Dead Code Detection", () => IsInsightDeadCodeEnabled, value => IsInsightDeadCodeEnabled = value, "insight analysis");
        AddSettingToggle("Error Detection", () => IsInsightErrorDetectionEnabled, value => IsInsightErrorDetectionEnabled = value, "insight diagnostics errors");
        AddSettingToggle("Language Server Features", () => LspEnabled, value => LspEnabled = value, "lsp language intelligence");
        AddSettingToggle("Language Server Completions", () => LspCompletionEnabled, value => LspCompletionEnabled = value, "lsp autocomplete");
        AddSettingToggle("Language Server Hover", () => LspHoverEnabled, value => LspHoverEnabled = value, "lsp tooltips documentation");
        AddSettingToggle("Signature Help", () => LspSignatureHelpEnabled, value => LspSignatureHelpEnabled = value, "lsp parameters");
        AddSettingToggle("Inlay Hints", () => LspInlayHintsEnabled, value => LspInlayHintsEnabled = value, "lsp inline hints");
        AddSettingToggle("Code Folding", () => LspFoldingEnabled, value => LspFoldingEnabled = value, "lsp collapse regions");
        AddSettingToggle("Document Highlights", () => LspDocumentHighlightsEnabled, value => LspDocumentHighlightsEnabled = value, "lsp references occurrences");
        AddSettingToggle("Semantic Highlighting", () => LspSemanticHighlightingEnabled, value => LspSemanticHighlightingEnabled = value, "lsp colors colours tokens");
        AddSettingToggle("Automatic Language Server Installation", () => LspAutoInstall, value => LspAutoInstall = value, "lsp install download");
        AddSettingToggle("Prefer Managed Language Servers", () => LspPreferManaged, value => LspPreferManaged = value, "lsp install bundled");
        AddSettingToggle("Prefer System Language Servers", () => LspPreferSystem, value => LspPreferSystem = value, "lsp install external");
        AddSettingToggle("Confirm Before Closing Unsaved Tabs", () => IsConfirmBeforeClosingUnsavedTabsEnabled, value => IsConfirmBeforeClosingUnsavedTabsEnabled = value, "close save prompt");
        AddSettingToggle("Restore Session on Launch", () => IsRestoreOpenTabsOnLaunchEnabled, value => IsRestoreOpenTabsOnLaunchEnabled = value, "startup session restore tabs folder atlas map");
        AddSettingToggle("Git Source Control", () => IsGitSourceControlEnabled, value => IsGitSourceControlEnabled = value, "git repository panel");
        AddSettingToggle("Discord Rich Presence", () => IsDiscordRichPresenceEnabled, value => IsDiscordRichPresenceEnabled = value, "discord status");
        AddSettingToggle("Screen Reader Announcements", () => IsScreenReaderAnnouncementsEnabled, value => IsScreenReaderAnnouncementsEnabled = value, "accessibility live region");
        AddSettingToggle("Reduce Motion", () => IsReduceMotionEnabled, value => IsReduceMotionEnabled = value, "animation accessibility");
        AddSettingToggle("Large Text", () => IsLargeTextEnabled, value => IsLargeTextEnabled = value, "accessibility font size");
        AddSettingToggle("Developer Options", () => IsDeveloperOptionsVisible, value => IsDeveloperOptionsVisible = value, "debug diagnostics");
        AddSettingToggle("Verbose Logging", () => IsVerboseLoggingEnabled, value => IsVerboseLoggingEnabled = value, "log debug");
        AddSettingToggle("Runtime Metrics Logging", () => IsRuntimeMetricsLoggingEnabled, value => IsRuntimeMetricsLoggingEnabled = value, "performance diagnostics");
        AddSettingToggle("Debounced Search", () => IsDebouncedSearchEnabled, value => IsDebouncedSearchEnabled = value, "performance search delay");
        AddSettingToggle("Auto Update Extensions", () => IsAutoUpdateExtensionsEnabled, value => IsAutoUpdateExtensionsEnabled = value, "marketplace updates");
        AddSettingToggle("Background Extension Updates", () => IsAutoUpdateExtensionsInBackgroundEnabled, value => IsAutoUpdateExtensionsInBackgroundEnabled = value, "marketplace background");
        AddSettingToggle("Auto Update Kodo", () => IsAutoUpdateAppEnabled, value => IsAutoUpdateAppEnabled = value, "application update");
        AddSettingToggle("Background App Updates", () => IsAutoUpdateAppInBackgroundEnabled, value => IsAutoUpdateAppInBackgroundEnabled = value, "application background update");
        AddSettingToggle("Auto Detect Indentation", () => AutoDetectIndentationEnabled, value => AutoDetectIndentationEnabled = value, "tabs spaces format");
        AddSettingToggle("Smart Syntax", () => SmartSyntaxEnabled, value => SmartSyntaxEnabled = value, "brackets quotes auto close indent paste comment");
        AddSettingToggle("Atlas Show Tips", () => IsAtlasTipsVisible, value => IsAtlasTipsVisible = value, "project map help hints");
        AddSettingToggle("Atlas Show Grid", () => IsAtlasGridVisible, value => IsAtlasGridVisible = value, "project map dots background");
        AddSettingToggle("Atlas Confirm Rebuild", () => ConfirmAtlasRebuild, value => ConfirmAtlasRebuild = value, "project map rebuild prompt");
        AddSettingToggle("Atlas Show Legend", () => IsAtlasLegendVisible, value => IsAtlasLegendVisible = value, "project map key");
        AddSettingToggle("Atlas Reveal Active File on Open", () => RevealAtlasActiveFileOnOpen, value => RevealAtlasActiveFileOnOpen = value, "project map locate show");

        commands.Add(new PaletteCommand("Increase Editor Font Size", "Settings", string.Empty,
            () => { EditorFontSize = Math.Min(32, EditorFontSize + 1); return Task.CompletedTask; },
            () => EditorFontSize < 32, "font zoom text", Id: "cmd.font-size-increase", Confirm: () => $"Editor font size: {EditorFontSize}."));
        commands.Add(new PaletteCommand("Decrease Editor Font Size", "Settings", string.Empty,
            () => { EditorFontSize = Math.Max(8, EditorFontSize - 1); return Task.CompletedTask; },
            () => EditorFontSize > 8, "font zoom text", Id: "cmd.font-size-decrease", Confirm: () => $"Editor font size: {EditorFontSize}."));
        foreach (var fontFamily in EditorFontChoices)
        {
            var selectedFontFamily = fontFamily;
            commands.Add(new PaletteCommand($"Use {selectedFontFamily} Editor Font", "Settings", string.Empty,
                () => { EditorFontFamily = selectedFontFamily; return Task.CompletedTask; },
                () => !string.Equals(EditorFontFamily, selectedFontFamily, StringComparison.OrdinalIgnoreCase),
                "editor typography font family",
                Id: QuickActionIdentity.FontCommandId(selectedFontFamily),
                Confirm: () => $"Editor font: {EditorFontFamily}."));
        }

        foreach (var (ownerName, command) in _pluginPaletteCommands.Values
                     .OrderBy(item => item.OwnerName, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(item => item.Command.Title, StringComparer.OrdinalIgnoreCase))
        {
            var category = string.IsNullOrWhiteSpace(command.Category) ? "Plugin" : $"Plugin · {command.Category}";
            commands.Add(new PaletteCommand(
                command.Title,
                category,
                string.Empty,
                command.Execute,
                command.CanExecute,
                command.Keywords,
                command.Detail,
                ownerName,
                command.Shortcut,
                command.KeepPaletteOpen,
                Id: command.Id));
        }

        commands.AddRange(BuildGitCommandEntries());
        commands.AddRange(BuildGitBranchCommands());

        foreach (var recent in RecentFiles.Where(item => !item.IsFolder).Take(MaxRecentFiles))
        {
            var path = recent.Path;
            commands.Add(new PaletteCommand($"Open Recent: {Path.GetFileName(path)}", "Recent", "", () => OpenPaletteFileAsync(path), Keywords: path, Detail: path, Id: QuickActionIdentity.RecentCommandId(false, path)));
        }
        foreach (var recent in RecentFiles.Where(item => item.IsFolder).Take(MaxRecentFiles))
        {
            var path = recent.Path;
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            commands.Add(new PaletteCommand($"Open Recent Folder: {(string.IsNullOrEmpty(name) ? path : name)}", "Recent", "", () => OpenPaletteFolderAsync(path), Keywords: path, Detail: path, Id: QuickActionIdentity.RecentCommandId(true, path)));
        }
        return commands;
    }

    private List<PaletteCommand> BuildCommandModeEntries(string query, out int totalMatches, out int shownMatches)
    {
        var available = _commandPaletteCommands.Where(command => command.IsAvailable?.Invoke() != false).ToList();
        var terms = SplitPaletteTerms(query);
        var suggestionContext = BuildInsightSuggestionContext();
        var learnedBoosts = InsightSuggestionEngine.BuildPaletteContextBoosts(QuickAccessInsightSnapshot, suggestionContext);
        if (terms.Length == 0)
        {
            totalMatches = available.Count;
            var recentIds = new HashSet<string>(_recentPaletteCommands, StringComparer.Ordinal);
            var recent = new List<PaletteCommand>();
            var rest = new List<(PaletteCommand Command, double Score, int Index)>();
            var now = DateTime.UtcNow;
            for (var i = 0; i < available.Count; i++)
            {
                var command = available[i];
                var key = command.Id.Length > 0 ? command.Id : command.Title;
                if (recentIds.Contains(key))
                {
                    recent.Add(command with { Section = "Recently Used" });
                    continue;
                }
                var boost = InsightSuggestionEngine.CommandContextBoost(command.Id, command.Category, suggestionContext, learnedBoosts);
                var pathScoped = QuickActionIdentity.IsPathScopedCommand(command.Id);
                var preference = pathScoped ? 0 : GetPaletteCommandAdjustment(command.Id);
                var kale = 0d;
                if (!pathScoped)
                {
                    var features = InsightKaleFeatures.PaletteCommand(
                        key, command.Title, command.Category, command.Keywords, command.Detail,
                        string.Empty, suggestionContext, preference, PaletteRecencyBoost(command.Id), boost);
                    kale = UserInsight.GetPaletteKaleAdjustment(InsightKaleTasks.PaletteCommands, features, now, 10);
                }
                rest.Add((command, preference + boost + kale, i));
            }
            var recentRank = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < _recentPaletteCommands.Count; i++) recentRank.TryAdd(_recentPaletteCommands[i], i);
            recent.Sort((x, y) =>
            {
                var xKey = x.Id.Length > 0 ? x.Id : x.Title;
                var yKey = y.Id.Length > 0 ? y.Id : y.Title;
                var xRank = recentRank.TryGetValue(xKey, out var xr) ? xr : int.MaxValue;
                var yRank = recentRank.TryGetValue(yKey, out var yr) ? yr : int.MaxValue;
                return xRank.CompareTo(yRank);
            });
            rest.Sort((x, y) =>
            {
                var byScore = y.Score.CompareTo(x.Score);
                return byScore != 0 ? byScore : x.Index.CompareTo(y.Index);
            });
            var suggestedCount = Math.Min(3, rest.Count(entry => IsSuggestedCommand(entry.Command, entry.Score)));
            var suggested = new List<PaletteCommand>(suggestedCount);
            var others = new List<PaletteCommand>(rest.Count);
            var hasCommandSection = recent.Count > 0 || suggestedCount > 0;
            foreach (var entry in rest)
            {
                if (suggested.Count < suggestedCount && IsSuggestedCommand(entry.Command, entry.Score))
                    suggested.Add(entry.Command with { Section = "Suggested" });
                else
                    others.Add(entry.Command with { Section = hasCommandSection ? "Commands" : "" });
            }
            var result = recent.Concat(suggested).Concat(others).ToList();
            shownMatches = result.Count;
            return result;
        }

        var normalizedQuery = InsightUserIntelligence.NormalizeQuery(query);
        var scored = new List<(PaletteCommand Command, double Score, int Index, List<int> Matches)>();
        var scoredAt = DateTime.UtcNow;
        for (var i = 0; i < available.Count; i++)
        {
            var command = available[i];
            var matches = new List<int>();
            var score = ScorePaletteCommand(command, terms, matches);
            if (score == int.MinValue) continue;
            var key = command.Id.Length > 0 ? command.Id : command.Title;
            var pathScoped = QuickActionIdentity.IsPathScopedCommand(command.Id);
            var preference = pathScoped ? 0 : GetPaletteCommandAdjustment(command.Id);
            var recency = PaletteRecencyBoost(command.Id);
            var contextOnly = InsightSuggestionEngine.CommandContextBoost(command.Id, command.Category, suggestionContext, learnedBoosts);
            var contextBoost = contextOnly + recency;
            var kale = 0d;
            if (!pathScoped)
            {
                var features = InsightKaleFeatures.PaletteCommand(
                    key, command.Title, command.Category, command.Keywords, command.Detail,
                    query, suggestionContext, preference, recency, contextOnly);
                kale = UserInsight.GetPaletteKaleAdjustment(InsightKaleTasks.PaletteCommands, features, scoredAt, 10);
            }
            scored.Add((command, UserInsight.ScorePaletteCommand(
                score, command.Id, normalizedQuery, scoredAt, contextBoost) + kale, i, matches));
        }
        totalMatches = scored.Count;
        var limited = scored
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Index)
            .Take(PaletteMaxResults)
            .Select(item => item.Command with { TitleMatches = item.Matches })
            .ToList();
        shownMatches = limited.Count;
        return limited;
    }

    private static bool IsSuggestedCommand(PaletteCommand command, double score) =>
        score >= 8 &&
        command.Id.Length > 0 &&
        !QuickActionIdentity.IsSettingsChangeCommand(command.Id) &&
        !QuickActionIdentity.IsProminentButtonCommand(command.Id);

    private double PaletteRecencyBoost(string commandId)
    {
        if (commandId.Length == 0) return 0;
        var index = _recentPaletteCommands.IndexOf(commandId);
        return index < 0 ? 0 : Math.Max(0, 8 - index * 1.5);
    }

    private PaletteCommand CreateQuickAccessFileEntry(QuickAccessFile file, string section, IReadOnlyList<int>? nameMatches, IReadOnlyList<int>? directoryMatches, int line = 0, int column = 1) =>
        new(file.FileName, "File", "", () => OpenPaletteFileAsync(file.Path, line, column),
            Detail: file.Directory, Section: section, TitleMatches: nameMatches, DetailMatches: directoryMatches,
            Id: QuickActionIdentity.FileCommandId(file.Path), FilePath: file.Path, RelativePath: file.Relative);

    private List<PaletteCommand> BuildQuickAccessHintEntries()
    {
        const string section = "Quick Access";
        var entries = new List<PaletteCommand>
        {
            new("Show and Run Commands", "Quick Access", "CommandPalette", () => { SetPaletteText(">"); return Task.CompletedTask; },
                Section: section, KeepOpen: true, Id: "cmd.quick-access-commands"),
            new("Go to Symbol in File", "Quick Access", "", () => { SetPaletteText("@"); return Task.CompletedTask; },
                () => IsTextEditorVisible && EditorTextBox?.Document is not null, Section: section, Badge: "@", KeepOpen: true, Id: "cmd.quick-access-symbols"),
            new("Go to Line", "Quick Access", "", () => { SetPaletteText(":"); return Task.CompletedTask; },
                () => IsTextEditorVisible && EditorTextBox?.Document is not null, Section: section, Badge: ":", KeepOpen: true, Id: "cmd.quick-access-line"),
            new("Search for Text in Project", "Quick Access", "FindInProject", () => { OpenSearchPanel(SearchMode.ProjectSearch); return Task.CompletedTask; },
                () => IsFolderOpen, Section: section, Id: "cmd.find-in-project"),
        };
        return entries.Where(entry => entry.IsAvailable?.Invoke() != false).ToList();
    }

    private List<PaletteCommand> BuildQuickAccessFileCommands(string query, out int totalMatches, out int shownMatches)
    {
        var line = 0;
        var column = 1;
        var suffix = PaletteFileLineSuffix.Match(query);
        if (suffix.Success)
        {
            query = suffix.Groups["query"].Value.Trim();
            if (!int.TryParse(suffix.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out line))
                line = int.MaxValue;
            if (!suffix.Groups["column"].Success || !int.TryParse(suffix.Groups["column"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out column))
                column = 1;
        }

        var terms = SplitPaletteTerms(query)
            .Select(term => term.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar))
            .ToArray();

        if (terms.Length == 0)
        {
            var entries = new List<PaletteCommand>();
            var shown = new HashSet<string>(FileSystemPaths.Comparer);
            foreach (var file in _quickAccessOpenEntries)
            {
                if (shown.Add(file.Path))
                    entries.Add(CreateQuickAccessFileEntry(file, "Open", null, null, line, column));
            }
            foreach (var file in _quickAccessRecentEntries)
            {
                if (shown.Add(file.Path))
                    entries.Add(CreateQuickAccessFileEntry(file, "Recent", null, null, line, column));
            }
            var recentCommands = BuildCommandPaletteCommands()
                .Where(command => command.IsAvailable?.Invoke() != false)
                .Select(command => (Command: command, Key: command.Id.Length > 0 ? command.Id : command.Title))
                .Where(entry => _recentPaletteCommands.Contains(entry.Key, StringComparer.Ordinal))
                .OrderBy(entry => _recentPaletteCommands.IndexOf(entry.Key))
                .Select(entry => entry.Command with { Section = "Recently Used" })
                .ToList();
            entries.AddRange(recentCommands);
            entries.AddRange(BuildQuickAccessHintEntries());

            var filesShown = 0;
            foreach (var file in _quickAccessWorkspaceEntries.Concat(_quickAccessExtraEntries))
            {
                if (filesShown >= PaletteMaxResults)
                    break;
                if (!shown.Add(file.Path))
                    continue;
                entries.Add(CreateQuickAccessFileEntry(file, "Files", null, null, line, column));
                filesShown++;
            }
            totalMatches = _quickAccessWorkspaceEntries.Count + _quickAccessExtraEntries.Count;
            shownMatches = filesShown;
            return entries;
        }

        var queue = new PriorityQueue<(QuickAccessFile File, int Score), long>();
        var matched = 0;
        var considered = new HashSet<string>(FileSystemPaths.Comparer);
        var fileNow = DateTime.UtcNow;
        var openPaths = _quickAccessOpenEntries.Select(entry => entry.Path).ToHashSet(FileSystemPaths.Comparer);
        var recentPaths = _quickAccessRecentEntries.Select(entry => entry.Path).ToHashSet(FileSystemPaths.Comparer);
        void Consider(QuickAccessFile file)
        {
            if (!considered.Add(file.Path))
                return;
            var score = ScoreQuickAccessFile(file, terms, null, null);
            if (score == int.MinValue)
                return;
            matched++;
            var boost = _quickAccessBoosts.TryGetValue(file.Path, out var fileBoost) ? fileBoost : 0;
            score += boost;
            var features = InsightKaleFeatures.PaletteFile(
                file.FileName, file.Relative, file.Directory, query,
                openPaths.Contains(file.Path), recentPaths.Contains(file.Path), boost);
            var kale = UserInsight.GetPaletteKaleAdjustment(InsightKaleTasks.PaletteFiles, features, fileNow, 10);
            score += (int)Math.Round(kale);
            queue.Enqueue((file, score), (long)score * 4096 - Math.Min(file.Relative.Length, 4095));
            if (queue.Count > PaletteMaxResults)
                queue.Dequeue();
        }
        foreach (var file in _quickAccessOpenEntries)
            Consider(file);
        foreach (var file in _quickAccessRecentEntries)
            Consider(file);
        foreach (var file in _quickAccessWorkspaceEntries)
            Consider(file);
        foreach (var file in _quickAccessExtraEntries)
            Consider(file);

        var top = new List<QuickAccessFile>(queue.Count);
        while (queue.TryDequeue(out var item, out _))
            top.Add(item.File);
        top.Reverse();

        totalMatches = matched;
        var results = new List<PaletteCommand>(top.Count);
        foreach (var file in top)
        {
            var nameMatches = new List<int>();
            var directoryMatches = new List<int>();
            ScoreQuickAccessFile(file, terms, nameMatches, directoryMatches);
            results.Add(CreateQuickAccessFileEntry(file, string.Empty, nameMatches, directoryMatches, line, column));
        }
        shownMatches = results.Count;
        return results;
    }

    private List<PaletteCommand> BuildLineCommands(string query, out string? message)
    {
        message = null;
        if (!IsTextEditorVisible || EditorTextBox?.Document is not { } doc)
        {
            message = "Open a text file to go to a line.";
            return [];
        }

        var spec = PaletteLineSpec.Match(query);
        if (!spec.Success)
        {
            message = $"Type a line number between 1 and {doc.LineCount:N0} (optionally followed by :column).";
            return [];
        }

        if (!int.TryParse(spec.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var requestedLine))
            requestedLine = int.MaxValue;
        var line = Math.Clamp(requestedLine, 1, doc.LineCount);
        var column = 1;
        if (spec.Groups["column"].Success && int.TryParse(spec.Groups["column"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var requestedColumn))
            column = Math.Max(1, requestedColumn);
        var title = spec.Groups["column"].Success ? $"Go to line {line}, column {column}" : $"Go to line {line}";
        return [new PaletteCommand(title, "Line", "", () => { GoToLineInActiveEditor(line, column); return Task.CompletedTask; }, () => IsTextEditorVisible && EditorTextBox?.Document is not null, Detail: $"of {doc.LineCount:N0} lines", Id: "cmd.go-to-line")];
    }

    private void EnsurePaletteSymbols(TextDocument document)
    {
        if (_paletteSymbols is not null || _paletteSymbolsLoading)
            return;

        var filePath = _currentFilePath;
        var languageRules = CurrentLanguageExtension?.LangRules is { HasSymbolAnalyzer: true } rules ? rules : null;
        var hasLsp = !string.IsNullOrWhiteSpace(filePath) && ResolveLspExtensionForFile(filePath) is { HasLsp: true };
        if (languageRules is null && !hasLsp)
        {
            _paletteSymbols = [];
            return;
        }

        _paletteSymbolsLoading = true;
        var revision = EditorSession.Revision;
        var revisionToken = EditorSession.RevisionCancellationToken;
        var snapshot = EditorTextSnapshotStore.GetSnapshot(document);
        var encoding = hasLsp ? GetLspClientForFile(filePath!, "textDocument/documentSymbol")?.PositionEncoding ?? "utf-16" : "utf-16";
        _ = LoadPaletteSymbolsAsync(document, snapshot, revision, revisionToken, filePath, languageRules, hasLsp, encoding, _paletteSymbolsVersion);
    }

    private void EnsurePaletteGitBranches()
    {
        if (_paletteGitBranches is not null || _paletteGitBranchesLoading)
            return;
        if (!IsGitSourceControlEnabled || _gitSourceControlIntegration is null)
        {
            _paletteGitBranches = [];
            return;
        }

        _paletteGitBranchesLoading = true;
        var version = _paletteGitBranchesVersion;
        _ = LoadPaletteGitBranchesAsync(version);
    }

    private async Task LoadPaletteGitBranchesAsync(int version)
    {
        try
        {
            var branches = await _gitSourceControlIntegration!.LoadBranchesForPaletteAsync().ConfigureAwait(false);
            await ApplyPaletteGitBranchesAsync(version, branches).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Palette branch list load failed.", ex);
            await ApplyPaletteGitBranchesAsync(version, []).ConfigureAwait(false);
        }
    }

    private async Task ApplyPaletteGitBranchesAsync(int version, IReadOnlyList<GitBranch> branches)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (version != _paletteGitBranchesVersion || _commandPaletteOverlay is null)
                return;
            _paletteGitBranches = branches.OrderBy(branch => branch.IsRemote).ThenBy(branch => branch.Name, StringComparer.OrdinalIgnoreCase).ToList();
            _paletteGitBranchesLoading = false;
            RefreshCommandPaletteResults();
        });
    }

    private List<PaletteCommand> BuildGitCommandEntries()
    {
        bool GitAvailable() => IsGitSourceControlEnabled && _gitSourceControlIntegration is not null;
        return
        [
            new("Git: Show Source Control", "Git", "", () => { _gitSourceControlIntegration?.ToggleSourcePanelFromHost(); return Task.CompletedTask; }, GitAvailable, "panel sidebar changes", Id: "cmd.toggle-source-control"),
            new("Git: Refresh Status", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.RefreshFromHostAsync(); }, GitAvailable, "reload status", Id: "cmd.git-refresh"),
            new("Git: Fetch", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.FetchFromHostAsync(); }, GitAvailable, "remote refs", Id: "cmd.git-fetch"),
            new("Git: Pull", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.PullFromHostAsync(); }, GitAvailable, "fast forward remote", Id: "cmd.git-pull"),
            new("Git: Push", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.PushFromHostAsync(); }, GitAvailable, "publish remote", Id: "cmd.git-push"),
            new("Git: Stash Changes", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.StashFromHostAsync(); }, GitAvailable, "save work away", Id: "cmd.git-stash"),
            new("Git: Pop Stash", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.PopStashFromHostAsync(); }, GitAvailable, "apply saved work", Id: "cmd.git-pop-stash"),
            new("Git: Undo Last Commit", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.UndoLastCommitFromHostAsync(); }, GitAvailable, "revert commit", Id: "cmd.git-undo-last-commit"),
            new("Git: Stage All Changes", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.StageAllFromHostAsync(); }, GitAvailable, "add index", Id: "cmd.git-stage-all"),
            new("Git: Unstage All Changes", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.UnstageAllFromHostAsync(); }, GitAvailable, "remove index", Id: "cmd.git-unstage-all"),
            new("Git: Discard All Changes", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.DiscardAllFromHostAsync(); }, GitAvailable, "revert working tree", Id: "cmd.git-discard-all"),
            new("Git: Stage Current File", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.StageCurrentFileFromHostAsync(); }, () => GitAvailable() && _gitSourceControlIntegration!.CanStageFile(_currentFilePath), "add index active", Id: "cmd.git-stage-file"),
            new("Git: Unstage Current File", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.UnstageCurrentFileFromHostAsync(); }, () => GitAvailable() && _gitSourceControlIntegration!.CanUnstageFile(_currentFilePath), "remove index active", Id: "cmd.git-unstage-file"),
            new("Git: Create Branch", "Git", "", () => { SetPaletteText(PaletteNewBranchPrefix + " "); return Task.CompletedTask; }, GitAvailable, "new checkout", KeepOpen: true, Id: "cmd.git-create-branch"),
            new("Git: Stash with Message", "Git", "", () => { SetPaletteText(PaletteStashPrefix + " "); return Task.CompletedTask; }, GitAvailable, "save work away named", KeepOpen: true, Id: "cmd.git-stash-message"),
            new("Git: Continue Operation", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.ContinueOperationFromHostAsync(); }, () => GitAvailable() && _gitSourceControlIntegration!.CanOperationContinue, "merge rebase cherry-pick revert resume resolve", Id: "cmd.git-operation-continue"),
            new("Git: Skip Operation", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.SkipOperationFromHostAsync(); }, () => GitAvailable() && _gitSourceControlIntegration!.CanOperationSkip, "merge rebase cherry-pick revert commit", Id: "cmd.git-operation-skip"),
            new("Git: Abort Operation", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.AbortOperationFromHostAsync(); }, () => GitAvailable() && _gitSourceControlIntegration!.CanOperationAbort, "merge rebase cherry-pick revert cancel", Id: "cmd.git-operation-abort"),
            new("Git: Commit Staged Changes", "Git", "", () => { SetPaletteText(PaletteCommitPrefix + " "); return Task.CompletedTask; }, GitAvailable, "message index", KeepOpen: true, Id: "cmd.git-commit"),
            new("Git: Toggle Amend Commit", "Git", "", async () => { if (_gitSourceControlIntegration is not null) await _gitSourceControlIntegration.ToggleAmendFromHostAsync(); }, GitAvailable, "change last commit", Id: "cmd.git-amend"),
        ];
    }

    private List<PaletteCommand> BuildCommitModeEntries(string message, out string? status, out int totalMatches, out int shownMatches)
    {
        var integration = _gitSourceControlIntegration;
        var snapshot = integration?.CurrentStatusSnapshot;
        var staged = snapshot?.Changes.Count(change => change.IsStaged) ?? 0;
        var unstaged = snapshot?.Changes.Count(change => change.IsUnstaged && !change.IsConflicted) ?? 0;
        var conflicts = snapshot?.Changes.Count(change => change.IsConflicted) ?? 0;
        var branch = snapshot?.Branch ?? string.Empty;
        var amend = integration?.AmendActive == true;
        var trimmed = message.Trim();

        status = conflicts > 0
            ? "Resolve the merge conflicts before committing."
            : staged == 0
                ? unstaged > 0 ? "No staged changes. Stage changes before committing." : "No changes are staged."
                : amend ? "Press Enter to amend the last commit." : "Press Enter to commit the staged changes.";

        var countText = staged == 1 ? "1 staged change" : $"{staged} staged changes";
        var detail = staged > 0
            ? branch.Length > 0 ? $"{countText} on {branch}" : countText
            : unstaged > 0 ? $"{unstaged} unstaged" : "Nothing staged";
        if (amend) detail += " (amend)";
        var title = trimmed.Length > 0
            ? $"Commit: {trimmed}"
            : amend ? "Amend last commit" : "Commit staged changes";

        totalMatches = 1;
        shownMatches = 1;
        return [new PaletteCommand(title, "Git", "", () => Task.CompletedTask, Detail: detail, Id: "cmd.git-commit")];
    }

    private static List<PaletteCommand> BuildGitInputEntries(PaletteMode mode, string input, out string? status)
    {
        var branch = mode == PaletteMode.NewBranch;
        var title = branch
            ? input.Length > 0 ? $"Create branch: {input}" : "Create branch"
            : input.Length > 0 ? $"Stash: {input}" : "Stash changes";
        var detail = branch ? "Starts at HEAD and switches to it" : "Includes untracked files";
        status = branch ? "Press Enter to create the branch." : "Press Enter to stash your changes.";
        var id = branch ? "cmd.git-create-branch" : "cmd.git-stash-message";
        return [new PaletteCommand(title, "Git", "", () => Task.CompletedTask, Detail: detail, Id: id)];
    }

    private async Task ExecutePaletteGitInputAsync(PaletteMode mode, string input)
    {
        if (_paletteCommitRunning) return;
        var integration = _gitSourceControlIntegration;
        if (integration is null || !IsGitSourceControlEnabled)
        {
            ShowPaletteStatus("Git is not available for this workspace.");
            return;
        }

        var branch = mode == PaletteMode.NewBranch;
        var trimmed = input.Trim();
        if (branch && trimmed.Length == 0)
        {
            ShowPaletteStatus("Enter a branch name first.");
            return;
        }

        _paletteCommitRunning = true;
        ShowPaletteStatus(branch ? "Creating branch…" : "Stashing…");
        try
        {
            var error = branch
                ? await integration.CreateBranchFromPaletteAsync(trimmed)
                : await integration.StashFromPaletteAsync(trimmed);
            if (error is not null)
            {
                ShowPaletteStatus(error);
                _commandPaletteSearchBox?.Focus();
                return;
            }

            if (_commandPaletteOverlay is { IsVisible: true })
                DismissCommandPalette(restoreFocus: false);
            ReleasePaletteFocus();
            RecordPaletteCommandSelection(branch ? "cmd.git-create-branch" : "cmd.git-stash-message");
            ShowStatusBarMessage(branch ? $"Created branch {trimmed}." : "Changes stashed.");
        }
        finally
        {
            _paletteCommitRunning = false;
        }
    }

    private List<PaletteCommand> BuildGitBranchCommands()
    {
        EnsurePaletteGitBranches();
        var commands = new List<PaletteCommand>();
        commands.Add(new PaletteCommand("Switch Branch.", "Git", "",
            () => { SetPaletteText("> Switch Branch:"); return Task.CompletedTask; },
            () => IsGitSourceControlEnabled && _gitSourceControlIntegration is not null,
            "git branch checkout switch", Section: "Git", KeepOpen: true, Id: "cmd.git-switch-branch"));

        if (_paletteGitBranches is null)
            return commands;

        foreach (var branch in _paletteGitBranches.Take(PaletteMaxResults))
        {
            var captured = branch;
            commands.Add(new PaletteCommand($"Switch Branch: {branch.Name}", "Git", "",
                () => SwitchGitBranchFromPaletteAsync(captured),
                () => IsGitSourceControlEnabled && _gitSourceControlIntegration is not null,
                "git branch checkout",
                branch.IsCurrent ? "current branch" : string.Empty,
                Section: "Git",
                Badge: branch.IsCurrent ? "current" : string.Empty,
                Id: QuickActionIdentity.GitBranchCommandId(branch.Name)));
        }

        return commands;
    }

    private async Task SwitchGitBranchFromPaletteAsync(GitBranch branch)
    {
        var integration = _gitSourceControlIntegration;
        if (integration is null) return;
        _paletteGitBranchesVersion++;
        _paletteGitBranches = null;
        _paletteGitBranchesLoading = false;
        await integration.SwitchGitBranchAsync(branch).ConfigureAwait(false);
    }

    private async Task LoadPaletteSymbolsAsync(
        TextDocument document,
        EditorTextSnapshot snapshot,
        long revision,
        CancellationToken revisionToken,
        string? filePath,
        LangRulesAdapter? languageRules,
        bool hasLsp,
        string encoding,
        int version)
    {
        try
        {
            var text = await snapshot.GetTextAsync(revisionToken).ConfigureAwait(false);
            if (languageRules is not null)
            {
                var found = await Task.Run(() => languageRules.AnalyzeSymbols(text)
                    .Where(symbol => symbol.IsDeclaration && !string.IsNullOrWhiteSpace(symbol.Name))
                    .Select(symbol => (Name: symbol.Name, Kind: symbol.Kind ?? string.Empty, Offset: Math.Clamp(symbol.Start, 0, text.Length)))
                    .Distinct()
                    .OrderBy(symbol => symbol.Offset)
                    .ToList(), revisionToken).ConfigureAwait(false);
                if (found.Count > 0)
                {
                    await ApplyPaletteSymbolsAsync(document, revision, version, found).ConfigureAwait(false);
                    return;
                }
            }

            if (hasLsp && !string.IsNullOrWhiteSpace(filePath))
            {
                await LoadPaletteLspSymbolsAsync(document, revision, revisionToken, filePath, text, encoding, version).ConfigureAwait(false);
                return;
            }
            await ApplyPaletteSymbolsAsync(document, revision, version, []).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (version != _paletteSymbolsVersion || _commandPaletteOverlay is null)
                    return;
                _paletteSymbolsLoading = false;
                _paletteSymbols = null;
                RefreshCommandPaletteResults();
            });
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Palette symbol analysis failed.", ex);
            await ApplyPaletteSymbolsAsync(document, revision, version, []).ConfigureAwait(false);
        }
    }

    private async Task LoadPaletteLspSymbolsAsync(TextDocument document, long revision, CancellationToken revisionToken, string filePath, string text, string encoding, int version)
    {
        var symbols = new List<(string Name, string Kind, int Offset)>();
        try
        {
            var result = await GetLspDocumentSymbolsAsync(filePath);
            if (result is { ValueKind: JsonValueKind.Array } array)
            {
                void AddSymbols(JsonElement items)
                {
                    foreach (var symbol in items.EnumerateArray())
                    {
                        if (!symbol.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
                            continue;
                        var range = symbol.TryGetProperty("selectionRange", out var selection) ? selection
                            : symbol.TryGetProperty("range", out var fallback) ? fallback
                            : symbol.TryGetProperty("location", out var location) && location.TryGetProperty("range", out var locationRange) ? locationRange
                            : default;
                        if (range.ValueKind == JsonValueKind.Object && range.TryGetProperty("start", out var start) &&
                            TryReadLspPosition(start, out var symbolLine, out var symbolCharacter))
                        {
                            var kind = symbol.TryGetProperty("kind", out var kindElement) && kindElement.ValueKind == JsonValueKind.Number &&
                                       kindElement.TryGetInt32(out var kindValue) && kindValue > 0 && kindValue < LspSymbolKindNames.Length
                                ? LspSymbolKindNames[kindValue]
                                : string.Empty;
                            symbols.Add((name.GetString() ?? string.Empty, kind, LspPath.OffsetFromLspPosition(text, symbolLine, symbolCharacter, encoding)));
                        }
                        if (symbol.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                            AddSymbols(children);
                    }
                }
                AddSymbols(array);
            }
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Palette LSP symbol request failed.", ex);
        }

        await ApplyPaletteSymbolsAsync(document, revision, version, symbols.Where(symbol => symbol.Name.Length > 0).OrderBy(symbol => symbol.Offset).ToList(), revisionToken);
    }

    private async Task ApplyPaletteSymbolsAsync(TextDocument document, long revision, int version, List<(string Name, string Kind, int Offset)> symbols, CancellationToken revisionToken = default)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (version != _paletteSymbolsVersion || _commandPaletteOverlay is null)
                return;
            if (revisionToken.IsCancellationRequested || !ReferenceEquals(EditorTextBox?.Document, document) || EditorSession.Revision != revision)
            {
                _paletteSymbols = null;
                _paletteSymbolsLoading = false;
                RefreshCommandPaletteResults();
                return;
            }
            _paletteSymbols = symbols;
            _paletteSymbolsLoading = false;
            RefreshCommandPaletteResults();
        });
    }

    private List<PaletteCommand> BuildSymbolCommands(string query, out string? message, out int totalMatches, out int shownMatches)
    {
        message = null;
        totalMatches = 0;
        shownMatches = 0;
        if (!IsTextEditorVisible || ActiveEditorTab is null || EditorTextBox?.Document is not { } doc)
        {
            message = "Open a text file to go to a symbol.";
            return [];
        }

        EnsurePaletteSymbols(doc);
        if (_paletteSymbols is null)
        {
            message = "Loading symbols…";
            return [];
        }
        if (_paletteSymbols.Count == 0)
        {
            message = "No symbols were found in this file.";
            return [];
        }

        var terms = SplitPaletteTerms(query);
        var scored = new List<(PaletteCommand Command, double Score)>();
        var symbolNow = DateTime.UtcNow;
        var currentSymbolLine = EditorTextBox?.TextArea?.Caret.Line ?? 0;
        foreach (var (name, kind, offset) in _paletteSymbols)
        {
            var lineNumber = doc.GetLineByOffset(Math.Clamp(offset, 0, doc.TextLength)).LineNumber;
            var matches = new List<int>();
            var score = 0;
            foreach (var term in terms)
            {
                if (!TryPaletteMatch(term, name, out var termScore, out var termIndices))
                {
                    score = int.MinValue;
                    break;
                }
                score += termScore;
                matches.AddRange(termIndices);
            }
            if (score == int.MinValue)
                continue;

            var symbolOffset = offset;
            var detail = kind.Length > 0 ? $"{kind}  ·  line {lineNumber:N0}" : $"line {lineNumber:N0}";
            var symbolId = QuickActionIdentity.SymbolCommandId(ActiveEditorTab?.Path ?? string.Empty, name, lineNumber);
            var features = InsightKaleFeatures.PaletteSymbol(name, kind, lineNumber, currentSymbolLine, query);
            var kale = UserInsight.GetPaletteKaleAdjustment(InsightKaleTasks.PaletteSymbols, features, symbolNow, 10);
            var adjustedScore = score + kale;
            scored.Add((new PaletteCommand(name, "Symbol", "", () => { GoToOffsetInActiveEditor(symbolOffset); return Task.CompletedTask; },
                Detail: detail, TitleMatches: matches, Id: symbolId, SymbolKind: kind, SymbolLine: lineNumber), adjustedScore));
        }

        totalMatches = scored.Count;
        var ordered = scored.OrderByDescending(item => item.Score).ToList();
        var shown = ordered.Take(PaletteMaxResults * 2).Select(item => item.Command).ToList();
        shownMatches = shown.Count;
        return shown;
    }

    private sealed class PaletteRowCache
    {
        public PaletteRowCache(List<PaletteCommand> entries, StackPanel panel, List<(Button Row, Border Accent)> rows)
        {
            Entries = entries;
            Panel = panel;
            Rows = rows;
        }

        public List<PaletteCommand> Entries { get; }
        public StackPanel Panel { get; }
        public List<(Button Row, Border Accent)> Rows { get; }
    }

    private void ShowPaletteRows(PaletteMode mode, List<PaletteCommand> entries)
    {
        if (!_paletteRowCache.TryGetValue(mode, out var cache))
        {
            cache = new PaletteRowCache([], new StackPanel { Orientation = Orientation.Vertical }, []);
            _paletteRowCache[mode] = cache;
            _commandPaletteListHost?.Children.Add(cache.Panel);
        }
        else if (cache.Rows.Count == entries.Count &&
                 entries.Count > 0 &&
                 PaletteEntriesMatch(cache.Entries, entries))
        {
            ActivatePaletteRowSet(cache);
            PaletteTrace($"rows swapped count={cache.Rows.Count}");
            return;
        }

        var splitTrace = _paletteTraceWatch is not null;
        long clearTicks = 0, createTicks = 0, attachTicks = 0, headerTicks = 0;
        var clearStart = splitTrace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        cache.Panel.Children.Clear();
        cache.Rows.Clear();
        if (splitTrace)
            clearTicks = System.Diagnostics.Stopwatch.GetTimestamp() - clearStart;

        var lastSection = string.Empty;
        for (var i = 0; i < entries.Count; i++)
        {
            var command = entries[i];
            if (command.Section.Length > 0 && !string.Equals(command.Section, lastSection, StringComparison.Ordinal))
            {
                lastSection = command.Section;
                var headerStart = splitTrace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                cache.Panel.Children.Add(CreatePaletteSectionHeader(command.Section, cache.Panel.Children.Count == 0));
                if (splitTrace)
                    headerTicks += System.Diagnostics.Stopwatch.GetTimestamp() - headerStart;
            }

            var createStart = splitTrace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var (row, accent) = CreatePaletteCommandRow(command, mode);
            if (splitTrace)
                createTicks += System.Diagnostics.Stopwatch.GetTimestamp() - createStart;
            var index = cache.Rows.Count;
            row.PointerMoved += (_, _) =>
            {
                if (_paletteSelectedIndex != index)
                    SetPaletteSelection(index, scrollIntoView: false);
            };
            row.Click += async (_, _) =>
            {
                if (_palettePointerActivated)
                {
                    _palettePointerActivated = false;
                    return;
                }
                await ActivatePaletteRowAsync(index);
            };
            var attachStart = splitTrace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            cache.Panel.Children.Add(row);
            if (splitTrace)
                attachTicks += System.Diagnostics.Stopwatch.GetTimestamp() - attachStart;
            cache.Rows.Add((row, accent));
        }

        cache.Entries.Clear();
        cache.Entries.AddRange(entries);
        ActivatePaletteRowSet(cache);
        PaletteTrace($"rows created count={cache.Rows.Count}");
        if (splitTrace)
        {
            var frequency = (double)System.Diagnostics.Stopwatch.Frequency;
            PaletteTrace($"rows split create={createTicks * 1000.0 / frequency:F1}ms attach={attachTicks * 1000.0 / frequency:F1}ms header={headerTicks * 1000.0 / frequency:F1}ms clear={clearTicks * 1000.0 / frequency:F1}ms");
        }
    }

    private void ActivatePaletteRowSet(PaletteRowCache cache)
    {
        foreach (var other in _paletteRowCache.Values)
            other.Panel.IsVisible = ReferenceEquals(other, cache);
        _commandPaletteList = cache.Panel;
        _paletteRows.Clear();
        _paletteRows.AddRange(cache.Rows);
    }

    private void RefreshCommandPaletteResults()
    {
        if (_commandPaletteListHost is null || _commandPaletteSearchBox is null) return;
        if (_commandPaletteOverlay is not { IsVisible: true }) return;

        var mode = GetPaletteMode(_commandPaletteSearchBox.Text, out var query);
        UpdatePaletteModeLabel(mode);
        UpdatePaletteShortcutText();
        var showRarePreview = IsRarePreviewAvailable && string.IsNullOrEmpty(_commandPaletteSearchBox.Text);
        IsCommandPaletteRarePreviewVisible = showRarePreview;
        if (_commandPalettePreviewText is not null)
        {
            _commandPalettePreviewText.IsVisible = showRarePreview;
            if (showRarePreview)
                MatchQuickAccessPlaceholderStyle(_commandPalettePreviewText, _commandPaletteSearchBox);
        }
        if (showRarePreview)
            StartRarePreviewTimer();
        var palettePlaceholder = showRarePreview ? string.Empty : PlaceholderForMode(mode);
        if (string.IsNullOrEmpty(_commandPaletteSearchBox.Text))
            ShowQuickAccessPlaceholder(_commandPaletteSearchBox, palettePlaceholder);

        string? message = null;
        var totalMatches = 0;
        var shownMatches = 0;
        List<PaletteCommand> entries;
        if (IsKodoTaglineQuery(_commandPaletteSearchBox.Text))
        {
            totalMatches = 0;
            entries = [];
            message = "Code fast, stay light";
        }
        else switch (mode)
            {
                case PaletteMode.Commands:
                    _commandPaletteCommands = BuildCommandPaletteCommands();
                    entries = BuildCommandModeEntries(query, out totalMatches, out shownMatches);
                    break;
                case PaletteMode.Symbols:
                    entries = BuildSymbolCommands(query, out message, out totalMatches, out shownMatches);
                    break;
                case PaletteMode.Line:
                    entries = BuildLineCommands(query, out message);
                    break;
                case PaletteMode.NewBranch:
                case PaletteMode.Stash:
                    entries = BuildGitInputEntries(mode, query, out message);
                    totalMatches = shownMatches = 1;
                    break;
                case PaletteMode.Commit:
                    entries = BuildCommitModeEntries(query, out message, out totalMatches, out shownMatches);
                    break;
                default:
                    entries = BuildQuickAccessFileCommands(query, out totalMatches, out shownMatches);
                    break;
            }
        _filteredPaletteCommands = entries;
        PaletteTrace($"entries built mode={mode} count={entries.Count}");

        var reuseRows = _paletteRowCache.TryGetValue(mode, out var activeRows) &&
                        ReferenceEquals(_commandPaletteList, activeRows.Panel) &&
                        activeRows.Rows.Count == entries.Count &&
                        entries.Count > 0 &&
                        PaletteEntriesMatch(activeRows.Entries, entries);
        if (!reuseRows)
            ShowPaletteRows(mode, entries);
        _palettePressedRow = null;
        if (reuseRows)
            PaletteTrace($"rows reused count={_paletteRows.Count}");
        if (_paletteRows.Count == 0)
        {
            var text = message ?? mode switch
            {
                PaletteMode.Commands => "No matching commands",
                PaletteMode.Commit => "Commit staged changes",
                PaletteMode.Files when !IsFolderOpen && _quickAccessOpenEntries.Count == 0 && _quickAccessRecentEntries.Count == 0
                    => "No matching files. Open a folder to search its files.",
                PaletteMode.Files => _quickAccessIndexing ? "Indexing files…" : "No matching files",
                _ => "No results",
            };
            _commandPaletteList!.Children.Add(new TextBlock { Text = text, Foreground = MutedTextBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 14) });
        }

        _paletteSelectedIndex = -1;
        SetPaletteSelection(0, scrollIntoView: false);
        if (_commandPaletteScroll is not null)
            _commandPaletteScroll.Offset = new Vector(0, 0);

        string? statusText = null;
        if (mode is PaletteMode.Commit or PaletteMode.NewBranch or PaletteMode.Stash)
            statusText = message;
        else if (mode == PaletteMode.Files && _quickAccessIndexing)
            statusText = "Indexing workspace files…";
        else if (query.Length > 0 && totalMatches > shownMatches)
            statusText = $"Showing the first {shownMatches:N0} of {totalMatches:N0} results.";
        if (_commandPaletteStatus is not null)
        {
            _commandPaletteStatus.Text = statusText ?? string.Empty;
            _commandPaletteStatus.IsVisible = statusText is not null;
        }
    }

    private Control CreatePaletteModeHeader(out TextBlock label)
    {
        var bar = new Border
        {
            Width = KodoDesignTokens.AccentPillWidth,
            Height = 14,
            CornerRadius = new CornerRadius(2),
            Background = AccentBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label = new TextBlock
        {
            FontSize = KodoDesignTokens.SmallFontSize,
            FontWeight = FontWeight.SemiBold,
            Foreground = MutedTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(4, 3, 4, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { bar, label },
        };
    }

    private void UpdatePaletteModeLabel(PaletteMode mode)
    {
        if (_commandPaletteModeLabel is null)
            return;
        _commandPaletteModeLabel.Text = mode switch
        {
            PaletteMode.Commands => "COMMAND PALETTE",
            PaletteMode.Symbols => "GO TO SYMBOL",
            PaletteMode.Line => "GO TO LINE",
            PaletteMode.Commit => "GIT COMMIT",
            PaletteMode.NewBranch => "NEW BRANCH",
            PaletteMode.Stash => "GIT STASH",
            _ => "QUICK OPEN",
        };
    }

    private Control CreatePaletteSectionHeader(string section, bool first) =>
        new TextBlock
        {
            Text = section.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Foreground = MutedTextBrush,
            Margin = new Thickness(10, first ? 4 : 10, 10, 4),
        };

    private void AppendHighlightedRuns(Avalonia.Controls.Documents.InlineCollection inlines, string text, IReadOnlyList<int>? matches, IBrush? foreground, double fontSize)
    {
        Avalonia.Controls.Documents.Run MakeRun(string value, bool highlighted)
        {
            var run = new Avalonia.Controls.Documents.Run(value);
            if (foreground is not null) run.Foreground = foreground;
            if (fontSize > 0) run.FontSize = fontSize;
            if (highlighted)
            {
                run.FontWeight = FontWeight.Bold;
                run.TextDecorations = TextDecorations.Underline;
            }
            return run;
        }

        if (matches is not { Count: > 0 })
        {
            inlines.Add(MakeRun(text, false));
            return;
        }

        var matched = new HashSet<int>(matches);
        var start = 0;
        while (start < text.Length)
        {
            var highlighted = matched.Contains(start);
            var end = start + 1;
            while (end < text.Length && matched.Contains(end) == highlighted)
                end++;
            inlines.Add(MakeRun(text[start..end], highlighted));
            start = end;
        }
    }

    private (Button Row, Border Accent) CreatePaletteCommandRow(PaletteCommand command, PaletteMode mode)
    {
        var isFileResult = command.Category == "File";
        var accent = new Border
        {
            Width = 3,
            Margin = new Thickness(0, 6, 8, 6),
            CornerRadius = new CornerRadius(2),
            Background = Brushes.Transparent,
        };

        var detail = mode == PaletteMode.Commands ? command.Category : command.Detail;

        TextBlock CreateText(string value, IReadOnlyList<int>? matches, IBrush? foreground, double fontSize, FontWeight weight)
        {
            var inlines = new Avalonia.Controls.Documents.InlineCollection();
            AppendHighlightedRuns(inlines, value, matches, foreground, fontSize);
            return new TextBlock
            {
                FontSize = fontSize,
                FontWeight = weight,
                Foreground = foreground ?? PrimaryTextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Inlines = inlines,
            };
        }

        Control text;
        if (isFileResult && detail.Length > 0)
        {
            text = new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CreateText(command.Title, command.TitleMatches, null, 13, FontWeight.Medium),
                    CreateText(detail, command.DetailMatches, MutedTextBrush, 11, FontWeight.Normal),
                },
            };
        }
        else
        {
            var inlines = new Avalonia.Controls.Documents.InlineCollection();
            AppendHighlightedRuns(inlines, command.Title, command.TitleMatches, null, 0);
            if (detail.Length > 0)
            {
                inlines.Add(new Avalonia.Controls.Documents.Run("   ") { FontSize = 11 });
                AppendHighlightedRuns(inlines, detail, command.DetailMatches, MutedTextBrush, 11);
            }
            text = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeight.Medium,
                Foreground = PrimaryTextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Inlines = inlines,
            };
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(accent);
        Grid.SetColumn(accent, 0);
        if (command.Category == "File")
        {
            var icon = new TextBlock
            {
                Text = FileTreeItem.GetFileIcon(command.Title),
                FontSize = 10,
                FontFamily = new FontFamily("JetBrains Mono,DejaVu Sans Mono,Ubuntu Mono,Noto Sans Mono,Cascadia Code,Consolas,Menlo,Monospace"),
                Foreground = MutedTextBrush,
                Width = 32,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
            grid.Children.Add(icon);
            Grid.SetColumn(icon, 1);
        }
        grid.Children.Add(text);
        Grid.SetColumn(text, 2);

        var shortcut = !string.IsNullOrWhiteSpace(command.ShortcutId) && !_disabledKeybinds.Contains(command.ShortcutId) && _keybinds.TryGetValue(command.ShortcutId, out var gesture)
            ? FormatGesture(gesture)
            : command.Badge;
        if (shortcut.Length > 0)
        {
            var keycap = new Border
            {
                Background = WindowBackgroundBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = shortcut, FontSize = 10, Foreground = MutedTextBrush },
            };
            grid.Children.Add(keycap);
            Grid.SetColumn(keycap, 3);
        }

        var row = new Button
        {
            MinHeight = isFileResult && detail.Length > 0 ? 42 : 30,
            Padding = new Thickness(2, isFileResult && detail.Length > 0 ? 3 : 0, 10, isFileResult && detail.Length > 0 ? 3 : 0),
            CornerRadius = KodoDesignTokens.CompactRadius,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = grid,
            Tag = command,
        };
        Avalonia.Automation.AutomationProperties.SetName(row, command.Title);
        return (row, accent);
    }

    private void SetPaletteSelection(int index, bool scrollIntoView = true)
    {
        if (_paletteRows.Count == 0)
        {
            _paletteSelectedIndex = -1;
            return;
        }

        _paletteSelectedIndex = Math.Clamp(index, 0, _paletteRows.Count - 1);
        StyleCommandPaletteRows();
        if (!scrollIntoView)
            return;
        if (_paletteSelectedIndex == 0 && _commandPaletteScroll is not null)
            _commandPaletteScroll.Offset = new Vector(0, 0);
        else
            _paletteRows[_paletteSelectedIndex].Row.BringIntoView();
    }

    private void MovePaletteSelection(int delta, bool wrap = true)
    {
        var count = _paletteRows.Count;
        if (count == 0) return;
        var next = _paletteSelectedIndex < 0 ? (delta > 0 ? 0 : count - 1) : _paletteSelectedIndex + delta;
        next = wrap ? ((next % count) + count) % count : Math.Clamp(next, 0, count - 1);
        SetPaletteSelection(next);
    }

    private void StyleCommandPaletteRows()
    {
        for (var i = 0; i < _paletteRows.Count; i++)
        {
            var selected = i == _paletteSelectedIndex;
            _paletteRows[i].Row.Background = selected ? ButtonHoverBrush : Brushes.Transparent;
            _paletteRows[i].Accent.Background = selected ? AccentBrush : Brushes.Transparent;
        }
    }

    private void CommandPaletteSearch_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_commandPaletteOverlay is not { IsVisible: true }) return;
        if (MatchesKeybind(e, "CloseOverlay"))
        {
            DismissCommandPalette();
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Down:
                MovePaletteSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MovePaletteSelection(-1);
                e.Handled = true;
                break;
            case Key.PageDown:
                MovePaletteSelection(8, wrap: false);
                e.Handled = true;
                break;
            case Key.PageUp:
                MovePaletteSelection(-8, wrap: false);
                e.Handled = true;
                break;
            case Key.Tab:
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                _ = ExecuteSelectedPaletteCommandAsync();
                break;
        }
    }

    private bool HandlePaletteHotkey(KeyEventArgs e)
    {
        var mode = GetPaletteMode(_commandPaletteSearchBox?.Text, out _);
        if (MatchesKeybind(e, "CommandPalette"))
        {
            if (mode == PaletteMode.Commands) DismissCommandPalette();
            else SetPaletteText(">");
            return true;
        }
        if (MatchesKeybind(e, "QuickAccess"))
        {
            if (mode == PaletteMode.Files) DismissCommandPalette();
            else SetPaletteText(string.Empty);
            return true;
        }
        return false;
    }

    private static Button? FindPaletteRow(Visual? source) =>
        source?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(button => button.Tag is PaletteCommand);

    private async Task ActivatePaletteRowAsync(int index)
    {
        if (_paletteSelectedIndex != index)
            SetPaletteSelection(index, scrollIntoView: false);
        await ExecuteSelectedPaletteCommandAsync();
    }

    private async Task ExecuteSelectedPaletteCommandAsync()
    {
        if (_commandPaletteOverlay is null || _paletteSelectedIndex < 0 || _paletteSelectedIndex >= _filteredPaletteCommands.Count)
            return;

        var command = _filteredPaletteCommands[_paletteSelectedIndex];
        if (command.IsAvailable?.Invoke() == false)
        {
            RefreshCommandPaletteResults();
            return;
        }
        var mode = GetPaletteMode(_commandPaletteSearchBox?.Text, out var paletteQuery);
        if (mode == PaletteMode.Commit)
        {
            await ExecutePaletteCommitAsync(paletteQuery ?? string.Empty);
            return;
        }
        if (mode is PaletteMode.NewBranch or PaletteMode.Stash)
        {
            await ExecutePaletteGitInputAsync(mode, paletteQuery ?? string.Empty);
            return;
        }
        var learnableId = command.Id.Length > 0 ? command.Id : null;
        try
        {
            if (command.KeepOpen)
            {
                RecordPaletteCommandActivated(command, mode, paletteQuery, learnableId);
                _suppressPassiveLearning++;
                try { await command.Execute(); }
                finally { _suppressPassiveLearning--; }
                RefreshCommandPaletteResults();
                _commandPaletteSearchBox?.Focus();
                return;
            }

            if (mode == PaletteMode.Commands && !QuickActionIdentity.IsSettingsChangeCommand(command.Id))
            {
                var key = command.Id.Length > 0 ? command.Id : command.Title;
                _recentPaletteCommands.Remove(key);
                _recentPaletteCommands.Insert(0, key);
                if (_recentPaletteCommands.Count > PaletteMaxRecentCommands)
                    _recentPaletteCommands.RemoveRange(PaletteMaxRecentCommands, _recentPaletteCommands.Count - PaletteMaxRecentCommands);
            }

            DismissCommandPalette(restoreFocus: false);
            ReleasePaletteFocus();
            _suppressPassiveLearning++;
            try { await command.Execute(); }
            finally { _suppressPassiveLearning--; }
            if (QuickActionIdentity.ActionsForInteraction(command.Id).Count > 0)
                RecordPassiveAction(command.Id, noteQuickAccessHint: false);
            if (command.Confirm is { } confirm)
            {
                var confirmation = confirm();
                if (!string.IsNullOrWhiteSpace(confirmation))
                    NotifyQuickAccessMessage(confirmation);
            }
            RecordPaletteCommandActivated(command, mode, paletteQuery, learnableId);
            if (mode == PaletteMode.Commands && command.Id.Length > 0 && !QuickActionIdentity.IsObservedByExecution(command.Id))
            {
                _suppressPassiveLearning++;
                try { RecordObservedAction(command.Id); }
                finally { _suppressPassiveLearning--; }
            }
            ReleasePaletteFocus();
            Dispatcher.UIThread.Post(ReleasePaletteFocus, Avalonia.Threading.DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Command palette entry '{command.Title}' failed.", ex);
        }
    }

    private async Task ExecutePaletteCommitAsync(string message)
    {
        if (_paletteCommitRunning) return;
        var integration = _gitSourceControlIntegration;
        if (integration is null || !IsGitSourceControlEnabled)
        {
            ShowPaletteStatus("Git is not available for this workspace.");
            return;
        }

        var trimmed = message.Trim();
        var amend = integration.AmendActive;
        if (trimmed.Length == 0 && !amend)
        {
            ShowPaletteStatus("Enter a commit message first.");
            return;
        }

        _paletteCommitRunning = true;
        ShowPaletteStatus("Committing…");
        try
        {
            var error = await integration.CommitFromPaletteAsync(trimmed);
            if (error is not null)
            {
                ShowPaletteStatus(error);
                _commandPaletteSearchBox?.Focus();
                return;
            }

            if (_commandPaletteOverlay is { IsVisible: true })
                DismissCommandPalette(restoreFocus: false);
            ReleasePaletteFocus();
            RecordPaletteCommandSelection(amend ? "cmd.git-amend" : "cmd.git-commit");
            ShowStatusBarMessage(amend ? "Commit amended." : "Commit created.");
        }
        finally
        {
            _paletteCommitRunning = false;
        }
    }

    private void ShowPaletteStatus(string message)
    {
        if (_commandPaletteStatus is null) return;
        _commandPaletteStatus.Text = message;
        _commandPaletteStatus.IsVisible = message.Length > 0;
    }

    private void RecordPaletteCommandActivated(PaletteCommand command, PaletteMode mode, string? paletteQuery, string? learnableId)
    {
        if (learnableId is null || QuickActionIdentity.IsSettingsChangeCommand(learnableId)) return;
        var shown = _filteredPaletteCommands;
        var now = DateTime.UtcNow;
        if (mode == PaletteMode.Files && command.FilePath.Length > 0)
        {
            var chosenFeatures = PaletteFileFeaturesForLearning(command, paletteQuery ?? string.Empty);
            var alternativeFeatures = shown
                .Where(entry => entry.FilePath.Length > 0 && !FileSystemPaths.Equals(entry.FilePath, command.FilePath))
                .Take(6)
                .Select(entry => PaletteFileFeaturesForLearning(entry, paletteQuery ?? string.Empty))
                .ToList();
            UserInsight.TrainPaletteKaleChoice(InsightKaleTasks.PaletteFiles, chosenFeatures, alternativeFeatures, now);
            return;
        }
        if (mode == PaletteMode.Symbols)
        {
            var currentLine = EditorTextBox?.TextArea?.Caret.Line ?? 0;
            var query = paletteQuery ?? string.Empty;
            var chosenFeatures = InsightKaleFeatures.PaletteSymbol(command.Title, command.SymbolKind, command.SymbolLine, currentLine, query);
            var alternativeFeatures = shown
                .Where(entry => entry.Category == "Symbol" && !string.Equals(entry.Id, command.Id, StringComparison.Ordinal))
                .Take(6)
                .Select(entry => InsightKaleFeatures.PaletteSymbol(entry.Title, entry.SymbolKind, entry.SymbolLine, currentLine, query))
                .ToList();
            UserInsight.TrainPaletteKaleChoice(InsightKaleTasks.PaletteSymbols, chosenFeatures, alternativeFeatures, now);
            return;
        }
        if (QuickActionIdentity.IsPathScopedCommand(learnableId)) return;
        RecordPaletteCommandSelection(learnableId);
        if (mode == PaletteMode.Commands)
        {
            var context = BuildInsightSuggestionContext();
            var learnedBoosts = InsightSuggestionEngine.BuildPaletteContextBoosts(QuickAccessInsightSnapshot, context);
            var query = paletteQuery ?? string.Empty;
            var chosenFeatures = PaletteCommandFeaturesForLearning(command, query, context, learnedBoosts);
            var alternativeFeatures = shown
                .Where(entry => !string.Equals(entry.Id, learnableId, StringComparison.Ordinal) &&
                                !QuickActionIdentity.IsSettingsChangeCommand(entry.Id) &&
                                !QuickActionIdentity.IsPathScopedCommand(entry.Id))
                .Take(6)
                .Select(entry => PaletteCommandFeaturesForLearning(entry, query, context, learnedBoosts))
                .ToList();
            UserInsight.TrainPaletteKaleChoice(InsightKaleTasks.PaletteCommands, chosenFeatures, alternativeFeatures, now);
            var alternativeIds = shown
                .Where(entry => entry.Id.Length > 0 && !string.Equals(entry.Id, learnableId, StringComparison.Ordinal) &&
                                !QuickActionIdentity.IsSettingsChangeCommand(entry.Id) &&
                                !QuickActionIdentity.IsPathScopedCommand(entry.Id))
                .Select(entry => entry.Id)
                .Take(6)
                .ToList();
            RecordPaletteQueryChoice(paletteQuery, learnableId, alternativeIds);
        }
        else
        {
            RecordPaletteQuerySelection(paletteQuery, learnableId);
        }
        NoteQuickAccessCommandUsed(command.Id.Length > 0 ? command.Id : learnableId);
    }

    private string[] PaletteCommandFeaturesForLearning(PaletteCommand command, string query, InsightSuggestionContext context, IReadOnlyDictionary<string, double> learnedBoosts)
    {
        var key = command.Id.Length > 0 ? command.Id : command.Title;
        var preference = GetPaletteCommandAdjustment(command.Id);
        var recency = PaletteRecencyBoost(command.Id);
        var contextBoost = InsightSuggestionEngine.CommandContextBoost(command.Id, command.Category, context, learnedBoosts);
        return InsightKaleFeatures.PaletteCommand(
            key, command.Title, command.Category, command.Keywords, command.Detail,
            query, context, preference, recency, contextBoost);
    }

    private string[] PaletteFileFeaturesForLearning(PaletteCommand command, string query)
    {
        var path = command.FilePath;
        var open = _quickAccessOpenEntries.Any(entry => FileSystemPaths.Equals(entry.Path, path));
        var recent = _quickAccessRecentEntries.Any(entry => FileSystemPaths.Equals(entry.Path, path));
        var boost = _quickAccessBoosts.TryGetValue(path, out var value) ? value : 0;
        return InsightKaleFeatures.PaletteFile(command.Title, command.RelativePath, command.Detail, query, open, recent, boost);
    }

    private void CloseActiveOverlay()
    {
        if (IsSearchPanelVisible)
        {
            IsSearchPanelVisible = false;
            FocusEditor();
        }
        else if (IsTutorialPageVisible)
        {
            TryFinishTutorial();
        }
        else if (IsMarketplacePageVisible && IsExtensionDetailOpen)
        {
            SelectedMarketplaceExtension = null;
        }
        else if (IsSettingsPageVisible || IsInsightPageVisible || IsMarketplacePageVisible || IsWhatsNewPageVisible || IsAtlasPageVisible)
        {
            NavigateTo(AppPage.Editor);
            FocusEditor();
        }
    }

    private void SetKeybindEnabled(string id, bool enabled)
    {
        if (enabled) _disabledKeybinds.Remove(id);
        else _disabledKeybinds.Add(id);
        SaveSettings();
        RefreshQuickAccessHintsAfterKeybindChange();
    }

    internal void RefreshQuickAccessHintsAfterKeybindChange()
        => RefreshQuickAccessHintsAfterSettingsChange();

    internal void RefreshQuickAccessHintsAfterSettingsChange()
    {
        RaiseMany(
            nameof(EditorEmptyStateDetailText), nameof(NewFileTooltip), nameof(OpenFileTooltip), nameof(OpenFolderTooltip),
            nameof(CloseFolderTooltip), nameof(ToggleExplorerTooltip), nameof(OpenExtensionsTooltip), nameof(SaveTooltip),
            nameof(ToggleTerminalTooltip), nameof(NewTerminalTooltip), nameof(FindInFileTooltip), nameof(FindInProjectTooltip),
            nameof(SettingsTooltip), nameof(AtlasTooltip), nameof(HomeTooltip), nameof(EditorTooltip), nameof(ToggleBookmarkTooltip),
            nameof(BookmarksPanelTooltip), nameof(ZoomOutTooltip), nameof(ZoomResetTooltip), nameof(ZoomInTooltip),
            nameof(SourceControlTooltip), nameof(UndoTooltip), nameof(RedoTooltip), nameof(CloseOverlayTooltip),
            nameof(BookmarkEmptyStateHintText), nameof(ClipboardPrimaryTooltip), nameof(QuickAccessShortcutText),
            nameof(TutorialShortcutText), nameof(TutorialHighlightOne), nameof(TutorialHighlightTwo));
        _refreshFixedShortcutLabels?.Invoke();
        _gitSourceControlIntegration?.RefreshKeybindDisplay();
        _quickAccessInsightSnapshot = null;
        _quickAccessShortcutMapCache = null;
        ClearQuickAccessHint();
        RefreshQuickAccessIdlePlaceholder();
    }

    internal void RefreshQuickAccessHintsAfterContextChange()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshQuickAccessHintsAfterContextChange);
            return;
        }
        _quickAccessInsightSnapshot = null;
        if (_quickAccessSearchBox is { Text.Length: > 0 }) return;
        RefreshQuickAccessIdlePlaceholder();
    }

    private static string FormatGesture(KeyGesture gesture)
    {
        var parts = new List<string>();
        if ((gesture.KeyModifiers & KeyModifiers.Control) != 0) parts.Add("Ctrl");
        if ((gesture.KeyModifiers & KeyModifiers.Alt) != 0) parts.Add("Alt");
        if ((gesture.KeyModifiers & KeyModifiers.Shift) != 0) parts.Add("Shift");
        if ((gesture.KeyModifiers & KeyModifiers.Meta) != 0)
            parts.Add(OperatingSystem.IsMacOS() ? "Cmd" : OperatingSystem.IsLinux() ? "Meta" : "Win");
        parts.Add(FormatKey(gesture.Key));
        return string.Join("+", parts);
    }

    internal static string EnterKeyLabel => OperatingSystem.IsMacOS() ? "Return" : "Enter";

    private static string FormatKey(Key key)
    {
        if (key == Key.Enter || key == Key.Return)
            return EnterKeyLabel;

        return key switch
        {
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.Oem2 => "/",
            Key.OemPlus => "=",
            Key.OemMinus => "-",
            Key.Oem3 => "`",
            Key.OemPipe => "\\",
            Key.D0 => "0",
            Key.D1 => "1",
            Key.D2 => "2",
            Key.D3 => "3",
            Key.D4 => "4",
            Key.D5 => "5",
            Key.D6 => "6",
            Key.D7 => "7",
            Key.D8 => "8",
            Key.D9 => "9",
            _ => key.ToString(),
        };
    }

    public string FindNextMatchTooltip => $"Next match ({EnterKeyLabel})";

    private string ShortcutText(string id) =>
        _keybinds.TryGetValue(id, out var gesture) ? FormatGesture(gesture) : string.Empty;

    internal string ShortcutDisplayText(string id) =>
        IsKeybindEnabled(id) && ShortcutText(id) is { Length: > 0 } shortcut ? shortcut : string.Empty;

    private string ShortcutTooltip(string label, string id) =>
        ShortcutDisplayText(id) is { Length: > 0 } shortcut ? $"{label} ({shortcut})" : label;

    private string CloseOverlayShortcutLabel() =>
        ShortcutDisplayText("CloseOverlay") is { Length: > 0 } shortcut ? shortcut : "Disabled";

    public string NewFileTooltip => ShortcutTooltip("New file", "NewFile");
    public string OpenFileTooltip => ShortcutTooltip("Open file", "OpenFile");
    public string EditorEmptyStateDetailText =>
        ShortcutDisplayText("OpenFile") is { Length: > 0 } shortcut
            ? $"Open a file from the explorer or press {shortcut}."
            : "Open a file from the explorer.";
    public string OpenFolderTooltip => ShortcutTooltip("Open folder", "OpenFolder");
    public string CloseFolderTooltip => ShortcutTooltip("Close folder", "CloseFolder");
    public string ToggleExplorerTooltip => ShortcutTooltip("Toggle Explorer", "ToggleFileExplorer");
    public string OpenExtensionsTooltip => ShortcutTooltip("Marketplace", "OpenExtensions");
    public string SaveTooltip => ShortcutTooltip("Save", "Save");
    public string ToggleTerminalTooltip => ShortcutTooltip("Toggle terminal", "ToggleTerminal");
    public string NewTerminalTooltip => ShortcutTooltip("New terminal", "NewTerminalSession");
    public string FindInFileTooltip => ShortcutTooltip("Find in file", "FindInFile");
    public string FindInProjectTooltip => ShortcutTooltip("Find in project", "FindInProject");
    public string SettingsTooltip => ShortcutTooltip("Settings", "OpenSettings");
    public string InsightTooltip => "Insight Dashboard";
    public string AtlasTooltip => ShortcutTooltip("Atlas (Experimental)", "OpenAtlas");
    public string HomeTooltip => ShortcutTooltip("Home", "GoHome");
    public string EditorTooltip => ShortcutTooltip("Editor", "GoEditor");
    public string ToggleBookmarkTooltip => ShortcutTooltip("Bookmark current line", "ToggleBookmark");
    public string BookmarksPanelTooltip => ShortcutTooltip("Bookmarks", "ShowBookmarksPanel");
    public string ZoomOutTooltip => ShortcutTooltip("Zoom out", "ZoomOut");
    public string ZoomResetTooltip => ShortcutTooltip("Reset zoom", "ZoomReset");
    public string ZoomInTooltip => ShortcutTooltip("Zoom in", "ZoomIn");
    public string SourceControlTooltip => ShortcutTooltip("Source Control", "GitSourceControl");
    public string UndoTooltip => ShortcutTooltip("Undo", "Undo");
    public string RedoTooltip => ShortcutTooltip("Redo", "Redo");
    public string CloseOverlayTooltip => ShortcutTooltip("Close", "CloseOverlay");
    public string BookmarkEmptyStateHintText =>
        ShortcutDisplayText("ToggleBookmark") is { Length: > 0 } shortcut
            ? $"Click a line number, or press {shortcut}, to bookmark a line."
            : "Click a line number to bookmark a line.";
    public string QuickAccessShortcutText
    {
        get
        {
            var mode = GetPaletteMode(_commandPaletteSearchBox?.Text, out _);
            if (mode is PaletteMode.Commit or PaletteMode.NewBranch or PaletteMode.Stash) return EnterKeyLabel;
            var id = mode == PaletteMode.Commands ? "CommandPalette" : "QuickAccess";
            return IsKeybindEnabled(id) ? ShortcutText(id) : string.Empty;
        }
    }

    private bool _isQuickAccessSearchFocused;
    public bool IsQuickAccessSearchFocused
    {
        get => _isQuickAccessSearchFocused;
        private set
        {
            if (_isQuickAccessSearchFocused == value) return;
            _isQuickAccessSearchFocused = value;
            OnPropertyChanged(nameof(QuickAccessSearchBorderBrush));
        }
    }

    public IBrush QuickAccessSearchBorderBrush => IsQuickAccessSearchFocused ? AccentBrush : SurfaceBorderBrush;

}
