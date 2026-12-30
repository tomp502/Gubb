using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Html;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using Gubb.Themes;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class FrameGradientClipTests
{
    private static readonly RgbaColor SurfaceTop = new(240, 32, 32, 255);
    private static readonly RgbaColor SurfaceBottom = new(32, 32, 240, 255);
    private static readonly RgbaColor BandTop = new(32, 220, 32, 255);
    private static readonly RgbaColor BandBottom = new(230, 220, 32, 255);
    private static readonly RgbaColor Solid = new(117, 83, 49, 255);

    [Test]
    public void Angled_gradient_covers_snapped_right_and_bottom_edges_at_fractional_scale()
    {
        var bounds = new LogicalBounds(0, 0, 10, 10);
        CssGradient gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(20, 40, 60, 255)),
            new(1, new RgbaColor(200, 220, 240, 255))
        ]);

        using var wholeContext = new VulkanDrawingContext(1.25, 0, 0, bounds);
        using (wholeContext.BeginControl(bounds))
            GradientPainter.Draw(wholeContext, gradient, 0, 0, 10, 10, 0);

        var whole = wholeContext.Operations.Payloads<VulkanImageDraw>().Single();
        Assert.That((whole.Payload.Source.Width, whole.Payload.Source.Height), Is.EqualTo((13, 13)));
        Assert.That(whole.Payload.Source.RgbaPixels[(12 * whole.Payload.Source.Width + 12) * 4 + 3], Is.EqualTo(255),
            "The last snapped column and row include their device pixel centres at the logical edge.");

        using var clippedContext = new VulkanDrawingContext(1.25, 0, 0, bounds);
        using (clippedContext.BeginControl(bounds))
            GradientPainter.Draw(clippedContext, gradient, 0, 0, 10, 10, 0,
                clip: new LogicalBounds(9.6, 9.6, .4, .4));

        var clipped = clippedContext.Operations.Payloads<VulkanImageDraw>().Single();
        Assert.That((clipped.Payload.Source.Width, clipped.Payload.Source.Height), Is.EqualTo((1, 1)));
        Assert.That(clipped.Payload.Source.RgbaPixels[3], Is.EqualTo(255),
            "An explicit clip covering the final snapped pixel keeps its opaque gradient paint.");
    }

    [TestCase(420, 260, 1)]
    [TestCase(420, 260, 1.5)]
    [TestCase(84, 70, 1.25)]
    public void Compiled_frame_gradients_keep_surface_ramp_banded_and_away_from_client(
        double width, double height, double scale)
    {
        const double titleHeight = 24, border = 2;
        StyleSheet gradient = Compile("""
            .gubb-frame {
              border-radius: 0;
              background-color: #454545;
              background-image: linear-gradient(to bottom, #f02020 0%, #f02020 50%, #2020f0 50%, #2020f0 100%);
              border: 2px solid #666666;
            }
            .gubb-frame-title-band {
              background-color: #343434;
              background-image: linear-gradient(to bottom, #20dc20 0%, #20dc20 50%, #e6dc20 50%, #e6dc20 100%);
              border-top: 1px solid #777777;
              border-bottom: 1px solid #777777;
              border-radius: 7px;
            }
            """);
        StyleSheet xpBase = new(SuppliedThemes.WindowsXpBlue.Rules, ThemeAppearance.Light);

        FrameThemePalette palette;
        using (var sampler = new FrameThemeSampler())
            palette = sampler.Sample([xpBase, gradient], UiNativeTargetKind.Win32, true, 0, 0, width, height);

        Assert.That(palette.SurfacePart is { ImageWinner: true, FillGradient: not null }, Is.True);
        Assert.That(palette.CaptionBand is { ImageWinner: true, FillGradient: not null, Radius: 7 }, Is.True);
        using var drawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));
        var bounds = new LogicalBounds(0, 0, width, height);
        var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, "gradient", true, false,
            0, 0, border, titleHeight, palette, UiFrameCaptionPolicy.Standard,
            CaptionLayout: palette.CaptionLayout);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(
            new LogicalBounds(0, titleHeight, Math.Max(0, width - 2 * border), Math.Max(0, height - titleHeight - border)), scale),
            (uint)Math.Round(width * scale), (uint)Math.Round(height * scale), Frame: frame);
        UiFrameDrawing.DrawFrame(drawing, geometry, frame);

        VulkanDrawOperation[] fills = drawing.Operations.Fills().ToArray();
        bool Has(RgbaColor colour) => fills.Any(fill => Matches(fill, colour));
        Assert.That(Has(SurfaceTop), Is.True, "The root image must use its own top stop.");
        Assert.That(Has(SurfaceBottom), Is.True, "The root ramp must retain full-surface vertical coordinates at the bottom edge.");
        Assert.That(Has(BandTop), Is.True, "The title band must paint its independent gradient.");
        Assert.That(Has(BandBottom), Is.True, "The title band must retain its own lower stop.");

        float clientLeft = (float)Math.Ceiling(border * scale);
        float clientTop = (float)Math.Ceiling(titleHeight * scale);
        float clientRight = (float)Math.Floor((width - border) * scale);
        float clientBottom = (float)Math.Floor((height - border) * scale);
        PixelBounds client = new(clientLeft, clientTop, Math.Max(0, clientRight - clientLeft),
            Math.Max(0, clientBottom - clientTop));
        Assert.That(fills.Any(fill => Intersects(fill.Bounds, client)), Is.False,
            $"Frame drawing emitted paint inside the client rectangle {client}; overlaps: {string.Join(", ", fills.Where(fill => Intersects(fill.Bounds, client)).Select(fill => fill.Bounds))}.");

        double bandTop = (border + 1) * scale;
        VulkanDrawOperation[] upperBandCorner = fills.Where(fill => Matches(fill, BandTop) &&
            fill.Bounds.Y < bandTop + 2 * scale && fill.Bounds.Y + fill.Bounds.Height > bandTop).ToArray();
        Assert.That(upperBandCorner, Is.Not.Empty);
        Assert.That(upperBandCorner.All(fill => fill.Bounds.X > 0 && fill.Bounds.X + fill.Bounds.Width < width * scale), Is.True,
            "The caption gradient must use the same rounded outer clip as its fill.");
        Assert.That(fills.Any(fill => Matches(fill, SurfaceBottom) && fill.Bounds.Y >= (height - border) * scale), Is.True,
            "The bottom frame rail must use the full surface ramp rather than a rail-local ramp.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Compiled_angled_frame_gradient_keeps_its_full_anchor_in_narrow_surface_rails(bool useXpTheme)
    {
        const double width = 84, height = 70, scale = 1.25, titleHeight = 24, border = 2;
        StyleSheet gradient = Compile("""
            .gubb-frame {
              border-radius: 0;
              background-color: #454545;
              background-image: linear-gradient(45deg, #f02020, #2020f0);
              border: 2px solid #666666;
            }
            """);
        StyleSheet[] themes = useXpTheme
            ? [new StyleSheet(SuppliedThemes.WindowsXpBlue.Rules, ThemeAppearance.Light), gradient]
            : [gradient];

        FrameThemePalette palette;
        using (var sampler = new FrameThemeSampler())
            palette = sampler.Sample(themes, UiNativeTargetKind.Win32, true, 0, 0, width, height);
        using var drawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));
        var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, "angled gradient", true, false,
            0, 0, border, titleHeight, palette, UiFrameCaptionPolicy.Standard,
            CaptionLayout: palette.CaptionLayout);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(
            new LogicalBounds(0, titleHeight, width - 2 * border, height - titleHeight - border), scale),
            (uint)Math.Round(width * scale), (uint)Math.Round(height * scale), Frame: frame);
        UiFrameDrawing.DrawFrame(drawing, geometry, frame);

        LogicalBounds surfaceBounds = geometry.SurfaceBounds;
        VulkanDrawPayloadView<VulkanImageDraw>[] images = drawing.Operations.Payloads<VulkanImageDraw>().ToArray();
        Assert.That(images, Is.Not.Empty);
        float clientLeft = (float)Math.Ceiling(border * scale);
        float clientTop = (float)Math.Ceiling(titleHeight * scale);
        float clientRight = (float)Math.Floor((surfaceBounds.Width - border) * scale);
        float clientBottom = (float)Math.Floor((surfaceBounds.Height - border) * scale);
        PixelBounds client = new(clientLeft, clientTop, Math.Max(0, clientRight - clientLeft),
            Math.Max(0, clientBottom - clientTop));
        Assert.That(images.Any(image => Intersects(image.Clip, client)), Is.False,
            "The clipped frame image commands must stay outside the client area.");

        int sampleX = (int)Math.Round(width * scale / 2);
        int sampleY = (int)geometry.PixelHeight - 1;
        VulkanDrawPayloadView<VulkanImageDraw> bottomRail = images.Single(image => sampleX >= image.Bounds.X && sampleX < image.Bounds.X + image.Bounds.Width &&
            sampleY >= image.Bounds.Y && sampleY < image.Bounds.Y + image.Bounds.Height);
        int sourceX = sampleX - (int)Math.Round(bottomRail.Bounds.X);
        int sourceY = sampleY - (int)Math.Round(bottomRail.Bounds.Y);
        int pixel = (sourceY * bottomRail.Payload.Source.Width + sourceX) * 4;
        ReadOnlySpan<byte> pixels = bottomRail.Payload.Source.RgbaPixels;

        double logicalX = (sampleX + .5) / scale;
        double logicalY = (sampleY + .5) / scale;
        double direction = Math.Sqrt(.5);
        double position = .5 + ((logicalX - surfaceBounds.Width / 2) * direction -
            (logicalY - surfaceBounds.Height / 2) * direction) /
            (surfaceBounds.Width * direction + surfaceBounds.Height * direction);
        var expected = new RgbaColor((byte)Math.Round(240 + (32 - 240) * position), 32,
            (byte)Math.Round(32 + (240 - 32) * position), 255);
        Assert.That(new RgbaColor(pixels[pixel], pixels[pixel + 1], pixels[pixel + 2], pixels[pixel + 3]),
            Is.EqualTo(expected), "The bottom rail sample must use the full frame bounds as its gradient anchor.");
    }

    [Test]
    public void Compiled_none_and_colour_reset_restore_solid_frame_parts()
    {
        const double width = 420, height = 260;
        StyleSheet authored = Compile("""
            .gubb-frame { background: #755331; border: 2px solid #666666; }
            .gubb-frame-title-band { background-image: none; background-color: #755331; border-radius: 7px; }
            """);
        StyleSheet xpBase = new(SuppliedThemes.WindowsXpBlue.Rules, ThemeAppearance.Light);
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([xpBase, authored], UiNativeTargetKind.Win32, true, 0, 0, width, height);
        Assert.That(palette.SurfacePart is { ImageWinner: true, FillGradient: null, FillWinner: true }, Is.True);
        Assert.That(palette.CaptionBand is { ImageWinner: true, FillGradient: null, FillWinner: true }, Is.True);

        using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, "solid", true, false,
            0, 0, 2, 24, palette, UiFrameCaptionPolicy.Standard, CaptionLayout: palette.CaptionLayout);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(new LogicalBounds(0, 24, width - 4, height - 26), 1),
            (uint)width, (uint)height, Frame: frame);
        UiFrameDrawing.DrawFrame(drawing, geometry, frame);
        Assert.That(drawing.Operations.Fills().Any(fill => Matches(fill, SurfaceTop) ||
            Matches(fill, SurfaceBottom) || Matches(fill, BandTop) || Matches(fill, BandBottom)), Is.False);
        Assert.That(drawing.Operations.Payloads<VulkanRoundedBox>().Any(box => box.Payload.Background == Solid), Is.True);
    }

    [TestCase(1, 3)]
    [TestCase(1.5, 5)]
    public void Compiled_left_and_right_frame_borders_draw_only_the_authored_side(double scale,
        int expectedLeftPhysicalWidth)
    {
        const double width = 420, height = 260, frameBorder = 4, titleHeight = 32;
        const double leftWidth = 3, rightAuthoredWidth = 5;
        const string title = "side border";
        var leftColour = new RgbaColor(0xd1, 0x35, 0x79, 255);
        var rightColour = new RgbaColor(0x25, 0x9b, 0xe1, 255);
        StyleSheet leftOnly = Compile("""
            .gubb-frame {
              border-radius: 0;
              border: 0px none #000000;
              border-left-width: 3px;
              border-left-style: solid;
              border-left-color: #d13579;
            }
            """);
        StyleSheet rightOnly = Compile("""
            .gubb-frame {
              border-radius: 0;
              border: 0px none #000000;
              border-right-width: 5px;
              border-right-style: solid;
              border-right-color: #259be1;
            }
            """);

        (FrameThemePalette Palette, VulkanDrawOperation[] Operations) Draw(StyleSheet sheet)
        {
            FrameThemePalette palette;
            using (var sampler = new FrameThemeSampler())
                palette = sampler.Sample([sheet], UiNativeTargetKind.Win32, true, 0, 0, width, height,
                    CaptionLayout.Ordinary);
            using var drawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));
            var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, title, true, false,
                0, 0, frameBorder, titleHeight, palette, UiFrameCaptionPolicy.Standard,
                CaptionLayout: palette.CaptionLayout);
            var geometry = new UiGeometrySnapshot(new WindowGeometry(
                new LogicalBounds(0, titleHeight, width - 2 * frameBorder, height - titleHeight - frameBorder), scale),
                (uint)Math.Round(width * scale), (uint)Math.Round(height * scale), Frame: frame);
            UiFrameDrawing.DrawFrame(drawing, geometry, frame);
            return (palette, drawing.Operations.ToArray());
        }

        (FrameThemePalette leftPalette, VulkanDrawOperation[] leftOperations) = Draw(leftOnly);
        (FrameThemePalette rightPalette, VulkanDrawOperation[] rightOperations) = Draw(rightOnly);
        Assert.That(leftPalette.Border?.Left, Is.EqualTo(new FrameThemeEdge(leftColour, leftWidth)));
        Assert.That(leftPalette.Border?.Top, Is.Null);
        Assert.That(leftPalette.Border?.Right, Is.Null);
        Assert.That(leftPalette.Border?.Bottom, Is.Null);
        Assert.That(rightPalette.Border?.Right, Is.EqualTo(new FrameThemeEdge(rightColour, rightAuthoredWidth)));
        Assert.That(rightPalette.Border?.Top, Is.Null);
        Assert.That(rightPalette.Border?.Left, Is.Null);
        Assert.That(rightPalette.Border?.Bottom, Is.Null);

        AssertBorder(leftOperations, leftColour,
            new PixelBounds(0, 0, expectedLeftPhysicalWidth, (float)(height * scale)),
            new PixelBounds((float)(frameBorder * scale), (float)(titleHeight * scale),
                (float)((width - 2 * frameBorder) * scale), (float)((height - titleHeight - frameBorder) * scale)));
        const double rightPaintWidth = 4;
        AssertBorder(rightOperations, rightColour,
            new PixelBounds((float)((width - rightPaintWidth) * scale), 0,
                (float)(rightPaintWidth * scale), (float)(height * scale)),
            new PixelBounds((float)(frameBorder * scale), (float)(titleHeight * scale),
                (float)((width - 2 * frameBorder) * scale), (float)((height - titleHeight - frameBorder) * scale)));

        Assert.That(leftPalette.CaptionLayout, Is.EqualTo(rightPalette.CaptionLayout));
        VulkanDrawPayloadView<VulkanText> leftTitle = leftOperations.Payloads<VulkanText>().Single(operation => operation.Payload.Text == title);
        VulkanDrawPayloadView<VulkanText> rightTitle = rightOperations.Payloads<VulkanText>().Single(operation => operation.Payload.Text == title);
        Assert.That((leftTitle.Bounds, leftTitle.Clip), Is.EqualTo((rightTitle.Bounds, rightTitle.Clip)),
            "Changing which frame edge has an authored border must not change caption text geometry or clipping.");

        static void AssertBorder(IEnumerable<VulkanDrawOperation> operations, RgbaColor colour,
            PixelBounds expectedSide, PixelBounds client)
        {
            VulkanDrawOperation[] authoredColour = operations.Fills().Where(fill => Matches(fill, colour)).ToArray();
            Assert.That(authoredColour, Has.Length.EqualTo(1), "The compiled authored side must produce one exact fill.");
            Assert.That(authoredColour[0].Bounds, Is.EqualTo(expectedSide));
            Assert.That(authoredColour.Any(fill => Intersects(fill.Bounds, client)), Is.False,
                "An authored frame edge must not paint into the client rectangle.");
        }
    }

    [Test]
    public void OrdinaryCaptionButtonBoxDoesNotDependOnBackgroundImageProvenance()
    {
        const double width = 420, height = 260, border = 4, titleHeight = 32;
        const string face = ".gubb-frame-button { background-color: #123456; border: 2px solid #789abc; border-radius: 5px; }";
        var expectedFill = new RgbaColor(0x12, 0x34, 0x56, 255);
        var expectedBorder = new RgbaColor(0x78, 0x9a, 0xbc, 255);
        var expectedBorderRgb = new RgbColor(expectedBorder.R, expectedBorder.G, expectedBorder.B);
        StyleSheet absentImage = Compile(face);
        StyleSheet explicitNone = Compile($"{face} .gubb-frame-button {{ background-image: none; }}");

        (FrameThemePalette Palette, VulkanDrawOperation[] Operations) Draw(StyleSheet sheet)
        {
            FrameThemePalette palette;
            using (var sampler = new FrameThemeSampler())
                palette = sampler.Sample([sheet], UiNativeTargetKind.Win32, true, 0, 0, width, height);
            var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, "ordinary authored faces", true, false,
                0, 0, border, titleHeight, palette, UiFrameCaptionPolicy.Standard,
                CaptionLayout: CaptionLayout.Ordinary);
            var geometry = new UiGeometrySnapshot(new WindowGeometry(
                new LogicalBounds(0, titleHeight, width - 2 * border, height - titleHeight - border), 1),
                (uint)width, (uint)height, Frame: frame);
            using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));

            // Count the caption faces before the outer frame adds its own rounded box.
            UiFrameDrawing.DrawFrame(drawing, geometry, frame, deferBorder: true);
            return (palette, drawing.Operations.ToArray());
        }

        (FrameThemePalette absentPalette, VulkanDrawOperation[] absentOperations) = Draw(absentImage);
        (FrameThemePalette nonePalette, VulkanDrawOperation[] noneOperations) = Draw(explicitNone);

        void AssertResolvedBox(FrameThemeButtonPalette button, bool imageWinner)
        {
            Assert.That(button.FillWinner, Is.True);
            Assert.That(button.Fill, Is.EqualTo(expectedFill));
            Assert.That(button.ImageWinner, Is.EqualTo(imageWinner));
            Assert.That(button.FillGradient, Is.Null);
            Assert.That(button.Radius, Is.EqualTo(5));
            Assert.That(button.Border, Is.Not.Null);
            Assert.That(button.Border!.Value.Top, Is.EqualTo(new FrameThemeEdge(expectedBorder, 2)));
            Assert.That(button.Border.Value.Right, Is.EqualTo(new FrameThemeEdge(expectedBorder, 2)));
            Assert.That(button.Border.Value.Bottom, Is.EqualTo(new FrameThemeEdge(expectedBorder, 2)));
            Assert.That(button.Border.Value.Left, Is.EqualTo(new FrameThemeEdge(expectedBorder, 2)));
        }

        FrameThemeButtonPalette[] absentButtons = [absentPalette.Minimise, absentPalette.Maximise, absentPalette.Close];
        FrameThemeButtonPalette[] noneButtons = [nonePalette.Minimise, nonePalette.Maximise, nonePalette.Close];
        foreach (FrameThemeButtonPalette button in absentButtons) AssertResolvedBox(button, imageWinner: false);
        foreach (FrameThemeButtonPalette button in noneButtons) AssertResolvedBox(button, imageWinner: true);

        VulkanDrawPayloadView<VulkanRoundedBox>[] absentFaces = absentOperations.Payloads<VulkanRoundedBox>().ToArray();
        VulkanDrawPayloadView<VulkanRoundedBox>[] noneFaces = noneOperations.Payloads<VulkanRoundedBox>().ToArray();
        Assert.That(absentFaces, Has.Length.EqualTo(3), "Each present ordinary caption button needs one complete authored face.");
        Assert.That(noneFaces, Has.Length.EqualTo(3), "An explicit image reset must keep one complete face per button.");
        for (int button = 1; button <= 3; button++)
        {
            LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight, CaptionLayout.Ordinary);
            VulkanDrawPayloadView<VulkanRoundedBox> absentFace = FaceInSlot(absentFaces, slot);
            VulkanDrawPayloadView<VulkanRoundedBox> noneFace = FaceInSlot(noneFaces, slot);
            Assert.That(absentFace.Payload.Background, Is.EqualTo(expectedFill));
            Assert.That(noneFace.Payload.Background, Is.EqualTo(expectedFill));
            Assert.That(absentFace.Payload.Radius, Is.EqualTo(5));
            Assert.That(noneFace.Payload.Radius, Is.EqualTo(5));
            Assert.That(absentFace.Payload.BorderWidth, Is.EqualTo(2));
            Assert.That(noneFace.Payload.BorderWidth, Is.EqualTo(2));
            Assert.That(absentFace.Payload.BorderColour, Is.EqualTo(expectedBorderRgb));
            Assert.That(noneFace.Payload.BorderColour, Is.EqualTo(expectedBorderRgb));
            Assert.That(absentFace.Bounds, Is.EqualTo(noneFace.Bounds));
            Assert.That(absentFace.Clip, Is.EqualTo(noneFace.Clip));
            Assert.That(absentFace.RoundedClip, Is.EqualTo(noneFace.RoundedClip));
        }

        Assert.That(absentOperations.Select(OperationGeometry), Is.EqualTo(noneOperations.Select(OperationGeometry)),
            "Changing only image provenance must not move caption commands or change their clips.");

        static VulkanDrawPayloadView<VulkanRoundedBox> FaceInSlot(IEnumerable<VulkanDrawPayloadView<VulkanRoundedBox>> faces, LogicalBounds slot) => faces.Single(face =>
            face.Bounds.X >= slot.X && face.Bounds.Y >= slot.Y &&
            face.Bounds.X + face.Bounds.Width <= slot.Right && face.Bounds.Y + face.Bounds.Height <= slot.Bottom);

        static (VulkanDrawKind Kind, Type? PayloadType, PixelBounds Bounds, PixelBounds Clip, RoundedBoxContour? RoundedClip)
            OperationGeometry(VulkanDrawOperation operation) =>
            (operation.Kind, operation.Payload?.GetType(), operation.Bounds, operation.Clip, operation.RoundedClip);
    }

    [Test]
    public void FrameBorderColourUsesCurrentColorAndKeepsAnExplicitEdgeColour()
    {
        const double width = 420, height = 260, frameBorder = 4, titleHeight = 32;
        var parentColour = new RgbaColor(0x35, 0x79, 0xb1, 255);
        var explicitColour = new RgbaColor(0xc4, 0x52, 0x38, 255);
        StyleSheet currentColour = Compile("""
            .gubb-frame {
              color: #3579b1;
              border-bottom: 4px solid currentColor;
            }
            """);
        StyleSheet explicitOverride = Compile("""
            .gubb-frame {
              color: #3579b1;
              border-bottom: 4px solid #c45238;
            }
            """);
        StyleSheet omittedColour = Compile("""
            .gubb-frame {
              color: #3579b1;
              border-bottom: 4px solid;
            }
            """);

        (FrameThemePalette Palette, VulkanDrawOperation[] Operations) Draw(StyleSheet sheet)
        {
            FrameThemePalette palette;
            using (var sampler = new FrameThemeSampler())
                palette = sampler.Sample([sheet], UiNativeTargetKind.Win32, true, 0, 0, width, height);
            var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, "border colour", true, false,
                0, 0, frameBorder, titleHeight, palette, UiFrameCaptionPolicy.Standard,
                CaptionLayout: CaptionLayout.Ordinary);
            var geometry = new UiGeometrySnapshot(new WindowGeometry(
                new LogicalBounds(0, titleHeight, width - 2 * frameBorder, height - titleHeight - frameBorder), 1),
                (uint)width, (uint)height, Frame: frame);
            using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
            UiFrameDrawing.DrawFrame(drawing, geometry, frame);
            return (palette, drawing.Operations.ToArray());
        }

        (FrameThemePalette inheritedPalette, VulkanDrawOperation[] inheritedOperations) = Draw(currentColour);
        (FrameThemePalette explicitPalette, VulkanDrawOperation[] explicitOperations) = Draw(explicitOverride);
        (FrameThemePalette omittedPalette, VulkanDrawOperation[] omittedOperations) = Draw(omittedColour);

        Assert.That(inheritedPalette.Border?.Bottom, Is.EqualTo(new FrameThemeEdge(parentColour, 4)));
        Assert.That(explicitPalette.Border?.Bottom, Is.EqualTo(new FrameThemeEdge(explicitColour, 4)));
        Assert.That(inheritedPalette.Border?.Top, Is.Not.Null,
            "The normal Win32 frame fallback keeps its top edge while the authored bottom edge is resolved separately.");

        VulkanDrawOperation[] inheritedBottom = inheritedOperations.Fills().Where(fill => Matches(fill, parentColour) &&
            fill.Bounds.Y >= (height - frameBorder)).ToArray();
        VulkanDrawOperation[] explicitBottom = explicitOperations.Fills().Where(fill => Matches(fill, explicitColour) &&
            fill.Bounds.Y >= (height - frameBorder)).ToArray();
        var expectedBottom = new PixelBounds(0, (float)(height - frameBorder), (float)width, (float)frameBorder);
        Assert.That(inheritedBottom, Is.Not.Empty, "currentColor must reach the bottom frame edge.");
        Assert.That(explicitBottom, Is.Not.Empty, "An authored edge colour must reach the bottom frame edge.");
        Assert.That(inheritedBottom.All(fill => fill.Bounds.Y >= expectedBottom.Y && fill.Bounds.Y + fill.Bounds.Height <= expectedBottom.Y + expectedBottom.Height), Is.True);
        Assert.That(explicitBottom.All(fill => fill.Bounds.Y >= expectedBottom.Y && fill.Bounds.Y + fill.Bounds.Height <= expectedBottom.Y + expectedBottom.Height), Is.True);
        Assert.That(inheritedOperations.Fills().Any(fill => Matches(fill, explicitColour)), Is.False);
        Assert.That(explicitOperations.Fills().Any(fill => Matches(fill, parentColour) &&
            fill.Bounds.Y >= (height - frameBorder)), Is.False);
        Assert.That(omittedPalette.Border?.Bottom, Is.EqualTo(new FrameThemeEdge(parentColour, 4)));
        Assert.That(omittedOperations.Fills().Any(fill => Matches(fill, parentColour) &&
            fill.Bounds.Y >= (height - frameBorder)), Is.True,
            "An omitted edge colour must keep the currentColor bottom border in the actual frame draw.");
    }

    private static StyleSheet Compile(string css)
    {
        CompiledUiDescription compiled = HtmlUiCompiler.Compile($"<style>{css}</style><div></div>", "frame-gradient.html");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }

    private static bool Matches(VulkanDrawOperation fill, RgbaColor colour) => fill.Colour == colour;

    private static bool Intersects(PixelBounds a, PixelBounds b) =>
        a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
}
