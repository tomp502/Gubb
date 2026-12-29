using Gubb.Assets;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal static class BoxShadowPainter
{
    private const int TileSize = 256;
    private const int MaximumVerticalSamples = 128;
    private static readonly double TruncatedNormalRange = NormalCdf(3) - NormalCdf(-3);
    [ThreadStatic] private static DecodedRasterImageCache<RasterKey>? _rasterCache;
    private readonly record struct WeightedSpan(double Left, double Right, double Weight);
    private readonly record struct RasterKey(BoxShadow Shadow, double Scale, RoundedBoxContour CoverageContour,
        int X, int Y, int Width, int Height);

    internal static bool TryGetSingleHardInset(BoxShadowList? shadows, out BoxShadow shadow)
    {
        if (shadows is { Count: 1 } && shadows[0] is
            { Inset: true, OffsetX: 0, OffsetY: 0, Blur: 0, Spread: > 0, Colour.A: byte.MaxValue } single)
        {
            shadow = single;
            return true;
        }

        shadow = default;
        return false;
    }

    internal static LogicalBounds InkBounds(LogicalBounds bounds, CapturedBoxDecoration? decoration)
        => InkBounds(bounds, decoration?.Shadow);

    internal static LogicalBounds InkBounds(LogicalBounds bounds, BoxShadowList? shadows)
    {
        if (shadows is null) return bounds;
        double left = 0;
        double top = 0;
        double right = 0;
        double bottom = 0;
        foreach (BoxShadow shadow in shadows)
        {
            if (shadow.Inset) continue;
            LogicalBounds shadowBounds = InkBounds(bounds, shadow);
            left = Math.Min(left, shadowBounds.X - bounds.X);
            top = Math.Min(top, shadowBounds.Y - bounds.Y);
            right = Math.Max(right, shadowBounds.Right - bounds.Right);
            bottom = Math.Max(bottom, shadowBounds.Bottom - bounds.Bottom);
        }
        if (left == 0 && top == 0 && right == 0 && bottom == 0) return bounds;
        double x = bounds.X + left;
        double y = bounds.Y + top;
        double width = bounds.Width + right - left;
        double height = bounds.Height + bottom - top;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) ||
            !double.IsFinite(x + width) || !double.IsFinite(y + height) || width < 0 || height < 0) return bounds;
        return new LogicalBounds(x, y,
            width, height);
    }

    internal static LogicalBounds InkBounds(LogicalBounds bounds, BoxShadowList? shadows, bool inset) =>
        inset || shadows is null ? bounds : InkBounds(bounds, shadows);

    private static LogicalBounds InkBounds(LogicalBounds bounds, BoxShadow shadow)
    {
        if (shadow.Inset) return bounds;
        double blurSupport = shadow.Blur * 1.5;
        double left = shadow.OffsetX - shadow.Spread - blurSupport;
        double top = shadow.OffsetY - shadow.Spread - blurSupport;
        double right = shadow.OffsetX + shadow.Spread + blurSupport;
        double bottom = shadow.OffsetY + shadow.Spread + blurSupport;
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) ||
            !double.IsFinite(bottom) || !double.IsFinite(bounds.Right) || !double.IsFinite(bounds.Bottom)) return bounds;
        double x = bounds.X + Math.Min(0, left);
        double y = bounds.Y + Math.Min(0, top);
        double width = bounds.Width + Math.Max(0, right) - Math.Min(0, left);
        double height = bounds.Height + Math.Max(0, bottom) - Math.Min(0, top);
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) ||
            !double.IsFinite(x + width) || !double.IsFinite(y + height) || width < 0 || height < 0) return bounds;
        return new LogicalBounds(x, y, width, height);
    }

    internal static void Draw(IControlDrawingContext context, LogicalBounds bounds,
        CapturedBoxDecoration decoration, LogicalBounds clip, bool inset,
        double outputOriginX = 0, double outputOriginY = 0)
    {
        if (decoration.Shadow is not { } shadows) return;
        RoundedBoxContour border = CreateBorderContour(bounds, decoration);
        RoundedBoxContour padding = border.Inset(decoration.Left.Width, decoration.Top.Width,
            decoration.Right.Width, decoration.Bottom.Width);
        DrawLayers(context, border, padding, clip, shadows, inset, outputOriginX, outputOriginY);
    }

    internal static void DrawInsets(IControlDrawingContext context, RoundedBoxContour contour, BoxShadowList shadows)
    {
        ArgumentNullException.ThrowIfNull(shadows);
        LogicalBounds clip = context.GetVisiblePixelBounds(contour.Bounds);
        DrawLayers(context, contour, contour, clip, shadows, inset: true,
            outputOriginX: 0, outputOriginY: 0);
    }

    private static void DrawLayers(IControlDrawingContext context, RoundedBoxContour border,
        RoundedBoxContour padding, LogicalBounds clip, BoxShadowList shadows, bool inset,
        double outputOriginX, double outputOriginY)
    {
        for (int index = shadows.Count - 1; index >= 0; index--)
        {
            BoxShadow shadow = shadows[index];
            if (shadow.Inset != inset) continue;
            DrawLayer(context, border, padding, clip, shadow, outputOriginX, outputOriginY);
        }
    }

    private static void DrawLayer(IControlDrawingContext context, RoundedBoxContour border,
        RoundedBoxContour padding, LogicalBounds clip, BoxShadow shadow,
        double outputOriginX, double outputOriginY)
    {
        if (shadow.Inset && shadow.OffsetX == 0 && shadow.OffsetY == 0 && shadow.Blur == 0 && shadow.Spread == 0) return;
        if (shadow.Colour.A == 0) return;
        if (!double.IsFinite(shadow.Blur * 1.5)) return;

        double scale = context.PixelScale.GetValueOrDefault(1);
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        RoundedBoxContour unshiftedSource = shadow.Inset
            ? (shadow.Spread >= 0
                ? padding.Inset(shadow.Spread, shadow.Spread, shadow.Spread, shadow.Spread)
                : Expand(padding, -shadow.Spread))
            : Expand(border, shadow.Spread);
        double sourceX = unshiftedSource.Bounds.X + shadow.OffsetX;
        double sourceY = unshiftedSource.Bounds.Y + shadow.OffsetY;
        if (!double.IsFinite(sourceX) || !double.IsFinite(sourceY) ||
            !double.IsFinite(sourceX + unshiftedSource.Bounds.Width) ||
            !double.IsFinite(sourceY + unshiftedSource.Bounds.Height)) return;
        RoundedBoxContour source = unshiftedSource.Translate(shadow.OffsetX, shadow.OffsetY);
        LogicalBounds support = shadow.Inset ? padding.Bounds : InkBounds(border.Bounds, shadow);
        LogicalBounds visible = support.Intersect(clip);
        if (visible.Width <= 0 || visible.Height <= 0) return;
        if (!TryPixelFloor(visible.X * scale, out int firstX) || !TryPixelFloor(visible.Y * scale, out int firstY) ||
            !TryPixelCeiling(visible.Right * scale, out int endX) || !TryPixelCeiling(visible.Bottom * scale, out int endY) ||
            endX <= firstX || endY <= firstY) return;

        double sigma = shadow.Blur / 2;
        bool cacheable = (long)endX - firstX <= TileSize && (long)endY - firstY <= TileSize;
        RoundedBoxContour coverageContour = shadow.Inset ? padding : border;
        for (long tileY = firstY; tileY < endY; tileY += TileSize)
        for (long tileX = firstX; tileX < endX; tileX += TileSize)
        {
            int x = (int)tileX;
            int y = (int)tileY;
            int width = (int)Math.Min(TileSize, (long)endX - tileX);
            int height = (int)Math.Min(TileSize, (long)endY - tileY);
            LogicalBounds destination = new(x / scale - outputOriginX, y / scale - outputOriginY,
                width / scale, height / scale);
            RasterKey key = default;
            DecodedRasterImageCache<RasterKey>? cache = null;
            if (cacheable)
            {
                key = new RasterKey(shadow, scale, coverageContour, x, y, width, height);
                cache = _rasterCache ??= new DecodedRasterImageCache<RasterKey>();
                if (cache.TryGet(key, out DecodedRasterImage cachedImage))
                {
                    context.DrawImage(cachedImage, destination);
                    continue;
                }
            }

            byte[] pixels = new byte[checked(width * height * 4)];
            var rowSpans = new WeightedSpan[MaximumVerticalSamples];
            bool hasInk = false;
            for (int row = 0; row < height; row++)
            {
                double sampleY = (y + row + 0.5) / scale;
                int spanCount = BuildWeightedSpans(source, sampleY, sigma, scale, rowSpans);
                for (int column = 0; column < width; column++)
                {
                    double sampleX = (x + column + 0.5) / scale;
                    bool insidePadding = shadow.Inset && IsInside(padding, sampleX, sampleY);
                    bool insideBorder = !shadow.Inset && IsInside(border, sampleX, sampleY);
                    if (shadow.Inset && !insidePadding || !shadow.Inset && insideBorder) continue;
                    double coverage;
                    if (sigma <= 0)
                    {
                        coverage = SharpCoverage(source, border, padding, shadow.Inset,
                            (x + column) / scale, (y + row) / scale, scale);
                    }
                    else
                    {
                        double blurred = GaussianCoverage(rowSpans, spanCount, sampleX, sigma);
                        coverage = shadow.Inset ? 1 - blurred : blurred;
                    }
                    byte alpha = (byte)Math.Clamp(Math.Round(shadow.Colour.A * coverage), 0, 255);
                    if (alpha == 0) continue;
                    int pixel = (row * width + column) * 4;
                    pixels[pixel] = shadow.Colour.R;
                    pixels[pixel + 1] = shadow.Colour.G;
                    pixels[pixel + 2] = shadow.Colour.B;
                    pixels[pixel + 3] = alpha;
                    hasInk = true;
                }
            }
            if (!hasInk) continue;
            var image = DecodedRasterImage.TakeOwnership(width, height, pixels);
            cache?.Add(key, image);
            context.DrawImage(image, destination);
        }
    }

    private static RoundedBoxContour CreateBorderContour(LogicalBounds bounds, CapturedBoxDecoration decoration)
    {
        return RoundedBoxPainter.CreateOuterContour(bounds, decoration.Radii, decoration.RoundedCorners);
    }

    private static RoundedBoxContour Expand(RoundedBoxContour contour, double spread)
    {
        double width = contour.Bounds.Width + 2 * spread;
        double height = contour.Bounds.Height + 2 * spread;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return contour with { Bounds = new LogicalBounds(contour.Bounds.X, contour.Bounds.Y, 0, 0) };
        double x = contour.Bounds.X - spread;
        double y = contour.Bounds.Y - spread;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(x + width) || !double.IsFinite(y + height))
            return contour with { Bounds = new LogicalBounds(contour.Bounds.X, contour.Bounds.Y, 0, 0) };
        return new RoundedBoxContour(new LogicalBounds(x, y, width, height),
            ExpandCorner(contour.TopLeft, spread), ExpandCorner(contour.TopRight, spread),
            ExpandCorner(contour.BottomRight, spread), ExpandCorner(contour.BottomLeft, spread)).NormaliseOverlaps();
    }

    private static RoundedCornerRadii ExpandCorner(RoundedCornerRadii corner, double spread) => new(
        SpreadRadius(corner.Horizontal, spread), SpreadRadius(corner.Vertical, spread));

    private static double SpreadRadius(double radius, double signedSpread)
    {
        if (radius == 0 || signedSpread == 0) return radius;
        if (signedSpread < 0) return Math.Max(0, radius + signedSpread);
        double spread = Math.Abs(signedSpread);
        if (radius >= spread) return Math.Max(0, radius + signedSpread);
        double ratio = radius / spread;
        double adjustedSpread = signedSpread * (1 + Math.Pow(ratio - 1, 3));
        return Math.Max(0, radius + adjustedSpread);
    }

    private static int BuildWeightedSpans(RoundedBoxContour contour, double y, double sigma,
        double scale, WeightedSpan[] spans)
    {
        if (contour.Bounds.Width <= 0 || contour.Bounds.Height <= 0) return 0;
        if (sigma <= 0)
        {
            if (!contour.TryGetHorizontalSpan(y, out double directLeft, out double directRight)) return 0;
            spans[0] = new WeightedSpan(directLeft, directRight, 1);
            return 1;
        }
        double support = sigma * 3;
        double start = Math.Max(contour.Bounds.Y, y - support);
        double end = Math.Min(contour.Bounds.Bottom, y + support);
        if (end <= start) return 0;
        if (!contour.IsRounded)
        {
            if (!contour.TryGetHorizontalSpan((start + end) / 2, out double left, out double right)) return 0;
            spans[0] = new WeightedSpan(left, right, TruncatedNormalCdf((end - y) / sigma) -
                TruncatedNormalCdf((start - y) / sigma));
            return 1;
        }
        double sampleStep = Math.Min(1 / scale, sigma / 4);
        double requested = Math.Ceiling((end - start) / sampleStep);
        int sampleCount = !double.IsFinite(requested) || requested >= MaximumVerticalSamples
            ? MaximumVerticalSamples : Math.Max(1, (int)requested);
        double step = (end - start) / sampleCount;
        int count = 0;
        for (int sample = 0; sample < sampleCount; sample++)
        {
            double stripTop = start + sample * step;
            double stripBottom = stripTop + step;
            double rowY = (stripTop + stripBottom) / 2;
            double verticalWeight = TruncatedNormalCdf((stripBottom - y) / sigma) -
                TruncatedNormalCdf((stripTop - y) / sigma);
            if (verticalWeight <= 0 || !contour.TryGetHorizontalSpan(rowY, out double left, out double right)) continue;
            if (count > 0 && spans[count - 1].Left == left && spans[count - 1].Right == right)
                spans[count - 1] = spans[count - 1] with { Weight = spans[count - 1].Weight + verticalWeight };
            else
                spans[count++] = new WeightedSpan(left, right, verticalWeight);
        }
        return count;
    }

    private static double GaussianCoverage(WeightedSpan[] spans, int count, double x, double sigma)
    {
        if (count == 0) return 0;
        if (sigma <= 0) return x >= spans[0].Left && x <= spans[0].Right ? 1 : 0;
        double total = 0;
        for (int index = 0; index < count; index++)
        {
            WeightedSpan span = spans[index];
            total += span.Weight * (TruncatedNormalCdf((span.Right - x) / sigma) -
                TruncatedNormalCdf((span.Left - x) / sigma));
        }
        return Math.Clamp(total, 0, 1);
    }

    private static double SharpCoverage(RoundedBoxContour source, RoundedBoxContour border,
        RoundedBoxContour padding, bool inset, double x, double y, double scale)
    {
        int covered = 0;
        const int samplesPerAxis = 4;
        for (int row = 0; row < samplesPerAxis; row++)
        for (int column = 0; column < samplesPerAxis; column++)
        {
            double sampleX = x + (column + 0.5) / (samplesPerAxis * scale);
            double sampleY = y + (row + 0.5) / (samplesPerAxis * scale);
            bool inside = inset
                ? IsInside(padding, sampleX, sampleY) && !IsInside(source, sampleX, sampleY)
                : !IsInside(border, sampleX, sampleY) && IsInside(source, sampleX, sampleY);
            if (inside) covered++;
        }
        return covered / (double)(samplesPerAxis * samplesPerAxis);
    }

    private static bool IsInside(RoundedBoxContour contour, double x, double y) =>
        contour.TryGetHorizontalSpan(y, out double left, out double right) && x >= left && x <= right;

    private static double TruncatedNormalCdf(double value)
    {
        if (value <= -3) return 0;
        if (value >= 3) return 1;
        return (NormalCdf(value) - NormalCdf(-3)) / TruncatedNormalRange;
    }

    private static double NormalCdf(double value)
    {
        double sign = value < 0 ? -1 : 1;
        double x = Math.Abs(value) / Math.Sqrt(2);
        double t = 1 / (1 + 0.3275911 * x);
        double erf = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
        return 0.5 * (1 + sign * erf);
    }

    private static bool TryPixelFloor(double value, out int pixel)
    {
        pixel = 0;
        if (!double.IsFinite(value) || value < int.MinValue || value >= int.MaxValue) return false;
        pixel = (int)Math.Floor(value);
        return true;
    }

    private static bool TryPixelCeiling(double value, out int pixel)
    {
        pixel = 0;
        if (!double.IsFinite(value) || value <= int.MinValue || value > int.MaxValue) return false;
        pixel = (int)Math.Ceiling(value);
        return true;
    }
}
