using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CompiledUiLoaderTests
{
    [TestCase("propertygrid", "{\"items\":[{\"key\":\"name\",\"name\":\"Name\",\"value\":\"Ada\",\"isReadOnly\":true}]}")]
    [TestCase("datagrid", "{\"columns\":[{\"header\":\"Name\",\"width\":120}],\"rows\":[[\"Ada\"]]}")]
    [TestCase("statusbar", "{\"panels\":[{\"text\":\"Ready\",\"width\":null}]}")]
    [TestCase("treeview", "{\"nodes\":[{\"key\":\"root\",\"text\":\"Root\",\"expanded\":true,\"children\":[{\"key\":\"child\",\"text\":\"Child\",\"expanded\":false,\"children\":[]}]}],\"selected\":\"child\"}")]
    [TestCase("listview", "{\"columns\":[{\"caption\":\"Name\",\"width\":120}],\"rows\":[[\"Ada\"]],\"selectedIndex\":null}")]
    [TestCase("barchart", "{\"maximum\":10,\"bars\":[{\"label\":\"A\",\"value\":3}]}")]
    [TestCase("richtextview", "{\"runs\":[{\"text\":\"Hello\",\"foreground\":null,\"fontSize\":null}]}")]
    public void Prepare_loads_compiled_models(string kind, string json)
    {
        using PreparedUi prepared = CompiledUiLoader.Prepare(WithModel(kind, json));
        UiElement loaded = prepared.Instance.Find<UiElement>("model")!;
        switch (kind)
        {
            case "propertygrid": Assert.That(((PropertyGrid)loaded).Items[0].Value, Is.EqualTo("Ada")); break;
            case "datagrid": Assert.That(((DataGrid)loaded).GetCellText(0, 0), Is.EqualTo("Ada")); break;
            case "statusbar": Assert.That(((StatusBar)loaded).Panels[0].Text, Is.EqualTo("Ready")); break;
            case "treeview": Assert.That(((TreeView)loaded).FindNode("child")!.Parent!.Key, Is.EqualTo("root")); break;
            case "listview": Assert.That(((ListView)loaded).Items[0].Cells[0], Is.EqualTo("Ada")); break;
            case "barchart": Assert.That(((BarChart)loaded).Bars[0].Value, Is.EqualTo(3)); break;
            case "richtextview": Assert.That(((RichTextView)loaded).Runs[0].Text, Is.EqualTo("Hello")); break;
        }
    }

    [TestCase("propertygrid", "{\"items\":[{\"key\":\"x\",\"name\":\"X\",\"value\":\"v\",\"isReadOnly\":true},{\"key\":\"x\",\"name\":\"Y\",\"value\":\"v\",\"isReadOnly\":false}]}")]
    [TestCase("datagrid", "{\"columns\":[{\"header\":\"A\",\"width\":1}],\"rows\":[[]]}")]
    [TestCase("statusbar", "{\"panels\":[{\"text\":\"A\",\"width\":null},{\"text\":\"B\",\"width\":null}]}")]
    [TestCase("treeview", "{\"nodes\":[],\"selectedKey\":null}")]
    [TestCase("listview", "{\"columns\":[],\"rows\":[],\"selectedIndex\":null}")]
    [TestCase("barchart", "{\"maximum\":0,\"bars\":[]}")]
    [TestCase("richtextview", "{\"runs\":[{\"text\":\"bad\\ntext\",\"foreground\":null,\"fontSize\":null}]}")]
    public void Prepare_rejects_invalid_compiled_models(string kind, string json)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(WithModel(kind, json)))!;
        Assert.That(error.Message, Does.Contain("model"));
    }

    [TestCase("nul", "NUL")]
    [TestCase("surrogate", "well-formed UTF-16")]
    public void Prepare_rejects_invalid_compiled_label_text_with_node_context(string invalidKind, string diagnostic)
    {
        string text = invalidKind switch
        {
            "nul" => "before\0after",
            "surrogate" => new string((char)0xD800, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(invalidKind))
        };
        Assert.That(text.Length, Is.EqualTo(invalidKind == "nul" ? 12 : 1));
        Assert.That(invalidKind == "nul" ? text[6] == (char)0 : text[0] == (char)0xD800, Is.True);
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("label", id: "bad-label", tag: "label", content: [CompiledContent.TextRun(text)])]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description))!;
        Assert.That(error.Message, Does.Contain("Compiled Label node 1 has invalid text"));
        Assert.That(error.Message, Does.Contain(diagnostic));
        Assert.That(error.InnerException, Is.TypeOf<ArgumentException>());
        Assert.That(((ArgumentException)error.InnerException!).ParamName, Is.EqualTo("compiled label text"));
    }

    [Test]
    public void Prepare_resolves_event_keys_and_keeps_handler_on_loaded_button()
    {
        int calls = 0;
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("button", id: "save", events: [new("Click", "save-handler")])]);
        using PreparedUi prepared = CompiledUiLoader.Prepare(description,
            new Dictionary<string, EventHandler> { ["save-handler"] = (_, _) => calls++ });
        prepared.Instance.Find<Button>("save")!.DispatchClick();
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void Prepare_each_time_creates_independent_runtime_tree()
    {
        var description = new CompiledUiDescription([new("element", content: [CompiledContent.Child(1)]), new("textbox", id: "input")]);
        using PreparedUi first = CompiledUiLoader.Prepare(description);
        using PreparedUi second = CompiledUiLoader.Prepare(description);
        Assert.That(second.Instance.Find<UiElement>("input"), Is.Not.SameAs(first.Instance.Find<UiElement>("input")));
        Assert.That(second.Instance, Is.Not.SameAs(first.Instance));
    }

    [Test]
    public void Prepare_rejects_missing_handler_key()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("button", events: [new("Click", "missing")])]);
        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description));
    }

    [Test]
    public void Prepare_rejects_hosted_only_file_picker_without_host_factory()
    {
        var description = new CompiledUiDescription([new("element", content: [CompiledContent.Child(1)]), new("filebrowser")]);
        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description));
    }

    private static CompiledUiDescription WithModel(string kind, string json) => new([
        new("element", content: [CompiledContent.Child(1)]),
        new(kind, id: "model", tag: kind == "statusbar" ? "footer" : "div",
            properties: [new("model", CompiledValue.From(json))])]);
}
