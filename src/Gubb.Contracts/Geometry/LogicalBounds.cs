namespace Gubb.Controls;

public readonly record struct LogicalBounds
{
    public LogicalBounds(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) ||
            width < 0 || height < 0 || !double.IsFinite(x + width) || !double.IsFinite(y + height))
            throw new ArgumentOutOfRangeException(nameof(width), "Bounds must have finite coordinates and non-negative finite extents and edges.");
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Contains(double x, double y) =>
        Width > 0 && Height > 0 && x >= X && x < Right && y >= Y && y < Bottom;

    public bool Intersects(LogicalBounds other) => Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0 &&
        X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;

    internal LogicalBounds Intersect(LogicalBounds other)
    {
        double left = Math.Max(X, other.X), top = Math.Max(Y, other.Y);
        double right = Math.Max(left, Math.Min(Right, other.Right)), bottom = Math.Max(top, Math.Min(Bottom, other.Bottom));
        return new(left, top, right - left, bottom - top);
    }
}
