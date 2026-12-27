using System.Text;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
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
    public void Authored_label_for_targets_loaded_combo_box_composite()
    {
        const string source = "<div><label id=\"caption\" for=\"combo\">Choose</label><div id=\"combo\" data-gubb-combobox=\"true\" data-gubb-text=\"draft\"><option>One</option><option>Two</option></div></div>";
        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(source, "label-combo.html"));
        CompiledNodeDefinition comboDefinition = decoded.Nodes.Single(node => node.Id == "combo");
        CompiledNodeDefinition labelDefinition = decoded.Nodes.Single(node => node.Id == "caption");
        Assert.That(comboDefinition.Kind, Is.EqualTo("combobox"));
        Assert.That(labelDefinition.Properties.Single(property => property.Key == "label-for").Value.Value, Is.EqualTo("combo"));

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        Label label = prepared.Instance.Find<Label>("caption")!;
        ComboBox combo = prepared.Instance.Find<ComboBox>("combo")!;
        Assert.That(label, Is.Not.Null);
        Assert.That(combo, Is.Not.Null);
        Assert.That(label.Target, Is.SameAs(combo));
        Assert.That(label.Text, Is.EqualTo("Choose"));
        Assert.That(combo.Text, Is.EqualTo("draft"));

        var direct = new Label { Target = combo };
        Assert.That(direct.Target, Is.SameAs(combo));
    }

    [Test]
    public void Static_labels_and_headings_can_be_compiled_without_ids()
    {
        const string source = """
            <style>
              .caption { color: #123456; }
              h1 { font-size: 24px; }
            </style>
            <div id="form">
              <label class="caption" for="editor">Editor caption</label>
              <input id="editor" type="text" value="draft">
              <h1>Heading</h1>
              <label id="status" class="caption">Ready</label>
            </div>
            """;

        CompiledUiDescription decoded = RoundTrip(HtmlUiCompiler.Compile(source, "static-captions.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement form = prepared.Instance.Find<UiElement>("form")!;
        Label[] labels = form.Children.OfType<Label>().ToArray();
        Assert.That(labels.Select(label => label.Text), Is.EqualTo(new[] { "Editor caption", "Heading", "Ready" }));
        Assert.That(labels[0].Id, Is.Null);
        Assert.That(labels[0].Target?.Id, Is.EqualTo("editor"));
        Assert.That(labels[0].Classes, Does.Contain("caption"));
        Assert.That(labels[0].TryGetEffectiveStyle(StyleProperties.Color, out var anonymousColour), Is.True);
        Assert.That(anonymousColour.Value, Is.EqualTo(new RgbaColor(0x12, 0x34, 0x56, 255)));
        Assert.That(labels[1].TryGetEffectiveStyle(StyleProperties.FontSize, out var headingSize), Is.True);
        Assert.That(headingSize.Value, Is.EqualTo(24));
        Assert.That(labels[2].Id, Is.EqualTo("status"));
        Assert.That(prepared.Instance.Find<Label>("status"), Is.SameAs(labels[2]));
    }

    [Test]
    public void Static_label_keeps_explicit_blank_id_invalid()
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile("<div><label id=\"\">Caption</label></div>", "blank-caption-id.html"))!;

        Assert.That(error.Message, Does.Contain("<label> requires an id."));
    }

    [Test]
    public void Authored_label_for_stays_within_its_instance_scope_and_unresolved_targets_remain_null()
    {
        const string source = """
            <div>
              <div id="root-combo" data-gubb-combobox="true" data-gubb-text="root"><option>Root</option></div>
              <div id="left" data-gubb-instance="true">
                <label id="left-caption" for="combo">Left</label>
                <div id="combo" data-gubb-combobox="true" data-gubb-text="left"><option>Left</option></div>
                <label id="missing-caption" for="missing">Missing</label>
                <label id="root-caption" for="root-combo">Root is outside</label>
                <label id="sibling-caption" for="right-only">Sibling is outside</label>
              </div>
              <div id="right" data-gubb-instance="true">
                <label id="right-caption" for="combo">Right</label>
                <div id="combo" data-gubb-combobox="true" data-gubb-text="right"><option>Right</option></div>
                <div id="right-only" data-gubb-combobox="true" data-gubb-text="other"><option>Other</option></div>
              </div>
            </div>
            """;
        using PreparedUi prepared = CompiledUiLoader.Prepare(RoundTrip(HtmlUiCompiler.Compile(source, "label-scopes.html")));
        UiInstance left = prepared.Instance.FindAll<UiInstance>("left").Single();
        UiInstance right = prepared.Instance.FindAll<UiInstance>("right").Single();
        ComboBox leftCombo = left.Find<ComboBox>("combo")!;
        ComboBox rightCombo = right.Find<ComboBox>("combo")!;

        Assert.That(left.Find<Label>("left-caption")!.Target, Is.SameAs(leftCombo));
        Assert.That(right.Find<Label>("right-caption")!.Target, Is.SameAs(rightCombo));
        Assert.That(leftCombo, Is.Not.SameAs(rightCombo));
        Assert.That(left.Find<Label>("missing-caption")!.Target, Is.Null);
        Assert.That(left.Find<Label>("root-caption")!.Target, Is.Null);
        Assert.That(left.Find<Label>("sibling-caption")!.Target, Is.Null);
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
