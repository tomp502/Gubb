using System.Globalization;

namespace Gubb.Styling;

/// <summary>A single inset shadow with zero offsets and blur, an explicit spread and an opaque colour.</summary>
public readonly record struct InsetBoxShadow
{
    public double Spread { get; }
    public RgbColor Colour { get; }

    public InsetBoxShadow(double spread, RgbColor colour)
    {
        if (!double.IsFinite(spread) || spread < 0) throw new ArgumentOutOfRangeException(nameof(spread));
        Spread = spread;
        Colour = colour;
    }

    /// <summary>Parses the supported CSS form; 'none' returns null.</summary>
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

    public override string ToString() =>
        $"inset 0px 0px 0px {Spread.ToString("R", CultureInfo.InvariantCulture)}px #{Colour.R:x2}{Colour.G:x2}{Colour.B:x2}";
}
