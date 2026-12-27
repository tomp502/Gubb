using System.Globalization;

namespace Gubb.Styling;

/// <summary>Describes the line height used for text layout.</summary>
/// <remarks>A multiplier is resolved against the font size of each element using the inherited value.</remarks>
public readonly record struct LineHeight
{
    private readonly LineHeightKind _kind;

    private LineHeight(LineHeightKind kind, double value)
    {
        _kind = kind;
        Value = value;
    }

    /// <summary>Uses the font's normal line metrics.</summary>
    public static LineHeight Normal => default;

    /// <summary>Gets the multiplier or pixel value, or zero for <see cref="Normal"/>.</summary>
    public double Value { get; }

    /// <summary>Returns a line height multiplied by the element's font size.</summary>
    /// <param name="value">A finite, non-negative multiplier.</param>
    public static LineHeight Multiplier(double value)
    {
        ValidateNonNegative(value, nameof(value));
        return new LineHeight(LineHeightKind.Multiplier, value);
    }

    /// <summary>Returns a fixed line height in logical pixels.</summary>
    /// <param name="value">A finite, non-negative pixel value.</param>
    public static LineHeight Pixels(double value)
    {
        ValidateNonNegative(value, nameof(value));
        return new LineHeight(LineHeightKind.Pixels, value);
    }

    /// <summary>Resolves this value using the element's font size.</summary>
    /// <param name="fontSize">The element's finite, positive font size in logical pixels.</param>
    /// <returns>The line height in logical pixels, or <see langword="null"/> for normal font metrics.</returns>
    public double? Resolve(double fontSize)
    {
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));

        double? resolved = _kind switch
        {
            LineHeightKind.Normal => null,
            LineHeightKind.Multiplier => Value * fontSize,
            LineHeightKind.Pixels => Value,
            _ => throw new InvalidOperationException("The line height kind is invalid.")
        };

        if (resolved is { } pixels && !double.IsFinite(pixels))
            throw new OverflowException("The resolved line height is outside the supported numeric range.");
        return resolved;
    }

    /// <summary>Returns the canonical CSS value for this line height.</summary>
    public string ToCssString() => _kind switch
    {
        LineHeightKind.Normal => "normal",
        LineHeightKind.Multiplier => Format(Value),
        LineHeightKind.Pixels => Format(Value) + "px",
        _ => throw new InvalidOperationException("The line height kind is invalid.")
    };

    private static string Format(double value) => (value == 0 ? 0 : value).ToString("R", CultureInfo.InvariantCulture);

    private static void ValidateNonNegative(double value, string parameterName)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(parameterName);
    }

    private enum LineHeightKind : byte
    {
        Normal,
        Multiplier,
        Pixels
    }
}
