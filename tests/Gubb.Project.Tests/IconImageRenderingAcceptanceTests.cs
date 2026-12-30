using System.Text;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting.Win32;
using Gubb.Platform.Win32;
using Gubb.Proofs.Win32;
using Gubb.Rendering.Cpu;
using Gubb.Rendering.Text;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Rendering.Vulkan;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class IconImageRenderingAcceptanceTests
{
    private const string PartialCurrentColourSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 4 2">
          <path d="M0 0h2v2H0z" fill="currentColor" opacity=".5"/>
        </svg>
        """;

    [Test]
    public void CpuDrawingCompositesCapturedSvgForegroundAndAlphaOverTheExistingSurface()
    {
        const int width = 8;
        const int height = 4;
        const byte backgroundRed = 100;
        const byte backgroundGreen = 80;
        const byte backgroundBlue = 60;
        byte[] pixels = new byte[width * height * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = backgroundBlue;
            pixels[offset + 1] = backgroundGreen;
            pixels[offset + 2] = backgroundRed;
            pixels[offset + 3] = byte.MaxValue;
        }

        using var provider = new HarfBuzzFreeTypeTextProvider();
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        var foreground = new RgbaColor(200, 100, 50, 255);
        CapturedIcon icon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(PartialCurrentColourSvg)).Capture(foreground);
        using (context.BeginControl(new LogicalBounds(0, 0, width, height)))
            context.DrawImage(icon, new LogicalBounds(2, 1, 4, 2));

        byte[] partial = ReadBgra(pixels, width, 2, 1);
        Assert.Multiple(() =>
        {
            Assert.That(partial[0], Is.InRange(54, 56));
            Assert.That(partial[1], Is.InRange(89, 91));
            Assert.That(partial[2], Is.InRange(149, 151), "currentColor contributes the captured red channel.");
            Assert.That(partial[3], Is.EqualTo(255));
        });
        Assert.That(ReadBgra(pixels, width, 4, 1), Is.EqualTo(new byte[] { backgroundBlue, backgroundGreen, backgroundRed, 255 }),
            "Transparent pixels in the SVG leave the destination untouched.");
        Assert.That(ReadBgra(pixels, width, 1, 1), Is.EqualTo(new byte[] { backgroundBlue, backgroundGreen, backgroundRed, 255 }),
            "Pixels outside the destination leave the surface untouched.");
    }

    [Test]
    [Platform("Win")]
    public void GdiDrawingCompositesCapturedSvgForegroundAndAlphaOverTheMemorySurface()
    {
        using var surface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 8, 4);
        using var renderer = new GdiRenderSession(0);
        using var context = new GdiDrawingContext(surface.DeviceContext, 96,
            new NativeMethods.Rect { Right = surface.Width, Bottom = surface.Height },
            new GdiFontFamilyResolver(), renderer);
        const uint background = 0xff64503c;
        surface.FillPixels(0, 0, surface.Width, surface.Height, background);

        CapturedIcon icon = SvgImage.LoadSvg(Encoding.UTF8.GetBytes(PartialCurrentColourSvg))
            .Capture(new RgbaColor(200, 100, 50, 255));
        using (context.BeginControl(new LogicalBounds(0, 0, surface.Width, surface.Height)))
            context.DrawImage(icon, new LogicalBounds(2, 1, 4, 2));

        uint[] pixels = surface.ReadPixels();
        uint partial = pixels[1 * surface.Width + 2];
        Assert.Multiple(() =>
        {
            Assert.That(Channel(partial, 16), Is.InRange(149, 151), "currentColor contributes the captured red channel.");
            Assert.That(Channel(partial, 8), Is.InRange(89, 91));
            Assert.That(Channel(partial, 0), Is.InRange(54, 56));
            Assert.That(Channel(partial, 24), Is.EqualTo(255));
            Assert.That(pixels[1 * surface.Width + 4], Is.EqualTo(background), "Transparent SVG pixels preserve the backdrop.");
            Assert.That(pixels[1 * surface.Width + 1], Is.EqualTo(background), "Pixels outside the destination preserve the backdrop.");
        });
    }

    [Test]
    public void Compiled_html_checkbox_uses_current_colour_svg_and_can_reset_dark_marker_radius()
    {
        const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"><path fill=\"currentColor\" d=\"M4 4h8v8H4z\"/></svg>";
        string data = Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
        RgbaColor authorColour = new(18, 52, 86, 255);
        CompiledUiDescription source = HtmlUiCompiler.Compile($$"""
            <style>
              #choice { color: #123456;
                -gubb-choice-mark-image: url("data:image/svg+xml;base64,{{data}}");
                -gubb-checkbox-marker-radius: 0px; }
            </style>
            <div><input id="choice" type="checkbox" checked></div>
            """, "checkbox.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, source);
        encoded.Position = 0;
        CompiledUiDescription roundTripped = CompiledUiCodec.Read(encoded);
        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTripped);
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        root.AddChild(prepared.Instance);
        var resolver = new StyleResolver();
        resolver.Update(root);
        CheckBox checkBox = prepared.Instance.Find<CheckBox>("choice")!;
        Assert.That(checkBox.TryGetEffectiveStyle(StyleProperties.CheckBoxMarkerRadius,
            out EffectiveStyle<double> themedRadius), Is.True);
        Assert.That(themedRadius.Value, Is.EqualTo(3));
        CheckBoxDrawing themedDrawing = (CheckBoxDrawing)checkBox.CaptureDrawing();
        Assert.That(themedDrawing.ChoiceArtwork!.Value.MarkerRadius, Is.EqualTo(3));

        root.SetStyleSheets([prepared.StyleSheet]);
        resolver.Update(root);
        Assert.That(checkBox.TryGetEffectiveStyle(StyleProperties.CheckBoxMarkerRadius,
            out EffectiveStyle<double> authoredRadius), Is.True);
        Assert.That(authoredRadius.Value, Is.Zero);
        CheckBoxDrawing checkDrawing = (CheckBoxDrawing)checkBox.CaptureDrawing();
        Assert.That(checkDrawing.ChoiceArtwork!.Value.MarkerRadius, Is.Zero);
        CapturedIcon marker = checkDrawing.ChoiceArtwork!.Value.MarkImage!.Value;
        Assert.That(marker.Source, Is.TypeOf<SvgImage>());
        Assert.That(marker.Foreground, Is.EqualTo(authorColour));

        var themedImage = Render(themedDrawing);
        var authoredImage = Render(checkDrawing);
        Assert.That(authoredImage.Bounds, Is.EqualTo(themedImage.Bounds),
            "Resetting the radius keeps the checkbox tick in the same bounds.");
        ReadOnlySpan<byte> pixels = authoredImage.Payload.Source.RgbaPixels;
        int centrePixel = (authoredImage.Payload.Source.Height / 2 * authoredImage.Payload.Source.Width + authoredImage.Payload.Source.Width / 2) * 4;
        Assert.That(pixels[centrePixel], Is.EqualTo(authorColour.R));
        Assert.That(pixels[centrePixel + 1], Is.EqualTo(authorColour.G));
        Assert.That(pixels[centrePixel + 2], Is.EqualTo(authorColour.B));
        Assert.That(pixels[centrePixel + 3], Is.GreaterThan(0),
            "The rendered currentColor SVG uses the author's checkbox colour.");

        static VulkanDrawPayloadView<VulkanImageDraw> Render(CheckBoxDrawing drawing)
        {
            var bounds = new LogicalBounds(0, 0, 24, 24);
            using var context = new VulkanDrawingContext(1, 0, 0, bounds, new PixelBounds(0, 0, 24, 24));
            using (context.BeginControl(bounds, bounds))
                drawing.Draw(context, bounds.Width, bounds.Height);
            return context.Operations.Payloads<VulkanImageDraw>().Single();
        }
    }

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

        RgbaColor originalColour = new(18, 52, 86, 255);
        RgbaColor replacementColour = new(170, 34, 51, 255);
        var resolver = new StyleResolver();
        StyleSheet Colours(RgbaColor colour) => new(
        [
            new StyleRule(".icon-snapshot", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(colour))),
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

        var image = drawing.Operations.Payloads<VulkanImageDraw>().Single();
        Assert.That(image.Bounds.Width, Is.EqualTo(24));
        Assert.That(image.Bounds.Height, Is.EqualTo(24));
        Assert.That(image.Clip, Is.EqualTo(new PixelBounds(4, 20, 12, 12)));
        Assert.That(image.Payload.Source.Width, Is.EqualTo(24));
        Assert.That(image.Payload.Source.Height, Is.EqualTo(24));
        Assert.That(image.Payload.Source.RgbaPixels.ToArray().Chunk(4).All(pixel =>
            pixel[0] == originalColour.R && pixel[1] == originalColour.G && pixel[2] == originalColour.B && pixel[3] == 255), Is.True);
        Assert.That(capturedIcon.Resolve(24, 24), Is.SameAs(image.Payload.Source),
            "The SVG should reuse its most recent raster at the same destination size.");

        var current = (ButtonDrawing)button.CaptureDrawing();
        Assert.That(current.Icon!.Value.Source, Is.SameAs(replacementIcon));
        Assert.That(current.Icon.Value.Foreground, Is.EqualTo(replacementColour));
    }

    private static byte[] ReadBgra(byte[] pixels, int width, int x, int y)
    {
        int offset = (y * width + x) * 4;
        return pixels.AsSpan(offset, 4).ToArray();
    }

    private static byte Channel(uint argb, int shift) => (byte)(argb >> shift);
}
