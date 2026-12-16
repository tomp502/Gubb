using System.Text;
using Gubb.Assets;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Assets.Tests;

[TestFixture]
public sealed class SvgImageContractTests
{
    private const string TablerFolder = """
        <!-- tags: [folder, directory] -->
        <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          <path d="M5 4h4l3 3h7a2 2 0 0 1 2 2v8a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-11a2 2 0 0 1 2 -2" />
        </svg>
        """;

    private const string TablerBrandParsinta = """
        <!-- tags: [brand, parsinta] -->
        <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 3a9 9 0 1 0 9 9" />
          <path d="M21 12a9 9 0 0 0 -9 -9" opacity=".5" />
          <path d="M10 9v6l5 -3l-5 -3" />
        </svg>
        """;

    [Test]
    public void LoadSvgReadsFromCurrentPositionAndLeavesSeekableAndNonSeekableStreamsOpen()
    {
        byte[] source = Encoding.UTF8.GetBytes(TablerFolder);
        using var positioned = new MemoryStream([0x41, 0x42, .. source]);
        positioned.Position = 2;

        SvgImage fromPosition = SvgImage.LoadSvg(positioned);

        using var nonSeekable = new NonSeekableReadStream(source);
        SvgImage fromNonSeekable = SvgImage.LoadSvg(nonSeekable);

        Assert.Multiple(() =>
        {
            Assert.That(fromPosition.AspectRatio, Is.EqualTo(1));
            Assert.That(fromNonSeekable.AspectRatio, Is.EqualTo(1));
            Assert.That(positioned.Position, Is.EqualTo(positioned.Length));
            Assert.That(positioned.CanRead, Is.True);
            Assert.That(nonSeekable.CanRead, Is.True);
            Assert.That(nonSeekable.CanSeek, Is.False);
        });
    }

    [Test]
    public void LoadSvgCopiesSpanInputAndRejectsMalformedAndExternalInput()
    {
        byte[] source = Encoding.UTF8.GetBytes(TablerFolder);
        SvgImage image = SvgImage.LoadSvg(source);
        Array.Fill(source, (byte)'!');
        DecodedRasterImage resolved = image.Resolve(24, 24, new RgbColor(12, 34, 56), tintWithCurrentColor: false);

        Assert.That(resolved.RgbaPixels.ToArray().Any(pixel => pixel != 0), Is.True);
        Assert.Throws<InvalidDataException>(() => Load("<svg"));
        Assert.Throws<InvalidDataException>(() => Load("<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///outside'>]><svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1'><path d='M0 0'/></svg>"));
        Assert.Throws<InvalidDataException>(() => Load("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1'><image href='file:///outside'/></svg>"));
        Assert.Throws<InvalidDataException>(() => Load("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1'><path d='M0 0X'/></svg>"));
        Assert.Throws<InvalidDataException>(() => Load("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1'><path d='M0 0' fill='url(#other)'/></svg>"));
    }

