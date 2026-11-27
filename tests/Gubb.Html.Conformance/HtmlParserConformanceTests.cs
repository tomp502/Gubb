using Gubb.Compilation;
using Gubb.Ui;
using Gubb.Html;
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

    [Test]
    public void Duplicate_attribute_location_counts_crlf_as_one_line_break()
    {
        const string source = "<div>\r\n<p id='x' ID='y'>x</p></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "crlf.html"))!;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("crlf.html", 2, 11)));
        Assert.That(error.Message, Does.Contain("Duplicate attribute 'id'"));
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void Diagnostics_and_source_map_locations_count_each_line_ending(string newline)
    {
        string invalid = $"<div>{newline}<p id='x' ID='y'>x</p></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(invalid, "line-endings.html"))!;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("line-endings.html", 2, 11)));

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

    private static CompiledNodeDefinition Node(string source, string id) =>
        Compile(source).Nodes.Single(node => node.Id == id || node.Tag == id);

    private static string Text(CompiledNodeDefinition node) =>
        string.Concat(node.Content.OfType<CompiledContent.Text>().Select(content => content.Value));

    private static CompiledUiDescription Compile(string source) => HtmlUiCompiler.Compile(source, "parser.html");
}
