namespace Gubb.Assets;

/// <summary>Immutable, decoded RGBA8 pixels borrowed by renderer operations.</summary>
internal sealed class DecodedRasterImage
{
    private readonly byte[] _rgbaPixels;

    internal DecodedRasterImage(int width, int height, ReadOnlySpan<byte> rgbaPixels)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        int expectedLength = checked(width * height * 4);
        if (rgbaPixels.Length != expectedLength) throw new ArgumentException("RGBA pixels must contain four bytes per image pixel.", nameof(rgbaPixels));
        Width = width;
        Height = height;
        _rgbaPixels = rgbaPixels.ToArray();
    }

    internal int Width { get; }
    internal int Height { get; }
    internal ReadOnlySpan<byte> RgbaPixels => _rgbaPixels;
}
