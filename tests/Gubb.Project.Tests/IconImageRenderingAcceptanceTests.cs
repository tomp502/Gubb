using System.Text;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class IconImageRenderingAcceptanceTests
{
    [Test]
    public void Captured_svg_button_keeps_its_source_and_colour_when_live_button_changes()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
              <path fill="currentColor" d="M0 0h24v24H0z"/>
            </svg>
            """;
        var originalIcon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(svg));
        var replacementIcon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(svg.Replace("24v24", "12v12", StringComparison.Ordinal)));
        using var root = new UiRoot();
        var button = new Button("Run") { Icon = originalIcon };
        button.AddClass("icon-snapshot");
        root.AddChild(button);

        RgbColor originalColour = new(18, 52, 86);
        RgbColor replacementColour = new(170, 34, 51);
        var resolver = new StyleResolver();
        StyleSheet Colours(RgbColor colour) => new(
        [
            new StyleRule(".icon-snapshot", new StyleDeclaration<RgbColor>(StyleProperties.Color,
                StyleValue<RgbColor>.From(colour))),
            new StyleRule(".icon-snapshot", new StyleDeclaration<TextAlignment>(StyleProperties.TextAlign,
                StyleValue<TextAlignment>.From(TextAlignment.Left)))
        ]);
        root.SetStyleSheets([Colours(originalColour)]);
        resolver.Update(root, 120, 40);

        var captured = (ButtonDrawing)button.CaptureDrawing();
        CapturedIcon capturedIcon = captured.Icon!.Value;
        Assert.That(capturedIcon.Source, Is.SameAs(originalIcon));
        Assert.That(capturedIcon.Foreground, Is.EqualTo(originalColour));

        button.Icon = replacementIcon;
        root.SetStyleSheets([Colours(replacementColour)]);
        resolver.Update(root, 120, 40);

        using var drawing = new VulkanDrawingContext(1.5, 0, 0, new LogicalBounds(0, 0, 120, 40),
            new PixelBounds(4, 20, 12, 12));
        LogicalBounds control = new(0, 0, 120, 40);
        using (drawing.BeginControl(control, control))
            captured.Draw(drawing, control.Width, control.Height);

        VulkanImageDraw image = drawing.Operations.OfType<VulkanImageDraw>().Single();
        Assert.That(image.Area.Width, Is.EqualTo(24));
        Assert.That(image.Area.Height, Is.EqualTo(24));
        Assert.That(image.Clipping, Is.EqualTo(new PixelBounds(4, 20, 12, 12)));
        Assert.That(image.Source.Width, Is.EqualTo(24));
        Assert.That(image.Source.Height, Is.EqualTo(24));
        Assert.That(image.Source.RgbaPixels.ToArray().Chunk(4).All(pixel =>
            pixel[0] == originalColour.R && pixel[1] == originalColour.G && pixel[2] == originalColour.B && pixel[3] == 255), Is.True);
        Assert.That(capturedIcon.Resolve(24, 24), Is.SameAs(image.Source),
            "The SVG should reuse its most recent raster at the same destination size.");

        var current = (ButtonDrawing)button.CaptureDrawing();
        Assert.That(current.Icon!.Value.Source, Is.SameAs(replacementIcon));
        Assert.That(current.Icon.Value.Foreground, Is.EqualTo(replacementColour));
    }
}
