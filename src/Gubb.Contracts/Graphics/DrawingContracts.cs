using Gubb.Assets;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal interface IControlDrawingContext
{
    bool SupportsRasterImages => false;
    double? PixelScale => null;
    LogicalBounds AlignToPixels(LogicalBounds bounds) => bounds;
    IDisposable BeginControl(LogicalBounds bounds);
    IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) =>
        throw new NotSupportedException("This drawing context does not implement clipped control scopes.");
    IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip, RoundedBoxContour? roundedClip)
    {
        if (roundedClip is null)
            return bounds == clip ? BeginControl(bounds) : BeginControl(bounds, clip);
        throw new NotSupportedException("This drawing context does not implement rounded control clipping.");
    }
    IDisposable BeginRoundedClip(RoundedBoxContour roundedClip) =>
        throw new NotSupportedException("This drawing context does not implement nested rounded clipping.");
    void FillRectangle(LogicalBounds bounds, RgbColor colour);
    void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        if (colour.A == 0) return;
        if (colour.A != byte.MaxValue) throw new NotSupportedException("This drawing context does not support alpha-filled rectangles.");
        FillRectangle(bounds, new RgbColor(colour.R, colour.G, colour.B));
    }
    void DrawImage(DecodedRasterImage source, LogicalBounds bounds) =>
        throw new NotSupportedException("This drawing context does not support raster images.");
    void DrawImage(CapturedIcon source, LogicalBounds bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width));
        int height = Math.Max(1, (int)Math.Ceiling(bounds.Height));
        DrawImage(source.Resolve(width, height), bounds);
    }
    void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour) =>
        throw new NotSupportedException("This drawing context does not support rounded box decorations.");
    void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
        bool verticalCenter = false);
    void DrawItalicText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
        bool verticalCenter = false) =>
        DrawText(text, fontFamily, fontSize, foreground, bounds, fontFamilyRequestIdentity, alignment, fontWeight, verticalCenter);
    void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds,
        TextAlignment alignment = TextAlignment.Left);
    void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbColor> palette,
        IReadOnlyList<bool> visibleOwners, LogicalBounds bounds) =>
        throw new NotSupportedException("This drawing context does not support inline prepared text.");
    void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds, bool showCaret,
        string? fontFamily, FontWeight fontWeight, RgbColor caretColour, double caretWidth);
    void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
        RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbColor caretColour, double caretWidth);
    void DrawPreviewFrame(ICapturedDrawingFrame frame, double width, double height) =>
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
