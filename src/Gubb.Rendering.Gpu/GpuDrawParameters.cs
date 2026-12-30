using System.Numerics;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;

namespace Gubb.Rendering.Gpu;

[StructLayout(LayoutKind.Sequential)]
internal readonly struct GpuDrawParameters
{
    // Keep this order aligned with the HLSL and MSL Draw declarations.
    internal readonly Vector4 Bounds;
    internal readonly Vector4 Colour;
    internal readonly Vector4 Clip;
    internal readonly Vector4 RoundedClip;
    internal readonly Vector4 ClipTop;
    internal readonly Vector4 ClipBottom;
    internal readonly Vector4 Viewport;
    internal readonly Vector4 Shape;
    internal readonly Vector4 Border;
    internal readonly Vector4 BorderBottom;

    internal GpuDrawParameters(LogicalBounds area, RgbaColor colour, LogicalBounds clip,
        RoundedBoxContour? roundedClip, int viewportWidth, int viewportHeight,
        float radius, float borderWidth, RgbColor? border, float mode, RgbColor? bottom,
        int sourceWidth = 0, int sourceHeight = 0, in GpuGradient gradient = default)
    {
        Bounds = ToVector(area);
        bool hasGradient = gradient.StopCount > 0;
        Colour = hasGradient ? gradient.Colours :
            new(colour.R / 255f, colour.G / 255f, colour.B / 255f, colour.A / 255f);
        Clip = ToVector(clip);
        // Rounded gradients use the clip fields only when no parent contour needs them.
        if (gradient.IsRounded)
        {
            RoundedClip = gradient.RoundedBounds;
            ClipTop = new(gradient.RoundedRadius, 0, 0, 0);
            ClipBottom = Vector4.Zero;
        }
        else if (roundedClip is { } contour)
        {
            RoundedClip = ToVector(contour.Bounds);
            ClipTop = new((float)contour.TopLeft.Horizontal, (float)contour.TopLeft.Vertical,
                (float)contour.TopRight.Horizontal, (float)contour.TopRight.Vertical);
            ClipBottom = new((float)contour.BottomRight.Horizontal, (float)contour.BottomRight.Vertical,
                (float)contour.BottomLeft.Horizontal, (float)contour.BottomLeft.Vertical);
        }
        else
        {
            RoundedClip = new(0, 0, -1, -1);
            ClipTop = Vector4.Zero;
            ClipBottom = Vector4.Zero;
        }

        Viewport = new(viewportWidth, viewportHeight, sourceWidth, sourceHeight);
        Shape = new(radius, borderWidth, mode, gradient.StopCount);
        Border = hasGradient ? gradient.Offsets : ToVector(border);
        BorderBottom = hasGradient ? gradient.Geometry : ToVector(bottom);
    }

    private static Vector4 ToVector(LogicalBounds bounds) =>
        new((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height);

    private static Vector4 ToVector(RgbColor? colour) => colour is { } value
        ? new(value.R / 255f, value.G / 255f, value.B / 255f, 1)
        : Vector4.Zero;
}
