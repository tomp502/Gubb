using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CompiledAuthoringContractTests
{
    [Test]
    public void Bound_data_grid_authoring_preserves_optional_column_positions_and_emits_compiled_model()
    {
        const string json =
            "{\"columns\":[{\"header\":\"Name\",\"width\":80},{\"header\":\"Price\",\"width\":90,\"binding\":\"TradePrice\"}],\"rows\":[]}";

        (DataGridCompiledModel model, string?[] bindings) = DataGridCompiledModel.ParseBoundAuthoring(json);

        Assert.That(bindings, Is.EqualTo(new string?[] { null, "TradePrice" }));
        Assert.That(model.Columns.Select(column => (column.Header, column.Width)),
            Is.EqualTo(new[] { ("Name", 80d), ("Price", 90d) }));
        Assert.That(model.ToCanonicalJson(), Is.EqualTo(
            "{\"columns\":[{\"header\":\"Name\",\"width\":80},{\"header\":\"Price\",\"width\":90}],\"rows\":[]}"));
        Assert.That(() => DataGridCompiledModel.Parse(json), Throws.TypeOf<InvalidDataException>());

        DataGridCompiledModel compiled = DataGridCompiledModel.Parse(
            "{\"columns\":[{\"header\":\"Name\",\"width\":80}],\"rows\":[[\"Ada\"]]}");
        Assert.That(compiled.Rows, Is.EqualTo(new[] { new[] { "Ada" } }));
    }

    [TestCase("{\"columns\":[{\"header\":\"Price\",\"width\":90,\"binding\":1}],\"rows\":[]}")]
    [TestCase("{\"columns\":[{\"header\":\"Price\",\"width\":90,\"binding\":\"A\",\"binding\":\"B\"}],\"rows\":[]}")]
    [TestCase("{\"columns\":[{\"header\":\"Price\",\"width\":90,\"other\":true}],\"rows\":[]}")]
    [TestCase("{\"columns\":[{\"header\":\"Price\",\"width\":90}],\"rows\":[[\"value\"]]}")]
    public void Bound_data_grid_authoring_rejects_invalid_binding_shapes_and_rows(string json)
    {
        Assert.That(() => DataGridCompiledModel.ParseBoundAuthoring(json), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void Radio_group_round_trip_loads_initial_choice_and_group_exclusivity()
    {
        CompiledUiDescription decoded = RoundTrip(WithChildren(
            new("radiobutton", id: "first", tag: "input", properties: Radio("options", false)),
            new("radiobutton", id: "second", tag: "input", properties: Radio("options", true))));
        using var owner = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForRoot(owner, decoded);
        RadioButton first = prepared.Instance.Find<RadioButton>("first")!;
        RadioButton second = prepared.Instance.Find<RadioButton>("second")!;
        Assert.That(first.Group, Is.SameAs(second.Group));
        Assert.That(second.IsChecked, Is.True);
        first.Group.SelectedButton = first;
        Assert.That(first.IsChecked, Is.True);
        Assert.That(second.IsChecked, Is.False);
    }

    [Test]
    public void Radio_buttons_require_an_owner_root()
    {
        CompiledUiDescription decoded = RoundTrip(WithChildren(
            new CompiledNodeDefinition("radiobutton", id: "choice", tag: "input", properties: Radio("pick", true))));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.Prepare(decoded))!;
        Assert.That(error.Message, Is.EqualTo("Compiled RadioButtons require PrepareForRoot so their selection groups have an owner."));
    }

    [Test]
    public void Calculated_lengths_and_aspect_ratio_keep_their_values_in_the_compiled_form()
    {
        LayoutLength width = LayoutLength.Clamp(LayoutLength.Pixels(240), LayoutLength.Percentage(30), LayoutLength.Pixels(480));
        var child = new CompiledNodeDefinition("label", inlineStyle:
        [
            new("width", StyleKeyword.Value, CompiledValue.From(width)),
            new("aspect-ratio", StyleKeyword.Value, CompiledValue.From("1.7777777777777777"))
        ]);

        CompiledUiDescription decoded = RoundTrip(WithChildren(child));
        Assert.That(decoded.Nodes[1].InlineStyle[0].Value.Value, Is.EqualTo(width));
        Assert.That(decoded.Nodes[1].InlineStyle[1].Value.Value, Is.EqualTo("1.7777777777777777"));
    }

    [Test]
    public void Radio_group_key_is_a_required_string_contract()
    {
        CompiledUiDescription malformed = WithChildren(new CompiledNodeDefinition("radiobutton", id: "choice", tag: "input"));
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(malformed))!;
        Assert.That(error.Message, Is.EqualTo("A compiled RadioButton requires group-key."));
    }

    [Test]
    public void Radio_group_key_rejects_blank_values()
    {
        CompiledUiDescription malformed = WithChildren(new CompiledNodeDefinition("radiobutton", id: "choice", tag: "input",
            properties: Radio(" ", false)));
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(malformed))!;
        Assert.That(error.Message, Is.EqualTo("Invalid value for property 'group-key'."));
    }

    [Test]
    public void Numeric_up_down_round_trip_preserves_decimal_range_and_value_changed_binding()
    {
        CompiledUiDescription decoded = RoundTrip(WithChildren(NumericNode()));
        int calls = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded,
            new Dictionary<string, EventHandler> { ["value-handler"] = (_, _) => calls++ });
        NumericUpDown control = prepared.Instance.Find<NumericUpDown>("quantity")!;
        Assert.That((control.Minimum, control.Maximum, control.Increment, control.Value),
            Is.EqualTo((1m, 20m, 0.5m, 4.5m)));
        control.Value = 5m;
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void Numeric_up_down_applies_compiled_range_before_exposing_value_and_step()
    {
        CompiledPropertyValue[] properties = NumericProperties().Select(property => property.Key switch
        {
            "minimum" => new CompiledPropertyValue("minimum", CompiledValue.FromDecimal(200m)),
            "maximum" => new CompiledPropertyValue("maximum", CompiledValue.FromDecimal(300m)),
            "increment" => new CompiledPropertyValue("increment", CompiledValue.FromDecimal(0.25m)),
            "value" => new CompiledPropertyValue("value", CompiledValue.FromDecimal(250.5m)),
            _ => property
        }).ToArray();
        CompiledUiDescription decoded = RoundTrip(WithChildren(
            new CompiledNodeDefinition("numericupdown", id: "quantity", tag: "div", properties: properties)));

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        NumericUpDown control = prepared.Instance.Find<NumericUpDown>("quantity")!;
        Assert.That((control.Minimum, control.Maximum, control.Value), Is.EqualTo((200m, 300m, 250.5m)));
        Assert.That(control.HandleNumericKey(NumericKey.Up), Is.True);
        Assert.That(control.Value, Is.EqualTo(250.75m));
    }

    [TestCase("minimum", 10, "A compiled NumericUpDown tuple must have ordered bounds, an in-range value, and a positive increment.")]
    [TestCase("increment", 0, "A compiled NumericUpDown tuple must have ordered bounds, an in-range value, and a positive increment.")]
    public void Numeric_up_down_rejects_one_invalid_decimal(string changed, decimal replacement, string reason)
    {
        var properties = NumericProperties().Select(property => property.Key == changed
            ? new CompiledPropertyValue(property.Key, CompiledValue.FromDecimal(replacement)) : property).ToArray();
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(WithChildren(
            new CompiledNodeDefinition("numericupdown", id: "quantity", tag: "div", properties: properties))))!;
        Assert.That(error.Message, Is.EqualTo(reason));
    }

    [Test]
    [TestCase("missing")]
    [TestCase("null")]
    [TestCase("wrong-case")]
    public void Numeric_up_down_requires_every_symbolic_event_handler(string mapState)
    {
        CompiledUiDescription decoded = RoundTrip(WithChildren(NumericNode()));
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal);
        if (mapState == "null") handlers["value-handler"] = null!;
        if (mapState == "wrong-case") handlers["Value-Handler"] = static (_, _) => { };
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(decoded, handlers))!;
        Assert.That(error.Message, Is.EqualTo("Required event handler 'value-handler' was not supplied."));
    }

    [Test]
    public void Numeric_up_down_ignores_unused_invalid_and_null_handler_entries()
    {
        CompiledUiDescription decoded = RoundTrip(WithChildren(NumericNode()));
        int calls = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["value-handler"] = (_, _) => calls++,
            ["bad\rkey"] = null!,
            ["unused"] = null!
        });

        prepared.Instance.Find<NumericUpDown>("quantity")!.Value = 5m;

        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void Multiple_authored_events_can_reuse_one_handler_entry()
    {
        CompiledUiDescription decoded = RoundTrip(WithChildren(
            NumericNode(), new CompiledNodeDefinition("numericupdown", id: "quantity-two", tag: "div",
                properties: NumericProperties(), events: [new("ValueChanged", "value-handler")])));
        int calls = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded,
            new Dictionary<string, EventHandler> { ["value-handler"] = (_, _) => calls++ });

        prepared.Instance.Find<NumericUpDown>("quantity")!.Value = 5m;
        prepared.Instance.Find<NumericUpDown>("quantity-two")!.Value = 6m;

        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void Split_container_round_trip_preserves_panes_orientation_and_sizing()
    {
        var split = new CompiledNodeDefinition("splitcontainer", id: "split", tag: "div",
            properties: [new("orientation", CompiledValue.From("top-bottom")),
                new("preferred-first-size", CompiledValue.From(72d)), new("first-pane-minimum", CompiledValue.From(20d)),
                new("second-pane-minimum", CompiledValue.From(30d)), new("divider-thickness", CompiledValue.From(2d))],
            content: [CompiledContent.Child(2), CompiledContent.Child(3)]);
        CompiledUiDescription decoded = RoundTrip(new([
            new("element", content: [CompiledContent.Child(1)]), split,
            new("element", id: "first-pane", tag: "div", content: [CompiledContent.Child(4)]), new("element", id: "second-pane", tag: "div"),
            new("element", id: "inside-first-pane")]));
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        SplitContainer loaded = prepared.Instance.Find<SplitContainer>("split")!;
        Assert.That(loaded.Orientation, Is.EqualTo(SplitOrientation.TopBottom));
        Assert.That((loaded.PreferredFirstSize, loaded.FirstPaneMinimum, loaded.SecondPaneMinimum, loaded.DividerThickness),
            Is.EqualTo((72d, 20d, 30d, 2d)));
        UiElement firstPane = prepared.Instance.Find<UiElement>("first-pane")!;
        UiElement inner = prepared.Instance.Find<UiElement>("inside-first-pane")!;
        Assert.That(firstPane.Parent, Is.SameAs(loaded.FirstPane));
        Assert.That(inner.Parent, Is.SameAs(firstPane));
    }

    [Test]
    public void Split_container_rejects_non_pane_child_with_specific_reason()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("splitcontainer", id: "split", tag: "div", content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new("button", tag: "button"), new("element", tag: "div")]);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(description))!;
        Assert.That(error.Message, Is.EqualTo("A SplitContainer pane must be an ordinary div element."));
    }

    [Test]
    public void Expander_round_trip_retains_caption_expansion_and_authored_child()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("expander", id: "details", tag: "details", properties: [
                new("caption", CompiledValue.From("More")), new("is-expanded", CompiledValue.From(false))],
                content: [CompiledContent.Child(2)]),
            new("element", id: "body-child")]);
        using PreparedUi prepared = CompiledUiLoader.Prepare(RoundTrip(description));
        Expander expander = prepared.Instance.Find<Expander>("details")!;
        Assert.That(expander.Caption, Is.EqualTo("More"));
        Assert.That(expander.IsExpanded, Is.False);
        Assert.That(prepared.Instance.Find<UiElement>("body-child")!.Parent, Is.SameAs(expander.Content));
    }

    [Test]
    public void Details_expander_requires_both_initial_authored_properties()
    {
        var description = WithChildren(new CompiledNodeDefinition("expander", id: "details", tag: "details",
            properties: [new("caption", CompiledValue.From("Details"))]));
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(description))!;
        Assert.That(error.Message, Is.EqualTo("A compiled details Expander requires an explicit caption and initial expanded state."));
    }

    [Test]
    public void Toolbar_round_trip_keeps_button_identity_order_and_click_resolution()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("toolbar", id: "tools", tag: "div", content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new("button", id: "one", tag: "button", content: [CompiledContent.TextRun("One")], events: [new("Click", "one-click")]),
            new("button", id: "two", tag: "button", content: [CompiledContent.TextRun("Two")])]);
        int calls = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(RoundTrip(description),
            new Dictionary<string, EventHandler> { ["one-click"] = (_, _) => calls++ });
        ToolBar toolbar = prepared.Instance.Find<ToolBar>("tools")!;
        Button one = prepared.Instance.Find<Button>("one")!;
        Button two = prepared.Instance.Find<Button>("two")!;
        Assert.That(toolbar.Children, Is.EqualTo(new UiNode[] { one, two }));
        one.DispatchClick();
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void Toolbar_overflow_round_trip_keeps_the_opt_in_and_authored_button()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("toolbar", id: "tools", tag: "div",
                properties: [new("overflow-enabled", CompiledValue.From(true))],
                content: [CompiledContent.Child(2)]),
            new("button", id: "save", tag: "button", content: [CompiledContent.TextRun("Save")])]);
        using PreparedUi prepared = CompiledUiLoader.Prepare(RoundTrip(description));

        ToolBar toolbar = prepared.Instance.Find<ToolBar>("tools")!;
        Button save = prepared.Instance.Find<Button>("save")!;
        Assert.That(toolbar.IsOverflowEnabled, Is.True);
        Assert.That(toolbar.OverflowButton, Is.Not.Null);
        Assert.That(toolbar.OverflowButton!.Parent, Is.SameAs(toolbar));
        Assert.That(toolbar.GetAuthoredButtons(), Is.EqualTo(new[] { save }));
        Assert.That(save.Parent, Is.SameAs(toolbar));
    }

    [Test]
    public void Toolbar_rejects_label_child_at_the_specific_child_boundary()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("toolbar", id: "tools", tag: "div", content: [CompiledContent.Child(2)]),
            new("label", tag: "label", content: [CompiledContent.TextRun("Not a button")])]);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(description))!;
        Assert.That(error.Message, Is.EqualTo("A compiled ToolBar can contain only ordinary Button node references."));
    }

    [Test]
    public void Toolbar_loader_rejects_an_extra_child_added_by_a_later_factory()
    {
        ToolBar? toolbar = null;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<ToolBar>("toolbar", _ => toolbar = new ToolBar())
            .UseControlFactory<Label>("label", _ =>
            {
                toolbar!.AddChild(new Label());
                return new Label();
            });
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1), CompiledContent.Child(3)]),
            new("toolbar", id: "tools", tag: "div", content: [CompiledContent.Child(2)]),
            new("button", id: "save", tag: "button", content: [CompiledContent.TextRun("Save")]),
            new("label", id: "later", tag: "label", content: [CompiledContent.TextRun("Later")])]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(RoundTrip(description), registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("The loaded ToolBar or its direct Button children changed during preparation."));
    }

    [Test]
    public void Tab_view_round_trip_preserves_page_objects_and_selected_page()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("tabview", id: "tabs", properties: [new("page-titles", CompiledValue.From("[\"One\",\"Two\"]")),
                new("selected-index", CompiledValue.From(1d)), new("allow-reordering", CompiledValue.From(true))],
                content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new("element", tag: "div", id: "first-page", content: [CompiledContent.Child(4)]),
            new("element", tag: "div", id: "second-page"), new("element", id: "nested-content")]);
        using PreparedUi prepared = CompiledUiLoader.Prepare(RoundTrip(description));
        TabView tabs = prepared.Instance.Find<TabView>("tabs")!;
        Assert.That(tabs.PageCount, Is.EqualTo(2));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1));
        Assert.That(tabs.AllowReordering, Is.True);
        Assert.That(tabs.GetPage(0), Is.SameAs(prepared.Instance.Find<UiElement>("first-page")));
        Assert.That(tabs.GetPage(1), Is.SameAs(prepared.Instance.Find<UiElement>("second-page")));
        Assert.That(prepared.Instance.Find<UiElement>("nested-content")!.Parent,
            Is.SameAs(prepared.Instance.Find<UiElement>("first-page")));
    }

    [Test]
    public void Tab_view_rejects_selected_index_outside_titles_with_specific_reason()
    {
        var description = new CompiledUiDescription([
            new("element", content: [CompiledContent.Child(1)]),
            new("tabview", properties: [new("page-titles", CompiledValue.From("[\"Only\"]")),
                new("selected-index", CompiledValue.From(1d))], content: [CompiledContent.Child(2)]),
            new("element", tag: "div")]);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(description))!;
        Assert.That(error.Message, Is.EqualTo("The TabView selected index is outside its page range."));
    }

    private static CompiledNodeDefinition NumericNode() => new("numericupdown", id: "quantity", tag: "div",
        properties: NumericProperties(), events: [new("ValueChanged", "value-handler")]);

    private static CompiledPropertyValue[] NumericProperties() =>
    [
        new("minimum", CompiledValue.FromDecimal(1m)), new("maximum", CompiledValue.FromDecimal(20m)),
        new("increment", CompiledValue.FromDecimal(0.5m)), new("value", CompiledValue.FromDecimal(4.5m))
    ];

    private static CompiledPropertyValue[] Radio(string group, bool selected) =>
        [new("group-key", CompiledValue.From(group)), new("is-checked", CompiledValue.From(selected))];

    private static CompiledUiDescription WithChildren(params CompiledNodeDefinition[] children)
    {
        var nodes = new List<CompiledNodeDefinition> { new("element", content: children.Select((_, index) => CompiledContent.Child(index + 1)).ToArray()) };
        nodes.AddRange(children);
        return new CompiledUiDescription(nodes);
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
