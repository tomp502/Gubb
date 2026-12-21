using Gubb.Controls;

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
}
