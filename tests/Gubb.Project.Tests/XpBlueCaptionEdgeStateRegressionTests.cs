using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using Gubb.Themes;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class XpBlueCaptionEdgeStateRegressionTests
{
    [TestCase(1, false)]
    [TestCase(1, true)]
    [TestCase(2, false)]
    [TestCase(2, true)]
    [TestCase(3, false)]
    [TestCase(3, true)]
    public void Hovered_and_pressed_caption_buttons_paint_the_compiled_XP_edges(int button, bool pressed)
    {
        const double width = 420, height = 500, border = 6, titleHeight = 32;
        using var sampler = new FrameThemeSampler();
        _ = sampler.Sample([SuppliedThemes.GubbDark], UiNativeTargetKind.Win32,
            active: true, hovered: 0, pressed: 0, contentWidth: width, contentHeight: height);
        FrameThemePalette palette = sampler.Sample([SuppliedThemes.WindowsXpBlue], UiNativeTargetKind.Win32,
            active: true, hovered: button, pressed: pressed ? button : 0, contentWidth: width, contentHeight: height);
        FrameThemeButtonPalette buttonPalette = button switch
        {
            1 => palette.Minimise,
            2 => palette.Maximise,
            _ => palette.Close
        };
        FrameThemeBorder expected = button == 3
            ? pressed
                ? new(new(new RgbaColor(158, 32, 37, 255), 1), new(new RgbaColor(158, 32, 37, 255), 1), new(new RgbaColor(247, 196, 187, 255), 1), new(new RgbaColor(158, 32, 37, 255), 1))
                : new(Top: new(new RgbaColor(255, 241, 232, 255), 1), Right: new(new RgbaColor(255, 241, 232, 255), 1),
                    Bottom: new(new RgbaColor(213, 109, 101, 255), 1), Left: new(new RgbaColor(255, 241, 232, 255), 1))
            : pressed
                ? new(new(new RgbaColor(22, 71, 155, 255), 1), new(new RgbaColor(142, 188, 255, 255), 1), new(new RgbaColor(182, 214, 255, 255), 1), new(new RgbaColor(22, 71, 155, 255), 1))
                : new(Top: new(new RgbaColor(224, 240, 255, 255), 1), Right: new(new RgbaColor(154, 197, 255, 255), 1),
                    Bottom: new(new RgbaColor(114, 155, 210, 255), 1), Left: new(new RgbaColor(196, 221, 255, 255), 1));
        Assert.That(buttonPalette.Border, Is.EqualTo(expected));

        var bounds = new LogicalBounds(0, 0, width, height);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(bounds, 1), (uint)width, (uint)height,
            Frame: new UiFrameSnapshot(UiNativeTargetKind.Win32, "frame", true, false, 0, 0, border,
                titleHeight, palette, UiFrameCaptionPolicy.Standard));
        using var drawing = new VulkanDrawingContext(1, 0, 0, bounds);
        UiFrameDrawing.DrawFrame(drawing, geometry, geometry.Frame! with
            { HoveredButton = button, PressedButton = pressed ? button : 0 });
        LogicalBounds slot = UiFrameChromeLayout.ButtonBounds(button, width, border, titleHeight,
            CaptionLayout.Ordinary);
        VulkanRoundedBox[] boxes = drawing.Operations.OfType<VulkanRoundedBox>().ToArray();
        VulkanRoundedBox face = boxes.First(box => box.Bounds.X >= slot.X && box.Bounds.Y >= slot.Y &&
            box.Bounds.X + box.Bounds.Width <= slot.Right && box.Bounds.Y + box.Bounds.Height <= slot.Bottom);

        PixelBounds area = face.Bounds;
        float midX = area.X + area.Width / 2, midY = area.Y + area.Height / 2;
        Assert.That(LastEdgeColour(midX, area.Y + .5f), Is.EqualTo(expected.Top?.Color),
            "Top edge midpoint colour.");
        Assert.That(LastEdgeColour(midX, area.Y + area.Height - .5f), Is.EqualTo(expected.Bottom?.Color),
            "Bottom edge midpoint colour.");
        Assert.That(LastEdgeColour(area.X + .5f, midY), Is.EqualTo(expected.Left?.Color),
            "Left edge midpoint colour.");
        Assert.That(LastEdgeColour(area.X + area.Width - .5f, midY), Is.EqualTo(expected.Right?.Color),
            "Right edge midpoint colour.");

        RgbaColor? LastEdgeColour(float x, float y)
        {
            VulkanFill? fill = drawing.Operations.OfType<VulkanFill>().LastOrDefault(candidate =>
                candidate.A == 1f && Contains(candidate.Bounds, x, y) && Contains(candidate.Clip, x, y));
            return fill is null ? null : new RgbaColor(
                (byte)Math.Round(fill.R * 255f), (byte)Math.Round(fill.G * 255f),
                (byte)Math.Round(fill.B * 255f), byte.MaxValue);
        }

        static bool Contains(PixelBounds rectangle, float x, float y) =>
            x >= rectangle.X && x < rectangle.X + rectangle.Width && y >= rectangle.Y && y < rectangle.Y + rectangle.Height;
    }
}
