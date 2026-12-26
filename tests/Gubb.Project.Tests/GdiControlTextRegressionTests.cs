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
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GdiControlTextRegressionTests
{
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
        var white = new RgbColor(245, 245, 245);
        var red = new RgbColor(230, 20, 20);
        var green = new RgbColor(20, 210, 40);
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
        var inlinePalette = new[] { red, new RgbColor(20, 20, 230), green };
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
    public void GdiTextEditorSplitsPreparedJoinedGlyphInkForForwardAndReversedSelection()
    {
        const string text = "W!";
        const uint background = 0x00102030;
        var ordinaryInk = new RgbColor(245, 245, 245);
        var selectedInk = new RgbColor(30, 210, 70);
        var caretInk = new RgbColor(240, 30, 180);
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
        double splitLogicalX = 8 + line.Positions[1];

        uint[] ordinary = RenderSelection(0, 0);
        uint[] selected = RenderSelection(0, text.Length);
        uint[] forward = RenderSelection(1, 2);
        uint[] reversed = RenderSelection(2, 1);

        Assert.That(reversed, Is.EqualTo(forward), "Reversing the same selection must keep the painted split unchanged.");
        Assert.That(forward, Is.Not.EqualTo(ordinary), "The selected half must use selected ink.");
        Assert.That(forward, Is.Not.EqualTo(selected), "The unselected half must keep ordinary ink.");
        Assert.That(ordinary, Does.Contain(ToPixel(ordinaryInk)), "The ordinary reference must contain actual glyph ink.");
        Assert.That(selected, Does.Contain(ToPixel(selectedInk)), "The selected reference must contain actual glyph ink.");

        uint[] expected = ordinary.ToArray();
        for (int y = 0; y < surface.Height; y++)
        for (int x = (int)Math.Ceiling(splitLogicalX); x < surface.Width; x++)
        {
            int index = y * surface.Width + x;
            expected[index] = selected[index];
        }

        Assert.That(forward, Is.EqualTo(expected), "Only the selected half of the prepared joined glyph changes ink.");
        Assert.That(forward, Does.Not.Contain(ToPixel(caretInk)), "The unfocused editor must not paint a caret.");

        uint[] RenderSelection(int anchor, int caret)
        {
            surface.FillPixels(0, 0, surface.Width, surface.Height, background);
            using var renderer = new GdiRenderSession(0);
            using var context = new GdiDrawingContext(surface.DeviceContext, 96,
                new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height }, families, renderer, provider);
            using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height)))
                context.DrawTextEditor(geometry, text, anchor, caret, 0, 0, ordinaryInk,
                    new RgbColor(16, 32, 48), new LogicalBounds(8, 8, 72, 36), hasFocus: false,
                    highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: selectedInk,
                    caretColour: caretInk, caretWidth: 1);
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
        TextContentMeasurer recordingMeasure = (text, family, size, wrap, weight, _, _) =>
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
