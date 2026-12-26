using Gubb.Controls;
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
}
