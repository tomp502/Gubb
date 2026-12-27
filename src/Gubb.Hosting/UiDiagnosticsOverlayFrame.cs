using Gubb.Drawing;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Hosting;

internal sealed class UiDiagnosticsOverlayFrame(ICapturedDrawingFrame? content, UiDiagnosticsFooter footer,
    UiGeometrySnapshot geometry)
    : ICapturedDrawingFrame
{
    internal const double ReservedHeight = 32;
    internal const double TimingReservedHeight = 48;

    private static readonly RgbColor Background = new(31, 37, 48);
    private static readonly RgbColor TopEdge = new(79, 101, 128);
    private static readonly RgbaColor Foreground = new(235, 240, 247, 255);

    internal void DrawContent(IControlDrawingContext context, LogicalBounds viewport) => content?.Draw(context, viewport);

    internal void DrawFooter(IControlDrawingContext context, LogicalBounds appViewport, LogicalBounds fullViewport)
    {
        double height = Math.Min(footer.Height, Math.Max(0, fullViewport.Height - appViewport.Height));
        if (height <= 0 || appViewport.Width <= 0) return;
        var bounds = new LogicalBounds(appViewport.X, appViewport.Bottom, appViewport.Width, height);
        using var scope = context.BeginControl(bounds, fullViewport);
        context.FillRectangle(new(0, 0, appViewport.Width, height), Background);
        context.FillRectangle(new(0, 0, appViewport.Width, Math.Min(1, height)), TopEdge);
        if (footer.Timing is { } timingLine && height >= 44)
        {
            context.DrawText(IdentityLine(footer), null, 10, Foreground, new(8, 2, Math.Max(0, appViewport.Width - 16), 12));
            context.DrawText(FrameLine(footer), null, 10, Foreground, new(8, 17, Math.Max(0, appViewport.Width - 16), 12));
            context.DrawText(timingLine, null, 10, Foreground, new(8, 32, Math.Max(0, appViewport.Width - 16), 12));
        }
        else if (height >= 24)
        {
            context.DrawText(IdentityLine(footer), null, 10, Foreground, new(8, 2, Math.Max(0, appViewport.Width - 16), 12));
            context.DrawText(FrameLine(footer), null, 10, Foreground, new(8, 16, Math.Max(0, appViewport.Width - 16), 12));
        }
        else if (height >= 12)
        {
            context.DrawText(IdentityLine(footer), null, 9, Foreground, new(6, 1, Math.Max(0, appViewport.Width - 12), 10));
        }
    }

    private static string IdentityLine(UiDiagnosticsFooter footer) =>
        $"Gubb | {footer.Platform} | {footer.Renderer} | {footer.Theme}";

    private static string FrameLine(UiDiagnosticsFooter footer) => $"Frame: {footer.Frame}; resize: {footer.Resize ?? "unreported"}";

    public void Draw(IControlDrawingContext context, LogicalBounds viewport)
    {
        DrawContent(context, geometry.Public.ContentBounds);
        DrawFooter(context, geometry.DiagnosticsContentBounds, geometry.FullContentBounds);
    }

    public void Dispose() { }
}
