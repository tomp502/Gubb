using Gubb.Assets;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Rendering.Text;
using Gubb.Styling;

namespace Gubb.Rendering.Gpu;

// Coordinates passed to the native surface are physical pixels. Logical edges are
// rounded independently so adjacent controls keep a shared edge at fractional DPI.
internal sealed class GpuDrawingContext : GlyphDrawingContext, IControlDrawingContext
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly IGpuSurface _surface;
    private readonly double _scale;
    private readonly double _offsetX, _offsetY;
    private readonly int _viewportWidth;
    private readonly int _viewportHeight;
    private LogicalBounds _origin;
    private LogicalBounds _clip;
    private RoundedBoxContour? _roundedClip;
    private IReadOnlyList<LogicalBounds>? _roundedClipBands;
    private bool _insideControl;

    internal GpuDrawingContext(IGpuSurface surface, HarfBuzzFreeTypeTextProvider provider, double scale,
        double offsetX, double offsetY, LogicalBounds viewport, int viewportWidth, int viewportHeight)
        : base(provider, scale)
    {
        _surface = surface ?? throw new ArgumentNullException(nameof(surface));
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetX));
        _scale = scale;
        _offsetX = offsetX;
        _offsetY = offsetY;
        _viewportWidth = viewportWidth;
        _viewportHeight = viewportHeight;
        _clip = DrawingPixelEdge.ToPixelBounds(viewport, _offsetX, _offsetY, _scale);
    }

    public bool SupportsRasterImages => true;
    public double? PixelScale => _scale;
    public LogicalBounds AlignToPixels(LogicalBounds bounds) => DrawingPixelEdge.Align(bounds, _offsetX, _offsetY, _scale);

    public IDisposable BeginControl(LogicalBounds bounds) => BeginControl(bounds, bounds);
    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) => BeginControl(bounds, clip, null);
    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip, RoundedBoxContour? roundedClip)
    {
        VerifyAccess();
        if (_insideControl) throw new InvalidOperationException("This drawing context has one flat control scope at a time.");
        _insideControl = true;
        LogicalBounds previousOrigin = _origin;
        LogicalBounds previousClip = _clip;
        RoundedBoxContour? previousRoundedClip = _roundedClip;
        IReadOnlyList<LogicalBounds>? previousRoundedClipBands = _roundedClipBands;
        _origin = bounds;
        _clip = _clip.Intersect(DrawingPixelEdge.ToPixelBounds(bounds, _offsetX, _offsetY, _scale))
            .Intersect(DrawingPixelEdge.ToPixelBounds(clip, _offsetX, _offsetY, _scale));
        _roundedClip = roundedClip is { } contour ? ToPixelContour(contour, bounds) : null;
        _roundedClipBands = null;
        return new ControlScope(this, previousOrigin, previousClip, previousRoundedClip, previousRoundedClipBands);
    }

    public IDisposable BeginRoundedClip(RoundedBoxContour roundedClip)
    {
        VerifyDrawing();
        RoundedBoxContour? previous = _roundedClip;
        IReadOnlyList<LogicalBounds>? previousBands = _roundedClipBands;
        var combined = RoundedClipIntersection.Combine(previous, previousBands,
            ToPixelContour(roundedClip, _origin), _clip);
        _roundedClip = combined.Contour;
        _roundedClipBands = combined.Bands;
        return new RoundedClipScope(this, previous, previousBands);
    }

    public void FillRectangle(LogicalBounds bounds, RgbColor colour) =>
        FillRectangle(bounds, new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue));

    public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        VerifyDrawing();
        LogicalBounds area = ToLocalPixels(bounds);
        if (IsVisible(area))
            Submit(area, colour);
    }

    public void DrawImage(DecodedRasterImage source, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(source);
        LogicalBounds area = ToLocalPixels(bounds);
        if (IsVisible(area))
            Submit(area, default, image: source);
    }

    public void DrawImage(CapturedIcon source, LogicalBounds bounds)
    {
        VerifyDrawing();
        LogicalBounds area = ToLocalPixels(bounds);
        if (!IsVisible(area)) return;
        int width = checked((int)area.Width);
        int height = checked((int)area.Height);
        Submit(area, default, image: source.Resolve(width, height));
    }

    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyDrawing();
        if (!double.IsFinite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!double.IsFinite(borderWidth) || borderWidth < 0) throw new ArgumentOutOfRangeException(nameof(borderWidth));
        LogicalBounds area = ToLocalPixels(bounds);
        if (IsVisible(area))
        {
            float edge = borderColour is null && bottomBorderColour is null ? 0 : (float)(borderWidth * _scale);
            Submit(area, background ?? default, (float)(radius * _scale), edge, borderColour,
                bottom: bottomBorderColour ?? borderColour);
        }
    }

    protected override LogicalBounds TextArea(LogicalBounds bounds)
    {
        VerifyDrawing();
        return ToLocalPixels(bounds);
    }

    protected override LogicalBounds TextClip => _clip;
    protected override void FillTextRectangle(LogicalBounds bounds, RgbaColor colour, LogicalBounds clip)
    {
        LogicalBounds pixelArea = DrawingPixelEdge.ToPixelBounds(bounds, 0, 0, 1);
        LogicalBounds pixelClip = DrawingPixelEdge.ToPixelBounds(clip, 0, 0, 1);
        if (IsVisible(pixelArea, pixelClip, _roundedClip))
            Submit(pixelArea, colour, clip: pixelClip);
    }
    protected override void DrawGlyph(GlyphBitmap bitmap, int left, int top, RgbColor colour, LogicalBounds clip)
    {
        LogicalBounds area = new(left, top, bitmap.Width, bitmap.Height);
        if (IsVisible(area, clip, _roundedClip))
            Submit(area, new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue),
                glyph: bitmap, clip: clip);
    }

    private void Submit(LogicalBounds area, RgbaColor colour, float radius = 0, float borderWidth = 0,
        RgbColor? border = null, RgbColor? bottom = null,
        GlyphBitmap? glyph = null, DecodedRasterImage? image = null, LogicalBounds? clip = null)
    {
        int sourceWidth = glyph?.Width ?? image?.Width ?? 0;
        int sourceHeight = glyph?.Height ?? image?.Height ?? 0;
        float mode = image is not null ? 2 : glyph is not null ? 1 : 0;
        if (_roundedClipBands is not { } bands)
        {
            var draw = new GpuDrawParameters(area, colour, clip ?? _clip, _roundedClip,
                _viewportWidth, _viewportHeight, radius, borderWidth, border, mode, bottom,
                sourceWidth, sourceHeight);
            _surface.Draw(in draw, glyph, image);
            return;
        }

        foreach (LogicalBounds band in bands)
        {
            LogicalBounds bandClip = (clip ?? _clip).Intersect(band);
            if (!area.Intersects(bandClip)) continue;
            var bandDraw = new GpuDrawParameters(area, colour, bandClip, null,
                _viewportWidth, _viewportHeight, radius, borderWidth, border, mode, bottom,
                sourceWidth, sourceHeight);
            _surface.Draw(in bandDraw, glyph, image);
        }
    }

    private LogicalBounds ToLocalPixels(LogicalBounds bounds) => DrawingPixelEdge.ToPixelBounds(new LogicalBounds(
        _origin.X + bounds.X, _origin.Y + bounds.Y, bounds.Width, bounds.Height), _offsetX, _offsetY, _scale);

    private RoundedBoxContour ToPixelContour(RoundedBoxContour contour, LogicalBounds scopeBounds) =>
        DrawingPixelEdge.ToPixelContour(contour, scopeBounds, _offsetX, _offsetY, _scale);

    private bool IsVisible(LogicalBounds area) => IsVisible(area, _clip, _roundedClip);

    private bool IsVisible(LogicalBounds area, LogicalBounds clip, RoundedBoxContour? roundedClip)
    {
        if (_roundedClipBands is { Count: 0 }) return false;

        if (roundedClip is { } contour)
            clip = clip.Intersect(contour.Bounds);
        return area.Intersects(clip);
    }

    private void VerifyAccess()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("The GPU drawing context is UI-thread-only.");
    }

    private void VerifyDrawing()
    {
        VerifyAccess();
        if (!_insideControl) throw new InvalidOperationException("Drawing requires an active control scope.");
    }

    private sealed class ControlScope(GpuDrawingContext owner, LogicalBounds origin,
        LogicalBounds clip, RoundedBoxContour? roundedClip, IReadOnlyList<LogicalBounds>? roundedClipBands) : IDisposable
    {
        public void Dispose()
        {
            owner.VerifyDrawing();
            owner._origin = origin;
            owner._clip = clip;
            owner._roundedClip = roundedClip;
            owner._roundedClipBands = roundedClipBands;
            owner._insideControl = false;
        }
    }

    private sealed class RoundedClipScope(GpuDrawingContext owner, RoundedBoxContour? previous,
        IReadOnlyList<LogicalBounds>? previousBands) : IDisposable
    {
        public void Dispose()
        {
            owner.VerifyDrawing();
            owner._roundedClip = previous;
            owner._roundedClipBands = previousBands;
        }
    }
}
