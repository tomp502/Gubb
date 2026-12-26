using Gubb.Styling;
using Gubb.Controls;

namespace Gubb.Drawing;

internal static class GradientPainter
{
    private const int MaximumBands = 256;

    [Flags]
    internal enum RoundedCorners
    {
        None = 0,
        TopLeft = 1,
        TopRight = 2,
        BottomLeft = 4,
        BottomRight = 8,
        All = 15
    }

    internal static void DrawVertical(IControlDrawingContext context, CssVerticalGradient gradient,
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

        DrawBands(context, gradient, new LogicalBounds(x, y, width, height), radius, roundedCorners, clip);
    }

    internal static void DrawVertical(IControlDrawingContext context, CssVerticalGradient gradient,
        RoundedBoxContour contour)
    {
        if (contour.IsEmpty || contour.Bounds.Height <= 0) return;

        DrawBands(context, gradient, contour.Bounds, 0, RoundedCorners.None, null, contour);
    }

    private static void DrawBands(IControlDrawingContext context, CssVerticalGradient gradient,
        LogicalBounds bounds, double radius, RoundedCorners roundedCorners, LogicalBounds? clip,
        RoundedBoxContour? contour = null)
    {
        double height = bounds.Height;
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

                double centre = (top + next) * 0.5;
                LogicalBounds bandBounds = GetBandBounds(bounds, radius, roundedCorners, centre, top, next, contour);
                if (clip is { } area)
                    bandBounds = bandBounds.Intersect(area);

                if (bandBounds.Width <= 0 || bandBounds.Height <= 0)
                {
                    top = next;
                    continue;
                }

                RgbColor colour = Sample(gradient.Stops, centre / height, ref sampleStopIndex);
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

    private static double CornerInset(double radius, double depth)
    {
        if (depth >= radius) return 0;
        double d = radius - depth;
        return radius - Math.Sqrt(Math.Max(0, radius * radius - d * d));
    }

    internal static double BottomCornerInset(double radius, double distanceFromBottom) =>
        radius <= 0 || distanceFromBottom >= radius ? 0 :
        radius - Math.Sqrt(Math.Max(0, radius * radius - Math.Pow(radius - distanceFromBottom, 2)));

    private static RgbColor Sample(IReadOnlyList<CssGradientStop> stops, double position, ref int stopIndex)
    {
        if (position <= stops[0].Offset) return stops[0].Colour;

        while (stopIndex < stops.Count && position > stops[stopIndex].Offset)
            stopIndex++;

        if (stopIndex >= stops.Count) return stops[^1].Colour;

        CssGradientStop previous = stops[stopIndex - 1];
        CssGradientStop next = stops[stopIndex];
        double span = next.Offset - previous.Offset;
        double amount = span <= 0 ? 1 : (position - previous.Offset) / span;
        return Blend(previous.Colour, next.Colour, Math.Clamp(amount, 0, 1));
    }

    private static RgbColor Blend(RgbColor first, RgbColor second, double amount) => new(
        (byte)Math.Round(first.R + (second.R - first.R) * amount, MidpointRounding.AwayFromZero),
        (byte)Math.Round(first.G + (second.G - first.G) * amount, MidpointRounding.AwayFromZero),
        (byte)Math.Round(first.B + (second.B - first.B) * amount, MidpointRounding.AwayFromZero));
}
