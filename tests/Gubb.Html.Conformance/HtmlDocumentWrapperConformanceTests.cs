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
    private const string LegacyFragment = """
        <div>
          <button id="action" onclick="activate">Go</button>
        </div>
        """;

    private const string DocumentWrapper = """
        <!doctype html>
        <html>
        <head><title>Equivalent</title></head>
        <body>
        <div>
          <button id="action" data-gubb-on-click="activate">Go</button>
        </div>
        </body>
        </html>
        """;

    [Test]
    public void Document_wrapper_and_data_click_compile_load_and_invoke_like_legacy_fragment()
    {
        CompiledUiDescription legacy = RoundTrip(HtmlUiCompiler.Compile(LegacyFragment, "legacy.html"));
        CompiledUiDescription wrapped = RoundTrip(HtmlUiCompiler.Compile(DocumentWrapper, "wrapped.html"));

        Assert.That(legacy.RootNodeIndex, Is.EqualTo(wrapped.RootNodeIndex));
        AssertEquivalentRoot(legacy.Nodes[legacy.RootNodeIndex], wrapped.Nodes[wrapped.RootNodeIndex]);

        CompiledNodeDefinition legacyButtonNode = legacy.Nodes.Single(node => node.Id == "action");
        CompiledNodeDefinition wrappedButtonNode = wrapped.Nodes.Single(node => node.Id == "action");
        Assert.That(legacyButtonNode.Kind, Is.EqualTo("button"));
        Assert.That(wrappedButtonNode.Kind, Is.EqualTo(legacyButtonNode.Kind));
        Assert.That(legacyButtonNode.Events, Is.EqualTo(new[] { new CompiledEventBinding("Click", "activate") }));
        Assert.That(wrappedButtonNode.Events, Is.EqualTo(legacyButtonNode.Events));

        AssertEventLocation(legacy, "legacy.html", 2, 32);
        AssertEventLocation(wrapped, "wrapped.html", 6, 43);

        int legacyClicks = LoadAndInvoke(legacy);
        int wrappedClicks = LoadAndInvoke(wrapped);
        Assert.That(legacyClicks, Is.EqualTo(1));
        Assert.That(wrappedClicks, Is.EqualTo(legacyClicks));
    }

    [Test]
    public void Declaring_both_click_spellings_reports_the_conflict_at_data_handler_value()
    {
        const string source = """
            <!doctype html>
            <html>
            <head></head>
            <body>
            <div>
              <button id="action" onclick="activate" data-gubb-on-click="activate">Go</button>
            </div>
            </body>
            </html>
            """;

        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "conflict.html"));
        Assert.That(error!.File, Is.EqualTo("conflict.html"));
        Assert.That(error.Line, Is.EqualTo(6));
        Assert.That(error.Column, Is.EqualTo(62));
        Assert.That(error.Message, Is.EqualTo("conflict.html(6,62): Declare either onclick or data-gubb-on-click, not both."));
    }

    [Test]
    public void Missing_required_div_root_reports_the_root_diagnostic_at_non_div_body_child()
    {
        const string source = """
            <!doctype html>
            <html>
            <head></head>
            <body>
            <button id="action" data-gubb-on-click="activate">Go</button>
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

    private static void AssertEquivalentRoot(CompiledNodeDefinition legacy, CompiledNodeDefinition wrapped)
    {
        Assert.That(legacy.Kind, Is.EqualTo(wrapped.Kind));
        Assert.That(legacy.Tag, Is.EqualTo(wrapped.Tag));
        Assert.That(legacy.Id, Is.EqualTo(wrapped.Id));
        Assert.That(legacy.Content.Count, Is.EqualTo(wrapped.Content.Count));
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