    [Test]
    public void LoadSvgAcceptsMaximumSourceLengthAndRejectsOneByteBeyond()
    {
        const int maximumSourceBytes = 786_432;
        byte[] exactLimit = Encoding.ASCII.GetBytes(TablerFolder.PadRight(maximumSourceBytes, ' '));
        SvgImage fromSpan = SvgImage.LoadSvg(exactLimit);
        Assert.That(fromSpan.AspectRatio, Is.EqualTo(1));

        using (var accepted = new MemoryStream(exactLimit, writable: false))
        {
            SvgImage image = SvgImage.LoadSvg(accepted);
            Assert.That(image.AspectRatio, Is.EqualTo(1));
        }

        byte[] overLimit = Encoding.ASCII.GetBytes(TablerFolder.PadRight(maximumSourceBytes + 1, ' '));
        InvalidDataException spanError = Assert.Throws<InvalidDataException>(() => SvgImage.LoadSvg(overLimit))!;
        Assert.That(spanError.Message, Does.Contain("786432 bytes"));
        using var rejected = new MemoryStream(overLimit, writable: false);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => SvgImage.LoadSvg(rejected))!;
        Assert.That(error.Message, Does.Contain("786432-byte limit"));
    }

    [Test]
    public void TablerPathsRenderAtRequestedSizeWithCurrentColourAndPartialOpacity()
    {
        var foreground = new RgbColor(23, 91, 177);
        SvgImage folder = Load(TablerFolder);
        SvgImage brand = Load(TablerBrandParsinta);

        DecodedRasterImage folderPixels = folder.Resolve(24, 24, foreground, tintWithCurrentColor: false);
        DecodedRasterImage brandPixels = brand.Resolve(24, 24, foreground, tintWithCurrentColor: false);

        Assert.Multiple(() =>
        {
            Assert.That(folderPixels.RgbaPixels.ToArray().Any(pixel => pixel != 0), Is.True);
            Assert.That(HasPartiallyCoveredPixel(folderPixels), Is.True, "Tabler curves should retain antialiased alpha edges.");
            Assert.That(HasColour(folderPixels, foreground), Is.True, "SVG currentColor should use the captured foreground.");
            Assert.That(AlphaAt(brandPixels, 18, 6), Is.InRange((byte)80, (byte)200),
                "The actual Tabler .5-opacity path should retain its partial alpha.");
        });
    }

    [Test]
    public void ExplicitInkIsRetainedUnlessTheCapturedImageUsesTheMaskOption()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 12 4">
              <path d="M0 0h5v4H0z" fill="currentColor"/>
              <path d="M7 0h5v4H7z" fill="#00ff00"/>
            </svg>
            """);
        var foreground = new RgbColor(210, 30, 70);
        CapturedIcon authored = image.Capture(foreground);
        CapturedIcon mask = image.Capture(foreground, tintWithCurrentColor: true);
        DecodedRasterImage authoredPixels = authored.Resolve(12, 4);
        DecodedRasterImage maskPixels = mask.Resolve(12, 4);

        Assert.Multiple(() =>
        {
            Assert.That(PixelAt(authoredPixels, 2, 2), Is.EqualTo(new RgbaColor(210, 30, 70, 255)));
            Assert.That(PixelAt(authoredPixels, 9, 2), Is.EqualTo(new RgbaColor(0, 255, 0, 255)));
            Assert.That(PixelAt(maskPixels, 2, 2), Is.EqualTo(new RgbaColor(210, 30, 70, 255)));
            Assert.That(PixelAt(maskPixels, 9, 2), Is.EqualTo(new RgbaColor(210, 30, 70, 255)));
            Assert.That(AlphaAt(maskPixels, 2, 2), Is.EqualTo(AlphaAt(authoredPixels, 2, 2)));
            Assert.That(AlphaAt(maskPixels, 9, 2), Is.EqualTo(AlphaAt(authoredPixels, 9, 2)));
        });
    }

    [Test]
    public void ResolveFitsTheWholeViewportCapsBothDimensionsAndReusesTheMostRecentPixels()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="10 20 24 24">
              <path d="M10 20h24v24H10z" fill="currentColor"/>
            </svg>
            """);
        var foreground = new RgbColor(9, 80, 140);

        DecodedRasterImage first = image.Resolve(48, 24, foreground, tintWithCurrentColor: false);
        DecodedRasterImage repeated = image.Resolve(48, 24, foreground, tintWithCurrentColor: false);
        DecodedRasterImage capped = image.Resolve(2048, 1024, foreground, tintWithCurrentColor: false);

        Assert.Multiple(() =>
        {
            Assert.That(first.Width, Is.EqualTo(48));
            Assert.That(first.Height, Is.EqualTo(24));
            Assert.That(repeated, Is.SameAs(first));
            Assert.That(capped.Width, Is.EqualTo(512));
            Assert.That(capped.Height, Is.EqualTo(256));
            Assert.That(AlphaAt(first, 0, 12), Is.EqualTo(0));
            Assert.That(AlphaAt(first, 13, 12), Is.EqualTo(255));
            Assert.That(AlphaAt(first, 47, 12), Is.EqualTo(0));
            Assert.That(PixelAt(first, 13, 12), Is.EqualTo(new RgbaColor(9, 80, 140, 255)));
        });
    }

    [Test]
    public void ExistingPngImageRemainsAnIconSourceWithItsOriginalDecodedPixels()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=");
        using var stream = new MemoryStream(png, writable: false);
        RasterImage raster = RasterImage.LoadPng(stream);
        IconImage icon = raster;
        CapturedIcon captured = icon.Capture(default);

        Assert.Multiple(() =>
        {
            Assert.That(icon, Is.SameAs(raster));
            Assert.That(captured.Resolve(48, 24), Is.SameAs(raster.Decoded));
            Assert.That(raster.Width, Is.EqualTo(1));
            Assert.That(raster.Height, Is.EqualTo(1));
        });
    }

    private static SvgImage Load(string source) => SvgImage.LoadSvg(Encoding.UTF8.GetBytes(source));

    private static bool HasPartiallyCoveredPixel(DecodedRasterImage image)
    {
        ReadOnlySpan<byte> pixels = image.RgbaPixels;
        for (int offset = 3; offset < pixels.Length; offset += 4)
            if (pixels[offset] is > 0 and < 255) return true;
        return false;
    }

    private static bool HasColour(DecodedRasterImage image, RgbColor colour)
    {
        ReadOnlySpan<byte> pixels = image.RgbaPixels;
        for (int offset = 0; offset < pixels.Length; offset += 4)
            if (pixels[offset + 3] > 0 && pixels[offset] == colour.R && pixels[offset + 1] == colour.G && pixels[offset + 2] == colour.B)
                return true;
        return false;
    }

    private static byte AlphaAt(DecodedRasterImage image, int x, int y) => image.RgbaPixels[(y * image.Width + x) * 4 + 3];

    private static RgbaColor PixelAt(DecodedRasterImage image, int x, int y)
    {
        int offset = (y * image.Width + x) * 4;
        ReadOnlySpan<byte> pixels = image.RgbaPixels;
        return new(pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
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
