using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Controls;

internal readonly record struct TextAutoScrollReceipt(object Geometry, long InputRevision, int Anchor, int Caret);

internal readonly record struct TextAutoScrollMotion(LogicalBounds TextViewport, double SpeedX, double SpeedY,
    bool CanMove);

internal static class TextAutoScrollMath
{
    internal const double DeadZone = 12;
    internal const double SpeedPerPixel = 8;
    internal const double MaximumSpeed = 900;
    internal const double MarkerSize = 12;

    internal static double Speed(double displacement)
    {
        double distance = Math.Abs(displacement) - DeadZone;
        if (distance <= 0) return 0;
        return Math.CopySign(Math.Min(MaximumSpeed, distance * SpeedPerPixel), displacement);
    }

    internal static bool CanScroll(double offset, double maximum, double speed) =>
        speed > 0 && offset < maximum || speed < 0 && offset > 0;

    internal static CapturedControl CaptureMarker(double anchorX, double anchorY, RgbaColor foreground,
        RgbColor accent)
    {
        double size = MarkerSize;
        var bounds = new LogicalBounds(anchorX - size / 2, anchorY - size / 2, size, size);
        return new(new TextAutoScrollMarkerDrawing(foreground, accent), bounds,
            new LogicalBounds(0, 0, size, size), null, false, default);
    }

    private sealed record TextAutoScrollMarkerDrawing(RgbaColor Foreground, RgbColor Accent) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height)
        {
            context.FillRectangle(new(0, 0, width, height), Foreground);
            context.FillRectangle(new(1, 1, Math.Max(0, width - 2), Math.Max(0, height - 2)), Accent);
            context.FillRectangle(new(width / 2 - 1, 1, 2, Math.Max(0, height - 2)), Foreground);
            context.FillRectangle(new(1, height / 2 - 1, Math.Max(0, width - 2), 2), Foreground);
        }
    }
}
