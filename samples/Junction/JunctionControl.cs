using System.Diagnostics;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Junction;

public enum JunctionService
{
    North,
    South
}

[GubbComponent("example.junction")]
[GubbMarkupName("html", "example-junction")]
public sealed class JunctionControl : CustomControl
{
    private const double DragThreshold = 4;
    private const double MarkerHalfWidth = 7;
    private const double MarkerHalfHeight = 5;
    private const double CaptionWidth = 105;
    private const double CaptionHeight = 22;
    private const double CaptionGap = 8;
    private const double PhaseSeconds = 12;
    private const int CurveIntervals = 50;
    private static readonly LogicalPoint FixedViewCentre = new(80, 7);
    private static readonly TrainRoute NorthRoute = CreateNorthRoute();
    private static readonly TrainRoute SouthRoute = new([
        new LogicalPoint(100, 0),
        new LogicalPoint(160, 65)
    ]);

    private JunctionService _selectedService = JunctionService.North;
    private EventHandler? _selectionChanged;
    private double _phase = 0.32;
    private long _phaseStartedAt;
    private bool _isPaused = true;
    private bool _followSelection = true;
    private double _zoom = 1;
    private double _panX;
    private double _panY;
    private DisplayedJunction? _displayed;
    private JunctionService? _pressedService;
    private double _pressX;
    private double _pressY;
    private double _panStartX;
    private double _panStartY;
    private bool _isPanning;

