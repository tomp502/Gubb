namespace Gubb.Assets;

internal readonly record struct SvgViewport
{
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
    public double ViewportWidth { get; }
    public double ViewportHeight { get; }

    public SvgViewport(double x, double y, double width, double height,
        double? viewportWidth = null, double? viewportHeight = null)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
        ViewportWidth = viewportWidth ?? width;
        ViewportHeight = viewportHeight ?? height;
    }
}

internal enum SvgLineCap
{
    Butt,
    Round,
    Square
}

internal enum SvgLineJoin
{
    Miter,
    Round,
    Bevel
}

internal readonly record struct SvgPaint(bool CurrentColor, byte R, byte G, byte B, byte A);

internal sealed record SvgPath(
    SvgPathCommand[] Commands,
    SvgPaint? Fill,
    SvgPaint? Stroke,
    double StrokeWidth,
    SvgLineCap Cap,
    SvgLineJoin Join,
    double Opacity);
