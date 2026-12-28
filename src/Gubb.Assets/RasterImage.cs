using StbImageSharp;

namespace Gubb.Assets;

/// <summary>A decoded, immutable RGBA8 PNG image used as control artwork.</summary>
/// <remarks>Loading is bounded to 1 MiB of encoded data and 512 pixels per dimension. The source stream remains open and is read from its current position.</remarks>
public sealed class RasterImage : IconImage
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

    /// <summary>Gets the decoded image width in pixels.</summary>
    public int Width => _decoded.Width;
    /// <summary>Gets the decoded image height in pixels.</summary>
    public int Height => _decoded.Height;
    internal DecodedRasterImage Decoded => _decoded;
    internal override double AspectRatio => (double)Width / Height;

    internal override DecodedRasterImage Resolve(int pixelWidth, int pixelHeight,
        Gubb.Styling.RgbaColor foreground, bool tintWithCurrentColor) => _decoded;

    internal override CapturedIcon Capture(Gubb.Styling.RgbaColor foreground, bool tintWithCurrentColor = false)
    {
        if (!tintWithCurrentColor) return new CapturedIcon(this, foreground);
        byte[] pixels = _decoded.RgbaPixels.ToArray();
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = foreground.R;
            pixels[offset + 1] = foreground.G;
            pixels[offset + 2] = foreground.B;
            pixels[offset + 3] = (byte)((pixels[offset + 3] * foreground.A + 127) / 255);
        }
        RasterImage tinted = FromDecoded(new DecodedRasterImage(Width, Height, pixels));
        return new CapturedIcon(tinted, foreground);
    }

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
    /// <param name="source">A readable stream positioned at the PNG data.</param>
    /// <returns>The decoded image with RGBA8 pixels.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The stream cannot be read.</exception>
    /// <exception cref="InvalidDataException">The input is not a valid PNG or exceeds the supported encoded, decoded or dimension limits.</exception>
    public static RasterImage LoadPng(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead)
            throw new ArgumentException("The PNG source must be readable.", nameof(source));

        using var imageStream = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (true)
        {
            int remaining = MaximumEncodedLength - (int)imageStream.Length;
            int count = source.Read(buffer, 0, Math.Min(buffer.Length, remaining));
            if (count == 0) break;
            imageStream.Write(buffer, 0, count);

            if (imageStream.Length == MaximumEncodedLength)
            {
                if (source.ReadByte() != -1)
                    throw new InvalidDataException("The PNG encoded length is outside the supported bounds.");
                break;
            }
        }

        if (imageStream.Length < PngSignature.Length)
            throw new InvalidDataException("The PNG encoded length is outside the supported bounds.");

        imageStream.Position = 0;
        Span<byte> signature = stackalloc byte[PngSignature.Length];
        if (imageStream.Read(signature) != signature.Length || !signature.SequenceEqual(PngSignature))
            throw new InvalidDataException("The image does not have a PNG signature.");

        imageStream.Position = 0;
        ImageInfo? info = ImageInfo.FromStream(imageStream);
        if (info is null || info.Value.Width <= 0 || info.Value.Height <= 0 ||
            info.Value.Width > MaximumDimension || info.Value.Height > MaximumDimension)
            throw new InvalidDataException("The PNG dimensions are outside the supported bounds.");
        int expectedLength = checked(info.Value.Width * info.Value.Height * 4);
        if (expectedLength > MaximumDecodedLength)
            throw new InvalidDataException("The PNG decoded length is outside the supported bounds.");

        imageStream.Position = 0;
        ImageResult decoded;
        try
        {
            decoded = ImageResult.FromStream(imageStream, ColorComponents.RedGreenBlueAlpha);
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidDataException("The PNG pixel data is invalid or truncated.", error);
        }
        int width = decoded.Width;
        int height = decoded.Height;
        if (width != info.Value.Width || height != info.Value.Height || decoded.Data.Length != expectedLength)
            throw new InvalidDataException("The decoded PNG has an unexpected RGBA byte length.");

        return new RasterImage(width, height, decoded.Data);
    }

}
