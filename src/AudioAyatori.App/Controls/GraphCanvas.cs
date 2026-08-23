using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AudioAyatori.Core.Models;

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

    private static readonly Brush CanvasBrush = Brush("#0A0F16");
    private static readonly Brush GridBrush = Brush("#15202D");
    private static readonly Brush NodeBrush = Brush("#172333");
    private static readonly Brush SelectedNodeBrush = Brush("#20364A");
    private static readonly Brush TextBrush = Brush("#F0F6FC");
    private static readonly Brush MutedBrush = Brush("#657184");
    private static readonly Brush AccentBrush = Brush("#45D5A2");
    private static readonly Brush CaptureBrush = Brush("#57B8FF");
    private static readonly Brush MixerBrush = Brush("#C68CFF");
    private static readonly Brush RenderBrush = Brush("#FFB457");
    private static readonly Pen GridPen = Pen(GridBrush, 1d);
    private static readonly Pen EdgePen = Pen(AccentBrush, 2.2d);
    private static readonly Pen MutedEdgePen = Pen(MutedBrush, 1.5d, [4d, 4d]);
    private static readonly Pen SelectedEdgePen = Pen(Brush("#FFFFFF"), 3.2d);

    private AudioProfile _profile = AudioProfile.Create("New profile");
    private Guid? _selectedNodeId;
    private Guid? _selectedConnectionId;
    private Guid? _pendingSourceNodeId;
    private Guid? _dragNodeId;
    private Vector _dragOffset;

    public GraphCanvas()
    {
        Focusable = true;
        MinWidth = 980d;
        MinHeight = 680d;
        ClipToBounds = true;
    }

    public event Action<Guid>? NodeSelected;

    public event Action<Guid>? ConnectionSelected;

    public event Action? SelectionCleared;

    public event Action<Guid, Guid>? ConnectionRequested;

    public event Action<Guid, double, double>? NodeMoved;

    public AudioProfile Profile => _profile;

    public void SetProfile(AudioProfile profile)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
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
        InvalidateVisual();
    }

    public void SelectConnection(Guid? connectionId)
    {
        _selectedConnectionId = connectionId;
        _selectedNodeId = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(CanvasBrush, null, new Rect(RenderSize));
        DrawGrid(drawingContext);

        var nodes = NodesById();
        foreach (var connection in _profile.Connections)
        {
            if (nodes.TryGetValue(connection.SourceNodeId, out var source) &&
                nodes.TryGetValue(connection.TargetNodeId, out var target))
            {
                DrawConnection(drawingContext, connection, source, target);
            }
        }

        foreach (var node in _profile.Nodes)
        {
            DrawNode(drawingContext, node);
        }

        if (_pendingSourceNodeId is Guid pendingId &&
            nodes.TryGetValue(pendingId, out var pendingNode))
        {
            var position = OutputPort(pendingNode);
            drawingContext.DrawEllipse(null, Pen(AccentBrush, 3d), position, 11d, 11d);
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
        AudioNode target)
    {
        var start = OutputPort(source);
        var end = InputPort(target);
        var geometry = ConnectionGeometry(start, end);
        var pen = connection.Id == _selectedConnectionId
            ? SelectedEdgePen
            : connection.Muted ? MutedEdgePen : EdgePen;
        context.DrawGeometry(null, pen, geometry);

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
        context.DrawRoundedRectangle(
            selected ? SelectedNodeBrush : NodeBrush,
            Pen(selected ? AccentBrush : KindBrush(node.Kind), selected ? 2.2d : 1.3d),
            bounds,
            8d,
            8d);

        context.DrawRectangle(
            KindBrush(node.Kind),
            null,
            new Rect(bounds.X, bounds.Y, 5d, bounds.Height));

        var title = Text(node.Name, 14d, TextBrush, FontWeights.SemiBold);
        title.MaxTextWidth = NodeWidth - 28d;
        title.MaxTextHeight = 22d;
        title.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(title, new Point(bounds.X + 15d, bounds.Y + 13d));

        var subtitle = Text(NodeLabel(node.Kind), 11d, KindBrush(node.Kind));
        context.DrawText(subtitle, new Point(bounds.X + 15d, bounds.Y + 48d));

        if (HasInput(node.Kind))
        {
            context.DrawEllipse(KindBrush(node.Kind), Pen(CanvasBrush, 2d), InputPort(node), PortRadius, PortRadius);
        }

        if (HasOutput(node.Kind))
        {
            context.DrawEllipse(KindBrush(node.Kind), Pen(CanvasBrush, 2d), OutputPort(node), PortRadius, PortRadius);
        }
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

    private static Brush KindBrush(NodeKind kind) => kind switch
    {
        NodeKind.Capture or NodeKind.Loopback => CaptureBrush,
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
}
