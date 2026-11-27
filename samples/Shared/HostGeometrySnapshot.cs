using Gubb.Controls;

namespace Gubb.Playground;

// Internal host observation for one operation. It carries logical geometry and
// the host's requested surface extent without implying renderer readiness.
internal readonly record struct HostGeometrySnapshot(
    bool IsKnown,
    LogicalBounds SurfaceBounds,
    LogicalBounds ContentBounds,
    double ContentOffsetX,
    double ContentOffsetY,
    double Scale,
    uint RequestedPixelWidth,
    uint RequestedPixelHeight,
    long Revision)
{
    internal bool IsEmpty => IsKnown && (ContentBounds.Width == 0 || ContentBounds.Height == 0);

    internal static HostGeometrySnapshot Unknown(long revision) => new(false, default, default, 0, 0, 1, 0, 0, revision);

    internal static HostGeometrySnapshot Create(double surfaceWidth, double surfaceHeight,
        double contentWidth, double contentHeight, double contentOffsetX, double contentOffsetY,
        double scale, uint requestedPixelWidth, uint requestedPixelHeight, long revision)
    {
        if (!double.IsFinite(surfaceWidth) || !double.IsFinite(surfaceHeight) || surfaceWidth < 0 || surfaceHeight < 0 ||
            !double.IsFinite(contentWidth) || !double.IsFinite(contentHeight) || contentWidth < 0 || contentHeight < 0 ||
            !double.IsFinite(contentOffsetX) || !double.IsFinite(contentOffsetY) ||
            !double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(surfaceWidth), "Host geometry must be finite and non-negative with a positive scale.");
        return new(true, new(0, 0, surfaceWidth, surfaceHeight),
            new(0, 0, contentWidth, contentHeight), contentOffsetX, contentOffsetY,
            scale, requestedPixelWidth, requestedPixelHeight, revision);
    }

    internal (double X, double Y) SurfaceToContent(double x, double y) => (x - ContentOffsetX, y - ContentOffsetY);
}
