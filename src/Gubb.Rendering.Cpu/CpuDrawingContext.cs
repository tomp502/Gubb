using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Contracts.Hosting;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.TextLayout;

namespace Gubb.Rendering.Cpu;

// Draws into caller-owned top-down premultiplied BGRA storage. Coordinates use pixel units.
internal sealed partial class CpuDrawingContext : GlyphDrawingContext, IControlDrawingContext
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private Memory<byte> _pixels;
    private int _width, _height, _stride;
    private readonly double _scale;
    private double _offsetX, _offsetY;
    private LogicalBounds _viewportClip;
    private LogicalBounds _origin, _clip;
    private readonly List<RoundedBoxContour> _roundedClips = [];
    private bool _insideControl;
    private Scope? _controlScope;

    internal CpuDrawingContext(Memory<byte> pixels, int width, int height, int stride, ITextProvider textProvider,
        double scale = 1, double offsetX = 0, double offsetY = 0, LogicalBounds? parentClip = null)
        : base(textProvider, scale)
    {
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
        if (stride < checked(width * 4)) throw new ArgumentOutOfRangeException(nameof(stride));
        if (pixels.Length < checked(stride * height)) throw new ArgumentException("The pixel buffer is smaller than its declared extent.", nameof(pixels));
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetX));
        _pixels = pixels;
        _width = width;
        _height = height;
        _stride = stride;
        _scale = scale;
        _offsetX = offsetX;
        _offsetY = offsetY;
        _viewportClip = parentClip is { } clip ? new LogicalBounds(0, 0, width, height).Intersect(clip) : new(0, 0, width, height);
    }

    public bool SupportsRasterImages => true;
    public double? PixelScale => _scale;
    public LogicalBounds AlignToPixels(LogicalBounds bounds) => DrawingPixelEdge.Align(bounds, _offsetX, _offsetY, _scale);

    public LogicalBounds GetVisiblePixelBounds(LogicalBounds bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        LogicalBounds pixels = ToPixels(Translate(bounds, _origin.X, _origin.Y)).Intersect(_clip);
        if (pixels.Width <= 0 || pixels.Height <= 0)
            return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        return new LogicalBounds(pixels.X / _scale - _offsetX - _origin.X,
            pixels.Y / _scale - _offsetY - _origin.Y,
            pixels.Width / _scale, pixels.Height / _scale);
    }

    protected override LogicalBounds TextArea(LogicalBounds bounds)
    {
        VerifyDrawing();
        return ToPixels(Translate(bounds, _origin.X, _origin.Y));
    }

    protected override LogicalBounds TextClip => _clip;

    protected override void FillTextRectangle(LogicalBounds bounds, RgbaColor colour, LogicalBounds clip) =>
        Raster(bounds, colour, clip);

    protected override void DrawGlyph(GlyphBitmap bitmap, int left, int top, RgbaColor colour, LogicalBounds clip)
    {
        for (int row = 0; row < bitmap.Height; row++)
        {
            int pixelY = top + row;
            int clipLeft = Math.Max(left, (int)clip.X);
            int clipRight = Math.Min(left + bitmap.Width, (int)clip.Right);
            if (pixelY < clip.Y || pixelY >= clip.Bottom || clipLeft >= clipRight ||
                !TryGetRoundedRowSpans(pixelY, clipLeft, clipRight, out RoundedRowSpans spans)) continue;
            int rowLeft = Math.Max(clipLeft, (int)Math.Floor(spans.MinimumLeft));
            int rowRight = Math.Min(clipRight, (int)Math.Ceiling(spans.MaximumRight));
            for (int pixelX = rowLeft; pixelX < rowRight; pixelX++)
            {
                double shapeCoverage = spans.Coverage(pixelX);
                if (shapeCoverage <= 0) continue;
                byte glyphCoverage = bitmap.Coverage[row * bitmap.Width + pixelX - left];
                byte coverage = (byte)Math.Clamp((int)Math.Round(glyphCoverage * shapeCoverage), 0, byte.MaxValue);
                byte alpha = (byte)((colour.A * coverage + 127) / 255);
                if (alpha != 0) Blend(pixelX, pixelY, new RgbColor(colour.R, colour.G, colour.B), alpha);
            }
        }
    }
    public IDisposable BeginControl(LogicalBounds bounds) => BeginControl(bounds, bounds);
    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) => BeginControl(bounds, clip, null);

    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip, RoundedBoxContour? roundedClip)
    {
        VerifyAccess();
        if (_insideControl) throw new InvalidOperationException("CPU drawing scopes cannot be nested.");
        int inheritedRoundedClipCount = _roundedClips.Count;
        LogicalBounds pixelClip = _viewportClip.Intersect(ToPixels(bounds).Intersect(ToPixels(clip)));
        Scope scope = _controlScope ??= new Scope(this);
        scope.SetInheritedRoundedClipCount(inheritedRoundedClipCount);
        if (roundedClip is { } contour)
            _roundedClips.Add(ToPixelContour(contour, bounds));

        _origin = bounds;
        _clip = pixelClip;
        _insideControl = true;
        return scope;
    }

    public IDisposable BeginRoundedClip(RoundedBoxContour roundedClip)
    {
        VerifyDrawing();
        _roundedClips.Add(ToPixelContour(roundedClip, _origin));
        return new RoundedScope(this);
    }

    internal void ApplySurfaceContour(RoundedBoxContour contour)
    {
        VerifyAccess();
        if (_insideControl) throw new InvalidOperationException("The surface contour must be applied after drawing scopes end.");
        _roundedClips.Add(ToPixelContour(contour, default));
        Span<byte> pixels = _pixels.Span;
        for (int y = 0; y < _height; y++)
        {
            if (!TryGetRoundedRowSpans(y, 0, _width, out RoundedRowSpans spans))
            {
                pixels.Slice(y * _stride, _width * 4).Clear();
                continue;
            }

            int left = Math.Clamp((int)Math.Floor(spans.MinimumLeft), 0, _width);
            int right = Math.Clamp((int)Math.Ceiling(spans.MaximumRight), 0, _width);
            pixels.Slice(y * _stride, left * 4).Clear();
            pixels.Slice(y * _stride + right * 4, (_width - right) * 4).Clear();
            int leftEdgeEnd = Math.Clamp((int)Math.Ceiling(spans.MaximumLeft), left, right);
            int rightEdgeStart = Math.Clamp((int)Math.Floor(spans.MinimumRight), left, right);
            if (leftEdgeEnd > rightEdgeStart)
            {
                for (int x = left; x < right; x++) ApplySurfacePixelCoverage(pixels, y, x, spans);
                continue;
            }

            for (int x = left; x < leftEdgeEnd; x++) ApplySurfacePixelCoverage(pixels, y, x, spans);
            for (int x = rightEdgeStart; x < right; x++) ApplySurfacePixelCoverage(pixels, y, x, spans);
        }
        _roundedClips.Clear();
    }

    private void ApplySurfacePixelCoverage(Span<byte> pixels, int y, int x, RoundedRowSpans spans)
    {
        double coverage = spans.Coverage(x);
        if (coverage >= 1) return;
        int index = y * _stride + x * 4;
        if (coverage <= 0)
        {
            pixels.Slice(index, 4).Clear();
            return;
        }

        pixels[index] = ScaleCoverage(pixels[index], coverage);
        pixels[index + 1] = ScaleCoverage(pixels[index + 1], coverage);
        pixels[index + 2] = ScaleCoverage(pixels[index + 2], coverage);
        pixels[index + 3] = ScaleCoverage(pixels[index + 3], coverage);
    }

    private static byte ScaleCoverage(byte value, double coverage) =>
        (byte)Math.Clamp((int)Math.Round(value * coverage), 0, byte.MaxValue);

    public void FillRectangle(LogicalBounds bounds, RgbColor colour) =>
        FillRectangle(bounds, new RgbaColor(colour.R, colour.G, colour.B, 255));

    public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        VerifyDrawing();
        Raster(ToPixels(Translate(bounds, _origin.X, _origin.Y)), colour, _clip);
    }

    private void Raster(LogicalBounds area, RgbaColor colour, LogicalBounds clip)
    {
        if (colour.A == 0) return;
        int left = Math.Max(DrawingPixelEdge.Round(area.X, 1), DrawingPixelEdge.Round(clip.X, 1));
        int top = Math.Max(DrawingPixelEdge.Round(area.Y, 1), DrawingPixelEdge.Round(clip.Y, 1));
        int right = Math.Min(DrawingPixelEdge.Round(area.Right, 1), DrawingPixelEdge.Round(clip.Right, 1));
        int bottom = Math.Min(DrawingPixelEdge.Round(area.Bottom, 1), DrawingPixelEdge.Round(clip.Bottom, 1));
        RgbColor rgb = new(colour.R, colour.G, colour.B);
        for (int y = top; y < bottom; y++)
        {
            if (_roundedClips.Count == 0)
            {
                RasterSpan(y, left, right, colour);
                continue;
            }

            if (!TryGetRoundedRowSpans(y, left, right, out RoundedRowSpans spans)) continue;
            int fullLeft = Math.Max(left, (int)Math.Ceiling(spans.MaximumLeft));
            int fullRight = Math.Min(right, (int)Math.Floor(spans.MinimumRight));
            RasterSpan(y, fullLeft, fullRight, colour);

            int edgeLeft = Math.Max(left, (int)Math.Floor(spans.MinimumLeft));
            int edgeRight = Math.Min(right, (int)Math.Ceiling(spans.MaximumRight));
            for (int x = edgeLeft; x < edgeRight; x++)
            {
                if (x >= fullLeft && x < fullRight) continue;
                byte alpha = (byte)Math.Clamp((int)Math.Round(colour.A * spans.Coverage(x)), 0, byte.MaxValue);
                if (alpha != 0) Blend(x, y, rgb, alpha);
            }
        }
    }

    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyDrawing();
        if (!double.IsFinite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!double.IsFinite(borderWidth) || borderWidth < 0) throw new ArgumentOutOfRangeException(nameof(borderWidth));

        int borderPixels = borderWidth == 0 ? 0 : Math.Max(1, DrawingPixelEdge.Round(borderWidth, _scale));
        LogicalBounds area = ToPixels(Translate(bounds, _origin.X, _origin.Y));
        double physicalRadius = radius * _scale;
        RoundedBoxContour outer = RoundedBoxContour.FromUniformRadius(area, physicalRadius);
        RoundedBoxContour inner = outer.Inset(borderPixels, borderPixels, borderPixels, borderPixels);
        int left = Math.Max(DrawingPixelEdge.Round(area.X, 1), DrawingPixelEdge.Round(_clip.X, 1));
        int top = Math.Max(DrawingPixelEdge.Round(area.Y, 1), DrawingPixelEdge.Round(_clip.Y, 1));
        int right = Math.Min(DrawingPixelEdge.Round(area.Right, 1), DrawingPixelEdge.Round(_clip.Right, 1));
        int bottom = Math.Min(DrawingPixelEdge.Round(area.Bottom, 1), DrawingPixelEdge.Round(_clip.Bottom, 1));
        int bottomEdge = DrawingPixelEdge.Round(area.Bottom, 1);

        for (int y = top; y < bottom; y++)
        {
            if (!outer.TryGetHorizontalSpan(y + 0.5, out double outerLeft, out double outerRight)) continue;
            int spanLeft = Math.Max(left, (int)Math.Ceiling(outerLeft - 0.5));
            int spanRight = Math.Min(right, (int)Math.Ceiling(outerRight - 0.5));
            if (!TryGetRoundedPixelSpan(y, spanLeft, spanRight, out spanLeft, out spanRight)) continue;

            bool isBottomBorder = bottomBorderColour is not null && borderPixels > 0 && y >= bottomEdge - borderPixels;
            if (isBottomBorder)
            {
                FillOpaqueSpan(y, spanLeft, spanRight, bottomBorderColour!.Value);
                continue;
            }

            int innerLeftPixel = spanLeft;
            int innerRightPixel = spanRight;
            if (inner.TryGetHorizontalSpan(y + 0.5, out double innerLeft, out double innerRight))
            {
                innerLeftPixel = Math.Clamp((int)Math.Ceiling(innerLeft - 0.5), spanLeft, spanRight);
                innerRightPixel = Math.Clamp((int)Math.Ceiling(innerRight - 0.5), spanLeft, spanRight);
            }
            else
            {
                innerLeftPixel = innerRightPixel = spanLeft;
            }

            if (borderColour is null)
            {
                if (background is { } fill) RasterSpan(y, spanLeft, spanRight, fill);
            }
            else if (borderColour is { } border)
            {
                FillOpaqueSpan(y, spanLeft, innerLeftPixel, border);
                FillOpaqueSpan(y, innerRightPixel, spanRight, border);
                if (background is { } fill) RasterSpan(y, innerLeftPixel, innerRightPixel, fill);
            }
        }
    }

    private void Blend(int x, int y, RgbColor colour, byte alpha)
    {
        int index = checked(y * _stride + x * 4);
        int inverse = 255 - alpha;
        Span<byte> pixels = _pixels.Span;
        pixels[index] = (byte)((colour.B * alpha + pixels[index] * inverse + 127) / 255);
        pixels[index + 1] = (byte)((colour.G * alpha + pixels[index + 1] * inverse + 127) / 255);
        pixels[index + 2] = (byte)((colour.R * alpha + pixels[index + 2] * inverse + 127) / 255);
        pixels[index + 3] = (byte)(alpha + (pixels[index + 3] * inverse + 127) / 255);
    }

    private bool TryGetRoundedPixelSpan(int y, int left, int right, out int clippedLeft, out int clippedRight)
    {
        clippedLeft = left;
        clippedRight = right;
        foreach (RoundedBoxContour contour in _roundedClips)
        {
            if (!contour.TryGetHorizontalSpan(y + 0.5, out double contourLeft, out double contourRight)) return false;
            clippedLeft = Math.Max(clippedLeft, (int)Math.Ceiling(contourLeft - 0.5));
            clippedRight = Math.Min(clippedRight, (int)Math.Ceiling(contourRight - 0.5));
            if (clippedLeft >= clippedRight) return false;
        }
        return clippedLeft < clippedRight;
    }

    private bool TryGetRoundedRowSpans(int y, double left, double right, out RoundedRowSpans spans)
    {
        double sample0 = y + 0.125;
        double sample1 = y + 0.375;
        double sample2 = y + 0.625;
        double sample3 = y + 0.875;
        bool visible0 = TryGetRoundedHorizontalSpan(sample0, left, right, out double left0, out double right0);
        bool visible1 = TryGetRoundedHorizontalSpan(sample1, left, right, out double left1, out double right1);
        bool visible2 = TryGetRoundedHorizontalSpan(sample2, left, right, out double left2, out double right2);
        bool visible3 = TryGetRoundedHorizontalSpan(sample3, left, right, out double left3, out double right3);
        if (!visible0) left0 = right0 = left;
        if (!visible1) left1 = right1 = left;
        if (!visible2) left2 = right2 = left;
        if (!visible3) left3 = right3 = left;
        spans = new(left0, right0, left1, right1, left2, right2, left3, right3);
        return visible0 || visible1 || visible2 || visible3;
    }

    private bool TryGetRoundedHorizontalSpan(double y, double left, double right, out double clippedLeft, out double clippedRight)
    {
        clippedLeft = left;
        clippedRight = right;
        foreach (RoundedBoxContour contour in _roundedClips)
        {
            if (!contour.TryGetHorizontalSpan(y, out double contourLeft, out double contourRight)) return false;
            clippedLeft = Math.Max(clippedLeft, contourLeft);
            clippedRight = Math.Min(clippedRight, contourRight);
            if (clippedLeft >= clippedRight) return false;
        }
        return clippedLeft < clippedRight;
    }

    private void RasterSpan(int y, int left, int right, RgbaColor colour)
    {
        RgbColor rgb = new(colour.R, colour.G, colour.B);
        if (colour.A == byte.MaxValue) FillOpaqueSpan(y, left, right, rgb);
        else if (colour.A != 0) BlendSpan(y, left, right, rgb, colour.A);
    }

    private void BlendSpan(int y, int left, int right, RgbColor colour, byte alpha)
    {
        for (int x = left; x < right; x++) Blend(x, y, colour, alpha);
    }

    private void FillOpaqueSpan(int y, int left, int right, RgbColor colour)
    {
        Span<byte> pixels = _pixels.Span;
        for (int x = left; x < right; x++)
        {
            int index = checked(y * _stride + x * 4);
            pixels[index] = colour.B;
            pixels[index + 1] = colour.G;
            pixels[index + 2] = colour.R;
            pixels[index + 3] = byte.MaxValue;
        }
    }

    private readonly record struct RoundedRowSpans(double Left0, double Right0, double Left1, double Right1,
        double Left2, double Right2, double Left3, double Right3)
    {
        internal double MinimumLeft => Math.Min(Math.Min(Left0, Left1), Math.Min(Left2, Left3));
        internal double MaximumLeft => Math.Max(Math.Max(Left0, Left1), Math.Max(Left2, Left3));
        internal double MinimumRight => Math.Min(Math.Min(Right0, Right1), Math.Min(Right2, Right3));
        internal double MaximumRight => Math.Max(Math.Max(Right0, Right1), Math.Max(Right2, Right3));

        internal double Coverage(int x)
        {
            double coverage = Overlap(Left0, Right0) + Overlap(Left1, Right1) +
                Overlap(Left2, Right2) + Overlap(Left3, Right3);
            return coverage / 4;

            double Overlap(double left, double right) => Math.Max(0, Math.Min(x + 1, right) - Math.Max(x, left));
        }
    }

    private void VerifyAccess()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread) throw new InvalidOperationException("CPU drawing must stay on its creating thread.");
    }

    private void VerifyDrawing()
    {
        VerifyAccess();
        if (!_insideControl) throw new InvalidOperationException("Drawing requires an active control scope.");
    }

    private static LogicalBounds Translate(LogicalBounds bounds, double x, double y) => new(bounds.X + x, bounds.Y + y, bounds.Width, bounds.Height);

    private LogicalBounds ToPixels(LogicalBounds bounds) =>
        DrawingPixelEdge.ToPixelBounds(bounds, _offsetX, _offsetY, _scale);

    private RoundedBoxContour ToPixelContour(RoundedBoxContour contour, LogicalBounds scopeBounds) =>
        DrawingPixelEdge.ToPixelContour(contour, scopeBounds, _offsetX, _offsetY, _scale);

    private sealed class Scope(CpuDrawingContext owner) : IDisposable
    {
        private int _inheritedRoundedClipCount;

        internal void SetInheritedRoundedClipCount(int count) => _inheritedRoundedClipCount = count;

        public void Dispose()
        {
            owner.VerifyDrawing();
            owner._insideControl = false;
            owner._origin = default;
            owner._roundedClips.RemoveRange(_inheritedRoundedClipCount,
                owner._roundedClips.Count - _inheritedRoundedClipCount);
        }
    }

    private sealed class RoundedScope(CpuDrawingContext owner) : IDisposable
    {
        public void Dispose() { owner.VerifyDrawing(); owner._roundedClips.RemoveAt(owner._roundedClips.Count - 1); }
    }
}
