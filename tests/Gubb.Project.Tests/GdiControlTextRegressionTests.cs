using Gubb.Assets;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting.Win32;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Proofs.Win32;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GdiControlTextRegressionTests
{
    [Test]
    [Platform("Win")]
    public void ControlFrameKeepsTheSourcePixelAtAThreeTimesScaledClippedEdge()
    {
        const int width = 4, height = 2;
        const uint background = 0xff202020;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, background);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var bounds = new LogicalBounds(0, 0, 1, 1);
        var control = new CapturedControl(new RectangleDrawing(new RgbaColor(255, 0, 0, 255)),
            bounds, bounds, null, false, bounds, Transform: new DisplayTransform(3, 1, 0, 0));
        using var frame = new ControlFrame([control]);

        frame.Draw(context, new LogicalBounds(0, 0, width, height), 0, 0,
            new LogicalBounds(1, 0, 1, 1));

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels[1], Is.EqualTo(0xffff0000), "the one-pixel host clip retains the source sample");
        Assert.That(pixels[0], Is.EqualTo(background), "the exact destination clip keeps the preceding pixel clear");
    }

    [Test]
    [Platform("Win")]
    public void ControlScopesRestoreNestedClipAndSaveDepthBeforeDrawingTheNextSibling()
    {
        const int width = 24, height = 16;
        const uint background = 0xff202020;
        uint red = ToPixel(new RgbColor(255, 0, 0));
        uint green = ToPixel(new RgbColor(0, 255, 0));
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        surface.FillPixels(0, 0, width, height, background);
        using var renderer = new GdiRenderSession(0);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));

        var emptyBounds = new LogicalBounds(0, 0, 6, 6);
        using (context.BeginControl(emptyBounds, new LogicalBounds(6, 0, 0, 6)))
            context.FillRectangle(new LogicalBounds(0, 0, 6, 6), new RgbColor(255, 0, 0));

        Assert.That(surface.ReadPixels(), Is.All.EqualTo(background), "An empty control clip draws no pixels.");

        int savedOuterState = NativeMethods.SaveDC(surface.DeviceContext);
        Assert.That(savedOuterState, Is.GreaterThan(0), "The proof DC must retain an outer save state.");
        try
        {
            var firstBounds = new LogicalBounds(2, 2, 8, 8);
            var failure = new InvalidOperationException("Stop after drawing through the nested clip.");
            InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            {
                using (context.BeginControl(firstBounds))
                using (context.BeginRoundedClip(RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 4, 4), 2)))
                {
                    context.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbColor(255, 0, 0));
                    throw failure;
                }
            })!;

            Assert.That(thrown, Is.SameAs(failure));

            var siblingBounds = new LogicalBounds(14, 4, 6, 6);
            using (context.BeginControl(siblingBounds))
                context.FillRectangle(new LogicalBounds(0, 0, 4, 4), new RgbColor(0, 255, 0));

            uint[] pixels = surface.ReadPixels();
            Assert.That(pixels[4 * width + 14], Is.EqualTo(green), "The sibling draws at its own origin.");
            Assert.That(pixels[4 * width + 13], Is.EqualTo(background), "The sibling does not draw before its bounds.");
            Assert.That(pixels[4 * width + 18], Is.EqualTo(background), "The sibling does not draw past its fill.");
            Assert.That(pixels[4 * width + 7], Is.EqualTo(background), "The nested clip excludes the rest of the first fill.");
            Assert.That(pixels[3 * width + 4], Is.EqualTo(red), "The nested rounded clip retains its interior draw.");

            Assert.That(NativeMethods.RestoreDC(surface.DeviceContext, savedOuterState), Is.True,
                "The control scopes must restore their own DC saves and leave the outer save available.");
            savedOuterState = 0;
        }
        finally
        {
            if (savedOuterState != 0)
                NativeMethods.RestoreDC(surface.DeviceContext, savedOuterState);
        }
    }

    [Test]
    [Platform("Win")]
    public void RoundedFrameBorderUsesTheGdiFallbackForDistinctEdgeColours()
    {
        const int width = 50, height = 50;
        const double scale = 1.25;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 120, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, 0xff000000);
        using var context = new GdiDrawingContext(surface.DeviceContext, 120,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width / scale, height / scale));
        var bounds = new LogicalBounds(4, 4, 24, 24);
        var left = new CapturedBorderEdge(2, new RgbaColor(20, 40, 220, 128));
        var top = new CapturedBorderEdge(2, new RgbaColor(220, 40, 20, 128));
        var right = new CapturedBorderEdge(2, new RgbaColor(20, 180, 40, 128));
        var bottom = new CapturedBorderEdge(2, new RgbaColor(200, 180, 20, 128));
        var decoration = new CapturedBoxDecoration(null, left, right, top, bottom, 8);

        using (context.BeginControl(new LogicalBounds(0, 0, width / scale, height / scale)))
            RoundedBoxPainter.DrawFrameBorder(context, bounds, decoration, scale);

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels[5 * width + 20] & 0x00ffffffu,
            Is.EqualTo(ToPixel(new RgbColor(110, 20, 10))), "top edge");
        Assert.That(pixels[7 * width + 20] & 0x00ffffffu,
            Is.EqualTo(ToPixel(new RgbColor(55, 10, 5))),
            "the half-covered straight row blends at half the edge opacity");
        Assert.That(pixels[20 * width + 5] & 0x00ffffffu,
            Is.EqualTo(ToPixel(new RgbColor(10, 20, 110))), "left edge");
    }

    [Test]
    [Platform("Win")]
    public void OpacityGroupBlendsTheSavedBackdropAndClampsToTheWindowlessViewport()
    {
        const int width = 32, height = 32;
        const uint background = 0xff000000;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        var client = new NativeMethods.Rect { Right = width, Bottom = height };
        surface.FillPixels(0, 0, width, height, background);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96, client,
            new GdiFontFamilyResolver(), renderer, viewport: new LogicalBounds(0, 0, 16, 16));
        var groupBounds = new LogicalBounds(8, 8, 24, 24);

        context.DrawOpacityGroup(groupBounds, 0.5, () =>
        {
            using (context.BeginControl(groupBounds))
                context.FillRectangle(new LogicalBounds(0, 0, 24, 24), new RgbColor(255, 0, 0));
            using (context.BeginControl(new LogicalBounds(12, 12, 8, 8)))
                context.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbColor(255, 255, 255));
        });

        uint[] pixels = surface.ReadPixels();
        uint blended = pixels[14 * width + 14];
        uint redOnly = pixels[10 * width + 10];
        Assert.That(pixels[7 * width + 10], Is.EqualTo(background), "Pixels outside the group keep the backdrop.");
        Assert.That(pixels[20 * width + 10], Is.EqualTo(background), "Pixels outside the viewport keep the backdrop.");
        Assert.That(((blended >> 16) & 0xff), Is.InRange(126u, 129u));
        Assert.That(((blended >> 8) & 0xff), Is.InRange(126u, 129u));
        Assert.That((blended & 0xff), Is.InRange(126u, 129u));
        Assert.That(((redOnly >> 16) & 0xff), Is.InRange(126u, 129u));
        Assert.That(((redOnly >> 8) & 0xff), Is.Zero);
        Assert.That((redOnly & 0xff), Is.Zero);
    }

    [Test]
    [Platform("Win")]
    public void BlurGroupSpreadsPremultipliedInkAcrossItsSourceEdgeAndKeepsTheAncestorClip()
    {
        const int width = 48, height = 32;
        const uint background = 0xff000000;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, background);
        var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var clip = new LogicalBounds(0, 0, width, height);
        var groupBounds = new LogicalBounds(8, 6, 32, 20);
        var panel = RoundedBoxContour.FromUniformRadius(groupBounds, 0);

        try
        {
            context.DrawBlurGroup(new BlurGroup(groupBounds, clip, panel, 2, 2, 0, 0, 1), child =>
            {
                var ink = new LogicalBounds(16, 12, 8, 8);
                using (child.BeginControl(ink, clip))
                    child.FillRectangle(new LogicalBounds(0, 0, ink.Width, ink.Height), new RgbColor(255, 255, 255));
            });
        }
        finally { context.Dispose(); }

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels[16 * width + 16], Is.Not.EqualTo(0xffffffffu), "Blur must soften the source edge and centre.");
        Assert.That(pixels[16 * width + 14] & 0x00ffffff, Is.GreaterThan(0u), "Ink must extend past its sharp source edge.");
        Assert.That(pixels[16 * width + 7], Is.EqualTo(background), "Ink outside the group and ancestor clip must remain unchanged.");
        Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero, "All temporary blur surfaces must be released after drawing.");
    }

    [Test]
    [Platform("Win")]
    public void BlurGroupKeepsItsKernelRoundingAtSigmaEightPointEight()
    {
        const int width = 64, height = 5;
        const int stripX = 20;
        const uint background = 0xff000000;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, background);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var bounds = new LogicalBounds(0, 0, width, height);

        context.DrawBlurGroup(new BlurGroup(bounds, bounds, RoundedBoxContour.FromUniformRadius(bounds, 0),
            8.8, 0, 0, 0, 1), child =>
        {
            var strip = new LogicalBounds(stripX, 0, 1, height);
            using (child.BeginControl(strip, bounds))
                child.FillRectangle(new LogicalBounds(0, 0, strip.Width, strip.Height), new RgbColor(255, 255, 255));
        });

        uint[] pixels = surface.ReadPixels();
        int middleRow = height / 2;
        Assert.That(pixels[middleRow * width + stripX + 16] & 0x00ffffffu, Is.GreaterThan(0u),
            "GDI's 8.8 kernel rounds this sample offset to 16, leaving ink at the pixel 16 away");
        Assert.That(pixels[middleRow * width + stripX + 17], Is.EqualTo(background),
            "GDI's 8.8 kernel has no tap at offset 17");
        Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero, "Blur surfaces retire after the offscreen draw.");
    }

    [Test]
    [Platform("Win")]
    public void BlurGroupUsesForegroundInkOutsideTheWindowAndKeepsTheDestinationClipped()
    {
        const int width = 24, height = 20;
        const uint background = 0xff000000;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, background);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var groupBounds = new LogicalBounds(0, 4, 12, 10);
        var panel = RoundedBoxContour.FromUniformRadius(groupBounds, 0);

        context.DrawBlurGroup(new BlurGroup(groupBounds, groupBounds, panel, 2, 2, 0, 0, 1,
            SourceBounds: new LogicalBounds(-5, 0, 17, 20)), child =>
        {
            var ink = new LogicalBounds(-3, 8, 3, 4);
            using (child.BeginControl(ink, new LogicalBounds(-5, 0, 29, 20)))
                child.FillRectangle(new LogicalBounds(0, 0, ink.Width, ink.Height), new RgbColor(255, 0, 0));
        });

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels[10 * width] & 0x00ff0000u, Is.GreaterThan(0u),
            "Red ink outside the window contributes to the foreground blur at the clipped window edge.");
        Assert.That(pixels[10 * width + 12], Is.EqualTo(background),
            "The filtered foreground is cropped to the clipped blur destination.");
        Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero,
            "Both expanded foreground surfaces must retire after drawing.");
    }

    [Test]
    [Platform("Win")]
    public void BackdropBlurUsesTheParentImageAndKeepsForegroundSharpInsideRoundedPanel()
    {
        const int width = 48, height = 32;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        const uint black = 0xff000000;
        const uint white = 0xffffffff;
        surface.FillPixels(0, 0, width, height, black);
        surface.FillPixels(24, 0, width, height, white);
        var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var panelBounds = new LogicalBounds(12, 8, 24, 16);
        var panel = RoundedBoxContour.FromUniformRadius(panelBounds, 5);
        var clip = new LogicalBounds(0, 0, width, height);

        try
        {
            context.DrawBlurGroup(new BlurGroup(panelBounds, clip, panel, 0, 0, 2, 2, 1), child =>
            {
                var foreground = new LogicalBounds(21, 13, 6, 6);
                using (child.BeginControl(foreground, clip))
                    child.FillRectangle(new LogicalBounds(0, 0, foreground.Width, foreground.Height), new RgbColor(255, 255, 255));
            });
        }
        finally { context.Dispose(); }

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels[15 * width + 23] & 0x00ffffff, Is.EqualTo(0x00ffffffu),
            "Foreground content must be drawn sharply over the blurred backdrop.");
        uint blurredBoundary = pixels[10 * width + 22];
        Assert.That((blurredBoundary & 0x00ffffff), Is.GreaterThan(0u).And.LessThan(0x00ffffffu),
            "The backdrop boundary under the panel must be blurred.");
        Assert.That(pixels[8 * width + 12], Is.EqualTo(black), "Rounded panel corners must leave the parent backdrop visible.");
        Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero, "All temporary blur surfaces must be released after drawing.");
    }

    [Test]
    [Platform("Win")]
    public void TransparentNestedBackdropDoesNotBlurTheParentBackdropTwice()
    {
        const int width = 48, height = 32;
        var panelBounds = new LogicalBounds(12, 8, 24, 16);
        var childBounds = new LogicalBounds(16, 8, 12, 16);
        var clip = new LogicalBounds(0, 0, width, height);

        uint[] Render(bool withTransparentChildBackdrop)
        {
            using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
            using var renderer = new GdiRenderSession(0);
            surface.FillPixels(0, 0, 24, height, 0xff000000);
            surface.FillPixels(24, 0, width, height, 0xffffffff);
            using var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
                viewport: clip);
            var panel = RoundedBoxContour.FromUniformRadius(panelBounds, 5);
            var childPanel = RoundedBoxContour.FromUniformRadius(childBounds, 3);

            context.DrawBlurGroup(new BlurGroup(panelBounds, clip, panel, 0, 0, 2, 2, 1,
                HasBackdropDescendant: withTransparentChildBackdrop), parent =>
            {
                if (withTransparentChildBackdrop)
                    parent.DrawBlurGroup(new BlurGroup(childBounds, clip, childPanel, 0, 0, 2, 2, 1), _ => { });
            });

            Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero,
                "Backdrop and replay surfaces must retire after each render.");
            return surface.ReadPixels();
        }

        uint[] singleBackdrop = Render(withTransparentChildBackdrop: false);
        uint[] nestedBackdrop = Render(withTransparentChildBackdrop: true);

        Assert.That(nestedBackdrop, Is.EqualTo(singleBackdrop),
            "A fully transparent child backdrop must not blur the already-blurred parent backdrop again.");
    }

    [Test]
    [Platform("Win")]
    public void ThrowingBlurForegroundReplayReleasesTemporarySurfaces()
    {
        const int width = 32, height = 24;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        surface.FillPixels(0, 0, width, height, 0xff202020);
        var defaults = new GdiAlphaNativeOperations();
        var liveDeviceContexts = new HashSet<nint>();
        var liveBitmaps = new HashSet<nint>();
        int liveDeviceContextCountAtFailure = 0;
        int liveBitmapCountAtFailure = 0;
        bool badDelete = false;
        var native = new GdiAlphaNativeOperations
        {
            CreateCompatibleDC = compatibleDc =>
            {
                nint created = defaults.CreateCompatibleDC(compatibleDc);
                if (created != 0) liveDeviceContexts.Add(created);
                return created;
            },
            CreateAlphaDibSection = (nint compatibleDc, int surfaceWidth, int surfaceHeight, out nint bits) =>
            {
                nint bitmap = defaults.CreateAlphaDibSection(compatibleDc, surfaceWidth, surfaceHeight, out bits);
                if (bitmap != 0) liveBitmaps.Add(bitmap);
                return bitmap;
            },
            SelectObject = defaults.SelectObject,
            GdiFlush = defaults.GdiFlush,
            DeleteDC = deviceContext =>
            {
                bool deleted = defaults.DeleteDC(deviceContext);
                if (!deleted || !liveDeviceContexts.Remove(deviceContext)) badDelete = true;
                return deleted;
            },
            DeleteObject = bitmap =>
            {
                bool deleted = defaults.DeleteObject(bitmap);
                if (!deleted || !liveBitmaps.Remove(bitmap)) badDelete = true;
                return deleted;
            }
        };
        using var renderer = new GdiRenderSession(0, native);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var bounds = new LogicalBounds(4, 4, 24, 16);
        var panel = RoundedBoxContour.FromUniformRadius(bounds, 0);
        var replayFailure = new InvalidOperationException("Test replay failure.");

        Assert.That(Assert.Throws<InvalidOperationException>(() => context.DrawBlurGroup(
            new BlurGroup(bounds, bounds, panel, 2, 2, 0, 0, 1), _ =>
            {
                liveDeviceContextCountAtFailure = liveDeviceContexts.Count;
                liveBitmapCountAtFailure = liveBitmaps.Count;
                throw replayFailure;
            })), Is.SameAs(replayFailure),
            "The replay callback's exception must propagate unchanged.");

        Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero,
            "No temporary alpha surfaces must be pending retirement after callback failure.");
        Assert.That(liveDeviceContextCountAtFailure, Is.EqualTo(2));
        Assert.That(liveBitmapCountAtFailure, Is.EqualTo(2));
        Assert.That(liveDeviceContexts, Is.Empty);
        Assert.That(liveBitmaps, Is.Empty);
        Assert.That(badDelete, Is.False, "Every successful native release must match one currently live handle.");
    }

    [Test]
    [Platform("Win")]
    public void NestedBlurGroupsReuseTheChildRasterAcrossParentBackgroundPasses()
    {
        const int width = 40, height = 28;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, 0xff202020);
        var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var bounds = new LogicalBounds(4, 4, 32, 20);
        var clip = new LogicalBounds(0, 0, width, height);
        var panel = RoundedBoxContour.FromUniformRadius(bounds, 0);
        int childReplayCount = 0;
        int grandchildReplayCount = 0;

        try
        {
            context.DrawBlurGroup(new BlurGroup(bounds, clip, panel, 1, 1, 0, 0, 1), parent =>
            {
                parent.DrawBlurGroup(new BlurGroup(bounds, clip, panel, 1, 1, 0, 0, 1), child =>
                {
                    childReplayCount++;
                    child.DrawBlurGroup(new BlurGroup(bounds, clip, panel, 1, 1, 0, 0, 1), grandchild =>
                    {
                        grandchildReplayCount++;
                        using (grandchild.BeginControl(bounds, clip))
                            grandchild.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbColor(255, 0, 0));
                    });
                });
            });
        }
        finally { context.Dispose(); }

        Assert.That(childReplayCount, Is.EqualTo(2), "The child source is captured once on black and white, then reused by the parent white pass.");
        Assert.That(grandchildReplayCount, Is.EqualTo(2), "Each nesting level must retain two-pass alpha recovery without multiplying calls.");
        Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero, "Nested blur caches and temporary surfaces must retire after drawing.");
    }

    [Test]
    [Platform("Win")]
    public void VeryLargeFiniteBlurSigmaKeepsKernelWorkBounded()
    {
        const int width = 24, height = 20;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, 0xff000000);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            viewport: new LogicalBounds(0, 0, width, height));
        var bounds = new LogicalBounds(0, 0, width, height);
        var panel = RoundedBoxContour.FromUniformRadius(bounds, 0);

        Assert.DoesNotThrow(() => context.DrawBlurGroup(new BlurGroup(bounds, bounds, panel,
            double.MaxValue, double.MaxValue, 0, 0, 1), child =>
        {
            using (child.BeginControl(bounds))
                child.FillRectangle(new LogicalBounds(8, 6, 8, 8), new RgbColor(255, 255, 255));
        }));
        Assert.That(renderer.PendingAlphaSurfaceCount, Is.Zero);
    }

    [Test]
    [Platform("Win")]
    public void TransformedReplayMirrorsNonUniformInkAndPreservesAlphaOverDifferentBackdrops()
    {
        const int width = 40, height = 30;
        const uint darkBackdrop = 0xff204060;
        const uint lightBackdrop = 0xffc0a080;
        var sourceInk = new LogicalBounds(5, 5, 10, 10);
        var transform = new DisplayTransform(-2, 0.5, 42, 3);
        var hostClip = new LogicalBounds(0, 0, width, height);

        uint[] Render(uint background)
        {
            using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
            using var renderer = new GdiRenderSession(0);
            surface.FillPixels(0, 0, width, height, background);
            using var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
                offsetX: 2, offsetY: 1, viewport: hostClip);
            context.DrawTransformed(sourceInk, transform, hostClip, child =>
            {
                using (child.BeginControl(new LogicalBounds(0, 0, 20, 20), sourceInk))
                {
                    child.FillRectangle(new LogicalBounds(5, 5, 5, 10), new RgbaColor(255, 0, 0, 128));
                    child.FillRectangle(new LogicalBounds(10, 5, 5, 10), new RgbColor(0, 0, 255));
                }
            });
            return surface.ReadPixels();
        }

        uint[] dark = Render(darkBackdrop);
        uint[] light = Render(lightBackdrop);
        uint darkBlue = dark[7 * width + 15];
        uint darkRed = dark[7 * width + 29];
        uint lightRed = light[7 * width + 29];
        Assert.That(darkBlue, Is.EqualTo(0xff0000ff));
        Assert.That(((darkRed >> 16) & 0xff), Is.InRange(143u, 145u));
        Assert.That(((darkRed >> 8) & 0xff), Is.EqualTo(0x20u));
        Assert.That((darkRed & 0xff), Is.EqualTo(0x30u));
        Assert.That(((lightRed >> 16) & 0xff), Is.InRange(223u, 225u));
        Assert.That(((lightRed >> 8) & 0xff), Is.EqualTo(0x50u));
        Assert.That((lightRed & 0xff), Is.EqualTo(0x40u));
        Assert.That(dark[7 * width + 5], Is.EqualTo(darkBackdrop), "The wide ancestor clip must not repeat ink outside its projected bounds.");
        Assert.That(dark[14 * width + 29], Is.EqualTo(darkBackdrop), "Non-uniform vertical scaling must keep the projected bottom edge clipped.");
    }

    [Test]
    [Platform("Win")]
    public void TransformedReplayKeepsTheFarEdgeOfWideInkAtHighDpi()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 192, 80, 60);
        using var renderer = new GdiRenderSession(0);
        const uint background = 0xff202020;
        surface.FillPixels(0, 0, 80, 60, background);
        var sourceInk = new LogicalBounds(0, 0, 3000, 100);
        var hostClip = new LogicalBounds(0, 0, 40, 30);
        using var context = new GdiDrawingContext(surface.DeviceContext, 192,
            new NativeMethods.Rect { Right = 80, Bottom = 60 }, new GdiFontFamilyResolver(), renderer,
            viewport: hostClip);

        context.DrawTransformed(sourceInk, new DisplayTransform(0.01, 0.1, 0, 0), hostClip, child =>
        {
            using (child.BeginControl(sourceInk))
                child.FillRectangle(new LogicalBounds(2950, 0, 50, 100), new RgbColor(0, 0, 255));
        });

        uint farEdge = surface.ReadPixels()[5 * 80 + 59];
        Assert.That(farEdge, Is.EqualTo(0xff0000ff), "The last part of the transformed ink must not be lost when the source tile is capped.");
    }

    [Test]
    [Platform("Win")]
    public void TranslationOnlyReplayUsesThePreviewOffsetAndProjectedClip()
    {
        const int width = 32, height = 24;
        const uint background = 0xff202020;
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, width, height);
        using var renderer = new GdiRenderSession(0);
        surface.FillPixels(0, 0, width, height, background);
        var sourceInk = new LogicalBounds(3, 4, 6, 5);
        var hostClip = new LogicalBounds(0, 0, width, height);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, new GdiFontFamilyResolver(), renderer,
            offsetX: 2, offsetY: 1, viewport: hostClip);

        context.DrawTransformed(sourceInk, new DisplayTransform(1, 1, 5, 3), hostClip, child =>
        {
            using (child.BeginControl(sourceInk))
                child.FillRectangle(new LogicalBounds(0, 0, sourceInk.Width, sourceInk.Height), new RgbColor(0, 255, 0));
        });

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels[8 * width + 12] & 0x00ffffff, Is.EqualTo(0x0000ff00u));
        Assert.That(pixels[8 * width + 4], Is.EqualTo(background));
        Assert.That(pixels[14 * width + 12], Is.EqualTo(background));
    }

    [Test]
    [Platform("Win")]
    public void SegoeUiSemiboldWeightSelectsTheInstalledSemiboldFace()
    {
        using var probe = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, 96, 240, 56);
        var resolver = new GdiFontFamilyResolver();
        if (!resolver.IsFamilyAvailable(probe.DeviceContext, "Segoe UI Semibold"))
            Assert.Ignore("The installed Windows fonts do not expose a separate Segoe UI Semibold family.");

        using var shaping = new GdiTextShapingProvider(probe.DeviceContext, resolver);
        var weightedShape = shaping.Shape("Semibold 123", 18 * 64, "Segoe UI", FontWeight.SemiBold);
        var explicitShape = shaping.Shape("Semibold 123", 18 * 64, "Segoe UI Semibold", FontWeight.Normal);
        Assert.That(weightedShape.Glyphs.Select(glyph => (glyph.Index, glyph.XAdvance)),
            Is.EqualTo(explicitShape.Glyphs.Select(glyph => (glyph.Index, glyph.XAdvance))));

        using var weightedPaint = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, 96, 240, 56);
        using var explicitPaint = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, 96, 240, 56);
        var paintBounds = new NativeMethods.Rect { Right = 240, Bottom = 56 };
        weightedPaint.FillPixels(0, 0, 240, 56, 0xffffffff);
        explicitPaint.FillPixels(0, 0, 240, 56, 0xffffffff);
        GdiTextPainter.Draw(weightedPaint.DeviceContext, in paintBounds, 96,
            new GdiTextOptions("Semibold 123", "Segoe UI", 18, 0, 0, 0, FontWeight: FontWeight.SemiBold), resolver, null);
        GdiTextPainter.Draw(explicitPaint.DeviceContext, in paintBounds, 96,
            new GdiTextOptions("Semibold 123", "Segoe UI Semibold", 18, 0, 0, 0), resolver, null);
        uint[] weightedPixels = weightedPaint.ReadPixels();
        Assert.That(weightedPixels, Is.EqualTo(explicitPaint.ReadPixels()));
        Assert.That(weightedPixels.Any(pixel => (pixel & 0x00ffffff) != 0x00ffffff), Is.True,
            "The compared production paint calls must draw visible text.");
    }

    [Test]
    [Platform("Win")]
    public void NumericGdiWeightsUseCssMatchingAndReuseInstalledFaces()
    {
        using var surface = new GdiTextProofSurface("Arial", 18, default, 96, 240, 56);
        var resolver = new GdiFontFamilyResolver();
        if (!resolver.IsFamilyAvailable(surface.DeviceContext, "Segoe UI"))
            Assert.Ignore("Segoe UI is not installed on this Windows system.");

        ResolvedFontFace regular = resolver.ResolveFace(surface.DeviceContext, "Segoe UI", new FontWeight(400), null, "Segoe UI");
        ResolvedFontFace mediumFallback = resolver.ResolveFace(surface.DeviceContext, "Segoe UI", new FontWeight(500), null, "Segoe UI");
        ResolvedFontFace fractionalMedium = resolver.ResolveFace(surface.DeviceContext, "Segoe UI", new FontWeight(500.5), null, "Segoe UI");
        Assert.That(regular.Weight, Is.EqualTo(new FontWeight(400)));
        Assert.That(mediumFallback.Weight.Value, Is.AnyOf(400, 500),
            "Weight 500 selects an installed 500 face or falls back to the available 400 face.");
        Assert.That(fractionalMedium.Weight.Value, Is.GreaterThan(500));
        if (resolver.IsFamilyAvailable(surface.DeviceContext, "Segoe UI Semibold"))
            Assert.That(fractionalMedium, Is.EqualTo(new ResolvedFontFace("Segoe UI Semibold", new FontWeight(600))));
        var paintBounds = new NativeMethods.Rect { Right = 240, Bottom = 56 };
        AssertPixelsMatch(400, regular);
        AssertPixelsMatch(500, mediumFallback);
        if (resolver.IsFamilyAvailable(surface.DeviceContext, "Segoe UI Light"))
        {
            ResolvedFontFace light = resolver.ResolveFace(surface.DeviceContext, "Segoe UI", new FontWeight(300), null, "Segoe UI");
            Assert.That(light, Is.EqualTo(new ResolvedFontFace("Segoe UI Light", new FontWeight(300))));
        }
        if (resolver.IsFamilyAvailable(surface.DeviceContext, "Segoe UI Black"))
        {
            ResolvedFontFace black = resolver.ResolveFace(surface.DeviceContext, "Segoe UI", new FontWeight(900), null, "Segoe UI");
            Assert.That(black, Is.EqualTo(new ResolvedFontFace("Segoe UI Black", new FontWeight(900))));
        }

        using var shaping = new GdiTextShapingProvider(surface.DeviceContext, resolver);
        int regularId = shaping.ResolveFaceId("Segoe UI", new FontWeight(400));
        int mediumId = shaping.ResolveFaceId("Segoe UI", new FontWeight(500));
        Assert.That(mediumId == regularId, Is.EqualTo(mediumFallback == regular));
        foreach (double requested in new[] { 500.5, 300, 900 })
        {
            ResolvedFontFace selected = resolver.ResolveFace(surface.DeviceContext, "Segoe UI", new FontWeight(requested), null, "Segoe UI");
            var weighted = shaping.Shape("Face 123", 18 * 64, "Segoe UI", new FontWeight(requested));
            var explicitFace = shaping.Shape("Face 123", 18 * 64, selected.Family, selected.Weight);
            Assert.That(weighted.Glyphs.Select(glyph => (glyph.Index, glyph.XAdvance)),
                Is.EqualTo(explicitFace.Glyphs.Select(glyph => (glyph.Index, glyph.XAdvance))), $"Weight {requested} shaping");
            AssertPixelsMatch(requested, selected);
        }

        var faceIds = new HashSet<int>();
        for (int index = 0; index < 40; index++)
            faceIds.Add(shaping.ResolveFaceId("Segoe UI", new FontWeight(200 + index * 15)));
        Assert.That(faceIds.Count, Is.LessThanOrEqualTo(6),
            "Forty CSS requests reuse the six installed Segoe UI static weights instead of consuming forty face slots.");

        void AssertPixelsMatch(double requested, ResolvedFontFace selected)
        {
            using var requestedPaint = new GdiTextProofSurface("Arial", 18, default, 96, 240, 56);
            using var explicitPaint = new GdiTextProofSurface("Arial", 18, default, 96, 240, 56);
            requestedPaint.FillPixels(0, 0, 240, 56, 0xffffffff);
            explicitPaint.FillPixels(0, 0, 240, 56, 0xffffffff);
            GdiTextPainter.Draw(requestedPaint.DeviceContext, in paintBounds, 96,
                new GdiTextOptions("Face 123", "Segoe UI", 18, 0, 0, 0, FontWeight: new FontWeight(requested)), resolver, null);
            GdiTextPainter.Draw(explicitPaint.DeviceContext, in paintBounds, 96,
                new GdiTextOptions("Face 123", selected.Family, 18, 0, 0, 0, FontWeight: selected.Weight), resolver, null);
            Assert.That(requestedPaint.ReadPixels(), Is.EqualTo(explicitPaint.ReadPixels()), $"Weight {requested} painting");
        }
    }

    [Test]
    [Platform("Win")]
    public void FractionalTrackingMovesLaterGdiGlyphsByCumulativePixelPositions()
    {
        uint[] untracked = Render(0);
        uint[] quarterPixel = Render(0.25);

        Assert.That(untracked.Any(pixel => (pixel & 0x00ffffff) != 0x00ffffff), Is.True,
            "The reference run must draw visible text.");
        Assert.That(RightmostInk(quarterPixel) - RightmostInk(untracked), Is.EqualTo(2),
            "Nine quarter-pixel gaps accumulate to two physical pixels at the final glyph.");

        static uint[] Render(double tracking)
        {
            const int width = 400, height = 64;
            using var surface = new GdiTextProofSurface("Arial", 24, FontWeight.Normal, 96, width, height);
            var resolver = new GdiFontFamilyResolver();
            using var provider = new GdiTextShapingProvider(surface.DeviceContext, resolver);
            using var preparation = new TextPreparation(provider);
            using var owner = new GdiRenderSession(0);
            var client = new NativeMethods.Rect { Right = width, Bottom = height };
            var bounds = new LogicalBounds(4, 4, width - 8, 48);
            surface.FillPixels(0, 0, width, height, 0xffffffff);
            using (var drawing = new GdiDrawingContext(surface.DeviceContext, 96, client, resolver, owner,
                provider, viewport: new LogicalBounds(0, 0, width, height), textPreparation: preparation))
            using (drawing.BeginControl(bounds))
            {
                drawing.DrawText("WWWWWWWWWW", "Arial", 24, new RgbaColor(0, 0, 0, byte.MaxValue), bounds,
                    spacing: new TextSpacing(28, tracking));
            }
            return surface.ReadPixels();
        }

        static int RightmostInk(uint[] pixels)
        {
            const int width = 400;
            for (int x = width - 1; x >= 0; x--)
                if (Enumerable.Range(0, pixels.Length / width).Any(y => (pixels[y * width + x] & 0x00ffffff) != 0x00ffffff))
                    return x;
            return -1;
        }
    }

    [Test]
    [Platform("Win")]
    public void ZeroHeightGdiEditorRowsKeepInkSelectionAndCaretInsideTheViewport()
    {
        const int width = 240, height = 80;
        using var surface = new GdiTextProofSurface("Arial", 20, FontWeight.Normal, 96, width, height);
        var resolver = new GdiFontFamilyResolver();
        using var provider = new GdiTextShapingProvider(surface.DeviceContext, resolver);
        using var preparation = new TextPreparation(provider);
        using var owner = new GdiRenderSession(0);
        TextEditorGeometry geometry = preparation.PrepareEditor("A\nB", 20, width, wrap: false,
            fontFamily: "Arial", spacing: new TextSpacing(LineHeight: 0));
        Assert.That(geometry.LineHeight, Is.Zero);
        Assert.That(geometry.VisualLineHeight, Is.GreaterThan(0));
        Assert.That(geometry.GetVisibleRows(0, 60), Is.EqualTo((0, 2)));

        surface.FillPixels(0, 0, width, height, 0xffffffff);
        var client = new NativeMethods.Rect { Right = width, Bottom = height };
        var bounds = new LogicalBounds(0, 0, width, 60);
        using (var drawing = new GdiDrawingContext(surface.DeviceContext, 96, client, resolver, owner,
            provider, viewport: new LogicalBounds(0, 0, width, height), textPreparation: preparation))
        using (drawing.BeginControl(bounds))
            drawing.DrawTextEditor(geometry, "A\nB", 0, 2, 0, 0, new RgbaColor(0, 0, 0, 255),
                new RgbColor(20, 30, 40), bounds, hasFocus: true, null, -1, null,
                new RgbaColor(220, 20, 30, 255), 1);

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels.Any(pixel => (pixel & 0x00ffffff) == 0x00141e28), Is.True,
            "Selection fill uses the visible natural-height band even with zero row step.");
        Assert.That(pixels.Any(pixel => (pixel & 0x00ffffff) == 0x00dc141e), Is.True,
            "The caret remains visible when the authored line-height is zero.");
        Assert.That(pixels.Any(pixel => (pixel & 0x00ffffff) != 0x00ffffff), Is.True,
            "Text ink remains visible in the viewport.");
    }

    [Test]
    [Platform("Win")]
    public void GdiTextEditorFamilyResolutionReturnsCanonicalNameAndRefusesUnavailableFaces()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 160, 40);
        using var renderer = new GdiRenderSession(0);
        string expectedFamily = surface.Face;

        Assert.That(renderer.TryPrepareTextEditorFontFamily("aRiAl", 14, FontWeight.Normal, needsBold: false,
            out string? canonicalFamily, out string? error), Is.True, error);
        Assert.That(canonicalFamily, Is.EqualTo(expectedFamily));
        Assert.That(renderer.TryPrepareTextEditorFontFamily("aRiAl", 14, FontWeight.Normal, needsBold: true,
            out string? requiredWeightsFamily, out string? requiredWeightsError), Is.True, requiredWeightsError);
        Assert.That(requiredWeightsFamily, Is.EqualTo(expectedFamily));

        Assert.That(renderer.TryPrepareTextEditorFontFamily("Gubb Missing Face 900", 14, FontWeight.Normal,
            needsBold: false, out string? missingFamily, out string? refusal), Is.False);
        Assert.That(missingFamily, Is.Null);
        Assert.That(refusal, Does.Contain("does not report"));
    }

    [Test]
    [Platform("Win")]
    public void SingularJetBrainsMonoRequestUsesTheSameFaceForNoWrapMeasurementAndPreparedDrawing()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 160, 40);
        var resolver = new GdiFontFamilyResolver();
        bool jetBrainsAvailable = resolver.IsFamilyAvailable(surface.DeviceContext, "JetBrains Mono");
        bool consolasAvailable = resolver.IsFamilyAvailable(surface.DeviceContext, "Consolas");
        bool courierAvailable = resolver.IsFamilyAvailable(surface.DeviceContext, "Courier New");
        string? expectedSingular = jetBrainsAvailable ? "JetBrains Mono" :
            consolasAvailable ? "Consolas" : courierAvailable ? "Courier New" : null;
        string? expectedOrderedList = jetBrainsAvailable ? "JetBrains Mono" : "Arial";
        TestContext.WriteLine($"JetBrains Mono available: {jetBrainsAvailable}; Consolas available: {consolasAvailable}; Courier New available: {courierAvailable}.");

        Assert.That(resolver.Resolve(surface.DeviceContext, "JetBrains Mono", new object()), Is.EqualTo(expectedSingular),
            $"JetBrains Mono available: {jetBrainsAvailable}; Consolas available: {consolasAvailable}; Courier New available: {courierAvailable}.");
        Assert.That(resolver.Resolve(surface.DeviceContext, "\"JetBrains Mono\", Arial", new object()), Is.EqualTo(expectedOrderedList),
            "A missing JetBrains Mono in an explicit list must defer to the next authored face, not the singular monospace fallback.");

        using var renderer = new GdiRenderSession(0);
        const string text = "Saving 123";
        const double fontSize = 15;
        TextContentMetrics singular = renderer.MeasureText!(text, "\"JetBrains Mono\"", fontSize, wrap: false);
        TextContentMetrics expected = renderer.MeasureText!(text, expectedSingular, fontSize, wrap: false);
        TextContentMetrics ordered = renderer.MeasureText!(text, "\"JetBrains Mono\", Arial", fontSize, wrap: false);
        TextContentMetrics orderedExpected = renderer.MeasureText!(text, expectedOrderedList, fontSize, wrap: false);
        Assert.That(singular.MaxContentWidth, Is.EqualTo(expected.MaxContentWidth).Within(0.01),
            "The native no-wrap measurement must use the selected singular face.");
        Assert.That(ordered.MaxContentWidth, Is.EqualTo(orderedExpected.MaxContentWidth).Within(0.01),
            "The native no-wrap measurement must preserve the explicit face order.");

        PreparedTextLayout singularDrawing = renderer.PrepareText!(text, "\"JetBrains Mono\"", fontSize, 160, FontWeight.Normal);
        PreparedTextLayout expectedDrawing = renderer.PrepareText!(text, expectedSingular, fontSize, 160, FontWeight.Normal);
        PreparedTextLayout orderedDrawing = renderer.PrepareText!(text, "\"JetBrains Mono\", Arial", fontSize, 160, FontWeight.Normal);
        PreparedTextLayout orderedDrawingExpected = renderer.PrepareText!(text, expectedOrderedList, fontSize, 160, FontWeight.Normal);
        Assert.That(DrawingWidth(singularDrawing), Is.EqualTo(DrawingWidth(expectedDrawing)).Within(0.01));
        Assert.That(DrawingWidth(orderedDrawing), Is.EqualTo(DrawingWidth(orderedDrawingExpected)).Within(0.01));
    }

    [Test]
    [Platform("Win")]
    public void PreparedTextDrawsAlignedLinesAndInlineVisibleColourRunsWithoutChangingPixels()
    {
        const uint background = 0x00112233;
        var white = new RgbaColor(245, 245, 245, 255);
        var red = new RgbaColor(230, 20, 20, 255);
        var green = new RgbaColor(20, 210, 40, 255);
        using var surface = new GdiTextProofSurface("Arial", 18, FontWeight.Normal, 96, 520, 140);
        var families = new GdiFontFamilyResolver();
        using var renderer = new GdiRenderSession(0);
        var provider = new GdiTextShapingProvider(surface.DeviceContext, families);
        using var preparation = new TextPreparation(provider);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height }, families, renderer, provider);
        using IDisposable control = context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height));

        PreparedTextLayout aligned = preparation.Prepare("Wide text", "Arial", 18, 120);
        double lineWidth = DrawingWidth(aligned);
        Assert.That(lineWidth, Is.GreaterThan(0).And.LessThan(120));
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        context.DrawPreparedText(aligned, white, new LogicalBounds(10, 10, 120, 34), TextAlignment.Left);
        context.DrawPreparedText(aligned, white, new LogicalBounds(180, 10, 120, 34), TextAlignment.Center);
        context.DrawPreparedText(aligned, white, new LogicalBounds(350, 10, 120, 34), TextAlignment.Right);
        uint[] alignmentPixels = surface.ReadPixels();
        int leftInk = FirstInkX(alignmentPixels, background, surface.Width, 10, 10, 130, 44);
        int centreInk = FirstInkX(alignmentPixels, background, surface.Width, 180, 10, 300, 44);
        int rightInk = FirstInkX(alignmentPixels, background, surface.Width, 350, 10, 470, 44);
        Assert.That(centreInk - leftInk, Is.EqualTo((int)Math.Round((120 - lineWidth) / 2)).Within(2));
        Assert.That(rightInk - leftInk, Is.EqualTo((int)Math.Round(120 - lineWidth)).Within(2));

        PreparedTextLayout source = preparation.Prepare("ABCD", "Arial", 18, 120);
        PreparedGlyph[] glyphs = source.Lines[0].GlyphSpan.ToArray();
        Assert.That(glyphs, Has.Length.EqualTo(4), "The bounded Latin fixture expects one prepared glyph per character.");
        PreparedGlyph[] ownedGlyphs = glyphs.Select((glyph, index) => glyph with
        {
            OwnerSlot = index == 0 ? 0 : index == 1 ? 1 : 2
        }).ToArray();
        var inline = new PreparedTextLayout(source.FontSize, source.Width, source.Height,
            [new PreparedTextLine(source.Lines[0].Baseline, ownedGlyphs)]);
        double hiddenAdvance = glyphs[0].XAdvance + glyphs[1].XAdvance;
        var inlinePalette = new[] { red, new RgbaColor(20, 20, 230, 255), green };
        bool[] visibleOwners = [true, false, true];
        var inlineBounds = new LogicalBounds(30, 58, 150, 34);
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        context.DrawInlinePreparedText(inline, inlinePalette, visibleOwners, inlineBounds);
        uint[] inlinePixels = surface.ReadPixels();

        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        PreparedTextLayout firstGlyph = SingleGlyph(source, glyphs[0]);
        PreparedTextLayout lastVisibleGlyphs = GlyphRange(source, glyphs[2..]);
        context.DrawPreparedText(firstGlyph, red, inlineBounds);
        context.DrawPreparedText(lastVisibleGlyphs, green,
            new LogicalBounds(inlineBounds.X + hiddenAdvance, inlineBounds.Y, inlineBounds.Width, inlineBounds.Height));
        Assert.That(surface.ReadPixels(), Is.EqualTo(inlinePixels),
            "A hidden owner must leave its advance while visible colour runs retain their original positions and clip.");

        var clippedBounds = new LogicalBounds(30, 58, Math.Max(1, hiddenAdvance + glyphs[2].XAdvance / 2), 34);
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        context.DrawInlinePreparedText(inline, inlinePalette, visibleOwners, clippedBounds);
        uint[] clippedInlinePixels = surface.ReadPixels();
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        context.DrawPreparedText(firstGlyph, red, clippedBounds);
        context.DrawPreparedText(lastVisibleGlyphs, green,
            new LogicalBounds(clippedBounds.X + hiddenAdvance, clippedBounds.Y,
                clippedBounds.Width - hiddenAdvance, clippedBounds.Height));
        Assert.That(surface.ReadPixels(), Is.EqualTo(clippedInlinePixels),
            "Inline colour spans must keep the same clipping result as their equivalent visible glyph ranges.");

        PreparedGlyph invalidColour = glyphs[0] with { OwnerSlot = 1, HasGlyph = false };
        var invalidColourLayout = new PreparedTextLayout(source.FontSize, source.Width, source.Height,
            [new PreparedTextLine(source.Lines[0].Baseline, [invalidColour])]);
        InvalidOperationException colourError = Assert.Throws<InvalidOperationException>(() =>
            context.DrawInlinePreparedText(invalidColourLayout, [red], [false], new LogicalBounds(0, 0, 1, 1)))!;
        Assert.That(colourError.Message, Does.Contain("invalid colour owner slot"));

        PreparedGlyph invalidVisibility = glyphs[0] with { OwnerSlot = 0, HasGlyph = false };
        var invalidVisibilityLayout = new PreparedTextLayout(source.FontSize, source.Width, source.Height,
            [new PreparedTextLine(source.Lines[0].Baseline, [invalidVisibility])]);
        InvalidOperationException visibilityError = Assert.Throws<InvalidOperationException>(() =>
            context.DrawInlinePreparedText(invalidVisibilityLayout, [red], [], new LogicalBounds(0, 0, 1, 1)))!;
        Assert.That(visibilityError.Message, Does.Contain("invalid visibility owner slot"));
    }

    [Test]
    [Platform("Win")]
    public void PreparedTextRestoresNarrowClipsAndReusesInheritedControlClips()
    {
        const int width = 180, height = 64;
        const uint background = 0xffffffff;
        using var surface = new GdiTextProofSurface("Arial", 24, FontWeight.Normal, 96, width, height);
        var resolver = new GdiFontFamilyResolver();
        var provider = new GdiTextShapingProvider(surface.DeviceContext, resolver);
        using var preparation = new TextPreparation(provider);
        using var renderer = new GdiRenderSession(0);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = width, Bottom = height }, resolver, renderer, provider,
            viewport: new LogicalBounds(0, 0, width, height), textPreparation: preparation);
        PreparedTextLayout layout = preparation.Prepare("WWWWWW", "Arial", 24, 160);
        var controlBounds = new LogicalBounds(0, 0, width, height);

        surface.FillPixels(0, 0, width, height, background);
        using (context.BeginControl(controlBounds))
        {
            context.DrawPreparedText(layout, new RgbaColor(0, 0, 0, 255), new LogicalBounds(4, 4, 8, 36));
            context.DrawPreparedText(layout, new RgbaColor(0, 0, 0, 255), new LogicalBounds(30, 4, 140, 36));
        }

        uint[] afterNarrowThenWide = surface.ReadPixels();
        bool HasInk(int left, int right) => afterNarrowThenWide
            .Where((_, index) => index % width >= left && index % width < right)
            .Any(pixel => pixel != background);

        Assert.That(HasInk(4, 12), Is.True, "The narrow clip must show part of the first glyph.");
        Assert.That(HasInk(12, 30), Is.False, "The narrow text must not spill into the gap.");
        Assert.That(HasInk(30, width), Is.True, "The wider draw must not inherit the narrow clip.");

        surface.FillPixels(0, 0, width, height, background);
        int inheritedState = NativeMethods.SaveDC(surface.DeviceContext);
        Assert.That(inheritedState, Is.GreaterThan(0));
        try
        {
            Assert.That(NativeMethods.IntersectClipRect(surface.DeviceContext, 8, 8, 72, 42), Is.Not.Zero,
                "The proof DC must establish one real inherited clip.");
            using (context.BeginControl(controlBounds))
                context.DrawPreparedText(layout, new RgbaColor(0, 0, 0, 255), controlBounds);

            // An excluded control must skip replay. Reading a colour from the empty palette would throw.
            using (context.BeginControl(new LogicalBounds(90, 20, 50, 30)))
                context.DrawInlinePreparedText(layout, [], [], new LogicalBounds(0, 0, 50, 30));

            uint[] inheritedClipPixels = surface.ReadPixels();
            int inheritedInk = Enumerable.Range(8, 34)
                .SelectMany(y => inheritedClipPixels.Skip(y * width + 8).Take(64))
                .Count(pixel => pixel != background);
            Assert.That(inheritedInk, Is.GreaterThan(0),
                "Full-bounds text remains visible through a real inherited clip.");
            int outsideInk = inheritedClipPixels.Where((_, index) =>
                index % width < 8 || index % width >= 72 || index / width < 8 || index / width >= 42)
                .Count(pixel => pixel != background);
            Assert.That(outsideInk, Is.Zero, "Reusing the inherited clip must keep ink inside its region.");
        }
        finally
        {
            Assert.That(NativeMethods.RestoreDC(surface.DeviceContext, inheritedState), Is.True);
        }
    }

    [Test]
    [Platform("Win")]
    public void GdiTextEditorSplitsPreparedJoinedGlyphInkForForwardAndReversedSelection()
    {
        const string text = "W!";
        const uint background = 0x00102030;
        var ordinaryInk = new RgbaColor(245, 245, 245, 255);
        var selectedInk = new RgbColor(30, 210, 70);
        var caretInk = new RgbaColor(240, 30, 180, 255);
        using var surface = new GdiTextProofSurface("Arial", 24, FontWeight.Normal, 96, 96, 56);
        var families = new GdiFontFamilyResolver();
        var provider = new GdiTextShapingProvider(surface.DeviceContext, families);
        using var preparation = new TextPreparation(provider);
        TextEditorGeometry prepared = preparation.PrepareEditor("W", 24, 80, wrap: false, fontFamily: "Arial");
        PreparedGlyph glyph = prepared.Lines.Single().Glyphs.Single();
        Assert.That(glyph.Index, Is.GreaterThan(0), "The GDI provider must prepare a real glyph index.");
        Assert.That(glyph.SourceCluster, Is.Zero);

        var line = new TextEditorLineGeometry(0, 2, 2, prepared.Lines[0].Baseline, glyph.XAdvance,
            [0, 1, 2], [0, glyph.XAdvance / 2, glyph.XAdvance], [glyph]);
        var geometry = new TextEditorGeometry(prepared.FontSize, prepared.LineHeight, prepared.CellWidth, [line]);
        double splitLogicalX = 40.5;
        double boundsX = splitLogicalX - line.Positions[1];

        uint[] ordinary = RenderSelection(0, 0);
        uint[] selected = RenderSelection(0, text.Length);
        uint[] forward = RenderSelection(1, 2);
        uint[] reversed = RenderSelection(2, 1);

        Assert.That(reversed, Is.EqualTo(forward), "Reversing the same selection must keep the painted split unchanged.");
        Assert.That(forward, Is.Not.EqualTo(ordinary), "The selected half must use selected ink.");
        Assert.That(forward, Is.Not.EqualTo(selected), "The unselected half must keep ordinary ink.");
        Assert.That(ordinary, Does.Contain(ToPixel(new RgbColor(ordinaryInk.R, ordinaryInk.G, ordinaryInk.B))),
            "The ordinary reference must contain actual glyph ink.");
        Assert.That(selected, Does.Contain(ToPixel(selectedInk)), "The selected reference must contain actual glyph ink.");

        uint[] expected = ordinary.ToArray();
        for (int y = 0; y < surface.Height; y++)
        for (int x = DrawingPixelEdge.Round(splitLogicalX, 1); x < surface.Width; x++)
        {
            int index = y * surface.Width + x;
            expected[index] = selected[index];
        }

        Assert.That(forward, Is.EqualTo(expected), "Only the selected half of the prepared joined glyph changes ink.");
        Assert.That(forward, Does.Not.Contain(ToPixel(new RgbColor(caretInk.R, caretInk.G, caretInk.B))),
            "The unfocused editor must not paint a caret.");

        uint[] RenderSelection(int anchor, int caret)
        {
            surface.FillPixels(0, 0, surface.Width, surface.Height, background);
            using var renderer = new GdiRenderSession(0);
            using var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height }, families, renderer, provider);
            using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height)))
                context.DrawTextEditor(geometry, text, anchor, caret, 0, 0, ordinaryInk,
                    new RgbColor(16, 32, 48), new LogicalBounds(boundsX, 8, 72, 36), hasFocus: false,
                    highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: selectedInk,
                    caretColour: caretInk, caretWidth: 1);
            return surface.ReadPixels();
        }
    }

    [Test]
    [Platform("Win")]
    public void GdiTextEditorKeepsSameColourRunsApartAcrossHiddenGlyphsAndSelectionChanges()
    {
        const string text = "ABCDE";
        const uint background = 0x00102030;
        var ordinaryInk = new RgbaColor(245, 245, 245, 255);
        var selectedInk = new RgbColor(30, 210, 70);
        using var surface = new GdiTextProofSurface("Arial", 20, FontWeight.Normal, 96, 420, 64);
        var families = new GdiFontFamilyResolver();
        using var renderer = new GdiRenderSession(0);
        var provider = new GdiTextShapingProvider(surface.DeviceContext, families);
        using var preparation = new TextPreparation(provider);
        TextEditorGeometry prepared = preparation.PrepareEditor(text, 20, 400, wrap: false,
            fontFamily: "Arial");
        TextEditorLineGeometry preparedLine = prepared.Lines.Single();
        PreparedGlyph[] glyphs = preparedLine.Glyphs.ToArray();
        Assert.That(glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(Enumerable.Range(0, text.Length)),
            "The bounded Latin fixture expects one prepared glyph per character.");
        glyphs[1] = glyphs[1] with { HasGlyph = false };
        var line = new TextEditorLineGeometry(preparedLine.Start, preparedLine.End, preparedLine.BreakEnd,
            preparedLine.Baseline, preparedLine.Width, preparedLine.Boundaries, preparedLine.Positions, glyphs,
            preparedLine.LogicalLineIndex, preparedLine.CanSearchVisibleGlyphRange);
        var geometry = new TextEditorGeometry(prepared.FontSize, prepared.LineHeight, prepared.CellWidth, [line]);
        var bounds = new LogicalBounds(8, 8, 400, 48);
        var selectionBackground = new RgbColor(16, 32, 48);

        uint[] actual = Render(context => context.DrawTextEditor(geometry, text, 3, 4, 0, 0,
            ordinaryInk, selectionBackground, bounds, hasFocus: false, highlightingSnapshot: null,
            caretVisualLine: -1, selectedForeground: selectedInk, caretColour: default, caretWidth: 0));

        uint[] expected = Render(context =>
        {
            double penX = bounds.X;
            double penYOffset = 0;
            for (int glyphIndex = 0; glyphIndex < glyphs.Length; glyphIndex++)
            {
                PreparedGlyph glyph = glyphs[glyphIndex];
                if (glyph.HasGlyph)
                {
                    var singleGlyph = new PreparedTextLayout(geometry.FontSize, geometry.ContentWidth,
                        geometry.ContentHeight, [new PreparedTextLine(line.Baseline, [glyph])]);
                    RgbaColor colour = glyphIndex == 3
                        ? new RgbaColor(selectedInk.R, selectedInk.G, selectedInk.B, byte.MaxValue)
                        : ordinaryInk;
                    context.DrawPreparedText(singleGlyph, colour,
                        new LogicalBounds(penX, bounds.Y + penYOffset, bounds.Right - penX, bounds.Height));
                }

                penX += glyph.XAdvance;
                penYOffset -= glyph.YAdvance;
            }
        });

        Assert.That(actual, Is.EqualTo(expected),
            "A hidden glyph separates two ordinary-colour runs, and selection changes only the selected glyph's ink.");
        Assert.That(actual, Does.Contain(ToPixel(new RgbColor(ordinaryInk.R, ordinaryInk.G, ordinaryInk.B))));
        Assert.That(actual, Does.Contain(ToPixel(selectedInk)));

        uint[] Render(Action<GdiDrawingContext> draw)
        {
            surface.FillPixels(0, 0, surface.Width, surface.Height, background);
            using var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height }, families, renderer, provider);
            using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height))) draw(context);
            return surface.ReadPixels();
        }
    }

    [Test]
    [Platform("Win")]
    public void GdiTextEditorFailureRestoresTheDcBeforeAWrappedSiblingReplay()
    {
        const int width = 240, height = 100;
        const uint background = 0x00102030;
        const string failureText = "Failure";
        const string wrappedText = "Wrapped editor replay stays visible";
        var ordinaryInk = new RgbaColor(245, 245, 245, 255);
        var selectedInk = new RgbColor(40, 220, 80);
        var selection = new RgbColor(30, 90, 180);
        var families = new GdiFontFamilyResolver();
        var siblingControl = new LogicalBounds(120, 8, 100, 84);
        var editorBounds = new LogicalBounds(4, 4, 90, 76);

        uint[] actual = Render(failFirst: true);
        uint[] expected = Render(failFirst: false);

        Assert.That(actual, Is.EqualTo(expected),
            "A wrapped editor on a sibling control must match an independent GDI reference at its own origin.");
        Assert.That(actual, Does.Contain(ToPixel(selectedInk)),
            "The sibling editor must paint visible selected Latin glyph ink.");

        uint[] Render(bool failFirst)
        {
            using var surface = new GdiTextProofSurface("Arial", 20, FontWeight.Normal, 96, width, height);
            surface.FillPixels(0, 0, width, height, background);
            using var renderer = new GdiRenderSession(0);
            var provider = new GdiTextShapingProvider(surface.DeviceContext, families);
            using var preparation = new TextPreparation(provider);
            TextEditorGeometry wrappedGeometry = preparation.PrepareEditor(
                wrappedText, 20, 90, wrap: true, fontFamily: "Arial");
            Assert.That(wrappedGeometry.Lines.Count, Is.GreaterThan(1), "The sibling editor must wrap its text.");

            TextEditorGeometry? failureGeometry = null;
            if (failFirst)
            {
                TextEditorGeometry prepared = preparation.PrepareEditor(
                    failureText, 20, 100, wrap: false, fontFamily: "Arial");
                TextEditorLineGeometry line = prepared.Lines.Single();
                PreparedGlyph[] glyphs = line.Glyphs.ToArray();
                int firstVisible = Array.FindIndex(glyphs, glyph => glyph.HasGlyph);
                Assert.That(firstVisible, Is.GreaterThanOrEqualTo(0), "The Latin failure word must contain visible glyphs.");
                PreparedGlyph visibleGlyph = glyphs[firstVisible];
                Assert.That(visibleGlyph.Index >> 16, Is.GreaterThan(0),
                    "The prepared visible glyph must carry a retained SCRIPT_ANALYSIS identity.");
                glyphs[firstVisible] = visibleGlyph with { Index = visibleGlyph.Index & 0xffff };
                var invalidLine = new TextEditorLineGeometry(line.Start, line.End, line.BreakEnd,
                    line.Baseline, line.Width, line.Boundaries, line.Positions, glyphs,
                    line.LogicalLineIndex, line.CanSearchVisibleGlyphRange);
                failureGeometry = new TextEditorGeometry(prepared.FontSize, prepared.LineHeight,
                    prepared.CellWidth, [invalidLine]);
            }

            using var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = width, Bottom = height }, families, renderer, provider,
                viewport: new LogicalBounds(0, 0, width, height));
            int baselineSave = ReadSaveDepth();

            if (failFirst)
            {
                var failureControl = new LogicalBounds(8, 8, 108, 32);
                using (context.BeginControl(failureControl))
                {
                    int controlSave = ReadSaveDepth();
                    InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() =>
                        context.DrawTextEditor(failureGeometry!, failureText, 0, 0, 0, 0, ordinaryInk,
                            selection, new LogicalBounds(4, 4, 100, 24), hasFocus: false,
                            highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: null,
                            caretColour: default, caretWidth: 0))!;
                    Assert.That(ReadSaveDepth(), Is.EqualTo(controlSave),
                        "The text clip must be restored before the control closes.");
                    Assert.That(failure.Message,
                        Is.EqualTo("A native glyph has no retained SCRIPT_ANALYSIS identity."));
                }
            }

            using (context.BeginControl(siblingControl))
                context.DrawTextEditor(wrappedGeometry, wrappedText, 0, 7, 0, 0, ordinaryInk,
                    selection, editorBounds, hasFocus: false, highlightingSnapshot: null,
                    caretVisualLine: -1, selectedForeground: selectedInk, caretColour: default, caretWidth: 0);

            Assert.That(ReadSaveDepth(), Is.EqualTo(baselineSave),
                "The failure and sibling replay must leave the baseline SaveDC depth.");
            return surface.ReadPixels();

            int ReadSaveDepth()
            {
                int saved = NativeMethods.SaveDC(surface.DeviceContext);
                Assert.That(saved, Is.GreaterThan(0), "SaveDC must succeed to measure the stack depth.");
                Assert.That(NativeMethods.RestoreDC(surface.DeviceContext, saved), Is.True,
                    "RestoreDC must undo the depth probe.");
                return saved;
            }
        }
    }

    [Test]
    [Platform("Win")]
    public void GdiTextEditorSelectsTheTrailingPixelAfterAZeroAdvanceCellInBothDirections()
    {
        const string text = "W!";
        const uint background = 0x00102030;
        var selectedBackground = new RgbColor(20, 120, 220);
        using var surface = new GdiTextProofSurface("Arial", 16, FontWeight.Normal, 96, 16, 18);
        using var renderer = new GdiRenderSession(0);
        var families = new GdiFontFamilyResolver();
        var provider = new GdiTextShapingProvider(surface.DeviceContext, families);
        using var preparation = new TextPreparation(provider);
        PreparedGlyph shapedGlyph = preparation.PrepareEditor("W", 16, 8, wrap: false,
            fontFamily: "Arial").Lines.Single().Glyphs.Single();

        var line = new TextEditorLineGeometry(0, 2, 2, 14, 8,
            [0, 1, 2], [0, 8, 8],
            [
                shapedGlyph with { XAdvance = 8 },
                shapedGlyph with { Index = '!', XAdvance = 0, SourceCluster = 1, HasGlyph = false }
            ]);
        var geometry = new TextEditorGeometry(16, 18, 8, [line]);

        uint[] forward = Render(0, 2);
        uint[] reversed = Render(2, 0);

        Assert.That(forward[17 * surface.Width + 8], Is.EqualTo(ToPixel(selectedBackground)),
            "the selected zero-advance cell retains its ninth background pixel below glyph ink");
        Assert.That(reversed, Is.EqualTo(forward),
            "reversing the same selection keeps the trailing cell background unchanged");

        uint[] Render(int anchor, int caret)
        {
            surface.FillPixels(0, 0, surface.Width, surface.Height, background);
            using var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
                families, renderer, textProvider: provider);
            using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height)))
                context.DrawTextEditor(geometry, text, anchor, caret, 0, 0,
                    new RgbaColor(245, 245, 245, 255), selectedBackground,
                    new LogicalBounds(0, 0, surface.Width, surface.Height), hasFocus: false,
                    highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: null,
                    caretColour: new RgbaColor(240, 30, 180, 255), caretWidth: 1);
            return surface.ReadPixels();
        }
    }

    [TestCase(96, 0.5, 1, 12, 32)]
    [TestCase(120, 2, 3, 15, 40)]
    [TestCase(120, 0, 0, 15, 40)]
    [Platform("Win")]
    public void GdiUnfilledRoundedBorderKeepsFractionalPhysicalStrokeWidth(
        int dpi, double logicalBorderWidth, int expectedPhysicalWidth, int edgeStartPixels, int edgeEndPixels)
    {
        const uint background = 0x00112233;
        var border = new RgbColor(230, 40, 20);
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, (uint)dpi, 48, 48);
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        using var renderer = new GdiRenderSession(0);
        using var context = new GdiDrawingContext(surface.DeviceContext, (uint)dpi,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer);
        using (context.BeginControl(new LogicalBounds(0, 0, 48 * 96d / dpi, 48 * 96d / dpi)))
            context.DrawRoundedBox(new LogicalBounds(12, 12, 20, 20), 5, null, logicalBorderWidth, border, null);

        uint[] pixels = surface.ReadPixels();
        int left = edgeStartPixels;
        int top = left;
        int right = edgeEndPixels;
        int bottom = right;
        int middle = (int)Math.Round((left + right) / 2d, MidpointRounding.AwayFromZero);
        uint expectedBorder = ToPixel(border);

        if (expectedPhysicalWidth == 0)
        {
            Assert.That(pixels, Is.All.EqualTo(background), "A zero-width border leaves the unfilled surface unchanged.");
        }
        else
        {
            AssertSideMidpoint(left, top, right, bottom, middle, expectedBorder, pixels);
            Assert.That(pixels[middle * surface.Width + middle], Is.EqualTo(background),
                "An unfilled rounded border leaves its centre hollow.");
            AssertStrokeWidth(verticalStroke: false, top, middle, expectedPhysicalWidth, expectedBorder, pixels);
            AssertStrokeWidth(verticalStroke: false, bottom, middle, expectedPhysicalWidth, expectedBorder, pixels);
            AssertStrokeWidth(verticalStroke: true, left, middle, expectedPhysicalWidth, expectedBorder, pixels);
            AssertStrokeWidth(verticalStroke: true, right, middle, expectedPhysicalWidth, expectedBorder, pixels);
        }
    }

    [Test]
    [Platform("Win")]
    public void GdiRoundedBorderStrokeCannotEscapeItsActualParentClip()
    {
        const uint background = 0x00112233;
        var border = new RgbColor(230, 40, 20);
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 120, 48, 48);
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        using var renderer = new GdiRenderSession(0);
        using var context = new GdiDrawingContext(surface.DeviceContext, 120,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer);
        LogicalBounds fullSurface = new(0, 0, 48 * 96d / 120, 48 * 96d / 120);
        LogicalBounds parentClip = new(10, 10, 20, 20);
        using (context.BeginControl(fullSurface, parentClip))
            context.DrawRoundedBox(new LogicalBounds(8, 14, 24, 12), 3, null, 2, border, null);

        uint[] pixels = surface.ReadPixels();
        var expected = Enumerable.Repeat(background, pixels.Length).ToArray();
        const int clipLeft = 13, clipTop = 13, clipRight = 38, clipBottom = 38;
        for (int y = clipTop; y < clipBottom; y++)
        for (int x = clipLeft; x < clipRight; x++)
            expected[y * surface.Width + x] = pixels[y * surface.Width + x];

        Assert.That(pixels, Is.EqualTo(expected),
            "The native pen may extend beyond its shape rectangle, but no stroke pixel may escape the parent's physical clip.");
        Assert.That(expected, Does.Contain(ToPixel(border)), "The parent clip retains the part of the outline inside it.");
    }

    [Test]
    [Platform("Win")]
    public void GdiScaledRasterKeepsItsFullDestinationMappingWhenClippedAfterResize()
    {
        const uint background = 0x00112233;
        var image = new DecodedRasterImage(4, 2,
        [
            250, 20, 30, 255, 20, 230, 40, 255, 30, 50, 240, 255, 240, 220, 30, 255,
            30, 220, 230, 255, 230, 30, 220, 255, 220, 120, 30, 255, 40, 90, 230, 255
        ]);
        LogicalBounds resizedDestination = new(6, 5, 36, 24);
        LogicalBounds clip = new(14, 10, 18, 13);

        uint[] fullUncachedReference = Render(clipped: false, useCache: false);
        int clipLeft = DrawingPixelEdge.Round(clip.X, 1.25);
        int clipTop = DrawingPixelEdge.Round(clip.Y, 1.25);
        int clipRight = DrawingPixelEdge.Round(clip.Right, 1.25);
        int clipBottom = DrawingPixelEdge.Round(clip.Bottom, 1.25);
        uint[] expected = fullUncachedReference.ToArray();
        for (int y = 0; y < 60; y++)
        for (int x = 0; x < 80; x++)
        {
            if (x < clipLeft || x >= clipRight || y < clipTop || y >= clipBottom)
                expected[y * 80 + x] = background;
        }

        foreach (bool useCache in new[] { false, true })
        {
            uint[] partial = Render(clipped: true, useCache);
            Assert.That(partial, Is.EqualTo(expected),
                $"Cached={useCache}: clipping must preserve the resized destination mapping and stay within its clip.");
            Assert.That(partial.Where(pixel => pixel != background).Distinct().Count(), Is.GreaterThan(1),
                $"Cached={useCache}: the clipped multicolour source must remain visible.");
        }

        uint[] Render(bool clipped, bool useCache)
        {
            using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 120, 80, 60);
            surface.FillPixels(0, 0, surface.Width, surface.Height, background);
            using var renderer = new GdiRenderSession(0);
            using var cache = useCache ? new GdiDrawingContext.CaptionRasterCache() : null;
            using var context = new GdiDrawingContext(surface.DeviceContext, 120,
                new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
                new GdiFontFamilyResolver(), renderer, captionRasterCache: cache);
            LogicalBounds fullSurface = new(0, 0, 64, 48);
            using (context.BeginControl(fullSurface))
            {
                if (useCache)
                    context.DrawImage(image, new LogicalBounds(2, 2, 12, 8));
            }

            if (useCache)
                surface.FillPixels(0, 0, surface.Width, surface.Height, background);

            using (context.BeginControl(fullSurface, clipped ? clip : fullSurface))
                context.DrawImage(image, resizedDestination);
            return surface.ReadPixels();
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [Platform("Win")]
    public void ButtonsMeasureAndDrawTheFirstNormalisedCaptionLine(bool toggle)
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 180, 48);
        using var renderer = new GdiRenderSession(0);
        string source = "Save\tAs\fNow\r\nignored second line";
        string expectedCaption = "Save As Now";
        Control control = toggle ? new ToggleButton(source) : new Button(source);
        ControlDrawing drawing = control.CaptureDrawing(new ControlDrawingCaptureContext(SeparateBlockDecoration: true));
        (string drawnCaption, double fontSize, string? fontFamily, FontWeight fontWeight) = drawing switch
        {
            ButtonDrawing button => (button.Caption, button.FontSize, button.FontFamily, button.Weight),
            ToggleButtonDrawing button => (button.Caption, button.FontSize, button.FontFamily, button.Weight),
            _ => throw new AssertionException($"Unexpected drawing {drawing.GetType().Name}.")
        };
        Assert.That(drawing switch
        {
            ButtonDrawing button => button.BackgroundColor,
            ToggleButtonDrawing button => button.BackgroundColor,
            _ => throw new AssertionException($"Unexpected drawing {drawing.GetType().Name}.")
        }, Is.Null, "Separate block decoration must leave the captured control drawing without a background fill.");

        var measurementCalls = new List<(string Text, string? Family, double Size, bool Wrap, FontWeight Weight)>();
        TextContentMeasurer recordingMeasure = (text, family, size, wrap, weight, _, _, _) =>
        {
            measurementCalls.Add((text, family, size, wrap, weight));
            return renderer.MeasureText!(text, family, size, wrap, weight);
        };
        ContentMeasurement measured = control.MeasureContent(
            new ContentMeasurementContext(null, recordingMeasure), availableWidth: 0);
        TextContentMetrics expectedMetrics = renderer.MeasureText!(expectedCaption, fontFamily, fontSize, wrap: false, fontWeight);
        Assert.That(measurementCalls, Is.EqualTo(new[] { (expectedCaption, fontFamily, fontSize, false, fontWeight) }),
            "Measurement must receive the same first line, font family, size and weight that the captured drawing uses.");
        Assert.That(measured.MaxContentWidth, Is.EqualTo(expectedMetrics.MaxContentWidth).Within(0.01),
            "Intrinsic width must use the same first line that is drawn.");
        Assert.That(control is ToggleButton toggleButton ? toggleButton.Caption : ((Button)control).Caption,
            Is.EqualTo(source), "Normalising the displayed line must not change the stored caption.");

        Assert.That(drawnCaption, Is.EqualTo(expectedCaption));

        const uint background = uint.MaxValue;
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer);
        using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height)))
            drawing.Draw(context, surface.Width, surface.Height);

        Assert.That(surface.ReadPixels().Any(pixel => pixel != background), Is.True,
            "The normal GDI drawing entry point must paint text over the known surface background.");
    }

    [Test]
    [Platform("Win")]
    public void Text_routes_composite_alpha_over_both_destinations_without_moving_glyphs()
    {
        const uint dpi = 144;
        using var dark = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, dpi, 420, 300);
        using var light = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, dpi, 420, 300);
        using var renderer = new GdiRenderSession(0);
        const uint darkFill = 0x00102030;
        const uint lightFill = 0x00D0C0B0;
        uint[][] darkFrames = RenderModes(dark, darkFill);
        uint[][] lightFrames = RenderModes(light, lightFill);

        AssertPartialBlend(darkFrames);
        AssertPartialBlend(lightFrames);
        AssertRowsAndClip(darkFrames, darkFill);
        AssertRowsAndClip(lightFrames, lightFill);

        static void AssertPartialBlend(uint[][] frames)
        {
            uint[] transparent = frames[0];
            uint[] partial = frames[1];
            uint[] opaque = frames[2];
            const double opacity = 96 / 255d;
            int maximumChannelError = 0;
            int firstErrorIndex = -1;
            int firstErrorShift = -1;
            for (int index = 0; index < transparent.Length; index++)
            {
                uint basePixel = transparent[index];
                uint opaquePixel = opaque[index];
                uint partialPixel = partial[index];
                for (int shift = 0; shift <= 16; shift += 8)
                {
                    int before = (int)(basePixel >> shift & 255);
                    int afterOpaqueInk = (int)(opaquePixel >> shift & 255);
                    int actual = (int)(partialPixel >> shift & 255);
                    int expected = (int)Math.Round(before + (afterOpaqueInk - before) * opacity,
                        MidpointRounding.AwayFromZero);
                    int error = Math.Abs(actual - expected);
                    if (error > maximumChannelError)
                    {
                        maximumChannelError = error;
                        firstErrorIndex = index;
                        firstErrorShift = shift;
                    }
                }
            }

            Assert.That(maximumChannelError, Is.LessThanOrEqualTo(1),
                $"Partial ink must match the per-destination 96/255 blend within one byte; first maximum error at pixel {firstErrorIndex}, channel shift {firstErrorShift}.");
        }

        static void AssertRowsAndClip(uint[][] frames, uint destination)
        {
            for (int row = 1; row <= 6; row++)
            {
                IEnumerable<uint> baseRow = PixelsInRow(frames[0], row);
                IEnumerable<uint> opaqueRow = PixelsInRow(frames[2], row);
                bool inkChangedRgb = baseRow.Zip(opaqueRow).Any(pair =>
                    (pair.First & 0x00FFFFFF) != (pair.Second & 0x00FFFFFF));
                Assert.That(inkChangedRgb, Is.True, $"Route row {row} must contain visible A255-vs-A0 RGB ink.");
            }

            for (int row = 1; row <= 4; row++)
                Assert.That(PixelsInRow(frames[0], row).All(pixel => pixel == destination), Is.True,
                    $"A0 text leaves the destination unchanged in unadorned route row {row}.");

            Assert.That(PixelsInRow(frames[0], 5).Any(pixel => (pixel & 0x00FFFFFFU) == 0x00FA140AU), Is.True,
                "The editable-line caret remains visible in its A0 text reference.");
            Assert.That(PixelsInRow(frames[0], 6).Any(pixel => (pixel & 0x00FFFFFFU) == 0x001478DCU), Is.True,
                "The editor selection remains visible in its A0 text reference.");
            Assert.That(PixelsInRow(frames[0], 6).Any(pixel => (pixel & 0x00FFFFFFU) == 0x00FA140AU), Is.True,
                "The editor caret remains visible in its A0 text reference.");

            const int clipBottom = 167;
            for (int mode = 0; mode < frames.Length; mode++)
            {
                bool unchangedBelowClip = frames[mode].Skip(clipBottom * 420).All(pixel => pixel == destination);
                Assert.That(unchangedBelowClip, Is.True, $"Mode {mode} must leave pixels below the control clip untouched.");
            }
        }

        static IEnumerable<uint> PixelsInRow(uint[] pixels, int row)
        {
            int top = PixelEdge(34 + 4.5 + 2 + (row - 1) * 13);
            int bottom = Math.Min(PixelEdge(34 + 4.5 + 2 + (row - 1) * 13 + 12), 167);
            return Enumerable.Range(top, Math.Max(0, bottom - top))
                .SelectMany(y => pixels.Skip(y * 420).Take(420));
        }

        static int PixelEdge(double logical) =>
            (int)Math.Round(logical * 1.5, MidpointRounding.AwayFromZero);

        uint[][] RenderModes(GdiTextProofSurface surface, uint destination)
        {
            var outputs = new uint[3][];
            byte[] alphaModes = [0, 96, 255];
            for (int mode = 0; mode < alphaModes.Length; mode++)
            {
                byte inkAlpha = alphaModes[mode];
                surface.FillPixels(0, 0, surface.Width, surface.Height, destination);
                var provider = new GdiTextShapingProvider(surface.DeviceContext, new GdiFontFamilyResolver());
                provider.SetDpi(dpi);
                using var preparation = new TextPreparation(provider);
                PreparedTextLayout prepared = preparation.Prepare("Ink 123", "Arial", 12, 120, FontWeight.Normal);
                TextEditorGeometry editor = preparation.PrepareEditor("Ink 123", 12, 120, wrap: false,
                    FontWeight.Normal, boldRuns: null, fontFamily: "Arial");
                using (var context = new GdiDrawingContext(surface.DeviceContext, dpi,
                    new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
                    new GdiFontFamilyResolver(), renderer, provider, 5.25, 4.5,
                    new LogicalBounds(0, 0, surface.Width * 96d / dpi, surface.Height * 96d / dpi)))
                using (context.BeginControl(new LogicalBounds(48, 34, 150, 100),
                    new LogicalBounds(48, 34, 150, 73)))
                {
                    RgbaColor ink = new(20, 40, 60, inkAlpha);
                    RgbaColor caret = new(250, 20, 10, 255);
                    context.DrawText("Ink 123", "Arial", 12, ink, Row(1));
                    context.DrawItalicText("Ink 123", "Arial", 12, ink, Row(2));
                    context.DrawPreparedText(prepared, ink, Row(3));
                    context.DrawInlinePreparedText(prepared, [ink], [true], Row(4));
                    context.DrawEditableTextLine("Ink 123", 12, ink, Row(5), true,
                        "Arial", FontWeight.Normal, caret, 1);
                    context.DrawTextEditor(editor, "Ink 123", 1, 4, 0, 0, ink,
                        new RgbColor(20, 120, 220), Row(6), true, null, -1,
                        new RgbColor(240, 240, 240), caret, 1);
                }
                outputs[mode] = surface.ReadPixels();
            }
            return outputs;
        }

        static LogicalBounds Row(int row) => new(3, 2 + (row - 1) * 13, 120, 12);
    }

    private static double DrawingWidth(PreparedTextLayout layout) =>
        layout.Lines.Count == 0 ? 0 : layout.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance);

    private static PreparedTextLayout SingleGlyph(PreparedTextLayout source, PreparedGlyph glyph) =>
        GlyphRange(source, [glyph]);

    private static PreparedTextLayout GlyphRange(PreparedTextLayout source, IReadOnlyList<PreparedGlyph> glyphs) =>
        new(source.FontSize, source.Width, source.Height,
            [new PreparedTextLine(source.Lines[0].Baseline, glyphs)]);

    private static int FirstInkX(uint[] pixels, uint background, int surfaceWidth,
        int left, int top, int right, int bottom)
    {
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                if (pixels[y * surfaceWidth + x] != background) return x - left;
            }
        }

        throw new AssertionException($"No ink was drawn in the expected rectangle ({left}, {top}, {right}, {bottom}).");
    }

    private static uint ToPixel(RgbColor colour) =>
        (uint)(colour.R << 16 | colour.G << 8 | colour.B);

    private static void AssertSideMidpoint(int left, int top, int right, int bottom, int middle,
        uint border, uint[] pixels)
    {
        // RoundRect strokes are centred on native rectangle edges, so inspect both pixels
        // adjacent to each edge instead of assuming every stroke lies inside the shape.
        Assert.That(new[] { pixels[(top - 1) * 48 + middle], pixels[top * 48 + middle] }, Does.Contain(border), "top side");
        Assert.That(new[] { pixels[(bottom - 1) * 48 + middle], pixels[bottom * 48 + middle] }, Does.Contain(border), "bottom side");
        Assert.That(new[] { pixels[middle * 48 + left - 1], pixels[middle * 48 + left] }, Does.Contain(border), "left side");
        Assert.That(new[] { pixels[middle * 48 + right - 1], pixels[middle * 48 + right] }, Does.Contain(border), "right side");
    }

    private static void AssertStrokeWidth(bool verticalStroke, int edge, int middle, int expectedWidth,
        uint border, uint[] pixels)
    {
        int count = Enumerable.Range(-5, 11)
            .Count(offset =>
            {
                int x = verticalStroke ? edge + offset : middle;
                int y = verticalStroke ? middle : edge + offset;
                return pixels[y * 48 + x] == border;
            });
        Assert.That(count, Is.EqualTo(expectedWidth), "The native unfilled border has the rounded physical stroke width.");
    }
}
