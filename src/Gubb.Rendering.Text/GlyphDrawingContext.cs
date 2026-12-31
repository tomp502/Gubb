using Gubb.Contracts.Hosting;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.TextLayout;

namespace Gubb.Rendering.Text;

internal static class GlyphMaskRetention
{
    internal static bool ExceedsLimit(
        Dictionary<(uint Glyph, int Size, int Face, bool Italic), GlyphBitmap> glyphMasks, int countBeforeDraw)
    {
        if (glyphMasks.Count == countBeforeDraw)
            return false;

        if (glyphMasks.Count > 1024)
            return true;

        long coverageBytes = 0;
        foreach (var pair in glyphMasks)
        {
            coverageBytes += pair.Value.Coverage.Length;
            if (coverageBytes > 256 * 1024)
                return true;
        }

        return false;
    }
}

internal abstract class GlyphDrawingContext
{
    private readonly ITextProvider _provider;
    private readonly double _scale;
    private Dictionary<(uint Glyph, int Size, int Face, bool Italic), GlyphBitmap>? _glyphMasks;

    protected GlyphDrawingContext(ITextProvider provider, double scale)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _scale = scale;
    }

    internal void ShareGlyphCacheWith(GlyphDrawingContext child)
    {
        var shared = _glyphMasks ??= [];
        child._glyphMasks = shared;
    }

    internal void UseGlyphMasks(Dictionary<(uint Glyph, int Size, int Face, bool Italic), GlyphBitmap> glyphMasks) =>
        _glyphMasks = glyphMasks;

    protected abstract LogicalBounds TextArea(LogicalBounds bounds);
    protected abstract LogicalBounds TextClip { get; }
    protected abstract void FillTextRectangle(LogicalBounds bounds, RgbaColor colour, LogicalBounds clip);
    protected abstract void DrawGlyph(GlyphBitmap bitmap, int left, int top, RgbaColor colour, LogicalBounds clip);
    protected ITextProvider TextProvider => _provider;
    protected double Scale => _scale;

    public void DrawText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left,
        FontWeight fontWeight = default, bool verticalCenter = false, TextSpacing spacing = default) =>
        DrawTextCore(text, fontFamily, fontSize, foreground, bounds, alignment, fontWeight, verticalCenter, spacing, false);

    public void DrawItalicText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left,
        FontWeight fontWeight = default, bool verticalCenter = false, TextSpacing spacing = default) =>
        DrawTextCore(text, fontFamily, fontSize, foreground, bounds, alignment, fontWeight, verticalCenter, spacing, true);

    private void DrawTextCore(string text, string? fontFamily, double fontSize, RgbaColor foreground,
        LogicalBounds bounds, TextAlignment alignment, FontWeight weight, bool verticalCenter, TextSpacing spacing,
        bool italic)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        int newline = text.IndexOfAny(['\r', '\n']);
        if (newline >= 0) text = text[..newline];

        LogicalBounds area = TextArea(bounds);
        int size = PhysicalSize(fontSize);
        ShapedText shaped = _provider.ShapeLeftToRight(text, size, fontFamily, weight);
        LogicalBounds clip = Intersect(TextClip, area);
        TextSpacing physicalSpacing = new(spacing.LineHeight is { } requestedLineHeight ? requestedLineHeight * _scale : null,
            spacing.LetterSpacing * _scale);
        PreparedTextLine? spacedLine = physicalSpacing == default
            ? null
            : TextPreparation.ApplySpacing(shaped, fontSize * _scale, physicalSpacing);
        double advance = alignment == TextAlignment.Left
            ? 0
            : spacedLine?.LogicalAdvance() ?? TotalAdvance(shaped.Glyphs);
        double x = area.X + AlignmentOffset(alignment, area.Width, advance);
        double baseline;
        if (spacedLine is null)
        {
            double lineHeight = shaped.Ascender - shaped.Descender + shaped.LineGap;
            baseline = verticalCenter
                ? area.Y + (area.Height - lineHeight) / 2 + shaped.Ascender + shaped.LineGap / 2
                : area.Y + shaped.Ascender;
            if (foreground.A != 0)
                foreach (ShapedGlyph glyph in shaped.Glyphs)
                {
                    RasterGlyph(glyph.Index, size, glyph.FaceId, glyph.XOffset, glyph.YOffset,
                        x, baseline, foreground, italic, clip);
                    x += glyph.XAdvance;
                    baseline -= glyph.YAdvance;
                }
            return;
        }

        baseline = area.Y + spacedLine.Baseline;
        if (verticalCenter)
            baseline += (area.Height - spacedLine.LineHeight) / 2;
        if (foreground.A == 0) return;
        foreach (PreparedGlyph glyph in spacedLine.GlyphSpan)
        {
            if (glyph.HasGlyph)
                RasterGlyph(glyph.Index, size, glyph.FaceId, glyph.XOffset, glyph.YOffset,
                    x, baseline, foreground, italic, clip);
            x += glyph.XAdvance;
            baseline -= glyph.YAdvance;
        }
    }

    public void DrawPreparedText(PreparedTextLayout layout, RgbaColor foreground, LogicalBounds bounds,
        TextAlignment alignment = TextAlignment.Left)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (foreground.A == 0) return;
        LogicalBounds area = TextArea(bounds);
        LogicalBounds clip = Intersect(TextClip, area);
        for (int lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
        {
            PreparedTextLine line = layout.Lines[lineIndex];
            ReadOnlySpan<PreparedGlyph> glyphs = line.GlyphSpan;
            double advance = alignment == TextAlignment.Left ? 0 : line.LogicalAdvance() * _scale;
            double x = area.X + AlignmentOffset(alignment, area.Width, advance);
            double baseline = area.Y + line.Baseline * _scale;
            foreach (PreparedGlyph glyph in glyphs)
            {
                if (glyph.HasGlyph)
                    RasterGlyph(glyph.Index, PhysicalSize(glyph.LogicalFontSize > 0 ? glyph.LogicalFontSize : layout.FontSize),
                        glyph.FaceId, glyph.XOffset * _scale, glyph.YOffset * _scale,
                        x, baseline, foreground, false, clip);
                x += glyph.XAdvance * _scale;
                baseline -= glyph.YAdvance * _scale;
            }
        }
    }

    public DecodedRasterImage RenderPreparedTextMask(PreparedTextLayout layout, LogicalBounds bounds,
        LogicalBounds visibleBounds, TextAlignment alignment, double rasterScale)
    {
        ArgumentNullException.ThrowIfNull(layout);
        PreparedTextMaskContext target = CreateMaskTarget(TextProvider, visibleBounds, rasterScale);
        ShareGlyphCacheWith(target);
        target.DrawPreparedText(layout,
            new RgbaColor(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue), bounds, alignment);
        return target.ToImage();
    }

    internal static DecodedRasterImage CreatePreparedTextMask(ITextProvider provider, PreparedTextLayout layout,
        LogicalBounds bounds, LogicalBounds visibleBounds, TextAlignment alignment, double rasterScale)
    {
        ArgumentNullException.ThrowIfNull(provider);
        PreparedTextMaskContext target = CreateMaskTarget(provider, visibleBounds, rasterScale);
        target.DrawPreparedText(layout,
            new RgbaColor(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue), bounds, alignment);
        return target.ToImage();
    }

    private static PreparedTextMaskContext CreateMaskTarget(ITextProvider provider,
        LogicalBounds visibleBounds, double rasterScale)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!double.IsFinite(rasterScale) || rasterScale <= 0)
            throw new ArgumentOutOfRangeException(nameof(rasterScale));
        if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0)
            return new PreparedTextMaskContext(provider, 1, default, 1, 1);
        double maximumScale = Math.Min(4096 / visibleBounds.Width,
            Math.Min(4096 / visibleBounds.Height,
                Math.Sqrt(16_777_216d / (visibleBounds.Width * visibleBounds.Height))));
        rasterScale = Math.Min(rasterScale, maximumScale);
        int width = Math.Max(1, checked((int)Math.Ceiling(visibleBounds.Width * rasterScale)));
        int height = Math.Max(1, checked((int)Math.Ceiling(visibleBounds.Height * rasterScale)));
        return new PreparedTextMaskContext(provider, rasterScale, visibleBounds, width, height);
    }

    private sealed class PreparedTextMaskContext : GlyphDrawingContext
    {
        private readonly LogicalBounds _sourceBounds;
        private readonly int _width, _height;
        private readonly byte[] _pixels;

        internal PreparedTextMaskContext(ITextProvider provider, double scale, LogicalBounds sourceBounds,
            int width, int height) : base(provider, scale)
        {
            _sourceBounds = sourceBounds;
            _width = width;
            _height = height;
            _pixels = new byte[checked(width * height * 4)];
        }

        protected override LogicalBounds TextArea(LogicalBounds bounds) => new(
            (bounds.X - _sourceBounds.X) * Scale,
            (bounds.Y - _sourceBounds.Y) * Scale,
            bounds.Width * Scale,
            bounds.Height * Scale);

        protected override LogicalBounds TextClip => new(0, 0, _width, _height);

        protected override void FillTextRectangle(LogicalBounds bounds, RgbaColor colour, LogicalBounds clip)
        {
            int left = Math.Max(0, (int)Math.Floor(bounds.X));
            int top = Math.Max(0, (int)Math.Floor(bounds.Y));
            int right = Math.Min(_width, (int)Math.Ceiling(bounds.Right));
            int bottom = Math.Min(_height, (int)Math.Ceiling(bounds.Bottom));
            for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++) Blend(x, y, colour.A);
        }

        protected override void DrawGlyph(GlyphBitmap bitmap, int left, int top, RgbaColor colour,
            LogicalBounds clip)
        {
            int firstX = Math.Max(0, left);
            int firstY = Math.Max(0, top);
            int lastX = Math.Min(_width, left + bitmap.Width);
            int lastY = Math.Min(_height, top + bitmap.Height);
            for (int y = firstY; y < lastY; y++)
            for (int x = firstX; x < lastX; x++)
                Blend(x, y, bitmap.Coverage[(y - top) * bitmap.Width + x - left]);
        }

        private void Blend(int x, int y, byte coverage)
        {
            int pixel = (y * _width + x) * 4;
            _pixels[pixel] = _pixels[pixel + 1] = _pixels[pixel + 2] = byte.MaxValue;
            _pixels[pixel + 3] = (byte)(coverage + (_pixels[pixel + 3] * (255 - coverage) + 127) / 255);
        }

        internal DecodedRasterImage ToImage() => new(_width, _height, _pixels);
    }

    public void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbaColor> palette,
        IReadOnlyList<bool> visibleOwners, LogicalBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(visibleOwners);
        LogicalBounds area = TextArea(bounds);
        LogicalBounds clip = Intersect(TextClip, area);
        for (int lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
        {
            PreparedTextLine line = layout.Lines[lineIndex];
            ReadOnlySpan<PreparedGlyph> glyphs = line.GlyphSpan;
            double x = area.X;
            double baseline = area.Y + line.Baseline * _scale;
            foreach (PreparedGlyph glyph in glyphs)
            {
                if ((uint)glyph.OwnerSlot >= (uint)palette.Count || (uint)glyph.OwnerSlot >= (uint)visibleOwners.Count)
                    throw new InvalidOperationException("Prepared text refers to an invalid owner slot.");
                if (glyph.HasGlyph && visibleOwners[glyph.OwnerSlot] && palette[glyph.OwnerSlot].A != 0)
                    RasterGlyph(glyph.Index, PhysicalSize(glyph.LogicalFontSize > 0 ? glyph.LogicalFontSize : layout.FontSize),
                        glyph.FaceId, glyph.XOffset * _scale, glyph.YOffset * _scale,
                        x, baseline, palette[glyph.OwnerSlot], false, clip);
                x += glyph.XAdvance * _scale;
                baseline -= glyph.YAdvance * _scale;
            }
        }
    }

    public void DrawEditableTextLine(string text, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        bool showCaret, string? fontFamily, FontWeight fontWeight, RgbaColor caretColour, double caretWidth,
        TextSpacing spacing = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        int newline = text.IndexOfAny(['\r', '\n']);
        if (newline >= 0) text = text[..newline];

        LogicalBounds area = TextArea(bounds);
        int size = PhysicalSize(fontSize);
        ShapedText shaped = _provider.ShapeLeftToRight(text, size, fontFamily, fontWeight);
        LogicalBounds clip = Intersect(TextClip, area);
        TextSpacing physicalSpacing = new(spacing.LineHeight is { } requestedLineHeight ? requestedLineHeight * _scale : null,
            spacing.LetterSpacing * _scale);
        PreparedTextLine? spacedLine = physicalSpacing == default
            ? null
            : TextPreparation.ApplySpacing(shaped, fontSize * _scale, physicalSpacing);
        double totalAdvance = showCaret
            ? spacedLine?.LogicalAdvance() ?? TotalAdvance(shaped.Glyphs)
            : 0;
        double visibleWidth = Math.Max(0, Math.Min(area.Right, clip.Right) - Math.Max(area.X, clip.X));
        double caretPixels = Math.Min(DrawingPixelEdge.PositiveWidth(caretWidth, _scale), visibleWidth);
        double offset = showCaret ? Math.Max(0, totalAdvance - Math.Max(0, visibleWidth - caretPixels)) : 0;
        double originX = Math.Max(area.X, clip.X);
        double x = originX - offset;
        double baseline = area.Y + (spacedLine?.Baseline ?? shaped.Ascender);
        if (foreground.A != 0)
        {
            if (spacedLine is null)
            {
                foreach (ShapedGlyph glyph in shaped.Glyphs)
                {
                    RasterGlyph(glyph.Index, size, glyph.FaceId, glyph.XOffset, glyph.YOffset,
                        x, baseline, foreground, false, clip);
                    x += glyph.XAdvance;
                    baseline -= glyph.YAdvance;
                }
            }
            else
            {
                foreach (PreparedGlyph glyph in spacedLine.GlyphSpan)
                {
                    if (glyph.HasGlyph)
                        RasterGlyph(glyph.Index, size, glyph.FaceId, glyph.XOffset, glyph.YOffset,
                            x, baseline, foreground, false, clip);
                    x += glyph.XAdvance;
                    baseline -= glyph.YAdvance;
                }
            }
        }

        if (showCaret && caretPixels > 0)
            FillTextRectangle(new(Math.Clamp(originX + totalAdvance - offset, originX,
                    Math.Max(originX, originX + visibleWidth - caretPixels)), area.Y,
                    Math.Min(caretPixels, area.Width), area.Height),
                caretColour, clip);
    }

    public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
        RgbaColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbaColor caretColour, double caretWidth)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(text);
        LogicalBounds area = TextArea(bounds);
        LogicalBounds clip = Intersect(TextClip, area);
        double originX = area.X - scrollX * _scale;
        double originY = area.Y - scrollY * _scale;
        double rowStep = geometry.LineHeight * _scale;
        double rowOverhang = double.IsFinite(geometry.LineHeight) ? Math.Max(0, geometry.LineHeight) : 0;
        double top = (clip.Y - originY) / _scale;
        double bottom = (clip.Bottom - originY) / _scale;
        (int firstVisible, int endVisible) = geometry.GetVisibleRows(top - rowOverhang, bottom + rowOverhang);
        int selectionStart = Math.Min(anchor, caret);
        int selectionEnd = Math.Max(anchor, caret);

        PaintSelection(geometry, selectionStart, selectionEnd, originX, originY, firstVisible, endVisible, clip, selectionBackground);
        PaintEditorGlyphs(geometry, selectionStart, selectionEnd, foreground, selectedForeground,
            highlightingSnapshot, originX, originY, firstVisible, endVisible, clip);

        if (hasFocus && caretWidth > 0 && geometry.TryLocate(caret, out int caretLine, out double caretX, out _, out _, caretVisualLine))
        {
            double width = DrawingPixelEdge.PositiveWidth(caretWidth, _scale);
            double x = Math.Clamp(originX + caretX * _scale, area.X, Math.Max(area.X, area.Right - width));
            FillTextRectangle(new(x, originY + caretLine * rowStep, width, geometry.VisualLineHeight * _scale),
                caretColour, clip);
        }
    }

    private void PaintSelection(TextEditorGeometry geometry, int start, int end, double originX, double originY,
        int firstVisible, int endVisible, LogicalBounds clip, RgbColor colour)
    {
        if (start == end) return;
        var selection = new RgbaColor(colour.R, colour.G, colour.B, 255);
        (int first, int last) = geometry.GetLineRange(start, end);
        for (int lineIndex = Math.Max(first, firstVisible); lineIndex < Math.Min(last, endVisible); lineIndex++)
        {
            TextEditorLineGeometry line = geometry.Lines[lineIndex];
            if (!line.TryGetSelectionBoundaryRange(start, end, out int firstBoundary, out int endBoundary,
                    out bool includesLineBreak)) continue;

            for (int boundary = firstBoundary; boundary < endBoundary;)
            {
                (double runLeft, double runRight) = line.GetSelectionRun(ref boundary, endBoundary, _scale);
                double left = originX + runLeft * _scale;
                double right = originX + runRight * _scale;
                FillTextRectangle(new(left, originY + lineIndex * geometry.LineHeight * _scale,
                    Math.Max(1, right - left), geometry.VisualLineHeight * _scale), selection, clip);
            }

            if (includesLineBreak)
                FillTextRectangle(new(originX + line.Width * _scale, originY + lineIndex * geometry.LineHeight * _scale,
                    geometry.CellWidth * _scale, geometry.VisualLineHeight * _scale), selection, clip);
        }
    }

    private void PaintEditorGlyphs(TextEditorGeometry geometry, int selectionStart, int selectionEnd,
        RgbaColor foreground, RgbColor? selectedForeground, TextEditorHighlightingSnapshot? highlighting,
        double originX, double originY, int firstVisible, int endVisible, LogicalBounds clip)
    {
        int size = PhysicalSize(geometry.FontSize);
        for (int lineIndex = firstVisible; lineIndex < endVisible; lineIndex++)
        {
            TextEditorLineGeometry line = geometry.Lines[lineIndex];
            (int firstGlyph, int endGlyph, double startingPenX) = line.GetVisibleGlyphRange(
                (clip.X - originX) / _scale, (clip.Right - originX) / _scale, geometry.FontSize);
            double x = originX + startingPenX * _scale;
            double baseline = originY + lineIndex * geometry.LineHeight * _scale + line.Baseline * _scale;
            int nextGlyphGroup = 0;
            double? leftCut = null, rightCut = null;
            for (int glyphIndex = firstGlyph; glyphIndex < endGlyph; glyphIndex++)
            {
                PreparedGlyph glyph = line.Glyphs[glyphIndex];
                if (selectionStart != selectionEnd && glyphIndex >= nextGlyphGroup)
                    line.GetSelectionInkCuts(glyphIndex, selectionStart, selectionEnd, out nextGlyphGroup, out leftCut, out rightCut);
                int glyphSize = glyph.LogicalFontSize > 0 ? PhysicalSize(glyph.LogicalFontSize) : size;
                GlyphBitmap bitmap = GetGlyph(glyph.Index, glyphSize, glyph.FaceId, false);
                if (bitmap.Width > 0 && bitmap.Height > 0)
                {
                    int left = (int)Math.Round(x + glyph.XOffset * _scale + bitmap.Left);
                    int top = (int)Math.Round(baseline - glyph.YOffset * _scale - bitmap.Top);
                    line.GetEditorGlyphInk(glyph.SourceCluster, selectionStart, selectionEnd, foreground, selectedForeground,
                        highlighting, out bool selected, out RgbaColor ordinaryInk, out RgbaColor selectedInk);
                    if ((leftCut is not null || rightCut is not null) && ordinaryInk != selectedInk)
                    {
                        int selectedLeft = leftCut is { } leftValue
                            ? DrawingPixelEdge.Round(originX + leftValue * _scale, 1) : left;
                        int selectedRight = rightCut is { } rightValue
                            ? DrawingPixelEdge.Round(originX + rightValue * _scale, 1) : left + bitmap.Width;
                        if (ordinaryInk.A != 0)
                            DrawGlyph(bitmap, left, top, ordinaryInk, Intersect(clip, new(left, top, Math.Max(0, selectedLeft - left), bitmap.Height)));
                        if (selectedInk.A != 0)
                            DrawGlyph(bitmap, left, top, selectedInk, Intersect(clip, new(selectedLeft, top, Math.Max(0, selectedRight - selectedLeft), bitmap.Height)));
                        if (ordinaryInk.A != 0)
                            DrawGlyph(bitmap, left, top, ordinaryInk, Intersect(clip, new(selectedRight, top, Math.Max(0, left + bitmap.Width - selectedRight), bitmap.Height)));
                    }
                    else if ((selected ? selectedInk : ordinaryInk).A != 0)
                    {
                        DrawGlyph(bitmap, left, top, selected ? selectedInk : ordinaryInk, clip);
                    }
                }
                x += glyph.XAdvance * _scale;
                baseline -= glyph.YAdvance * _scale;
            }
        }
    }

    private void RasterGlyph(uint glyph, int size, int face, double xOffset, double yOffset,
        double x, double baseline, RgbaColor colour, bool italic, LogicalBounds clip)
    {
        GlyphBitmap bitmap = GetGlyph(glyph, size, face, italic);
        if (bitmap.Width == 0 || bitmap.Height == 0) return;
        int left = (int)Math.Round(x + xOffset + bitmap.Left);
        int top = (int)Math.Round(baseline - yOffset - bitmap.Top);
        DrawGlyph(bitmap, left, top, colour, clip);
    }

    private static double TotalAdvance(ReadOnlySpan<ShapedGlyph> glyphs)
    {
        double advance = 0;
        foreach (ShapedGlyph glyph in glyphs)
            advance += glyph.XAdvance;
        return advance;
    }

    private GlyphBitmap GetGlyph(uint glyph, int size, int face, bool italic)
    {
        var key = (glyph, size, face, italic);
        var glyphMasks = _glyphMasks ??= [];
        if (!glyphMasks.TryGetValue(key, out GlyphBitmap? bitmap))
            glyphMasks.Add(key, bitmap = _provider.Rasterize(glyph, size, face, italic));
        return bitmap;
    }

    private int PhysicalSize(double fontSize) => PhysicalSize(fontSize, _scale);

    private static int PhysicalSize(double fontSize, double scale) =>
        checked((int)Math.Round(fontSize * scale * 64d, MidpointRounding.AwayFromZero));

    private static double AlignmentOffset(TextAlignment alignment, double availableWidth, double textWidth) => alignment switch
    {
        TextAlignment.Center => (availableWidth - textWidth) / 2,
        TextAlignment.Right => availableWidth - textWidth,
        _ => 0
    };

    private static LogicalBounds Intersect(LogicalBounds first, LogicalBounds second)
    {
        double x = Math.Max(first.X, second.X), y = Math.Max(first.Y, second.Y);
        return new(x, y, Math.Max(0, Math.Min(first.Right, second.Right) - x), Math.Max(0, Math.Min(first.Bottom, second.Bottom) - y));
    }
}
