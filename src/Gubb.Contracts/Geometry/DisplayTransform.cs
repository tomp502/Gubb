namespace Gubb.Controls;

/// <summary>A scale and translation applied to display geometry without changing layout geometry.</summary>
internal readonly record struct DisplayTransform(double ScaleX, double ScaleY, double TranslateX, double TranslateY)
{
    internal static DisplayTransform Identity => new(1, 1, 0, 0);

    internal bool IsIdentity => ScaleX == 1 && ScaleY == 1 && TranslateX == 0 && TranslateY == 0;

    internal bool IsInvertible => double.IsFinite(ScaleX) && double.IsFinite(ScaleY) && ScaleX != 0 && ScaleY != 0;

    internal LogicalBounds Map(LogicalBounds bounds)
    {
        (double left, double right) = MapAxis(bounds.X, bounds.Right, ScaleX, TranslateX);
        (double top, double bottom) = MapAxis(bounds.Y, bounds.Bottom, ScaleY, TranslateY);
        return new(left, top, right - left, bottom - top);
    }

    internal LogicalBounds InverseMap(LogicalBounds bounds)
    {
        if (!IsInvertible)
            throw new InvalidOperationException("A display transform with a zero or non-finite scale cannot be inverted.");

        (double left, double right) = MapAxis(bounds.X, bounds.Right, 1 / ScaleX, -TranslateX / ScaleX);
        (double top, double bottom) = MapAxis(bounds.Y, bounds.Bottom, 1 / ScaleY, -TranslateY / ScaleY);
        return new(left, top, right - left, bottom - top);
    }

    internal (double X, double Y) Map(double x, double y) =>
        (ScaleX * x + TranslateX, ScaleY * y + TranslateY);

    internal (double X, double Y) InverseMap(double x, double y)
    {
        if (!IsInvertible)
            throw new InvalidOperationException("A display transform with a zero or non-finite scale cannot be inverted.");

        return ((x - TranslateX) / ScaleX, (y - TranslateY) / ScaleY);
    }

    /// <summary>Composes this parent transform after a child transform.</summary>
    internal DisplayTransform Compose(DisplayTransform child) => new(
        ScaleX * child.ScaleX,
        ScaleY * child.ScaleY,
        ScaleX * child.TranslateX + TranslateX,
        ScaleY * child.TranslateY + TranslateY);

    private static (double Minimum, double Maximum) MapAxis(double start, double end, double scale, double translate)
    {
        double first = start * scale + translate;
        double second = end * scale + translate;
        return (Math.Min(first, second), Math.Max(first, second));
    }
}
