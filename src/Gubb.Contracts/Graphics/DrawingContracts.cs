using Gubb.Assets;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal readonly record struct PreviewInsertionMarker(LogicalBounds Bounds, LogicalBounds Clip);
internal enum PreviewInsertionAxis { Horizontal, Vertical }
internal enum PreviewInsertionPosition { Before, After, Append }
internal readonly record struct PreviewDesignerInsertionMarker(LogicalBounds ParentBounds,
    LogicalBounds InsertionLine, LogicalBounds Clip, PreviewInsertionAxis Axis, PreviewInsertionPosition Position);
internal readonly record struct PreviewSelectionOutline(LogicalBounds Bounds, LogicalBounds Clip);

internal interface IControlDrawingContext
{
    bool SupportsRasterImages => false;
    IDisposable BeginControl(LogicalBounds bounds);
    IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) =>
        throw new NotSupportedException("This drawing context does not implement clipped control scopes.");
    void FillRectangle(LogicalBounds bounds, RgbColor colour);
    void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        if (colour.A == 0) return;
        if (colour.A != byte.MaxValue) throw new NotSupportedException("This drawing context does not support alpha-filled rectangles.");
        FillRectangle(bounds, new RgbColor(colour.R, colour.G, colour.B));
    }
    void DrawImage(DecodedRasterImage source, LogicalBounds bounds) =>
        throw new NotSupportedException("This drawing context does not support raster images.");
    void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour) =>
        throw new NotSupportedException("This drawing context does not support rounded box decorations.");
    void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
        bool verticalCenter = false);
    void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds,
        TextAlignment alignment = TextAlignment.Left);
    void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbColor> palette,
        IReadOnlyList<bool> visibleOwners, LogicalBounds bounds) =>
        throw new NotSupportedException("This drawing context does not support inline prepared text.");
    void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds, bool showCaret,
        string? fontFamily = null, FontWeight fontWeight = FontWeight.Normal);
    void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
        RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot = null, int caretVisualLine = -1) =>
        throw new NotSupportedException("This drawing context does not support the TextEditor control.");
    void DrawPreviewFrame(ICapturedDrawingFrame frame, double width, double height, PreviewSelectionOutline? selected,
        PreviewInsertionMarker? insertion, PreviewDesignerInsertionMarker? designerInsertion = null) =>
        throw new NotSupportedException("This drawing context does not support hosted UI previews.");
}

internal interface IRoundedOutlineDrawingContext
{
    void DrawRoundedOutline(LogicalBounds bounds, double centreX, double centreY,
        double outerHalfWidth, double outerHalfHeight, double outerRadius,
        double innerHalfWidth, double innerHalfHeight, double innerRadius, bool outerContainsBounds, RgbColor colour);
}

internal interface ICapturedDrawingFrame : IDisposable
{
    // Replay is synchronous on the owning thread. The caller keeps disposal ownership;
    // disposing the CPU capture does not establish GPU completion.
    void Draw(IControlDrawingContext context, LogicalBounds viewport);
}
