namespace Gubb.Settings;

/// <summary>Identifies the scalar type stored by a <see cref="SettingsValue"/>.</summary>
public enum SettingsValueKind
{
    /// <summary>A string; <see cref="SettingsStore"/> checks its UTF-16 and length before saving.</summary>
    String,
    /// <summary>A Boolean value.</summary>
    Boolean,
    /// <summary>A signed 64-bit integer.</summary>
    Int64,
    /// <summary>A finite double-precision value.</summary>
    Double
}

/// <summary>A typed scalar value that <see cref="SettingsStore"/> can persist.</summary>
/// <remarks>Create values with the <c>From</c> methods; their kind is retained when the value is saved and loaded.</remarks>
public readonly struct SettingsValue : IEquatable<SettingsValue>
{
    private readonly object _value;

    private SettingsValue(SettingsValueKind kind, object value)
    {
        Kind = kind;
        _value = value;
    }

    /// <summary>Gets the scalar type used by the matching <c>As</c> method.</summary>
    public SettingsValueKind Kind { get; }

    /// <summary>Returns this value as a string.</summary>
    /// <returns>The string stored in this value.</returns>
    /// <exception cref="InvalidOperationException">This value was created with a different kind.</exception>
    public string AsString() => Kind == SettingsValueKind.String && _value is string value ? value : throw WrongKind();

    /// <summary>Returns this value as a Boolean.</summary>
    /// <returns>The Boolean stored in this value.</returns>
    /// <exception cref="InvalidOperationException">This value was created with a different kind.</exception>
    public bool AsBoolean() => Kind == SettingsValueKind.Boolean ? (bool)_value : throw WrongKind();

    /// <summary>Returns this value as a signed 64-bit integer.</summary>
    /// <returns>The integer stored in this value.</returns>
    /// <exception cref="InvalidOperationException">This value was created with a different kind.</exception>
    public long AsInt64() => Kind == SettingsValueKind.Int64 ? (long)_value : throw WrongKind();

    /// <summary>Returns this value as a finite double-precision number.</summary>
    /// <returns>The number stored in this value.</returns>
    /// <exception cref="InvalidOperationException">This value was created with a different kind.</exception>
    public double AsDouble() => Kind == SettingsValueKind.Double ? (double)_value : throw WrongKind();

    /// <summary>Creates a string setting value.</summary>
    /// <param name="value">A non-null string. A <see cref="SettingsStore"/> validates its length and UTF-16 when saving.</param>
    /// <returns>A value whose <see cref="Kind"/> is <see cref="SettingsValueKind.String"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public static SettingsValue From(string value) => new(SettingsValueKind.String, value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a Boolean setting value.</summary>
    /// <param name="value">The value to store.</param>
    /// <returns>A value whose <see cref="Kind"/> is <see cref="SettingsValueKind.Boolean"/>.</returns>
    public static SettingsValue From(bool value) => new(SettingsValueKind.Boolean, value);

    /// <summary>Creates a signed 64-bit integer setting value.</summary>
    /// <param name="value">The value to store.</param>
    /// <returns>A value whose <see cref="Kind"/> is <see cref="SettingsValueKind.Int64"/>.</returns>
    public static SettingsValue From(long value) => new(SettingsValueKind.Int64, value);

    /// <summary>Creates a double-precision setting value.</summary>
    /// <param name="value">A finite number to store.</param>
    /// <returns>A value whose <see cref="Kind"/> is <see cref="SettingsValueKind.Double"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is NaN or infinite.</exception>
    public static SettingsValue From(double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "Settings doubles must be finite.");
        return new(SettingsValueKind.Double, value);
    }

    internal bool IsValid => Kind switch
    {
        SettingsValueKind.String => _value is string,
        SettingsValueKind.Boolean => _value is bool,
        SettingsValueKind.Int64 => _value is long,
        SettingsValueKind.Double => _value is double value && double.IsFinite(value),
        _ => false
    };

    /// <summary>Determines whether this value has the same kind and scalar value as <paramref name="other"/>.</summary>
    /// <param name="other">The value to compare.</param>
    public bool Equals(SettingsValue other) => Kind == other.Kind && Equals(_value, other._value);

    /// <summary>Determines whether the specified object is an equal <see cref="SettingsValue"/>.</summary>
    /// <param name="obj">The object to compare with this value.</param>
    /// <returns><see langword="true"/> when <paramref name="obj"/> is a <see cref="SettingsValue"/> with the same kind and scalar value.</returns>
    public override bool Equals(object? obj) => obj is SettingsValue other && Equals(other);

    /// <summary>Returns a hash code for this value's kind and scalar value.</summary>
    public override int GetHashCode() => HashCode.Combine(Kind, _value);

    private InvalidOperationException WrongKind() => new($"The value is {Kind}.");
}
