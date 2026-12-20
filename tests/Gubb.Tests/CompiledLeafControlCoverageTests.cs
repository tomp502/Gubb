using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CompiledLeafControlCoverageTests
{
    [Test]
    public void Compiled_listbox_round_trip_seeds_ordered_items_and_initial_selection()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("listbox", id: "targets", tag: "ul", properties:
                [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"items\":[\"Build\",\"Test\",\"Ship\"],\"selectedIndex\":1}"))])
        ]));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        ListBox list = UiNode.EnumerateAllElements(prepared.Instance).OfType<ListBox>().Single();
        Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "Build", "Test", "Ship" }));
        Assert.That(list.SelectedItem, Is.SameAs(list.Items[1]));
        Assert.That(list.SelectedItem!.Text, Is.EqualTo("Test"));
    }

    [Test]
    public void Compiled_listbox_rejects_selected_index_outside_item_range()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("listbox", id: "targets", tag: "ul", properties:
                [new CompiledPropertyValue("model", CompiledValue.From(
                    "{\"items\":[\"Build\"],\"selectedIndex\":1}"))])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        Assert.That(error.Message, Does.Contain("one valid String model"));
    }

    [Test]
    public void Compiled_rating_applies_maximum_before_value_for_stock_and_derived_factories()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("rating", id: "score", tag: "div", properties:
            [
                new("value", CompiledValue.From(7d)),
                new("maximum", CompiledValue.From(10d))
            ])
        ]));

        using (PreparedUi prepared = CompiledUiLoader.Prepare(description))
        {
            Rating rating = prepared.Instance.Find<Rating>("score")!;
            Assert.That((rating.Value, rating.Maximum), Is.EqualTo((7, 10)));
        }

        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedRating>("rating", _ => new DerivedRating());
        using PreparedUi derived = CompiledUiLoader.Prepare(description, registry: registry);
        DerivedRating derivedRating = derived.Instance.Find<DerivedRating>("score")!;
        Assert.That((derivedRating.Value, derivedRating.Maximum), Is.EqualTo((7, 10)));
    }

    [Test]
    public void Compiled_rating_leaf_is_rejected_before_its_factory_runs()
    {
        int factoryCalls = 0;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<DerivedRating>("rating", _ =>
            {
                factoryCalls++;
                return new DerivedRating();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("rating", id: "score", tag: "div", content: [new CompiledContent.Text("not a leaf")])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Is.EqualTo("A rating cannot contain content."));
        Assert.That(factoryCalls, Is.Zero);
    }

    [Test]
    public void Compiled_autofocus_uses_range_slider_and_split_button_primary_targets()
    {
        CompiledUiDescription rangeDescription = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("rangeslider", id: "range", tag: "div", properties:
                [new("autofocus", CompiledValue.From("autofocus"))])
        ]));
        using PreparedUi rangePrepared = CompiledUiLoader.Prepare(rangeDescription);
        RangeSlider range = rangePrepared.Instance.Find<RangeSlider>("range")!;
        Assert.That(rangePrepared.InitialFocusTarget, Is.SameAs(range));

        CompiledUiDescription splitDescription = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("splitbutton", id: "save", tag: "button", properties:
                [new("autofocus", CompiledValue.From("autofocus"))])
        ]));
        using PreparedUi splitPrepared = CompiledUiLoader.Prepare(splitDescription);
        SplitButton split = splitPrepared.Instance.Find<SplitButton>("save")!;
        Assert.That(splitPrepared.InitialFocusTarget, Is.SameAs(split.PrimaryButton));

        CompiledUiDescription disabledSplitDescription = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("splitbutton", id: "save", tag: "button", properties:
            [
                new("is-enabled", CompiledValue.From(false)),
                new("autofocus", CompiledValue.From("autofocus"))
            ])
        ]));
        using PreparedUi disabledPrepared = CompiledUiLoader.Prepare(disabledSplitDescription);
        SplitButton disabled = disabledPrepared.Instance.Find<SplitButton>("save")!;
        Assert.That(disabled.IsEnabled, Is.False);
        Assert.That(disabledPrepared.InitialFocusTarget, Is.Null);
    }

    [Test]
    public void Generated_binding_capture_tracks_same_object_membership_in_attached_form()
    {
        using var root = new UiRoot();
        var form = new UiInstance { Id = "form" };
        var target = new Label { Id = "caption" };
        form.AddChild(target);
        root.AddChild(form);
        using var coordinator = new ControlCoordinator(root, static () => { });

        GeneratedBindingCapture capture = GeneratedBindingCapture.Capture(form, target, "caption");
        Assert.That(capture.IsCurrent(form, target), Is.True);

        Assert.That(form.RemoveChild(target), Is.True);
        Assert.That(capture.IsCurrent(form, target), Is.False);

        form.AddChild(target);

        Assert.That(capture.IsCurrent(form, target), Is.True);
    }

    [Test]
    public void Compiled_colourfield_round_trip_keeps_raw_text_preview_and_editable_part()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("colourfield", id: "accent", tag: "div", classes: ["input"], properties:
                [new CompiledPropertyValue("text", CompiledValue.From("  #12aBef  "))])
        ]));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        ColourField field = UiNode.EnumerateAllElements(prepared.Instance).OfType<ColourField>().Single();
        Assert.That(field.Editor.Text, Is.EqualTo("  #12aBef  "));
        Assert.That(field.Editor.Parent, Is.SameAs(field));
        Assert.That(field.Swatch.Parent, Is.SameAs(field));
        Assert.That(field.Children, Is.EqualTo(new UiNode[] { field.Editor, field.Swatch }));
        Assert.That(field.Swatch.LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? preview), Is.True);
        Assert.That(preview, Is.EqualTo(new RgbaColor(18, 171, 239, 255)));
    }

    [Test]
    public void Compiled_colourfield_rejects_authored_child_content()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("colourfield", id: "accent", tag: "div", content: [CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", tag: "div")
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        Assert.That(error.Message, Does.Contain("no content or events"));
    }

    [Test]
    public void Compiled_scrollpanel_loads_height_structure_and_clamped_vertical_range()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", inlineStyle:
                [new CompiledStyleValue("display", StyleKeyword.Value, CompiledValue.From("block"))],
                content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "results", tag: "div",
                properties: [new CompiledPropertyValue("viewport-height", CompiledValue.From(80d))],
                content: [CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", id: "long-content", tag: "div", inlineStyle:
                [new CompiledStyleValue("height", StyleKeyword.Value, CompiledValue.From(LayoutLength.Pixels(200)))])
        ]));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        var hostRoot = new UiRoot();
        hostRoot.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(hostRoot, static () => { });
        var viewport = new LogicalBounds(0, 0, 320, 160);
        coordinator.Update(viewport);

        ScrollPanel panel = UiNode.EnumerateAllElements(hostRoot).OfType<ScrollPanel>().Single();
        UiElement content = UiNode.EnumerateAllElements(hostRoot).Single(element => element.Id == "long-content");
        Assert.That(panel.ViewportHeight, Is.EqualTo(80));
        Assert.That(panel.Content.Children, Is.EqualTo(new[] { content }));
        Assert.That(content.Parent, Is.SameAs(panel.Content));
        Assert.That(panel.Viewport.Parent?.Parent, Is.SameAs(panel));
        Assert.That(panel.VerticalScrollBar.Viewport, Is.SameAs(panel.Viewport));
        Assert.That(panel.Viewport.ScrollOffsetX, Is.Zero);
        panel.Viewport.ScrollTo(0, 500);
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(120));
        Assert.That(hostRoot.TryGetLayoutBounds(panel.Viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(viewportBox.BorderBox.Height, Is.EqualTo(80));
    }

    [Test]
    public void Guide_csharp_scrollviewport_example_scrolls_to_both_document_edges_and_back()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);

        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Gap, 4d);
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));

        var wrapper = GuideBlock(width: 280, height: 160);
        wrapper.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(280));
        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);

        var content = GuideBlock();
        var document = GuideBlock(width: 360, height: 360);
        var line = new Label { Id = "log-line", Text = "Build log" };
        line.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        document.AddChild(line);
        content.AddChild(document);
        viewport.AddChild(content);

        var bar = new ScrollBar(viewport) { Id = "bar" };
        bar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(14));
        bar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(14));
        bar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));
        row.AddChild(bar);
        wrapper.AddChild(viewport);
        row.AddChild(wrapper);
        root.AddChild(row);

        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, family, size, wrap, weight, identity) =>
                new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2));
        var bounds = new LogicalBounds(0, 0, 564, 160);
        coordinator.Update(bounds);

        viewport.ScrollTo(double.MaxValue, double.MaxValue);
        coordinator.Update(bounds);
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((80d, 200d)));

        viewport.ScrollTo(0, 0);
        coordinator.Update(bounds);
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((0d, 0d)));
        Assert.That(root.TryGetLayoutBounds(line, out _), Is.True);
    }

    private static UiElement GuideBlock(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    [Test]
    public void Compiled_scrollpanel_rejects_non_positive_viewport_height()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("scrollpanel", id: "results", tag: "div",
                properties: [new CompiledPropertyValue("viewport-height", CompiledValue.From(0d))])
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, description))!;
        Assert.That(error.Message, Does.Contain("finite positive viewport-height Number"));
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }

    private sealed class DerivedRating : Rating { }
}
