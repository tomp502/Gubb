using System.Text;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class HtmlEditorAndLabelAuthoringConformanceTests
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=";

    [Test]
    public void Authored_editor_flags_and_leading_label_icon_survive_codec_and_load()
    {
        string source = $"""
            <div>
              <label id="caption" for="editor"><img src="data:image/png;base64,{OnePixelPng}" alt="">Editor</label>
              <textarea id="editor" autofocus wrap="soft" data-gubb-highlight="csharp" data-gubb-highlight-palette="dark">class C</textarea>
            </div>
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "editor.html");
        CompiledUiDescription decoded = RoundTrip(compiled);
        CompiledNodeDefinition editorDefinition = decoded.Nodes.Single(node => node.Id == "editor");
        Assert.That(editorDefinition.Properties.Select(property => property.Key), Does.Contain("autofocus"));
        Assert.That(editorDefinition.Properties.Single(property => property.Key == "word-wrap").Value.Value, Is.EqualTo(true));
        Assert.That(editorDefinition.Properties.Single(property => property.Key == "highlight-language").Value.Value, Is.EqualTo("csharp"));
        Assert.That(editorDefinition.Properties.Single(property => property.Key == "highlight-palette").Value.Value, Is.EqualTo("dark"));
        CompiledNodeDefinition labelDefinition = decoded.Nodes.Single(node => node.Kind == "label");
        Assert.That(labelDefinition.Properties.Single(property => property.Key == "label-for").Value.Value, Is.EqualTo("editor"));
        Assert.That(labelDefinition.Properties.Single(property => property.Key == "icon-png").Value.Value, Is.EqualTo(OnePixelPng));

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        Label label = prepared.Instance.Find<Label>("caption")!;
        TextEditor editor = prepared.Instance.Find<TextEditor>("editor")!;
        Assert.That(label, Is.Not.Null);
        Assert.That(editor, Is.Not.Null);
        Assert.That(label.Text, Is.EqualTo("Editor"));
        Assert.That(label.Icon, Is.Not.Null);
        Assert.That(label.Target, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("class C"));
        Assert.That(editor.WordWrap, Is.True);
        Assert.That(editor.Highlighting, Is.SameAs(TextEditorHighlighting.GetBuiltIn(
            TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Dark)));
    }

    [Test]
    public void Codec_writer_enforces_its_retained_declaration_bound_on_compiled_authored_input()
    {
        var source = new StringBuilder(80_000);
        source.Append("<div>");
        for (int element = 0; element < 511; element++)
        {
            source.Append("<span style=\"").Append(Declarations("sample", 8)).Append("\"></span>");
        }
        source.Append("</div>");

        CompiledUiDescription authored = HtmlUiCompiler.Compile(source.ToString(), "many-declarations.html", includeSourceMap: false);
        CompiledUiDescription extraAuthored = HtmlUiCompiler.Compile(
            $"<div><span style=\"{Declarations("extra", 9)}\"></span></div>", "extra-declarations.html", includeSourceMap: false);
        CompiledNodeDefinition[] nodes = authored.Nodes.ToArray();
        CompiledNodeDefinition extraNode = extraAuthored.Nodes[1];
        for (int index = 0; index < 9; index++)
        {
            CompiledNodeDefinition node = nodes[index + 1];
            CompiledNodeDefinition extra = new(node.Kind, node.Id, node.Tag, node.Classes, node.Properties,
                node.InlineStyle.Append(extraNode.InlineStyle[index]).ToArray(), node.Content, node.Events,
                node.IsInstanceBoundary);
            nodes[index + 1] = extra;
        }
        var compiled = new CompiledUiDescription(nodes, authored.Rules, authored.RootNodeIndex);
        using var output = new MemoryStream();
        var error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(output, compiled));

        Assert.That(error!.Message, Is.EqualTo("The compiled UI has too many retained custom or deferred declarations."));
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }

    private static string Declarations(string prefix, int count) => string.Join(";", Enumerable.Range(0, count)
        .Select(index => $"--{prefix}-{index}: 1"));
}
