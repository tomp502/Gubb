using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using Gubb.Html;
using Gubb.Xaml;
using System.Text.Json;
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
    public void Literal_ampersand_is_retained()
    {
        Assert.That(Text(Node("<div><p>A & B</p></div>", "p")), Is.EqualTo("A & B"));
    }

    [Test]
    public void Unknown_named_reference_reports_its_source_position()
    {
        const string source = "<div><p>A &gubbUnknown; B</p></div>";
        int column = source.IndexOf("&gubbUnknown;", StringComparison.Ordinal) + 1;

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(source, "parser.html"))!;

        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("parser.html", 1, column)));
        Assert.That(error.Message, Does.Contain("Unknown named character reference."));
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
        CompiledNodeDefinition root = description.Nodes.Single(node => node.Tag == "div");
        string[] children = root.Content.OfType<CompiledContent.Node>()
            .Select(child => description.Nodes[child.Index].Id!)
            .ToArray();

        Assert.That(children, Is.EqualTo(new[] { "entry", "after" }));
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

    [TestCase(true)]
    [TestCase(false)]
    public void Bounded_xaml_compiles_named_visuals_styles_and_click_handler_through_codec(bool includeSourceMap)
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

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "sample.xaml", includeSourceMap));
        Assert.That(compiled.SourceMap is not null, Is.EqualTo(includeSourceMap));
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
            Is.EqualTo(new RgbaColor(0xab, 0xcd, 0xef, 255)));
        Assert.That(compiled.Rules.Single(rule => rule.DiagnosticSelectorText == "label").Declarations
            .Single(style => style.Key == "color").Value, Is.EqualTo(CompiledValue.From(new RgbaColor(0x12, 0x34, 0x56, 255))));
    }

    [Test]
    public void Xaml_quote_fields_compile_and_load_the_same_ordinary_controls_as_html()
    {
        string repositoryRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../../.."));
        string directory = Path.Combine(repositoryRoot, "samples", "Shared", "QuoteForm");
        string htmlPath = Path.Combine(directory, "QuoteForm.Direct.html");
        CompiledUiDescription html = RoundTrip(HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath,
            includeSourceMap: false, projectRoot: directory).Description);
        string xamlPath = Path.Combine(directory, "QuoteForm.Direct.xaml");
        CompiledUiDescription xaml = RoundTrip(XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "QuoteForm.Direct.xaml",
            includeSourceMap: false, projectRoot: directory, bindings: _ => Assert.Fail("Direct needs no binding helper.")).Description);

        var htmlControls = html.Nodes.Where(node => node.Id is not null)
            .Select(node => (node.Id, node.Kind, node.Tag, Classes: node.Classes.ToArray())).ToArray();
        var xamlControls = xaml.Nodes.Where(node => node.Id is not null)
            .Select(node => (node.Id, node.Kind, node.Tag, Classes: node.Classes.ToArray())).ToArray();
        Assert.That(xamlControls, Is.EqualTo(htmlControls));
        Assert.That(xaml.Nodes.Single(node => node.Id == "quantity").Properties.Single(property => property.Key == "text").Value,
            Is.EqualTo(html.Nodes.Single(node => node.Id == "quantity").Properties.Single(property => property.Key == "text").Value));

        using PreparedUi loadedHtml = CompiledUiLoader.Prepare(html);
        using PreparedUi loadedXaml = CompiledUiLoader.Prepare(xaml);
        UiInstance htmlFields = loadedHtml.Instance.FindAll<UiInstance>("quote-fields").Single();
        UiInstance xamlFields = loadedXaml.Instance.FindAll<UiInstance>("quote-fields").Single();
        TextBox htmlQuantity = htmlFields.Find<TextBox>("quantity")!;
        TextBox xamlQuantity = xamlFields.Find<TextBox>("quantity")!;
        CheckBox htmlGiftWrap = htmlFields.Find<CheckBox>("gift-wrap")!;
        CheckBox xamlGiftWrap = xamlFields.Find<CheckBox>("gift-wrap")!;
        Assert.That((xamlQuantity.Text, xamlGiftWrap.IsChecked), Is.EqualTo((htmlQuantity.Text, htmlGiftWrap.IsChecked)));
        Assert.That(xamlFields.Find<Label>("quantity-label")!.Target, Is.SameAs(xamlQuantity));
        Assert.That(xamlFields.Find<Label>("gift-wrap-label")!.Target, Is.SameAs(xamlGiftWrap));
    }

    [Test]
    public void Xaml_fields_defaults_models_and_named_events_round_trip_and_load()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel x:Name="body">
                <TextBox x:Name="entry" Value="draft" Placeholder="Type here" MaxLength="32" Size="12" IsReadOnly="false" IsTabStop="false" TextChanged="entry.changed" />
                <TextEditor x:Name="notes" Text="one&#10;two" Wrap="soft" Highlight="csharp" Placeholder="Notes" TextChanged="notes.changed" />
                <CheckBox x:Name="indeterminate" ThreeState="true" Indeterminate="true" Appearance="switch" />
                <RadioButton x:Name="standard" Group="mode" IsChecked="true" />
                <ToggleButton x:Name="toggle" Text="Toggle" IsChecked="true" IsEnabled="false" IsTabStop="false" />
                <LinkLabel x:Name="help" Text="Help" Click="help.open" />
                <SplitButton x:Name="more" Text="More" Click="more.open" />
                <Button x:Name="run" Text="Run" Click="run.action" />
                <ProgressBar x:Name="progress" />
                <Slider x:Name="range" Minimum="5" Maximum="95" Value="27" />
                <Slider x:Name="range-default" Minimum="0" Maximum="5" />
                <RangeSlider x:Name="range-pair" Minimum="-5" Maximum="5" LowerValue="-4" UpperValue="3" IsEnabled="false" IsTabStop="false" SelectionChanged="range.changed" />
                <Rating x:Name="stars" Maximum="5" Value="9" />
                <NumericUpDown x:Name="amount" Value="1.25" Minimum="-1" Maximum="10" Increment="0.25" ValueChanged="amount.changed" />
                <DomainUpDown x:Name="domain" SelectedIndex="1"><Item>first</Item><Item>second</Item></DomainUpDown>
                <DropDownList x:Name="choice" SelectionChanged="choice.changed"><Item Value="a">Alpha</Item><Item Value="b" Selected="true">Beta</Item></DropDownList>
                <ComboBox x:Name="suggested" Text="draft" SuggestionsEnabled="true" ValueChanged="suggested.changed"><Item>one</Item><Item>two</Item></ComboBox>
                <Calendar x:Name="calendar" SelectedDate="2026-12-19" />
                <DatePicker x:Name="date" SelectedDate="2026-12-19" PickerMode="masked" />
                <TimePicker x:Name="time" SelectedTime="08:15:30" PickerMode="masked" />
                <ColourField x:Name="colour-field" Text="#123456" />
                <ColourPicker x:Name="colour" SelectedColour="#aBcD12" />
              </Panel>
            </View>
            """;
        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "fields.xaml", includeSourceMap: true));
        string[] handlerKeys = ["entry.changed", "notes.changed", "help.open", "more.open", "run.action", "range.changed", "amount.changed", "choice.changed", "suggested.changed"];
        var calls = handlerKeys.ToDictionary(key => key, _ => 0, StringComparer.Ordinal);
        var handlers = handlerKeys.ToDictionary(key => key,
            key => (EventHandler)((_, _) => calls[key]++), StringComparer.Ordinal);
        using var owner = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForRoot(owner, compiled, handlers);

        Assert.That(prepared.Instance.Find<TextBox>("entry")!.Text, Is.EqualTo("draft"));
        Assert.That(prepared.Instance.Find<TextBox>("entry")!.IsReadOnly, Is.False);
        Assert.That(prepared.Instance.Find<TextBox>("entry")!.IsTabStop, Is.False);
        Assert.That(prepared.Instance.Find<TextEditor>("notes")!.Text, Is.EqualTo("one\ntwo"));
        Assert.That(prepared.Instance.Find<TextEditor>("notes")!.WordWrap, Is.True);
        Assert.That(prepared.Instance.Find<CheckBox>("indeterminate")!.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        Assert.That(prepared.Instance.Find<RadioButton>("standard")!.IsChecked, Is.True);
        Assert.That(prepared.Instance.Find<ToggleButton>("toggle")!.IsEnabled, Is.False);
        Assert.That(prepared.Instance.Find<ToggleButton>("toggle")!.IsTabStop, Is.False);
        Assert.That(prepared.Instance.Find<LinkLabel>("help")!.Text, Is.EqualTo("Help"));
        Assert.That(prepared.Instance.Find<SplitButton>("more")!.Text, Is.EqualTo("More"));
        Assert.That(prepared.Instance.Find<Slider>("range-default")!.Value, Is.EqualTo(3));
        Assert.That(compiled.Nodes.Single(node => node.Id == "range").Properties.Single(property => property.Key == "value").Value,
            Is.EqualTo(CompiledValue.From(27d)));
        Assert.That(prepared.Instance.Find<RangeSlider>("range-pair")!.LowerValue, Is.EqualTo(-4));
        Assert.That(prepared.Instance.Find<Rating>("stars")!.Value, Is.EqualTo(5));
        Assert.That(prepared.Instance.Find<NumericUpDown>("amount")!.Value, Is.EqualTo(1.25m));
        Assert.That(prepared.Instance.Find<DomainUpDown>("domain")!.SelectedIndex, Is.EqualTo(1));
        Assert.That(prepared.Instance.Find<DropDownList>("choice")!.SelectedIndex, Is.EqualTo(1));
        Assert.That(prepared.Instance.Find<ComboBox>("suggested")!.Text, Is.EqualTo("draft"));
        Assert.That(prepared.Instance.Find<ComboBox>("suggested")!.SuggestionsEnabled, Is.True);
        Assert.That(prepared.Instance.Find<Calendar>("calendar")!.DisplayMonth, Is.EqualTo(new DateOnly(2026, 12, 1)));
        Assert.That(prepared.Instance.Find<Calendar>("calendar")!.SelectedDate, Is.EqualTo(new DateOnly(2026, 12, 19)));
        Assert.That(prepared.Instance.Find<DatePicker>("date")!.SelectedDate, Is.EqualTo(new DateOnly(2026, 12, 19)));
        Assert.That(prepared.Instance.Find<TimePicker>("time")!.SelectedTime, Is.EqualTo(new TimeOnly(8, 15, 30)));
        Assert.That(prepared.Instance.Find<ColourField>("colour-field")!.Editor.Text, Is.EqualTo("#123456"));
        Assert.That(prepared.Instance.Find<ColourPicker>("colour")!.SelectedColour, Is.EqualTo(new RgbColor(0xAB, 0xCD, 0x12)));

        prepared.Instance.Find<TextBox>("entry")!.Text = "changed";
        Assert.That(calls["entry.changed"], Is.EqualTo(1));
        Assert.That(compiled.SourceMap!.Locations.Any(location => location.Kind == CompiledSourceRecordKind.EventBinding && location.File == "fields.xaml"), Is.True);
    }

    [Test]
    public void Xaml_calendar_preserves_an_explicit_display_month_in_either_attribute_order()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Calendar x:Name="date-first" SelectedDate="2026-12-19" ModelDisplayMonth="2027-01-01" />
              <Calendar x:Name="month-first" ModelDisplayMonth="2027-01-01" SelectedDate="2026-12-19" />
            </View>
            """;
        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "calendar.xaml"));
        using var owner = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForRoot(owner, compiled);

        foreach (string id in new[] { "date-first", "month-first" })
        {
            var node = compiled.Nodes.Single(node => node.Id == id);
            string model = (string)node.Properties.Single(property => property.Key == "model").Value.Value!;
            Assert.That(model, Is.EqualTo("""{"displayMonth":"2027-01-01","selectedDate":"2026-12-19"}"""));

            Calendar calendar = prepared.Instance.Find<Calendar>(id)!;
            Assert.That(calendar.DisplayMonth, Is.EqualTo(new DateOnly(2027, 1, 1)));
            Assert.That(calendar.SelectedDate, Is.EqualTo(new DateOnly(2026, 12, 19)));
        }
    }

    [TestCase("WordWrap='true'", true)]
    [TestCase("WordWrap='false'", false)]
    [TestCase("Wrap='soft'", true)]
    [TestCase("Wrap='off'", false)]
    public void Xaml_text_editor_accepts_either_wrapping_attribute(string attribute, bool expected)
    {
        string source = $"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <TextEditor x:Name="notes" {attribute} />
            </View>
            """;
        using PreparedUi prepared = CompiledUiLoader.Prepare(XamlUiCompiler.Compile(source, "notes.xaml"));
        Assert.That(prepared.Instance.Find<TextEditor>("notes")!.WordWrap, Is.EqualTo(expected));
    }

    [TestCase("WordWrap='true' Wrap='off'", "Wrap=")]
    [TestCase("Wrap='off' WordWrap='false'", "WordWrap=")]
    [TestCase("WordWrap='true' Wrap='soft'", "Wrap=")]
    [TestCase("Wrap='soft' WordWrap='false'", "WordWrap=")]
    public void Xaml_text_editor_rejects_the_second_wrapping_attribute(string attributes, string second)
    {
        string editor = $"  <TextEditor x:Name='notes' {attributes}/>";
        string source = $"<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>\n{editor}\n</View>";
        var error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.Compile(source, "notes.xaml", includeSourceMap: false))!;
        Assert.That((error.File, error.Line, error.Column),
            Is.EqualTo(("notes.xaml", 2, editor.LastIndexOf(second, StringComparison.Ordinal) + 1)));
        Assert.That(error.Message, Does.Contain("TextEditor cannot set both WordWrap and Wrap."));
    }

    [Test]
    public void Xaml_groupbox_and_expander_keep_caption_state_and_authored_content()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel>
                <GroupBox x:Name="tools" Caption="Tools"><Button x:Name="run" Text="Run" /></GroupBox>
                <Expander x:Name="details" Caption="Details" IsExpanded="true"><Panel x:Name="body"><Label x:Name="note" Text="Ready" /></Panel></Expander>
              </Panel>
            </View>
            """;
        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "composites.xaml"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        GroupBox group = prepared.Instance.Find<GroupBox>("tools")!;
        Expander expander = prepared.Instance.Find<Expander>("details")!;
        Assert.That(group.Caption, Is.EqualTo("Tools"));
        Assert.That(prepared.Instance.Find<Button>("run")!.Parent, Is.SameAs(group.Content));
        Assert.That((expander.Caption, expander.IsExpanded), Is.EqualTo(("Details", true)));
        Assert.That(prepared.Instance.Find<UiElement>("body")!.Parent, Is.SameAs(expander.Content));
    }

    [Test]
    public void Xaml_split_container_and_tab_pages_keep_order_and_initial_state()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel>
                <SplitContainer x:Name="split" Orientation="horizontal" PreferredFirstSize="72" FirstPaneMinimum="20" SecondPaneMinimum="30" DividerThickness="2">
                  <Panel x:Name="left"><Label x:Name="left-label" Text="Left" /></Panel>
                  <Panel x:Name="right"><Label x:Name="right-label" Text="Right" /></Panel>
                </SplitContainer>
                <TabView x:Name="tabs" SelectedIndex="1" ShowCloseButtons="true" AllowReordering="true">
                  <Page x:Name="first-page" Title="One"><Panel><Label x:Name="first-label" Text="First" /></Panel></Page>
                  <Page x:Name="second-page" Title="Two"><Panel><Label x:Name="second-label" Text="Second" /></Panel></Page>
                </TabView>
              </Panel>
            </View>
            """;
        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "pages.xaml"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        SplitContainer split = prepared.Instance.Find<SplitContainer>("split")!;
        Assert.That((split.Orientation, split.PreferredFirstSize, split.FirstPaneMinimum, split.SecondPaneMinimum, split.DividerThickness),
            Is.EqualTo((SplitOrientation.LeftRight, 72d, 20d, 30d, 2d)));
        Assert.That(prepared.Instance.Find<Label>("left-label")!.Parent!.Parent, Is.SameAs(split.FirstPane));
        TabView tabs = prepared.Instance.Find<TabView>("tabs")!;
        Assert.That((tabs.SelectedIndex, tabs.PageCount, tabs.ShowCloseButtons, tabs.AllowReordering), Is.EqualTo((1, 2, true, true)));
        Assert.That(tabs.GetPage(0).Id, Is.EqualTo("first-page"));
        Assert.That(tabs.GetPage(1).Id, Is.EqualTo("second-page"));
        Assert.That(compiled.Nodes.Single(node => node.Id == "first-page").IsInstanceBoundary, Is.False);
    }

    [Test]
    public void Xaml_toolbar_keeps_direct_button_order_and_click_bindings()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ToolBar x:Name="tools"><Button x:Name="first" Text="First" Click="first.click" /><Button x:Name="second" Text="Second" /></ToolBar>
            </View>
            """;
        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "toolbar.xaml"));
        int calls = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled,
            new Dictionary<string, EventHandler> { ["first.click"] = (_, _) => calls++ });
        ToolBar toolbar = prepared.Instance.Find<ToolBar>("tools")!;
        Button first = prepared.Instance.Find<Button>("first")!;
        Button second = prepared.Instance.Find<Button>("second")!;
        Assert.That(toolbar.Children, Is.EqualTo(new UiNode[] { first, second }));
        Assert.That(first.Parent, Is.SameAs(toolbar));
        typeof(Button).GetMethod("DispatchClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(first, null);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void Xaml_menu_bar_compiles_headers_and_commands_into_the_existing_menu_model()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <MenuBar Label="Application" LabelledBy="file">
                <Header x:Name="file" Text="File" PopupLabel="File options">
                  <Command Text="Open" CommandKey="file.open" />
                  <Separator />
                  <Submenu Text="Recent" Label="Recent files">
                    <Command Text="One" CommandKey="recent.one" />
                  </Submenu>
                </Header>
              </MenuBar>
            </View>
            """;

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "menu.xaml"));
        CompiledNodeDefinition bar = compiled.Nodes.Single(node => node.Properties.Any(property => property.Key == "authored-menu-layout" &&
            property.Value == CompiledValue.From("bar")));
        CompiledNodeDefinition wrapper = compiled.Nodes[((CompiledContent.Node)bar.Content.Single()).Index];
        CompiledNodeDefinition header = compiled.Nodes[((CompiledContent.Node)wrapper.Content.Single()).Index];
        Assert.That((bar.Tag, wrapper.Tag, header.Id, header.Kind), Is.EqualTo(("ul", "li", "file", "button")));
        string menuModel = (string)header.Properties.Single(property => property.Key == "authored-menu").Value.Value!;
        Assert.That(menuModel, Does.Contain("file.open").And.Contain("recent.one").And.Contain("Application"));
        Assert.That(header.Content, Is.EqualTo(new[] { CompiledContent.TextRun("File") }));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        Assert.That(prepared.Instance.Find<Button>("file"), Is.Not.Null);
    }

    [Test]
    public void Xaml_scrollbar_resolves_a_forward_viewport_reference_and_filebrowser_stays_hosted()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel x:Name="host">
                <ScrollPanel x:Name="scroll" ViewportHeight="120">
                  <ScrollBar x:Name="bar" ViewportId="viewport" Orientation="vertical" />
                  <ScrollViewport x:Name="viewport">
                    <Panel Tag="span">Scrollable</Panel>
                  </ScrollViewport>
                </ScrollPanel>
              </Panel>
            </View>
            """;

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "scroll.xaml"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        Assert.That(prepared.Instance.Find<ScrollPanel>("scroll")!.ViewportHeight, Is.EqualTo(120));
        Assert.That(prepared.Instance.Find<ScrollViewport>("viewport"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<ScrollBar>("bar"), Is.Not.Null);
        Assert.That(compiled.Nodes.Single(node => node.Id == "bar").Classes, Does.Contain("gubb-scrollbar"));

        string invalidReference = source.Replace("ViewportId=\"viewport\"", "ViewportId=\"host\"", StringComparison.Ordinal);
        HtmlCompilationException targetError = Assert.Throws<HtmlCompilationException>(() => XamlUiCompiler.Compile(invalidReference, "wrong-viewport.xaml", includeSourceMap: false))!;
        Assert.That(targetError.Message, Does.Contain("must name a ScrollViewport"));

        const string fileBrowser = "<View xmlns=\"urn:gubb\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Panel><FileBrowser x:Name=\"files\" /></Panel></View>";
        CompiledUiDescription hostedOnly = RoundTrip(XamlUiCompiler.Compile(fileBrowser, "filebrowser.xaml"));
        InvalidOperationException loadError = Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(hostedOnly))!;
        Assert.That(loadError.Message, Is.EqualTo("A compiled FileBrowser requires an ordinary hosted UiForm factory."));

        const string duplicateFileBrowsers = "<View xmlns=\"urn:gubb\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Panel><FileBrowser x:Name=\"first\" /><FileBrowser x:Name=\"second\" /></Panel></View>";
        HtmlCompilationException duplicateError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.Compile(duplicateFileBrowsers, "two-file-browsers.xaml", includeSourceMap: false))!;
        Assert.That(duplicateError.Message, Does.Contain("only one FileBrowser"));
    }

    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("NaN")]
    [TestCase("Infinity")]
    [TestCase("not-a-number")]
    public void Xaml_scrollpanel_keeps_finite_positive_validation_when_viewport_height_is_authored(string height)
    {
        string source = $"<View xmlns=\"urn:gubb\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n  <ScrollPanel x:Name=\"panel\" ViewportHeight=\"{height}\" />\n</View>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.Compile(source, "invalid-scrollpanel.xaml", includeSourceMap: false))!;

        Assert.That(error.File, Is.EqualTo("invalid-scrollpanel.xaml"));
        Assert.That(error.Line, Is.EqualTo(2));
        Assert.That(error.Message, Does.Contain("ViewportHeight must be a finite positive Number"));
    }

    [Test]
    public void Xaml_complex_controls_compile_existing_models_and_load_populated_state()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <PropertyGrid x:Name="properties"><Model><![CDATA[{"items":[{"key":"name","name":"Name","value":"Ada","isReadOnly":true}]}]]></Model></PropertyGrid>
              <DataGrid x:Name="data"><Model><![CDATA[{"columns":[{"header":"Name","width":120},{"header":"Enabled","width":80,"editor":"checkbox"},{"header":"Status","width":120,"editor":"fixed-choice","choices":["Ready","Draft"]}],"rows":[["Ada","true","Ready"]]}]]></Model></DataGrid>
              <RichTextView x:Name="rich"><Model><![CDATA[{"runs":[{"text":"Hello","foreground":null,"fontSize":null}]}]]></Model></RichTextView>
              <StatusBar x:Name="status"><Model><![CDATA[{"panels":[{"text":"Ready","width":140}]}]]></Model></StatusBar>
              <BarChart x:Name="chart"><Model><![CDATA[{"maximum":100,"bars":[{"label":"A","value":35}]}]]></Model></BarChart>
              <ListView x:Name="list" IsEnabled="false" IsTabStop="true"><Model><![CDATA[{"columns":[{"caption":"Name","width":120}],"rows":[["Ada"]],"selectedIndex":0}]]></Model></ListView>
            </View>
            """;

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "models.xaml"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        Assert.That(prepared.Instance.Find<PropertyGrid>("properties")!.Items.Single().Value, Is.EqualTo("Ada"));
        DataGrid dataGrid = prepared.Instance.Find<DataGrid>("data")!;
        Assert.That(dataGrid.GetCellText(0, 0), Is.EqualTo("Ada"));
        Assert.That(dataGrid.GetCellText(0, 1), Is.EqualTo("true"));
        Assert.That(dataGrid.GetCellText(0, 2), Is.EqualTo("Ready"));
        Assert.That(prepared.Instance.Find<RichTextView>("rich")!.Runs.Single().Text, Is.EqualTo("Hello"));
        Assert.That(prepared.Instance.Find<StatusBar>("status")!.Panels.Single().Text, Is.EqualTo("Ready"));
        Assert.That(prepared.Instance.Find<BarChart>("chart")!.Bars.Single().Value, Is.EqualTo(35));
        ListView list = prepared.Instance.Find<ListView>("list")!;
        Assert.That((list.SelectedItem!.Cells[0], list.IsEnabled, list.IsTabStop), Is.EqualTo(("Ada", false, true)));
    }

    [Test]
    public void Xaml_codec_limit_reports_the_form_when_encoded_titles_exceed_the_string_limit()
    {
        // JSON escapes each pound sign as six ASCII characters in the compiled page titles.
        string source = $"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <TabView x:Name="prices"><Page Title="{new string('\u00a3', 180_000)}"><Panel /></Page></TabView>
            </View>
            """;
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.Compile(source, "prices.xaml", includeSourceMap: false))!;
        Assert.That(error.File, Is.EqualTo("prices.xaml"));
        Assert.That(error.Message, Does.Contain("byte limit"));
    }

    [Test]
    public void Xaml_list_and_tree_items_compile_to_existing_models_without_visual_item_nodes()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ListBox x:Name="choices" SelectedIndex="1">
                <Item>First</Item>
                <Item>Second</Item>
              </ListBox>
              <ListBox x:Name="empty-choices" />
              <TreeView x:Name="tree" SelectedKey="child">
                <Node Key="root" Text="Root" IsExpanded="true">
                  <Node Key="child" Text="Child" />
                </Node>
              </TreeView>
              <TreeView x:Name="empty-tree" />
            </View>
            """;

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "list-tree.xaml"));
        Assert.That(compiled.Nodes.Count(node => node.Kind is "listbox" or "treeview"), Is.EqualTo(4));
        Assert.That(compiled.Nodes.Single(node => node.Id == "choices").Content, Is.Empty);
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        ListBox choices = prepared.Instance.Find<ListBox>("choices")!;
        Assert.That((choices.Items.Count, choices.SelectedItem!.Text), Is.EqualTo((2, "Second")));
        Assert.That(prepared.Instance.Find<ListBox>("empty-choices")!.Items, Is.Empty);
        TreeView tree = prepared.Instance.Find<TreeView>("tree")!;
        Assert.That(tree.SelectedNode!.Key, Is.EqualTo("child"));
        Assert.That(tree.FindNode("root")!.IsExpanded, Is.True);
        Assert.That(tree.FindNode("root")!.Nodes.Single().Text, Is.EqualTo("Child"));
        Assert.That(prepared.Instance.Find<TreeView>("empty-tree")!.Nodes, Is.Empty);

        const string duplicateKeys = "<View xmlns=\"urn:gubb\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><TreeView x:Name=\"tree\"><Node Key=\"same\" Text=\"One\"/><Node Key=\"same\" Text=\"Two\"/></TreeView></View>";
        HtmlCompilationException invalid = Assert.Throws<HtmlCompilationException>(() => XamlUiCompiler.Compile(duplicateKeys, "duplicate-tree.xaml", includeSourceMap: false))!;
        Assert.That(invalid.Message, Does.Contain("key is invalid or duplicated"));
    }

    [Test]
    public void Xaml_structural_items_are_not_resolved_as_named_components()
    {
        DirectoryInfo project = Directory.CreateTempSubdirectory("gubb-xaml-structural-");
        try
        {
            string path = Path.Combine(project.FullName, "form.xaml");
            File.WriteAllText(path, "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><ListBox x:Name='choices'><Item>First</Item></ListBox></View>");

            CompiledUiDescription result = XamlUiCompiler.CompileRelativeXamlFile(path, "form.xaml", includeSourceMap: false,
                projectRoot: project.FullName, componentDeclarations: new GubbComponentDeclarations([])).Description;

            Assert.That(result.Nodes.Single(node => node.Id == "choices").Kind, Is.EqualTo("listbox"));
        }
        finally { project.Delete(recursive: true); }
    }

    [Test]
    public void Xaml_instance_panels_scope_names_and_components_keep_registered_keys_and_parameters()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel x:Name="first" Instance="true"><TextBox x:Name="query" /></Panel>
              <Panel x:Name="second" Instance="true"><TextBox x:Name="query" /></Panel>
              <Component x:Name="search" Key="example.search-field">
                <Parameter Name="placeholder" Value="Find" />
                <Parameter Name="initial-text" Value="Ada" />
              </Component>
            </View>
            """;

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "components.xaml"));
        Assert.That(compiled.Nodes.Where(node => node.Id is "first" or "second").All(node => node.IsInstanceBoundary), Is.True);
        Assert.That(compiled.Nodes.Count(node => node.Id == "query"), Is.EqualTo(2));
        CompiledNodeDefinition component = compiled.Nodes.Single(node => node.Kind == "component");
        Assert.That(component.Properties.Single(property => property.Key == "component-key").Value, Is.EqualTo(CompiledValue.From("example.search-field")));
        using JsonDocument parameters = JsonDocument.Parse((string)component.Properties.Single(property => property.Key == "component-parameters").Value.Value!);
        Assert.That(parameters.RootElement.GetProperty("placeholder").GetString(), Is.EqualTo("Find"));
        Assert.That(parameters.RootElement.GetProperty("initial-text").GetString(), Is.EqualTo("Ada"));

        const string duplicateName = "<View xmlns=\"urn:gubb\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Panel><Label x:Name=\"same\"/><Button x:Name=\"same\"/></Panel></View>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => XamlUiCompiler.Compile(duplicateName, "duplicate-name.xaml", includeSourceMap: false))!;
        Assert.That(error.Message, Does.Contain("Duplicate x:Name 'same'"));
    }

    [Test]
    public void Xaml_include_reuses_one_panel_fragment_for_two_named_instance_placements()
    {
        using var project = new TemporaryProject();
        string mainPath = project.Write("forms/main.xaml", """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel>
                <Include x:Name="search-one" Source="fragments/Search.xaml" />
                <Include x:Name="search-two" Source="fragments/Search.xaml" />
              </Panel>
            </View>
            """);
        const string fragment = """
            <Panel xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Class="search">
              <Label x:Name="prompt" For="query" Text="Search" />
              <TextBox x:Name="query" Placeholder="Find" />
              <ScrollBar x:Name="bar" ViewportId="results" Orientation="vertical" />
              <ScrollViewport x:Name="results"><Panel /></ScrollViewport>
            </Panel>
            """;
        string fragmentPath = project.Write("forms/fragments/Search.xaml", fragment);

        IReadOnlyList<RelativeFragmentInput>? fragments = null;
        var (description, _, _) = XamlUiCompiler.CompileRelativeXamlFile(mainPath, "main.xaml", true, project.Root,
            found => fragments = found);
        Assert.That(fragments!.Count, Is.EqualTo(1), "Repeated references read one cached fragment input.");
        Assert.That(description.Nodes.Where(node => node.Id is "search-one" or "search-two").All(node => node.IsInstanceBoundary), Is.True);
        Assert.That(description.Nodes.Count(node => node.Id == "query"), Is.EqualTo(2));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        Assert.That(prepared.Instance.Find<TextBox>("query"), Is.Null, "Repeated descendant names do not escape their instance scopes.");
        foreach (string id in new[] { "search-one", "search-two" })
        {
            UiInstance placement = prepared.Instance.FindAll<UiInstance>(id).Single();
            Assert.That(placement.Find<Label>("prompt")!.Target, Is.SameAs(placement.Find<TextBox>("query")));
            Assert.That(placement.Find<ScrollBar>("bar"), Is.Not.Null);
        }

        foreach (string invalid in new[] { fragment.Replace("For=\"query\"", "For=\"results\""),
            fragment.Replace("ViewportId=\"results\"", "ViewportId=\"query\"") })
        {
            File.WriteAllText(fragmentPath, invalid);
            var error = Assert.Throws<HtmlCompilationException>(() =>
                XamlUiCompiler.CompileRelativeXamlFile(mainPath, "main.xaml", false, project.Root))!;
            Assert.That(error.Message, Does.Contain("Search.xaml"));
            Assert.That(error.Line, Is.EqualTo(invalid.Contains("For=\"results\"") ? 2 : 4));
        }
    }

    [Test]
    public void Xaml_panels_emit_supported_generic_content_tags_and_text()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel Tag="main">
                <Panel Tag="p">Read <Panel Tag="span">this</Panel><Panel Tag="br"/> text.</Panel>
                <Panel Tag="table"><Panel Tag="tbody"><Panel Tag="tr"><Panel Tag="td">cell</Panel><Panel Tag="th">heading</Panel></Panel></Panel></Panel>
                <Panel Tag="div"><Panel Tag="span">First</Panel> <Panel Tag="span">Last</Panel></Panel>
              </Panel>
            </View>
            """;
        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "content.xaml"));
        Assert.That(compiled.Nodes.Select(node => node.Tag), Is.EqualTo(new[] { "div", "main", "p", "span", "br", "table", "tbody", "tr", "td", "th", "div", "span", "span" }));
        Assert.That(compiled.Nodes.Single(node => node.Tag == "p").Content,
            Is.EqualTo(new[] { CompiledContent.TextRun("Read "), CompiledContent.Child(3), CompiledContent.Child(4), CompiledContent.TextRun(" text.") }));
        Assert.That(compiled.Nodes.Single(node => node.Tag == "div" && node.Content.Count == 3).Content[1],
            Is.EqualTo(CompiledContent.TextRun(" ")));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        Assert.That(prepared.Instance, Is.Not.Null);
    }

    [TestCase("auto")]
    [TestCase("fixed")]
    public void Xaml_table_spans_cover_the_same_tracks_as_the_repeated_column(string tableLayout)
    {
        string source = $$"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <View.Stylesheet>td, th { padding: 4px; text-align: left; }</View.Stylesheet>
              <Panel Tag="table" Style="width: 300px; table-layout: {{tableLayout}}; border-spacing: 8px 6px">
                <Panel Tag="colgroup">
                  <Panel Tag="col" Span="1" Style="width: 60px" />
                  <Panel Span="2" Tag="col" x:Name="details" />
                </Panel>
                <Panel Tag="tr">
                  <Panel Tag="th" x:Name="review" RowSpan="2" />
                  <Panel Tag="td" x:Name="owner" />
                  <Panel Tag="td" x:Name="description" />
                </Panel>
                <Panel Tag="tr">
                  <Panel Tag="td" x:Name="status" ColumnSpan="2" />
                </Panel>
              </Panel>
            </View>
            """;

        CompiledUiDescription compiled = RoundTrip(XamlUiCompiler.Compile(source, "table.xaml"));
        Assert.That(compiled.Nodes.First(node => node.Tag == "col").Properties.Single(),
            Is.EqualTo(new CompiledPropertyValue("table-column-span", CompiledValue.From(1d))));
        Assert.That(compiled.Nodes.Single(node => node.Id == "owner").Properties, Is.Empty);

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);
        BlockLayoutResult layout = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 320, 200));

        LogicalBounds Bounds(string id)
        {
            Assert.That(layout.TryGetBounds(prepared.Instance.Find<UiElement>(id)!, out LayoutBox box), Is.True, id);
            return box.BorderBox;
        }

        LogicalBounds details = Bounds("details");
        LogicalBounds review = Bounds("review");
        LogicalBounds owner = Bounds("owner");
        LogicalBounds description = Bounds("description");
        LogicalBounds status = Bounds("status");
        Assert.That((details.X, details.Right), Is.EqualTo((owner.X, description.Right)));
        Assert.That((status.X, status.Right), Is.EqualTo((owner.X, description.Right)));
        Assert.That(status.Y, Is.GreaterThan(owner.Bottom));
        Assert.That((review.Y, review.Bottom), Is.EqualTo((owner.Y, status.Bottom)));
    }

    [Test]
    public void Xaml_table_span_on_an_empty_column_group_repeats_automatic_columns()
    {
        const string source = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel Tag="table"><Panel Tag="colgroup" x:Name="columns" Span="2" /></Panel>
            </View>
            """;
        using PreparedUi prepared = CompiledUiLoader.Prepare(RoundTrip(XamlUiCompiler.Compile(source, "columns.xaml")));
        Assert.That(prepared.Instance.Find<UiElement>("columns")!.TableColumnSpan, Is.EqualTo(2));
    }

    [TestCase("<Panel Tag='tr'><Panel Tag='th' ColumnSpan='1001'/></Panel>", "ColumnSpan")]
    [TestCase("<Panel Tag='tr'><Panel Tag='td' RowSpan='65535'/></Panel>", "RowSpan")]
    [TestCase("<Panel Tag='tr'><Panel Tag='td' RowSpan='0'/></Panel>", "RowSpan")]
    [TestCase("<Panel Tag='tr'><Panel Tag='td' ColumnSpan='+2'/></Panel>", "ColumnSpan")]
    [TestCase("<Panel Tag='tr'><Panel Tag='td' Span='2'/></Panel>", "Span")]
    [TestCase("<Panel Tag='tr' RowSpan='2'/>", "RowSpan")]
    [TestCase("<Panel Tag='colgroup'><Panel Tag='col' ColumnSpan='2'/></Panel>", "ColumnSpan")]
    [TestCase("<Panel Tag='colgroup'><Panel Tag='col' Span=' 2'/></Panel>", "Span")]
    [TestCase("<Panel Tag='colgroup' Span='2'><Panel Tag='col'/></Panel>", "Span")]
    public void Xaml_table_span_errors_point_to_the_attribute_without_a_source_map(string content, string attribute)
    {
        string source = $"<View xmlns='urn:gubb'><Panel Tag='table'>{content}</Panel></View>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.Compile(source, "table.xaml", includeSourceMap: false))!;
        Assert.That((error.File, error.Line, error.Column),
            Is.EqualTo(("table.xaml", 1, source.IndexOf(attribute + "=", StringComparison.Ordinal) + 1)));
        Assert.That(error.Message, Does.Contain(attribute));
    }

    [Test]
    public void Xaml_images_and_label_button_icons_use_relative_png_inputs()
    {
        using var project = new TemporaryProject();
        string formsPath = Path.Combine(project.Root, "forms");
        Directory.CreateDirectory(formsPath);
        string imagePath = Path.Combine(formsPath, "mark&.png");
        File.WriteAllBytes(imagePath, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII="));
        string xamlPath = project.Write("forms/images.xaml", """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Panel>
                <Image x:Name="mark" Source="mark&amp;.png" />
                <Label x:Name="status" Text="Ready"><Icon Source="mark&amp;.png" Alt="" /></Label>
                <Button x:Name="open" Text="Open"><Icon Source="mark&amp;.png" Width="16" Height="16" /></Button>
              </Panel>
            </View>
            """);
        var compiled = XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "images.xaml", includeSourceMap: true, projectRoot: project.Root);
        Assert.That(compiled.Images.Select(image => image.Path), Is.EqualTo(new[] { imagePath }));
        CompiledUiDescription description = RoundTrip(compiled.Description);
        Assert.That(description.Nodes.Single(node => node.Id == "mark").Properties.Single(property => property.Key == "png-base64").Value.Value,
            Is.EqualTo(Convert.ToBase64String(File.ReadAllBytes(imagePath))));
        Assert.That(description.Nodes.Single(node => node.Id == "status").Properties.Single(property => property.Key == "icon-png").Value.Value,
            Is.EqualTo(Convert.ToBase64String(File.ReadAllBytes(imagePath))));
        Assert.That(description.Nodes.Single(node => node.Id == "open").Content, Is.EqualTo(new[] { CompiledContent.TextRun("Open") }));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        Assert.That(prepared.Instance, Is.Not.Null);

        const string invalidCaption = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Button x:Name='open' Text='First&#10;Second'><Icon Source='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII='/></Button></View>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => XamlUiCompiler.Compile(invalidCaption, "icon-caption.xaml"))!;
        Assert.That(error.Column, Is.EqualTo(invalidCaption.IndexOf("Text=", StringComparison.Ordinal) + 1));
        Assert.That(error.Message, Does.Contain("Icon requires non-blank text caption content."));
    }

    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><TextBox x:Name='entry' Text='a' Value='b'/></View>", "Value=", "TextBox accepts only one text source.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><RangeSlider x:Name='pair' Minimum='10' Maximum='0'/></View>", "Maximum=", "RangeSlider minimum must not exceed maximum.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><RadioButton x:Name='first' Group='mode' IsChecked='true'/><RadioButton x:Name='second' Group='mode' IsChecked='true'/></View>", "IsChecked=", "already has an initially checked member.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><TextBox x:Name='entry' SelectionChanged='wrong.event'/></View>", "SelectionChanged=", "Attribute 'SelectionChanged' is not supported on TextBox.")]
    [TestCase("<View xmlns='urn:gubb'><Panel Style='width: 1&#48;px; invalid'/></View>", "invalid", "Expected CSS property: value.")]
    public void Xaml_invalid_control_fields_report_the_authored_attribute_without_a_source_map(
        string source, string offendingAttribute, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.Compile(source, "invalid-fields.xaml", includeSourceMap: false))!;
        Assert.That((error.File, error.Line, error.Column),
            Is.EqualTo(("invalid-fields.xaml", 1, source.LastIndexOf(offendingAttribute, StringComparison.Ordinal) + 1)));
        Assert.That(error.Message, Does.Contain(diagnostic));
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
        string embeddedPath = project.Write("forms/embedded.xaml", """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <View.Stylesheet>#surface { color: #123456; }</View.Stylesheet>
              <Panel x:Name="surface" Tag="section" Width="20" Style="width: 30px; display: flex" />
            </View>
            """);

        var html = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath,
            includeSourceMap: true, projectRoot: project.Root);
        var standardXaml = XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "XAML source",
            includeSourceMap: true, projectRoot: project.Root);
        var mixedXaml = XamlUiCompiler.CompileRelativeXamlFile(mixedPath, "XAML source",
            includeSourceMap: true, projectRoot: project.Root);
        var embeddedXaml = XamlUiCompiler.CompileRelativeXamlFile(embeddedPath, "XAML source",
            includeSourceMap: true, projectRoot: project.Root);

        Assert.That(html.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        Assert.That(standardXaml.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        Assert.That(mixedXaml.Inputs.Select(input => input.Path), Is.EqualTo(new[] { cssPath }));
        Assert.That(embeddedXaml.Inputs, Is.Empty);
        CompiledNodeDefinition embeddedPanel = RoundTrip(embeddedXaml.Description).Nodes.Single(node => node.Id == "surface");
        Assert.That(embeddedPanel.Tag, Is.EqualTo("section"));
        Assert.That(embeddedPanel.InlineStyle.Select(style => style.Key), Is.EqualTo(new[] { "width", "display" }));
        Assert.That(embeddedXaml.Description.Rules.Single(rule => rule.DiagnosticSelectorText == "#surface")
            .Declarations.Single(style => style.Key == "color").Value, Is.EqualTo(CompiledValue.From(new RgbaColor(0x12, 0x34, 0x56, 255))));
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
            Is.EqualTo(CompiledValue.From(new RgbaColor(0xa1, 0xb2, 0xc3, 255))));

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
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Panel x:Name='p'><Label x:Name='p'/></Panel></View>", "duplicate.xaml", "Duplicate x:Name 'p' within this instance.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Label x:Name='caption' Text='{Binding Value}'/></View>", "binding.xaml", "Markup extensions and bindings are unsupported in XAML attribute values.")]
    [TestCase("<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><UnknownControl x:Name='entry'/></View>", "visual.xaml", "The visual element is not supported.")]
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
