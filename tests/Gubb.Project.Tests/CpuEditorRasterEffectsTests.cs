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
