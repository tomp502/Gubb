using Gubb.Controls;

namespace Gubb.Drawing;

// Clip contours are evaluated at physical pixel centres by the GPU and Vulkan shaders.
// Keep their intersection in that same space so a nested clip never admits a pixel that
// its parent rejected.
internal static class RoundedClipIntersection
{
    internal static (RoundedBoxContour? Contour, IReadOnlyList<LogicalBounds>? Bands) Combine(
        RoundedBoxContour? parent, IReadOnlyList<LogicalBounds>? parentBands,
        RoundedBoxContour child, LogicalBounds pixelClip)
    {
        if (parentBands is not null)
            return (null, IntersectBands(parentBands, child, pixelClip));

        if (parent is not { } parentContour)
            return (child, null);

        if (TryGetContainedIntersection(parentContour, child, pixelClip, out RoundedBoxContour contained))
            return (contained, null);

        return (null, IntersectContours(parentContour, child, pixelClip));
    }

    private static bool TryGetContainedIntersection(RoundedBoxContour first, RoundedBoxContour second,
        LogicalBounds pixelClip, out RoundedBoxContour intersection)
    {
        if (ContainsInsetContour(first, second))
        {
            intersection = second;
            return true;
        }

        if (ContainsInsetContour(second, first))
        {
            intersection = first;
            return true;
        }

        if (ContainsContour(first, second, pixelClip))
        {
            intersection = second;
            return true;
        }

        if (ContainsContour(second, first, pixelClip))
        {
            intersection = first;
            return true;
        }

        intersection = default;
        return false;
    }

    private static bool ContainsInsetContour(RoundedBoxContour container, RoundedBoxContour contained)
    {
        LogicalBounds outer = container.Bounds;
        LogicalBounds inner = contained.Bounds;
        double insetLeft = inner.X - outer.X;
        double insetTop = inner.Y - outer.Y;
        double insetRight = outer.Right - inner.Right;
        double insetBottom = outer.Bottom - inner.Bottom;
        if (insetLeft < 0 || insetTop < 0 || insetRight < 0 || insetBottom < 0) return false;

        return Fits(container.TopLeft, contained.TopLeft, insetLeft, insetTop) &&
            Fits(container.TopRight, contained.TopRight, insetRight, insetTop) &&
            Fits(container.BottomRight, contained.BottomRight, insetRight, insetBottom) &&
            Fits(container.BottomLeft, contained.BottomLeft, insetLeft, insetBottom);

        static bool Fits(RoundedCornerRadii outerCorner, RoundedCornerRadii innerCorner,
            double insetX, double insetY) =>
            insetX + innerCorner.Horizontal >= outerCorner.Horizontal &&
            insetY + innerCorner.Vertical >= outerCorner.Vertical;
    }

    private static bool ContainsContour(RoundedBoxContour container, RoundedBoxContour contained,
        LogicalBounds pixelClip)
    {
        int top = FirstPixelIndex(Math.Max(pixelClip.Y, contained.Bounds.Y));
        int bottom = FirstPixelIndex(Math.Min(pixelClip.Bottom, contained.Bounds.Bottom));
        for (int y = top; y < bottom; y++)
        {
            if (!contained.TryGetHorizontalSpan(y + 0.5, out double containedLeft, out double containedRight))
                continue;

            int left = Math.Max(FirstPixelIndex(pixelClip.X), FirstPixelIndex(containedLeft));
            int right = Math.Min(EndPixelIndex(pixelClip.Right), EndPixelIndex(containedRight));
            if (right <= left) continue;
            if (!container.TryGetHorizontalSpan(y + 0.5, out double containerLeft, out double containerRight))
                return false;

            if (left < FirstPixelIndex(containerLeft) || right > EndPixelIndex(containerRight))
                return false;
        }

        return true;
    }

    private static IReadOnlyList<LogicalBounds> IntersectContours(RoundedBoxContour first,
        RoundedBoxContour second, LogicalBounds pixelClip)
    {
        var bands = new List<LogicalBounds>();
        Sweep(first, second, pixelClip, bands);
        return bands;
    }

    private static IReadOnlyList<LogicalBounds> IntersectBands(IReadOnlyList<LogicalBounds> parentBands,
        RoundedBoxContour child, LogicalBounds pixelClip)
    {
        var bands = new List<LogicalBounds>();

        foreach (LogicalBounds parentBand in parentBands)
        {
            Sweep(null, child, pixelClip.Intersect(parentBand), bands);
        }

        return bands;
    }

    private static void Sweep(RoundedBoxContour? first, RoundedBoxContour second,
        LogicalBounds pixelClip, List<LogicalBounds> bands)
    {
        int top = FirstPixelIndex(Math.Max(pixelClip.Y, second.Bounds.Y));
        int bottom = FirstPixelIndex(Math.Min(pixelClip.Bottom, second.Bounds.Bottom));
        if (first is { } firstContour)
        {
            top = FirstPixelIndex(Math.Max(top, firstContour.Bounds.Y));
            bottom = FirstPixelIndex(Math.Min(bottom, firstContour.Bounds.Bottom));
        }

        for (int y = top; y < bottom; y++)
        {
            if (!second.TryGetHorizontalSpan(y + 0.5, out double left, out double right)) continue;
            if (first is { } parent)
            {
                if (!parent.TryGetHorizontalSpan(y + 0.5, out double parentLeft, out double parentRight)) continue;
                left = Math.Max(left, parentLeft);
                right = Math.Min(right, parentRight);
            }

            left = Math.Max(left, pixelClip.X);
            right = Math.Min(right, pixelClip.Right);
            AppendRow(bands, y, FirstPixelIndex(left), EndPixelIndex(right));
        }
    }

    private static void AppendRow(List<LogicalBounds> bands, int y, int left, int right)
    {
        if (right <= left) return;

        if (bands.Count != 0 && bands[^1] is { } previous && previous.X == left &&
            previous.Width == right - left && previous.Bottom == y)
        {
            bands[^1] = new LogicalBounds(previous.X, previous.Y, previous.Width, previous.Height + 1);
            return;
        }

        bands.Add(new LogicalBounds(left, y, right - left, 1));
    }

    private static int FirstPixelIndex(double edge) => checked((int)Math.Ceiling(edge - 0.5));
    private static int EndPixelIndex(double edge) => checked((int)Math.Floor(edge + 0.5));
}
