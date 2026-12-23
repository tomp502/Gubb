using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;

namespace Gubb.Project.Tests;

internal sealed class TestDrawingRecorder : IControlDrawingContext
{
    internal List<(string Text, LogicalBounds Bounds)> Texts { get; } = [];
    internal List<(LogicalBounds Bounds, RgbColor Colour)> Fills { get; } = [];

    public IDisposable BeginControl(LogicalBounds bounds) => Scope.Empty;
    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) => Scope.Empty;
    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip, RoundedBoxContour? roundedClip) => Scope.Empty;
    public IDisposable BeginRoundedClip(RoundedBoxContour roundedClip) => Scope.Empty;
    public void FillRectangle(LogicalBounds bounds, RgbColor colour) => Fills.Add((bounds, colour));
    public void DrawImage(DecodedRasterImage source, LogicalBounds bounds) { }
    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour) { }
    public void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left,
        FontWeight fontWeight = FontWeight.Normal, bool verticalCenter = false) => Texts.Add((text, bounds));
    public void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds,
        TextAlignment alignment = TextAlignment.Left) => throw new NotSupportedException();
    public void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds,
        bool showCaret, string? fontFamily, FontWeight fontWeight, RgbColor caretColour, double caretWidth) =>
        Texts.Add((text, bounds));
    public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX,
        double scrollY, RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbColor caretColour, double caretWidth) => Texts.Add((text, bounds));

    private sealed class Scope : IDisposable
    {
        internal static Scope Empty { get; } = new();
        public void Dispose() { }
    }
}
