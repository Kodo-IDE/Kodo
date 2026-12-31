// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Kodo.Atlas;

internal sealed class AtlasGraphView : Control
{
    private const double MinScale = 0.06;
    private const double MaxScale = 2.6;
    private const double FocusMaxScale = 1.6;
    private const double WheelZoomStep = 1.12;
    private const double FastWheelZoomStep = 1.35;
    private const double DetailScale = 0.5;
    private const double DragThreshold = 4;
    private const double FolderWidth = 264;
    private const double FolderHeight = 32;
    private const double FileWidth = 248;
    private const double FileHeight = 28;
    private const double SymbolWidth = 180;
    private const double SymbolHeight = 24;
    private const double SymbolLabelRightPadding = 30;
    private const double SymbolBadgeSize = 14;
    private const double SymbolIconSize = 10;
    private const double IconSlotLeft = 6;
    private const double IconSlotWidth = 32;
    private const double IconSlotHeight = 15;
    private const double FolderIconSize = 15;
    private const double LabelLeft = 44;
    private const double SymbolLabelLeft = 26;
    private const double ChevronRadius = 4.5;
    private const double ChevronOffset = 10;
    private const double GridStep = 32;
    private const int MaximumGridDots = 6000;
    private const double EdgeClearance = 10;
    private const int MaximumCrossingNodes = 600;
    private const int MaximumCrossingRelationships = 200;

    private enum AtlasNodeMove
    {
        Down,
        Up,
        Right,
        Left,
    }
    private const double CodebaseMapSpreadX = 1.3;
    private const double CodebaseMapSpreadY = 1.4;
    private const double PanVisibleMargin = 80;
    private const int MaximumCodebaseMapEdges = 2000;
    private const int CodebaseMapWeightLevels = 3;

    private static readonly Typeface UiTypeface = Typeface.Default;
    private static readonly Typeface IconTypeface = new(new FontFamily("JetBrains Mono,DejaVu Sans Mono,Ubuntu Mono,Noto Sans Mono,Cascadia Code,Consolas,Menlo,Monospace"));
    private static readonly double ExplorerIconFontSize = KodoDesignTokens.BodyFontSize * 15 / 16;
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor GrabCursor = new(StandardCursorType.SizeAll);

    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _symbolsUnavailable = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandable = new(StringComparer.Ordinal);
    private readonly HashSet<string> _filterMatches = new(StringComparer.Ordinal);
    private readonly HashSet<string> _filterVisible = new(StringComparer.Ordinal);
    private readonly HashSet<string> _connected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (List<Point> Path, AtlasRelationship Relationship)> _edgeGeometry = new(StringComparer.Ordinal);
    private readonly List<AtlasRelationship> _layoutRelationships = new();
    private readonly List<AtlasMapLink> _codebaseMap = new();
    private readonly List<(List<Point> Path, Rect Bounds, string Tooltip)> _codebaseMapHitPaths = new();
    private readonly Dictionary<string, Point> _manualPositions = new(StringComparer.Ordinal);
    private StreamGeometry?[] _codebaseMapGeometries = [];
    private bool _codebaseMapGeometryDirty = true;
    private readonly Dictionary<string, FormattedText> _labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _symbolWidths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _icons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IImage> _symbolImages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _childCounts = new(StringComparer.Ordinal);

    private AtlasGraph? _graph;
    private string? _rootId;
    private string? _rootPath;
    private AtlasLayoutResult _layout = AtlasLayoutResult.Empty;
    private AtlasLayoutNode[] _entries = [];
    private string? _selectedId;
    private string? _hoverId;
    private string? _hoverEdgeKey;
    private string? _hoverMapLinkTooltip;
    private AtlasRelationshipFilter _relationshipFilter = AtlasRelationshipFilter.All;
    private bool _needsFit;
    private bool _showGrid = true;
    private bool _isPointerDown;
    private bool _isPanning;
    private bool _isDraggingNode;
    private string? _dragNodeId;
    private Point _dragOffsetWorld;
    private Point _pressPoint;
    private Point _lastPanPoint;
    private int _pressClickCount;
    private double _scale = 1;
    private double _offsetX;
    private double _offsetY;

    private IBrush _background = Brushes.Transparent;
    private IBrush _text = Brushes.White;
    private IBrush _muted = Brushes.Gray;
    private IBrush _gridBrush = new SolidColorBrush(Colors.Gray, 0.12);
    private IBrush _edgeBrush = new SolidColorBrush(Colors.Gray, 0.45);
    private IBrush _folderFill = new SolidColorBrush(KodoDesignTokens.TokenBlue, 0.16);
    private IBrush _fileFill = new SolidColorBrush(KodoDesignTokens.TokenTeal, 0.14);
    private IBrush _symbolFill = new SolidColorBrush(KodoDesignTokens.TokenGold, 0.12);
    private IImage? _folderIcon;
    private IImage? _folderOpenIcon;
    private IBrush _symbolBadge = new SolidColorBrush(KodoDesignTokens.TokenGold, 0.22);
    private Color _symbolColor = KodoDesignTokens.TokenGold;
    private IBrush _fileGlyph = Brushes.Gray;
    private IBrush _folderAccent = new SolidColorBrush(KodoDesignTokens.TokenBlue);
    private IBrush _selectionGlow = new SolidColorBrush(KodoDesignTokens.AccentColor, 0.16);
    private IPen _folderPen = new Pen(new SolidColorBrush(KodoDesignTokens.TokenBlue), 1.1);
    private IPen _filePen = new Pen(new SolidColorBrush(KodoDesignTokens.TokenTeal), 1.1);
    private IPen _symbolPen = new Pen(new SolidColorBrush(KodoDesignTokens.TokenGold), 1, new DashStyle([3, 3], 0));
    private IPen _selectionPen = new Pen(new SolidColorBrush(KodoDesignTokens.AccentColor), 1.5);
    private IPen _hoverPen = new Pen(new SolidColorBrush(Colors.White, 0.6), 1.2);
    private IPen _edgePen = new Pen(new SolidColorBrush(Colors.Gray, 0.45), 1);
    private IPen _activeEdgePen = new Pen(new SolidColorBrush(KodoDesignTokens.AccentColor, 0.9), 1.4);
    private IPen _symbolEdgePen = new Pen(new SolidColorBrush(KodoDesignTokens.TokenGold, 0.45), 1, new DashStyle([3, 3], 0));
    private IPen _referenceEdgePen = new Pen(new SolidColorBrush(Colors.Gray, 0.7), 1, new DashStyle([4, 3], 0));
    private IPen _callEdgePen = new Pen(new SolidColorBrush(KodoDesignTokens.AccentColor, 0.75), 1.3);
    private IPen _dependencyEdgePen = new Pen(new SolidColorBrush(KodoDesignTokens.TokenTeal, 0.7), 1.2, new DashStyle([7, 4], 0));
    private IPen _activeRelationshipPen = new Pen(new SolidColorBrush(KodoDesignTokens.AccentColor, 0.95), 1.9);
    private IPen _relatedPen = new Pen(new SolidColorBrush(KodoDesignTokens.AccentColor, 0.65), 1.2, new DashStyle([2, 2], 0));
    private IBrush _arrowBrush = new SolidColorBrush(KodoDesignTokens.AccentColor, 0.8);
    private IPen _selectionGlowPen = new Pen(new SolidColorBrush(KodoDesignTokens.AccentColor, 0.18), 5);
    private IPen[] _codebaseMapPens = [];

