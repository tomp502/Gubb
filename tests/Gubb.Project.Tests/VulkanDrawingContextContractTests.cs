using System.Numerics;
using System.Reflection;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting.Win32;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Proofs.Win32;
using Gubb.Rendering.Vulkan;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class VulkanDrawingContextContractTests
{
    [Test]
    public void PortableTextPreparationSelectsCanonicalFamilyAndProbesBold()
    {
        using var preparation = new PortableTextPreparation();

        Assert.That(preparation.GetSupportedTextEditorFontFamilies(), Does.Contain("JetBrains Mono"));
        Assert.That(preparation.TryPrepareTextEditorFontFamily("The Vulkan renderer", "jetbrains mono", 16,
            FontWeight.Normal, needsBold: true, out string? canonicalFamily, out string? error), Is.True);
        Assert.That(canonicalFamily, Is.EqualTo("JetBrains Mono"));
        Assert.That(error, Is.Null);

        Assert.That(preparation.TryPrepareTextEditorFontFamily("The Vulkan renderer", "Missing Family", 16,
            FontWeight.Normal, needsBold: false, out canonicalFamily, out error), Is.False);
        Assert.That(canonicalFamily, Is.Null);
        Assert.That(error, Is.EqualTo(
            "The Vulkan renderer does not report 'Missing Family' as an available text family."));
    }

    [Test]
    public void BundledNotoSansReportsTextBoxPreparedClusters()
    {
        using var preparation = new PortableTextPreparation();
        var geometry = preparation.PrepareTextBox("fi", "Noto Sans", 32, false);
        var line = geometry.Lines[0];

        TestContext.WriteLine($"Glyph indices: {string.Join(", ", line.Glyphs.Select(glyph => glyph.Index))}");
        TestContext.WriteLine($"Source clusters: {string.Join(", ", line.Glyphs.Select(glyph => glyph.SourceCluster))}");
        TestContext.WriteLine($"Boundaries: {string.Join(", ", line.Boundaries)}");
        TestContext.WriteLine($"Positions: {string.Join(", ", line.Positions)}");

        Assert.That(line.Boundaries, Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That(line.Positions.Zip(line.Positions.Skip(1), (left, right) => right > left),
            Is.All.True);

        bool middleBoundaryInsideCluster = line.Glyphs.Select(glyph => glyph.SourceCluster).Distinct().Count() == 1 &&
            line.Positions[0] < line.Positions[1] && line.Positions[1] < line.Positions[2];
        TestContext.WriteLine($"Middle boundary is inside a SourceCluster group: {middleBoundaryInsideCluster}");
        Assert.That(middleBoundaryInsideCluster, Is.True,
            "The bundled Noto Sans fixture must keep fi as one glyph with an interior logical selection boundary.");
    }

    [Test]
    public void BundledLigatureSelectionCutsCropAdjacentVulkanGlyphBands()
    {
        using var preparation = new PortableTextPreparation();
        TextEditorLineGeometry line = preparation.PrepareTextBox("fi", "Noto Sans", 32, false).Lines[0];
        Assert.That(line.Glyphs.Select(glyph => glyph.SourceCluster).Distinct().Count(), Is.EqualTo(1));

        (double? Left, double? Right) Cuts(int selectionStart, int selectionEnd)
        {
            line.GetSelectionInkCuts(0, selectionStart, selectionEnd,
                out int nextGlyphIndex, out double? left, out double? right);
            Assert.That(nextGlyphIndex, Is.EqualTo(line.Glyphs.Count));
            return (left, right);
        }

        Assert.That(Cuts(0, 0), Is.EqualTo(((double?)null, (double?)null)),
            "An empty selection has no glyph cuts.");
        Assert.That(Cuts(0, 1), Is.EqualTo(((double?)null, (double?)line.Positions[1])),
            "Selecting the first character cuts the ligature at its real interior boundary.");
        Assert.That(Cuts(1, 2), Is.EqualTo(((double?)line.Positions[1], (double?)null)),
            "Selecting the last character uses the same boundary from the other side.");
        Assert.That(Cuts(0, 2), Is.EqualTo(((double?)null, (double?)null)),
            "The full ligature needs no split.");

        TextEditorLineGeometry separateLetters = preparation.PrepareTextBox("a b", "Noto Sans", 32, false).Lines[0];
        Assert.That(separateLetters.Glyphs.Select(glyph => glyph.SourceCluster).Distinct().Count(), Is.EqualTo(3));
        for (int glyphIndex = 0; glyphIndex < separateLetters.Glyphs.Count; glyphIndex++)
        {
            int clusterStart = separateLetters.Glyphs[glyphIndex].SourceCluster;
            int clusterEnd = glyphIndex + 1 < separateLetters.Glyphs.Count
                ? separateLetters.Glyphs[glyphIndex + 1].SourceCluster : separateLetters.End;
            separateLetters.GetSelectionInkCuts(glyphIndex, clusterStart, clusterEnd,
                out _, out double? leftCut, out double? rightCut);
            Assert.That((leftCut, rightCut), Is.EqualTo(((double?)null, (double?)null)),
                "A boundary between separate letters does not cut either glyph.");
        }

        TextEditorLineGeometry composedAccent = preparation.PrepareTextBox(
            "e\u0301", "Noto Sans", 32, false).Lines[0];
        Assert.That(composedAccent.Boundaries, Is.EqualTo(new[] { 0, 2 }),
            "The combining mark remains in the same grapheme as its base letter.");
        Assert.That(composedAccent.Glyphs.Select(glyph => glyph.SourceCluster).Distinct().Count(), Is.EqualTo(1));
        composedAccent.GetSelectionInkCuts(0, 0, 2, out _, out double? accentLeft, out double? accentRight);
        Assert.That((accentLeft, accentRight), Is.EqualTo(((double?)null, (double?)null)));

        const float scale = 1.5f;
        const float areaX = 80;
        const float scrollX = 2;
        float textOriginX = areaX - scrollX * scale;
        float cutX = textOriginX + (float)line.Positions[1] * scale;
        float textEndX = textOriginX + (float)line.Positions[2] * scale;
        var originalBounds = new PixelBounds(textOriginX - 2, 20, textEndX - textOriginX + 4, 18);
        var originalUv = new Vector4(0.2f, 0.3f, 0.4f, 0.5f);

        Assert.That(cutX, Is.GreaterThan(originalBounds.X));
        Assert.That(cutX, Is.LessThan(originalBounds.X + originalBounds.Width));
        Assert.That(VulkanPaintResources.TryCropGlyphBand(originalBounds, originalUv,
            originalBounds.X, cutX, out PixelBounds unselectedBand, out Vector4 unselectedUv), Is.True);
        Assert.That(VulkanPaintResources.TryCropGlyphBand(originalBounds, originalUv,
            cutX, originalBounds.X + originalBounds.Width, out PixelBounds selectedBand, out Vector4 selectedUv), Is.True);
        Assert.That(unselectedBand.X, Is.EqualTo(originalBounds.X));
        Assert.That(unselectedBand.Width + selectedBand.Width, Is.EqualTo(originalBounds.Width));
        Assert.That(selectedBand.X, Is.EqualTo(unselectedBand.X + unselectedBand.Width));
        Assert.That(unselectedUv.X, Is.EqualTo(originalUv.X));
        Assert.That(unselectedUv.Z + selectedUv.Z, Is.EqualTo(originalUv.Z).Within(0.000001f));
        Assert.That(selectedUv.X, Is.EqualTo(unselectedUv.X + unselectedUv.Z).Within(0.000001f));
        Assert.That((unselectedBand.Y, unselectedBand.Height, unselectedUv.Y, unselectedUv.W),
            Is.EqualTo((originalBounds.Y, originalBounds.Height, originalUv.Y, originalUv.W)));
        Assert.That((selectedBand.Y, selectedBand.Height, selectedUv.Y, selectedUv.W),
            Is.EqualTo((originalBounds.Y, originalBounds.Height, originalUv.Y, originalUv.W)));

        float originalRight = originalBounds.X + originalBounds.Width;
        Assert.That(VulkanPaintResources.TryCropGlyphBand(originalBounds, originalUv,
            originalBounds.X - 3, cutX, out PixelBounds clippedLeft, out Vector4 clippedLeftUv), Is.True,
            "A band extending past the left glyph overhang is clipped to the glyph.");
        Assert.That((clippedLeft.X, clippedLeft.Width, clippedLeftUv.X, clippedLeftUv.Z),
            Is.EqualTo((originalBounds.X, unselectedBand.Width, originalUv.X, unselectedUv.Z)));
        Assert.That(VulkanPaintResources.TryCropGlyphBand(originalBounds, originalUv,
            cutX, originalRight + 3, out PixelBounds clippedRight, out Vector4 clippedRightUv), Is.True,
            "A band extending past the right glyph overhang is clipped to the glyph.");
        Assert.That((clippedRight.X, clippedRight.Width, clippedRightUv.X, clippedRightUv.Z),
            Is.EqualTo((selectedBand.X, selectedBand.Width, selectedUv.X, selectedUv.Z)));
        Assert.That(VulkanPaintResources.TryCropGlyphBand(originalBounds, originalUv,
            originalBounds.X - 4, originalBounds.X + 3, out PixelBounds leftEdge, out _), Is.True);
        Assert.That(leftEdge, Is.EqualTo(new PixelBounds(
            originalBounds.X, originalBounds.Y, 3, originalBounds.Height)));
        Assert.That(VulkanPaintResources.TryCropGlyphBand(originalBounds, originalUv,
            originalRight - 3, originalRight + 4, out PixelBounds rightEdge, out _), Is.True);
        Assert.That(rightEdge, Is.EqualTo(new PixelBounds(
            originalRight - 3, originalBounds.Y, 3, originalBounds.Height)));
        Assert.That(VulkanPaintResources.TryCropGlyphBand(originalBounds, originalUv,
            cutX, cutX, out PixelBounds emptyBand, out Vector4 emptyUv), Is.False);
        Assert.That(emptyBand, Is.EqualTo(default(PixelBounds)));
        Assert.That(emptyUv, Is.EqualTo(default(Vector4)));
    }

    [Test]
    public void CapturedTextBoxSelectionKeepsAuthoredInkAndRealNotoGeometryInVulkanOperation()
    {
        using var preparation = new PortableTextPreparation();
        var root = new UiRoot();
        var editor = new TextBox { Text = "fi" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        editor.LocalStyle.Set(StyleProperties.FontFamily, "Noto Sans");
        editor.LocalStyle.Set(StyleProperties.FontSize, 32d);
        RgbColor textInk = new(30, 50, 70);
        RgbColor selectionInk = new(245, 248, 252);
        editor.LocalStyle.Set(StyleProperties.Color, textInk);
        editor.LocalStyle.Set(StyleProperties.TextEditorSelectionColor, (RgbColor?)selectionInk);
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareTextBox: (text, family, fontSize, password, weight) =>
                preparation.PrepareTextBox(text, family, fontSize, password, weight));
        LogicalBounds viewport = new(0, 0, 140, 60);
        editor.Select(0, 1);
        coordinator.Update(viewport);

        using ControlFrame frame = coordinator.Capture();
        using var context = new VulkanDrawingContext(1.5, 0, 0, viewport);
        frame.Draw(context, viewport);

        VulkanTextEditor textEditor = context.Operations.OfType<VulkanTextEditor>().Single();
        Assert.That(editor.Text, Is.EqualTo("fi"));
        Assert.That((textEditor.Anchor, textEditor.Caret), Is.EqualTo((0, 1)));
        Assert.That(textEditor.Geometry.Lines.Single().Glyphs.Single().Index, Is.GreaterThan(0));
        Assert.That(textEditor.Geometry.Lines.Single().Glyphs.Single().SourceCluster, Is.EqualTo(0));
        Assert.That(textEditor.Geometry.Lines.Single().Positions[1], Is.GreaterThan(0));
        Assert.That((textEditor.Colour, textEditor.SelectedForeground),
            Is.EqualTo((textInk, (RgbColor?)selectionInk)));
        Assert.That(textEditor.Colour, Is.Not.EqualTo(textEditor.SelectedForeground));

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        editor.Select(1, 0);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Left, repeat: false, shift: true,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((1, 0)));

        using ControlFrame reversedFrame = coordinator.Capture();
        using var reversedContext = new VulkanDrawingContext(1.5, 0, 0, viewport);
        reversedFrame.Draw(reversedContext, viewport);

        VulkanTextEditor reversedTextEditor = reversedContext.Operations.OfType<VulkanTextEditor>().Single();
        Assert.That((reversedTextEditor.Anchor, reversedTextEditor.Caret), Is.EqualTo((1, 0)));
        Assert.That((reversedTextEditor.Colour, reversedTextEditor.SelectedForeground),
            Is.EqualTo((textInk, (RgbColor?)selectionInk)));
    }

    [Test]
    [Platform("Win")]
    public void GdiCaptionRasterCacheHandlesTransparentOneAlphaReplacementAndReuse()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 4, 1);
        using var renderer = new GdiRenderSession(0);
        using var cache = new GdiDrawingContext.CaptionRasterCache();
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer, captionRasterCache: cache);
        const uint background = 0;
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);

        var transparent = new DecodedRasterImage(1, 1, [255, 40, 20, 0]);
        DrawAt(context, transparent, 0);
        Assert.That(surface.ReadPixels()[0], Is.EqualTo(background));
        Assert.That(cache.IsReleased, Is.True, "A fully transparent source does not retain an alpha bitmap.");

        var oneAlpha = new DecodedRasterImage(1, 1, [255, 0, 0, 1]);
        DrawAt(context, oneAlpha, 1);
        Assert.That(cache.IsReleased, Is.False, "Alpha 1 is still a visible source and must create a retained bitmap.");
        uint[] afterOneAlpha = surface.ReadPixels();
        Assert.That(afterOneAlpha[1], Is.Not.EqualTo(background));

        var visible = new DecodedRasterImage(1, 1, [24, 110, 220, 255]);
        DrawAt(context, visible, 2);
        GdiDrawingContext.GdiAlphaSurface retained = cache.Get(surface.DeviceContext, visible, renderer)!;
        DrawAt(context, visible, 3);
        uint[] afterReuse = surface.ReadPixels();
        Assert.That(afterReuse[2], Is.Not.EqualTo(background));
        Assert.That(afterReuse[3], Is.EqualTo(afterReuse[2]), "Repeated drawing reuses the current caption raster.");
        Assert.That(cache.Get(surface.DeviceContext, visible, renderer), Is.SameAs(retained));

        DrawAt(context, transparent, 0);
        Assert.That(cache.IsReleased, Is.True, "Replacing a visible caption source with transparency releases its bitmap.");
        Assert.That(retained.IsReleased, Is.True);
        Assert.That(surface.ReadPixels()[2], Is.EqualTo(afterReuse[2]), "Replacing the cache does not erase already painted pixels.");

        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        using var ordinaryContext = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer);
        DrawAt(ordinaryContext, transparent, 0);
        Assert.That(surface.ReadPixels()[0], Is.EqualTo(background));
        DrawAt(ordinaryContext, oneAlpha, 1);
        Assert.That(surface.ReadPixels()[1], Is.Not.EqualTo(background),
            "The ordinary uncached path also preserves the alpha-one pixel instead of treating it as transparent.");

        static void DrawAt(GdiDrawingContext context, DecodedRasterImage image, int x)
        {
            using (context.BeginControl(new LogicalBounds(0, 0, 4, 1)))
                context.DrawImage(image, new LogicalBounds(x, 0, 1, 1));
        }
    }

    [Test]
    [Platform("Win")]
    public void GdiTextEditorSelectionPaintsOnlyTheClippedVisibleRowsOnTheMemorySurface()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 40, 40);
        string text = string.Join('\n', Enumerable.Repeat("abcd", 40));
        TextEditorGeometry geometry = CreateGdiSelectionRows(40);
        GdiDrawingContext context = CreateGdiSelectionContext(surface);
        try
        {
            using (context.BeginControl(new LogicalBounds(0, 0, 32, 40)))
            {
                context.DrawTextEditor(geometry, text, 0, text.Length, 0, 7,
                    foreground: new RgbColor(1, 2, 3), selectionBackground: new RgbColor(24, 85, 170),
                    bounds: new LogicalBounds(0, 5, 32, 20), hasFocus: false,
                    highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: null,
                    caretColour: new RgbColor(1, 2, 3), caretWidth: 1);
            }
        }
        finally
        {
            context.Dispose();
        }

        uint[] pixels = surface.ReadPixels();
        const uint selected = 0x001855AA;
        for (int y = 0; y < surface.Height; y++)
        for (int x = 0; x < surface.Width; x++)
        {
            uint expected = x < 32 && y is >= 5 and < 25 ? selected : 0;
            Assert.That(pixels[y * surface.Width + x], Is.EqualTo(expected), $"Pixel ({x}, {y})");
        }
    }

    [Test]
    [Platform("Win")]
    public void HeldBlackCheckBoxKeepsItsWhiteFaceInGdiPixelsAndVulkanCommands()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 40, 40);
        surface.FillPixels(0, 0, surface.Width, surface.Height, 0x00D020A0);
        using var renderer = new GdiRenderSession(0);
        using var gdi = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer);
        using var vulkan = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 40, 40));

        RgbColor black = new(0, 0, 0);
        var artwork = new ChoiceArtworkState(
            Face: RgbColor.White,
            Edge: black,
            FarEdge: black,
            Mark: black,
            MenuMark: null,
            PaintOwnerBackground: false,
            MarkUsesFaceSlot: false,
            ExplicitBackground: false,
            ExplicitForeground: true,
            ExplicitBorder: false,
            ExplicitRadius: false,
            AppearanceNone: false,
            MarkImage: null,
            HasMarkImage: false);
        var drawing = new CheckBoxDrawing(true, true, false, black, black, null, artwork);
        var bounds = new LogicalBounds(4, 4, 28, 28);

        using (gdi.BeginControl(bounds))
            drawing.Draw(gdi, bounds.Width, bounds.Height);
        using (vulkan.BeginControl(bounds))
            drawing.Draw(vulkan, bounds.Width, bounds.Height);

        uint[] pixels = surface.ReadPixels();
        uint[] facePixels = Enumerable.Range(8, 12)
            .SelectMany(y => Enumerable.Range(8, 12).Select(x => pixels[y * surface.Width + x]))
            .ToArray();
        Assert.That(facePixels, Does.Contain(0x00FFFFFF),
            "The held state keeps the authored white checkbox face.");
        Assert.That(facePixels, Does.Contain(0x00000000),
            "The held checked mark remains black instead of being replaced by a filled face.");

        VulkanFill whiteFace = vulkan.Operations.OfType<VulkanFill>()
            .Single(fill => fill.R == 1 && fill.G == 1 && fill.B == 1);
        Assert.That(whiteFace.Bounds, Is.EqualTo(new PixelBounds(6, 6, 16, 16)));
        VulkanFill[] blackMarks = vulkan.Operations.OfType<VulkanFill>()
            .Where(fill => fill.R == 0 && fill.G == 0 && fill.B == 0 &&
                fill.Bounds.X > whiteFace.Bounds.X && fill.Bounds.Y > whiteFace.Bounds.Y &&
                fill.Bounds.X + fill.Bounds.Width < whiteFace.Bounds.X + whiteFace.Bounds.Width &&
                fill.Bounds.Y + fill.Bounds.Height < whiteFace.Bounds.Y + whiteFace.Bounds.Height)
            .ToArray();
        Assert.That(blackMarks, Is.Not.Empty,
            "Vulkan keeps black mark strokes inside the white face while the checkbox is held.");
    }

    [Test]
    public void NestedFractionalEdgesShareAwayFromZeroPixelRoundingAt120Dpi()
    {
        const double scale = 1.25;
        Assert.That(DrawingPixelEdge.Round(67.6, scale), Is.EqualTo(85));
        Assert.That(DrawingPixelEdge.Round(16.4, scale), Is.EqualTo(21));
        Assert.That(DrawingPixelEdge.Round(-0.4, scale), Is.EqualTo(-1));
        Assert.That(DrawingPixelEdge.Round(0.4, scale), Is.EqualTo(1));
        Assert.That(DrawingPixelEdge.Round(double.MaxValue, scale), Is.EqualTo(int.MaxValue));
        Assert.That(DrawingPixelEdge.Round(-double.MaxValue, scale), Is.EqualTo(int.MinValue));

        // GDI and Vulkan drawing edges share this converter; the Vulkan recording below
        // also checks the accumulated outer offset plus local control origin.
        using var context = new VulkanDrawingContext(scale, 0.4, -0.4, new LogicalBounds(0, 0, 200, 100));
        using (context.BeginControl(new LogicalBounds(67.2, 16.8, 20, 20)))
            context.FillRectangle(new LogicalBounds(0, 0, 1, 1), RgbColor.White);

        VulkanFill fill = context.Operations.OfType<VulkanFill>().Single();
        Assert.That(fill.Bounds, Is.EqualTo(new PixelBounds(85, 21, 1, 1)));

        using var gdi = new GdiDrawingContext(0, 120, default, null!, null!);
        Assert.That(GdiPixels(gdi, new LogicalBounds(67.6, 16.4, 1, 1)), Is.EqualTo((85, 21, 86, 22)));
        Assert.That(GdiPixels(gdi, new LogicalBounds(-0.4, -0.4, 0.8, 0.8)), Is.EqualTo((-1, -1, 1, 1)));
        Assert.That(GdiPixels(gdi, new LogicalBounds(4, 5, 0, 0)), Is.EqualTo((5, 6, 5, 6)));

        const double exactDoubleScale = 128d / 96d;
        const double justBelowHalf = 0.375 - 1e-10;
        using var preciseGdiContext = new GdiDrawingContext(0, 128, default, null!, null!);
        Assert.That(GdiPixels(preciseGdiContext, new LogicalBounds(justBelowHalf, justBelowHalf, 0.75, 0.75)),
            Is.EqualTo((0, 0, 1, 1)));

        using var preciseVulkan = new VulkanDrawingContext(exactDoubleScale, 0, 0, new LogicalBounds(0, 0, 4, 4));
        using (preciseVulkan.BeginControl(new LogicalBounds(justBelowHalf, justBelowHalf, 1, 1)))
            preciseVulkan.FillRectangle(new LogicalBounds(0, 0, 0.75, 0.75), RgbColor.White);
        VulkanFill preciseFill = preciseVulkan.Operations.OfType<VulkanFill>().Single();
        Assert.That(preciseFill.Bounds, Is.EqualTo(new PixelBounds(0, 0, 1, 1)),
            "The double scale keeps an edge just below the half-pixel from drifting up after float conversion.");
    }

    [Test]
    public void PixelBoundsAndTranslatedContoursKeepSharedRoundedEdges()
    {
        const double scale = 1.25;
        var first = DrawingPixelEdge.ToPixelBounds(new LogicalBounds(0, 0, 10.4, 8), 0, 0, scale);
        var second = DrawingPixelEdge.ToPixelBounds(new LogicalBounds(10.4, 0, 9.6, 8), 0, 0, scale);

        Assert.That(first.Right, Is.EqualTo(second.X));
        Assert.That(DrawingPixelEdge.ToPixelBounds(new LogicalBounds(-0.4, 0, 0.8, 1), 0, 0, scale).X,
            Is.EqualTo(-1));

        var contour = new RoundedBoxContour(new LogicalBounds(1, 2, 12, 8),
            new RoundedCornerRadii(9, 4), new RoundedCornerRadii(7, 3),
            new RoundedCornerRadii(5, 6), new RoundedCornerRadii(4, 5));
        RoundedBoxContour pixels = DrawingPixelEdge.ToPixelContour(contour,
            new LogicalBounds(3, 4, 0, 0), 0.2, -0.2, scale);

        Assert.That(pixels.Bounds, Is.EqualTo(new LogicalBounds(5, 7, 15, 10)));
        Assert.That(pixels.TopLeft.Horizontal, Is.EqualTo(8.4375).Within(1e-10));
        Assert.That(pixels.TopLeft.Vertical, Is.EqualTo(3.75).Within(1e-10));
        Assert.That(pixels.TopRight.Horizontal, Is.EqualTo(6.5625).Within(1e-10));
        Assert.That(pixels.BottomRight.Vertical, Is.EqualTo(5.625).Within(1e-10));
        Assert.That(pixels.TopLeft.Horizontal + pixels.TopRight.Horizontal, Is.EqualTo(pixels.Bounds.Width));
        Assert.That(pixels.TopLeft.Vertical + pixels.BottomLeft.Vertical, Is.LessThan(pixels.Bounds.Height));
    }

    [Test]
    public void RoundedTabContoursAlignTheirTranslatedEdgesBeforeDrawing()
    {
        const double scale = 1.25;
        const double offsetX = 0.4;
        const double offsetY = 0.35;
        var titleBounds = new LogicalBounds(101.4, 10.2, 100.375, 30.4);
        var closeBounds = new LogicalBounds(titleBounds.Right, titleBounds.Y, 28, titleBounds.Height);
        var edge = new CapturedBorderEdge(1, RgbColor.White);
        var titleDecoration = new CapturedBoxDecoration(new RgbaColor(255, 255, 255, 255), edge, edge, edge, edge,
            Radius: 6, AlignRoundedContourToPixels: true);
        var clip = new LogicalBounds(0, 0, 400, 120);
        using var frame = new ControlFrame([
            new CapturedControl(null, titleBounds, titleBounds, titleDecoration, false, clip),
            new CapturedControl(null, closeBounds, closeBounds, titleDecoration, false, clip)
        ]);
        using var context = new VulkanDrawingContext(scale, offsetX, offsetY,
            new LogicalBounds(0, 0, 400, 120));

        frame.Draw(context, clip);

        VulkanRoundedBox[] contours = context.Operations.OfType<VulkanRoundedBox>().ToArray();
        Assert.That(contours, Has.Length.EqualTo(2));
        Assert.That(contours[0].Bounds.X + contours[0].Bounds.Width, Is.EqualTo(contours[1].Bounds.X),
            "The title's painted right edge and the close button's left edge must round from the same absolute boundary.");
        Assert.That(contours[0].Bounds, Is.EqualTo(new PixelBounds(127, 13, 126, 38)));
        Assert.That(contours[1].Bounds, Is.EqualTo(new PixelBounds(253, 13, 35, 38)));
    }

    [Test]
    [Platform("Win")]
    public void GdiRoundedTabJoinKeepsOpaqueTopAndBottomRunsAtFractionalOffsets()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 120, 400, 120);
        surface.FillPixels(0, 0, surface.Width, surface.Height, 0);
        using var renderer = new GdiRenderSession(0);
        using var context = CreateGdiContourContext(surface, renderer, 120, 0.4, 0.35);

        var titleBounds = new LogicalBounds(101.4, 10.2, 100.375, 30.4);
        var closeBounds = new LogicalBounds(titleBounds.Right, titleBounds.Y, 28, titleBounds.Height);
        var edge = new CapturedBorderEdge(1, RgbColor.White);
        var title = new CapturedBoxDecoration(new RgbaColor(255, 255, 255, 255), edge, edge, edge, edge,
            Radius: 6, RoundedCorners: GradientPainter.RoundedCorners.TopLeft, AlignRoundedContourToPixels: true);
        var close = title with { RoundedCorners = GradientPainter.RoundedCorners.TopRight };
        var clip = new LogicalBounds(0, 0, 320, 96);
        using var frame = new ControlFrame([
            new CapturedControl(null, titleBounds, titleBounds, title, false, clip),
            new CapturedControl(null, closeBounds, closeBounds, close, false, clip)
        ]);

        frame.Draw(context, clip);

        uint[] pixels = surface.ReadPixels();
        const uint white = 0x00FFFFFF;
        const int left = 160;
        const int rightExclusive = 276;
        const int top = 13;
        const int bottomExclusive = 51;
        for (int row = 0; row < 6; row++)
        {
            AssertOpaqueRun(top + row);
            AssertOpaqueRun(bottomExclusive - 1 - row);
        }
        for (int y = top; y < bottomExclusive; y++)
        {
            Assert.That(pixels[y * surface.Width + 252] & 0x00FFFFFF, Is.EqualTo(white), $"Pixel before the seam at y={y}.");
            Assert.That(pixels[y * surface.Width + 253] & 0x00FFFFFF, Is.EqualTo(white), $"Pixel after the seam at y={y}.");
        }

        void AssertOpaqueRun(int y)
        {
            for (int x = left; x < rightExclusive; x++)
                Assert.That(pixels[y * surface.Width + x] & 0x00FFFFFF, Is.EqualTo(white), $"Opaque tab run breaks at ({x},{y}).");
        }
    }

    [Test]
    public void VisibleEditorRowsUsePartialPhysicalClipScrollAndOneRowOverhang()
    {
        const double scale = 1.25;
        var lines = Enumerable.Range(0, 100)
            .Select(index => new TextEditorLineGeometry(index, index + 1, index + 1, index * 10, 8,
                [index, index + 1], [0, 8], []))
            .ToArray();
        var geometry = new TextEditorGeometry(12, 10, 8, lines);
        using var context = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, 200, 120));
        using (context.BeginControl(new LogicalBounds(0, 0, 100, 100), new LogicalBounds(0, 37.6, 100, 20)))
            context.DrawTextEditor(geometry, new string('x', 100), 0, 0, 0, 8,
                RgbColor.White, new RgbColor(0, 0, 0), new LogicalBounds(0, 16, 100, 80), true,
                highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: null,
                caretColour: RgbColor.White, caretWidth: 1);

        VulkanTextEditor editor = context.Operations.OfType<VulkanTextEditor>().Single();
        Assert.That(editor.Bounds.Y, Is.EqualTo(20));
        Assert.That(editor.Clip, Is.EqualTo(new PixelBounds(0, 47, 125, 25)));
        Assert.That(VisibleEditorRows(editor), Is.EqualTo((1, 6)),
            "The partial clip shows rows 2–4; the renderer deliberately retains one row on each side.");
        Assert.That(VisibleEditorRows(editor with { Clip = default }), Is.EqualTo((0, 0)));
        Assert.That(VisibleEditorRows(editor with { ScrollY = 986 }), Is.EqualTo((99, 100)));
        Assert.That(VisibleEditorRows(editor with { Scale = 0 }), Is.EqualTo((0, 0)));
    }

    private static (int First, int End) VisibleEditorRows(VulkanTextEditor editor)
    {
        MethodInfo method = typeof(VulkanPaintResources).GetMethod("VisibleEditorRows",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        return ((int First, int End))method.Invoke(null, [editor])!;
    }

    private static GdiDrawingContext CreateGdiSelectionContext(GdiTextProofSurface surface)
    {
        ConstructorInfo constructor = typeof(GdiDrawingContext).GetConstructors(
            BindingFlags.Instance | BindingFlags.Public).Single();
        ParameterInfo[] parameters = constructor.GetParameters();
        Type clientRectType = parameters[2].ParameterType;
        object clientRect = Activator.CreateInstance(clientRectType, nonPublic: true)
            ?? throw new InvalidOperationException("The GDI client rectangle could not be created.");
        SetCoordinate("Left", 0);
        SetCoordinate("Top", 0);
        SetCoordinate("Right", surface.Width);
        SetCoordinate("Bottom", surface.Height);
        return (GdiDrawingContext)constructor.Invoke([
            surface.DeviceContext, 96u, clientRect, null, null, null, 0d, 0d, null, null
        ]);

        void SetCoordinate(string name, int value)
        {
            FieldInfo field = clientRectType.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"The GDI client rectangle has no {name} field.");
            field.SetValue(clientRect, value);
        }
    }

    private static GdiDrawingContext CreateGdiContourContext(GdiTextProofSurface surface, GdiRenderSession renderer,
        uint dpi, double offsetX, double offsetY)
    {
        var clientRect = new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height };
        return new GdiDrawingContext(surface.DeviceContext, dpi, clientRect, new GdiFontFamilyResolver(), renderer, null, offsetX, offsetY,
            new LogicalBounds(0, 0, surface.Width * 96d / dpi, surface.Height * 96d / dpi), null);
    }

    private static TextEditorGeometry CreateGdiSelectionRows(int rowCount)
    {
        var lines = new TextEditorLineGeometry[rowCount];
        for (int row = 0; row < rowCount; row++)
        {
            int start = row * 5;
            int end = start + 4;
            int breakEnd = row + 1 == rowCount ? end : end + 1;
            lines[row] = new TextEditorLineGeometry(start, end, breakEnd, 8, 32,
                [start, start + 1, start + 2, start + 3, end], [0, 8, 16, 24, 32],
                Array.Empty<PreparedGlyph>());
        }
        return new TextEditorGeometry(10, 10, 8, lines);
    }

    private static (int Left, int Top, int Right, int Bottom) GdiPixels(GdiDrawingContext drawing, LogicalBounds bounds)
    {
        MethodInfo method = typeof(GdiDrawingContext).GetMethod("ToPixels",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        object rectangle = method.Invoke(drawing, [bounds])!;
        int Field(string name) => (int)rectangle.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(rectangle)!;
        return (Field("Left"), Field("Top"), Field("Right"), Field("Bottom"));
    }

    [Test]
    public void RecordedOperationsApplyScaleOriginAndControlClip()
    {
        using var context = new VulkanDrawingContext(2, 1, 2, new LogicalBounds(0, 0, 100, 100));
        using (context.BeginControl(new LogicalBounds(10, 10, 20, 20), new LogicalBounds(10, 10, 10, 20)))
        {
            context.FillRectangle(new LogicalBounds(1, 2, 10, 10), new RgbColor(20, 40, 60));
            context.DrawText("first\nignored", null, 8, new RgbColor(1, 2, 3), new LogicalBounds(0, 0, 20, 20));
        }

        Assert.That(context.Operations, Has.Count.EqualTo(2));
        VulkanFill fill = (VulkanFill)context.Operations[0];
        Assert.That(fill.Bounds, Is.EqualTo(new PixelBounds(24, 28, 20, 20)));
        Assert.That(fill.Clip, Is.EqualTo(new PixelBounds(22, 24, 20, 40)));
        VulkanText text = (VulkanText)context.Operations[1];
        Assert.That(text.Text, Is.EqualTo("first"));
        Assert.That(text.FontSize, Is.EqualTo(16));
        Assert.That(text.Clip, Is.EqualTo(new PixelBounds(22, 24, 20, 40)));
    }

    [Test]
    public void EmptyClippedOperationsAreOmittedAndDrawingOutsideScopeIsRejected()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 5, 5));
        Assert.Throws<InvalidOperationException>(() => context.FillRectangle(new LogicalBounds(0, 0, 1, 1), RgbColor.White));
        using (context.BeginControl(new LogicalBounds(0, 0, 5, 5)))
            context.DrawText("outside", null, 8, RgbColor.White, new LogicalBounds(8, 8, 1, 1));
        Assert.That(context.Operations, Is.Empty);
    }

    [Test]
    public void FillAndRoundedBoxCullDisjointAndTouchingAreasButKeepOriginalPartialAreasAndOrder()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 100, 100));
        LogicalBounds bounds = new(10, 10, 20, 20);
        using (context.BeginControl(bounds))
        {
            context.FillRectangle(new LogicalBounds(-5, 12, 15, 4), RgbColor.White); // partial left
            context.DrawRoundedBox(new LogicalBounds(20, 12, 5, 4), 2, null, 1, RgbColor.White, null); // touches right
            context.DrawRoundedBox(new LogicalBounds(12, -5, 4, 15), 2, null, 1, RgbColor.White, null); // partial top
            context.FillRectangle(new LogicalBounds(12, 20, 4, 5), RgbColor.White); // touches bottom
            context.FillRectangle(new LogicalBounds(21, 12, 4, 4), RgbColor.White); // disjoint x
            context.DrawRoundedBox(new LogicalBounds(12, 21, 4, 4), 2, null, 1, RgbColor.White, null); // disjoint y
            context.DrawRoundedBox(new LogicalBounds(15, 15, 10, 10), 2, null, 1, RgbColor.White, null); // partial right/bottom
        }

        Assert.That(context.Operations, Has.Count.EqualTo(3));
        VulkanFill left = (VulkanFill)context.Operations[0];
        Assert.That(left.Bounds, Is.EqualTo(new PixelBounds(5, 22, 15, 4)));
        Assert.That(left.Clip, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
        VulkanRoundedBox top = (VulkanRoundedBox)context.Operations[1];
        Assert.That(top.Bounds, Is.EqualTo(new PixelBounds(22, 5, 4, 15)));
        Assert.That(top.Clip, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
        VulkanRoundedBox corner = (VulkanRoundedBox)context.Operations[2];
        Assert.That(corner.Bounds, Is.EqualTo(new PixelBounds(25, 25, 10, 10)));
        Assert.That(corner.Clip, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
    }

    [Test]
    public void FractionalOriginRoundsEachEdgeBeforeDerivingDrawExtentAndClip()
    {
        using var context = new VulkanDrawingContext(2, 0.125, 0.125, new LogicalBounds(0, 0, 10, 10));
        using (context.BeginControl(new LogicalBounds(0.125, 0.125, 4, 4),
                   new LogicalBounds(0.375, 0.375, 2.5, 2.5)))
            context.FillRectangle(new LogicalBounds(0, 0, 0.75, 0.75), RgbColor.White);

        Assert.That(context.Operations, Has.Count.EqualTo(1));
        VulkanFill fill = (VulkanFill)context.Operations[0];
        Assert.That(fill.Bounds, Is.EqualTo(new PixelBounds(1, 1, 1, 1)),
            "the 0.75 logical extent maps from rounded edges 1 to 2; rounding the extent alone would give 2 pixels");
        Assert.That(fill.Clip, Is.EqualTo(new PixelBounds(1, 1, 5, 5)));
    }

    [Test]
    public void NegativeFractionalOriginAndRoundedClipPreserveIndependentEdgesAndRadii()
    {
        using var context = new VulkanDrawingContext(2, -0.125, -0.125, new LogicalBounds(0, 0, 10, 10));
        LogicalBounds owner = new(0.125, 0.125, 3, 3);
        var roundedClip = new RoundedBoxContour(new LogicalBounds(0.25, 0.25, 1.5, 1.5),
            new RoundedCornerRadii(0.25, 0.5), new RoundedCornerRadii(0.125, 0.25),
            new RoundedCornerRadii(0.5, 0.25), new RoundedCornerRadii(0.25, 0.125));
        using (context.BeginControl(owner, owner, roundedClip))
            context.DrawRoundedBox(new LogicalBounds(-0.25, -0.25, 1, 1), 0.25, null, 0.25, RgbColor.White, null);

        Assert.That(context.Operations, Has.Count.EqualTo(1));
        VulkanRoundedBox rounded = (VulkanRoundedBox)context.Operations[0];
        Assert.That(rounded.Bounds, Is.EqualTo(new PixelBounds(-1, -1, 3, 3)),
            "negative half-pixel edges round away from zero before the extent is subtracted");
        Assert.That(rounded.Clip, Is.EqualTo(new PixelBounds(0, 0, 6, 6)));
        Assert.That(rounded.Radius, Is.EqualTo(0.5f));
        Assert.That(rounded.BorderWidth, Is.EqualTo(0.5f));
        Assert.That(rounded.RoundedClip, Is.EqualTo(new RoundedBoxContour(new LogicalBounds(1, 1, 3, 3),
            new RoundedCornerRadii(0.5, 1), new RoundedCornerRadii(0.25, 0.5),
            new RoundedCornerRadii(1, 0.5), new RoundedCornerRadii(0.5, 0.25))));
    }

    [Test]
    public void RoundedClipAppliesToTextAndImageOperationsAndDoesNotLeakAfterScope()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 100, 100));
        var contour = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 40, 40), 6);
        var layout = new PreparedTextLayout(10, 20, 10,
            [new PreparedTextLine(8, [new PreparedGlyph('P', 8, 0, 0, 0)])]);
        var image = new DecodedRasterImage(1, 1, [1, 2, 3, 255]);
        var textEditorGeometry = new TextEditorGeometry(10, 10, 8,
            [new TextEditorLineGeometry(0, 1, 1, 0, 10, [0, 1], [0, 8], [])]);

        using (context.BeginControl(new LogicalBounds(0, 0, 50, 50)))
        {
            using (context.BeginRoundedClip(contour))
            {
                context.FillRectangle(new LogicalBounds(1, 1, 4, 4), RgbColor.White);
                context.DrawText("plain", null, 10, RgbColor.White, new LogicalBounds(1, 6, 20, 10));
                context.DrawPreparedText(layout, RgbColor.White, new LogicalBounds(1, 16, 20, 10));
                context.DrawInlinePreparedText(layout, [], [], new LogicalBounds(1, 26, 20, 10));
                context.DrawEditableTextLine("edit", 10, RgbColor.White, new LogicalBounds(1, 36, 20, 10),
                    false, null, FontWeight.Normal, RgbColor.White, 1);
                context.DrawTextEditor(textEditorGeometry, "x", 0, 0, 0, 0, RgbColor.White, new RgbColor(0, 0, 0),
                    new LogicalBounds(1, 40, 20, 10), false, null, -1, null, RgbColor.White, 1);
                context.DrawImage(image, new LogicalBounds(25, 1, 4, 4));
            }
            context.DrawText("after", null, 10, RgbColor.White, new LogicalBounds(1, 16, 20, 10));
        }

        Assert.That(context.Operations, Has.Count.EqualTo(8));
        Assert.That(context.Operations.Take(7).All(operation => operation.RoundedClip ==
            contour with { Bounds = new LogicalBounds(0, 0, 40, 40) }), Is.True);
        Assert.That(context.Operations.Take(7).All(operation =>
            ReferenceEquals(operation.RoundedClipReference, context.Operations[0].RoundedClipReference)), Is.True,
            "operations in one rounded scope share its captured contour");
        Assert.That(context.Operations[0], Is.TypeOf<VulkanFill>());
        Assert.That(context.Operations[1], Is.TypeOf<VulkanText>());
        Assert.That(context.Operations[2], Is.TypeOf<VulkanPreparedText>());
        Assert.That(context.Operations[3], Is.TypeOf<VulkanPreparedInlineText>());
        Assert.That(context.Operations[4], Is.TypeOf<VulkanEditableLine>());
        Assert.That(context.Operations[5], Is.TypeOf<VulkanTextEditor>());
        Assert.That(context.Operations[6], Is.TypeOf<VulkanImageDraw>());
        Assert.That(context.Operations[0].Bounds, Is.EqualTo(new PixelBounds(1, 1, 4, 4)));
        Assert.That(context.Operations[7].RoundedClip, Is.Null);
        Assert.That(context.Operations[7].Bounds, Is.EqualTo(new PixelBounds(1, 16, 20, 10)));
    }

    [Test]
    public void CapturedInlineOwnersRetainColourAndVisibilityAcrossDelayedReplay()
    {
        using var preparation = new PortableTextPreparation();
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var paragraph = new UiElement { Tag = "p" };
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        paragraph.LocalStyle.Set(StyleProperties.Color, new RgbColor(20, 30, 40));
        paragraph.AddChild(new UiText("A"));

        var middle = new UiElement { Tag = "span" };
        middle.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        var firstMiddleColour = new RgbColor(150, 20, 30);
        var secondMiddleColour = new RgbColor(30, 150, 40);
        middle.LocalStyle.Set(StyleProperties.Color, firstMiddleColour);
        middle.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        middle.AddChild(new UiText("A"));
        paragraph.AddChild(middle);

        var last = new UiElement { Tag = "span" };
        last.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        last.LocalStyle.Set(StyleProperties.Color, new RgbColor(40, 50, 160));
        last.AddChild(new UiText("A"));
        paragraph.AddChild(last);
        root.AddChild(paragraph);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: preparation.PrepareInline, measureText: preparation.MeasureText);
        var viewport = new LogicalBounds(0, 0, 120, 40);
        coordinator.Update(viewport);
        using ControlFrame hiddenFrame = coordinator.Capture();

        middle.LocalStyle.Set(StyleProperties.Color, secondMiddleColour);
        middle.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        coordinator.Update(viewport);
        using ControlFrame visibleFrame = coordinator.Capture();

        middle.LocalStyle.Set(StyleProperties.Color, new RgbColor(20, 80, 170));
        middle.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        coordinator.Update(viewport);

        VulkanPreparedInlineText Replay(ControlFrame frame)
        {
            using var context = new VulkanDrawingContext(1, 0, 0, viewport);
            frame.Draw(context, viewport);
            return context.Operations.OfType<VulkanPreparedInlineText>().Single();
        }

        VulkanPreparedInlineText oldReplay = Replay(hiddenFrame);
        VulkanPreparedInlineText newReplay = Replay(visibleFrame);

        Assert.That(oldReplay.VisibleOwners, Is.EqualTo(new[] { true, false, true }));
        Assert.That(newReplay.VisibleOwners, Is.EqualTo(new[] { true, true, true }));
        Assert.That(oldReplay.Palette[1], Is.EqualTo(firstMiddleColour));
        Assert.That(newReplay.Palette[1], Is.EqualTo(secondMiddleColour));

        PreparedGlyph hiddenGlyph = oldReplay.Layout.Lines.Single().Glyphs.Single(glyph => glyph.OwnerSlot == 1);
        Assert.That(hiddenGlyph.XAdvance, Is.GreaterThan(0),
            "a hidden inline owner keeps its advance in the earlier captured line");
        Assert.That(oldReplay.Layout.Lines.Single().Glyphs.Select(glyph => glyph.OwnerSlot),
            Is.EqualTo(new[] { 0, 1, 2 }));
    }

    [Test]
    public void AppendedOperationsKeepNestedClipsAfterSourceDisposal()
    {
        var context = new VulkanDrawingContext(1.5, 0.25, -0.25, new LogicalBounds(0, 0, 60, 60));
        var outer = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 50, 50), 8);
        var inner = RoundedBoxContour.FromUniformRadius(new LogicalBounds(4, 4, 30, 30), 3);

        using (context.BeginControl(new LogicalBounds(0, 0, 50, 50), new LogicalBounds(0, 0, 50, 50), outer))
        {
            context.FillRectangle(new LogicalBounds(1, 1, 4, 4), RgbColor.White);
            using (context.BeginRoundedClip(inner))
                context.FillRectangle(new LogicalBounds(5, 5, 4, 4), RgbColor.White);
            context.FillRectangle(new LogicalBounds(10, 10, 4, 4), RgbColor.White);
        }

        VulkanDrawOperation[] recorded = context.Operations.ToArray();
        using var appended = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 60, 60));
        appended.Append(context);
        context.Dispose();

        Assert.That(recorded[0].RoundedClip, Is.Not.Null);
        Assert.That(recorded[1].RoundedClip, Is.Not.Null);
        Assert.That(recorded[0].RoundedClip, Is.Not.EqualTo(recorded[1].RoundedClip));
        Assert.That(recorded[0].RoundedClipReference, Is.SameAs(recorded[2].RoundedClipReference));
        Assert.That(appended.Operations, Is.EqualTo(recorded));
    }
}
