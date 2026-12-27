using Gubb.Controls;
using Gubb.Drawing;

namespace Gubb.Contracts.Hosting;

internal static class DrawingPixelEdge
{
    internal static int Round(double logicalEdge, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0 || double.IsNaN(logicalEdge))
            throw new InvalidOperationException("A drawing edge or scale is invalid.");

        double physicalEdge = logicalEdge * scale;
        if (physicalEdge <= int.MinValue) return int.MinValue;
        if (physicalEdge >= int.MaxValue) return int.MaxValue;
        return (int)Math.Round(physicalEdge, MidpointRounding.AwayFromZero);
    }

    internal static int PositiveWidth(double logicalWidth, double scale)
    {
        if (!double.IsFinite(logicalWidth) || logicalWidth <= 0 || !double.IsFinite(scale) || scale <= 0)
            return 0;

        return Math.Max(1, Round(logicalWidth, scale));
    }

    internal static double Align(double logicalEdge, double offset, double scale) =>
        Round(offset + logicalEdge, scale) / scale - offset;

    internal static LogicalBounds Align(LogicalBounds bounds, double offsetX, double offsetY, double scale)
    {
        double left = Align(bounds.X, offsetX, scale);
        double top = Align(bounds.Y, offsetY, scale);
        double right = Align(bounds.Right, offsetX, scale);
        double bottom = Align(bounds.Bottom, offsetY, scale);
        return new LogicalBounds(left, top, right - left, bottom - top);
    }

    internal static LogicalBounds ToPixelBounds(LogicalBounds bounds, double offsetX, double offsetY, double scale)
    {
        double left = Round(offsetX + bounds.X, scale);
        double top = Round(offsetY + bounds.Y, scale);
        double right = Round(offsetX + bounds.Right, scale);
        double bottom = Round(offsetY + bounds.Bottom, scale);
        return new LogicalBounds(left, top, right - left, bottom - top);
    }

    internal static LogicalBounds ToPixelBoundsOutwards(LogicalBounds bounds, double offsetX, double offsetY,
        double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0)
            throw new InvalidOperationException("A drawing edge or scale is invalid.");

        double left = Floor(offsetX + bounds.X, scale);
        double top = Floor(offsetY + bounds.Y, scale);
        double right = Ceiling(offsetX + bounds.Right, scale);
        double bottom = Ceiling(offsetY + bounds.Bottom, scale);
        return new LogicalBounds(left, top, right - left, bottom - top);
    }

    private static double Floor(double logicalEdge, double scale)
    {
        return Math.Floor(ClampPhysicalEdge(logicalEdge, scale));
    }

    private static double Ceiling(double logicalEdge, double scale)
    {
        return Math.Ceiling(ClampPhysicalEdge(logicalEdge, scale));
    }

    private static double ClampPhysicalEdge(double logicalEdge, double scale)
    {
        if (double.IsNaN(logicalEdge))
            throw new InvalidOperationException("A drawing edge or scale is invalid.");
        return Math.Clamp(logicalEdge * scale, int.MinValue, int.MaxValue);
    }

    internal static RoundedBoxContour ToPixelContour(RoundedBoxContour contour, LogicalBounds scopeBounds,
        double offsetX, double offsetY, double scale)
    {
        var translatedBounds = new LogicalBounds(scopeBounds.X + contour.Bounds.X,
            scopeBounds.Y + contour.Bounds.Y, contour.Bounds.Width, contour.Bounds.Height);
        return ToPixelContour(contour, ToPixelBounds(translatedBounds, offsetX, offsetY, scale), scale);
    }

    internal static RoundedBoxContour ToPixelContour(RoundedBoxContour contour, LogicalBounds pixelBounds, double scale)
    {
        static RoundedCornerRadii Scale(RoundedCornerRadii radii, double scale) =>
            new(radii.Horizontal * scale, radii.Vertical * scale);

        return new RoundedBoxContour(pixelBounds, Scale(contour.TopLeft, scale), Scale(contour.TopRight, scale),
            Scale(contour.BottomRight, scale), Scale(contour.BottomLeft, scale)).NormaliseOverlaps();
    }
}
