namespace Gubb.Contracts.Hosting;

internal static class FramePixelEdge
{
    internal static int Round(double logicalEdge, double scale)
    {
        if (!double.IsFinite(logicalEdge) || !double.IsFinite(scale) || scale <= 0)
            throw new InvalidOperationException("A frame edge or scale is non-finite.");
        double physicalEdge = logicalEdge * scale;
        if (!double.IsFinite(physicalEdge) || physicalEdge < int.MinValue || physicalEdge > int.MaxValue)
            throw new InvalidOperationException("A frame edge cannot be represented as a physical pixel.");
        return checked((int)Math.Round(physicalEdge, MidpointRounding.AwayFromZero));
    }
}
