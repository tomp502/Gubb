using System.Globalization;

namespace Gubb.Styling;

/// <summary>A single inset shadow with zero offsets and blur, an explicit spread and an opaque colour.</summary>
/// <remarks>The supported value is <c>inset 0px 0px 0px &lt;spread&gt;px #RRGGBB</c>; other shadow forms are not represented.</remarks>
public readonly record struct InsetBoxShadow
{
    /// <summary>Gets the non-negative spread in logical pixels.</summary>
    public double Spread { get; }
    /// <summary>Gets the opaque RGB shadow colour.</summary>
    public RgbColor Colour { get; }

    /// <summary>Creates the supported inset shadow value.</summary>
    /// <param name="spread">A finite, non-negative spread in logical pixels.</param>
    /// <param name="colour">The opaque shadow colour.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="spread"/> is negative or non-finite.</exception>
    public InsetBoxShadow(double spread, RgbColor colour)
    {
        if (!double.IsFinite(spread) || spread < 0) throw new ArgumentOutOfRangeException(nameof(spread));
        Spread = spread;
        Colour = colour;
    }

    /// <summary>Parses the supported CSS form; <c>none</c> returns null.</summary>
    /// <param name="value">Either <c>none</c> or <c>inset 0px 0px 0px &lt;spread&gt;px #RRGGBB</c>.</param>
    /// <returns>The parsed shadow, or null for <c>none</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="FormatException">The text uses an unsupported shadow form or invalid spread/colour.</exception>
    public static InsetBoxShadow? Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string[] parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && parts[0].Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        if (parts.Length != 6 || !parts[0].Equals("inset", StringComparison.OrdinalIgnoreCase) ||
            !IsZero(parts[1]) || !IsZero(parts[2]) || !IsZero(parts[3]) ||
            !parts[4].EndsWith("px", StringComparison.OrdinalIgnoreCase) ||
            !double.TryParse(parts[4][..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double spread) ||
            !double.IsFinite(spread) || spread < 0 || parts[5].Length != 7 || parts[5][0] != '#' ||
            !uint.TryParse(parts[5].AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
            throw new FormatException("box-shadow supports only none or inset 0px 0px 0px <non-negative px spread> #RRGGBB.");
        return new InsetBoxShadow(spread, new RgbColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

        static bool IsZero(string token)
        {
            if (token.EndsWith("px", StringComparison.OrdinalIgnoreCase)) token = token[..^2];
            return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number == 0;
        }
    }

    /// <summary>Formats this value in the supported inset CSS form.</summary>
    public override string ToString() =>
        $"inset 0px 0px 0px {Spread.ToString("R", CultureInfo.InvariantCulture)}px #{Colour.R:x2}{Colour.G:x2}{Colour.B:x2}";
}
