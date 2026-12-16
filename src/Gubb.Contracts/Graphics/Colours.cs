namespace Gubb.Styling;

/// <summary>An opaque colour represented by red, green and blue bytes.</summary>
/// <param name="R">The red channel, from 0 through 255.</param>
/// <param name="G">The green channel, from 0 through 255.</param>
/// <param name="B">The blue channel, from 0 through 255.</param>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    /// <summary>Gets opaque white, with every channel set to 255.</summary>
    public static RgbColor White { get; } = new(byte.MaxValue, byte.MaxValue, byte.MaxValue);
}

/// <summary>A colour represented by red, green, blue and alpha bytes.</summary>
/// <remarks>An alpha value of 0 is transparent and 255 is fully opaque.</remarks>
/// <param name="R">The red channel, from 0 through 255.</param>
/// <param name="G">The green channel, from 0 through 255.</param>
/// <param name="B">The blue channel, from 0 through 255.</param>
/// <param name="A">The alpha channel, from 0 through 255.</param>
public readonly record struct RgbaColor(byte R, byte G, byte B, byte A);
