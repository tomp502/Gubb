using System.Collections.ObjectModel;
using System.Globalization;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A single vertical series with a fixed value scale.</summary>
public class BarChart : Control
{
    internal override string TestingControlKind => "BarChart";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.DiscoverLayoutProperties();
        contribution.Discover(StyleProperties.BarChartAxisInk);
        contribution.Discover(StyleProperties.BarChartLabelInk);
        contribution.Discover(StyleProperties.BarChartSeriesInk);
        contribution.Discover(StyleProperties.BarChartAxisThickness);
        contribution.Discover(StyleProperties.BarChartValueBand);
        contribution.Discover(StyleProperties.BarChartLabelBand);
        contribution.Discover(StyleProperties.BarChartBandGap);
        contribution.Discover(StyleProperties.BarChartBarInset);
        contribution.Add(FrameworkStyleDefaults.BarChartAxisColor);
        contribution.Add(FrameworkStyleDefaults.BarChartAxisThickness);
        contribution.Add(FrameworkStyleDefaults.BarChartValueBand);
        contribution.Add(FrameworkStyleDefaults.BarChartLabelBand);
        contribution.Add(FrameworkStyleDefaults.BarChartBandGap);
        contribution.Add(FrameworkStyleDefaults.BarChartBarInset);
        return false;
    }

    private readonly double _maximum;
    private ReadOnlyCollection<BarChartBar> _bars = Array.AsReadOnly(Array.Empty<BarChartBar>());
    private long _revision;

    /// <summary>Creates an empty bar chart with a fixed positive maximum value.</summary>
    /// <param name="maximum">The largest value represented by a full-height bar.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximum"/> is not finite or is not positive.</exception>
    public BarChart(double maximum)
    {
        VerifyMaximum(maximum);
        _maximum = maximum;
    }

    /// <summary>Initialises a derived chart from the maximum value in a compiled control construction.</summary>
    /// <param name="construction">The construction supplied by the compiled-control factory.</param>
    protected BarChart(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<BarChartCompiledModel>().Maximum) { }

    /// <summary>Gets the fixed value represented by the top of the chart's scale.</summary>
    public double Maximum { get { VerifyOwnerThread(); return _maximum; } }

    /// <summary>Gets the current bars in display order as a read-only snapshot.</summary>
    public IReadOnlyList<BarChartBar> Bars { get { VerifyOwnerThread(); return _bars; } }

    /// <summary>Replaces the chart's bars and requests a repaint.</summary>
    /// <param name="bars">The bars in display order. Values must lie between zero and <see cref="Maximum"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="bars"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence contains a null bar or an invalid label.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A bar value is not finite or is outside the chart's scale.</exception>
    /// <exception cref="InvalidOperationException">The chart is changed while the input sequence is being enumerated.</exception>
    public void SetBars(IEnumerable<BarChartBar> bars)
    {
        VerifyOwnerThread();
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

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode == WhiteSpaceMode.Normal;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        return new ContentMeasurement(160, 480, 240);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : null;
        if (context.SeparateBlockDecoration) background = null;
        bool hasColour = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effectiveColour);
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.BarChartLabelInk, out EffectiveStyle<RgbColor?> effectiveLabelInk) &&
            effectiveLabelInk.Value is { } labelInk ? new RgbaColor(labelInk.R, labelInk.G, labelInk.B, byte.MaxValue) :
            hasColour ? effectiveColour.Value : FrameworkStyleDefaults.Foreground;
        RgbaColor seriesColour = TryGetEffectiveStyle(StyleProperties.BarChartSeriesInk, out EffectiveStyle<RgbColor?> effectiveSeriesInk) &&
            effectiveSeriesInk.Value is { } seriesInk ? new RgbaColor(seriesInk.R, seriesInk.G, seriesInk.B, byte.MaxValue) :
            hasColour ? effectiveColour.Value : FrameworkStyleDefaults.BarChartSeriesColor.Value.Value;
        RgbColor axisColour = TryGetEffectiveStyle(StyleProperties.BarChartAxisInk, out EffectiveStyle<RgbColor> effectiveAxisInk)
            ? effectiveAxisInk.Value : FrameworkStyleDefaults.BarChartAxisColorValue;
        double axisThickness = TryGetEffectiveStyle(StyleProperties.BarChartAxisThickness, out EffectiveStyle<double> effectiveAxisThickness)
            ? effectiveAxisThickness.Value : FrameworkStyleDefaults.BarChartAxisThicknessValue;
        double valueBand = TryGetEffectiveStyle(StyleProperties.BarChartValueBand, out EffectiveStyle<double> effectiveValueBand)
            ? effectiveValueBand.Value : FrameworkStyleDefaults.BarChartValueBandValue;
        double labelBand = TryGetEffectiveStyle(StyleProperties.BarChartLabelBand, out EffectiveStyle<double> effectiveLabelBand)
            ? effectiveLabelBand.Value : FrameworkStyleDefaults.BarChartLabelBandValue;
        double gap = TryGetEffectiveStyle(StyleProperties.BarChartBandGap, out EffectiveStyle<double> effectiveGap)
            ? effectiveGap.Value : FrameworkStyleDefaults.BarChartBandGapValue;
        double barInset = TryGetEffectiveStyle(StyleProperties.BarChartBarInset, out EffectiveStyle<double> effectiveBarInset)
            ? effectiveBarInset.Value : FrameworkStyleDefaults.BarChartBarInsetValue;
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> effectiveFontSize)
            ? effectiveFontSize.Value : FrameworkFontSizeDeclaration.Value.Value;
        string? fontFamily = TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> effectiveFontFamily)
            ? effectiveFontFamily.Value : null;
        FontWeight weight = TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> effectiveWeight) ? effectiveWeight.Value : FontWeight.Normal;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        return new BarChartDrawing(_bars, _maximum, background, foreground, seriesColour, axisColour,
            axisThickness, valueBand, labelBand, gap, barInset, fontFamily, fontSize, weight, spacing);
    }

    private void VerifyEnumerationAuthority(long revision, long attachmentVersion)
    {
        VerifyOwnerThread();
        if (_revision != revision || AttachmentVersion != attachmentVersion)
            throw new InvalidOperationException("The BarChart changed while bars were being enumerated.");
    }

    private static void VerifyMaximum(double maximum)
    {
        if (!double.IsFinite(maximum) || maximum <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximum), "Maximum must be finite and positive.");
    }

    internal static void ValidateLabel(string? label, string parameterName)
    {
        if (label is null) throw new ArgumentException("A bar label cannot be null.", parameterName);
        Gubb.Utf16Text.Validate(label, parameterName);
        if (label.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new ArgumentException("A bar label must be single-line and contain no control characters.", parameterName);
    }
}

