namespace Gubb.Controls;

/// <summary>A rectangle in Gubb's logical, scale-independent coordinate space.</summary>
/// <remarks>The right and bottom edges are exclusive for point containment. Extents cannot be negative.</remarks>
public readonly record struct LogicalBounds
{
    /// <summary>Creates bounds from a logical origin and non-negative extents.</summary>
    /// <param name="x">The left coordinate.</param>
    /// <param name="y">The top coordinate.</param>
    /// <param name="width">The horizontal extent.</param>
    /// <param name="height">The vertical extent.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate or extent is non-finite, an extent is negative, or an edge cannot be represented.</exception>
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
    /// <summary>Gets the left coordinate in logical units.</summary>
    public double X { get; }
    /// <summary>Gets the top coordinate in logical units.</summary>
    public double Y { get; }
    /// <summary>Gets the horizontal extent in logical units.</summary>
    public double Width { get; }
    /// <summary>Gets the vertical extent in logical units.</summary>
    public double Height { get; }
    /// <summary>Gets the exclusive right edge, <see cref="X"/> plus <see cref="Width"/>.</summary>
    public double Right => X + Width;
    /// <summary>Gets the exclusive bottom edge, <see cref="Y"/> plus <see cref="Height"/>.</summary>
    public double Bottom => Y + Height;
    /// <summary>Reports whether a point lies inside these non-empty bounds.</summary>
    /// <param name="x">The point's logical horizontal coordinate.</param>
    /// <param name="y">The point's logical vertical coordinate.</param>
    /// <returns><see langword="true"/> when the point is on or after the left/top edges and before the right/bottom edges.</returns>
    public bool Contains(double x, double y) =>
        Width > 0 && Height > 0 && x >= X && x < Right && y >= Y && y < Bottom;

    /// <summary>Reports whether these bounds and another non-empty rectangle overlap with positive area.</summary>
    /// <param name="other">The rectangle to compare.</param>
    /// <returns><see langword="true"/> when the interiors overlap; touching edges alone do not intersect.</returns>
    public bool Intersects(LogicalBounds other) => Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0 &&
        X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;

    internal LogicalBounds Intersect(LogicalBounds other)
    {
        double left = Math.Max(X, other.X), top = Math.Max(Y, other.Y);
        double right = Math.Max(left, Math.Min(Right, other.Right)), bottom = Math.Max(top, Math.Min(Bottom, other.Bottom));
        return new(left, top, right - left, bottom - top);
    }
}
