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

        FrameThemePalette Sample(StyleSheet sheet)
        {
            using var sampler = new FrameThemeSampler();
            return sampler.Sample([sheet], UiNativeTargetKind.Win32, active: true, hovered: 0,
                pressed: 0, contentWidth: width, contentHeight: height);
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

        VulkanFill[] Render(FrameThemePalette palette)
        {
            UiGeometrySnapshot geometry = Geometry(width, height, border, titleHeight, palette,
                UiFrameCaptionPolicy.Standard);
            using var drawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
            UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame!);
            return drawing.Operations.OfType<VulkanFill>().ToArray();
        }

        VulkanFill[] stockPaint = Render(stockPalette);
        VulkanFill[] copiedPaint = Render(copiedPalette);
        Assert.That(copiedPaint, Is.EqualTo(stockPaint),
            "Frame shape and colours come from the copied compiled sheet, not theme identity.");

        LogicalBounds maximise = UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, CaptionLayout.Grouped);
        PixelBounds seam = new((int)maximise.X, (int)maximise.Y, 1, (int)maximise.Height);
        RgbColor winningSeam = stockPalette.Maximise.Border!.Value.Left!.Value.Color;
        Assert.That(stockPaint.Count(fill => fill.Area == seam && Matches(fill, winningSeam)), Is.EqualTo(1),
            "The right-hand slot owns the shared vertical seam for the full straight slot height.");

        UiGeometrySnapshot restoreGeometry = Geometry(width, height, 0, titleHeight, stockPalette,
            UiFrameCaptionPolicy.Standard, maximised: true);
        using var restoreDrawing = new VulkanDrawingContext(1, 0, 0, new LogicalBounds(0, 0, width, height));
        UiFrameDrawing.DrawFrame(restoreDrawing, restoreGeometry, restoreGeometry.Frame!);
        LogicalBounds normalMaximise = UiFrameChromeLayout.ButtonBounds(2, width, border, titleHeight, CaptionLayout.Grouped);
        LogicalBounds restoreMaximise = UiFrameChromeLayout.ButtonBounds(2, width, 0, titleHeight, CaptionLayout.Grouped);
        int GlyphFills(IEnumerable<VulkanFill> fills, LogicalBounds slot) => fills.Count(fill =>
            Matches(fill, stockPalette.Maximise.Glyph) && fill.Area.X >= slot.X && fill.Area.Y >= slot.Y &&
            fill.Area.X + fill.Area.Width <= slot.Right && fill.Area.Y + fill.Area.Height <= slot.Bottom);
        Assert.That(GlyphFills(restoreDrawing.Operations.OfType<VulkanFill>(), restoreMaximise),
            Is.GreaterThan(GlyphFills(stockPaint, normalMaximise)),
            "The maximised state uses the authored Restore glyph with its rear and front window outlines.");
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
        RgbColor seamColour = palette.Maximise.Border!.Value.Left!.Value.Color;
        VulkanFill[] seamPaint = drawing.Operations.OfType<VulkanFill>().Where(fill =>
            fill.Area.X == seamX && fill.Area.Y <= seamY && fill.Area.Y + fill.Area.Height > seamY &&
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

    private static bool Matches(VulkanFill fill, RgbColor colour) =>
        Math.Abs(fill.R - colour.R / 255f) < 1e-6f && Math.Abs(fill.G - colour.G / 255f) < 1e-6f &&
        Math.Abs(fill.B - colour.B / 255f) < 1e-6f;

    private static bool HasButtonFillAt(VulkanDrawingContext drawing, LogicalBounds slot, int x, int y, double frameWidth) =>
        drawing.Operations.OfType<VulkanFill>().Any(fill => fill.Area.Width < frameWidth &&
            fill.Area.X >= slot.X && fill.Area.X + fill.Area.Width <= slot.Right &&
            x >= fill.Area.X && x < fill.Area.X + fill.Area.Width &&
            y >= fill.Area.Y && y < fill.Area.Y + fill.Area.Height);
}
