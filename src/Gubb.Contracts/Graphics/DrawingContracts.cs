using Gubb.Assets;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal interface IRasterPath
{
    void Rasterize(double originX, double originY, double scale, LogicalBounds pixelClip,
        Action<DecodedRasterImage, int, int> draw, DrawingTransform? transform = null);
}

internal interface IControlDrawingContext
{
    bool SupportsRasterImages => false;
    bool SupportsAntialiasedRoundedBoxes => false;
    double? PixelScale => null;
    double GetPreparedTextMaskRasterScale(double requestedScale) => requestedScale;
    LogicalBounds AlignToPixels(LogicalBounds bounds) => bounds;
    LogicalBounds GetVisiblePixelBounds(LogicalBounds bounds) => AlignToPixels(bounds);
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
    void DrawClippedGroup(LogicalBounds bounds, ShapeContour contour, Action replay) =>
        throw new NotSupportedException("This drawing context does not support CSS shape clipping.");
    void DrawOpacityGroup(LogicalBounds bounds, double opacity, Action replay) =>
        throw new NotSupportedException("This drawing context does not support opacity groups.");
    void DrawBlurGroup(BlurGroup group, Action<IControlDrawingContext> replay) =>
        throw new NotSupportedException("This drawing context does not support blur groups.");
    void DrawTransformed(LogicalBounds sourceInk, DisplayTransform transform, LogicalBounds hostClip,
        Action<IControlDrawingContext> replay) =>
        throw new NotSupportedException("This drawing context does not support transformed drawing.");
    void FillRectangle(LogicalBounds bounds, RgbColor colour);
    bool TryDrawGradient(LogicalBounds visibleBounds, CssGradient gradient, in GradientGeometry geometry,
        RoundedBoxContour? roundedContour = null) => false;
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
    void DrawPath(IRasterPath path, double offsetX, double offsetY, DrawingTransform? transform = null);
    void DrawText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
        bool verticalCenter = false, TextSpacing spacing = default);
    void DrawItalicText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
        bool verticalCenter = false, TextSpacing spacing = default) =>
        DrawText(text, fontFamily, fontSize, foreground, bounds, fontFamilyRequestIdentity, alignment, fontWeight, verticalCenter, spacing);
    void DrawPreparedText(PreparedTextLayout layout, RgbaColor foreground, LogicalBounds bounds,
        TextAlignment alignment = TextAlignment.Left);
    DecodedRasterImage RenderPreparedTextMask(PreparedTextLayout layout, LogicalBounds bounds,
        LogicalBounds visibleBounds, TextAlignment alignment, double rasterScale) =>
        throw new NotSupportedException("This drawing context does not support transformed prepared text.");
    void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbaColor> palette,
        IReadOnlyList<bool> visibleOwners, LogicalBounds bounds) =>
        throw new NotSupportedException("This drawing context does not support inline prepared text.");
    void DrawEditableTextLine(string text, double fontSize, RgbaColor foreground, LogicalBounds bounds, bool showCaret,
        string? fontFamily, FontWeight fontWeight, RgbaColor caretColour, double caretWidth, TextSpacing spacing = default);
    void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
        RgbaColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbaColor caretColour, double caretWidth);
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
