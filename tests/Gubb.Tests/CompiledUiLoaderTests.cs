using Gubb.Compilation;
using Gubb.Contracts;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CompiledUiLoaderTests
{
    [TestCase("propertygrid", "{\"items\":[{\"key\":\"name\",\"name\":\"Name\",\"value\":\"Ada\",\"isReadOnly\":true}]}")]
    [TestCase("datagrid", "{\"columns\":[{\"header\":\"Name\",\"width\":120},{\"header\":\"Enabled\",\"width\":80,\"editor\":\"checkbox\"},{\"header\":\"Status\",\"width\":120,\"editor\":\"fixed-choice\",\"choices\":[\"Ready\",\"Draft\"]}],\"rows\":[[\"Ada\",\"true\",\"Ready\"],[\"Grace\",\"false\",\"Draft\"]]}")]
    [TestCase("statusbar", "{\"panels\":[{\"text\":\"Ready\",\"width\":null}]}")]
    [TestCase("treeview", "{\"nodes\":[{\"key\":\"root\",\"text\":\"Root\",\"expanded\":true,\"children\":[{\"key\":\"child\",\"text\":\"Child\",\"expanded\":false,\"children\":[]}]}],\"selected\":\"child\"}")]
    [TestCase("listview", "{\"columns\":[{\"caption\":\"Name\",\"width\":120}],\"rows\":[[\"Ada\"]],\"selectedIndex\":null}")]
    [TestCase("barchart", "{\"maximum\":10,\"bars\":[{\"label\":\"Zero\",\"value\":0},{\"label\":\"Full\",\"value\":10}]}")]
    [TestCase("richtextview", "{\"runs\":[{\"text\":\"Hello\",\"foreground\":null,\"fontSize\":null}]}")]
    public void Prepare_loads_compiled_models(string kind, string json)
    {
        using PreparedUi prepared = CompiledUiLoader.Prepare(WithModel(kind, json));
        UiElement loaded = prepared.Instance.Find<UiElement>("model")!;
        switch (kind)
        {
            case "propertygrid": Assert.That(((PropertyGrid)loaded).Items[0].Value, Is.EqualTo("Ada")); break;
            case "datagrid":
                Assert.That(((DataGrid)loaded).GetCellText(0, 0), Is.EqualTo("Ada"));
                Assert.That(((DataGrid)loaded).GetCellText(1, 0), Is.EqualTo("Grace"));
                Assert.That(((DataGrid)loaded).GetCellText(0, 1), Is.EqualTo("true"));
                Assert.That(((DataGrid)loaded).GetCellText(1, 2), Is.EqualTo("Draft"));
                break;
            case "statusbar": Assert.That(((StatusBar)loaded).Panels[0].Text, Is.EqualTo("Ready")); break;
            case "treeview": Assert.That(((TreeView)loaded).FindNode("child")!.Parent!.Key, Is.EqualTo("root")); break;
            case "listview": Assert.That(((ListView)loaded).Items[0].Cells[0], Is.EqualTo("Ada")); break;
            case "barchart": Assert.That(((BarChart)loaded).Bars.Select(bar => (bar.Label, bar.Value)), Is.EqualTo(new[] { ("Zero", 0d), ("Full", 10d) })); break;
            case "richtextview": Assert.That(((RichTextView)loaded).Runs[0].Text, Is.EqualTo("Hello")); break;
        }
    }

    [Test]
    public void Prepare_compares_compiled_data_grid_choice_metadata_by_value()
    {
        const string model = "{\"columns\":[{\"header\":\"Status\",\"width\":120,\"editor\":\"fixed-choice\",\"choices\":[\"Ready\",\"Draft\"]}],\"rows\":[[\"Draft\"]]}";
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<EquivalentChoiceDataGrid>("datagrid",
                construction => new EquivalentChoiceDataGrid(construction));

        using PreparedUi prepared = CompiledUiLoader.Prepare(WithModel("datagrid", model), registry: registry);

        DataGrid grid = prepared.Instance.Find<DataGrid>("model")!;
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Draft"));
        Assert.That(grid.SelectedCell, Is.Null);
    }

    [Test]
    public void Prepare_rejects_a_factory_with_different_fixed_choice_values()
    {
        const string model = "{\"columns\":[{\"header\":\"Status\",\"width\":120,\"editor\":\"fixed-choice\",\"choices\":[\"New\",\"Draft\"]}],\"rows\":[[\"New\"]]}";
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<MismatchedChoiceDataGrid>("datagrid",
                construction => new MismatchedChoiceDataGrid(construction));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => CompiledUiLoader.Prepare(WithModel("datagrid", model), registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The DataGrid factory must supply the complete compiled tuple."));
    }

    [Test]
    public void Prepare_preserves_the_compiled_listview_row_order_and_selected_second_row()
    {
        const string model = "{\"columns\":[{\"caption\":\"Name\",\"width\":120}],\"rows\":[[\"Draft\"],[\"Second Report\"]],\"selectedIndex\":1}";
        using PreparedUi prepared = CompiledUiLoader.Prepare(WithModel("listview", model));

        ListView view = prepared.Instance.Find<ListView>("model")!;
        Assert.That(view.Items.Select(item => item.Cells[0]), Is.EqualTo(new[] { "Draft", "Second Report" }));
        Assert.That(view.SelectedItem, Is.SameAs(view.Items[1]));
    }

    [Test]
    public void Prepare_applies_a_registered_listview_model_setter_once()
    {
        int setterCalls = 0;
        var registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiElement())
            .RegisterKind("listview", static () =>
            {
                var view = new ListView([new ListViewColumn("Name", 120)]);
                var first = new ListViewItem(["Draft"]);
                var second = new ListViewItem(["Second Report"]);
                view.AddItem(first);
                view.AddItem(second);
                view.SelectedItem = second;
                return view;
            })
            .RegisterProperty("listview", "model", CompiledValueKind.String, (_, _) => setterCalls++);
        const string model = "{\"columns\":[{\"caption\":\"Name\",\"width\":120}],\"rows\":[[\"Draft\"],[\"Second Report\"]],\"selectedIndex\":1}";

        using PreparedUi prepared = CompiledUiLoader.Prepare(WithModel("listview", model), registry: registry);

        Assert.That(prepared.Instance.Find<ListView>("model")!.SelectedItem!.Cells[0], Is.EqualTo("Second Report"));
        Assert.That(setterCalls, Is.EqualTo(1));
    }

    [Test]
    public void Prepare_applies_a_registered_timepicker_selected_time_once()
    {
        TimeOnly selectedTime = new(13, 14, 15);
        int setterCalls = 0;
        TimePicker? factoryPicker = null;
        var registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiElement())
            .RegisterKind("timepicker", () => factoryPicker = new TimePicker(selectedTime))
            .RegisterProperty("timepicker", "selected-time", CompiledValueKind.String,
                (element, value) =>
                {
                    Assert.That(element, Is.SameAs(factoryPicker));
                    Assert.That(value.Value, Is.EqualTo("13:14:15"));
                    setterCalls++;
                    ((TimePicker)element).SelectedTime = selectedTime;
                });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("timepicker", id: "custom-picker", tag: "div", properties:
                [new CompiledPropertyValue("selected-time", CompiledValue.From("13:14:15"))])
        ]);
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description, registry);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream, registry);

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded, registry: registry);

        TimePicker picker = prepared.Instance.Find<TimePicker>("custom-picker")!;
        Assert.That(picker.SelectedTime, Is.EqualTo(selectedTime));
        Assert.That(picker, Is.SameAs(factoryPicker));
        Assert.That(setterCalls, Is.EqualTo(1));
    }

    [Test]
    public void Prepare_checks_the_input_size_without_requiring_a_larger_canonical_copy()
    {
        string text = new('界', 175_000);
        string model = "{\"runs\":[{\"text\":\"" + text + "\",\"foreground\":null,\"fontSize\":null}]}";
        string canonical = System.Text.Json.JsonSerializer.Serialize(new
        {
            runs = new[] { new { text, foreground = (string?)null, fontSize = (double?)null } }
        });
        Assert.That(System.Text.Encoding.UTF8.GetByteCount(model), Is.LessThan(1024 * 1024));
        Assert.That(System.Text.Encoding.UTF8.GetByteCount(canonical), Is.GreaterThan(1024 * 1024));

        using PreparedUi prepared = CompiledUiLoader.Prepare(WithModel("richtextview", model));

        Assert.That(prepared.Instance.Find<RichTextView>("model")!.Runs.Single().Text, Is.EqualTo(text));
    }

    [Test]
    public void Prepare_rejects_a_model_that_exceeds_the_input_byte_limit()
    {
        string model = "{\"runs\":[{\"text\":\"" + new string('界', 350_000) +
            "\",\"foreground\":null,\"fontSize\":null}]}";

        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(WithModel("richtextview", model)));
    }

    [Test]
    public void Prepare_applies_bar_values_to_a_derived_chart()
    {
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedBarChart>("barchart", construction => new DerivedBarChart(construction));
        const string model = "{\"maximum\":10,\"bars\":[{\"label\":\"Zero\",\"value\":0},{\"label\":\"Full\",\"value\":10}]}";

        using PreparedUi prepared = CompiledUiLoader.Prepare(WithModel("barchart", model), registry: registry);

        BarChart chart = prepared.Instance.Find<DerivedBarChart>("model")!;
        Assert.That(chart.Maximum, Is.EqualTo(10));
        Assert.That(chart.Bars.Select(bar => (bar.Label, bar.Value)), Is.EqualTo(new[] { ("Zero", 0d), ("Full", 10d) }));
    }

    [Test]
    public void Prepare_rejects_and_disposes_a_derived_chart_with_the_wrong_scale()
    {
        WrongScaleBarChart? chart = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<WrongScaleBarChart>("barchart", _ => chart = new WrongScaleBarChart());
        const string model = "{\"maximum\":10,\"bars\":[{\"label\":\"Low\",\"value\":3}]}";

        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(WithModel("barchart", model), registry: registry));

        Assert.That(chart, Is.Not.Null);
        Assert.That(chart!.IsDisposed, Is.True);
    }

    [Test]
    public void Prepare_replaces_an_owned_toggle_caption_once_and_keeps_its_checked_state()
    {
        FactoryToggleButton? toggle = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<FactoryToggleButton>("togglebutton", _ => toggle = new FactoryToggleButton("Toggle"));
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("togglebutton", id: "pin", tag: "button", content: [CompiledContent.TextRun("Pin")],
                properties: [new("is-checked", CompiledValue.From(true))])
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);

        ToggleButton loaded = prepared.Instance.Find<ToggleButton>("pin")!;
        Assert.That(loaded, Is.SameAs(toggle));
        Assert.That(loaded.Caption, Is.EqualTo("Pin"));
        Assert.That(loaded.IsChecked, Is.True);
        Assert.That(loaded.Children, Has.Count.EqualTo(1));
        Assert.That(loaded.Children[0], Is.TypeOf<UiText>());
    }

    [Test]
    public void Prepare_preserves_factory_toggle_choices_and_local_style_when_omitted()
    {
        ConfiguredToggleButton? toggle = null;
        int checkedChanges = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<ConfiguredToggleButton>("togglebutton", _ =>
            {
                toggle = new ConfiguredToggleButton();
                toggle.CheckedChanged += (_, _) => checkedChanges++;
                return toggle;
            });
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("togglebutton", id: "mode", tag: "button", content: [CompiledContent.TextRun("Mode")])
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);

        ToggleButton loaded = prepared.Instance.Find<ToggleButton>("mode")!;
        Assert.That(loaded, Is.SameAs(toggle));
        Assert.That(loaded.Caption, Is.EqualTo("Mode"));
        Assert.That(loaded.IsChecked, Is.True);
        Assert.That(loaded.IsEnabled, Is.False);
        Assert.That(loaded.IsTabStop, Is.False);
        Assert.That(loaded.LocalStyle.TryGet(StyleProperties.BorderRadius, out double radius), Is.True);
        Assert.That(radius, Is.EqualTo(4d));
        Assert.That(checkedChanges, Is.Zero);
    }

    [Test]
    public void Prepare_applies_explicit_toggle_choices_over_factory_values()
    {
        ConfiguredToggleButton? toggle = null;
        var changedStates = new List<bool>();
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<ConfiguredToggleButton>("togglebutton", _ =>
            {
                toggle = new ConfiguredToggleButton();
                toggle.CheckedChanged += (_, args) => changedStates.Add(args.IsChecked);
                return toggle;
            });
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("togglebutton", id: "mode", tag: "button", content: [CompiledContent.TextRun("Mode")], properties:
            [
                new("is-checked", CompiledValue.From(false)),
                new("is-enabled", CompiledValue.From(true)),
                new("is-tab-stop", CompiledValue.From(true))
            ])
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);

        ToggleButton loaded = prepared.Instance.Find<ToggleButton>("mode")!;
        Assert.That(loaded, Is.SameAs(toggle));
        Assert.That(loaded.IsChecked, Is.False);
        Assert.That(loaded.IsEnabled, Is.True);
        Assert.That(loaded.IsTabStop, Is.True);
        Assert.That(changedStates, Is.EqualTo(new[] { false }));
        Assert.That(loaded.LocalStyle.TryGet(StyleProperties.BorderRadius, out double radius), Is.True);
        Assert.That(radius, Is.EqualTo(4d));
    }

    [Test]
    public void Prepare_leaves_an_empty_toggle_caption_without_a_text_child()
    {
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<FactoryToggleButton>("togglebutton", _ => new FactoryToggleButton("Toggle"));
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("togglebutton", id: "empty", tag: "button", content: [CompiledContent.TextRun(string.Empty)],
                properties: [new("is-checked", CompiledValue.From(true))])
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);

        ToggleButton loaded = prepared.Instance.Find<ToggleButton>("empty")!;
        Assert.That(loaded.Caption, Is.Empty);
        Assert.That(loaded.IsChecked, Is.True);
        Assert.That(loaded.Children, Is.Empty);
    }

    [Test]
    public void Prepare_rejects_and_disposes_a_composite_toggle_factory_result()
    {
        CompositeToggleButton? toggle = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<CompositeToggleButton>("togglebutton", _ => toggle = new CompositeToggleButton());
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("togglebutton", id: "invalid", tag: "button", content: [CompiledContent.TextRun("Pin")])
        ]);

        Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(description, registry: registry));

        Assert.That(toggle, Is.Not.Null);
        Assert.That(toggle!.IsDisposed, Is.True);
    }

    [Test]
    public void Prepare_sets_a_stock_button_caption_once_and_keeps_factory_caption_when_absent()
    {
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<Button>("button", _ => new Button("Factory caption"));
        var authored = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("button", id: "save", content:
                [CompiledContent.TextRun("Save"), CompiledContent.TextRun(" "), CompiledContent.TextRun("draft")])
        ]);
        var omitted = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("button", id: "factory", content: [])
        ]);
        var empty = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("button", id: "empty", content: [CompiledContent.TextRun(string.Empty)])
        ]);

        using PreparedUi stockUi = CompiledUiLoader.Prepare(authored);
        using PreparedUi blankUi = CompiledUiLoader.Prepare(omitted);
        Button stock = stockUi.Instance.Find<Button>("save")!;
        Assert.That(stock.Caption, Is.EqualTo("Save draft"));
        Assert.That(stock.Children, Has.Count.EqualTo(1));
        Assert.That(blankUi.Instance.Find<Button>("factory")!.Caption, Is.Empty);

        using PreparedUi authoredUi = CompiledUiLoader.Prepare(authored, registry: registry);
        using PreparedUi omittedUi = CompiledUiLoader.Prepare(omitted, registry: registry);
        using PreparedUi emptyUi = CompiledUiLoader.Prepare(empty, registry: registry);

        Button save = authoredUi.Instance.Find<Button>("save")!;
        Button factoryDefault = omittedUi.Instance.Find<Button>("factory")!;
        Button emptyCaption = emptyUi.Instance.Find<Button>("empty")!;
        Assert.That(save.Caption, Is.EqualTo("Save draft"));
        Assert.That(save.Children, Has.Count.EqualTo(1));
        Assert.That(save.Children[0], Is.TypeOf<UiText>());
        Assert.That(factoryDefault.Caption, Is.EqualTo("Factory caption"));
        Assert.That(emptyCaption.Caption, Is.Empty);
        Assert.That(emptyCaption.Children, Is.Empty);
    }

    [Test]
    public void Prepare_rejects_an_incompatible_button_child_before_replacing_it_with_caption_text()
    {
        CompositeCaptionButton? button = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<CompositeCaptionButton>("button", _ => button = new CompositeCaptionButton());
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("button", content: [CompiledContent.TextRun("Save")])
        ]);

        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));

        Assert.That(button, Is.Not.Null);
        Assert.That(button!.IsDisposed, Is.True);
        Assert.That(button.PrivateChild.IsDisposed, Is.True);
    }

    [Test]
    public void Prepare_keeps_independently_registered_button_content_rules()
    {
        var registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiInstance())
            .RegisterKind("button", static () => new Button("Factory"));
        Assert.Throws<ArgumentException>(() => registry.UseControlFactory<Label>("button", _ => new Label()));

        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("button", id: "custom", content: [CompiledContent.TextRun(" caption")])
        ]);

        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);

        Button button = prepared.Instance.Find<Button>("custom")!;
        Assert.That(button.Caption, Is.EqualTo("Factory caption"));
        Assert.That(button.Children, Has.Count.EqualTo(2));
    }

    [Test]
    public void Prepare_does_not_dispose_toggle_text_adopted_during_a_checked_callback()
    {
        var externalOwner = new UiElement();
        AdoptingToggleButton? toggle = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<AdoptingToggleButton>("togglebutton", _ => toggle = new AdoptingToggleButton(externalOwner));
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("togglebutton", id: "pin", tag: "button", content: [CompiledContent.TextRun("Pin")],
                properties: [new("is-checked", CompiledValue.From(true))])
        ]);

        try
        {
            Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));

            Assert.That(toggle, Is.Not.Null);
            Assert.That(toggle!.IsDisposed, Is.True);
            Assert.That(toggle.TextNode.IsDisposed, Is.False);
            Assert.That(toggle.TextNode.Parent, Is.SameAs(externalOwner));
        }
        finally
        {
            externalOwner.Dispose();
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

    private sealed class DerivedBarChart(CompiledControlConstruction construction) : BarChart(construction) { }
    private sealed class EquivalentChoiceDataGrid : DataGrid
    {
        internal EquivalentChoiceDataGrid(CompiledControlConstruction construction)
            : base(Columns(construction), Rows(construction)) { }

        private static DataGridColumn[] Columns(CompiledControlConstruction construction)
        {
            DataGridCompiledModel model = construction.GetData<DataGridCompiledModel>();
            return model.Columns.Select(column => column.EditorKind == DataGridColumnEditorKind.FixedChoice
                ? DataGridColumn.FixedChoice(column.Header, column.Width, column.Choices.ToArray())
                : column.EditorKind == DataGridColumnEditorKind.CheckBox
                    ? DataGridColumn.CheckBox(column.Header, column.Width)
                    : new DataGridColumn(column.Header, column.Width)).ToArray();
        }

        private static IReadOnlyList<string>[] Rows(CompiledControlConstruction construction) =>
            construction.GetData<DataGridCompiledModel>().Rows;
    }
    private sealed class MismatchedChoiceDataGrid(CompiledControlConstruction construction)
        : DataGrid([DataGridColumn.FixedChoice("Status", 120, ["New", "Sent"])],
            construction.GetData<DataGridCompiledModel>().Rows.Select(row => (IReadOnlyList<string>)row)) { }
    private sealed class WrongScaleBarChart : BarChart
    {
        internal WrongScaleBarChart() : base(5) { }
    }
    private sealed class FactoryToggleButton(string caption) : ToggleButton(caption) { }
    private sealed class ConfiguredToggleButton : ToggleButton
    {
        internal ConfiguredToggleButton() : base("Before")
        {
            IsChecked = true;
            IsEnabled = false;
            IsTabStop = false;
            LocalStyle.Set(StyleProperties.BorderRadius, 4d);
        }
    }
    private sealed class CompositeToggleButton : ToggleButton
    {
        internal CompositeToggleButton() : base(string.Empty)
        {
            AddChild(new UiText("First"));
            AddChild(new UiText("Second"));
        }
    }
    private sealed class CompositeCaptionButton : Button
    {
        internal UiElement PrivateChild { get; } = new Label { Text = "Private" };

        internal CompositeCaptionButton() : base("Factory") => AddChild(PrivateChild);
    }
    private sealed class AdoptingToggleButton : ToggleButton
    {
        private readonly UiElement _externalOwner;
        internal UiText TextNode { get; }

        internal AdoptingToggleButton(UiElement externalOwner) : base("Toggle")
        {
            _externalOwner = externalOwner;
            TextNode = Children.OfType<UiText>().Single();
        }

        protected override void OnCheckedChanged(ToggleButtonCheckedChangedEventArgs args)
        {
            base.OnCheckedChanged(args);
            if (!args.IsChecked) return;
            RemoveChild(TextNode);
            _externalOwner.AddChild(TextNode);
        }
    }
}
