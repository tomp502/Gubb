using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class SvgIconAuthoringTests
{
    private const string IconSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><!--keep--><path d=\"M4 12a8 8 0 0 1 16 0\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\"/></svg>";

    [Test]
    public void Relative_svg_icon_is_embedded_and_loads_after_source_file_is_removed()
    {
        using var project = new TemporaryProject();
        string svgPath = project.Write("assets/save.svg", IconSvg);
        string htmlPath = project.Write("forms/save.html",
            "<div><button id=\"save\" type=\"button\"><img src=\"../assets/save.svg\" alt=\"\">Save</button></div>");
        IReadOnlyList<RelativeImageInput>? images = null;

        File.WriteAllText(htmlPath,
            "<style>#save { -gubb-button-artwork-image: url(\"../assets/save.svg\") currentColor; }</style><div><button id=\"save\" type=\"button\"><img src=\"../assets/save.svg\" alt=\"\">Save</button></div>");
        var (description, _, _, _) = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath, true,
            projectRoot: project.Root, imageInputsRead: inputs => images = inputs);
        Assert.That(images, Has.Count.EqualTo(1));
        Assert.That(images![0].Format, Is.EqualTo(RelativeImageFormat.Svg));
        Assert.That(images[0].SourceByteCount, Is.EqualTo(System.Text.Encoding.UTF8.GetByteCount(IconSvg)));
        CompiledPropertyValue icon = description.Nodes.Single(node => node.Id == "save").Properties.Single(property => property.Key == "icon-svg");
        byte[] compiled;
        using (var output = new MemoryStream())
        {
            CompiledUiCodec.Write(output, description);
            compiled = output.ToArray();
        }

        File.Delete(svgPath);
        using var input = new MemoryStream(compiled);
        CompiledUiDescription loaded = CompiledUiCodec.Read(input);
        using PreparedUi prepared = CompiledUiLoader.Prepare(loaded);
        Assert.That(prepared.Instance.Find<Button>("save")!.Icon, Is.TypeOf<SvgImage>());
        Assert.That((string)icon.Value.Value!, Is.EqualTo(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(IconSvg))));
    }

    [Test]
    public void Anchor_icons_keep_plain_link_text_and_round_trip()
    {
        const string png = RetainedPickerAndLayoutConformanceTests.OnePixelPng;
        string svg = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(IconSvg));
        var description = HtmlUiCompiler.Compile($$"""
            <style>#home { -gubb-icon-slot-width: 22px; -gubb-icon-slot-height: 12px; }</style>
            <div>
              <a id="home" href="https://example.test/"><img src="data:image/png;base64,{{png}}" alt="">Home</a>
              <a id="guide" href="https://example.test/guide"><img src="data:image/svg+xml;base64,{{svg}}" alt=""> Guide </a>
            </div>
            """);
        CompiledUiDescription roundTripped = RoundTrip(description);
        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTripped,
            new Dictionary<string, EventHandler>
            {
                ["https://example.test/"] = static (_, _) => { },
                ["https://example.test/guide"] = static (_, _) => { }
            });

        LinkLabel home = prepared.Instance.Find<LinkLabel>("home")!;
        LinkLabel guide = prepared.Instance.Find<LinkLabel>("guide")!;
        Assert.That(home.Text, Is.EqualTo("Home"));
        Assert.That(guide.Text, Is.EqualTo("Guide"));
        Assert.That(roundTripped.Nodes.Single(node => node.Id == "home").Properties.Any(property => property.Key == "icon-png"), Is.True);
        Assert.That(roundTripped.Nodes.Single(node => node.Id == "guide").Properties.Any(property => property.Key == "icon-svg"), Is.True);
        Assert.That(roundTripped.Nodes.Single(node => node.Id == "home").Events.Single().HandlerKey,
            Is.EqualTo("https://example.test/"));
        Assert.That(roundTripped.Rules.Single().Declarations.Select(declaration => declaration.Key),
            Is.EquivalentTo(new[] { "-gubb-icon-slot-width", "-gubb-icon-slot-height" }));
    }

    [Test]
    public void Css_svg_mask_and_legacy_png_decode_to_their_distinct_image_types()
    {
        const string png = RetainedPickerAndLayoutConformanceTests.OnePixelPng;
        var description = HtmlUiCompiler.Compile(
            $"<style>#svg {{ -gubb-button-artwork-image: url(\"data:image/svg+xml;base64,{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(IconSvg))}\") currentColor; }} #png {{ -gubb-button-artwork-image: url(\"data:image/png;base64,{png}\"); }}</style><div><button id=\"svg\" type=\"button\">SVG</button><button id=\"png\" type=\"button\">PNG</button></div>");
        CompiledUiDescription roundTripped = RoundTrip(description);
        var declarations = roundTripped.Rules.ToDictionary(rule => rule.Selector.SourceText,
            rule => (string)rule.Declarations.Single(declaration => declaration.Key == "-gubb-button-artwork-image").Value.Value!);
        Assert.That(declarations["#svg"], Is.EqualTo("mask:svg:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(IconSvg))));
        Assert.That(declarations["#png"], Is.EqualTo(png), "Legacy PNG values remain tagless.");
        using PreparedUi prepared = CompiledUiLoader.Prepare(roundTripped);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);
    }

    [TestCase("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><image href=\"https://example.test/a.png\"/></svg>")]
    [TestCase("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><script>alert(1)</script></svg>")]
    [TestCase("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M0 0\"></svg>")]
    public void Html_icon_rejects_external_active_or_malformed_svg(string source)
    {
        string payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(source));
        string html = $"<div><button id=\"bad\" type=\"button\"><img src=\"data:image/svg+xml;base64,{payload}\" alt=\"\">Bad</button></div>";
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html));
    }

    [Test]
    public void Relative_svg_icon_cannot_escape_the_project_root()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("forms/page.html",
            "<div><button id=\"save\" type=\"button\"><img src=\"../../outside.svg\" alt=\"\">Save</button></div>");
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithRelativeCss(
            File.ReadAllText(htmlPath), htmlPath, true, projectRoot: project.Root));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-svg-authoring-");
        internal string Root => _directory.FullName;

        internal string Write(string relativePath, string text)
        {
            string path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
