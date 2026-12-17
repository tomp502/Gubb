using System.Diagnostics;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;

namespace Gubb.LiveDashboard;

internal sealed class MotionMarker : CustomControl
{
    private long _motionStartedAt;
    private double _frozenPhase;
    private bool _enabled;

    internal bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            long now = Stopwatch.GetTimestamp();
            if (value)
                _motionStartedAt = now;
            else
                _frozenPhase = PhaseAt(now);
            _enabled = value;
            InvalidatePaint();
        }
    }

    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
        new(0, 0, 0);

    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        double phase = _enabled ? PhaseAt(input.PaintTimestamp) : _frozenPhase;
        int runway = Math.Min(120, Math.Max(0, (int)input.ContentBounds.Width - 10));
        double left = phase * runway;
        drawing.FillRectangle(new LogicalBounds(left, 4, 8, 8), new RgbColor(5, 122, 209));
        if (_enabled) drawing.RequestNextFrame();
    }

    private double PhaseAt(long timestamp)
    {
        if (_motionStartedAt == 0) return _frozenPhase;
        return (_frozenPhase + Stopwatch.GetElapsedTime(_motionStartedAt, timestamp).TotalSeconds / 2) % 1;
    }
}
