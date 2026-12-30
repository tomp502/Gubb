using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Platform.Win32;
using System.Runtime.InteropServices;
using Gubb.TextLayout;

namespace Gubb.Hosting.Win32;

internal sealed partial class GdiDrawingContext
{
    private LogicalBounds _textClipBounds;
    private bool _hasTextClip;

    public void DrawPreparedText(PreparedTextLayout layout, RgbaColor foreground, LogicalBounds bounds,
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
                alignmentOffset = AlignmentOffset(alignment, bounds.Width, line.LogicalAdvance());
            }
            double x = _origin.X + bounds.X + alignmentOffset;
            double baseline = _origin.Y + bounds.Y + line.Baseline;
            DrawGlyphSequence(line.GlyphSpan, x, baseline, layout.FontSize,
                foreground: foreground, palette: null, visibleOwners: null);
        }
    }

    public DecodedRasterImage RenderPreparedTextMask(PreparedTextLayout layout, LogicalBounds bounds,
        LogicalBounds visibleBounds, TextAlignment alignment, double rasterScale)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(layout);
        if (!double.IsFinite(rasterScale) || rasterScale <= 0)
            throw new ArgumentOutOfRangeException(nameof(rasterScale));
        if (_emptyClip || visibleBounds.Width <= 0 || visibleBounds.Height <= 0)
            return new DecodedRasterImage(1, 1, new byte[4]);

        double maximumScale = Math.Min(MaximumTransformSurfaceEdge / visibleBounds.Width,
            Math.Min(MaximumTransformSurfaceEdge / visibleBounds.Height,
                Math.Sqrt(MaximumTransformSurfacePixels / (visibleBounds.Width * visibleBounds.Height))));
        uint dpi = ResolveTextMaskDpi(Math.Min(rasterScale, maximumScale));
        double actualScale = dpi / 96d;
        int width = Math.Max(1, checked((int)Math.Ceiling(visibleBounds.Width * actualScale)));
        int height = Math.Max(1, checked((int)Math.Ceiling(visibleBounds.Height * actualScale)));

        using var blackLease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, width, height, _retirementOwner), _retirementOwner);
        LogicalBounds surfaceBounds = new(0, 0, width / actualScale, height / actualScale);
        int cropX = checked((int)Math.Round((visibleBounds.X - bounds.X) * actualScale));
        int cropY = checked((int)Math.Round((visibleBounds.Y - bounds.Y) * actualScale));
        LogicalBounds captionBounds = new(0, 0, bounds.Width, bounds.Height);

        void DrawMask(IControlDrawingContext drawing)
        {
            using IDisposable scope = drawing.BeginControl(captionBounds);
            // Keep glyph rounding anchored to the full caption, then move its pixels into the cropped mask.
            if (!NativeMethods.SetViewportOrgEx(blackLease.Surface.DeviceContext, -cropX, -cropY, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "SetViewportOrgEx failed before rendering a prepared caption mask.");

            drawing.DrawPreparedText(layout,
                new RgbaColor(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue),
                captionBounds, alignment);
        }

        RenderSource(blackLease.Surface, 0x000000, surfaceBounds, width, height, dpi, DrawMask,
            _blurReplaySequence, _blurReplayPassIndex);
        byte[] black = blackLease.Surface.ReadPixels(width, height);
        byte[] rgba = new byte[checked(width * height * 4)];
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            int index = pixel * 4;
            int alpha = (black[index] + black[index + 1] + black[index + 2]) / 3;
            rgba[index] = rgba[index + 1] = rgba[index + 2] = byte.MaxValue;
            rgba[index + 3] = (byte)Math.Clamp(alpha, 0, 255);
        }
        return new DecodedRasterImage(width, height, rgba);
    }

    public double GetPreparedTextMaskRasterScale(double requestedScale) =>
        ResolveTextMaskDpi(requestedScale) / 96d;

    private static uint ResolveTextMaskDpi(double rasterScale) =>
        (uint)Math.Clamp(Math.Floor(96 * rasterScale), 1, 49_152);

    public void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbaColor> palette,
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

    public void DrawEditableTextLine(string text, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        bool showCaret, string? fontFamily, FontWeight fontWeight, RgbaColor caretColour, double caretWidth,
        TextSpacing spacing = default)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(fontSize) || fontSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (_emptyClip) return;
        using TextClipScope clip = BeginTextClip(bounds);
        if (clip.IsEmpty) return;

        NativeMethods.Rect pixels = ToLocalPixels(bounds);
        double advance = 0;
        if (spacing != default)
        {
            TextPreparation preparation = _textPreparation ??
                throw new InvalidOperationException("Non-default text spacing requires the renderer's text preparation instance.");
            PreparedTextLayout layout = preparation.PrepareSingleLine(text, fontFamily, fontSize, fontWeight, spacing);
            PreparedTextLine line = layout.Lines[0];
            advance = layout.Width;
            if (foreground.A != 0)
                DrawGlyphSequence(line.GlyphSpan, _origin.X + bounds.X, _origin.Y + bounds.Y + line.Baseline,
                    layout.FontSize, foreground, palette: null, visibleOwners: null);
        }
        else
        {
            var options = new GdiTextOptions(text, fontFamily, fontSize, foreground.R, foreground.G, foreground.B,
                TextAlignment.Left, fontWeight);
            options.Validate();
            if (foreground.A == byte.MaxValue)
                GdiTextPainter.Draw(deviceContext, in pixels, _dpi, options, familyResolver, null);
            else if (foreground.A != 0)
                DrawTranslucentText(pixels, foreground.A, options, null);
        }
        if (!showCaret || pixels.Right <= pixels.Left || pixels.Bottom <= pixels.Top) return;

        if (spacing == default)
            advance = GdiTextPainter.MeasureOnDeviceContext(deviceContext, text, fontFamily, fontSize,
                fontWeight, _dpi, familyResolver, null, includeBaseline: false).MaxContentWidth;
        int caretPixels = Math.Min(DrawingPixelEdge.PositiveWidth(caretWidth, _dpi / 96d), pixels.Right - pixels.Left);
        if (caretPixels <= 0) return;
        double caretLogicalWidth = caretPixels * 96d / _dpi;
        double caretLogicalX = Math.Clamp(advance, 0, Math.Max(0, bounds.Width - caretLogicalWidth));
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
        double scrollY, RgbaColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
        TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
        RgbaColor caretColour, double caretWidth)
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
        (int firstLine, int endLine) = geometry.GetVisibleRows(_textClipBounds.Y - originY,
            _textClipBounds.Bottom - originY);
        for (int lineIndex = firstLine; lineIndex < endLine; lineIndex++)
        {
            TextEditorLineGeometry line = geometry.Lines[lineIndex];
            double lineY = originY + lineIndex * geometry.LineHeight;
            if (lineY >= _textClipBounds.Bottom) continue;

            var glyphRange = line.GetVisibleGlyphRange(_textClipBounds.X - originX,
                _textClipBounds.Right - originX, geometry.FontSize);
            int firstGlyph = glyphRange.FirstGlyph;
            double x = originX + glyphRange.StartingPenX;
            double baseline = originY + lineIndex * geometry.LineHeight + line.Baseline;
            int runStart = 0;
            RgbaColor? runColour = null;
            double runX = x, runBaseline = baseline, penX = x, penBaseline = baseline;
            int nextGlyphGroup = firstGlyph;
            double? leftCut = null, rightCut = null;

            for (int glyphIndex = firstGlyph; glyphIndex < glyphRange.EndGlyph; glyphIndex++)
            {
                PreparedGlyph glyph = line.Glyphs[glyphIndex];
                if (selectionStart != selectionEnd && glyphIndex >= nextGlyphGroup)
                    line.GetSelectionInkCuts(glyphIndex, selectionStart, selectionEnd,
                        out nextGlyphGroup, out leftCut, out rightCut);

                line.GetEditorGlyphInk(glyph.SourceCluster, selectionStart, selectionEnd, foreground, selectedForeground,
                    highlightingSnapshot, out bool selected, out RgbaColor ordinaryColour, out RgbaColor selectedInk);
                RgbaColor glyphColour = selected ? selectedInk : ordinaryColour;

                bool visible = glyph.HasGlyph && IsGlyphVisible(penX, penBaseline, glyph,
                    Math.Max(geometry.FontSize, glyph.LogicalFontSize));
                if (!visible)
                {
                    Flush(glyphIndex);
                }
                else if ((leftCut is not null || rightCut is not null) && ordinaryColour != selectedInk)
                {
                    Flush(glyphIndex);
                    DrawGlyphSelectionBands(glyph, penX, penBaseline, originX, leftCut, rightCut,
                        ordinaryColour, selectedInk);
                }
                else if (runColour != glyphColour)
                {
                    Flush(glyphIndex);
                    runStart = glyphIndex;
                    runColour = glyphColour;
                    runX = penX;
                    runBaseline = penBaseline;
                }

                penX += glyph.XAdvance;
                penBaseline -= glyph.YAdvance;
            }
            Flush(glyphRange.EndGlyph);

            void Flush(int endGlyph)
            {
                if (runColour is { } colour)
                    DrawGlyphs(line.GetGlyphSpan(runStart, endGlyph - runStart), runX, runBaseline, colour, geometry.FontSize);
                runColour = null;
            }
        }

        if (hasFocus && caretWidth > 0 && geometry.TryLocate(caret, out int caretLine, out double caretX, out _, out _, caretVisualLine))
        {
            double alignedWidth = Math.Min(
                DrawingPixelEdge.PositiveWidth(caretWidth, _dpi / 96d) * 96d / _dpi,
                Math.Max(0, bounds.Width));
            double localX = Math.Clamp(caretX - scrollX, 0, Math.Max(0, bounds.Width - alignedWidth));
            double localY = caretLine * geometry.LineHeight - scrollY;
            FillRectangle(new LogicalBounds(bounds.X + localX, bounds.Y + localY, alignedWidth, geometry.VisualLineHeight), caretColour);
        }
    }

    private void DrawGlyphSelectionBands(PreparedGlyph glyph, double penX, double penBaseline, double originX,
        double? leftCut, double? rightCut, RgbaColor ordinaryColour, RgbaColor selectedColour)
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

        void DrawBand(int bandLeft, int bandRight, RgbaColor colour)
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
                    DrawGlyphs(glyphSpan, penX, penBaseline, colour, glyph.LogicalFontSize);
                }
            }
            finally
            {
                if (!NativeMethods.RestoreDC(deviceContext, saved))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after drawing selected glyph text.");
            }
        }
    }

    private void DrawSelection(TextEditorGeometry geometry, int selectionStart, int selectionEnd,
        double scrollX, double scrollY, LogicalBounds bounds, RgbColor colour)
    {
        (int firstLine, int endLine) = geometry.GetLineRange(selectionStart, selectionEnd);
        double originY = _origin.Y + bounds.Y - scrollY;
        double deviceScale = 96d / _dpi;
        double visibleTop = Math.Max(_textClipBounds.Y, _activeClip.Top * deviceScale);
        double visibleBottom = Math.Min(_textClipBounds.Bottom, _activeClip.Bottom * deviceScale);
        if (visibleBottom <= visibleTop) return;
        (int clipFirst, int clipEnd) = geometry.GetVisibleRows(visibleTop - originY, visibleBottom - originY);
        if (geometry.VisualLineHeight <= 0) return;
        firstLine = Math.Max(firstLine, clipFirst);
        endLine = Math.Min(endLine, clipEnd);

        for (int lineIndex = firstLine; lineIndex < endLine; lineIndex++)
        {
            TextEditorLineGeometry line = geometry.Lines[lineIndex];
            if (!line.TryGetSelectionBoundaryRange(selectionStart, selectionEnd,
                    out int firstBoundary, out int endBoundary, out bool includesLineBreak)) continue;

            double y = lineIndex * geometry.LineHeight - scrollY;
            double absoluteY = _origin.Y + bounds.Y + y;
            if (absoluteY + geometry.VisualLineHeight <= _textClipBounds.Y || absoluteY >= _textClipBounds.Bottom) continue;
            if (firstBoundary < endBoundary)
            {
                double scale = _dpi / 96d;
                for (int boundary = firstBoundary; boundary < endBoundary;)
                {
                    (double runLeft, double runRight) = line.GetSelectionRun(ref boundary, endBoundary, scale);
                    runLeft -= scrollX;
                    runRight -= scrollX;
                    double absoluteLeft = _origin.X + bounds.X + runLeft;
                    double runWidth = runRight - runLeft;
                    if (absoluteLeft + runWidth > _textClipBounds.X && absoluteLeft < _textClipBounds.Right)
                        FillRectangle(new LogicalBounds(bounds.X + runLeft, bounds.Y + y,
                            runWidth, geometry.VisualLineHeight), colour);
                }
            }
            double breakLeft = _origin.X + bounds.X + line.Width - scrollX;
            double breakRight = breakLeft + geometry.CellWidth;
            if (includesLineBreak &&
                breakRight > _textClipBounds.X && breakLeft < _textClipBounds.Right)
                FillRectangle(new LogicalBounds(bounds.X + line.Width - scrollX, bounds.Y + y,
                    geometry.CellWidth, geometry.VisualLineHeight), colour);
        }
    }

    private void DrawGlyphSequence(ReadOnlySpan<PreparedGlyph> glyphs, double x, double baseline,
        double fontSize, RgbaColor foreground, IReadOnlyList<RgbaColor>? palette, IReadOnlyList<bool>? visibleOwners,
        bool italic = false)
    {
        RgbaColor? runColour = null;
        int runStart = 0;
        double runX = x, runBaseline = baseline;
        double penX = x, penBaseline = baseline;
        for (int glyphIndex = 0; glyphIndex < glyphs.Length; glyphIndex++)
        {
            PreparedGlyph glyph = glyphs[glyphIndex];
            RgbaColor? colour = foreground;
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
                    DrawGlyphs(glyphs[runStart..glyphIndex], runX, runBaseline, previousColour, fontSize, italic);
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
            DrawGlyphs(glyphs[runStart..], runX, runBaseline, finalColour, fontSize, italic);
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

    private void DrawGlyphs(ReadOnlySpan<PreparedGlyph> glyphs, double x, double baseline, RgbaColor colour, double fontSize,
        bool italic = false)
    {
        if (glyphs.IsEmpty) return;
        GdiTextShapingProvider provider = _textProvider ??
            throw new InvalidOperationException("Prepared GDI text requires a text shaping provider.");
        if (colour.A == 0) return;
        if (colour.A == byte.MaxValue)
        {
            provider.DrawGlyphs(deviceContext, _dpi, glyphs, x, baseline, new RgbColor(colour.R, colour.G, colour.B), italic);
            return;
        }

        DrawTranslucentGlyphs(provider, glyphs, x, baseline, colour, fontSize, italic);
    }

    private void DrawTranslucentGlyphs(GdiTextShapingProvider provider, ReadOnlySpan<PreparedGlyph> glyphs,
        double x, double baseline, RgbaColor colour, double fontSize, bool italic)
    {
        NativeMethods.Rect candidate = PreparedTextCandidate(glyphs, x, baseline, fontSize);
        RgbColor ink = new(colour.R, colour.G, colour.B);
        DrawAlphaText(candidate, colour.A, glyphs, (target, replayGlyphs) =>
            provider.DrawGlyphs(target, _dpi, replayGlyphs, x, baseline, ink, italic));
    }

    private NativeMethods.Rect PreparedTextCandidate(ReadOnlySpan<PreparedGlyph> glyphs,
        double x, double baseline, double fontSize)
    {
        double left = x;
        double right = x;
        double top = baseline;
        double bottom = baseline;
        double penX = x;
        double penBaseline = baseline;
        foreach (PreparedGlyph glyph in glyphs)
        {
            double margin = Math.Max(1, Math.Max(fontSize, glyph.LogicalFontSize));
            left = Math.Min(left, Math.Min(penX, penX + glyph.XAdvance) + glyph.XOffset - margin);
            right = Math.Max(right, Math.Max(penX, penX + glyph.XAdvance) + glyph.XOffset + margin);
            top = Math.Min(top, penBaseline + glyph.YOffset - margin);
            bottom = Math.Max(bottom, penBaseline + glyph.YOffset + margin);
            penX += glyph.XAdvance;
            penBaseline -= glyph.YAdvance;
        }
        double scale = _dpi / 96d;
        int pixelLeft = Math.Clamp((int)Math.Floor(left * scale), client.Left, client.Right);
        int pixelTop = Math.Clamp((int)Math.Floor(top * scale), client.Top, client.Bottom);
        int pixelRight = Math.Clamp((int)Math.Ceiling(right * scale), client.Left, client.Right);
        int pixelBottom = Math.Clamp((int)Math.Ceiling(bottom * scale), client.Top, client.Bottom);
        return new NativeMethods.Rect
        {
            Left = pixelLeft,
            Top = pixelTop,
            Right = pixelRight,
            Bottom = pixelBottom
        };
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

    private void FillPixels(NativeMethods.Rect pixels, RgbaColor colour)
    {
        if (colour.A == 0 || pixels.Right <= pixels.Left || pixels.Bottom <= pixels.Top) return;
        if (colour.A == byte.MaxValue)
        {
            FillPixels(pixels, new RgbColor(colour.R, colour.G, colour.B));
            return;
        }
        GdiAlphaSurface surface = GetSolidAlphaSurface(colour);
        Blend(surface.DeviceContext, pixels, 1, 1, byte.MaxValue);
    }

    private static double AlignmentOffset(TextAlignment alignment, double width, double textWidth) => alignment switch
    {
        TextAlignment.Center => (width - textWidth) / 2,
        TextAlignment.Right => width - textWidth,
        _ => 0
    };

    private TextClipScope BeginTextClip(LogicalBounds bounds)
    {
        NativeMethods.Rect pixels = ToLocalPixels(bounds);
        // The native region may already be narrower than the control rectangle.
        bool coversActiveClip = pixels.Left <= _activeClip.Left && pixels.Top <= _activeClip.Top &&
            pixels.Right >= _activeClip.Right && pixels.Bottom >= _activeClip.Bottom;

        if (coversActiveClip)
        {
            int clipType = NativeMethods.GetClipBox(deviceContext, out _);
            if (clipType == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "GetClipBox failed while reusing the prepared text clip.");

            SetTextClipBounds(bounds);
            return new TextClipScope(this, 0, isEmpty: clipType == 1);
        }

        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed while clipping prepared text.");
        try
        {
            int left = Math.Clamp(pixels.Left, client.Left, client.Right);
            int top = Math.Clamp(pixels.Top, client.Top, client.Bottom);
            int right = Math.Clamp(pixels.Right, client.Left, client.Right);
            int bottom = Math.Clamp(pixels.Bottom, client.Top, client.Bottom);
            int region = right <= left || bottom <= top
                ? 1
                : NativeMethods.IntersectClipRect(deviceContext, left, top, right, bottom);
            if (region == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "IntersectClipRect failed while clipping prepared text.");

            SetTextClipBounds(bounds);
            return new TextClipScope(this, saved, region == 1);
        }
        catch
        {
            NativeMethods.RestoreDC(deviceContext, saved);
            throw;
        }
    }

    private void SetTextClipBounds(LogicalBounds bounds)
    {
        LogicalBounds absolute = new(_origin.X + bounds.X, _origin.Y + bounds.Y, bounds.Width, bounds.Height);
        _textClipBounds = absolute.Intersect(_origin);
        _hasTextClip = true;
    }

    private readonly struct TextClipScope(GdiDrawingContext owner, int saved, bool isEmpty) : IDisposable
    {
        internal bool IsEmpty { get; } = isEmpty;

        public void Dispose()
        {
            owner._hasTextClip = false;
            owner._textClipBounds = default;
            if (saved != 0 && !NativeMethods.RestoreDC(owner.GetDeviceContext(), saved))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after drawing prepared text.");
        }
    }
}
