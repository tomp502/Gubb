using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class HtmlOutlineAuthoringTests
{
    [Test]
    public void Authored_outline_values_survive_html_codec_and_resolve_for_button_and_textbox()
    {
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(
            "<style>button#button { outline: 2px solid #123456; outline-offset: 3px; } input#entry { outline: 1.5px solid #abcdef; outline-offset: -2px; }</style><div><button id=\"button\">Run</button><input id=\"entry\" type=\"text\" /></div>");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        CompiledUiDescription loaded = CompiledUiCodec.Read(stream);
        using PreparedUi prepared = CompiledUiLoader.Prepare(loaded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Button button = prepared.Instance.Find<Button>("button")!;
        TextBox textBox = prepared.Instance.Find<TextBox>("entry")!;
        Assert.That(resolver.GetEffective(button, StyleProperties.Outline),
            Is.EqualTo(new OutlineStyle(2, new RgbaColor(0x12, 0x34, 0x56, 255))));
        Assert.That(resolver.GetEffective(button, StyleProperties.OutlineOffset), Is.EqualTo(3d));
        Assert.That(resolver.GetEffective(textBox, StyleProperties.Outline),
            Is.EqualTo(new OutlineStyle(1.5, new RgbaColor(0xab, 0xcd, 0xef, 255))));
        Assert.That(resolver.GetEffective(textBox, StyleProperties.OutlineOffset), Is.EqualTo(-2d));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }
}
