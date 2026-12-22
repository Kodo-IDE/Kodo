// Licensed under the GNU GPL-v3.0
using Avalonia.Interactivity;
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
    private const int MaximumAtlasDocumentSymbolCache = 128;
    private const int MaximumAtlasRelationshipRows = 120;
    private const int MaximumAtlasCodebaseMapCandidates = 50000;
    private const int MaximumAtlasMapWorkers = 4;
    private const int MaximumAtlasMapLspRequests = 8;
    private const int MaximumAtlasMapLspFailures = 12;
    private const int MaximumAtlasMapPhaseOneFailures = 3;
    private static readonly TimeSpan AtlasMapLspTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AtlasMapSymbolTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan AtlasMapStartupTimeout = TimeSpan.FromSeconds(10);
    private const long MaximumAtlasDependencyFileLength = 2_000_000;
    private const string DefinitionCapability = "textDocument/definition";
    private static readonly TimeSpan AtlasRelationshipRequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AtlasLspStartupBudget = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AtlasRelationshipSearchBudget = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AtlasRelationshipSymbolCacheLifetime = TimeSpan.FromMinutes(2);

    private readonly AtlasRelationshipCache<AtlasReferencesResult> _atlasReferenceResults = new();
    private readonly AtlasRelationshipCache<AtlasCallResult> _atlasCallResults = new();
    private readonly Dictionary<string, (DateTime StoredUtc, IReadOnlyList<AtlasParsedSymbol>? Symbols)> _atlasRelationshipSymbols = new(StringComparer.Ordinal);
    private readonly HashSet<string> _atlasRelationshipExpansions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _atlasRelationshipNodes = new(StringComparer.Ordinal);
    private AtlasRelationshipService? _atlasRelationshipService;
    private CancellationTokenSource? _atlasRelationshipCancellation;
    private int _atlasRelationshipRevision;
    private bool _atlasRelationshipBusy;
    private bool _atlasDependencySearchTruncated;
    private string _atlasRelationshipStatus = string.Empty;
    private string _atlasRelationshipCount = string.Empty;
    private bool _isAtlasRelationshipListVisible;
    private bool _isAtlasRelationshipCountVisible;
    private int _atlasRelationshipDepth = AppSettings.DefaultAtlasRelationshipDepth;
    private bool _atlasShowReferenceRelationships = true;
    private bool _atlasShowCallRelationships = true;
    private bool _atlasShowDependencyRelationships = true;
    private bool _atlasShowStructureEdges = true;

    public ObservableCollection<AtlasRelationshipRow> AtlasRelationshipRows { get; } = new();

    public bool IsAtlasRelationshipListVisible
    {
        get => _isAtlasRelationshipListVisible;
        private set
        {
            if (_isAtlasRelationshipListVisible == value) return;
            _isAtlasRelationshipListVisible = value;
            OnPropertyChanged();
        }
    }

    public bool IsAtlasRelationshipCountVisible
    {
        get => _isAtlasRelationshipCountVisible;
        private set
        {
            if (_isAtlasRelationshipCountVisible == value) return;
            _isAtlasRelationshipCountVisible = value;
            OnPropertyChanged();
        }
    }

    public string AtlasRelationshipStatus
    {
        get => _atlasRelationshipStatus;
        private set
        {
            if (string.Equals(_atlasRelationshipStatus, value, StringComparison.Ordinal)) return;
            _atlasRelationshipStatus = value;
            OnPropertyChanged();
        }
    }

    public string AtlasRelationshipCount
    {
        get => _atlasRelationshipCount;
        private set
        {
            if (string.Equals(_atlasRelationshipCount, value, StringComparison.Ordinal)) return;
            _atlasRelationshipCount = value;
            OnPropertyChanged();
        }
    }

    public bool IsAtlasRelationshipBusy
    {
        get => _atlasRelationshipBusy;
        private set
        {
            if (_atlasRelationshipBusy == value) return;
            _atlasRelationshipBusy = value;
            OnPropertyChanged();
        }
    }

    public bool CanAtlasFindReferences => IsAtlasSelectionVisible && _atlasSelectedNode is { Kind: AtlasNodeKind.Symbol };

    public bool CanAtlasShowCalls => IsAtlasSelectionVisible && _atlasSelectedNode is { Kind: AtlasNodeKind.Symbol };

    public bool CanAtlasExploreDependencies => IsAtlasSelectionVisible && _atlasSelectedNode is { Kind: AtlasNodeKind.File or AtlasNodeKind.Symbol };

    public bool HasAtlasRelationships => _atlasGraph is not null && _atlasGraph.RelationshipCount > 0;

    public int AtlasRelationshipDepthIndex
    {
        get => _atlasRelationshipDepth - 1;
        set
        {
            var normalized = Math.Clamp(value, 0, AtlasRelationshipLimits.MaximumDepth - 1) + 1;
            if (_atlasRelationshipDepth == normalized) return;
            _atlasRelationshipDepth = normalized;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool IsAtlasReferencesVisible
    {
        get => _atlasShowReferenceRelationships;
        set
        {
            if (_atlasShowReferenceRelationships == value) return;
            _atlasShowReferenceRelationships = value;
            OnPropertyChanged();
            ApplyAtlasRelationshipFilter();
            SaveSettings();
        }
    }

    public bool IsAtlasCallsVisible
    {
        get => _atlasShowCallRelationships;
        set
        {
            if (_atlasShowCallRelationships == value) return;
            _atlasShowCallRelationships = value;
            OnPropertyChanged();
            ApplyAtlasRelationshipFilter();
            SaveSettings();
        }
    }

    public bool IsAtlasStructureVisible
    {
        get => _atlasShowStructureEdges;
        set
        {
            if (_atlasShowStructureEdges == value) return;
            _atlasShowStructureEdges = value;
            OnPropertyChanged();
            ApplyAtlasRelationshipFilter();
            SaveSettings();
        }
    }

    public bool IsAtlasDependenciesVisible
    {
        get => _atlasShowDependencyRelationships;
        set
        {
            if (_atlasShowDependencyRelationships == value) return;
            _atlasShowDependencyRelationships = value;
            OnPropertyChanged();
            ApplyAtlasRelationshipFilter();
            SaveSettings();
        }
    }

    private AtlasRelationshipService RelationshipService =>
        _atlasRelationshipService ??= new AtlasRelationshipService(new AtlasRelationshipHost(this));

    private AtlasRelationshipFilter CurrentRelationshipFilter =>
        new(_atlasShowStructureEdges, _atlasShowReferenceRelationships, _atlasShowCallRelationships, _atlasShowDependencyRelationships);

    private void ApplyAtlasRelationshipFilter()
    {
        _atlasView?.SetRelationshipFilter(CurrentRelationshipFilter);
        RefreshAtlasRelationshipRows();
        UpdateAtlasRelationshipSummary();
    }

    private void UpdateAtlasRelationshipSummary()
    {
        if (_atlasGraph is null)
        {
            ResetAtlasStatus();
            return;
        }

        var hidden = _atlasView?.HiddenRelationshipCount ?? 0;
        if (hidden == 0)
        {
            ResetAtlasStatus();
            return;
        }

        var shown = _atlasView?.VisibleRelationshipCount ?? 0;
        SetAtlasStatus(shown == 0
            ? "Every relationship is hidden by the relationship filters. Turn a filter back on to see the connections."
            : $"{hidden} {(hidden == 1 ? "relationship is" : "relationships are")} hidden by the relationship filters.");
    }

    private void UpdateAtlasRelationshipSelection(AtlasNode? node)
    {
        OnPropertyChanged(nameof(CanAtlasFindReferences));
        OnPropertyChanged(nameof(CanAtlasShowCalls));
        OnPropertyChanged(nameof(CanAtlasExploreDependencies));
        RefreshAtlasRelationshipRows();
    }

    private void RefreshAtlasRelationshipRows()
    {
        AtlasRelationshipRows.Clear();
        var node = _atlasSelectedNode;
        if (node is null || _atlasGraph is null)
        {
            IsAtlasRelationshipListVisible = false;
            IsAtlasRelationshipCountVisible = false;
            AtlasRelationshipCount = string.Empty;
            AtlasRelationshipStatus = string.Empty;
            return;
        }

        var relationships = _atlasGraph.GetRelationships(node.Id);
        var rows = new List<AtlasRelationshipRow>();
        foreach (var relationship in relationships)
        {
            var outgoing = string.Equals(relationship.SourceId, node.Id, StringComparison.Ordinal);
            if (!CurrentRelationshipFilter.IsVisible(relationship.Kind)) continue;

            var otherId = outgoing ? relationship.TargetId : relationship.SourceId;
            if (AtlasStateGuard.FindNode(_atlasGraph, otherId) is not { } other) continue;

            rows.Add(new AtlasRelationshipRow(
                other.Label,
                AtlasRelationKinds.Label(relationship.Kind, outgoing),
                AtlasRelationshipLabels.Detail(_atlasGraph, relationship, outgoing),
                AtlasRelationKinds.Icon(relationship.Kind),
                other.Id,
                outgoing));
        }

        rows.Sort((left, right) =>
        {
            var comparison = string.CompareOrdinal(left.Relationship, right.Relationship);
            return comparison != 0 ? comparison : NaturalSortComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        });

        foreach (var row in rows.Take(MaximumAtlasRelationshipRows))
            AtlasRelationshipRows.Add(row);

        IsAtlasRelationshipListVisible = true;
        IsAtlasRelationshipCountVisible = rows.Count > 0;
        AtlasRelationshipCount = rows.Count.ToString("N0");
        AtlasRelationshipStatus = rows.Count == 0
            ? DescribeAtlasRelationshipHint(node)
            : rows.Count > MaximumAtlasRelationshipRows
                ? $"Showing {MaximumAtlasRelationshipRows:N0} of {rows.Count:N0} connections."
                : $"From the {DescribeAtlasRelationOrigin(node)}.";
    }

    private string DescribeAtlasRelationOrigin(AtlasNode node)
    {
        if (_atlasGraph is null) return "map";
        var relationships = _atlasGraph.GetRelationships(node.Id);
        if (relationships.Count == 0) return "map";
        return relationships.Any(relationship => relationship.Provenance == AtlasProvenance.LanguageServer)
            ? "language server"
            : "syntax analyzer";
    }

    private static string DescribeAtlasRelationshipHint(AtlasNode node) => node.Kind switch
    {
        AtlasNodeKind.Symbol => "Use Find references or the call actions to explore how this symbol connects.",
        AtlasNodeKind.File => "Use Explore to load the files this file depends on, or the symbols it references.",
        _ => "Select a file or symbol to explore its connections."
    };

    private void ResetAtlasRelationshipState()
    {
        _atlasRelationshipRevision++;
        _atlasRelationshipCancellation?.Cancel();
        _atlasRelationshipCancellation?.Dispose();
        _atlasRelationshipCancellation = null;
        _atlasCodebaseMapCancellation?.Cancel();
        SetAtlasCodebaseMapInProgress(false);
        _atlasRelationshipExpansions.Clear();
        _atlasRelationshipNodes.Clear();
        _atlasReferenceResults.Clear();
        _atlasCallResults.Clear();
        _atlasRelationshipSymbols.Clear();
        AtlasRelationshipRows.Clear();
        IsAtlasRelationshipBusy = false;
        IsAtlasRelationshipListVisible = false;
        IsAtlasRelationshipCountVisible = false;
        AtlasRelationshipStatus = string.Empty;
        AtlasRelationshipCount = string.Empty;
        OnPropertyChanged(nameof(HasAtlasRelationships));
    }

    private void ClearAtlasRelationshipAnalysisCache()
    {
        _atlasReferenceResults.Clear();
        _atlasCallResults.Clear();
        _atlasRelationshipSymbols.Clear();
        _atlasRelationshipExpansions.Clear();
        RefreshAtlasRelationshipRows();
    }

    private void InvalidateAtlasRelationships(string? fullPath, bool removeRelationships)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            ResetAtlasRelationshipState();
            return;
        }

        _atlasReferenceResults.Clear();
        _atlasCallResults.Clear();
        _atlasRelationshipSymbols.Remove(fullPath);
        var normalized = fullPath.Replace('\\', '/');
        _atlasRelationshipExpansions.RemoveWhere(key => key.Contains(normalized, StringComparison.Ordinal));

        if (!removeRelationships)
        {
            RefreshAtlasRelationshipRows();
            return;
        }

        _atlasRelationshipRevision++;
        _atlasRelationshipCancellation?.Cancel();
        IsAtlasRelationshipBusy = false;
        var removedNodes = RemoveAtlasRelationshipNodes(fullPath);
        var removed = _atlasGraph?.RemoveRelationshipsForFile(fullPath) ?? 0;
        PruneAtlasCodebaseMap();
        if (removedNodes > 0)
        {
            _atlasView?.RefreshLayout();
            UpdateAtlasOverview();
        }

        if (removed == 0 && removedNodes == 0) return;

        RefreshAtlasRelationshipRows();
        OnPropertyChanged(nameof(HasAtlasRelationships));
    }

    private int RemoveAtlasRelationshipNodes(string fullPath)
    {
        if (_atlasGraph is null) return 0;

        var removed = 0;
        foreach (var id in _atlasRelationshipNodes.ToArray())
        {
            if (!_atlasGraph.TryGetNode(id, out var node))
            {
                _atlasRelationshipNodes.Remove(id);
                continue;
            }

            if (string.IsNullOrEmpty(node.FullPath) || !FileSystemPaths.Equals(node.FullPath, fullPath)) continue;
            removed += _atlasGraph.RemoveSubtree(id);
            _atlasRelationshipNodes.Remove(id);
        }

        return removed;
    }

    private void FindAtlasReferencesButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("atlas:references");
        _ = ExploreAtlasReferencesAsync();
    }

    private void AtlasCallersButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("atlas:callers");
        _ = ExploreAtlasCallsAsync(incoming: true);
    }

    private void AtlasCallsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("atlas:called-methods");
        _ = ExploreAtlasCallsAsync(incoming: false);
    }

    private void AtlasDependenciesButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("atlas:dependencies");
        _ = ExploreAtlasDependenciesAsync(incoming: false);
    }

    private void AtlasDependantsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("atlas:referencing-files");
        _ = ExploreAtlasDependenciesAsync(incoming: true);
    }

    private void AtlasExpandRelatedButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-expand-related");
        _ = ExploreAtlasRelatedNodesAsync();
    }

    private void AtlasReturnToMapButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-return-to-map");
        ReturnToAtlasProjectMap();
    }

    private enum AtlasEditorQuickAction
    {
        References,
        Callers,
        CalledMethods,
        Dependencies,
        ReferencingFiles,
    }

    private async Task ExploreAtlasFromEditorAsync(AtlasEditorQuickAction action)
    {
        if (!IsFolderOpen || _currentFilePath is not { Length: > 0 } path) return;

        if (action is AtlasEditorQuickAction.Dependencies or AtlasEditorQuickAction.ReferencingFiles)
        {
            await RevealInAtlasAsync(path).ConfigureAwait(true);
            if (_atlasSelectedNode is not { FullPath: { Length: > 0 } selectedPath } || !FileSystemPaths.Equals(selectedPath, path)) return;
            await ExploreAtlasDependenciesAsync(incoming: action == AtlasEditorQuickAction.ReferencingFiles).ConfigureAwait(true);
            return;
        }

        if (await RevealEditorSymbolInAtlasAsync(path).ConfigureAwait(true) is null)
        {
            SetAtlasStatus("Place the caret on a symbol in this file to explore it in Atlas.");
            return;
        }

        switch (action)
        {
            case AtlasEditorQuickAction.References:
                await ExploreAtlasReferencesAsync().ConfigureAwait(true);
                break;
            case AtlasEditorQuickAction.Callers:
                await ExploreAtlasCallsAsync(incoming: true).ConfigureAwait(true);
                break;
            case AtlasEditorQuickAction.CalledMethods:
                await ExploreAtlasCallsAsync(incoming: false).ConfigureAwait(true);
                break;
        }
    }

    private async Task<AtlasNode?> RevealEditorSymbolInAtlasAsync(string path)
    {
        var caretLine = EditorTextBox?.TextArea?.Caret.Line ?? 0;
        var caretColumn = EditorTextBox?.TextArea?.Caret.Column ?? 0;
        var word = GetLanguageWordAtCaret();

        await RevealInAtlasAsync(path).ConfigureAwait(true);
        if (_atlasGraph is null || !_atlasGraph.TryGetNode(AtlasIds.File(path), out var fileNode)) return null;

        if (_atlasGraph.GetChildren(fileNode.Id).Count == 0)
            await LoadAtlasSymbolsAsync(fileNode, expandInGraph: false, allowRetry: true).ConfigureAwait(true);

        var symbols = _atlasGraph.GetChildren(fileNode.Id)
            .Where(node => node.Kind == AtlasNodeKind.Symbol)
            .ToList();
        if (symbols.Count == 0) return null;

        var line = Math.Max(0, caretLine - 1);
        var column = Math.Max(0, caretColumn - 1);
        var symbol = symbols
            .Where(node => node.Line == line)
            .OrderBy(node => Math.Abs(node.Character - column))
            .FirstOrDefault();
        if (symbol is null && !string.IsNullOrWhiteSpace(word))
            symbol = symbols
                .Where(node => string.Equals(node.Label, word, StringComparison.Ordinal))
                .OrderBy(node => Math.Abs(node.Line - line))
                .FirstOrDefault();
        if (symbol is null) return null;

        _atlasView?.Select(symbol.Id);
        UpdateAtlasSelectionText(symbol);
        return symbol;
    }

    private async Task ExploreAtlasRelatedNodesAsync()
    {
        if (_atlasSelectedNode is not { } node) return;

        switch (node.Kind)
        {
            case AtlasNodeKind.Symbol:
                await ExploreAtlasReferencesAsync().ConfigureAwait(true);
                break;
            case AtlasNodeKind.File:
                await ExploreAtlasDependenciesAsync(incoming: true).ConfigureAwait(true);
                break;
            default:
                SetAtlasStatus("Folders hold their contents. Select a file or a symbol to explore relationships.");
                break;
        }
    }

    private static AtlasNode? AtlasRelationshipSourceNode(AtlasNode? node) =>
        node is { Kind: AtlasNodeKind.File or AtlasNodeKind.Symbol } ? node : null;

    private async Task ExploreAtlasReferencesAsync()
    {
        if (_atlasSelectedNode is not { Kind: AtlasNodeKind.Symbol } symbol)
        {
            SetAtlasStatus("Select a symbol to find its references.");
            return;
        }

        if (string.IsNullOrWhiteSpace(symbol.FullPath)) return;

        var traceClock = Stopwatch.StartNew();
        if (LspTraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "atlas-refs", $"state=start symbol={symbol.Label} file={Path.GetFileName(symbol.FullPath)}");
        try
        {
            await EnsureAtlasLspClientAsync(symbol.FullPath, CancellationToken.None).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            SetAtlasStatus($"Loading language services for {Path.GetFileName(symbol.FullPath)} took too long. Try again in a moment.");
            return;
        }
        if (LspTraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "atlas-refs", $"state=lsp-ready elapsedMs={traceClock.ElapsedMilliseconds}");

        var service = RelationshipService;
        if (!service.CanFindReferences(symbol.FullPath))
        {
            SetAtlasStatus(DescribeAtlasReferenceCapability(symbol.FullPath));
            return;
        }

        var key = $"refs|{symbol.Id}";
        if (_atlasRelationshipExpansions.Contains(key))
        {
            SetAtlasStatus($"{symbol.Label} already shows its references. Expand a related symbol to go deeper.");
            return;
        }

        var revision = BeginAtlasRelationshipRequest();
        var cancellation = _atlasRelationshipCancellation!;
        IsAtlasRelationshipBusy = true;
        SetAtlasStatus($"Finding references to {symbol.Label}...");
        BeginAtlasProgress($"Finding references to {symbol.Label}...");

        try
        {
            var depth = _atlasRelationshipDepth;
            var pending = new Queue<AtlasNode>();
            pending.Enqueue(symbol);
            var expansions = 0;
            var created = 0;
            var relationships = 0;
            var status = AtlasQueryStatus.Empty;
            var searchWatch = Stopwatch.StartNew();
            var truncated = false;

            while (pending.Count > 0 && expansions < AtlasRelationshipLimits.MaximumExpandedNodes)
            {
                if (searchWatch.Elapsed > AtlasRelationshipSearchBudget)
                {
                    truncated = true;
                    break;
                }

                var current = pending.Dequeue();
                if (string.IsNullOrWhiteSpace(current.FullPath) || current.Kind != AtlasNodeKind.Symbol) continue;

                var expansionKey = $"refs|{current.Id}";
                if (_atlasRelationshipExpansions.Contains(expansionKey)) continue;

                if (LspTraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "atlas-refs", $"state=query symbol={current.Label} pending={pending.Count} expansions={expansions} elapsedMs={traceClock.ElapsedMilliseconds}");
                var result = await QueryAtlasReferencesCachedAsync(service, current, cancellation.Token).ConfigureAwait(true);
                if (LspTraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "atlas-refs", $"state=result symbol={current.Label} status={result.Status} locations={result.Locations.Count} elapsedMs={traceClock.ElapsedMilliseconds}");
                if (!IsAtlasRelationshipRequestCurrent(revision, cancellation)) return;

                if (result.Status is AtlasQueryStatus.Failed or AtlasQueryStatus.Unavailable or AtlasQueryStatus.Unsupported)
                {
                    status = result.Status;
                    break;
                }

                _atlasRelationshipExpansions.Add(expansionKey);
                status = result.Status;
                if (result.Status != AtlasQueryStatus.Success) continue;

                var plan = new AtlasRelationshipPlan();
                foreach (var location in result.Locations)
                {
                    if (searchWatch.Elapsed > AtlasRelationshipSearchBudget)
                    {
                        truncated = true;
                        break;
                    }

                    if (FileSystemPaths.Equals(location.FilePath, current.FullPath) &&
                        location.Line == current.Line && location.Character == current.Character)
                        continue;

                    var container = await ResolveAtlasRelationshipContainerAsync(location.FilePath, location.Line, location.Character, cancellation.Token).ConfigureAwait(true);
                    if (!IsAtlasRelationshipRequestCurrent(revision, cancellation)) return;

                    var related = EnsureAtlasRelationshipSymbol(plan, location, container, revision);
                    if (related is null) continue;
                    if (string.Equals(related.Id, current.Id, StringComparison.Ordinal)) continue;

                    plan.AddRelationship(new AtlasRelationship(
                        related.Id,
                        current.Id,
                        AtlasRelationKind.References,
                        AtlasProvenance.LanguageServer,
                        location.FilePath,
                        location.Line,
                        location.Character,
                        current.FullPath,
                        current.Line,
                        current.Character,
                        Revision: revision));

                    if (!FileSystemPaths.Equals(location.FilePath, current.FullPath))
                        plan.AddRelationship(new AtlasRelationship(
                            AtlasIds.File(location.FilePath),
                            AtlasIds.File(current.FullPath!),
                            AtlasRelationKind.DependsOn,
                            AtlasProvenance.LanguageServer,
                            location.FilePath,
                            location.Line,
                            location.Character,
                            current.FullPath,
                            current.Line,
                            current.Character,
                            Revision: revision));

                    if (depth > 1 && related.Kind == AtlasNodeKind.Symbol) pending.Enqueue(related);
                    if (pending.Count > AtlasRelationshipLimits.MaximumExpandedNodes) break;
                }

                if (plan.CreatedNodeCount == 0 && plan.Relationships.Count == 0)
                {
                    ReportAtlasRelationshipProgress(expansions, pending.Count);
                    continue;
                }

                var applied = ApplyAtlasRelationshipPlan(plan);
                created += applied.CreatedNodes;
                relationships += applied.Relationships;
                expansions++;
                ReportAtlasRelationshipProgress(expansions, pending.Count, $"Finding references to {symbol.Label}: searched {expansions:N0} symbols...");
                if (LspTraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "atlas-refs", $"state=applied symbol={current.Label} nodes={applied.CreatedNodes} links={applied.Relationships} elapsedMs={traceClock.ElapsedMilliseconds}");
            }

            if (!IsAtlasRelationshipRequestCurrent(revision, cancellation)) return;
            SetAtlasProgress(100);
            FinishAtlasRelationshipExpansion(relationships > 0 ? AtlasQueryStatus.Success : status, created, relationships, AtlasRelationKind.References);
            if (truncated)
                SetAtlasStatus($"{AtlasStatusText} The search stopped early to keep Kodo responsive. Run it again on a related symbol to go deeper.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas reference exploration failed", ex);
            if (IsAtlasRelationshipRequestCurrent(revision, cancellation))
                SetAtlasStatus($"Atlas could not explore references: {ex.Message}");
        }
        finally
        {
            CompleteAtlasRelationshipRequest(revision);
            EndAtlasProgress();
        }
    }

    private async Task ExploreAtlasCallsAsync(bool incoming)
    {
        if (_atlasSelectedNode is not { Kind: AtlasNodeKind.Symbol } symbol)
        {
            SetAtlasStatus("Select a function or method to explore its calls.");
            return;
        }

        if (string.IsNullOrWhiteSpace(symbol.FullPath)) return;

        try
        {
            await EnsureAtlasLspClientAsync(symbol.FullPath, CancellationToken.None).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            SetAtlasStatus($"Loading language services for {Path.GetFileName(symbol.FullPath)} took too long. Try again in a moment.");
            return;
        }

        var service = RelationshipService;
        if (!service.CanFindCalls(symbol.FullPath))
        {
            SetAtlasStatus(DescribeAtlasCallCapability(symbol.FullPath));
            return;
        }

        var kindKey = incoming ? "callers" : "calls";
        var key = $"{kindKey}|{symbol.Id}";
        if (_atlasRelationshipExpansions.Contains(key))
        {
            SetAtlasStatus($"{symbol.Label} already shows its {(incoming ? "callers" : "calls")}.");
            return;
        }

        var revision = BeginAtlasRelationshipRequest();
        var cancellation = _atlasRelationshipCancellation!;
        IsAtlasRelationshipBusy = true;
        SetAtlasStatus(incoming ? $"Looking for callers of {symbol.Label}..." : $"Looking for methods {symbol.Label} calls...");
        BeginAtlasProgress(incoming ? $"Looking for callers of {symbol.Label}..." : $"Looking for methods {symbol.Label} calls...");

        try
        {
            var result = await QueryAtlasCallsCachedAsync(service, symbol, incoming, cancellation.Token).ConfigureAwait(true);
            if (!IsAtlasRelationshipRequestCurrent(revision, cancellation)) return;

            SetAtlasProgress(60);
            if (result.Status != AtlasQueryStatus.Success)
            {
                FinishAtlasRelationshipExpansion(result.Status, 0, 0, AtlasRelationKind.Calls);
                return;
            }

            var plan = new AtlasRelationshipPlan();
            for (var index = 0; index < result.Items.Count; index++)
            {
                var call = result.Items[index];
                var location = new AtlasSymbolLocation(call.FilePath, call.Line, call.Character, call.Name, call.EndLine, call.EndCharacter, call.SymbolKind);
                var otherNode = EnsureAtlasRelationshipSymbol(plan, location, null, revision);
                if (otherNode is null) continue;

                var sourceId = incoming ? otherNode.Id : symbol.Id;
                var targetId = incoming ? symbol.Id : otherNode.Id;
                plan.AddRelationship(new AtlasRelationship(
                    sourceId,
                    targetId,
                    AtlasRelationKind.Calls,
                    AtlasProvenance.LanguageServer,
                    incoming ? call.FilePath : symbol.FullPath,
                    incoming ? call.Line : symbol.Line,
                    incoming ? call.Character : symbol.Character,
                    incoming ? symbol.FullPath : call.FilePath,
                    incoming ? symbol.Line : call.Line,
                    incoming ? symbol.Character : call.Character,
                    Revision: revision));

                if (!string.IsNullOrWhiteSpace(symbol.FullPath) && !FileSystemPaths.Equals(call.FilePath, symbol.FullPath))
                    plan.AddRelationship(new AtlasRelationship(
                        incoming ? AtlasIds.File(call.FilePath) : AtlasIds.File(symbol.FullPath!),
                        incoming ? AtlasIds.File(symbol.FullPath!) : AtlasIds.File(call.FilePath),
                        AtlasRelationKind.DependsOn,
                        AtlasProvenance.LanguageServer,
                        call.FilePath,
                        call.Line,
                        call.Character,
                        symbol.FullPath,
                        symbol.Line,
                        symbol.Character,
                        Revision: revision));
                SetAtlasProgress(60 + 40.0 * (index + 1) / result.Items.Count);
            }

            SetAtlasProgress(100);
            var applied = ApplyAtlasRelationshipPlan(plan);
            _atlasRelationshipExpansions.Add(key);
            FinishAtlasRelationshipExpansion(
                applied.Relationships > 0 ? AtlasQueryStatus.Success : AtlasQueryStatus.Empty,
                applied.CreatedNodes,
                applied.Relationships,
                AtlasRelationKind.Calls);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas call hierarchy exploration failed", ex);
            if (IsAtlasRelationshipRequestCurrent(revision, cancellation))
                SetAtlasStatus($"Atlas could not explore calls: {ex.Message}");
        }
        finally
        {
            CompleteAtlasRelationshipRequest(revision);
            EndAtlasProgress();
        }
    }

    private async Task ExploreAtlasDependenciesAsync(bool incoming)
    {
        if (AtlasRelationshipSourceNode(_atlasSelectedNode) is not { } node) return;

        var filePath = node.Kind == AtlasNodeKind.File
            ? node.FullPath
            : FindAtlasFileNode(node)?.FullPath;
        if (string.IsNullOrWhiteSpace(filePath) || _atlasGraph is null) return;

        try
        {
            await EnsureAtlasLspClientAsync(filePath, CancellationToken.None).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            SetAtlasStatus($"Loading language services for {Path.GetFileName(filePath)} took too long. Try again in a moment.");
            return;
        }

        var fileName = Path.GetFileName(filePath)!;
        var key = incoming ? $"deps-in|{AtlasIds.File(filePath!)}" : $"deps-out|{AtlasIds.File(filePath!)}";
        if (_atlasRelationshipExpansions.Contains(key))
        {
            SetAtlasStatus(incoming
                ? $"{fileName} already shows the files that reference it."
                : $"{fileName} already shows the files it depends on.");
            return;
        }

        var revision = BeginAtlasRelationshipRequest();
        var cancellation = _atlasRelationshipCancellation!;
        _atlasDependencySearchTruncated = false;
        IsAtlasRelationshipBusy = true;
        SetAtlasStatus(incoming ? $"Finding files that reference {fileName}..." : $"Finding the files {fileName} depends on...");
        BeginAtlasProgress(incoming ? $"Finding files that reference {fileName}..." : $"Finding the files {fileName} depends on...");

        try
        {
            var plan = new AtlasRelationshipPlan();
            AtlasQueryStatus status;

            if (incoming)
                status = await CollectAtlasReferencingFilesAsync(plan, filePath!, revision, cancellation.Token).ConfigureAwait(true);
            else
                status = await CollectAtlasDependentFilesAsync(plan, filePath!, revision, cancellation.Token).ConfigureAwait(true);

            if (!IsAtlasRelationshipRequestCurrent(revision, cancellation)) return;

            SetAtlasProgress(100);
            var applied = ApplyAtlasRelationshipPlan(plan);
            if (status is AtlasQueryStatus.Success or AtlasQueryStatus.Empty) _atlasRelationshipExpansions.Add(key);
            FinishAtlasRelationshipExpansion(
                applied.Relationships > 0 ? AtlasQueryStatus.Success : status,
                applied.CreatedNodes,
                applied.Relationships,
                AtlasRelationKind.DependsOn);
            if (_atlasDependencySearchTruncated)
                SetAtlasStatus($"{AtlasStatusText} The search stopped early to keep Kodo responsive. Run it again on a related file to go deeper.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas dependency exploration failed", ex);
            if (IsAtlasRelationshipRequestCurrent(revision, cancellation))
                SetAtlasStatus($"Atlas could not explore dependencies: {ex.Message}");
        }
        finally
        {
            CompleteAtlasRelationshipRequest(revision);
            EndAtlasProgress();
        }
    }

    private async Task<AtlasQueryStatus> CollectAtlasReferencingFilesAsync(AtlasRelationshipPlan plan, string filePath, int revision, CancellationToken cancellationToken)
    {
        if (_atlasGraph is null) return AtlasQueryStatus.Unavailable;

        var fileId = AtlasIds.File(filePath);
        var symbols = _atlasGraph.GetChildren(fileId).Where(child => child.Kind == AtlasNodeKind.Symbol).ToList();
        if (symbols.Count == 0 && _atlasGraph.TryGetNode(fileId, out var fileNode))
        {
            await LoadAtlasSymbolsAsync(fileNode, expandInGraph: false).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested || _atlasGraph is null) return AtlasQueryStatus.Cancelled;
            symbols = _atlasGraph.GetChildren(fileId).Where(child => child.Kind == AtlasNodeKind.Symbol).ToList();
        }

        if (symbols.Count == 0) return AtlasQueryStatus.Empty;
        if (RelationshipService.CanFindReferences(filePath) == false) return AtlasQueryStatus.Unsupported;

        var completed = false;
        var searchWatch = Stopwatch.StartNew();
        var limitedSymbols = symbols.Take(AtlasRelationshipLimits.MaximumDependencySymbols).ToList();
        for (var index = 0; index < limitedSymbols.Count; index++)
        {
            var symbol = limitedSymbols[index];
            cancellationToken.ThrowIfCancellationRequested();
            if (searchWatch.Elapsed > AtlasRelationshipSearchBudget)
            {
                _atlasDependencySearchTruncated = true;
                break;
            }

            SetAtlasProgress(10 + 80.0 * index / limitedSymbols.Count);
            var result = await QueryAtlasReferencesCachedAsync(RelationshipService, symbol, cancellationToken).ConfigureAwait(true);
            SetAtlasProgress(10 + 80.0 * (index + 1) / limitedSymbols.Count);
            if (result.Status is AtlasQueryStatus.Failed or AtlasQueryStatus.Unavailable or AtlasQueryStatus.Unsupported) continue;
            completed = true;
            if (result.Status != AtlasQueryStatus.Success) continue;

            foreach (var location in result.Locations)
            {
                if (searchWatch.Elapsed > AtlasRelationshipSearchBudget)
                {
                    _atlasDependencySearchTruncated = true;
                    break;
                }

                if (FileSystemPaths.Equals(location.FilePath, filePath)) continue;
                if (string.IsNullOrWhiteSpace(location.FilePath)) continue;
                if (!_atlasGraph.TryGetNode(AtlasIds.File(location.FilePath), out _)) continue;

                var container = await ResolveAtlasRelationshipContainerAsync(location.FilePath, location.Line, location.Character, cancellationToken).ConfigureAwait(true);
                var related = EnsureAtlasRelationshipSymbol(plan, location, container, revision);
                if (related is null) continue;

                plan.AddRelationship(new AtlasRelationship(
                    related.Id,
                    symbol.Id,
                    AtlasRelationKind.References,
                    AtlasProvenance.LanguageServer,
                    location.FilePath,
                    location.Line,
                    location.Character,
                    filePath,
                    symbol.Line,
                    symbol.Character,
                    Revision: revision));

                plan.AddRelationship(new AtlasRelationship(
                    AtlasIds.File(location.FilePath),
                    AtlasIds.File(filePath),
                    AtlasRelationKind.DependsOn,
                    AtlasProvenance.LanguageServer,
                    location.FilePath,
                    location.Line,
                    location.Character,
                    filePath,
                    symbol.Line,
                    symbol.Character,
                    Revision: revision));
            }
        }

        if (plan.Relationships.Count > 0) return AtlasQueryStatus.Success;
        return completed ? AtlasQueryStatus.Empty : AtlasQueryStatus.Failed;
    }

    private async Task<AtlasQueryStatus> CollectAtlasDependentFilesAsync(
        AtlasRelationshipPlan plan,
        string filePath,
        int revision,
        CancellationToken cancellationToken,
        IReadOnlyList<AtlasDeclarationCandidate>? candidates = null)
    {
        if (_atlasGraph is null) return AtlasQueryStatus.Unavailable;
        if (!LspEnabled) return AtlasQueryStatus.Unavailable;
        if (GetLspClientForFile(filePath, DefinitionCapability) is null) return AtlasQueryStatus.Unavailable;
        if (!File.Exists(filePath)) return AtlasQueryStatus.Failed;
        if (new FileInfo(filePath).Length > MaximumAtlasDependencyFileLength) return AtlasQueryStatus.Unsupported;

        string text;
        try
        {
            SetAtlasProgress(5);
            text = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas could not read '{filePath}' for dependencies", ex);
            return AtlasQueryStatus.Failed;
        }

        SetAtlasProgress(15);
        var candidateDeclarations = candidates ?? CollectAtlasCandidateDeclarations();
        var matches = await Task.Run(
            () => AtlasSourceScan.FindIdentifiers(text, candidateDeclarations, AtlasRelationshipLimits.MaximumIdentifiersPerFile),
            cancellationToken).ConfigureAwait(true);
        if (matches.Count == 0) return AtlasQueryStatus.Empty;

        SetAtlasProgress(25);
        var positions = new List<(int Line, int Character, AtlasResolvedLocation Target)>();
        var encoding = GetLspClientForFile(filePath, DefinitionCapability)?.PositionEncoding ?? "utf-16";
        foreach (var match in matches)
        {
            var (line, character) = LspPath.OffsetToLspPosition(text, match.Offset, encoding);
            positions.Add((line, character, match.Declaration));
        }

        var definitions = await QueryAtlasDefinitionsAsync(filePath, positions.Select(position => (position.Line, position.Character)).ToList(), cancellationToken).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || _atlasGraph is null) return AtlasQueryStatus.Cancelled;
        if (definitions is null) return AtlasQueryStatus.Failed;

        SetAtlasProgress(90);
        foreach (var (line, character, definition) in definitions)
        {
            if (string.IsNullOrWhiteSpace(definition.FilePath)) continue;
            if (FileSystemPaths.Equals(definition.FilePath, filePath)) continue;
            if (!_atlasGraph.TryGetNode(AtlasIds.File(definition.FilePath), out _)) continue;

            plan.AddRelationship(new AtlasRelationship(
                AtlasIds.File(filePath),
                AtlasIds.File(definition.FilePath),
                AtlasRelationKind.DependsOn,
                AtlasProvenance.LanguageServer,
                filePath,
                line,
                character,
                definition.FilePath,
                definition.Line,
                definition.Character,
                Revision: revision));
        }

        SetAtlasProgress(100);
        return plan.Relationships.Count > 0 ? AtlasQueryStatus.Success : AtlasQueryStatus.Empty;
    }

    private IReadOnlyList<AtlasDeclarationCandidate> CollectAtlasCandidateDeclarations()
    {
        var candidates = new List<AtlasDeclarationCandidate>();
        if (_atlasGraph is null) return candidates;

        foreach (var node in _atlasGraph.Nodes.Values)
        {
            if (node.Kind != AtlasNodeKind.Symbol) continue;
            if (string.IsNullOrWhiteSpace(node.FullPath)) continue;
            if (node.Label.Length < 3) continue;
            candidates.Add(new AtlasDeclarationCandidate(
                node.Label,
                new AtlasResolvedLocation(
                    node.FullPath!,
                    node.Line,
                    node.Character,
                    node.Label,
                    node.SymbolKind,
                    node.EndLine,
                    node.EndCharacter,
                    node.Provenance)));
            if (candidates.Count >= MaximumAtlasCodebaseMapCandidates) break;
        }

        return candidates;
    }

    private AtlasNode? EnsureAtlasRelationshipSymbol(
        AtlasRelationshipPlan plan,
        AtlasSymbolLocation location,
        AtlasParsedSymbol? container,
        int revision)
    {
        if (_atlasGraph is null) return null;
        if (!_atlasGraph.TryGetNode(AtlasIds.File(location.FilePath), out var fileNode)) return null;

        if (location.Name is null || string.IsNullOrWhiteSpace(location.Name))
            return fileNode;

        if (container is null)
            return plan.ResolveSymbol(
                _atlasGraph,
                location.FilePath,
                location.Line,
                location.Character,
                location.Name!,
                location.SymbolKind,
                location.EndLine,
                location.EndCharacter,
                AtlasProvenance.LanguageServer);

        return plan.ResolveSymbol(
            _atlasGraph,
            location.FilePath,
            container.Range.StartLine,
            container.Range.StartCharacter,
            container.Name,
            container.Kind,
            container.Range.EndLine,
            container.Range.EndCharacter,
            AtlasProvenance.LanguageServer);
    }

    private async Task<AtlasParsedSymbol?> ResolveAtlasRelationshipContainerAsync(string filePath, int line, int character, CancellationToken cancellationToken)
    {
        var symbols = await GetAtlasRelationshipSymbolsAsync(filePath, cancellationToken).ConfigureAwait(true);
        return AtlasSymbolLocator.FindContaining(symbols, line, character);
    }

    private async Task<IReadOnlyList<AtlasParsedSymbol>?> GetAtlasRelationshipSymbolsAsync(string filePath, CancellationToken cancellationToken)
    {
        if (_atlasRelationshipSymbols.TryGetValue(filePath, out var cached) &&
            DateTime.UtcNow - cached.StoredUtc < AtlasRelationshipSymbolCacheLifetime)
            return cached.Symbols;

        var result = await FetchAtlasSymbolsAsync(filePath, cancellationToken).ConfigureAwait(true);
        var symbols = result.Symbols;
        if (_atlasRelationshipSymbols.Count >= MaximumAtlasDocumentSymbolCache)
            _atlasRelationshipSymbols.Clear();
        _atlasRelationshipSymbols[filePath] = (DateTime.UtcNow, symbols);
        return symbols;
    }

    private (int CreatedNodes, int Relationships) ApplyAtlasRelationshipPlan(AtlasRelationshipPlan plan, bool expand = true)
    {
        if (_atlasGraph is null || _atlasView is null) return (0, 0);

        var before = _atlasGraph.RelationshipCount;
        plan.Apply(_atlasGraph);
        foreach (var id in plan.CreatedNodeIds)
            _atlasRelationshipNodes.Add(id);
        if (expand)
            foreach (var id in plan.ExpandIds)
                _atlasExpanded.Add(id);

        if (plan.CreatedNodeIds.Count == 0 && plan.Relationships.Count == 0)
            return (0, 0);

        _atlasView.SetExpanded(_atlasExpanded);
        _atlasView.RefreshLayout();
        UpdateAtlasOverview();
        RefreshAtlasRelationshipRows();
        OnPropertyChanged(nameof(HasAtlasRelationships));
        return (plan.CreatedNodeIds.Count, Math.Max(0, _atlasGraph.RelationshipCount - before));
    }

    private void FinishAtlasRelationshipExpansion(AtlasQueryStatus status, int createdNodes, int relationships, AtlasRelationKind kind)
    {
        var label = AtlasRelationKinds.Title(kind);
        var note = kind == AtlasRelationKind.DependsOn
            ? " Atlas checks only the symbols already in the map, so the list can be incomplete."
            : string.Empty;
        switch (status)
        {
            case AtlasQueryStatus.Success when relationships > 0:
                SetAtlasStatus(createdNodes == 0
                    ? $"{relationships} {(relationships == 1 ? "connection" : "connections")} added from {label}.{note}"
                    : $"{relationships} {(relationships == 1 ? "connection" : "connections")} and {createdNodes} related {(createdNodes == 1 ? "node" : "nodes")} added.{note}");
                break;
            case AtlasQueryStatus.Success:
            case AtlasQueryStatus.Empty:
                SetAtlasStatus($"No {label} were reported for this node.");
                break;
            case AtlasQueryStatus.Unsupported:
                SetAtlasStatus($"Atlas could not explore {label}: the active language server does not support this request for the file type.");
                break;
            case AtlasQueryStatus.Unavailable:
                SetAtlasStatus($"Atlas could not explore {label}: no language server is available for this file.");
                break;
            case AtlasQueryStatus.Failed:
                SetAtlasStatus($"Atlas could not explore {label}: the language server request did not complete. Try again after the file is saved.");
                break;
            default:
                break;
        }

        RefreshAtlasRelationshipRows();
    }

    private string DescribeAtlasReferenceCapability(string filePath)
    {
        if (!LspEnabled) return "Atlas needs language services for references. Turn them on in Settings, Language Servers.";
        if (GetLspClientForFile(filePath, AtlasRelationshipService.ReferencesCapability) is null)
            return $"{Path.GetFileName(filePath)} has no language server that supports references.";
        return "The active language server does not support references for this file type. The structural map still works.";
    }

    private string DescribeAtlasCallCapability(string filePath)
    {
        if (!LspEnabled) return "Atlas needs language services for call hierarchy. Turn them on in Settings, Language Servers.";
        if (GetLspClientForFile(filePath, AtlasRelationshipService.CallHierarchyCapability) is null)
            return $"{Path.GetFileName(filePath)} has no language server that supports call hierarchy.";
        return "The active language server does not support call hierarchy for this file type. The structural map still works.";
    }

    private int BeginAtlasRelationshipRequest()
    {
        _atlasRelationshipCancellation?.Cancel();
        _atlasRelationshipCancellation?.Dispose();
        _atlasRelationshipCancellation = new CancellationTokenSource();
        _atlasRelationshipRevision++;
        return _atlasRelationshipRevision;
    }

    private bool IsAtlasRelationshipRequestCurrent(int revision, CancellationTokenSource cancellation) =>
        revision == _atlasRelationshipRevision && !cancellation.IsCancellationRequested && _atlasGraph is not null;

    private void CompleteAtlasRelationshipRequest(int revision)
    {
        if (revision != _atlasRelationshipRevision) return;
        IsAtlasRelationshipBusy = false;
        RefreshAtlasRelationshipRows();
    }

    private async Task<AtlasReferencesResult> QueryAtlasReferencesCachedAsync(AtlasRelationshipService service, AtlasNode symbol, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(symbol.FullPath)) return AtlasReferencesResult.Failed("the symbol has no file");

        var key = $"refs|{symbol.FullPath}|{symbol.Line}|{symbol.Character}";
        if (_atlasReferenceResults.TryGet(key, out var cached)) return cached;

        var result = await service.FindReferencesAsync(symbol.FullPath!, symbol.Line, symbol.Character, includeDeclaration: false, cancellationToken).ConfigureAwait(false);
        if (result.Status == AtlasQueryStatus.Success || result.Status == AtlasQueryStatus.Empty)
            _atlasReferenceResults.Set(key, result, symbol.FullPath);
        return result;
    }

    private async Task<AtlasCallResult> QueryAtlasCallsCachedAsync(AtlasRelationshipService service, AtlasNode symbol, bool incoming, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(symbol.FullPath)) return new AtlasCallResult(AtlasQueryStatus.Failed, [], "the symbol has no file");

        var key = $"{(incoming ? "callers" : "calls")}|{symbol.FullPath}|{symbol.Line}|{symbol.Character}";
        if (_atlasCallResults.TryGet(key, out var cached)) return cached;

        var result = incoming
            ? await service.FindCallersAsync(symbol.FullPath!, symbol.Line, symbol.Character, cancellationToken).ConfigureAwait(false)
            : await service.FindCallsAsync(symbol.FullPath!, symbol.Line, symbol.Character, incoming: false, cancellationToken).ConfigureAwait(false);
        if (result.Status == AtlasQueryStatus.Success || result.Status == AtlasQueryStatus.Empty)
            _atlasCallResults.Set(key, result, symbol.FullPath);
        return result;
    }

    private void ReportAtlasRelationshipProgress(int done, int pending, string? status = null) =>
        SetAtlasProgress(Math.Max(_atlasProgress, AtlasRelationshipProgressPercent(done, pending)), status);

    private static double AtlasRelationshipProgressPercent(int done, int pending)
    {
        var total = done + pending;
        if (total <= 0) return 100;
        return Math.Clamp(100.0 * done / total, 0, 100);
    }

    private AtlasNode? FindAtlasFileNode(AtlasNode node)
    {
        if (_atlasGraph is null) return null;
        if (node.Kind == AtlasNodeKind.File) return node;

        var current = node;
        for (var guard = 0; guard < 32; guard++)
        {
            if (current.Kind == AtlasNodeKind.File) return current;
            if (string.IsNullOrEmpty(current.ParentId)) return null;
            if (!_atlasGraph.TryGetNode(current.ParentId, out var parent)) return null;
            current = parent;
        }

        return null;
    }

    private async Task<bool> EnsureAtlasLspClientAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!LspEnabled || string.IsNullOrWhiteSpace(filePath)) return false;
        if (ResolveLspConfigurationForFile(filePath) is null) return false;
        if (GetLspClientForFile(filePath) is { IsInitialized: true }) return true;

        SetAtlasStatus($"Loading language services for {Path.GetFileName(filePath)}...");
        var traceClock = Stopwatch.StartNew();
        if (LspTraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "lsp-ensure", $"state=start file={Path.GetFileName(filePath)}");
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(AtlasLspStartupBudget);
        try
        {
            var text = await GetLspTargetTextAsync(filePath, startup.Token).ConfigureAwait(true);
            if (text is null) return false;

            await LspNotifyDidOpenAsync(filePath, text, startup.Token).ConfigureAwait(true);
            if (LspTraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "lsp-ensure", $"state=opened file={Path.GetFileName(filePath)} elapsedMs={traceClock.ElapsedMilliseconds}");

            var openInEditor = OpenTabs.Any(tab => !string.IsNullOrWhiteSpace(tab.Path) && FileSystemPaths.Equals(tab.Path, filePath));
            if (!openInEditor)
            {
                try { await LspNotifyDidCloseAsync(filePath).ConfigureAwait(true); }
                catch (Exception ex) { KodoDiagnostics.LogDebug("Atlas could not close its temporary language server document", ex); }
            }

            return GetLspClientForFile(filePath) is { IsInitialized: true };
        }
        catch (OperationCanceledException) when (startup.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            KodoDiagnostics.LogDebug($"Atlas language service load timed out after {AtlasLspStartupBudget.TotalSeconds:0}s for {filePath}");
            throw new TimeoutException($"Language services for {Path.GetFileName(filePath)} did not load in time");
        }
    }

    private void AtlasRelationshipRow_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<AtlasRelationshipRow>(sender) is not { } row) return;
        if (_atlasGraph is null || !_atlasGraph.TryGetNode(row.NodeId, out var node)) return;

        _atlasView?.Select(node.Id);
        _atlasView?.CenterOn(node.Id);
        UpdateAtlasSelectionText(node);
        if (node.Kind == AtlasNodeKind.Symbol)
            NavigateToAtlasSymbol(node);
        else if (node.Kind == AtlasNodeKind.File)
            NavigateToAtlasFile(node);
    }

    private void AtlasRelationshipRowContextShowInAtlas_OnClick(object? sender, RoutedEventArgs e) => AtlasRelationshipRow_OnClick(sender, e);

    private void ReturnToAtlasProjectMap()
    {
        if (_atlasGraph is null || _atlasView is null) return;

        var rootId = _atlasProjectRoot is null ? null : AtlasIds.Directory(_atlasProjectRoot);
        CollapseAtlasMap();
        if (rootId is not null)
        {
            _atlasView.Select(rootId);
            _atlasView.FitToView();
        }

        UpdateAtlasOverview();
        RefreshAtlasRelationshipRows();
        SetAtlasStatus("Returned to the project map. Relationship links stay on the map.");
    }

    private void AtlasToggleReferencesButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-toggle-references");
        IsAtlasReferencesVisible = !IsAtlasReferencesVisible;
    }

    private void AtlasToggleCallsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-toggle-calls");
        IsAtlasCallsVisible = !IsAtlasCallsVisible;
    }

    private void AtlasToggleDependenciesButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.atlas-toggle-dependencies");
        IsAtlasDependenciesVisible = !IsAtlasDependenciesVisible;
    }

    private void FocusAtlasSelectedNode()
    {
        if (_atlasSelectedNode is not { } node)
        {
            SetAtlasStatus("Select a node to focus the map on it.");
            return;
        }

        _atlasView?.FocusOn(node.Id);
        SetAtlasStatus($"Focused the map on {node.Label}.");
    }

    private bool HasAtlasReferenceAnalysis(AtlasNode? node) =>
        node is { Kind: AtlasNodeKind.Symbol, FullPath: { Length: > 0 } path } && RelationshipService.CanFindReferences(path);

    private bool HasAtlasCallAnalysis(AtlasNode? node) =>
        node is { Kind: AtlasNodeKind.Symbol, FullPath: { Length: > 0 } path } && RelationshipService.CanFindCalls(path);

    private bool HasAtlasRelationshipAnalysis(AtlasNode? node)
    {
        if (node is not { FullPath: { Length: > 0 } path }) return false;
        return LspEnabled &&
               (GetLspClientForFile(path, AtlasRelationshipService.ReferencesCapability) is not null ||
                GetLspClientForFile(path, DefinitionCapability) is not null);
    }

    private bool HasAtlasDependencyAnalysis(AtlasNode? node, bool incoming)
    {
        if (node is not { FullPath: { Length: > 0 } path }) return false;
        var capability = incoming ? AtlasRelationshipService.ReferencesCapability : DefinitionCapability;
        return LspEnabled && GetLspClientForFile(path, capability) is not null;
    }

    private bool? AtlasCaretMethodMatch(string path)
    {
        if (_atlasGraph is null || !_atlasGraph.TryGetNode(AtlasIds.File(path), out var fileNode)) return null;
        var symbols = _atlasGraph.GetChildren(fileNode.Id)
            .Where(node => node.Kind == AtlasNodeKind.Symbol)
            .ToList();
        if (symbols.Count == 0) return null;

        var line = Math.Max(0, (EditorTextBox?.TextArea?.Caret.Line ?? 1) - 1);
        var column = Math.Max(0, (EditorTextBox?.TextArea?.Caret.Column ?? 1) - 1);
        var word = GetLanguageWordAtCaret();
        var symbol = symbols
            .Where(node => node.Line == line)
            .OrderBy(node => Math.Abs(node.Character - column))
            .FirstOrDefault();
        if (symbol is null && !string.IsNullOrWhiteSpace(word))
            symbol = symbols.FirstOrDefault(node => string.Equals(node.Label, word, StringComparison.Ordinal));
        return symbol is null ? null : AtlasSymbolKinds.IsCallable(symbol.SymbolKind);
    }

    private bool AtlasPathHasReferenceAnalysis(string? path) =>
        LspEnabled && !string.IsNullOrWhiteSpace(path) && RelationshipService.CanFindReferences(path);

    private bool AtlasPathHasCallAnalysis(string? path) =>
        LspEnabled && !string.IsNullOrWhiteSpace(path) && RelationshipService.CanFindCalls(path);

    private bool AtlasPathHasDependencyAnalysis(string? path, bool incoming)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var capability = incoming ? AtlasRelationshipService.ReferencesCapability : DefinitionCapability;
        return LspEnabled && GetLspClientForFile(path, capability) is not null;
    }

    private bool AtlasPathHasRelationshipAnalysis(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return LspEnabled &&
               (GetLspClientForFile(path, AtlasRelationshipService.ReferencesCapability) is not null ||
                GetLspClientForFile(path, DefinitionCapability) is not null);
    }

    private async Task<AtlasReferencesResult> QueryAtlasLocationsAsync(
        string filePath,
        int line,
        int character,
        bool includeDeclaration,
        string method,
        CancellationToken cancellationToken)
    {
        var client = GetLspClientForFile(filePath, method);
        if (client is null) return AtlasReferencesResult.Unsupported(AtlasRelationshipText.ReferencesUnsupported);

        var wasOpen = IsLspDocumentOpen(filePath);
        try
        {
            if (!wasOpen)
            {
                var text = await GetLspTargetTextAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (text is null) return AtlasReferencesResult.Failed("the file could not be read");
                using var openTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                openTimeout.CancelAfter(AtlasRelationshipRequestTimeout);
                await LspNotifyDidOpenAsync(filePath, text, openTimeout.Token).ConfigureAwait(false);
            }

            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["textDocument"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["uri"] = FilePathToUri(filePath) },
                ["position"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["line"] = Math.Max(0, line), ["character"] = Math.Max(0, character) }
            };

            if (string.Equals(method, "textDocument/references", StringComparison.Ordinal))
                parameters["context"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["includeDeclaration"] = includeDeclaration };

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AtlasRelationshipRequestTimeout);
            var response = await client.SendRequestAsync(method, parameters, timeout.Token).ConfigureAwait(false);
            if (response is null || response.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return AtlasReferencesResult.Empty;

            var locations = AtlasRelationshipParsing.ParseLocations(response.Value);
            return locations.Count == 0
                ? AtlasReferencesResult.Empty
                : new AtlasReferencesResult(AtlasQueryStatus.Success, locations);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas '{method}' request failed for '{filePath}'", ex);
            return AtlasReferencesResult.Failed(AtlasRelationshipText.RequestFailed);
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

    private async Task<AtlasCallResult> QueryAtlasPrepareCallHierarchyAsync(string filePath, int line, int character, CancellationToken cancellationToken)
    {
        var client = GetLspClientForFile(filePath, AtlasRelationshipService.CallHierarchyCapability);
        if (client is null) return new AtlasCallResult(AtlasQueryStatus.Unsupported, [], AtlasRelationshipText.CallsUnsupported);

        var wasOpen = IsLspDocumentOpen(filePath);
        try
        {
            if (!wasOpen)
            {
                var text = await GetLspTargetTextAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (text is null) return new AtlasCallResult(AtlasQueryStatus.Failed, [], "the file could not be read");
                using var openTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                openTimeout.CancelAfter(AtlasRelationshipRequestTimeout);
                await LspNotifyDidOpenAsync(filePath, text, openTimeout.Token).ConfigureAwait(false);
            }

            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["textDocument"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["uri"] = FilePathToUri(filePath) },
                ["position"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["line"] = Math.Max(0, line), ["character"] = Math.Max(0, character) }
            };

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AtlasRelationshipRequestTimeout);
            var response = await client.SendRequestAsync("textDocument/prepareCallHierarchy", parameters, timeout.Token).ConfigureAwait(false);
            if (response is null || response.Value.ValueKind is not JsonValueKind.Array)
                return new AtlasCallResult(AtlasQueryStatus.Empty, []);

            var items = AtlasRelationshipParsing.ParseCallItems(response.Value, incoming: false);
            return items.Count == 0 ? new AtlasCallResult(AtlasQueryStatus.Empty, []) : new AtlasCallResult(AtlasQueryStatus.Success, items);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas call hierarchy prepare failed for '{filePath}'", ex);
            return new AtlasCallResult(AtlasQueryStatus.Failed, [], AtlasRelationshipText.RequestFailed);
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

    private async Task<AtlasCallResult> QueryAtlasCallHierarchyAsync(AtlasCallItem item, bool incoming, CancellationToken cancellationToken)
    {
        var method = incoming ? "callHierarchy/incomingCalls" : "callHierarchy/outgoingCalls";
        var client = GetLspClientForFile(item.FilePath, method);
        if (client is null) return new AtlasCallResult(AtlasQueryStatus.Unsupported, [], AtlasRelationshipText.CallsUnsupported);

        var wasOpen = IsLspDocumentOpen(item.FilePath);
        try
        {
            if (!wasOpen)
            {
                var text = await GetLspTargetTextAsync(item.FilePath, cancellationToken).ConfigureAwait(false);
                if (text is null) return new AtlasCallResult(AtlasQueryStatus.Failed, [], "the file could not be read");
                using var openTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                openTimeout.CancelAfter(AtlasRelationshipRequestTimeout);
                await LspNotifyDidOpenAsync(item.FilePath, text, openTimeout.Token).ConfigureAwait(false);
            }

            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal) { ["item"] = item.Raw };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AtlasRelationshipRequestTimeout);
            var response = await client.SendRequestAsync(method, parameters, timeout.Token).ConfigureAwait(false);
            if (response is null || response.Value.ValueKind is not JsonValueKind.Array)
                return new AtlasCallResult(AtlasQueryStatus.Empty, []);

            var items = AtlasRelationshipParsing.ParseCallItems(response.Value, incoming);
            return items.Count == 0 ? new AtlasCallResult(AtlasQueryStatus.Empty, []) : new AtlasCallResult(AtlasQueryStatus.Success, items);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas '{method}' request failed for '{item.FilePath}'", ex);
            return new AtlasCallResult(AtlasQueryStatus.Failed, [], AtlasRelationshipText.RequestFailed);
        }
        finally
        {
            if (!wasOpen)
            {
                try { await LspNotifyDidCloseAsync(item.FilePath).ConfigureAwait(false); }
                catch (Exception ex) { KodoDiagnostics.LogDebug("Atlas could not close its temporary language server document", ex); }
            }
        }
    }

    private async Task<IReadOnlyList<(int Line, int Character, AtlasResolvedLocation Target)>?> QueryAtlasDefinitionsAsync(
        string filePath,
        IReadOnlyList<(int Line, int Character)> positions,
        CancellationToken cancellationToken)
    {
        var client = GetLspClientForFile(filePath, "textDocument/definition");
        if (client is null || positions.Count == 0) return null;

        var wasOpen = IsLspDocumentOpen(filePath);
        var results = new List<(int Line, int Character, AtlasResolvedLocation Target)>();
        try
        {
            if (!wasOpen)
            {
                var text = await GetLspTargetTextAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (text is null) return null;
                using var openTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                openTimeout.CancelAfter(AtlasRelationshipRequestTimeout);
                await LspNotifyDidOpenAsync(filePath, text, openTimeout.Token).ConfigureAwait(false);
            }

            var failures = 0;
            for (var positionIndex = 0; positionIndex < positions.Count; positionIndex++)
            {
                var (line, character) = positions[positionIndex];
                cancellationToken.ThrowIfCancellationRequested();
                SetAtlasProgress(25 + 65.0 * positionIndex / positions.Count);
                try
                {
                    var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["textDocument"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["uri"] = FilePathToUri(filePath) },
                        ["position"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["line"] = Math.Max(0, line), ["character"] = Math.Max(0, character) }
                    };

                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    var response = await client.SendRequestAsync("textDocument/definition", parameters, timeout.Token).ConfigureAwait(false);
                    if (response is null || response.Value.ValueKind is JsonValueKind.Null)
                        continue;

                    var locations = AtlasRelationshipParsing.ParseLocations(response.Value);
                    if (locations.Count == 0) continue;

                    var location = locations[0];
                    results.Add((line, character, new AtlasResolvedLocation(
                        location.FilePath,
                        location.Line,
                        location.Character,
                        Path.GetFileNameWithoutExtension(location.FilePath),
                        0,
                        location.EndLine,
                        location.EndCharacter,
                        AtlasProvenance.LanguageServer)));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    KodoDiagnostics.LogDebug($"Atlas definition request failed for '{filePath}'", ex);
                    if (++failures >= 3) return results;
                }
                finally
                {
                    SetAtlasProgress(25 + 65.0 * (positionIndex + 1) / positions.Count);
                }
            }

            return results;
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

    private readonly List<AtlasMapLink> _atlasCodebaseMapEdges = new();
    private readonly HashSet<string> _atlasCodebaseMapKeys = new(StringComparer.Ordinal);
    private CancellationTokenSource? _atlasCodebaseMapCancellation;
    private bool _atlasCodebaseMapInProgress;

    private void SetAtlasCodebaseMapInProgress(bool value)
    {
        if (_atlasCodebaseMapInProgress == value) return;
        _atlasCodebaseMapInProgress = value;
        OnPropertyChanged(nameof(IsAtlasBusy));
        OnPropertyChanged(nameof(IsAtlasCodebaseMapInProgress));
    }

    private void AtlasMapCodebaseButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_atlasCodebaseMapInProgress)
        {
            _atlasCodebaseMapCancellation?.Cancel();
            return;
        }

        RecordPassiveAction("cmd.atlas-map-codebase");
        _ = MapAtlasCodebaseAsync();
    }

    private async Task MapAtlasCodebaseAsync()
    {
        if (_atlasGraph is null)
        {
            SetAtlasStatus("Open a folder to map its files.");
            return;
        }

        if (!LspEnabled)
        {
            SetAtlasStatus("Atlas needs language services to map the codebase. Turn them on in Settings, Language Servers.");
            return;
        }

        var files = _atlasGraph.Nodes.Values
            .Where(node => node.Kind == AtlasNodeKind.File && !string.IsNullOrWhiteSpace(node.FullPath))
            .Select(node => node.FullPath!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (files.Count == 0)
        {
            SetAtlasStatus("This project has no files to map.");
            return;
        }

        _atlasCodebaseMapCancellation?.Cancel();
        _atlasCodebaseMapCancellation?.Dispose();
        _atlasCodebaseMapCancellation = new CancellationTokenSource();
        var cancellation = _atlasCodebaseMapCancellation;
        SetAtlasCodebaseMapInProgress(true);
        BeginAtlasCodebaseMapProgress();
        BeginAtlasProgress($"Mapping 0 of {files.Count:N0} files...");
        SetAtlasStatus("Mapping the codebase. Click Map Codebase again to stop.");

        var revision = BeginAtlasRelationshipRequest();
        IsAtlasRelationshipBusy = true;
        var links = new Dictionary<string, AtlasMapLink>(StringComparer.Ordinal);
        var plan = new AtlasRelationshipPlan();
        try
        {
            var addedSymbols = 0;
            var phaseOneFailures = 0;
            for (var index = 0; index < files.Count; index++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var filePath = files[index];
                if (phaseOneFailures < MaximumAtlasMapPhaseOneFailures)
                {
                    try
                    {
                        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                        startup.CancelAfter(AtlasMapStartupTimeout);
                        await EnsureAtlasLspClientAsync(filePath, startup.Token).ConfigureAwait(true);
                    }
                    catch (TimeoutException)
                    {
                    }
                    catch (OperationCanceledException) when (!cancellation.Token.IsCancellationRequested)
                    {
                        phaseOneFailures++;
                    }
                }

                if (_atlasGraph is not null && _atlasGraph.TryGetNode(AtlasIds.File(filePath), out var fileNode))
                {
                    try
                    {
                        using var symbolTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                        symbolTimeout.CancelAfter(AtlasMapSymbolTimeout);
                        addedSymbols += await EnsureAtlasCodebaseSymbolsAsync(
                            fileNode,
                            symbolTimeout.Token,
                            allowLanguageServer: phaseOneFailures < MaximumAtlasMapPhaseOneFailures).ConfigureAwait(true);
                    }
                    catch (TimeoutException)
                    {
                        phaseOneFailures++;
                    }
                    catch (OperationCanceledException) when (!cancellation.Token.IsCancellationRequested)
                    {
                        phaseOneFailures++;
                    }
                }

                SetAtlasCodebaseMapProgress(
                    20.0 * (index + 1) / files.Count,
                    $"Reading symbols ({index + 1:N0} of {files.Count:N0})...");
            }

            if (cancellation.Token.IsCancellationRequested || _atlasGraph is null) return;

            var context = BuildAtlasMapContext(files);
            var aggregate = await RunAtlasCodebaseMapAsync(context, revision, cancellation.Token).ConfigureAwait(true);
            links = aggregate.Links;
            plan = aggregate.Plan;
            if (cancellation.Token.IsCancellationRequested || _atlasGraph is null) throw new OperationCanceledException(cancellation.Token);

            ReplaceAtlasCodebaseMap(links);
            _atlasView?.SetCodebaseMap(_atlasCodebaseMapEdges, refreshLayout: false);
            if (plan.CreatedNodeIds.Count > 0 || plan.Relationships.Count > 0)
                ApplyAtlasRelationshipPlan(plan, expand: false);
            else if (addedSymbols > 0)
            {
                _atlasView?.SetExpanded(_atlasExpanded);
                _atlasView?.RefreshLayout();
                UpdateAtlasOverview();
            }
            else
            {
                _atlasView?.RefreshLayout();
            }

            foreach (var completedPath in aggregate.CompletedFilePaths)
            {
                var fileId = AtlasIds.File(completedPath);
                _atlasRelationshipExpansions.Add($"deps-out|{fileId}");
                if (RelationshipService.CanFindReferences(completedPath))
                    _atlasRelationshipExpansions.Add($"deps-in|{fileId}");
            }

            SetAtlasCodebaseMapProgress(100);
            SaveSettings();
            var summary = string.Join(", ", Enum.GetValues<AtlasMapLinkKind>()
                .Select(kind => (Kind: kind, Count: links.Values.Count(link => link.Kind == kind)))
                .Where(item => item.Count > 0)
                .Select(item => $"{item.Count:N0} {AtlasMapLinkKinds.Label(item.Kind)}"));
            var detail = summary.Length == 0 ? string.Empty : $" ({summary})";
            var skipped = aggregate.DisabledClientCount > 0 ? " Some language servers stopped responding, so their files were skipped." : string.Empty;
            SetAtlasStatus($"Codebase map ready: {_atlasCodebaseMapEdges.Count:N0} file links and {_atlasGraph.RelationshipCount:N0} relationships across {files.Count:N0} files{detail}.{skipped}");
        }
        catch (OperationCanceledException)
        {
            if (revision == _atlasRelationshipRevision && _atlasGraph is not null)
            {
                ReplaceAtlasCodebaseMap(links);
                _atlasView?.SetCodebaseMap(_atlasCodebaseMapEdges, refreshLayout: false);
                if (plan.CreatedNodeIds.Count > 0 || plan.Relationships.Count > 0)
                    ApplyAtlasRelationshipPlan(plan, expand: false);
                else
                    _atlasView?.RefreshLayout();
                SetAtlasStatus("Codebase mapping stopped. The links found so far stay on the map.");
            }
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas codebase mapping failed", ex);
            if (revision == _atlasRelationshipRevision && _atlasGraph is not null)
                SetAtlasStatus($"Atlas could not map the codebase: {ex.Message}");
        }
        finally
        {
            EndAtlasCodebaseMapProgress();
            SetAtlasCodebaseMapInProgress(false);
            CompleteAtlasRelationshipRequest(revision);
            EndAtlasProgress();
        }
    }

    private async Task<int> EnsureAtlasCodebaseSymbolsAsync(
        AtlasNode fileNode,
        CancellationToken cancellationToken,
        bool allowLanguageServer = true)
    {
        if (_atlasGraph is null || string.IsNullOrWhiteSpace(fileNode.FullPath)) return 0;
        if (_atlasGraph.GetChildren(fileNode.Id).Any(child => child.Kind == AtlasNodeKind.Symbol)) return 0;

        var filePath = fileNode.FullPath!;
        var result = await FetchAtlasSymbolsAsync(filePath, cancellationToken, allowLanguageServer: allowLanguageServer).ConfigureAwait(true);
        if (result.Symbols is not { Count: > 0 }) return 0;
        if (_atlasRelationshipSymbols.Count >= MaximumAtlasDocumentSymbolCache)
            _atlasRelationshipSymbols.Clear();
        _atlasRelationshipSymbols[filePath] = (DateTime.UtcNow, result.Symbols);
        return AddAtlasSymbols(fileNode.Id, filePath, result.Symbols, result.Provenance, fileNode.Depth + 1);
    }

    private AtlasMapContext BuildAtlasMapContext(IReadOnlyList<string> files)
    {
        var fileIds = new Dictionary<string, string>(FileSystemPaths.Comparer);
        var filePathsById = new Dictionary<string, string>(StringComparer.Ordinal);
        var symbolsByPath = new Dictionary<string, List<AtlasMapSymbolSnapshot>>(FileSystemPaths.Comparer);
        var symbolsByFile = new Dictionary<string, IReadOnlyList<AtlasMapSymbolSnapshot>>(StringComparer.Ordinal);
        var works = new List<AtlasMapFileWork>(files.Count);
        if (_atlasGraph is null) return new(works, fileIds, filePathsById, symbolsByFile, AtlasSourceScan.CreateIndex([]));

        foreach (var filePath in files)
        {
            var fileId = AtlasIds.File(filePath);
            if (!_atlasGraph.TryGetNode(fileId, out _)) continue;
            fileIds[filePath] = fileId;
            filePathsById[fileId] = filePath;
            symbolsByPath[filePath] = [];
        }

        foreach (var node in _atlasGraph.Nodes.Values)
        {
            if (node.Kind != AtlasNodeKind.Symbol || string.IsNullOrWhiteSpace(node.FullPath)) continue;
            if (!symbolsByPath.TryGetValue(node.FullPath!, out var symbols)) continue;
            symbols.Add(new AtlasMapSymbolSnapshot(
                node.Id, node.Line, node.Character, node.EndLine, node.EndCharacter, node.SymbolKind));
        }

        foreach (var filePath in files)
        {
            if (!fileIds.TryGetValue(filePath, out var fileId)) continue;
            if (!symbolsByPath.TryGetValue(filePath, out var symbols)) continue;
            symbolsByFile[fileId] = symbols;
            works.Add(new AtlasMapFileWork(fileId, filePath, symbols, GetLspClientForFile(filePath, DefinitionCapability)));
        }

        var declarations = CollectAtlasCandidateDeclarations();
        return new(works, fileIds, filePathsById, symbolsByFile, AtlasSourceScan.CreateIndex(declarations));
    }

    private async Task<AtlasMapAggregate> RunAtlasCodebaseMapAsync(
        AtlasMapContext context,
        int revision,
        CancellationToken cancellationToken)
    {
        var outputs = new AtlasMapFileOutput?[context.Files.Count];
        var state = new AtlasMapLspState();
        using var lspGate = new SemaphoreSlim(MaximumAtlasMapLspRequests);
        var next = -1;
        var completed = 0;
        long lastPost = 0;

        void ReportProgress()
        {
            if (context.Files.Count == 0) return;
            var now = Environment.TickCount64;
            var previous = Interlocked.Read(ref lastPost);
            if (now - previous < 120) return;
            if (Interlocked.CompareExchange(ref lastPost, now, previous) != previous) return;
            var done = Volatile.Read(ref completed);
            var value = 20.0 + 80.0 * done / context.Files.Count;
            var status = $"Mapping {done:N0} of {context.Files.Count:N0} files...";
            Dispatcher.UIThread.Post(() =>
            {
                if (revision != _atlasRelationshipRevision || !_atlasCodebaseMapInProgress) return;
                SetAtlasCodebaseMapProgress(value, status);
            });
        }

        var workerCount = Math.Clamp(Environment.ProcessorCount / 2, 2, MaximumAtlasMapWorkers);
        var workers = new Task[workerCount];
        for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
        {
            workers[workerIndex] = Task.Run(async () =>
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var index = Interlocked.Increment(ref next);
                    if (index >= context.Files.Count) break;
                    var work = context.Files[index];
                    try
                    {
                        outputs[index] = await ProcessAtlasMapFileAsync(work, context, lspGate, state, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        KodoDiagnostics.LogDebug($"Atlas codebase map failed for '{work.FilePath}'", ex);
                        outputs[index] = AtlasMapFileOutput.Empty;
                    }
                    Interlocked.Increment(ref completed);
                    ReportProgress();
                }
            }, CancellationToken.None);
        }

        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Atlas codebase map worker failed", ex);
        }

        return BuildAtlasMapAggregate(context, outputs, revision, state);
    }

    private async Task<AtlasMapFileOutput> ProcessAtlasMapFileAsync(
        AtlasMapFileWork work,
        AtlasMapContext context,
        SemaphoreSlim lspGate,
        AtlasMapLspState state,
        CancellationToken cancellationToken)
    {
        string text;
        try
        {
            if (!File.Exists(work.FilePath)) return AtlasMapFileOutput.Empty;
            if (new FileInfo(work.FilePath).Length > MaximumAtlasDependencyFileLength) return AtlasMapFileOutput.Empty;
            text = await File.ReadAllTextAsync(work.FilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Atlas codebase map could not read '{work.FilePath}'", ex);
            return AtlasMapFileOutput.Empty;
        }

        var client = work.Client;
        if (client is null || state.IsDisabled(client))
            return new AtlasMapFileOutput([], Completed: false);

        var matches = context.DeclarationIndex.FindIdentifiers(
            text, AtlasRelationshipLimits.MaximumCodebaseMapIdentifiersPerFile, work.FilePath);
        if (matches.Count == 0) return new AtlasMapFileOutput([], Completed: true);

        var encoding = client.PositionEncoding;
        var positions = new List<AtlasMapPosition>(matches.Count);
        foreach (var match in matches)
        {
            var (line, character) = LspPath.OffsetToLspPosition(text, match.Offset, encoding);
            positions.Add(new AtlasMapPosition(line, character, match, IsAtlasCallMatch(text, match.Offset + match.Name.Length)));
        }

        var definitions = await QueryAtlasMapDefinitionsAsync(work, text, positions, lspGate, state, cancellationToken).ConfigureAwait(false);
        if (definitions.Count == 0)
            return new AtlasMapFileOutput([], Completed: !state.IsDisabled(client));

        var edges = new List<AtlasMapDefinitionEdge>(definitions.Count);
        foreach (var definition in definitions)
        {
            if (string.IsNullOrWhiteSpace(definition.TargetFilePath)) continue;
            if (!context.FileIds.TryGetValue(definition.TargetFilePath, out var targetFileId))
            {
                var fullPath = SafeAtlasFullPath(definition.TargetFilePath);
                if (fullPath is null || !context.FileIds.TryGetValue(fullPath, out targetFileId)) continue;
            }
            if (string.Equals(targetFileId, work.FileId, StringComparison.Ordinal)) continue;

            var position = definition.Position;
            var sourceSymbol = FindAtlasContainingSymbol(work.Symbols, position.Line, position.Character);
            var targetSymbols = context.SymbolsByFile.TryGetValue(targetFileId, out var knownTargets) ? knownTargets : [];
            var targetSymbol = FindAtlasTargetSymbol(targetSymbols, definition.TargetLine, definition.TargetCharacter);
            var targetPath = context.FilePathsById.TryGetValue(targetFileId, out var knownTargetPath) ? knownTargetPath : definition.TargetFilePath;
            edges.Add(new AtlasMapDefinitionEdge(
                work.FileId,
                targetFileId,
                work.FilePath,
                position.Line,
                position.Character,
                AtlasMapLinkKinds.ForSymbolKind(position.Match.Declaration.SymbolKind),
                position.IsCall,
                sourceSymbol?.Id,
                sourceSymbol is not null && AtlasSymbolKinds.IsCallable(sourceSymbol.SymbolKind),
                targetSymbol?.Id,
                targetSymbol is not null && AtlasSymbolKinds.IsCallable(targetSymbol.SymbolKind),
                targetPath,
                definition.TargetLine,
                definition.TargetCharacter));
        }

        return new AtlasMapFileOutput(edges, Completed: !state.IsDisabled(client));
    }

    private async Task<IReadOnlyList<AtlasMapDefinitionResult>> QueryAtlasMapDefinitionsAsync(
        AtlasMapFileWork work,
        string text,
        IReadOnlyList<AtlasMapPosition> positions,
        SemaphoreSlim lspGate,
        AtlasMapLspState state,
        CancellationToken cancellationToken)
    {
        var client = work.Client;
        if (client is null || positions.Count == 0) return [];

        var wasOpen = IsLspDocumentOpen(work.FilePath);
        try
        {
            if (!wasOpen)
            {
                using var openTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                openTimeout.CancelAfter(AtlasMapLspTimeout);
                await LspNotifyDidOpenAsync(work.FilePath, text, openTimeout.Token).ConfigureAwait(false);
            }

            var tasks = new Task<AtlasMapDefinitionResult?>[positions.Count];
            for (var index = 0; index < positions.Count; index++)
                tasks[index] = QueryAtlasMapDefinitionAsync(work, client, positions[index], lspGate, state, cancellationToken);

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            var definitions = new List<AtlasMapDefinitionResult>(results.Length);
            foreach (var result in results)
                if (result is not null) definitions.Add(result);
            return definitions;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            state.RecordFailure(client);
            return [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            state.RecordFailure(client);
            KodoDiagnostics.LogDebug($"Atlas codebase map could not open '{work.FilePath}'", ex);
            return [];
        }
        finally
        {
            if (!wasOpen)
            {
                try { await LspNotifyDidCloseAsync(work.FilePath).ConfigureAwait(false); }
                catch (Exception ex) { KodoDiagnostics.LogDebug("Atlas could not close its temporary language server document", ex); }
            }
        }
    }

    private async Task<AtlasMapDefinitionResult?> QueryAtlasMapDefinitionAsync(
        AtlasMapFileWork work,
        LspClient client,
        AtlasMapPosition position,
        SemaphoreSlim lspGate,
        AtlasMapLspState state,
        CancellationToken cancellationToken)
    {
        await lspGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (state.IsDisabled(client)) return null;
            cancellationToken.ThrowIfCancellationRequested();

            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["textDocument"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["uri"] = FilePathToUri(work.FilePath) },
                ["position"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["line"] = Math.Max(0, position.Line),
                    ["character"] = Math.Max(0, position.Character)
                }
            };

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(AtlasMapLspTimeout);
                var response = await client.SendRequestAsync("textDocument/definition", parameters, timeout.Token).ConfigureAwait(false);
                if (response is null || response.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;

                var locations = AtlasRelationshipParsing.ParseLocations(response.Value);
                if (locations.Count == 0) return null;
                var location = locations[0];
                return new AtlasMapDefinitionResult(position, location.FilePath, location.Line, location.Character);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                state.RecordFailure(client);
                KodoDiagnostics.LogDebug($"Atlas codebase map definition request failed for '{work.FilePath}'", ex);
                return null;
            }
        }
        finally
        {
            lspGate.Release();
        }
    }

    private AtlasMapAggregate BuildAtlasMapAggregate(
        AtlasMapContext context,
        AtlasMapFileOutput?[] outputs,
        int revision,
        AtlasMapLspState state)
    {
        var links = new Dictionary<string, AtlasMapLink>(StringComparer.Ordinal);
        var plan = new AtlasRelationshipPlan();
        var completedFiles = new List<string>();
        for (var index = 0; index < outputs.Length; index++)
        {
            var output = outputs[index];
            if (output is null) continue;
            if (output.Completed && index < context.Files.Count)
                completedFiles.Add(context.Files[index].FilePath);

            foreach (var edge in output.Edges)
            {
                AddAtlasCodebaseMapLink(links, edge.SourceFileId, edge.TargetFileId, edge.MapKind);
                plan.AddRelationship(new AtlasRelationship(
                    edge.SourceFileId,
                    edge.TargetFileId,
                    AtlasRelationKind.DependsOn,
                    AtlasProvenance.LanguageServer,
                    edge.SourcePath,
                    edge.SourceLine,
                    edge.SourceCharacter,
                    edge.TargetPath,
                    edge.TargetLine,
                    edge.TargetCharacter,
                    Revision: revision));

                if (edge.TargetSymbolId is null) continue;
                plan.AddRelationship(new AtlasRelationship(
                    edge.SourceSymbolId ?? edge.SourceFileId,
                    edge.TargetSymbolId,
                    AtlasRelationKind.References,
                    AtlasProvenance.LanguageServer,
                    edge.SourcePath,
                    edge.SourceLine,
                    edge.SourceCharacter,
                    edge.TargetPath,
                    edge.TargetLine,
                    edge.TargetCharacter,
                    Revision: revision));

                if (edge.IsCall && edge.SourceCallable && edge.TargetCallable && edge.SourceSymbolId is not null)
                    plan.AddRelationship(new AtlasRelationship(
                        edge.SourceSymbolId,
                        edge.TargetSymbolId,
                        AtlasRelationKind.Calls,
                        AtlasProvenance.LanguageServer,
                        edge.SourcePath,
                        edge.SourceLine,
                        edge.SourceCharacter,
                        edge.TargetPath,
                        edge.TargetLine,
                        edge.TargetCharacter,
                        Revision: revision));
            }
        }

        return new AtlasMapAggregate(links, plan, completedFiles, state.DisabledClientCount);
    }

    private static string? SafeAtlasFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return null; }
    }

    private static bool IsAtlasCallMatch(string text, int offset)
    {
        while (offset < text.Length && char.IsWhiteSpace(text[offset])) offset++;
        return offset < text.Length && text[offset] == '(';
    }

    private static AtlasMapSymbolSnapshot? FindAtlasContainingSymbol(
        IReadOnlyList<AtlasMapSymbolSnapshot> symbols,
        int line,
        int character)
    {
        AtlasMapSymbolSnapshot? best = null;
        foreach (var symbol in symbols)
        {
            if (line < symbol.Line || (symbol.EndLine > 0 && line > symbol.EndLine)) continue;
            if (line == symbol.Line && character < symbol.Character) continue;
            if (line == symbol.EndLine && symbol.EndLine > 0 && character > symbol.EndCharacter) continue;
            if (best is null || IsTighterAtlasRange(symbol, best)) best = symbol;
        }
        return best;
    }

    private static AtlasMapSymbolSnapshot? FindAtlasTargetSymbol(
        IReadOnlyList<AtlasMapSymbolSnapshot> symbols,
        int line,
        int character)
    {
        foreach (var symbol in symbols)
            if (symbol.Line == line && symbol.Character == character) return symbol;
        return FindAtlasContainingSymbol(symbols, line, character);
    }

    private static bool IsTighterAtlasRange(AtlasMapSymbolSnapshot candidate, AtlasMapSymbolSnapshot current)
    {
        var candidateSpan = (long)(candidate.EndLine - candidate.Line) * 100000 + (candidate.EndCharacter - candidate.Character);
        var currentSpan = (long)(current.EndLine - current.Line) * 100000 + (current.EndCharacter - current.Character);
        return candidateSpan < currentSpan;
    }

    private sealed class AtlasMapLspState
    {
        private readonly object _lock = new();
        private readonly Dictionary<LspClient, int> _failures = new();

        public int DisabledClientCount
        {
            get
            {
                lock (_lock)
                {
                    var count = 0;
                    foreach (var value in _failures.Values)
                        if (value < 0) count++;
                    return count;
                }
            }
        }

        public bool IsDisabled(LspClient client)
        {
            lock (_lock) return _failures.TryGetValue(client, out var value) && value < 0;
        }

        public void RecordFailure(LspClient client)
        {
            lock (_lock)
            {
                var count = _failures.TryGetValue(client, out var value) ? Math.Max(0, value) + 1 : 1;
                _failures[client] = count >= MaximumAtlasMapLspFailures ? -1 : count;
            }
        }
    }

    private sealed record AtlasMapContext(
        IReadOnlyList<AtlasMapFileWork> Files,
        IReadOnlyDictionary<string, string> FileIds,
        IReadOnlyDictionary<string, string> FilePathsById,
        IReadOnlyDictionary<string, IReadOnlyList<AtlasMapSymbolSnapshot>> SymbolsByFile,
        AtlasSourceIndex DeclarationIndex);

    private sealed record AtlasMapFileWork(
        string FileId,
        string FilePath,
        IReadOnlyList<AtlasMapSymbolSnapshot> Symbols,
        LspClient? Client);

    private sealed record AtlasMapFileOutput(IReadOnlyList<AtlasMapDefinitionEdge> Edges, bool Completed)
    {
        public static AtlasMapFileOutput Empty { get; } = new([], false);
    }

    private sealed record AtlasMapAggregate(
        Dictionary<string, AtlasMapLink> Links,
        AtlasRelationshipPlan Plan,
        IReadOnlyList<string> CompletedFilePaths,
        int DisabledClientCount);

    private sealed record AtlasMapSymbolSnapshot(
        string Id,
        int Line,
        int Character,
        int EndLine,
        int EndCharacter,
        int SymbolKind);

    private readonly record struct AtlasMapPosition(int Line, int Character, AtlasIdentifierMatch Match, bool IsCall);

    private sealed record AtlasMapDefinitionResult(AtlasMapPosition Position, string TargetFilePath, int TargetLine, int TargetCharacter);

    private sealed record AtlasMapDefinitionEdge(
        string SourceFileId,
        string TargetFileId,
        string SourcePath,
        int SourceLine,
        int SourceCharacter,
        AtlasMapLinkKind MapKind,
        bool IsCall,
        string? SourceSymbolId,
        bool SourceCallable,
        string? TargetSymbolId,
        bool TargetCallable,
        string TargetPath,
        int TargetLine,
        int TargetCharacter);

    private static void AddAtlasCodebaseMapLink(
        Dictionary<string, AtlasMapLink> links, string sourceId, string targetId, AtlasMapLinkKind kind)
    {
        if (string.Equals(sourceId, targetId, StringComparison.Ordinal)) return;
        var key = AtlasCodebaseMapKey(sourceId, targetId, kind);
        if (links.TryGetValue(key, out var existing))
        {
            links[key] = existing with { Weight = existing.Weight + 1 };
            return;
        }

        links[key] = new AtlasMapLink(sourceId, targetId, kind, 1);
    }

    private static string AtlasCodebaseMapKey(string sourceId, string targetId, AtlasMapLinkKind kind) =>
        string.Concat(sourceId, "\u001f", targetId, "\u001f", ((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture));

    private void ReplaceAtlasCodebaseMap(IReadOnlyDictionary<string, AtlasMapLink> links)
    {
        _atlasCodebaseMapEdges.Clear();
        _atlasCodebaseMapKeys.Clear();
        foreach (var link in links.Values)
        {
            var key = AtlasCodebaseMapKey(link.SourceId, link.TargetId, link.Kind);
            if (!_atlasCodebaseMapKeys.Add(key)) continue;
            _atlasCodebaseMapEdges.Add(link);
        }
    }

    private void RestoreAtlasSavedCodebaseMap(AtlasGraph graph)
    {
        if (_startupAtlasMapEdges.Count == 0) return;

        _atlasCodebaseMapEdges.Clear();
        _atlasCodebaseMapKeys.Clear();
        var skippedLegacy = false;
        foreach (var edge in _startupAtlasMapEdges)
        {
            if (edge.Version < 1)
            {
                skippedLegacy = true;
                continue;
            }
            if (!graph.TryGetNode(edge.SourceId, out _)) continue;
            if (!graph.TryGetNode(edge.TargetId, out _)) continue;
            if (!Enum.IsDefined(typeof(AtlasMapLinkKind), edge.Kind)) continue;
            var link = new AtlasMapLink(edge.SourceId, edge.TargetId, (AtlasMapLinkKind)edge.Kind, Math.Clamp(edge.Weight, 1, 10_000));
            var key = AtlasCodebaseMapKey(link.SourceId, link.TargetId, link.Kind);
            if (!_atlasCodebaseMapKeys.Add(key)) continue;
            _atlasCodebaseMapEdges.Add(link);
        }

        if (skippedLegacy)
            KodoDiagnostics.LogDebug("Atlas skipped a saved codebase map from an older format.");
    }

    private void ApplyAtlasCodebaseMapToGraph(AtlasGraph graph)
    {
        if (_atlasCodebaseMapEdges.Count == 0)
        {
            _atlasCodebaseMapKeys.Clear();
            _atlasView?.ClearCodebaseMap();
            return;
        }

        _atlasCodebaseMapKeys.Clear();
        var kept = new List<AtlasMapLink>(_atlasCodebaseMapEdges.Count);
        foreach (var link in _atlasCodebaseMapEdges)
        {
            if (!graph.TryGetNode(link.SourceId, out _)) continue;
            if (!graph.TryGetNode(link.TargetId, out _)) continue;
            var key = AtlasCodebaseMapKey(link.SourceId, link.TargetId, link.Kind);
            if (!_atlasCodebaseMapKeys.Add(key)) continue;
            kept.Add(link);
        }

        _atlasCodebaseMapEdges.Clear();
        _atlasCodebaseMapEdges.AddRange(kept);
        _atlasView?.SetCodebaseMap(_atlasCodebaseMapEdges);
    }

    private void PruneAtlasCodebaseMap()
    {
        if (_atlasGraph is null || _atlasCodebaseMapEdges.Count == 0) return;

        _atlasCodebaseMapKeys.Clear();
        var kept = new List<AtlasMapLink>(_atlasCodebaseMapEdges.Count);
        foreach (var link in _atlasCodebaseMapEdges)
        {
            if (!_atlasGraph.TryGetNode(link.SourceId, out _)) continue;
            if (!_atlasGraph.TryGetNode(link.TargetId, out _)) continue;
            var key = AtlasCodebaseMapKey(link.SourceId, link.TargetId, link.Kind);
            if (!_atlasCodebaseMapKeys.Add(key)) continue;
            kept.Add(link);
        }

        if (kept.Count == _atlasCodebaseMapEdges.Count) return;
        _atlasCodebaseMapEdges.Clear();
        _atlasCodebaseMapEdges.AddRange(kept);
        _atlasView?.SetCodebaseMap(_atlasCodebaseMapEdges);
    }

    private void ClearAtlasCodebaseMap()
    {
        _atlasCodebaseMapCancellation?.Cancel();
        SetAtlasCodebaseMapInProgress(false);
        _atlasCodebaseMapEdges.Clear();
        _atlasCodebaseMapKeys.Clear();
        _atlasView?.ClearCodebaseMap();
    }

    private sealed class AtlasRelationshipHost(MainWindow window) : IAtlasRelationshipHost
    {
        public bool AnalysisAvailable => window.LspEnabled;

        public bool Supports(string capability, string filePath) =>
            window.GetLspClientForFile(filePath, capability) is { IsInitialized: true };

        public Task<AtlasReferencesResult> FindReferencesAsync(string filePath, int line, int character, bool includeDeclaration, CancellationToken cancellationToken) =>
            window.QueryAtlasLocationsAsync(filePath, line, character, includeDeclaration, "textDocument/references", cancellationToken);

        public Task<AtlasReferencesResult> FindDefinitionAsync(string filePath, int line, int character, CancellationToken cancellationToken) =>
            window.QueryAtlasLocationsAsync(filePath, line, character, includeDeclaration: false, "textDocument/definition", cancellationToken);

        public Task<AtlasCallResult> PrepareCallHierarchyAsync(string filePath, int line, int character, CancellationToken cancellationToken) =>
            window.QueryAtlasPrepareCallHierarchyAsync(filePath, line, character, cancellationToken);

        public Task<AtlasCallResult> IncomingCallsAsync(AtlasCallItem item, CancellationToken cancellationToken) =>
            window.QueryAtlasCallHierarchyAsync(item, incoming: true, cancellationToken);

        public Task<AtlasCallResult> OutgoingCallsAsync(AtlasCallItem item, CancellationToken cancellationToken) =>
            window.QueryAtlasCallHierarchyAsync(item, incoming: false, cancellationToken);
    }
}
