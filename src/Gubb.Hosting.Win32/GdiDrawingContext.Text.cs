using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Platform.Win32;
using System.Runtime.InteropServices;

namespace Gubb.Hosting.Win32;

internal sealed partial class GdiDrawingContext
{
    private LogicalBounds _textClipBounds;
    private bool _hasTextClip;

    public void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds,
        TextAlignment alignment = TextAlignment.Left)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        if (_emptyClip || layout.Lines.Count == 0) return;
        using TextClipScope clip = BeginTextClip(bounds);
        if (clip.IsEmpty) return;

        for (int lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
        {
            PreparedTextLine line = layout.Lines[lineIndex];
            double alignmentOffset = 0;
            if (alignment != TextAlignment.Left)
            {
                double lineWidth = 0;
                ReadOnlySpan<PreparedGlyph> glyphs = line.GlyphSpan;
                for (int glyphIndex = 0; glyphIndex < glyphs.Length; glyphIndex++)
                    lineWidth += glyphs[glyphIndex].XAdvance;
                alignmentOffset = AlignmentOffset(alignment, bounds.Width, lineWidth);
            }
            double x = _origin.X + bounds.X + alignmentOffset;
            double baseline = _origin.Y + bounds.Y + line.Baseline;
            DrawGlyphSequence(line.GlyphSpan, x, baseline, layout.FontSize,
                foreground: foreground, palette: null, visibleOwners: null);
        }
    }

    public void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbColor> palette,
        IReadOnlyList<bool> visibleOwners, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(visibleOwners);
        if (_emptyClip || layout.Lines.Count == 0) return;
        using TextClipScope clip = BeginTextClip(bounds);
        if (clip.IsEmpty) return;

        for (int lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
        {
            PreparedTextLine line = layout.Lines[lineIndex];
            double x = _origin.X + bounds.X;
            double baseline = _origin.Y + bounds.Y + line.Baseline;
            DrawGlyphSequence(line.GlyphSpan, x, baseline, layout.FontSize,
                foreground: default, palette: palette, visibleOwners: visibleOwners);
        }
    }

    public void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds,
        bool showCaret, string? fontFamily, FontWeight fontWeight, RgbColor caretColour, double caretWidth)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(fontSize) || fontSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (_emptyClip) return;
        using TextClipScope clip = BeginTextClip(bounds);
        if (clip.IsEmpty) return;

        NativeMethods.Rect pixels = ToLocalPixels(bounds);
        GdiTextPainter.Draw(deviceContext, in pixels, _dpi,
            new GdiTextOptions(text, fontFamily, fontSize, foreground.R, foreground.G, foreground.B,
                TextAlignment.Left, fontWeight), familyResolver, null);
        if (!showCaret || pixels.Right <= pixels.Left || pixels.Bottom <= pixels.Top) return;

        TextContentMetrics metrics = GdiTextPainter.MeasureOnDeviceContext(deviceContext, text, fontFamily, fontSize,
            fontWeight, _dpi, familyResolver, null, includeBaseline: false);
        int caretPixels = Math.Min(AlignedCaretPixels(caretWidth, _dpi), pixels.Right - pixels.Left);
        if (caretPixels <= 0) return;
        double caretLogicalWidth = caretPixels * 96d / _dpi;
        double caretLogicalX = Math.Clamp(metrics.MaxContentWidth, 0, Math.Max(0, bounds.Width - caretLogicalWidth));
        int caretX = Math.Clamp(Edge(_origin.X + bounds.X + caretLogicalX), pixels.Left, pixels.Right - caretPixels);
        var caret = new NativeMethods.Rect
        {
            Left = caretX,
            Top = pixels.Top,
            Right = caretX + caretPixels,
            Bottom = pixels.Bottom
        };
        FillPixels(caret, caretColour);
    }

    public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX,
        double scrollY, RgbColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbColor caretColour, double caretWidth)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(text);
        if (_emptyClip || geometry.Lines.Count == 0) return;
        using TextClipScope clip = BeginTextClip(bounds);
        if (clip.IsEmpty) return;
        double logicalPerPixel = 96d / _dpi;
        var activeClip = new LogicalBounds(_activeClip.Left * logicalPerPixel, _activeClip.Top * logicalPerPixel,
            (_activeClip.Right - _activeClip.Left) * logicalPerPixel,
            (_activeClip.Bottom - _activeClip.Top) * logicalPerPixel);
        _textClipBounds = _textClipBounds.Intersect(activeClip);
        if (_textClipBounds.Width <= 0 || _textClipBounds.Height <= 0) return;

        int selectionStart = Math.Min(anchor, caret);
        int selectionEnd = Math.Max(anchor, caret);
        if (selectionStart != selectionEnd)
            DrawSelection(geometry, selectionStart, selectionEnd, scrollX, scrollY, bounds, selectionBackground);

        double originX = _origin.X + bounds.X - scrollX;
        double originY = _origin.Y + bounds.Y - scrollY;
        int firstLine = FirstVisibleLine(geometry, originY);
        for (int lineIndex = firstLine; lineIndex < geometry.Lines.Count; lineIndex++)
        {
            TextEditorLineGeometry line = geometry.Lines[lineIndex];
            double lineY = originY + lineIndex * geometry.LineHeight;
            if (lineY >= _textClipBounds.Bottom) break;
            if (lineY + geometry.LineHeight <= _textClipBounds.Y) continue;

            var glyphRange = line.GetVisibleGlyphRange(_textClipBounds.X - originX,
                _textClipBounds.Right - originX, geometry.FontSize);
            int firstGlyph = glyphRange.FirstGlyph;
            double x = originX + glyphRange.StartingPenX;
            double baseline = originY + lineIndex * geometry.LineHeight + line.Baseline;
            var visibleGlyphs = new List<PreparedGlyph>();
            RgbColor? runColour = null;
            double runX = x, runBaseline = baseline, penX = x, penBaseline = baseline;
            int nextGlyphGroup = firstGlyph;
            double? leftCut = null, rightCut = null;
            Flush();

            for (int glyphIndex = firstGlyph; glyphIndex < glyphRange.EndGlyph; glyphIndex++)
            {
                PreparedGlyph glyph = line.Glyphs[glyphIndex];
                if (selectionStart != selectionEnd && glyphIndex >= nextGlyphGroup)
                    line.GetSelectionInkCuts(glyphIndex, selectionStart, selectionEnd,
                        out nextGlyphGroup, out leftCut, out rightCut);

                line.GetEditorGlyphInk(glyph.SourceCluster, selectionStart, selectionEnd, foreground, selectedForeground,
                    highlightingSnapshot, out bool selected, out RgbColor ordinaryColour, out RgbColor selectedInk);
                RgbColor glyphColour = selected ? selectedInk : ordinaryColour;

                bool visible = glyph.HasGlyph && IsGlyphVisible(penX, penBaseline, glyph,
                    Math.Max(geometry.FontSize, glyph.LogicalFontSize));
                if (visible && (leftCut is not null || rightCut is not null) && ordinaryColour != selectedInk)
                {
                    Flush();
                    DrawGlyphSelectionBands(glyph, penX, penBaseline, originX, leftCut, rightCut,
                        ordinaryColour, selectedInk);
                }
                else if (visible && runColour == glyphColour)
                {
                    visibleGlyphs.Add(glyph);
                }
                else
                {
                    Flush();
                    if (visible)
                    {
                        runColour = glyphColour;
                        runX = penX;
                        runBaseline = penBaseline;
                        visibleGlyphs.Add(glyph);
                    }
                }

                penX += glyph.XAdvance;
                penBaseline -= glyph.YAdvance;
            }
            Flush();

            void Flush()
            {
                if (visibleGlyphs.Count != 0 && runColour is { } colour)
                    DrawGlyphs(CollectionsMarshal.AsSpan(visibleGlyphs), runX, runBaseline, colour);
                visibleGlyphs.Clear();
                runColour = null;
            }
        }

        if (hasFocus && caretWidth > 0 && geometry.TryLocate(caret, out int caretLine, out double caretX, out _, out _, caretVisualLine))
        {
            double alignedWidth = Math.Min(AlignedCaretPixels(caretWidth, _dpi) * 96d / _dpi, Math.Max(0, bounds.Width));
            double localX = Math.Clamp(caretX - scrollX, 0, Math.Max(0, bounds.Width - alignedWidth));
            double localY = caretLine * geometry.LineHeight - scrollY;
            FillRectangle(new LogicalBounds(bounds.X + localX, bounds.Y + localY, alignedWidth, geometry.LineHeight), caretColour);
        }
    }

    private void DrawGlyphSelectionBands(PreparedGlyph glyph, double penX, double penBaseline, double originX,
        double? leftCut, double? rightCut, RgbColor ordinaryColour, RgbColor selectedColour)
    {
        int clipLeft = Math.Max(client.Left, _activeClip.Left);
        int clipTop = Math.Max(client.Top, _activeClip.Top);
        int clipRight = Math.Min(client.Right, _activeClip.Right);
        int clipBottom = Math.Min(client.Bottom, _activeClip.Bottom);
        int left = Edge(_textClipBounds.X);
        int right = Edge(_textClipBounds.Right);
        int top = Edge(_textClipBounds.Y);
        int bottom = Edge(_textClipBounds.Bottom);
        clipLeft = Math.Max(clipLeft, left);
        clipRight = Math.Min(clipRight, right);
        clipTop = Math.Max(clipTop, top);
        clipBottom = Math.Min(clipBottom, bottom);

        if (clipRight <= clipLeft || clipBottom <= clipTop) return;

        int selectedLeft = leftCut is { } start ? Math.Clamp(Edge(originX + start), clipLeft, clipRight) : clipLeft;
        int selectedRight = rightCut is { } end ? Math.Clamp(Edge(originX + end), clipLeft, clipRight) : clipRight;
        if (leftCut is not null)
            DrawBand(clipLeft, selectedLeft, ordinaryColour);
        DrawBand(selectedLeft, selectedRight, selectedColour);
        if (rightCut is not null)
            DrawBand(selectedRight, clipRight, ordinaryColour);

        void DrawBand(int bandLeft, int bandRight, RgbColor colour)
        {
            if (bandRight <= bandLeft) return;

            int saved = NativeMethods.SaveDC(deviceContext);
            if (saved == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed while drawing selected glyph text.");
            try
            {
                int region = NativeMethods.IntersectClipRect(deviceContext, bandLeft, clipTop, bandRight, clipBottom);
                if (region == 0)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "IntersectClipRect failed while drawing selected glyph text.");
                if (region != 1)
                {
                    Span<PreparedGlyph> glyphSpan = stackalloc PreparedGlyph[1];
                    glyphSpan[0] = glyph;
                    DrawGlyphs(glyphSpan, penX, penBaseline, colour);
                }
            }
            finally
            {
                if (!NativeMethods.RestoreDC(deviceContext, saved))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after drawing selected glyph text.");
            }
        }
    }

    private static int AlignedCaretPixels(double logicalWidth, uint dpi)
        => TextBoxDrawing.AlignedCaretPixels(logicalWidth, dpi / 96d);

    private void DrawSelection(TextEditorGeometry geometry, int selectionStart, int selectionEnd,
        double scrollX, double scrollY, LogicalBounds bounds, RgbColor colour)
    {
        if (geometry.LineHeight <= 0) return;
        (int firstLine, int endLine) = geometry.GetLineRange(selectionStart, selectionEnd);
        double originY = _origin.Y + bounds.Y - scrollY;
        double deviceScale = 96d / _dpi;
        double visibleTop = Math.Max(_textClipBounds.Y, _activeClip.Top * deviceScale);
        double visibleBottom = Math.Min(_textClipBounds.Bottom, _activeClip.Bottom * deviceScale);
        if (visibleBottom <= visibleTop) return;
        int clipFirst = (int)Math.Clamp(Math.Floor((visibleTop - originY) / geometry.LineHeight), 0, geometry.Lines.Count);
        int clipEnd = (int)Math.Clamp(Math.Ceiling((visibleBottom - originY) / geometry.LineHeight), 0, geometry.Lines.Count);
        firstLine = Math.Max(firstLine, clipFirst);
        endLine = Math.Min(endLine, clipEnd);

        for (int lineIndex = firstLine; lineIndex < endLine; lineIndex++)
        {
            TextEditorLineGeometry line = geometry.Lines[lineIndex];
            if (!line.TryGetSelectionBoundaryRange(selectionStart, selectionEnd,
                    out int firstBoundary, out int endBoundary, out bool includesLineBreak)) continue;

            double y = lineIndex * geometry.LineHeight - scrollY;
            double absoluteY = _origin.Y + bounds.Y + y;
            if (absoluteY + geometry.LineHeight <= _textClipBounds.Y || absoluteY >= _textClipBounds.Bottom) continue;
            if (firstBoundary < endBoundary)
            {
                double runLeft = line.Positions[firstBoundary] - scrollX;
                double runRight = line.Positions[endBoundary] - scrollX;
                double runWidth = Math.Max(96d / _dpi, runRight - runLeft);
                double absoluteLeft = _origin.X + bounds.X + runLeft;
                if (absoluteLeft + runWidth > _textClipBounds.X && absoluteLeft < _textClipBounds.Right)
                    FillRectangle(new LogicalBounds(bounds.X + runLeft, bounds.Y + y,
                        runWidth, geometry.LineHeight), colour);
            }

            double breakLeft = _origin.X + bounds.X + line.Width - scrollX;
            double breakRight = breakLeft + geometry.CellWidth;
            if (includesLineBreak &&
                breakRight > _textClipBounds.X && breakLeft < _textClipBounds.Right)
                FillRectangle(new LogicalBounds(bounds.X + line.Width - scrollX, bounds.Y + y,
                    geometry.CellWidth, geometry.LineHeight), colour);
        }
    }

    private void DrawGlyphSequence(ReadOnlySpan<PreparedGlyph> glyphs, double x, double baseline,
        double fontSize, RgbColor foreground, IReadOnlyList<RgbColor>? palette, IReadOnlyList<bool>? visibleOwners)
    {
        RgbColor? runColour = null;
        int runStart = 0;
        double runX = x, runBaseline = baseline;
        double penX = x, penBaseline = baseline;
        for (int glyphIndex = 0; glyphIndex < glyphs.Length; glyphIndex++)
        {
            PreparedGlyph glyph = glyphs[glyphIndex];
            RgbColor? colour = foreground;
            if (palette is not null)
            {
                if ((uint)glyph.OwnerSlot >= (uint)palette.Count)
                    throw new InvalidOperationException("Prepared text refers to an invalid colour owner slot.");
                if ((uint)glyph.OwnerSlot >= (uint)visibleOwners!.Count)
                    throw new InvalidOperationException("Prepared text refers to an invalid visibility owner slot.");
                colour = visibleOwners[glyph.OwnerSlot] ? palette[glyph.OwnerSlot] : null;
            }

            bool visible = glyph.HasGlyph && colour.HasValue &&
                IsGlyphVisible(penX, penBaseline, glyph, Math.Max(fontSize, glyph.LogicalFontSize));
            if (!visible || runColour != colour)
            {
                if (runColour is { } previousColour)
                    DrawGlyphs(glyphs[runStart..glyphIndex], runX, runBaseline, previousColour);
                runColour = null;
                if (visible)
                {
                    runColour = colour;
                    runStart = glyphIndex;
                    runX = penX;
                    runBaseline = penBaseline;
                }
            }

            penX += glyph.XAdvance;
            penBaseline -= glyph.YAdvance;
        }
        if (runColour is { } finalColour)
            DrawGlyphs(glyphs[runStart..], runX, runBaseline, finalColour);
    }

    private bool IsGlyphVisible(double penX, double baseline, PreparedGlyph glyph, double fontSize)
    {
        double margin = Math.Max(1, fontSize);
        double left = Math.Min(penX, penX + glyph.XAdvance) + glyph.XOffset - margin;
        double right = Math.Max(penX, penX + glyph.XAdvance) + glyph.XOffset + margin;
        LogicalBounds clip = _hasTextClip ? _textClipBounds : _origin;
        return baseline + margin > clip.Y && baseline - margin < clip.Bottom &&
            right > clip.X && left < clip.Right;
    }

    private void DrawGlyphs(ReadOnlySpan<PreparedGlyph> glyphs, double x, double baseline, RgbColor colour)
    {
        if (glyphs.IsEmpty) return;
        GdiTextShapingProvider provider = _textProvider ??
            throw new InvalidOperationException("Prepared GDI text requires a text shaping provider.");
        provider.DrawGlyphs(deviceContext, _dpi, glyphs, x, baseline, colour);
    }

    private void FillPixels(NativeMethods.Rect pixels, RgbColor colour)
    {
        nint brush = NativeMethods.CreateSolidBrush((uint)(colour.R | colour.G << 8 | colour.B << 16));
        if (brush == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "CreateSolidBrush failed for the text caret.");
        try
        {
            if (NativeMethods.FillRect(deviceContext, in pixels, brush) == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "FillRect failed for the text caret.");
        }
        finally
        {
            if (!NativeMethods.DeleteObject(brush))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the text caret brush.");
        }
    }

    private int FirstVisibleLine(TextEditorGeometry geometry, double originY)
    {
        if (geometry.LineHeight <= 0) return 0;
        double top = _hasTextClip ? _textClipBounds.Y : _origin.Y;
        return Math.Max(0, (int)Math.Floor((top - originY) / geometry.LineHeight) - 1);
    }

    private static double AlignmentOffset(TextAlignment alignment, double width, double textWidth) => alignment switch
    {
        TextAlignment.Center => (width - textWidth) / 2,
        TextAlignment.Right => width - textWidth,
        _ => 0
    };

    private TextClipScope BeginTextClip(LogicalBounds bounds)
    {
        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed while clipping prepared text.");
        try
        {
            NativeMethods.Rect pixels = ToLocalPixels(bounds);
            int left = Math.Clamp(pixels.Left, client.Left, client.Right);
            int top = Math.Clamp(pixels.Top, client.Top, client.Bottom);
            int right = Math.Clamp(pixels.Right, client.Left, client.Right);
            int bottom = Math.Clamp(pixels.Bottom, client.Top, client.Bottom);
            int region = right <= left || bottom <= top
                ? 1
                : NativeMethods.IntersectClipRect(deviceContext, left, top, right, bottom);
            if (region == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "IntersectClipRect failed while clipping prepared text.");

            LogicalBounds absolute = new(_origin.X + bounds.X, _origin.Y + bounds.Y, bounds.Width, bounds.Height);
            double clipLeft = Math.Max(_origin.X, absolute.X);
            double clipTop = Math.Max(_origin.Y, absolute.Y);
            double clipRight = Math.Min(_origin.Right, absolute.Right);
            double clipBottom = Math.Min(_origin.Bottom, absolute.Bottom);
            _textClipBounds = new LogicalBounds(clipLeft, clipTop, Math.Max(0, clipRight - clipLeft), Math.Max(0, clipBottom - clipTop));
            _hasTextClip = true;
            return new TextClipScope(this, saved, region == 1);
        }
        catch
        {
            NativeMethods.RestoreDC(deviceContext, saved);
            throw;
        }
    }

    private sealed class TextClipScope(GdiDrawingContext owner, int saved, bool isEmpty) : IDisposable
    {
        internal bool IsEmpty { get; } = isEmpty;

        public void Dispose()
        {
            owner._hasTextClip = false;
            owner._textClipBounds = default;
            if (!NativeMethods.RestoreDC(owner.GetDeviceContext(), saved))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after drawing prepared text.");
        }
    }
}
