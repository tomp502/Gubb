namespace Gubb.Controls;

/// <summary>A double-precision affine mapping in Gubb's logical coordinate space.</summary>
/// <remarks>
/// A point maps to <c>(X * M11 + Y * M21 + OffsetX, X * M12 + Y * M22 + OffsetY)</c>.
/// Singular values can be represented and mapped, but cannot be captured with <c>CustomDrawingBuilder.WithTransform</c>.
/// </remarks>
public readonly record struct DrawingTransform
{
    /// <summary>Creates an affine mapping from its matrix and offset.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A matrix or offset value is not finite.</exception>
    public DrawingTransform(double m11, double m12, double m21, double m22, double offsetX, double offsetY)
    {
        if (!double.IsFinite(m11)) throw new ArgumentOutOfRangeException(nameof(m11), "Transform values must be finite.");
        if (!double.IsFinite(m12)) throw new ArgumentOutOfRangeException(nameof(m12), "Transform values must be finite.");
        if (!double.IsFinite(m21)) throw new ArgumentOutOfRangeException(nameof(m21), "Transform values must be finite.");
        if (!double.IsFinite(m22)) throw new ArgumentOutOfRangeException(nameof(m22), "Transform values must be finite.");
        if (!double.IsFinite(offsetX)) throw new ArgumentOutOfRangeException(nameof(offsetX), "Transform values must be finite.");
        if (!double.IsFinite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetY), "Transform values must be finite.");

        M11 = m11;
        M12 = m12;
        M21 = m21;
        M22 = m22;
        OffsetX = offsetX;
        OffsetY = offsetY;
    }

    /// <summary>Gets the first horizontal matrix coefficient.</summary>
    public double M11 { get; }

    /// <summary>Gets the first vertical matrix coefficient.</summary>
    public double M12 { get; }

    /// <summary>Gets the second horizontal matrix coefficient.</summary>
    public double M21 { get; }

    /// <summary>Gets the second vertical matrix coefficient.</summary>
    public double M22 { get; }

    /// <summary>Gets the horizontal offset in logical units.</summary>
    public double OffsetX { get; }

    /// <summary>Gets the vertical offset in logical units.</summary>
    public double OffsetY { get; }

    /// <summary>Gets the identity mapping.</summary>
    public static DrawingTransform Identity => new(1, 0, 0, 1, 0, 0);

    /// <summary>Creates a translation in logical units.</summary>
    public static DrawingTransform Translation(double x, double y) => new(1, 0, 0, 1, x, y);

    /// <summary>Creates independent horizontal and vertical scale factors.</summary>
    /// <remarks>Zero scale is valid as a mapping but makes it singular, so it cannot be captured.</remarks>
    public static DrawingTransform Scale(double x, double y) => new(x, 0, 0, y, 0, 0);

    /// <summary>Creates a rotation about a logical point.</summary>
    /// <param name="degrees">The clockwise angle in degrees in logical coordinates, where positive Y points down.</param>
    /// <param name="centre">The point that remains fixed by the rotation.</param>
    public static DrawingTransform Rotation(double degrees, LogicalPoint centre = default)
    {
        if (!double.IsFinite(degrees))
            throw new ArgumentOutOfRangeException(nameof(degrees), "Rotation must be finite.");

        double radians = degrees % 360 * (Math.PI / 180);
        double cosine = Math.Cos(radians);
        double sine = Math.Sin(radians);
        double offsetX = centre.X - centre.X * cosine + centre.Y * sine;
        double offsetY = centre.Y - centre.X * sine - centre.Y * cosine;
        return new(cosine, sine, -sine, cosine, offsetX, offsetY);
    }

    /// <summary>Maps a logical point through this transform.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The point or mapped result is not finite.</exception>
    public LogicalPoint Map(LogicalPoint point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new ArgumentOutOfRangeException(nameof(point), "Point coordinates must be finite.");

        double x = point.X * M11 + point.Y * M21 + OffsetX;
        double y = point.X * M12 + point.Y * M22 + OffsetY;
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new ArgumentOutOfRangeException(nameof(point), "The mapped point must be finite.");

        return new(x, y);
    }

    /// <summary>Applies this mapping, then <paramref name="next"/>.</summary>
    public DrawingTransform Then(DrawingTransform next) => new(
        M11 * next.M11 + M12 * next.M21,
        M11 * next.M12 + M12 * next.M22,
        M21 * next.M11 + M22 * next.M21,
        M21 * next.M12 + M22 * next.M22,
        OffsetX * next.M11 + OffsetY * next.M21 + next.OffsetX,
        OffsetX * next.M12 + OffsetY * next.M22 + next.OffsetY);

    /// <summary>Tries to calculate the inverse mapping.</summary>
    /// <param name="inverse">The inverse when successful; otherwise the default value.</param>
    /// <returns><see langword="true"/> when the determinant and inverse coefficients are finite and the matrix is nonsingular.</returns>
    public bool TryInverse(out DrawingTransform inverse)
    {
        double determinant = M11 * M22 - M12 * M21;
        if (!double.IsFinite(determinant) || determinant == 0)
        {
            inverse = default;
            return false;
        }

        double m11 = M22 / determinant;
        double m12 = -M12 / determinant;
        double m21 = -M21 / determinant;
        double m22 = M11 / determinant;
        double offsetX = -(OffsetX * m11 + OffsetY * m21);
        double offsetY = -(OffsetX * m12 + OffsetY * m22);
        if (!double.IsFinite(m11) || !double.IsFinite(m12) || !double.IsFinite(m21) || !double.IsFinite(m22) ||
            !double.IsFinite(offsetX) || !double.IsFinite(offsetY))
        {
            inverse = default;
            return false;
        }

        inverse = new(m11, m12, m21, m22, offsetX, offsetY);
        return true;
    }
}