    public JunctionControl() : base(handlesPointerDrag: true)
    {
        Tag = "div";
        AddClass("junction-plot");
        PointerWheel += HandlePointerWheel;
    }

    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        "example.junction", static () => new JunctionControl());

    public JunctionService SelectedService
    {
        get { VerifyOwnerThreadAccess(); return _selectedService; }
    }

    public bool IsPaused
    {
        get { VerifyOwnerThreadAccess(); return _isPaused; }
    }

    public event EventHandler? SelectionChanged
    {
        add { VerifyOwnerThreadAccess(); _selectionChanged += value; }
        remove { VerifyOwnerThreadAccess(); _selectionChanged -= value; }
    }

    public void TogglePaused()
    {
        VerifyOwnerThreadAccess();
        long now = Stopwatch.GetTimestamp();
        if (_isPaused)
            _phaseStartedAt = now;
        else
            _phase = PhaseAt(now);

        _isPaused = !_isPaused;
        InvalidatePaint();
    }

    protected override void DescribeInspection(ControlInspection inspection)
    {
        base.DescribeInspection(inspection);
        inspection.Add("selected-service", (int)_selectedService);
        if (_isPaused && inspection.ContentBounds is { } contentBounds &&
            _displayed is { } displayed && contentBounds.Width == displayed.ContentBounds.Width &&
            contentBounds.Height == displayed.ContentBounds.Height)
        {
            AddTrainRegion(inspection, "train-north", displayed.North, displayed.Transform);
            AddTrainRegion(inspection, "train-south", displayed.South, displayed.Transform);
        }
    }

    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
        new(480, 640, 360);

    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        LogicalBounds bounds = input.ContentBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        double phase = PhaseAt(input.PaintTimestamp);
        if (!_isPaused)
            drawing.RequestNextFrame();

        (LogicalPoint north, LogicalPoint south) = TrainPositions(phase);
        DrawingTransform transform = CreateViewTransform(bounds, north, south);

        var northColour = _selectedService == JunctionService.North
            ? new RgbaColor(210, 95, 35, 255)
            : new RgbaColor(100, 115, 135, 230);
        var southColour = _selectedService == JunctionService.South
            ? new RgbaColor(210, 95, 35, 255)
            : new RgbaColor(100, 115, 135, 230);

        drawing.WithTransform(transform, plot =>
        {
            plot.DrawPolyline(NorthRoute.Line, 4, northColour);
            plot.DrawPolyline(SouthRoute.Line, 4, southColour);
            plot.FillRectangle(new LogicalBounds(94, -6, 12, 12), new RgbaColor(55, 68, 82, 255));
            DrawTrain(plot, north, new RgbaColor(30, 125, 190, 255));
            DrawTrain(plot, south, new RgbaColor(45, 155, 95, 255));
        });

        LogicalBounds northOnScreen = TransformBounds(transform, TrainBounds(north));
        LogicalBounds southOnScreen = TransformBounds(transform, TrainBounds(south));
        drawing.DrawText("North service", CaptionBounds(northOnScreen, left: true));
        drawing.DrawText("South service", CaptionBounds(southOnScreen, left: false));

        _displayed = new DisplayedJunction(bounds, north, south, transform);
    }

    protected override bool OnPointerDragStarted(CustomControlPointerPosition position)
    {
        if (_displayed is not { } displayed || position.ContentWidth != displayed.ContentBounds.Width ||
            position.ContentHeight != displayed.ContentBounds.Height)
            return false;

        _pressedService = FindService(displayed, position);
        _pressX = position.X;
        _pressY = position.Y;
        _isPanning = false;
        LogicalPoint displayedCentre = displayed.Transform.Map(FixedViewCentre);
        _panStartX = displayedCentre.X - displayed.ContentBounds.Width / 2;
        _panStartY = displayedCentre.Y - displayed.ContentBounds.Height / 2;

        return true;
    }

    protected override void OnPointerDragMoved(CustomControlPointerPosition position)
    {
        double deltaX = position.X - _pressX;
        double deltaY = position.Y - _pressY;
        if (!_isPanning && double.Hypot(deltaX, deltaY) < DragThreshold)
            return;

        UpdatePan(deltaX, deltaY);
    }

    protected override void OnPointerDragReleased(CustomControlPointerPosition position)
    {
        JunctionService? pressedService = _pressedService;
        double deltaX = position.X - _pressX;
        double deltaY = position.Y - _pressY;
        bool crossedPanThreshold = double.Hypot(deltaX, deltaY) >= DragThreshold;
        if (_isPanning || crossedPanThreshold)
        {
            double releasePanX = _panStartX + deltaX;
            double releasePanY = _panStartY + deltaY;
            if (!_isPanning || _panX != releasePanX || _panY != releasePanY)
                UpdatePan(deltaX, deltaY);
        }

        bool wasPanning = _isPanning;
        ClearGesture();
        if (!wasPanning && pressedService is { } service)
            SelectService(service);
    }

    protected override void OnPointerDragCancelled() => ClearGesture();

    private static void AddTrainRegion(ControlInspection inspection, string name, LogicalPoint centre,
        DrawingTransform transform)
    {
        inspection.AddRegion(name, TransformBounds(transform, TrainBounds(centre)));
    }

    private static LogicalBounds TransformBounds(DrawingTransform transform, LogicalBounds bounds)
    {
        LogicalPoint topLeft = transform.Map(new LogicalPoint(bounds.X, bounds.Y));
        LogicalPoint bottomRight = transform.Map(new LogicalPoint(bounds.Right, bounds.Bottom));
        return new LogicalBounds(topLeft.X, topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y);
    }

    private static LogicalBounds CaptionBounds(LogicalBounds marker, bool left)
    {
        double x = left ? marker.X - CaptionGap - CaptionWidth : marker.Right + CaptionGap;
        return new LogicalBounds(x, marker.Y + (marker.Height - CaptionHeight) / 2,
            CaptionWidth, CaptionHeight);
    }

    private void UpdatePan(double deltaX, double deltaY)
    {
        _isPanning = true;
        _followSelection = false;
        _panX = _panStartX + deltaX;
        _panY = _panStartY + deltaY;
        InvalidatePaint();
    }

    private static void DrawTrain(CustomDrawingBuilder drawing, LogicalPoint point, RgbaColor colour) =>
        drawing.FillRectangle(TrainBounds(point), colour);

    private static LogicalBounds TrainBounds(LogicalPoint centre) =>
        new(centre.X - MarkerHalfWidth, centre.Y - MarkerHalfHeight, MarkerHalfWidth * 2, MarkerHalfHeight * 2);

    private static JunctionService? FindService(DisplayedJunction displayed, CustomControlPointerPosition pointer)
    {
        if (!displayed.Transform.TryInverse(out DrawingTransform inverse))
            return null;

        LogicalPoint worldPointer = inverse.Map(new LogicalPoint(pointer.X, pointer.Y));
        bool nearNorth = ContainsTrain(TrainBounds(displayed.North), worldPointer);
        bool nearSouth = ContainsTrain(TrainBounds(displayed.South), worldPointer);
        if (!nearNorth && !nearSouth)
            return null;

        if (nearNorth && nearSouth)
            return DistanceSquared(worldPointer, displayed.North) <= DistanceSquared(worldPointer, displayed.South)
                ? JunctionService.North
                : JunctionService.South;

        return nearNorth ? JunctionService.North : JunctionService.South;
    }

    private static bool ContainsTrain(LogicalBounds bounds, LogicalPoint point) =>
        point.X >= bounds.X && point.X <= bounds.Right && point.Y >= bounds.Y && point.Y <= bounds.Bottom;

    private void HandlePointerWheel(object? sender, UiPointerWheelEventArgs args)
    {
        if (args.VerticalDelta == 0 || _displayed is not { } displayed)
            return;

        double wheelSteps = args.Unit switch
        {
            PointerWheelDeltaUnit.Detents => -args.VerticalDelta,
            PointerWheelDeltaUnit.LogicalPixels => -args.VerticalDelta / 120,
            _ => 0
        };
        if (wheelSteps == 0)
            return;

        double nextZoom = Math.Clamp(_zoom * Math.Pow(1.2, Math.Clamp(wheelSteps, -4, 4)), 0.5, 8);
        if (nextZoom == _zoom)
            return;

        double zoomRatio = nextZoom / _zoom;
        double offsetX = args.X - displayed.ContentBounds.Width / 2 - _panX;
        double offsetY = args.Y - displayed.ContentBounds.Height / 2 - _panY;
        _panX += (1 - zoomRatio) * offsetX;
        _panY += (1 - zoomRatio) * offsetY;
        _zoom = nextZoom;
        args.Handled = true;
        InvalidatePaint();
    }

    private void SelectService(JunctionService service)
    {
        bool selectionChanged = _selectedService != service;
        _selectedService = service;
        _followSelection = true;
        _panX = 0;
        _panY = 0;
        InvalidatePaint();
        if (selectionChanged)
            _selectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private DrawingTransform CreateViewTransform(LogicalBounds bounds, LogicalPoint north, LogicalPoint south)
    {
        LogicalPoint centre = FixedViewCentre;
        if (_followSelection)
            centre = _selectedService == JunctionService.North ? north : south;
        return DrawingTransform.Scale(_zoom, _zoom).Then(DrawingTransform.Translation(
            bounds.Width / 2 + _panX - centre.X * _zoom,
            bounds.Height / 2 + _panY - centre.Y * _zoom));
    }

    private (LogicalPoint North, LogicalPoint South) TrainPositions(double phase) =>
        (NorthRoute.At(phase), SouthRoute.At((phase + 0.36) % 1));

    private double PhaseAt(long timestamp) => _isPaused
        ? _phase
        : (_phase + Stopwatch.GetElapsedTime(_phaseStartedAt, timestamp).TotalSeconds / PhaseSeconds) % 1;

    private void ClearGesture()
    {
        _pressedService = null;
        _isPanning = false;
    }

    private static double DistanceSquared(LogicalPoint left, LogicalPoint right)
    {
        double dx = left.X - right.X;
        double dy = left.Y - right.Y;
        return dx * dx + dy * dy;
    }

    private static TrainRoute CreateNorthRoute()
    {
        var points = new LogicalPoint[CurveIntervals + 2];
        LogicalPoint start = new(0, 0);
        LogicalPoint control = new(50, 100);
        LogicalPoint end = new(100, 0);
        for (int index = 0; index <= CurveIntervals; index++)
        {
            double amount = (double)index / CurveIntervals;
            double inverse = 1 - amount;
            points[index] = new LogicalPoint(
                inverse * inverse * start.X + 2 * inverse * amount * control.X + amount * amount * end.X,
                inverse * inverse * start.Y + 2 * inverse * amount * control.Y + amount * amount * end.Y);
        }

        points[^1] = new LogicalPoint(125, -50);
        return new TrainRoute(points);
    }

    private sealed record DisplayedJunction(LogicalBounds ContentBounds, LogicalPoint North,
        LogicalPoint South, DrawingTransform Transform);

    private sealed class TrainRoute
    {
        private readonly double[] _cumulativeLength;
        private readonly double _length;

        internal TrainRoute(LogicalPoint[] points)
        {
            Points = points;
            Line = new Polyline(points);
            _cumulativeLength = new double[points.Length];
            for (int index = 1; index < points.Length; index++)
            {
                LogicalPoint previous = points[index - 1];
                LogicalPoint current = points[index];
                _cumulativeLength[index] = _cumulativeLength[index - 1] +
                    double.Hypot(current.X - previous.X, current.Y - previous.Y);
            }
            _length = _cumulativeLength[^1];
        }

        internal LogicalPoint[] Points { get; }
        internal Polyline Line { get; }

        internal LogicalPoint At(double phase)
        {
            double distance = phase * _length;
            for (int index = 1; index < Points.Length; index++)
            {
                if (distance > _cumulativeLength[index])
                    continue;

                double segmentLength = _cumulativeLength[index] - _cumulativeLength[index - 1];
                double amount = segmentLength == 0 ? 0 :
                    (distance - _cumulativeLength[index - 1]) / segmentLength;
                LogicalPoint start = Points[index - 1];
                LogicalPoint end = Points[index];
                return new LogicalPoint(start.X + (end.X - start.X) * amount,
                    start.Y + (end.Y - start.Y) * amount);
            }

            return Points[^1];
        }
    }
}
