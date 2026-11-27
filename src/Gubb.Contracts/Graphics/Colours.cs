namespace Gubb.Styling;

/// <summary>An opaque RGB colour value.</summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static RgbColor White { get; } = new(byte.MaxValue, byte.MaxValue, byte.MaxValue);
}

public readonly record struct RgbaColor(byte R, byte G, byte B, byte A);
