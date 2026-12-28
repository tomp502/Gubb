using System.Reflection;
using System.Runtime.ExceptionServices;
using Gubb.Assets;
using NUnit.Framework;

namespace Gubb.Assets.Tests;

[TestFixture]
public sealed class RasterImageContractTests
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=");

    [Test]
    public void LoadPngDecodesFromCurrentPositionAndLeavesStreamOpen()
    {
        using var stream = new MemoryStream([0x42, 0x43, .. OnePixelPng]);
        stream.Position = 2;

        RasterImage image = RasterImage.LoadPng(stream);

        Assert.Multiple(() =>
        {
            Assert.That(image.Width, Is.EqualTo(1));
            Assert.That(image.Height, Is.EqualTo(1));
            Assert.That(stream.Position, Is.EqualTo(stream.Length));
            Assert.That(stream.CanRead, Is.True);
        });
    }

    [Test]
    public void LoadPngRequiresReadableSourceAndDecodesReadableNonSeekableSources()
    {
        Assert.Throws<ArgumentNullException>(() => RasterImage.LoadPng(null!));
        var unreadable = new MemoryStream();
        unreadable.Dispose();
        Assert.Throws<ArgumentException>(() => RasterImage.LoadPng(unreadable));

        using var stream = new NonSeekableReadStream(OnePixelPng);

        RasterImage image = RasterImage.LoadPng(stream);

        Assert.Multiple(() =>
        {
            Assert.That(image.Width, Is.EqualTo(1));
            Assert.That(image.Height, Is.EqualTo(1));
            Assert.That(stream.CanRead, Is.True);
        });
    }

    [Test]
    public void LoadPngRejectsInputShorterThanTheSignature()
    {
        using var stream = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => RasterImage.LoadPng(stream));
    }

    [Test]
    public void LoadPngReportsInvalidSignatureAfterReadingAtLeastEightBytes()
    {
        using var stream = new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RasterImage.LoadPng(stream))!;

        Assert.That(error.Message, Is.EqualTo("The image does not have a PNG signature."));
    }

    [Test]
    public void LoadPngRejectsTruncatedPngBytes()
    {
        using var stream = new MemoryStream(OnePixelPng[..^20]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RasterImage.LoadPng(stream))!;

        Assert.That(error.InnerException, Is.Not.Null, "The decoder failure remains available as the cause.");
        Assert.That(stream.CanRead, Is.True, "A decode failure does not transfer stream ownership.");
    }

    [Test]
    public void LoadPngAcceptsMaximumEncodedLengthAndRejectsOneByteBeyond()
    {
        byte[] exactLimit = new byte[1024 * 1024];
        OnePixelPng.CopyTo(exactLimit, 0);
        using (var accepted = new MemoryStream(exactLimit, writable: false))
        {
            RasterImage image = RasterImage.LoadPng(accepted);
            Assert.That((image.Width, image.Height), Is.EqualTo((1, 1)));
        }

        byte[] overLimit = new byte[exactLimit.Length + 1];
        exactLimit.CopyTo(overLimit, 0);
        using var rejected = new MemoryStream(overLimit, writable: false);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RasterImage.LoadPng(rejected))!;
        Assert.That(error.Message, Does.Contain("encoded length"));
    }

    [Test]
    public void LoadPngRejectsDimensionsAboveTheSupportedLimitBeforeDecoding()
    {
        byte[] oversized = (byte[])OnePixelPng.Clone();
        WriteUInt32BigEndian(oversized, 16, 513);
        WriteUInt32BigEndian(oversized, 29, PngChunkCrc(oversized.AsSpan(12, 17)));
        using var stream = new MemoryStream(oversized);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RasterImage.LoadPng(stream))!;

        Assert.That(error.Message, Is.EqualTo("The PNG dimensions are outside the supported bounds."));
    }

    [Test]
    public void FromDecodedAcceptsTinyBoundedRgbaAndRetainsPublicDimensionsAfterSourceCloses()
    {
        object decoded = DecodeOnePixel();

        RasterImage image = FromDecoded(decoded);

        Assert.Multiple(() =>
        {
            Assert.That(image.Width, Is.EqualTo(1));
            Assert.That(image.Height, Is.EqualTo(1));
            Assert.That(DecodedValue(image), Is.SameAs(decoded));
        });
    }

    [Test]
    public void FromDecodedRejectsNullAndDimensionsOutsideItsBounds()
    {
        ArgumentNullException nullError = Assert.Throws<ArgumentNullException>(() => FromDecoded(null))!;
        Assert.That(nullError.ParamName, Is.EqualTo("decoded"));

        RasterImage oversized = CreateRasterImage(513, 1, new byte[513 * 4]);
        object decoded = DecodedValue(oversized);
        InvalidDataException dimensionError = Assert.Throws<InvalidDataException>(() => FromDecoded(decoded))!;
        Assert.That(dimensionError.Message, Is.EqualTo("The decoded image dimensions are outside the supported bounds."));
    }

    private static object DecodeOnePixel()
    {
        using var stream = new MemoryStream(OnePixelPng, writable: false);
        RasterImage image = RasterImage.LoadPng(stream);
        return DecodedValue(image);
    }

    private static object DecodedValue(RasterImage image)
    {
        PropertyInfo property = typeof(RasterImage).GetProperty("Decoded", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return property.GetValue(image)!;
    }

    private static RasterImage CreateRasterImage(int width, int height, byte[] rgbaPixels)
    {
        ConstructorInfo constructor = typeof(RasterImage).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, types: [typeof(int), typeof(int), typeof(byte[])], modifiers: null)!;
        try
        {
            return (RasterImage)constructor.Invoke([width, height, rgbaPixels]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static RasterImage FromDecoded(object? decoded)
    {
        MethodInfo method = typeof(RasterImage).GetMethod("FromDecoded", BindingFlags.Static | BindingFlags.NonPublic)!;
        try
        {
            return (RasterImage)method.Invoke(null, [decoded])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static uint PngChunkCrc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    private static void WriteUInt32BigEndian(byte[] bytes, int offset, uint value)
    {
        bytes[offset] = (byte)(value >> 24);
        bytes[offset + 1] = (byte)(value >> 16);
        bytes[offset + 2] = (byte)(value >> 8);
        bytes[offset + 3] = (byte)value;
    }

    private sealed class NonSeekableReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }
}
