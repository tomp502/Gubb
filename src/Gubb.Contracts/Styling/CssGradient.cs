using System.Collections.ObjectModel;
using System.Globalization;

namespace Gubb.Styling;

/// <summary>A supported linear or radial gradient geometry.</summary>
public enum CssGradientKind
{
    /// <summary>A linear gradient with an explicit angle.</summary>
    Linear,
    /// <summary>A linear gradient directed towards the top left.</summary>
    ToTopLeft,
    /// <summary>A linear gradient directed towards the top right.</summary>
    ToTopRight,
    /// <summary>A linear gradient directed towards the bottom right.</summary>
    ToBottomRight,
    /// <summary>A linear gradient directed towards the bottom left.</summary>
    ToBottomLeft,
    /// <summary>A circular radial gradient.</summary>
    Circle,
    /// <summary>An elliptical radial gradient.</summary>
    Ellipse
}

/// <summary>A colour stop in a CSS gradient.</summary>
public readonly record struct CssGradientStop
{
    /// <summary>Gets the stop position from 0 through 1.</summary>
    public double Offset { get; }
    /// <summary>Gets the stop's RGBA colour.</summary>
    public RgbaColor Colour { get; }

    /// <summary>Creates a stop at a normalised position in the gradient.</summary>
    /// <param name="offset">A finite value from 0 through 1.</param>
    /// <param name="colour">The RGBA colour at this position.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is not finite or is outside 0 through 1.</exception>
    public CssGradientStop(double offset, RgbaColor colour)
    {
        Offset = double.IsFinite(offset) && offset is >= 0 and <= 1
            ? offset
            : throw new ArgumentOutOfRangeException(nameof(offset));
        Colour = colour;
    }
}

/// <summary>An immutable, structurally comparable CSS gradient.</summary>
/// <remarks>Stops are copied when constructed and must be ordered by non-decreasing offset.</remarks>
public sealed class CssGradient : IEquatable<CssGradient>
{
    private readonly ReadOnlyCollection<CssGradientStop> _stops;

    /// <summary>Gets the gradient geometry.</summary>
    public CssGradientKind Kind { get; }

    /// <summary>Gets the linear angle in degrees, measured clockwise from up and normalised to 0 through less than 360.</summary>
    /// <remarks>Linear gradients created with the stop-only constructor use 180 degrees.</remarks>
    public double AngleDegrees { get; }

    /// <summary>Gets the radial centre's normalised horizontal coordinate.</summary>
    public double CentreX { get; }

    /// <summary>Gets the radial centre's normalised vertical coordinate.</summary>
    public double CentreY { get; }

    /// <summary>Gets the copied gradient stops in non-decreasing offset order.</summary>
    public IReadOnlyList<CssGradientStop> Stops => _stops;

    /// <summary>Creates the existing top-to-bottom linear gradient from two to eight stops.</summary>
    /// <param name="stops">The source stops, copied during construction.</param>
    public CssGradient(IEnumerable<CssGradientStop> stops)
        : this(CssGradientKind.Linear, 180, .5, .5, stops)
    {
    }

    /// <summary>Creates a linear gradient at an angle measured clockwise from up.</summary>
    /// <param name="angleDegrees">A finite angle in degrees; values are normalised to 0 through less than 360.</param>
    /// <param name="stops">The source stops, copied during construction.</param>
    public static CssGradient Linear(double angleDegrees, IEnumerable<CssGradientStop> stops) =>
        new(CssGradientKind.Linear, angleDegrees, .5, .5, stops);

    /// <summary>Creates a diagonal linear gradient or a centred radial gradient.</summary>
    /// <param name="kind">A diagonal direction, <see cref="CssGradientKind.Circle"/> or <see cref="CssGradientKind.Ellipse"/>.</param>
    /// <param name="stops">The source stops, copied during construction.</param>
    public CssGradient(CssGradientKind kind, IEnumerable<CssGradientStop> stops)
        : this(kind, 180, .5, .5, stops)
    {
        if (kind == CssGradientKind.Linear)
            throw new ArgumentException("Use the angle constructor for a linear gradient.", nameof(kind));
    }

