using System.Collections.ObjectModel;

namespace Gubb.Styling;

/// <summary>A single opaque colour stop in a vertical CSS gradient.</summary>
public readonly record struct CssGradientStop
{
    /// <summary>Gets the stop position from 0 at the top to 1 at the bottom.</summary>
    public double Offset { get; }
    /// <summary>Gets the stop's opaque colour.</summary>
    public RgbColor Colour { get; }

    /// <summary>Creates a stop at a normalised position in the gradient.</summary>
    /// <param name="offset">A finite value from 0 through 1.</param>
    /// <param name="colour">The opaque RGB colour at this position.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is not finite or is outside 0 through 1.</exception>
    public CssGradientStop(double offset, RgbColor colour)
    {
        Offset = double.IsFinite(offset) && offset is >= 0 and <= 1
            ? offset
            : throw new ArgumentOutOfRangeException(nameof(offset));
        Colour = colour;
    }
}

/// <summary>An immutable, structurally comparable vertical CSS gradient.</summary>
/// <remarks>Stops are copied when constructed and must be ordered from top to bottom.</remarks>
public sealed class CssVerticalGradient : IEquatable<CssVerticalGradient>
{
    private readonly ReadOnlyCollection<CssGradientStop> _stops;

    /// <summary>Gets the copied gradient stops in top-to-bottom order.</summary>
    public IReadOnlyList<CssGradientStop> Stops => _stops;

    /// <summary>Creates a vertical gradient from two to eight non-decreasing stops.</summary>
    /// <param name="stops">The source stops, copied during construction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stops"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There are fewer than two or more than eight stops, an offset is invalid, or offsets decrease.</exception>
    public CssVerticalGradient(IEnumerable<CssGradientStop> stops)
    {
        ArgumentNullException.ThrowIfNull(stops);
        var collected = new List<CssGradientStop>(8);
        using (IEnumerator<CssGradientStop> enumerator = stops.GetEnumerator())
        {
            while (enumerator.MoveNext())
            {
                if (collected.Count == 8)
                    throw new ArgumentException("A vertical gradient requires two to eight non-decreasing stops.", nameof(stops));
                collected.Add(enumerator.Current);
            }
        }
        CssGradientStop[] copy = collected.ToArray();
        if (copy.Length < 2 || copy.Any(stop => !double.IsFinite(stop.Offset) || stop.Offset is < 0 or > 1) ||
            copy.Zip(copy.Skip(1)).Any(pair => pair.First.Offset > pair.Second.Offset))
            throw new ArgumentException("A vertical gradient requires two to eight non-decreasing stops.", nameof(stops));
        _stops = Array.AsReadOnly(copy);
    }

    /// <summary>Compares this gradient with another by stop values and order.</summary>
    /// <param name="other">The gradient to compare.</param>
    /// <returns><see langword="true"/> when both gradients contain the same ordered stops.</returns>
    public bool Equals(CssVerticalGradient? other) => other is not null && _stops.SequenceEqual(other._stops);
    /// <summary>Compares this gradient with another object by ordered stop values.</summary>
    public override bool Equals(object? obj) => obj is CssVerticalGradient other && Equals(other);
    /// <summary>Returns a hash code derived from the ordered stops.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (CssGradientStop stop in _stops) hash.Add(stop);
        return hash.ToHashCode();
    }

    internal string ToCanonicalString() => string.Join("|", _stops.Select(stop =>
        $"{stop.Colour.R:x2}{stop.Colour.G:x2}{stop.Colour.B:x2}@{stop.Offset.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"));

    /// <summary>Returns the canonical stop representation used for diagnostics.</summary>
    public override string ToString() => ToCanonicalString();
}
