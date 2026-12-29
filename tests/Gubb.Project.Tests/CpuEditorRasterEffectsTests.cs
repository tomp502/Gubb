using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Rendering.Cpu;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

public sealed partial class CpuEditorRasterTests
{
    [Test]
    public void CssReviewControlFrameKeepsTheSinglePixelAtAScaledClippedEdge()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 4;
        const int height = 2;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var bounds = new LogicalBounds(0, 0, 1, 1);
        var control = new CapturedControl(new RectangleDrawing(new RgbaColor(220, 40, 20, 255)),
            bounds, bounds, null, false, bounds, Transform: new DisplayTransform(2, 1, 0, 0));
        using var frame = new ControlFrame([control]);

        frame.Draw(context, new LogicalBounds(0, 0, width, height), 0, 0,
            new LogicalBounds(1, 0, 1, 1));

        Assert.That(pixels[1 * 4 + 3], Is.EqualTo(255),
            "source interval [0.5, 1) must retain the destination pixel at the one-pixel host clip");
    }

    [Test]
    public void CssReviewExternalViewportClipKeepsOffWindowForegroundBlurSupport()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 4;
        const int height = 4;
        var viewport = new LogicalBounds(0, 0, width, height);
        byte[] ordinaryPixels = new byte[width * height * 4];
        byte[] externallyClippedPixels = new byte[width * height * 4];
        var ordinaryContext = new CpuDrawingContext(ordinaryPixels, width, height, width * 4, provider);
        var externallyClippedContext = new CpuDrawingContext(externallyClippedPixels, width, height, width * 4, provider);
        var owner = new UiElement();
        var sourceBounds = new LogicalBounds(-3, -3, 10, 10);
        var control = new CapturedControl(new RectangleDrawing(new RgbaColor(220, 40, 20, 255)),
            sourceBounds, sourceBounds, null, false, sourceBounds,
            OpacityGroups: [new CapturedOpacityGroup(owner, 1, FilterX: 1, FilterY: 1)]);
        using var frame = new ControlFrame([control]);

        frame.Draw(ordinaryContext, viewport);
        frame.Draw(externallyClippedContext, viewport, 0, 0, viewport);

        Assert.That(ordinaryPixels[3], Is.EqualTo(255), "the ordinary replay keeps foreground ink above the window edge");
        Assert.That(externallyClippedPixels[3], Is.EqualTo(255),
            "an external viewport clip must preserve the same foreground blur support");
    }

    [Test]
    public void CpuOpacityGroupAppliesOpacityOnceToTheCompositedSubtree()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 8;
        const int height = 4;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);

        context.DrawOpacityGroup(new LogicalBounds(1, 1, 4, 2), 0.5, () =>
        {
            using (context.BeginControl(new LogicalBounds(1, 1, 4, 2)))
            {
                context.FillRectangle(new LogicalBounds(0, 0, 4, 2), new RgbaColor(240, 20, 0, 128));
                context.FillRectangle(new LogicalBounds(1, 0, 3, 2), new RgbaColor(0, 40, 240, 128));
            }
        });

        int isolated = (1 * width + 1) * 4;
        int overlap = (1 * width + 2) * 4;
        Assert.That(pixels[isolated + 3], Is.InRange(63, 65));
        Assert.That(pixels[overlap + 3], Is.InRange(95, 97));
        Assert.That(pixels[(1 * width) * 4 + 3], Is.Zero, "pixels outside the bounded layer stay clear");
    }

    [Test]
    public void CpuClippedGroupMasksReplayedPixelsAtScaledNonzeroOrigin()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 12;
        const int height = 12;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider,
            scale: 2, offsetX: 1, offsetY: 1);
        var bounds = new LogicalBounds(0, 0, 4, 4);
        var triangle = new ShapeContour([(0, 0), (4, 0), (0, 4)]);

        context.DrawClippedGroup(bounds, triangle, () =>
        {
            using (context.BeginControl(bounds))
                context.FillRectangle(bounds, new RgbaColor(220, 40, 20, 255));
        });

        Assert.That(pixels[(5 * width + 5) * 4 + 3], Is.EqualTo(255),
            "the pixel inside the scaled triangle keeps the replayed colour");
        Assert.That(pixels[(6 * width + 6) * 4 + 3], Is.Zero,
            "the pixel outside the scaled triangle is masked");
        Assert.That(pixels[(1 * width + 1) * 4 + 3], Is.Zero,
            "the nonzero drawing origin is preserved when mapping the contour");
    }

    [Test]
    public void CpuClippedGroupCompositesFractionalMaskOverExistingPixels()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 4;
        const int height = 1;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var bounds = new LogicalBounds(0, 0, width, height);
        var contour = new ShapeContour([(0.25, 0), (2.25, 0), (2.25, 1), (0.25, 1)]);
        using (context.BeginControl(bounds))
            context.FillRectangle(bounds, new RgbaColor(0, 0, 255, 255));

        context.DrawClippedGroup(bounds, contour, () =>
        {
            using (context.BeginControl(bounds))
                context.FillRectangle(bounds, new RgbaColor(0, 255, 0, 255));
            using (context.BeginControl(bounds))
                context.FillRectangle(bounds, new RgbaColor(255, 0, 0, 255));
        });

        // BGRA. Clipping each child separately would let the green control show through.
        Assert.That(pixels, Is.EqualTo(new byte[]
        {
            64, 0, 191, 255,
            0, 0, 255, 255,
            191, 0, 64, 255,
            255, 0, 0, 255
        }));
    }

    [Test]
    public void CpuTransformMapsSignedScaleAndTranslationWithinDestinationClip()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 12;
        const int height = 6;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);

        context.DrawTransformed(new LogicalBounds(2, 1, 3, 2), new DisplayTransform(-1.25, 1.5, 9.25, -0.25),
            new LogicalBounds(4, 2, 3, 2), replay =>
            {
                using (replay.BeginControl(new LogicalBounds(2, 1, 3, 2)))
                    replay.FillRectangle(new LogicalBounds(0, 0, 3, 2), new RgbaColor(255, 0, 0, 255));
            });

        Assert.That(pixels[(2 * width + 4) * 4 + 3], Is.EqualTo(255));
        Assert.That(pixels[(2 * width + 3) * 4 + 3], Is.Zero, "the destination clip removes transformed pixels outside it");
        Assert.That(pixels[(2 * width + 7) * 4 + 3], Is.Zero);
    }

    [Test]
    public void CpuTransformRendersOnlySourceInkVisibleThroughTheHostClip()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 12;
        const int height = 6;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var sourceInk = new LogicalBounds(-50_000, 0, 100_000, 4);
        var viewport = new LogicalBounds(0, 0, width, height);

        context.DrawTransformed(sourceInk, DisplayTransform.Identity, viewport, replay =>
        {
            using (replay.BeginControl(sourceInk))
                replay.FillRectangle(new LogicalBounds(50_000, 1, 1, 1), new RgbaColor(20, 200, 80, 255));
        });

        Assert.That(pixels[(1 * width) * 4 + 3], Is.EqualTo(255));
        Assert.That(pixels[(1 * width + 1) * 4 + 3], Is.Zero);
    }

    [Test]
    public void CpuTransformDrawsWholePixelTranslationDirectlyAndRestoresTheParentContext()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 10;
        const int height = 8;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var sourceInk = new LogicalBounds(1, 1, 5, 3);
        var hostClip = new LogicalBounds(4, 2, 3, 3);

        context.DrawTransformed(sourceInk, new DisplayTransform(1, 1, 3, 2), hostClip, replay =>
        {
            using (replay.BeginControl(sourceInk))
                replay.FillRectangle(new LogicalBounds(0, 0, sourceInk.Width, sourceInk.Height),
                    new RgbaColor(220, 30, 60, 255));
        });

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            byte expectedAlpha = x is >= 4 and < 7 && y is >= 3 and < 5 ? byte.MaxValue : (byte)0;
            Assert.That(pixels[(y * width + x) * 4 + 3], Is.EqualTo(expectedAlpha),
                $"translated ink is clipped to the projected host rectangle at ({x}, {y})");
        }

        using (context.BeginControl(new LogicalBounds(0, 0, 1, 1)))
            context.FillRectangle(new LogicalBounds(0, 0, 1, 1), new RgbaColor(20, 80, 160, 255));

        Assert.That(pixels[3], Is.EqualTo(byte.MaxValue), "the parent pixel mapping is restored after replay");
        Assert.That(pixels[4 * 4 + 3], Is.Zero, "translation and clipping do not leak into later drawing");
    }

    [Test]
    public void CpuIntegralTranslationUsesTheParentDeviceOffset()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 12;
        const int height = 8;
        const double scale = 1.5;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider,
            scale, offsetX: 0.25, offsetY: 0.5);
        var sourceInk = new LogicalBounds(1, 1, 2, 2);
        var clip = new LogicalBounds(1.5, 1.5, 2, 2);

        context.DrawTransformed(sourceInk, new DisplayTransform(1, 1, 2d / 3, 2d / 3), clip, replay =>
        {
            using (replay.BeginControl(sourceInk))
                replay.FillRectangle(new LogicalBounds(0, 0, sourceInk.Width, sourceInk.Height),
                    new RgbaColor(40, 180, 90, 255));
        });

        Assert.That(Pixel(pixels, width, 3, 3)[3], Is.EqualTo(byte.MaxValue),
            "one device pixel of movement includes the parent's fractional device offset");
        Assert.That(Pixel(pixels, width, 2, 3)[3], Is.Zero,
            "the transformed content does not paint before its rounded destination edge");

        Assert.Throws<InvalidOperationException>(() => context.DrawTransformed(sourceInk,
            new DisplayTransform(1, 1, 2d / 3, 2d / 3), clip,
            static _ => throw new InvalidOperationException("replay failed")));
        using (context.BeginControl(new LogicalBounds(0, 0, 1, 1)))
            context.FillRectangle(new LogicalBounds(0, 0, 1, 1), new RgbaColor(10, 20, 30, 255));
        Assert.That(Pixel(pixels, width, 0, 1)[3], Is.EqualTo(byte.MaxValue),
            "the parent device offset and clip are restored after an exception");
    }

    [Test]
    public void CpuIntegralTranslationKeepsFilteredGroupOpacityAndBackdropOnTheTranslatedDestination()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 20;
        const int height = 10;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var viewport = new LogicalBounds(0, 0, width, height);
        using (context.BeginControl(viewport))
        {
            context.FillRectangle(new LogicalBounds(0, 0, 10, height), new RgbaColor(220, 220, 220, 255));
            context.FillRectangle(new LogicalBounds(10, 0, 10, height), new RgbaColor(30, 30, 30, 255));
        }

        var panel = new LogicalBounds(4, 2, 8, 4);
        var group = new BlurGroup(panel, viewport, RoundedBoxContour.FromUniformRadius(panel, 0),
            1, 0, 1, 0, 0.5);
        context.DrawTransformed(panel, new DisplayTransform(1, 1, 2, 0), viewport, replay =>
            replay.DrawBlurGroup(group, child =>
            {
                using (child.BeginControl(panel))
                    child.FillRectangle(new LogicalBounds(1, 1, 2, 2), new RgbaColor(180, 20, 30, 255));
            }));

        Assert.That(Pixel(pixels, width, 8, 3)[2], Is.InRange(31, 219),
            "the translated group blends its filtered foreground and backdrop once");
        Assert.That(Pixel(pixels, width, 6, 3)[2], Is.LessThan(220),
            "filtered foreground support remains visible beside the translated source");
        Assert.That(Pixel(pixels, width, 15, 3)[2], Is.EqualTo(30),
            "the translated clip leaves pixels beyond the panel unchanged");
    }

    [Test]
    public void CpuIntegralTranslationWithASmallViewportAvoidsSurfaceSizedCopies()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 256;
        const int height = 128;
        var context = new CpuDrawingContext(new byte[width * height * 4], width, height, width * 4, provider);
        var sourceInk = new LogicalBounds(-10_000, -10_000, 20_000, 20_000);
        var viewport = new LogicalBounds(0, 0, width, height);
        var transform = new DisplayTransform(1, 1, 1, 0);

        void Draw() => context.DrawTransformed(sourceInk, transform, viewport, replay =>
        {
            using (replay.BeginControl(sourceInk))
                replay.FillRectangle(new LogicalBounds(0, 0, sourceInk.Width, sourceInk.Height),
                    new RgbaColor(40, 80, 120, 255));
        });

        Draw();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Draw();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        TestContext.WriteLine($"Integral translation allocated {allocated:N0} bytes for a {width}×{height} viewport.");
        Assert.That(allocated, Is.LessThan(32 * 1024),
            "the direct move does not allocate the two viewport-sized pixel layers used for sampling");
    }

    [Test]
    public void CpuTransformKeepsTheSourcePixelAtAOnePixelVisibleClippedEdge()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 4;
        const int height = 2;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var sourceInk = new LogicalBounds(0, 0, 10, 1);

        context.DrawTransformed(sourceInk, new DisplayTransform(2, 1, 0, 0),
            new LogicalBounds(1, 0, 1, 1), replay =>
            {
                using (replay.BeginControl(sourceInk))
                    replay.FillRectangle(new LogicalBounds(0, 0, 10, 1), new RgbaColor(255, 0, 0, 255));
            });

        Assert.That(pixels[7], Is.EqualTo(255), "the visible clipped pixel samples source pixel zero");
        Assert.That(pixels[3], Is.Zero, "the host clip still limits the transformed output");
    }

    [Test]
    public void CpuBlurGroupSpreadsPremultipliedForegroundAlpha()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 16;
        const int height = 8;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var bounds = new LogicalBounds(2, 2, 8, 3);
        var group = new BlurGroup(bounds, new LogicalBounds(0, 0, width, height),
            RoundedBoxContour.FromUniformRadius(bounds, 0), 1, 1, 0, 0, 1);

        context.DrawBlurGroup(group, replay =>
        {
            using (replay.BeginControl(bounds))
                replay.FillRectangle(new LogicalBounds(3, 1, 2, 1), new RgbaColor(180, 20, 40, 255));
        });

        Assert.That(pixels[(3 * width + 4) * 4 + 3], Is.GreaterThan(0), "blur reaches a neighbouring transparent pixel");
        Assert.That(pixels[(3 * width + 4) * 4], Is.LessThanOrEqualTo(pixels[(3 * width + 4) * 4 + 3]),
            "the blurred colour remains premultiplied");
    }

    [Test]
    public void CpuBlurKeepsItsKernelRoundingAtSigmaEightPointEight()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 64;
        const int height = 5;
        const int stripX = 20;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var bounds = new LogicalBounds(0, 0, width, height);
        var group = new BlurGroup(bounds, bounds, RoundedBoxContour.FromUniformRadius(bounds, 0),
            8.8, 0, 0, 0, 1);

        context.DrawBlurGroup(group, replay =>
        {
            var strip = new LogicalBounds(stripX, 0, 1, height);
            using (replay.BeginControl(strip))
                replay.FillRectangle(new LogicalBounds(0, 0, strip.Width, strip.Height),
                    new RgbaColor(255, 255, 255, 255));
        });

        int middleRow = height / 2;
        Assert.That(pixels[(middleRow * width + stripX + 16) * 4 + 3], Is.Zero,
            "CPU's 8.8 kernel rounds this sample offset to 17, leaving the pixel at 16 clear");
        Assert.That(pixels[(middleRow * width + stripX + 17) * 4 + 3], Is.GreaterThan(0),
            "CPU's 8.8 kernel includes the pixel at offset 17");
    }

    [Test]
    public void CpuBlurGroupUsesOffWindowForegroundInkButCompositesOnlyVisibleBounds()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 6;
        const int height = 4;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var bounds = new LogicalBounds(0, 0, 4, 4);
        var sourceBounds = new LogicalBounds(-3, -3, 10, 10);
        var group = new BlurGroup(bounds, new LogicalBounds(0, 0, width, height),
            RoundedBoxContour.FromUniformRadius(bounds, 0), 1, 1, 0, 0, 1,
            SourceBounds: sourceBounds);

        context.DrawBlurGroup(group, replay =>
        {
            using (replay.BeginControl(sourceBounds))
                replay.FillRectangle(new LogicalBounds(0, 0, 10, 10), new RgbaColor(255, 0, 0, 255));
        });

        int visibleEdge = 0;
        Assert.That(pixels[visibleEdge + 2], Is.InRange(254, 255), "full red source support keeps the visible edge fully red");
        Assert.That(pixels[visibleEdge + 3], Is.InRange(254, 255));
        Assert.That(pixels[(1 * width + 4) * 4 + 3], Is.Zero, "blurred ink is clipped to the visible group bounds");
    }

    [Test]
    public void CpuBackdropBlurSamplesAndWritesOnlyInsideItsRoundedPanel()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 16;
        const int height = 8;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var viewport = new LogicalBounds(0, 0, width, height);
        using (context.BeginControl(viewport))
        {
            context.FillRectangle(new LogicalBounds(0, 0, 8, height), new RgbaColor(255, 255, 255, 255));
            context.FillRectangle(new LogicalBounds(8, 0, 8, height), new RgbaColor(0, 0, 0, 255));
        }

        var panel = new LogicalBounds(2, 1, 10, 6);
        var group = new BlurGroup(panel, viewport, RoundedBoxContour.FromUniformRadius(panel, 2),
            0, 0, 1, 1, 1, BackdropClip: new LogicalBounds(0, 0, 10, height));
        context.DrawBlurGroup(group, static _ => { });

        byte centre = pixels[(3 * width + 8) * 4];
        Assert.That(centre, Is.InRange((byte)1, (byte)254), "the white and black backdrop are softened at their boundary");
        Assert.That(pixels[(3 * width + 8) * 4 + 3], Is.EqualTo(255));
        Assert.That(pixels[(3 * width + 10) * 4], Is.Zero,
            "backdrop sampling and replacement stop at the original window clip");
        Assert.That(pixels[(3 * width + 1) * 4], Is.EqualTo(255), "pixels outside the panel stay unchanged");
        Assert.That(pixels[(3 * width + 13) * 4], Is.Zero, "pixels outside the panel stay unchanged");
    }

    [Test]
    public void CpuCombinedBlurAndBackdropApplyGroupOpacityOnce()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 16;
        const int height = 8;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var viewport = new LogicalBounds(0, 0, width, height);
        using (context.BeginControl(viewport))
        {
            context.FillRectangle(new LogicalBounds(0, 0, 8, height), new RgbaColor(255, 255, 255, 255));
            context.FillRectangle(new LogicalBounds(8, 0, 8, height), new RgbaColor(0, 0, 0, 255));
        }

        var panel = new LogicalBounds(2, 1, 10, 6);
        var group = new BlurGroup(panel, viewport, RoundedBoxContour.FromUniformRadius(panel, 0),
            1, 1, 1, 1, 0.5);
        int replayCount = 0;
        context.DrawBlurGroup(group, replay =>
        {
            replayCount++;
            using (replay.BeginControl(panel))
                replay.FillRectangle(new LogicalBounds(5, 1, 2, 2), new RgbaColor(255, 0, 0, 255));
        });

        int index = (3 * width + 8) * 4;
        Assert.That(replayCount, Is.EqualTo(1));
        Assert.That(pixels[index + 3], Is.EqualTo(255));
        Assert.That(pixels[index], Is.GreaterThan(0), "foreground blur contributes red inside the backdrop panel");
        Assert.That(pixels[index], Is.LessThan(255), "group opacity blends the blurred scene with the original backdrop once");
    }
}
