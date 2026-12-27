using Gubb.Assets;
using Gubb.Styling;
using Gubb.Controls;

namespace Gubb.Drawing;

internal static class GradientPainter
{
    private const int MaximumBands = 256;
    private const int TileSize = 256;
    [ThreadStatic] private static DecodedRasterImageCache<RasterKey>? _rasterCache;

    private readonly record struct RasterKey(CssGradient Gradient, LogicalBounds Anchor,
        RoundedBoxContour Contour, double Scale, LogicalBounds VisibleBounds, int Width, int Height);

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
                LogicalBounds bandBounds = GetBandBounds(bounds, radius, roundedCorners, centre, top, next, contour);
                if (clip is { } area)
                    bandBounds = bandBounds.Intersect(area);

                if (bandBounds.Width <= 0 || bandBounds.Height <= 0)
                {
                    top = next;
                    continue;
                }

                RgbaColor colour = Sample(gradient.Stops, centre / height, ref sampleStopIndex);
                context.FillRectangle(bandBounds, colour);

                top = next;
            }
        }
    }

    private static LogicalBounds GetBandBounds(LogicalBounds bounds, double radius, RoundedCorners roundedCorners,
        double centre, double top, double next, RoundedBoxContour? contour)
    {
        if (contour is { } activeContour)
        {
            if (activeContour.TryGetHorizontalSpan(bounds.Y + centre, out double left, out double right))
                return new LogicalBounds(left, bounds.Y + top, right - left, next - top);

            return default;
        }

        if (roundedCorners == RoundedCorners.All)
        {
            double inset = radius > 0 ? CornerInset(radius, Math.Min(centre, bounds.Height - centre)) : 0;
            return new LogicalBounds(bounds.X + inset, bounds.Y + top,
                Math.Max(0, bounds.Width - 2 * inset), next - top);
        }

        GetCornerInsets(radius, roundedCorners, centre, bounds.Height, out double leftInset, out double rightInset);
        return new LogicalBounds(bounds.X + leftInset, bounds.Y + top,
            Math.Max(0, bounds.Width - leftInset - rightInset), next - top);
    }

    private static void GetCornerInsets(double radius, RoundedCorners roundedCorners, double centre,
        double height, out double leftInset, out double rightInset)
    {
        if (radius <= 0)
        {
            leftInset = rightInset = 0;
            return;
        }

        double topInset = roundedCorners.HasFlag(RoundedCorners.TopLeft) ? CornerInset(radius, centre) : 0;
        double bottomInset = roundedCorners.HasFlag(RoundedCorners.BottomLeft)
            ? CornerInset(radius, height - centre) : 0;
        double rightTopInset = roundedCorners.HasFlag(RoundedCorners.TopRight) ? CornerInset(radius, centre) : 0;
        double rightBottomInset = roundedCorners.HasFlag(RoundedCorners.BottomRight)
            ? CornerInset(radius, height - centre) : 0;
        leftInset = Math.Max(topInset, bottomInset);
        rightInset = Math.Max(rightTopInset, rightBottomInset);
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

        GradientGeometry geometry = new(gradient, anchor);
        bool cacheable = visibleWidth <= TileSize && visibleHeight <= TileSize;
        for (long tileY = 0; tileY < visibleHeight; tileY += TileSize)
        for (long tileX = 0; tileX < visibleWidth; tileX += TileSize)
        {
            int tileWidth = (int)Math.Min(TileSize, visibleWidth - tileX);
            int tileHeight = (int)Math.Min(TileSize, visibleHeight - tileY);
            LogicalBounds destination = new(visibleBounds.X + tileX / scale,
                visibleBounds.Y + tileY / scale, tileWidth / scale, tileHeight / scale);
            RasterKey key = default;
            DecodedRasterImageCache<RasterKey>? cache = null;
            if (cacheable)
            {
                key = new RasterKey(gradient, anchor, contour, scale, visibleBounds, tileWidth, tileHeight);
                cache = _rasterCache ??= new DecodedRasterImageCache<RasterKey>();
                if (cache.TryGet(key, out DecodedRasterImage cachedImage))
                {
                    context.DrawImage(cachedImage, destination);
                    continue;
                }
            }

            byte[] pixels = new byte[checked(tileWidth * tileHeight * 4)];
            bool hasVisiblePixels = false;

            for (int row = 0; row < tileHeight; row++)
            {
                double sampleY = visibleBounds.Y + (tileY + row + .5) / scale;
                if (!TryGetVisibleHorizontalSpan(contour, visibleBounds, sampleY, out double left, out double right))
                    continue;

                for (int column = 0; column < tileWidth; column++)
                {
                    double sampleX = visibleBounds.X + (tileX + column + .5) / scale;
                    if (sampleX < left || sampleX >= right) continue;

                    RgbaColor colour = Sample(gradient.Stops, geometry.Position(sampleX, sampleY));
                    if (colour.A == 0) continue;

                    int pixel = (row * tileWidth + column) * 4;
                    pixels[pixel] = colour.R;
                    pixels[pixel + 1] = colour.G;
                    pixels[pixel + 2] = colour.B;
                    pixels[pixel + 3] = colour.A;
                    hasVisiblePixels = true;
                }
            }

            if (!hasVisiblePixels) continue;

            var image = DecodedRasterImage.TakeOwnership(tileWidth, tileHeight, pixels);
            cache?.Add(key, image);
            context.DrawImage(image, destination);
        }
    }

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
