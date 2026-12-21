using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Identifies whether a ProgressBar shows a known percentage or ongoing work.</summary>
public enum ProgressBarMode
{
    /// <summary>Shows the current <see cref="ProgressBar.Value"/> as a percentage.</summary>
    Determinate,
    /// <summary>Shows a moving segment while the duration is unknown.</summary>
    Indeterminate
}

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
    private ProgressBarMode _mode;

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

    /// <summary>Gets or sets whether the bar shows a percentage or an indeterminate animation.</summary>
    /// <remarks>Changing mode keeps <see cref="Value"/> unchanged. Ordinary construction starts determinate.</remarks>
    public ProgressBarMode Mode
    {
        get { VerifyOwnerThread(); return _mode; }
        set
        {
            VerifyOwnerThread();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_mode == value) return;
            _mode = value;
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
        double? segmentPosition = null;
        if (_mode == ProgressBarMode.Indeterminate && ControlEnabledState.IsEnabled(this) &&
            context.PresentationTimestamp is long timestamp)
        {
            long halfCycle = System.Diagnostics.Stopwatch.Frequency;
            long cycle = halfCycle * 2;
            long phase = timestamp % cycle;
            if (phase < 0) phase += cycle;
            segmentPosition = phase <= halfCycle
                ? (double)phase / halfCycle
                : (double)(cycle - phase) / halfCycle;
        }

        return new ProgressBarDrawing(_value, _mode == ProgressBarMode.Indeterminate, segmentPosition,
            context.SeparateBlockDecoration ? null : track, radius, fill, gradient);
    }
}

internal sealed record ProgressBarDrawing(int Value, bool IsIndeterminate, double? SegmentPosition,
    RgbaColor? TrackColour, double Radius, RgbColor FillColour, CssVerticalGradient? FillGradient) : ControlDrawing
{
    internal override bool RequestsNextFrame => SegmentPosition is not null;

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        double radius = double.IsFinite(Radius) ? Math.Clamp(Radius, 0, Math.Min(width, height) / 2) : 0;
        if (TrackColour is { } trackColour)
            context.DrawRoundedBox(new LogicalBounds(0, 0, width, height), radius, trackColour, 0, null, null);
        double fillX = 0;
        double fillWidth;
        if (IsIndeterminate)
        {
            fillWidth = width / 3;
            fillX = (width - fillWidth) * (SegmentPosition ?? 0.5);
        }
        else
        {
            fillWidth = width * (Math.Clamp(Value, 0, 100) / 100d);
        }
        if (fillWidth <= 0) return;
        double fillRadius = Math.Min(radius, Math.Min(fillWidth, height) / 2);
        if (FillGradient is { } gradient)
            GradientPainter.DrawVertical(context, gradient, fillX, 0, fillWidth, height, fillRadius);
        else
            context.DrawRoundedBox(new LogicalBounds(fillX, 0, fillWidth, height),
                fillRadius,
                new RgbaColor(FillColour.R, FillColour.G, FillColour.B, byte.MaxValue), 0, null, null);
    }
}
