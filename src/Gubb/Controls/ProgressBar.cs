using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A passive horizontal display of determinate progress from zero to one hundred.</summary>
/// <remarks>Assigning <see cref="Value"/> clamps it to 0–100 and redraws only when the clamped value changes. The control does not advance progress itself.</remarks>
public class ProgressBar : Control
{
    internal override string TestingControlKind => "ProgressBar";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.BorderRadius);
        contribution.Discover(StyleProperties.ProgressFillColor);
        contribution.Discover(StyleProperties.ProgressFillImage);
        contribution.Add(FrameworkStyleDefaults.ProgressBarRadius);
        contribution.Add(FrameworkStyleDefaults.ProgressBarFillColor);
        return false;
    }

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() =>
        base.GetFrameworkStateDefaults() is { First: not null } inputFallback
            ? inputFallback : new FrameworkStateDefaults(FrameworkStyleDefaults.ProgressBarBackground);
    private int _value;

    /// <summary>Creates a progress display at zero.</summary>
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
        RgbaColor? track = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background)
            ? background.Value : GetUnresolvedFrameworkBackground();
        bool hasFillStyle = TryGetEffectiveStyle(StyleProperties.ProgressFillColor, out EffectiveStyle<RgbColor?> fillStyle);
        RgbColor fill = hasFillStyle && fillStyle.Value is { } selectedFill
            ? selectedFill
            : TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
                ? colour.Value : FrameworkStyleDefaults.ProgressBarUnresolvedFillColorValue;
        double radius = TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> borderRadius)
            ? borderRadius.Value : FrameworkStyleDefaults.ProgressBarRadius.Value.Value;
        CssVerticalGradient? gradient = TryGetEffectiveStyle(StyleProperties.ProgressFillImage,
            out EffectiveStyle<CssVerticalGradient?> fillImage) ? fillImage.Value : null;
        if (gradient is not null && fillImage.Source.Origin == StyleOrigin.Theme &&
            (DrawingStyleCapture.IsAuthored(this, StyleProperties.ProgressFillColor) ||
             DrawingStyleCapture.HasAuthoredColourReset(this, StyleProperties.ProgressFillColor) ||
             fillStyle.Value is null && (DrawingStyleCapture.IsAuthored(this, StyleProperties.Color) ||
                 DrawingStyleCapture.HasAuthoredColourReset(this, StyleProperties.Color))))
            gradient = null;
        return new ProgressBarDrawing(_value, context.SeparateBlockDecoration ? null : track, radius, fill, gradient);
    }
}

internal sealed record ProgressBarDrawing(int Value, RgbaColor? TrackColour, double Radius,
    RgbColor FillColour, CssVerticalGradient? FillGradient) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        double radius = double.IsFinite(Radius) ? Math.Clamp(Radius, 0, Math.Min(width, height) / 2) : 0;
        if (TrackColour is { } trackColour)
            context.DrawRoundedBox(new LogicalBounds(0, 0, width, height), radius, trackColour, 0, null, null);
        double fillWidth = width * (Math.Clamp(Value, 0, 100) / 100d);
        if (fillWidth <= 0) return;
        if (FillGradient is { } gradient)
            GradientPainter.DrawVertical(context, gradient, 0, 0, fillWidth, height, radius);
        else
            context.DrawRoundedBox(new LogicalBounds(0, 0, fillWidth, height),
                Math.Min(radius, Math.Min(fillWidth, height) / 2),
                new RgbaColor(FillColour.R, FillColour.G, FillColour.B, byte.MaxValue), 0, null, null);
    }
}
