using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting.Win32;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Proofs.Win32;
using Gubb.Styling;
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
}
