using System.Collections.ObjectModel;
using System.Globalization;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A single vertical series with a fixed value scale.</summary>
public sealed class BarChart : Control
{
    private readonly double _maximum;
    private ReadOnlyCollection<BarChartBar> _bars = Array.AsReadOnly(Array.Empty<BarChartBar>());
    private long _revision;

    public BarChart(double maximum)
    {
        VerifyMaximum(maximum);
        _maximum = maximum;
    }

    public double Maximum { get { VerifyPublicAccess(); return _maximum; } }
    public IReadOnlyList<BarChartBar> Bars { get { VerifyPublicAccess(); return _bars; } }

    public void SetBars(IEnumerable<BarChartBar> bars)
    {
        VerifyPublicAccess();
        ArgumentNullException.ThrowIfNull(bars);
        long revision = _revision;
        long attachmentVersion = AttachmentVersion;
        var snapshot = new List<BarChartBar>();
        foreach (BarChartBar? bar in bars)
        {
            VerifyEnumerationAuthority(revision, attachmentVersion);
            if (bar is null) throw new ArgumentException("Bars cannot contain null.", nameof(bars));
            ValidateLabel(bar.Label, nameof(bars));
            if (!double.IsFinite(bar.Value) || bar.Value < 0 || bar.Value > _maximum)
                throw new ArgumentOutOfRangeException(nameof(bars), "Each value must be finite and between zero and Maximum.");
            snapshot.Add(bar);
        }
        VerifyEnumerationAuthority(revision, attachmentVersion);

        _bars = Array.AsReadOnly(snapshot.ToArray());
        unchecked { _revision++; }
        NotifyChanged(UiChangeKind.Paint);
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        return new ContentMeasurement(160, 480, 240);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : null;
        if (context.SeparateBlockDecoration) background = null;
        bool hasColour = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> effectiveColour);
        RgbColor foreground = hasColour ? effectiveColour.Value : FrameworkStyleDefaults.Foreground;
        RgbColor seriesColour = hasColour ? effectiveColour.Value : FrameworkStyleDefaults.BarChartSeriesColor.Value.Value;
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> effectiveFontSize)
            ? effectiveFontSize.Value : FrameworkStyleDefaults.FontSizeFor(this);
        string? fontFamily = TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> effectiveFontFamily)
            ? effectiveFontFamily.Value : null;
        FontWeight weight = TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> effectiveWeight) ? effectiveWeight.Value : FontWeight.Normal;
        return new BarChartDrawing(_bars, _maximum, background, foreground, seriesColour, fontFamily, fontSize, weight);
    }

    private void VerifyEnumerationAuthority(long revision, long attachmentVersion)
    {
        VerifyPublicAccess();
        if (_revision != revision || AttachmentVersion != attachmentVersion)
            throw new InvalidOperationException("The BarChart changed while bars were being enumerated.");
    }

    private void VerifyPublicAccess()
    {
        VerifyOwnerThread();
        if (IsDisposed) throw new ObjectDisposedException(nameof(BarChart));
    }

    private static void VerifyMaximum(double maximum)
    {
        if (!double.IsFinite(maximum) || maximum <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximum), "Maximum must be finite and positive.");
    }

    internal static void ValidateLabel(string? label, string parameterName)
    {
        if (label is null) throw new ArgumentException("A bar label cannot be null.", parameterName);
        DropDownOption.ValidateUtf16(label, parameterName);
        if (label.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new ArgumentException("A bar label must be single-line and contain no control characters.", parameterName);
    }
}

public sealed record BarChartBar(string Label, double Value);

internal sealed record BarChartDrawing(ReadOnlyCollection<BarChartBar> Bars, double Maximum,
    RgbaColor? Background, RgbColor Foreground, RgbColor SeriesColour, string? FontFamily, double FontSize, FontWeight Weight) : ControlDrawing
{
    private static readonly RgbColor AxisColour = FrameworkStyleDefaults.BarChartAxisColor.Value.Value;

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        if (Background is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        if (Bars.Count == 0) return;

        double valueBand = Math.Min(18, height * 0.2);
        double labelBand = Math.Min(20, height * 0.2);
        double gap = Math.Min(4, height * 0.05);
        double plotTop = valueBand + gap;
        double baseline = Math.Max(plotTop, height - labelBand - gap);
        double plotHeight = Math.Max(0, baseline - plotTop);
        double axisHeight = Math.Min(1, height - baseline);
        if (axisHeight > 0) context.FillRectangle(new LogicalBounds(0, baseline, width, axisHeight), AxisColour);

        for (int index = 0; index < Bars.Count; index++)
        {
            double x = ((double)index / Bars.Count) * width;
            double slotEnd = ((double)(index + 1) / Bars.Count) * width;
            double itemWidth = Math.Clamp(slotEnd - x, 0, width - x);
            if (itemWidth <= 0) continue;

            BarChartBar bar = Bars[index];
            double inset = Math.Min(3, itemWidth * 0.1);
            double barX = Math.Clamp(x + inset, 0, width);
            double barRight = Math.Clamp(slotEnd - inset, barX, width);
            double barWidth = barRight - barX;
            double ratio = Math.Clamp(bar.Value / Maximum, 0, 1);
            double barHeight = plotHeight * ratio;
            double barY = Math.Clamp(baseline - barHeight, plotTop, baseline);
            barHeight = baseline - barY;
            if (barWidth > 0 && barHeight > 0)
                context.FillRectangle(new LogicalBounds(barX, barY, barWidth, barHeight), SeriesColour);

            if (valueBand > 0)
                context.DrawText(bar.Value.ToString("G", CultureInfo.InvariantCulture), FontFamily, FontSize,
                    Foreground, new LogicalBounds(x, 0, itemWidth, valueBand), alignment: TextAlignment.Center, fontWeight: Weight);
            double labelY = Math.Min(height, baseline + axisHeight + gap);
            double labelHeight = Math.Max(0, height - labelY);
            if (labelHeight > 0)
                context.DrawText(bar.Label, FontFamily, FontSize, Foreground,
                    new LogicalBounds(x, labelY, itemWidth, labelHeight), alignment: TextAlignment.Center, fontWeight: Weight);
        }
    }
}
