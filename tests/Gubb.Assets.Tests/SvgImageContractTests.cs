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
        DecodedRasterImage resolved = image.Resolve(24, 24, new RgbaColor(12, 34, 56, 255), tintWithCurrentColor: false);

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
        var foreground = new RgbaColor(23, 91, 177, 255);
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
        var foreground = new RgbaColor(210, 30, 70, 255);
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
    public void ForegroundAlphaCombinesOnceWithPathOpacityForCurrentColourAndMask()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 12 4">
              <path d="M0 0h5v4H0z" fill="currentColor" opacity=".5"/>
              <path d="M7 0h5v4H7z" fill="#00ff00" opacity=".5"/>
            </svg>
            """);
        var foreground = new RgbaColor(210, 30, 70, 128);
        DecodedRasterImage authored = image.Resolve(12, 4, foreground, tintWithCurrentColor: false);
        DecodedRasterImage authoredOpaque = image.Resolve(12, 4,
            new RgbaColor(foreground.R, foreground.G, foreground.B, 255), tintWithCurrentColor: false);
        DecodedRasterImage mask = image.Resolve(12, 4, foreground, tintWithCurrentColor: true);

        Assert.Multiple(() =>
        {
            Assert.That(PixelAt(authoredOpaque, 2, 2), Is.EqualTo(new RgbaColor(210, 30, 70, 128)));
            Assert.That(PixelAt(authored, 2, 2), Is.EqualTo(new RgbaColor(210, 30, 70, 64)));
            Assert.That(PixelAt(authored, 9, 2), Is.EqualTo(new RgbaColor(0, 255, 0, 128)),
                "Foreground alpha does not change an explicit paint in authored rendering.");
            Assert.That(PixelAt(mask, 2, 2), Is.EqualTo(new RgbaColor(210, 30, 70, 64)));
            Assert.That(PixelAt(mask, 9, 2), Is.EqualTo(new RgbaColor(210, 30, 70, 64)),
                "Tint applies foreground alpha once to the completed opacity mask.");
        });
    }

    [Test]
    public void LeavesATransparentHoleForAnOppositeWindingSubpath()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
              <path d="M2 2H22V22H2Z M8 8V16H16V8Z" fill="#2468ac"/>
            </svg>
            """);
        DecodedRasterImage pixels = image.Resolve(24, 24, new RgbaColor(0, 0, 0, 255), tintWithCurrentColor: false);

        Assert.Multiple(() =>
        {
            Assert.That(AlphaAt(pixels, 4, 4), Is.EqualTo(255), "The outer contour is filled.");
            Assert.That(AlphaAt(pixels, 12, 12), Is.Zero, "The opposite-winding inner contour stays transparent.");
            Assert.That(AlphaAt(pixels, 0, 0), Is.Zero);
        });
    }

    [Test]
    public void OpenCubicStrokeRemainsCurvedAndUsesItsCap()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 20">
              <path d="M2 16C2 2 22 2 22 16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>
            </svg>
            """);
        DecodedRasterImage pixels = image.Resolve(24, 20, new RgbaColor(30, 90, 150, 255), tintWithCurrentColor: false);

        Assert.Multiple(() =>
        {
            Assert.That(AlphaAt(pixels, 12, 5), Is.GreaterThan(0), "The cubic's arch reaches the sampled point.");
            Assert.That(AlphaAt(pixels, 12, 16), Is.Zero, "The open stroke is not implicitly closed across its chord.");
            Assert.That(AlphaAt(pixels, 2, 16), Is.GreaterThan(0), "The round start cap covers the endpoint.");
        });
    }

    [Test]
    public void FillAndOverlappingStrokeReceivePathOpacityAsOneComposite()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
              <path d="M4 4H20V20H4Z" fill="#ff0000" stroke="#0000ff" stroke-width="4" opacity=".5"/>
            </svg>
            """);
        DecodedRasterImage pixels = image.Resolve(24, 24, new RgbaColor(0, 0, 0, 255), tintWithCurrentColor: false);

        Assert.Multiple(() =>
        {
            Assert.That(PixelAt(pixels, 12, 12), Is.EqualTo(new RgbaColor(255, 0, 0, 128)),
                "Fill opacity is applied once.");
            Assert.That(PixelAt(pixels, 12, 4), Is.EqualTo(new RgbaColor(0, 0, 255, 128)),
                "The stroke is painted over the fill, then path opacity is applied once to their combined pixel.");
        });
    }

    [Test]
    public void UnitOpacityPaintsBlendDirectlyIntoPreviousPixels()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 4 4">
              <path d="M0 0h4v4H0z" fill="#ff0000"/>
              <path d="M0 0h4v4H0z" fill="#0000ff80"/>
            </svg>
            """);
        DecodedRasterImage pixels = image.Resolve(4, 4, default, tintWithCurrentColor: false);

        Assert.That(PixelAt(pixels, 2, 2), Is.EqualTo(new RgbaColor(127, 0, 128, 255)));
    }

    [Test]
    public void AlternatingDirectAndOpacityPathsPreserveOrderAndClearReusedLayerPixels()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 2">
              <path d="M0 0h9v2H0z" fill="#ff0000"/>
              <path d="M1 0h7v2H1z" fill="#00ff00" opacity=".5"/>
              <path d="M3 0h3v2H3z" fill="#0000ff"/>
              <path d="M2 0h5v2H2z" fill="#ffffff80" opacity=".5"/>
            </svg>
            """);
        DecodedRasterImage pixels = image.Resolve(10, 2, default, tintWithCurrentColor: false);

        Assert.Multiple(() =>
        {
            Assert.That(PixelAt(pixels, 0, 1), Is.EqualTo(new RgbaColor(255, 0, 0, 255)),
                "The first direct path paints before later paths.");
            Assert.That(PixelAt(pixels, 1, 1), Is.EqualTo(new RgbaColor(128, 128, 0, 255)),
                "The first half-opacity path composites over the direct red path.");
            Assert.That(PixelAt(pixels, 2, 1), Is.EqualTo(new RgbaColor(160, 160, 64, 255)),
                "The second path's alpha and opacity apply to the cleared scratch layer.");
            Assert.That(PixelAt(pixels, 3, 1), Is.EqualTo(new RgbaColor(64, 64, 255, 255)),
                "The direct blue path overwrites earlier paint before the final opacity path.");
            Assert.That(PixelAt(pixels, 7, 1), Is.EqualTo(new RgbaColor(128, 128, 0, 255)),
                "Pixels outside the second opacity path retain only the first opacity path.");
            Assert.That(PixelAt(pixels, 9, 1), Is.EqualTo(default(RgbaColor)),
                "Pixels outside every path remain transparent.");
        });
    }

    [Test]
    public void InheritedNamedAndHexPaintKeepsItsAlphaAndOffsetViewport()
    {
        SvgImage image = Load("""
            <svg xmlns="http://www.w3.org/2000/svg" width="16px" height="8px" viewBox="10 20 8 4" fill="red">
              <path d="M10 20h2v4h-2z"/>
              <path d="M13 20h2v4h-2z" fill="#0f08"/>
              <path d="M16 20h2v4h-2z" fill="#11223344"/>
            </svg>
            """);
        DecodedRasterImage pixels = image.Resolve(16, 8, new RgbaColor(0, 0, 0, 255), tintWithCurrentColor: false);

        Assert.Multiple(() =>
        {
            Assert.That(PixelAt(pixels, 1, 1), Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
            Assert.That(PixelAt(pixels, 7, 1), Is.EqualTo(new RgbaColor(0, 255, 0, 136)));
            Assert.That(PixelAt(pixels, 13, 1), Is.EqualTo(new RgbaColor(17, 34, 51, 68)));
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
        var foreground = new RgbaColor(9, 80, 140, 255);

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
            Assert.That(PixelAt(first, 13, 12), Is.EqualTo(foreground));
        });
    }

    [Test]
    public void RasterWorkAllowsSixtyFourFullLayersAndRefusesTheNextLayer()
    {
        const string fullLayer = "<path d=\"M0 0H512V512H0Z\" fill=\"#123456\"/>";
        string CreateSource(int layerCount)
        {
            string pathElements = string.Concat(Enumerable.Repeat(fullLayer, layerCount));
            return "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 512 512\">" +
                pathElements + "</svg>";
        }

        SvgImage allowed = Load(CreateSource(64));
        DecodedRasterImage fullPixels = allowed.Resolve(512, 512, default, tintWithCurrentColor: false);

        Assert.That(PixelAt(fullPixels, 256, 256), Is.EqualTo(new RgbaColor(18, 52, 86, 255)));

        SvgImage excessive = Load(CreateSource(65));
        DecodedRasterImage cached = excessive.Resolve(16, 16, default, tintWithCurrentColor: false);

        Assert.Throws<InvalidDataException>(() =>
            excessive.Resolve(512, 512, default, tintWithCurrentColor: false));
        Assert.That(excessive.Resolve(16, 16, default, tintWithCurrentColor: false), Is.SameAs(cached));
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
            DecodedRasterImage decoded = captured.Resolve(48, 24);
            Assert.That(decoded, Is.SameAs(raster.Decoded));
            Assert.That(decoded.RgbaPixels.ToArray(), Is.EqualTo(new byte[] { 255, 255, 255, 255 }));
            Assert.That(raster.Width, Is.EqualTo(1));
            Assert.That(raster.Height, Is.EqualTo(1));
        });
    }

    [Test]
    public void PathParserNormalisesRepeatedRelativeAndSmoothCommands()
    {
        SvgPathCommand[] commands = SvgPathParser.Parse(
            "M1 2 3 4 l2 3 h4 v-2 C10 5 11 6 12 7 s2 3 4 5 Q18 13 20 15 t4 4 z m1 2 l3 0");

        Assert.That(commands.Select(command => command.Verb), Is.EqualTo(new[]
        {
            SvgPathVerb.Move, SvgPathVerb.Line, SvgPathVerb.Line, SvgPathVerb.Line, SvgPathVerb.Line,
            SvgPathVerb.Cubic, SvgPathVerb.Cubic, SvgPathVerb.Quadratic, SvgPathVerb.Quadratic,
            SvgPathVerb.Close, SvgPathVerb.Move, SvgPathVerb.Line
        }));
        Assert.Multiple(() =>
        {
            Assert.That(commands[1].End, Is.EqualTo(new SvgPoint(3, 4)));
            Assert.That(commands[2].End, Is.EqualTo(new SvgPoint(5, 7)));
            Assert.That(commands[3].End, Is.EqualTo(new SvgPoint(9, 7)));
            Assert.That(commands[4].End, Is.EqualTo(new SvgPoint(9, 5)));
            Assert.That(commands[6].Control1, Is.EqualTo(new SvgPoint(13, 8)));
            Assert.That(commands[6].End, Is.EqualTo(new SvgPoint(16, 12)));
            Assert.That(commands[8].Control1, Is.EqualTo(new SvgPoint(22, 17)));
            Assert.That(commands[9].End, Is.EqualTo(new SvgPoint(1, 2)));
            Assert.That(commands[10].End, Is.EqualTo(new SvgPoint(2, 4)));
            Assert.That(commands[11].End, Is.EqualTo(new SvgPoint(5, 4)));
        });

        SvgPathCommand[] commaSeparated = SvgPathParser.Parse("M0,0,3,4,5,6 H1,2");
        Assert.That(commaSeparated.Select(command => command.End), Is.EqualTo(new[]
        {
            new SvgPoint(0, 0), new SvgPoint(3, 4), new SvgPoint(5, 6), new SvgPoint(1, 6), new SvgPoint(2, 6)
        }));
    }

    [Test]
    public void PathParserConvertsArcsToCubicSegmentsAndHandlesDegenerateArcs()
    {
        SvgPathCommand[] commands = SvgPathParser.Parse("M0 0 A10 10 0 0 1 10 10 a0 4 0 0 0 3 2 A4 4 0 0 1 13 2");

        Assert.Multiple(() =>
        {
            Assert.That(commands[0].Verb, Is.EqualTo(SvgPathVerb.Move));
            Assert.That(commands[1].Verb, Is.EqualTo(SvgPathVerb.Cubic));
            Assert.That(commands[2].Verb, Is.EqualTo(SvgPathVerb.Line));
            Assert.That(commands.Skip(3).All(command => command.Verb == SvgPathVerb.Cubic), Is.True);
        });
        Assert.Multiple(() =>
        {
            Assert.That(commands[1].End, Is.EqualTo(new SvgPoint(10, 10)));
            Assert.That(commands[1].Control1.X, Is.EqualTo(5.522847498).Within(1e-8));
            Assert.That(commands[1].Control1.Y, Is.EqualTo(0).Within(1e-8));
            Assert.That(commands[1].Control2.X, Is.EqualTo(10).Within(1e-8));
            Assert.That(commands[1].Control2.Y, Is.EqualTo(4.477152502).Within(1e-8));
            Assert.That(commands[2].End, Is.EqualTo(new SvgPoint(13, 12)));
            Assert.That(commands[^1].End, Is.EqualTo(new SvgPoint(13, 2)));
        });

        SvgPathCommand[] coincident = SvgPathParser.Parse("M3 4 A8 9 45 1 1 3 4");
        Assert.That(coincident, Has.Length.EqualTo(1));

        SvgPathCommand[] compactFlags = SvgPathParser.Parse("M0 0A5 5 0 0110 10");
        Assert.That(compactFlags[0].Verb, Is.EqualTo(SvgPathVerb.Move));
        Assert.That(compactFlags.Skip(1).All(command => command.Verb == SvgPathVerb.Cubic), Is.True);
        Assert.That(compactFlags[^1].End, Is.EqualTo(new SvgPoint(10, 10)));
    }

    [Test]
    public void PathParserRejectsIncompleteInvalidAndNonFiniteCommands()
    {
        foreach (string path in new[]
        {
            "", "M", "M0", "M0 0L1", "L0 0", "Z", "M0 0A1 1 0 2 0 3 4", "M0 0A1 1 0 0 1 3 4 5",
            "M,0 0", "M0 0A1 1 0 0.1 0 3 4", "M0 0X1 2", "M0 0L1e 2", "M0 0L1e999 2",
            "M0 0L1,,2", "M0 0L1 2,", "M0 0Z1 2"
        })
            Assert.Throws<InvalidDataException>(() => SvgPathParser.Parse(path), path);
    }

    private static SvgImage Load(string source) => SvgImage.LoadSvg(Encoding.UTF8.GetBytes(source));

    private static bool HasPartiallyCoveredPixel(DecodedRasterImage image)
    {
        ReadOnlySpan<byte> pixels = image.RgbaPixels;
        for (int offset = 3; offset < pixels.Length; offset += 4)
            if (pixels[offset] is > 0 and < 255) return true;
        return false;
    }

    private static bool HasColour(DecodedRasterImage image, RgbaColor colour)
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