    public AtlasGraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        SizeChanged += (_, _) =>
        {
            if (_needsFit)
            {
                FitToView();
                return;
            }

            ClampPan();
            InvalidateVisual();
        };
    }

    public event Action<AtlasNode>? NodeActivated;

    public event Action<AtlasNode>? ExpandRequested;

    public event Action<AtlasNode?>? SelectionChanged;

    public event Action<double>? ScaleChanged;

    public event Action<AtlasRelationship>? RelationshipActivated;

    public event Action<AtlasRelationship?>? RelationshipHovered;

    public Func<AtlasNode, string>? IconProvider { get; set; }

    public AtlasNode? SelectedNode => _graph is not null && _graph.TryGetNode(_selectedId, out var node) ? node : null;

    public AtlasRelationshipFilter RelationshipFilter => _relationshipFilter;

    public int RelationshipCount => _graph?.RelationshipCount ?? 0;

    public int VisibleRelationshipCount
    {
        get
        {
            if (_graph is null) return 0;
            var count = 0;
            foreach (var relationship in _graph.Relationships)
                if (_relationshipFilter.IsVisible(relationship.Kind)) count++;
            return count;
        }
    }

    public int HiddenRelationshipCount => Math.Max(0, RelationshipCount - VisibleRelationshipCount);

    public void SetRelationshipFilter(AtlasRelationshipFilter filter)
    {
        if (_relationshipFilter.Equals(filter)) return;
        _relationshipFilter = filter;
        RefreshLayoutRelationships();
        RefreshConnected();
        InvalidateVisual();
    }

    public void SetTheme(Color background, Color surface, Color border, Color text, Color muted, Color accent, bool lightTheme)
    {
        _background = new SolidColorBrush(background);
        _text = new SolidColorBrush(text);
        _muted = new SolidColorBrush(muted);

        var folderColor = AtlasColors.Folder(lightTheme);
        var fileColor = AtlasColors.File(lightTheme);
        var symbolColor = AtlasColors.Symbol(lightTheme);
        var borderColor = border;

        _gridBrush = new SolidColorBrush(borderColor, 0.22);
        _edgeBrush = new SolidColorBrush(borderColor, 0.55);
        _folderFill = new SolidColorBrush(folderColor, 0.18);
        _fileFill = new SolidColorBrush(fileColor, 0.14);
        _symbolFill = new SolidColorBrush(symbolColor, 0.12);
        _symbolBadge = new SolidColorBrush(symbolColor, 0.22);
        _symbolColor = symbolColor;
        _fileGlyph = new SolidColorBrush(fileColor);
        _symbolImages.Clear();
        _folderIcon = CreateSvgIcon(KodoIcons.Folder, folderColor);
        _folderOpenIcon = CreateSvgIcon(KodoIcons.FolderOpen, accent);
        _folderAccent = new SolidColorBrush(folderColor);
        _selectionGlow = new SolidColorBrush(accent, 0.18);
        _folderPen = new Pen(new SolidColorBrush(folderColor, 0.8), 1.2);
        _filePen = new Pen(new SolidColorBrush(fileColor, 0.75), 1.2);
        _symbolPen = new Pen(new SolidColorBrush(symbolColor, 0.8), 1, new DashStyle([3, 3], 0));
        _selectionPen = new Pen(new SolidColorBrush(accent), 1.5);
        _hoverPen = new Pen(new SolidColorBrush(text, 0.6), 1.2);
        _edgePen = new Pen(_edgeBrush, 1);
        _activeEdgePen = new Pen(new SolidColorBrush(accent, 0.9), 1.4);
        _symbolEdgePen = new Pen(new SolidColorBrush(symbolColor, 0.55), 1, new DashStyle([3, 3], 0));
        _referenceEdgePen = new Pen(new SolidColorBrush(AtlasColors.DataLink(lightTheme), 0.85), 1, new DashStyle([4, 3], 0));
        _callEdgePen = new Pen(new SolidColorBrush(AtlasColors.FunctionLink(lightTheme), 0.9), 1.4);
        _dependencyEdgePen = new Pen(new SolidColorBrush(AtlasColors.ModuleLink(lightTheme), 0.85), 1.2, new DashStyle([7, 4], 0));
        _activeRelationshipPen = new Pen(new SolidColorBrush(accent, 0.95), 1.9);
        _relatedPen = new Pen(new SolidColorBrush(accent, 0.65), 1.2, new DashStyle([2, 2], 0));
        _arrowBrush = new SolidColorBrush(accent, 0.85);
        _selectionGlowPen = new Pen(new SolidColorBrush(accent, 0.2), 5);
        var linkColors = new[]
        {
            AtlasColors.ReferenceLink(lightTheme),
            AtlasColors.TypeLink(lightTheme),
            AtlasColors.FunctionLink(lightTheme),
            AtlasColors.DataLink(lightTheme),
            AtlasColors.ModuleLink(lightTheme),
        };
        var linkOpacities = new[] { 0.45, 0.62, 0.8 };
        var linkWidths = new[] { 1.0, 1.7, 2.5 };
        _codebaseMapPens = new IPen[linkColors.Length * CodebaseMapWeightLevels];
        for (var kindIndex = 0; kindIndex < linkColors.Length; kindIndex++)
            for (var weightIndex = 0; weightIndex < CodebaseMapWeightLevels; weightIndex++)
                _codebaseMapPens[kindIndex * CodebaseMapWeightLevels + weightIndex] =
                    new Pen(new SolidColorBrush(linkColors[kindIndex], linkOpacities[weightIndex]), linkWidths[weightIndex]);

        _labels.Clear();
        InvalidateVisual();
    }

    public void SetGraph(AtlasGraph? graph, string? rootId)
    {
        _graph = graph;
        _rootId = rootId;
        _codebaseMapGeometryDirty = true;
        _rootPath = rootId is not null && rootId.StartsWith("dir:", StringComparison.Ordinal)
            ? rootId[4..].Replace('/', System.IO.Path.DirectorySeparatorChar)
            : null;
        _expanded.Clear();
        _symbolsUnavailable.Clear();
        _selectedId = null;
        _hoverId = null;
        _hoverEdgeKey = null;
        _hoverMapLinkTooltip = null;
        _codebaseMapHitPaths.Clear();
        ToolTip.SetTip(this, null);
        _labels.Clear();
        _symbolWidths.Clear();
        _icons.Clear();
        _childCounts.Clear();
        _filterMatches.Clear();
        _filterVisible.Clear();
        _connected.Clear();
        _edgeGeometry.Clear();
        _manualPositions.Clear();
        _dragNodeId = null;
        _isDraggingNode = false;
        if (graph is not null && !string.IsNullOrEmpty(rootId))
            _expanded.Add(rootId!);

        RefreshLayout();
        _needsFit = true;
        if (Bounds.Width > 1 && Bounds.Height > 1)
            FitToView();

        SelectionChanged?.Invoke(SelectedNode);
        InvalidateVisual();
    }

    public void SetExpanded(IEnumerable<string> ids)
    {
        _expanded.Clear();
        if (!string.IsNullOrEmpty(_rootId))
            _expanded.Add(_rootId!);
        foreach (var id in ids)
            _expanded.Add(id);

        RefreshLayout();
    }

    public void CollapseAll()
    {
        _expanded.Clear();
        if (!string.IsNullOrEmpty(_rootId))
            _expanded.Add(_rootId!);
        RefreshLayout();
    }

    public void SetGridVisible(bool visible)
    {
        if (_showGrid == visible) return;
        _showGrid = visible;
        InvalidateVisual();
    }

    public void SetSymbolsUnavailable(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        _symbolsUnavailable.Add(id);
        _expandable.Remove(id);
        InvalidateVisual();
    }

    public void ClearSymbolsUnavailable(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        if (!_symbolsUnavailable.Remove(id)) return;
        RefreshLayout();
    }

    public int ApplyFilter(string? text)
    {
        _filterMatches.Clear();
        _filterVisible.Clear();
        var query = text?.Trim();
        if (string.IsNullOrEmpty(query) || _graph is null)
        {
            RefreshLayout();
            return 0;
        }

        foreach (var node in _graph.Nodes.Values)
        {
            if (!MatchesFilter(node, query)) continue;
            _filterMatches.Add(node.Id);
            _filterVisible.Add(node.Id);
            var current = node;
            for (var guard = 0; guard < 64 && !string.IsNullOrEmpty(current.ParentId); guard++)
            {
                if (!_graph.TryGetNode(current.ParentId, out var parent)) break;
                if (!_filterVisible.Add(parent.Id)) break;
                current = parent;
            }
        }

        if (_filterMatches.Count == 0)
        {
            RefreshLayout();
            return 0;
        }

        RefreshLayout();
        return _filterMatches.Count;
    }

    public void RefreshLayout()
    {
        if (_graph is null || string.IsNullOrEmpty(_rootId))
        {
            _layout = AtlasLayoutResult.Empty;
            _entries = [];
            _expandable.Clear();
            _childCounts.Clear();
            _layoutRelationships.Clear();
            InvalidateVisual();
            return;
        }

        var filter = _filterMatches.Count > 0 ? _filterVisible : null;
        _layout = AtlasLayoutEngine.Compute(_graph, _rootId!, _expanded, filter, NodeWidthFor);
        _entries = _layout.Entries.ToArray();
        if (_codebaseMap.Count > 0) SpreadEntriesForCodebaseMap();
        ApplyManualPositions();
        AvoidRelationshipCrossings();
        _codebaseMapGeometryDirty = true;
        CacheChildCounts();
        RebuildExpandable();
        RefreshLayoutRelationships();
        RefreshConnected();
        ClampPan();
        InvalidateVisual();
    }

    private void RefreshLayoutRelationships()
    {
        _layoutRelationships.Clear();
        if (_graph is null || _layout.Entries.Count == 0) return;

        foreach (var relationship in _graph.Relationships)
        {
            if (!_relationshipFilter.IsVisible(relationship.Kind)) continue;
            if (!_layout.ById.ContainsKey(relationship.SourceId)) continue;
            if (!_layout.ById.ContainsKey(relationship.TargetId)) continue;
            _layoutRelationships.Add(relationship);
        }
    }

    public AtlasNode? NodeAt(Point point) => HitTest(point).Node;

    public void Select(string? id)
    {
        if (string.Equals(_selectedId, id, StringComparison.Ordinal)) return;
        _selectedId = id;
        RefreshConnected();
        SelectionChanged?.Invoke(SelectedNode);
        InvalidateVisual();
    }

    private void RefreshConnected()
    {
        _connected.Clear();
        if (_graph is null || string.IsNullOrEmpty(_selectedId)) return;

        foreach (var relationship in _graph.GetRelationships(_selectedId))
        {
            if (!_relationshipFilter.IsVisible(relationship.Kind)) continue;
            var otherId = string.Equals(relationship.SourceId, _selectedId, StringComparison.Ordinal)
                ? relationship.TargetId
                : relationship.SourceId;
            if (!string.Equals(otherId, _selectedId, StringComparison.Ordinal)) _connected.Add(otherId);
        }
    }

    public void CenterOn(string id)
    {
        if (!_layout.ById.TryGetValue(id, out var entry)) return;
        var size = Bounds.Size;
        if (size.Width < 1 || size.Height < 1) return;
        _offsetX = size.Width / 2 - entry.X * _scale;
        _offsetY = size.Height / 2 - entry.Y * _scale;
        ClampPan();
        _needsFit = false;
        InvalidateVisual();
    }

    public void FocusOn(string? id)
    {
        var bounds = AtlasLayoutFocus.SubtreeBounds(_layout, id);
        if (!bounds.HasValue) return;

        var size = Bounds.Size;
        if (size.Width < 1 || size.Height < 1) return;

        var contentWidth = Math.Max(1, bounds.Width + FolderWidth + 96);
        var contentHeight = Math.Max(1, bounds.Height + FolderHeight + 96);
        _scale = Math.Clamp(
            Math.Min(size.Width / contentWidth, size.Height / contentHeight),
            MinScale,
            FocusMaxScale);

        var centerX = (bounds.MinX + bounds.MaxX) / 2;
        var centerY = (bounds.MinY + bounds.MaxY) / 2;
        _offsetX = size.Width / 2 - centerX * _scale;
        _offsetY = size.Height / 2 - centerY * _scale;
        ClampPan();
        _needsFit = false;
        ScaleChanged?.Invoke(_scale);
        InvalidateVisual();
    }

    public void FitToView()
    {
        if (_layout.Entries.Count == 0)
        {
            _needsFit = false;
            return;
        }

        var size = Bounds.Size;
        if (size.Width < 1 || size.Height < 1)
        {
            _needsFit = true;
            return;
        }

        var extents = LayoutExtents();
        var contentWidth = Math.Max(1, extents.Right - extents.Left + 96);
        var contentHeight = Math.Max(1, extents.Bottom - extents.Top + 96);
        _scale = Math.Clamp(Math.Min(size.Width / contentWidth, size.Height / contentHeight), MinScale, 1.1);

        var centerX = (extents.Left + extents.Right) / 2;
        var centerY = (extents.Top + extents.Bottom) / 2;
        _offsetX = size.Width / 2 - centerX * _scale;
        _offsetY = size.Height / 2 - centerY * _scale;
        _needsFit = false;
        ScaleChanged?.Invoke(_scale);
        InvalidateVisual();
    }

    public void ZoomIn() => ZoomAroundCenter(1.2);

    public void ZoomOut() => ZoomAroundCenter(1 / 1.2);

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        context.FillRectangle(_background, new Rect(size));

        if (_graph is null || _entries.Length == 0) return;

        var worldTopLeft = ScreenToWorld(new Point(0, 0));
        var worldBottomRight = ScreenToWorld(new Point(size.Width, size.Height));
        var viewport = new Rect(worldTopLeft, worldBottomRight);

        using (context.PushClip(new Rect(size)))
        {
            DrawGrid(context, viewport);
        }

        using (context.PushClip(new Rect(size)))
        using (context.PushTransform(Matrix.CreateScale(_scale, _scale) * Matrix.CreateTranslation(_offsetX, _offsetY)))
        {
            DrawCodebaseMap(context);
            DrawEdges(context, viewport);
            DrawRelationshipEdges(context, viewport);
            DrawNodes(context, viewport);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed) return;

        Focus();
        var hit = HitTest(point.Position);
        _isPointerDown = true;
        _isPanning = false;
        _isDraggingNode = false;
        _dragNodeId = null;
        _pressPoint = point.Position;
        _lastPanPoint = point.Position;
        _pressClickCount = e.ClickCount;
        if (point.Properties.IsLeftButtonPressed && hit.Node is not null && !hit.Chevron &&
            _layout.ById.TryGetValue(hit.Node.Id, out var entry))
        {
            _dragNodeId = hit.Node.Id;
            var world = ScreenToWorld(point.Position);
            _dragOffsetWorld = new Point(world.X - entry.X, world.Y - entry.Y);
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);

        if (_isPointerDown)
        {
            if (!_isPanning && !_isDraggingNode && Distance(position, _pressPoint) > DragThreshold)
            {
                if (_dragNodeId is not null)
                {
                    _isDraggingNode = true;
                    Select(_dragNodeId);
                }
                else
                {
                    _isPanning = true;
                }
                Cursor = GrabCursor;
            }

            if (_isDraggingNode && _dragNodeId is not null)
            {
                DragNodeTo(_dragNodeId, position);
                InvalidateVisual();
                return;
            }

            if (_isPanning)
            {
                _offsetX += position.X - _lastPanPoint.X;
                _offsetY += position.Y - _lastPanPoint.Y;
                _lastPanPoint = position;
                ClampPan();
                InvalidateVisual();
            }

            return;
        }

        var hover = HitTest(position).Node?.Id;
        if (!string.Equals(hover, _hoverId, StringComparison.Ordinal))
        {
            _hoverId = hover;
            InvalidateVisual();
        }

        AtlasRelationship? edge = null;
        string? mapLinkTooltip = null;
        if (hover is null && !TryHitRelationship(position, out edge))
            TryHitCodebaseMapLink(position, out mapLinkTooltip);
        var edgeKey = edge?.Key;
        if (!string.Equals(edgeKey, _hoverEdgeKey, StringComparison.Ordinal) ||
            !string.Equals(mapLinkTooltip, _hoverMapLinkTooltip, StringComparison.Ordinal))
        {
            _hoverEdgeKey = edgeKey;
            _hoverMapLinkTooltip = mapLinkTooltip;
            UpdateRelationshipToolTip(edge, mapLinkTooltip);
            InvalidateVisual();
        }

        Cursor = hover is null && edgeKey is null ? Cursor.Default : HandCursor;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_isPointerDown) return;

        _isPointerDown = false;
        e.Pointer.Capture(null);
        var wasPanning = _isPanning;
        var wasDraggingNode = _isDraggingNode;
        _isPanning = false;
        _isDraggingNode = false;
        _dragNodeId = null;
        Cursor = Cursor.Default;
        if (wasPanning || wasDraggingNode)
        {
            e.Handled = true;
            return;
        }

        var position = e.GetPosition(this);
        var hit = HitTest(position);
        if (hit.Node is null)
        {
            if (TryHitRelationship(position, out var relationship) && relationship is not null)
            {
                RelationshipActivated?.Invoke(relationship);
                var targetId = string.Equals(relationship.SourceId, _selectedId, StringComparison.Ordinal)
                    ? relationship.TargetId
                    : relationship.SourceId;
                Select(targetId);
                CenterOn(targetId);
                return;
            }

            Select(null);
            return;
        }

        Select(hit.Node.Id);
        if (hit.Chevron)
            ExpandRequested?.Invoke(hit.Node);
        else if (_pressClickCount >= 2)
            NodeActivated?.Invoke(hit.Node);
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var delta = e.Delta.Y;
        if (Math.Abs(delta) < 0.01) return;

        var position = e.GetPosition(this);
        var world = ScreenToWorld(position);
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? FastWheelZoomStep : WheelZoomStep;
        var factor = delta > 0 ? step : 1 / step;
        _scale = Math.Clamp(_scale * factor, MinScale, MaxScale);
        _offsetX = position.X - world.X * _scale;
        _offsetY = position.Y - world.Y * _scale;
        ClampPan();
        _needsFit = false;
        ScaleChanged?.Invoke(_scale);
        InvalidateVisual();
        e.Handled = true;
    }

    private bool MatchesFilter(AtlasNode node, string query)
    {
        if (node.Label.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrEmpty(node.FullPath) || string.IsNullOrEmpty(_rootPath)) return false;

        var relative = node.FullPath.StartsWith(_rootPath, StringComparison.OrdinalIgnoreCase)
            ? node.FullPath[_rootPath.Length..].TrimStart('/', System.IO.Path.DirectorySeparatorChar)
            : node.FullPath;
        return relative.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void ZoomAroundCenter(double factor)
    {
        var size = Bounds.Size;
        var center = new Point(size.Width / 2, size.Height / 2);
        var world = ScreenToWorld(center);
        _scale = Math.Clamp(_scale * factor, MinScale, MaxScale);
        _offsetX = center.X - world.X * _scale;
        _offsetY = center.Y - world.Y * _scale;
        ClampPan();
        _needsFit = false;
        ScaleChanged?.Invoke(_scale);
        InvalidateVisual();
    }

    private void ClampPan()
    {
        if (_layout.Entries.Count == 0) return;
        var size = Bounds.Size;
        if (size.Width < 1 || size.Height < 1 || _scale <= 0) return;

        var extents = LayoutExtents();
        var left = extents.Left;
        var right = extents.Right;
        var top = extents.Top;
        var bottom = extents.Bottom;
        var marginX = Math.Min(PanVisibleMargin, size.Width / 2);
        var marginY = Math.Min(PanVisibleMargin, size.Height / 2);
        var minOffsetX = marginX - right * _scale;
        var maxOffsetX = size.Width - marginX - left * _scale;
        var minOffsetY = marginY - bottom * _scale;
        var maxOffsetY = size.Height - marginY - top * _scale;
        _offsetX = Math.Clamp(_offsetX, Math.Min(minOffsetX, maxOffsetX), Math.Max(minOffsetX, maxOffsetX));
        _offsetY = Math.Clamp(_offsetY, Math.Min(minOffsetY, maxOffsetY), Math.Max(minOffsetY, maxOffsetY));
    }

    private void DrawGrid(DrawingContext context, Rect viewport)
    {
        if (!_showGrid || _scale < DetailScale) return;

        var startX = Math.Floor(viewport.X / GridStep) * GridStep;
        var startY = Math.Floor(viewport.Y / GridStep) * GridStep;
        var dots = 0;
        for (var worldY = startY; worldY <= viewport.Bottom; worldY += GridStep)
        {
            for (var worldX = startX; worldX <= viewport.Right; worldX += GridStep)
            {
                if (++dots > MaximumGridDots) return;
                var screen = WorldToScreen(new Point(worldX, worldY));
                context.FillRectangle(_gridBrush, new Rect(screen.X, screen.Y, 1.5, 1.5));
            }
        }
    }

    public void SetCodebaseMap(IReadOnlyList<AtlasMapLink> edges, bool refreshLayout = true)
    {
        _codebaseMap.Clear();
        _codebaseMap.AddRange(edges);
        _codebaseMapGeometryDirty = true;
        if (refreshLayout) RefreshLayout();
    }

    public void ClearCodebaseMap()
    {
        if (_codebaseMap.Count == 0) return;
        _codebaseMap.Clear();
        _codebaseMapGeometryDirty = true;
        RefreshLayout();
    }

    private void SpreadEntriesForCodebaseMap()
    {
        if (_entries.Length == 0) return;

        var spread = new AtlasLayoutNode[_entries.Length];
        for (var index = 0; index < _entries.Length; index++)
        {
            var entry = _entries[index];
            spread[index] = entry with { X = entry.X * CodebaseMapSpreadX, Y = entry.Y * CodebaseMapSpreadY };
        }

        _entries = spread;
        _layout = AtlasLayoutResult.Create(_entries);
    }

    private void DrawCodebaseMap(DrawingContext context)
    {
        if (_codebaseMap.Count == 0 || _graph is null || _layout.Entries.Count == 0) return;

        EnsureCodebaseMapGeometry();

        for (var index = 0; index < _codebaseMapGeometries.Length; index++)
        {
            var geometry = _codebaseMapGeometries[index];
            if (geometry is null || index >= _codebaseMapPens.Length) continue;
            context.DrawGeometry(null, _codebaseMapPens[index], geometry);
        }
    }

    private void EnsureCodebaseMapGeometry()
    {
        if (!_codebaseMapGeometryDirty) return;
        _codebaseMapGeometries = BuildCodebaseMapGeometries();
        _codebaseMapGeometryDirty = false;
    }

    private StreamGeometry?[] BuildCodebaseMapGeometries()
    {
        _codebaseMapHitPaths.Clear();
        var kindCount = Enum.GetValues<AtlasMapLinkKind>().Length;
        var buckets = new List<List<Point>>[kindCount * CodebaseMapWeightLevels];
        if (_graph is not null && _layout.Entries.Count > 0)
        {
            var drawn = 0;
            foreach (var link in _codebaseMap)
            {
                if (drawn >= MaximumCodebaseMapEdges) break;
                if (!_layout.ById.TryGetValue(link.SourceId, out var sourceEntry)) continue;
                if (!_layout.ById.TryGetValue(link.TargetId, out var targetEntry)) continue;
                if (!_graph.TryGetNode(link.SourceId, out var sourceNode)) continue;
                if (!_graph.TryGetNode(link.TargetId, out var targetNode)) continue;

                var sourceRect = NodeRect(sourceEntry, sourceNode);
                var targetRect = NodeRect(targetEntry, targetNode);
                var sourceCenter = new Point(sourceEntry.X, sourceEntry.Y);
                var targetCenter = new Point(targetEntry.X, targetEntry.Y);
                if (AtlasEdgeGeometry.Trim(sourceCenter, targetCenter, sourceRect, 3) is not { } start) continue;
                if (AtlasEdgeGeometry.Trim(targetCenter, sourceCenter, targetRect, 3) is not { } end) continue;

                var lateral = ((int)link.Kind - 2.5) * 8.0;
                var path = BuildRelationshipCurve(start, end, lateral);
                var weightIndex = link.Weight <= 1 ? 0 : link.Weight <= 4 ? 1 : 2;
                var bucketIndex = (int)link.Kind * CodebaseMapWeightLevels + weightIndex;
                (buckets[bucketIndex] ??= []).Add(path);
                _codebaseMapHitPaths.Add((path, PathBounds(path), $"{sourceNode.Label} links to {targetNode.Label}"));
                drawn++;
            }
        }

        var geometries = new StreamGeometry?[buckets.Length];
        for (var index = 0; index < buckets.Length; index++)
        {
            var paths = buckets[index];
            if (paths is null || paths.Count == 0) continue;

            var geometry = new StreamGeometry();
            using (var geometryContext = geometry.Open())
            {
                foreach (var path in paths)
                {
                    geometryContext.BeginFigure(path[0], isFilled: false);
                    for (var pointIndex = 1; pointIndex < path.Count; pointIndex++)
                        geometryContext.LineTo(path[pointIndex]);
                    geometryContext.EndFigure(isClosed: false);
                }
            }

            geometries[index] = geometry;
        }

        return geometries;
    }

    private void DrawEdges(DrawingContext context, Rect viewport)
    {
        if (_graph is null) return;
        if (!_relationshipFilter.ShowStructure) return;

        foreach (var entry in _entries)
        {
            if (string.IsNullOrEmpty(entry.ParentId)) continue;
            if (!_layout.ById.TryGetValue(entry.ParentId!, out var parentEntry)) continue;
            if (!_graph.TryGetNode(entry.Id, out var node)) continue;
            if (!_graph.TryGetNode(entry.ParentId, out var parentNode)) continue;

            var childRect = NodeRect(entry, node);
            var parentRect = NodeRect(parentEntry, parentNode);
            var bounds = new Rect(
                Math.Min(parentRect.X, childRect.X),
                Math.Min(parentRect.Y, childRect.Y),
                Math.Abs(parentRect.X - childRect.X) + Math.Max(parentRect.Width, childRect.Width),
                Math.Abs(parentRect.Y - childRect.Y) + Math.Max(parentRect.Height, childRect.Height));
            if (!viewport.Intersects(bounds)) continue;

            var start = new Point(parentEntry.X, parentRect.Bottom);
            var end = new Point(entry.X, childRect.Top);
            var isActive = string.Equals(entry.Id, _selectedId, StringComparison.Ordinal) ||
                           string.Equals(entry.ParentId, _selectedId, StringComparison.Ordinal);
            var pen = isActive
                ? _activeEdgePen
                : node.Kind == AtlasNodeKind.Symbol ? _symbolEdgePen : _edgePen;
            context.DrawLine(pen, start, end);
        }
    }

    private void DrawRelationshipEdges(DrawingContext context, Rect viewport)
    {
        _edgeGeometry.Clear();
        if (_graph is null || _layout.Entries.Count == 0) return;
        if (_relationshipFilter.HiddenCount == 4) return;

        foreach (var relationship in _layoutRelationships)
        {
            if (!_layout.ById.TryGetValue(relationship.SourceId, out var sourceEntry)) continue;
            if (!_layout.ById.TryGetValue(relationship.TargetId, out var targetEntry)) continue;
            if (!_graph.TryGetNode(relationship.SourceId, out var sourceNode)) continue;
            if (!_graph.TryGetNode(relationship.TargetId, out var targetNode)) continue;

            var sourceRect = NodeRect(sourceEntry, sourceNode);
            var targetRect = NodeRect(targetEntry, targetNode);
            var bounds = sourceRect.Union(targetRect);
            if (!viewport.Intersects(bounds.Inflate(24))) continue;

            var sourceCenter = new Point(sourceEntry.X, sourceEntry.Y);
            var targetCenter = new Point(targetEntry.X, targetEntry.Y);
            if (AtlasEdgeGeometry.Trim(sourceCenter, targetCenter, sourceRect, 3) is not { } start) continue;
            if (AtlasEdgeGeometry.Trim(targetCenter, sourceCenter, targetRect, 3) is not { } end) continue;

            var key = relationship.Key;
            var path = BuildRelationshipCurve(start, end, relationship.Kind);
            _edgeGeometry[key] = (path, relationship);

            var isActive = string.Equals(relationship.SourceId, _selectedId, StringComparison.Ordinal) ||
                           string.Equals(relationship.TargetId, _selectedId, StringComparison.Ordinal);
            var isHovered = string.Equals(key, _hoverEdgeKey, StringComparison.Ordinal);
            var dimmed = _filterMatches.Count > 0 &&
                         !_filterMatches.Contains(relationship.SourceId) &&
                         !_filterMatches.Contains(relationship.TargetId);

            var pen = isActive || isHovered ? _activeRelationshipPen : PenFor(relationship.Kind);
            if (dimmed) pen = _edgePen;

            if (isActive)
                DrawRelationshipPath(context, _selectionGlowPen, path);

            DrawRelationshipPath(context, pen, path);
            DrawArrow(context, path[^2], end, isActive || isHovered ? _arrowBrush : ArrowBrushFor(relationship.Kind));
        }
    }

    private void AvoidRelationshipCrossings()
    {
        if (_graph is null || _entries.Length == 0) return;
        if (_relationshipFilter.HiddenCount == 4) return;
        if (_entries.Length > MaximumCrossingNodes) return;
        if (_graph.RelationshipCount > MaximumCrossingRelationships) return;

        var entries = _entries.ToList();
        var byId = new Dictionary<string, AtlasLayoutNode>(entries.Count, StringComparer.Ordinal);
        foreach (var entry in entries) byId[entry.Id] = entry;

        var moved = false;
        for (var pass = 0; pass < 3; pass++)
        {
            var passMoved = false;
            foreach (var relationship in _graph.Relationships)
            {
                if (!_relationshipFilter.IsVisible(relationship.Kind)) continue;
                if (!byId.TryGetValue(relationship.SourceId, out var sourceEntry)) continue;
                if (!byId.TryGetValue(relationship.TargetId, out var targetEntry)) continue;
                if (!_graph.TryGetNode(relationship.SourceId, out var sourceNode)) continue;
                if (!_graph.TryGetNode(relationship.TargetId, out var targetNode)) continue;

                var sourceRect = NodeRect(sourceEntry, sourceNode);
                var targetRect = NodeRect(targetEntry, targetNode);
                var sourceCenter = new Point(sourceEntry.X, sourceEntry.Y);
                var targetCenter = new Point(targetEntry.X, targetEntry.Y);
                if (AtlasEdgeGeometry.Trim(sourceCenter, targetCenter, sourceRect, 3) is not { } start) continue;
                if (AtlasEdgeGeometry.Trim(targetCenter, sourceCenter, targetRect, 3) is not { } end) continue;
                var path = BuildRelationshipCurve(start, end, relationship.Kind);

                for (var index = 0; index < entries.Count; index++)
                {
                    var entry = entries[index];
                    if (string.Equals(entry.Id, relationship.SourceId, StringComparison.Ordinal)) continue;
                    if (string.Equals(entry.Id, relationship.TargetId, StringComparison.Ordinal)) continue;
                    if (!_graph.TryGetNode(entry.Id, out var node)) continue;
                    if (_manualPositions.ContainsKey(entry.Id)) continue;

                    if (!TryMoveNodeOffPath(entry, node, path, entries, out var movedEntry)) continue;
                    entries[index] = movedEntry;
                    byId[entry.Id] = movedEntry;
                    passMoved = true;
                }
            }

            if (!passMoved) break;
            moved = true;
        }

        if (!moved) return;
        _entries = entries.ToArray();
        _layout = AtlasLayoutResult.Create(_entries);
    }

    private void ApplyManualPositions()
    {
        if (_manualPositions.Count == 0 || _entries.Length == 0) return;

        var changed = false;
        for (var index = 0; index < _entries.Length; index++)
        {
            var entry = _entries[index];
            if (!_manualPositions.TryGetValue(entry.Id, out var position)) continue;
            _entries[index] = entry with { X = position.X, Y = position.Y };
            changed = true;
        }

        if (changed) _layout = AtlasLayoutResult.Create(_entries);
    }

    private void DragNodeTo(string id, Point screenPoint)
    {
        if (_graph is null) return;

        var world = ScreenToWorld(screenPoint);
        var x = world.X - _dragOffsetWorld.X;
        var y = world.Y - _dragOffsetWorld.Y;
        for (var index = 0; index < _entries.Length; index++)
        {
            if (!string.Equals(_entries[index].Id, id, StringComparison.Ordinal)) continue;
            _entries[index] = _entries[index] with { X = x, Y = y };
            _layout = AtlasLayoutResult.Create(_entries);
            _manualPositions[id] = new Point(x, y);
            _codebaseMapGeometryDirty = true;
            return;
        }
    }

    private bool TryMoveNodeOffPath(
        AtlasLayoutNode entry, AtlasNode node, List<Point> path, List<AtlasLayoutNode> entries, out AtlasLayoutNode moved)
    {
        moved = entry;
        var rect = NodeRect(entry, node);
        var overlap = PathOverlap(path, rect.Inflate(EdgeClearance));
        if (overlap is null) return false;
        var bounds = overlap.Value;

        var found = false;
        var best = entry;
        var bestDistance = double.MaxValue;

        TryCandidate(entry with { Y = entry.Y + (bounds.Bottom + EdgeClearance - rect.Top) }, AtlasNodeMove.Down);
        TryCandidate(entry with { Y = entry.Y - (rect.Bottom - bounds.Top + EdgeClearance) }, AtlasNodeMove.Up);
        TryCandidate(entry with { X = entry.X + (bounds.Right + EdgeClearance - rect.Left) }, AtlasNodeMove.Right);
        TryCandidate(entry with { X = entry.X - (rect.Right - bounds.Left + EdgeClearance) }, AtlasNodeMove.Left);

        moved = best;
        return found;

        void TryCandidate(AtlasLayoutNode candidate, AtlasNodeMove direction)
        {
            var resolved = PushAwayFromOverlaps(candidate, node, entries, direction);
            var resolvedRect = NodeRect(resolved, node);
            if (PathOverlap(path, resolvedRect.Inflate(EdgeClearance)) is not null) return;

            var distance = Math.Abs(resolved.X - entry.X) + Math.Abs(resolved.Y - entry.Y);
            if (distance < 0.5 || distance >= bestDistance) return;
            bestDistance = distance;
            best = resolved;
            found = true;
        }
    }

    private AtlasLayoutNode PushAwayFromOverlaps(
        AtlasLayoutNode entry, AtlasNode node, List<AtlasLayoutNode> entries, AtlasNodeMove direction)
    {
        var rect = NodeRect(entry, node);
        var x = entry.X;
        var y = entry.Y;
        for (var guard = 0; guard < 64; guard++)
        {
            var pushed = false;
            foreach (var other in entries)
            {
                if (string.Equals(other.Id, entry.Id, StringComparison.Ordinal)) continue;
                if (_graph is null || !_graph.TryGetNode(other.Id, out var otherNode)) continue;
                var otherRect = NodeRect(other, otherNode);
                if (!rect.Intersects(otherRect)) continue;

                switch (direction)
                {
                    case AtlasNodeMove.Down:
                        y = otherRect.Bottom + EdgeClearance + rect.Height / 2;
                        break;
                    case AtlasNodeMove.Up:
                        y = otherRect.Top - EdgeClearance - rect.Height / 2;
                        break;
                    case AtlasNodeMove.Right:
                        x = otherRect.Right + EdgeClearance + rect.Width / 2;
                        break;
                    default:
                        x = otherRect.Left - EdgeClearance - rect.Width / 2;
                        break;
                }

                rect = NodeRect(entry with { X = x, Y = y }, node);
                pushed = true;
            }

            if (!pushed) break;
        }

        return entry with { X = x, Y = y };
    }

    private static Rect? PathOverlap(List<Point> path, Rect rect)
    {
        var left = double.MaxValue;
        var top = double.MaxValue;
        var right = double.MinValue;
        var bottom = double.MinValue;
        for (var index = 1; index < path.Count; index++)
        {
            if (!TryClipSegmentToRect(path[index - 1], path[index], rect, out var from, out var to)) continue;
            var first = Lerp(path[index - 1], path[index], from);
            var second = Lerp(path[index - 1], path[index], to);
            left = Math.Min(left, Math.Min(first.X, second.X));
            top = Math.Min(top, Math.Min(first.Y, second.Y));
            right = Math.Max(right, Math.Max(first.X, second.X));
            bottom = Math.Max(bottom, Math.Max(first.Y, second.Y));
        }

        return right < left ? null : new Rect(left, top, right - left, bottom - top);
    }

    private static Point Lerp(Point start, Point end, double t) =>
        new(start.X + (end.X - start.X) * t, start.Y + (end.Y - start.Y) * t);

    private static bool TryClipSegmentToRect(Point start, Point end, Rect rect, out double from, out double to)
    {
        from = 0;
        to = 1;
        return ClipSegmentAxis(start.X, end.X - start.X, rect.Left, rect.Right, ref from, ref to) &&
               ClipSegmentAxis(start.Y, end.Y - start.Y, rect.Top, rect.Bottom, ref from, ref to) &&
               from < to;
    }

    private static bool ClipSegmentAxis(double origin, double delta, double min, double max, ref double from, ref double to)
    {
        if (Math.Abs(delta) < 0.0001) return origin >= min && origin <= max;

        var first = (min - origin) / delta;
        var second = (max - origin) / delta;
        if (first > second) (first, second) = (second, first);
        from = Math.Max(from, first);
        to = Math.Min(to, second);
        return from < to;
    }

    private static List<Point> BuildRelationshipCurve(Point start, Point end, AtlasRelationKind kind) =>
        BuildRelationshipCurve(start, end, ((int)kind - 1) * 12.0);

    private static List<Point> BuildRelationshipCurve(Point start, Point end, double lateral)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var horizontal = Math.Abs(dx) >= Math.Abs(dy);
        var span = horizontal ? Math.Abs(dx) : Math.Abs(dy);
        var bend = Math.Clamp(span * 0.45, 32, 220);
        Point first, second;
        if (horizontal)
        {
            var direction = dx >= 0 ? 1 : -1;
            first = new Point(start.X + bend * direction, start.Y + lateral);
            second = new Point(end.X - bend * direction, end.Y + lateral);
        }
        else
        {
            var direction = dy >= 0 ? 1 : -1;
            first = new Point(start.X + lateral, start.Y + bend * direction);
            second = new Point(end.X + lateral, end.Y - bend * direction);
        }

        const int steps = 20;
        var path = new List<Point>(steps + 1);
        for (var step = 0; step <= steps; step++)
            path.Add(CubicPoint(start, first, second, end, (double)step / steps));
        return path;
    }

    private static Point CubicPoint(Point start, Point first, Point second, Point end, double t)
    {
        var inverse = 1 - t;
        var a = inverse * inverse * inverse;
        var b = 3 * inverse * inverse * t;
        var c = 3 * inverse * t * t;
        var d = t * t * t;
        return new Point(
            a * start.X + b * first.X + c * second.X + d * end.X,
            a * start.Y + b * first.Y + c * second.Y + d * end.Y);
    }

    private static void DrawRelationshipPath(DrawingContext context, IPen pen, List<Point> path)
    {
        if (path.Count < 2) return;

        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            geometryContext.BeginFigure(path[0], isFilled: false);
            for (var index = 1; index < path.Count; index++)
                geometryContext.LineTo(path[index]);

            geometryContext.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, pen, geometry);
    }


    private IPen PenFor(AtlasRelationKind kind) => kind switch
    {
        AtlasRelationKind.Calls => _callEdgePen,
        AtlasRelationKind.DependsOn => _dependencyEdgePen,
        _ => _referenceEdgePen
    };

    private IBrush ArrowBrushFor(AtlasRelationKind kind) => kind switch
    {
        AtlasRelationKind.Calls => _callEdgePen.Brush ?? _edgeBrush,
        AtlasRelationKind.DependsOn => _dependencyEdgePen.Brush ?? _edgeBrush,
        _ => _referenceEdgePen.Brush ?? _edgeBrush
    };

    private static void DrawArrow(DrawingContext context, Point start, Point end, IBrush brush)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 16) return;

        var ux = dx / length;
        var uy = dy / length;
        const double size = 7;
        var tip = end;
        var basePoint = new Point(end.X - ux * size, end.Y - uy * size);
        var left = new Point(basePoint.X - uy * size * 0.55, basePoint.Y + ux * size * 0.55);
        var right = new Point(basePoint.X + uy * size * 0.55, basePoint.Y - ux * size * 0.55);
        using (context.PushOpacity(0.9))
        {
            context.DrawLine(new Pen(brush, 1.4), tip, left);
            context.DrawLine(new Pen(brush, 1.4), tip, right);
        }
    }

    private void DrawNodes(DrawingContext context, Rect viewport)
    {
        if (_graph is null) return;
        var showDetail = _scale >= DetailScale;

        foreach (var entry in _entries)
        {
            if (!_graph.TryGetNode(entry.Id, out var node)) continue;

            var rect = NodeRect(entry, node);
            if (!viewport.Intersects(rect.Inflate(16))) continue;

            var isSelected = string.Equals(_selectedId, entry.Id, StringComparison.Ordinal);
            var isHovered = string.Equals(_hoverId, entry.Id, StringComparison.Ordinal);
            var dimmed = _filterMatches.Count > 0 && !_filterMatches.Contains(entry.Id) && !_filterVisible.Contains(entry.Id);
            var radius = node.Kind == AtlasNodeKind.Folder ? 8 : node.Kind == AtlasNodeKind.File ? 6 : 5;

            if (isSelected)
                context.DrawRectangle(_selectionGlow, null, rect.Inflate(3), radius + 3, radius + 3);

            context.DrawRectangle(FillFor(node.Kind), PenFor(node.Kind), rect, radius, radius);

            if (showDetail)
                DrawNodeIcon(context, entry, node, rect);

            if (showDetail)
                DrawLabel(context, entry, node, rect, dimmed);

            if (_expandable.Contains(entry.Id))
                DrawExpansionDot(context, rect, entry, node);

            if (!isSelected && _connected.Contains(entry.Id))
                context.DrawRectangle(null, _relatedPen, rect.Inflate(4), radius + 4, radius + 4);

            if (isSelected)
                context.DrawRectangle(null, _selectionPen, rect, radius, radius);
            else if (isHovered)
                context.DrawRectangle(null, _hoverPen, rect, radius, radius);
        }
    }

    private void DrawNodeIcon(DrawingContext context, AtlasLayoutNode entry, AtlasNode node, Rect rect)
    {
        var slot = new Rect(rect.X + IconSlotLeft, rect.Y + (rect.Height - IconSlotHeight) / 2, IconSlotWidth, IconSlotHeight);

        if (node.Kind == AtlasNodeKind.Symbol)
        {
            var badge = new Rect(slot.X, rect.Y + (rect.Height - SymbolBadgeSize) / 2, SymbolBadgeSize, SymbolBadgeSize);
            context.DrawRectangle(_symbolBadge, null, badge, 3, 3);

            var kindImage = SymbolImageFor(node.SymbolKind);
            if (kindImage is null) return;

            context.DrawImage(kindImage, new Rect(
                badge.X + (badge.Width - SymbolIconSize) / 2,
                badge.Y + (badge.Height - SymbolIconSize) / 2,
                SymbolIconSize,
                SymbolIconSize));
            return;
        }

        if (node.Kind == AtlasNodeKind.Folder)
        {
            var expanded = _expanded.Contains(entry.Id) || _filterMatches.Count > 0;
            var image = expanded ? _folderOpenIcon : _folderIcon;
            if (image is null) return;

            var iconRect = new Rect(
                slot.X + (slot.Width - FolderIconSize) / 2,
                slot.Y + (slot.Height - FolderIconSize) / 2,
                FolderIconSize,
                FolderIconSize);

            if (!expanded)
            {
                context.DrawImage(image, iconRect);
                return;
            }

            using (context.PushOpacity(KodoDesignTokens.SecondaryOpacity))
                context.DrawImage(image, iconRect);
            return;
        }

        var glyph = ResolveGlyph(entry, node);
        if (glyph.Length == 0) return;

        var formatted = new FormattedText(
            glyph,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            IconTypeface,
            ExplorerIconFontSize,
            _fileGlyph);
        var scale = formatted.Width > slot.Width ? slot.Width / formatted.Width : 1;
        var x = slot.X + (slot.Width - formatted.Width * scale) / 2;
        var y = slot.Y + (slot.Height - formatted.Height * scale) / 2;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y)))
            context.DrawText(formatted, new Point(0, 0));
    }

    private static IImage? CreateSvgIcon(string svg, Color color)
    {
        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        var tinted = svg.Replace("currentColor", hex, StringComparison.Ordinal);
        var source = Avalonia.Svg.Skia.SvgSource.LoadFromSvg(tinted);
        return source is null ? null : new Avalonia.Svg.Skia.SvgImage { Source = source };
    }

    private IImage? SymbolImageFor(int kind)
    {
        var svg = AtlasSymbolKinds.Icon(kind);
        if (_symbolImages.TryGetValue(svg, out var cached)) return cached;

        var image = CreateSvgIcon(svg, _symbolColor);
        if (image is not null) _symbolImages[svg] = image;
        return image;
    }

    private string ResolveGlyph(AtlasLayoutNode entry, AtlasNode node)
    {
        if (_icons.TryGetValue(entry.Id, out var cached)) return cached;

        var glyph = IconProvider?.Invoke(node) ?? string.Empty;
        _icons[entry.Id] = glyph;
        return glyph;
    }

    private void DrawLabel(DrawingContext context, AtlasLayoutNode entry, AtlasNode node, Rect rect, bool dimmed)
    {
        var label = GetLabel(entry.Id, node, dimmed);
        context.DrawText(label, new Point(rect.X + LabelOffset(node.Kind), rect.Y + (rect.Height - label.Height) / 2));

        if (node.Kind is not (AtlasNodeKind.Folder or AtlasNodeKind.File)) return;

        if (!_childCounts.TryGetValue(node.Id, out var childCount) || childCount == 0) return;

        var countText = new FormattedText(
            childCount.ToString(CultureInfo.CurrentCulture),
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            9.5,
            _muted);
        context.DrawText(countText, new Point(rect.Right - countText.Width - 8, rect.Y + (rect.Height - countText.Height) / 2));
    }

    private FormattedText GetLabel(string id, AtlasNode node, bool dimmed)
    {
        if (_labels.TryGetValue(id, out var cached) && !dimmed) return cached;

        var width = NodeWidthFor(node);
        var formatted = new FormattedText(
            node.Label,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            node.Kind == AtlasNodeKind.Symbol ? KodoDesignTokens.SmallFontSize : KodoDesignTokens.BodyFontSize,
            dimmed ? _muted : _text)
        {
            MaxTextWidth = Math.Max(24, width - LabelOffset(node.Kind) - (node.Kind == AtlasNodeKind.File ? 26 : SymbolLabelRightPadding)),
            Trimming = TextTrimming.CharacterEllipsis
        };
        if (node.Kind == AtlasNodeKind.Symbol) formatted.MaxLineCount = 1;

        if (!dimmed) _labels[id] = formatted;
        return formatted;
    }

    private static double LabelOffset(AtlasNodeKind kind) =>
        kind == AtlasNodeKind.Symbol ? SymbolLabelLeft : LabelLeft;

    private void DrawExpansionDot(DrawingContext context, Rect rect, AtlasLayoutNode entry, AtlasNode node)
    {
        var center = ChevronCenter(entry, rect);
        var isExpanded = _expanded.Contains(entry.Id) || _filterMatches.Count > 0;
        var brush = node.Kind == AtlasNodeKind.Folder ? _folderAccent : _muted;
        if (isExpanded)
        {
            context.DrawEllipse(brush, null, center, ChevronRadius, ChevronRadius);
            return;
        }

        context.DrawEllipse(null, new Pen(brush, 1.2), center, ChevronRadius - 0.5, ChevronRadius - 0.5);
    }

    private void RebuildExpandable()
    {
        _expandable.Clear();
        if (_graph is null) return;

        foreach (var entry in _entries)
        {
            if (string.Equals(entry.Id, _rootId, StringComparison.Ordinal)) continue;
            if (!_graph.TryGetNode(entry.Id, out var node)) continue;
            var hasChildren = _childCounts.TryGetValue(node.Id, out var childCount) && childCount > 0;
            var canExpand = node.Kind switch
            {
                AtlasNodeKind.Folder => hasChildren,
                AtlasNodeKind.File => !_symbolsUnavailable.Contains(node.Id),
                _ => false
            };
            if (canExpand) _expandable.Add(entry.Id);
        }
    }

    private void CacheChildCounts()
    {
        _childCounts.Clear();
        if (_graph is null) return;

        foreach (var entry in _entries)
            _childCounts[entry.Id] = _graph.GetChildren(entry.Id).Count;
    }

    private bool TryHitRelationship(Point screenPoint, out AtlasRelationship? relationship)
    {
        relationship = null;
        if (_graph is null || _edgeGeometry.Count == 0) return false;

        var world = ScreenToWorld(screenPoint);
        var tolerance = Math.Max(4, 8 / _scale);
        var best = double.MaxValue;
        foreach (var pair in _edgeGeometry)
        {
            var distance = DistanceToPath(world, pair.Value.Path);
            if (distance > tolerance || distance >= best) continue;

            best = distance;
            relationship = pair.Value.Relationship;
        }

        return relationship is not null;
    }

    private static double DistanceToPath(Point point, List<Point> path)
    {
        var best = double.MaxValue;
        for (var index = 1; index < path.Count; index++)
            best = Math.Min(best, DistanceToSegment(point, path[index - 1], path[index]));
        return best;
    }

    private static double DistanceToSegment(Point point, Point start, Point end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared < 0.0001) return Distance(point, start);

        var t = Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared, 0, 1);
        return Distance(point, new Point(start.X + dx * t, start.Y + dy * t));
    }

    private bool TryHitCodebaseMapLink(Point screenPoint, out string? tooltip)
    {
        tooltip = null;
        if (_codebaseMap.Count == 0 || _graph is null || _layout.Entries.Count == 0) return false;

        EnsureCodebaseMapGeometry();
        if (_codebaseMapHitPaths.Count == 0) return false;

        var world = ScreenToWorld(screenPoint);
        var tolerance = Math.Max(4, 8 / _scale);
        var best = double.MaxValue;
        foreach (var entry in _codebaseMapHitPaths)
        {
            if (!entry.Bounds.Inflate(tolerance).Contains(world)) continue;
            var distance = DistanceToPath(world, entry.Path);
            if (distance > tolerance || distance >= best) continue;

            best = distance;
            tooltip = entry.Tooltip;
        }

        return tooltip is not null;
    }

    private static Rect PathBounds(List<Point> path)
    {
        var left = double.MaxValue;
        var top = double.MaxValue;
        var right = double.MinValue;
        var bottom = double.MinValue;
        foreach (var point in path)
        {
            left = Math.Min(left, point.X);
            top = Math.Min(top, point.Y);
            right = Math.Max(right, point.X);
            bottom = Math.Max(bottom, point.Y);
        }
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private void UpdateRelationshipToolTip(AtlasRelationship? relationship, string? mapLinkTooltip = null)
    {
        if (relationship is null)
        {
            ToolTip.SetTip(this, mapLinkTooltip);
            RelationshipHovered?.Invoke(null);
            return;
        }

        ToolTip.SetTip(this, DescribeRelationship(relationship));
        RelationshipHovered?.Invoke(relationship);
    }

    private string DescribeRelationship(AtlasRelationship relationship)
    {
        if (_graph is null) return AtlasRelationKinds.Label(relationship.Kind, true);

        var source = AtlasStateGuard.FindNode(_graph, relationship.SourceId);
        var target = AtlasStateGuard.FindNode(_graph, relationship.TargetId);
        var from = source?.Label ?? "node";
        var to = target?.Label ?? "node";
        return relationship.Kind switch
        {
            AtlasRelationKind.Calls => $"{from} calls {to}",
            AtlasRelationKind.DependsOn => $"{from} depends on {to}",
            _ => $"{from} references {to}"
        };
    }

    private (AtlasNode? Node, bool Chevron) HitTest(Point screenPoint)
    {
        if (_graph is null) return (null, false);

        var world = ScreenToWorld(screenPoint);
        for (var i = _entries.Length - 1; i >= 0; i--)
        {
            var entry = _entries[i];
            if (!_graph.TryGetNode(entry.Id, out var node)) continue;

            var rect = NodeRect(entry, node);
            if (_expandable.Contains(entry.Id) && Distance(world, ChevronCenter(entry, rect)) <= ChevronRadius + 4)
                return (node, true);
            if (rect.Contains(world))
                return (node, false);
        }

        return (null, false);
    }

    private IBrush FillFor(AtlasNodeKind kind) => kind switch
    {
        AtlasNodeKind.Folder => _folderFill,
        AtlasNodeKind.File => _fileFill,
        _ => _symbolFill
    };

    private IPen PenFor(AtlasNodeKind kind) => kind switch
    {
        AtlasNodeKind.Folder => _folderPen,
        AtlasNodeKind.File => _filePen,
        _ => _symbolPen
    };

    private Point WorldToScreen(Point point) => new(point.X * _scale + _offsetX, point.Y * _scale + _offsetY);

    private Point ScreenToWorld(Point point) => new((point.X - _offsetX) / _scale, (point.Y - _offsetY) / _scale);

    private static Point ChevronCenter(AtlasLayoutNode entry, Rect rect) => new(rect.X - ChevronOffset, entry.Y);

    private Rect NodeRect(AtlasLayoutNode entry, AtlasNode node)
    {
        var (width, height) = SizeFor(node);
        return new Rect(entry.X - width / 2, entry.Y - height / 2, width, height);
    }

    private (double Width, double Height) SizeFor(AtlasNode node) => (
        NodeWidthFor(node),
        node.Kind switch
        {
            AtlasNodeKind.Folder => FolderHeight,
            AtlasNodeKind.File => FileHeight,
            _ => SymbolHeight
        });

    private double NodeWidthFor(AtlasNode node) => node.Kind switch
    {
        AtlasNodeKind.Folder => FolderWidth,
        AtlasNodeKind.File => FileWidth,
        _ => SymbolWidthFor(node)
    };

    private double SymbolWidthFor(AtlasNode node)
    {
        if (_symbolWidths.TryGetValue(node.Label, out var width)) return width;
        var text = new FormattedText(
            node.Label,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            KodoDesignTokens.SmallFontSize,
            _text);
        width = Math.Max(SymbolWidth, Math.Ceiling(SymbolLabelLeft + text.Width + SymbolLabelRightPadding));
        _symbolWidths[node.Label] = width;
        return width;
    }

    private (double Left, double Right, double Top, double Bottom) LayoutExtents()
    {
        var left = _layout.MinX - FolderWidth / 2;
        var right = _layout.MaxX + FolderWidth / 2;
        var top = _layout.MinY - FolderHeight / 2;
        var bottom = _layout.MaxY + FolderHeight / 2;
        if (_graph is null) return (left, right, top, bottom);
        foreach (var entry in _entries)
        {
            if (!_graph.TryGetNode(entry.Id, out var node)) continue;
            var rect = NodeRect(entry, node);
            left = Math.Min(left, rect.Left);
            right = Math.Max(right, rect.Right);
            top = Math.Min(top, rect.Top);
            bottom = Math.Max(bottom, rect.Bottom);
        }
        return (left, right, top, bottom);
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

internal static class AtlasEdgeGeometry
{
    public static Point? Trim(Point center, Point toward, Rect bounds, double gap)
    {
        var dx = toward.X - center.X;
        var dy = toward.Y - center.Y;
        if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001) return null;

        var t = double.MaxValue;
        if (Math.Abs(dx) > 0.001)
            t = Math.Min(t, ((dx > 0 ? bounds.Right : bounds.Left) - center.X) / dx);
        if (Math.Abs(dy) > 0.001)
            t = Math.Min(t, ((dy > 0 ? bounds.Bottom : bounds.Top) - center.Y) / dy);
        if (t == double.MaxValue || t < 0) return null;

        var length = Math.Sqrt(dx * dx + dy * dy);
        var extended = t + gap / length;
        return new Point(center.X + dx * extended, center.Y + dy * extended);
    }
}
