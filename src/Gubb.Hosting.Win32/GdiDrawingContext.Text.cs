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

        foreach (PreparedTextLine line in layout.Lines)
        {
            double lineWidth = line.Glyphs.Sum(glyph => glyph.XAdvance);
            double alignmentOffset = AlignmentOffset(alignment, bounds.Width, lineWidth);
            double x = _origin.X + bounds.X + alignmentOffset;
            double baseline = _origin.Y + bounds.Y + line.Baseline;
            DrawGlyphSequence(line.Glyphs, x, baseline, _ => foreground, layout.FontSize);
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

        foreach (PreparedTextLine line in layout.Lines)
        {
            double x = _origin.X + bounds.X;
            double baseline = _origin.Y + bounds.Y + line.Baseline;
            DrawGlyphSequence(line.Glyphs, x, baseline, glyph =>
            {
                if ((uint)glyph.OwnerSlot >= (uint)palette.Count)
                    throw new InvalidOperationException("Prepared text refers to an invalid colour owner slot.");
                if ((uint)glyph.OwnerSlot >= (uint)visibleOwners.Count)
                    throw new InvalidOperationException("Prepared text refers to an invalid visibility owner slot.");
                return visibleOwners[glyph.OwnerSlot] ? palette[glyph.OwnerSlot] : null;
            }, layout.FontSize);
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

            int firstGlyph = FirstVisibleGlyph(line, _textClipBounds.X - originX - geometry.FontSize);
            double x = originX + (line.Positions.Count == 0 ? 0 : line.Positions[BoundaryIndexForGlyph(line, firstGlyph)]);
            double baseline = originY + lineIndex * geometry.LineHeight + line.Baseline;
            var visibleGlyphs = new List<PreparedGlyph>();
            RgbColor? runColour = null;
            double runX = x, runBaseline = baseline, penX = x, penBaseline = baseline;
            int nextGlyphGroup = firstGlyph;
            double? leftCut = null, rightCut = null;
            Flush();

            for (int glyphIndex = firstGlyph; glyphIndex < line.Glyphs.Count; glyphIndex++)
            {
                PreparedGlyph glyph = line.Glyphs[glyphIndex];
                if (selectionStart != selectionEnd && glyphIndex >= nextGlyphGroup)
                    line.GetSelectionInkCuts(glyphIndex, selectionStart, selectionEnd,
                        out nextGlyphGroup, out leftCut, out rightCut);

                int sourceIndex = line.Start + glyph.SourceCluster;
                bool selected = sourceIndex >= selectionStart && sourceIndex < selectionEnd;
                RgbColor ordinaryColour = highlightingSnapshot?.GetForeground(sourceIndex, foreground) ?? foreground;
                RgbColor selectedInk = selectedForeground ??
                    (highlightingSnapshot?.UseEditorForegroundForSelectedSpans == true ? foreground : ordinaryColour);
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
                if (penX > _textClipBounds.Right + geometry.FontSize && glyph.XAdvance >= 0)
                    break;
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
        (int firstLine, int endLine) = geometry.GetLineRange(selectionStart, selectionEnd);

        if (geometry.LineHeight <= 0) return;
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
            double y = lineIndex * geometry.LineHeight - scrollY;
            double absoluteY = _origin.Y + bounds.Y + y;
            if (absoluteY + geometry.LineHeight <= _textClipBounds.Y || absoluteY >= _textClipBounds.Bottom) continue;
            double runLeft = 0, runRight = 0;
            bool hasRun = false;
            double visibleLeft = scrollX + _textClipBounds.X - _origin.X - bounds.X;
            double visibleRight = scrollX + _textClipBounds.Right - _origin.X - bounds.X;
            int firstCell = Math.Max(0, LowerBound(line.Positions, visibleLeft) - 1);
            for (int i = firstCell; i + 1 < line.Boundaries.Count && line.Positions[i] <= visibleRight; i++)
            {
                if (line.Boundaries[i] >= selectionEnd || line.Boundaries[i + 1] <= selectionStart) continue;
                double x1 = line.Positions[i] - scrollX;
                double x2 = line.Positions[i + 1] - scrollX;
                if (hasRun && Math.Abs(x1 - runRight) < 0.0001)
                    runRight = x2;
                else
                {
                    if (hasRun) FillRectangle(new LogicalBounds(bounds.X + runLeft, bounds.Y + y,
                        Math.Max(96d / _dpi, runRight - runLeft), geometry.LineHeight), colour);
                    runLeft = x1;
                    runRight = x2;
                    hasRun = true;
                }
            }
            if (hasRun) FillRectangle(new LogicalBounds(bounds.X + runLeft, bounds.Y + y,
                Math.Max(96d / _dpi, runRight - runLeft), geometry.LineHeight), colour);
            double breakLeft = _origin.X + bounds.X + line.Width - scrollX;
            double breakRight = breakLeft + geometry.CellWidth;
            if (line.BreakEnd > line.End && selectionStart < line.BreakEnd && selectionEnd > line.End &&
                breakRight > _textClipBounds.X && breakLeft < _textClipBounds.Right)
                FillRectangle(new LogicalBounds(bounds.X + line.Width - scrollX, bounds.Y + y,
                    geometry.CellWidth, geometry.LineHeight), colour);
        }
    }

    private void DrawGlyphSequence(IReadOnlyList<PreparedGlyph> glyphs, double x, double baseline,
        Func<PreparedGlyph, RgbColor?> colourForGlyph, double fontSize)
    {
        var run = new List<PreparedGlyph>();
        RgbColor? runColour = null;
        double runX = x, runBaseline = baseline;
        double penX = x, penBaseline = baseline;
        Flush();
        foreach (PreparedGlyph glyph in glyphs)
        {
            RgbColor? colour = colourForGlyph(glyph);
            bool visible = glyph.HasGlyph && colour.HasValue &&
                IsGlyphVisible(penX, penBaseline, glyph, Math.Max(fontSize, glyph.LogicalFontSize));
            if (visible && runColour == colour)
            {
                run.Add(glyph);
            }
            else
            {
                Flush();
                if (visible)
                {
                    runColour = colour;
                    runX = penX;
                    runBaseline = penBaseline;
                    run.Add(glyph);
                }
            }

            penX += glyph.XAdvance;
            penBaseline -= glyph.YAdvance;
        }
        Flush();

        void Flush()
        {
            if (run.Count != 0 && runColour is { } colour)
                DrawGlyphs(CollectionsMarshal.AsSpan(run), runX, runBaseline, colour);
            run.Clear();
            runColour = null;
        }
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

    private static int FirstVisibleGlyph(TextEditorLineGeometry line, double minimumX)
    {
        int low = 0, high = line.Positions.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (line.Positions[middle] < minimumX) low = middle + 1;
            else high = middle;
        }
        int boundary = Math.Max(0, low - 1);
        int source = line.Boundaries.Count == 0 ? 0 : line.Boundaries[boundary] - line.Start;
        int first = 0, last = line.Glyphs.Count;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (line.Glyphs[middle].SourceCluster < source) first = middle + 1;
            else last = middle;
        }
        return first;
    }

    private static int BoundaryIndexForGlyph(TextEditorLineGeometry line, int glyphIndex)
    {
        if (line.Boundaries.Count == 0 || glyphIndex >= line.Glyphs.Count) return 0;
        int source = line.Glyphs[glyphIndex].SourceCluster + line.Start;
        int low = 0, high = line.Boundaries.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (line.Boundaries[middle] < source) low = middle + 1;
            else high = middle;
        }
        return Math.Clamp(low, 0, line.Positions.Count - 1);
    }

    private static int LowerBound(IReadOnlyList<double> values, double target)
    {
        int low = 0, high = values.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (values[middle] < target) low = middle + 1;
            else high = middle;
        }
        return low;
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
