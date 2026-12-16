using Gubb.Styling;
using Gubb.Controls;

namespace Gubb.Drawing;

internal static class GradientPainter
{
    private const int MaximumBands = 256;
    [Flags]
    internal enum RoundedCorners { None = 0, TopLeft = 1, TopRight = 2, BottomLeft = 4, BottomRight = 8, All = 15 }

    internal static void DrawVertical(IControlDrawingContext context, CssVerticalGradient gradient,
        double x, double y, double width, double height, double radius, double borderInset = 0,
        RoundedCorners roundedCorners = RoundedCorners.All, LogicalBounds? clip = null)
    {
        if (width <= 0 || height <= 0) return;
        x += borderInset; y += borderInset;
        width = Math.Max(0, width - 2 * borderInset);
        height = Math.Max(0, height - 2 * borderInset);
        radius = Math.Clamp(radius - borderInset, 0, Math.Min(width, height) / 2);
        if (width <= 0 || height <= 0) return;
        double boundedHeight = Math.Min(height, MaximumBands);
        int bands = Math.Min(MaximumBands, Math.Max(1, (int)Math.Ceiling(boundedHeight)));
        int stopIndex = 1;
        for (int band = 0; band < bands; band++)
        {
            double bandTop = height * band / bands, bandBottom = height * (band + 1) / bands;
            double top = bandTop;
            while (top < bandBottom)
            {
                while (stopIndex < gradient.Stops.Count && gradient.Stops[stopIndex].Offset * height <= top) stopIndex++;
                double next = stopIndex < gradient.Stops.Count
                    ? Math.Min(bandBottom, gradient.Stops[stopIndex].Offset * height) : bandBottom;
                if (next <= top) { top = Math.BitIncrement(top); continue; }
                double centre = (top + next) * .5;
                if (roundedCorners == RoundedCorners.All)
                {
                    double inset = radius > 0 ? CornerInset(radius, Math.Min(centre, height - centre)) : 0;
                    double fastBandWidth = Math.Max(0, width - inset * 2);
                    if (fastBandWidth > 0)
                        FillClipped(context, new LogicalBounds(x + inset, y + top, fastBandWidth, next - top),
                            Sample(gradient.Stops, centre / height), clip);
                    top = next;
                    continue;
                }
                double topInset = radius > 0 && roundedCorners.HasFlag(RoundedCorners.TopLeft)
                    ? CornerInset(radius, centre) : 0;
                double bottomInset = radius > 0 && roundedCorners.HasFlag(RoundedCorners.BottomLeft)
                    ? CornerInset(radius, height - centre) : 0;
                double rightTopInset = radius > 0 && roundedCorners.HasFlag(RoundedCorners.TopRight)
                    ? CornerInset(radius, centre) : 0;
                double rightBottomInset = radius > 0 && roundedCorners.HasFlag(RoundedCorners.BottomRight)
                    ? CornerInset(radius, height - centre) : 0;
                double leftInset = Math.Max(topInset, bottomInset);
                double rightInset = Math.Max(rightTopInset, rightBottomInset);
                double bandWidth = Math.Max(0, width - leftInset - rightInset);
                if (bandWidth > 0)
                    FillClipped(context, new LogicalBounds(x + leftInset, y + top, bandWidth, next - top),
                        Sample(gradient.Stops, centre / height), clip);
                top = next;
            }
        }
    }

    internal static void DrawVertical(IControlDrawingContext context, CssVerticalGradient gradient,
        RoundedBoxContour contour)
    {
        LogicalBounds bounds = contour.Bounds;
        double height = bounds.Height;
        if (contour.IsEmpty || height <= 0) return;
        double boundedHeight = Math.Min(height, MaximumBands);
        int bands = Math.Min(MaximumBands, Math.Max(1, (int)Math.Ceiling(boundedHeight)));
        int stopIndex = 1;
        for (int band = 0; band < bands; band++)
        {
            double bandTop = height * band / bands, bandBottom = height * (band + 1) / bands;
            double top = bandTop;
            while (top < bandBottom)
            {
                while (stopIndex < gradient.Stops.Count && gradient.Stops[stopIndex].Offset * height <= top) stopIndex++;
                double next = stopIndex < gradient.Stops.Count
                    ? Math.Min(bandBottom, gradient.Stops[stopIndex].Offset * height) : bandBottom;
                if (next <= top) { top = Math.BitIncrement(top); continue; }
                double centre = (top + next) * .5;
                if (contour.TryGetHorizontalSpan(bounds.Y + centre, out double left, out double right))
                    context.FillRectangle(new LogicalBounds(left, bounds.Y + top, right - left, next - top),
                        Sample(gradient.Stops, centre / height));
                top = next;
            }
        }
    }

    private static void FillClipped(IControlDrawingContext context, LogicalBounds bounds, RgbColor colour,
        LogicalBounds? clip)
    {
        if (clip is not { } area)
        {
            context.FillRectangle(bounds, colour);
            return;
        }
        double x = Math.Max(bounds.X, area.X), y = Math.Max(bounds.Y, area.Y);
        double right = Math.Min(bounds.Right, area.Right), bottom = Math.Min(bounds.Bottom, area.Bottom);
        if (right > x && bottom > y)
            context.FillRectangle(new LogicalBounds(x, y, right - x, bottom - y), colour);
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

    private static RgbColor Sample(IReadOnlyList<CssGradientStop> stops, double position)
    {
        if (position <= stops[0].Offset) return stops[0].Colour;
        for (int i = 1; i < stops.Count; i++)
        {
            CssGradientStop next = stops[i];
            if (position > next.Offset) continue;
            CssGradientStop previous = stops[i - 1];
            double span = next.Offset - previous.Offset;
            double amount = span <= 0 ? 1 : (position - previous.Offset) / span;
            return Blend(previous.Colour, next.Colour, Math.Clamp(amount, 0, 1));
        }
        return stops[^1].Colour;
    }

    private static RgbColor Blend(RgbColor first, RgbColor second, double amount) => new(
        (byte)Math.Round(first.R + (second.R - first.R) * amount, MidpointRounding.AwayFromZero),
        (byte)Math.Round(first.G + (second.G - first.G) * amount, MidpointRounding.AwayFromZero),
        (byte)Math.Round(first.B + (second.B - first.B) * amount, MidpointRounding.AwayFromZero));
}
