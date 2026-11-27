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
        _ = sampler.Sample([SuppliedThemes.WinFormsDark], UiNativeTargetKind.Win32,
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
                ? new(new(new(158, 32, 37), 1), new(new(158, 32, 37), 1), new(new(247, 196, 187), 1), new(new(158, 32, 37), 1))
                : new(Top: new(new(255, 241, 232), 1), Right: new(new(255, 241, 232), 1),
                    Bottom: new(new(213, 109, 101), 1), Left: new(new(255, 241, 232), 1))
            : pressed
                ? new(new(new(22, 71, 155), 1), new(new(142, 188, 255), 1), new(new(182, 214, 255), 1), new(new(22, 71, 155), 1))
                : new(Top: new(new(224, 240, 255), 1), Right: new(new(154, 197, 255), 1),
                    Bottom: new(new(114, 155, 210), 1), Left: new(new(196, 221, 255), 1));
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
        VulkanRoundedBox face = boxes.First(box => box.Area.X >= slot.X && box.Area.Y >= slot.Y &&
            box.Area.X + box.Area.Width <= slot.Right && box.Area.Y + box.Area.Height <= slot.Bottom);
        Assert.That(face.BorderColour, Is.EqualTo(buttonPalette.Border?.Top?.Color), "Top edge midpoint colour.");
        Assert.That(face.BottomBorderColour ?? face.BorderColour, Is.EqualTo(buttonPalette.Border?.Bottom?.Color),
            "Bottom edge midpoint colour.");

        PixelBounds area = face.Area;
        PixelBounds clip = face.Clipping;
        float midX = area.X + area.Width / 2, midY = area.Y + area.Height / 2;
        Assert.That(LastSideColour(boxes, area, area.X + .5f, midY), Is.EqualTo(buttonPalette.Border?.Left?.Color),
            "Left edge midpoint colour.");
        Assert.That(LastSideColour(boxes, area, area.X + area.Width - .5f, midY),
            Is.EqualTo(buttonPalette.Border?.Right?.Color), "Right edge midpoint colour.");

        RgbColor? LastSideColour(VulkanRoundedBox[] operations, PixelBounds sameArea, float x, float y) =>
            operations.Where(box => box.Area == sameArea && Contains(box.Area, x, y) && Contains(box.Clipping, x, y))
                .Select(box => box.BorderColour).LastOrDefault();

        static bool Contains(PixelBounds rectangle, float x, float y) =>
            x >= rectangle.X && x < rectangle.X + rectangle.Width && y >= rectangle.Y && y < rectangle.Y + rectangle.Height;
    }
}
