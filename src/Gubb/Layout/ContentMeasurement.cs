using Gubb.Styling;
using Gubb.Drawing;

namespace Gubb.Layout;

internal delegate double InlineTextMaxContentMeasurer(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize,
    FontWeight weight = default, TextSpacing spacing = default);
internal readonly record struct InlineTextIntrinsicWidths(double MinContentWidth, double MaxContentWidth);
internal delegate InlineTextIntrinsicWidths InlineTextIntrinsicMeasurer(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
    double fontSize, WhiteSpaceMode whiteSpace, FontWeight weight = default, TextSpacing spacing = default);
internal readonly record struct ContentMeasurementContext(PlainTextPreparer? PrepareText, TextContentMeasurer? MeasureText,
    InlineTextMaxContentMeasurer? MeasureInlineMaxContent = null, InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic = null,
    TextBoxGeometryPreparer? PrepareTextBox = null, InlineTextPreparer? PrepareInline = null,
    TextEditorGeometryPreparer? PrepareEditor = null, bool IsIntrinsicWidthRequest = false,
    bool NeedsFirstBaseline = false);

internal enum ContentBaselineAlignment { Top, Center, TextBox }

internal readonly record struct ContentBaseline(double LineBaseline, double LineHeight,
    ContentBaselineAlignment Alignment, double FrameWidth = 0)
{
    internal double Resolve(double finalContentWidth, double finalContentHeight)
    {
        if (Alignment == ContentBaselineAlignment.Top) return LineBaseline;
        if (Alignment == ContentBaselineAlignment.Center) return (finalContentHeight - LineHeight) / 2 + LineBaseline;

        double frameEdge = Math.Min(FrameWidth, Math.Min(finalContentWidth, finalContentHeight));
        var placement = TextBoxLinePlacement(finalContentHeight, frameEdge, LineHeight);
        return placement.Top + LineBaseline - placement.VerticalOffset;
    }

    internal static (double Top, double Height, double VerticalOffset) TextBoxLinePlacement(
        double contentHeight, double frameEdge, double lineHeight)
    {
        double availableHeight = Math.Max(0, contentHeight - 2 * frameEdge);
        double visibleLineHeight = Math.Min(availableHeight, lineHeight);
        double top = frameEdge + (availableHeight - visibleLineHeight) / 2;
        double verticalOffset = (lineHeight - visibleLineHeight) / 2;
        return (top, visibleLineHeight, verticalOffset);
    }
}

internal readonly record struct ContentMeasurement(double MinContentWidth, double MaxContentWidth, double Height,
    PreparedTextLayout? PreparedText = null,
    // Line metrics and internal placement only; BlockLayout adds outer border and padding once.
    ContentBaseline? FirstBaseline = null);
