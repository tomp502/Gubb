using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Win32;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Proofs.Win32;
using Gubb.Rendering.Vulkan;
using Gubb.Rendering.Text;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using Silk.NET.Vulkan;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class VulkanDrawingContextContractTests
{
    [TestCase(1.0)]
    [TestCase(1.5)]
    public void PolylineRasterImagesKeepPhysicalGeometryClipAndFollowingDrawOrder(double scale)
    {
        var viewport = new LogicalBounds(7, 9, 80, 60);
        var control = new LogicalBounds(10, 8, 40, 30);
        var clip = new LogicalBounds(12, 9, 34, 26);
        const double offsetX = 3;
        const double offsetY = 5;
        const double contentOffsetX = 2;
        const double contentOffsetY = 1;
        var line = new Polyline([new LogicalPoint(-150, 4), new LogicalPoint(8, 14), new LogicalPoint(250, 4)]);
        RoundedBoxContour roundedClip = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 40, 30), 6);
        using var context = new VulkanDrawingContext(scale, offsetX, offsetY, viewport);

        using (context.BeginControl(control, clip, roundedClip))
        {
            context.DrawPath(new CustomDrawPolyline(line, 4, new RgbaColor(240, 20, 30, 128)), contentOffsetX, contentOffsetY);
            var narrowProbeLine = new Polyline([new LogicalPoint(7, 14), new LogicalPoint(9, 14)]);
            context.DrawPath(new CustomDrawPolyline(narrowProbeLine, 1, new RgbaColor(20, 120, 240, 255)), contentOffsetX, contentOffsetY);
            context.DrawRoundedBox(new LogicalBounds(20, 16, 8, 8), 4,
                new RgbaColor(20, 180, 40, 255), 0, null, null);
            context.DrawText("caption", null, 10, new RgbaColor(255, 255, 255, 255), new LogicalBounds(23, 16, 18, 14));
        }

        VulkanDrawOperation[] operations = context.Operations.ToArray();
        Assert.That(operations, Has.Length.EqualTo(4), "Both cropped paths, the marker and the caption are recorded in paint order.");
        VulkanDrawOperation imageOperation = operations[0];
        VulkanDrawOperation probeOperation = operations[1];
        VulkanDrawOperation markerOperation = operations[2];
        VulkanDrawOperation captionOperation = operations[3];
        Assert.That(imageOperation.Payload, Is.TypeOf<VulkanImageDraw>());
        Assert.That(probeOperation.Payload, Is.TypeOf<VulkanImageDraw>());
        Assert.That(markerOperation.Payload, Is.TypeOf<VulkanRoundedBox>());
        Assert.That(captionOperation.Payload, Is.TypeOf<VulkanText>());
        var imageDraw = (VulkanImageDraw)imageOperation.Payload!;
        LogicalBounds physicalClip = DrawingPixelEdge.ToPixelBounds(clip, offsetX, offsetY, scale);
        double expectedX = (offsetX + control.X + contentOffsetX + 8) * scale;
        double expectedY = (offsetY + control.Y + contentOffsetY + 14) * scale;

        Assert.That(imageOperation.Bounds.Width, Is.EqualTo(imageDraw.Source.Width));
        Assert.That(imageOperation.Bounds.Height, Is.EqualTo(imageDraw.Source.Height));
        Assert.That(imageOperation.Clip.X, Is.GreaterThanOrEqualTo(physicalClip.X));
        Assert.That(imageOperation.Clip.Y, Is.GreaterThanOrEqualTo(physicalClip.Y));
        Assert.That(imageOperation.Clip.X + imageOperation.Clip.Width, Is.LessThanOrEqualTo(physicalClip.Right));
        Assert.That(imageOperation.Clip.Y + imageOperation.Clip.Height, Is.LessThanOrEqualTo(physicalClip.Bottom));
        Assert.That(imageOperation.RoundedClip, Is.Not.Null, "The cropped image operation keeps the rounded control clip.");
        Assert.That(imageOperation.Bounds.X, Is.LessThanOrEqualTo(expectedX));
        Assert.That(imageOperation.Bounds.X + imageOperation.Bounds.Width, Is.GreaterThan(expectedX));
        Assert.That(imageOperation.Bounds.Y, Is.LessThanOrEqualTo(expectedY));
        Assert.That(imageOperation.Bounds.Y + imageOperation.Bounds.Height, Is.GreaterThan(expectedY));
        Assert.That(probeOperation.Bounds.X, Is.LessThanOrEqualTo(expectedX));
        Assert.That(probeOperation.Bounds.X + probeOperation.Bounds.Width, Is.GreaterThan(expectedX));
        Assert.That(probeOperation.Bounds.Y, Is.LessThanOrEqualTo(expectedY));
        Assert.That(probeOperation.Bounds.Y + probeOperation.Bounds.Height, Is.GreaterThan(expectedY),
            "A narrow stroke pins the non-zero viewport, control and padding offsets at fractional scale.");
        Assert.That(((VulkanRoundedBox)markerOperation.Payload!).Radius, Is.EqualTo(4 * scale));
        Assert.That(((VulkanText)captionOperation.Payload!).Text, Is.EqualTo("caption"));
    }

    [Test]
    public void PortableTextPreparationSelectsCanonicalFamilyAndProbesBold()
    {
        using var preparation = new PortableTextPreparation();

        Assert.That(preparation.GetSupportedTextEditorFontFamilies(), Does.Contain("JetBrains Mono"));
        Assert.That(preparation.TryPrepareTextEditorFontFamily("The Vulkan renderer", "jetbrains mono", 16,
            FontWeight.Normal, needsBold: true, out string? canonicalFamily, out string? error), Is.True);
        Assert.That(canonicalFamily, Is.EqualTo("JetBrains Mono"));
        Assert.That(error, Is.Null);

        TextEditorLineGeometry regular = preparation.PrepareEditor("A", 16, 0, wrap: false,
            FontWeight.Normal, fontFamily: "JetBrains Mono").Lines.Single();
        TextEditorLineGeometry bold = preparation.PrepareEditor("A", 16, 0, wrap: false,
            FontWeight.Normal, boldRuns: [(0, 1)], fontFamily: "JetBrains Mono").Lines.Single();
        PreparedGlyph regularGlyph = regular.Glyphs.Single();
        PreparedGlyph boldGlyph = bold.Glyphs.Single();
        Assert.That(regularGlyph.FaceId, Is.Not.EqualTo(boldGlyph.FaceId));
        GlyphBitmap regularBitmap = preparation.TextProvider.Rasterize(regularGlyph.Index, 16 * 64,
            regularGlyph.FaceId);
        GlyphBitmap boldBitmap = preparation.TextProvider.Rasterize(boldGlyph.Index, 16 * 64, boldGlyph.FaceId);
        Assert.That(regularBitmap.Coverage.Any(value => value != 0), Is.True,
            "The regular face produces visible glyph coverage.");
        Assert.That(boldBitmap.Coverage.Any(value => value != 0), Is.True,
            "The bold face produces visible glyph coverage.");
        Assert.That(boldBitmap.Coverage, Is.Not.EqualTo(regularBitmap.Coverage));

        Assert.That(preparation.TryPrepareTextEditorFontFamily("The Vulkan renderer", "Missing Family", 16,
            FontWeight.Normal, needsBold: false, out canonicalFamily, out error), Is.False);
        Assert.That(canonicalFamily, Is.Null);
        Assert.That(error, Is.EqualTo(
            "The Vulkan renderer does not report 'Missing Family' as an available text family."));
    }

    [Test]
    public void PortableTextProviderReportsTheMissingFontPathDuringConstruction()
    {
        string missingFontPath = Path.Combine(Path.GetTempPath(), $"gubb-missing-font-{Guid.NewGuid():N}.ttf");

        FileNotFoundException error = Assert.Throws<FileNotFoundException>(
            () => _ = new HarfBuzzFreeTypeTextProvider(filePath: missingFontPath))!;

        Assert.That(error.FileName, Is.EqualTo(missingFontPath));
        Assert.That(File.Exists(missingFontPath), Is.False);
    }

    [Test]
    public void VulkanRawTextAndEditableSpacingUsePhysicalPixelsAtRendererScale()
    {
        using var context = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 180, 80));
        using (context.BeginControl(new LogicalBounds(0, 0, 180, 80)))
        {
            var bounds = new LogicalBounds(0, 0, 170, 40);
            context.DrawText("WWWW", "Noto Sans", 12, new RgbaColor(0, 0, 0, byte.MaxValue), bounds,
                spacing: new TextSpacing(20, 0.25));
            context.DrawEditableTextLine("WWWW", 12, new RgbaColor(0, 0, 0, byte.MaxValue), bounds, true,
                "Noto Sans", FontWeight.Normal, new RgbaColor(0, 0, 0, byte.MaxValue), 1,
                new TextSpacing(20, 0.25));
        }

        VulkanText text = context.Operations.Payloads<VulkanText>().Single().Payload;
        VulkanEditableLine editable = context.Operations.Payloads<VulkanEditableLine>().Single().Payload;
        Assert.That(text.FontSize, Is.EqualTo(18));
        Assert.That(text.Spacing, Is.EqualTo(new TextSpacing(30, 0.375)));
        Assert.That(editable.FontSize, Is.EqualTo(18));
        Assert.That(editable.Spacing, Is.EqualTo(text.Spacing));
    }

    [Test]
    public void PreparedSingleLineSpacingAccumulatesBetweenClustersWithoutATrailingGap()
    {
        using var preparation = new PortableTextPreparation();
        const string text = "WWWWWWWWWW";
        PreparedTextLayout normal = preparation.PrepareSingleLine(text, "Noto Sans", 24);
        PreparedTextLayout tracked = preparation.PrepareSingleLine(text, "Noto Sans", 24,
            FontWeight.Normal, new TextSpacing(LetterSpacing: 0.25));

        Assert.That(tracked.Width - normal.Width, Is.EqualTo((text.Length - 1) * 0.25).Within(0.001));
        Assert.That(tracked.Lines[0].Glyphs[^1].XAdvance, Is.EqualTo(normal.Lines[0].Glyphs[^1].XAdvance));
    }

    [Test]
    public void VulkanEditorRowSelectionKeepsZeroStepRowsVisibleAndUsesNaturalInkHeight()
    {
        using var preparation = new PortableTextPreparation();
        TextEditorGeometry geometry = preparation.PrepareEditor("A\nB", 20, 200, wrap: false,
            fontFamily: "Noto Sans", spacing: new TextSpacing(LineHeight: 0));
        var editor = new VulkanTextEditor(geometry, 0, 2, 0, 0,
            new RgbaColor(0, 0, 0, byte.MaxValue), new RgbColor(20, 30, 40), true, 1.5f);

        Assert.That(VulkanPaintResources.VisibleEditorRows(editor,
            new PixelBounds(0, 0, 200, 60), new PixelBounds(0, 0, 200, 60)), Is.EqualTo((0, geometry.Lines.Count)));
        Assert.That(geometry.TryLocate(2, out _, out _, out _, out double caretHeight), Is.True);
        Assert.That(caretHeight, Is.EqualTo(geometry.VisualLineHeight));
        Assert.That(geometry.VisualLineHeight, Is.GreaterThan(geometry.LineHeight));
    }

    [Test]
    public void IntermediateWeightsResolveToAvailableFacesAndReplayByFaceId()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        int normalFace = provider.ResolveFaceId("Noto Sans", FontWeight.Normal);
        int boldFace = provider.ResolveFaceId("Noto Sans", FontWeight.Bold);

        Assert.That(provider.ResolveFaceId("Noto Sans", new FontWeight(1)), Is.EqualTo(normalFace));
        Assert.That(provider.ResolveFaceId("Noto Sans", new FontWeight(450)), Is.EqualTo(normalFace));
        Assert.That(provider.ResolveFaceId("Noto Sans", new FontWeight(500)), Is.EqualTo(normalFace));
        Assert.That(provider.ResolveFaceId("Noto Sans", new FontWeight(500.5)), Is.EqualTo(boldFace));
        Assert.That(provider.ResolveFaceId("Noto Sans", new FontWeight(501)), Is.EqualTo(boldFace));
        Assert.That(provider.ResolveFaceId("Noto Sans", new FontWeight(650)), Is.EqualTo(boldFace));
        Assert.That(provider.ResolveFaceId("Noto Sans", new FontWeight(1000)), Is.EqualTo(boldFace));
        Assert.That(provider.ShapeResolved("Face", 16 * 64, normalFace).Glyphs,
            Is.All.Property(nameof(ShapedGlyph.FaceId)).EqualTo(normalFace));
        Assert.That(provider.ShapeResolved("Face", 16 * 64, boldFace).Glyphs,
            Is.All.Property(nameof(ShapedGlyph.FaceId)).EqualTo(boldFace));

        if (OperatingSystem.IsWindows())
        {
            (string FileName, int Weight, int FaceId)[] installedFiles =
            [
                ("segoeuil.ttf", 300, 7), ("segoeuisl.ttf", 350, 8), ("segoeui.ttf", 400, 2),
                ("seguisb.ttf", 600, 6), ("segoeuib.ttf", 700, 5), ("seguibl.ttf", 900, 9)
            ];
            (string FileName, int Weight, int FaceId)[] installedFaces = installedFiles
                .Where(face => File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), face.FileName)))
                .ToArray();
            if (installedFaces.Length > 0)
            {
                foreach ((string fileName, int weight, int faceId) in installedFaces)
                {
                    Assert.That(provider.ResolveFaceId("Segoe UI", new FontWeight(weight)), Is.EqualTo(faceId), fileName);
                }

                if (installedFaces.Any(face => face.Weight == 600))
                    Assert.That(provider.ResolveFaceId("Segoe UI", new FontWeight(500.5)), Is.EqualTo(6));
                if (installedFaces.Any(face => face.Weight == 700))
                    Assert.That(provider.ResolveFaceId("Segoe UI", new FontWeight(650)), Is.EqualTo(5));
                if (installedFaces.Any(face => face.Weight == 900))
                    Assert.That(provider.ResolveFaceId("Segoe UI", new FontWeight(800)), Is.EqualTo(9));

                using var replayProvider = new HarfBuzzFreeTypeTextProvider();
                foreach (var face in installedFaces)
                    Assert.That(replayProvider.ShapeResolved("Face", 16 * 64, face.FaceId).Glyphs,
                        Is.All.Property(nameof(ShapedGlyph.FaceId)).EqualTo(face.FaceId));
            }
        }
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
        RgbaColor textInk = new(30, 50, 70, 255);
        RgbColor selectionInk = new(245, 248, 252);
        editor.LocalStyle.Set(StyleProperties.Color, new RgbaColor(textInk.R, textInk.G, textInk.B, byte.MaxValue));
        editor.LocalStyle.Set(StyleProperties.TextEditorSelectionColor, (RgbColor?)selectionInk);
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareTextBox: (text, family, fontSize, password, weight, spacing) =>
                preparation.PrepareTextBox(text, family, fontSize, password, weight, spacing));
        LogicalBounds viewport = new(0, 0, 140, 60);
        editor.Select(0, 1);
        coordinator.Update(viewport);

        using ControlFrame frame = coordinator.Capture();
        using var context = new VulkanDrawingContext(1.5, 0, 0, viewport);
        frame.Draw(context, viewport);

        VulkanTextEditor textEditor = context.Operations.Payloads<VulkanTextEditor>().Single().Payload;
        Assert.That(editor.Text, Is.EqualTo("fi"));
        Assert.That((textEditor.Anchor, textEditor.Caret), Is.EqualTo((0, 1)));
        Assert.That(textEditor.Geometry.Lines.Single().Glyphs.Single().Index, Is.GreaterThan(0));
        Assert.That(textEditor.Geometry.Lines.Single().Glyphs.Single().SourceCluster, Is.EqualTo(0));
        Assert.That(textEditor.Geometry.Lines.Single().Positions[1], Is.GreaterThan(0));
        Assert.That(textEditor.Colour, Is.EqualTo(textInk));
        Assert.That(textEditor.SelectedForeground, Is.EqualTo((RgbColor?)selectionInk));

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        editor.Select(1, 0);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Left, repeat: false, shift: true,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((1, 0)));

        using ControlFrame reversedFrame = coordinator.Capture();
        using var reversedContext = new VulkanDrawingContext(1.5, 0, 0, viewport);
        reversedFrame.Draw(reversedContext, viewport);

        VulkanTextEditor reversedTextEditor = reversedContext.Operations.Payloads<VulkanTextEditor>().Single().Payload;
        Assert.That((reversedTextEditor.Anchor, reversedTextEditor.Caret), Is.EqualTo((1, 0)));
        Assert.That(reversedTextEditor.Colour, Is.EqualTo(textInk));
        Assert.That(reversedTextEditor.SelectedForeground, Is.EqualTo((RgbColor?)selectionInk));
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
    public void SharedSoftBoxShadowUsesGdiMemoryPixelsAndVulkanImageOperations()
    {
        LogicalBounds viewport = new(0, 0, 40, 40);
        LogicalBounds bounds = new(10, 10, 20, 20);
        var decoration = new CapturedBoxDecoration(new RgbaColor(255, 255, 255, 255),
            new(0, null), new(0, null), new(0, null), new(0, null),
            Shadow: new BoxShadowList(new BoxShadow(0, 6, 8, 0, new RgbaColor(0, 0, 0, 128))));
        using var frame = new ControlFrame([
            new CapturedControl(null, bounds, default, decoration, false, viewport)
        ]);

        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 40, 40);
        surface.FillPixels(0, 0, surface.Width, surface.Height, 0x00ffffff);
        using var renderer = new GdiRenderSession(0);
        using GdiDrawingContext gdi = CreateGdiContourContext(surface, renderer, 96, 0, 0);
        frame.Draw(gdi, viewport);
        uint[] gdiPixels = surface.ReadPixels();
        Assert.That(gdiPixels[20 * surface.Width + 20], Is.EqualTo(0x00ffffff),
            "The outer shadow is knocked out inside the opaque face.");
        Assert.That(gdiPixels[32 * surface.Width + 20], Is.Not.EqualTo(0x00ffffff),
            "The blurred shadow reaches pixels beyond the face.");

        using var vulkan = new VulkanDrawingContext(1, 0, 0, viewport);
        frame.Draw(vulkan, viewport);
        var imageView = vulkan.Operations.Payloads<VulkanImageDraw>().Single();
        VulkanImageDraw image = imageView.Payload;
        Assert.That(imageView.Bounds.IsEmpty, Is.False);
        Assert.That(image.Source.RgbaPixels.ToArray().Any(alpha => alpha is > 0 and < 128), Is.True);
    }

    [Test]
    [Platform("Win")]
    public void GdiClippedGroupUsesCoverageMaskAndRestoresTheDeviceContext()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 40, 40);
        const uint background = 0x00ff0000;
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);
        using var renderer = new GdiRenderSession(0);
        using GdiDrawingContext context = CreateGdiContourContext(surface, renderer, 96, 0, 0);
        var contour = new ShapeContour([(0, 0), (20, 0), (0, 20)]);
        var bounds = new LogicalBounds(0, 0, 24, 24);

        context.DrawClippedGroup(bounds, contour, () =>
        {
            using var scope = context.BeginControl(bounds);
            context.FillRectangle(new LogicalBounds(0, 0, 16, 16), new RgbaColor(0, 255, 0, 255));
            context.FillRectangle(new LogicalBounds(8, 8, 16, 16), new RgbaColor(0, 0, 255, 255));
        });

        uint[] pixels = surface.ReadPixels();
        Assert.That(pixels[5 * surface.Width + 5] & 0x00ffffff, Is.EqualTo(0x0000ff00),
            "The interior side of the contour should show the first child.");
        Assert.That(pixels[9 * surface.Width + 9] & 0x00ffffff, Is.EqualTo(0x000000ff),
            "The overlapping children should keep the last child's colour away from the contour edge.");
        uint edgePixel = pixels[10 * surface.Width + 9] & 0x00ffffff;
        Assert.That((edgePixel >> 16) & 0xff, Is.InRange(126, 129),
            "The partially covered edge should retain part of the red backdrop.");
        Assert.That(edgePixel & 0xff, Is.InRange(126, 129),
            "The partially covered edge should blend the last child's blue channel with the backdrop.");
        Assert.That(edgePixel & 0x00ff00, Is.Zero, "The first control must not show through the second.");
        Assert.That(pixels[20 * surface.Width + 20] & 0x00ffffff, Is.EqualTo(background),
            "The exterior side of the contour should restore the coloured backdrop.");

        using (context.BeginControl(new LogicalBounds(0, 0, 40, 40)))
            context.FillRectangle(new LogicalBounds(26, 26, 4, 4), new RgbaColor(255, 255, 0, 255));
        pixels = surface.ReadPixels();
        Assert.That(pixels[27 * surface.Width + 27] & 0x00ffffff, Is.EqualTo(0x00ffff00),
            "The clipped group must restore the previous device context clip.");
    }

    [Test]
    [Platform("Win")]
    public void SharedRadialGradientKeepsFullAreaSamplingAndRasterisesOnlyVisibleTiles()
    {
        const uint opaqueFillPixel = 0x00204060;
        var viewport = new LogicalBounds(0, 0, 38.4, 35.2);
        var bounds = new LogicalBounds(3.15, 4.45, 28.2, 25.1);
        var partialClip = new LogicalBounds(13.25, 10.35, 9.4, 11.15);
        const string authoredGradient = "radial-gradient(ellipse at 25% 30%, #ffffff, #ffffff00)";
        var compiledGradient = CssSelectedValueParser.Parse("background-image", authoredGradient);
        CssGradient gradient = CssSelectedValueParser.ParseBackgroundImageCanonical((string)compiledGradient.Value!)
            ?? throw new InvalidOperationException("The authored radial gradient unexpectedly compiled to none.");
        var decoration = new CapturedBoxDecoration(new RgbaColor(32, 64, 96, 255),
            new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: gradient);
        using var wholeFrame = new ControlFrame([
            new CapturedControl(null, bounds, default, decoration, false, viewport)
        ]);
        using var partialFrame = new ControlFrame([
            new CapturedControl(null, bounds, default, decoration, false, partialClip)
        ]);

        using var wholeSurface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 120, 48, 44);
        using var partialSurface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 120, 48, 44);
        wholeSurface.FillPixels(0, 0, wholeSurface.Width, wholeSurface.Height, opaqueFillPixel);
        partialSurface.FillPixels(0, 0, partialSurface.Width, partialSurface.Height, opaqueFillPixel);
        using var renderer = new GdiRenderSession(0);
        using GdiDrawingContext wholeGdi = CreateGdiContourContext(wholeSurface, renderer, 120, .35, -.25);
        using GdiDrawingContext partialGdi = CreateGdiContourContext(partialSurface, renderer, 120, .35, -.25);
        wholeFrame.Draw(wholeGdi, viewport);
        partialFrame.Draw(partialGdi, viewport);

        uint[] wholePixels = wholeSurface.ReadPixels();
        uint[] partialPixels = partialSurface.ReadPixels();
        int visiblePixelCount = 0;
        for (int index = 0; index < partialPixels.Length; index++)
        {
            if (partialPixels[index] == opaqueFillPixel) continue;
            visiblePixelCount++;
            Assert.That(partialPixels[index], Is.EqualTo(wholePixels[index]),
                $"The partial GDI clip must keep the whole-area gradient sample at pixel {index}.");
        }
        Assert.That(visiblePixelCount, Is.GreaterThan(0), "The partial clip should contain painted gradient pixels.");

        using var wholeVulkan = new VulkanDrawingContext(1.25, .35, -.25, viewport);
        using var partialVulkan = new VulkanDrawingContext(1.25, .35, -.25, viewport);
        wholeFrame.Draw(wholeVulkan, viewport);
        partialFrame.Draw(partialVulkan, viewport);
        var wholeImageView = wholeVulkan.Operations.Payloads<VulkanImageDraw>().Single();
        var partialImageView = partialVulkan.Operations.Payloads<VulkanImageDraw>().Single();
        VulkanImageDraw wholeImage = wholeImageView.Payload;
        VulkanImageDraw partialImage = partialImageView.Payload;
        Assert.That((wholeImage.Source.Width, wholeImage.Source.Height),
            Is.EqualTo(((int)wholeImageView.Bounds.Width, (int)wholeImageView.Bounds.Height)),
            "The whole Vulkan raster dimensions should match its pixel-snapped area.");
        Assert.That((partialImage.Source.Width, partialImage.Source.Height),
            Is.EqualTo(((int)partialImageView.Bounds.Width, (int)partialImageView.Bounds.Height)),
            "The partial Vulkan tile dimensions should match its pixel-snapped area.");
        Assert.That(partialImage.Source.Width * partialImage.Source.Height,
            Is.LessThan(wholeImage.Source.Width * wholeImage.Source.Height),
            "A partial clip should rasterise fewer pixels than the full gradient area.");

        int xOffset = (int)(partialImageView.Bounds.X - wholeImageView.Bounds.X);
        int yOffset = (int)(partialImageView.Bounds.Y - wholeImageView.Bounds.Y);
        Assert.That(partialImageView.Bounds.X - wholeImageView.Bounds.X, Is.EqualTo(xOffset));
        Assert.That(partialImageView.Bounds.Y - wholeImageView.Bounds.Y, Is.EqualTo(yOffset));
        for (int row = 0; row < partialImage.Source.Height; row++)
        {
            int partialRowOffset = row * partialImage.Source.Width * 4;
            int wholeRowOffset = ((yOffset + row) * wholeImage.Source.Width + xOffset) * 4;
            int rowLength = partialImage.Source.Width * 4;
            Assert.That(partialImage.Source.RgbaPixels.Slice(partialRowOffset, rowLength).ToArray(),
                Is.EqualTo(wholeImage.Source.RgbaPixels.Slice(wholeRowOffset, rowLength).ToArray()),
                $"Vulkan tile row {row} should preserve the whole-area gradient samples.");
        }
    }

    [Test]
    public void OpaqueGradientUsesOneShaderQuadWithFullAreaGeometryAfterClipping()
    {
        var bounds = new LogicalBounds(10, 5, 100, 40);
        var clip = new LogicalBounds(30, 10, 20, 20);
        var gradient = new CssGradient(CssGradientKind.Ellipse, .25, .75,
        [
            new(0, new RgbaColor(1, 2, 3, 255)),
            new(.4, new RgbaColor(20, 40, 60, 255)),
            new(1, new RgbaColor(200, 180, 160, 255))
        ]);

        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 140, 60));
        using (context.BeginControl(bounds, clip))
            GradientPainter.Draw(context, gradient, 0, 0, bounds.Width, bounds.Height, 0);

        var draw = context.Operations.Payloads<VulkanGradientDraw>().Single();
        Assert.That(draw.Bounds, Is.EqualTo(new PixelBounds(30, 10, 20, 20)));
        Assert.That(draw.Clip, Is.EqualTo(new PixelBounds(30, 10, 20, 20)));
        Assert.That(draw.Payload.Paint.IsRadial, Is.True);
        Assert.That(draw.Payload.Paint.StopCount, Is.EqualTo(3));
        Assert.That(draw.Payload.Paint.Geometry.X, Is.EqualTo(5));
        Assert.That(draw.Payload.Paint.Geometry.Y, Is.EqualTo(25));
        Assert.That(draw.Payload.Paint.Colours.X, Is.EqualTo(1 * 65536 + 2 * 256 + 3));
        Assert.That(draw.Payload.Paint.Offsets, Is.EqualTo(new Vector4(0, .4f, 1, 0)));
    }

    [Test]
    public void VulkanRecordsUniformRoundedGradientBoundsRelativeToCroppedVisibleOrigin()
    {
        var bounds = new LogicalBounds(10.25, 5.5, 40, 30);
        var clip = new LogicalBounds(13.5, 10, 20, 15);
        var gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(1, 2, 3, 255)),
            new(1, new RgbaColor(200, 180, 160, 255))
        ]);
        using var context = new VulkanDrawingContext(1.5, 0, 0,
            new LogicalBounds(0, 0, 100, 80));

        LogicalBounds visible;
        using (context.BeginControl(bounds, clip))
        {
            visible = context.GetVisiblePixelBounds(new LogicalBounds(0, 0, bounds.Width, bounds.Height));
            GradientPainter.Draw(context, gradient, 0, 0, bounds.Width, bounds.Height, 2.25);
        }

        VulkanGradientDraw draw = context.Operations.Payloads<VulkanGradientDraw>().Single().Payload;
        Assert.That(draw.Paint.IsRounded, Is.True);
        Assert.That(draw.Paint.IsRadial, Is.False);
        Assert.That(draw.Paint.RoundedRadius, Is.EqualTo(3.375f));
        Assert.That(draw.Paint.RoundedBounds.Z, Is.EqualTo((float)(bounds.Width * 1.5)));
        Assert.That(draw.Paint.RoundedBounds.W, Is.EqualTo((float)(bounds.Height * 1.5)));
        Assert.That(draw.Paint.RoundedBounds.X, Is.EqualTo(-visible.X * 1.5).Within(0.0001));
        Assert.That(draw.Paint.RoundedBounds.Y, Is.EqualTo(-visible.Y * 1.5).Within(0.0001));
    }

    [Test]
    public void TransformedGradientReplayKeepsRasterFallback()
    {
        var bounds = new LogicalBounds(0, 0, 32, 24);
        var gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(0, 0, 0, 255)),
            new(1, new RgbaColor(255, 255, 255, 255))
        ]);
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 100, 80));

        context.DrawTransformed(bounds, new DisplayTransform(1.5, 1.5, 3, 4),
            new LogicalBounds(0, 0, 100, 80), transformed =>
            {
                using (transformed.BeginControl(bounds))
                    GradientPainter.Draw(transformed, gradient, 0, 0, bounds.Width, bounds.Height, 0);
            });

        Assert.That(context.Operations.Payloads<VulkanGradientDraw>(), Is.Empty);
        Assert.That(context.Operations.Payloads<VulkanImageDraw>(), Is.Not.Empty);
    }

    [Test]
    public void NarrowGradientKeepsItsGreyCentrePixel()
    {
        // These stops remain distinct as floats, but the white stop rounds to the centre.
        var gradient = CssGradient.Linear(90,
        [
            new(.49999998, new RgbaColor(0, 0, 0, 255)),
            new(.50000002, new RgbaColor(255, 255, 255, 255))
        ]);
        var bounds = new LogicalBounds(0, 0, 101, 1);
        using var context = new VulkanDrawingContext(1, 0, 0, bounds);
        using (context.BeginControl(bounds))
            GradientPainter.Draw(context, gradient, 0, 0, bounds.Width, bounds.Height, 0);

        var tile = context.Operations.Payloads<VulkanImageDraw>().Single().Payload.Source;
        Assert.That(tile.RgbaPixels[50 * 4], Is.InRange(127, 128));
    }

    [Test]
    public void GradientHardStopKeepsTheSameColumnWhenTheClipMovesAcrossATile()
    {
        var bounds = new LogicalBounds(0, 0, 204, 4);
        var red = new RgbaColor(255, 0, 0, 255);
        var blue = new RgbaColor(0, 0, 255, 255);
        var gradient = CssGradient.Linear(90, [new(0, red), new(.9, red), new(.9, blue), new(1, blue)]);

        byte RedAtStop(LogicalBounds clip)
        {
            using var context = new VulkanDrawingContext(1.25, 0, 0, bounds);
            using (context.BeginControl(bounds, clip))
                GradientPainter.Draw(context, gradient, 0, 0, bounds.Width, bounds.Height, 0);

            const int column = 229;
            var tile = context.Operations.Payloads<VulkanImageDraw>().Single(image =>
                image.Bounds.X <= column && column < image.Bounds.X + image.Payload.Source.Width);
            return tile.Payload.Source.RgbaPixels[(column - (int)tile.Bounds.X) * 4];
        }

        Assert.That(RedAtStop(bounds), Is.EqualTo(RedAtStop(new LogicalBounds(180, 0, 24, 4))));
    }

    [Test]
    public void LargeGradientReusesStableTilesAcrossFractionalScaleScrollClips()
    {
        var anchor = new LogicalBounds(0, 0, 600, 322);
        var gradient = new CssGradient(CssGradientKind.Ellipse, .25, .3,
        [
            new(0, new RgbaColor(255, 255, 255, 254)),
            new(1, new RgbaColor(10, 40, 80, 255))
        ]);

        (PixelBounds Bounds, DecodedRasterImage Source)[] Render(LogicalBounds viewport)
        {
            using var context = new VulkanDrawingContext(1.25, 0, 0, viewport);
            using (context.BeginControl(anchor))
                GradientPainter.Draw(context, gradient, 0, 0, anchor.Width, anchor.Height, 0);

            return context.Operations.Payloads<VulkanImageDraw>()
                .Select(image => (image.Bounds, image.Payload.Source))
                .ToArray();
        }

        var whole = Render(anchor);
        var moved = Render(new LogicalBounds(100, 20, 500, 302));

        // Pixel edges at 125% are (125, 25) to (750, 403), including the rounded final row.
        Assert.That(moved.Sum(tile => tile.Source.Width * tile.Source.Height), Is.EqualTo(625 * 378));
        Assert.That(moved.Any(tile => whole.Any(original =>
            original.Bounds == tile.Bounds && ReferenceEquals(original.Source, tile.Source))), Is.True,
            "Scrolling should reuse at least one fully visible tile.");

        foreach (var tile in moved)
        {
            Assert.That(tile.Bounds.X, Is.GreaterThanOrEqualTo(125));
            Assert.That(tile.Bounds.Y, Is.GreaterThanOrEqualTo(25));

            var original = whole.Single(candidate =>
                tile.Bounds.X >= candidate.Bounds.X && tile.Bounds.Y >= candidate.Bounds.Y &&
                tile.Bounds.X + tile.Source.Width <= candidate.Bounds.X + candidate.Source.Width &&
                tile.Bounds.Y + tile.Source.Height <= candidate.Bounds.Y + candidate.Source.Height);
            int x = (int)(tile.Bounds.X - original.Bounds.X);
            int y = (int)(tile.Bounds.Y - original.Bounds.Y);
            int rowBytes = tile.Source.Width * 4;
            for (int row = 0; row < tile.Source.Height; row++)
            {
                int offset = ((y + row) * original.Source.Width + x) * 4;
                var expected = original.Source.RgbaPixels.Slice(offset, rowBytes);
                var actual = tile.Source.RgbaPixels.Slice(row * rowBytes, rowBytes);
                Assert.That(actual.SequenceEqual(expected), Is.True,
                    $"Scrolled tile {tile.Bounds} differs from the full gradient at row {row}.");
            }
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
                    foreground: new RgbaColor(1, 2, 3, 255), selectionBackground: new RgbColor(24, 85, 170),
                    bounds: new LogicalBounds(0, 5, 32, 20), hasFocus: false,
                    highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: null,
                    caretColour: new RgbaColor(1, 2, 3, 255), caretWidth: 1);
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
        var drawing = new CheckBoxDrawing(true, true, false, new RgbaColor(0, 0, 0, 255),
            new RgbaColor(0, 0, 0, 255), null, artwork);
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

        VulkanDrawOperation whiteFace = vulkan.Operations.Fills()
            .Single(fill => fill.Colour == new RgbaColor(255, 255, 255, 255));
        Assert.That(whiteFace.Bounds, Is.EqualTo(new PixelBounds(6, 6, 16, 16)));
        VulkanDrawOperation[] blackMarks = vulkan.Operations.Fills()
            .Where(fill => fill.Colour == new RgbaColor(0, 0, 0, 255) &&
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

        VulkanDrawOperation fill = context.Operations.Fills().Single();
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
        VulkanDrawOperation preciseFill = preciseVulkan.Operations.Fills().Single();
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
        var edge = new CapturedBorderEdge(1, new RgbaColor(255, 255, 255, 255));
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

        var contours = context.Operations.Payloads<VulkanRoundedBox>().ToArray();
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
        var edge = new CapturedBorderEdge(1, new RgbaColor(255, 255, 255, 255));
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
                new RgbaColor(255, 255, 255, 255), new RgbColor(0, 0, 0), new LogicalBounds(0, 16, 100, 80), true,
                highlightingSnapshot: null, caretVisualLine: -1, selectedForeground: null,
                caretColour: new RgbaColor(255, 255, 255, 255), caretWidth: 1);

        var editorView = context.Operations.Payloads<VulkanTextEditor>().Single();
        VulkanTextEditor editor = editorView.Payload;
        Assert.That(editorView.Bounds.Y, Is.EqualTo(20));
        Assert.That(editorView.Clip, Is.EqualTo(new PixelBounds(0, 47, 125, 25)));
        Assert.That(VulkanPaintResources.VisibleEditorRows(editor, editorView.Bounds, editorView.Clip), Is.EqualTo((1, 6)),
            "The partial clip shows rows 2–4; the renderer deliberately retains one row on each side.");
        Assert.That(VulkanPaintResources.VisibleEditorRows(editor, editorView.Bounds, default), Is.EqualTo((0, 0)));
        Assert.That(VulkanPaintResources.VisibleEditorRows(editor with { ScrollY = 986 },
            editorView.Bounds, editorView.Clip), Is.EqualTo((99, 100)));
        Assert.That(VulkanPaintResources.VisibleEditorRows(editor with { Scale = 0 },
            editorView.Bounds, editorView.Clip), Is.EqualTo((0, 0)));
    }

    private static GdiDrawingContext CreateGdiSelectionContext(GdiTextProofSurface surface)
    {
        var clientRect = new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height };
        return new GdiDrawingContext(surface.DeviceContext, 96, clientRect, null!, null!);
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
            context.DrawText("first\nignored", null, 8, new RgbaColor(1, 2, 3, 255), new LogicalBounds(0, 0, 20, 20));
        }

        Assert.That(context.Operations, Has.Count.EqualTo(2));
        VulkanDrawOperation fill = context.Operations[0];
        Assert.That(fill.Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(fill.Bounds, Is.EqualTo(new PixelBounds(24, 28, 20, 20)));
        Assert.That(fill.Clip, Is.EqualTo(new PixelBounds(22, 24, 20, 40)));
        VulkanText text = context.Operations.Payloads<VulkanText>().Single().Payload;
        Assert.That(text.Text, Is.EqualTo("first"));
        Assert.That(text.FontSize, Is.EqualTo(16));
        Assert.That(context.Operations[1].Clip, Is.EqualTo(new PixelBounds(22, 24, 20, 40)));
    }

    [Test]
    public void SiblingDrawingContextsKeepOneOrderedDestinationAfterTheirScopesClose()
    {
        using var surface = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 100, 80));
        VulkanDrawingContext content = surface.CreateSibling(0, 20, new LogicalBounds(0, 0, 100, 40));
        VulkanDrawingContext footer = surface.CreateSibling(0, 20, new LogicalBounds(0, 40, 100, 20));

        using (content)
        using (footer)
        {
            using (surface.BeginControl(new LogicalBounds(0, 0, 100, 10)))
                surface.FillRectangle(new LogicalBounds(0, 0, 100, 10), new RgbColor(1, 2, 3));
            using (content.BeginControl(new LogicalBounds(0, 0, 100, 10)))
                content.FillRectangle(new LogicalBounds(0, 0, 100, 10), new RgbColor(4, 5, 6));
            using (footer.BeginControl(new LogicalBounds(0, 40, 100, 10)))
                footer.FillRectangle(new LogicalBounds(0, 0, 100, 10), new RgbColor(7, 8, 9));
            using (surface.BeginControl(new LogicalBounds(0, 70, 100, 10)))
                surface.FillRectangle(new LogicalBounds(0, 0, 100, 10), new RgbColor(10, 11, 12));
        }

        VulkanDrawOperation[] fills = surface.Operations.Fills().ToArray();
        Assert.That(fills.Select(fill => fill.Colour), Is.EqualTo(new[]
        {
            new RgbaColor(1, 2, 3, 255), new RgbaColor(4, 5, 6, 255),
            new RgbaColor(7, 8, 9, 255), new RgbaColor(10, 11, 12, 255)
        }));
        Assert.That(fills.Select(fill => fill.Bounds.Y), Is.EqualTo(new[] { 0, 20, 60, 70 }));
    }

    [Test]
    public void SessionOperationListShrinksSparseFramesAndReleasesRecordedPayloads()
    {
        var operations = new List<VulkanDrawOperation>();
        RecordFills(operations, 100);
        int grownCapacity = operations.Capacity;
        Assert.That(grownCapacity, Is.GreaterThanOrEqualTo(100));
        VulkanRenderSession.ClearRecordedOperations(operations);
        Assert.That(operations.Capacity, Is.EqualTo(grownCapacity),
            "A full frame keeps its backing array for the next frame.");

        RecordFills(operations, 20);
        Assert.That(operations.Capacity, Is.EqualTo(grownCapacity));
        VulkanRenderSession.ClearRecordedOperations(operations);
        Assert.That(operations, Is.Empty);
        Assert.That(operations.Capacity, Is.Zero,
            "A frame using at most one quarter of the retained capacity releases the oversized array.");

        WeakReference imageReference = RecordImage(operations);
        Assert.That(operations, Has.Count.EqualTo(1));
        VulkanRenderSession.ClearRecordedOperations(operations);
        CollectGarbage();
        Assert.That(imageReference.IsAlive, Is.False,
            "Clearing the live session list releases image payloads from the previous frame.");

        WeakReference layoutReference = RecordPreparedText(operations);
        Assert.That(operations, Has.Count.EqualTo(1));
        VulkanRenderSession.ClearRecordedOperations(operations);
        CollectGarbage();
        Assert.That(layoutReference.IsAlive, Is.False,
            "Clearing the reusable operation list releases prepared text geometry from the previous frame.");

        RecordFills(operations, 5);
        VulkanRenderSession.ClearRecordedOperations(operations, releaseStorage: true);
        Assert.That(operations, Is.Empty);
        Assert.That(operations.Capacity, Is.Zero,
            "Retirement releases even a small backing array.");
    }

    private static void RecordFills(List<VulkanDrawOperation> operations, int count)
    {
        using var context = new VulkanDrawingContext(1, 0, 0,
            new LogicalBounds(0, 0, 100, 100), null, operations);
        using (context.BeginControl(new LogicalBounds(0, 0, 100, 100)))
        {
            for (int index = 0; index < count; index++)
                context.FillRectangle(new LogicalBounds(index, 0, 1, 1), RgbColor.White);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RecordImage(List<VulkanDrawOperation> operations)
    {
        var image = new DecodedRasterImage(1, 1, [1, 2, 3, 255]);
        using var context = new VulkanDrawingContext(1, 0, 0,
            new LogicalBounds(0, 0, 10, 10), null, operations);
        using (context.BeginControl(new LogicalBounds(0, 0, 10, 10)))
            context.DrawImage(image, new LogicalBounds(0, 0, 1, 1));
        return new WeakReference(image);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RecordPreparedText(List<VulkanDrawOperation> operations)
    {
        var layout = new PreparedTextLayout(10, 20, 10,
            [new PreparedTextLine(8, [new PreparedGlyph('P', 8, 0, 0, 0)])]);
        using var context = new VulkanDrawingContext(1, 0, 0,
            new LogicalBounds(0, 0, 10, 10), null, operations);
        using (context.BeginControl(new LogicalBounds(0, 0, 10, 10)))
            context.DrawPreparedText(layout, new RgbaColor(255, 255, 255, 255), new LogicalBounds(0, 0, 10, 10));
        return new WeakReference(layout);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    [Test]
    public void PreviewFrameTransformUsesPreviewOriginAndKeepsHostClip()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 500, 150));
        context.DrawTransformed(new LogicalBounds(0, 0, 300, 100), new DisplayTransform(1.5, 1.5, 0, 0),
            new LogicalBounds(0, 0, 350, 100), transformed =>
            {
                using (transformed.BeginControl(new LogicalBounds(200, 20, 50, 50)))
                {
                    transformed.DrawPreviewFrame(new PreviewFrame((drawing, viewport) =>
                    {
                        var preview = (VulkanDrawingContext)drawing;
                        preview.DrawTransformed(new LogicalBounds(10, 10, 20, 20),
                            new DisplayTransform(2, 2, -20, -20), viewport, child =>
                            {
                                using (child.BeginControl(new LogicalBounds(10, 10, 20, 20)))
                                    child.FillRectangle(new LogicalBounds(0, 0, 20, 20), RgbColor.White);
                            });
                    }), 100, 60);
                }
            });

        VulkanDrawOperation fill = context.Operations.Fills().Single();
        Assert.That(fill.Bounds, Is.EqualTo(new PixelBounds(210, 30, 20, 20)));
        Assert.That(VulkanPaintResources.MapPixelBounds(fill.Bounds, fill.DisplayTransform),
            Is.EqualTo(new PixelBounds(300, 30, 60, 60)));
        Assert.That(VulkanPaintResources.GetProjectedClip(fill), Is.EqualTo(new PixelBounds(300, 30, 50, 60)));
    }

    [Test]
    public void TransformedPreviewCannotDrawPastItsExposedParentPixels()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 100, 40));
        using (context.BeginControl(new LogicalBounds(0, 0, 40, 40)))
        {
            context.DrawPreviewFrame(new PreviewFrame((drawing, viewport) =>
            {
                drawing.DrawTransformed(new LogicalBounds(0, 0, 100, 40),
                    new DisplayTransform(1, 1, 30, 0), viewport, transformed =>
                    {
                        using (transformed.BeginControl(new LogicalBounds(0, 0, 100, 40)))
                        {
                            transformed.FillRectangle(new LogicalBounds(30, 0, 20, 20), RgbColor.White);
                            transformed.FillRectangle(new LogicalBounds(0, 20, 20, 20), RgbColor.White);
                        }
                    });
            }), 100, 40);
        }

        VulkanDrawOperation[] fills = context.Operations.Fills().ToArray();
        Assert.That(fills, Has.Length.EqualTo(2));
        Assert.That(fills.Select(fill => VulkanPaintResources.MapPixelBounds(fill.Bounds, fill.DisplayTransform)),
            Is.EqualTo(new[]
            {
                new PixelBounds(60, 0, 20, 20), new PixelBounds(30, 20, 20, 20)
            }));
        PixelBounds[] visibleBounds = fills.Select(fill => PixelBounds.Intersect(
            VulkanPaintResources.MapPixelBounds(fill.Bounds, fill.DisplayTransform),
            VulkanPaintResources.GetProjectedClip(fill))).ToArray();
        Assert.That(visibleBounds[0].IsEmpty, Is.True,
            "The translated child at x=60 has no destination pixels inside the 40px parent clip.");
        Assert.That(visibleBounds[1], Is.EqualTo(new PixelBounds(30, 20, 10, 20)),
            "The crossing child retains only the visible ten-pixel strip.");
    }

    [Test]
    public void TransformedReplayKeepsSourceCoordinatesAndProjectsSignedMappingAfterAnEarlierControl()
    {
        using var context = new VulkanDrawingContext(2, 3, 7, new LogicalBounds(0, 0, 100, 100));
        using (context.BeginControl(new LogicalBounds(1, 2, 5, 5)))
            context.FillRectangle(new LogicalBounds(0, 0, 2, 2), RgbColor.White);

        var transform = new DisplayTransform(-2, 1.5, 80, 5);
        context.DrawTransformed(new LogicalBounds(0, 0, 40, 40), transform,
            new LogicalBounds(0, 0, 100, 100), replay =>
            {
                using (replay.BeginControl(new LogicalBounds(0, 0, 40, 40)))
                {
                    replay.FillRectangle(new LogicalBounds(2, 3, 10, 8), RgbColor.White);
                    replay.DrawText("mirrored", null, 8, new RgbaColor(0, 0, 0, 255),
                        new LogicalBounds(0, 0, 30, 12));
                    replay.DrawImage(new DecodedRasterImage(1, 1, [20, 40, 60, 255]),
                        new LogicalBounds(5, 6, 8, 9));
                }
            });

        Assert.That(context.Operations, Has.Count.EqualTo(4));
        Assert.That(context.Operations[0].DisplayTransform, Is.EqualTo(DisplayTransform.Identity));
        VulkanDrawOperation transformedFill = context.Operations[1];
        Assert.That(transformedFill.Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(context.Operations[2].Payload, Is.TypeOf<VulkanText>());
        Assert.That(context.Operations[3].Payload, Is.TypeOf<VulkanImageDraw>());
        Assert.That(transformedFill.Bounds, Is.EqualTo(new PixelBounds(10, 20, 20, 16)));
        Assert.That(transformedFill.DisplayTransform, Is.EqualTo(new DisplayTransform(-2, 1.5, 178, 3)));
        Assert.That(transformedFill.Clip, Is.EqualTo(new PixelBounds(6, 14, 80, 80)));
        Assert.That(context.Operations[2].Bounds, Is.EqualTo(new PixelBounds(6, 14, 60, 24)));
        Assert.That(context.Operations[2].DisplayTransform, Is.EqualTo(transformedFill.DisplayTransform));
        Assert.That(context.Operations[3].DisplayTransform, Is.EqualTo(transformedFill.DisplayTransform));

        PixelBounds projected = VulkanPaintResources.MapPixelBounds(transformedFill.Bounds,
            transformedFill.DisplayTransform);
        Assert.That(projected, Is.EqualTo(new PixelBounds(118, 33, 40, 24)));
        Assert.That(VulkanPaintResources.GetProjectedClip(transformedFill),
            Is.EqualTo(new PixelBounds(6, 24, 160, 120)));
    }

    [Test]
    public void CancellingTransformsShareTheirRestrictiveHostClipWithoutAffectingOrdinaryDraws()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 100, 100));
        var layout = new PreparedTextLayout(10, 20, 10,
            [new PreparedTextLine(8, [new PreparedGlyph('P', 8, 0, 0, 0)])]);

        context.DrawTransformed(new LogicalBounds(0, 0, 100, 100), new DisplayTransform(2, 2, 0, 0),
            new LogicalBounds(30, 30, 20, 20), outer =>
            {
                outer.DrawTransformed(new LogicalBounds(0, 0, 100, 100), new DisplayTransform(0.5, 0.5, 0, 0),
                    new LogicalBounds(10, 10, 20, 20), inner =>
                    {
                        using (inner.BeginControl(new LogicalBounds(0, 0, 100, 100)))
                        {
                            inner.FillRectangle(new LogicalBounds(0, 0, 100, 100), RgbColor.White);
                            inner.DrawPreparedText(layout, new RgbaColor(255, 255, 255, 255),
                                new LogicalBounds(0, 0, 100, 100));
                        }
                    });
            });

        using (context.BeginControl(new LogicalBounds(0, 0, 100, 100)))
            context.FillRectangle(new LogicalBounds(0, 0, 100, 100), RgbColor.White);

        Assert.That(context.Operations, Has.Count.EqualTo(3));
        VulkanDrawOperation transformedFill = context.Operations[0];
        VulkanDrawOperation transformedText = context.Operations[1];
        VulkanDrawOperation ordinaryFill = context.Operations[2];
        Assert.That(transformedFill.Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(transformedText.Kind, Is.EqualTo(VulkanDrawKind.PreparedText));
        Assert.That(ordinaryFill.Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(transformedFill.ReplayTransform, Is.Not.Null);
        Assert.That(transformedFill.ReplayTransform, Is.SameAs(transformedText.ReplayTransform));
        Assert.That(transformedFill.DisplayTransform, Is.EqualTo(DisplayTransform.Identity));
        Assert.That(VulkanPaintResources.GetProjectedClip(transformedFill), Is.EqualTo(new PixelBounds(30, 30, 20, 20)));
        Assert.That(ordinaryFill.ReplayTransform, Is.Null);
        Assert.That(ordinaryFill.DisplayTransform, Is.EqualTo(DisplayTransform.Identity));
        Assert.That(VulkanPaintResources.GetProjectedClip(ordinaryFill),
            Is.EqualTo(new PixelBounds(0, 0, 100, 100)));
    }

    [Test]
    public void ZeroScaleTransformedReplayDoesNotInvokeTheCallback()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 20, 20));
        bool replayed = false;

        context.DrawTransformed(new LogicalBounds(0, 0, 10, 10), new DisplayTransform(0, 1, 0, 0),
            new LogicalBounds(0, 0, 20, 20), _ => replayed = true);

        Assert.That(replayed, Is.False);
        Assert.That(context.Operations, Is.Empty);
    }

    [Test]
    public void VulkanFramebufferScissorKeepsPixelsCoveredAtFractionalEdges()
    {
        Assert.That(VulkanPaintResources.GetFramebufferPixelIndex(0.75, 10), Is.EqualTo(1));
        Assert.That(VulkanPaintResources.GetFramebufferPixelIndex(1.75, 10), Is.EqualTo(2));
        Assert.That(VulkanPaintResources.GetFramebufferPixelIndex(1.5, 10), Is.EqualTo(1),
            "A pixel centre on the right edge is excluded.");
        Assert.That(VulkanPaintResources.GetFramebufferPixelIndex(-0.75, 10), Is.Zero);
        Assert.That(VulkanPaintResources.GetFramebufferPixelIndex(10.75, 10), Is.EqualTo(10));
    }

    [Test]
    public void ReflectedHostedControlIsRejectedWhileRecordingTheCallback()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 40, 40));
        var registration = new HostedVulkanRegistration(_ => { }, _ => { }, _ => { });

        NotSupportedException error = Assert.Throws<NotSupportedException>(() =>
            context.DrawTransformed(new LogicalBounds(0, 0, 20, 20), new DisplayTransform(-1, 1, 20, 0),
                new LogicalBounds(0, 0, 40, 40), child =>
                {
                    using (child.BeginControl(new LogicalBounds(0, 0, 20, 20)))
                        ((VulkanDrawingContext)child).AddHostedCallback(registration);
                }))!;

        Assert.That(error.Message, Does.Contain("cannot be reflected"));
        Assert.That(context.Operations, Is.Empty, "A rejected callback must not be recorded for later rendering.");
    }

    [Test]
    public void EmptyClippedOperationsAreOmittedAndDrawingOutsideScopeIsRejected()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 5, 5));
        Assert.Throws<InvalidOperationException>(() => context.FillRectangle(new LogicalBounds(0, 0, 1, 1), RgbColor.White));
        using (context.BeginControl(new LogicalBounds(0, 0, 5, 5)))
            context.DrawText("outside", null, 8, new RgbaColor(255, 255, 255, 255), new LogicalBounds(8, 8, 1, 1));
        Assert.That(context.Operations, Is.Empty);
    }

    [Test]
    public void FailedControlClipConversionLeavesTheContextAvailable()
    {
        using var context = new VulkanDrawingContext(2, 0, 0, new LogicalBounds(0, 0, 80, 60));
        var bounds = new LogicalBounds(0, 0, 20, 10);
        var oversizedCorner = new RoundedCornerRadii(double.MaxValue, double.MaxValue);
        var invalidAtScale = new RoundedBoxContour(bounds, oversizedCorner, oversizedCorner,
            oversizedCorner, oversizedCorner);

        Assert.Throws<ArgumentOutOfRangeException>(() => context.BeginControl(bounds, bounds, invalidAtScale));

        using (context.BeginControl(bounds))
            context.FillRectangle(new LogicalBounds(0, 0, 5, 5), RgbColor.White);

        Assert.That(context.Operations, Has.Count.EqualTo(1));
        Assert.That(context.Operations[0].Bounds, Is.EqualTo(new PixelBounds(0, 0, 10, 10)));
    }

    [Test]
    public void ReusedControlScopeKeepsRecordedStateWhenDrawingThrowsBeforeSibling()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 80, 60));
        var firstBounds = new LogicalBounds(2, 3, 30, 20);
        var firstClip = new LogicalBounds(3, 4, 20, 15);
        RoundedBoxContour outer = RoundedBoxContour.FromUniformRadius(firstBounds, 8);
        RoundedBoxContour inner = RoundedBoxContour.FromUniformRadius(new LogicalBounds(5, 6, 12, 8), 3);
        var failure = new InvalidOperationException("Control replay failed.");
        IDisposable? firstScope = null;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
        {
            IDisposable scope = context.BeginControl(firstBounds, firstClip, outer);
            firstScope = scope;
            using (scope)
            {
                using (context.BeginRoundedClip(inner))
                {
                    context.FillRectangle(new LogicalBounds(0, 0, 10, 10), RgbColor.White);
                    throw failure;
                }
            }
        })!;

        Assert.That(thrown, Is.SameAs(failure));
        VulkanDrawOperation recordedBeforeSibling = context.Operations.Single();
        Assert.That(recordedBeforeSibling.Bounds, Is.EqualTo(new PixelBounds(2, 3, 10, 10)));
        Assert.That(recordedBeforeSibling.Clip, Is.EqualTo(new PixelBounds(3, 4, 20, 15)));
        Assert.That(recordedBeforeSibling.RoundedClip, Is.Not.Null);
        var siblingBounds = new LogicalBounds(40, 10, 20, 15);
        var siblingClip = new LogicalBounds(42, 12, 8, 8);
        IDisposable siblingScope = context.BeginControl(siblingBounds, siblingClip);

        Assert.That(siblingScope, Is.SameAs(firstScope), "the context reuses its lazily created flat scope");
        using (siblingScope)
            context.FillRectangle(new LogicalBounds(0, 0, 5, 5), RgbColor.White);

        Assert.That(context.Operations, Has.Count.EqualTo(2));
        VulkanDrawOperation firstAfterSibling = context.Operations[0];
        Assert.That(firstAfterSibling, Is.EqualTo(recordedBeforeSibling),
            "the reused scope must not change the first operation already stored in the context");
        VulkanDrawOperation sibling = context.Operations[1];
        Assert.That(sibling.Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(sibling.Bounds, Is.EqualTo(new PixelBounds(40, 10, 5, 5)));
        Assert.That(sibling.Clip, Is.EqualTo(new PixelBounds(42, 12, 8, 8)));
        Assert.That(sibling.RoundedClip, Is.Null);
    }

    [Test]
    public void OpacityGroupRecordsNestedBoundsAndKeepsReplayOperationsInOrder()
    {
        using var context = new VulkanDrawingContext(1.5, 0.25, -0.25, new LogicalBounds(0, 0, 80, 60));
        context.DrawOpacityGroup(new LogicalBounds(5, 6, 30, 20), 0.5, () =>
        {
            using (context.BeginControl(new LogicalBounds(5, 6, 30, 20)))
                context.FillRectangle(new LogicalBounds(0, 0, 10, 10), RgbColor.White);

            context.DrawOpacityGroup(new LogicalBounds(10, 11, 8, 7), 0.25, () =>
            {
                using (context.BeginControl(new LogicalBounds(10, 11, 8, 7)))
                    context.FillRectangle(new LogicalBounds(1, 1, 2, 2), RgbColor.White);
            });
        });

        Assert.That(context.Operations, Has.Count.EqualTo(6));
        Assert.That(context.Operations[0].Payload, Is.TypeOf<VulkanOpacityGroupBegin>());
        Assert.That(context.Operations[0].Bounds, Is.EqualTo(new PixelBounds(8, 9, 45, 30)));
        Assert.That(((VulkanOpacityGroupBegin)context.Operations[0].Payload!).Opacity, Is.EqualTo(0.5f));
        Assert.That(context.Operations[1].Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(context.Operations[2].Payload, Is.TypeOf<VulkanOpacityGroupBegin>());
        Assert.That(context.Operations[2].Bounds, Is.EqualTo(new PixelBounds(15, 16, 12, 11)));
        Assert.That(context.Operations[3].Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(context.Operations[4].Payload, Is.TypeOf<VulkanOpacityGroupEnd>());
        Assert.That(context.Operations[5].Payload, Is.TypeOf<VulkanOpacityGroupEnd>());
    }

    [Test]
    public void OpacityGroupRejectsInvalidValuesAndClipsToVisiblePixels()
    {
        using var context = new VulkanDrawingContext(2, 0.25, 0.25, new LogicalBounds(0, 0, 10, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.DrawOpacityGroup(
            new LogicalBounds(0, 0, 1, 1), double.NaN, static () => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.DrawOpacityGroup(
            new LogicalBounds(0, 0, 1, 1), 1.1, static () => { }));

        bool replayed = false;
        context.DrawOpacityGroup(new LogicalBounds(8, 8, 10, 10), 0.5, () => replayed = true);

        var groupView = context.Operations.Payloads<VulkanOpacityGroupBegin>().Single();
        VulkanOpacityGroupBegin group = groupView.Payload;
        Assert.That(replayed, Is.True);
        Assert.That(groupView.Bounds, Is.EqualTo(new PixelBounds(17, 17, 4, 4)));
        Assert.That(groupView.Clip, Is.EqualTo(groupView.Bounds));
    }

    [Test]
    public void FullAndZeroOpacityDoNotAddGroupOperations()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 10, 10));
        int replayCount = 0;

        context.DrawOpacityGroup(new LogicalBounds(0, 0, 10, 10), 1, () => replayCount++);
        context.DrawOpacityGroup(new LogicalBounds(0, 0, 10, 10), 0, () => replayCount++);

        Assert.That(replayCount, Is.EqualTo(1));
        Assert.That(context.Operations, Is.Empty);
    }

    [Test]
    public void OpacityGroupClosesItsRecordedScopeWhenReplayThrows()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 10, 10));
        Assert.Throws<InvalidOperationException>(() => context.DrawOpacityGroup(
            new LogicalBounds(1, 1, 5, 5), 0.5, static () => throw new InvalidOperationException("replay failed")));

        Assert.That(context.Operations, Has.Count.EqualTo(2));
        Assert.That(context.Operations[0].Payload, Is.TypeOf<VulkanOpacityGroupBegin>());
        Assert.That(context.Operations[1].Payload, Is.TypeOf<VulkanOpacityGroupEnd>());
    }

    [Test]
    public void BlurGroupRecordsProjectedSupportAndReplayedForegroundInOrder()
    {
        using var context = new VulkanDrawingContext(2, 0.25, 0.25, new LogicalBounds(0, 0, 40, 30));
        LogicalBounds bounds = new(2, 3, 12, 10);
        LogicalBounds clip = new(1, 2, 20, 15);
        RoundedBoxContour panel = RoundedBoxContour.FromUniformRadius(bounds, 2);
        var group = new BlurGroup(bounds, clip, panel, 3, 4, 0, 0, 0.6);

        context.DrawBlurGroup(group, replay =>
        {
            using (replay.BeginControl(bounds))
                replay.FillRectangle(new LogicalBounds(0, 0, 4, 4), RgbColor.White);
        });

        Assert.That(context.Operations, Has.Count.EqualTo(3));
        var markerView = context.Operations.Payloads<VulkanBlurGroupBegin>().Single();
        VulkanBlurGroupBegin marker = markerView.Payload;
        Assert.That(markerView.Bounds, Is.EqualTo(new PixelBounds(5, 7, 24, 20)));
        Assert.That(markerView.Clip, Is.EqualTo(new PixelBounds(3, 5, 40, 30)));
        Assert.That(marker.FilterX, Is.EqualTo(6));
        Assert.That(marker.FilterY, Is.EqualTo(8));
        Assert.That(marker.Opacity, Is.EqualTo(0.6f));
        Assert.That(marker.Panel.Bounds, Is.EqualTo(new LogicalBounds(5, 7, 24, 20)));
        Assert.That(context.Operations[1].Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(context.Operations[2].Payload, Is.TypeOf<VulkanBlurGroupEnd>());
    }

    [Test]
    public void BlurGroupReplaysForegroundIntoDeclaredSourceBoundsOutsideTheWindow()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 20, 20));
        LogicalBounds output = new(4, 4, 8, 8);
        LogicalBounds source = new(-3, -2, 20, 18);
        RoundedBoxContour panel = RoundedBoxContour.FromUniformRadius(output, 2);

        context.DrawBlurGroup(new BlurGroup(output, new LogicalBounds(0, 0, 20, 20), panel,
            2, 2, 0, 0, 1, SourceBounds: source), replay =>
        {
            using (replay.BeginControl(new LogicalBounds(-2, 1, 8, 8)))
                replay.FillRectangle(new LogicalBounds(-2, 1, 8, 8), RgbColor.White);

            LogicalBounds nestedOutput = new(-2, 1, 4, 4);
            RoundedBoxContour nestedPanel = RoundedBoxContour.FromUniformRadius(nestedOutput, 1);
            replay.DrawBlurGroup(new BlurGroup(nestedOutput, source, nestedPanel, 1, 1, 0, 0, 1), child =>
            {
                using (child.BeginControl(nestedOutput))
                    child.FillRectangle(nestedOutput, RgbColor.White);
            });
        });

        var markers = context.Operations.Payloads<VulkanBlurGroupBegin>().ToArray();
        var marker = markers[0];
        VulkanDrawOperation foreground = context.Operations.Fills().First();
        var nested = markers[1];
        Assert.That(marker.Bounds, Is.EqualTo(new PixelBounds(4, 4, 8, 8)));
        Assert.That(marker.Payload.SourceBounds, Is.EqualTo(new PixelBounds(-3, -2, 20, 18)));
        Assert.That(foreground.Clip, Is.EqualTo(new PixelBounds(-2, 1, 8, 8)));
        Assert.That(foreground.Bounds.X, Is.LessThan(0));
        Assert.That(nested.Bounds, Is.EqualTo(new PixelBounds(-2, 1, 4, 4)));
    }

    [Test]
    public void BlurGroupRejectsInvalidSigmaAndOpacity()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 10, 10));
        LogicalBounds bounds = new(1, 1, 5, 5);
        RoundedBoxContour panel = RoundedBoxContour.FromUniformRadius(bounds, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => context.DrawBlurGroup(
            new BlurGroup(bounds, bounds, panel, double.NaN, 0, 0, 0, 1), static _ => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.DrawBlurGroup(
            new BlurGroup(bounds, bounds, panel, 0, 0, 0, 0, 1.1), static _ => { }));
    }

    [Test]
    public void BlurGroupBoundsAndShaderSigmaStayFiniteForVeryLargeBlurValues()
    {
        using var context = new VulkanDrawingContext(2, 0.25, 0.25, new LogicalBounds(0, 0, 10, 10));
        LogicalBounds bounds = new(1, 1, 5, 5);
        RoundedBoxContour panel = RoundedBoxContour.FromUniformRadius(bounds, 1);
        context.DrawBlurGroup(new BlurGroup(bounds, bounds, panel, double.MaxValue / 3, 0, 0, 0, 1),
            static _ => { });

        var marker = context.Operations.Payloads<VulkanBlurGroupBegin>().Single();
        Assert.That(marker.Payload.FilterX, Is.EqualTo(1.0e20f));
        Assert.That(float.IsFinite(marker.Bounds.X + marker.Bounds.Width), Is.True);
    }

    [Test]
    public void OpacityGroupPlanClipsNestedTargetsBeforeAnyNativeAllocation()
    {
        var outerBounds = new PixelBounds(10, 12, 40, 30);
        var innerBounds = new PixelBounds(0, 20, 25, 20);
        VulkanDrawOperation[] operations =
        [
            VulkanDrawOperation.WithPayload(outerBounds, outerBounds, new VulkanOpacityGroupBegin(0.7f)),
            VulkanDrawOperation.Fill(new PixelBounds(10, 12, 2, 2), outerBounds, new RgbaColor(255, 255, 255, 255)),
            VulkanDrawOperation.WithPayload(innerBounds, innerBounds, new VulkanOpacityGroupBegin(0.4f)),
            VulkanDrawOperation.Fill(innerBounds, innerBounds, new RgbaColor(255, 0, 0, 255)),
            VulkanDrawOperation.WithPayload(outerBounds, outerBounds, new VulkanOpacityGroupEnd()),
            VulkanDrawOperation.WithPayload(outerBounds, outerBounds, new VulkanOpacityGroupEnd())
        ];

        List<VulkanOpacityGroupPlan.Item> plan = VulkanOpacityGroupPlan.Create(operations,
            new PixelBounds(0, 0, 100, 100));
        VulkanOpacityGroupPlan.Group outer = plan.Single().Group!;
        VulkanOpacityGroupPlan.Group inner = outer.Items.Single(item => item.Group is not null).Group!;

        int outerFill = outer.Items.Single(item => item.Group is null).OperationIndex;
        int innerFill = inner.Items.Single().OperationIndex;
        Assert.That(operations[outerFill].Colour, Is.EqualTo(new RgbaColor(255, 255, 255, 255)));
        Assert.That(operations[innerFill].Colour, Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
        Assert.That(outer.VisibleBounds, Is.EqualTo(outerBounds));
        Assert.That(inner.VisibleBounds, Is.EqualTo(new PixelBounds(10, 20, 15, 20)));
        Assert.That(outer.Target, Is.Null);
        Assert.That(inner.Target, Is.Null);
    }

    [Test]
    public void TransformedClippedGroupPlanKeepsShapeClipAlignedWithItsChild()
    {
        var viewport = new LogicalBounds(0, 0, 100, 80);
        using var context = new VulkanDrawingContext(2, 1, 2, viewport);
        var bounds = new LogicalBounds(4, 6, 20, 10);
        var contour = new ShapeContour([(4, 6), (24, 6), (4, 16)]);
        var transform = new DisplayTransform(1.5, 0.5, 7, -3);

        context.DrawTransformed(viewport, transform, viewport, replay =>
        {
            replay.DrawClippedGroup(bounds, contour, () =>
            {
                using var control = replay.BeginControl(viewport);
                replay.FillRectangle(bounds, RgbColor.White);
            });
        });

        var group = VulkanOpacityGroupPlan.Create(context.Operations, new PixelBounds(0, 0, 200, 160)).Single().Group!;
        VulkanDrawOperation child = context.Operations[group.Items.Single().OperationIndex];
        PixelBounds projectedChild = VulkanPaintResources.MapPixelBounds(child.Bounds, child.DisplayTransform);
        Assert.That(projectedChild, Is.EqualTo(new PixelBounds(28, 4, 60, 10)));
        Assert.That(group.VisibleBounds, Is.EqualTo(projectedChild));

        // At y = 6 the projected triangle's diagonal crosses the fill at x = 76.
        Assert.That(group.ShapeClip, Is.Not.Null);
        Assert.That(group.ShapeClip!.Contains(75, 6), Is.True);
        Assert.That(group.ShapeClip.Contains(77, 6), Is.False);
    }

    [Test]
    public void OpacityGroupPlanRejectsHostedVulkanBeforeTargetPreparation()
    {
        var bounds = new PixelBounds(4, 5, 20, 12);
        VulkanDrawOperation[] operations =
        [
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanOpacityGroupBegin(0.5f)),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanHostedCallback(null!, 1)),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanOpacityGroupEnd())
        ];

        Assert.Throws<NotSupportedException>(() => VulkanOpacityGroupPlan.Create(operations,
            new PixelBounds(0, 0, 100, 100)));
    }

    [Test]
    public void BlurGroupPlanKeepsBlurSigmaAndClipsItsVisibleTarget()
    {
        var bounds = new PixelBounds(4, 5, 30, 22);
        var clip = new PixelBounds(9, 8, 20, 20);
        var panel = RoundedBoxContour.FromUniformRadius(new LogicalBounds(10, 10, 12, 10), 3);
        var contract = new BlurGroup(new LogicalBounds(2, 2, 15, 11), new LogicalBounds(4.5, 4, 10, 10),
            panel, 3, 4, 0, 0, 0.65);
        VulkanDrawOperation[] operations =
        [
            VulkanDrawOperation.WithPayload(bounds, clip,
                new VulkanBlurGroupBegin(contract, panel, 3, 4, 0, 0, 0.65f)),
            VulkanDrawOperation.Fill(bounds, clip, new RgbaColor(255, 255, 255, 255)),
            VulkanDrawOperation.WithPayload(bounds, clip, new VulkanBlurGroupEnd())
        ];

        List<VulkanOpacityGroupPlan.Item> plan = VulkanOpacityGroupPlan.Create(operations,
            new PixelBounds(0, 0, 100, 100));
        VulkanOpacityGroupPlan.Group group = plan.Single().Group!;

        Assert.That(group.VisibleBounds, Is.EqualTo(new PixelBounds(9, 8, 20, 19)));
        Assert.That(group.SourceBounds, Is.EqualTo(group.VisibleBounds));
        Assert.That(group.Blur!.FilterX, Is.EqualTo(3));
        Assert.That(group.Blur.FilterY, Is.EqualTo(4));
        Assert.That(group.Target, Is.Null);
    }

    [Test]
    public void BlurGroupPlanKeepsOffscreenForegroundSourceAndClipsBackdropToWindow()
    {
        var viewport = new PixelBounds(0, 0, 100, 80);
        var output = new PixelBounds(20, 15, 30, 20);
        var source = new PixelBounds(-8, 4, 70, 48);
        var backdropClip = new PixelBounds(30, 15, 10, 20);
        var nestedOutput = new PixelBounds(5, 8, 12, 10);
        var panel = RoundedBoxContour.FromUniformRadius(new LogicalBounds(20, 15, 30, 20), 3);
        var contract = new BlurGroup(new LogicalBounds(20, 15, 30, 20), new LogicalBounds(0, 0, 100, 80),
            panel, 0, 0, 2, 2, 1, SourceBounds: new LogicalBounds(-8, 4, 70, 48),
            BackdropClip: new LogicalBounds(30, 15, 10, 20));
        VulkanDrawOperation[] operations =
        [
            VulkanDrawOperation.WithPayload(output, viewport,
                new VulkanBlurGroupBegin(contract, panel, 0, 0, 2, 2, 1, source, backdropClip)),
            VulkanDrawOperation.Fill(source, source, new RgbaColor(255, 255, 255, 255)),
            VulkanDrawOperation.WithPayload(nestedOutput, viewport, new VulkanOpacityGroupBegin(0.5f)),
            VulkanDrawOperation.Fill(nestedOutput, viewport, new RgbaColor(255, 0, 0, 255)),
            VulkanDrawOperation.WithPayload(nestedOutput, viewport, new VulkanOpacityGroupEnd()),
            VulkanDrawOperation.WithPayload(output, viewport, new VulkanBlurGroupEnd())
        ];

        VulkanOpacityGroupPlan.Group group = VulkanOpacityGroupPlan.Create(operations, viewport)
            .Single(item => item.Group is not null).Group!;
        VulkanOpacityGroupPlan.Group nested = group.Items.Single(item => item.Group is not null).Group!;

        Assert.That(group.VisibleBounds, Is.EqualTo(output));
        Assert.That(group.SourceBounds, Is.EqualTo(source));
        Assert.That(nested.VisibleBounds, Is.EqualTo(nestedOutput));
        Assert.That(group.BackdropSampleBounds, Is.EqualTo(new PixelBounds(30, 15, 10, 20)));
    }

    [Test]
    public void EmptyBackdropGroupKeepsItsPanelAndUsesEarlierSiblingsAsPrefix()
    {
        var bounds = new PixelBounds(0, 0, 60, 50);
        var panel = RoundedBoxContour.FromUniformRadius(new LogicalBounds(20, 15, 12, 10), 3);
        var contract = new BlurGroup(new LogicalBounds(0, 0, 60, 50), new LogicalBounds(0, 0, 60, 50),
            panel, 0, 0, 2, 3, 1);
        VulkanDrawOperation[] operations =
        [
            VulkanDrawOperation.Fill(new PixelBounds(1, 1, 5, 5), bounds, new RgbaColor(255, 0, 0, 255)),
            VulkanDrawOperation.WithPayload(bounds, bounds,
                new VulkanBlurGroupBegin(contract, panel, 0, 0, 2, 3, 1)),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanBlurGroupEnd())
        ];

        List<VulkanOpacityGroupPlan.Item> plan = VulkanOpacityGroupPlan.Create(operations, bounds);
        VulkanOpacityGroupPlan.Group group = plan.Single(item => item.Group is not null).Group!;

        Assert.That(group.Items, Is.Empty);
        Assert.That(group.BackdropItems, Is.SameAs(plan));
        Assert.That(group.BackdropPrefixCount, Is.EqualTo(1));
        Assert.That(group.IsRootLevel, Is.True);
        Assert.That(group.BackdropSampleBounds, Is.EqualTo(new PixelBounds(20, 15, 12, 10)));
    }

    [Test]
    public void BackdropGroupRejectsOnlyHostedControlsThatIntersectItsSampleRegion()
    {
        var bounds = new PixelBounds(0, 0, 60, 50);
        var panel = RoundedBoxContour.FromUniformRadius(new LogicalBounds(20, 15, 12, 10), 3);
        var contract = new BlurGroup(new LogicalBounds(0, 0, 60, 50), new LogicalBounds(0, 0, 60, 50),
            panel, 0, 0, 2, 3, 1);
        VulkanDrawOperation[] disjointHost =
        [
            VulkanDrawOperation.Fill(new PixelBounds(12, 14, 6, 6), bounds, new RgbaColor(255, 0, 0, 255)),
            VulkanDrawOperation.WithPayload(new PixelBounds(14, 16, 2, 2), bounds,
                new VulkanHostedCallback(null!, 1)),
            VulkanDrawOperation.WithPayload(bounds, bounds,
                new VulkanBlurGroupBegin(contract, panel, 0, 0, 2, 3, 1)),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanBlurGroupEnd())
        ];
        VulkanDrawOperation[] intersectingHost =
        [
            VulkanDrawOperation.WithPayload(new PixelBounds(21, 17, 2, 2), bounds,
                new VulkanHostedCallback(null!, 1)),
            VulkanDrawOperation.WithPayload(bounds, bounds,
                new VulkanBlurGroupBegin(contract, panel, 0, 0, 2, 3, 1)),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanBlurGroupEnd())
        ];

        Assert.DoesNotThrow(() => VulkanOpacityGroupPlan.Create(disjointHost, bounds));
        Assert.Throws<NotSupportedException>(() => VulkanOpacityGroupPlan.Create(intersectingHost, bounds));
    }

    [Test]
    public void OpacityGroupPlanOmitsEmptyGroupsIncludingEmptyNestedBranches()
    {
        var bounds = new PixelBounds(4, 5, 20, 12);
        VulkanDrawOperation[] operations =
        [
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanOpacityGroupBegin(0.5f)),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanOpacityGroupBegin(0.5f)),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanOpacityGroupEnd()),
            VulkanDrawOperation.WithPayload(bounds, bounds, new VulkanOpacityGroupEnd())
        ];

        List<VulkanOpacityGroupPlan.Item> plan = VulkanOpacityGroupPlan.Create(operations,
            new PixelBounds(0, 0, 100, 100));

        Assert.That(plan, Is.Empty);
    }

    [Test]
    public void OpacityGroupMemoryLayoutAlignsSharedAllocationOffsetsAndIntersectsMemoryTypes()
    {
        MemoryRequirements[] requirements =
        [
            new() { Size = 7, Alignment = 8, MemoryTypeBits = 0b111 },
            new() { Size = 11, Alignment = 16, MemoryTypeBits = 0b011 },
            new() { Size = 3, Alignment = 4, MemoryTypeBits = 0b101 }
        ];

        VulkanOpacityGroupPlan.MemoryLayout layout = VulkanOpacityGroupPlan.CreateMemoryLayout(requirements);

        Assert.That(layout.Offsets, Is.EqualTo(new ulong[] { 0, 16, 28 }));
        Assert.That(layout.Size, Is.EqualTo(31));
        Assert.That(layout.MemoryTypeBits, Is.EqualTo(0b001u));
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
        VulkanDrawOperation left = context.Operations[0];
        Assert.That(left.Bounds, Is.EqualTo(new PixelBounds(5, 22, 15, 4)));
        Assert.That(left.Clip, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
        var top = context.Operations.Payloads<VulkanRoundedBox>().First();
        Assert.That(top.Bounds, Is.EqualTo(new PixelBounds(22, 5, 4, 15)));
        Assert.That(top.Clip, Is.EqualTo(new PixelBounds(10, 10, 20, 20)));
        var corner = context.Operations.Payloads<VulkanRoundedBox>().Last();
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
        VulkanDrawOperation fill = context.Operations[0];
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
        var roundedView = context.Operations.Payloads<VulkanRoundedBox>().Single();
        VulkanRoundedBox rounded = roundedView.Payload;
        Assert.That(roundedView.Bounds, Is.EqualTo(new PixelBounds(-1, -1, 3, 3)),
            "negative half-pixel edges round away from zero before the extent is subtracted");
        Assert.That(roundedView.Clip, Is.EqualTo(new PixelBounds(0, 0, 6, 6)));
        Assert.That(rounded.Radius, Is.EqualTo(0.5f));
        Assert.That(rounded.BorderWidth, Is.EqualTo(0.5f));
        Assert.That(roundedView.RoundedClip, Is.EqualTo(new RoundedBoxContour(new LogicalBounds(1, 1, 3, 3),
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
                context.DrawText("plain", null, 10, new RgbaColor(255, 255, 255, 255), new LogicalBounds(1, 6, 20, 10));
                context.DrawPreparedText(layout, new RgbaColor(255, 255, 255, 255), new LogicalBounds(1, 16, 20, 10));
                context.DrawInlinePreparedText(layout, [], [], new LogicalBounds(1, 26, 20, 10));
                context.DrawEditableTextLine("edit", 10, new RgbaColor(255, 255, 255, 255), new LogicalBounds(1, 36, 20, 10),
                    false, null, FontWeight.Normal, new RgbaColor(255, 255, 255, 255), 1);
                context.DrawTextEditor(textEditorGeometry, "x", 0, 0, 0, 0, new RgbaColor(255, 255, 255, 255), new RgbColor(0, 0, 0),
                    new LogicalBounds(1, 40, 20, 10), false, null, -1, null, new RgbaColor(255, 255, 255, 255), 1);
                context.DrawImage(image, new LogicalBounds(25, 1, 4, 4));
            }
            context.DrawText("after", null, 10, new RgbaColor(255, 255, 255, 255), new LogicalBounds(1, 16, 20, 10));
        }

        Assert.That(context.Operations, Has.Count.EqualTo(8));
        Assert.That(context.Operations.Take(7).All(operation => operation.RoundedClip ==
            contour with { Bounds = new LogicalBounds(0, 0, 40, 40) }), Is.True);
        Assert.That(context.Operations.Take(7).All(operation =>
            ReferenceEquals(operation.RoundedClipReference, context.Operations[0].RoundedClipReference)), Is.True,
            "operations in one rounded scope share its captured contour");
        Assert.That(context.Operations[0].Kind, Is.EqualTo(VulkanDrawKind.Fill));
        Assert.That(context.Operations[1].Payload, Is.TypeOf<VulkanText>());
        Assert.That(context.Operations[2].Kind, Is.EqualTo(VulkanDrawKind.PreparedText));
        Assert.That(context.Operations[3].Payload, Is.TypeOf<VulkanPreparedInlineText>());
        Assert.That(context.Operations[4].Payload, Is.TypeOf<VulkanEditableLine>());
        Assert.That(context.Operations[5].Payload, Is.TypeOf<VulkanTextEditor>());
        Assert.That(context.Operations[6].Payload, Is.TypeOf<VulkanImageDraw>());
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
        paragraph.LocalStyle.Set(StyleProperties.Color, new RgbaColor(20, 30, 40, byte.MaxValue));
        paragraph.AddChild(new UiText("A"));

        var middle = new UiElement { Tag = "span" };
        middle.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        var firstMiddleColour = new RgbaColor(150, 20, 30, byte.MaxValue);
        var secondMiddleColour = new RgbaColor(30, 150, 40, byte.MaxValue);
        middle.LocalStyle.Set(StyleProperties.Color, firstMiddleColour);
        middle.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        middle.AddChild(new UiText("A"));
        paragraph.AddChild(middle);

        var last = new UiElement { Tag = "span" };
        last.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        last.LocalStyle.Set(StyleProperties.Color, new RgbaColor(40, 50, 160, byte.MaxValue));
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

        middle.LocalStyle.Set(StyleProperties.Color, new RgbaColor(20, 80, 170, byte.MaxValue));
        middle.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        coordinator.Update(viewport);

        VulkanPreparedInlineText Replay(ControlFrame frame)
        {
            using var context = new VulkanDrawingContext(1, 0, 0, viewport);
            context.DrawTransformed(viewport, new DisplayTransform(1, 1, 5, 3), viewport,
                nested => frame.Draw(nested, viewport));
            return context.Operations.Payloads<VulkanPreparedInlineText>().Single().Payload;
        }

        VulkanPreparedInlineText oldReplay = Replay(hiddenFrame);
        VulkanPreparedInlineText newReplay = Replay(visibleFrame);
        PreparedInlineDrawing hiddenCapture = hiddenFrame.DrawOrder.Select(entry => entry.Drawing)
            .OfType<PreparedInlineDrawing>().Single();
        PreparedInlineDrawing visibleCapture = visibleFrame.DrawOrder.Select(entry => entry.Drawing)
            .OfType<PreparedInlineDrawing>().Single();

        Assert.That(oldReplay.Palette, Is.SameAs(hiddenCapture.Palette));
        Assert.That(oldReplay.VisibleOwners, Is.SameAs(hiddenCapture.VisibleOwners));
        Assert.That(newReplay.Palette, Is.SameAs(visibleCapture.Palette));
        Assert.That(newReplay.VisibleOwners, Is.SameAs(visibleCapture.VisibleOwners));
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
    public void NestedPreviewKeepsClipsAndParentOperationOrder()
    {
        using var context = new VulkanDrawingContext(1.5, 0.25, -0.25, new LogicalBounds(0, 0, 60, 60));
        var outer = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 50, 50), 8);
        var inner = RoundedBoxContour.FromUniformRadius(new LogicalBounds(4, 4, 30, 30), 3);

        using (context.BeginControl(new LogicalBounds(0, 0, 50, 50), new LogicalBounds(0, 0, 50, 50), outer))
        {
            context.FillRectangle(new LogicalBounds(1, 1, 4, 4), new RgbColor(10, 20, 30));

            context.DrawPreviewFrame(new PreviewFrame((drawing, viewport) =>
            {
                using (drawing.BeginControl(new LogicalBounds(0, 0, 50, 50),
                    new LogicalBounds(0, 0, 50, 50), outer))
                {
                    drawing.FillRectangle(new LogicalBounds(1, 1, 4, 4), new RgbColor(40, 50, 60));
                    using (drawing.BeginRoundedClip(inner))
                        drawing.FillRectangle(new LogicalBounds(5, 5, 4, 4), new RgbColor(70, 80, 90));
                    drawing.FillRectangle(new LogicalBounds(10, 10, 4, 4), new RgbColor(100, 110, 120));
                }
            }), 50, 50);

            context.FillRectangle(new LogicalBounds(10, 10, 4, 4), new RgbColor(130, 140, 150));
        }

        VulkanDrawOperation[] recorded = context.Operations.ToArray();
        Assert.That(recorded, Has.Length.EqualTo(5));
        Assert.That(recorded.Select(operation => operation.Colour), Is.EqualTo(new[]
        {
            new RgbaColor(10, 20, 30, byte.MaxValue),
            new RgbaColor(40, 50, 60, byte.MaxValue),
            new RgbaColor(70, 80, 90, byte.MaxValue),
            new RgbaColor(100, 110, 120, byte.MaxValue),
            new RgbaColor(130, 140, 150, byte.MaxValue)
        }));
        Assert.That(recorded[0].RoundedClip, Is.Not.Null);
        Assert.That(recorded[1].RoundedClip, Is.Not.Null);
        Assert.That(recorded[2].RoundedClip, Is.Not.Null);
        Assert.That(recorded[3].RoundedClip, Is.Not.Null);
        Assert.That(recorded[1].RoundedClip, Is.Not.EqualTo(recorded[2].RoundedClip));
        Assert.That(recorded[3].RoundedClipReference, Is.SameAs(recorded[1].RoundedClipReference));
        Assert.That(recorded[4].RoundedClipReference, Is.SameAs(recorded[0].RoundedClipReference));
    }

    [Test]
    public void FailedNestedReplayDiscardsChildOperationsAndKeepsParentOperations()
    {
        using var context = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, 40, 40));
        using (context.BeginControl(new LogicalBounds(0, 0, 10, 10)))
            context.FillRectangle(new LogicalBounds(0, 0, 5, 5), new RgbColor(10, 20, 30));

        var failure = new InvalidOperationException("Nested replay failed.");
        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            context.DrawTransformed(new LogicalBounds(0, 0, 20, 20), new DisplayTransform(2, 2, 0, 0),
                new LogicalBounds(0, 0, 40, 40), nested =>
                {
                    using (nested.BeginControl(new LogicalBounds(0, 0, 20, 20)))
                        nested.FillRectangle(new LogicalBounds(0, 0, 10, 10), new RgbColor(40, 50, 60));

                    throw failure;
                }))!;

        Assert.That(thrown, Is.SameAs(failure));
        Assert.That(context.Operations, Has.Count.EqualTo(1));
        Assert.That(context.Operations[0].Colour, Is.EqualTo(new RgbaColor(10, 20, 30, byte.MaxValue)));

        using (context.BeginControl(new LogicalBounds(20, 20, 10, 10)))
            context.FillRectangle(new LogicalBounds(0, 0, 5, 5), new RgbColor(70, 80, 90));

        Assert.That(context.Operations.Select(operation => operation.Colour), Is.EqualTo(new[]
        {
            new RgbaColor(10, 20, 30, byte.MaxValue),
            new RgbaColor(70, 80, 90, byte.MaxValue)
        }));
    }

    [Test]
    public void Text_operation_routes_preserve_ink_alpha_without_changing_geometry_or_rgb_selection()
    {
        var layout = new PreparedTextLayout(10, 20, 10,
            [new PreparedTextLine(8, [new PreparedGlyph('P', 8, 0, 0, 0)])]);
        var editorGeometry = new TextEditorGeometry(10, 10, 8,
            [new TextEditorLineGeometry(0, 1, 1, 0, 10, [0, 1], [0, 8], [])]);
        RgbaColor partialInk = new(12, 34, 56, 96);
        RgbaColor transparentInk = new(12, 34, 56, 0);
        RgbColor selection = new(90, 80, 70);

        using var context = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 100, 100));
        using (context.BeginControl(new LogicalBounds(0, 0, 100, 100)))
        {
            context.DrawText("plain", null, 10, partialInk, new LogicalBounds(1, 1, 20, 10));
            context.DrawPreparedText(layout, transparentInk, new LogicalBounds(1, 12, 20, 10));
            context.DrawInlinePreparedText(layout, [partialInk], [true], new LogicalBounds(1, 23, 20, 10));
            context.DrawEditableTextLine("edit", 10, transparentInk, new LogicalBounds(1, 34, 20, 10),
                false, null, FontWeight.Normal, partialInk, 1);
            context.DrawTextEditor(editorGeometry, "x", 0, 0, 0, 0, partialInk, selection,
                new LogicalBounds(1, 45, 20, 10), true, null, -1, selection, transparentInk, 1);
        }

        VulkanText plain = context.Operations.Payloads<VulkanText>().Single().Payload;
        VulkanDrawOperation prepared = context.Operations[1];
        VulkanPreparedInlineText inline = context.Operations.Payloads<VulkanPreparedInlineText>().Single().Payload;
        VulkanEditableLine editable = context.Operations.Payloads<VulkanEditableLine>().Single().Payload;
        VulkanTextEditor editor = context.Operations.Payloads<VulkanTextEditor>().Single().Payload;

        Assert.That(plain.Colour, Is.EqualTo(partialInk));
        Assert.That(prepared.Colour, Is.EqualTo(transparentInk));
        Assert.That(prepared.PreparedLayout, Is.SameAs(layout));
        Assert.That(prepared.Scale, Is.EqualTo(1.5f));
        Assert.That(inline.Palette, Is.EqualTo(new[] { partialInk }));
        Assert.That(editable.Colour, Is.EqualTo(transparentInk));
        Assert.That(editable.CaretColour, Is.EqualTo(partialInk));
        Assert.That(editor.Colour, Is.EqualTo(partialInk));
        Assert.That(editor.CaretColour, Is.EqualTo(transparentInk));
        Assert.That(editor.SelectionBackground, Is.EqualTo(selection));
        Assert.That(editor.SelectedForeground, Is.EqualTo((RgbColor?)selection));
        Assert.That(context.Operations.Select(operation => operation.Bounds), Is.EqualTo(new[]
        {
            new PixelBounds(2, 2, 30, 15), new PixelBounds(2, 18, 30, 15),
            new PixelBounds(2, 35, 30, 15), new PixelBounds(2, 51, 30, 15),
            new PixelBounds(2, 68, 30, 15)
        }));
        Assert.That(layout.Width, Is.EqualTo(20));
        Assert.That(layout.Height, Is.EqualTo(10));
    }

    private sealed class PreviewFrame(Action<IControlDrawingContext, LogicalBounds> draw) : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport) => draw(context, viewport);
        public void Dispose() { }
    }
}
