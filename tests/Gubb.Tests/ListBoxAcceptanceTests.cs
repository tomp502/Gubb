using System.Reflection;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ListBoxAcceptanceTests
{
    [Test]
    public void Template_rows_use_natural_height_under_framework_defaults_and_keep_authored_height_override()
    {
        using var root = new UiRoot();
        var list = new ListBox();
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(150));
        list.SetItemTemplate(item =>
        {
            var card = new UiInstance();
            card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            foreach (string id in new[] { "Name", "Email", "Telephone" })
            {
                var label = new Label { Id = id, Text = $"{id}: {item.Text}" };
                label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                card.AddChild(label);
            }
            return card;
        });
        ListItem naturalItem = new("Natural card");
        ListItem shortItem = new("Authored short card");
        list.AddItem(naturalItem);
        list.AddItem(shortItem);
        Button shortRow = list.Row(shortItem)!;
        shortRow.AddClass("custom-short-row");
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("button:where(.custom-short-row)",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(16))))
        ])]);
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureTemplateText);
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));

        Button naturalRow = list.Row(naturalItem)!;
        UiInstance naturalCard = (UiInstance)naturalRow.InternalChildren.Single();
        Label telephone = naturalCard.Find<Label>("Telephone")!;
        Assert.That(root.TryGetLayoutBounds(naturalRow, out LayoutBox naturalBounds), Is.True);
        Assert.That(root.TryGetLayoutBounds(telephone, out LayoutBox telephoneBounds), Is.True);
        Assert.That(telephoneBounds.ContentBox.Bottom, Is.LessThanOrEqualTo(naturalBounds.ContentBox.Bottom),
            "The final card field fits inside the template row under the framework's ordinary button defaults.");
        Assert.That(coordinator.GetCompletedBlockLayout()!.TryGetClip(telephone, out LogicalBounds naturalClip), Is.True);
        Assert.That(naturalClip.Bottom, Is.GreaterThanOrEqualTo(telephoneBounds.ContentBox.Bottom));

        Button authoredRow = list.Row(shortItem)!;
        UiInstance authoredCard = (UiInstance)authoredRow.InternalChildren.Single();
        Label clippedTelephone = authoredCard.Find<Label>("Telephone")!;
        Assert.That(root.TryGetLayoutBounds(clippedTelephone, out LayoutBox clippedBounds), Is.True);
        Assert.That(coordinator.GetCompletedBlockLayout()!.TryGetClip(clippedTelephone, out LogicalBounds authoredClip), Is.True);
        Assert.That(authoredClip.Bottom, Is.LessThan(clippedBounds.ContentBox.Bottom),
            "An explicit shorter authored row height still clips its content.");
    }

    [Test]
    public void Layout_accepts_ordinary_ordered_lists_and_a_listbox_tagged_ul_but_rejects_invalid_list_content()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var orderedList = new UiElement { Tag = "ol" };
        orderedList.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        orderedList.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        var listItem = new UiElement { Tag = "li" };
        listItem.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.ListItem);
        listItem.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        listItem.LocalStyle.Set(LayoutProperties.ListStyleType, ListStyleType.None);
        orderedList.AddChild(listItem);
        var listBox = new ListBox { Tag = "ul", Id = "choices" };
        listBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        listBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        listBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        listBox.AddItem(new ListItem("Choice"));
        root.AddChild(orderedList);
        root.AddChild(listBox);

        PreparedTextLayout PrepareText(string text, string? family, double size, double width,
            FontWeight weight = default, TextSpacing spacing = default)
        {
            PreparedGlyph[] glyphs = text.Select((character, index) =>
                new PreparedGlyph(character, size * 0.5, 0, 0, 0, SourceCluster: index, LogicalFontSize: size)).ToArray();
            return new PreparedTextLayout(size, width, size * 1.2,
                [new PreparedTextLine(size * 0.8, glyphs, size * 1.2)]);
        }

        using (var coordinator = new ControlCoordinator(root, static () => { }, prepareText: PrepareText,
                   measureText: MeasureTemplateText))
        {
            coordinator.Update(new LogicalBounds(0, 0, 220, 120));

            Assert.That(root.TryGetLayoutBounds(listItem, out _), Is.True,
                "An ordinary ordered list and its list item complete layout.");
            Assert.That(root.TryGetLayoutBounds(listBox.Row(listBox.Items.Single())!, out _), Is.True,
                "A ListBox remains control-owned even when authored with the ul tag.");
        }

        CheckInvalidParent(new UiElement { Tag = "div" });
        CheckInvalidParent(new ListBox { Tag = "ul" });

        void CheckInvalidParent(UiElement invalidParent)
        {
            using var invalidRoot = new UiRoot();
            invalidRoot.SetThemeStyleSheets([]);
            invalidParent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            var invalidItem = new UiElement { Tag = "li" };
            invalidItem.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.ListItem);
            invalidParent.AddChild(invalidItem);
            invalidRoot.AddChild(invalidParent);
            using var invalidCoordinator = new ControlCoordinator(invalidRoot, static () => { }, prepareText: PrepareText,
                measureText: MeasureTemplateText);

            LayoutValidationException error = Assert.Throws<LayoutValidationException>(
                () => invalidCoordinator.Update(new LogicalBounds(0, 0, 220, 120)))!;

            Assert.That(error.Message, Does.Contain("directly inside a visible ul or ol"));
        }

        using var controlRoot = new UiRoot();
        controlRoot.SetThemeStyleSheets([]);
        controlRoot.AddChild(new Button("Not a list") { Tag = "ul" });
        using var controlCoordinator = new ControlCoordinator(controlRoot, static () => { }, prepareText: PrepareText,
            measureText: MeasureTemplateText);

        LayoutValidationException controlError = Assert.Throws<LayoutValidationException>(
            () => controlCoordinator.Update(new LogicalBounds(0, 0, 220, 120)))!;

        Assert.That(controlError.Message, Does.Contain("must be ordinary elements, not controls"));
    }

    [Test]
    public void Loaded_empty_authored_listbox_accepts_collection_binding_and_preserves_row_state_on_move()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("listbox", id: "choices", tag: "ul", properties:
                [new CompiledPropertyValue("model", CompiledValue.From("{\"items\":[],\"selectedIndex\":null}"))])
        ]));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        ListBox list = prepared.Instance.Find<ListBox>("choices")!;
        list.CheckBoxes = true;
        var source = new ObservableCollection<string>();
        using IDisposable binding = UiBinding.BindItems(list, source, name => new ListItem(name));

        source.Add("Alpha");
        source.Add("Beta");
        source.Add("Gamma");
        ListItem beta = list.Items[1];
        beta.IsChecked = true;
        list.SelectedItem = beta;

        source.Move(1, 0);

        Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "Beta", "Alpha", "Gamma" }));
        Assert.That(list.Items[0], Is.SameAs(beta));
        Assert.That(list.SelectedItem, Is.SameAs(beta));
        Assert.That(list.Items[0].IsChecked, Is.True);
        source.RemoveAt(0);
        Assert.That(list.SelectedItem, Is.Null);
        Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "Alpha", "Gamma" }));
    }

    [Test]
    public void Authored_load_releases_seed_identity_and_removed_rows_are_reusable()
    {
        CompiledUiDescription description = RoundTrip(new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("listbox", id: "choices", tag: "ul", properties:
                [new CompiledPropertyValue("model", CompiledValue.From("{\"items\":[\"Same\",\"\",\"Same\"],\"selectedIndex\":2}"))])
        ]));

        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        ListBox list = UiNode.EnumerateAllElements(prepared.Instance).OfType<ListBox>().Single();
        ListItem[] items = list.Items.ToArray();
        Button[] rows = items.Select(item => list.Row(item)!).ToArray();

        Assert.That(list.SelectedItem, Is.SameAs(items[2]));
        Assert.That(items.Select(item => item.Text), Is.EqualTo(new[] { "Same", "", "Same" }));
        Assert.That(Seed(itemsField: "_compiledSeedItems", list), Is.Null);
        Assert.That(Seed(itemsField: "_compiledSeedRows", list), Is.Null);

        Assert.That(list.RemoveItem(items[0]), Is.True);
        Assert.That(rows[0].IsDisposed, Is.True);
        Assert.That(items[0].ListBox, Is.Null);
        var other = new ListBox();
        other.AddItem(items[0]);
        Assert.That(items[0].ListBox, Is.SameAs(other));
        other.Dispose();

        list.ClearItems();
        Assert.That(rows.Skip(1).All(row => row.IsDisposed), Is.True);
        Assert.That(items.Skip(1).All(item => item.ListBox is null), Is.True);
        foreach (ListItem item in items.Skip(1)) list.AddItem(item);
        Assert.That(list.Items, Is.EqualTo(items.Skip(1)));
    }

    [Test]
    public void Tampered_compiled_row_fails_identity_validation_and_cleanup_releases_parts()
    {
        var list = new ListBox { Tag = "ul", Id = "choices" };
        list.SetCompiledModel("{\"items\":[\"same\",\"same\"],\"selectedIndex\":null}");
        ListItem item = list.Items[0];
        Button row = list.Row(item)!;
        row.Caption = "tampered";

        Assert.That(list.CompiledModelMatches("{\"items\":[\"same\",\"same\"],\"selectedIndex\":null}", "ul"), Is.False);
        list.Dispose();

        Assert.That(item.ListBox, Is.Null);
        Assert.That(row.IsDisposed, Is.True);
        Assert.That(list.IsDisposed, Is.True);
    }

    [Test]
    public void Loader_failure_after_authored_model_disposes_captured_list_and_generated_rows()
    {
        LoadCapture? capture = null;
        var (registry, description) = BuildLateListBoxLoad(_ =>
            throw new InvalidOperationException("Acceptance failure after ListBox model construction."),
            value => capture = value);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Does.Contain("after ListBox model construction"));
        Assert.That(capture, Is.Not.Null);
        Assert.That(capture!.List.IsDisposed, Is.True);
        Assert.That(capture.Rows, Has.Length.EqualTo(2));
        Assert.That(capture.Rows.All(row => row.IsDisposed), Is.True);
        Assert.That(capture.Items.All(item => item.ListBox is null), Is.True);
    }

    [Test]
    public void Loader_rollback_preserves_a_generated_row_adopted_by_another_parent()
    {
        LoadCapture? capture = null;
        using var adoptedParent = new UiElement();
        UiText? adoptedText = null;
        var (registry, description) = BuildLateListBoxLoad(value =>
        {
            Button row = value.Rows[0];
            adoptedText = (UiText)row.InternalChildren.Single();
            Assert.That(row.Parent!.RemoveChild(row), Is.True);
            adoptedParent.AddChild(row);
            throw new InvalidOperationException("Acceptance failure after ListBox model construction.");
        }, value => capture = value);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Does.Contain("after ListBox model construction"));
        Assert.That(capture, Is.Not.Null);
        LoadCapture loaded = capture!;
        Button preservedRow = loaded.Rows[0];
        Button retiredRow = loaded.Rows[1];
        Assert.That(loaded.List.IsDisposed, Is.True);
        Assert.That(preservedRow.IsDisposed, Is.False);
        Assert.That(preservedRow.Parent, Is.SameAs(adoptedParent));
        Assert.That(adoptedParent.Children, Is.EqualTo(new UiNode[] { preservedRow }));
        Assert.That(preservedRow.Caption, Is.EqualTo("one"));
        Assert.That(preservedRow.InternalChildren, Is.EqualTo(new UiNode[] { adoptedText! }));
        Assert.That(adoptedText!.Text, Is.EqualTo("one"));
        Assert.That(retiredRow.IsDisposed, Is.True);
        Assert.That(loaded.Items, Has.Length.EqualTo(2));
        Assert.That(loaded.Items.All(item => item.ListBox is null), Is.True);
    }

    [Test]
    public void Loader_rejects_tampered_generated_row_and_disposes_captured_parts()
    {
        LoadCapture? capture = null;
        var (registry, description) = BuildLateListBoxLoad(value => value.Rows[0].Caption = "tampered",
            value => capture = value);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Does.Contain("loaded ListBox model or generated visual scaffold changed"));
        Assert.That(capture, Is.Not.Null);
        Assert.That(capture!.List.IsDisposed, Is.True);
        Assert.That(capture.Rows, Has.Length.EqualTo(2));
        Assert.That(capture.Rows.All(row => row.IsDisposed), Is.True);
        Assert.That(capture.Items.All(item => item.ListBox is null), Is.True);
    }

    [Test]
    public void Append_keeps_public_snapshot_and_guards_thread_and_null_arguments()
    {
        var list = new ListBox();
        ListItem[] items = Enumerable.Range(0, 256).Select(index => new ListItem($"row {index}")).ToArray();
        IReadOnlyList<ListItem> oldSnapshot = list.Items;
        foreach (ListItem item in items) list.AddItem(item);
        Assert.That(list.Items, Is.EqualTo(items));
        Assert.That(oldSnapshot, Is.Empty);
        Assert.That(oldSnapshot, Is.Not.SameAs(list.Items));

        ListItem? duplicate = items[0];
        Assert.Throws<InvalidOperationException>(() => list.AddItem(duplicate));
        list.Dispose();

        var attachedRoot = new UiRoot();
        attachedRoot.SetThemeStyleSheets([]);
        var attached = new ListBox();
        attachedRoot.AddChild(attached);
        using var coordinator = new ControlCoordinator(attachedRoot, static () => { }, measureText: Measure);
        coordinator.Update(new LogicalBounds(0, 0, 220, 160));
        var firstAttachedItem = new ListItem("attached first");
        Assert.That(coordinator.SetKeyboardTarget(attached.EmptyRow), Is.True);
        coordinator.SetKeyboardFocus(true);
        attached.AddItem(firstAttachedItem);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(attached.Row(firstAttachedItem)));

        var worker = Task.Run(() => Assert.Throws<InvalidOperationException>(() => attached.AddItem(null!)));
        Assert.That(worker.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(worker.Result!.Message, Does.Contain("owning thread"));
        Assert.Throws<ArgumentNullException>(() => attached.AddItem(null!));
        coordinator.Dispose();
        attachedRoot.Dispose();
    }

    [Test]
    public void Text_edits_reuse_run_and_preserve_selection_check_focus_and_type_ahead()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox();
        list.CheckBoxes = true;
        var first = new ListItem("Alpha");
        var second = new ListItem("Alpine");
        var third = new ListItem("Beta");
        list.AddItem(first); list.AddItem(second); list.AddItem(third);
        root.AddChild(list);
        var coordinator = new ControlCoordinator(root, static () => { }, measureText: Measure);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        list.SelectedItem = first;
        first.IsChecked = true;
        Assert.That(list.Row(first)!.InternalChildren.Single(), Is.TypeOf<UiText>());
        UiText text = (UiText)list.Row(first)!.InternalChildren.Single();
        Button row = list.Row(first)!;
        int selectionChanges = 0;
        list.SelectionChanged += (_, _) => selectionChanges++;

        first.Text = "Alfa";
        first.Text = "Alpha two";
        Assert.That(first.Text, Is.EqualTo("Alpha two"));
        Assert.That(row.Caption, Is.EqualTo("Alpha two"));
        Assert.That(row.InternalChildren.Single(), Is.SameAs(text));
        Assert.That(text.Text, Is.EqualTo("Alpha two"));
        Assert.That(list.SelectedItem, Is.SameAs(first));
        Assert.That(first.IsChecked, Is.True);
        Assert.That(row.CheckState, Is.True);

        first.Text = "";
        Assert.That(row.InternalChildren, Is.Empty);
        first.Text = "Alpha restored";
        Assert.That(row.InternalChildren.Single(), Is.TypeOf<UiText>());
        Assert.That(list.SelectedItem, Is.SameAs(first));
        Assert.That(selectionChanges, Is.Zero);

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(row), Is.True);
        coordinator.TypeAheadText("b");
        Assert.That(list.SelectedItem, Is.SameAs(third));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(list.Row(third)));

        coordinator.Dispose();
        root.Dispose();
    }

    [Test]
    public void Template_row_keeps_passive_label_input_owned_by_the_list_item()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox();
        list.CheckBoxes = true;
        var first = new ListItem("first");
        var second = new ListItem("second");
        list.SetItemTemplate(item =>
        {
            var instance = new UiInstance();
            instance.AddClass("template-root");
            instance.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
            var label = new Label { Text = item.Text };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            instance.AddChild(label);
            return instance;
        });
        list.AddItem(first);
        list.AddItem(second);
        list.Row(second)!.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".template-root",
                new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display,
                    StyleValue<LayoutDisplay>.From(LayoutDisplay.Flex)))
        ])]);
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureTemplateText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));

        Label label = (Label)list.Row(second)!.InternalChildren.Single().InternalChildren.Single();
        Assert.That(root.TryGetLayoutBounds(label, out LayoutBox labelBounds), Is.True);
        Assert.That(root.TryGetLayoutBounds(list.Row(second)!, out LayoutBox rowBounds), Is.True);
        Assert.That(coordinator.GetCompletedBlockLayout()!.TryGetClip(label, out LogicalBounds labelClip), Is.True);
        Assert.That(labelBounds.ContentBox.Height, Is.GreaterThan(rowBounds.ContentBox.Height));
        Assert.That(labelClip.X, Is.GreaterThanOrEqualTo(rowBounds.ContentBox.X + 24));
        Assert.That(labelClip.Right, Is.LessThanOrEqualTo(rowBounds.ContentBox.Right));
        Assert.That(labelClip.Bottom, Is.LessThanOrEqualTo(rowBounds.ContentBox.Bottom));
        Assert.That(((UiInstance)list.Row(second)!.InternalChildren.Single())
            .TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True);
        Assert.That(display.Value, Is.EqualTo(LayoutDisplay.Flex));
        Assert.That(display.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        double x = labelClip.X + Math.Min(8, labelClip.Width / 2);
        double y = labelClip.Y + Math.Min(8, labelClip.Height / 2);

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(list.SelectedItem, Is.SameAs(second));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(list.Row(second)));
        Assert.That(label.IsHovered, Is.False);
    }

    [Test]
    public void Failed_template_snapshot_retires_only_rows_created_by_that_attempt()
    {
        var list = new ListBox();
        var source = new ObservableCollection<string> { "first", "second" };
        var created = new List<UiInstance>();
        list.SetItemTemplate(item =>
        {
            var instance = new UiInstance();
            if (item.Text == "first")
                instance.AddChild(new Label { Id = "primary", Text = item.Text });
            created.Add(instance);
            return instance;
        }, "primary");

        Assert.Throws<InvalidOperationException>(() => UiBinding.BindItems(list, source, text => new ListItem(text)));

        Assert.That(created, Has.Count.EqualTo(2));
        Assert.That(created.All(instance => instance.IsDisposed), Is.True);
        Assert.That(list.Items, Is.Empty);
        list.Dispose();
    }

    [Test]
    public void Throwing_factory_retires_previous_rows_but_keeps_its_unreturned_instance_with_the_caller()
    {
        var list = new ListBox();
        var source = new ObservableCollection<string> { "first", "second" };
        var created = new List<UiInstance>();
        list.SetItemTemplate(item =>
        {
            var instance = new UiInstance();
            instance.AddChild(new Label { Text = item.Text });
            created.Add(instance);
            if (item.Text == "second") throw new InvalidOperationException("Second factory failed.");
            return instance;
        });

        Assert.Throws<InvalidOperationException>(() => UiBinding.BindItems(list, source, text => new ListItem(text)));

        Assert.That(created, Has.Count.EqualTo(2));
        Assert.That(created[0].IsDisposed, Is.True);
        Assert.That(created[1].IsDisposed, Is.False);
        Assert.That(list.Items, Is.Empty);
        created[1].Dispose();
        list.Dispose();
    }

    [Test]
    public void Later_factory_cannot_change_an_earlier_staged_row_to_interactive_content()
    {
        var list = new ListBox();
        var source = new ObservableCollection<string> { "first", "second" };
        var created = new List<UiInstance>();
        list.SetItemTemplate(item =>
        {
            var instance = new UiInstance();
            var label = new Label { Text = item.Text };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            instance.AddChild(label);
            created.Add(instance);
            if (item.Text == "second")
                created[0].AddChild(new Button("Edit"));
            return instance;
        });

        Assert.Throws<InvalidOperationException>(() => UiBinding.BindItems(list, source, text => new ListItem(text)));

        Assert.That(list.Items, Is.Empty);
        Assert.That(created, Has.Count.EqualTo(2));
        Assert.That(created.All(instance => instance.IsDisposed), Is.True);
        list.Dispose();
    }

    [Test]
    public void Template_rows_reject_nested_scroll_viewports_and_explicit_auto_overflow()
    {
        var viewportList = new ListBox();
        UiInstance? viewportContent = null;
        viewportList.SetItemTemplate(_ =>
        {
            viewportContent = new UiInstance();
            viewportContent.AddChild(new ScrollViewport());
            return viewportContent;
        });

        Assert.Throws<NotSupportedException>(() => viewportList.AddItem(new ListItem("viewport")));

        Assert.That(viewportList.Items, Is.Empty);
        Assert.That(viewportContent!.IsDisposed, Is.True);
        viewportList.Dispose();

        var overflowList = new ListBox();
        UiInstance? overflowContent = null;
        overflowList.SetItemTemplate(_ =>
        {
            overflowContent = new UiInstance();
            var pane = new UiElement();
            pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
            overflowContent.AddChild(pane);
            return overflowContent;
        });

        Assert.Throws<NotSupportedException>(() => overflowList.AddItem(new ListItem("overflow")));

        Assert.That(overflowList.Items, Is.Empty);
        Assert.That(overflowContent!.IsDisposed, Is.True);
        overflowList.Dispose();
    }

    [Test]
    public void Template_primary_label_updates_and_rejects_text_outside_label_limit()
    {
        var list = new ListBox();
        list.SetItemTemplate(item =>
        {
            var instance = new UiInstance();
            instance.AddChild(new Label { Id = "primary", Text = item.Text });
            return instance;
        }, "primary");
        var item = new ListItem("before");
        list.AddItem(item);
        Label label = ((UiInstance)list.Row(item)!.InternalChildren.Single()).Find<Label>("primary")!;

        item.Text = "after";

        Assert.That(label.Text, Is.EqualTo("after"));
        Assert.Throws<ArgumentException>(() => item.Text = new string('x', 4097));
        Assert.That(item.Text, Is.EqualTo("after"));
        Assert.That(label.Text, Is.EqualTo("after"));
        list.Dispose();
    }

    [Test]
    public void Reentrant_primary_label_change_does_not_restore_an_older_caption_to_later_targets()
    {
        var list = new ListBox();
        var contact = new ReentrantTemplateContact("before");
        var source = new ObservableCollection<ReentrantTemplateContact> { contact };
        CompiledUiTemplate template = CompiledUiLoader.LoadTemplate(new CompiledUiDescription(
        [
            new("element", tag: "div", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new("label", id: "primary-first", tag: "label", properties: [new("text-field", CompiledValue.From("Name"))]),
            new("label", id: "primary-second", tag: "label", properties: [new("text-field", CompiledValue.From("Name"))])
        ]));
        using ListBoxBinding<ReentrantTemplateContact> binding = UiBinding.BindTemplateItems(list, source,
            template, "Name", model => new Dictionary<string, string> { ["Name"] = model.Name });
        ListItem item = list.Items.Single();
        UiInstance card = (UiInstance)list.Row(item)!.InternalChildren.Single();
        bool rewriteCaption = true;
        list.AttachTreeWithChangeDetails((_, kind) =>
        {
            if (rewriteCaption && kind == UiChangeKind.ControlText)
            {
                rewriteCaption = false;
                item.Text = "inner";
            }
        });

        contact.Name = "outer";

        Assert.That(item.Text, Is.EqualTo("inner"));
        Assert.That(card.Find<Label>("primary-first")!.Text, Is.EqualTo("inner"));
        Assert.That(card.Find<Label>("primary-second")!.Text, Is.EqualTo("inner"));
        list.DetachTree();
        list.Dispose();
    }

    [Test]
    public void Invalid_passive_template_is_rejected_before_item_publication()
    {
        var list = new ListBox();
        var item = new ListItem("person");
        var target = new Button("Edit");
        UiInstance? created = null;
        list.SetItemTemplate(_ =>
        {
            created = new UiInstance();
            var label = new Label { Text = "person", Target = target };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            created.AddChild(label);
            return created;
        });

        Assert.Throws<NotSupportedException>(() => list.AddItem(item));

        Assert.That(list.Items, Is.Empty);
        Assert.That(item.ListBox, Is.Null);
        Assert.That(created!.IsDisposed, Is.True);
        Assert.That(target.IsDisposed, Is.False);
        target.Dispose();
        list.Dispose();
    }

    [Test]
    public void Compiled_seed_validation_rejects_passive_content_changed_after_row_creation()
    {
        const string model = "{\"items\":[\"person\"],\"selectedIndex\":null}";
        var list = new ListBox { Tag = "gubb-list-box", Id = "choices" };
        UiInstance? created = null;
        list.SetItemTemplate(_ =>
        {
            created = new UiInstance();
            var label = new Label { Text = "person" };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            created.AddChild(label);
            return created;
        });
        list.SetCompiledModel(model);
        var nestedButton = new Button("Edit");
        created!.AddChild(nestedButton);

        Assert.That(list.CompiledModelMatches(model, "gubb-list-box"), Is.False);

        list.Dispose();
        Assert.That(nestedButton.IsDisposed, Is.True);
    }

    [Test]
    public void RemovingPressedRowRetiresCaptureBeforeReleaseCanReachTheReusedRow()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox { CheckBoxes = true };
        var removed = new ListItem("Removed");
        var survivor = new ListItem("Survivor") { IsChecked = true };
        list.AddItem(removed);
        list.AddItem(survivor);
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: Measure);
        var viewport = new LogicalBounds(0, 0, 260, 180);
        coordinator.Update(viewport);

        Button removedRow = list.Row(removed)!;
        Button survivorRow = list.Row(survivor)!;
        Assert.That(coordinator.TryGetDisplayPlacement(removedRow, out LogicalBounds pressedBounds, out _), Is.True);
        double x = pressedBounds.X + pressedBounds.Width / 2;
        double y = pressedBounds.Y + pressedBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);

        Assert.That(list.RemoveItem(removed), Is.True);
        coordinator.Update(viewport);
        Assert.That(removedRow.IsDisposed, Is.True);
        Assert.That(removed.ListBox, Is.Null);
        Assert.That(list.Row(survivor), Is.SameAs(survivorRow));
        Assert.That(survivorRow.Caption, Is.EqualTo("Survivor"));
        Assert.That(survivorRow.CheckState, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(survivorRow, out LogicalBounds survivorBounds, out _), Is.True);
        Assert.That(survivorBounds.Contains(x, y), Is.True);

        coordinator.PointerReleased(x, y);

        Assert.That(list.SelectedItem, Is.Null);
        Assert.That(survivor.IsChecked, Is.True);
        Assert.That(survivorRow.Caption, Is.EqualTo("Survivor"));
    }

    [Test]
    public void Changed_nonempty_caption_notifies_once_and_equal_write_is_silent()
    {
        var list = new ListBox();
        var item = new ListItem("before");
        list.AddItem(item);
        Button row = list.Row(item)!;
        UiText run = (UiText)row.InternalChildren.Single();
        var changes = new List<UiChangeKind>();
        list.AttachTreeWithChangeDetails((_, kind) => changes.Add(kind));

        item.Text = "after";
        Assert.That(row.Caption, Is.EqualTo("after"));
        Assert.That(row.InternalChildren.Single(), Is.SameAs(run));
        Assert.That(run.Text, Is.EqualTo("after"));
        Assert.That(changes, Is.EqualTo(new[] { UiChangeKind.ControlText }));

        changes.Clear();
        item.Text = "after";
        Assert.That(changes, Is.Empty);
        list.DetachTree();
        list.Dispose();
    }

    private static object? Seed(string itemsField, ListBox list) => typeof(ListBox)
        .GetField(itemsField, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list);

    private sealed class LoadCapture
    {
        internal ListBox List { get; set; } = null!;
        internal ListItem[] Items { get; set; } = [];
        internal Button[] Rows { get; set; } = [];
    }

    private sealed class ReentrantTemplateContact(string name) : INotifyPropertyChanged
    {
        private string _name = name;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }
    }

    private static (CompiledUiRegistry Registry, CompiledUiDescription Description) BuildLateListBoxLoad(
        Action<LoadCapture> afterModel, Action<LoadCapture> captureForAssertion)
    {
        var state = new LoadCapture();
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        Assert.That(registry.Kinds.Remove("listbox"), Is.True);
        registry.RegisterKind("listbox", () => state.List = new ListBox());
        registry.RegisterKind("acceptance-trigger", static () => new UiElement());
        registry.RegisterProperty("acceptance-trigger", "trigger", CompiledValueKind.String,
            (_, _) =>
            {
                state.Items = state.List.Items.ToArray();
                state.Rows = state.Items.Select(item => state.List.Row(item)!).ToArray();
                captureForAssertion(state);
                afterModel(state);
            }, static value => value.Kind == CompiledValueKind.String);
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("listbox", id: "choices", tag: "ul", properties:
                [new CompiledPropertyValue("model", CompiledValue.From("{\"items\":[\"one\",\"two\"],\"selectedIndex\":0}"))]),
            new CompiledNodeDefinition("acceptance-trigger", properties:
                [new CompiledPropertyValue("trigger", CompiledValue.From("fail"))])
        ]);
        return (registry, description);
    }

    private static TextContentMetrics Measure(string text, string? family, double size, bool wrap,
        FontWeight weight = default, object? identity = null, bool includeBaseline = false, TextSpacing spacing = default) => new(text.Length * 7, 7, 14);

    private static TextContentMetrics MeasureTemplateText(string text, string? family, double size, bool wrap,
        FontWeight weight = default, object? identity = null, bool includeBaseline = false, TextSpacing spacing = default) => new(text.Length * 7, text.Length * 7, 14);

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
