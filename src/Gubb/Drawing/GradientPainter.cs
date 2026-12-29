using Gubb.Assets;
using Gubb.Styling;
using Gubb.Controls;

namespace Gubb.Drawing;

internal static class GradientPainter
{
    private const int MaximumBands = 256;
    // A full RGBA tile fits below the large object heap threshold.
    private const int TileSize = 128;
    private const int MaximumCachedPixels = 1024 * 1024;
    private const int MaximumCachedEntries = 256;
    [ThreadStatic] private static GradientRasterCache? _rasterCache;

    private readonly record struct RasterKey(CssGradient Gradient, LogicalBounds Anchor,
        RoundedBoxContour Contour, double Scale, LogicalBounds TileBounds);

    private sealed class GradientRasterCache
    {
        private readonly record struct Entry(RasterKey Key, DecodedRasterImage Image);

        private readonly Dictionary<RasterKey, LinkedListNode<Entry>> _entries = new();
        private readonly LinkedList<Entry> _recent = new();
        private int _cachedPixels;

        internal bool TryGet(RasterKey key, out DecodedRasterImage image)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                image = null!;
                return false;
            }

            _recent.Remove(node);
            _recent.AddFirst(node);
            image = node.Value.Image;
            return true;
        }

        internal void Add(RasterKey key, DecodedRasterImage image)
        {
            int pixelCount = image.Width * image.Height;

            while (_cachedPixels + pixelCount > MaximumCachedPixels || _entries.Count >= MaximumCachedEntries)
            {
                Entry oldest = _recent.Last!.Value;

                _cachedPixels -= oldest.Image.Width * oldest.Image.Height;
                _entries.Remove(oldest.Key);
                _recent.RemoveLast();
            }

            _entries.Add(key, _recent.AddFirst(new Entry(key, image)));
            _cachedPixels += pixelCount;
        }
    }

    [Flags]
    internal enum RoundedCorners { None = 0, TopLeft = 1, TopRight = 2, BottomLeft = 4, BottomRight = 8, All = 15 }

    internal static void Draw(IControlDrawingContext context, CssGradient gradient,
        double x, double y, double width, double height, double radius, double borderInset = 0,
        RoundedCorners roundedCorners = RoundedCorners.All, LogicalBounds? clip = null)
    {
        if (width <= 0 || height <= 0) return;

        x += borderInset;
        y += borderInset;
        width = Math.Max(0, width - 2 * borderInset);
        height = Math.Max(0, height - 2 * borderInset);
        radius = Math.Clamp(radius - borderInset, 0, Math.Min(width, height) / 2);
        if (width <= 0 || height <= 0) return;

        var bounds = new LogicalBounds(x, y, width, height);
        if (gradient.Kind == CssGradientKind.Linear && gradient.AngleDegrees == 180)
        {
            DrawBands(context, gradient, bounds, radius, roundedCorners, clip);
            return;
        }

        RoundedBoxContour contour = RoundedBoxPainter.CreateOuterContour(bounds,
            new BorderRadii(radius), roundedCorners);
        DrawRaster(context, gradient, bounds, contour, clip);
    }

    internal static void Draw(IControlDrawingContext context, CssGradient gradient,
        RoundedBoxContour contour)
    {
        if (contour.IsEmpty) return;
        if (gradient.Kind == CssGradientKind.Linear && gradient.AngleDegrees == 180)
        {
            DrawBands(context, gradient, contour.Bounds, 0, RoundedCorners.None, null, contour);
            return;
        }

        DrawRaster(context, gradient, contour.Bounds, contour, null);
    }

    private static void DrawBands(IControlDrawingContext context, CssGradient gradient,
        LogicalBounds bounds, double radius, RoundedCorners roundedCorners, LogicalBounds? clip,
        RoundedBoxContour? contour = null)
    {
        double height = bounds.Height;
        if (height <= 0 || contour is { IsEmpty: true }) return;
        if (contour is null && radius > 0)
            contour = RoundedBoxPainter.CreateOuterContour(bounds, new BorderRadii(radius), roundedCorners);

        double boundedHeight = Math.Min(height, MaximumBands);
        int bands = Math.Min(MaximumBands, Math.Max(1, (int)Math.Ceiling(boundedHeight)));
        int splitStopIndex = 1;
        int sampleStopIndex = 1;

        for (int band = 0; band < bands; band++)
        {
            double bandTop = height * band / bands;
            double bandBottom = height * (band + 1) / bands;
            double top = bandTop;
            while (top < bandBottom)
            {
                while (splitStopIndex < gradient.Stops.Count &&
                    gradient.Stops[splitStopIndex].Offset * height <= top)
                    splitStopIndex++;

                double next = splitStopIndex < gradient.Stops.Count
                    ? Math.Min(bandBottom, gradient.Stops[splitStopIndex].Offset * height)
                    : bandBottom;

                double centre = (top + next) * .5;
                RgbaColor colour = Sample(gradient.Stops, centre / height, ref sampleStopIndex);
                if (contour is { IsRounded: true } activeContour &&
                    context.PixelScale is > 0 and var scale && double.IsFinite(scale))
                    FillRoundedBand(context, activeContour, bounds, top, next, colour, scale, clip);
                else
                {
                    LogicalBounds bandBounds = GetBandBounds(bounds, centre, top, next, contour);
                    if (clip is { } area) bandBounds = bandBounds.Intersect(area);
                    if (bandBounds.Width > 0 && bandBounds.Height > 0)
                        context.FillRectangle(bandBounds, colour);
                }

                top = next;
            }
        }
    }

    private static void FillRoundedBand(IControlDrawingContext context, RoundedBoxContour contour,
        LogicalBounds bounds, double top, double bottom, RgbaColor colour, double scale, LogicalBounds? clip)
    {
        double topCurveEnd = Math.Max(contour.TopLeft.Vertical, contour.TopRight.Vertical);
        double bottomCurveStart = bounds.Height - Math.Max(contour.BottomLeft.Vertical, contour.BottomRight.Vertical);
        double topEnd = Math.Clamp(topCurveEnd, top, bottom);
        double bottomStart = Math.Clamp(bottomCurveStart, topEnd, bottom);

        FillRoundedBandRows(context, contour, bounds, top, topEnd, colour, scale, clip);

        if (bottomStart > topEnd &&
            contour.TryGetHorizontalSpan(bounds.Y + (topEnd + bottomStart) / 2,
                out double left, out double right))
        {
            LogicalBounds fill = new(left, bounds.Y + topEnd, right - left, bottomStart - topEnd);
            if (clip is { } area) fill = fill.Intersect(area);
            if (fill.Width > 0 && fill.Height > 0)
                context.FillRectangle(fill, colour);
        }

        FillRoundedBandRows(context, contour, bounds, bottomStart, bottom, colour, scale, clip);
    }

    private static void FillRoundedBandRows(IControlDrawingContext context, RoundedBoxContour contour,
        LogicalBounds bounds, double top, double bottom, RgbaColor colour, double scale, LogicalBounds? clip)
    {
        double fillTop = bounds.Y + top;
        double fillBottom = bounds.Y + bottom;
        if (clip is { } area)
        {
            fillTop = Math.Max(fillTop, area.Y);
            fillBottom = Math.Min(fillBottom, area.Bottom);
        }
        if (fillBottom <= fillTop) return;

        LogicalBounds visibleBounds = context.GetVisiblePixelBounds(new LogicalBounds(bounds.X,
            fillTop, bounds.Width, fillBottom - fillTop));
        if (clip is { } clipArea) visibleBounds = visibleBounds.Intersect(clipArea);
        if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0) return;
        fillTop = Math.Max(fillTop, visibleBounds.Y);
        fillBottom = Math.Min(fillBottom, visibleBounds.Bottom);
        if (fillBottom <= fillTop) return;

        int firstRow = (int)Math.Floor((fillTop - visibleBounds.Y) * scale);
        int lastRow = (int)Math.Ceiling((fillBottom - visibleBounds.Y) * scale);
        Span<double> leftEdges = stackalloc double[4];
        Span<double> rightEdges = stackalloc double[4];
        for (int row = firstRow; row < lastRow; row++)
        {
            double rowOrigin = visibleBounds.Y + row / scale;
            double rowTop = Math.Max(fillTop, rowOrigin);
            double rowBottom = Math.Min(fillBottom, rowOrigin + 1 / scale);
            if (rowBottom <= rowTop) continue;

            for (int sample = 0; sample < 4; sample++)
            {
                double y = rowTop + (rowBottom - rowTop) * (sample + .5) / 4;
                if (!TryGetVisibleHorizontalSpan(contour, visibleBounds, y,
                        out double left, out double right))
                {
                    leftEdges[sample] = double.PositiveInfinity;
                    rightEdges[sample] = double.NegativeInfinity;
                    continue;
                }

                leftEdges[sample] = (left - visibleBounds.X) * scale;
                rightEdges[sample] = (right - visibleBounds.X) * scale;
            }

            RoundedBoxPainter.FillHorizontalSpan(context, rowTop, rowBottom - rowTop, scale,
                colour, leftEdges, rightEdges, visibleBounds, visibleBounds.X, requireEverySample: true);
        }
    }

    private static LogicalBounds GetBandBounds(LogicalBounds bounds, double centre, double top,
        double next, RoundedBoxContour? contour)
    {
        if (contour is { } activeContour)
        {
            if (activeContour.TryGetHorizontalSpan(bounds.Y + centre, out double left, out double right))
                return new LogicalBounds(left, bounds.Y + top, right - left, next - top);

            return default;
        }
        return new LogicalBounds(bounds.X, bounds.Y + top, bounds.Width, next - top);
    }

    private static void DrawRaster(IControlDrawingContext context, CssGradient gradient,
        LogicalBounds anchor, RoundedBoxContour contour, LogicalBounds? clip)
    {
        double scale = context.PixelScale.GetValueOrDefault(1);
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;

        LogicalBounds visibleBounds = clip is { } clipBounds ? anchor.Intersect(clipBounds) : anchor;
        visibleBounds = context.GetVisiblePixelBounds(visibleBounds);
        if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0 ||
            !TryGetPixelCount(visibleBounds.Width, scale, out int visibleWidth) ||
            !TryGetPixelCount(visibleBounds.Height, scale, out int visibleHeight)) return;

        // Keep tile boundaries fixed to the gradient as the viewport moves.
        // A clipped first tile still starts at the first visible pixel.
        bool smallGradient = anchor.Width * scale <= TileSize && anchor.Height * scale <= TileSize;
        int insetX = smallGradient ? 0 : TileInset(visibleBounds.X - anchor.X, scale);
        int insetY = smallGradient ? 0 : TileInset(visibleBounds.Y - anchor.Y, scale);
        GradientGeometry geometry = new(gradient, anchor);
        Span<double> leftEdges = stackalloc double[4];
        Span<double> rightEdges = stackalloc double[4];
        for (long tileY = -insetY; tileY < visibleHeight; tileY += TileSize)
        for (long tileX = -insetX; tileX < visibleWidth; tileX += TileSize)
        {
            long x = Math.Max(0, tileX);
            long y = Math.Max(0, tileY);
            int tileWidth = (int)(Math.Min(tileX + TileSize, visibleWidth) - x);
            int tileHeight = (int)(Math.Min(tileY + TileSize, visibleHeight) - y);
            LogicalBounds destination = new(visibleBounds.X + x / scale,
                visibleBounds.Y + y / scale, tileWidth / scale, tileHeight / scale);

            // Avoid evicting reusable tiles for a different strip on every scroll.
            bool cacheable = smallGradient ||
                (IsCompleteTile(tileX, tileWidth, anchor.Right - destination.Right, scale) &&
                 IsCompleteTile(tileY, tileHeight, anchor.Bottom - destination.Bottom, scale));
            RasterKey key = default;
            GradientRasterCache? cache = null;
            if (cacheable)
            {
                key = new RasterKey(gradient, anchor, contour, scale, destination.Intersect(visibleBounds));
                cache = _rasterCache ??= new GradientRasterCache();
                if (cache.TryGet(key, out DecodedRasterImage cachedImage))
                {
                    context.DrawImage(cachedImage, destination);
                    continue;
                }
            }

            byte[] pixels = new byte[checked(tileWidth * tileHeight * 4)];
            bool hasVisiblePixels = false;

            // Divide once per pixel centre. Adding two rounded logical distances
            // can move a sample across a hard colour stop when the clip changes.
            double pixelX = destination.X * scale;
            double pixelY = destination.Y * scale;
            for (int row = 0; row < tileHeight; row++)
            {
                double sampleY = (pixelY + (row + .5)) / scale;
                int fullStart = 0;
                int fullEnd = 0;
                int edgeStart = 0;
                int edgeEnd = 0;
                double squareLeft = 0;
                double squareRight = 0;
                bool hasRoundedSpan = false;
                if (contour.IsRounded)
                {
                    double rowTop = (pixelY + row) / scale;
                    double rowBottom = rowTop + 1 / scale;
                    double topCurveEnd = contour.Bounds.Y +
                        Math.Max(contour.TopLeft.Vertical, contour.TopRight.Vertical);
                    double bottomCurveStart = contour.Bounds.Bottom -
                        Math.Max(contour.BottomLeft.Vertical, contour.BottomRight.Vertical);
                    bool straightRow = rowTop >= topCurveEnd && rowBottom <= bottomCurveStart;

                    if (straightRow && TryGetVisibleHorizontalSpan(contour, visibleBounds, sampleY,
                            out double left, out double right))
                    {
                        leftEdges.Fill((left - visibleBounds.X) * scale);
                        rightEdges.Fill((right - visibleBounds.X) * scale);
                    }
                    else
                    {
                        for (int sample = 0; sample < 4; sample++)
                        {
                            double coverageY = rowTop + (sample + .5) / (4 * scale);
                            if (!TryGetVisibleHorizontalSpan(contour, visibleBounds, coverageY,
                                    out double sampleLeft, out double sampleRight))
                            {
                                leftEdges[sample] = double.PositiveInfinity;
                                rightEdges[sample] = double.NegativeInfinity;
                                continue;
                            }

                            leftEdges[sample] = (sampleLeft - visibleBounds.X) * scale;
                            rightEdges[sample] = (sampleRight - visibleBounds.X) * scale;
                        }
                    }

                    hasRoundedSpan = RoundedBoxPainter.TryGetHorizontalSpanExtents(leftEdges, rightEdges,
                        out edgeStart, out edgeEnd, out fullStart, out fullEnd, requireEverySample: true);
                    if (!hasRoundedSpan) continue;
                }
                else if (!TryGetVisibleHorizontalSpan(contour, visibleBounds, sampleY,
                             out squareLeft, out squareRight)) continue;

                for (int column = 0; column < tileWidth; column++)
                {
                    double sampleX = (pixelX + (column + .5)) / scale;
                    int devicePixelX = (int)x + column;
                    double coverage;
                    if (hasRoundedSpan)
                    {
                        if (devicePixelX >= fullStart && devicePixelX < fullEnd)
                            coverage = 1;
                        else if (devicePixelX >= edgeStart && devicePixelX < edgeEnd)
                            coverage = RoundedBoxPainter.HorizontalCoverage(devicePixelX, leftEdges, rightEdges);
                        else continue;
                    }
                    else if (sampleX < squareLeft || sampleX >= squareRight) continue;
                    else coverage = 1;
                    if (coverage <= 0) continue;

                    RgbaColor colour = Sample(gradient.Stops, geometry.Position(sampleX, sampleY));
                    byte alpha = (byte)Math.Round(colour.A * coverage);
                    if (alpha == 0) continue;

                    int pixel = (row * tileWidth + column) * 4;
                    pixels[pixel] = colour.R;
                    pixels[pixel + 1] = colour.G;
                    pixels[pixel + 2] = colour.B;
                    pixels[pixel + 3] = alpha;
                    hasVisiblePixels = true;
                }
            }

            if (!hasVisiblePixels) continue;

            var image = DecodedRasterImage.TakeOwnership(tileWidth, tileHeight, pixels);
            cache?.Add(key, image);
            context.DrawImage(image, destination);
        }
    }

    private static int TileInset(double distance, double scale)
    {
        double offset = Math.Round(distance * scale) % TileSize;
        return offset > 0 ? (int)offset : 0;
    }

    private static bool IsCompleteTile(long start, int length, double remaining, double scale) =>
        start >= 0 && (length == TileSize || remaining * scale <= .5);

    private static bool TryGetVisibleHorizontalSpan(RoundedBoxContour contour, LogicalBounds visibleBounds,
        double sampleY, out double left, out double right)
    {
        left = right = 0;
        if (sampleY < visibleBounds.Y || sampleY >= visibleBounds.Bottom) return false;

        LogicalBounds bounds = contour.Bounds;
        double coverageY = Math.Clamp(sampleY, bounds.Y, Math.BitDecrement(bounds.Bottom));
        if (!contour.TryGetHorizontalSpan(coverageY, out double contourLeft, out double contourRight)) return false;

        left = contourLeft > bounds.X ? Math.Max(visibleBounds.X, contourLeft) : visibleBounds.X;
        right = contourRight < bounds.Right ? Math.Min(visibleBounds.Right, contourRight) : visibleBounds.Right;
        return right > left;
    }

    private readonly struct GradientGeometry
    {
        private readonly CssGradientKind _kind;
        private readonly double _centreX;
        private readonly double _centreY;
        private readonly double _directionX;
        private readonly double _directionY;
        private readonly double _projectionExtent;
        private readonly double _radiusX;
        private readonly double _radiusY;

        internal GradientGeometry(CssGradient gradient, LogicalBounds bounds)
        {
            _kind = gradient.Kind;
            _centreX = bounds.X + bounds.Width * (gradient.Kind is CssGradientKind.Circle or CssGradientKind.Ellipse
                ? gradient.CentreX : .5);
            _centreY = bounds.Y + bounds.Height * (gradient.Kind is CssGradientKind.Circle or CssGradientKind.Ellipse
                ? gradient.CentreY : .5);

            (_directionX, _directionY) = gradient.Kind switch
            {
                CssGradientKind.Linear => Direction(gradient.AngleDegrees),
                CssGradientKind.ToTopLeft => (-bounds.Height, -bounds.Width),
                CssGradientKind.ToTopRight => (bounds.Height, -bounds.Width),
                CssGradientKind.ToBottomRight => (bounds.Height, bounds.Width),
                CssGradientKind.ToBottomLeft => (-bounds.Height, bounds.Width),
                _ => (0, 0)
            };
            _projectionExtent = bounds.Width * Math.Abs(_directionX) + bounds.Height * Math.Abs(_directionY);

            double farthestX = Math.Max(Math.Abs(_centreX - bounds.X), Math.Abs(bounds.Right - _centreX));
            double farthestY = Math.Max(Math.Abs(_centreY - bounds.Y), Math.Abs(bounds.Bottom - _centreY));
            if (gradient.Kind == CssGradientKind.Circle)
            {
                _radiusX = _radiusY = Math.Sqrt(farthestX * farthestX + farthestY * farthestY);
            }
            else if (gradient.Kind == CssGradientKind.Ellipse)
            {
                _radiusX = Math.Sqrt(2) * farthestX;
                _radiusY = Math.Sqrt(2) * farthestY;
            }
            else
            {
                _radiusX = _radiusY = 0;
            }
        }

        internal double Position(double x, double y)
        {
            if (_kind is CssGradientKind.Circle or CssGradientKind.Ellipse)
            {
                if (_radiusX <= 0 || _radiusY <= 0) return 0;
                double dx = (x - _centreX) / _radiusX;
                double dy = (y - _centreY) / _radiusY;
                return Math.Sqrt(dx * dx + dy * dy);
            }

            if (_projectionExtent <= 0 || !double.IsFinite(_projectionExtent)) return 0;
            double projection = (x - _centreX) * _directionX + (y - _centreY) * _directionY;
            return .5 + projection / _projectionExtent;
        }

        private static (double X, double Y) Direction(double angleDegrees)
        {
            if (angleDegrees == 90) return (1, 0);
            if (angleDegrees == 270) return (-1, 0);

            double angle = angleDegrees * Math.PI / 180;
            return (Math.Sin(angle), -Math.Cos(angle));
        }
    }

    private static bool TryGetPixelCount(double logicalLength, double scale, out int pixelCount)
    {
        double requested = logicalLength * scale;
        if (!double.IsFinite(requested) || requested <= 0 || requested > int.MaxValue)
        {
            pixelCount = 0;
            return false;
        }

        pixelCount = Math.Max(1, (int)Math.Round(requested));
        return true;
    }

    private static double CornerInset(double radius, double depth)
    {
        if (depth >= radius) return 0;
        double d = radius - depth;
        return radius - Math.Sqrt(Math.Max(0, radius * radius - d * d));
    }

    internal static double BottomCornerInset(double radius, double distanceFromBottom) =>
        radius <= 0 ? 0 : CornerInset(radius, distanceFromBottom);

    private static RgbaColor Sample(IReadOnlyList<CssGradientStop> stops, double position)
    {
        if (position <= stops[0].Offset) return stops[0].Colour;
        for (int i = 1; i < stops.Count; i++)
        {
            CssGradientStop next = stops[i];
            if (position > next.Offset) continue;
            CssGradientStop previous = stops[i - 1];
            double span = next.Offset - previous.Offset;
            double amount = span <= 0 ? 1 : (position - previous.Offset) / span;
            return ColourInterpolation.InterpolatePremultipliedSrgb(previous.Colour, next.Colour,
                Math.Clamp(amount, 0, 1));
        }

        return stops[^1].Colour;
    }

    private static RgbaColor Sample(IReadOnlyList<CssGradientStop> stops, double position, ref int stopIndex)
    {
        if (position <= stops[0].Offset) return stops[0].Colour;

        while (stopIndex < stops.Count && position > stops[stopIndex].Offset)
            stopIndex++;

        if (stopIndex >= stops.Count) return stops[^1].Colour;

        CssGradientStop previous = stops[stopIndex - 1];
        CssGradientStop next = stops[stopIndex];
        double span = next.Offset - previous.Offset;
        double amount = span <= 0 ? 1 : (position - previous.Offset) / span;
        return ColourInterpolation.InterpolatePremultipliedSrgb(previous.Colour, next.Colour,
            Math.Clamp(amount, 0, 1));
    }
}
