using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Rendering.Gpu;
using Gubb.Rendering.Text;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.UiPilot.Protocol;
using NUnit.Framework;
using GlyphMasks = System.Collections.Generic.Dictionary<(uint Glyph, int Size, int Face, bool Italic), Gubb.Rendering.Text.GlyphBitmap>;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GpuDrawingContextTests
{
    [Test]
    public void GradientPacksStopsAndUsesOriginalGeometryThroughAClip()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, 2, new LogicalBounds(0, 0, 80, 40));
        var anchor = new LogicalBounds(0, 0, 40, 20);
        var visible = new LogicalBounds(10, 0, 20, 20);
        var gradient = CssGradient.Linear(90,
        [
            new CssGradientStop(0.1, new RgbaColor(12, 34, 56, 255)),
            new CssGradientStop(0.9, new RgbaColor(200, 150, 100, 255))
        ]);
        var geometry = new GradientGeometry(gradient, anchor);

        using (context.BeginControl(anchor, new LogicalBounds(0, 0, 25, 20)))
            Assert.That(context.TryDrawGradient(visible, gradient, in geometry), Is.True);

        RecordedDraw draw = surface.Draws.Single();
        Assert.That(draw.Parameters.Bounds, Is.EqualTo(new Vector4(20, 0, 40, 40)),
            "the gradient keeps its full visible quad when the clip cuts it down");
        Assert.That(draw.Parameters.Clip, Is.EqualTo(new Vector4(0, 0, 50, 40)));
        Assert.That(draw.Parameters.Colour, Is.EqualTo(new Vector4(12 * 65536f + 34 * 256f + 56,
            200 * 65536f + 150 * 256f + 100, 0, 0)));
        Assert.That(draw.Parameters.Border, Is.EqualTo(new Vector4(0.1f, 0.9f, 0, 0)));
        Assert.That(draw.Parameters.BorderBottom, Is.EqualTo(new Vector4(20, 20, 0.0125f, 0)));
        Assert.That(draw.Parameters.Shape.Z, Is.EqualTo(3), "linear gradients use their own mode before image sampling");
        Assert.That(draw.Parameters.Shape.W, Is.EqualTo(2));
        Assert.That(draw.Image, Is.Null);
        Assert.That(draw.Glyph, Is.Null);
    }

    [Test]
    public void GradientUsesTheCurrentLayerTargetAndRejectsUnsupportedPacking()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, 1, new LogicalBounds(0, 0, 80, 40));
        var anchor = new LogicalBounds(10, 5, 20, 10);
        var localGradientBounds = new LogicalBounds(0, 0, 20, 10);
        var gradient = new CssGradient(CssGradientKind.Ellipse, 0.25, 0.75,
        [
            new CssGradientStop(0, new RgbaColor(10, 20, 30, 255)),
            new CssGradientStop(1, new RgbaColor(40, 50, 60, 255))
        ]);
        var geometry = new GradientGeometry(gradient, localGradientBounds);
        var unsupported = new CssGradient(
        [
            new CssGradientStop(0, new RgbaColor(1, 2, 3, 255)),
            new CssGradientStop(0.2, new RgbaColor(4, 5, 6, 255)),
            new CssGradientStop(0.4, new RgbaColor(7, 8, 9, 255)),
            new CssGradientStop(0.6, new RgbaColor(10, 11, 12, 255)),
            new CssGradientStop(1, new RgbaColor(13, 14, 15, 255))
        ]);
        var unsupportedGeometry = new GradientGeometry(unsupported, localGradientBounds);

        context.DrawOpacityGroup(anchor, 0.5, () =>
        {
            using IDisposable scope = context.BeginControl(anchor);
            Assert.That(context.TryDrawGradient(localGradientBounds, gradient, in geometry), Is.True);
            Assert.That(context.TryDrawGradient(localGradientBounds, unsupported, in unsupportedGeometry), Is.False);
        });

        RecordedDraw draw = surface.Draws.Single();
        Assert.That(draw.Parameters.Viewport, Is.EqualTo(new Vector4(20, 10, 0, 0)),
            "the draw uses the active layer dimensions");
        Assert.That(draw.Parameters.Shape.Z, Is.EqualTo(4), "radial gradients use their own mode before image sampling");
        Assert.That(draw.Parameters.BorderBottom.X, Is.EqualTo(5));
        Assert.That(draw.Parameters.BorderBottom.Y, Is.EqualTo(7.5f));
        Assert.That(draw.Image, Is.Null);
        Assert.That(surface.LayerDraws.Single().Target, Is.Null,
            "the gradient is replayed into the opacity layer before it is composited to the parent");
    }

    [Test]
    public void RoundedGradientUsesPackedContourAndDeclinesACompetingRoundedClip()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const double scale = 1.5;
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, scale, new LogicalBounds(0, 0, 100, 60));
        var bounds = new LogicalBounds(10.25, 5.5, 40, 30);
        var clip = new LogicalBounds(13.5, 10, 20, 15);
        var gradient = CssGradient.Linear(90,
        [
            new CssGradientStop(0, new RgbaColor(0, 0, 0, 255)),
            new CssGradientStop(1, new RgbaColor(255, 255, 255, 255))
        ]);

        using (context.BeginControl(bounds, clip))
        {
            LogicalBounds visible = context.GetVisiblePixelBounds(new LogicalBounds(0, 0, bounds.Width, bounds.Height));
            GradientPainter.Draw(context, gradient, 0, 0, bounds.Width, bounds.Height, 2.25);
            Assert.That(surface.Draws, Has.Count.EqualTo(1));
            Assert.That(surface.Draws[0].Parameters.RoundedClip,
                Is.EqualTo(new Vector4((float)(-visible.X * scale), (float)(-visible.Y * scale),
                    (float)(bounds.Width * scale), (float)(bounds.Height * scale))));
        }

        RecordedDraw draw = surface.Draws.Single();
        Assert.That(draw.Parameters.Shape.Z, Is.EqualTo(5));
        Assert.That(draw.Parameters.ClipTop.X, Is.EqualTo(3.375f));
        Assert.That(draw.Parameters.ClipTop.Y, Is.Zero);

        var radial = new CssGradient(CssGradientKind.Ellipse,
        [
            new CssGradientStop(0, new RgbaColor(0, 0, 0, 255)),
            new CssGradientStop(1, new RgbaColor(255, 255, 255, 255))
        ]);
        using (context.BeginControl(bounds, clip))
            GradientPainter.Draw(context, radial, 0, 0, bounds.Width, bounds.Height, 2.25);
        Assert.That(surface.Draws[1].Parameters.Shape.Z, Is.EqualTo(6));

        var parent = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, bounds.Width, bounds.Height), 4);
        using (context.BeginControl(bounds, bounds, parent))
        {
            GradientPainter.Draw(context, gradient, 0, 0, bounds.Width, bounds.Height, 2.25);
            Assert.That(surface.Draws.Count(draw => draw.Image is not null), Is.EqualTo(1),
                "the rounded child falls back once when a parent rounded clip is active");
            GradientPainter.Draw(context, gradient, 0, 0, bounds.Width, bounds.Height, 0);
        }

        Assert.That(surface.Draws[^1].Parameters.Shape.Z, Is.EqualTo(3));
        Assert.That(surface.Draws[^1].Parameters.RoundedClip.Z, Is.GreaterThan(0),
            "square gradients retain their rounded parent clip");
    }

    [Test]
    public void DrawsUniformRoundedFrameBorderThroughTheSharedGpuRoundedBox()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        const double scale = 1.25;
        var bounds = new LogicalBounds(0, 0, 40, 30);
        var context = CreateContext(surface, provider, scale, bounds);
        var colour = new RgbaColor(23, 61, 97, byte.MaxValue);
        var edge = new CapturedBorderEdge(2, colour);
        var decoration = new CapturedBoxDecoration(null, edge, edge, edge, edge, 8);

        using (context.BeginControl(bounds))
            RoundedBoxPainter.DrawFrameBorder(context, bounds, decoration, scale);

        GpuDrawParameters draw = surface.Draws.Single().Parameters;
        var rgb = new Vector4(colour.R / 255f, colour.G / 255f, colour.B / 255f, 1);
        Assert.That(draw.Shape, Is.EqualTo(new Vector4(10, 2.5f, 0, 0)));
        Assert.That(draw.Border, Is.EqualTo(rgb));
        Assert.That(draw.BorderBottom, Is.EqualTo(rgb));
        Assert.That(draw.Colour, Is.EqualTo(Vector4.Zero), "The frame border remains unfilled.");
    }

    [Test]
    public void TranslationDrawsDirectlyAndClipsTheOffsetOutput()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 5001, 40));
        var sourceInk = new LogicalBounds(0, 0, 5000, 40);

        context.DrawTransformed(sourceInk,
            new DisplayTransform(1, 1, 1, 0), new LogicalBounds(0, 0, 5000, 40), replay =>
            {
                using IDisposable scope = replay.BeginControl(sourceInk);
                replay.FillRectangle(new LogicalBounds(0, 0, 5000, 40), new RgbColor(20, 30, 40));
            });

        Assert.That(surface.Layers, Is.Empty, "a pure translation draws without allocating a GPU layer");
        Assert.That(surface.LayerDraws, Is.Empty, "a pure translation does not composite an intermediate layer");
        RecordedDraw draw = surface.Draws.Single();
        Assert.That(draw.Parameters.Bounds, Is.EqualTo(new Vector4(1, 0, 5000, 40)),
            "the submitted geometry carries the display translation");
        Assert.That(draw.Parameters.Clip, Is.EqualTo(new Vector4(1, 0, 4999, 40)),
            "the translated geometry is clipped to the requested host bounds");
    }

    [Test]
    public void TranslationKeepsCoordinatesInsideAnExistingLayer()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 80, 40));
        var sourceInk = new LogicalBounds(10, 5, 10, 10);

        context.DrawOpacityGroup(new LogicalBounds(10, 5, 20, 20), 0.5, () =>
            context.DrawTransformed(sourceInk, new DisplayTransform(1, 1, 2, 3),
                new LogicalBounds(10, 5, 20, 20), replay =>
                {
                    using IDisposable scope = replay.BeginControl(sourceInk);
                    replay.FillRectangle(new LogicalBounds(0, 0, 10, 10), new RgbColor(20, 30, 40));
                }));

        RecordedDraw draw = surface.Draws.Single();
        Assert.That(draw.Parameters.Bounds, Is.EqualTo(new Vector4(2, 3, 10, 10)),
            "translated geometry is expressed relative to the existing layer origin");
        Assert.That(draw.Parameters.Clip, Is.EqualTo(new Vector4(2, 3, 10, 10)),
            "the host clip uses the same target origin as the geometry");
    }

    [Test]
    public void OpacityGroupDrawsIntoOneLayerAndCompositesInParentCoordinates()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 80, 40));
        var bounds = new LogicalBounds(10, 5, 20, 10);

        context.DrawOpacityGroup(bounds, 0.5, () =>
        {
            using IDisposable scope = context.BeginControl(bounds);
            context.FillRectangle(new LogicalBounds(0, 0, 20, 10), new RgbColor(20, 30, 40));
        });

        RecordedDraw fill = surface.Draws.Single();
        Assert.That(fill.Parameters.Bounds, Is.EqualTo(new Vector4(0, 0, 20, 10)));
        Assert.That(fill.Parameters.Viewport, Is.EqualTo(new Vector4(20, 10, 0, 0)));
        Assert.That(surface.CopyCalls, Is.Empty, "foreground opacity does not snapshot the parent target");
        LayerDraw composite = surface.LayerDraws.Single();
        Assert.That(composite.Target, Is.Null, "the group is composited back into the root target");
        Assert.That(composite.Pass.Bounds, Is.EqualTo(new Vector4(10, 5, 20, 10)));
        Assert.That(composite.Pass.Effect, Is.EqualTo(new Vector4(0, 0.5f, 0, 0)));
    }

    [Test]
    public void ClippedGroupReplaysOnceAndCompositesThroughAnAntialiasedCoverageMask()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 12, 12));
        var contour = new ShapeContour([(1.25, 1.25), (7.5, 1.25), (7.5, 3.25), (4.25, 3.25), (4.25, 7.5), (1.25, 7.5)]);
        int replayCount = 0;

        context.DrawClippedGroup(new LogicalBounds(0, 0, 8, 8), contour, () =>
        {
            replayCount++;
            using IDisposable scope = context.BeginControl(new LogicalBounds(0, 0, 8, 8));
            context.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbColor(20, 30, 40));
        });

        Assert.That(replayCount, Is.EqualTo(1), "the controls are replayed once into a shared layer");
        Assert.That(surface.Layers, Is.EqualTo(new[] { (8, 8) }));
        Assert.That(surface.Draws, Has.Count.EqualTo(1), "the shape is applied during compositing, not by replaying controls per row");
        LayerDraw composite = surface.LayerDraws.Single();
        Assert.That(composite.Pass.Clip, Is.EqualTo(new Vector4(0, 0, 8, 8)));
        Assert.That(composite.Pass.Effect.Z, Is.EqualTo(1), "the layer shader applies coverage to the group composite");
        Assert.That(composite.CoverageMask, Is.Not.Null);
        ReadOnlySpan<byte> coverage = composite.CoverageMask!.Value.Span;
        Assert.That(coverage[0], Is.Zero, "the mask is row-major from the clipped region's top-left");
        Assert.That(coverage[1 * 8 + 1], Is.InRange(1, 254), "fractional top-left edges retain partial coverage");
        Assert.That(coverage[6 * 8 + 3], Is.EqualTo(255));
        Assert.That(coverage[6 * 8 + 4], Is.InRange(1, 254), "fractional concave edges retain partial coverage");
        Assert.That(coverage[6 * 8 + 5], Is.Zero, "the concave edge excludes pixels beyond the polygon");
        Assert.That(composite.Target, Is.Null, "the group is composited back into the original target");
    }

    [Test]
    public void BlurGroupUsesAxisPassesAndCopiesParentOnlyForRoundedBackdrop()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 80, 40));
        var bounds = new LogicalBounds(10, 5, 30, 20);
        var panel = RoundedBoxContour.FromUniformRadius(new LogicalBounds(15, 8, 18, 12), 3);
        var group = new BlurGroup(bounds, bounds, panel, 2, 1, 3, 2, 0.75,
            BackdropClip: new LogicalBounds(20, 5, 10, 20));

        context.DrawBlurGroup(group, replay =>
        {
            using IDisposable scope = replay.BeginControl(bounds);
            replay.FillRectangle(new LogicalBounds(0, 0, 30, 20), new RgbColor(20, 30, 40));
        });

        Assert.That(surface.CopyCalls, Is.EqualTo(new[] { (10, 5) }),
            "the parent snapshot starts at the group region's parent-local top-left");
        Assert.That(surface.LayerDraws.Select(draw => (int)draw.Pass.Effect.X),
            Is.EqualTo(new[] { 1, 2, 1, 2, 0, 3 }),
            "foreground and backdrop blur use separate horizontal and vertical passes before the two composites");
        Assert.That(surface.LayerDraws[2].Pass.MirrorBounds, Is.EqualTo(new Vector4(10, 3, 10, 12)),
            "the first backdrop axis mirrors at the panel clipped to the original window");
        Assert.That(surface.LayerDraws[3].Pass.MirrorBounds, Is.EqualTo(new Vector4(10, 3, 10, 12)));
        Assert.That(surface.LayerDraws[4].Original, Is.Null,
            "the foreground composite does not copy or clip the parent");
        Assert.That(surface.LayerDraws[5].Original, Is.Not.Null);
        Assert.That(surface.LayerDraws[5].Backdrop, Is.Not.Null);
        Assert.That(surface.LayerDraws[5].Pass.RoundedClip, Is.EqualTo(new Vector4(15, 8, 18, 12)));
        Assert.That(surface.LayerDraws[5].Pass.MirrorBounds, Is.EqualTo(new Vector4(10, 3, 10, 12)));
        Assert.That(surface.LayerDraws[5].Pass.Clip, Is.EqualTo(new Vector4(20, 5, 10, 20)),
            "backdrop replacement stays inside the original window clip");
    }

    [Test]
    public void BlurGroupReplaysOffWindowSourceAndScissorsCompositeToVisibleBounds()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 20, 12));
        var bounds = new LogicalBounds(0, 2, 5, 4);
        var sourceBounds = new LogicalBounds(-3, 0, 11, 8);
        var group = new BlurGroup(bounds, new LogicalBounds(0, 0, 20, 12),
            RoundedBoxContour.FromUniformRadius(bounds, 0), 1, 1, 0, 0, 1,
            SourceBounds: sourceBounds);

        context.DrawBlurGroup(group, replay =>
        {
            using IDisposable scope = replay.BeginControl(sourceBounds);
            replay.FillRectangle(new LogicalBounds(1, 2, 4, 2), new RgbColor(255, 0, 0));
        });

        Assert.That(surface.Layers,
            Is.EqualTo(new[] { (11, 8), (11, 8), (11, 8) }),
            "source replay and both blur passes retain the off-window input extent");
        LayerDraw composite = surface.LayerDraws[^1];
        Assert.That(composite.Pass.Bounds, Is.EqualTo(new Vector4(-3, 0, 11, 8)));
        Assert.That(composite.Pass.Clip, Is.EqualTo(new Vector4(0, 2, 5, 4)),
            "the output scissor remains the visible group rectangle");
    }

    [Test]
    public void TransformedLayerKeepsSignedBoundsAndCropsToHostClip()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 80, 40));
        var sourceInk = new LogicalBounds(10, 5, 20, 10);
        var hostClip = new LogicalBounds(45, 10, 10, 20);

        context.DrawTransformed(sourceInk, new DisplayTransform(-1, 2, 70, 0), hostClip, replay =>
        {
            using IDisposable scope = replay.BeginControl(sourceInk);
            replay.FillRectangle(new LogicalBounds(0, 0, 20, 10), new RgbColor(20, 30, 40));
        });

        Assert.That(surface.Draws.Single().Parameters.Bounds, Is.EqualTo(new Vector4(-5, 0, 20, 10)),
            "the source layer keeps the original ink geometry relative to the clipped source origin");
        LayerDraw output = surface.LayerDraws.Single();
        Assert.That(output.Pass.Bounds, Is.EqualTo(new Vector4(55, 10, -10, 20)),
            "negative scale is represented by a signed output extent");
        Assert.That(output.Pass.Clip, Is.EqualTo(new Vector4(45, 10, 10, 20)),
            "the output is clipped to the host clip after mapping");
    }

    [Test]
    public void TransformedLayerMapsOutwardRoundedSourcePixelsAndKeepsTheOnePixelHostClip()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 20, 4));
        var sourceInk = new LogicalBounds(0, 0, 10, 1);
        var hostClip = new LogicalBounds(1, 0, 1, 2);

        context.DrawTransformed(sourceInk, new DisplayTransform(2, 2, 0, 0), hostClip, replay =>
        {
            using IDisposable scope = replay.BeginControl(sourceInk);
            replay.FillRectangle(new LogicalBounds(0, 0, 10, 1), new RgbColor(20, 30, 40));
        });

        Assert.That(surface.Layers, Is.EqualTo(new[] { (1, 1) }),
            "the clipped source layer retains its first backing pixel");
        LayerDraw output = surface.LayerDraws.Single();
        Assert.That(output.Pass.Bounds, Is.EqualTo(new Vector4(0, 0, 2, 2)),
            "the output quad maps the actual cropped source pixel edges");
        Assert.That(output.Pass.Clip, Is.EqualTo(new Vector4(1, 0, 1, 2)),
            "the host clip remains a separate one-pixel scissor");
    }

    [Test]
    public void FailedFrameDoesNotPresentAndRetirementRetainsUnconfirmedSurfaceOnce()
    {
        var surfaceFailure = new InvalidOperationException("Queue completion was not confirmed.");
        var surface = new RecordingSurface
        {
            RequiresWindowRetention = true,
            DisposeFailure = surfaceFailure
        };
        var session = new GpuRenderSession("test GPU renderer", surface);
        var frameFailure = new InvalidOperationException("Frame replay failed.");
        var viewport = new LogicalBounds(0, 0, 80, 30);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 80, 30);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            session.Draw(new ThrowingFrame(frameFailure), null, geometry, null))!;

        Assert.That(thrown, Is.SameAs(frameFailure), "frame replay preserves the original exception instance");
        Assert.That(surface.BeginDrawCount, Is.EqualTo(1));
        Assert.That(surface.PresentCount, Is.Zero, "a failed frame never reaches presentation");
        Assert.That(surface.AbortDrawCount, Is.EqualTo(1));
        GlyphBitmap[] replayedGlyphs = surface.Draws.Select(draw => draw.Glyph)
            .OfType<GlyphBitmap>().ToArray();
        Assert.That(replayedGlyphs, Has.Length.GreaterThan(1));
        Assert.That(replayedGlyphs.All(glyph => ReferenceEquals(glyph, replayedGlyphs[0])), Is.True,
            "repeated letters use the same glyph mask before replay aborts");
        Assert.That(GetSessionGlyphMasks(session), Is.Not.Null,
            "a small mask table stays retained after a failed replay");

        UiRetirementResult firstRetirement = session.Retire();
        UiRetirementResult repeatedRetirement = session.Retire();

        Assert.That(firstRetirement.State, Is.EqualTo(UiRetirementState.Retained));
        Assert.That(firstRetirement.Error, Is.SameAs(surfaceFailure));
        Assert.That(repeatedRetirement, Is.EqualTo(firstRetirement), "retirement returns its recorded outcome");
        Assert.That(surface.DisposeCount, Is.EqualTo(1), "the surface is disposed once even when completion is unconfirmed");
        Assert.That(GetSessionGlyphMasks(session), Is.Null,
            "retirement drops the mask table even when surface disposal fails");
    }

    [Test]
    public void SelectedEditorTextUsesOneFillAndKeepsOnePixelMinimum()
    {
        using var preparation = new PortableTextPreparation();
        var bounds = new LogicalBounds(0, 0, 80, 30);
        var foreground = new RgbaColor(30, 40, 50, byte.MaxValue);
        var selection = new RgbColor(20, 80, 180);
        TextEditorGeometry geometry = preparation.PrepareEditor("abcd", 14, bounds.Width, wrap: false);
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1, bounds);

        using (context.BeginControl(bounds))
            context.DrawTextEditor(geometry, "abcd", 0, 4, 0, 0, foreground, selection, bounds, false,
                null, -1, null, foreground, 1);

        RecordedDraw[] fills = surface.Draws.Where(draw => draw.Glyph is null && draw.Image is null).ToArray();
        Assert.That(fills, Has.Length.EqualTo(1), "contiguous selected cells use one background fill");
        Assert.That(fills[0].Parameters.Bounds.Z, Is.GreaterThan(1));

        TextEditorGeometry narrowGeometry = preparation.PrepareEditor("a", 14, bounds.Width, wrap: false);
        var narrowSurface = new RecordingSurface();
        var narrowContext = CreateContext(narrowSurface, preparation.TextProvider, 0.1, bounds);
        using (narrowContext.BeginControl(bounds))
            narrowContext.DrawTextEditor(narrowGeometry, "a", 0, 1, 0, 0, foreground, selection, bounds, false,
                null, -1, null, foreground, 1);

        RecordedDraw narrowFill = narrowSurface.Draws.Single(draw => draw.Glyph is null && draw.Image is null);
        Assert.That(narrowFill.Parameters.Bounds.Z, Is.EqualTo(1),
            "a selected cell narrower than one physical pixel remains visible");
    }

    [TestCase(1.0)]
    [TestCase(1.5)]
    public void PolylineSubmitsCroppedPhysicalImagesAtTheControlScaleAndInPaintOrder(double scale)
    {
        using var preparation = new PortableTextPreparation();
        var viewport = new LogicalBounds(7, 9, 80, 60);
        var control = new LogicalBounds(10, 8, 40, 30);
        var clip = new LogicalBounds(12, 9, 34, 26);
        const double offsetX = 3;
        const double offsetY = 5;
        const double contentOffsetX = 2;
        const double contentOffsetY = 1;
        var line = new Polyline([new LogicalPoint(-150, 4), new LogicalPoint(8, 14), new LogicalPoint(250, 4)]);
        RoundedBoxContour roundedClip = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 40, 30), 6);
        var surface = new RecordingSurface();
        var context = new GpuDrawingContext(surface, preparation.TextProvider, scale,
            offsetX, offsetY, viewport, 150, 120);

        using (context.BeginControl(control, clip, roundedClip))
        {
            context.DrawPath(new CustomDrawPolyline(line, 4, new RgbaColor(240, 20, 30, 128)), contentOffsetX, contentOffsetY);
            context.DrawPath(new CustomDrawPolyline(line, 4, new RgbaColor(240, 20, 30, 128)), contentOffsetX, contentOffsetY);
            var offsetProbe = new Polyline([new LogicalPoint(7, 14), new LogicalPoint(9, 14)]);
            context.DrawPath(new CustomDrawPolyline(offsetProbe, 1, new RgbaColor(20, 120, 240, 255)), contentOffsetX, contentOffsetY);
            context.DrawRoundedBox(new LogicalBounds(20, 16, 8, 8), 4,
                new RgbaColor(20, 180, 40, 255), 0, null, null);
            context.DrawText("R", null, 10, new RgbaColor(255, 255, 255, 255), new LogicalBounds(23, 16, 8, 14));
        }

        RecordedDraw[] polylineDraws = surface.Draws.Where(draw => draw.Image is not null).ToArray();
        long submittedBytes = polylineDraws.Sum(draw => (long)draw.Image!.Width * draw.Image.Height * 4);
        TestContext.Progress.WriteLine(
            $"Recorded shared-GPU polyline image submissions: {polylineDraws.Length}; cropped RGBA bytes: {submittedBytes}. " +
            "The recording surface does not perform or measure device uploads.");

        LogicalBounds physicalClip = DrawingPixelEdge.ToPixelBounds(clip, offsetX, offsetY, scale);
        Assert.That(polylineDraws, Has.Length.EqualTo(3),
            "Each connected stroke reaches the existing image submission path once, including same-size and short follow-up strokes.");
        DecodedRasterImage firstStroke = polylineDraws[0].Image!;
        DecodedRasterImage repeatedStroke = polylineDraws[1].Image!;
        Assert.That((repeatedStroke.Width, repeatedStroke.Height),
            Is.EqualTo((firstStroke.Width, firstStroke.Height)));
        foreach (RecordedDraw draw in polylineDraws)
        {
            DecodedRasterImage image = draw.Image!;
            GpuDrawParameters parameters = draw.Parameters;
            Assert.That(image.Width, Is.EqualTo((int)parameters.Bounds.Z));
            Assert.That(image.Height, Is.EqualTo((int)parameters.Bounds.W));
            Assert.That(parameters.Clip.X, Is.GreaterThanOrEqualTo(physicalClip.X));
            Assert.That(parameters.Clip.Y, Is.GreaterThanOrEqualTo(physicalClip.Y));
            Assert.That(parameters.Clip.X + parameters.Clip.Z, Is.LessThanOrEqualTo(physicalClip.Right));
            Assert.That(parameters.Clip.Y + parameters.Clip.W, Is.LessThanOrEqualTo(physicalClip.Bottom));
            Assert.That(GetRoundedClip(parameters), Is.Not.Null,
                "The cropped image submission keeps the current rounded control clip.");

            double expectedX = (offsetX + control.X + contentOffsetX + 8) * scale;
            double expectedY = (offsetY + control.Y + contentOffsetY + 14) * scale;
            Assert.That(parameters.Bounds.X, Is.LessThanOrEqualTo(expectedX));
            Assert.That(parameters.Bounds.X + parameters.Bounds.Z, Is.GreaterThan(expectedX));
            Assert.That(parameters.Bounds.Y, Is.LessThanOrEqualTo(expectedY));
            Assert.That(parameters.Bounds.Y + parameters.Bounds.W, Is.GreaterThan(expectedY));
        }

        Assert.That(surface.Draws[0].Image, Is.Not.Null, "Polyline images retain their position before markers and captions.");
        Assert.That(surface.Draws[1].Image, Is.Not.Null);
        Assert.That(surface.Draws[2].Image, Is.Not.Null, "The narrow offset witness uses the same image route.");
        double probeX = (offsetX + control.X + contentOffsetX + 8) * scale;
        double probeY = (offsetY + control.Y + contentOffsetY + 14) * scale;
        GpuDrawParameters probe = surface.Draws[2].Parameters;
        Assert.That(probe.Bounds.X, Is.LessThanOrEqualTo(probeX));
        Assert.That(probe.Bounds.X + probe.Bounds.Z, Is.GreaterThan(probeX));
        Assert.That(probe.Bounds.Y, Is.LessThanOrEqualTo(probeY));
        Assert.That(probe.Bounds.Y + probe.Bounds.W, Is.GreaterThan(probeY),
            "A narrow stroke pins the non-zero viewport, control and padding offsets at fractional scale.");
        Assert.That(surface.Draws[3].Image, Is.Null);
        Assert.That(surface.Draws.Skip(4).Any(draw => draw.Glyph is not null), Is.True,
            "The caption is submitted after both connected strokes and the rounded marker.");
    }

    [Test]
    public void RoundedTextSelectionCommandHonoursParentCornerForSharedAndVulkanDrawing()
    {
        using var preparation = new PortableTextPreparation();
        TextEditorGeometry geometry = preparation.PrepareEditor("A", 10, 60, wrap: false);
        var controlBounds = new LogicalBounds(0, 0, 60, 12);
        var contentBounds = new LogicalBounds(0.4, 0.4, 59.2, 11.2);
        RoundedBoxContour outer = RoundedBoxContour.FromUniformRadius(controlBounds, 2);
        RoundedBoxContour inner = RoundedBoxContour.FromUniformRadius(contentBounds, 1.6);
        var selection = new RgbColor(20, 80, 180);

        var surface = new RecordingSurface();
        var shared = CreateContext(surface, preparation.TextProvider, 1, controlBounds);
        using (shared.BeginControl(controlBounds, controlBounds, outer))
        using (shared.BeginRoundedClip(inner))
            shared.DrawTextEditor(geometry, "A", 0, 1, 0, 0, new RgbaColor(255, 255, 255, 255), selection, contentBounds, false,
                null, -1, null, new RgbaColor(255, 255, 255, 255), 1);

        RecordedDraw sharedSelection = surface.Draws.Single(draw => draw.Glyph is null && draw.Image is null &&
            draw.Parameters.Colour == new Vector4(selection.R / 255f, selection.G / 255f, selection.B / 255f, 1));
        RoundedBoxContour? sharedRoundedClip = GetRoundedClip(sharedSelection.Parameters);

        using var vulkan = new VulkanDrawingContext(1, 0, 0, controlBounds);
        using (vulkan.BeginControl(controlBounds, controlBounds, outer))
        using (vulkan.BeginRoundedClip(inner))
            vulkan.DrawTextEditor(geometry, "A", 0, 1, 0, 0, new RgbaColor(255, 255, 255, 255), selection, contentBounds, false,
                null, -1, null, new RgbaColor(255, 255, 255, 255), 1);

        var vulkanSelection = vulkan.Operations.Payloads<VulkanTextEditor>().Single();
        Assert.That((vulkanSelection.Payload.Anchor, vulkanSelection.Payload.Caret), Is.EqualTo((0, 1)));
        Assert.That(vulkanSelection.Payload.SelectionBackground, Is.EqualTo(selection));

        Assert.That(outer.TryGetHorizontalSpan(0.5, out double outerLeft, out double outerRight), Is.True);
        Assert.That(0.5, Is.LessThan(outerLeft), "the parent rounded corner excludes the first pixel centre");
        Assert.That(1.5, Is.InRange(outerLeft, outerRight), "the adjacent interior point remains inside the parent");

        bool sharedIncludesOuterCorner = CommandContains(ToPixelBounds(sharedSelection.Parameters.Bounds),
            ToPixelBounds(sharedSelection.Parameters.Clip), sharedRoundedClip, 0.5, 0.5);
        bool sharedIncludesInterior = CommandContains(ToPixelBounds(sharedSelection.Parameters.Bounds),
            ToPixelBounds(sharedSelection.Parameters.Clip), sharedRoundedClip, 1.5, 0.5);
        bool vulkanIncludesOuterCorner = CommandContains(vulkanSelection.Bounds, vulkanSelection.Clip,
            vulkanSelection.RoundedClip, 0.5, 0.5);
        bool vulkanIncludesInterior = CommandContains(vulkanSelection.Bounds, vulkanSelection.Clip,
            vulkanSelection.RoundedClip, 1.5, 0.5);

        Assert.Multiple(() =>
        {
            Assert.That(sharedIncludesOuterCorner, Is.False,
                "the shared GPU selection command must not paint the parent-excluded corner");
            Assert.That(sharedIncludesInterior, Is.True,
                "the shared GPU selection still covers the neighbouring interior pixel");
            Assert.That(vulkanIncludesOuterCorner, Is.False,
                "the Vulkan selection command must not paint the parent-excluded corner");
            Assert.That(vulkanIncludesInterior, Is.True,
                "the Vulkan selection still covers the neighbouring interior pixel");
        });
    }

    [Test]
    public void NestedRoundedFillIntersectsParentAndChildClipsAndRestoresParentForNextDraw()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var bounds = new LogicalBounds(0, 0, 20, 20);
        RoundedBoxContour parent = RoundedBoxContour.FromUniformRadius(bounds, 10);
        RoundedBoxContour child = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 8, 20), 3);
        var fill = new RgbaColor(40, 80, 120, 128);
        var restoredFill = new RgbaColor(200, 50, 30, 255);

        var surface = new RecordingSurface();
        GpuDrawingContext shared = CreateContext(surface, provider, 1, bounds);
        using (shared.BeginControl(bounds, bounds, parent))
        {
            int nestedStart = surface.Draws.Count;
            using (shared.BeginRoundedClip(child))
                shared.FillRectangle(bounds, fill);
            RecordedDraw[] nestedSharedFills = surface.Draws.Skip(nestedStart).ToArray();

            int restoredStart = surface.Draws.Count;
            shared.FillRectangle(bounds, restoredFill);
            RecordedDraw[] restoredSharedFills = surface.Draws.Skip(restoredStart).ToArray();

            Assert.That(nestedSharedFills.All(draw => draw.Parameters.Bounds == new Vector4(0, 0, 20, 20)), Is.True);
            Assert.That(restoredSharedFills.All(draw => draw.Parameters.Bounds == new Vector4(0, 0, 20, 20)), Is.True);
            Assert.That(nestedSharedFills.All(draw => draw.Parameters.Colour == ToVector(fill)), Is.True);
            Assert.That(restoredSharedFills.All(draw => draw.Parameters.Colour == ToVector(restoredFill)), Is.True);
            AssertClipCoverage("shared GPU", nestedSharedFills, restoredSharedFills,
                CountSharedCoverage);
        }

        using var vulkan = new VulkanDrawingContext(1, 0, 0, bounds);
        using (vulkan.BeginControl(bounds, bounds, parent))
        {
            int nestedStart = vulkan.Operations.Count;
            using (vulkan.BeginRoundedClip(child))
                vulkan.FillRectangle(bounds, fill);
            VulkanDrawOperation[] nestedVulkanFills = vulkan.Operations.Skip(nestedStart).Fills().ToArray();

            int restoredStart = vulkan.Operations.Count;
            vulkan.FillRectangle(bounds, restoredFill);
            VulkanDrawOperation[] restoredVulkanFills = vulkan.Operations.Skip(restoredStart).Fills().ToArray();

            Assert.That(nestedVulkanFills.All(draw => draw.Bounds == new PixelBounds(0, 0, 20, 20)), Is.True);
            Assert.That(restoredVulkanFills.All(draw => draw.Bounds == new PixelBounds(0, 0, 20, 20)), Is.True);
            Assert.That(nestedVulkanFills.All(draw => Matches(draw, fill)), Is.True);
            Assert.That(restoredVulkanFills.All(draw => Matches(draw, restoredFill)), Is.True);
            AssertClipCoverage("Vulkan", nestedVulkanFills, restoredVulkanFills,
                CountVulkanCoverage);
        }
    }

    private static void AssertClipCoverage<T>(string backend, IReadOnlyCollection<T> nested,
        IReadOnlyCollection<T> restored, Func<T, double, double, int> countCoverage)
    {
        Assert.That(nested, Is.Not.Empty, $"{backend} records the child fill");
        Assert.That(restored, Is.Not.Empty, $"{backend} emits a draw after the child scope ends");
        Assert.That(CountCoverage(nested, countCoverage, 0.5, 5.5), Is.Zero,
            $"{backend} nested draws exclude the parent's curved corner");
        Assert.That(CountCoverage(nested, countCoverage, 7.5, 0.5), Is.Zero,
            $"{backend} nested draws exclude the child's curved corner");
        Assert.That(CountCoverage(nested, countCoverage, 4.5, 5.5), Is.EqualTo(1),
            $"{backend} covers the interior pixel once, without a gap or double blend");
        Assert.That(CountCoverage(restored, countCoverage, 0.5, 5.5), Is.Zero,
            $"{backend} restores the parent's curved corner exclusion");
        Assert.That(CountCoverage(restored, countCoverage, 7.5, 0.5), Is.EqualTo(1),
            $"{backend} restored parent admits a point outside the child");
        Assert.That(CountCoverage(restored, countCoverage, 4.5, 5.5), Is.EqualTo(1));
    }

    private static int CountCoverage<T>(IReadOnlyCollection<T> draws,
        Func<T, double, double, int> countCoverage, double x, double y) =>
        draws.Sum(draw => countCoverage(draw, x, y));

    private static int CountSharedCoverage(RecordedDraw draw, double x, double y) =>
        CommandContains(draw.Parameters, x, y) ? 1 : 0;

    private static int CountVulkanCoverage(VulkanDrawOperation draw, double x, double y)
    {
        if (!CommandContains(draw, x, y))
            return 0;

        if (draw.RoundedClipBands is not { } bands)
            return 1;

        return bands.Count(band => band.Contains(x, y));
    }

    private static RoundedBoxContour? GetRoundedClip(GpuDrawParameters draw)
    {
        Vector4 bounds = draw.RoundedClip;
        if (bounds.Z < 0 || bounds.W < 0) return null;
        return new RoundedBoxContour(new LogicalBounds(bounds.X, bounds.Y, bounds.Z, bounds.W),
            new RoundedCornerRadii(draw.ClipTop.X, draw.ClipTop.Y),
            new RoundedCornerRadii(draw.ClipTop.Z, draw.ClipTop.W),
            new RoundedCornerRadii(draw.ClipBottom.X, draw.ClipBottom.Y),
            new RoundedCornerRadii(draw.ClipBottom.Z, draw.ClipBottom.W));
    }

    private static PixelBounds ToPixelBounds(Vector4 bounds) => new(bounds.X, bounds.Y, bounds.Z, bounds.W);

    private static bool CommandContains(GpuDrawParameters draw, double x, double y) =>
        CommandContains(ToPixelBounds(draw.Bounds), ToPixelBounds(draw.Clip), GetRoundedClip(draw), x, y);

    private static bool CommandContains(VulkanDrawOperation draw, double x, double y) =>
        CommandContains(draw.Bounds, draw.Clip, draw.RoundedClip, x, y);

    private static bool CommandContains(PixelBounds bounds, PixelBounds clip, RoundedBoxContour? roundedClip,
        double x, double y) =>
        Contains(bounds, x, y) && Contains(clip, x, y) &&
        (roundedClip is not { } contour || ContainsRoundedPixel(contour, x, y));

    private static bool ContainsRoundedPixel(RoundedBoxContour contour, double x, double y) =>
        contour.TryGetHorizontalSpan(y, out double left, out double right) && x >= left && x < right;

    private static bool Contains(PixelBounds bounds, double x, double y) =>
        !bounds.IsEmpty && x >= bounds.X && x < bounds.X + bounds.Width &&
        y >= bounds.Y && y < bounds.Y + bounds.Height;

    private static Vector4 ToVector(RgbaColor colour) =>
        new(colour.R / 255f, colour.G / 255f, colour.B / 255f, colour.A / 255f);

    private static bool Matches(VulkanDrawOperation fill, RgbaColor colour) => fill.Colour == colour;

    [Test]
    public void EditorSelectionAddsHardBreakCellButNotSoftWrapCell()
    {
        using var preparation = new PortableTextPreparation();
        HarfBuzzFreeTypeTextProvider provider = preparation.TextProvider;
        var bounds = new LogicalBounds(0, 0, 80, 36);
        var foreground = new RgbaColor(30, 40, 50, byte.MaxValue);
        var selection = new RgbColor(20, 80, 180);
        var hardBreakGeometry = new TextEditorGeometry(14, 18, 8,
        [
            new TextEditorLineGeometry(0, 2, 3, 12, 16, [0, 1, 2], [0, 8, 16], [],
                canSearchVisibleGlyphRange: true),
            new TextEditorLineGeometry(3, 5, 5, 12, 16, [3, 4, 5], [0, 8, 16], [],
                canSearchVisibleGlyphRange: true)
        ]);
        var softWrapGeometry = new TextEditorGeometry(14, 18, 8,
        [
            new TextEditorLineGeometry(0, 2, 2, 12, 16, [0, 1, 2], [0, 8, 16], [],
                canSearchVisibleGlyphRange: true),
            new TextEditorLineGeometry(2, 4, 4, 12, 16, [2, 3, 4], [0, 8, 16], [],
                canSearchVisibleGlyphRange: true)
        ]);

        static Vector4[] DrawFills(TextEditorGeometry geometry, string text, int selectionEnd,
            LogicalBounds bounds, HarfBuzzFreeTypeTextProvider provider, RgbaColor foreground, RgbColor selection)
        {
            var surface = new RecordingSurface();
            var context = CreateContext(surface, provider, 1, bounds);
            using (context.BeginControl(bounds))
                context.DrawTextEditor(geometry, text, 0, selectionEnd, 0, 0, foreground, selection, bounds, false,
                    null, -1, null, foreground, 1);
            return surface.Draws.Where(draw => draw.Glyph is null && draw.Image is null)
                .Select(draw => draw.Parameters.Bounds).ToArray();
        }

        Vector4[] hardBreakFills = DrawFills(hardBreakGeometry, "ab\ncd", 5, bounds, provider, foreground, selection);
        Vector4[] softWrapFills = DrawFills(softWrapGeometry, "abcd", 4, bounds, provider, foreground, selection);
        Assert.That(hardBreakFills.Select(fill => fill.Z), Is.EqualTo(new[] { 16, 8, 16 }),
            "the selected hard line break gets its own cell between the text runs");
        Assert.That(softWrapFills.Select(fill => fill.Z), Is.EqualTo(new[] { 16, 16 }),
            "a soft wrap does not add a line break cell");
    }

    [Test]
    public void PartialClusterSelectionUsesHighlightInkAndSkipsSameColourSplits()
    {
        using var preparation = new PortableTextPreparation();
        var bounds = new LogicalBounds(0, 0, 80, 30);
        TextEditorGeometry prepared = preparation.PrepareEditor("W", 14, bounds.Width, wrap: false);
        PreparedGlyph glyph = prepared.Lines[0].Glyphs.Single();
        var line = new TextEditorLineGeometry(0, 2, 2, prepared.Lines[0].Baseline, 4,
            [0, 1, 2], [0, 2, 4], [glyph with { SourceCluster = 0 }]);
        var geometry = new TextEditorGeometry(14, 18, 8, [line]);
        var foreground = new RgbaColor(30, 40, 50, byte.MaxValue);
        var highlightedInk = new RgbaColor(180, 20, 30, byte.MaxValue);
        var selectedInk = new RgbColor(240, 250, 255);
        var selection = new RgbColor(20, 80, 180);
        var highlighting = TextEditorHighlightingSnapshot.FromOwnedSpans(
            [new TextEditorHighlightingSnapshot.Span(0, 2, highlightedInk)]);
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1, bounds);

        using (context.BeginControl(bounds))
            context.DrawTextEditor(geometry, "W!", 1, 2, 0, 0, foreground, selection, bounds, false,
                highlighting, -1, selectedInk, foreground, 1);

        Vector4[] splitInk = surface.Draws.Where(draw => draw.Glyph is not null)
            .Select(draw => draw.Parameters.Colour).ToArray();
        RgbaColor selectedInkRgba = new(selectedInk.R, selectedInk.G, selectedInk.B, byte.MaxValue);
        Assert.That(splitInk, Is.EqualTo(new[] { Tint(highlightedInk), Tint(selectedInkRgba) }),
            "a cut inside one glyph cluster changes ink only across the selected part");

        surface.Draws.Clear();
        using (context.BeginControl(bounds))
            context.DrawTextEditor(geometry, "W!", 1, 2, 0, 0, foreground, selection, bounds, false,
                highlighting, -1, new RgbColor(highlightedInk.R, highlightedInk.G, highlightedInk.B), foreground, 1);

        Assert.That(surface.Draws.Count(draw => draw.Glyph is not null), Is.EqualTo(1),
            "a cut does not split a glyph when both sides use the same ink");

        static Vector4 Tint(RgbaColor colour) => new(colour.R / 255f, colour.G / 255f, colour.B / 255f, colour.A / 255f);
    }

    [Test]
    public void GpuGlyphCommandsKeepTextAlphaInTheirTint()
    {
        using var preparation = new PortableTextPreparation();
        var surface = new RecordingSurface();
        var viewport = new LogicalBounds(0, 0, 100, 32);
        var context = CreateContext(surface, preparation.TextProvider, 1, viewport);
        using (context.BeginControl(viewport))
            context.DrawText("A", "Noto Sans", 20, new RgbaColor(200, 100, 50, 96), viewport);

        RecordedDraw[] glyphs = surface.Draws.Where(draw => draw.Glyph is not null).ToArray();
        Assert.That(glyphs, Is.Not.Empty);
        Assert.That(glyphs.All(draw => draw.Parameters.Colour == new Vector4(200 / 255f, 100 / 255f, 50 / 255f, 96 / 255f)),
            Is.True, "the GPU shader receives the authored text alpha for glyph coverage blending");
    }

    [Test]
    public void TextSpacingKeepsRightAlignmentAndAdvancesVisibleCaretAtPhysicalScale()
    {
        using var preparation = new PortableTextPreparation();
        const double scale = 1.5;
        var bounds = new LogicalBounds(0, 0, 100, 36);
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, scale, bounds);
        var ink = new RgbaColor(255, 255, 255, 255);
        var spacing = new TextSpacing(LetterSpacing: 2);

        using (context.BeginControl(bounds))
            context.DrawText("AA", "Noto Sans", 16, ink, bounds, alignment: TextAlignment.Right);
        float[] unspacedGlyphs = surface.Draws.Where(draw => draw.Glyph is not null)
            .Select(draw => draw.Parameters.Bounds.X).ToArray();

        surface.Draws.Clear();
        using (context.BeginControl(bounds))
            context.DrawText("AA", "Noto Sans", 16, ink, bounds,
                alignment: TextAlignment.Right, spacing: spacing);
        float[] spacedGlyphs = surface.Draws.Where(draw => draw.Glyph is not null)
            .Select(draw => draw.Parameters.Bounds.X).ToArray();

        Assert.That(spacedGlyphs, Has.Length.EqualTo(2));
        Assert.That(spacedGlyphs[0], Is.LessThan(unspacedGlyphs[0]),
            "right alignment moves the first glyph left to make room for physical letter spacing");
        Assert.That(spacedGlyphs[1], Is.EqualTo(unspacedGlyphs[1]),
            "the last glyph stays right aligned after adding spacing");

        surface.Draws.Clear();
        using (context.BeginControl(bounds))
            context.DrawEditableTextLine("AA", 16, ink, bounds, true, "Noto Sans", default,
                ink, 1, spacing);
        float caretX = surface.Draws.Single(draw => draw.Glyph is null).Parameters.Bounds.X;

        surface.Draws.Clear();
        using (context.BeginControl(bounds))
            context.DrawEditableTextLine("AA", 16, ink, bounds, true, "Noto Sans", default,
                ink, 1);
        float unspacedCaretX = surface.Draws.Single(draw => draw.Glyph is null).Parameters.Bounds.X;

        Assert.That(caretX - unspacedCaretX, Is.EqualTo(3),
            "the visible caret advances by two logical spacing pixels at scale 1.5");
    }

    [Test]
    public void HighlightedEditorGlyphKeepsItsAlphaThroughSharedInkSelection()
    {
        using var preparation = new PortableTextPreparation();
        var bounds = new LogicalBounds(0, 0, 80, 30);
        TextEditorGeometry geometry = preparation.PrepareEditor("A", 14, bounds.Width, wrap: false);
        RgbaColor highlightedInk = new(180, 20, 30, 96);
        var highlighting = TextEditorHighlightingSnapshot.FromOwnedSpans(
            [new TextEditorHighlightingSnapshot.Span(0, 1, highlightedInk)]);
        var surface = new RecordingSurface();
        var context = CreateContext(surface, preparation.TextProvider, 1, bounds);

        using (context.BeginControl(bounds))
            context.DrawTextEditor(geometry, "A", 0, 0, 0, 0, new RgbaColor(30, 40, 50, 255),
                new RgbColor(20, 80, 180), bounds, false, highlighting, -1, null,
                new RgbaColor(30, 40, 50, 255), 1);

        RecordedDraw glyph = surface.Draws.Single(draw => draw.Glyph is not null);
        Assert.That(glyph.Parameters.Colour, Is.EqualTo(new Vector4(180 / 255f, 20 / 255f, 30 / 255f, 96 / 255f)),
            "the shared editor ink decision retains highlighting alpha in the GPU glyph command");
    }

    [TestCase(1, 0.4, 0, 17)]
    [TestCase(1.25, 0.4, 1, 21)]
    [TestCase(1.5, 0.1, 0, 26)]
    public void ResolvesIconsToSnappedPhysicalSizeAtTranslatedOrigin(double scale, double origin,
        int expectedOriginPixels, int expectedPixels)
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, scale, new LogicalBounds(-100, -100, 200, 200));
        var icon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(
            "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1'><path d='M0 0H1V1H0Z'/></svg>"));

        using (context.BeginControl(new LogicalBounds(origin, origin, 40, 40)))
            context.DrawImage(icon.Capture(new RgbaColor(10, 20, 30, byte.MaxValue)), new LogicalBounds(0, 0, 17, 17));

        RecordedDraw recorded = surface.Draws.Single();
        GpuDrawParameters draw = recorded.Parameters;
        DecodedRasterImage resolved = recorded.Image ?? throw new AssertionException("The icon was not sent to the surface.");
        Assert.That((resolved.Width, resolved.Height),
            Is.EqualTo((expectedPixels, expectedPixels)));
        Assert.That((draw.Bounds.X, draw.Bounds.Y), Is.EqualTo((expectedOriginPixels, expectedOriginPixels)));
        Assert.That(draw.Bounds.Z, Is.EqualTo(expectedPixels));
        Assert.That(draw.Bounds.W, Is.EqualTo(expectedPixels));
    }

    [Test]
    public void KeepsFullDestinationForPartialClipAndSkipsInvisibleGlyphsAndImages()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, 1, new LogicalBounds(0, 0, 40, 30));
        var image = new DecodedRasterImage(2, 3, new byte[2 * 3 * 4]);

        using (context.BeginControl(new LogicalBounds(0, 0, 40, 30), new LogicalBounds(10, 7, 10, 8)))
        {
            context.DrawImage(image, new LogicalBounds(5, 5, 20, 10));
            context.DrawRoundedBox(new LogicalBounds(11, 8, 4, 4), 0,
                new RgbaColor(20, 40, 60, 255), 0, null, null);
        }

        Assert.That(surface.Draws, Has.Count.EqualTo(2));
        Assert.That(surface.Draws[0].Parameters.Bounds, Is.EqualTo(new Vector4(5, 5, 20, 10)));
        Assert.That(surface.Draws[0].Parameters.Clip, Is.EqualTo(new Vector4(10, 7, 10, 8)));
        Assert.That(surface.Draws[0].Parameters.Viewport, Is.EqualTo(new Vector4(40, 30, 2, 3)));
        Assert.That(surface.Draws[0].Parameters.Shape.Z, Is.EqualTo(2), "the shared image draw uses image sampling mode");
        Assert.That(surface.Draws[1].Glyph, Is.Null);
        Assert.That(surface.Draws[1].Image, Is.Null);
        Assert.That(surface.Draws[1].Parameters.Shape.Z, Is.Zero, "the following box is an untextured draw");
        Assert.That(surface.Draws[1].Parameters.RoundedClip, Is.EqualTo(new Vector4(0, 0, -1, -1)));
        Assert.That(surface.Draws[1].Parameters.Border, Is.EqualTo(Vector4.Zero));

        surface.Draws.Clear();
        using (context.BeginControl(new LogicalBounds(0, 0, 40, 30), new LogicalBounds(0, 0, 10, 10)))
        {
            context.DrawImage(image, new LogicalBounds(20, 2, 5, 5));
            context.DrawText("A", null, 14, new RgbaColor(255, 255, 255, 255), new LogicalBounds(20, 2, 5, 20));
            CapturedIcon icon = new(new ThrowingIconImage(), default);
            context.DrawImage(icon, new LogicalBounds(20, 2, 5, 5));
        }

        Assert.That(surface.Draws, Is.Empty,
            "fully clipped image and glyph work must not reach the surface, where image and glyph uploads begin");

        RoundedBoxContour disjointRoundedBounds =
            RoundedBoxContour.FromUniformRadius(new LogicalBounds(20, 0, 10, 10), 2);
        using (context.BeginControl(new LogicalBounds(0, 0, 40, 30), new LogicalBounds(0, 0, 10, 10),
            disjointRoundedBounds))
            context.DrawImage(image, new LogicalBounds(5, 2, 20, 5));

        Assert.That(surface.Draws, Is.Empty,
            "a destination crossing both clip bounds is invisible when those bounds do not overlap");
    }

    [Test]
    public void PreservesRoundedClipRestoresStateAndPacksAllTenShaderVectors()
    {
        Assert.That(Marshal.SizeOf<GpuDrawParameters>(), Is.EqualTo(10 * 16));
        string[] vectorFields =
        [
            nameof(GpuDrawParameters.Bounds), nameof(GpuDrawParameters.Colour), nameof(GpuDrawParameters.Clip),
            nameof(GpuDrawParameters.RoundedClip), nameof(GpuDrawParameters.ClipTop), nameof(GpuDrawParameters.ClipBottom),
            nameof(GpuDrawParameters.Viewport), nameof(GpuDrawParameters.Shape), nameof(GpuDrawParameters.Border),
            nameof(GpuDrawParameters.BorderBottom)
        ];
        for (int index = 0; index < vectorFields.Length; index++)
            Assert.That(Marshal.OffsetOf<GpuDrawParameters>(vectorFields[index]).ToInt32(), Is.EqualTo(index * 16));

        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, 1, new LogicalBounds(0, 0, 80, 60));
        var controlBounds = new LogicalBounds(0, 0, 80, 60);
        RoundedBoxContour controlClip = RoundedBoxContour.FromUniformRadius(controlBounds, 8);
        RoundedBoxContour nestedClip = new(new LogicalBounds(5, 5, 20, 20),
            new RoundedCornerRadii(3, 2), new RoundedCornerRadii(2, 4),
            new RoundedCornerRadii(5, 3), new RoundedCornerRadii(4, 6));
        var fill = new RgbaColor(12, 34, 56, 64);
        var border = new RgbColor(255, 128, 0);
        var bottom = new RgbColor(0, 200, 50);

        using (context.BeginControl(controlBounds, controlBounds, controlClip))
        {
            using (context.BeginRoundedClip(nestedClip))
                context.DrawRoundedBox(new LogicalBounds(1, 2, 30, 20), 4, fill, 2, border, bottom);
            context.DrawRoundedBox(new LogicalBounds(2, 3, 10, 8), 2, null, 1, null, bottom);
        }

        GpuDrawParameters nested = surface.Draws[0].Parameters;
        Assert.That(nested.Bounds, Is.EqualTo(new Vector4(1, 2, 30, 20)));
        Assert.That(nested.Clip, Is.EqualTo(new Vector4(0, 0, 80, 60)));
        Assert.That(nested.RoundedClip, Is.EqualTo(new Vector4(5, 5, 20, 20)));
        Assert.That(nested.ClipTop, Is.EqualTo(new Vector4(3, 2, 2, 4)));
        Assert.That(nested.ClipBottom, Is.EqualTo(new Vector4(5, 3, 4, 6)));
        Assert.That(nested.Viewport, Is.EqualTo(new Vector4(80, 60, 0, 0)));
        Assert.That(nested.Shape, Is.EqualTo(new Vector4(4, 2, 0, 0)));
        Assert.That(nested.Colour, Is.EqualTo(new Vector4(12 / 255f, 34 / 255f, 56 / 255f, 64 / 255f)));
        Assert.That(nested.Border, Is.EqualTo(new Vector4(1, 128 / 255f, 0, 1)));
        Assert.That(nested.BorderBottom, Is.EqualTo(new Vector4(0, 200 / 255f, 50 / 255f, 1)));

        GpuDrawParameters restored = surface.Draws[1].Parameters;
        Assert.That(restored.RoundedClip, Is.EqualTo(new Vector4(0, 0, 80, 60)));
        Assert.That(restored.Colour, Is.EqualTo(Vector4.Zero), "a missing background stays transparent");
        Assert.That(restored.Border, Is.EqualTo(Vector4.Zero), "a missing border stays transparent");
        Assert.That(restored.BorderBottom, Is.EqualTo(new Vector4(0, 200 / 255f, 50 / 255f, 1)));
    }

    [Test]
    public void FailedControlClipConversionLeavesTheContextAvailable()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, 2, new LogicalBounds(0, 0, 80, 60));
        var bounds = new LogicalBounds(0, 0, 20, 10);
        var oversizedCorner = new RoundedCornerRadii(double.MaxValue, double.MaxValue);
        var invalidAtScale = new RoundedBoxContour(bounds, oversizedCorner, oversizedCorner,
            oversizedCorner, oversizedCorner);

        Assert.Throws<ArgumentOutOfRangeException>(() => context.BeginControl(bounds, bounds, invalidAtScale));

        using (context.BeginControl(bounds))
            context.FillRectangle(new LogicalBounds(0, 0, 5, 5), new RgbColor(20, 30, 40));

        Assert.That(surface.Draws, Has.Count.EqualTo(1),
            "a failed rounded-clip conversion does not leave a control scope active");
        Assert.That(surface.Draws[0].Parameters.Bounds, Is.EqualTo(new Vector4(0, 0, 10, 10)));
    }

    [Test]
    public void ThrowingControlRestoresFlatStateBeforeTheNextSibling()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var surface = new RecordingSurface();
        var context = CreateContext(surface, provider, 1, new LogicalBounds(0, 0, 80, 60));
        var firstBounds = new LogicalBounds(2, 3, 30, 20);
        var firstClip = new LogicalBounds(3, 4, 20, 15);
        RoundedBoxContour outer = RoundedBoxContour.FromUniformRadius(firstBounds, 8);
        RoundedBoxContour inner = RoundedBoxContour.FromUniformRadius(new LogicalBounds(5, 6, 12, 8), 3);
        var failure = new InvalidOperationException("Control replay failed.");

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
        {
            using (context.BeginControl(firstBounds, firstClip, outer))
            {
                using (context.BeginRoundedClip(inner))
                {
                    context.FillRectangle(new LogicalBounds(0, 0, 10, 10), new RgbColor(20, 30, 40));
                    throw failure;
                }
            }
        })!;

        Assert.That(thrown, Is.SameAs(failure));

        Assert.That(surface.Draws, Is.Not.Empty);
        int previousDraws = surface.Draws.Count;
        var siblingBounds = new LogicalBounds(40, 10, 20, 15);
        var siblingClip = new LogicalBounds(42, 12, 8, 8);
        using (context.BeginControl(siblingBounds, siblingClip))
            context.FillRectangle(new LogicalBounds(0, 0, 5, 5), new RgbColor(50, 60, 70));

        Assert.That(surface.Draws, Has.Count.EqualTo(previousDraws + 1));
        Assert.That(surface.Draws[^1].Parameters.Bounds, Is.EqualTo(new Vector4(40, 10, 5, 5)),
            "the sibling uses its own origin after the failed control unwinds");
        Assert.That(surface.Draws[^1].Parameters.Clip, Is.EqualTo(new Vector4(42, 12, 8, 8)),
            "the sibling uses its own rectangular clip");
        Assert.That(surface.Draws[^1].Parameters.RoundedClip, Is.EqualTo(new Vector4(0, 0, -1, -1)),
            "rounded clip state does not leak from the failed control");
    }

    [Test]
    public void ScrolledEditorUploadsOnlyVisibleGlyphsWithRoundedClipRestored()
    {
        using var preparation = new TextPreparation(new HarfBuzzFreeTypeTextProvider());
        var surface = new RecordingSurface();
        var context = CreateContext(surface, (HarfBuzzFreeTypeTextProvider)preparation.TextProvider, 1,
            new LogicalBounds(0, 0, 40, 24));
        string text = new string('A', 48);
        TextEditorGeometry geometry = preparation.PrepareEditor(text, 14, 100, wrap: false);
        var bounds = new LogicalBounds(0, 0, 40, 24);
        RoundedBoxContour clip = RoundedBoxContour.FromUniformRadius(bounds, 6);

        using (context.BeginControl(bounds, bounds, clip))
        {
            context.DrawTextEditor(geometry, text, 0, 0, 60, 0,
                new RgbaColor(240, 240, 240, 255), new RgbColor(20, 80, 180), bounds, false,
                null, 0, null, new RgbaColor(240, 240, 240, 255), 1);
        }

        Assert.That(surface.Draws, Is.Not.Empty, "horizontal scrolling leaves some glyphs in the editor viewport");
        Assert.That(surface.Draws.All(draw => draw.Glyph is not null), Is.True);
        foreach (RecordedDraw draw in surface.Draws)
        {
            GlyphBitmap glyph = draw.Glyph ?? throw new AssertionException("The editor submitted a non-glyph draw.");
            Assert.That(draw.Parameters.Shape.Z, Is.EqualTo(1), "glyph coverage uses glyph sampling mode");
            Assert.That((draw.Parameters.Viewport.Z, draw.Parameters.Viewport.W),
                Is.EqualTo((glyph.Width, glyph.Height)), "the source size matches the glyph bitmap");
            Assert.That(new LogicalBounds(draw.Parameters.Bounds.X, draw.Parameters.Bounds.Y,
                draw.Parameters.Bounds.Z, draw.Parameters.Bounds.W).Intersects(
                    new LogicalBounds(draw.Parameters.Clip.X, draw.Parameters.Clip.Y,
                        draw.Parameters.Clip.Z, draw.Parameters.Clip.W)), Is.True,
                "the scrolled editor submits only glyphs that intersect its physical clip");
        }
        Assert.That(surface.Draws.All(draw => draw.Parameters.RoundedClip == new Vector4(0, 0, 40, 24)), Is.True,
            "visible glyphs retain the editor's rounded control clip");
        GlyphBitmap firstMask = surface.Draws[0].Glyph!;
        Assert.That(surface.Draws.Count(draw => ReferenceEquals(draw.Glyph, firstMask)), Is.GreaterThan(1),
            "repeated letters share the text provider's actual glyph mask instance");
    }

    [Test]
    public void FrameGlyphResourcesReuseMaskReferencesAndReleaseAtFrameEnd()
    {
        byte[] coverage = [0x80];
        var firstMask = new GlyphBitmap(1, 1, 0, 0, coverage);
        var equalButDistinctMask = new GlyphBitmap(1, 1, 0, 0, coverage);
        Assert.That(equalButDistinctMask, Is.EqualTo(firstMask));
        Assert.That(equalButDistinctMask, Is.Not.SameAs(firstMask));

        int nextResource = 0;
        var released = new List<int>();
        using var resources = new FrameResourceCache<GlyphBitmap, int>(_ => ++nextResource, released.Add);

        int firstResource = resources.GetOrCreate(firstMask);
        Assert.That(resources.GetOrCreate(firstMask), Is.EqualTo(firstResource),
            "the same mask object reuses its frame resource");
        int distinctResource = resources.GetOrCreate(equalButDistinctMask);
        Assert.That(distinctResource, Is.Not.EqualTo(firstResource),
            "a distinct mask object gets its own frame resource even when its fields compare equal");

        resources.Clear();
        Assert.That(released, Is.EquivalentTo(new[] { firstResource, distinctResource }),
            "frame completion releases every resource exactly once");

        int nextFrameResource = resources.GetOrCreate(firstMask);
        Assert.That(nextFrameResource, Is.Not.EqualTo(firstResource),
            "the next frame creates a fresh native resource for the same mask");
        resources.Clear();
        Assert.That(released, Is.EquivalentTo(new[] { firstResource, distinctResource, nextFrameResource }));
    }

    [Test]
    public void FrameRasterImageResourcesReuseHitsAtCapacityAndReleaseOnce()
    {
        int nextResource = 0;
        var released = new List<int>();
        using var resources = new FrameRasterImageResourceCache<int>(_ => ++nextResource, released.Add);

        var images = Enumerable.Range(0, FrameRasterImageResourceCache<int>.MaximumImageCount)
            .Select(_ => new DecodedRasterImage(1, 1, new byte[4]))
            .ToArray();
        var admittedResources = new int[images.Length];
        for (int index = 0; index < images.Length; index++)
        {
            admittedResources[index] = resources.GetOrCreate(images[index], out bool admittedTemporary);
            Assert.That(admittedTemporary, Is.False);
        }

        int repeatedResource = resources.GetOrCreate(images[0], out bool repeatedTemporary);
        Assert.That(repeatedTemporary, Is.False);
        Assert.That(repeatedResource, Is.EqualTo(admittedResources[0]), "a cached hit still works when full");
        Assert.That(nextResource, Is.EqualTo(images.Length), "a hit does not create another native resource");

        var bypassedImage = new DecodedRasterImage(1, 1, new byte[4]);
        int temporaryResource = resources.GetOrCreate(bypassedImage, out bool temporary);
        Assert.That(temporary, Is.True);
        resources.ReleaseTemporary(temporaryResource);
        Assert.That(released, Is.EqualTo(new[] { temporaryResource }), "an image over the entry limit is released after its draw");

        resources.Clear();
        Assert.That(released, Is.EquivalentTo(admittedResources.Append(temporaryResource)),
            "frame cleanup releases every cached resource once, along with the bypassed temporary");

        int nextFrameResource = resources.GetOrCreate(images[0], out bool nextFrameTemporary);
        Assert.That(nextFrameTemporary, Is.False);
        Assert.That(nextFrameResource, Is.Not.EqualTo(admittedResources[0]), "the next frame creates a fresh resource");
        resources.Clear();
        Assert.That(released.Count(resource => resource == nextFrameResource), Is.EqualTo(1));
    }

    [Test]
    public void FrameRasterImageResourcesBypassImagesPastThePixelByteLimit()
    {
        int nextResource = 0;
        var released = new List<int>();
        using var resources = new FrameRasterImageResourceCache<int>(_ => ++nextResource, released.Add);
        var maximumImage = new DecodedRasterImage(1024, 1024, new byte[4 * 1024 * 1024]);
        var overLimitImage = new DecodedRasterImage(1, 1, new byte[4]);

        _ = resources.GetOrCreate(maximumImage, out bool maximumTemporary);
        Assert.That(maximumTemporary, Is.False);
        int temporaryResource = resources.GetOrCreate(overLimitImage, out bool temporary);
        Assert.That(temporary, Is.True);
        resources.ReleaseTemporary(temporaryResource);
        Assert.That(released, Is.EqualTo(new[] { temporaryResource }));

        resources.Clear();
        _ = resources.GetOrCreate(maximumImage, out bool nextFrameTemporary);
        Assert.That(nextFrameTemporary, Is.False, "clearing the frame resets its full 4 MiB pixel budget");

        using var borrowedResources = new FrameRasterImageResourceCache<int>(_ => ++nextResource);
        _ = borrowedResources.GetOrCreate(maximumImage, out bool borrowedImageTemporary);
        Assert.That(borrowedImageTemporary, Is.False, "borrowed resources can use the same frame byte budget without a release callback");
    }

    [Test]
    public void GpuSessionSharesMasksAcrossContextsAndDraws()
    {
        var surface = new RecordingSurface();
        using var session = new GpuRenderSession("test GPU renderer", surface);
        var contentBounds = new LogicalBounds(0, 0, 400, 30);
        var chrome = new UiFrameSnapshot(UiNativeTargetKind.Win32, "A", true, false, 0, 0, 0, 20);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(contentBounds, 1), 400, 50, Frame: chrome);

        session.Draw(new TextFrame(), null, geometry, null);
        session.Draw(new TextFrame(), null, geometry, null);

        GlyphBitmap[] glyphs = surface.Draws.Select(draw => draw.Glyph).OfType<GlyphBitmap>().ToArray();
        Assert.That(glyphs, Has.Length.EqualTo(4), "each frame draws one title glyph and one content glyph");
        Assert.That(glyphs[1], Is.SameAs(glyphs[0]),
            "title and content reuse the frame's glyph mask instance");
        Assert.That(glyphs[3], Is.SameAs(glyphs[2]),
            "title and content share the next frame's glyph mask instance");
        Assert.That(glyphs[2], Is.SameAs(glyphs[0]),
            "the session reuses the same mask instance on the next draw");
        Assert.That(GetSessionGlyphMasks(session), Is.Not.Null,
            "the session retains the shared mask table between draws");
    }

    [Test]
    public void GpuSessionReusesMaskAcrossColourChangesAndSeparatesFaceSizeAndItalic()
    {
        var surface = new RecordingSurface();
        using var session = new GpuRenderSession("test GPU renderer", surface);
        IReadOnlyList<string> families = session.GetSupportedTextEditorFontFamilies();
        var viewport = new LogicalBounds(0, 0, 500, 100);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 500, 100);
        var initial = new GlyphBatchFrame([("A", families[0], 18d, false, new RgbaColor(220, 30, 40, 255))]);

        Assert.That(session.Draw(initial, null, geometry, null), Is.True);
        GlyphMasks masks = GetSessionGlyphMasks(session)!;
        int initialCount = masks.Count;
        long initialBytes = CoverageBytes(masks);
        TestContext.Out.WriteLine($"GPU warm glyph masks include {initialCount} entries and {initialBytes} coverage bytes.");
        Assert.That(initialCount, Is.EqualTo(1));
        Assert.That(initialBytes, Is.GreaterThan(0));

        Assert.That(session.Draw(new GlyphBatchFrame([("A", families[0], 18d, false,
            new RgbaColor(20, 80, 210, 255))]), null, geometry, null), Is.True);
        Assert.That(GetSessionGlyphMasks(session), Is.SameAs(masks), "a colour change keeps the session table");
        Assert.That(masks.Count, Is.EqualTo(initialCount), "foreground colour does not change the mask key");
        Assert.That(surface.Draws[0].Glyph, Is.SameAs(surface.Draws[1].Glyph),
            "a colour change reuses the same coverage mask");
        Assert.That(surface.Draws[0].Parameters.Colour, Is.Not.EqualTo(surface.Draws[1].Parameters.Colour),
            "the GPU draw still receives the changed foreground colour");

        Assert.That(session.Draw(new GlyphBatchFrame([
            ("A", families[1], 18d, false, new RgbaColor(20, 80, 210, 255)),
            ("A", families[0], 22d, false, new RgbaColor(20, 80, 210, 255)),
            ("A", families[0], 18d, true, new RgbaColor(20, 80, 210, 255))]), null, geometry, null), Is.True);
        Assert.That(masks.Count, Is.EqualTo(initialCount + 3), "face, physical size and italic keep distinct masks");
        Assert.That(CoverageBytes(masks), Is.GreaterThan(initialBytes));
    }

    [Test]
    public void GpuSessionDropsWholeGlyphTableAfterLargeAndFailedDraws()
    {
        var surface = new RecordingSurface();
        using var session = new GpuRenderSession("test GPU renderer", surface);
        var viewport = new LogicalBounds(0, 0, 600, 600);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 600, 600);
        var warmDraw = new GlyphBatchFrame([("A", "Noto Sans", 16d, false,
            new RgbaColor(255, 255, 255, 255))]);
        var overBudgetDraw = new GlyphBatchFrame([("ABCDEFGHIJKLMNOPQRSTUVWXYZ", "Noto Sans", 240d, false,
            new RgbaColor(255, 255, 255, 255))]);

        Assert.That(session.Draw(warmDraw, null, geometry, null), Is.True);
        GlyphMasks masks = GetSessionGlyphMasks(session)!;
        Assert.That(session.Draw(overBudgetDraw, null, geometry, null), Is.True);
        Assert.That(masks.Count, Is.GreaterThan(1));
        long coverageBytes = CoverageBytes(masks);
        TestContext.Out.WriteLine($"GPU oversized draw used {masks.Count} entries and {coverageBytes} coverage bytes.");
        Assert.That(coverageBytes, Is.GreaterThan(256 * 1024));
        Assert.That(GetSessionGlyphMasks(session), Is.Null,
            "an over-budget draw drops the table and its backing capacity");

        Assert.That(session.Draw(warmDraw, null, geometry, null), Is.True);
        Assert.That(GetSessionGlyphMasks(session), Is.Not.Null, "the next draw starts a fresh retained table");
        var replayFailure = new InvalidOperationException("Large replay failed.");
        var failedLargeDraw = new GlyphBatchFrame(overBudgetDraw.Glyphs) { Failure = replayFailure };
        Assert.That(Assert.Throws<InvalidOperationException>(() =>
            session.Draw(failedLargeDraw, null, geometry, null)), Is.SameAs(replayFailure));
        Assert.That(GetSessionGlyphMasks(session), Is.Null,
            "an over-budget replay drops the table after aborting the draw");
        Assert.That(session.Draw(warmDraw, null, geometry, null), Is.True,
            "a fresh draw succeeds after the over-budget replay abort");
        Assert.That(GetSessionGlyphMasks(session), Is.Not.Null,
            "the retry retains its new small mask table");
    }

    [Test]
    public void PreparedTextAlignmentKeepsEachUnequalLineAtItsOwnBaseline()
    {
        using var preparation = new PortableTextPreparation();
        const double scale = 1.25;
        var bounds = new LogicalBounds(10, 20, 160, 100);
        PreparedTextLayout longLine = preparation.Prepare("AAAA", "JetBrains Mono", 16, bounds.Width);
        double longLineAdvance = longLine.Lines.Single().Glyphs.Sum(glyph => glyph.XAdvance);
        PreparedTextLayout layout = preparation.Prepare("A\nAAAA", "JetBrains Mono", 16, longLineAdvance + 1);
        Assert.That(layout.Lines, Has.Count.EqualTo(2));

        RecordedDraw[] DrawAligned(TextAlignment alignment)
        {
            var surface = new RecordingSurface();
            var context = CreateContext(surface, preparation.TextProvider, scale,
                new LogicalBounds(0, 0, 220, 150));
            using (context.BeginControl(new LogicalBounds(0, 0, 220, 150)))
                context.DrawPreparedText(layout, new RgbaColor(255, 255, 255, 255), bounds, alignment);

            RecordedDraw[] draws = surface.Draws.ToArray();
            Assert.That(draws, Has.Length.EqualTo(5));
            return draws;
        }

        RecordedDraw[] left = DrawAligned(TextAlignment.Left);
        RecordedDraw[] centre = DrawAligned(TextAlignment.Center);
        RecordedDraw[] right = DrawAligned(TextAlignment.Right);

        foreach ((int lineIndex, int firstGlyphIndex) in new[] { (0, 0), (1, 1) })
        {
            double spareWidth = bounds.Width * scale -
                layout.Lines[lineIndex].Glyphs.Sum(glyph => glyph.XAdvance) * scale;
            double leftX = left[firstGlyphIndex].Parameters.Bounds.X;
            double centreX = centre[firstGlyphIndex].Parameters.Bounds.X;
            double rightX = right[firstGlyphIndex].Parameters.Bounds.X;
            Assert.That(centreX - leftX, Is.EqualTo(spareWidth / 2).Within(1),
                $"line {lineIndex} centres from its own advance");
            Assert.That(rightX - leftX, Is.EqualTo(spareWidth).Within(1),
                $"line {lineIndex} aligns from its own advance");
        }

        double leftBaselineDelta = left[1].Parameters.Bounds.Y - left[0].Parameters.Bounds.Y;
        double expectedBaselineDelta = (layout.Lines[1].Baseline - layout.Lines[0].Baseline) * scale;
        Assert.That(leftBaselineDelta, Is.EqualTo(expectedBaselineDelta).Within(1),
            "the repeated A uses each prepared line baseline independently");
        for (int glyphIndex = 0; glyphIndex < left.Length; glyphIndex++)
        {
            Assert.That(centre[glyphIndex].Parameters.Bounds.Y, Is.EqualTo(left[glyphIndex].Parameters.Bounds.Y));
            Assert.That(right[glyphIndex].Parameters.Bounds.Y, Is.EqualTo(left[glyphIndex].Parameters.Bounds.Y));
        }
    }

    [Test]
    public void ResizeThroughZeroSkipsTheEmptyPassAndRestoresFreshGpuGeometry()
    {
        var surface = new RecordingSurface();
        using var session = new GpuRenderSession("test GPU renderer", surface);
        UiGeometrySnapshot firstGeometry = new(new WindowGeometry(new LogicalBounds(0, 0, 80, 30), 1), 80, 30);
        UiGeometrySnapshot zeroGeometry = new(new WindowGeometry(new LogicalBounds(0, 0, 0, 0), 1.5), 0, 0);
        UiGeometrySnapshot restoredGeometry = new(new WindowGeometry(new LogicalBounds(0, 0, 100, 36), 1.25), 125, 45);

        session.Draw(new TextFrame(), null, firstGeometry, null);
        session.Draw(new TextFrame(), null, zeroGeometry, null);
        int drawsBeforeRestore = surface.Draws.Count;
        session.Draw(new TextFrame(), null, restoredGeometry, null);

        Assert.That(surface.Resizes, Is.EqualTo(new[] { (80, 30), (125, 45) }),
            "zero-size geometry skips the surface resize and a later positive size is applied");
        Assert.That(surface.BeginDrawCount, Is.EqualTo(2), "zero-size geometry does not begin a draw pass");
        Assert.That(surface.PresentCount, Is.EqualTo(2));
        Assert.That(surface.Draws.Count, Is.GreaterThan(drawsBeforeRestore));
        Assert.That(surface.Draws[^1].Parameters.Viewport.X, Is.EqualTo(125));
        Assert.That(surface.Draws[^1].Parameters.Viewport.Y, Is.EqualTo(45));
        Assert.That(surface.Draws[^1].Parameters.Clip, Is.EqualTo(new Vector4(0, 0, 125, 45)),
            "the restored draw uses the new viewport clip rather than geometry from before zero size");
    }

    [Test]
    public void ReplayAndAbortFailuresAreBothRetainedWithoutPresentingAndRetireOnce()
    {
        var surfaceFailure = new InvalidOperationException("Abort failed.");
        var surface = new RecordingSurface { AbortFailure = surfaceFailure };
        using var session = new GpuRenderSession("test GPU renderer", surface);
        var replayFailure = new InvalidOperationException("Replay failed.");
        var viewport = new LogicalBounds(0, 0, 80, 30);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 80, 30);

        AggregateException thrown = Assert.Throws<AggregateException>(() =>
            session.Draw(new ThrowingFrame(replayFailure), null, geometry, null))!;

        Assert.That(thrown.InnerExceptions, Is.EqualTo(new Exception[] { replayFailure, surfaceFailure }));
        Assert.That(thrown.InnerExceptions[0], Is.SameAs(replayFailure));
        Assert.That(thrown.InnerExceptions[1], Is.SameAs(surfaceFailure));
        Assert.That(surface.PresentCount, Is.Zero);
        Assert.That(surface.AbortDrawCount, Is.EqualTo(1));

        _ = session.Retire();
        Assert.That(surface.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public void OpenGlScreenshotFailureDoesNotSkipPresentationAndFatalErrorsPropagate()
    {
        Assert.That(OpenGLSurface.GetScreenshotByteLength(4096, 4096), Is.EqualTo(64 * 1024 * 1024));

        int presentCount = 0;
        (TestingSurfacePixels? Pixels, Exception? Error) failedCapture = OpenGLSurface.CaptureAndPresent(
            () =>
            {
                OpenGLSurface.GetScreenshotByteLength(4097, 4097);
                throw new AssertionException("An oversized screenshot passed validation.");
            },
            () => presentCount++);

        Assert.That(presentCount, Is.EqualTo(1), "an oversized capture still presents its valid frame");
        Assert.That(failedCapture.Error, Is.TypeOf<InvalidOperationException>());

        var expectedPixels = new TestingSurfacePixels(1, 1, "bgra8-premultiplied", new byte[4], false);
        bool swapCompleted = false;
        (TestingSurfacePixels? Pixels, Exception? Error) successfulCapture = OpenGLSurface.CaptureAndPresent(
            () => expectedPixels,
            () => swapCompleted = true);
        Assert.That(successfulCapture.Pixels, Is.SameAs(expectedPixels));
        Assert.That(swapCompleted, Is.True, "successful pixels return only after presentation");

        var fatalReadbackError = new OpenGLSurface.FatalOpenGLReadbackException("native readback failure");
        Assert.Throws<OpenGLSurface.FatalOpenGLReadbackException>(() => OpenGLSurface.CaptureAndPresent(
            () => throw fatalReadbackError,
            () => presentCount++));
        Assert.That(presentCount, Is.EqualTo(1), "fatal native errors propagate without presentation");

        var swapFailure = new InvalidOperationException("swap failed");
        Assert.Throws<InvalidOperationException>(() => OpenGLSurface.CaptureAndPresent(
            static () => new TestingSurfacePixels(1, 1, "bgra8-premultiplied", new byte[4], false),
            () => throw swapFailure));
    }

    [Test]
    public void FrameResourceCacheReusesBorrowedSourceAndCreatesItAgainAfterClear()
    {
        var glyph = new GlyphBitmap(1, 1, 0, 0, [0x80]);
        int createCount = 0;
        var addresses = new FrameResourceCache<GlyphBitmap, ulong>(_ => (ulong)++createCount);

        ulong firstAddress = addresses.GetOrCreate(glyph);
        Assert.That(addresses.GetOrCreate(glyph), Is.EqualTo(firstAddress),
            "repeated draws of one glyph reuse its upload address within the frame");
        Assert.That(createCount, Is.EqualTo(1));

        addresses.Clear();

        addresses.GetOrCreate(glyph);
        Assert.That(createCount, Is.EqualTo(2),
            "clearing the frame cache makes the next frame create a fresh upload");
    }

    private static GpuDrawingContext CreateContext(RecordingSurface surface, HarfBuzzFreeTypeTextProvider provider,
        double scale, LogicalBounds viewport) => new(surface, provider, scale, 0, 0, viewport,
            checked((int)Math.Round(viewport.Width * scale)), checked((int)Math.Round(viewport.Height * scale)));

    private static GlyphMasks? GetSessionGlyphMasks(GpuRenderSession session) =>
        (GlyphMasks?)typeof(GpuRenderSession).GetField(
            "_glyphMasks", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(session);

    private static long CoverageBytes(GlyphMasks glyphMasks) =>
        glyphMasks.Values.Sum(bitmap => (long)bitmap.Coverage.Length);

    private sealed class RecordingSurface : IGpuSurface
    {
        internal List<RecordedDraw> Draws { get; } = [];
        internal List<LayerDraw> LayerDraws { get; } = [];
        internal List<(int Width, int Height)> Layers { get; } = [];
        internal List<(int X, int Y)> CopyCalls { get; } = [];
        internal List<(int Width, int Height)> Resizes { get; } = [];
        internal bool RequiresWindowRetention { get; init; }
        internal Exception? DisposeFailure { get; init; }
        internal Exception? AbortFailure { get; init; }
        internal int BeginDrawCount { get; private set; }
        internal int PresentCount { get; private set; }
        internal int AbortDrawCount { get; private set; }
        internal int DisposeCount { get; private set; }
        private IGpuLayer? _target;

        bool IGpuSurface.RequiresWindowRetention => RequiresWindowRetention;
        public void Resize(int width, int height) => Resizes.Add((width, height));
        public void BeginDraw() => BeginDrawCount++;
        public void EndDrawAndPresent() => PresentCount++;
        public void AbortDraw(Exception replayFailure)
        {
            AbortDrawCount++;
            if (AbortFailure is not null) throw AbortFailure;
        }
        public void Draw(in GpuDrawParameters draw, GlyphBitmap? glyph, DecodedRasterImage? image) =>
            Draws.Add(new RecordedDraw(draw, glyph, image));
        public IGpuLayer CreateLayer(int width, int height)
        {
            var layer = new RecordedLayer(width, height);
            Layers.Add((width, height));
            return layer;
        }
        public void SetTarget(IGpuLayer? target, bool clear) => _target = target;
        public void CopyTarget(IGpuLayer destination, int x, int y) => CopyCalls.Add((x, y));
        public void DrawLayer(in GpuLayerPass pass, IGpuLayer source, IGpuLayer? original = null,
            IGpuLayer? backdrop = null, ReadOnlyMemory<byte>? coverageMask = null) =>
            LayerDraws.Add(new LayerDraw(pass, _target, source, original, backdrop, coverageMask));
        public void Dispose()
        {
            DisposeCount++;
            if (DisposeFailure is not null) throw DisposeFailure;
        }
    }

    private sealed class ThrowingFrame(Exception failure) : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            using IDisposable scope = context.BeginControl(viewport);
            context.DrawText("AAA", null, 14, new RgbaColor(255, 255, 255, 255), viewport);
            throw failure;
        }
        public void Dispose() { }
    }

    private sealed class TextFrame : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            using IDisposable scope = context.BeginControl(viewport);
            context.DrawText("A", null, 16, new RgbaColor(255, 255, 255, 255), viewport);
        }

        public void Dispose() { }
    }

    private sealed class GlyphBatchFrame(
        (string Text, string Family, double Size, bool Italic, RgbaColor Colour)[] glyphs) : ICapturedDrawingFrame
    {
        internal (string Text, string Family, double Size, bool Italic, RgbaColor Colour)[] Glyphs { get; } = glyphs;
        internal Exception? Failure { get; init; }

        public void Draw(IControlDrawingContext drawing, LogicalBounds viewport)
        {
            using IDisposable scope = drawing.BeginControl(viewport);
            foreach (var (text, family, size, italic, colour) in Glyphs)
            {
                var bounds = new LogicalBounds(viewport.X, viewport.Y, viewport.Width, Math.Max(size * 1.5, 24));
                if (italic)
                    drawing.DrawItalicText(text, family, size, colour, bounds);
                else
                    drawing.DrawText(text, family, size, colour, bounds);
            }

            if (Failure is not null)
                throw Failure;
        }

        public void Dispose() { }
    }

    private sealed class ThrowingIconImage : IconImage
    {
        internal override double AspectRatio => 1;

        internal override DecodedRasterImage Resolve(int pixelWidth, int pixelHeight,
            RgbaColor foreground, bool tintWithCurrentColor) =>
            throw new AssertionException("A clipped icon must not be resolved.");
    }

    private readonly record struct RecordedDraw(GpuDrawParameters Parameters, GlyphBitmap? Glyph,
        DecodedRasterImage? Image);

    private sealed record RecordedLayer(int Width, int Height) : IGpuLayer;
    private readonly record struct LayerDraw(GpuLayerPass Pass, IGpuLayer? Target, IGpuLayer Source,
        IGpuLayer? Original, IGpuLayer? Backdrop, ReadOnlyMemory<byte>? CoverageMask);
}
