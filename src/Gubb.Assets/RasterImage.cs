using StbImageSharp;

namespace Gubb.Assets;

/// <summary>A decoded, immutable RGBA8 image used as control artwork.</summary>
/// <remarks>Loading fixed PNG artwork is bounded to 1 MiB of encoded data and 512 pixels per dimension. The source stream remains open and is read from its current position.</remarks>
public sealed class RasterImage : IconImage
{
    private const int MaximumEncodedLength = 1024 * 1024;
    private const int MaximumDimension = 512;
    private const int MaximumDecodedLength = 1024 * 1024;
    private const int MaximumPreviewEncodedLength = 16 * 1024 * 1024;
    private const int MaximumPreviewDimension = 8192;
    private const int MaximumPreviewPixelCount = 16_000_000;
    private static readonly SemaphoreSlim PreviewLoadGate = new(1, 1);
    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly DecodedRasterImage _decoded;

    private RasterImage(int width, int height, byte[] rgbaPixels)
    {
        _decoded = DecodedRasterImage.TakeOwnership(width, height, rgbaPixels);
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

        ImageResult decoded = Decode(source, preview: false, CancellationToken.None);
        return new RasterImage(decoded.Width, decoded.Height, decoded.Data);
    }

    internal static async Task<RasterImage> LoadPreviewAsync(string path, CancellationToken cancellationToken)
    {
        // Only the active decoder needs a worker. Waiting cards must leave the pool free.
        await PreviewLoadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => DecodePreview(path, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PreviewLoadGate.Release();
        }
    }

    private static RasterImage DecodePreview(string path, CancellationToken cancellationToken)
    {
        ImageResult decoded;
        using (var source = File.OpenRead(path))
            decoded = Decode(source, preview: true, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        return CreatePreview(decoded);
    }

    private static ImageResult Decode(Stream source, bool preview, CancellationToken cancellationToken)
    {
        int limit = preview ? MaximumPreviewEncodedLength : MaximumEncodedLength;
        int dimension = preview ? MaximumPreviewDimension : MaximumDimension;
        int pixels = preview ? MaximumPreviewPixelCount : MaximumDecodedLength / 4;
        string kind = preview ? "preview" : "PNG";

        using var encoded = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (encoded.Length < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = source.Read(buffer, 0, Math.Min(buffer.Length, limit - (int)encoded.Length));
            if (count == 0) break;
            encoded.Write(buffer, 0, count);
        }

        if (encoded.Length < PngSignature.Length || encoded.Length == limit && source.ReadByte() != -1)
            throw new InvalidDataException($"The {kind} encoded length is outside the supported bounds.");

        ReadOnlySpan<byte> signature = encoded.GetBuffer().AsSpan(0, PngSignature.Length);
        if (!signature.SequenceEqual(PngSignature))
        {
            if (!preview)
                throw new InvalidDataException("The image does not have a PNG signature.");
            if (signature is not [0xff, 0xd8, 0xff, ..])
                throw new InvalidDataException("A photo preview requires JPEG or PNG data.");
        }

        encoded.Position = 0;
        ImageInfo? info = ImageInfo.FromStream(encoded);
        if (info is null || info.Value.Width <= 0 || info.Value.Height <= 0 ||
            info.Value.Width > dimension || info.Value.Height > dimension ||
            (long)info.Value.Width * info.Value.Height > pixels)
            throw new InvalidDataException($"The {kind} dimensions are outside the supported bounds.");

        int expectedLength = checked(info.Value.Width * info.Value.Height * 4);
        cancellationToken.ThrowIfCancellationRequested();
        encoded.Position = 0;
        ImageResult decoded;
        try
        {
            decoded = ImageResult.FromStream(encoded, ColorComponents.RedGreenBlueAlpha);
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidDataException($"The {kind} pixel data is invalid or truncated.", error);
        }
        if (decoded.Width != info.Value.Width || decoded.Height != info.Value.Height || decoded.Data.Length != expectedLength)
            throw new InvalidDataException($"The decoded {kind} has an unexpected RGBA byte length.");
        return decoded;
    }

    private static RasterImage CreatePreview(ImageResult source)
    {
        if (source.Width <= MaximumDimension && source.Height <= MaximumDimension)
            return new RasterImage(source.Width, source.Height, source.Data);

        double scale = (double)MaximumDimension / Math.Max(source.Width, source.Height);
        int width = Math.Clamp((int)Math.Round(source.Width * scale), 1, MaximumDimension);
        int height = Math.Clamp((int)Math.Round(source.Height * scale), 1, MaximumDimension);
        byte[] pixels = new byte[checked(width * height * 4)];
        ReadOnlySpan<byte> sourcePixels = source.Data;

        // Average coverage as well as colour so a transparent neighbour cannot tint an opaque edge.
        for (int y = 0; y < height; y++)
        {
            double top = (double)y * source.Height / height;
            double bottom = (double)(y + 1) * source.Height / height;
            int firstSourceY = (int)Math.Floor(top);
            int lastSourceY = (int)Math.Ceiling(bottom);

            for (int x = 0; x < width; x++)
            {
                double left = (double)x * source.Width / width;
                double right = (double)(x + 1) * source.Width / width;
                int firstSourceX = (int)Math.Floor(left);
                int lastSourceX = (int)Math.Ceiling(right);
                double alphaWeight = 0;
                double totalArea = 0;
                double red = 0;
                double green = 0;
                double blue = 0;

                for (int sourceY = firstSourceY; sourceY < lastSourceY; sourceY++)
                {
                    double verticalArea = Math.Min(bottom, sourceY + 1) - Math.Max(top, sourceY);
                    for (int sourceX = firstSourceX; sourceX < lastSourceX; sourceX++)
                    {
                        double area = verticalArea * (Math.Min(right, sourceX + 1) - Math.Max(left, sourceX));
                        int sourceOffset = (sourceY * source.Width + sourceX) * 4;
                        double alpha = sourcePixels[sourceOffset + 3] / 255d;
                        totalArea += area;
                        alphaWeight += area * alpha;
                        red += area * alpha * sourcePixels[sourceOffset];
                        green += area * alpha * sourcePixels[sourceOffset + 1];
                        blue += area * alpha * sourcePixels[sourceOffset + 2];
                    }
                }

                int destinationOffset = (y * width + x) * 4;
                if (alphaWeight > 0)
                {
                    pixels[destinationOffset] = (byte)Math.Round(red / alphaWeight);
                    pixels[destinationOffset + 1] = (byte)Math.Round(green / alphaWeight);
                    pixels[destinationOffset + 2] = (byte)Math.Round(blue / alphaWeight);
                }
                pixels[destinationOffset + 3] = (byte)Math.Round(alphaWeight / totalArea * 255);
            }
        }

        return new RasterImage(width, height, pixels);
    }
}
