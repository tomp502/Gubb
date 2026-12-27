using System.Globalization;

namespace Gubb.Styling;

/// <summary>A CSS font weight from 1 through 1000.</summary>
public readonly record struct FontWeight
{
    private readonly double _value;

    /// <summary>Creates a font weight in the inclusive CSS range 1 through 1000.</summary>
    /// <param name="value">The requested font weight.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite or is outside the supported range.</exception>
    public FontWeight(double value)
    {
        if (!double.IsFinite(value) || value is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "A font weight must be finite and between 1 and 1000.");
        }

        _value = value == 400 ? 0 : value;
    }

    /// <summary>Gets the requested CSS font weight.</summary>
    public double Value => _value == 0 ? 400 : _value;

    /// <summary>Gets the normal font weight, 400.</summary>
    public static FontWeight Normal { get; } = new(400);

    /// <summary>Gets the medium font weight, 500.</summary>
    public static FontWeight Medium { get; } = new(500);

    /// <summary>Gets the semi-bold font weight, 600.</summary>
    public static FontWeight SemiBold { get; } = new(600);

    /// <summary>Gets the bold font weight, 700.</summary>
    public static FontWeight Bold { get; } = new(700);

    /// <summary>Finds the available weight CSS Fonts uses to represent this requested weight.</summary>
    /// <param name="available">The unordered, non-empty set of available weights.</param>
    /// <returns>The matching available weight.</returns>
    /// <exception cref="ArgumentException">The available set is empty.</exception>
    internal FontWeight Match(ReadOnlySpan<FontWeight> available)
    {
        if (available.IsEmpty)
        {
            throw new ArgumentException("At least one font weight must be available.", nameof(available));
        }

        double requested = Value;
        FontWeight? lower = null;
        FontWeight? higher = null;

        foreach (FontWeight candidate in available)
        {
            double weight = candidate.Value;
            if (weight == requested)
            {
                return candidate;
            }

            if (weight < requested && (lower is null || weight > lower.Value.Value))
            {
                lower = candidate;
            }
            else if (weight > requested && (higher is null || weight < higher.Value.Value))
            {
                higher = candidate;
            }
        }

        if (lower is null)
        {
            return higher!.Value;
        }

        if (higher is null)
        {
            return lower.Value;
        }

        // From 400 through 500, search upwards only as far as 500 before looking below the request.
        bool chooseHigher = requested > 500 || (requested >= 400 && higher.Value.Value <= 500);
        return chooseHigher ? higher.Value : lower.Value;
    }

    /// <inheritdoc />
    public override string ToString() => Value switch
    {
        400 => "normal",
        700 => "bold",
        _ => Value.ToString("R", CultureInfo.InvariantCulture)
    };
}
