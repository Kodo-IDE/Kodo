// Licensed under the GNU GPL-v3.0
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Kodo.Atlas;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{
    private const int MaximumAtlasAutoExpandDepth = 3;
    private const int AtlasSmallProjectFileThreshold = 60;
    private const int MaximumSavedAtlasNodes = 5000;
    private const int MaximumSavedAtlasMapEdges = 5000;
    private const int MaximumAtlasIncrementalDirectories = 600;
    private const int MaximumQueuedAtlasPaths = 64;
    private const int MaximumQueuedAtlasSymbolPaths = 128;
    private const int MaximumAtlasSymbolRefreshesPerBatch = 8;
    private const int MaximumAtlasSidebarSymbols = 300;
    private const long MaximumAtlasSymbolFileLength = 1_500_000;
    private const double MinAtlasSidebarWidth = 240;
    private const double MaxAtlasSidebarWidth = 560;
    private const string EditorShowInAtlasMenuItemName = "EditorShowInAtlasMenuItem";
    private const string TabShowInAtlasMenuItemName = "TabShowInAtlasMenuItem";
    private const string EditorRevealFolderInAtlasMenuItemName = "EditorRevealFolderInAtlasMenuItem";
    private const string TabRevealFolderInAtlasMenuItemName = "TabRevealFolderInAtlasMenuItem";
    private static readonly TimeSpan AtlasRefreshDelay = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan AtlasSymbolRefreshDelay = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan AtlasStatusClearDelay = TimeSpan.FromSeconds(6);

    private AtlasGraphView? _atlasView;
    private AtlasGraph? _atlasGraph;
    private AtlasNode? _atlasSelectedNode;
    private static readonly AtlasIndexOptions AtlasIndexDefaults = new();
    private readonly HashSet<string> _atlasExpanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _atlasSymbolsRequested = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _atlasSymbolFailures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _atlasRetryableSymbolFailures = new(StringComparer.Ordinal);
    private readonly List<string> _atlasPendingPaths = [];
    private readonly AtlasSymbolRefreshQueue _atlasSymbolRefreshQueue = new(MaximumQueuedAtlasSymbolPaths);
    private readonly AtlasSymbolRequestTracker _atlasSymbolRequests = new();
    private CancellationTokenSource? _atlasIndexCancellation;
    private Task? _atlasIndexTask;
    private CancellationTokenSource? _atlasSymbolCancellation;
    private DispatcherTimer? _atlasStatusClearTimer;
    private DispatcherTimer? _atlasRefreshTimer;
    private DispatcherTimer? _atlasSymbolRefreshTimer;
    private bool _atlasSymbolRefreshRunning;
    private bool _atlasSymbolRefreshQueued;
    private int _atlasIndexGeneration;
    private string? _atlasProjectRoot;
    private bool _atlasIndexInProgress;
    private string _atlasIndexProgressText = string.Empty;
    private bool _atlasStructureDirty;
    private bool _atlasStructureRefreshRunning;
    private bool _atlasStructureRefreshQueued;
    private bool _atlasProjectEmpty;
    private bool _atlasPageInitialized;
    private string _atlasStatusText = "Open a folder to build its project map.";
    private int _atlasProgressDepth;
    private double _atlasProgress;
    private string _atlasProgressStatus = string.Empty;
    private string _atlasProgressPercentText = "0%";
    private string _atlasProgressEtaText = string.Empty;
    private DateTime _atlasProgressEtaUpdatedUtc;
    private readonly Stopwatch _atlasCodebaseMapWatch = new();
    private string _atlasExpansionText = string.Empty;
    private bool _isAtlasSelectionVisible;
    private string _atlasSelectionTitle = string.Empty;
    private string _atlasSelectionSubtitle = string.Empty;
    private string _atlasSelectionDetail = string.Empty;
    private bool _isAtlasSymbolListVisible;
    private bool _isAtlasSymbolListCountVisible;
    private string _atlasSymbolListStatus = string.Empty;
    private string _atlasSymbolListCount = string.Empty;
    private bool _isAtlasEmptyStateVisible = true;
    private string _atlasZoomText = "100%";
    private Dictionary<string, string> _atlasExtensionIcons = new(StringComparer.OrdinalIgnoreCase);
    private double _atlasSidebarWidth = AppSettings.DefaultAtlasSidebarWidth;
    private bool _isResizingAtlasSidebar;
    private double _atlasSidebarDragStartPointerX;
    private double _atlasSidebarDragStartWidth;
    private string _atlasProjectName = string.Empty;
    private string _atlasProjectPath = string.Empty;
    private bool _isAtlasSelectionOpenable;
    private bool _atlasShowTips = true;
    private bool _atlasShowGrid = true;
    private bool _atlasShowLegend = true;
    private bool _confirmAtlasRebuild;
    private bool _atlasRevealActiveFileOnOpen;
    private int _atlasAutoExpandDepth = AppSettings.DefaultAtlasAutoExpandDepth;
    private bool _atlasRevealPending;
    private string? _atlasPendingRevealPath;

    public string AtlasStatusText => _atlasStatusText;

    public bool IsAtlasBusy => _atlasProgressDepth > 0 || _atlasCodebaseMapInProgress;

    public double AtlasProgress => _atlasProgress;

    public string AtlasProgressPercentText => _atlasProgressPercentText;

    public string AtlasProgressEtaText => _atlasProgressEtaText;

    public bool IsAtlasCodebaseMapInProgress => _atlasCodebaseMapInProgress;

    public string AtlasProgressStatus => _atlasProgressStatus;

    public bool IsAtlasSelectionVisible
    {
        get => _isAtlasSelectionVisible;
        private set
        {
            if (_isAtlasSelectionVisible == value) return;
            _isAtlasSelectionVisible = value;
            OnPropertyChanged();
        }
    }

    public string AtlasSelectionTitle
    {
        get => _atlasSelectionTitle;
        private set
        {
            if (string.Equals(_atlasSelectionTitle, value, StringComparison.Ordinal)) return;
            _atlasSelectionTitle = value;
            OnPropertyChanged();
        }
    }

    public string AtlasSelectionSubtitle
    {
        get => _atlasSelectionSubtitle;
        private set
        {
            if (string.Equals(_atlasSelectionSubtitle, value, StringComparison.Ordinal)) return;
            _atlasSelectionSubtitle = value;
            OnPropertyChanged();
        }
    }

    public string AtlasSelectionDetail
    {
        get => _atlasSelectionDetail;
        private set
        {
            if (string.Equals(_atlasSelectionDetail, value, StringComparison.Ordinal)) return;
            _atlasSelectionDetail = value;
            OnPropertyChanged();
        }
    }

    public bool IsAtlasEmptyStateVisible
    {
        get => _isAtlasEmptyStateVisible;
        private set
        {
            if (_isAtlasEmptyStateVisible == value) return;
            _isAtlasEmptyStateVisible = value;
            OnPropertyChanged();
        }
    }

    public bool IsAtlasIndexing => _atlasIndexInProgress;

    public string AtlasEmptyStateTitle => _atlasIndexInProgress
        ? "Mapping your project"
        : _atlasProjectEmpty ? "This project has no files to map" : "No project map yet";

    public string AtlasEmptyStateDetail => _atlasIndexInProgress
        ? "Reading the folders in this project."
        : _atlasProjectEmpty
            ? "The open folder has no files that Atlas can map. Open another folder to try again."
            : "Open a folder and Atlas will map its files, folders and the symbols it can detect.";

    public string AtlasIndexProgressText
    {
        get => _atlasIndexProgressText;
        private set
        {
            if (string.Equals(_atlasIndexProgressText, value, StringComparison.Ordinal)) return;
            _atlasIndexProgressText = value;
            OnPropertyChanged();
        }
    }

    public string AtlasZoomText
    {
        get => _atlasZoomText;
        private set
        {
            if (string.Equals(_atlasZoomText, value, StringComparison.Ordinal)) return;
            _atlasZoomText = value;
            OnPropertyChanged();
        }
    }

    public double AtlasSidebarWidth
    {
        get => _atlasSidebarWidth;
        set
        {
            var normalized = NormalizeAtlasSidebarWidth(value);
            if (Math.Abs(normalized - _atlasSidebarWidth) < 0.5) return;
            _atlasSidebarWidth = normalized;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public string AtlasProjectName
    {
        get => _atlasProjectName;
        private set
        {
            if (string.Equals(_atlasProjectName, value, StringComparison.Ordinal)) return;
            _atlasProjectName = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAtlasProject));
        }
    }

    public string AtlasProjectPath
    {
        get => _atlasProjectPath;
        private set
        {
            if (string.Equals(_atlasProjectPath, value, StringComparison.Ordinal)) return;
            _atlasProjectPath = value;
            OnPropertyChanged();
        }
    }

    public bool HasAtlasProject => _atlasProjectName.Length > 0;

    public string AtlasExpansionText
    {
        get => _atlasExpansionText;
        private set
        {
            if (string.Equals(_atlasExpansionText, value, StringComparison.Ordinal)) return;
            _atlasExpansionText = value;
            OnPropertyChanged();
        }
    }

    public bool IsAtlasSelectionOpenable
    {
        get => _isAtlasSelectionOpenable;
        private set
        {
            if (_isAtlasSelectionOpenable == value) return;
            _isAtlasSelectionOpenable = value;
            OnPropertyChanged();
        }
    }

    public bool IsAtlasTipsVisible
    {
        get => _atlasShowTips;
        set
        {
            if (_atlasShowTips == value) return;
            _atlasShowTips = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool IsAtlasGridVisible
    {
        get => _atlasShowGrid;
        set
        {
            if (_atlasShowGrid == value) return;
            _atlasShowGrid = value;
            _atlasView?.SetGridVisible(value);
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool IsAtlasLegendVisible
    {
        get => _atlasShowLegend;
        set
        {
            if (_atlasShowLegend == value) return;
            _atlasShowLegend = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool ConfirmAtlasRebuild
    {
        get => _confirmAtlasRebuild;
        set
        {
            if (_confirmAtlasRebuild == value) return;
            _confirmAtlasRebuild = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool RevealAtlasActiveFileOnOpen
    {
        get => _atlasRevealActiveFileOnOpen;
        set
        {
            if (_atlasRevealActiveFileOnOpen == value) return;
            _atlasRevealActiveFileOnOpen = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public int AtlasAutoExpandDepthIndex
    {
        get => _atlasAutoExpandDepth;
        set
        {
            var normalized = Math.Clamp(value, 0, MaximumAtlasAutoExpandDepth);
            if (_atlasAutoExpandDepth == normalized) return;
            _atlasAutoExpandDepth = normalized;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public string AtlasOverviewFiles { get; private set; } = "0";

    public string AtlasOverviewFolders { get; private set; } = "0";

    public string AtlasOverviewSymbols { get; private set; } = "0";

    public ObservableCollection<AtlasSidebarSymbol> AtlasSymbolList { get; } = new();

    public bool IsAtlasSymbolListVisible
    {
        get => _isAtlasSymbolListVisible;
        private set
        {
            if (_isAtlasSymbolListVisible == value) return;
            _isAtlasSymbolListVisible = value;
            OnPropertyChanged();
        }
    }

    public string AtlasSymbolListStatus
    {
        get => _atlasSymbolListStatus;
        private set
        {
            if (string.Equals(_atlasSymbolListStatus, value, StringComparison.Ordinal)) return;
            _atlasSymbolListStatus = value;
            OnPropertyChanged();
        }
    }

    public bool IsAtlasSymbolListCountVisible
    {
        get => _isAtlasSymbolListCountVisible;
        private set
        {
            if (_isAtlasSymbolListCountVisible == value) return;
            _isAtlasSymbolListCountVisible = value;
            OnPropertyChanged();
        }
    }

    public string AtlasSymbolListCount
    {
        get => _atlasSymbolListCount;
        private set
        {
            if (string.Equals(_atlasSymbolListCount, value, StringComparison.Ordinal)) return;
            _atlasSymbolListCount = value;
            OnPropertyChanged();
        }
    }

    public IBrush AtlasFolderBrush => new SolidColorBrush(AtlasColors.Folder(IsLightThemeActive));
    public IBrush AtlasFileBrush => new SolidColorBrush(AtlasColors.File(IsLightThemeActive));

    public IBrush AtlasSymbolBrush => new SolidColorBrush(AtlasColors.Symbol(IsLightThemeActive));

    public IBrush AtlasReferenceLinkBrush => new SolidColorBrush(AtlasColors.ReferenceLink(IsLightThemeActive));

    public IBrush AtlasTypeLinkBrush => new SolidColorBrush(AtlasColors.TypeLink(IsLightThemeActive));

    public IBrush AtlasFunctionLinkBrush => new SolidColorBrush(AtlasColors.FunctionLink(IsLightThemeActive));

    public IBrush AtlasDataLinkBrush => new SolidColorBrush(AtlasColors.DataLink(IsLightThemeActive));

    public IBrush AtlasModuleLinkBrush => new SolidColorBrush(AtlasColors.ModuleLink(IsLightThemeActive));

    private void EnsureAtlasPage()
    {
        if (_atlasPageInitialized)
        {
            UpdateAtlasProject(force: false);
            ArmAtlasActiveFileReveal();
            return;
        }

        var page = BuildLazyPage("AtlasPageHost", "AtlasPageTemplate", ref _atlasPageBuilt, ref _atlasPageRoot);
        if (page is null) return;

        var host = FindAtlasDescendant<Panel>(page, "AtlasGraphHost");
        if (host is null) return;

        RefreshAtlasExtensionIcons();
        _atlasView = new AtlasGraphView
        {
            IconProvider = ResolveAtlasIcon
        };
        _atlasView.NodeActivated += AtlasView_OnNodeActivated;
        _atlasView.ExpandRequested += AtlasView_OnExpandRequested;
        _atlasView.SelectionChanged += AtlasView_OnSelectionChanged;
        _atlasView.ScaleChanged += scale => AtlasZoomText = $"{Math.Round(scale * 100)}%";
        _atlasView.PointerPressed += AtlasView_OnPointerPressedForContextMenu;
        _atlasView.ContextMenu = new ContextMenu();
        _atlasView.ContextMenu.Opening += AtlasGraphContextMenu_OnOpening;
        host.Children.Add(_atlasView);
        _atlasPageInitialized = true;

        ApplyAtlasTheme();
        _atlasView.SetGridVisible(_atlasShowGrid);
        _atlasView.SetRelationshipFilter(CurrentRelationshipFilter);
        UpdateAtlasProject(force: true);
        ArmAtlasActiveFileReveal();
    }

    private void ApplyAtlasTheme()
    {
        if (_atlasView is null) return;

        var background = ResolveAtlasColor(EditorBackgroundBrush, Color.Parse(KodoDesignTokens.EditorBackground));
        var border = ResolveAtlasColor(SurfaceBorderBrush, Color.Parse(KodoDesignTokens.SurfaceBorder));
        var text = ResolveAtlasColor(PrimaryTextBrush, Color.Parse(KodoDesignTokens.PrimaryText));
        var muted = ResolveAtlasColor(MutedTextBrush, Color.Parse(KodoDesignTokens.MutedText));
        var accent = ResolveAtlasColor(AccentBrush, KodoDesignTokens.AccentColor);
        var surface = ResolveAtlasColor(CardBrush, Color.Parse(KodoDesignTokens.EditorBackground));
        _atlasView.SetTheme(background, surface, border, text, muted, accent, IsLightThemeActive);

        OnPropertyChanged(nameof(AtlasFolderBrush));
        OnPropertyChanged(nameof(AtlasFileBrush));
        OnPropertyChanged(nameof(AtlasSymbolBrush));
        OnPropertyChanged(nameof(AtlasReferenceLinkBrush));
        OnPropertyChanged(nameof(AtlasTypeLinkBrush));
        OnPropertyChanged(nameof(AtlasFunctionLinkBrush));
        OnPropertyChanged(nameof(AtlasDataLinkBrush));
        OnPropertyChanged(nameof(AtlasModuleLinkBrush));
    }

    private void UpdateAtlasProject(bool force)
    {
        var root = _currentFolderPath;
        if (string.IsNullOrWhiteSpace(root))
        {
            _atlasIndexGeneration++;
            _atlasIndexCancellation?.Cancel();
            ResetAtlasSymbolState();
            _atlasGraph = null;
            _atlasProjectRoot = null;
            AtlasProjectName = string.Empty;
            AtlasProjectPath = string.Empty;
            _atlasExpanded.Clear();
            _atlasSymbolsRequested.Clear();
            _atlasSymbolFailures.Clear();
            _atlasRetryableSymbolFailures.Clear();
            _atlasView?.SetGraph(null, null);
            SetAtlasProjectEmpty(false);
            UpdateAtlasSelectionText(null);
            UpdateAtlasOverview();
            UpdateAtlasEmptyState();
            SetAtlasStatus("Open a folder to build its project map.");
            return;
        }

        if (!force && _atlasGraph is not null && FileSystemPaths.Equals(_atlasProjectRoot, root)) return;
        if (!force && _atlasIndexInProgress && FileSystemPaths.Equals(_atlasProjectRoot, root)) return;
        _atlasIndexTask = IndexAtlasProjectAsync(root);
    }

    private async Task IndexAtlasProjectAsync(string root)
    {
        var generation = ++_atlasIndexGeneration;
        var restoreStartupState = _startupAtlasRoot is { Length: > 0 } && FileSystemPaths.Equals(root, _startupAtlasRoot);
        var previousSelectionId = _atlasSelectedNode?.Id;
        if (restoreStartupState && string.IsNullOrWhiteSpace(previousSelectionId))
            previousSelectionId = _startupAtlasSelectionId;
        var sameProject = FileSystemPaths.Equals(_atlasProjectRoot, root);
        if (!sameProject) ClearAtlasCodebaseMap();
        var previousExpansion = sameProject ? new HashSet<string>(_atlasExpanded, StringComparer.Ordinal) : null;
        if (previousExpansion is null && restoreStartupState && _startupAtlasExpanded.Count > 0)
            previousExpansion = new HashSet<string>(_startupAtlasExpanded, StringComparer.Ordinal);
        var previousLoadedFiles = sameProject ? CollectAtlasLoadedFiles() : [];
        _atlasIndexCancellation?.Cancel();
        _atlasIndexCancellation?.Dispose();
        _atlasIndexCancellation = new CancellationTokenSource();
        var cancellation = _atlasIndexCancellation;
        _atlasProjectRoot = root;
        SetAtlasIndexing(true);
        AtlasProjectName = AtlasProjectIndexer.AtlasLabelFor(root);
        AtlasProjectPath = root;
        AtlasIndexProgressText = "Reading folders and files...";
        _atlasStructureDirty = false;
        _atlasPendingPaths.Clear();
        ResetAtlasSymbolState();
        _atlasSymbolsRequested.Clear();
        _atlasSymbolFailures.Clear();
        _atlasRetryableSymbolFailures.Clear();
        RefreshAtlasExtensionIcons();
        SetAtlasStatus($"Indexing {Path.GetFileName(root)}...");
        BeginAtlasProgress($"Indexing {Path.GetFileName(root)}...");

        var completed = false;
        try
        {
            var rules = await Task.Run(() => SearchIgnoreRules.Load(root), cancellation.Token).ConfigureAwait(true);
            var progress = new Progress<AtlasIndexProgress>(ReportAtlasIndexProgress);
            var outcome = await AtlasProjectIndexer.IndexAsync(root, rules, AtlasIndexDefaults, cancellation.Token, progress).ConfigureAwait(true);
            if (generation != _atlasIndexGeneration || cancellation.IsCancellationRequested) return;

            var clearedRelationships = _atlasGraph?.RelationshipCount ?? 0;
            _atlasGraph = outcome.Graph;
            ResetAtlasRelationshipState();
            if (previousExpansion is null)
                ResetAtlasExpansion(outcome.Graph, root);
            else
                RestoreAtlasExpansion(outcome.Graph, root, previousExpansion);
            SetAtlasProjectEmpty(outcome.Graph.FileCount == 0 && outcome.Graph.FolderCount <= 1);
            if (_atlasView is not null)
            {
                _atlasView.SetGraph(_atlasGraph, AtlasIds.Directory(root));
                _atlasView.SetRelationshipFilter(CurrentRelationshipFilter);
                _atlasView.SetExpanded(_atlasExpanded);
            }

            if (restoreStartupState)
            {
                RestoreAtlasSavedCodebaseMap(outcome.Graph);
                ClearStartupAtlasRestore();
            }

            ApplyAtlasCodebaseMapToGraph(outcome.Graph);
            if (_atlasView is not null)
            {
                RestoreAtlasSelection(previousSelectionId);
                _atlasView.FitToView();
            }

            if (previousSelectionId is null || _atlasView?.SelectedNode is null)
                UpdateAtlasSelectionText(null);
            UpdateAtlasOverview();
            UpdateAtlasEmptyState();
            var relationshipNote = clearedRelationships > 0 ? " Relationship edges were cleared by the rebuild." : string.Empty;
            SetAtlasStatus(DescribeAtlasIndex(outcome.Summary) + relationshipNote);
            completed = true;
            RestoreAtlasLoadedSymbols(root, previousLoadedFiles);
            ApplyPendingAtlasActiveFileReveal();
            ApplyPendingAtlasRevealPath();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas project indexing failed", ex);
            if (generation == _atlasIndexGeneration)
            {
                SetAtlasStatus($"Atlas could not index this folder. {ex.Message}");
                completed = true;
            }
        }
        finally
        {
            if (generation == _atlasIndexGeneration)
            {
                SetAtlasIndexing(false);
                AtlasIndexProgressText = string.Empty;
            }

            EndAtlasProgress();
            if (generation == _atlasIndexGeneration && !completed)
                ResetAtlasStatus();
        }
    }

    private void ClearStartupAtlasRestore()
    {
        _startupAtlasRoot = null;
        _startupAtlasSelectionId = null;
        _startupAtlasExpanded.Clear();
        _startupAtlasMapEdges.Clear();
    }

    private bool RestoreAtlasSelection(string? id)
    {
        if (_atlasView is null) return false;
        if (AtlasStateGuard.FindNode(_atlasGraph, id) is not { } node) return false;

        ExpandAtlasAncestors(node);
        _atlasView.SetExpanded(_atlasExpanded);
        _atlasView.Select(id);
        return true;
    }

    private void RevalidateAtlasSelection()
    {
        if (_atlasView is null || _atlasSelectedNode is null) return;

        if (AtlasStateGuard.FindNode(_atlasGraph, _atlasSelectedNode.Id) is { } node)
        {
            UpdateAtlasSelectionText(node);
            return;
        }

        _atlasView.Select(null);
        UpdateAtlasSelectionText(null);
    }

    private void SetAtlasProjectEmpty(bool value)
    {
        if (_atlasProjectEmpty == value) return;
        _atlasProjectEmpty = value;
        OnPropertyChanged(nameof(AtlasEmptyStateTitle));
        OnPropertyChanged(nameof(AtlasEmptyStateDetail));
    }

    private void ResetAtlasExpansion(AtlasGraph graph, string root)
    {
        _atlasExpanded.Clear();
        _atlasExpanded.Add(AtlasIds.Directory(root));

        var expandEverything = graph.FileCount <= AtlasSmallProjectFileThreshold;
        foreach (var node in graph.Nodes.Values)
        {
            if (node.Kind != AtlasNodeKind.Folder) continue;
            if (expandEverything || node.Depth <= _atlasAutoExpandDepth)
                _atlasExpanded.Add(node.Id);
        }
    }

    private void RestoreAtlasExpansion(AtlasGraph graph, string root, IEnumerable<string> previous)
    {
        _atlasExpanded.Clear();
        _atlasExpanded.Add(AtlasIds.Directory(root));
        foreach (var id in previous)
            _atlasExpanded.Add(id);

        AtlasStateGuard.PruneMissing(graph, _atlasExpanded);
    }

    private List<string> CollectAtlasLoadedFiles()
    {
        var files = new List<string>();
        if (_atlasGraph is null) return files;

        foreach (var node in _atlasGraph.Nodes.Values)
        {
            if (node.Kind != AtlasNodeKind.File) continue;
            if (string.IsNullOrWhiteSpace(node.FullPath)) continue;
            if (!_atlasGraph.HasChildren(node.Id)) continue;
            files.Add(node.FullPath);
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    private void RestoreAtlasLoadedSymbols(string root, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;

        var queued = 0;
        foreach (var path in files)
        {
            if (!IsPathInsideDirectory(path, root)) continue;
            if (!File.Exists(path)) continue;
            _atlasSymbolRefreshQueue.Enqueue(path);
            queued++;
        }

        if (queued > 0)
            ArmAtlasSymbolRefresh();
    }

    private static string DescribeAtlasIndex(AtlasIndexSummary summary)
    {
        var parts = new List<string>
        {
            $"{summary.Files} files",
            $"{summary.Folders} folders",
            $"indexed in {summary.Elapsed.TotalMilliseconds:0} ms"
        };
        var skipped = summary.SkippedFiles + summary.SkippedDirectories;
        if (skipped > 0) parts.Add($"{skipped} ignored entries skipped");
        if (summary.Truncated) parts.Add("the map was truncated to keep Kodo responsive");
        return string.Join(" - ", parts);
    }

    private void AtlasView_OnNodeActivated(AtlasNode node)
    {
        switch (node.Kind)
        {
            case AtlasNodeKind.Folder:
                ToggleAtlasExpansion(node.Id);
                break;
            case AtlasNodeKind.File:
                NavigateToAtlasFile(node);
                break;
            case AtlasNodeKind.Symbol:
                NavigateToAtlasSymbol(node);
                break;
        }
    }

    private void AtlasView_OnExpandRequested(AtlasNode node)
    {
        if (node.Kind == AtlasNodeKind.Folder)
        {
            ToggleAtlasExpansion(node.Id);
            return;
        }

        if (node.Kind == AtlasNodeKind.File)
            _ = LoadAtlasSymbolsAsync(node, allowRetry: true);
    }

    private void AtlasView_OnSelectionChanged(AtlasNode? node)
    {
        UpdateAtlasSelectionText(node);
        if (!IsAtlasBusy) ResetAtlasStatus();
    }

    private void ToggleAtlasExpansion(string id)
    {
        if (_atlasView is null || _atlasProjectRoot is null) return;

        var rootId = AtlasIds.Directory(_atlasProjectRoot);
        if (string.Equals(id, rootId, StringComparison.Ordinal)) return;
        if (!_atlasExpanded.Add(id))
            _atlasExpanded.Remove(id);

        _atlasView.SetExpanded(_atlasExpanded);
        _atlasView.Select(id);
    }

    private void NavigateToAtlasFile(AtlasNode node)
    {
        var path = node.FullPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            SetAtlasStatus($"'{node.Label}' is no longer on disk. Refreshing the map.");
            if (!string.IsNullOrWhiteSpace(path))
                NotifyAtlasPathChanged(path, WatcherChangeTypes.Deleted, null);
            return;
        }

        _ = OpenFileFromPathAsync(path);
    }

    private void NavigateToAtlasSymbol(AtlasNode node)
    {
        if (_atlasGraph is null) return;

        var fileId = FindAtlasContainingFile(node);
        if (fileId is null || !_atlasGraph.TryGetNode(fileId, out var fileNode) || string.IsNullOrWhiteSpace(fileNode.FullPath))
        {
            SetAtlasStatus("This symbol is no longer part of the map. Expand its file again to reload symbols.");
            return;
        }

        if (!File.Exists(fileNode.FullPath))
        {
            SetAtlasStatus($"'{fileNode.Label}' is no longer on disk. Refreshing the map.");
            NotifyAtlasPathChanged(fileNode.FullPath, WatcherChangeTypes.Deleted, null);
            return;
        }

        _ = OpenAtlasSymbolAsync(fileNode.FullPath, node);
    }

    private async Task OpenAtlasSymbolAsync(string filePath, AtlasNode symbol)
    {
        var pane = _activeEditorPane;
        await OpenFileFromPathAsync(filePath, pane);

        var editor = GetEditorForPane(ResolveEditorPaneForOpen(pane));
        var document = editor?.Document;
        if (document is null)
        {
            SetAtlasStatus($"'{Path.GetFileName(filePath)}' could not be shown in the editor.");
            return;
        }

        var encoding = GetLspClientForFile(filePath, "textDocument/documentSymbol")?.PositionEncoding ?? "utf-16";
        if (TryOffsetFromLspPosition(document, symbol.Line, symbol.Character, encoding, out var offset))
        {
            editor!.TextArea.Caret.Offset = offset;
        }
        else
        {
            editor!.TextArea.Caret.Offset = Math.Clamp(
                LspPath.OffsetFromLspPosition(document, symbol.Line, symbol.Character, encoding),
                0,
                document.TextLength);
            SetAtlasStatus($"'{symbol.Label}' is not at the position Atlas recorded. Expand its file again to read fresh symbols.");
        }

        editor.TextArea.Caret.BringCaretToView();
        editor.Focus();
    }

    private string? FindAtlasContainingFile(AtlasNode node)
    {
        if (_atlasGraph is null) return null;

        var current = node;
        for (var guard = 0; guard < 32; guard++)
        {
            if (current.Kind == AtlasNodeKind.File) return current.Id;
            if (string.IsNullOrEmpty(current.ParentId)) return null;
            if (!_atlasGraph.TryGetNode(current.ParentId, out var parent)) return null;
            current = parent;
        }

        return null;
    }

    private async Task LoadAtlasSymbolsAsync(AtlasNode node, bool expandInGraph = true, bool allowRetry = false)
    {
        if (_atlasGraph is null || _atlasView is null) return;
        if (string.IsNullOrWhiteSpace(node.FullPath)) return;

        if (_atlasGraph.GetChildren(node.Id).Count > 0)
        {
            if (expandInGraph)
                ToggleAtlasExpansion(node.Id);
            RefreshAtlasSymbolList(node);
            return;
        }

        if (_atlasSymbolsRequested.Contains(node.Id) &&
            !(allowRetry && _atlasRetryableSymbolFailures.Contains(node.Id)))
        {
            SetAtlasStatus($"No symbols for {node.Label}: {AtlasSymbolFailureText(node.Id)}.");
            RefreshAtlasSymbolList(node);
            return;
        }

        if (!File.Exists(node.FullPath))
        {
            SetAtlasStatus($"'{node.Label}' is no longer on disk. Refreshing the map.");
            NotifyAtlasPathChanged(node.FullPath, WatcherChangeTypes.Deleted, null);
            return;
        }

        if (_atlasSymbolRequests.IsInFlight(node.Id, out _))
        {
            SetAtlasStatus($"Still reading symbols for {node.Label}...");
            return;
        }

        _atlasSymbolCancellation?.Cancel();
        _atlasSymbolCancellation?.Dispose();
        _atlasSymbolCancellation = new CancellationTokenSource();
        var cancellation = _atlasSymbolCancellation;
        var fileId = node.Id;
        var filePath = node.FullPath;
        var generation = _atlasIndexGeneration;
        var revision = _atlasSymbolRequests.Begin(fileId);
        SetAtlasStatus($"Reading symbols for {node.Label}...");
        BeginAtlasProgress($"Reading symbols for {node.Label}...");

        try
        {
            var result = await FetchAtlasSymbolsAsync(filePath, cancellation.Token, value => SetAtlasProgress(value)).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested) return;
            if (generation != _atlasIndexGeneration) return;
            if (!_atlasSymbolRequests.IsCurrent(fileId, revision)) return;
            if (AtlasStateGuard.FindNode(_atlasGraph, fileId) is null) return;

            if (result.Symbols is null || result.Symbols.Count == 0)
            {
                var reason = result.Failure ?? "nothing was reported for this file";
                _atlasSymbolRequests.Forget(fileId);
                _atlasSymbolsRequested.Add(fileId);
                RecordAtlasSymbolFailure(fileId, reason, result.Retryable);
                if (!result.Retryable)
                    _atlasView.SetSymbolsUnavailable(fileId);
                RefreshAtlasSymbolList(node);
                var recovery = result.Retryable
                    ? "Click the dot beside it to try again."
                    : "Edit the file or rebuild the map to try again.";
                SetAtlasStatus($"No symbols for {node.Label}: {reason}. {recovery}");
                return;
            }

            _atlasSymbolsRequested.Remove(fileId);
            _atlasSymbolRequests.Forget(fileId);
            ClearAtlasSymbolFailure(fileId);
            var added = AddAtlasSymbols(fileId, filePath, result.Symbols, result.Provenance, node.Depth + 1);
            if (expandInGraph)
            {
                _atlasExpanded.Add(fileId);
                _atlasView.SetExpanded(_atlasExpanded);
            }

            _atlasView.RefreshLayout();
            UpdateAtlasOverview();
            RefreshAtlasSymbolList(_atlasSelectedNode);
            SetAtlasStatus($"{added} symbols for {node.Label} from the {AtlasSymbolSourceName(result.Provenance)}.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas symbol load failed for '{node.FullPath}'", ex);
            if (generation != _atlasIndexGeneration) return;
            _atlasSymbolsRequested.Add(node.Id);
            RecordAtlasSymbolFailure(node.Id, "the symbol request failed", retryable: true);
            RefreshAtlasSymbolList(node);
            SetAtlasStatus($"Symbols for {node.Label} could not be read.");
        }
        finally
        {
            _atlasSymbolRequests.Complete(fileId, revision);
            EndAtlasProgress();
        }
    }

    private void RecordAtlasSymbolFailure(string fileId, string reason, bool retryable)
    {
        _atlasSymbolFailures[fileId] = reason;
        if (retryable)
            _atlasRetryableSymbolFailures.Add(fileId);
        else
            _atlasRetryableSymbolFailures.Remove(fileId);
    }

    private void ClearAtlasSymbolFailure(string fileId)
    {
        _atlasSymbolFailures.Remove(fileId);
        _atlasRetryableSymbolFailures.Remove(fileId);
    }

    private void MarkAtlasSymbolsStale(string fileId)
    {
        if (!_atlasSymbolsRequested.Remove(fileId)) return;

        _atlasSymbolRequests.Forget(fileId);
        ClearAtlasSymbolFailure(fileId);
        _atlasView?.ClearSymbolsUnavailable(fileId);
    }

    private string AtlasSymbolFailureText(string fileId) =>
        _atlasSymbolFailures.TryGetValue(fileId, out var reason)
            ? reason
            : "nothing was reported for this file";

    private int AddAtlasSymbols(
        string parentId,
        string filePath,
        IReadOnlyList<AtlasParsedSymbol> symbols,
        AtlasProvenance provenance,
        int depth)
    {
        if (_atlasGraph is null) return 0;
        if (!_atlasGraph.TryGetNode(parentId, out _)) return 0;

        return AddAtlasSymbolNodes(parentId, filePath, symbols, string.Empty, provenance, depth);
    }

    private int AddAtlasSymbolNodes(
        string parentId,
        string filePath,
        IReadOnlyList<AtlasParsedSymbol> symbols,
        string prefix,
        AtlasProvenance provenance,
        int depth)
    {
        if (_atlasGraph is null) return 0;

        var added = 0;
        for (var index = 0; index < symbols.Count; index++)
        {
            var symbol = symbols[index];
            var symbolPath = prefix.Length == 0
                ? $"{index}:{symbol.Name}"
                : $"{prefix}/{index}:{symbol.Name}";
            var id = AtlasIds.Symbol(filePath, symbolPath);
            _atlasGraph.UpsertNode(new AtlasNode(
                id,
                AtlasNodeKind.Symbol,
                symbol.Name,
                filePath,
                parentId,
                depth,
                SymbolKind: symbol.Kind,
                Line: symbol.SelectionRange.StartLine,
                Character: symbol.SelectionRange.StartCharacter,
                EndLine: symbol.Range.EndLine,
                EndCharacter: symbol.Range.EndCharacter,
                Provenance: provenance));
            added++;

            if (symbol.Children.Count > 0)
                added += AddAtlasSymbolNodes(id, filePath, symbol.Children, symbolPath, provenance, depth + 1);
        }

        return added;
    }

    private async Task<AtlasSymbolResult> FetchAtlasSymbolsAsync(
        string filePath,
        CancellationToken cancellationToken,
        Action<double>? report = null,
        bool allowLanguageServer = true)
    {
        report?.Invoke(10);
        var analyzed = await TryAnalyzeAtlasSymbolsAsync(filePath, cancellationToken).ConfigureAwait(true);
        if (analyzed.Symbols is { Count: > 0 } || !allowLanguageServer)
        {
            report?.Invoke(100);
            return analyzed;
        }

        report?.Invoke(50);
        var languageServer = await FetchAtlasLanguageServerSymbolsAsync(filePath, cancellationToken).ConfigureAwait(true);
        report?.Invoke(100);
        if (languageServer.Symbols is { Count: > 0 }) return languageServer;

        return analyzed.Failure is not null
            ? analyzed with { Retryable = analyzed.Retryable || languageServer.Retryable }
            : languageServer;
    }

    private async Task<AtlasSymbolResult> TryAnalyzeAtlasSymbolsAsync(string filePath, CancellationToken cancellationToken)
    {
        var rules = GetLanguageExtension(filePath)?.LangRules;
        if (rules is null || !rules.HasSymbolAnalyzer)
            return new AtlasSymbolResult(null, null, AtlasProvenance.Analyzer);

        string text;
        try
        {
            if (new FileInfo(filePath).Length > MaximumAtlasSymbolFileLength)
                return new AtlasSymbolResult(null, "the file is too large to analyze symbols for", AtlasProvenance.Analyzer);
            text = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas could not read '{filePath}' for symbol analysis", ex);
            return new AtlasSymbolResult(null, "the file could not be read", AtlasProvenance.Analyzer, Retryable: true);
        }

        var encoding = (LspEnabled ? GetLspClientForFile(filePath, "textDocument/documentSymbol")?.PositionEncoding : null) ?? "utf-16";
        try
        {
            var symbols = await Task.Run(
                () => AtlasSymbolParser.FromAnalyzer(
                    rules.AnalyzeSymbols(text),
                    offset => LspPath.OffsetToLspPosition(text, offset, encoding),
                    text.Length),
                cancellationToken).ConfigureAwait(true);
            return symbols.Count == 0
                ? new AtlasSymbolResult(null, "the syntax analyzer found no symbols", AtlasProvenance.Analyzer)
                : new AtlasSymbolResult(symbols, null, AtlasProvenance.Analyzer);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas symbol analysis failed for '{filePath}'", ex);
            return new AtlasSymbolResult(null, "the syntax analyzer failed", AtlasProvenance.Analyzer, Retryable: true);
        }
    }

    private async Task<AtlasSymbolResult> FetchAtlasLanguageServerSymbolsAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!LspEnabled)
            return new AtlasSymbolResult(null, "language services are disabled", AtlasProvenance.LanguageServer, Retryable: true);

        var client = GetLspClientForFile(filePath, "textDocument/documentSymbol");
        if (client is null)
            return new AtlasSymbolResult(
                null,
                "no language server is running for this file type",
                AtlasProvenance.LanguageServer,
                Retryable: true);

        var wasOpen = IsLspDocumentOpen(filePath);
        try
        {
            if (!wasOpen)
            {
                if (new FileInfo(filePath).Length > MaximumAtlasSymbolFileLength)
                    return new AtlasSymbolResult(null, "the file is too large to read symbols for", AtlasProvenance.LanguageServer);

                var text = await GetLspTargetTextAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (text is null)
                    return new AtlasSymbolResult(null, "the file could not be read", AtlasProvenance.LanguageServer, Retryable: true);
                using var openTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                openTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                await LspNotifyDidOpenAsync(filePath, text, openTimeout.Token).ConfigureAwait(false);
            }

            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["textDocument"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["uri"] = FilePathToUri(filePath) }
            };

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var response = await client.SendRequestAsync("textDocument/documentSymbol", parameters, timeout.Token).ConfigureAwait(false);
            if (response is null || response.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return new AtlasSymbolResult(null, "the language server returned no symbols", AtlasProvenance.LanguageServer);

            var symbols = AtlasSymbolParser.Parse(response.Value);
            return symbols.Count == 0
                ? new AtlasSymbolResult(null, "the language server returned no symbols", AtlasProvenance.LanguageServer)
                : new AtlasSymbolResult(symbols, null, AtlasProvenance.LanguageServer);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas could not read symbols for '{filePath}'", ex);
            return new AtlasSymbolResult(
                null,
                "the language server request did not complete",
                AtlasProvenance.LanguageServer,
                Retryable: true);
        }
        finally
        {
            if (!wasOpen)
            {
                try { await LspNotifyDidCloseAsync(filePath).ConfigureAwait(false); }
                catch (Exception ex) { KodoDiagnostics.LogDebug("Atlas could not close its temporary language server document", ex); }
            }
        }
    }

    private void InvalidateAtlasProject()
    {
        _atlasIndexGeneration++;
        _atlasIndexCancellation?.Cancel();
        ResetAtlasSymbolState();
        _atlasGraph = null;
        _atlasProjectRoot = null;
        ResetAtlasRelationshipState();
        ClearAtlasCodebaseMap();
        AtlasProjectName = string.Empty;
        AtlasProjectPath = string.Empty;
        SetAtlasIndexing(false);
        AtlasIndexProgressText = string.Empty;
        _atlasStructureDirty = false;
        _atlasStructureRefreshQueued = false;
        _atlasPendingPaths.Clear();
        _atlasPendingRevealPath = null;
        _atlasExpanded.Clear();
        _atlasSymbolsRequested.Clear();
        _atlasSymbolFailures.Clear();
        _atlasRetryableSymbolFailures.Clear();
        _atlasView?.SetGraph(null, null);
        SetAtlasProjectEmpty(false);
        UpdateAtlasSelectionText(null);
        UpdateAtlasOverview();
        UpdateAtlasEmptyState();
        SetAtlasStatus("Open a folder to build its project map.");

        if (!string.IsNullOrWhiteSpace(_currentFolderPath) && IsAtlasPageVisible)
            UpdateAtlasProject(force: true);
    }

    private void NotifyAtlasPathChanged(string fullPath, WatcherChangeTypes changeType, string? oldFullPath)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => NotifyAtlasPathChanged(fullPath, changeType, oldFullPath));
            return;
        }

        if (!_atlasPageInitialized || _atlasGraph is null || _atlasProjectRoot is null) return;
        if (!IsPathInsideDirectory(fullPath, _atlasProjectRoot)) return;

        if (changeType == WatcherChangeTypes.Changed)
        {
            InvalidateAtlasRelationships(fullPath, removeRelationships: false);
            var fileId = AtlasIds.File(fullPath);
            if (_atlasSymbolsRequested.Contains(fileId))
            {
                MarkAtlasSymbolsStale(fileId);
                return;
            }

            var inFlight = _atlasSymbolRequests.IsInFlight(fileId, out _);
            if (_atlasSymbolRefreshQueue.EnqueueIfLoaded(_atlasGraph, fullPath, inFlight))
                ArmAtlasSymbolRefresh();
            return;
        }

        if (changeType is not (WatcherChangeTypes.Created or WatcherChangeTypes.Deleted or WatcherChangeTypes.Renamed)) return;

        var removeRelationships = changeType is WatcherChangeTypes.Deleted or WatcherChangeTypes.Renamed;
        InvalidateAtlasRelationships(fullPath, removeRelationships);
        if (!string.IsNullOrWhiteSpace(oldFullPath)) InvalidateAtlasRelationships(oldFullPath, removeRelationships: true);

        _atlasPendingPaths.Add(fullPath);
        if (!string.IsNullOrWhiteSpace(oldFullPath) && IsPathInsideDirectory(oldFullPath, _atlasProjectRoot))
            _atlasPendingPaths.Add(oldFullPath);

        if (_atlasPendingPaths.Count > MaximumQueuedAtlasPaths)
        {
            _atlasPendingPaths.Clear();
            _atlasStructureDirty = true;
        }

        ArmAtlasStructureRefresh();
    }

    private void ArmAtlasStructureRefresh()
    {
        _atlasRefreshTimer ??= CreateAtlasRefreshTimer();
        _atlasRefreshTimer.Stop();
        _atlasRefreshTimer.Start();
    }

    private void ArmAtlasSymbolRefresh()
    {
        _atlasSymbolRefreshTimer ??= CreateAtlasSymbolRefreshTimer();
        _atlasSymbolRefreshTimer.Stop();
        _atlasSymbolRefreshTimer.Start();
    }

    private DispatcherTimer CreateAtlasSymbolRefreshTimer()
    {
        var timer = new DispatcherTimer { Interval = AtlasSymbolRefreshDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _ = ApplyAtlasSymbolChangesAsync();
        };
        return timer;
    }

    private async Task ApplyAtlasSymbolChangesAsync()
    {
        if (_atlasSymbolRefreshRunning)
        {
            _atlasSymbolRefreshQueued = true;
            return;
        }

        if (_atlasGraph is null || _atlasView is null || string.IsNullOrWhiteSpace(_atlasProjectRoot))
        {
            _atlasSymbolRefreshQueue.Clear();
            return;
        }

        _atlasSymbolRefreshRunning = true;
        try
        {
            var generation = _atlasIndexGeneration;
            var overflowed = _atlasSymbolRefreshQueue.TakeOverflowed();
            var batch = _atlasSymbolRefreshQueue.TakeBatch(MaximumAtlasSymbolRefreshesPerBatch);
            var refreshed = 0;
            foreach (var path in batch)
            {
                if (generation != _atlasIndexGeneration || _atlasGraph is null) return;
                if (AtlasStateGuard.FindNode(_atlasGraph, AtlasIds.File(path)) is not { } file) continue;
                if (!File.Exists(path)) continue;

                await ReloadAtlasSymbolsAsync(file).ConfigureAwait(true);
                refreshed++;
            }

            if (generation != _atlasIndexGeneration || _atlasGraph is null || _atlasView is null) return;

            AtlasStateGuard.PruneMissing(_atlasGraph, _atlasExpanded);
            _atlasView.RefreshLayout();
            UpdateAtlasOverview();
            UpdateAtlasEmptyState();
            RevalidateAtlasSelection();

            if (refreshed > 0)
            {
                var files = refreshed == 1 ? "1 file" : $"{refreshed} files";
                var note = overflowed ? " Some files were skipped; expand them to load their symbols again." : string.Empty;
                SetAtlasStatus($"Refreshed symbols for {files}.{note}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas symbol refresh failed", ex);
        }
        finally
        {
            _atlasSymbolRefreshRunning = false;
            if (_atlasSymbolRefreshQueued || _atlasSymbolRefreshQueue.Count > 0)
            {
                _atlasSymbolRefreshQueued = false;
                if (_atlasGraph is not null && _atlasView is not null)
                    ArmAtlasSymbolRefresh();
                else
                    _atlasSymbolRefreshQueue.Clear();
            }
        }
    }

    private async Task ReloadAtlasSymbolsAsync(AtlasNode node)
    {
        if (_atlasGraph is null || string.IsNullOrWhiteSpace(node.FullPath)) return;

        if (_atlasSymbolRequests.IsInFlight(node.Id, out _))
        {
            _atlasSymbolRefreshQueue.Enqueue(node.FullPath);
            return;
        }

        var fileId = node.Id;
        var filePath = node.FullPath!;
        var generation = _atlasIndexGeneration;
        _atlasSymbolCancellation?.Cancel();
        _atlasSymbolCancellation?.Dispose();
        _atlasSymbolCancellation = new CancellationTokenSource();
        var cancellation = _atlasSymbolCancellation;
        var revision = _atlasSymbolRequests.Begin(fileId);
        try
        {
            var result = await FetchAtlasSymbolsAsync(filePath, cancellation.Token).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested || generation != _atlasIndexGeneration) return;
            if (!_atlasSymbolRequests.IsCurrent(fileId, revision)) return;
            if (_atlasGraph is null || AtlasStateGuard.FindNode(_atlasGraph, fileId) is not { } fileNode) return;

            if (result.Symbols is null || result.Symbols.Count == 0)
            {
                if (!_atlasGraph.HasChildren(fileId))
                {
                    _atlasSymbolRequests.Forget(fileId);
                    _atlasSymbolsRequested.Add(fileId);
                    RecordAtlasSymbolFailure(fileId, result.Failure ?? "nothing was reported for this file", result.Retryable);
                    if (!result.Retryable)
                        _atlasView?.SetSymbolsUnavailable(fileId);
                    RefreshAtlasSymbolList(fileNode);
                }

                return;
            }

            _atlasSymbolsRequested.Remove(fileId);
            _atlasSymbolRequests.Forget(fileId);
            ClearAtlasSymbolFailure(fileId);
            var existingIds = CollectAtlasSymbolNodeIds(fileId);
            AddAtlasSymbols(fileId, filePath, result.Symbols, result.Provenance, fileNode.Depth + 1);
            var currentIds = CollectAtlasSymbolNodeIds(fileId);
            foreach (var id in existingIds)
                if (!currentIds.Contains(id))
                    _atlasGraph.RemoveSubtree(id);

            _atlasView?.RefreshLayout();
            UpdateAtlasOverview();
            RefreshAtlasSymbolList(_atlasSelectedNode);
            SetAtlasStatus($"Refreshed symbols for {node.Label}.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas symbol refresh failed for '{filePath}'", ex);
        }
        finally
        {
            _atlasSymbolRequests.Complete(fileId, revision);
        }
    }

    private HashSet<string> CollectAtlasSymbolNodeIds(string fileId)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (_atlasGraph is null) return ids;

        void Visit(string parentId)
        {
            foreach (var child in _atlasGraph.GetChildren(parentId))
            {
                if (child.Kind != AtlasNodeKind.Symbol) continue;
                ids.Add(child.Id);
                Visit(child.Id);
            }
        }

        Visit(fileId);
        return ids;
    }

    private void ResetAtlasSymbolState()
    {
        _atlasSymbolCancellation?.Cancel();
        _atlasSymbolRequests.Clear();
        _atlasSymbolRefreshQueue.Clear();
        _atlasSymbolRefreshQueued = false;
        _atlasSymbolRefreshTimer?.Stop();
    }

    private DispatcherTimer CreateAtlasRefreshTimer()
    {
        var timer = new DispatcherTimer { Interval = AtlasRefreshDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _ = ApplyAtlasStructureChangesAsync();
        };
        return timer;
    }

    private async Task ApplyAtlasStructureChangesAsync()
    {
        if (_atlasStructureRefreshRunning)
        {
            _atlasStructureRefreshQueued = true;
            return;
        }

        _atlasStructureRefreshRunning = true;
        try
        {
            await RefreshAtlasStructureAsync();
        }
        finally
        {
            _atlasStructureRefreshRunning = false;
            if (_atlasGraph is null || _atlasView is null)
            {
                _atlasStructureRefreshQueued = false;
                _atlasPendingPaths.Clear();
            }
            else if (_atlasStructureRefreshQueued || _atlasPendingPaths.Count > 0)
            {
                _atlasStructureRefreshQueued = false;
                ArmAtlasStructureRefresh();
            }
        }
    }

    private async Task RefreshAtlasStructureAsync()
    {
        if (_atlasGraph is null || _atlasView is null || string.IsNullOrWhiteSpace(_atlasProjectRoot)) return;

        var root = _atlasProjectRoot;
        var knownDirectories = new HashSet<string>(FileSystemPaths.Comparer);
        if (_atlasGraph is not null)
            foreach (var node in _atlasGraph.Nodes.Values)
                if (node.Kind == AtlasNodeKind.Folder && !string.IsNullOrEmpty(node.FullPath))
                    knownDirectories.Add(node.FullPath);

        var seeds = new HashSet<string>(FileSystemPaths.Comparer);
        if (_atlasStructureDirty)
        {
            seeds.Add(root);
            _atlasStructureDirty = false;
        }
        else
        {
            foreach (var path in _atlasPendingPaths)
            {
                var directory = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(directory) || !IsPathInsideDirectory(directory, root)) continue;
                var ancestor = FindNearestAtlasDirectory(directory, root);
                if (ancestor is null || string.IsNullOrEmpty(ancestor.FullPath))
                {
                    seeds.Add(root);
                    continue;
                }

                seeds.Add(ancestor.FullPath);
            }
        }

        _atlasPendingPaths.Clear();
        if (seeds.Count == 0) return;

        var generation = _atlasIndexGeneration;
        try
        {
            var rules = await Task.Run(() => SearchIgnoreRules.Load(root)).ConfigureAwait(true);
            var listings = await AtlasProjectIndexer
                .ReadSubtreesAsync(seeds, knownDirectories, rules, AtlasIndexDefaults, MaximumAtlasIncrementalDirectories, CancellationToken.None)
                .ConfigureAwait(true);
            if (generation != _atlasIndexGeneration || _atlasGraph is null) return;

            if (listings is null)
            {
                _atlasIndexTask = IndexAtlasProjectAsync(root);
                return;
            }

            var added = 0;
            var removed = 0;
            foreach (var listing in listings)
            {
                var directoryId = AtlasIds.Directory(listing.DirectoryPath);
                if (!_atlasGraph.TryGetNode(directoryId, out var directoryNode)) continue;
                var update = AtlasProjectIndexer.ApplyListing(_atlasGraph, listing, directoryId, directoryNode.Depth + 1);
                added += update.Added;
                removed += update.Removed;
            }

            foreach (var fileId in _atlasSymbolsRequested.ToArray())
            {
                if (_atlasGraph.TryGetNode(fileId, out _)) continue;
                _atlasSymbolsRequested.Remove(fileId);
                ClearAtlasSymbolFailure(fileId);
            }

            PruneAtlasCodebaseMap();
            _atlasView.RefreshLayout();
            UpdateAtlasOverview();
            UpdateAtlasEmptyState();
            if (added > 0 || removed > 0)
                SetAtlasStatus($"Map updated: {added} nodes added, {removed} removed.");

            AtlasStateGuard.PruneMissing(_atlasGraph, _atlasExpanded);
            _atlasReferenceResults.Clear();
            _atlasCallResults.Clear();
            _atlasRelationshipSymbols.Clear();
            RefreshAtlasRelationshipRows();
            OnPropertyChanged(nameof(HasAtlasRelationships));
            RevalidateAtlasSelection();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas incremental refresh failed", ex);
        }
    }

    private AtlasNode? FindNearestAtlasDirectory(string path, string root)
    {
        if (_atlasGraph is null) return null;

        var current = path;
        for (var guard = 0; guard < 64; guard++)
        {
            if (string.IsNullOrEmpty(current) || !IsPathInsideDirectory(current, root)) break;
            if (_atlasGraph.TryGetNode(AtlasIds.Directory(current), out var node) && node.Kind == AtlasNodeKind.Folder)
                return node;

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal)) break;
            current = parent;
        }

        return _atlasGraph.TryGetNode(AtlasIds.Directory(root), out var rootNode) ? rootNode : null;
    }

    private void UpdateAtlasSelectionText(AtlasNode? node)
    {
        _atlasSelectedNode = node;
        if (node is null)
        {
            IsAtlasSelectionVisible = false;
            IsAtlasSelectionOpenable = false;
            AtlasSelectionTitle = string.Empty;
            AtlasSelectionSubtitle = string.Empty;
            AtlasSelectionDetail = string.Empty;
            RefreshAtlasSymbolList(null);
            UpdateAtlasRelationshipSelection(null);
            return;
        }

        IsAtlasSelectionVisible = true;
        IsAtlasSelectionOpenable = node.Kind is AtlasNodeKind.File or AtlasNodeKind.Symbol;
        AtlasSelectionTitle = node.Label;
        var relative = RelativeAtlasPath(node.FullPath);
        AtlasSelectionSubtitle = node.Kind switch
        {
            AtlasNodeKind.Folder => string.IsNullOrEmpty(relative) ? "Folder" : relative,
            AtlasNodeKind.File => string.IsNullOrEmpty(relative) ? "File" : relative,
            _ => $"{AtlasSymbolKinds.Label(node.SymbolKind)} - {relative}"
        };

        AtlasSelectionDetail = node.Kind switch
        {
            AtlasNodeKind.Symbol =>
                $"Line {node.Line + 1}, column {node.Character + 1}. Detected by the {AtlasSymbolSourceName(node.Provenance)}.",
            _ => DescribeAtlasContainer(node)
        };

        RefreshAtlasSymbolList(node);
        UpdateAtlasRelationshipSelection(node);
    }

    private void RefreshAtlasSymbolList(AtlasNode? node)
    {
        AtlasSymbolList.Clear();

        if (node is null || node.Kind != AtlasNodeKind.File || _atlasGraph is null)
        {
            IsAtlasSymbolListVisible = false;
            IsAtlasSymbolListCountVisible = false;
            AtlasSymbolListStatus = string.Empty;
            AtlasSymbolListCount = string.Empty;
            return;
        }

        IsAtlasSymbolListVisible = true;
        var symbols = _atlasGraph.GetChildren(node.Id).Where(child => child.Kind == AtlasNodeKind.Symbol).ToList();
        if (symbols.Count > 0)
        {
            var shown = symbols.Take(MaximumAtlasSidebarSymbols).ToList();
            foreach (var symbol in shown)
            {
                var kind = AtlasSymbolKinds.Label(symbol.SymbolKind);
                AtlasSymbolList.Add(new AtlasSidebarSymbol(
                    symbol.Label,
                    kind,
                    AtlasSymbolKinds.Icon(symbol.SymbolKind),
                    $"{kind} at line {symbol.Line + 1}",
                    symbol.Id));
            }

            var source = AtlasSymbolSourceName(symbols[0].Provenance);
            IsAtlasSymbolListCountVisible = true;
            AtlasSymbolListCount = symbols.Count.ToString("N0");
            AtlasSymbolListStatus = symbols.Count > shown.Count
                ? $"Showing {shown.Count:N0} of {symbols.Count:N0} symbols from the {source}."
                : $"From the {source}.";
            return;
        }

        IsAtlasSymbolListCountVisible = false;
        AtlasSymbolListCount = string.Empty;

        if (_atlasSymbolsRequested.Contains(node.Id))
        {
            var failure = AtlasSymbolFailureText(node.Id);
            AtlasSymbolListStatus = _atlasRetryableSymbolFailures.Contains(node.Id)
                ? $"No symbols are available: {failure}. Expand the file to try again."
                : $"No symbols are available: {failure}. Edit the file or rebuild the map to try again.";
            return;
        }

        AtlasSymbolListStatus = "Loading symbols...";
        _ = LoadAtlasSymbolsAsync(node, expandInGraph: false);
    }

    private void AtlasSidebarSymbol_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<AtlasSidebarSymbol>(sender) is not { } row) return;
        if (_atlasGraph is null || !_atlasGraph.TryGetNode(row.NodeId, out var node)) return;

        NavigateToAtlasSymbol(node);
    }

    private string DescribeAtlasContainer(AtlasNode node)
    {
        if (_atlasGraph is null) return node.Kind == AtlasNodeKind.Folder ? "Folder" : "File";

        var children = _atlasGraph.GetChildren(node.Id);
        var folders = children.Count(child => child.Kind == AtlasNodeKind.Folder);
        var files = children.Count(child => child.Kind == AtlasNodeKind.File);
        var symbols = children.Count(child => child.Kind == AtlasNodeKind.Symbol);

        var parts = new List<string>();
        if (folders > 0) parts.Add($"{folders} {(folders == 1 ? "folder" : "folders")}");
        if (files > 0) parts.Add($"{files} {(files == 1 ? "file" : "files")}");
        if (symbols > 0) parts.Add($"{symbols} {(symbols == 1 ? "symbol" : "symbols")}");
        var summary = parts.Count == 0 ? "Nothing inside this folder" : string.Join(", ", parts);

        if (node.Kind == AtlasNodeKind.Folder)
            return $"{summary}. Structure inferred from the folder layout.";

        if (symbols > 0)
        {
            var provenance = children.First(child => child.Kind == AtlasNodeKind.Symbol).Provenance;
            return $"{summary}. Detected by the {AtlasSymbolSourceName(provenance)}.";
        }

        return $"{summary}. Click the dot to load its symbols.";
    }

    private string RelativeAtlasPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(_atlasProjectRoot)) return string.Empty;
        try
        {
            return Path.GetRelativePath(_atlasProjectRoot, fullPath);
        }
        catch
        {
            return fullPath;
        }
    }

    private void SetAtlasStatus(string text)
    {
        if (!string.Equals(_atlasStatusText, text, StringComparison.Ordinal))
        {
            _atlasStatusText = text;
            OnPropertyChanged(nameof(AtlasStatusText));
        }

        if (string.Equals(text, DescribeAtlasContents(), StringComparison.Ordinal))
        {
            _atlasStatusClearTimer?.Stop();
            return;
        }

        _atlasStatusClearTimer ??= CreateAtlasStatusClearTimer();
        _atlasStatusClearTimer.Stop();
        _atlasStatusClearTimer.Start();
    }

    private DispatcherTimer CreateAtlasStatusClearTimer()
    {
        var timer = new DispatcherTimer { Interval = AtlasStatusClearDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (IsAtlasBusy)
            {
                timer.Start();
                return;
            }

            ResetAtlasStatus();
        };
        return timer;
    }

    private void ResetAtlasStatus()
    {
        _atlasStatusClearTimer?.Stop();
        var text = DescribeAtlasContents();
        if (string.Equals(_atlasStatusText, text, StringComparison.Ordinal)) return;
        _atlasStatusText = text;
        OnPropertyChanged(nameof(AtlasStatusText));
    }

    private async void AtlasRefreshButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath))
        {
            SetAtlasStatus("Open a folder to build its project map.");
            return;
        }

        if (ConfirmAtlasRebuild &&
            !await ShowConfirmationDialogAsync(
                "Rebuild the Atlas map",
                "Kodo reads the folder again and rebuilds the map. Symbols load again as you expand files.",
                "Rebuild",
                "Cancel"))
            return;

        RecordPassiveAction("cmd.atlas-rebuild");
        UpdateAtlasProject(force: true);
    }

    private void AtlasFitButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-fit-map");
        _atlasView?.FitToView();
    }

    private void AtlasZoomInButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-zoom-in");
        _atlasView?.ZoomIn();
    }

    private void AtlasZoomOutButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-zoom-out");
        _atlasView?.ZoomOut();
    }

    private void AtlasView_OnPointerPressedForContextMenu(object? sender, PointerPressedEventArgs e)
    {
        if (_atlasView is null) return;
        if (!e.GetCurrentPoint(_atlasView).Properties.IsRightButtonPressed) return;

        var node = _atlasView.NodeAt(e.GetPosition(_atlasView));
        if (node is null) return;

        _atlasView.Select(node.Id);
        UpdateAtlasSelectionText(node);
    }

    private void AtlasGraphContextMenu_OnOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_atlasView?.ContextMenu is not { } menu) return;

        menu.Items.Clear();
        if (_atlasSelectedNode is { } node)
        {
            switch (node.Kind)
            {
                case AtlasNodeKind.Folder:
                    menu.Items.Add(CreateAtlasMenuItem(
                        _atlasExpanded.Contains(node.Id) ? "Collapse Folder" : "Expand Folder",
                        () => ToggleAtlasExpansion(node.Id)));
                    break;
                case AtlasNodeKind.File:
                    menu.Items.Add(CreateAtlasMenuItem("Open in Editor", () => NavigateToAtlasFile(node)));
                    menu.Items.Add(CreateAtlasMenuItem("Expand Symbols", () => AtlasView_OnExpandRequested(node), File.Exists(node.FullPath)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(CreateAtlasMenuItem("Explore Dependencies", () => { RecordPassiveAction("atlas:dependencies"); _ = ExploreAtlasDependenciesAsync(incoming: false); }, HasAtlasDependencyAnalysis(node, incoming: false)));
                    menu.Items.Add(CreateAtlasMenuItem("Explore Referencing Files", () => { RecordPassiveAction("atlas:referencing-files"); _ = ExploreAtlasDependenciesAsync(incoming: true); }, HasAtlasDependencyAnalysis(node, incoming: true)));
                    menu.Items.Add(CreateAtlasMenuItem("Expand Related Nodes", () => _ = ExploreAtlasRelatedNodesAsync(), HasAtlasRelationshipAnalysis(node)));
                    break;
                default:
                    menu.Items.Add(CreateAtlasMenuItem("Open Symbol in Editor", () => NavigateToAtlasSymbol(node)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(CreateAtlasMenuItem("Find References", () => { RecordPassiveAction("atlas:references"); _ = ExploreAtlasReferencesAsync(); }, HasAtlasReferenceAnalysis(node)));
                    menu.Items.Add(CreateAtlasMenuItem("Show Callers", () => { RecordPassiveAction("atlas:callers"); _ = ExploreAtlasCallsAsync(incoming: true); }, HasAtlasCallAnalysis(node)));
                    menu.Items.Add(CreateAtlasMenuItem("Show Called Methods", () => { RecordPassiveAction("atlas:called-methods"); _ = ExploreAtlasCallsAsync(incoming: false); }, HasAtlasCallAnalysis(node)));
                    menu.Items.Add(CreateAtlasMenuItem("Show Related Files", () => { RecordPassiveAction("atlas:referencing-files"); _ = ExploreAtlasDependenciesAsync(incoming: true); }, HasAtlasDependencyAnalysis(node, incoming: true)));
                    menu.Items.Add(CreateAtlasMenuItem("Expand Related Nodes", () => _ = ExploreAtlasRelatedNodesAsync(), HasAtlasRelationshipAnalysis(node)));
                    break;
            }

            menu.Items.Add(CreateAtlasMenuItem("Focus Map Here", () => _atlasView?.FocusOn(node.Id)));
            menu.Items.Add(CreateAtlasMenuItem("Return to Project Map", ReturnToAtlasProjectMap, _atlasGraph?.RelationshipCount > 0));

            var path = node.FullPath;
            if (!string.IsNullOrWhiteSpace(path))
            {
                var nodePath = path!;
                if (node.Kind != AtlasNodeKind.Symbol)
                    menu.Items.Add(CreateAtlasMenuItem(
                        RevealInFileManagerText,
                        () => _ = OpenPathInSystemExplorer(nodePath, selectItem: node.Kind == AtlasNodeKind.File)));

                menu.Items.Add(new Separator());
                menu.Items.Add(CreateAtlasMenuItem("Copy Name", () => _ = CopyAtlasTextAsync(node.Label, $"Copied the name of {node.Label}.")));
                menu.Items.Add(CreateAtlasMenuItem("Copy Path", () => _ = CopyAtlasTextAsync(nodePath, $"Copied the path of {node.Label}.")));
                menu.Items.Add(CreateAtlasMenuItem("Copy Relative Path", () => _ = CopyAtlasTextAsync(RelativeAtlasPath(nodePath), $"Copied the relative path of {node.Label}.")));
            }

            menu.Items.Add(new Separator());
        }

        menu.Items.Add(CreateAtlasMenuItem("Fit Map in View", () => _atlasView?.FitToView()));
        menu.Items.Add(CreateAtlasMenuItem("Zoom In", () => _atlasView?.ZoomIn()));
        menu.Items.Add(CreateAtlasMenuItem("Zoom Out", () => _atlasView?.ZoomOut()));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateAtlasMenuItem("Expand All Folders", ExpandAtlasMap, _atlasGraph is not null));
        menu.Items.Add(CreateAtlasMenuItem("Collapse to Root", CollapseAtlasMap, _atlasGraph is not null));
        menu.Items.Add(CreateAtlasMenuItem("Rebuild Map", () => UpdateAtlasProject(force: true), IsFolderOpen));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateAtlasMenuItem(
            IsAtlasGridVisible ? "Hide Dot Grid" : "Show Dot Grid",
            () => IsAtlasGridVisible = !IsAtlasGridVisible));
        menu.Items.Add(CreateAtlasMenuItem("Atlas Settings", OpenAtlasSettings));
    }

    private static MenuItem CreateAtlasMenuItem(string header, Action action, bool isEnabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = isEnabled };
        item.Click += (_, _) => action();
        return item;
    }

    private void OpenAtlasSettings()
    {
        NavigateTo(AppPage.Settings);
        Dispatcher.UIThread.Post(() => ActivateSettingsSection("atlas"), DispatcherPriority.Loaded);
    }

    private async Task CopyAtlasTextAsync(string? text, string status)
    {
        if (string.IsNullOrEmpty(text)) return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            SetAtlasStatus("The clipboard is not available.");
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            SetAtlasStatus(status);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas could not copy text", ex);
            SetAtlasStatus("The text could not be copied.");
        }
    }

    private async Task CopySelectedAtlasPathAsync()
    {
        if (_atlasSelectedNode is not { FullPath: { Length: > 0 } path } node)
        {
            SetAtlasStatus("Select a node with a path to copy it.");
            return;
        }

        await CopyAtlasTextAsync(path, $"Copied the path of {node.Label}.");
    }

    private async void AtlasProjectRevealMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_atlasProjectRoot) || !Directory.Exists(_atlasProjectRoot))
        {
            SetAtlasStatus("Open a folder to reveal it.");
            return;
        }

        RecordPassiveAction("cmd.atlas-reveal-active-folder");
        await OpenPathInSystemExplorer(_atlasProjectRoot, selectItem: false);
    }

    private async void AtlasProjectCopyPathMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-copy-selected-path");
        await CopyAtlasTextAsync(_atlasProjectRoot, "Copied the project path.");
    }

    private void AtlasSettingsMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        OpenAtlasSettings();
    }

    private string? AtlasSymbolFilePath(AtlasSidebarSymbol row)
    {
        if (_atlasGraph is null || !_atlasGraph.TryGetNode(row.NodeId, out var node)) return null;
        if (FindAtlasContainingFile(node) is not { } fileId) return null;
        return _atlasGraph.TryGetNode(fileId, out var file) ? file.FullPath : null;
    }

    private void AtlasSidebarSymbolContextOpen_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<AtlasSidebarSymbol>(sender) is not { } row) return;
        if (_atlasGraph is null || !_atlasGraph.TryGetNode(row.NodeId, out var node)) return;

        RecordPassiveAction("cmd.open-file");
        NavigateToAtlasSymbol(node);
    }

    private async void AtlasSidebarSymbolContextShowInAtlas_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<AtlasSidebarSymbol>(sender) is not { } row) return;
        if (AtlasSymbolFilePath(row) is not { Length: > 0 } path)
        {
            SetAtlasStatus("This symbol is no longer part of the map.");
            return;
        }

        RecordPassiveAction("cmd.atlas-reveal-active-file");
        await RevealInAtlasAsync(path);
    }

    private async void AtlasSidebarSymbolContextCopyName_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<AtlasSidebarSymbol>(sender) is not { } row) return;

        RecordPassiveAction("cmd.atlas-copy-selected-path");
        await CopyAtlasTextAsync(row.Name, $"Copied the name of {row.Name}.");
    }

    private async void AtlasSidebarSymbolContextCopyPath_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<AtlasSidebarSymbol>(sender) is not { } row) return;
        if (AtlasSymbolFilePath(row) is not { Length: > 0 } path)
        {
            SetAtlasStatus("This symbol is no longer part of the map.");
            return;
        }

        RecordPassiveAction("cmd.atlas-copy-selected-path");
        await CopyAtlasTextAsync(path, $"Copied the path of {row.Name}.");
    }


    private void AtlasCollapseAllButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-collapse");
        CollapseAtlasMap();
    }

    private void CollapseAtlasMap()
    {
        if (_atlasView is null) return;
        _atlasView.CollapseAll();
        _atlasExpanded.Clear();
        if (_atlasProjectRoot is not null)
            _atlasExpanded.Add(AtlasIds.Directory(_atlasProjectRoot));
        SetAtlasStatus("Collapsed to the project root.");
    }

    private void FitAtlasMap()
    {
        NavigateTo(AppPage.Atlas);
        Dispatcher.UIThread.Post(() => _atlasView?.FitToView(), DispatcherPriority.Loaded);
    }

    private void FocusAtlasFilter()
    {
        NavigateTo(AppPage.Atlas);
        Dispatcher.UIThread.Post(() =>
        {
            if (_atlasPageRoot is null) return;
            if (FindAtlasDescendant<TextBox>(_atlasPageRoot, "AtlasFilterBox") is not { } box) return;
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private bool _atlasFilterPending;
    private string _pendingAtlasFilterText = string.Empty;

    private void AtlasFilterTextBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (IsDebouncedSearchActive)
        {
            _pendingAtlasFilterText = box.Text ?? string.Empty;
            _atlasFilterPending = true;
            RestartSearchFilterDebounce();
            return;
        }
        _atlasFilterPending = false;
        _pendingAtlasFilterText = string.Empty;
        ApplyAtlasFilter(box.Text);
    }

    private void ApplyAtlasFilter(string? text)
    {
        if (_atlasView is null) return;
        if (!string.IsNullOrWhiteSpace(text)) RecordPassiveAction("cmd.atlas-focus-filter");

        var matches = _atlasView.ApplyFilter(text);
        if (string.IsNullOrWhiteSpace(text))
        {
            SetAtlasStatus(DescribeAtlasContents());
            return;
        }

        SetAtlasStatus(matches == 0
            ? "No nodes match that filter."
            : $"{matches} {(matches == 1 ? "node matches" : "nodes match")} that filter.");
    }

    private async void AtlasRevealButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ActiveEditorTab is not { IsUntitled: false } tab || string.IsNullOrWhiteSpace(tab.Path))
        {
            SetAtlasStatus("Open a file to reveal it in the map.");
            return;
        }

        RecordPassiveAction("cmd.atlas-reveal-active-file");
        await RevealInAtlasAsync(tab.Path);
    }

    private void ShowInAtlasMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        if (string.IsNullOrWhiteSpace(item.FullPath)) return;

        _ = RevealInAtlasAsync(item.FullPath);
    }

    private async Task RevealInAtlasAsync(string path)
    {
        NavigateTo(AppPage.Atlas);

        var root = _currentFolderPath;
        if (string.IsNullOrWhiteSpace(root))
        {
            SetAtlasStatus("Open a folder to build its project map.");
            return;
        }

        if (_atlasGraph is null)
        {
            if (_atlasIndexInProgress && FileSystemPaths.Equals(_atlasProjectRoot, root))
                SetAtlasStatus($"Building the map, then revealing {Path.GetFileName(path)}...");

            var indexed = false;
            while (!indexed)
            {
                var indexing = _atlasIndexTask;
                if (_atlasIndexInProgress && indexing is { IsCompleted: false } && FileSystemPaths.Equals(_atlasProjectRoot, root))
                {
                    await indexing.ConfigureAwait(true);
                    indexed = _atlasGraph is not null;
                    continue;
                }

                _atlasIndexTask = IndexAtlasProjectAsync(root);
                await _atlasIndexTask.ConfigureAwait(true);
                indexed = _atlasGraph is not null ||
                          !_atlasIndexInProgress ||
                          !FileSystemPaths.Equals(_atlasProjectRoot, root);
            }
        }

        if (_atlasGraph is null)
        {
            SetAtlasStatus($"Atlas could not build the map, so {Path.GetFileName(path)} was not revealed.");
            return;
        }

        ClearAtlasFilter();
        if (RevealAtlasPath(path)) return;
        SetAtlasStatus($"{Path.GetFileName(path)} is not part of the open folder.");
    }

    private void ClearAtlasFilter()
    {
        _atlasFilterPending = false;
        _pendingAtlasFilterText = string.Empty;
        if (_atlasView is null || _atlasPageRoot is null) return;
        if (FindAtlasDescendant<TextBox>(_atlasPageRoot, "AtlasFilterBox") is not { } box) return;
        if (string.IsNullOrEmpty(box.Text)) return;

        box.Text = string.Empty;
        _atlasFilterPending = false;
        _pendingAtlasFilterText = string.Empty;
        _atlasView.ApplyFilter(null);
    }

    private bool RevealAtlasPath(string path)
    {
        if (_atlasGraph is null || _atlasView is null) return false;
        if (!_atlasGraph.TryGetNode(AtlasIds.File(path), out var node) &&
            !_atlasGraph.TryGetNode(AtlasIds.Directory(path), out node))
            return false;

        ExpandAtlasAncestors(node);
        _atlasView.SetExpanded(_atlasExpanded);
        _atlasView.Select(node.Id);
        _atlasView.CenterOn(node.Id);
        UpdateAtlasSelectionText(node);
        SetAtlasStatus($"Revealed {node.Label} in the map.");
        return true;
    }

    private void ExpandAtlasAncestors(AtlasNode node)
    {
        var current = node;
        for (var guard = 0; guard < 64; guard++)
        {
            if (_atlasGraph is null || string.IsNullOrEmpty(current.ParentId)) return;
            if (!_atlasGraph.TryGetNode(current.ParentId, out var parent)) return;
            _atlasExpanded.Add(parent.Id);
            current = parent;
        }
    }

    private void RefreshAtlasExtensionIcons()
    {
        LoadedExtension[] snapshot;
        lock (LoadedExtensionsLock) snapshot = LoadedExtensions.ToArray();
        _atlasExtensionIcons = SmartFileIcons.BuildExtensionIcons(snapshot);
    }

    private string ResolveAtlasIcon(AtlasNode node)
    {
        if (node.Kind == AtlasNodeKind.Symbol) return string.Empty;
        if (string.IsNullOrEmpty(node.FullPath) || string.IsNullOrWhiteSpace(_atlasProjectRoot)) return string.Empty;

        try
        {
            return SmartFileIcons.ResolveIcon(
                node.Label,
                node.FullPath,
                node.Kind == AtlasNodeKind.Folder,
                _atlasProjectRoot,
                _atlasExtensionIcons);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas could not resolve an icon for '{node.FullPath}'", ex);
            return string.Empty;
        }
    }

    private void UpdateAtlasOverview()
    {
        var graph = _atlasGraph;
        AtlasOverviewFiles = (graph?.FileCount ?? 0).ToString();
        AtlasOverviewFolders = (graph?.FolderCount ?? 0).ToString();
        AtlasOverviewSymbols = (graph?.SymbolCount ?? 0).ToString();

        OnPropertyChanged(nameof(AtlasOverviewFiles));
        OnPropertyChanged(nameof(AtlasOverviewFolders));
        OnPropertyChanged(nameof(AtlasOverviewSymbols));
        UpdateAtlasExpansionText();
    }

    private void UpdateAtlasExpansionText()
    {
        if (_atlasGraph is null)
        {
            AtlasExpansionText = string.Empty;
            return;
        }

        var loaded = _atlasGraph.CountFilesWithSymbols();
        AtlasExpansionText = loaded == 0
            ? $"{_atlasGraph.FileCount:N0} files, no symbols loaded yet"
            : $"{loaded:N0} of {_atlasGraph.FileCount:N0} files expanded";
    }

    private void UpdateAtlasEmptyState() =>
        IsAtlasEmptyStateVisible = _atlasGraph is null || _atlasGraph.NodeCount <= 1;

    private void SetAtlasIndexing(bool value)
    {
        if (_atlasIndexInProgress == value) return;
        _atlasIndexInProgress = value;
        OnPropertyChanged(nameof(IsAtlasIndexing));
        OnPropertyChanged(nameof(AtlasEmptyStateTitle));
        OnPropertyChanged(nameof(AtlasEmptyStateDetail));
    }

    private void ReportAtlasIndexProgress(AtlasIndexProgress progress)
    {
        if (!_atlasIndexInProgress) return;
        var files = progress.Files == 1 ? "1 file" : $"{progress.Files:N0} files";
        var folders = progress.Folders == 1 ? "1 folder" : $"{progress.Folders:N0} folders";
        AtlasIndexProgressText = $"{files} in {folders} so far";
        SetAtlasProgress(
            AtlasIndexProgressPercent(progress.DirectoriesProcessed, progress.DirectoriesQueued),
            $"Indexing: {files} in {folders} so far");
    }

    internal static double AtlasIndexProgressPercent(int directoriesProcessed, int directoriesQueued)
    {
        var total = directoriesProcessed + directoriesQueued;
        if (total <= 0) return 0;
        return Math.Clamp(100.0 * directoriesProcessed / total, 0, 100);
    }

    private void BeginAtlasProgress(string status, double value = 0)
    {
        _atlasProgressDepth++;
        _atlasProgress = Math.Clamp(value, 0, 100);
        _atlasProgressPercentText = FormatProgressPercent(_atlasProgress);
        _atlasProgressStatus = status;
        OnPropertyChanged(nameof(IsAtlasBusy));
        OnPropertyChanged(nameof(AtlasProgress));
        OnPropertyChanged(nameof(AtlasProgressPercentText));
        OnPropertyChanged(nameof(AtlasProgressStatus));
    }

    private void SetAtlasProgress(double value, string? status = null, bool force = false)
    {
        if (_atlasCodebaseMapInProgress && !force) return;
        var normalized = Math.Clamp(value, 0, 100);
        if (Math.Abs(_atlasProgress - normalized) >= 0.01)
        {
            _atlasProgress = normalized;
            _atlasProgressPercentText = FormatProgressPercent(_atlasProgress);
            OnPropertyChanged(nameof(AtlasProgress));
            OnPropertyChanged(nameof(AtlasProgressPercentText));
        }

        if (status is not null) SetAtlasProgressStatus(status);
    }

    private void SetAtlasProgressStatus(string status)
    {
        if (string.Equals(_atlasProgressStatus, status, StringComparison.Ordinal)) return;
        _atlasProgressStatus = status;
        OnPropertyChanged(nameof(AtlasProgressStatus));
    }

    private void BeginAtlasCodebaseMapProgress()
    {
        _atlasCodebaseMapWatch.Restart();
        _atlasProgressEtaUpdatedUtc = DateTime.MinValue;
        SetAtlasProgressEtaText("Estimating...");
    }

    private void EndAtlasCodebaseMapProgress()
    {
        _atlasCodebaseMapWatch.Reset();
        SetAtlasProgressEtaText(string.Empty);
    }

    private void SetAtlasCodebaseMapProgress(double value, string? status = null)
    {
        SetAtlasProgress(value, status, force: true);
        if (!_atlasCodebaseMapInProgress) return;

        var now = DateTime.UtcNow;
        if (value < 100 && now - _atlasProgressEtaUpdatedUtc < TimeSpan.FromMilliseconds(250)) return;
        _atlasProgressEtaUpdatedUtc = now;
        SetAtlasProgressEtaText(FormatAtlasEta(value, _atlasCodebaseMapWatch.Elapsed));
    }

    private void SetAtlasProgressEtaText(string text)
    {
        if (string.Equals(_atlasProgressEtaText, text, StringComparison.Ordinal)) return;
        _atlasProgressEtaText = text;
        OnPropertyChanged(nameof(AtlasProgressEtaText));
    }

    internal static string FormatAtlasEta(double progress, TimeSpan elapsed)
    {
        if (progress <= 0.5 || elapsed.TotalSeconds < 0.5) return "Estimating...";
        if (progress >= 100) return "ETA 0s";
        var remaining = elapsed.TotalSeconds * (100.0 - progress) / progress;
        if (remaining <= 1) return "ETA <1s";
        if (remaining < 60) return $"ETA {Math.Ceiling(remaining):0}s";
        if (remaining < 3600)
        {
            var minutes = (int)(remaining / 60);
            var seconds = (int)(remaining % 60);
            return seconds == 0 ? $"ETA {minutes}m" : $"ETA {minutes}m {seconds}s";
        }
        var hours = (int)(remaining / 3600);
        var remainingMinutes = (int)((remaining % 3600) / 60);
        return remainingMinutes == 0 ? $"ETA {hours}h" : $"ETA {hours}h {remainingMinutes}m";
    }

    private void EndAtlasProgress()
    {
        if (_atlasProgressDepth == 0) return;

        _atlasProgressDepth--;
        if (_atlasProgressDepth > 0) return;

        OnPropertyChanged(nameof(IsAtlasBusy));
    }

    private static double NormalizeAtlasSidebarWidth(double value) =>
        double.IsFinite(value)
            ? Math.Clamp(value, MinAtlasSidebarWidth, MaxAtlasSidebarWidth)
            : AppSettings.DefaultAtlasSidebarWidth;

    private void AtlasSidebarSplitter_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not InputElement element) return;
        if (!e.GetCurrentPoint(element).Properties.IsLeftButtonPressed) return;

        _isResizingAtlasSidebar = true;
        _atlasSidebarDragStartPointerX = e.GetPosition(this).X;
        _atlasSidebarDragStartWidth = AtlasSidebarWidth;
        e.Pointer.Capture(element);
        e.Handled = true;
    }

    private void AtlasSidebarSplitter_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingAtlasSidebar) return;

        var deltaX = _atlasSidebarDragStartPointerX - e.GetPosition(this).X;
        AtlasSidebarWidth = _atlasSidebarDragStartWidth + deltaX;
        e.Handled = true;
    }

    private void AtlasSidebarSplitter_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingAtlasSidebar) return;

        _isResizingAtlasSidebar = false;
        e.Pointer.Capture(null);
        SaveSettings(immediate: true);
        e.Handled = true;
    }

    private void AtlasSidebarSplitter_OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isResizingAtlasSidebar) return;

        _isResizingAtlasSidebar = false;
        SaveSettings(immediate: true);
    }

    private void AtlasSidebarSplitter_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        AtlasSidebarWidth = AppSettings.DefaultAtlasSidebarWidth;
        e.Handled = true;
    }

    private void ArmAtlasActiveFileReveal()
    {
        if (!_atlasRevealActiveFileOnOpen) return;
        if (ActiveEditorTab?.Path is not { Length: > 0 } path) return;

        _atlasRevealPending = true;
        if (_atlasGraph is not null && RevealAtlasPath(path))
            _atlasRevealPending = false;
    }

    private void ApplyPendingAtlasRevealPath()
    {
        if (_atlasPendingRevealPath is not { Length: > 0 } path) return;

        _atlasPendingRevealPath = null;
        if (_atlasGraph is null) return;

        ClearAtlasFilter();
        if (RevealAtlasPath(path)) return;
        SetAtlasStatus($"{Path.GetFileName(path)} is not part of the open folder.");
    }

    private void ApplyPendingAtlasActiveFileReveal()
    {
        if (!_atlasRevealPending) return;

        _atlasRevealPending = false;
        if (!_atlasRevealActiveFileOnOpen || _atlasGraph is null) return;
        if (ActiveEditorTab?.Path is not { Length: > 0 } path) return;

        RevealAtlasPath(path);
    }

    private void ExpandAtlasMap()
    {
        if (_atlasGraph is null || _atlasView is null) return;

        foreach (var node in _atlasGraph.Nodes.Values)
            if (node.Kind == AtlasNodeKind.Folder)
                _atlasExpanded.Add(node.Id);

        _atlasView.SetExpanded(_atlasExpanded);
        SetAtlasStatus($"Expanded {_atlasGraph.FolderCount:N0} folders in the map.");
    }

    private async Task RevealAtlasActiveFolderAsync()
    {
        if (ActiveEditorTab?.Path is not { Length: > 0 } path)
        {
            SetAtlasStatus("Open a file to reveal its folder in the map.");
            return;
        }

        var directory = Path.GetDirectoryName(path);
        await RevealInAtlasAsync(string.IsNullOrWhiteSpace(directory) ? path : directory);
    }

    private async void EditorShowInAtlasMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_currentFilePath is not { Length: > 0 } path)
        {
            SetAtlasStatus("Open a file to reveal it in the map.");
            return;
        }

        await RevealInAtlasAsync(path);
    }

    private void EnsureEditorShowInAtlasMenuItem(ContextMenu menu)
    {
        if (menu.Items.OfType<MenuItem>().Any(item => string.Equals(item.Name, EditorShowInAtlasMenuItemName, StringComparison.Ordinal)))
        {
            EnsureEditorRevealFolderInAtlasMenuItem(menu);
            return;
        }

        var item = new MenuItem
        {
            Name = EditorShowInAtlasMenuItemName,
            Header = "Show in Atlas",
            IsEnabled = IsFolderOpen && !string.IsNullOrWhiteSpace(_currentFilePath)
        };
        item.Click += EditorShowInAtlasMenuItem_OnClick;

        var anchor = menu.Items.OfType<MenuItem>().FirstOrDefault(existing =>
            (existing.Name ?? string.Empty).EndsWith("DocumentSymbolsMenuItem", StringComparison.Ordinal));
        if (anchor is null)
            menu.Items.Add(item);
        else
            menu.Items.Insert(menu.Items.IndexOf(anchor) + 1, item);

        EnsureEditorRevealFolderInAtlasMenuItem(menu);
    }

    private void EnsureEditorRevealFolderInAtlasMenuItem(ContextMenu menu)
    {
        if (menu.Items.OfType<MenuItem>().Any(item => string.Equals(item.Name, EditorRevealFolderInAtlasMenuItemName, StringComparison.Ordinal)))
            return;

        var item = new MenuItem
        {
            Name = EditorRevealFolderInAtlasMenuItemName,
            Header = "Reveal Folder in Atlas",
            IsEnabled = IsFolderOpen && !string.IsNullOrWhiteSpace(_currentFilePath)
        };
        item.Click += EditorRevealFolderInAtlasMenuItem_OnClick;

        var anchor = menu.Items.OfType<MenuItem>().FirstOrDefault(existing =>
            string.Equals(existing.Name, EditorShowInAtlasMenuItemName, StringComparison.Ordinal));
        if (anchor is null)
            menu.Items.Add(item);
        else
            menu.Items.Insert(menu.Items.IndexOf(anchor) + 1, item);
    }

    private async void EditorRevealFolderInAtlasMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_currentFilePath is not { Length: > 0 } path)
        {
            SetAtlasStatus("Open a file to reveal its folder in the map.");
            return;
        }

        var directory = Path.GetDirectoryName(path);
        await RevealInAtlasAsync(string.IsNullOrWhiteSpace(directory) ? path : directory);
    }

    private void EnsureTabShowInAtlasMenuItem(ContextMenu menu)
    {
        if (menu.Items.OfType<MenuItem>().Any(item => string.Equals(item.Name, TabShowInAtlasMenuItemName, StringComparison.Ordinal)))
        {
            EnsureTabRevealFolderInAtlasMenuItem(menu);
            return;
        }

        var item = new MenuItem
        {
            Name = TabShowInAtlasMenuItemName,
            Header = "Show in Atlas",
            IsEnabled = menu.DataContext is EditorTab { Path: { Length: > 0 } }
        };
        item.Click += (_, _) =>
        {
            if (menu.DataContext is EditorTab { Path: { Length: > 0 } path })
                _ = RevealInAtlasAsync(path);
            else
                SetAtlasStatus("This tab has no file on disk to show in the map.");
        };

        var anchor = menu.Items.OfType<MenuItem>().FirstOrDefault(existing =>
            string.Equals(existing.Header?.ToString(), "Open to the Side", StringComparison.Ordinal));
        if (anchor is null)
            menu.Items.Add(item);
        else
            menu.Items.Insert(menu.Items.IndexOf(anchor) + 1, item);

        EnsureTabRevealFolderInAtlasMenuItem(menu);
    }

    private void EnsureTabRevealFolderInAtlasMenuItem(ContextMenu menu)
    {
        if (menu.Items.OfType<MenuItem>().Any(item => string.Equals(item.Name, TabRevealFolderInAtlasMenuItemName, StringComparison.Ordinal)))
            return;

        var item = new MenuItem
        {
            Name = TabRevealFolderInAtlasMenuItemName,
            Header = "Reveal Folder in Atlas",
            IsEnabled = menu.DataContext is EditorTab { Path: { Length: > 0 } }
        };
        item.Click += (_, _) =>
        {
            if (menu.DataContext is EditorTab { Path: { Length: > 0 } path })
            {
                var directory = Path.GetDirectoryName(path);
                _ = RevealInAtlasAsync(string.IsNullOrWhiteSpace(directory) ? path : directory);
            }
            else
            {
                SetAtlasStatus("This tab has no file on disk to show in the map.");
            }
        };

        var anchor = menu.Items.OfType<MenuItem>().FirstOrDefault(existing =>
            string.Equals(existing.Name, TabShowInAtlasMenuItemName, StringComparison.Ordinal));
        if (anchor is null)
            menu.Items.Add(item);
        else
            menu.Items.Insert(menu.Items.IndexOf(anchor) + 1, item);
    }

    private string DescribeAtlasContents()
    {
        if (_atlasGraph is null) return "Open a folder to build its project map.";

        var parts = new List<string>
        {
            $"{_atlasGraph.FileCount} files",
            $"{_atlasGraph.FolderCount} folders"
        };
        if (_atlasGraph.SymbolCount > 0) parts.Add($"{_atlasGraph.SymbolCount} symbols");
        return string.Join(" - ", parts);
    }

    private void AtlasOpenSelectionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_atlasSelectedNode is null) return;
        RecordPassiveAction("cmd.open-file");
        AtlasView_OnNodeActivated(_atlasSelectedNode);
    }

    private async void AtlasCopyPathButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_atlasSelectedNode?.FullPath is not { Length: > 0 } path)
        {
            SetAtlasStatus("This node has no path to copy.");
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            SetAtlasStatus("The clipboard is not available.");
            return;
        }

        RecordPassiveAction("cmd.atlas-copy-selected-path");
        try
        {
            await clipboard.SetTextAsync(path);
            SetAtlasStatus($"Copied the path of {_atlasSelectedNode.Label}.");
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas could not copy the selected path", ex);
            SetAtlasStatus("The path could not be copied.");
        }
    }

    private void AtlasFocusButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_atlasSelectedNode is not { } node)
        {
            SetAtlasStatus("Select a node to focus the map on it.");
            return;
        }

        RecordPassiveAction("cmd.atlas-focus-selected");
        _atlasView?.FocusOn(node.Id);
        SetAtlasStatus($"Focused the map on {node.Label}.");
    }

    private async void AtlasOpenFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Folder",
            AllowMultiple = false
        });

        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;

        await OpenFolderFromPathAsync(path);
        NavigateTo(AppPage.Atlas);
    }

    private static Color ResolveAtlasColor(IBrush brush, Color fallback) =>
        brush is ISolidColorBrush solid ? solid.Color : fallback;

    private static T? FindAtlasDescendant<T>(Control root, string name) where T : Control
    {
        if (root is T match && string.Equals(match.Name, name, StringComparison.Ordinal)) return match;
        foreach (var descendant in root.GetLogicalDescendants())
            if (descendant is T candidate && string.Equals(candidate.Name, name, StringComparison.Ordinal))
                return candidate;
        return null;
    }

    private readonly record struct AtlasSymbolResult(
        IReadOnlyList<AtlasParsedSymbol>? Symbols,
        string? Failure,
        AtlasProvenance Provenance,
        bool Retryable = false);

    private static string AtlasSymbolSourceName(AtlasProvenance provenance) =>
        provenance == AtlasProvenance.Analyzer ? "syntax analyzer" : "language server";
}
