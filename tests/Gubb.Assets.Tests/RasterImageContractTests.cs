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
    public void LoadPngRejectsNullAndNonSeekableSources()
    {
        Assert.Throws<ArgumentNullException>(() => RasterImage.LoadPng(null!));
        using var stream = new NonSeekableReadStream(OnePixelPng);
        Assert.Throws<ArgumentException>(() => RasterImage.LoadPng(stream));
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
    public void LoadPngReportsPrematureEndWhenStreamEndsBeforeItsDeclaredLength()
    {
        using var stream = new DeclaredLengthReadStream(OnePixelPng[..8], OnePixelPng.Length);

        Assert.Throws<EndOfStreamException>(() => RasterImage.LoadPng(stream));
    }

    [Test]
    public void LoadPngRejectsOversizedEncodedTailBeforeDecoding()
    {
        using var stream = new MemoryStream(new byte[1024 * 1024 + 1]);
        Assert.Throws<InvalidDataException>(() => RasterImage.LoadPng(stream));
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
    }

    private sealed class DeclaredLengthReadStream(byte[] bytes, long declaredLength) : MemoryStream(bytes)
    {
        public override long Length => declaredLength;
    }
}
