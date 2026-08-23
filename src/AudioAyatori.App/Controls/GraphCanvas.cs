using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AudioAyatori.Core.Models;
using AudioAyatori.Core.Validation;

namespace AudioAyatori.App.Controls;

/// <summary>
/// Lightweight retained graph editor. The audio model stays in AudioAyatori.Core;
/// this control owns only hit testing, selection and node coordinates.
/// </summary>
public sealed class GraphCanvas : FrameworkElement
{
    private const double NodeWidth = 196d;
    private const double NodeHeight = 82d;
    private const double PortRadius = 7d;
    private static readonly TimeSpan AnimationFrameInterval =
        TimeSpan.FromMilliseconds(1000d / 30d);

    private static readonly Brush CanvasBrush = Brush("#0A0F16");
    private static readonly Brush GridBrush = Brush("#15202D");
    private static readonly Brush NodeBrush = Brush("#172333");
    private static readonly Brush SelectedNodeBrush = Brush("#20364A");
    private static readonly Brush TextBrush = Brush("#F0F6FC");
    private static readonly Brush MutedBrush = Brush("#657184");
    private static readonly Brush AccentBrush = Brush("#45D5A2");
    private static readonly Brush CaptureBrush = Brush("#57B8FF");
    private static readonly Brush LoopbackBrush = Brush("#4FE0D0");
    private static readonly Brush MixerBrush = Brush("#C68CFF");
    private static readonly Brush RenderBrush = Brush("#FFB457");
    private static readonly Brush FlowDotBrush = Brush("#F4FFFC");
    private static readonly Brush FlowGlowBrush = Brush("#6645D5A2");
    private static readonly Brush WarningBrush = Brush("#FFCC66");
    private static readonly Brush WarningFillBrush = Brush("#CC3D2D16");
    private static readonly Pen GridPen = Pen(GridBrush, 1d);
    private static readonly Pen EdgePen = Pen(AccentBrush, 2.2d);
    private static readonly Pen MutedEdgePen = Pen(MutedBrush, 1.5d, [4d, 4d]);
    private static readonly Pen SelectedEdgePen = Pen(Brush("#FFFFFF"), 3.2d);
    private static readonly Pen CandidatePortPen = Pen(AccentBrush, 2d);
    private static readonly Pen CycleEdgePen = Pen(WarningBrush, 2.6d, [7d, 3d]);
    private static readonly Pen WarningPen = Pen(WarningBrush, 1.5d);

    private AudioProfile _profile = AudioProfile.Create("New profile");
    private GraphCycleAnalysis _cycleAnalysis;
    private Guid? _selectedNodeId;
    private Guid? _selectedConnectionId;
    private Guid? _pendingSourceNodeId;
    private Guid? _dragNodeId;
    private Vector _dragOffset;
    private bool _isRoutingActive;
    private bool _animationSubscribed;
    private TimeSpan? _lastRenderingTime;
    private double _flowPhase;
    private (Guid SourceNodeId, Guid TargetNodeId)? _transientCycleWarning;
    private DateTimeOffset _transientCycleWarningExpiresAt;

    public GraphCanvas()
    {
        _cycleAnalysis = GraphCycleAnalyzer.Analyze(_profile);
        Focusable = true;
        MinWidth = 980d;
        MinHeight = 680d;
        ClipToBounds = true;
        Loaded += (_, _) => UpdateAnimationSubscription();
        Unloaded += (_, _) => SetAnimationSubscription(false);
    }

    public event Action<Guid>? NodeSelected;

    public event Action<Guid>? ConnectionSelected;

    public event Action? SelectionCleared;

    public event Action<Guid, Guid>? ConnectionRequested;

    public event Action<Guid, double, double>? NodeMoved;

    public event Action? DeleteSelectionRequested;

    public AudioProfile Profile => _profile;

    public bool IsRoutingActive
    {
        get => _isRoutingActive;
        set
        {
            if (_isRoutingActive == value)
            {
                return;
            }

            _isRoutingActive = value;
            _lastRenderingTime = null;
            UpdateAnimationSubscription();
            InvalidateVisual();
        }
    }

    public void SetProfile(AudioProfile profile)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _cycleAnalysis = GraphCycleAnalyzer.Analyze(_profile);
        if (_selectedNodeId is Guid nodeId && !_profile.Nodes.Any(node => node.Id == nodeId))
        {
            _selectedNodeId = null;
        }

        if (_selectedConnectionId is Guid connectionId &&
            !_profile.Connections.Any(connection => connection.Id == connectionId))
        {
            _selectedConnectionId = null;
        }

