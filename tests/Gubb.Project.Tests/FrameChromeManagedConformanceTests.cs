using System.Text;
using Gubb.Assets;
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
public sealed class FrameChromeManagedConformanceTests
{
    [Test]
    public void Uniform_opaque_rounded_frame_border_uses_one_renderer_rounded_box()
    {
        const double width = 80, height = 60, border = 2, titleHeight = 20, scale = 1.25;
        var colour = new RgbaColor(23, 61, 97, 255);
        var edge = new FrameThemeEdge(colour, border);
        var palette = FramePalette(new FrameThemeBorder(edge, edge, edge, edge)) with
        {
            SurfacePart = new FrameThemePartPalette(null, false, null, false, null, false, 8, null)
        };
        UiGeometrySnapshot geometry = FrameGeometry(width, height, scale, border, titleHeight, palette, maximised: false);
        using var drawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));

        UiFrameDrawing.DrawFinalFrameBorder(drawing, geometry, geometry.Frame!);

        var borderDraw = drawing.Operations.Payloads<VulkanRoundedBox>().Single();
        var rgb = new RgbColor(colour.R, colour.G, colour.B);
        Assert.That(borderDraw.Payload.Background, Is.Null, "The frame border must not add a fill.");
        Assert.That(borderDraw.Payload.BorderColour, Is.EqualTo(rgb));
        Assert.That(borderDraw.Payload.BottomBorderColour, Is.EqualTo(rgb));
        Assert.That(borderDraw.Bounds, Is.EqualTo(new PixelBounds(0, 0, 100, 75)));
        Assert.That(borderDraw.Payload.Radius, Is.EqualTo(8 * scale).Within(.001));
        Assert.That(borderDraw.Payload.BorderWidth, Is.EqualTo(border * scale).Within(.001));
        Assert.That(drawing.Operations.Fills(), Is.Empty,
            "The rounded border operation must replace the CPU border strips and curves.");

        UiFrameSnapshot squareFrame = geometry.Frame! with { NativeCornerRadius = 0 };
        using var squareDrawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFinalFrameBorder(squareDrawing, geometry, squareFrame);

        Assert.That(squareDrawing.Operations.Payloads<VulkanRoundedBox>(), Is.Empty,
            "A host-selected square corner must not draw the palette's rounded border.");
        Assert.That(squareDrawing.Operations.Fills(), Is.Not.Empty,
            "Square corners should keep the ordinary frame border drawing path.");
        Assert.That(geometry.Frame!.CornerRadius, Is.EqualTo(8),
            "Applying a square host override must leave the original rounded frame capture unchanged.");
    }

    [Test]
    public void Unsupported_rounded_frame_borders_keep_the_existing_cpu_path()
    {
        var opaque = new RgbaColor(23, 61, 97, 255);
        var translucent = new RgbaColor(23, 61, 97, 200);
        var uniform = new FrameThemeEdge(opaque, 2);
        var translucentEdge = new FrameThemeEdge(translucent, 2);
        FrameThemeBorder[] unsupported =
        [
            new(translucentEdge, translucentEdge, translucentEdge, translucentEdge),
            new(uniform, new FrameThemeEdge(new RgbaColor(70, 80, 90, 255), 2), uniform, uniform),
            new(uniform, new FrameThemeEdge(opaque, 3), uniform, uniform)
        ];

        foreach (FrameThemeBorder border in unsupported)
        {
            var palette = FramePalette(border) with
            {
                SurfacePart = new FrameThemePartPalette(null, false, null, false, null, false, 8, null)
            };
            UiGeometrySnapshot geometry = FrameGeometry(80, 60, 1.25, 4, 20, palette, maximised: false);
            using var drawing = new VulkanDrawingContext(1.25, 0, 0, new LogicalBounds(0, 0, 80, 60));

            UiFrameDrawing.DrawFinalFrameBorder(drawing, geometry, geometry.Frame!);

            Assert.That(drawing.Operations.Payloads<VulkanRoundedBox>(), Is.Empty);
            Assert.That(drawing.Operations.Fills(), Is.Not.Empty,
                "Unsupported edges should still draw through the existing border path.");
        }
    }

    [Test]
    public void Translucent_rounded_frame_border_emits_a_partial_straight_row_as_one_run()
    {
        const double scale = 1.25;
        const double width = 120;
        const double height = 48;
        var colour = new RgbaColor(23, 61, 97, 128);
        var edge = new CapturedBorderEdge(2, colour);
        var decoration = new CapturedBoxDecoration(null, edge, edge, edge, edge, 10);
        var bounds = new LogicalBounds(0, 0, width, height);
        using var drawing = new VulkanDrawingContext(scale, 0, 0, bounds);

        using (drawing.BeginControl(bounds))
            RoundedBoxPainter.DrawFrameBorder(drawing, bounds, decoration, scale);

        // The 2.5 pixel stroke covers half of row 2. Its straight section runs from 12.5 to 137.5.
        var straightRow = drawing.Operations.Fills()
            .Where(fill => fill.Bounds.Y == 2 && fill.Bounds.Height == 1)
            .Where(fill => fill.Bounds.X < 137 && fill.Bounds.X + fill.Bounds.Width > 13);
        var run = straightRow.Single();
        Assert.That(run.Bounds.X, Is.LessThanOrEqualTo(13));
        Assert.That(run.Bounds.X + run.Bounds.Width, Is.GreaterThanOrEqualTo(137));
    }

    [Test]
    public void Standard_caption_places_three_buttons_and_reserves_their_span()
    {
        LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, 1000, 1, 32, CaptionLayout.Ordinary);

        Assert.That(close, Is.EqualTo(new LogicalBounds(967, 1, 32, 31)));
        Assert.That(UiFrameChromeLayout.IsButtonPresent(1, UiFrameCaptionPolicy.Standard), Is.True);
        Assert.That(UiFrameChromeLayout.IsButtonPresent(2, UiFrameCaptionPolicy.Standard), Is.True);
        Assert.That(UiFrameChromeLayout.HitButton(968, 10, 1000, 1, 32, CaptionLayout.Ordinary), Is.EqualTo(3));
        Assert.That(UiFrameChromeLayout.TitleButtonClearance(CaptionLayout.Ordinary, UiFrameCaptionPolicy.Standard), Is.EqualTo(112));
        Assert.That(UiFrameChromeLayout.ButtonSpan(CaptionLayout.Ordinary, UiFrameCaptionPolicy.Standard), Is.EqualTo(96));
    }

    [Test]
    public void Close_only_caption_removes_minimise_and_maximise_from_hits_and_adjusts_fit()
    {
        Assert.That(UiFrameChromeLayout.IsButtonPresent(1, UiFrameCaptionPolicy.CloseOnly), Is.False);
        Assert.That(UiFrameChromeLayout.IsButtonPresent(2, UiFrameCaptionPolicy.CloseOnly), Is.False);
        Assert.That(UiFrameChromeLayout.IsButtonPresent(3, UiFrameCaptionPolicy.CloseOnly), Is.True);
        Assert.That(UiFrameChromeLayout.HitButton(904, 10, 1000, 1, 32, CaptionLayout.Ordinary,
            UiFrameCaptionPolicy.CloseOnly), Is.Zero);
        Assert.That(UiFrameChromeLayout.TitleButtonClearance(CaptionLayout.Ordinary, UiFrameCaptionPolicy.CloseOnly), Is.EqualTo(48));
        Assert.That(UiFrameChromeLayout.ButtonSpan(CaptionLayout.Ordinary, UiFrameCaptionPolicy.CloseOnly), Is.EqualTo(32));
        Assert.That(UiFrameChromeLayout.IsTitleArea(900, 10, 1000, 1, 32, CaptionLayout.Ordinary,
            UiFrameCaptionPolicy.CloseOnly), Is.True);
    }

    [Test]
    public void Windows7_caption_uses_gapped_button_sizes_and_excludes_top_border_hits()
    {
        LogicalBounds minimise = UiFrameChromeLayout.ButtonBounds(1, 1000, 1, 32, CaptionLayout.Grouped);
        LogicalBounds maximise = UiFrameChromeLayout.ButtonBounds(2, 1000, 1, 32, CaptionLayout.Grouped);
        LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, 1000, 1, 32, CaptionLayout.Grouped);

        Assert.That(minimise, Is.EqualTo(new LogicalBounds(904, 0, 26, 19)));
        Assert.That(maximise, Is.EqualTo(new LogicalBounds(930, 0, 24, 19)));
        Assert.That(close, Is.EqualTo(new LogicalBounds(954, 0, 43, 19)));
        Assert.That(UiFrameChromeLayout.HitButton(960, 0, 1000, 1, 32, CaptionLayout.Grouped), Is.Zero);
        Assert.That(UiFrameChromeLayout.HitButton(960, 1, 1000, 1, 32, CaptionLayout.Grouped), Is.EqualTo(3));
        Assert.That(UiFrameChromeLayout.IsGroupedTitleDragArea(500, 1, 1000, 1, 32,
            CaptionLayout.Grouped, UiFrameCaptionPolicy.Standard), Is.True);
    }

    [Test]
    public void Xp_blue_uses_compact_separated_faces_and_retains_distinct_caption_glyphs()
    {
        const double width = 500, height = 300, border = 6, titleHeight = 32;
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        Assert.That(palette.Close.ImageWinner, Is.True);
        Assert.That(palette.Close.CloseArtworkWinner, Is.True);
        Assert.That(palette.Close.CloseArtwork, Is.EqualTo("xp-blue"));
        Assert.That(palette.Close.FillWinner, Is.True);
        Assert.That(palette.Close.FillGradient?.Stops.Count, Is.EqualTo(4));
        Assert.That(palette.Close.Radius, Is.EqualTo(3));
        Assert.That(palette.Close.Border?.Top?.Width, Is.EqualTo(1));
        UiGeometrySnapshot geometry = FrameGeometry(width, height, 1, border, titleHeight, palette, maximised: false);
        using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));

        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);

        LogicalBounds[] slots = Enumerable.Range(1, 3)
            .Select(button => UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight, CaptionLayout.Ordinary))
            .ToArray();
        RgbaColor[] glyphs = [palette.Minimise.Glyph, palette.Maximise.Glyph, palette.Close.Glyph];
        VulkanDrawPayloadView<VulkanRoundedBox>[] faces = drawing.Operations.Payloads<VulkanRoundedBox>().ToArray();
        Assert.That(faces, Has.Length.EqualTo(3), "Each XP caption slot should have a separate rounded face.");
        for (int i = 0; i < slots.Length; i++)
        {
            LogicalBounds slot = slots[i];
            double hitX = slot.X + slot.Width / 2;
            double hitY = slot.Y + slot.Height / 2;
            Assert.That(UiFrameChromeLayout.HitButton(hitX, hitY, width, border, titleHeight,
                CaptionLayout.Ordinary), Is.EqualTo(i + 1));

            LogicalBounds face = new(faces[i].Bounds.X, faces[i].Bounds.Y, faces[i].Bounds.Width, faces[i].Bounds.Height);
            Assert.That(face.X, Is.GreaterThan(slot.X), "The face should leave a visible left gap in its hit slot.");
            Assert.That(face.Y, Is.GreaterThanOrEqualTo(slot.Y), "The face should remain inside its hit slot.");
            Assert.That(face.Right, Is.LessThan(slot.Right), "The face should leave a visible right gap in its hit slot.");
            Assert.That(face.Bottom, Is.LessThan(slot.Bottom), "The face should leave a visible bottom gap in its hit slot.");
            Assert.That(Math.Abs(face.Width - face.Height), Is.LessThanOrEqualTo(1), "The XP face should remain compact and near-square.");
            Assert.That(faces[i].Payload.Radius, Is.GreaterThan(0), "The XP face should retain its softened corners.");
            FrameThemePartPalette band = palette.CaptionBand!.Value;
            double availableTop = (palette.Border?.Top?.Width ?? 0) + (band.Border?.Top?.Width ?? 0) + Math.Max(band.PaddingTop, 1);
            double availableBottom = titleHeight - (band.Border?.Bottom?.Width ?? 0) - Math.Max(band.PaddingBottom, 1);
            Assert.That(face.Y - availableTop, Is.EqualTo(availableBottom - face.Bottom).Within(.1),
                "The face should be centred within the painted caption band while preserving equal colour gaps.");
            VulkanDrawPayloadView<VulkanImageDraw> artwork = ImagesWithin(drawing, slot).Single();
            CapturedIcon expectedArtwork = new[]
                { palette.Minimise.GlyphImage!.Value, palette.Maximise.GlyphImage!.Value, palette.Close.GlyphImage!.Value }[i];
            AssertArtwork(artwork, expectedArtwork, glyphs[i]);
        }

        VulkanDrawPayloadView<VulkanImageDraw>[] buttonArtwork = slots.Select(slot => ImagesWithin(drawing, slot).Single()).ToArray();
        Assert.That(AlphaMask(buttonArtwork[0]), Is.Not.EqualTo(AlphaMask(buttonArtwork[1])),
            "Minimise and Maximise must retain distinct authored silhouettes.");
        Assert.That(AlphaMask(buttonArtwork[1]), Is.Not.EqualTo(AlphaMask(buttonArtwork[2])),
            "Maximise and Close must retain distinct authored silhouettes.");
        Assert.That(AlphaMask(buttonArtwork[0]), Is.Not.EqualTo(AlphaMask(buttonArtwork[2])),
            "Minimise and Close must retain distinct authored silhouettes.");

        Assert.That(faces[0].Bounds.X + faces[0].Bounds.Width, Is.LessThan(faces[1].Bounds.X),
            "Minimise and maximise faces should be separated.");
        Assert.That(faces[1].Bounds.X + faces[1].Bounds.Width, Is.LessThan(faces[2].Bounds.X),
            "Maximise and close faces should be separated.");

        FrameThemePalette maximisedPalette = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height,
            maximised: true);
        using var maximisedDrawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiGeometrySnapshot maximisedGeometry = FrameGeometry(width, height, 1, 0, titleHeight,
            maximisedPalette, maximised: true);
        UiFrameDrawing.DrawFrame(maximisedDrawing, maximisedGeometry, maximisedGeometry.Frame!);
        LogicalBounds maximisedSlot = UiFrameChromeLayout.ButtonBounds(2, width, 0, titleHeight,
            CaptionLayout.Ordinary);
        VulkanDrawPayloadView<VulkanRoundedBox> maximisedFace = maximisedDrawing.Operations.Payloads<VulkanRoundedBox>().Single(box =>
            box.Bounds.X >= maximisedSlot.X && box.Bounds.X + box.Bounds.Width <= maximisedSlot.Right);
        Assert.That(maximisedFace.Bounds.Y - maximisedSlot.Y, Is.EqualTo(2).Within(.1),
            "A borderless caption should retain a two-pixel top rim.");
        VulkanDrawPayloadView<VulkanImageDraw> restoreArtwork = ImagesWithin(maximisedDrawing, maximisedSlot).Single();
        AssertArtwork(restoreArtwork, maximisedPalette.Maximise.GlyphImage!.Value, maximisedPalette.Maximise.Glyph);
        Assert.That(AlphaMask(restoreArtwork), Is.Not.EqualTo(AlphaMask(buttonArtwork[1])),
            "Maximised state must select the distinct authored Restore silhouette.");
    }

    [Test]
    public void Xp_blue_compact_faces_fit_the_short_caption_and_scaled_surface()
    {
        const double width = 500, height = 300, border = 1;
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        VulkanDrawPayloadView<VulkanRoundedBox>[] DrawFaces(double titleHeight, double scale, UiFrameCaptionPolicy policy)
        {
            UiGeometrySnapshot geometry = FrameGeometry(width, height, scale, border, titleHeight, palette,
                maximised: false, policy);
            using var drawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));
            UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);
            return drawing.Operations.Payloads<VulkanRoundedBox>().ToArray();
        }

        VulkanDrawPayloadView<VulkanRoundedBox>[] standard = DrawFaces(32, 1, UiFrameCaptionPolicy.Standard);
        VulkanDrawPayloadView<VulkanRoundedBox>[] closeOnly = DrawFaces(24, 1, UiFrameCaptionPolicy.CloseOnly);
        VulkanDrawPayloadView<VulkanRoundedBox>[] scaled = DrawFaces(32, 1.5, UiFrameCaptionPolicy.Standard);
        Assert.That(standard, Has.Length.EqualTo(3));
        Assert.That(closeOnly, Has.Length.EqualTo(1));
        Assert.That(scaled, Has.Length.EqualTo(3));
        Assert.That(standard[0].Bounds.Width, Is.InRange(26, 28),
            "Inward pixel snapping may trim a standard authored face by at most two logical pixels.");
        Assert.That(closeOnly[0].Bounds.Width, Is.EqualTo(20).Within(.1),
            "The compact Close-only face should use the available 20px while retaining its outer rim.");
        Assert.That(standard[0].Payload.Radius, Is.GreaterThan(closeOnly[0].Payload.Radius),
            "The larger face should keep a proportionately rounded rim.");

        LogicalBounds standardSlot = UiFrameChromeLayout.ButtonBounds(1, width, border, 32,
            CaptionLayout.Ordinary);
        void AssertBandGaps(VulkanDrawPayloadView<VulkanRoundedBox> face, double scale)
        {
            FrameThemePartPalette band = palette.CaptionBand!.Value;
            double top = (palette.Border?.Top?.Width ?? 0) + (band.Border?.Top?.Width ?? 0) + Math.Max(band.PaddingTop, 1 / scale);
            double bottom = 32 - (band.Border?.Bottom?.Width ?? 0) - Math.Max(band.PaddingBottom, 1 / scale);
            double topGap = face.Bounds.Y / scale - top;
            double bottomGap = bottom - (face.Bounds.Y + face.Bounds.Height) / scale;
            Assert.That(topGap, Is.EqualTo(bottomGap).Within(1 / scale + .01),
                "The face should keep equal colour gaps inside the painted band after inward snapping.");
        }
        AssertBandGaps(standard[0], 1);
        AssertBandGaps(scaled[0], 1.5);
        LogicalBounds shortSlot = UiFrameChromeLayout.ButtonBounds(3, width, border, 24,
            CaptionLayout.Ordinary);
        Assert.That(standard[0].Bounds.Width, Is.LessThan(standardSlot.Width));
        Assert.That(standard[0].Bounds.Height, Is.LessThan(standardSlot.Height));
        Assert.That(closeOnly[0].Bounds.Width, Is.LessThan(shortSlot.Width));
        Assert.That(closeOnly[0].Bounds.Height, Is.LessThan(shortSlot.Height));
        Assert.That(closeOnly[0].Bounds.Width, Is.LessThan(standard[0].Bounds.Width),
            "CloseOnly faces should shrink to fit the 24px tool-window caption.");
        Assert.That(scaled[0].Bounds.Width / 1.5, Is.EqualTo(standard[0].Bounds.Width).Within(1),
            "The face should retain its logical size at a scaled display density.");
        foreach ((VulkanDrawPayloadView<VulkanRoundedBox> face, double scale) in standard.Select(face => (face, 1d))
            .Concat(scaled.Select(face => (face, 1.5))))
        {
            Assert.That(face.Payload.Radius / scale, Is.GreaterThan(0));
        }
    }

    [Test]
    public void Xp_blue_narrow_fractional_frame_keeps_faces_and_glyphs_inside_caption_slots()
    {
        const double width = 104, height = 80, border = 4, titleHeight = 24, scale = 1.25;
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        UiGeometrySnapshot geometry = FrameGeometry(width, height, scale, border, titleHeight, palette,
            maximised: false);
        using var drawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));

        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);

        VulkanDrawPayloadView<VulkanRoundedBox>[] faces = drawing.Operations.Payloads<VulkanRoundedBox>().ToArray();
        Assert.That(faces, Has.Length.EqualTo(3));
        RgbaColor[] glyphs = [palette.Minimise.Glyph, palette.Maximise.Glyph, palette.Close.Glyph];
        for (int button = 1; button <= 3; button++)
        {
            LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight,
                CaptionLayout.Ordinary);
            VulkanDrawPayloadView<VulkanRoundedBox> face = faces.Single(candidate => candidate.Bounds.X >= slot.X * scale - 1 &&
                candidate.Bounds.X + candidate.Bounds.Width <= slot.Right * scale + 1);
            Assert.That(face.Bounds.Y, Is.GreaterThanOrEqualTo(slot.Y * scale - 1));
            Assert.That(face.Bounds.Y + face.Bounds.Height, Is.LessThanOrEqualTo(slot.Bottom * scale + 1));
            Assert.That(face.Bounds.X, Is.GreaterThanOrEqualTo(border * scale));
            Assert.That(face.Bounds.X + face.Bounds.Width, Is.LessThanOrEqualTo((width - border) * scale));
            Assert.That(face.Bounds.Y + face.Bounds.Height, Is.LessThanOrEqualTo(titleHeight * scale + 1),
                "The face must stay above the client content area.");

            VulkanDrawPayloadView<VulkanImageDraw> artwork = ImagesWithin(drawing, slot, scale).Single();
            CapturedIcon expectedArtwork = button switch
            {
                1 => palette.Minimise.GlyphImage!.Value,
                2 => palette.Maximise.GlyphImage!.Value,
                _ => palette.Close.GlyphImage!.Value
            };
            AssertArtwork(artwork, expectedArtwork, glyphs[button - 1]);
            Assert.That(artwork.Bounds.X, Is.GreaterThanOrEqualTo(slot.X * scale - 1));
            Assert.That(artwork.Bounds.X + artwork.Bounds.Width, Is.LessThanOrEqualTo(slot.Right * scale + 1));
            Assert.That(artwork.Bounds.Y, Is.GreaterThanOrEqualTo(slot.Y * scale - 1));
            Assert.That(artwork.Bounds.Y + artwork.Bounds.Height, Is.LessThanOrEqualTo(titleHeight * scale + 1),
                $"Caption role {button} artwork should stay within its surviving slot and outside client content.");
            Assert.That(artwork.Clip.X, Is.GreaterThanOrEqualTo(slot.X * scale - 1));
            Assert.That(artwork.Clip.X + artwork.Clip.Width, Is.LessThanOrEqualTo(slot.Right * scale + 1));
            Assert.That(artwork.Clip.Y, Is.GreaterThanOrEqualTo(slot.Y * scale - 1));
            Assert.That(artwork.Clip.Y + artwork.Clip.Height, Is.LessThanOrEqualTo(titleHeight * scale + 1));
        }
    }

    [Test]
    public void Xp_blue_small_slots_are_suppressed_independently_and_too_short_caption_suppresses_all_faces()
    {
        const double width = 46, height = 100, border = 6, titleHeight = 32, scale = 1.25;
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        UiGeometrySnapshot narrowGeometry = FrameGeometry(width, height, scale, border, titleHeight, palette, maximised: false);
        using var narrowDrawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(narrowDrawing, narrowGeometry, narrowGeometry.Frame!);
        VulkanDrawPayloadView<VulkanRoundedBox>[] narrowFaces = narrowDrawing.Operations.Payloads<VulkanRoundedBox>().ToArray();
        Assert.That(narrowFaces, Has.Length.EqualTo(1), "Only the surviving Close slot is wide enough for a face.");
        LogicalBounds closeSlot = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, CaptionLayout.Ordinary);
        Assert.That(narrowFaces[0].Bounds.X, Is.GreaterThanOrEqualTo(closeSlot.X * scale));
        Assert.That(narrowFaces[0].Bounds.X + narrowFaces[0].Bounds.Width, Is.LessThanOrEqualTo(closeSlot.Right * scale));
        Assert.That(UiFrameChromeLayout.HitButton(closeSlot.X + closeSlot.Width / 2,
            closeSlot.Y + closeSlot.Height / 2, width, border, titleHeight, CaptionLayout.Ordinary), Is.EqualTo(3));
        Assert.That(UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, CaptionLayout.Ordinary),
            Is.EqualTo(new LogicalBounds(-24, 6, 32, 26)), "Paint suppression must not alter the native hit slot.");

        UiGeometrySnapshot shortGeometry = FrameGeometry(500, height, scale, border, 12, palette, maximised: false);
        using var shortDrawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, 500, height));
        UiFrameDrawing.DrawFrame(shortDrawing, shortGeometry, shortGeometry.Frame!);
        Assert.That(shortDrawing.Operations.Payloads<VulkanRoundedBox>(), Is.Empty,
            "A caption too short to maintain the minimum face height should keep glyphs and faces off the band.");
        Assert.That(UiFrameChromeLayout.ButtonBounds(3, 500, border, 12, CaptionLayout.Ordinary),
            Is.EqualTo(new LogicalBounds(462, 6, 32, 6)), "The caption slot remains available to native input.");
    }

    [Test]
    public void Xp_blue_hover_press_and_drag_out_change_face_state_without_moving_caption_slots()
    {
        const double width = 500, height = 300, border = 6, titleHeight = 32;
        using var sampler = new FrameThemeSampler();
        FrameThemePalette normal = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        FrameThemePalette inactive = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: false, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        FrameThemePalette hover = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 3, pressed: 0, contentWidth: width, contentHeight: height);
        FrameThemePalette pressed = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 3, pressed: 3, contentWidth: width, contentHeight: height);
        FrameThemePalette draggedOut = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 3, contentWidth: width, contentHeight: height);

        (RgbaColor? Background, RgbColor? Border, RgbColor? Lower) DrawCloseFace(
            FrameThemePalette palette, bool active, int hovered, int down)
        {
            UiGeometrySnapshot geometry = FrameGeometry(width, height, 1, border, titleHeight, palette, maximised: false);
            using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
            UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame! with
                { Active = active, HoveredButton = hovered, PressedButton = down });
            LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, CaptionLayout.Ordinary);
            VulkanDrawPayloadView<VulkanRoundedBox> face = drawing.Operations.Payloads<VulkanRoundedBox>().Single(box =>
                box.Bounds.X >= slot.X && box.Bounds.Y >= slot.Y &&
                box.Bounds.X + box.Bounds.Width <= slot.Right && box.Bounds.Y + box.Bounds.Height <= slot.Bottom);
            return (face.Payload.Background, face.Payload.BorderColour, face.Payload.BottomBorderColour);
        }

        var normalFace = DrawCloseFace(normal, true, 0, 0);
        var inactiveFace = DrawCloseFace(inactive, false, 0, 0);
        var hoverFace = DrawCloseFace(hover, true, 3, 0);
        var pressedFace = DrawCloseFace(pressed, true, 3, 3);
        var draggedOutFace = DrawCloseFace(draggedOut, true, 0, 3);

        Assert.That(inactiveFace, Is.Not.EqualTo(normalFace), "The inactive frame should use its sampled face state.");
        Assert.That(hoverFace, Is.Not.EqualTo(normalFace), "Hover should change the close face appearance.");
        Assert.That(pressedFace, Is.Not.EqualTo(hoverFace), "Press should recess the close face while hovered.");
        Assert.That(draggedOutFace, Is.EqualTo(normalFace),
            "Dragging outside the pressed target should restore the normal face appearance.");
    }

    [Test]
    public void Compiled_XP_close_uses_copied_gradient_and_rim_winners_and_explicit_none_uses_solid_fill()
    {
        const double width = 500, height = 300, border = 6, titleHeight = 32;
        StyleSheet compiled = SuppliedThemes.WindowsXpBlue;
        StyleSheet copy = new(compiled.Rules, ThemeAppearance.Light);
        var gradientTop = new RgbaColor(19, 47, 83, 255);
        var gradientBottom = new RgbaColor(181, 149, 117, 255);
        var rim = new RgbColor(37, 73, 109);
        var solid = new RgbaColor(131, 89, 47, 255);
        StyleSheet authored = CompileStyleSheet("""
            .gubb-frame-button.gubb-frame-close {
              background-image: linear-gradient(to bottom, #132f53 0%, #132f53 25%, #b59575 75%, #b59575 100%);
              background-color: #83592f;
              border-top-color: #25496d; border-left-color: #25496d; border-right-color: #25496d;
            }
            """);
        FrameThemePalette sampled;
        using (var sampler = new FrameThemeSampler())
            sampled = sampler.Sample([copy, authored], UiNativeTargetKind.Win32,
                active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        Assert.That(sampled.Treatment, Is.EqualTo(FrameThemeTreatment.Generic));
        UiGeometrySnapshot geometry = FrameGeometry(width, height, 1, border, titleHeight, sampled, maximised: false);
        LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, sampled.CaptionLayout);
        using var gradientDrawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(gradientDrawing, geometry, geometry.Frame!);
        VulkanDrawPayloadView<VulkanRoundedBox> gradientFace = gradientDrawing.Operations.Payloads<VulkanRoundedBox>().Single(box =>
            box.Bounds.X >= slot.X && box.Bounds.Y >= slot.Y && box.Bounds.X + box.Bounds.Width <= slot.Right);
        Assert.That(gradientFace.Payload.BorderColour, Is.EqualTo(rim));
        Assert.That(gradientDrawing.Operations.Fills().Any(fill =>
            fill.Bounds.X >= gradientFace.Bounds.X && fill.Bounds.X + fill.Bounds.Width <= gradientFace.Bounds.X + gradientFace.Bounds.Width &&
            (Matches(fill, gradientTop) || Matches(fill, gradientBottom))), Is.True);

        StyleSheet reset = CompileStyleSheet(".gubb-frame-button.gubb-frame-close { background-image: none; background-color: #83592f; }");
        using var resetSampler = new FrameThemeSampler();
        FrameThemePalette resetPalette = resetSampler.Sample([copy, reset], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        Assert.That(resetPalette.Close.ImageWinner, Is.True);
        Assert.That(resetPalette.Close.FillGradient, Is.Null);
        UiGeometrySnapshot resetGeometry = FrameGeometry(width, height, 1, border, titleHeight, resetPalette, maximised: false);
        using var resetDrawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(resetDrawing, resetGeometry, resetGeometry.Frame!);
        VulkanDrawPayloadView<VulkanRoundedBox> resetFace = resetDrawing.Operations.Payloads<VulkanRoundedBox>().Single(box =>
            box.Bounds.X >= slot.X && box.Bounds.Y >= slot.Y && box.Bounds.X + box.Bounds.Width <= slot.Right);
        Assert.That(resetFace.Payload.Background, Is.EqualTo(solid));
        Assert.That(resetDrawing.Operations.Fills().Any(fill =>
            fill.Bounds.X >= resetFace.Bounds.X && fill.Bounds.X + fill.Bounds.Width <= resetFace.Bounds.X + resetFace.Bounds.Width &&
            (Matches(fill, gradientTop) || Matches(fill, gradientBottom))), Is.False);
    }

    [Test]
    public void Compiled_XP_frame_copy_recolours_surface_band_and_every_button_then_none_uses_solid_parts()
    {
        const double width = 500, height = 300, border = 6, titleHeight = 32;
        StyleSheet copy = new(SuppliedThemes.WindowsXpBlue.Rules, ThemeAppearance.Light);
        RgbaColor top = new(19, 47, 83, 255), bottom = new(181, 149, 117, 255), rim = new(37, 73, 109, 255);
        RgbaColor solid = new(131, 89, 47, 255);
        StyleSheet authored = CompileStyleSheet("""
            .gubb-frame { background-color: #83592f; border-top-color: #25496d; }
            .gubb-frame-title-band {
              background-image: linear-gradient(to bottom, #132f53 0%, #132f53 25%, #b59575 75%, #b59575 100%);
              border-bottom-color: #25496d; padding-top: 1px;
            }
            .gubb-frame-button {
              background-image: linear-gradient(to bottom, #132f53 0%, #132f53 25%, #b59575 75%, #b59575 100%);
              border-top-color: #25496d; border-left-color: #25496d; border-right-color: #25496d;
            }
            .gubb-frame-button.gubb-frame-close {
              background-image: linear-gradient(to bottom, #132f53 0%, #132f53 25%, #b59575 75%, #b59575 100%);
              border-top-color: #25496d; border-left-color: #25496d; border-right-color: #25496d;
            }
            """);

        FrameThemePalette palette;
        using (var sampler = new FrameThemeSampler())
            palette = sampler.Sample([copy, authored], UiNativeTargetKind.Win32, true, 0, 0, width, height);

        Assert.That(palette.Treatment, Is.EqualTo(FrameThemeTreatment.Generic), "The copied sheet must not use supplied-theme identity.");
        Assert.That(palette.SurfacePart is { ArtworkWinner: true, Artwork: "xp-blue", FillWinner: true }, Is.True);
        Assert.That(palette.SurfacePart!.Value.Fill, Is.EqualTo(solid));
        Assert.That(palette.SurfacePart.Value.Border?.Top?.Color, Is.EqualTo(rim));
        Assert.That(palette.CaptionBand is { ArtworkWinner: true, Artwork: "xp-blue", ImageWinner: true }, Is.True);
        Assert.That(palette.CaptionBand!.Value.FillGradient?.Stops[0].Colour, Is.EqualTo(top));
        Assert.That(palette.CaptionBand.Value.FillGradient?.Stops[^1].Colour, Is.EqualTo(bottom));
        Assert.That(new[] { palette.Minimise, palette.Maximise, palette.Close }.All(button =>
            button.ImageWinner && button.FrameArtworkWinner && button.FrameArtwork == "xp-blue" && button.Border?.Top?.Color == rim), Is.True);

        UiGeometrySnapshot geometry = FrameGeometry(width, height, 1, border, titleHeight, palette, maximised: false);
        using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);
        Assert.That(drawing.Operations.Payloads<VulkanRoundedBox>().ToArray(), Has.Length.EqualTo(3));
        Assert.That(drawing.Operations.Fills().Any(fill => Matches(fill, top)), Is.True);
        Assert.That(drawing.Operations.Fills().Any(fill => Matches(fill, bottom)), Is.True);
        Assert.That(drawing.Operations.Fills().Any(fill => Matches(fill, rim)), Is.True);

        StyleSheet reset = CompileStyleSheet("""
            .gubb-frame-title-band { background-image: none; background-color: #83592f; }
            .gubb-frame-button { background-image: none; background-color: #83592f; }
            .gubb-frame-button.gubb-frame-close { background-image: none; background-color: #83592f; }
            """);
        using var resetSampler = new FrameThemeSampler();
        FrameThemePalette resetPalette = resetSampler.Sample([copy, reset], UiNativeTargetKind.Win32, true, 0, 0, width, height);
        Assert.That(resetPalette.CaptionBand!.Value.ImageWinner, Is.True);
        Assert.That(resetPalette.CaptionBand.Value.FillGradient, Is.Null);
        Assert.That(resetPalette.Minimise.FillGradient, Is.Null);
        UiGeometrySnapshot resetGeometry = FrameGeometry(width, height, 1, border, titleHeight, resetPalette, maximised: false);
        using var resetDrawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(resetDrawing, resetGeometry, resetGeometry.Frame!);
        Assert.That(resetDrawing.Operations.Payloads<VulkanRoundedBox>().All(box => box.Payload.Background == solid), Is.True);
        Assert.That(resetDrawing.Operations.Fills().Any(fill => Matches(fill, top) || Matches(fill, bottom)), Is.False);
    }

    private static StyleSheet CompileStyleSheet(string css)
    {
        CompiledUiDescription compiled = HtmlUiCompiler.Compile($"<style>{css}</style><div></div>", "frame-test.html");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }

    [TestCase(500, 300, false, false)]
    [TestCase(420, 240, false, false)]
    [TestCase(500, 300, true, false)]
    [TestCase(120, 100, false, false)]
    [TestCase(120, 100, false, true)]
    public void Xp_blue_caption_geometry_keeps_hit_slots_and_title_clearance(
        double width, double height, bool maximised, bool closeOnly)
    {
        UiFrameCaptionPolicy policy = closeOnly ? UiFrameCaptionPolicy.CloseOnly : UiFrameCaptionPolicy.Standard;
        double border = maximised ? 0 : 6;
        const double titleHeight = 32;
        var icon = RasterImage.FromDecoded(new DecodedRasterImage(16, 16, new byte[16 * 16 * 4]))
            .Capture(new RgbaColor(255, 255, 255, 255));
        var image = UiFrameChromeLayout.CaptionLayout(icon, width, height, border, titleHeight,
            CaptionLayout.Ordinary, policy);
        int firstButton = policy == UiFrameCaptionPolicy.CloseOnly ? 3 : 1;
        LogicalBounds firstSlot = UiFrameChromeLayout.ButtonBounds(firstButton, width, border, titleHeight,
            CaptionLayout.Ordinary);

        Assert.That(image.Icon is not null, Is.EqualTo(width > 120 || policy == UiFrameCaptionPolicy.CloseOnly),
            "Caption icons should remain when the selected button span leaves enough title width.");
        if (image.Icon is { } iconBounds)
            Assert.That(iconBounds.Right, Is.LessThanOrEqualTo(image.Title.X));
        Assert.That(image.Title.Right, Is.LessThanOrEqualTo(firstSlot.X));
        Assert.That(UiFrameChromeLayout.IsTitleArea(border + 1, border + 1, width, border, titleHeight,
            CaptionLayout.Ordinary, policy), Is.True);
        for (int button = 1; button <= 3; button++)
        {
            LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight,
                CaptionLayout.Ordinary);
            int expected = UiFrameChromeLayout.IsButtonPresent(button, policy) ? button : 0;
            Assert.That(UiFrameChromeLayout.HitButton(slot.X + slot.Width / 2, slot.Y + slot.Height / 2,
                width, border, titleHeight, CaptionLayout.Ordinary, policy), Is.EqualTo(expected));
        }
        Assert.That(UiFrameChromeLayout.HitButton(width - border - UiFrameChromeLayout.ButtonSpan(
                CaptionLayout.Ordinary, policy) - 1, titleHeight / 2, width, border,
            titleHeight, CaptionLayout.Ordinary, policy), Is.Zero,
            "The title-to-button clearance should remain a non-button drag area.");
    }

    [Test]
    public void Tool_window_title_height_is_compact_and_small_titles_clamp_button_height()
    {
        Assert.That(UiFrameChromeLayout.TitleHeight(new UiWindowOptions("tool", 100, 100) { ToolWindow = true }), Is.EqualTo(24));
        Assert.That(UiFrameChromeLayout.TitleHeight(new UiWindowOptions("standard", 100, 100)), Is.EqualTo(32));
        Assert.That(UiFrameChromeLayout.ButtonBounds(3, 80, 2, 1, CaptionLayout.Ordinary).Height, Is.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => UiFrameChromeLayout.ButtonBounds(0, 100, 1, 20, CaptionLayout.Ordinary));
    }

    [Test]
    public void Xp_caption_uses_authored_title_typography_and_none_then_restores_supplied_artwork()
    {
        const double width = 500, height = 300, border = 6, titleHeight = 32;
        StyleSheet copy = new(SuppliedThemes.WindowsXpBlue.Rules, ThemeAppearance.Light);
        StyleSheet authored = CompileStyleSheet("""
            .gubb-frame-title { font-family: Fixture Serif; font-size: 19px; font-weight: 700; }
            .gubb-frame-title-band {
              -gubb-caption-frame-artwork: none;
              background-image: none;
              background-color: #83592f;
            }
            """);
        using var sampler = new FrameThemeSampler();
        FrameThemePalette customized = sampler.Sample([copy, authored], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        Assert.That(customized.TitleFontFamily, Is.EqualTo("Fixture Serif"));
        Assert.That(customized.TitleFontSize, Is.EqualTo(19));
        Assert.That(customized.TitleFontWeight, Is.EqualTo(FontWeight.Bold));
        Assert.That(customized.CaptionBand, Is.Not.Null);
        Assert.That(customized.CaptionBand!.Value.ArtworkWinner, Is.True);
        Assert.That(customized.CaptionBand.Value.Artwork, Is.EqualTo("none"));
        Assert.That(customized.CaptionBand.Value.ImageWinner, Is.True);
        Assert.That(customized.CaptionBand.Value.FillGradient, Is.Null);
        RgbaColor titleBandFill = new(131, 89, 47, 255);
        Assert.That(customized.CaptionBand.Value.Fill, Is.EqualTo(titleBandFill));

        UiGeometrySnapshot customizedGeometry = FrameGeometry(width, height, 1, border, titleHeight, customized,
            maximised: false);
        using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(drawing, customizedGeometry, customizedGeometry.Frame!);
        FrameThemePartPalette band = customized.CaptionBand.Value;
        double bandY = Math.Min(titleHeight, Math.Min(titleHeight, customized.Border?.Top?.Width ?? 0) +
            (band.Border?.Top?.Width ?? 0));
        double bandHeight = Math.Max(0, titleHeight - bandY - Math.Min(titleHeight, band.Border?.Bottom?.Width ?? 0));
        var titleBandBounds = new LogicalBounds(0, bandY, width, bandHeight);
        VulkanDrawOperation titleBandPaint = drawing.Operations.Fills().Single(fill =>
            fill.Bounds == new PixelBounds((int)titleBandBounds.X, (int)titleBandBounds.Y,
                (int)titleBandBounds.Width, (int)titleBandBounds.Height));
        Assert.That(Matches(titleBandPaint, new RgbaColor(titleBandFill.R, titleBandFill.G, titleBandFill.B, titleBandFill.A)), Is.True,
            "The title band must paint the authored literal colour in its resolved band bounds.");
        VulkanText title = drawing.Operations.Payloads<VulkanText>()
            .Single(operation => operation.Payload.Text == "frame").Payload;
        Assert.That(title.FontFamily, Is.EqualTo("Fixture Serif"));
        Assert.That(title.FontSize, Is.EqualTo(19));
        Assert.That(title.Weight, Is.EqualTo(FontWeight.Bold));

        LogicalBounds[] buttonSlots = Enumerable.Range(1, 3)
            .Select(button => UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight, CaptionLayout.Ordinary))
            .ToArray();
        VulkanDrawPayloadView<VulkanImageDraw>[] buttonGlyphs = buttonSlots.Select(slot => ImagesWithin(drawing, slot).Single()).ToArray();
        FrameThemeButtonPalette[] buttonPalettes = [customized.Minimise, customized.Maximise, customized.Close];
        for (int index = 0; index < buttonGlyphs.Length; index++)
            AssertArtwork(buttonGlyphs[index], buttonPalettes[index].GlyphImage!.Value, buttonPalettes[index].Glyph);
        Assert.That(ImagesWithin(drawing, titleBandBounds).Except(buttonGlyphs), Is.Empty,
            "Suppressing title-band artwork must retain button glyph images without emitting a band raster image.");

        FrameThemePalette reset = sampler.Sample([copy], UiNativeTargetKind.Win32, active: true, hovered: 0, pressed: 0,
            contentWidth: width, contentHeight: height);
        Assert.That(reset.CaptionBand, Is.Not.Null);
        Assert.That(reset.CaptionBand!.Value.Artwork, Is.EqualTo("xp-blue"));
        Assert.That(reset.TitleFontSize, Is.EqualTo(16));
        Assert.That(reset.TitleFontWeight, Is.EqualTo(FontWeight.Normal));
        Assert.That(customized.CaptionBand!.Value.Artwork, Is.EqualTo("none"));
        Assert.That(customized.TitleFontFamily, Is.EqualTo("Fixture Serif"));

        LogicalBounds customizedClose = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight,
            customized.CaptionLayout);
        LogicalBounds resetClose = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, reset.CaptionLayout);
        Assert.That(reset.CaptionLayout, Is.EqualTo(customized.CaptionLayout));
        Assert.That(customizedClose, Is.EqualTo(resetClose));
        Assert.That(UiFrameChromeLayout.HitButton(customizedClose.X + customizedClose.Width / 2,
            customizedClose.Y + customizedClose.Height / 2, width, border, titleHeight, customized.CaptionLayout), Is.EqualTo(3));
    }

    [Test]
    public void Caption_icon_keeps_null_geometry_and_fits_rectangular_images_before_title()
    {
        var image = RasterImage.FromDecoded(new DecodedRasterImage(32, 8, new byte[32 * 8 * 4]))
            .Capture(new RgbaColor(255, 255, 255, 255));
        var originalTitle = new LogicalBounds(9, 7, 126, 20);

        var withoutIcon = UiFrameChromeLayout.CaptionLayout(null, 240, 200, 1, 32,
            CaptionLayout.Ordinary, UiFrameCaptionPolicy.Standard);
        var withIcon = UiFrameChromeLayout.CaptionLayout(image, 240, 200, 1, 32,
            CaptionLayout.Ordinary, UiFrameCaptionPolicy.Standard);

        Assert.That(withoutIcon.Icon, Is.Null);
        Assert.That(withoutIcon.Title, Is.EqualTo(originalTitle));
        Assert.That(withIcon.Icon, Is.EqualTo(new LogicalBounds(9, 14, 16, 4)));
        Assert.That(withIcon.Title, Is.EqualTo(new LogicalBounds(33, 7, 102, 20)));
        Assert.That(withIcon.Icon!.Value.Right, Is.LessThanOrEqualTo(withIcon.Title.X));
    }

    [Test]
    public void Caption_icon_omits_image_when_title_is_too_narrow_and_centres_compact_image()
    {
        var image = RasterImage.FromDecoded(new DecodedRasterImage(8, 8, new byte[8 * 8 * 4]))
            .Capture(new RgbaColor(255, 255, 255, 255));
        var narrow = UiFrameChromeLayout.CaptionLayout(image, 153, 200, 1, 32,
            CaptionLayout.Ordinary, UiFrameCaptionPolicy.Standard);
        var compact = UiFrameChromeLayout.CaptionLayout(image, 240, 200, 1, 24,
            CaptionLayout.Ordinary, UiFrameCaptionPolicy.CloseOnly);
        var tooShort = UiFrameChromeLayout.CaptionLayout(image, 240, 200, 1, 12,
            CaptionLayout.Ordinary, UiFrameCaptionPolicy.Standard);
        var tooShallow = UiFrameChromeLayout.CaptionLayout(image, 240, 12, 1, 32,
            CaptionLayout.Ordinary, UiFrameCaptionPolicy.Standard);

        Assert.That(narrow.Icon, Is.Null);
        Assert.That(narrow.Title, Is.EqualTo(new LogicalBounds(9, 7, 39, 20)));
        Assert.That(compact.Icon, Is.EqualTo(new LogicalBounds(9, 4, 16, 16)));
        Assert.That(compact.Title.Y, Is.EqualTo(2));
        Assert.That(compact.Icon!.Value.Right, Is.LessThanOrEqualTo(compact.Title.X));
        Assert.That(tooShort.Icon, Is.Null);
        Assert.That(tooShallow.Icon, Is.Null);
    }

    [Test]
    public void Caption_icon_records_scaled_clipped_image_and_null_frame_has_no_image()
    {
        var image = new DecodedRasterImage(16, 8, new byte[16 * 8 * 4]);
        var icon = RasterImage.FromDecoded(image);
        UiGeometrySnapshot Geometry(IconImage? frameIcon) => new(new WindowGeometry(new LogicalBounds(0, 0, 276, 368), 1.5),
            420, 600, Frame: new UiFrameSnapshot(UiNativeTargetKind.Win32, "caption", true, false,
                0, 0, 2, 32, Icon: frameIcon));

        UiWindowOptions options = new("caption", 280, 400) { Icon = icon };
        UiGeometrySnapshot withIconGeometry = Geometry(options.Icon);
        using var withIcon = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 280, 400),
            new PixelBounds(18, 20, 15, 8));
        UiFrameDrawing.DrawFrame(withIcon, withIconGeometry, withIconGeometry.Frame!);
        var imageDraw = withIcon.Operations.Payloads<VulkanImageDraw>().Single();

        Assert.That(imageDraw.Bounds, Is.EqualTo(new PixelBounds(15, 18, 24, 12)));
        Assert.That(imageDraw.Clip, Is.EqualTo(new PixelBounds(18, 20, 15, 8)));
        Assert.That(imageDraw.Payload.Source, Is.SameAs(image));

        UiGeometrySnapshot noIconGeometry = Geometry(null);
        using var withoutIcon = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 280, 400));
        UiFrameDrawing.DrawFrame(withoutIcon, noIconGeometry, noIconGeometry.Frame!);
        Assert.That(withoutIcon.Operations.Payloads<VulkanImageDraw>(), Is.Empty);
    }

    [Test]
    public void Caption_icon_resolves_svg_current_colour_at_draw_scale_and_keeps_fixed_colour()
    {
        SvgImage svg = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"20\" height=\"10\" viewBox=\"0 0 20 10\"><path d=\"M0 0h10v10H0z\" fill=\"currentColor\"/><path d=\"M10 0h10v10h-10z\" fill=\"#cc3311\"/></svg>"));
        UiWindowOptions options = new("caption", 280, 400) { Icon = svg };

        UiGeometrySnapshot Geometry(RgbaColor titleColour) => new(
            new WindowGeometry(new LogicalBounds(0, 0, 276, 368), 1.5), 420, 600,
            Frame: new UiFrameSnapshot(UiNativeTargetKind.Win32, "caption", true, false,
                0, 0, 2, 32,
                new FrameThemePalette(null, titleColour, default, default, default),
                Icon: options.Icon));

        UiGeometrySnapshot firstGeometry = Geometry(new RgbaColor(25, 90, 180, 192));
        using var firstDrawing = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 280, 400),
            new PixelBounds(18, 20, 15, 8));
        UiFrameDrawing.DrawFrame(firstDrawing, firstGeometry, firstGeometry.Frame!);
        var firstDraw = firstDrawing.Operations.Payloads<VulkanImageDraw>().Single();
        DecodedRasterImage firstCapture = firstDraw.Payload.Source;

        Assert.That(firstDraw.Bounds, Is.EqualTo(new PixelBounds(15, 18, 24, 12)));
        Assert.That(firstDraw.Clip, Is.EqualTo(new PixelBounds(18, 20, 15, 8)));
        Assert.That(firstCapture.Width, Is.EqualTo(24));
        Assert.That(firstCapture.Height, Is.EqualTo(12));
        Assert.That(Pixel(firstCapture, 4, 6), Is.EqualTo(new byte[] { 25, 90, 180, 192 }));
        Assert.That(Pixel(firstCapture, 18, 6), Is.EqualTo(new byte[] { 204, 51, 17, 255 }));

        UiGeometrySnapshot secondGeometry = Geometry(new RgbaColor(190, 70, 35, 128));
        using var secondDrawing = new VulkanDrawingContext(2, 0, 0, new LogicalBounds(0, 0, 280, 400));
        UiFrameDrawing.DrawFrame(secondDrawing, secondGeometry, secondGeometry.Frame!);
        DecodedRasterImage secondCapture = secondDrawing.Operations.Payloads<VulkanImageDraw>().Single().Payload.Source;

        Assert.That(secondCapture.Width, Is.EqualTo(32));
        Assert.That(secondCapture.Height, Is.EqualTo(16));
        Assert.That(Pixel(secondCapture, 4, 4), Is.EqualTo(new byte[] { 190, 70, 35, 128 }));
        Assert.That(Pixel(secondCapture, 18, 4), Is.EqualTo(new byte[] { 204, 51, 17, 255 }));
        Assert.That(Pixel(firstCapture, 4, 6), Is.EqualTo(new byte[] { 25, 90, 180, 192 }));

        static byte[] Pixel(DecodedRasterImage image, int x, int y) =>
            image.RgbaPixels.Slice((y * image.Width + x) * 4, 4).ToArray();
    }

    [Test]
    public void Managed_frame_theme_sampler_uses_shared_fallback_and_host_cache_inputs()
    {
        using var sampler = new FrameThemeSampler();
        IReadOnlyList<StyleSheet> themes = Array.Empty<StyleSheet>();

        FrameThemePalette win32 = sampler.Sample(themes, UiNativeTargetKind.Win32, active: true, hovered: 1,
            pressed: 0, contentWidth: 300, contentHeight: 200);
        FrameThemePalette cached = sampler.Sample(themes, UiNativeTargetKind.Win32, active: true, hovered: 1,
            pressed: 0, contentWidth: 300, contentHeight: 200);
        FrameThemePalette wayland = sampler.Sample(themes, UiNativeTargetKind.Wayland, active: true, hovered: 1,
            pressed: 0, contentWidth: 300, contentHeight: 200);
        FrameThemePalette win32PressedElsewhere = sampler.Sample(themes, UiNativeTargetKind.Win32, active: true,
            hovered: 1, pressed: 2, contentWidth: 300, contentHeight: 200);
        FrameThemePalette waylandPressedElsewhere = sampler.Sample(themes, UiNativeTargetKind.Wayland, active: true,
            hovered: 1, pressed: 2, contentWidth: 300, contentHeight: 200);

        Assert.That(win32, Is.EqualTo(cached));
        Assert.That(win32.Surface, Is.EqualTo(new RgbaColor(56, 56, 56, 255)));
        Assert.That(win32.Minimise.Fill, Is.EqualTo(new RgbaColor(89, 89, 89, 255)));
        Assert.That(wayland.Surface, Is.EqualTo(win32.Surface));
        Assert.That(wayland.Minimise.Fill, Is.EqualTo(win32.Minimise.Fill));
        Assert.That(win32.SurfacePart!.Value.Radius, Is.EqualTo(8));
        Assert.That(wayland.SurfacePart!.Value.Radius, Is.EqualTo(win32.SurfacePart!.Value.Radius));
        Assert.That(win32PressedElsewhere.Minimise.Fill, Is.Null);
        Assert.That(waylandPressedElsewhere.Minimise.Fill, Is.EqualTo(new RgbaColor(89, 89, 89, 255)));
        Assert.That(win32.Treatment, Is.EqualTo(FrameThemeTreatment.Generic));
    }

    [Test]
    public void Failed_frame_candidate_does_not_poison_repeated_or_later_sampling()
    {
        const double width = 1000, height = 300, border = 1, titleHeight = 32;
        using var sampler = new FrameThemeSampler();
        IReadOnlyList<StyleSheet> initialThemes = [SuppliedThemes.WindowsXpBlue];
        FrameThemePalette initial = sampler.Sample(initialThemes, UiNativeTargetKind.Win32, active: true,
            hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        StyleSheet invalidFrame = CompileStyleSheet("""
            .gubb-frame-title { background-image: linear-gradient(to bottom, #000000 0%, #ffffff 100%); }
            """);
        IReadOnlyList<StyleSheet> invalidThemes = [invalidFrame];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            NotSupportedException? exception = Assert.Throws<NotSupportedException>(() => sampler.Sample(invalidThemes,
                UiNativeTargetKind.Win32, active: true, hovered: 0, pressed: 0,
                contentWidth: width, contentHeight: height));
            Assert.That(exception!.Message, Does.Contain("for frame title text"));
            Assert.That(exception.Message, Does.Contain("winning selector '.gubb-frame-title'"));
        }
        FrameThemePalette initialAfterInvalid = sampler.Sample(initialThemes, UiNativeTargetKind.Win32, active: true,
            hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        IReadOnlyList<StyleSheet> finalThemes = [SuppliedThemes.Windows7];
        FrameThemePalette final = sampler.Sample(finalThemes, UiNativeTargetKind.Win32, active: true,
            hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        Assert.That(initial.CaptionLayout, Is.EqualTo(CaptionLayout.Ordinary));
        Assert.That(initial.Treatment, Is.EqualTo(FrameThemeTreatment.WindowsXpBlue));
        Assert.That(final.CaptionLayout, Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(final.Treatment, Is.EqualTo(FrameThemeTreatment.Windows7));
        Assert.That(UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, initial.CaptionLayout),
            Is.EqualTo(new LogicalBounds(967, 1, 32, 31)));
        Assert.That(UiFrameChromeLayout.ButtonBounds(1, width, border, titleHeight, final.CaptionLayout),
            Is.EqualTo(new LogicalBounds(904, 0, 26, 19)));
        Assert.That(UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, final.CaptionLayout),
            Is.EqualTo(new LogicalBounds(930, 0, 24, 19)));
        Assert.That(UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, final.CaptionLayout),
            Is.EqualTo(new LogicalBounds(954, 0, 43, 19)));

        VulkanDrawOperation[] Paint(FrameThemePalette palette)
        {
            UiGeometrySnapshot geometry = FrameGeometry(width, height, 1, border, titleHeight, palette, maximised: false);
            using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
            UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);
            return drawing.Operations.ToArray();
        }

        AssertPaletteEquivalent(initial, initialAfterInvalid,
            "Repeated rejection must leave every field of the previous valid palette observable.");
        AssertPaintEquivalent(Paint(initialAfterInvalid), Paint(initial),
            "Repeated rejection must preserve the previous valid frame paint.");

        using var freshSampler = new FrameThemeSampler();
        FrameThemePalette freshFinal = freshSampler.Sample(finalThemes, UiNativeTargetKind.Win32, active: true,
            hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        AssertPaletteEquivalent(final, freshFinal,
            "The accepted candidate must match a fresh sampler's complete palette.");
        AssertPaintEquivalent(Paint(final), Paint(freshFinal),
            "The accepted candidate must match a fresh sampler's frame paint.");

        static void AssertPaletteEquivalent(FrameThemePalette expected, FrameThemePalette actual, string message)
        {
            static FrameThemeButtonPalette WithoutImage(FrameThemeButtonPalette button) => button with { GlyphImage = null };
            static FrameThemePalette WithoutImages(FrameThemePalette palette) => palette with
            {
                Minimise = WithoutImage(palette.Minimise),
                Maximise = WithoutImage(palette.Maximise),
                Close = WithoutImage(palette.Close)
            };

            Assert.That(WithoutImages(actual), Is.EqualTo(WithoutImages(expected)), message);
            AssertButtonImage(expected.Minimise, actual.Minimise);
            AssertButtonImage(expected.Maximise, actual.Maximise);
            AssertButtonImage(expected.Close, actual.Close);

            static void AssertButtonImage(FrameThemeButtonPalette expectedButton, FrameThemeButtonPalette actualButton)
            {
                CapturedIcon? expectedImage = expectedButton.GlyphImage;
                CapturedIcon? actualImage = actualButton.GlyphImage;
                Assert.That(actualImage is null, Is.EqualTo(expectedImage is null));
                if (expectedImage is null || actualImage is null) return;
                Assert.That(actualImage.Value.TintWithCurrentColor, Is.EqualTo(expectedImage.Value.TintWithCurrentColor));
                Assert.That(actualImage.Value.Foreground, Is.EqualTo(expectedImage.Value.Foreground));
                foreach ((int width, int height) in new[] { (16, 16), (24, 24) })
                {
                    DecodedRasterImage actualPixels = actualImage.Value.Resolve(width, height);
                    DecodedRasterImage expectedPixels = expectedImage.Value.Resolve(width, height);
                    Assert.That(actualPixels.Width, Is.EqualTo(expectedPixels.Width));
                    Assert.That(actualPixels.Height, Is.EqualTo(expectedPixels.Height));
                    Assert.That(actualPixels.RgbaPixels.ToArray(), Is.EqualTo(expectedPixels.RgbaPixels.ToArray()));
                }
            }
        }

        static void AssertPaintEquivalent(VulkanDrawOperation[] actual, VulkanDrawOperation[] expected, string message)
        {
            Assert.That(actual, Has.Length.EqualTo(expected.Length), message);
            for (int index = 0; index < expected.Length; index++)
            {
                if (actual[index].Payload is VulkanImageDraw actualImage && expected[index].Payload is VulkanImageDraw expectedImage)
                {
                    Assert.That(actual[index].Bounds, Is.EqualTo(expected[index].Bounds), $"{message} Image {index} bounds.");
                    Assert.That(actual[index].Clip, Is.EqualTo(expected[index].Clip), $"{message} Image {index} clip.");
                    Assert.That(actual[index].RoundedClip, Is.EqualTo(expected[index].RoundedClip));
                    Assert.That(actual[index].RoundedClipBands, Is.EqualTo(expected[index].RoundedClipBands));
                    Assert.That(actual[index].ReplayTransform, Is.EqualTo(expected[index].ReplayTransform));
                    Assert.That(actualImage.Source.Width, Is.EqualTo(expectedImage.Source.Width));
                    Assert.That(actualImage.Source.Height, Is.EqualTo(expectedImage.Source.Height));
                    Assert.That(actualImage.Source.RgbaPixels.ToArray(), Is.EqualTo(expectedImage.Source.RgbaPixels.ToArray()),
                        $"{message} Image {index} pixels.");
                }
                else
                {
                    Assert.That(actual[index], Is.EqualTo(expected[index]), $"{message} Operation {index}.");
                }
            }
        }
    }

    [Test]
    public void Managed_frame_theme_sampler_captures_explicit_side_colours_and_widths()
    {
        var top = new RgbaColor(11, 21, 31, 255);
        var right = new RgbaColor(41, 51, 61, 255);
        var bottom = new RgbaColor(71, 81, 91, 255);
        var left = new RgbaColor(101, 111, 121, 255);
        var sheet = new StyleSheet([
            new StyleRule(".gubb-frame",
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(1))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(2))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(3))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(4))),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderTopStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderRightStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderBottomStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderLeftStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderTopColor, StyleValue<RgbaColor?>.From(top)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderRightColor, StyleValue<RgbaColor?>.From(right)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderBottomColor, StyleValue<RgbaColor?>.From(bottom)),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderLeftColor, StyleValue<RgbaColor?>.From(left)))
        ]);

        using var sampler = new FrameThemeSampler();
        FrameThemePalette sampled = sampler.Sample([sheet], UiNativeTargetKind.Win32, active: true, hovered: 0,
            pressed: 0, contentWidth: 300, contentHeight: 200);

        Assert.That(sampled.Border, Is.EqualTo(new FrameThemeBorder(
            new FrameThemeEdge(top, 1), new FrameThemeEdge(right, 2),
            new FrameThemeEdge(bottom, 3), new FrameThemeEdge(left, 4))));
    }

    [Test]
    public void Themed_frame_edges_meet_at_scaled_outer_bounds_without_client_damage()
    {
        RgbaColor top = new(11, 21, 31, 0), right = new(41, 51, 61, 96);
        RgbaColor bottom = new(71, 81, 91, 96), left = new(101, 111, 121, 96);
        FrameThemeBorder edges = new(new(top, 1), new(right, 1), new(bottom, 1), new(left, 1));
        FrameThemePalette palette = FramePalette(edges);
        UiGeometrySnapshot geometry = FrameGeometry(20, 20, 1.5, 4, 8, palette, maximised: false);
        using var drawing = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 20, 20));

        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);

        VulkanDrawOperation[] borderFills = drawing.Operations.Fills()
            .Where(fill => Matches(fill, top) || Matches(fill, right) || Matches(fill, bottom) || Matches(fill, left)).ToArray();
        Assert.That(borderFills, Has.Length.EqualTo(4), "Each authored edge is recorded once, including a present transparent edge.");
        AssertFrameEdge(drawing, top, new PixelBounds(0, 0, 30, 2));
        AssertFrameEdge(drawing, left, new PixelBounds(0, 2, 2, 27));
        AssertFrameEdge(drawing, right, new PixelBounds(29, 2, 1, 27));
        AssertFrameEdge(drawing, bottom, new PixelBounds(0, 29, 30, 1));
        AssertNoFrameEdgeIntersectsClient(drawing, [top, right, bottom, left], new PixelBounds(6, 12, 18, 12));
    }

    [Test]
    public void Translucent_ordinary_button_edges_submit_one_clipped_top_left_corner()
    {
        const double width = 360, height = 200, border = 6, titleHeight = 32;
        StyleSheet sheet = CompileStyleSheet("""
            .gubb-frame { -gubb-caption-layout: ordinary; }
            .gubb-frame-button {
              color: #f0f5f9; background-color: #526f89;
              border-width: 2px; border-radius: 0px;
              border-top-style: solid; border-left-style: solid;
              border-right-style: none; border-bottom-style: none;
              border-top-color: #e0102090; border-left-color: #20b05080;
            }
            """);
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([sheet], UiNativeTargetKind.Win32, active: true,
            hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        RgbaColor[] edges = [new(224, 16, 32, 144), new(32, 176, 80, 128)];
        Assert.That(palette.CaptionLayout, Is.EqualTo(CaptionLayout.Ordinary));
        Assert.That(palette.Minimise.Border?.Top?.Color, Is.EqualTo(edges[0]));
        Assert.That(palette.Minimise.Border?.Left?.Color, Is.EqualTo(edges[1]));
        Assert.That(palette.Minimise.Border?.Right, Is.Null);
        Assert.That(palette.Minimise.Border?.Bottom, Is.Null);

        UiGeometrySnapshot geometry = FrameGeometry(width, height, 1, border, titleHeight, palette, maximised: false);
        using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);

        LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(1, width, border, titleHeight, CaptionLayout.Ordinary);
        LogicalBounds face = new(slot.X, border, 32, titleHeight - border);
        int cornerX = (int)face.X;
        int cornerY = (int)face.Y;
        VulkanDrawOperation[] cornerPaint = drawing.Operations.Fills().Where(fill =>
            edges.Any(edge => Matches(fill, edge)) &&
            fill.Bounds.X <= cornerX && fill.Bounds.X + fill.Bounds.Width > cornerX &&
            fill.Bounds.Y <= cornerY && fill.Bounds.Y + fill.Bounds.Height > cornerY).ToArray();

        Assert.That(cornerPaint, Has.Length.EqualTo(1), "The adjacent top and left edges submit their shared corner once.");
        Assert.That(cornerPaint[0].Bounds.X, Is.GreaterThanOrEqualTo(face.X));
        Assert.That(cornerPaint[0].Bounds.Y, Is.GreaterThanOrEqualTo(face.Y));
        Assert.That(cornerPaint[0].Bounds.X + cornerPaint[0].Bounds.Width, Is.LessThanOrEqualTo(face.Right));
        Assert.That(cornerPaint[0].Bounds.Y + cornerPaint[0].Bounds.Height, Is.LessThanOrEqualTo(face.Bottom));
        Assert.That(cornerPaint[0].Clip, Is.EqualTo(new PixelBounds((float)face.X, (float)face.Y,
            (float)face.Width, (float)face.Height)));
    }

    [TestCase(3, 10, 1.5, false)]
    [TestCase(20, 20, 1.5, true)]
    public void Narrow_and_maximised_frames_clip_custom_edges_to_available_chrome(
        double width, double height, double scale, bool maximised)
    {
        RgbaColor top = new(11, 21, 31, 255), right = new(41, 51, 61, 255);
        RgbaColor bottom = new(71, 81, 91, 255), left = new(101, 111, 121, 255);
        FrameThemeBorder edges = new(new(top, 4), new(right, 4), new(bottom, 4), new(left, 4));
        FrameThemePalette palette = FramePalette(edges);
        uint pixelWidth = (uint)Math.Round(width * scale, MidpointRounding.AwayFromZero);
        uint pixelHeight = (uint)Math.Round(height * scale, MidpointRounding.AwayFromZero);
        UiGeometrySnapshot geometry = FrameGeometry(width, height, scale, 2, 6, palette, maximised);
        using var drawing = new VulkanDrawingContext(scale, 0, 0, new LogicalBounds(0, 0, width, height));

        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);

        VulkanDrawOperation[] edgeFills = drawing.Operations.Fills()
            .Where(fill => Matches(fill, top) || Matches(fill, right) || Matches(fill, bottom) || Matches(fill, left)).ToArray();
        Assert.That(edgeFills, Is.Not.Empty);
        Assert.That(edgeFills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.X + fill.Bounds.Width <= pixelWidth && fill.Bounds.Y + fill.Bounds.Height <= pixelHeight), Is.True);
        float clientX = maximised ? 0 : (float)Math.Round(2 * scale, MidpointRounding.AwayFromZero);
        float clientY = (float)Math.Round(6 * scale, MidpointRounding.AwayFromZero);
        float clientWidth = maximised ? pixelWidth : Math.Max(0, pixelWidth - (float)Math.Round(4 * scale, MidpointRounding.AwayFromZero));
        float clientBottom = maximised ? pixelHeight : pixelHeight - (float)Math.Round(2 * scale, MidpointRounding.AwayFromZero);
        AssertNoFrameEdgeIntersectsClient(drawing, [top, right, bottom, left],
            new PixelBounds(clientX, clientY, clientWidth, Math.Max(0, clientBottom - clientY)));

        if (maximised)
        {
            Assert.That(edgeFills.Any(fill => Matches(fill, bottom) || Matches(fill, left) || Matches(fill, right)), Is.False);
            Assert.That(edgeFills.Any(fill => Matches(fill, top)), Is.True);
        }
        else
        {
            PixelBounds[] leftAreas = edgeFills.Where(fill => Matches(fill, left)).Select(fill => fill.Bounds).ToArray();
            PixelBounds[] rightAreas = edgeFills.Where(fill => Matches(fill, right)).Select(fill => fill.Bounds).ToArray();
            Assert.That(leftAreas.All(a => rightAreas.All(b => a.X + a.Width <= b.X || b.X + b.Width <= a.X)), Is.True);
        }
    }

    private static FrameThemePalette FramePalette(FrameThemeBorder edges) => new(
        new RgbaColor(0, 84, 227, 255), new RgbaColor(255, 255, 255, 255),
        new FrameThemeButtonPalette(new RgbaColor(255, 255, 255, 255), null),
        new FrameThemeButtonPalette(new RgbaColor(255, 255, 255, 255), null),
        new FrameThemeButtonPalette(new RgbaColor(255, 255, 255, 255), null), FrameThemeTreatment.WindowsXpBlue, edges);

    private static UiGeometrySnapshot FrameGeometry(double width, double height, double scale, double border,
        double titleHeight, FrameThemePalette palette, bool maximised,
        UiFrameCaptionPolicy policy = UiFrameCaptionPolicy.Standard)
    {
        uint pixels(double value) => (uint)Math.Round(value * scale, MidpointRounding.AwayFromZero);
        var bounds = new LogicalBounds(0, 0, width, height);
        return new(new WindowGeometry(bounds, scale), pixels(width), pixels(height), Frame: new UiFrameSnapshot(
            UiNativeTargetKind.Win32, "frame", true, maximised, 0, 0, border, titleHeight, palette, policy,
            CaptionLayout: palette.CaptionLayout));
    }

    private static void AssertFrameEdge(VulkanDrawingContext drawing, RgbaColor colour, PixelBounds bounds) =>
        Assert.That(drawing.Operations.Fills().Any(fill => Matches(fill, colour) && fill.Bounds == bounds), Is.True,
            $"Expected {colour} edge at {bounds}.");

    private static void AssertNoFrameEdgeIntersectsClient(VulkanDrawingContext drawing, RgbaColor[] colours,
        PixelBounds client)
    {
        bool intersects(PixelBounds a, PixelBounds b) => a.X < b.X + b.Width && a.X + a.Width > b.X &&
            a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
        Assert.That(drawing.Operations.Fills().Where(fill => colours.Any(colour => Matches(fill, colour)))
            .Any(fill => intersects(fill.Bounds, client)), Is.False);
    }

    private static bool Matches(VulkanDrawOperation fill, RgbaColor colour) => fill.Colour == colour;

    private static VulkanDrawPayloadView<VulkanImageDraw>[] ImagesWithin(VulkanDrawingContext drawing, LogicalBounds bounds, double scale = 1) =>
        drawing.Operations.Payloads<VulkanImageDraw>().Where(image =>
            image.Bounds.X >= bounds.X * scale - 1 && image.Bounds.Y >= bounds.Y * scale - 1 &&
            image.Bounds.X + image.Bounds.Width <= bounds.Right * scale + 1 &&
            image.Bounds.Y + image.Bounds.Height <= bounds.Bottom * scale + 1).ToArray();

    private static void AssertArtwork(VulkanDrawPayloadView<VulkanImageDraw> actual, CapturedIcon expected, RgbaColor tint)
    {
        byte[] pixels = actual.Payload.Source.RgbaPixels.ToArray();
        int width = Math.Max(1, (int)Math.Ceiling(actual.Bounds.Width));
        int height = Math.Max(1, (int)Math.Ceiling(actual.Bounds.Height));
        DecodedRasterImage expectedPixels = expected.Resolve(width, height);
        Assert.That(actual.Payload.Source.Width, Is.EqualTo(expectedPixels.Width));
        Assert.That(actual.Payload.Source.Height, Is.EqualTo(expectedPixels.Height));
        Assert.That(pixels, Is.EqualTo(expectedPixels.RgbaPixels.ToArray()),
            "DrawImage should carry the resolved CaptionArtworkImage pixels.");
        int[] visible = Enumerable.Range(0, pixels.Length / 4).Where(index => pixels[index * 4 + 3] != 0).ToArray();
        Assert.That(visible, Is.Not.Empty, "Caption artwork must contain visible pixels.");
        Assert.That(visible.All(index => pixels[index * 4] == tint.R && pixels[index * 4 + 1] == tint.G &&
            pixels[index * 4 + 2] == tint.B), Is.True, "Caption artwork should use the selected current-colour tint.");
    }

    private static byte[] AlphaMask(VulkanDrawPayloadView<VulkanImageDraw> image)
    {
        byte[] pixels = image.Payload.Source.RgbaPixels.ToArray();
        return Enumerable.Range(0, pixels.Length / 4).Select(index => pixels[index * 4 + 3]).ToArray();
    }

}
