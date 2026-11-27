using System.Collections.ObjectModel;

namespace Gubb.Styling;

/// <summary>A single opaque stop in a vertical CSS gradient.</summary>
public readonly record struct CssGradientStop
{
    public double Offset { get; }
    public RgbColor Colour { get; }

    public CssGradientStop(double offset, RgbColor colour)
    {
        Offset = double.IsFinite(offset) && offset is >= 0 and <= 1
            ? offset
            : throw new ArgumentOutOfRangeException(nameof(offset));
        Colour = colour;
    }
}

/// <summary>An immutable, structurally comparable vertical CSS gradient.</summary>
public sealed class CssVerticalGradient : IEquatable<CssVerticalGradient>
{
    private readonly ReadOnlyCollection<CssGradientStop> _stops;

    public IReadOnlyList<CssGradientStop> Stops => _stops;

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

    public bool Equals(CssVerticalGradient? other) => other is not null && _stops.SequenceEqual(other._stops);
    public override bool Equals(object? obj) => obj is CssVerticalGradient other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (CssGradientStop stop in _stops) hash.Add(stop);
        return hash.ToHashCode();
    }

    internal string ToCanonicalString() => string.Join("|", _stops.Select(stop =>
        $"{stop.Colour.R:x2}{stop.Colour.G:x2}{stop.Colour.B:x2}@{stop.Offset.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"));

    public override string ToString() => ToCanonicalString();
}