        InvalidateVisual();
    }

    public void SelectNode(Guid? nodeId)
    {
        _selectedNodeId = nodeId;
        _selectedConnectionId = null;
        if (nodeId is null)
        {
            _pendingSourceNodeId = null;
        }

        InvalidateVisual();
    }

    public void SelectConnection(Guid? connectionId)
    {
        _selectedConnectionId = connectionId;
        _selectedNodeId = null;
        InvalidateVisual();
    }

    public void ShowCycleWarning(Guid sourceNodeId, Guid targetNodeId)
    {
        if (!GraphCycleAnalyzer.WouldCreateCycle(_profile, sourceNodeId, targetNodeId))
        {
            return;
        }

        _transientCycleWarning = (sourceNodeId, targetNodeId);
        _transientCycleWarningExpiresAt = DateTimeOffset.UtcNow.AddSeconds(1.4d);
        UpdateAnimationSubscription();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(CanvasBrush, null, new Rect(RenderSize));
        DrawGrid(drawingContext);

        var nodes = NodesById();
        var cyclicConnectionIds = _cycleAnalysis.ConnectionIds;
        foreach (var connection in _profile.Connections)
        {
            if (nodes.TryGetValue(connection.SourceNodeId, out var source) &&
                nodes.TryGetValue(connection.TargetNodeId, out var target))
            {
                DrawConnection(
                    drawingContext,
                    connection,
                    source,
                    target,
                    cyclicConnectionIds.Contains(connection.Id));
            }
        }

        DrawTransientCycleWarning(drawingContext, nodes);

        foreach (var node in _profile.Nodes)
        {
            DrawNode(drawingContext, node);
        }

        if (_pendingSourceNodeId is Guid pendingId &&
            nodes.TryGetValue(pendingId, out var pendingNode))
        {
            var position = OutputPort(pendingNode);
            drawingContext.DrawEllipse(null, Pen(AccentBrush, 3d), position, 11d, 11d);
            DrawConnectionCandidates(drawingContext, pendingNode);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var position = e.GetPosition(this);

        foreach (var node in _profile.Nodes.Reverse())
        {
            if (HasOutput(node.Kind) && Distance(position, OutputPort(node)) <= 13d)
            {
                _pendingSourceNodeId = node.Id;
                SelectNodeAndNotify(node.Id);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        foreach (var node in _profile.Nodes.Reverse())
        {
            if (HasInput(node.Kind) && Distance(position, InputPort(node)) <= 13d)
            {
                if (_pendingSourceNodeId is Guid sourceId && sourceId != node.Id)
                {
                    _pendingSourceNodeId = null;
                    ConnectionRequested?.Invoke(sourceId, node.Id);
                }
                else
                {
                    SelectNodeAndNotify(node.Id);
                }

                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        foreach (var node in _profile.Nodes.Reverse())
        {
            var bounds = NodeBounds(node);
            if (!bounds.Contains(position))
            {
                continue;
            }

            SelectNodeAndNotify(node.Id);
            _dragNodeId = node.Id;
            _dragOffset = position - bounds.TopLeft;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        var connectionId = HitTestConnection(position);
        if (connectionId is Guid id)
        {
            _selectedNodeId = null;
            _selectedConnectionId = id;
            ConnectionSelected?.Invoke(id);
        }
        else
        {
            _selectedNodeId = null;
            _selectedConnectionId = null;
            _pendingSourceNodeId = null;
            SelectionCleared?.Invoke();
        }

        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragNodeId is not Guid nodeId || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var position = e.GetPosition(this) - _dragOffset;
        var x = Math.Clamp(position.X, 8d, Math.Max(8d, ActualWidth - NodeWidth - 8d));
        var y = Math.Clamp(position.Y, 8d, Math.Max(8d, ActualHeight - NodeHeight - 8d));
        var nodes = _profile.Nodes
            .Select(node => node.Id == nodeId ? node with { X = x, Y = y } : node)
            .ToArray();
        _profile = _profile with { Nodes = nodes };
        NodeMoved?.Invoke(nodeId, x, y);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragNodeId is null)
        {
            return;
        }

        _dragNodeId = null;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        _pendingSourceNodeId = null;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            _pendingSourceNodeId = null;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Delete || e.Key == Key.Back) &&
            Keyboard.Modifiers == ModifierKeys.None &&
            (_selectedNodeId is not null || _selectedConnectionId is not null))
        {
            _pendingSourceNodeId = null;
            DeleteSelectionRequested?.Invoke();
            e.Handled = true;
        }
    }

    private void DrawGrid(DrawingContext context)
    {
        const double spacing = 24d;
        for (var x = 0d; x < ActualWidth; x += spacing)
        {
            context.DrawLine(GridPen, new Point(x, 0d), new Point(x, ActualHeight));
        }

        for (var y = 0d; y < ActualHeight; y += spacing)
        {
            context.DrawLine(GridPen, new Point(0d, y), new Point(ActualWidth, y));
        }
    }

    private void DrawConnection(
        DrawingContext context,
        AudioConnection connection,
        AudioNode source,
        AudioNode target,
        bool isCyclic)
    {
        var start = OutputPort(source);
        var end = InputPort(target);
        var geometry = ConnectionGeometry(start, end);
        var pen = isCyclic
            ? CycleEdgePen
            : connection.Id == _selectedConnectionId
            ? SelectedEdgePen
            : connection.Muted ? MutedEdgePen : EdgePen;
        context.DrawGeometry(null, pen, geometry);

        if (_isRoutingActive && !connection.Muted)
        {
            DrawFlowDots(context, start, end);
        }

        if (isCyclic)
        {
            DrawWarningBadge(context, PointOnConnection(start, end, 0.52d));
        }

        if (Math.Abs(connection.GainDb) > 0.05d)
        {
            var center = new Point((start.X + end.X) / 2d, (start.Y + end.Y) / 2d - 12d);
            var label = Text($"{connection.GainDb:+0.0;-0.0} dB", 11d, TextBrush);
            context.DrawText(label, center);
        }
    }

    private void DrawNode(DrawingContext context, AudioNode node)
    {
        var bounds = NodeBounds(node);
        var selected = node.Id == _selectedNodeId;
        context.DrawGeometry(
            selected ? SelectedNodeBrush : NodeBrush,
            Pen(selected ? AccentBrush : KindBrush(node.Kind), selected ? 2.2d : 1.3d),
            NodeGeometry(bounds, node.Kind));

        var symbol = Text(KindSymbol(node.Kind), 22d, KindBrush(node.Kind), FontWeights.SemiBold);
        var symbolPosition = new Point(
            bounds.X + 27d - symbol.WidthIncludingTrailingWhitespace / 2d,
            bounds.Y + 27d - symbol.Height / 2d);
        context.DrawText(symbol, symbolPosition);

        var title = Text(node.Name, 14d, TextBrush, FontWeights.SemiBold);
        title.MaxTextWidth = NodeWidth - 65d;
        title.MaxTextHeight = 22d;
        title.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(title, new Point(bounds.X + 50d, bounds.Y + 13d));

        var subtitle = Text(NodeLabel(node.Kind), 11d, KindBrush(node.Kind));
        context.DrawText(subtitle, new Point(bounds.X + 50d, bounds.Y + 48d));

        if (HasInput(node.Kind))
        {
            context.DrawEllipse(KindBrush(node.Kind), Pen(CanvasBrush, 2d), InputPort(node), PortRadius, PortRadius);
        }

        if (HasOutput(node.Kind))
        {
            context.DrawEllipse(KindBrush(node.Kind), Pen(CanvasBrush, 2d), OutputPort(node), PortRadius, PortRadius);
        }
    }

    private void DrawFlowDots(DrawingContext context, Point start, Point end)
    {
        const int dotCount = 4;
        for (var index = 0; index < dotCount; index++)
        {
            var progress = (_flowPhase + index / (double)dotCount) % 1d;
            var position = PointOnConnection(start, end, progress);
            context.DrawEllipse(FlowGlowBrush, null, position, 7d, 7d);
            context.DrawEllipse(FlowDotBrush, null, position, 2.7d, 2.7d);
        }
    }

    private void DrawConnectionCandidates(DrawingContext context, AudioNode source)
    {
        foreach (var target in _profile.Nodes.Where(node => HasInput(node.Kind)))
        {
            var port = InputPort(target);
            if (GraphCycleAnalyzer.WouldCreateCycle(_profile, source.Id, target.Id))
            {
                DrawWarningBadge(context, new Point(port.X, port.Y - 19d));
                continue;
            }

            context.DrawEllipse(null, CandidatePortPen, port, 11d, 11d);
        }
    }

    private void DrawTransientCycleWarning(
        DrawingContext context,
        IReadOnlyDictionary<Guid, AudioNode> nodes)
    {
        if (!HasTransientCycleWarning ||
            _transientCycleWarning is not { } warning ||
            !nodes.TryGetValue(warning.SourceNodeId, out var source) ||
            !nodes.TryGetValue(warning.TargetNodeId, out var target))
        {
            return;
        }

        var start = OutputPort(source);
        var end = InputPort(target);
        context.DrawGeometry(null, CycleEdgePen, ConnectionGeometry(start, end));
        DrawWarningBadge(context, PointOnConnection(start, end, 0.52d));
    }

    private static void DrawWarningBadge(DrawingContext context, Point center)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(center.X, center.Y - 10d), true, true);
            path.LineTo(new Point(center.X + 10d, center.Y + 8d), true, false);
            path.LineTo(new Point(center.X - 10d, center.Y + 8d), true, false);
        }

        geometry.Freeze();
        context.DrawGeometry(WarningFillBrush, WarningPen, geometry);
        var warning = Text("!", 12d, WarningBrush, FontWeights.Bold);
        context.DrawText(
            warning,
            new Point(
                center.X - warning.WidthIncludingTrailingWhitespace / 2d,
                center.Y - warning.Height / 2d + 1d));
    }

    private Guid? HitTestConnection(Point point)
    {
        var nodes = NodesById();
        foreach (var connection in _profile.Connections.Reverse())
        {
            if (!nodes.TryGetValue(connection.SourceNodeId, out var source) ||
                !nodes.TryGetValue(connection.TargetNodeId, out var target))
            {
                continue;
            }

            var start = OutputPort(source);
            var end = InputPort(target);
            var controlOffset = Math.Max(55d, Math.Abs(end.X - start.X) * 0.45d);
            var firstControl = new Point(start.X + controlOffset, start.Y);
            var secondControl = new Point(end.X - controlOffset, end.Y);
            var previous = start;
            for (var index = 1; index <= 24; index++)
            {
                var current = Bezier(start, firstControl, secondControl, end, index / 24d);
                if (DistanceToSegment(point, previous, current) <= 7d)
                {
                    return connection.Id;
                }

                previous = current;
            }
        }

        return null;
    }

    private void SelectNodeAndNotify(Guid nodeId)
    {
        _selectedNodeId = nodeId;
        _selectedConnectionId = null;
        NodeSelected?.Invoke(nodeId);
        InvalidateVisual();
    }

    private IReadOnlyDictionary<Guid, AudioNode> NodesById() =>
        _profile.Nodes
            .GroupBy(node => node.Id)
            .ToDictionary(group => group.Key, group => group.First());

    private static StreamGeometry ConnectionGeometry(Point start, Point end)
    {
        var controlOffset = Math.Max(55d, Math.Abs(end.X - start.X) * 0.45d);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, false, false);
            context.BezierTo(
                new Point(start.X + controlOffset, start.Y),
                new Point(end.X - controlOffset, end.Y),
                end,
                true,
                false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnConnection(Point start, Point end, double progress)
    {
        var controlOffset = Math.Max(55d, Math.Abs(end.X - start.X) * 0.45d);
        return Bezier(
            start,
            new Point(start.X + controlOffset, start.Y),
            new Point(end.X - controlOffset, end.Y),
            end,
            progress);
    }

    private static Geometry NodeGeometry(Rect bounds, NodeKind kind)
    {
        if (kind == NodeKind.Capture)
        {
            var rounded = new RectangleGeometry(bounds, 24d, 24d);
            rounded.Freeze();
            return rounded;
        }

        Point[] points = kind switch
        {
            NodeKind.Loopback =>
            [
                new(bounds.Left + 15d, bounds.Top),
                new(bounds.Right - 15d, bounds.Top),
                new(bounds.Right, bounds.Top + bounds.Height / 2d),
                new(bounds.Right - 15d, bounds.Bottom),
                new(bounds.Left + 15d, bounds.Bottom),
                new(bounds.Left, bounds.Top + bounds.Height / 2d),
            ],
            NodeKind.Mixer =>
            [
                new(bounds.Left + 11d, bounds.Top),
                new(bounds.Right - 11d, bounds.Top),
                new(bounds.Right, bounds.Top + 11d),
                new(bounds.Right, bounds.Bottom - 11d),
                new(bounds.Right - 11d, bounds.Bottom),
                new(bounds.Left + 11d, bounds.Bottom),
                new(bounds.Left, bounds.Bottom - 11d),
                new(bounds.Left, bounds.Top + 11d),
            ],
            NodeKind.Render =>
            [
                bounds.TopLeft,
                new(bounds.Right - 22d, bounds.Top),
                new(bounds.Right, bounds.Top + bounds.Height / 2d),
                new(bounds.Right - 22d, bounds.Bottom),
                bounds.BottomLeft,
            ],
            _ => [bounds.TopLeft, bounds.TopRight, bounds.BottomRight, bounds.BottomLeft],
        };

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], true, true);
            context.PolyLineTo(points[1..], true, false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point Bezier(Point p0, Point p1, Point p2, Point p3, double t)
    {
        var oneMinusT = 1d - t;
        var a = oneMinusT * oneMinusT * oneMinusT;
        var b = 3d * oneMinusT * oneMinusT * t;
        var c = 3d * oneMinusT * t * t;
        var d = t * t * t;
        return new Point(
            a * p0.X + b * p1.X + c * p2.X + d * p3.X,
            a * p0.Y + b * p1.Y + c * p2.Y + d * p3.Y);
    }

    private static double DistanceToSegment(Point point, Point start, Point end)
    {
        var segment = end - start;
        var lengthSquared = segment.LengthSquared;
        if (lengthSquared <= double.Epsilon)
        {
            return Distance(point, start);
        }

        var t = Math.Clamp(Vector.Multiply(point - start, segment) / lengthSquared, 0d, 1d);
        return Distance(point, start + segment * t);
    }

    private static Rect NodeBounds(AudioNode node) =>
        new(node.X, node.Y, NodeWidth, NodeHeight);

    private static Point InputPort(AudioNode node) =>
        new(node.X, node.Y + NodeHeight / 2d);

    private static Point OutputPort(AudioNode node) =>
        new(node.X + NodeWidth, node.Y + NodeHeight / 2d);

    private static bool HasInput(NodeKind kind) =>
        kind is NodeKind.Mixer or NodeKind.Render;

    private static bool HasOutput(NodeKind kind) =>
        kind is NodeKind.Capture or NodeKind.Loopback or NodeKind.Mixer;

    private static string NodeLabel(NodeKind kind) => kind switch
    {
        NodeKind.Capture => "CAPTURE · OUT",
        NodeKind.Loopback => "LOOPBACK · OUT",
        NodeKind.Mixer => "MIXER · IN / OUT",
        NodeKind.Render => "RENDER · IN",
        _ => kind.ToString().ToUpperInvariant(),
    };

    private static string KindSymbol(NodeKind kind) => kind switch
    {
        NodeKind.Capture => "◉",
        NodeKind.Loopback => "↻",
        NodeKind.Mixer => "Σ",
        NodeKind.Render => "▸",
        _ => "•",
    };

    private static Brush KindBrush(NodeKind kind) => kind switch
    {
        NodeKind.Capture => CaptureBrush,
        NodeKind.Loopback => LoopbackBrush,
        NodeKind.Mixer => MixerBrush,
        NodeKind.Render => RenderBrush,
        _ => TextBrush,
    };

    private static FormattedText Text(
        string value,
        double size,
        Brush brush,
        FontWeight? weight = null) =>
        new(
            value,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size,
            brush,
            1d);

    private static double Distance(Point first, Point second) => (first - second).Length;

    private static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static Pen Pen(Brush brush, double thickness, double[]? dashPattern = null)
    {
        var pen = new Pen(brush, thickness);
        if (dashPattern is not null)
        {
            pen.DashStyle = new DashStyle(dashPattern, 0d);
        }

        pen.Freeze();
        return pen;
    }

    private bool HasTransientCycleWarning =>
        _transientCycleWarning is not null &&
        DateTimeOffset.UtcNow < _transientCycleWarningExpiresAt;

    private void UpdateAnimationSubscription() =>
        SetAnimationSubscription(
            IsLoaded && (_isRoutingActive || HasTransientCycleWarning));

    private void SetAnimationSubscription(bool subscribe)
    {
        if (_animationSubscribed == subscribe)
        {
            return;
        }

        if (subscribe)
        {
            _lastRenderingTime = null;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }
        else
        {
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
        }

        _animationSubscribed = subscribe;
    }

    private void CompositionTarget_Rendering(object? sender, EventArgs eventArgs)
    {
        if (_transientCycleWarning is not null && !HasTransientCycleWarning)
        {
            _transientCycleWarning = null;
            UpdateAnimationSubscription();
            InvalidateVisual();
        }

        if (eventArgs is not RenderingEventArgs rendering)
        {
            return;
        }

        if (_lastRenderingTime is TimeSpan previousRenderingTime)
        {
            var elapsed = rendering.RenderingTime - previousRenderingTime;
            if (elapsed >= TimeSpan.Zero && elapsed < AnimationFrameInterval)
            {
                return;
            }
        }

        _lastRenderingTime = rendering.RenderingTime;
        _flowPhase = rendering.RenderingTime.TotalSeconds * 0.42d % 1d;
        InvalidateVisual();
    }
}
