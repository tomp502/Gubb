using System.Numerics;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal readonly struct GpuGradient
{
    // A 1e-7 position error across this gap changes one 8-bit channel by about 0.1.
    private const float MinimumStopGap = 1f / 4096;

    private GpuGradient(Vector4 colours, Vector4 offsets, Vector4 geometry, int stopCount,
        bool isRadial, Vector4 roundedBounds, float roundedRadius)
    {
        Colours = colours;
        Offsets = offsets;
        Geometry = geometry;
        StopCount = stopCount;
        IsRadial = isRadial;
        RoundedBounds = roundedBounds;
        RoundedRadius = roundedRadius;
    }

    internal Vector4 Colours { get; }
    internal Vector4 Offsets { get; }
    internal Vector4 Geometry { get; }
    internal int StopCount { get; }
    internal bool IsRadial { get; }
    internal bool IsRounded => RoundedRadius > 0;
    internal Vector4 RoundedBounds { get; }
    internal float RoundedRadius { get; }

    internal static bool TryCreate(LogicalBounds visibleBounds, CssGradient gradient,
        in GradientGeometry geometry, double scale, out GpuGradient result,
        RoundedBoxContour? roundedContour = null, bool hasCompetingRoundedClip = false)
    {
        result = default;
        if (gradient.Stops.Count > 4) return false;

        Vector4 roundedBounds = default;
        float roundedRadius = 0;
        if (roundedContour is { } contour)
        {
            if (hasCompetingRoundedClip || !TryGetUniformCircularRadius(contour, out double radius))
                return false;

            roundedBounds = new Vector4(
                (float)((contour.Bounds.X - visibleBounds.X) * scale),
                (float)((contour.Bounds.Y - visibleBounds.Y) * scale),
                (float)(contour.Bounds.Width * scale),
                (float)(contour.Bounds.Height * scale));
            roundedRadius = (float)(radius * scale);
            if (!float.IsFinite(roundedBounds.X) || !float.IsFinite(roundedBounds.Y) ||
                !float.IsFinite(roundedBounds.Z) || !float.IsFinite(roundedBounds.W) ||
                !float.IsFinite(roundedRadius) || roundedRadius <= 0)
                return false;
        }

        Vector4 colours = default;
        Vector4 offsets = default;
        for (int i = 0; i < gradient.Stops.Count; i++)
        {
            CssGradientStop stop = gradient.Stops[i];
            if (stop.Colour.A != byte.MaxValue)
                return false;

            float offset = (float)stop.Offset;
            if (i > 0 && offset - offsets[i - 1] < MinimumStopGap)
                return false;

            // RGB fits exactly in a float. Each shader reads it back as an integer.
            colours[i] = stop.Colour.R * 65536f + stop.Colour.G * 256f + stop.Colour.B;
            offsets[i] = offset;
        }

        bool radial = geometry.IsRadial;
        double centreX = (geometry.CentreX - visibleBounds.X) * scale;
        double centreY = (geometry.CentreY - visibleBounds.Y) * scale;
        double componentX;
        double componentY;
        if (radial)
        {
            if (geometry.RadiusX <= 0 || geometry.RadiusY <= 0) return false;
            componentX = 1 / (geometry.RadiusX * scale);
            componentY = 1 / (geometry.RadiusY * scale);
        }
        else
        {
            if (geometry.ProjectionExtent <= 0 || !double.IsFinite(geometry.ProjectionExtent)) return false;
            componentX = geometry.DirectionX / (geometry.ProjectionExtent * scale);
            componentY = geometry.DirectionY / (geometry.ProjectionExtent * scale);
        }

        Vector4 packedGeometry = new((float)centreX, (float)centreY, (float)componentX, (float)componentY);
        if (!float.IsFinite(packedGeometry.X) || !float.IsFinite(packedGeometry.Y) ||
            !float.IsFinite(packedGeometry.Z) || !float.IsFinite(packedGeometry.W))
            return false;

        if (radial && (packedGeometry.Z <= 0 || packedGeometry.W <= 0)) return false;
        if (!radial && packedGeometry.Z == 0 && packedGeometry.W == 0) return false;

        result = new GpuGradient(colours, offsets, packedGeometry, gradient.Stops.Count,
            radial, roundedBounds, roundedRadius);
        return true;
    }

    private static bool TryGetUniformCircularRadius(RoundedBoxContour contour, out double radius)
    {
        RoundedCornerRadii topLeft = contour.TopLeft;
        radius = topLeft.Horizontal;
        return radius > 0 && topLeft.Vertical == radius && contour.TopRight == topLeft &&
            contour.BottomRight == topLeft && contour.BottomLeft == topLeft;
    }
}
