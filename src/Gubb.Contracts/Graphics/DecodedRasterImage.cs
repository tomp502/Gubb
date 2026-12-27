namespace Gubb.Assets;

/// <summary>Immutable, decoded RGBA8 pixels borrowed by renderer operations.</summary>
internal sealed class DecodedRasterImage
{
    private readonly byte[] _rgbaPixels;

    internal DecodedRasterImage(int width, int height, ReadOnlySpan<byte> rgbaPixels)
    {
        Validate(width, height, rgbaPixels.Length);
        Width = width;
        Height = height;
        _rgbaPixels = rgbaPixels.ToArray();
    }

    private DecodedRasterImage(int width, int height, byte[] rgbaPixels)
    {
        Validate(width, height, rgbaPixels.Length);
        Width = width;
        Height = height;
        _rgbaPixels = rgbaPixels;
    }

    // The caller must relinquish its mutable reference after this transfer.
    internal static DecodedRasterImage TakeOwnership(int width, int height, byte[] rgbaPixels)
    {
        ArgumentNullException.ThrowIfNull(rgbaPixels);
        return new DecodedRasterImage(width, height, rgbaPixels);
    }

    internal int Width { get; }
    internal int Height { get; }
    internal ReadOnlySpan<byte> RgbaPixels => _rgbaPixels;

    private static void Validate(int width, int height, int rgbaLength)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        int expectedLength = checked(width * height * 4);
        if (rgbaLength != expectedLength)
            throw new ArgumentException("RGBA pixels must contain four bytes per image pixel.", "rgbaPixels");
    }
}
