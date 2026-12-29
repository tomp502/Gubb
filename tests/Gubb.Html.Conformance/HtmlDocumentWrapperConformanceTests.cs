using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class HtmlDocumentWrapperConformanceTests
{
    private const string Fragment = """
        <div>
          <button id="action" on-click="activate">Go</button>
        </div>
        """;

    private const string DocumentWrapper = """
        <!doctype html>
        <html>
        <head><title>Equivalent</title></head>
        <body>
        <div>
          <button id="action" on-click="activate">Go</button>
        </div>
        </body>
        </html>
        """;

    [Test]
    public void Document_wrapper_and_fragment_invoke_the_same_handler()
    {
        CompiledUiDescription fragment = RoundTrip(HtmlUiCompiler.Compile(Fragment, "fragment.html"));
        CompiledUiDescription wrapped = RoundTrip(HtmlUiCompiler.Compile(DocumentWrapper, "wrapped.html"));

        Assert.That(fragment.RootNodeIndex, Is.EqualTo(wrapped.RootNodeIndex));
        AssertEquivalentRoot(fragment.Nodes[fragment.RootNodeIndex], wrapped.Nodes[wrapped.RootNodeIndex]);

        CompiledNodeDefinition fragmentButtonNode = fragment.Nodes.Single(node => node.Id == "action");
        CompiledNodeDefinition wrappedButtonNode = wrapped.Nodes.Single(node => node.Id == "action");
        Assert.That(fragmentButtonNode.Kind, Is.EqualTo("button"));
        Assert.That(wrappedButtonNode.Kind, Is.EqualTo(fragmentButtonNode.Kind));
        Assert.That(fragmentButtonNode.Events, Is.EqualTo(new[] { new CompiledEventBinding("Click", "activate") }));
        Assert.That(wrappedButtonNode.Events, Is.EqualTo(fragmentButtonNode.Events));

        AssertEventLocation(fragment, "fragment.html", 2, 33);
        AssertEventLocation(wrapped, "wrapped.html", 6, 33);

        int fragmentClicks = LoadAndInvoke(fragment);
        int wrappedClicks = LoadAndInvoke(wrapped);
        Assert.That(fragmentClicks, Is.EqualTo(1));
        Assert.That(wrappedClicks, Is.EqualTo(fragmentClicks));
    }

    [Test]
    public void Retired_click_spelling_is_rejected_at_the_attribute()
    {
        const string source = """
            <!doctype html>
            <html>
            <head></head>
            <body>
            <div>
              <button id="action" onclick="activate" on-click="activate">Go</button>
            </div>
            </body>
            </html>
            """;

        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "conflict.html"));
        Assert.That(error!.File, Is.EqualTo("conflict.html"));
        Assert.That(error.Line, Is.EqualTo(6));
        Assert.That(error.Column, Is.EqualTo(23));
        Assert.That(error.Message, Does.Contain("Unsupported attribute 'onclick'"));
    }

    [Test]
    public void Description_metadata_and_image_alt_are_accepted_and_alt_survives_compiled_round_trip()
    {
        string source = $"""
            <!doctype html>
            <html>
            <head>
              <meta charset="utf-8">
              <meta name="description" content="Search description">
              <meta name="viewport" content="width=device-width,initial-scale=1">
            </head>
            <body><div>
              <img id="picture" src="data:image/png;base64,{RetainedPickerAndLayoutConformanceTests.OnePixelPng}" alt="A &amp; B">
              <img id="decoration" src="data:image/png;base64,{RetainedPickerAndLayoutConformanceTests.OnePixelPng}" alt="">
            </div></body>
            </html>
            """;

        CompiledUiDescription description = RoundTrip(HtmlUiCompiler.Compile(source, "description.html"));
        var alternatives = description.Nodes.Where(node => node.Kind == "image")
            .Select(node => node.Properties.Single(property => property.Key == "alt").Value.Value);

        Assert.That(alternatives, Is.EqualTo(new[] { "A & B", "" }));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        Assert.That(prepared.Instance.Find<Image>("picture")!.Source, Is.Not.Null);
    }

    [TestCase("<meta name=\"description\" content=\"one\"><meta name=\"description\" content=\"two\">", "at most one description")]
    [TestCase("<meta name=\"keywords\" content=\"one\">", "Only viewport and description")]
    [TestCase("<meta name=\"description\" content=\"one\" charset=\"utf-8\">", "charset")]
    public void Document_wrapper_rejects_duplicate_or_unrelated_description_metadata(string metadata, string diagnostic)
    {
        string source = $"<!doctype html><html><head>{metadata}</head><body><div></div></body></html>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "metadata.html"))!;

        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void Text_decoration_none_clears_idle_and_pressed_link_underlines()
    {
        const string source = """
            <style>a { text-decoration: none; }</style>
            <div><a href="https://example.test/">Example</a></div>
            """;
        CompiledUiDescription description = RoundTrip(HtmlUiCompiler.Compile(source));
        var rules = description.Rules.Single().Declarations;
        Assert.That(rules.Select(rule => (rule.Key, rule.Value.Value)), Is.EquivalentTo(new[]
        {
            ("-gubb-link-label-idle-underline-thickness", (object)0d),
            ("-gubb-link-label-pressed-underline-thickness", (object)0d)
        }));
    }

    [Test]
    public void Unsupported_text_decoration_still_reports_a_diagnostic()
    {
        const string source = """
            <style>a { text-decoration: underline; }</style>
            <div><a href="https://example.test/">Example</a></div>
            """;
        Assert.That(() => HtmlUiCompiler.Compile(source), Throws.TypeOf<HtmlCompilationException>());
    }

    [Test]
    public void Anchors_and_stock_link_labels_keep_their_tags_and_click_destinations()
    {
        const string source = """
            <div>
              <a href="#target">Jump</a>
              <a href="https://example.test/docs">Docs</a>
              <gubb-link-label id="help" on-click="show.help">Help</gubb-link-label>
              <label id="target">Target</label>
            </div>
            """;
        CompiledUiDescription description = RoundTrip(HtmlUiCompiler.Compile(source));
        var keys = description.Nodes.Where(node => node.Kind == "linklabel")
            .Select(node => node.Events.Single().HandlerKey);
        Assert.That(keys, Is.EqualTo(new[] { "#target", "https://example.test/docs", "show.help" }));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description,
            keys.ToDictionary(key => key, _ => new EventHandler((_, _) => Assert.Fail("Unexpected activation"))));
        var links = prepared.Instance.Children.OfType<LinkLabel>().Select(link => (link.Tag, link.Text));
        Assert.That(links, Is.EqualTo(new[] { ("a", "Jump"), ("a", "Docs"), ("gubb-link-label", "Help") }));
    }

    [TestCase("<a href=\"#private\">Private</a><div gubb-instance=\"true\"><div id=\"private\"></div></div>")]
    [TestCase("<a>Missing href</a>")]
    [TestCase("<a href=\"javascript:alert(1)\">Script</a>")]
    [TestCase("<a href=\"mailto:test@example.test\">Mail</a>")]
    [TestCase("<a href=\"#missing\">Unknown id</a>")]
    [TestCase("<a href=\"#target\"><span>Child</span></a>")]
    public void Anchors_reject_missing_or_unsupported_href_values_and_child_markup(string anchor)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile($"<div>{anchor}<label id=\"target\">Target</label></div>"))!;
        Assert.That(error.Message, Does.Contain("href").Or.Contain("decoded text only").Or.Contain("Anchor target"));
    }

    [Test]
    public void Missing_required_div_root_reports_the_root_diagnostic_at_non_div_body_child()
    {
        const string source = """
            <!doctype html>
            <html>
            <head></head>
            <body>
            <button id="action" on-click="activate">Go</button>
            </body>
            </html>
            """;

        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "root.html"));
        Assert.That(error!.File, Is.EqualTo("root.html"));
        Assert.That(error.Line, Is.EqualTo(5));
        Assert.That(error.Column, Is.EqualTo(1));
        Assert.That(error.Message, Is.EqualTo("root.html(5,1): The root element must be div."));
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }

    private static void AssertEquivalentRoot(CompiledNodeDefinition fragment, CompiledNodeDefinition wrapped)
    {
        Assert.That(fragment.Kind, Is.EqualTo(wrapped.Kind));
        Assert.That(fragment.Tag, Is.EqualTo(wrapped.Tag));
        Assert.That(fragment.Id, Is.EqualTo(wrapped.Id));
        Assert.That(fragment.Content.Count, Is.EqualTo(wrapped.Content.Count));
    }

    private static void AssertEventLocation(CompiledUiDescription description, string file, int line, int column)
    {
        CompiledSourceLocation location = description.SourceMap!.Locations.Single(item =>
            item.Kind == CompiledSourceRecordKind.EventBinding && item.OwnerIndex ==
                description.Nodes.Select((node, index) => (node, index)).Single(pair => pair.node.Id == "action").index);
        Assert.That((location.File, location.Line, location.Column), Is.EqualTo((file, line, column)));
    }

    private static int LoadAndInvoke(CompiledUiDescription description)
    {
        int clicks = 0;
        EventHandler handler = (_, _) => clicks++;
        using var prepared = CompiledUiLoader.Prepare(description,
            new Dictionary<string, EventHandler>(StringComparer.Ordinal) { ["activate"] = handler });
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        Button button = prepared.Instance.Find<Button>("action")!;
        Assert.That(button, Is.Not.Null);
        Assert.That(button.Id, Is.EqualTo("action"));

        // DispatchClick is the control's normal click event path; loading above binds the supplied C# handler.
        typeof(Button).GetMethod("DispatchClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(button, null);
        return clicks;
    }
}
