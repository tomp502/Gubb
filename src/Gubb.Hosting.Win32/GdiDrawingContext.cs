using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Platform.Win32;
using Gubb.Styling;
using Gubb.TextLayout;

namespace Gubb.Hosting.Win32;

// Borrowed only for this paint. Native state and resources never cross into Gubb.
internal sealed partial class GdiDrawingContext(nint deviceContext, uint dpi, NativeMethods.Rect client,
    GdiFontFamilyResolver familyResolver, GdiRenderSession retirementOwner, GdiTextShapingProvider? textProvider = null,
    double offsetX = 0, double offsetY = 0, LogicalBounds? viewport = null,
    GdiDrawingContext.CaptionRasterCache? captionRasterCache = null, TextPreparation? textPreparation = null,
    BlurReplaySequence? blurReplaySequence = null, int blurReplayPassIndex = 0) : IControlDrawingContext, IRoundedOutlineDrawingContext, IDisposable
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly uint _dpi = dpi == 0 ? 96 : dpi;
    private readonly GdiTextShapingProvider? _textProvider = textProvider;
    private readonly TextPreparation? _textPreparation = textPreparation;
    private readonly GdiDrawingContext.CaptionRasterCache? _captionRasterCache = captionRasterCache;
    private readonly BlurReplaySequence? _blurReplaySequence = blurReplaySequence;
    private readonly int _blurReplayPassIndex = blurReplayPassIndex;
    private readonly GdiRenderSession _retirementOwner = retirementOwner;
    private readonly double _offsetX = offsetX, _offsetY = offsetY;
    private readonly LogicalBounds _viewport = viewport ?? new LogicalBounds(0, 0,
        (client.Right - client.Left) * 96d / (dpi == 0 ? 96 : dpi), (client.Bottom - client.Top) * 96d / (dpi == 0 ? 96 : dpi));
    private bool _active = true;
    private bool _insideControl;
    private bool _emptyClip;
    private NativeMethods.Rect _activeClip;
    private LogicalBounds _origin;
    private ControlScope? _controlScope;

    public double? PixelScale => _dpi / 96d;

    public LogicalBounds AlignToPixels(LogicalBounds bounds) =>
        DrawingPixelEdge.Align(bounds, _offsetX, _offsetY, _dpi / 96d);

    public LogicalBounds GetVisiblePixelBounds(LogicalBounds bounds)
    {
        if (_emptyClip || bounds.Width <= 0 || bounds.Height <= 0) return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        NativeMethods.Rect pixels = ToLocalPixels(bounds);
        int left = Math.Max(pixels.Left, _activeClip.Left);
        int top = Math.Max(pixels.Top, _activeClip.Top);
        int right = Math.Min(pixels.Right, _activeClip.Right);
        int bottom = Math.Min(pixels.Bottom, _activeClip.Bottom);
        if (right <= left || bottom <= top) return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        double scale = _dpi / 96d;
        return new LogicalBounds(left / scale - _origin.X, top / scale - _origin.Y,
            (right - left) / scale, (bottom - top) / scale);
    }

    public void DrawClippedGroup(LogicalBounds bounds, ShapeContour contour, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(contour);
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Clipped groups must wrap complete control replays.");

        double scale = _dpi / 96d;
        ShapeContour pixels = contour.Map(scale, scale, _offsetX * scale, _offsetY * scale);
        DrawGroupOverBackdrop(bounds, 1, pixels, replay);
    }

    public IDisposable BeginControl(LogicalBounds bounds)
        => BeginControl(bounds, bounds);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clipBounds)
        => BeginControl(bounds, clipBounds, null);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clipBounds, RoundedBoxContour? roundedClip)
    {
        VerifyAccess();
        if (_insideControl)
        {
            throw new InvalidOperationException("This proof has one flat drawing scope per control.");
        }

        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0)
        {
            throw new InvalidOperationException("SaveDC failed while opening a control drawing scope.");
        }

        try
        {
            double left = Math.Max(Math.Max(bounds.X, clipBounds.X), _viewport.X);
            double top = Math.Max(Math.Max(bounds.Y, clipBounds.Y), _viewport.Y);
            double right = Math.Max(left, Math.Min(Math.Min(bounds.Right, clipBounds.Right), _viewport.Right));
            double bottom = Math.Max(top, Math.Min(Math.Min(bounds.Bottom, clipBounds.Bottom), _viewport.Bottom));
            NativeMethods.Rect clip = ToPixels(new LogicalBounds(left + _offsetX, top + _offsetY, right - left, bottom - top));
            int clippedLeft = Math.Clamp(clip.Left, client.Left, client.Right), clippedTop = Math.Clamp(clip.Top, client.Top, client.Bottom);
            int clippedRight = Math.Clamp(clip.Right, client.Left, client.Right), clippedBottom = Math.Clamp(clip.Bottom, client.Top, client.Bottom);
            _activeClip = new NativeMethods.Rect { Left = clippedLeft, Top = clippedTop, Right = clippedRight, Bottom = clippedBottom };
            if (clippedRight <= clippedLeft || clippedBottom <= clippedTop)
            {
                _emptyClip = true;
            }
            else
            {
                int region = NativeMethods.IntersectClipRect(deviceContext, clippedLeft, clippedTop, clippedRight, clippedBottom);
                if (region == 0)
                {
                    throw new InvalidOperationException("IntersectClipRect failed for a control drawing scope.");
                }

                _emptyClip = region == 1;
            }
            if (roundedClip is { } contour && !_emptyClip)
            {
                nint region = CreateRoundedRegion(contour, bounds);
                Exception? failure = null;
                try
                {
                    int result = NativeMethods.ExtSelectClipRgn(deviceContext, region, NativeMethods.RgnAnd);
                    if (result == 0)
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "ExtSelectClipRgn failed for a rounded control scope.");
                    _emptyClip = result == 1;
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    if (!NativeMethods.DeleteObject(region))
                    {
                        var cleanup = new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for a rounded control clip region.");
                        failure = failure is null ? cleanup : new AggregateException(failure, cleanup);
                    }
                }
                if (failure is not null) throw failure;
            }

            ControlScope scope = _controlScope ??= new ControlScope(this);
            scope.SavedState = saved;
            _origin = new(bounds.X + _offsetX, bounds.Y + _offsetY, bounds.Width, bounds.Height);
            _insideControl = true;
            return scope;
        }
        catch (Exception error)
        {
            _insideControl = false;
            _emptyClip = false;
            _activeClip = default;
            _origin = default;
            if (!NativeMethods.RestoreDC(deviceContext, saved))
            {
                var restoreError = new InvalidOperationException(
                    "RestoreDC failed while abandoning a control drawing scope.");
                throw new AggregateException("Control drawing setup and DC restoration both failed.", error, restoreError);
            }
            throw;
        }
    }

    public IDisposable BeginRoundedClip(RoundedBoxContour roundedClip)
    {
        VerifyDrawing();
        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed while opening a nested rounded clip.");
        bool previousEmpty = _emptyClip;
        try
        {
            if (!_emptyClip)
            {
                nint region = CreateRoundedRegion(roundedClip,
                    new LogicalBounds(_origin.X - _offsetX, _origin.Y - _offsetY, _origin.Width, _origin.Height));
                Exception? failure = null;
                try
                {
                    int result = NativeMethods.ExtSelectClipRgn(deviceContext, region, NativeMethods.RgnAnd);
                    if (result == 0)
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "ExtSelectClipRgn failed while applying a nested rounded clip.");
                    _emptyClip = result == 1;
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    if (!NativeMethods.DeleteObject(region))
                    {
                        var cleanup = new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for a nested rounded clip.");
                        failure = failure is null ? cleanup : new AggregateException(failure, cleanup);
                    }
                }
                if (failure is not null) throw failure;
            }
            return new NestedRoundedClipScope(this, saved, previousEmpty);
        }
        catch
        {
            _emptyClip = previousEmpty;
            NativeMethods.RestoreDC(deviceContext, saved);
            throw;
        }
    }

    private sealed class NestedRoundedClipScope(GdiDrawingContext owner, int saved, bool previousEmpty) : IDisposable
    {
        public void Dispose()
        {
            owner._emptyClip = previousEmpty;
            if (!NativeMethods.RestoreDC(owner.GetDeviceContext(), saved))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after drawing nested rounded content.");
        }
    }

    private nint CreateRoundedRegion(RoundedBoxContour contour, LogicalBounds scopeBounds)
    {
        NativeMethods.Rect bounds = ToPixels(new LogicalBounds(scopeBounds.X + contour.Bounds.X + _offsetX,
            scopeBounds.Y + contour.Bounds.Y + _offsetY, contour.Bounds.Width, contour.Bounds.Height));
        var pixelContour = new RoundedBoxContour(new LogicalBounds(0, 0, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top),
            PixelRadii(contour.TopLeft), PixelRadii(contour.TopRight),
            PixelRadii(contour.BottomRight), PixelRadii(contour.BottomLeft)).NormaliseOverlaps();
        nint result = NativeMethods.CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        if (result == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateRectRgn failed for a rounded control clip.");
        try
        {
            SubtractCorner(pixelContour.TopLeft, bounds.Left, bounds.Top, upper: true, left: true);
            SubtractCorner(pixelContour.TopRight, bounds.Right, bounds.Top, upper: true, left: false);
            SubtractCorner(pixelContour.BottomRight, bounds.Right, bounds.Bottom, upper: false, left: false);
            SubtractCorner(pixelContour.BottomLeft, bounds.Left, bounds.Bottom, upper: false, left: true);
            return result;
        }
        catch (Exception error)
        {
            try
            {
                if (!NativeMethods.DeleteObject(result))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed while abandoning a rounded control clip.");
            }
            catch (Exception cleanup) { throw new AggregateException("Rounded control clip construction and cleanup both failed.", error, cleanup); }
            throw;
        }

        RoundedCornerRadii PixelRadii(RoundedCornerRadii radii) =>
            new(Pixels(radii.Horizontal), Pixels(radii.Vertical));

        void SubtractCorner(RoundedCornerRadii radii, int horizontalEdge, int verticalEdge, bool upper, bool left)
        {
            int rx = checked((int)Math.Floor(radii.Horizontal)), ry = checked((int)Math.Floor(radii.Vertical));
            if (rx <= 0 || ry <= 0) return;
            int cornerLeft = left ? horizontalEdge : horizontalEdge - rx;
            int cornerTop = upper ? verticalEdge : verticalEdge - ry;
            int cornerRight = cornerLeft + rx, cornerBottom = cornerTop + ry;
            int ellipseLeft = left ? horizontalEdge : horizontalEdge - 2 * rx;
            int ellipseTop = upper ? verticalEdge : verticalEdge - 2 * ry;
            int ellipseRight = ellipseLeft + 2 * rx, ellipseBottom = ellipseTop + 2 * ry;
            nint corner = 0, ellipse = 0, cutout = 0;
            Exception? failure = null;
            try
            {
                corner = NativeMethods.CreateRectRgn(cornerLeft, cornerTop, cornerRight, cornerBottom);
                ellipse = NativeMethods.CreateRoundRectRgn(ellipseLeft, ellipseTop, ellipseRight, ellipseBottom,
                    checked(rx * 2), checked(ry * 2));
                cutout = NativeMethods.CreateRectRgn(0, 0, 0, 0);
                if (corner == 0 || ellipse == 0 || cutout == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "A rounded corner region could not be allocated.");
                if (NativeMethods.CombineRgn(ellipse, ellipse, corner, NativeMethods.RgnAnd) == 0 ||
                    NativeMethods.CombineRgn(cutout, corner, ellipse, NativeMethods.RgnDiff) == 0 ||
                    NativeMethods.CombineRgn(result, result, cutout, NativeMethods.RgnDiff) == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "CombineRgn failed while applying a rounded corner clip.");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                Delete(cutout, ref failure, "rounded corner difference");
                Delete(ellipse, ref failure, "rounded corner ellipse");
                Delete(corner, ref failure, "rounded corner rectangle");
            }
            if (failure is not null) throw failure;

            static void Delete(nint handle, ref Exception? failure, string name)
            {
                if (handle == 0 || NativeMethods.DeleteObject(handle)) return;
                var cleanup = new Win32Exception(Marshal.GetLastPInvokeError(), $"DeleteObject failed for the {name}.");
                failure = failure is null ? cleanup : new AggregateException(failure, cleanup);
            }
        }
    }

    public void FillRectangle(LogicalBounds bounds, RgbColor colour)
    {
        VerifyDrawing();
        if (_emptyClip) return;
        NativeMethods.Rect pixels = ToLocalPixels(bounds);
        if (pixels.Right <= pixels.Left || pixels.Bottom <= pixels.Top)
        {
            return;
        }

        nint brush = NativeMethods.CreateSolidBrush(ToColour(colour));
        if (brush == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateSolidBrush failed.");
        }

        try
        {
            if (NativeMethods.FillRect(deviceContext, in pixels, brush) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "FillRect failed for a control.");
            }
        }
        finally
        {
            if (!NativeMethods.DeleteObject(brush))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for a control brush.");
            }
        }
    }

    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyDrawing();
        if (!double.IsFinite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!double.IsFinite(borderWidth) || borderWidth < 0) throw new ArgumentOutOfRangeException(nameof(borderWidth));
        if (_emptyClip) return;

        NativeMethods.Rect pixels = ToLocalPixels(bounds);
        long wide = (long)pixels.Right - pixels.Left, high = (long)pixels.Bottom - pixels.Top;
        if (wide <= 0 || high <= 0) return;
        double smallSide = Math.Min(wide, high);
        int radiusLimit = (int)Math.Ceiling(smallSide / 2d);
        int borderLimit = Math.Max(1, radiusLimit);
        int radiusPixels = Math.Min(Pixels(radius), radiusLimit);
        int edgePixels = borderWidth > 0 ? Math.Min(Math.Max(1, Pixels(borderWidth)), borderLimit) : 0;
        bool drawBorder = edgePixels > 0 && borderColour.HasValue;
        bool drawBottom = edgePixels > 0 && bottomBorderColour.HasValue;
        bool partialFill = background is { A: > 0 and < byte.MaxValue };
        bool fill = background is { A: byte.MaxValue };
        if (partialFill)
        {
            BlendRoundedFill(pixels, radiusPixels, background!.Value);
            background = null;
        }
        if (!fill && !drawBorder && !drawBottom) return;

        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed while drawing a rounded box.");
        nint fillBrush = 0, edgePen = 0, bottomBrush = 0;
        Exception? cleanupFailure = null;
        try
        {
            fillBrush = fill
                ? NativeMethods.CreateSolidBrush(ToColour(background!.Value.R, background.Value.G, background.Value.B))
                : NativeMethods.GetStockObject(NativeMethods.HollowBrush);
            if (fillBrush == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the rounded-box brush.");
            edgePen = drawBorder
                ? NativeMethods.CreatePen(NativeMethods.PsSolid, edgePixels, ToColour(borderColour!.Value))
                : NativeMethods.GetStockObject(NativeMethods.NullPen);
            if (edgePen == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the rounded-box pen.");
            if (drawBottom)
            {
                bottomBrush = NativeMethods.CreateSolidBrush(ToColour(bottomBorderColour!.Value));
                if (bottomBrush == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the rounded-box bottom-edge brush.");
            }

            if (!ValidSelection(NativeMethods.SelectObject(deviceContext, fillBrush)) ||
                !ValidSelection(NativeMethods.SelectObject(deviceContext, edgePen)))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed while drawing a rounded box.");

            int ellipse = checked(radiusPixels * 2);
            if (!NativeMethods.RoundRect(deviceContext, pixels.Left, pixels.Top, pixels.Right, pixels.Bottom, ellipse, ellipse))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "RoundRect failed while drawing a rounded box.");

            if (drawBottom)
            {
                int inset = Math.Min(radiusPixels, (int)(wide / 2));
                int left = pixels.Left + inset, right = pixels.Right - inset;
                int top = Math.Max(pixels.Top, pixels.Bottom - edgePixels);
                if (right > left && pixels.Bottom > top)
                {
                    var bottom = new NativeMethods.Rect { Left = left, Top = top, Right = right, Bottom = pixels.Bottom };
                    if (NativeMethods.FillRect(deviceContext, in bottom, bottomBrush) == 0)
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "FillRect failed for the rounded-box bottom edge.");
                }
            }
        }
        finally
        {
            if (!NativeMethods.RestoreDC(deviceContext, saved))
                cleanupFailure = new Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after drawing a rounded box.");
            if (bottomBrush != 0 && !NativeMethods.DeleteObject(bottomBrush))
                cleanupFailure ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the rounded-box bottom brush.");
            if (drawBorder && edgePen != 0 && !NativeMethods.DeleteObject(edgePen))
                cleanupFailure ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the rounded-box pen.");
            if (fill && fillBrush != 0 && !NativeMethods.DeleteObject(fillBrush))
                cleanupFailure ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the rounded-box brush.");
            if (cleanupFailure is not null) throw cleanupFailure;
        }
    }

    public void DrawRoundedOutline(LogicalBounds bounds, double centreX, double centreY,
        double outerHalfWidth, double outerHalfHeight, double outerRadius,
        double innerHalfWidth, double innerHalfHeight, double innerRadius, bool outerContainsBounds, RgbColor colour)
    {
        VerifyDrawing();
        if (_emptyClip || bounds.Width <= 0 || bounds.Height <= 0) return;
        NativeMethods.Rect clip = ToLocalPixels(bounds);
        if (clip.Right <= clip.Left || clip.Bottom <= clip.Top) return;
        const int minimumRegionCoordinate = -(1 << 26), maximumRegionCoordinate = (1 << 26) - 1;
        if (clip.Left < minimumRegionCoordinate || clip.Top < minimumRegionCoordinate ||
            clip.Right > maximumRegionCoordinate || clip.Bottom > maximumRegionCoordinate) return;

        nint outer = 0, inner = 0, brush = 0;
        Exception? cleanupFailure = null;
        try
        {
            if (outerContainsBounds)
            {
                outer = NativeMethods.CreateRectRgn(clip.Left, clip.Top, clip.Right, clip.Bottom);
                if (outer == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateRectRgn failed for a rounded outline.");
            }
            else if (!TryCreateRoundedRegion(centreX, centreY, outerHalfWidth, outerHalfHeight, outerRadius,
                out outer, out bool outerCollapsed) || outerCollapsed) return;
            if (innerHalfWidth > 0 && innerHalfHeight > 0)
            {
                bool overlapsBounds = centreX + innerHalfWidth > 0 && centreY + innerHalfHeight > 0 &&
                    centreX - innerHalfWidth < bounds.Width && centreY - innerHalfHeight < bounds.Height;
                if (overlapsBounds)
                {
                    if (!TryCreateRoundedRegion(centreX, centreY, innerHalfWidth, innerHalfHeight, innerRadius,
                        out inner, out bool innerCollapsed)) return;
                    if (!innerCollapsed)
                    {
                        const int regionDifference = 4, nullRegion = 1;
                        int result = NativeMethods.CombineRgn(outer, outer, inner, regionDifference);
                        if (result == 0)
                            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CombineRgn failed while drawing a rounded outline.");
                        if (result == nullRegion) return;
                    }
                }
            }
            brush = NativeMethods.CreateSolidBrush(ToColour(colour));
            if (brush == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateSolidBrush failed for a rounded outline.");
            if (!NativeMethods.FillRgn(deviceContext, outer, brush))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "FillRgn failed while drawing a rounded outline.");
        }
        finally
        {
            if (brush != 0 && !NativeMethods.DeleteObject(brush))
                cleanupFailure = new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for a rounded-outline brush.");
            if (inner != 0 && !NativeMethods.DeleteObject(inner))
                cleanupFailure ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the rounded-outline inner region.");
            if (outer != 0 && !NativeMethods.DeleteObject(outer))
                cleanupFailure ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the rounded-outline outer region.");
            if (cleanupFailure is not null) throw cleanupFailure;
        }

        bool TryCreateRoundedRegion(double x, double y, double halfWidth, double halfHeight, double radius,
            out nint region, out bool collapsed)
        {
            region = 0;
            collapsed = false;
            if (!TryPixelEdge(_origin.X + x - halfWidth, out int left) ||
                !TryPixelEdge(_origin.Y + y - halfHeight, out int top) ||
                !TryPixelEdge(_origin.X + x + halfWidth, out int right) ||
                !TryPixelEdge(_origin.Y + y + halfHeight, out int bottom)) return false;
            if (right <= left || bottom <= top)
            {
                collapsed = true;
                return true;
            }
            long smallSide = Math.Min((long)right - left, (long)bottom - top);
            double scaledRadius = Math.Round(radius * _dpi / 96d, MidpointRounding.AwayFromZero);
            if (!double.IsFinite(scaledRadius)) return false;
            int radiusPixels = (int)Math.Clamp(scaledRadius, 0, smallSide / 2d);
            int ellipse = (int)Math.Min(int.MaxValue, (long)radiusPixels * 2);
            region = radiusPixels == 0
                ? NativeMethods.CreateRectRgn(left, top, right, bottom)
                : NativeMethods.CreateRoundRectRgn(left, top, right, bottom, ellipse, ellipse);
            if (region == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "A GDI rounded-outline region could not be allocated.");
            return true;
        }

        bool TryPixelEdge(double value, out int pixel)
        {
            if (!double.IsFinite(value))
            {
                pixel = 0;
                return false;
            }
            pixel = DrawingPixelEdge.Round(value, _dpi / 96d);
            if (pixel < minimumRegionCoordinate || pixel > maximumRegionCoordinate)
            {
                pixel = 0;
                return false;
            }
            return true;
        }
    }

    public void DrawText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
        bool verticalCenter = false, TextSpacing spacing = default)
        => DrawTextCore(text, fontFamily, fontSize, foreground, bounds, fontFamilyRequestIdentity, alignment, fontWeight, verticalCenter, spacing, italic: false);

    public void DrawItalicText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
        bool verticalCenter = false, TextSpacing spacing = default)
        => DrawTextCore(text, fontFamily, fontSize, foreground, bounds, fontFamilyRequestIdentity, alignment, fontWeight, verticalCenter, spacing, italic: true);

    private void DrawTextCore(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
        object? fontFamilyRequestIdentity, TextAlignment alignment, FontWeight fontWeight, bool verticalCenter, TextSpacing spacing, bool italic)
    {
        VerifyDrawing();
        if (_emptyClip) return;
        if (spacing != default)
        {
            TextPreparation preparation = _textPreparation ??
                throw new InvalidOperationException("Non-default text spacing requires the renderer's text preparation instance.");
            object? previousIdentity = _textProvider?.ExchangeFamilyRequestIdentity(fontFamilyRequestIdentity);
            PreparedTextLayout layout;
            try { layout = preparation.PrepareSingleLine(text, fontFamily, fontSize, fontWeight, spacing); }
            finally { _textProvider?.ExchangeFamilyRequestIdentity(previousIdentity); }
            if (layout.Lines.Count == 0 || foreground.A == 0) return;
            using TextClipScope clip = BeginTextClip(bounds);
            if (clip.IsEmpty) return;
            PreparedTextLine line = layout.Lines[0];
            double lineWidth = line.Glyphs.Sum(glyph => glyph.XAdvance);
            double alignmentOffset = AlignmentOffset(alignment, bounds.Width, lineWidth);
            double verticalOffset = verticalCenter ? (bounds.Height - layout.Height) / 2 : 0;
            DrawGlyphSequence(line.GlyphSpan, _origin.X + bounds.X + alignmentOffset,
                _origin.Y + bounds.Y + verticalOffset + line.Baseline, layout.FontSize, foreground,
                palette: null, visibleOwners: null, italic: italic);
            return;
        }
        NativeMethods.Rect pixels = ToLocalPixels(bounds);
        var options = new GdiTextOptions(text, fontFamily, fontSize, foreground.R, foreground.G, foreground.B, alignment, fontWeight, verticalCenter, italic);
        options.Validate();
        if (foreground.A == 0) return;
        if (foreground.A == byte.MaxValue)
        {
            GdiTextPainter.Draw(deviceContext, in pixels, _dpi, options, familyResolver, fontFamilyRequestIdentity);
            return;
        }

        DrawTranslucentText(pixels, foreground.A, options, fontFamilyRequestIdentity);
    }

    private void DrawTranslucentText(NativeMethods.Rect pixels, byte alpha, GdiTextOptions options,
        object? fontFamilyRequestIdentity)
    {
        DrawAlphaText(pixels, alpha, default, (target, _) =>
            GdiTextPainter.Draw(target, in pixels, _dpi, options, familyResolver, fontFamilyRequestIdentity));
    }

    private NativeMethods.Rect ToLocalPixels(LogicalBounds bounds) => ToPixels(new LogicalBounds(
        _origin.X + bounds.X, _origin.Y + bounds.Y, bounds.Width, bounds.Height));

    private NativeMethods.Rect ToPixels(LogicalBounds bounds) => new()
    {
        Left = Edge(bounds.X), Top = Edge(bounds.Y),
        Right = Edge(bounds.X + bounds.Width), Bottom = Edge(bounds.Y + bounds.Height)
    };

    // Round edges, not lengths: adjacent logical bounds share a physical edge.
    private int Edge(double value) => DrawingPixelEdge.Round(value, _dpi / 96d);

    private int Pixels(double value)
    {
        double pixels = Math.Round(value * _dpi / 96d, MidpointRounding.AwayFromZero);
        return checked((int)Math.Clamp(pixels, 0, int.MaxValue));
    }

    private static uint ToColour(RgbColor colour) => (uint)(colour.R | colour.G << 8 | colour.B << 16);
    private static uint ToColour(byte red, byte green, byte blue) => (uint)(red | green << 8 | blue << 16);
    private static bool ValidSelection(nint value) => value != 0 && value != -1;

    private void VerifyAccess()
    {
        if (!_active || Environment.CurrentManagedThreadId != _threadId)
        {
            throw new InvalidOperationException("The drawing context is only usable during its UI-thread paint call.");
        }
    }

    private void VerifyDrawing()
    {
        VerifyAccess();
        if (!_insideControl)
        {
            throw new InvalidOperationException("Drawing requires an active control scope.");
        }
    }

    public void Dispose()
    {
        VerifyAccess();
        try { DisposeAlphaResources(); }
        finally { _active = false; }
    }

    private sealed class ControlScope(GdiDrawingContext owner) : IDisposable
    {
        internal int SavedState { get; set; }

        public void Dispose()
        {
            owner.VerifyDrawing();
            owner._insideControl = false;
            owner._emptyClip = false;
            owner._activeClip = default;
            owner._origin = default;
            if (!NativeMethods.RestoreDC(owner.GetDeviceContext(), SavedState))
                throw new InvalidOperationException("RestoreDC failed after control drawing.");
        }
    }

    private nint GetDeviceContext() => deviceContext;
}