/// <summary>Label and value data for one bar in a <see cref="BarChart"/>.</summary>
/// <param name="Label">The single-line text drawn below the bar.</param>
/// <param name="Value">The value whose height is scaled against the containing chart's <see cref="BarChart.Maximum"/>.</param>
/// <remarks>The record stores its inputs as supplied. <see cref="BarChart.SetBars"/> validates the label and requires the value to be finite and within the chart's scale.</remarks>
public sealed record BarChartBar(string Label, double Value);

internal sealed record BarChartDrawing(ReadOnlyCollection<BarChartBar> Bars, double Maximum,
    RgbaColor? Background, RgbaColor Foreground, RgbaColor SeriesColour, RgbColor AxisColour,
    double AxisThickness, double ValueBandMaximum, double LabelBandMaximum, double BandGapMaximum, double BarInsetMaximum,
    string? FontFamily, double FontSize, FontWeight Weight, TextSpacing Spacing) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        if (Background is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        if (Bars.Count == 0) return;

        double valueBand = Math.Min(ValueBandMaximum, height * 0.2);
        double labelBand = Math.Min(LabelBandMaximum, height * 0.2);
        double gap = Math.Min(BandGapMaximum, height * 0.05);
        double plotTop = valueBand + gap;
        double baseline = Math.Max(plotTop, height - labelBand - gap);
        double plotHeight = Math.Max(0, baseline - plotTop);
        double axisHeight = Math.Min(AxisThickness, height - baseline);
        if (axisHeight > 0) context.FillRectangle(new LogicalBounds(0, baseline, width, axisHeight), AxisColour);

        for (int index = 0; index < Bars.Count; index++)
        {
            double x = ((double)index / Bars.Count) * width;
            double slotEnd = ((double)(index + 1) / Bars.Count) * width;
            double itemWidth = Math.Clamp(slotEnd - x, 0, width - x);
            if (itemWidth <= 0) continue;

            BarChartBar bar = Bars[index];
            double inset = Math.Min(BarInsetMaximum, itemWidth * 0.1);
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
                    Foreground, new LogicalBounds(x, 0, itemWidth, valueBand), alignment: TextAlignment.Center, fontWeight: Weight,
                    spacing: Spacing);
            double labelY = Math.Min(height, baseline + axisHeight + gap);
            double labelHeight = Math.Max(0, height - labelY);
            if (labelHeight > 0)
                context.DrawText(bar.Label, FontFamily, FontSize, Foreground,
                    new LogicalBounds(x, labelY, itemWidth, labelHeight), alignment: TextAlignment.Center, fontWeight: Weight,
                    spacing: Spacing);
        }
    }
}