    /// <summary>Creates a radial gradient at a normalised centre.</summary>
    /// <param name="kind">The radial shape, <see cref="CssGradientKind.Circle"/> or <see cref="CssGradientKind.Ellipse"/>.</param>
    /// <param name="centreX">A finite horizontal coordinate from 0 through 1.</param>
    /// <param name="centreY">A finite vertical coordinate from 0 through 1.</param>
    /// <param name="stops">The source stops, copied during construction.</param>
    public CssGradient(CssGradientKind kind, double centreX, double centreY, IEnumerable<CssGradientStop> stops)
        : this(kind, 180, centreX, centreY, stops)
    {
        if (kind is not (CssGradientKind.Circle or CssGradientKind.Ellipse))
            throw new ArgumentException("A centre can only be supplied for a radial gradient.", nameof(kind));
    }

    private CssGradient(CssGradientKind kind, double angleDegrees, double centreX, double centreY,
        IEnumerable<CssGradientStop> stops)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!double.IsFinite(angleDegrees))
            throw new ArgumentOutOfRangeException(nameof(angleDegrees));
        if (!double.IsFinite(centreX) || centreX is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(centreX));
        if (!double.IsFinite(centreY) || centreY is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(centreY));

        ArgumentNullException.ThrowIfNull(stops);
        var collected = new List<CssGradientStop>(8);
        using (IEnumerator<CssGradientStop> enumerator = stops.GetEnumerator())
        {
            while (enumerator.MoveNext())
            {
                if (collected.Count == 8)
                    throw new ArgumentException("A gradient requires two to eight non-decreasing stops.", nameof(stops));
                collected.Add(enumerator.Current);
            }
        }
        CssGradientStop[] copy = collected.ToArray();
        if (copy.Length < 2 || copy.Any(stop => !double.IsFinite(stop.Offset) || stop.Offset is < 0 or > 1) ||
            copy.Zip(copy.Skip(1)).Any(pair => pair.First.Offset > pair.Second.Offset))
            throw new ArgumentException("A gradient requires two to eight non-decreasing stops.", nameof(stops));

        Kind = kind;
        AngleDegrees = NormaliseAngle(angleDegrees);
        CentreX = centreX;
        CentreY = centreY;
        _stops = Array.AsReadOnly(copy);
    }

    /// <summary>Compares this gradient with another by geometry and ordered stop values.</summary>
    public bool Equals(CssGradient? other) => other is not null && Kind == other.Kind &&
        AngleDegrees.Equals(other.AngleDegrees) && CentreX.Equals(other.CentreX) && CentreY.Equals(other.CentreY) &&
        _stops.SequenceEqual(other._stops);

    /// <summary>Compares this gradient with another object by geometry and ordered stop values.</summary>
    public override bool Equals(object? obj) => obj is CssGradient other && Equals(other);

    /// <summary>Returns a hash code derived from geometry and ordered stops.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        hash.Add(AngleDegrees);
        hash.Add(CentreX);
        hash.Add(CentreY);
        for (int i = 0; i < _stops.Count; i++)
            hash.Add(_stops[i]);

        return hash.ToHashCode();
    }

    internal string ToCanonicalString()
    {
        string stops = string.Join("|", _stops.Select(stop =>
            $"{stop.Colour.R:x2}{stop.Colour.G:x2}{stop.Colour.B:x2}{stop.Colour.A:x2}@{stop.Offset.ToString("R", CultureInfo.InvariantCulture)}"));
        string? geometry = Kind switch
        {
            CssGradientKind.Linear when AngleDegrees != 180 => $"linear:{AngleDegrees.ToString("R", CultureInfo.InvariantCulture)};",
            CssGradientKind.ToTopLeft => "top-left;",
            CssGradientKind.ToTopRight => "top-right;",
            CssGradientKind.ToBottomRight => "bottom-right;",
            CssGradientKind.ToBottomLeft => "bottom-left;",
            CssGradientKind.Circle => $"circle:{CentreX.ToString("R", CultureInfo.InvariantCulture)},{CentreY.ToString("R", CultureInfo.InvariantCulture)};",
            CssGradientKind.Ellipse => $"ellipse:{CentreX.ToString("R", CultureInfo.InvariantCulture)},{CentreY.ToString("R", CultureInfo.InvariantCulture)};",
            _ => null
        };
        return geometry is null ? stops : geometry + stops;
    }

    internal static CssGradient ParseCanonical(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        CssGradientKind kind = CssGradientKind.Linear;
        double angle = 180;
        double centreX = .5;
        double centreY = .5;
        string stopPayload = value;
        int geometrySeparator = value.IndexOf(';');
        if (geometrySeparator >= 0)
        {
            string geometry = value[..geometrySeparator];
            stopPayload = value[(geometrySeparator + 1)..];
            if (geometry.StartsWith("linear:", StringComparison.Ordinal))
            {
                if (!double.TryParse(geometry.AsSpan(7), NumberStyles.Float, CultureInfo.InvariantCulture, out angle) ||
                    !double.IsFinite(angle) || angle is < 0 or >= 360)
                    throw new FormatException("The compiled gradient angle is not canonical.");
            }
            else if (geometry is "top-left" or "top-right" or "bottom-right" or "bottom-left")
            {
                kind = geometry switch
                {
                    "top-left" => CssGradientKind.ToTopLeft,
                    "top-right" => CssGradientKind.ToTopRight,
                    "bottom-right" => CssGradientKind.ToBottomRight,
                    _ => CssGradientKind.ToBottomLeft
                };
            }
            else if (geometry.StartsWith("circle:", StringComparison.Ordinal) || geometry.StartsWith("ellipse:", StringComparison.Ordinal))
            {
                int colon = geometry.IndexOf(':');
                string[] coordinates = geometry[(colon + 1)..].Split(',');
                if (coordinates.Length != 2 ||
                    !double.TryParse(coordinates[0], NumberStyles.Float, CultureInfo.InvariantCulture, out centreX) ||
                    !double.TryParse(coordinates[1], NumberStyles.Float, CultureInfo.InvariantCulture, out centreY) ||
                    !double.IsFinite(centreX) || centreX is < 0 or > 1 || !double.IsFinite(centreY) || centreY is < 0 or > 1)
                    throw new FormatException("The compiled radial gradient centre is not canonical.");
                kind = geometry.StartsWith("circle:", StringComparison.Ordinal) ? CssGradientKind.Circle : CssGradientKind.Ellipse;
            }
            else
                throw new FormatException("The compiled gradient geometry is not canonical.");
        }

        string[] stops = stopPayload.Split('|');
        if (stops.Length is < 2 or > 8) throw new FormatException("The compiled gradient has an invalid stop count.");
        var parsed = new List<CssGradientStop>(stops.Length);
        double previous = 0;
        foreach (string stop in stops)
        {
            int separator = stop.IndexOf('@');
            if (separator != 8 || stop.Length <= separator + 1 ||
                !byte.TryParse(stop.AsSpan(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte r) ||
                !byte.TryParse(stop.AsSpan(2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte g) ||
                !byte.TryParse(stop.AsSpan(4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte b) ||
                !byte.TryParse(stop.AsSpan(6, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte a) ||
                !double.TryParse(stop.AsSpan(separator + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double offset) ||
                !double.IsFinite(offset) || offset is < 0 or > 1 || offset < previous)
                throw new FormatException("The compiled gradient stop payload is not canonical.");
            parsed.Add(new(offset, new RgbaColor(r, g, b, a)));
            previous = offset;
        }

        CssGradient gradient = kind switch
        {
            CssGradientKind.Linear => Linear(angle, parsed),
            CssGradientKind.Circle or CssGradientKind.Ellipse => new CssGradient(kind, centreX, centreY, parsed),
            _ => new CssGradient(kind, parsed)
        };
        if (gradient.ToCanonicalString() != value)
            throw new FormatException("The compiled gradient is not canonical.");
        return gradient;
    }

    private static double NormaliseAngle(double angleDegrees)
    {
        double normalised = angleDegrees % 360;
        if (normalised == 0) return 0;

        double positive = normalised < 0 ? normalised + 360 : normalised;
        return positive >= 360 ? 0 : positive;
    }

    /// <summary>Returns the canonical gradient representation used for diagnostics.</summary>
    public override string ToString() => ToCanonicalString();
}
