using System.Globalization;

namespace Gubb.Styling;

/// <summary>A single CSS box shadow with finite pixel geometry and an RGBA colour.</summary>
public readonly record struct BoxShadow
{
    /// <summary>Gets the horizontal offset in pixels.</summary>
    public double OffsetX { get; }
    /// <summary>Gets the vertical offset in pixels.</summary>
    public double OffsetY { get; }
    /// <summary>Gets the non-negative blur radius in pixels.</summary>
    public double Blur { get; }
    /// <summary>Gets the signed spread in pixels.</summary>
    public double Spread { get; }
    /// <summary>Gets the shadow colour including alpha.</summary>
    public RgbaColor Colour { get; }
    /// <summary>Gets whether the shadow is inset.</summary>
    public bool Inset { get; }

    /// <summary>Creates a shadow with the supplied offsets, blur, spread, colour and inset mode.</summary>
    public BoxShadow(double offsetX, double offsetY, double blur, double spread, RgbaColor colour, bool inset = false)
    {
        if (!double.IsFinite(offsetX)) throw new ArgumentOutOfRangeException(nameof(offsetX));
        if (!double.IsFinite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetY));
        if (!double.IsFinite(blur) || blur < 0) throw new ArgumentOutOfRangeException(nameof(blur));
        if (!double.IsFinite(spread)) throw new ArgumentOutOfRangeException(nameof(spread));
        OffsetX = offsetX;
        OffsetY = offsetY;
        Blur = blur;
        Spread = spread;
        Colour = colour;
        Inset = inset;
    }

    /// <summary>Parses one bounded CSS box-shadow value; <c>none</c> returns null.</summary>
    /// <param name="value">A single shadow with pixel lengths and a supported CSS solid colour.</param>
    /// <returns>The parsed shadow, or null for <c>none</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="FormatException">The value has unsupported syntax or invalid components.</exception>
    public static BoxShadow? Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string[] parts = SplitComponents(value);
        if (parts is [string none] && none.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        bool inset = parts.Length > 0 && parts[0].Equals("inset", StringComparison.OrdinalIgnoreCase);
        int first = inset ? 1 : 0;
        int lengths = parts.Length - first - 1;
        if (lengths is < 2 or > 4) throw Invalid();
        double x = Length(parts[first], allowNegative: true);
        double y = Length(parts[first + 1], allowNegative: true);
        double blur = lengths >= 3 ? Length(parts[first + 2], allowNegative: false) : 0;
        double spread = lengths >= 4 ? Length(parts[first + 3], allowNegative: true) : 0;
        RgbaColor colour = ParseColour(parts[^1]);
        return new BoxShadow(x, y, blur, spread, colour, inset);

        static double Length(string text, bool allowNegative)
        {
            bool hasPixels = text.EndsWith("px", StringComparison.OrdinalIgnoreCase);
            ReadOnlySpan<char> numberText = hasPixels ? text.AsSpan(0, text.Length - 2) : text.AsSpan();
            if (!hasPixels && double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out double unitless) && unitless == 0) return 0;
            if (!hasPixels || !double.TryParse(numberText, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number) ||
                !allowNegative && number < 0) throw Invalid();
            return number;
        }

        static RgbaColor ParseColour(string text)
        {
            if (CssSelectedValueParser.ParseSolidColour(text) is { } colour) return colour;
            throw Invalid();
        }

        static FormatException Invalid() => new("box-shadow supports one shadow with pixel offsets, non-negative pixel blur, pixel spread, and a supported CSS solid colour.");
    }

    private static string[] SplitComponents(string value)
    {
        var tokens = CssAuthoredTokens.Create(value, Math.Max(1, value.Length), Math.Max(1, value.Length)).Tokens;
        var parts = new List<string>();
        int start = -1;
        int depth = 0;
        foreach (CssAuthoredToken token in tokens)
        {
            if (token.Kind == CssAuthoredTokenKind.Whitespace && depth == 0)
            {
                if (start >= 0) parts.Add(value[start..token.Start]);
                start = -1;
                continue;
            }
            if (start < 0) start = token.Start;
            if (token.Kind == CssAuthoredTokenKind.Function ||
                token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is "(" or "[" or "{") depth++;
            else if (token.Kind == CssAuthoredTokenKind.Punctuation && token.Text is ")" or "]" or "}") depth--;
        }
        if (start >= 0) parts.Add(value[start..]);
        return parts.ToArray();
    }

    /// <summary>Formats this shadow as a canonical single-shadow CSS value.</summary>
    public override string ToString()
    {
        string colour = Colour.A == byte.MaxValue
            ? $"#{Colour.R:x2}{Colour.G:x2}{Colour.B:x2}"
            : $"#{Colour.R:x2}{Colour.G:x2}{Colour.B:x2}{Colour.A:x2}";
        string prefix = Inset ? "inset " : "";
        string offsetX = OffsetX.ToString("R", CultureInfo.InvariantCulture);
        string offsetY = OffsetY.ToString("R", CultureInfo.InvariantCulture);
        string blur = Blur.ToString("R", CultureInfo.InvariantCulture);
        string spread = Spread.ToString("R", CultureInfo.InvariantCulture);
        return $"{prefix}{offsetX}px {offsetY}px {blur}px {spread}px {colour}";
    }
}
