using System.Numerics;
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
    private const float LinearGradientMode = 3;
    private const float RadialGradientMode = 4;
    private const float RoundedLinearGradientMode = 5;
    private const float RoundedRadialGradientMode = 6;
    private const int MaximumTransformLayerEdge = 4096;
    private const long MaximumTransformLayerPixels = 16 * 1024 * 1024;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly IGpuSurface _surface;
    private readonly double _scale;
    private double _offsetX, _offsetY;
    private int _targetWidth;
    private int _targetHeight;
    private int _targetOriginX;
    private int _targetOriginY;
    private IGpuLayer? _target;
    private LogicalBounds _origin;
    private LogicalBounds _clip;
    private RoundedBoxContour? _roundedClip;
    private IReadOnlyList<LogicalBounds>? _roundedClipBands;
    private ControlScope? _controlScope;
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
        _targetWidth = viewportWidth;
        _targetHeight = viewportHeight;
        _clip = DrawingPixelEdge.ToPixelBounds(viewport, _offsetX, _offsetY, _scale);
    }

    public bool SupportsRasterImages => true;
    public bool SupportsAntialiasedRoundedBoxes => true;
    public double? PixelScale => _scale;
    public LogicalBounds AlignToPixels(LogicalBounds bounds) => DrawingPixelEdge.Align(bounds, _offsetX, _offsetY, _scale);

    public LogicalBounds GetVisiblePixelBounds(LogicalBounds bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        LogicalBounds pixels = ToLocalPixels(bounds).Intersect(_clip);
        if (pixels.Width <= 0 || pixels.Height <= 0)
            return new LogicalBounds(bounds.X, bounds.Y, 0, 0);

        return new LogicalBounds(pixels.X / _scale - _offsetX - _origin.X,
            pixels.Y / _scale - _offsetY - _origin.Y,
            pixels.Width / _scale, pixels.Height / _scale);
    }

    public IDisposable BeginControl(LogicalBounds bounds) => BeginControl(bounds, bounds);
    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) => BeginControl(bounds, clip, null);
    public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip, RoundedBoxContour? roundedClip)
    {
        VerifyAccess();
        if (_insideControl) throw new InvalidOperationException("This drawing context has one flat control scope at a time.");
        LogicalBounds nextClip = _clip.Intersect(DrawingPixelEdge.ToPixelBounds(bounds, _offsetX, _offsetY, _scale))
            .Intersect(DrawingPixelEdge.ToPixelBounds(clip, _offsetX, _offsetY, _scale));
        RoundedBoxContour? nextRoundedClip = roundedClip is { } contour ? ToPixelContour(contour, bounds) : null;

        ControlScope scope = _controlScope ??= new ControlScope(this);
        scope.Save(_clip);
        _origin = bounds;
        _clip = nextClip;
        _roundedClip = nextRoundedClip;
        _roundedClipBands = null;
        _insideControl = true;
        return scope;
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

    public void DrawOpacityGroup(LogicalBounds bounds, double opacity, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Opacity groups must wrap complete control replays.");
        if (!double.IsFinite(opacity) || opacity < 0 || opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(opacity));
        if (opacity == 0) return;
        if (opacity == 1)
        {
            replay();
            return;
        }

        LogicalBounds area = ToLocalPixels(bounds).Intersect(_clip);
        if (area.Width <= 0 || area.Height <= 0) return;

        LayerRegion region = CreateRegion(area);
        IGpuLayer source = _surface.CreateLayer(region.Width, region.Height);
        ReplayToLayer(source, region, replay);
        DrawComposite(source, null, null, region, opacity, null);
    }

    public void DrawClippedGroup(LogicalBounds bounds, ShapeContour contour, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(contour);
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Clipped groups must wrap complete control replays.");

        LogicalBounds area = ToLocalPixels(bounds).Intersect(_clip);
        if (area.Width <= 0 || area.Height <= 0) return;

        ShapeContour pixelContour = contour.Map(_scale, _scale,
            _offsetX * _scale, _offsetY * _scale);
        LayerRegion region = CreateRegion(area);
        ReadOnlyMemory<byte> coverageMask = pixelContour.GetCoverageMask(
            region.X, region.Y, region.Width, region.Height);
        if (coverageMask.Span.IndexOfAnyExcept((byte)0) < 0) return;
        IGpuLayer source = _surface.CreateLayer(region.Width, region.Height);
        ReplayToLayer(source, region, replay);
        DrawComposite(source, null, null, region, 1, null, coverageMask: coverageMask);
    }

    public void DrawBlurGroup(BlurGroup group, Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Blur groups must wrap complete control replays.");
        ValidateBlurGroup(group);
        if (group.Opacity == 0) return;
        if (group.Opacity == 1 && group.FilterX == 0 && group.FilterY == 0 &&
            group.BackdropX == 0 && group.BackdropY == 0)
        {
            replay(this);
            return;
        }

        LogicalBounds area = ToLocalPixels(group.Bounds.Intersect(group.Clip)).Intersect(_clip);
        if (area.Width <= 0 || area.Height <= 0) return;

        LayerRegion region = CreateRegion(area);
        LayerRegion sourceRegion = region;
        if ((group.FilterX > 0 || group.FilterY > 0) && group.BackdropX == 0 && group.BackdropY == 0 &&
            group.SourceBounds is { } sourceBounds)
            sourceRegion = CreateRegion(ToLocalPixels(sourceBounds));
        if (sourceRegion.Width <= 0 || sourceRegion.Height <= 0) return;
        IGpuLayer source = _surface.CreateLayer(sourceRegion.Width, sourceRegion.Height);
        ReplayToLayer(source, sourceRegion, () => replay(this));

        if (group.FilterX > 0 || group.FilterY > 0)
            source = BlurLayer(source, sourceRegion, group.FilterX, group.FilterY,
                mirror: false, default);

        if (sourceRegion != region && group.BackdropX == 0 && group.BackdropY == 0)
        {
            DrawComposite(source, null, null, sourceRegion, group.Opacity, null, clipOverride: area);
            return;
        }

        IGpuLayer? backdrop = null;
        IGpuLayer? original = null;
        LogicalBounds? panelLocal = null;
        LogicalBounds replacementClip = area;
        if (group.BackdropClip is { } backdropClip)
            replacementClip = ToLocalPixels(backdropClip).Intersect(area);
        LogicalBounds panelBounds = ToLocalPixels(group.Panel.Bounds).Intersect(area).Intersect(replacementClip);
        if ((group.BackdropX > 0 || group.BackdropY > 0) &&
            panelBounds.Width > 0 && panelBounds.Height > 0)
        {
            original = _surface.CreateLayer(region.Width, region.Height);
            _surface.CopyTarget(original, region.X - _targetOriginX, region.Y - _targetOriginY);
            panelLocal = Offset(panelBounds, -region.X, -region.Y);
            backdrop = BlurLayer(original, region, group.BackdropX, group.BackdropY,
                mirror: true, panelLocal.Value);
        }

        DrawComposite(source, null, null, region, group.Opacity, null);
        if (backdrop is not null && original is not null)
        {
            RoundedBoxContour roundedPanel = ToPixelContour(group.Panel, default);
            DrawComposite(source, original, backdrop, region, group.Opacity, roundedPanel, panelLocal,
                replacementClip);
        }
    }

    public void DrawTransformed(LogicalBounds sourceInk, DisplayTransform transform, LogicalBounds hostClip,
        Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Transformed drawing must wrap complete control replays.");
        if (!transform.IsInvertible || !double.IsFinite(transform.TranslateX) || !double.IsFinite(transform.TranslateY))
            return;
        if (sourceInk.Width <= 0 || sourceInk.Height <= 0) return;
        if (transform.IsIdentity)
        {
            replay(this);
            return;
        }
        if (transform.ScaleX == 1 && transform.ScaleY == 1)
        {
            ReplayTranslated(hostClip, transform.TranslateX, transform.TranslateY, replay);
            return;
        }

        LogicalBounds visibleHost = hostClip.Intersect(ToLogicalBounds(_clip));
        LogicalBounds sourceBounds = transform.InverseMap(visibleHost).Intersect(sourceInk);
        if (sourceBounds.Width <= 0 || sourceBounds.Height <= 0) return;

        LogicalBounds sourcePixels = DrawingPixelEdge.ToPixelBoundsOutwards(sourceBounds, _offsetX, _offsetY, _scale);
        LayerRegion sourceRegion = CreateRegion(sourcePixels);
        if (sourceRegion.Width <= 0 || sourceRegion.Height <= 0) return;
        CheckTransformRegionSize(sourceRegion);

        LogicalBounds croppedSource = ToLogicalBounds(new LogicalBounds(sourceRegion.X, sourceRegion.Y,
            sourceRegion.Width, sourceRegion.Height));

        LogicalBounds projected = transform.Map(sourceBounds).Intersect(hostClip)
            .Intersect(ToLogicalBounds(_clip));
        if (projected.Width <= 0 || projected.Height <= 0) return;
        LogicalBounds outputClip = DrawingPixelEdge.ToPixelBounds(projected, _offsetX, _offsetY, _scale);
        if (outputClip.Width <= 0 || outputClip.Height <= 0) return;

        IGpuLayer source = _surface.CreateLayer(sourceRegion.Width, sourceRegion.Height);
        ReplayToLayer(source, sourceRegion, () => replay(this));

        (double startX, double startY) = transform.Map(croppedSource.X, croppedSource.Y);
        (double endX, double endY) = transform.Map(croppedSource.Right, croppedSource.Bottom);
        Vector4 transformedBounds = new(
            (float)DrawingPixelEdge.Round(_offsetX + startX, _scale),
            (float)DrawingPixelEdge.Round(_offsetY + startY, _scale),
            (float)(DrawingPixelEdge.Round(_offsetX + endX, _scale) - DrawingPixelEdge.Round(_offsetX + startX, _scale)),
            (float)(DrawingPixelEdge.Round(_offsetY + endY, _scale) - DrawingPixelEdge.Round(_offsetY + startY, _scale)));
        var pass = new GpuLayerPass(Offset(transformedBounds, -_targetOriginX, -_targetOriginY),
            ToVector(Offset(outputClip, -_targetOriginX, -_targetOriginY)), new Vector4(0, 0, -1, -1),
            Vector4.Zero, Vector4.Zero,
            new Vector4(_targetWidth, _targetHeight, sourceRegion.Width, sourceRegion.Height),
            new Vector4(0, 1, 0, 0), Vector4.Zero);
        _surface.DrawLayer(in pass, source);
    }

    private void ReplayTranslated(LogicalBounds hostClip, double translateX, double translateY,
        Action<IControlDrawingContext> replay)
    {
        double previousOffsetX = _offsetX;
        double previousOffsetY = _offsetY;
        LogicalBounds previousClip = _clip;
        _clip = _clip.Intersect(DrawingPixelEdge.ToPixelBounds(hostClip, previousOffsetX, previousOffsetY, _scale));
        _offsetX += translateX;
        _offsetY += translateY;
        try
        {
            replay(this);
        }
        finally
        {
            _offsetX = previousOffsetX;
            _offsetY = previousOffsetY;
            _clip = previousClip;
        }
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

    public void DrawPath(IRasterPath path, double offsetX, double offsetY, DrawingTransform? transform = null)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(path);
        path.Rasterize(_offsetX + _origin.X + offsetX, _offsetY + _origin.Y + offsetY,
            _scale, _clip,
            (image, left, top) =>
            {
                var area = new LogicalBounds(left, top, image.Width, image.Height);
                if (IsVisible(area)) Submit(area, default, image: image);
            }, transform);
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

    public bool TryDrawGradient(LogicalBounds visibleBounds, CssGradient gradient, in GradientGeometry geometry,
        RoundedBoxContour? roundedContour = null)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(gradient);
        LogicalBounds area = ToLocalPixels(visibleBounds);
        if (!IsVisible(area)) return true;

        if (!GpuGradient.TryCreate(visibleBounds, gradient, in geometry, _scale, out GpuGradient paint,
                roundedContour, _roundedClip is not null || _roundedClipBands is not null))
            return false;

        Submit(area, default, gradient: in paint);
        return true;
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
    protected override void DrawGlyph(GlyphBitmap bitmap, int left, int top, RgbaColor colour, LogicalBounds clip)
    {
        LogicalBounds area = new(left, top, bitmap.Width, bitmap.Height);
        if (IsVisible(area, clip, _roundedClip))
            Submit(area, colour, glyph: bitmap, clip: clip);
    }

    private void Submit(LogicalBounds area, RgbaColor colour, float radius = 0, float borderWidth = 0,
        RgbColor? border = null, RgbColor? bottom = null,
        GlyphBitmap? glyph = null, DecodedRasterImage? image = null, LogicalBounds? clip = null,
        in GpuGradient gradient = default)
    {
        int sourceWidth = glyph?.Width ?? image?.Width ?? 0;
        int sourceHeight = glyph?.Height ?? image?.Height ?? 0;
        float mode = 0;
        if (gradient.IsRounded)
            mode = gradient.IsRadial ? RoundedRadialGradientMode : RoundedLinearGradientMode;
        else if (gradient.StopCount > 0)
            mode = gradient.IsRadial ? RadialGradientMode : LinearGradientMode;
        else if (image is not null)
            mode = 2;
        else if (glyph is not null)
            mode = 1;

        LogicalBounds targetArea = Offset(area, -_targetOriginX, -_targetOriginY);
        LogicalBounds targetClip = Offset(clip ?? _clip, -_targetOriginX, -_targetOriginY);
        RoundedBoxContour? targetRoundedClip = _roundedClip is { } rounded
            ? Offset(rounded, -_targetOriginX, -_targetOriginY) : null;
        if (_roundedClipBands is not { } bands)
        {
            var draw = new GpuDrawParameters(targetArea, colour, targetClip, targetRoundedClip,
                _targetWidth, _targetHeight, radius, borderWidth, border, mode, bottom,
                sourceWidth, sourceHeight, in gradient);
            _surface.Draw(in draw, glyph, image);
            return;
        }

        foreach (LogicalBounds band in bands)
        {
            LogicalBounds bandClip = (clip ?? _clip).Intersect(band);
            if (!area.Intersects(bandClip)) continue;
            var bandDraw = new GpuDrawParameters(targetArea, colour,
                Offset(bandClip, -_targetOriginX, -_targetOriginY), null,
                _targetWidth, _targetHeight, radius, borderWidth, border, mode, bottom,
                sourceWidth, sourceHeight, in gradient);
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

    private static void ValidateBlurGroup(BlurGroup group)
    {
        if (!double.IsFinite(group.FilterX) || group.FilterX < 0 || !double.IsFinite(group.FilterY) || group.FilterY < 0 ||
            !double.IsFinite(group.BackdropX) || group.BackdropX < 0 || !double.IsFinite(group.BackdropY) || group.BackdropY < 0 ||
            !double.IsFinite(group.Opacity) || group.Opacity is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(group));
    }

    private LayerRegion CreateRegion(LogicalBounds bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return default;
        int left = checked((int)bounds.X);
        int top = checked((int)bounds.Y);
        int right = checked((int)bounds.Right);
        int bottom = checked((int)bounds.Bottom);
        return new LayerRegion(left, top, checked(right - left), checked(bottom - top));
    }

    private static void CheckTransformRegionSize(LayerRegion region)
    {
        if (region.Width > MaximumTransformLayerEdge || region.Height > MaximumTransformLayerEdge ||
            (long)region.Width * region.Height > MaximumTransformLayerPixels)
            throw new InvalidOperationException("The visible transformed source exceeds the bounded GPU layer size.");
    }

    private void ReplayToLayer(IGpuLayer layer, LayerRegion region, Action replay)
    {
        IGpuLayer? previousTarget = _target;
        int previousOriginX = _targetOriginX;
        int previousOriginY = _targetOriginY;
        int previousWidth = _targetWidth;
        int previousHeight = _targetHeight;
        LogicalBounds previousClip = _clip;
        _surface.SetTarget(layer, clear: true);
        _target = layer;
        _targetOriginX = region.X;
        _targetOriginY = region.Y;
        _targetWidth = region.Width;
        _targetHeight = region.Height;
        _clip = new LogicalBounds(region.X, region.Y, region.Width, region.Height);
        try
        {
            replay();
        }
        finally
        {
            _surface.SetTarget(previousTarget, clear: false);
            _target = previousTarget;
            _targetOriginX = previousOriginX;
            _targetOriginY = previousOriginY;
            _targetWidth = previousWidth;
            _targetHeight = previousHeight;
            _clip = previousClip;
        }
    }

    private IGpuLayer BlurLayer(IGpuLayer source, LayerRegion region,
        double sigmaX, double sigmaY, bool mirror, LogicalBounds mirrorBounds)
    {
        IGpuLayer current = source;
        if (sigmaX > 0)
            current = BlurAxis(current, region, horizontal: true, sigmaX, mirror, mirrorBounds);
        if (sigmaY > 0)
            current = BlurAxis(current, region, horizontal: false, sigmaY, mirror, mirrorBounds);
        return current;
    }

    private IGpuLayer BlurAxis(IGpuLayer source, LayerRegion region, bool horizontal, double sigma,
        bool mirror, LogicalBounds mirrorBounds)
    {
        IGpuLayer destination = _surface.CreateLayer(region.Width, region.Height);
        _surface.SetTarget(destination, clear: true);
        try
        {
            var bounds = new Vector4(0, 0, region.Width, region.Height);
            float shaderSigma = (float)Math.Min(sigma * _scale, 1e20);
            var pass = new GpuLayerPass(bounds, bounds, new Vector4(0, 0, -1, -1),
                Vector4.Zero, Vector4.Zero,
                new Vector4(region.Width, region.Height, region.Width, region.Height),
                new Vector4(horizontal ? 1 : 2, 1, shaderSigma, mirror ? 1 : 0),
                mirror ? ToVector(mirrorBounds) : Vector4.Zero);
            _surface.DrawLayer(in pass, source);
        }
        finally
        {
            _surface.SetTarget(_target, clear: false);
        }
        return destination;
    }

    private void DrawComposite(IGpuLayer source, IGpuLayer? original, IGpuLayer? backdrop,
        LayerRegion region, double opacity, RoundedBoxContour? roundedClip,
        LogicalBounds? mirrorBoundsSource = null, LogicalBounds? clipOverride = null,
        ReadOnlyMemory<byte>? coverageMask = null)
    {
        LogicalBounds bounds = new(region.X, region.Y, region.Width, region.Height);
        LogicalBounds clip = _clip.Intersect(clipOverride ?? bounds);
        Vector4 mirrorBounds = mirrorBoundsSource is { } sourceBounds ? ToVector(sourceBounds) : Vector4.Zero;
        Vector4 roundedBounds = roundedClip is { } value
            ? ToVector(Offset(value.Bounds, -_targetOriginX, -_targetOriginY))
            : new Vector4(0, 0, -1, -1);
        Vector4 clipTop = roundedClip is { } top
            ? new Vector4((float)top.TopLeft.Horizontal, (float)top.TopLeft.Vertical,
                (float)top.TopRight.Horizontal, (float)top.TopRight.Vertical)
            : Vector4.Zero;
        Vector4 clipBottom = roundedClip is { } bottom
            ? new Vector4((float)bottom.BottomRight.Horizontal, (float)bottom.BottomRight.Vertical,
                (float)bottom.BottomLeft.Horizontal, (float)bottom.BottomLeft.Vertical)
            : Vector4.Zero;
        var pass = new GpuLayerPass(ToVector(Offset(bounds, -_targetOriginX, -_targetOriginY)),
            ToVector(Offset(clip, -_targetOriginX, -_targetOriginY)), roundedBounds, clipTop, clipBottom,
            new Vector4(_targetWidth, _targetHeight, region.Width, region.Height),
            new Vector4(backdrop is null ? 0 : 3, (float)opacity, coverageMask is null ? 0 : 1, 0), mirrorBounds);
        _surface.DrawLayer(in pass, source, original, backdrop, coverageMask);
    }

    private static LogicalBounds Offset(LogicalBounds bounds, double x, double y) =>
        new(bounds.X + x, bounds.Y + y, bounds.Width, bounds.Height);

    private static RoundedBoxContour Offset(RoundedBoxContour contour, double x, double y) =>
        contour with { Bounds = Offset(contour.Bounds, x, y) };

    private static Vector4 ToVector(LogicalBounds bounds) =>
        new((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height);

    private static Vector4 Offset(Vector4 bounds, float x, float y) =>
        new(bounds.X + x, bounds.Y + y, bounds.Z, bounds.W);

    private static LogicalBounds ToLogicalBounds(LogicalBounds pixels, double scale, double offsetX, double offsetY) =>
        new(pixels.X / scale - offsetX, pixels.Y / scale - offsetY,
            pixels.Width / scale, pixels.Height / scale);

    private LogicalBounds ToLogicalBounds(LogicalBounds pixels) =>
        ToLogicalBounds(pixels, _scale, _offsetX, _offsetY);

    private readonly record struct LayerRegion(int X, int Y, int Width, int Height);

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

    private sealed class ControlScope(GpuDrawingContext owner) : IDisposable
    {
        private LogicalBounds _clip;

        internal void Save(LogicalBounds clip) => _clip = clip;

        public void Dispose()
        {
            owner.VerifyDrawing();
            owner._origin = default;
            owner._clip = _clip;
            owner._roundedClip = null;
            owner._roundedClipBands = null;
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
