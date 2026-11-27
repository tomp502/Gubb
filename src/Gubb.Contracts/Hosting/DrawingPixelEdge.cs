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
}
