using Gubb.Styling;
using Gubb.Drawing;

namespace Gubb.Layout;

internal delegate double InlineTextMaxContentMeasurer(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize, FontWeight weight = FontWeight.Normal);
internal readonly record struct InlineTextIntrinsicWidths(double MinContentWidth, double MaxContentWidth);
internal delegate InlineTextIntrinsicWidths InlineTextIntrinsicMeasurer(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize, WhiteSpaceMode whiteSpace, FontWeight weight = FontWeight.Normal);
internal readonly record struct ContentMeasurementContext(PlainTextPreparer? PrepareText, TextContentMeasurer? MeasureText,
    InlineTextMaxContentMeasurer? MeasureInlineMaxContent = null, InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic = null,
    TextBoxGeometryPreparer? PrepareTextBox = null, InlineTextPreparer? PrepareInline = null,
    TextEditorGeometryPreparer? PrepareEditor = null, bool IsIntrinsicWidthRequest = false);
internal readonly record struct ContentMeasurement(double MinContentWidth, double MaxContentWidth, double Height, PreparedTextLayout? PreparedText = null);
