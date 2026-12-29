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
        contribution.Discover(StyleProperties.ProgressFillShadow);
        contribution.Discover(StyleProperties.ProgressOverlayShadow);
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
        RgbaColor fill = hasFillStyle && fillStyle.Value is { } selectedFill
            ? new RgbaColor(selectedFill.R, selectedFill.G, selectedFill.B, byte.MaxValue)
            : TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
                ? colour.Value : FrameworkStyleDefaults.ProgressBarUnresolvedFillColorValue;
        BorderRadii fallbackRadii = new(FrameworkStyleDefaults.ProgressBarRadius.Value.Value);
        BorderRadii radii = DrawingStyleCapture.GetBorderRadii(this, fallbackRadii);
        CssGradient? gradient = TryGetEffectiveStyle(StyleProperties.ProgressFillImage,
            out EffectiveStyle<CssGradient?> fillImage) ? fillImage.Value : null;
        bool suppressThemeFill = DrawingStyleCapture.IsAuthored(this, StyleProperties.ProgressFillColor) ||
            DrawingStyleCapture.HasAuthoredColourReset(this, StyleProperties.ProgressFillColor) ||
            fillStyle.Value is null && (DrawingStyleCapture.IsAuthored(this, StyleProperties.Color) ||
                DrawingStyleCapture.HasAuthoredColourReset(this, StyleProperties.Color));
        bool SuppressesThemeFill(StyleSource source) => suppressThemeFill && source.Origin == StyleOrigin.Theme;
        if (gradient is not null && SuppressesThemeFill(fillImage.Source)) gradient = null;
        BoxShadowList? GetShadow(StyleProperty<BoxShadowList?> property)
        {
            if (!TryGetEffectiveStyle(property, out EffectiveStyle<BoxShadowList?> shadow)) return null;
            if (SuppressesThemeFill(shadow.Source)) return null;
            return shadow.Value;
        }
        BoxShadowList? fillShadows = GetShadow(StyleProperties.ProgressFillShadow);
        BoxShadowList? overlayShadows = GetShadow(StyleProperties.ProgressOverlayShadow);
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
            context.SeparateBlockDecoration ? null : track, radii, fill, gradient, fillShadows, overlayShadows);
    }
}

internal sealed record ProgressBarDrawing(int Value, bool IsIndeterminate, double? SegmentPosition,
    RgbaColor? TrackColour, BorderRadii Radii, RgbaColor FillColour, CssGradient? FillGradient,
    BoxShadowList? FillShadows, BoxShadowList? OverlayShadows) : ControlDrawing
{
    internal override bool RequestsNextFrame => SegmentPosition is not null;
    internal double Radius => Radii.IsUniform ? Radii.TopLeft : 0;

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        if (TrackColour is { } trackColour)
            RoundedBoxPainter.DrawBackground(context, new LogicalBounds(0, 0, width, height), Radii, trackColour);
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
        if (fillWidth > 0)
        {
            var fillBounds = new LogicalBounds(fillX, 0, fillWidth, height);
            BorderRadii fillRadii = Radii;
            if (Radii.IsUniform)
            {
                double radius = Math.Min(Radii.TopLeft, Math.Min(width, height) / 2);
                fillRadii = new BorderRadii(Math.Min(radius, Math.Min(fillWidth, height) / 2));
            }

            RoundedBoxContour fillContour = RoundedBoxContour.FromRadii(fillBounds, fillRadii);
            if (FillGradient is { } gradient)
                GradientPainter.Draw(context, gradient, fillContour);
            else if (fillRadii.IsUniform)
                context.DrawRoundedBox(fillBounds, fillRadii.TopLeft, FillColour, 0, null, null);
            else
                RoundedBoxPainter.FillContour(context, fillContour, FillColour, context.PixelScale);

            if (FillShadows is { } fillShadows)
                BoxShadowPainter.DrawInsets(context, fillContour, fillShadows);
        }

        if (OverlayShadows is { } overlayShadows)
        {
            RoundedBoxContour overlayContour = RoundedBoxContour.FromRadii(new LogicalBounds(0, 0, width, height), Radii);
            BoxShadowPainter.DrawInsets(context, overlayContour, overlayShadows);
        }
    }
}
