using Gubb.Compilation;
using Gubb.Controls;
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
    private static readonly RgbColor SurfaceTop = new(240, 32, 32);
    private static readonly RgbColor SurfaceBottom = new(32, 32, 240);
    private static readonly RgbColor BandTop = new(32, 220, 32);
    private static readonly RgbColor BandBottom = new(230, 220, 32);
    private static readonly RgbaColor Solid = new(117, 83, 49, 255);

    [TestCase(420, 260, 1)]
    [TestCase(420, 260, 1.5)]
    [TestCase(84, 70, 1.25)]
    public void Compiled_frame_gradients_keep_surface_ramp_banded_and_away_from_client(
        double width, double height, double scale)
    {
        const double titleHeight = 24, border = 2;
        StyleSheet gradient = Compile("""
            .gubb-frame {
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

        VulkanFill[] fills = drawing.Operations.OfType<VulkanFill>().ToArray();
        bool Has(RgbColor colour) => fills.Any(fill => Matches(fill, colour));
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
        Assert.That(fills.Any(fill => Intersects(fill.Area, client)), Is.False,
            $"Frame drawing emitted paint inside the client rectangle {client}; overlaps: {string.Join(", ", fills.Where(fill => Intersects(fill.Area, client)).Select(fill => fill.Area))}.");

        double bandTop = (border + 1) * scale;
        VulkanFill[] upperBandCorner = fills.Where(fill => Matches(fill, BandTop) &&
            fill.Area.Y < bandTop + 2 * scale && fill.Area.Y + fill.Area.Height > bandTop).ToArray();
        Assert.That(upperBandCorner, Is.Not.Empty);
        Assert.That(upperBandCorner.All(fill => fill.Area.X > 0 && fill.Area.X + fill.Area.Width < width * scale), Is.True,
            "The caption gradient must use the same rounded outer clip as its fill.");
        Assert.That(fills.Any(fill => Matches(fill, SurfaceBottom) && fill.Area.Y >= (height - border) * scale), Is.True,
            "The bottom frame rail must use the full surface ramp rather than a rail-local ramp.");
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
        Assert.That(drawing.Operations.OfType<VulkanFill>().Any(fill => Matches(fill, SurfaceTop) ||
            Matches(fill, SurfaceBottom) || Matches(fill, BandTop) || Matches(fill, BandBottom)), Is.False);
        Assert.That(drawing.Operations.OfType<VulkanRoundedBox>().Any(box => box.Background == Solid), Is.True);
    }

    private static StyleSheet Compile(string css)
    {
        CompiledUiDescription compiled = HtmlUiCompiler.Compile($"<style>{css}</style><div></div>", "frame-gradient.html");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }

    private static bool Matches(VulkanFill fill, RgbColor colour) =>
        Math.Abs(fill.R - colour.R / 255f) < 1e-6f && Math.Abs(fill.G - colour.G / 255f) < 1e-6f &&
        Math.Abs(fill.B - colour.B / 255f) < 1e-6f;

    private static bool Intersects(PixelBounds a, PixelBounds b) =>
        a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
}
