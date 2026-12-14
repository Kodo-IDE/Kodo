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
    private const double EdgeObstacleMargin = 6;
    private const double EdgeLaneGap = 10;
    private const double EdgeCornerRadius = 8;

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
    private readonly Dictionary<string, FormattedText> _labels = new(StringComparer.Ordinal);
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
    private AtlasRelationshipFilter _relationshipFilter = AtlasRelationshipFilter.All;
    private bool _needsFit;
    private bool _showGrid = true;
    private bool _isPointerDown;
    private bool _isPanning;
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

    public AtlasGraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        SizeChanged += (_, _) =>
        {
            if (!_needsFit) return;
            FitToView();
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
        RefreshConnected();
        InvalidateVisual();
    }

    public void SetTheme(Color background, Color surface, Color border, Color text, Color muted, Color accent, bool lightTheme)
    {
        _background = new SolidColorBrush(background);
        _text = new SolidColorBrush(text);
        _muted = new SolidColorBrush(muted);

        var folderColor = AtlasColors.Folder(lightTheme);
        var symbolColor = AtlasColors.Symbol(lightTheme);
        var borderColor = border;

        _gridBrush = new SolidColorBrush(borderColor, 0.22);
        _edgeBrush = new SolidColorBrush(borderColor, 0.55);
        _folderFill = new SolidColorBrush(surface);
        _fileFill = new SolidColorBrush(surface);
        _symbolFill = new SolidColorBrush(background);
        _symbolBadge = new SolidColorBrush(symbolColor, 0.16);
        _symbolColor = symbolColor;
        _symbolImages.Clear();
        _folderIcon = CreateSvgIcon(KodoIcons.Folder, muted);
        _folderOpenIcon = CreateSvgIcon(KodoIcons.FolderOpen, accent);
        _folderAccent = new SolidColorBrush(folderColor);
        _selectionGlow = new SolidColorBrush(accent, 0.18);
        _folderPen = new Pen(new SolidColorBrush(borderColor), 1);
        _filePen = new Pen(new SolidColorBrush(borderColor), 1);
        _symbolPen = new Pen(new SolidColorBrush(borderColor), 1, new DashStyle([3, 3], 0));
        _selectionPen = new Pen(new SolidColorBrush(accent), 1.5);
        _hoverPen = new Pen(new SolidColorBrush(text, 0.6), 1.2);
        _edgePen = new Pen(_edgeBrush, 1);
        _activeEdgePen = new Pen(new SolidColorBrush(accent, 0.9), 1.4);
        _symbolEdgePen = new Pen(new SolidColorBrush(symbolColor, 0.45), 1, new DashStyle([3, 3], 0));
        _referenceEdgePen = new Pen(new SolidColorBrush(muted, 0.65), 1, new DashStyle([4, 3], 0));
        _callEdgePen = new Pen(new SolidColorBrush(accent, 0.8), 1.3);
        _dependencyEdgePen = new Pen(new SolidColorBrush(AtlasColors.File(lightTheme), 0.7), 1.2, new DashStyle([7, 4], 0));
        _activeRelationshipPen = new Pen(new SolidColorBrush(accent, 0.95), 1.9);
        _relatedPen = new Pen(new SolidColorBrush(accent, 0.6), 1.2, new DashStyle([2, 2], 0));
        _arrowBrush = new SolidColorBrush(accent, 0.8);
        _selectionGlowPen = new Pen(new SolidColorBrush(accent, 0.18), 5);

        _labels.Clear();
        InvalidateVisual();
    }

    public void SetGraph(AtlasGraph? graph, string? rootId)
    {
        _graph = graph;
        _rootId = rootId;
        _rootPath = rootId is not null && rootId.StartsWith("dir:", StringComparison.Ordinal)
            ? rootId[4..].Replace('/', System.IO.Path.DirectorySeparatorChar)
            : null;
        _expanded.Clear();
        _symbolsUnavailable.Clear();
        _selectedId = null;
        _hoverId = null;
        _hoverEdgeKey = null;
        ToolTip.SetTip(this, null);
        _labels.Clear();
        _icons.Clear();
        _childCounts.Clear();
        _filterMatches.Clear();
        _filterVisible.Clear();
        _connected.Clear();
        _edgeGeometry.Clear();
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
            InvalidateVisual();
            return;
        }

        var filter = _filterMatches.Count > 0 ? _filterVisible : null;
        _layout = AtlasLayoutEngine.Compute(_graph, _rootId!, _expanded, filter);
        _entries = _layout.Entries.ToArray();
        CacheChildCounts();
        RebuildExpandable();
        RefreshConnected();
        InvalidateVisual();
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

        var contentWidth = Math.Max(1, _layout.MaxX - _layout.MinX + FolderWidth + 96);
        var contentHeight = Math.Max(1, _layout.MaxY - _layout.MinY + FolderHeight + 96);
        _scale = Math.Clamp(Math.Min(size.Width / contentWidth, size.Height / contentHeight), MinScale, 1.1);

        var centerX = (_layout.MinX + _layout.MaxX) / 2;
        var centerY = (_layout.MinY + _layout.MaxY) / 2;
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
        _pressPoint = point.Position;
        _lastPanPoint = point.Position;
        _pressClickCount = e.ClickCount;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);

        if (_isPointerDown)
        {
            if (!_isPanning && Distance(position, _pressPoint) > DragThreshold)
            {
                _isPanning = true;
                Cursor = GrabCursor;
            }

            if (_isPanning)
            {
                _offsetX += position.X - _lastPanPoint.X;
                _offsetY += position.Y - _lastPanPoint.Y;
                _lastPanPoint = position;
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
        if (hover is null) TryHitRelationship(position, out edge);
        var edgeKey = edge?.Key;
        if (!string.Equals(edgeKey, _hoverEdgeKey, StringComparison.Ordinal))
        {
            _hoverEdgeKey = edgeKey;
            UpdateRelationshipToolTip(edge);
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
        _isPanning = false;
        Cursor = Cursor.Default;
        if (wasPanning) return;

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
        _needsFit = false;
        ScaleChanged?.Invoke(_scale);
        InvalidateVisual();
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

            var childRect = NodeRect(entry, node.Kind);
            var parentRect = NodeRect(parentEntry, parentNode.Kind);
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

        var obstacles = CollectEdgeObstacles(viewport);

        foreach (var relationship in _graph.Relationships)
        {
            if (!_relationshipFilter.IsVisible(relationship.Kind)) continue;
            if (!_layout.ById.TryGetValue(relationship.SourceId, out var sourceEntry)) continue;
            if (!_layout.ById.TryGetValue(relationship.TargetId, out var targetEntry)) continue;
            if (!_graph.TryGetNode(relationship.SourceId, out var sourceNode)) continue;
            if (!_graph.TryGetNode(relationship.TargetId, out var targetNode)) continue;

            var sourceRect = NodeRect(sourceEntry, sourceNode.Kind);
            var targetRect = NodeRect(targetEntry, targetNode.Kind);
            var bounds = sourceRect.Union(targetRect);
            if (!viewport.Intersects(bounds.Inflate(24))) continue;

            var sourceCenter = new Point(sourceEntry.X, sourceEntry.Y);
            var targetCenter = new Point(targetEntry.X, targetEntry.Y);
            if (AtlasEdgeGeometry.Trim(sourceCenter, targetCenter, sourceRect, 3) is not { } start) continue;
            if (AtlasEdgeGeometry.Trim(targetCenter, sourceCenter, targetRect, 3) is not { } end) continue;

            var key = relationship.Key;
            var path = ResolveRelationshipPath(start, end, obstacles, relationship.SourceId, relationship.TargetId);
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

    private List<(string Id, Rect Rect)> CollectEdgeObstacles(Rect viewport)
    {
        var obstacles = new List<(string Id, Rect Rect)>();
        if (_graph is null) return obstacles;

        foreach (var entry in _entries)
        {
            if (!_graph.TryGetNode(entry.Id, out var node)) continue;
            var rect = NodeRect(entry, node.Kind).Inflate(EdgeObstacleMargin);
            if (!viewport.Intersects(rect)) continue;
            obstacles.Add((entry.Id, rect));
        }

        return obstacles;
    }

    private static List<Point> ResolveRelationshipPath(
        Point start,
        Point end,
        List<(string Id, Rect Rect)> obstacles,
        string sourceId,
        string targetId)
    {
        var blockers = new List<Rect>();
        var others = new List<Rect>();
        var bounds = SegmentBounds(start, end).Inflate(1);
        foreach (var (id, rect) in obstacles)
        {
            if (string.Equals(id, sourceId, StringComparison.Ordinal) ||
                string.Equals(id, targetId, StringComparison.Ordinal)) continue;
            others.Add(rect);
            if (!rect.Intersects(bounds)) continue;
            if (!TryClipSegmentToRect(start, end, rect, out _, out _)) continue;
            blockers.Add(rect);
        }

        var straight = new List<Point>(2) { start, end };
        if (blockers.Count == 0) return straight;

        var top = double.MaxValue;
        var bottom = double.MinValue;
        foreach (var rect in blockers)
        {
            top = Math.Min(top, rect.Top);
            bottom = Math.Max(bottom, rect.Bottom);
        }

        var above = BuildEdgeLanePath(start, end, top - EdgeLaneGap);
        var below = BuildEdgeLanePath(start, end, bottom + EdgeLaneGap);
        var aboveClear = !PathTouchesAny(above, others);
        var belowClear = !PathTouchesAny(below, others);
        if (aboveClear && belowClear) return PathLength(above) <= PathLength(below) ? above : below;
        if (aboveClear) return above;
        if (belowClear) return below;

        return straight;
    }

    private static List<Point> BuildEdgeLanePath(Point start, Point end, double laneY)
    {
        return
        [
            start,
            new Point(start.X, laneY),
            new Point(end.X, laneY),
            end
        ];
    }

    private static double PathLength(List<Point> path)
    {
        var total = 0.0;
        for (var index = 1; index < path.Count; index++)
            total += Distance(path[index - 1], path[index]);
        return total;
    }

    private static bool PathTouchesAny(List<Point> path, List<Rect> blockers)
    {
        for (var index = 1; index < path.Count; index++)
        {
            var bounds = SegmentBounds(path[index - 1], path[index]).Inflate(1);
            foreach (var rect in blockers)
            {
                if (!rect.Intersects(bounds)) continue;
                if (TryClipSegmentToRect(path[index - 1], path[index], rect, out _, out _)) return true;
            }
        }

        return false;
    }

    private static void DrawRelationshipPath(DrawingContext context, IPen pen, List<Point> path)
    {
        if (path.Count <= 2)
        {
            context.DrawLine(pen, path[0], path[^1]);
            return;
        }

        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            geometryContext.BeginFigure(path[0], isFilled: false);
            for (var index = 1; index < path.Count - 1; index++)
            {
                var corner = path[index];
                geometryContext.LineTo(PointToward(path[index - 1], corner, EdgeCornerRadius));
                geometryContext.QuadraticBezierTo(corner, PointToward(path[index + 1], corner, EdgeCornerRadius));
            }

            geometryContext.LineTo(path[^1]);
            geometryContext.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private static Point PointToward(Point from, Point to, double distance)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001) return to;
        var step = Math.Min(1, distance / length);
        return new Point(from.X + dx * step, from.Y + dy * step);
    }

    private static Rect SegmentBounds(Point start, Point end)
    {
        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);
        return new Rect(left, top, Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
    }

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

            var rect = NodeRect(entry, node.Kind);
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
            _muted);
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

        var width = node.Kind switch
        {
            AtlasNodeKind.Folder => FolderWidth,
            AtlasNodeKind.File => FileWidth,
            _ => SymbolWidth
        };
        var formatted = new FormattedText(
            node.Label,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            node.Kind == AtlasNodeKind.Symbol ? KodoDesignTokens.SmallFontSize : KodoDesignTokens.BodyFontSize,
            dimmed ? _muted : _text)
        {
            MaxTextWidth = Math.Max(24, width - LabelOffset(node.Kind) - (node.Kind == AtlasNodeKind.File ? 26 : 30)),
            Trimming = TextTrimming.CharacterEllipsis
        };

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

    private void UpdateRelationshipToolTip(AtlasRelationship? relationship)
    {
        if (relationship is null)
        {
            ToolTip.SetTip(this, null);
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

            var rect = NodeRect(entry, node.Kind);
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

    private static Rect NodeRect(AtlasLayoutNode entry, AtlasNodeKind kind)
    {
        var (width, height) = SizeFor(kind);
        return new Rect(entry.X - width / 2, entry.Y - height / 2, width, height);
    }

    private static (double Width, double Height) SizeFor(AtlasNodeKind kind) => kind switch
    {
        AtlasNodeKind.Folder => (FolderWidth, FolderHeight),
        AtlasNodeKind.File => (FileWidth, FileHeight),
        _ => (SymbolWidth, SymbolHeight)
    };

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
