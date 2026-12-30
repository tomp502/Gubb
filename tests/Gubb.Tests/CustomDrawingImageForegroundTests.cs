using System.Text;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CustomDrawingImageForegroundTests
{
    private static readonly RgbaColor FirstForeground = new(210, 35, 45, 255);
    private static readonly RgbaColor SecondForeground = new(25, 70, 220, 255);
    private static readonly RgbaColor TranslucentForeground = new(210, 35, 45, 128);
    private static readonly RgbaColor InitialControlColour = new(30, 180, 60, 255);
    private static readonly RgbaColor UpdatedControlColour = new(180, 35, 190, 255);
    private static readonly RgbColor FixedSvgColour = new(12, 160, 210);

    [Test]
    public void DrawImageCapturesPerCallForegroundAndTintWithoutChangingOtherDrawsOrFrames()
    {
        SvgImage svg = SvgImage.LoadSvg(Encoding.UTF8.GetBytes($"""
            <svg xmlns="http://www.w3.org/2000/svg" width="10" height="10" viewBox="0 0 10 10">
              <path d="M0 0h5v10H0z" fill="currentColor"/>
              <path d="M5 0h5v10H5z" fill="#{FixedSvgColour.R:X2}{FixedSvgColour.G:X2}{FixedSvgColour.B:X2}"/>
            </svg>
            """));
        var sourcePng = new DecodedRasterImage(2, 1,
            [10, 20, 30, 100, 40, 50, 60, 255]);
        RasterImage png = RasterImage.FromDecoded(sourcePng);
        using var root = new UiRoot();
        var control = new ImageDrawingControl(svg, png);
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(90));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        control.LocalStyle.Set(StyleProperties.Color, InitialControlColour);
        root.AddChild(control);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 90, 10);
        coordinator.Update(viewport);
        using ControlFrame firstFrame = coordinator.Capture();
        CustomDrawImage[] firstImages = Images(firstFrame, control);

        Assert.That(firstImages, Has.Length.EqualTo(9));
        AssertSvgColours(firstImages[0].Image, FirstForeground);
        AssertSvgColours(firstImages[1].Image, SecondForeground);
        AssertSvgColours(firstImages[2].Image, InitialControlColour);
        AssertPngPixels(firstImages[3].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(firstImages[4].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(firstImages[5].Image,
            [FirstForeground.R, FirstForeground.G, FirstForeground.B, 100,
             FirstForeground.R, FirstForeground.G, FirstForeground.B, 255]);
        AssertPngPixels(firstImages[6].Image,
            [TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 50,
             TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 128]);
        AssertSvgPixels(firstImages[7].Image, TranslucentForeground,
            new RgbaColor(FixedSvgColour.R, FixedSvgColour.G, FixedSvgColour.B, 255));
        AssertSvgPixels(firstImages[8].Image, TranslucentForeground, TranslucentForeground);
        Assert.That(sourcePng.RgbaPixels.ToArray(), Is.EqualTo([10, 20, 30, 100, 40, 50, 60, 255]),
            "Tinting must not mutate artwork that the next call or frame will use.");

        control.LocalStyle.Set(StyleProperties.Color, UpdatedControlColour);
        coordinator.Update(viewport);
        using ControlFrame secondFrame = coordinator.Capture();
        CustomDrawImage[] secondImages = Images(secondFrame, control);

        AssertSvgColours(secondImages[0].Image, FirstForeground);
        AssertSvgColours(secondImages[1].Image, SecondForeground);
        AssertSvgColours(secondImages[2].Image, UpdatedControlColour);
        AssertSvgPixels(secondImages[7].Image, TranslucentForeground,
            new RgbaColor(FixedSvgColour.R, FixedSvgColour.G, FixedSvgColour.B, 255));
        AssertSvgPixels(secondImages[8].Image, TranslucentForeground, TranslucentForeground);
        AssertSvgColours(firstImages[2].Image, InitialControlColour);
        AssertPngPixels(firstImages[3].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(secondImages[3].Image, sourcePng.RgbaPixels.ToArray());
        AssertPngPixels(secondImages[5].Image,
            [FirstForeground.R, FirstForeground.G, FirstForeground.B, 100,
             FirstForeground.R, FirstForeground.G, FirstForeground.B, 255]);
        AssertPngPixels(secondImages[6].Image,
            [TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 50,
             TranslucentForeground.R, TranslucentForeground.G, TranslucentForeground.B, 128]);
    }

    private static CustomDrawImage[] Images(ControlFrame frame, ImageDrawingControl control) =>
        ((CustomControlDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, control)).Drawing!)
            .Commands.ToArray().OfType<CustomDrawImage>().ToArray();

    private static void AssertSvgColours(CapturedIcon image, RgbaColor currentColour)
    {
        DecodedRasterImage pixels = image.Resolve(10, 10);
        AssertPixel(pixels, 2, 5, currentColour, 255);
        AssertPixel(pixels, 7, 5, new RgbaColor(FixedSvgColour.R, FixedSvgColour.G, FixedSvgColour.B, 255), 255);
    }

    private static void AssertSvgPixels(CapturedIcon image, RgbaColor currentColour, RgbaColor explicitColour)
    {
        DecodedRasterImage pixels = image.Resolve(10, 10);
        AssertPixelWithSvgRounding(pixels, 2, 5, currentColour, currentColour.A);
        AssertPixelWithSvgRounding(pixels, 7, 5, explicitColour, explicitColour.A);
    }

    private static void AssertPixelWithSvgRounding(DecodedRasterImage image, int x, int y,
        RgbaColor colour, byte alpha)
    {
        int offset = (y * image.Width + x) * 4;
        byte[] actual = image.RgbaPixels.Slice(offset, 4).ToArray();
        Assert.That(actual[0], Is.InRange(Math.Max(0, colour.R - 1), Math.Min(255, colour.R + 1)));
        Assert.That(actual[1], Is.InRange(Math.Max(0, colour.G - 1), Math.Min(255, colour.G + 1)));
        Assert.That(actual[2], Is.InRange(Math.Max(0, colour.B - 1), Math.Min(255, colour.B + 1)));
        Assert.That(actual[3], Is.EqualTo(alpha));
    }

    private static void AssertPngPixels(CapturedIcon image, byte[] expected)
    {
        DecodedRasterImage pixels = image.Resolve(2, 1);
        Assert.That(pixels.RgbaPixels.ToArray(), Is.EqualTo(expected));
    }

    private static void AssertPixel(DecodedRasterImage image, int x, int y, RgbaColor colour, byte alpha)
    {
        int offset = (y * image.Width + x) * 4;
        Assert.That(image.RgbaPixels.Slice(offset, 4).ToArray(),
            Is.EqualTo(new byte[] { colour.R, colour.G, colour.B, alpha }));
    }

    private sealed class ImageDrawingControl(SvgImage svg, RasterImage png) : CustomControl
    {
        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(60, 60, 10);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            drawing.DrawImage(svg, new LogicalBounds(0, 0, 10, 10), tintWithCurrentColor: false,
                foreground: FirstForeground);
            drawing.DrawImage(svg, new LogicalBounds(10, 0, 10, 10), tintWithCurrentColor: false,
                foreground: SecondForeground);
            drawing.DrawImage(svg, new LogicalBounds(20, 0, 10, 10));
            drawing.DrawImage(png, new LogicalBounds(30, 0, 10, 10), tintWithCurrentColor: false);
            drawing.DrawImage(png, new LogicalBounds(40, 0, 10, 10), default);
            drawing.DrawImage(png, new LogicalBounds(50, 0, 10, 10), tintWithCurrentColor: true,
                foreground: FirstForeground);
            drawing.DrawImage(png, new LogicalBounds(60, 0, 10, 10), tintWithCurrentColor: true,
                foreground: TranslucentForeground);
            drawing.DrawImage(svg, new LogicalBounds(70, 0, 10, 10), tintWithCurrentColor: false,
                foreground: TranslucentForeground);
            drawing.DrawImage(svg, new LogicalBounds(80, 0, 10, 10), tintWithCurrentColor: true,
                foreground: TranslucentForeground);
        }
    }
}
