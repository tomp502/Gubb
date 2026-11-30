using StbImageSharp;

namespace Gubb.Assets;

/// <summary>A decoded, immutable RGBA8 PNG image.</summary>
public sealed class RasterImage
{
    private const int MaximumEncodedLength = 1024 * 1024;
    private const int MaximumDimension = 512;
    private const int MaximumDecodedLength = 1024 * 1024;
    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly DecodedRasterImage _decoded;

    private RasterImage(int width, int height, byte[] rgbaPixels)
    {
        _decoded = new DecodedRasterImage(width, height, rgbaPixels);
    }

    private RasterImage(DecodedRasterImage decoded) => _decoded = decoded;

    public int Width => _decoded.Width;
    public int Height => _decoded.Height;
    internal DecodedRasterImage Decoded => _decoded;

    internal static RasterImage FromDecoded(DecodedRasterImage decoded)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        if (decoded.Width <= 0 || decoded.Height <= 0 || decoded.Width > MaximumDimension || decoded.Height > MaximumDimension)
            throw new InvalidDataException("The decoded image dimensions are outside the supported bounds.");
        int expectedLength = checked(decoded.Width * decoded.Height * 4);
        if (expectedLength > MaximumDecodedLength || decoded.RgbaPixels.Length != expectedLength)
            throw new InvalidDataException("The decoded image RGBA byte length is outside the supported bounds.");
        return new RasterImage(decoded);
    }

    /// <summary>Decodes one bounded PNG from the stream's current position without taking ownership of it.</summary>
    public static RasterImage LoadPng(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
            throw new ArgumentException("The PNG source must be readable and seekable.", nameof(source));

        long start = source.Position;
        long remaining = source.Length - start;
        if (remaining < PngSignature.Length || remaining > MaximumEncodedLength)
            throw new InvalidDataException("The PNG encoded length is outside the supported bounds.");

        byte[] encoded = new byte[(int)remaining];
        int read = 0;
        while (read < encoded.Length)
        {
            int count = source.Read(encoded, read, encoded.Length - read);
            if (count == 0) throw new EndOfStreamException("The PNG source ended before its declared length.");
            read += count;
        }
        if (!encoded.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
            throw new InvalidDataException("The image does not have a PNG signature.");

        using var imageStream = new MemoryStream(encoded, writable: false);
        ImageInfo? info = ImageInfo.FromStream(imageStream);
        if (info is null || info.Value.Width <= 0 || info.Value.Height <= 0 ||
            info.Value.Width > MaximumDimension || info.Value.Height > MaximumDimension)
            throw new InvalidDataException("The PNG dimensions are outside the supported bounds.");
        int expectedLength = checked(info.Value.Width * info.Value.Height * 4);
        if (expectedLength > MaximumDecodedLength)
            throw new InvalidDataException("The PNG decoded length is outside the supported bounds.");

        imageStream.Position = 0;
        ImageResult decoded = ImageResult.FromStream(imageStream, ColorComponents.RedGreenBlueAlpha);
        int width = decoded.Width;
        int height = decoded.Height;
        if (width != info.Value.Width || height != info.Value.Height || decoded.Data.Length != expectedLength)
            throw new InvalidDataException("The decoded PNG has an unexpected RGBA byte length.");

        return new RasterImage(width, height, decoded.Data);
    }

}
