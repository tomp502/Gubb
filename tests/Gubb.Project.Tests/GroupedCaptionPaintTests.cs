using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Hosting;
using Gubb.Contracts.Hosting;
using Gubb.Layout;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using Gubb.Themes;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GroupedCaptionPaintTests
{
    [Test]
    public void Stock_and_copied_grouped_sheets_share_the_compiled_painter_and_single_seam_owners()
    {
        const double width = 500, height = 300, border = 2, titleHeight = 32;
        StyleSheet stock = SuppliedThemes.Windows7;
        StyleSheet copy = new(stock.Rules, ThemeAppearance.Light);

        FrameThemePalette Sample(StyleSheet sheet, bool maximised = false)
        {
            using var sampler = new FrameThemeSampler();
            return sampler.Sample([sheet], UiNativeTargetKind.Win32, active: true, hovered: 0,
                pressed: 0, contentWidth: width, contentHeight: height, maximised: maximised);
        }

        FrameThemePalette stockPalette = Sample(stock);
        FrameThemePalette copiedPalette = Sample(copy);
        Assert.That(stockPalette.CaptionLayout, Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(copiedPalette.CaptionLayout, Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(copiedPalette.Treatment, Is.EqualTo(FrameThemeTreatment.Generic),
            "Copied CSS should retain grouped paint without supplied-theme identity.");
        Assert.That(stockPalette.Close.FillGradient, Is.Not.Null);
        Assert.That(stockPalette.Close.Radius, Is.GreaterThan(0));
        Assert.That(stockPalette.Close.Border?.Top, Is.Not.Null);

        (VulkanDrawOperation[] Fills, VulkanDrawPayloadView<VulkanImageDraw>[] Images) Render(FrameThemePalette palette, bool maximised = false)
        {
            UiGeometrySnapshot geometry = Geometry(width, height, maximised ? 0 : border, titleHeight, palette,
                UiFrameCaptionPolicy.Standard, maximised);
            using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
            UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);
            return (drawing.Operations.Fills().ToArray(),
                drawing.Operations.Payloads<VulkanImageDraw>().ToArray());
        }

        var stockPaint = Render(stockPalette);
        var copiedPaint = Render(copiedPalette);
        Assert.That(copiedPaint.Fills, Is.EqualTo(stockPaint.Fills),
            "Frame fills come from the copied compiled sheet, not theme identity.");
        Assert.That(stockPaint.Images, Has.Length.EqualTo(3));
        Assert.That(copiedPaint.Images, Has.Length.EqualTo(3));
        CapturedIcon[] stockArtwork =
            [stockPalette.Minimise.GlyphImage!.Value, stockPalette.Maximise.GlyphImage!.Value, stockPalette.Close.GlyphImage!.Value];
        RgbaColor[] stockTints = [stockPalette.Minimise.Glyph, stockPalette.Maximise.Glyph, stockPalette.Close.Glyph];
        CapturedIcon[] copiedArtwork =
            [copiedPalette.Minimise.GlyphImage!.Value, copiedPalette.Maximise.GlyphImage!.Value, copiedPalette.Close.GlyphImage!.Value];
        RgbaColor[] copiedTints = [copiedPalette.Minimise.Glyph, copiedPalette.Maximise.Glyph, copiedPalette.Close.Glyph];
        for (int index = 0; index < stockPaint.Images.Length; index++)
        {
            AssertArtwork(stockPaint.Images[index], stockArtwork[index], stockTints[index]);
            AssertArtwork(copiedPaint.Images[index], copiedArtwork[index], copiedTints[index]);
            Assert.That(copiedPaint.Images[index].Payload.Source.RgbaPixels.ToArray(),
                Is.EqualTo(stockPaint.Images[index].Payload.Source.RgbaPixels.ToArray()),
                "Stock and copied sheets should emit the same caption artwork content.");
        }
        Assert.That(AlphaMask(stockPaint.Images[0]), Is.Not.EqualTo(AlphaMask(stockPaint.Images[1])));
        Assert.That(AlphaMask(stockPaint.Images[1]), Is.Not.EqualTo(AlphaMask(stockPaint.Images[2])));
        Assert.That(AlphaMask(stockPaint.Images[0]), Is.Not.EqualTo(AlphaMask(stockPaint.Images[2])));

        LogicalBounds maximise = UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, CaptionLayout.Grouped);
        PixelBounds seam = new((int)maximise.X, (int)maximise.Y, 1, (int)maximise.Height);
        RgbaColor winningSeam = stockPalette.Maximise.Border!.Value.Left!.Value.Color;
        Assert.That(stockPaint.Fills.Count(fill => fill.Bounds == seam && Matches(fill, winningSeam)), Is.EqualTo(1),
            "The right-hand slot owns the shared vertical seam for the full straight slot height.");

        FrameThemePalette restorePalette = Sample(stock, maximised: true);
        var restorePaint = Render(restorePalette, maximised: true);
        LogicalBounds normalMaximise = UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, CaptionLayout.Grouped);
        LogicalBounds restoreMaximise = UiFrameChromeLayout.ButtonBounds(2, width, 0, titleHeight, CaptionLayout.Grouped);
        VulkanDrawPayloadView<VulkanImageDraw> normalMaximiseArtwork = ImagesWithin(stockPaint.Images, normalMaximise).Single();
        VulkanDrawPayloadView<VulkanImageDraw> restoreArtwork = ImagesWithin(restorePaint.Images, restoreMaximise).Single();
        AssertArtwork(restoreArtwork, restorePalette.Maximise.GlyphImage!.Value, restorePalette.Maximise.Glyph);
        Assert.That(AlphaMask(restoreArtwork), Is.Not.EqualTo(AlphaMask(normalMaximiseArtwork)),
            "The maximised state selects the authored Restore silhouette rather than Maximise.");
    }

    [Test]
    public void Grouped_translucent_border_paints_the_shared_seam_once()
    {
        const double width = 500, height = 300, border = 2, titleHeight = 32;
        StyleSheet sheet = CompileStyleSheet("""
            .gubb-frame { -gubb-caption-layout: grouped; }
            .gubb-frame-button {
              color: #f0f5f9; background-color: #526f89;
              border-width: 1px; border-style: solid; border-color: #d04080a0;
            }
            .gubb-frame-button.gubb-frame-maximise { border-right-color: #e02010ff; }
            .gubb-frame-button.gubb-frame-close { border-left-color: #10d02000; }
            """);
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([sheet], UiNativeTargetKind.Win32, active: true,
            hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        RgbaColor ordinaryBorder = new(208, 64, 128, 160);
        RgbaColor previousRight = new(224, 32, 16, 255);
        RgbaColor transparentNextLeft = new(16, 208, 32, 0);
        Assert.That(palette.CaptionLayout, Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(palette.Maximise.Border?.Right?.Color, Is.EqualTo(previousRight));
        Assert.That(palette.Close.Border?.Left?.Color, Is.EqualTo(transparentNextLeft));

        UiGeometrySnapshot geometry = Geometry(width, height, border, titleHeight, palette,
            UiFrameCaptionPolicy.Standard);
        using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);

        LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, CaptionLayout.Grouped);
        int secondSeamX = (int)close.X;
        int secondSeamY = (int)(close.Y + close.Height / 2);
        VulkanDrawOperation[] secondSeamPaint = drawing.Operations.Fills().Where(fill =>
            (Matches(fill, transparentNextLeft) || Matches(fill, previousRight)) &&
            fill.Bounds.X <= secondSeamX && fill.Bounds.X + fill.Bounds.Width > secondSeamX &&
            fill.Bounds.Y <= secondSeamY && fill.Bounds.Y + fill.Bounds.Height > secondSeamY).ToArray();
        Assert.That(secondSeamPaint, Has.Length.EqualTo(1));
        Assert.That(Matches(secondSeamPaint[0], transparentNextLeft), Is.True,
            "The present transparent Close left edge suppresses the opaque previous-right fallback at the second seam.");

        int cornerX = (int)close.X;
        int cornerY = (int)close.Y;
        VulkanDrawOperation[] cornerPaint = drawing.Operations.Fills().Where(fill =>
            (Matches(fill, ordinaryBorder) || Matches(fill, transparentNextLeft)) &&
            fill.Bounds.X <= cornerX && fill.Bounds.X + fill.Bounds.Width > cornerX &&
            fill.Bounds.Y <= cornerY && fill.Bounds.Y + fill.Bounds.Height > cornerY).ToArray();
        Assert.That(cornerPaint, Has.Length.EqualTo(1),
            "The Close top/left overlap has one border submission at the button corner.");
    }

    [Test]
    public void Grouped_button_state_styles_cover_inactive_hover_held_and_neutral_inactive_close()
    {
        using var sampler = new FrameThemeSampler();
        FrameThemePalette Sample(bool active, int hovered, int pressed) => sampler.Sample(
            [SuppliedThemes.Windows7], UiNativeTargetKind.Win32, active, hovered, pressed, 500, 300);

        FrameThemePalette normal = Sample(true, 0, 0);
        FrameThemePalette inactive = Sample(false, 0, 0);
        FrameThemePalette hover = Sample(true, 3, 0);
        FrameThemePalette held = Sample(true, 3, 3);

        Assert.That(inactive.Minimise.FillGradient, Is.Not.EqualTo(normal.Minimise.FillGradient));
        Assert.That(inactive.Close.FillGradient, Is.EqualTo(inactive.Minimise.FillGradient),
            "Inactive Close uses the neutral family used by its neighbouring buttons.");
        Assert.That(hover.Close.FillGradient, Is.Not.EqualTo(normal.Close.FillGradient));
        Assert.That(held.Close.FillGradient, Is.Not.EqualTo(hover.Close.FillGradient));
        Assert.That(held.CaptionLayout, Is.EqualTo(normal.CaptionLayout));
    }

    [Test]
    public void Fractional_vulkan_paint_seam_matches_half_open_caption_hit_mapping()
    {
        const double scale = 1.75, width = 420, height = 260, border = 1, titleHeight = 32;
        using var sampler = new FrameThemeSampler();
        FrameThemePalette palette = sampler.Sample([SuppliedThemes.Windows7], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        var bounds = new LogicalBounds(0, 0, width, height);
        uint pixels(double value) => checked((uint)Math.Round(value * scale, MidpointRounding.AwayFromZero));
        var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, "caption", true, false,
            0, 0, border, titleHeight, palette, UiFrameCaptionPolicy.Standard,
            CaptionLayout: palette.CaptionLayout);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(bounds, scale), pixels(width), pixels(height),
            border, titleHeight, Frame: frame);
        using var drawing = new VulkanDrawingContext(scale, 0, 0, bounds);
        UiFrameDrawing.DrawFrame(drawing, geometry, frame);

        LogicalBounds maximise = UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, CaptionLayout.Grouped);
        int seamX = FramePixelEdge.Round(maximise.X, scale);
        int seamY = FramePixelEdge.Round(maximise.Y + maximise.Height / 2, scale);
        RgbaColor seamColour = palette.Maximise.Border!.Value.Left!.Value.Color;
        VulkanDrawOperation[] seamPaint = drawing.Operations.Fills().Where(fill =>
            fill.Bounds.X == seamX && fill.Bounds.Y <= seamY && fill.Bounds.Y + fill.Bounds.Height > seamY &&
            Matches(fill, seamColour)).ToArray();

        Assert.That(seamPaint, Has.Length.EqualTo(1), "The right slot must paint one seam at the rounded device edge.");
        Assert.That(UiFrameChromeLayout.HitButtonPixels(seamX - 1, seamY, scale, width, border,
            titleHeight, CaptionLayout.Grouped), Is.EqualTo(1));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(seamX, seamY, scale, width, border,
            titleHeight, CaptionLayout.Grouped), Is.EqualTo(2));
        Assert.That(UiFrameChromeLayout.HitButtonPixels(seamX + 1, seamY, scale, width, border,
            titleHeight, CaptionLayout.Grouped), Is.EqualTo(2));
    }

    [Test]
    public void Grouped_close_only_rounds_both_exposed_lower_corners_and_css_reset_returns_to_ordinary()
    {
        const double width = 360, height = 200, border = 2, titleHeight = 24;
        StyleSheet grouped = CompileStyleSheet("""
            .gubb-frame { -gubb-caption-layout: grouped; }
            .gubb-frame-title-band {
              background-color: #314f6d;
              background-image: linear-gradient(to bottom, #708ca6 0%, #526f89 100%);
            }
            .gubb-frame-button {
              color: #f0f5f9; background-color: #526f89;
              background-image: linear-gradient(to bottom, #afc5d8 0%, #526f89 70%, #28445f 100%);
              border-radius: 5px; border-width: 1px; border-style: solid;
              border-top-color: #e4eff7; border-left-color: #d0e0ec;
              border-right-color: #314b63; border-bottom-color: #203a52;
              font-size: 13px; font-weight: bold;
            }
            .gubb-frame-button.gubb-frame-close {
              background-color: #ba4b3d;
              background-image: linear-gradient(to bottom, #f3c0a9 0%, #d17661 70%, #94372f 100%);
            }
            """);
        StyleSheet reset = CompileStyleSheet("""
            .gubb-frame { -gubb-caption-layout: ordinary; }
            .gubb-frame-title-band { background-image: none; background-color: #405060; }
            .gubb-frame-button { background-image: none; background-color: #708090; }
            .gubb-frame-button.gubb-frame-close { background-image: none; background-color: #708090; }
            """);

        FrameThemePalette groupedPalette;
        using (var sampler = new FrameThemeSampler())
            groupedPalette = sampler.Sample([grouped], UiNativeTargetKind.Win32, active: true,
                hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);

        Assert.That(groupedPalette.Treatment, Is.EqualTo(FrameThemeTreatment.Generic));
        Assert.That(groupedPalette.CaptionLayout, Is.EqualTo(CaptionLayout.Grouped));
        LogicalBounds close = UiFrameChromeLayout.ButtonBounds(3, width, border, titleHeight, CaptionLayout.Grouped);
        UiGeometrySnapshot compact = Geometry(width, height, border, titleHeight, groupedPalette,
            UiFrameCaptionPolicy.CloseOnly);
        using var compactDrawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(compactDrawing, compact, compact.Frame!);
        Assert.That(HasButtonFillAt(compactDrawing, close, (int)close.X, (int)close.Bottom - 1, width), Is.False,
            "CloseOnly rounds the exposed lower-left corner.");
        Assert.That(HasButtonFillAt(compactDrawing, close, (int)close.Right - 1, (int)close.Bottom - 1, width), Is.False,
            "CloseOnly rounds the exposed lower-right corner.");
        Assert.That(HasButtonFillAt(compactDrawing, close, (int)close.X + 5, (int)close.Bottom - 1, width), Is.True,
            "CloseOnly keeps the bottom edge painted between its rounded corners.");

        FrameThemePalette resetPalette;
        using (var sampler = new FrameThemeSampler())
            resetPalette = sampler.Sample([grouped, reset], UiNativeTargetKind.Win32, active: true,
                hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        Assert.That(resetPalette.CaptionLayout, Is.EqualTo(CaptionLayout.Ordinary));
        Assert.That(resetPalette.Close.FillGradient, Is.Null);
        Assert.That(resetPalette.Close.Fill, Is.EqualTo(new RgbaColor(112, 128, 144, 255)));
    }

    private static CompiledUiDescription Compile(string html) => HtmlUiCompiler.Compile(html, "grouped-frame-test.html");

    private static StyleSheet CompileStyleSheet(string css)
    {
        CompiledUiDescription compiled = Compile($"<style>{css}</style><div></div>");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }

    private static UiGeometrySnapshot Geometry(double width, double height, double border,
        double titleHeight, FrameThemePalette palette, UiFrameCaptionPolicy captionPolicy, bool maximised = false)
    {
        uint pixels(double value) => (uint)Math.Round(value, MidpointRounding.AwayFromZero);
        var bounds = new LogicalBounds(0, 0, width, height);
        return new(new WindowGeometry(bounds, 1), pixels(width), pixels(height), Frame: new UiFrameSnapshot(
            UiNativeTargetKind.Win32, "caption", true, maximised, 0, 0, border, titleHeight, palette, captionPolicy,
            CaptionLayout: palette.CaptionLayout));
    }

    private static bool Matches(VulkanDrawOperation fill, RgbaColor colour) => fill.Colour == colour;

    private static VulkanDrawPayloadView<VulkanImageDraw>[] ImagesWithin(IEnumerable<VulkanDrawPayloadView<VulkanImageDraw>> images, LogicalBounds bounds) =>
        images.Where(image => image.Bounds.X >= bounds.X - 1 && image.Bounds.Y >= bounds.Y - 1 &&
            image.Bounds.X + image.Bounds.Width <= bounds.Right + 1 &&
            image.Bounds.Y + image.Bounds.Height <= bounds.Bottom + 1).ToArray();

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

    private static bool HasButtonFillAt(VulkanDrawingContext drawing, LogicalBounds slot, int x, int y, double frameWidth) =>
        drawing.Operations.Fills().Any(fill => fill.Bounds.Width < frameWidth &&
            fill.Bounds.X >= slot.X && fill.Bounds.X + fill.Bounds.Width <= slot.Right &&
            x >= fill.Bounds.X && x < fill.Bounds.X + fill.Bounds.Width &&
            y >= fill.Bounds.Y && y < fill.Bounds.Y + fill.Bounds.Height);
}
