namespace Gubb.Settings;

public enum SettingsValueKind
{
    String,
    Boolean,
    Int64,
    Double
}

public readonly struct SettingsValue : IEquatable<SettingsValue>
{
    private readonly object _value;

    private SettingsValue(SettingsValueKind kind, object value)
    {
        Kind = kind;
        _value = value;
    }

    public SettingsValueKind Kind { get; }
    public string AsString() => Kind == SettingsValueKind.String && _value is string value ? value : throw WrongKind();
    public bool AsBoolean() => Kind == SettingsValueKind.Boolean ? (bool)_value : throw WrongKind();
    public long AsInt64() => Kind == SettingsValueKind.Int64 ? (long)_value : throw WrongKind();
    public double AsDouble() => Kind == SettingsValueKind.Double ? (double)_value : throw WrongKind();

    public static SettingsValue From(string value) => new(SettingsValueKind.String, value ?? throw new ArgumentNullException(nameof(value)));
    public static SettingsValue From(bool value) => new(SettingsValueKind.Boolean, value);
    public static SettingsValue From(long value) => new(SettingsValueKind.Int64, value);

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

    public bool Equals(SettingsValue other) => Kind == other.Kind && Equals(_value, other._value);
    public override bool Equals(object? obj) => obj is SettingsValue other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, _value);

    private InvalidOperationException WrongKind() => new($"The value is {Kind}.");
}
