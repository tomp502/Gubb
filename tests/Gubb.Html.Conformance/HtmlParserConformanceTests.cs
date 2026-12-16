using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using Gubb.Html;
using Gubb.Xaml;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class HtmlParserConformanceTests
{
    [TestCase("&amp;", "&")]
    [TestCase("&lt;", "<")]
    [TestCase("&gt;", ">")]
    [TestCase("&quot;", "\"")]
    [TestCase("&apos;", "'")]
    [TestCase("&#65;", "A")]
    [TestCase("&#x41;", "A")]
    [TestCase("&#x1F642;", "🙂")]
    [TestCase("&#xE9;", "é")]
    public void Named_and_numeric_references_decode_in_text(string encoded, string decoded)
    {
        CompiledNodeDefinition paragraph = Node($"<div><p>{encoded}</p></div>", "p");
        Assert.That(Text(paragraph), Is.EqualTo(decoded));
    }

    [TestCase("&amp;", "&")]
    [TestCase("&#65;", "A")]
    [TestCase("&#x1F642;", "🙂")]
    public void References_decode_in_attribute_values(string encoded, string decoded)
    {
        CompiledNodeDefinition paragraph = Node($"<div><p id=\"p\" class=\"{encoded}\">Go</p></div>", "p");
        Assert.That(paragraph.Classes, Is.EqualTo(new[] { decoded }));
    }

    [Test]
    public void Unknown_reference_and_literal_ampersand_are_retained()
    {
        Assert.That(Text(Node("<div><p>A & B</p></div>", "p")), Is.EqualTo("A & B"));
    }

    [Test]
    public void Comments_are_ignored_between_structural_children_and_text()
    {
        CompiledNodeDefinition paragraph = Node("<div><!--before--><p>one<!--middle--> two</p><!--after--></div>", "p");
        Assert.That(Text(paragraph), Is.EqualTo("one two"));
        Assert.That(Compile("<div><!-- only --></div>").Nodes, Has.Count.EqualTo(1));
    }

    [Test]
    public void Tag_and_attribute_names_are_ascii_case_folded()
    {
        CompiledNodeDefinition paragraph = Node("<DIV><P ID='p' CLASS='sample'>Hello</P></DIV>", "p");
        Assert.That(paragraph.Tag, Is.EqualTo("p"));
        Assert.That(paragraph.Classes, Is.EqualTo(new[] { "sample" }));
        Assert.That(Text(paragraph), Is.EqualTo("Hello"));
    }

    [Test]
    public void Void_input_does_not_consume_following_sibling()
    {
        CompiledUiDescription description = Compile("<div><input id='entry' type='text'><p id='after'>next</p></div>");
        Assert.That(description.Nodes.Select(n => n.Id), Does.Contain("entry").And.Contain("after"));
    }

    [Test]
    public void Explicitly_closed_pre_preserves_whitespace_and_drops_one_opening_lf()
    {
        CompiledNodeDefinition pre = Node("<div><pre id='pre'>\n  alpha\n\tbeta  </pre></div>", "pre");
        Assert.That(Text(pre), Is.EqualTo("  alpha\n\tbeta  "));
    }

    [Test]
    public void Code_is_inline_and_preserves_inherited_paragraph_collapse()
    {
        CompiledNodeDefinition paragraph = Node("<div><p id='p'>a  <code> b   c </code>  d</p></div>", "p");
        Assert.That(paragraph.Content.OfType<CompiledContent.Text>().Select(c => c.Value).ToArray(), Is.EqualTo(new[] { "a  ", "  d" }));
        CompiledNodeDefinition code = Node("<div><p><code id='code'> b   c </code></p></div>", "code");
        Assert.That(Text(code), Is.EqualTo(" b   c "));
    }

    [Test]
    public void Block_and_inline_children_keep_document_order()
    {
        CompiledUiDescription description = Compile("<div id='root'><p>first</p><span id='inline'>second</span><p>third</p></div>");
        CompiledNodeDefinition root = description.Nodes.Single(node => node.Id == "root");
        int[] childIndices = root.Content.OfType<CompiledContent.Node>().Select(c => c.Index).ToArray();
        Assert.That(childIndices.Select(i => description.Nodes[i].Id ?? description.Nodes[i].Tag), Is.EqualTo(new[] { "p", "inline", "p" }));
    }

    [TestCase("<div><p>x</span></p></div>", "HTML parse error: Unmatched end tag </span>.", 1, 10)]
    [TestCase("<div><p id='x' ID='y'>x</p></div>", "HTML parse error: Duplicate attribute 'id'.", 1, 16)]
    [TestCase("<div><p x='1'x='2'>x</p></div>", "HTML parse error: Missing whitespace after quoted attribute value.", 1, 14)]
    [TestCase("<div><p title='oops>x</p></div>", "HTML parse error: EOF in quoted attribute value.", 1, 32)]
    public void Invalid_markup_reports_file_line_column_and_diagnostic(string source, string message, int line, int column)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "parser.html"))!;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("parser.html", line, column)));
        Assert.That(error.Message, Is.EqualTo($"parser.html({line},{column}): {message}"));
    }

    [TestCase("<div><p>&#0;</p></div>")]
    [TestCase("<div><p>&#xD800;</p></div>")]
    [TestCase("<div><p>&#x110000;</p></div>")]
    public void Invalid_character_references_fail(string source)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "bad.html"))!;
        Assert.That(error.Message, Does.Contain("Invalid or disallowed numeric character reference."));
    }

    [Test]
    public void Unclosed_comment_points_to_eof()
    {
        const string source = "<div><!-- unfinished";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "comment.html"))!;
        Assert.That((error.Line, error.Column), Is.EqualTo((1, source.Length + 1)));
    }

    [TestCase("<!doctype html><html><body><div></div></body></html>", "Expected <head>.")]
    [TestCase("<!doctype html><html><head></head><body><div></div></body></html><p>extra</p>", "Only whitespace and comments may follow </html>.")]
    [TestCase("<!doctype html><html><head><script></script></head><body><div></div></body></html>", "Unsupported element or metadata in the document head.")]
    [TestCase("<!doctype html><html><head></head><body><div></div></body><p>extra</p></html>", "Expected </html> after </body>.")]
    public void Document_envelope_rejects_missing_or_unsupported_sections(string source, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "envelope.html"))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void Duplicate_document_title_is_rejected_at_second_title()
    {
        const string source = "<!doctype html><html><head><title>a</title><title>b</title></head><body><div></div></body></html>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "envelope.html"))!;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("envelope.html", 1, 44)));
        Assert.That(error.Message, Does.Contain("at most one title element"));
    }

    [TestCase("\n")]
    [TestCase("\r")]
    [TestCase("\r\n")]
    public void Diagnostics_and_source_map_locations_count_each_line_ending(string newline)
    {
        string invalid = $"<div>{newline}<p id='x' ID='y'>x</p></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(invalid, "line-endings.html"))!;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("line-endings.html", 2, 11)));
        Assert.That(error.Message, Does.Contain("Duplicate attribute 'id'"));

        string styled = $"<style>{newline}#target {{{newline} width: 2px;{newline}}}</style><div id=\"target\"></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(styled, "line-endings.html");
        CompiledSourceLocation location = description.SourceMap!.Locations.Single(item =>
            item.Kind == CompiledSourceRecordKind.RuleDeclaration);
        Assert.That((location.File, location.Line, location.Column), Is.EqualTo(("line-endings.html", 3, 2)));
    }

    [Test]
    public void Missing_semicolon_named_reference_is_literal_in_attribute_before_name_character()
    {
        CompiledNodeDefinition paragraph = Node("<div><p id='p' class='&ampx'>text</p></div>", "p");
        Assert.That(paragraph.Classes, Is.EqualTo(new[] { "&ampx" }));
    }

    [Test]
    public void Missing_semicolon_named_reference_fails_in_text_context()
    {
        const string source = "<div><p>&ampx</p></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "entity.html"))!;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("entity.html", 1, 9)));
        Assert.That(error.Message, Does.Contain("Named character reference is missing its semicolon"));
    }

    [Test]
    public void Preformatted_and_inline_nodes_survive_compilation_and_retained_loading()
    {
        const string source = "<div><p>before <span id='inline'>middle</span> after</p><pre id='pre'>\n  one\n  two</pre></div>";
        CompiledUiDescription compiled = Compile(source);
        CompiledNodeDefinition paragraph = compiled.Nodes.Single(node => node.Tag == "p");
        Assert.That(paragraph.Content.OfType<CompiledContent.Node>().Select(child => compiled.Nodes[child.Index].Id), Is.EqualTo(new[] { "inline" }));

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        UiElement pre = prepared.Instance.Find<UiElement>("pre")!;
        Assert.That(pre, Is.Not.Null);
        Assert.That(pre.Children.OfType<UiText>().Select(text => text.Text), Is.EqualTo(new[] { "  one\n  two" }));
    }

    [Test]
    public void Empty_br_remains_in_document_order_after_codec_and_retained_loading()
    {
        const string source = "<div id='root'><span id='before'>before</span><br><span id='after'>after</span></div>";
        CompiledUiDescription compiled = RoundTrip(Compile(source));
        CompiledNodeDefinition root = compiled.Nodes.Single(node => node.Id == "root");
        int[] childIndices = root.Content.OfType<CompiledContent.Node>().Select(child => child.Index).ToArray();

        Assert.That(childIndices.Select(index => compiled.Nodes[index].Tag), Is.EqualTo(new[] { "span", "br", "span" }));
        CompiledNodeDefinition lineBreak = compiled.Nodes[childIndices[1]];
        Assert.That(lineBreak.Content, Is.Empty);

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        UiElement loadedRoot = prepared.Instance.Find<UiElement>("root")!;
        Assert.That(loadedRoot.Children.OfType<UiElement>().Select(child => child.Tag), Is.EqualTo(new[] { "span", "br", "span" }));
        UiElement after = prepared.Instance.Find<UiElement>("after")!;
        Assert.That(after.Children.OfType<UiText>().Select(text => text.Text), Is.EqualTo(new[] { "after" }));
    }

    [TestCase(0x0001, "Control character in HTML input is a parse error.")]
    [TestCase(0xFDD0, "Unicode noncharacter in HTML input is a parse error.")]
    public void Literal_controls_and_noncharacters_are_rejected(int codePoint, string diagnostic)
    {
        char value = (char)codePoint;
        string source = $"<div>before{value}after</div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "parser-boundary.html"))!;

        Assert.That(error.File, Is.EqualTo("parser-boundary.html"));
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void In_body_script_is_rejected_as_an_unsupported_element()
    {
        const string source = "<div><p>before</p><script>ignored()</script><p>after</p></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "parser-boundary.html"))!;

        Assert.That(error.File, Is.EqualTo("parser-boundary.html"));
        Assert.That(error.Message, Does.Contain("Unsupported element <script>."));
    }

    [Test]
    public void Direct_paragraph_children_close_at_the_documented_container_boundary()
    {
        const string source = "<div id='root'><p id='first'>first<p id='second'>second</div>";
        CompiledUiDescription compiled = RoundTrip(Compile(source));
        CompiledNodeDefinition root = compiled.Nodes.Single(node => node.Id == "root");
        CompiledNodeDefinition[] paragraphs = root.Content.OfType<CompiledContent.Node>()
            .Select(child => compiled.Nodes[child.Index]).ToArray();

        Assert.That(paragraphs.Select(paragraph => paragraph.Tag), Is.EqualTo(new[] { "p", "p" }));
        Assert.That(paragraphs.Select(paragraph => paragraph.Id), Is.EqualTo(new[] { "first", "second" }));
        Assert.That(paragraphs.Select(Text), Is.EqualTo(new[] { "first", "second" }));
    }

    [Test]
    public void Paragraph_end_is_not_implied_through_an_open_inline_element()
    {
        const string source = "<div><p><span>first<p>second</span></p></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "paragraph-boundary.html"))!;

        Assert.That(error.File, Is.EqualTo("paragraph-boundary.html"));
        Assert.That(error.Message, Does.Contain("End tag </span> does not match open <p>."));
    }

    [Test]
    public void Bounded_xaml_compiles_named_visuals_styles_and_click_handler_through_codec()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <View.Resources><Style TargetType="Label"><Setter Property="Foreground" Value="#123456" /></Style></View.Resources>
              <Panel x:Name="body" Class="main content">
                <Label x:Name="caption" Text="Hello" />
                <Label x:Name="override" Text="Explicit" Foreground="#abcdef" />
                <Button x:Name="action" Class="primary" Text="Run" Click="RunAction" Width="123" />
              </Panel>
            </View>
            """;

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "sample.xaml"));
        CompiledNodeDefinition body = compiled.Nodes.Single(node => node.Id == "body");
        CompiledNodeDefinition caption = compiled.Nodes.Single(node => node.Id == "caption");
        CompiledNodeDefinition action = compiled.Nodes.Single(node => node.Id == "action");

        Assert.That(compiled.Nodes[0].Tag, Is.EqualTo("div"));
        Assert.That((body.Kind, body.Tag), Is.EqualTo(("element", "div")));
        Assert.That(body.Classes, Is.EqualTo(new[] { "main", "content" }));
        Assert.That(caption.Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Hello"));
        Assert.That(action.Classes, Is.EqualTo(new[] { "primary" }));
        Assert.That(action.Content.OfType<CompiledContent.Text>().Single().Value, Is.EqualTo("Run"));
        Assert.That(action.Events, Is.EqualTo(new[] { new CompiledEventBinding("Click", "RunAction") }));
        Assert.That(action.InlineStyle.Single(style => style.Key == "width").Value.Value,
            Is.EqualTo(LayoutLength.Pixels(123)));
        Assert.That(compiled.Nodes.Single(node => node.Id == "override").InlineStyle
            .Single(style => style.Key == "color").Value.Value,
            Is.EqualTo(new RgbColor(0xab, 0xcd, 0xef)));
        Assert.That(compiled.Rules.Single(rule => rule.DiagnosticSelectorText == "label").Declarations
            .Single(style => style.Key == "color").Value, Is.EqualTo(CompiledValue.From(new RgbColor(0x12, 0x34, 0x56))));
    }

    [Test]
    public void Shared_relative_css_keeps_html_xaml_and_mixed_ids_order_and_cascade()
    {
        using var project = new TemporaryProject();
        string cssPath = project.Write("styles/shared.css", """
            .counter-form { display: flex; flex-direction: column; }
            #increment { width: 140px !important; width: 150px; }
            #plain { width: 80px; }
            #local { width: 70px; }
            .counter-form button { height: 38px; }
            #plain:hover { color: #a1b2c3; }
            """);
        string htmlPath = project.Write("forms/counter.html", """
            <link rel="stylesheet" href="../styles/shared.css">
            <div class="counter-form">
              <button id="increment" type="button" style="width: 160px">+1</button>
              <button id="plain" type="button" style="width: 90px">Plain</button>
              <button id="local" type="button">Local</button>
            </div>
            """);
        const string xaml = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Css="../styles/shared.css" Class="counter-form">
              <Button x:Name="increment" Text="+1" Width="160" />
              <Button x:Name="plain" Text="Plain" Width="90" />
              <Button x:Name="local" Text="Local" />
            </View>
            """;
        string xamlPath = project.Write("forms/counter.xaml", xaml);
        string mixedPath = project.Write("forms/counter-mixed.xaml", """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Css="../styles/shared.css" Class="counter-form">
              <View.Resources>
                <Style TargetType="Button"><Setter Property="Background" Value="#334455" /></Style>
              </View.Resources>
              <Button x:Name="increment" Text="+1" Width="160" />
              <Button x:Name="plain" Text="Plain" Width="90" />
              <Button x:Name="local" Text="Local" />
            </View>
            """);

        var html = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath,
            includeSourceMap: true, projectRoot: project.Root);
        var standardXaml = XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "XAML source",
            includeSourceMap: true, projectRoot: project.Root);
        var mixedXaml = XamlUiCompiler.CompileRelativeXamlFile(mixedPath, "XAML source",
            includeSourceMap: true, projectRoot: project.Root);

        Assert.That(html.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        Assert.That(standardXaml.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        Assert.That(mixedXaml.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        AssertRoute(html.Description, hasXamlResourceStyle: false);
        AssertRoute(standardXaml.Description, hasXamlResourceStyle: false);
        AssertRoute(mixedXaml.Description, hasXamlResourceStyle: true);
    }

    private static void AssertRoute(CompiledUiDescription description, bool hasXamlResourceStyle)
    {
        CompiledUiDescription decoded = RoundTrip(description);
        Assert.That(decoded.Nodes.Where(node => node.Id is not null).Select(node => node.Id),
            Is.EqualTo(new[] { "increment", "plain", "local" }));
        CompiledStyleRule hoverRule = decoded.Rules.Single(rule => rule.DiagnosticSelectorText == "#plain:hover");
        Assert.That(hoverRule.Declarations.Single(style => style.Key == "color").Value,
            Is.EqualTo(CompiledValue.From(new RgbColor(0xa1, 0xb2, 0xc3))));

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        Button increment = prepared.Instance.Find<Button>("increment")!;
        Button plain = prepared.Instance.Find<Button>("plain")!;
        Button local = prepared.Instance.Find<Button>("local")!;
        local.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(96));
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(increment, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(140)),
            "author !important beats normal inline width");
        Assert.That(increment.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> important), Is.True);
        Assert.That(important.Source, Is.EqualTo(new StyleSource(StyleOrigin.Author, "#increment", RuleOrder: 1, DeclarationOrder: 0)));
        Assert.That(resolver.GetEffective(plain, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(90)),
            "inline width beats the normal shared rule");
        Assert.That(plain.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> inline), Is.True);
        Assert.That(inline.Source.Origin, Is.EqualTo(StyleOrigin.Inline));
        Assert.That(resolver.GetEffective(local, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(96)),
            "local width beats the normal shared rule");
        Assert.That(local.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> localStyle), Is.True);
        Assert.That(localStyle.Source.Origin, Is.EqualTo(StyleOrigin.Local));

        if (hasXamlResourceStyle)
        {
            Assert.That(resolver.GetEffective(plain, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(0x33, 0x44, 0x55, 255)));
            Assert.That(plain.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> resource), Is.True);
            Assert.That(resource.Source, Is.EqualTo(new StyleSource(StyleOrigin.Author, "button", RuleOrder: 6, DeclarationOrder: 0)));
        }
    }

    [TestCase("<View xmlns='urn:other' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Panel x:Name='p'/></View>", "wrong.xaml", "The root element must be View in namespace urn:gubb.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Panel x:Name='p'><Label x:Name='p'/></Panel></View>", "duplicate.xaml", "Duplicate x:Name 'p'.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Label x:Name='caption' Text='{Binding Value}'/></View>", "binding.xaml", "Markup extensions and bindings are unsupported in XAML attribute values.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><TextBox x:Name='entry'/></View>", "visual.xaml", "Only Panel, Label and Button visual elements are supported.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Label x:Name='caption'/><View.Resources/></View>", "resources.xaml", "View.Resources must appear before visual elements.")]
    public void Unsupported_xaml_reports_file_location_and_bounded_diagnostic(string source, string file, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => XamlUiCompiler.Compile(source, file))!;
        Assert.That(error.File, Is.EqualTo(file));
        Assert.That(error.Line, Is.GreaterThan(0));
        Assert.That(error.Column, Is.GreaterThan(0));
        Assert.That(error.Message, Does.StartWith($"{file}({error.Line},{error.Column}): "));
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-xaml-authoring-");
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

    private static CompiledNodeDefinition Node(string source, string id) =>
        Compile(source).Nodes.Single(node => node.Id == id || node.Tag == id);

    private static string Text(CompiledNodeDefinition node) =>
        string.Concat(node.Content.OfType<CompiledContent.Text>().Select(content => content.Value));

    private static CompiledUiDescription Compile(string source) => HtmlUiCompiler.Compile(source, "parser.html");

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
