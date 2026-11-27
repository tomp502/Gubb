using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A passive horizontal display of determinate progress from zero to one hundred.</summary>
public sealed class ProgressBar : Control
{
    private int _value;

    public ProgressBar() => AddClass("gubb-progress");

    /// <summary>Gets or sets progress from zero to one hundred. Values outside that range are clamped.</summary>
    public int Value
    {
        get { VerifyOwnerThread(); return _value; }
        set
        {
            VerifyOwnerThread();
            int clamped = Math.Clamp(value, 0, 100);
            if (_value == clamped) return;
            _value = clamped;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        return new ContentMeasurement(0, 160, 16);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor? track = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background)
            ? background.Value : FrameworkStyleDefaults.BackgroundFor(this);
        RgbColor fill = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> foreground)
            ? foreground.Value : new RgbColor(37, 99, 235);
        return new ProgressBarDrawing(_value, track, fill);
    }
}

internal sealed record ProgressBarDrawing(int Value, RgbaColor? TrackColour, RgbColor FillColour) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        if (TrackColour is { } trackColour)
            context.FillRectangle(new LogicalBounds(0, 0, width, height), trackColour);
        double fillWidth = width * (Math.Clamp(Value, 0, 100) / 100d);
        if (fillWidth > 0) context.FillRectangle(new LogicalBounds(0, 0, fillWidth, height), FillColour);
    }
}
