using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PriorityCoreControlTests
{
    private static PreparedTextLayout MeasureText(string text, string? fontFamily, double fontSize, double availableWidth,
        FontWeight weight = default, TextSpacing spacing = default)
    {
        double advance = fontSize * 0.55;
        PreparedGlyph[] glyphs = text.Select((character, index) => new PreparedGlyph(character, advance, 0, 0, 0,
            SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        double lineHeight = fontSize * 1.2;
        return new PreparedTextLayout(fontSize, availableWidth, lineHeight,
            [new PreparedTextLine(fontSize * 0.8, glyphs, lineHeight)]);
    }

    private static TextContentMetrics MeasureMetrics(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }

    [Test]
    public void DatePickerFormatsInvariantlyAndRejectsInvalidFormatAtomically()
    {
        var picker = new DatePicker(new DateOnly(2026, 11, 22));
        Assert.That(picker.Part.Caption, Is.EqualTo("2026-11-22"));

        picker.DisplayFormat = "dd MMM yyyy";
        Assert.That(picker.Part.Caption, Is.EqualTo("22 Nov 2026"));
        Assert.That(() => picker.DisplayFormat = " ", Throws.ArgumentException);
        Assert.That(picker.DisplayFormat, Is.EqualTo("dd MMM yyyy"));
        Assert.That(picker.Part.Caption, Is.EqualTo("22 Nov 2026"));
        Assert.That(() => picker.DisplayFormat = "not-a-format-zzz", Throws.TypeOf<FormatException>());
        Assert.That(picker.DisplayFormat, Is.EqualTo("dd MMM yyyy"));

        picker.DisplayFormat = null;
        Assert.That(picker.Part.Caption, Is.EqualTo("2026-11-22"));
    }

    [Test]
    public void DatePickerRangeRejectsInvalidBoundsWithoutChangingSelectionOrRange()
    {
        var initial = new DateOnly(2026, 11, 22);
        var picker = new DatePicker(initial);
        Assert.That(() => picker.SetRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 11, 1)), Throws.ArgumentException);
        Assert.That(picker.MinimumDate, Is.EqualTo(DateOnly.MinValue));
        Assert.That(picker.MaximumDate, Is.EqualTo(DateOnly.MaxValue));
        Assert.That(picker.SelectedDate, Is.EqualTo(initial));
        Assert.That(picker.Part.Caption, Is.EqualTo("2026-11-22"));
    }

    [Test]
    public void PropertyGridReplacementPublishesOrderAndPreservesRetainedEditedItems()
    {
        var first = new PropertyGridItem("first", "First", "old");
        var removed = new PropertyGridItem("removed", "Removed", "x");
        var last = new PropertyGridItem("last", "Last", "end");
        var grid = new PropertyGrid([first, removed, last]);
        var changes = 0;
        grid.ValueChanged += (_, _) => changes++;
        first.Value = "edited";

        Assert.That(grid.ReplaceItems([last, first]), Is.True);
        Assert.That(grid.Items, Is.EqualTo(new[] { last, first }));
        Assert.That(first.Value, Is.EqualTo("edited"));
        Assert.That(grid.ReplaceItems([last, first]), Is.False);
        Assert.That(removed.Value, Is.EqualTo("x"));
        Assert.That(changes, Is.EqualTo(1));
    }

    [Test]
    public void PropertyGridRejectsDuplicateReplacementAndKeepsPreviousItems()
    {
        var first = new PropertyGridItem("first", "First", "one");
        var second = new PropertyGridItem("second", "Second", "two");
        var grid = new PropertyGrid([first, second]);

        Assert.That(() => grid.ReplaceItems([second, second]), Throws.ArgumentException);
        Assert.That(grid.Items, Is.EqualTo(new[] { first, second }));
        Assert.That(first.Value, Is.EqualTo("one"));
        Assert.That(second.Value, Is.EqualTo("two"));
    }

    [Test]
    public void PropertyGridBooleanAndChoiceEditorsPublishImmediateValuesAndRetainRows()
    {
        var enabled = PropertyGridItem.Boolean("enabled", "Enabled", "false");
        var mode = PropertyGridItem.Choice("mode", "Mode", "safe", ["safe", "fast"]);
        var grid = new PropertyGrid([enabled, mode]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 72));

        CheckBox checkEditor = Descendants(grid).OfType<CheckBox>().Single();
        DropDownList choiceEditor = Descendants(grid).OfType<DropDownList>().Single();
        var changes = new List<(string Key, string OldValue, string NewValue)>();
        grid.ValueChanged += (_, args) => changes.Add((args.Item.Key, args.OldValue, args.NewValue));

        checkEditor.IsChecked = true;
        checkEditor.IsChecked = true;
        Assert.That(enabled.Value, Is.EqualTo("true"));
        Assert.That(changes, Is.EqualTo(new[] { ("enabled", "false", "true") }));

        choiceEditor.SelectedIndex = 1;
        choiceEditor.SelectedIndex = 1;
        Assert.That(mode.Value, Is.EqualTo("fast"));
        mode.Value = "safe";
        Assert.That(choiceEditor.SelectedIndex, Is.Zero);
        Assert.That(changes, Is.EqualTo(new[]
        {
            ("enabled", "false", "true"),
            ("mode", "safe", "fast"),
            ("mode", "fast", "safe")
        }));

        Assert.That(grid.ReplaceItems([mode, enabled]), Is.True);
        Assert.That(Descendants(grid).OfType<CheckBox>().Single(), Is.SameAs(checkEditor));
        Assert.That(Descendants(grid).OfType<DropDownList>().Single(), Is.SameAs(choiceEditor));

        enabled.IsReadOnly = true;
        Assert.That(checkEditor.IsEnabled, Is.False);
        enabled.IsReadOnly = false;
        Assert.That(checkEditor.IsEnabled, Is.True);
        Assert.That(grid.ReplaceItems([mode]), Is.True);
        Assert.That(checkEditor.IsDisposed, Is.True);
        Assert.That(mode.Value, Is.EqualTo("safe"));

        static IEnumerable<UiElement> Descendants(UiElement element)
        {
            yield return element;
            foreach (UiNode child in element.InternalChildren)
                if (child is UiElement nested)
                    foreach (UiElement descendant in Descendants(nested)) yield return descendant;
        }
    }

    [Test]
    public void PropertyGrid_keeps_wheel_mapping_for_choice_and_exposed_scroll_bar()
    {
        var mode = PropertyGridItem.Choice("mode", "Mode", "safe", ["safe", "fast"]);
        var grid = new PropertyGrid([mode]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 320, 64));

        DropDownList choice = Descendants(grid).OfType<DropDownList>().Single();
        ScrollBar scrollBar = Descendants(grid).OfType<ScrollBar>().Single();
        Assert.That(coordinator.TryGetDisplayPlacement(choice, out LogicalBounds choiceBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(scrollBar, out LogicalBounds barBounds, out _), Is.True);
        int gridOffers = 0;
        int choiceOffers = 0;
        int barOffers = 0;
        grid.PointerWheel += (_, args) =>
        {
            gridOffers++;
            args.Handled = true;
        };
        choice.PointerWheel += (_, _) => choiceOffers++;
        scrollBar.PointerWheel += (_, _) => barOffers++;

        coordinator.PointerWheelDistance(choiceBounds.X + 5, choiceBounds.Y + 5, 0, 20);
        coordinator.Update(new LogicalBounds(0, 0, 320, 64));
        coordinator.PointerWheelDistance(barBounds.X + barBounds.Width / 2,
            barBounds.Y + barBounds.Height / 2, 0, 20);
        coordinator.Update(new LogicalBounds(0, 0, 320, 64));

        Assert.That(gridOffers, Is.Zero);
        Assert.That(choiceOffers, Is.EqualTo(1));
        Assert.That(barOffers, Is.EqualTo(1));

        static IEnumerable<UiElement> Descendants(UiElement element)
        {
            yield return element;
            foreach (UiNode child in element.InternalChildren)
                if (child is UiElement nested)
                    foreach (UiElement descendant in Descendants(nested)) yield return descendant;
        }
    }

    [Test]
    public void PropertyGridChoiceCopiesItsDomainAndRejectsInvalidValuesWithoutPublishing()
    {
        var choices = new List<string> { "safe", "fast" };
        var mode = PropertyGridItem.Choice("mode", "Mode", "safe", choices);
        var enabled = PropertyGridItem.Boolean("enabled", "Enabled", "false");
        var grid = new PropertyGrid([mode, enabled]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 72));
        DropDownList choiceEditor = Descendants(grid).OfType<DropDownList>().Single();
        var changes = new List<(string Key, string OldValue, string NewValue)>();
        grid.ValueChanged += (_, args) => changes.Add((args.Item.Key, args.OldValue, args.NewValue));

        choices[0] = "changed";
        Assert.That(choiceEditor.Options.Select(option => option.Value), Is.EqualTo(new[] { "safe", "fast" }));
        mode.Value = "fast";
        Assert.That(mode.Value, Is.EqualTo("fast"));
        Assert.That(choiceEditor.SelectedValue, Is.EqualTo("fast"));
        Assert.That(changes, Is.EqualTo(new[] { ("mode", "safe", "fast") }));

        Assert.That(() => mode.Value = "changed", Throws.ArgumentException);
        Assert.That(() => enabled.Value = "TRUE", Throws.ArgumentException);
        Assert.That(mode.Value, Is.EqualTo("fast"));
        Assert.That(enabled.Value, Is.EqualTo("false"));
        Assert.That(choiceEditor.SelectedValue, Is.EqualTo("fast"));
        Assert.That(changes, Is.EqualTo(new[] { ("mode", "safe", "fast") }));

        static IEnumerable<UiElement> Descendants(UiElement element)
        {
            yield return element;
            foreach (UiNode child in element.InternalChildren)
                if (child is UiElement nested)
                    foreach (UiElement descendant in Descendants(nested)) yield return descendant;
        }
    }

    [Test]
    public void PropertyGridRetainsEditorSelectionAndFocusWhileCreatingFreshReplacementRow()
    {
        var first = new PropertyGridItem("first", "First", "alpha");
        var last = new PropertyGridItem("last", "Last", "omega");
        var grid = new PropertyGrid([first, last]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 320, 72));

        TextBox[] initialEditors = Descendants(grid).OfType<TextBox>().ToArray();
        Assert.That(initialEditors, Has.Length.EqualTo(2));
        TextBox retained = initialEditors[0];
        retained.Select(1, 3);
        Assert.That(coordinator.SetKeyboardTarget(retained), Is.True);
        coordinator.SetKeyboardFocus(true);
        var added = new PropertyGridItem("added", "Added", "fresh");

        Assert.That(grid.ReplaceItems([last, first, added]), Is.True);

        TextBox[] updatedEditors = Descendants(grid).OfType<TextBox>().ToArray();
        Assert.That(updatedEditors, Has.Length.EqualTo(3));
        Assert.That(updatedEditors[0], Is.SameAs(initialEditors[1]));
        Assert.That(updatedEditors[1], Is.SameAs(retained));
        Assert.That(updatedEditors[1].SelectionStart, Is.EqualTo(1));
        Assert.That(updatedEditors[1].SelectionLength, Is.EqualTo(3));
        Assert.That(coordinator.CaptureMenuInputState().Focus, Is.SameAs(retained));
        Assert.That(updatedEditors[2], Is.Not.SameAs(retained));
        Assert.That(updatedEditors[2].Text, Is.EqualTo("fresh"));
        Assert.That(added.Value, Is.EqualTo("fresh"));

        var replacementWithSameKey = new PropertyGridItem("first", "First replacement", "seed");
        Assert.That(grid.ReplaceItems([last, replacementWithSameKey, added]), Is.True);
        TextBox[] sameKeyEditors = Descendants(grid).OfType<TextBox>().ToArray();
        Assert.That(sameKeyEditors, Has.Length.EqualTo(3));
        Assert.That(sameKeyEditors[1], Is.Not.SameAs(retained));
        Assert.That(sameKeyEditors[1].Text, Is.EqualTo("seed"));
        Assert.That(grid.Items[1], Is.SameAs(replacementWithSameKey));
        Assert.That(first.Value, Is.EqualTo("alpha"));

        static IEnumerable<UiElement> Descendants(UiElement element)
        {
            yield return element;
            foreach (UiNode child in element.InternalChildren)
                if (child is UiElement nested)
                    foreach (UiElement descendant in Descendants(nested)) yield return descendant;
        }
    }

    [Test]
    public void PropertyGridUsesAllocatedFlexHeightAndCanSelectFixedViewportHeight()
    {
        var staged = new PropertyGridItem("staged", "Staged", "before", draftPolicy: UiTextDraftPolicy.Identity);
        PropertyGridItem[] items = [staged, .. Enumerable.Range(0, 9).Select(index =>
            new PropertyGridItem($"item-{index}", $"Item {index}", "value"))];
        var grid = new PropertyGrid(items);
        grid.EnableTestingProof();
        grid.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        grid.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        var column = new UiElement();
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(220));
        var sibling = new UiElement();
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        sibling.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        column.AddChild(grid);
        column.AddChild(sibling);
        var root = new UiRoot();
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 420, 220);

        coordinator.Update(viewport);
        ScrollPanel panel = grid.InternalChildren.OfType<ScrollPanel>().Single();
        Assert.That(panel.Viewport.ViewportHeight, Is.EqualTo(160).Within(0.001));
        Assert.That(grid.TryGetTestingEditor("staged", out TextBox? editor), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(editor!), Is.True);
        coordinator.SetKeyboardFocus(true);
        editor!.Text = "uncommitted";
        editor.Select(0, editor.Text.Length);

        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ViewportHeight, Is.EqualTo(100).Within(0.001));
        Assert.That(coordinator.CaptureMenuInputState().Focus, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("uncommitted"));
        Assert.That(staged.Value, Is.EqualTo("before"));

        coordinator.SetKeyboardFocus(false);
        panel.Viewport.ScrollTo(double.MaxValue);
        coordinator.Update(viewport);
        double shortViewportMaximum = panel.Viewport.MaximumScrollOffsetY;
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(shortViewportMaximum).Within(0.001));
        Assert.That(grid.TryGetTestingEditor("item-8", out TextBox? lastEditor), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(lastEditor!, out LogicalBounds lastEditorBounds,
            out LogicalBounds lastEditorClip), Is.True);
        LogicalBounds visibleLastEditor = lastEditorBounds.Intersect(lastEditorClip);
        Assert.That(visibleLastEditor.Width, Is.GreaterThan(0));
        Assert.That(visibleLastEditor.Height, Is.GreaterThan(0));
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ViewportHeight, Is.EqualTo(160).Within(0.001));
        Assert.That(panel.Viewport.MaximumScrollOffsetY, Is.LessThan(shortViewportMaximum));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(panel.Viewport.MaximumScrollOffsetY).Within(0.001));

        grid.SetAllocatedHeight(240);
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ViewportHeight, Is.EqualTo(240).Within(0.001));
    }

    [Test]
    public void PropertyGridKeepsItsDefaultViewportHeightWithoutAHeightAssignment()
    {
        var grid = new PropertyGrid([new PropertyGridItem("name", "Name", "value")]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        using var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);

        coordinator.Update(new LogicalBounds(0, 0, 420, 300));

        ScrollPanel panel = grid.InternalChildren.OfType<ScrollPanel>().Single();
        Assert.That(panel.Viewport.ViewportHeight, Is.EqualTo(240).Within(0.001));
    }

    [Test]
    public void Draft_PropertyGrid_mixes_immediate_values_with_rejected_and_accepted_staged_edits()
    {
        var immediate = new PropertyGridItem("immediate", "Immediate", "before");
        var staged = new PropertyGridItem("staged", "Staged", "before", draftPolicy: new UiTextDraftPolicy(
            parseAndValidate: static draft => draft == "invalid"
                ? UiTextDraftResult.Reject("Use a valid value.")
                : UiTextDraftResult.Accept(draft.Trim())));
        var grid = new PropertyGrid([immediate, staged]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        grid.EnableTestingProof();
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 100));
        Assert.That(grid.TryGetTestingEditor("staged", out TextBox? editor), Is.True);
        Assert.That(grid.TryGetTestingEditor("immediate", out TextBox? immediateEditor), Is.True);
        UiTextDraftBinding binding = staged.DraftBinding!;
        int stateChanges = 0, valueChanges = 0;
        binding.StateChanged += (_, _) => stateChanges++;
        grid.ValueChanged += (_, _) => valueChanges++;

        editor!.Text = "invalid";

        Assert.That(binding.Draft, Is.EqualTo("invalid"));
        Assert.That(binding.IsDirty, Is.True);
        Assert.That(binding.Validate(), Is.False);
        Assert.That(binding.ValidationError, Is.EqualTo("Use a valid value."));
        Assert.That(staged.Value, Is.EqualTo("before"));
        Assert.That(valueChanges, Is.Zero);
        Assert.That(stateChanges, Is.GreaterThan(0));

        immediateEditor!.Text = "now";
        Assert.That(immediate.Value, Is.EqualTo("now"));
        Assert.That(valueChanges, Is.EqualTo(1));

        editor.Text = " accepted ";
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(staged.Value, Is.EqualTo("accepted"));
        Assert.That(editor.Text, Is.EqualTo("accepted"));
        Assert.That(binding.IsDirty, Is.False);
        Assert.That(valueChanges, Is.EqualTo(2));
    }

    [Test]
    public void Draft_PropertyGrid_retains_exact_token_and_editor_on_reorder_then_disposes_removed_draft()
    {
        var retained = new PropertyGridItem("retained", "Retained", "before", draftPolicy: UiTextDraftPolicy.Identity);
        var other = new PropertyGridItem("other", "Other", "other");
        var grid = new PropertyGrid([retained, other]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        grid.EnableTestingProof();
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 100));
        Assert.That(grid.TryGetTestingEditor("retained", out TextBox? editor), Is.True);
        UiTextDraftBinding binding = retained.DraftBinding!;
        editor!.Text = "uncommitted";

        Assert.That(grid.ReplaceItems([other, retained]), Is.True);
        Assert.That(retained.DraftBinding, Is.SameAs(binding));
        Assert.That(grid.TryGetTestingEditor("retained", out TextBox? reorderedEditor), Is.True);
        Assert.That(reorderedEditor, Is.SameAs(editor));
        Assert.That(binding.Draft, Is.EqualTo("uncommitted"));

        Assert.That(grid.ReplaceItems([other]), Is.True);

        Assert.That(retained.DraftBinding, Is.Null);
        Assert.That(retained.Value, Is.EqualTo("before"));
        Assert.That(editor.IsDisposed, Is.True);
        Assert.That(() => binding.Validate(), Throws.TypeOf<ObjectDisposedException>());
    }

    [Test]
    public void Draft_PropertyGrid_read_only_transition_cancels_and_reload_keeps_grid_owned_token()
    {
        var item = new PropertyGridItem("value", "Value", "before", draftPolicy: UiTextDraftPolicy.Identity);
        var grid = new PropertyGrid([item]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        grid.EnableTestingProof();
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 72));
        Assert.That(grid.TryGetTestingEditor("value", out TextBox? editor), Is.True);
        UiTextDraftBinding binding = item.DraftBinding!;
        editor!.Text = "draft";

        item.IsReadOnly = true;

        Assert.That(item.DraftBinding, Is.SameAs(binding));
        Assert.That(editor.IsReadOnly, Is.True);
        Assert.That(binding.Draft, Is.EqualTo("before"));
        Assert.That(binding.IsDirty, Is.False);
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(item.Value, Is.EqualTo("before"));

        item.IsReadOnly = false;
        editor.Text = "editable again";
        Assert.That(binding.TryCommit(), Is.True);
        Assert.That(item.Value, Is.EqualTo("editable again"));
        Assert.That(item.DraftBinding, Is.SameAs(binding));
    }

    [Test]
    public void TabViewRetainsPageIdentityAndSelectionAcrossInsertRemoveAndTitleChanges()
    {
        var first = new UiElement();
        var second = new UiElement();
        var tabs = new TabView([("First", first), ("Second", second)]);
        tabs.SelectedIndex = 1;
        Assert.That(() => tabs.SelectedIndex = 2, Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1));

        Assert.That(tabs.TrySetPageTitle(second, "Renamed"), Is.True);
        Assert.That(tabs.TrySetPageTitle(new UiElement(), "Missing"), Is.False);
        Assert.That(() => tabs.TrySetPageTitle(second, " "), Throws.ArgumentException);
        var inserted = new UiElement();
        tabs.InsertPage(1, "Inserted", inserted);
        Assert.That(tabs.GetPage(2), Is.SameAs(second));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(2));
        Assert.That(tabs.RemovePage(inserted), Is.True);
        Assert.That(tabs.GetPage(1), Is.SameAs(second));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1));
        Assert.That(tabs.RemovePage(inserted), Is.False);
    }

    [Test]
    public void ListBoxMaintainsSelectionOnRemovalAndRejectsForeignSelectionAtomically()
    {
        var first = new ListItem("first");
        var second = new ListItem("second");
        var list = new ListBox();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        list.AddItem(first);
        list.AddItem(second);
        list.SetSelectedItems([first, second]);

        Assert.That(() => list.SetSelectedItems([first, new ListItem("foreign")]), Throws.ArgumentException);
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { first, second }));
        Assert.That(list.RemoveItem(first), Is.True);
        Assert.That(list.Items, Is.EqualTo(new[] { second }));
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { second }));
        Assert.That(list.RemoveItem(first), Is.False);
    }

    [Test]
    public void ListViewKeepsRowsAndSelectionCoherentWhenSortingAndRemoving()
    {
        var a = new ListViewItem(["a", "2"]);
        var b = new ListViewItem(["b", "1"]);
        var view = new ListView([new ListViewColumn("Name", 100), new ListViewColumn("Value", 80)]);
        view.AddItem(a);
        view.AddItem(b);
        view.SelectedItem = a;
        a.SetCellText(1, "3");
        view.SortItems((left, right) => string.CompareOrdinal(left.Cells[1], right.Cells[1]));

        Assert.That(view.Items, Is.EqualTo(new[] { b, a }));
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { a }));
        Assert.That(a.Cells, Is.EqualTo(new[] { "a", "3" }));
        Assert.That(view.RemoveItem(a), Is.True);
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { b }));
        Assert.That(view.Items, Is.EqualTo(new[] { b }));
    }

    [Test]
    public void TreeViewMaintainsParentLinksAndKeyLookupAcrossMutations()
    {
        var root = new TreeNode("Root", "root");
        var child = new TreeNode("Child", "child");
        var tree = new TreeView();
        tree.AddNode(root);
        root.AddNode(child);

        Assert.That(tree.FindNode("child"), Is.SameAs(child));
        Assert.That(child.Parent, Is.SameAs(root));
        Assert.That(() => tree.AddNode(new TreeNode("Duplicate", "child")), Throws.ArgumentException);
        Assert.That(tree.Nodes, Is.EqualTo(new[] { root }));
        Assert.That(root.RemoveNode(child), Is.True);
        Assert.That(child.Parent, Is.Null);
        Assert.That(tree.FindNode("child"), Is.Null);
    }

    [Test]
    public void DataGridDraftEditsThroughCellEditorAndCommitsOnce()
    {
        var grid = CreateGrid(["before"]);
        var changes = new List<DataGridCellChangedEventArgs>();
        grid.CellChanged += (_, args) => changes.Add(args);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        var editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "draft";

        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("draft"));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(changes.Select(change => (change.Row, change.Column, change.OldText, change.NewText)),
            Is.EqualTo(new[] { (0, 0, "before", "draft") }));
    }

    [Test]
    public void DataGridKeepsOneLightweightDisplayPerCellAndOnlyMountsTheDraftEditor()
    {
        var grid = new DataGrid(
            [new DataGridColumn("First", 120), new DataGridColumn("Second", 120)],
            Enumerable.Range(0, 40).Select(row => (IReadOnlyList<string>)[$"a{row}", $"b{row}"]));

        Assert.That(grid.TestingRealisedRowCount, Is.Zero);
        Assert.That(grid.TestingCellDisplayCount, Is.Zero);
        Assert.That(grid.TestingRealisedCellControlCount, Is.EqualTo(grid.TestingCellDisplayCount));
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        Assert.That(grid.SelectCell(12, 1, beginEdit: true), Is.True);
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        Assert.That(grid.GetFocusCellEditor(12, 1)?.Text, Is.EqualTo("b12"));

        grid.CancelEdit();

        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        Assert.That(grid.GetCellText(12, 1), Is.EqualTo("b12"));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(10_000)]
    [TestCase(100_000)]
    public void DataGrid_waits_for_a_committed_allocation_before_realising_viewport_rows(int rowCount)
    {
        var root = new UiRoot();
        var column = new UiElement { Tag = "div" };
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(600));
        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(320));
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, rowCount).Select(row => (IReadOnlyList<string>)[row.ToString()]));
        column.AddChild(grid);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);

        Assert.That(grid.RowCount, Is.EqualTo(rowCount));
        Assert.That(grid.TestingRealisedRowCount, Is.Zero);
        Assert.That(grid.TestingRealisedCellControlCount, Is.EqualTo(grid.TestingCellDisplayCount));
        Assert.That(grid.TestingCellDisplayCount, Is.EqualTo(grid.TestingRealisedRowCount));
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);

        coordinator.Update(new LogicalBounds(0, 0, 600, 320));

        Assert.That(coordinator.TryGetDisplayPlacement(grid, out LogicalBounds bounds, out _), Is.True);
        Assert.That(bounds.Height, Is.EqualTo(254).Within(0.01));
        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(Math.Min(rowCount, 9)));
    }

    [Test]
    public void DataGridRejectedDraftRemainsEditableAndCanBeCommittedAfterCorrection()
    {
        var grid = CreateGrid(["before"]);
        bool reject = true;
        grid.CellValidating += (_, args) => { if (reject) args.Reject("Rejected for this check."); };
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        var editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "candidate";

        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("candidate"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));

        reject = false;
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("candidate"));
        Assert.That(grid.HasPendingEdit, Is.False);
    }

    [Test]
    public void DataGridRowReplacementDuringValidationInvalidatesTheOldDraft()
    {
        var grid = CreateGrid(["original"]);
        long originalIdentity = grid.GetCellRowIdentity(0);
        grid.CellValidating += (_, _) => grid.SetRows([["replacement"]]);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        grid.GetFocusCellEditor(0, 0)!.Text = "draft";

        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.RowCount, Is.EqualTo(1));
        Assert.That(grid.GetCellRowIdentity(0), Is.Not.EqualTo(originalIdentity));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("replacement"));
        Assert.That(grid.HasPendingEdit, Is.False);
    }

    [Test]
    public void DataGridRemovingDraftRowCancelsItWithoutWritingIntoTheNextRow()
    {
        var grid = CreateGrid(["draft row", "next row"]);
        long nextIdentity = grid.GetCellRowIdentity(1);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        grid.GetFocusCellEditor(0, 0)!.Text = "uncommitted";

        grid.RemoveRow(0);

        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellRowIdentity(0), Is.EqualTo(nextIdentity));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("next row"));
    }

    [Test]
    public void Keyed_row_copies_validated_values_and_uses_ordinal_keys()
    {
        string[] source = ["Ada", "Review"];
        var row = new DataGridKeyedRow("A", source);
        source[0] = "Changed";

        Assert.That(row.Key, Is.EqualTo("A"));
        Assert.That(row.Values, Is.EqualTo(new[] { "Ada", "Review" }));
        Assert.That(() => ((IList<string>)row.Values)[0] = "Changed", Throws.TypeOf<NotSupportedException>());
        Assert.That(() => new DataGridKeyedRow(null!, ["x"]), Throws.ArgumentNullException);
        Assert.That(() => new DataGridKeyedRow("A", null!), Throws.ArgumentNullException);
        Assert.That(() => new DataGridKeyedRow("", ["x"]), Throws.ArgumentException);
        Assert.That(() => new DataGridKeyedRow("bad", ["two\nlines"]), Throws.ArgumentException);

        var grid = CreateGrid([]);
        Assert.That(grid.TrySetKeyedRows([new DataGridKeyedRow("A", ["upper"]), new DataGridKeyedRow("a", ["lower"])]), Is.True);
        Assert.That(grid.SelectedRowKey, Is.Null);
        Assert.That(grid.RowCount, Is.EqualTo(2));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("upper"));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("lower"));
    }

    [Test]
    public void Keyed_snapshot_adoption_refuses_a_draft_then_publishes_once_and_identical_refresh_is_quiet()
    {
        var grid = CreateGrid(["old-a", "old-b"]);
        long oldFirst = grid.GetCellRowIdentity(0);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        grid.GetFocusCellEditor(0, 0)!.Text = "draft";

        Assert.That(grid.TrySetKeyedRows([new DataGridKeyedRow("a", ["new-a"]), new DataGridKeyedRow("b", ["new-b"])]), Is.False);
        Assert.That(grid.GetCellRowIdentity(0), Is.EqualTo(oldFirst));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("old-a"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));

        grid.CancelEdit();
        var changes = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged += (_, change) => changes.Add(change);
        var snapshot = new[] { new DataGridKeyedRow("a", ["new-a"]), new DataGridKeyedRow("b", ["new-b"]) };
        Assert.That(grid.TrySetKeyedRows(snapshot), Is.True);
        long newFirst = grid.GetCellRowIdentity(0);
        Assert.That(newFirst, Is.Not.EqualTo(oldFirst));
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Cell, Is.Null);
        Assert.That(changes[0].RowKey, Is.Null);

        Assert.That(grid.TrySetKeyedRows(snapshot), Is.True);
        Assert.That(grid.GetCellRowIdentity(0), Is.EqualTo(newFirst));
        Assert.That(changes, Has.Count.EqualTo(1));
    }

    [Test]
    public void Keyed_reorder_retains_row_controls_read_only_state_and_reports_only_real_selection_changes()
    {
        var grid = new DataGrid([new DataGridColumn("First", 120), new DataGridColumn("Second", 120)],
            [["a0", "a1"], ["b0", "b1"], ["c0", "c1"]]);
        Assert.That(grid.TrySetKeyedRows([
            new DataGridKeyedRow("a", ["a0", "a1"]),
            new DataGridKeyedRow("b", ["b0", "b1"]),
            new DataGridKeyedRow("c", ["c0", "c1"])]), Is.True);
        grid.SetCellReadOnly(1, 0, true);
        Assert.That(grid.TrySelectCell("b", 1), Is.True);
        var events = new List<DataGridSelectionChangedEventArgs>();
        var cellChanges = new List<DataGridCellChangedEventArgs>();
        grid.SelectionChanged += (_, change) => events.Add(change);
        grid.CellChanged += (_, change) => cellChanges.Add(change);
        Assert.That(grid.TryGetTestingCell(1, 1, out Control? bCell, out long bIdentity), Is.True);

        Assert.That(grid.TrySetKeyedRows([
            new DataGridKeyedRow("b", ["b0", "b1-updated"]),
            new DataGridKeyedRow("c", ["c0", "c1"]),
            new DataGridKeyedRow("a", ["a0-updated", "a1"])]), Is.True);

        Assert.That(grid.SelectedRowKey, Is.EqualTo("b"));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(events[0].Cell, Is.EqualTo((0, 1)));
        Assert.That(events[0].RowKey, Is.EqualTo("b"));
        Assert.That(cellChanges, Is.Empty);
        Assert.That(grid.IsCellReadOnly(0, 0), Is.True);
        Assert.That(grid.TryGetTestingCell(0, 1, out Control? retainedCell, out long retainedIdentity), Is.True);
        Assert.That(retainedIdentity, Is.EqualTo(bIdentity));
        Assert.That(retainedCell, Is.SameAs(bCell));

        Assert.That(grid.TrySetKeyedRows([
            new DataGridKeyedRow("b", ["b0", "b1-updated"]),
            new DataGridKeyedRow("c", ["c0", "c1"]),
            new DataGridKeyedRow("a", ["a0-updated", "a1"])]), Is.True);
        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(grid.TrySelectCell("b", 1), Is.True);
        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(grid.TrySelectCell("b", 0), Is.True);
        Assert.That(events, Has.Count.EqualTo(2));
        Assert.That(events[1].Cell, Is.EqualTo((0, 0)));
        Assert.That(events[1].RowKey, Is.EqualTo("b"));
        Assert.That(grid.TryClearSelection(), Is.True);
        Assert.That(events[^1].Cell, Is.Null);
        Assert.That(events[^1].RowKey, Is.Null);
    }

    [Test]
    public void Keyed_refresh_preserves_an_unconflicted_draft_and_refuses_conflicting_snapshots_atomically()
    {
        var grid = new DataGrid([new DataGridColumn("First", 120), new DataGridColumn("Second", 120)],
            [["a0", "a1"], ["b0", "b1"], ["c0", "c1"]]);
        Assert.That(grid.TrySetKeyedRows([
            new DataGridKeyedRow("b", ["b0", "b1"]),
            new DataGridKeyedRow("c", ["c0", "c1"]),
            new DataGridKeyedRow("a", ["a0", "a1"])]), Is.True);
        grid.SetCellReadOnly(0, 0, true);
        Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 1)!;
        editor.Text = "draft-b1";
        editor.Select(3, 2);
        long bIdentity = grid.GetCellRowIdentity(0);

        Assert.That(grid.TrySetKeyedRows([
            new DataGridKeyedRow("b", ["b0", "b1"]),
            new DataGridKeyedRow("c", ["c0-updated", "c1"]),
            new DataGridKeyedRow("a", ["a0", "a1-updated"])]), Is.True);
        Assert.That(grid.SelectedRowKey, Is.EqualTo("b"));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
        Assert.That(grid.GetCellRowIdentity(0), Is.EqualTo(bIdentity));
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("b1"));
        Assert.That(grid.GetFocusCellEditor(0, 1), Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("draft-b1"));
        Assert.That(editor.SelectionStart, Is.EqualTo(3));
        Assert.That(editor.SelectionLength, Is.EqualTo(2));
        Assert.That(grid.IsCellReadOnly(0, 0), Is.True);

        var removeEditedRow = new[] { new DataGridKeyedRow("c", ["c0", "c1"]), new DataGridKeyedRow("a", ["a0", "a1"]) };
        Assert.That(grid.TrySetKeyedRows(removeEditedRow), Is.False);
        var changeEditedValue = new[] {
            new DataGridKeyedRow("b", ["b0", "server-change"]),
            new DataGridKeyedRow("c", ["c0", "c1"]),
            new DataGridKeyedRow("a", ["a0", "a1"]) };
        Assert.That(grid.TrySetKeyedRows(changeEditedValue), Is.False);
        Assert.That(grid.RowCount, Is.EqualTo(3));
        Assert.That(grid.SelectedRowKey, Is.EqualTo("b"));
        Assert.That(grid.GetCellRowIdentity(0), Is.EqualTo(bIdentity));
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("b1"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft-b1"));

        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("draft-b1"));
        Assert.That(grid.TrySetKeyedRows(changeEditedValue), Is.True);
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("server-change"));

        Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
        grid.GetFocusCellEditor(0, 1)!.Text = "cancelled-draft";
        Assert.That(grid.TrySetKeyedRows(removeEditedRow), Is.False);
        grid.CancelEdit();
        Assert.That(grid.TrySetKeyedRows(removeEditedRow), Is.True);
        Assert.That(grid.RowCount, Is.EqualTo(2));
        Assert.That(grid.SelectedCell, Is.Null);
    }

    [Test]
    public void Keyed_add_remove_and_legacy_reset_keep_their_distinct_edit_and_identity_rules()
    {
        var empty = CreateGrid([]);
        empty.AddRow("first", ["one"]);
        empty.AddRow("second", ["two"]);
        Assert.That(empty.SelectedRowKey, Is.Null);
        Assert.That(() => empty.AddRow((IReadOnlyList<string>)["keyless"]), Throws.InvalidOperationException);
        Assert.That(() => empty.AddRow("first", ["duplicate"]), Throws.ArgumentException);
        Assert.That(() => empty.AddRow("wrong-count", ["one", "two"]), Throws.ArgumentException);
        Assert.That(empty.RowCount, Is.EqualTo(2));
        Assert.That(empty.SelectedRowKey, Is.Null);

        var unkeyed = CreateGrid(["ordinary"]);
        Assert.That(() => unkeyed.AddRow("keyed", ["value"]), Throws.InvalidOperationException);
        Assert.That(unkeyed.GetCellText(0, 0), Is.EqualTo("ordinary"));

        var grid = CreateGrid(["a0", "b0"]);
        Assert.That(grid.TrySetKeyedRows([new DataGridKeyedRow("a", ["a0"]), new DataGridKeyedRow("b", ["b0"])]), Is.True);
        Assert.That(grid.TrySelectCell("b", 0), Is.True);
        Assert.That(grid.SelectCell(1, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(1, 0)!;
        editor.Text = "draft-b";
        grid.RemoveRow(0);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.SelectedRowKey, Is.EqualTo("b"));
        Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(editor));
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft-b"));

        grid.RemoveRow(0);
        Assert.That(grid.RowCount, Is.Zero);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.SelectedCell, Is.Null);
        grid.AddRow("fresh", ["fresh"]);
        Assert.That(grid.TrySelectCell("fresh", 0), Is.True);
        long keyedIdentity = grid.GetCellRowIdentity(0);
        grid.SetCellReadOnly(0, 0, true);
        grid.SetRows([["reset"]]);
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.IsCellReadOnly(0, 0), Is.False);
        Assert.That(grid.GetCellRowIdentity(0), Is.Not.EqualTo(keyedIdentity));
        Assert.That(grid.TrySelectCell("fresh", 0), Is.False);

        long resetIdentity = grid.GetCellRowIdentity(0);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        grid.GetFocusCellEditor(0, 0)!.Text = "discarded by reset";
        grid.SetRows([["reset again"]]);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("reset again"));
        Assert.That(grid.GetCellRowIdentity(0), Is.Not.EqualTo(resetIdentity));
        Assert.That(() => grid.AddRow((IReadOnlyList<string>)["plain append"]), Throws.Nothing);
        Assert.That(grid.RowCount, Is.EqualTo(2));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("plain append"));
    }

    [Test]
    public void Keyed_invalid_and_reentrant_snapshots_do_not_publish_outer_state()
    {
        var grid = CreateGrid(["a0", "b0"]);
        Assert.That(grid.TrySetKeyedRows([new DataGridKeyedRow("a", ["a0"]), new DataGridKeyedRow("b", ["b0"])]), Is.True);
        Assert.That(grid.TrySelectCell("b", 0), Is.True);
        Assert.That(grid.SelectCell(1, 0, beginEdit: true), Is.True);
        grid.GetFocusCellEditor(1, 0)!.Text = "draft";
        long bIdentity = grid.GetCellRowIdentity(1);
        var invalidSnapshots = new IEnumerable<DataGridKeyedRow>[]
        {
            [new DataGridKeyedRow("a", ["changed"]), new DataGridKeyedRow("a", ["duplicate"])],
            [new DataGridKeyedRow("a", ["changed"]), new DataGridKeyedRow("bad-count", ["one", "two"])],
            [new DataGridKeyedRow("a", ["changed"]), null!],
        };
        foreach (IEnumerable<DataGridKeyedRow> invalid in invalidSnapshots)
        {
            Assert.That(() => grid.TrySetKeyedRows(invalid), Throws.ArgumentException);
            Assert.That(grid.SelectedRowKey, Is.EqualTo("b"));
            Assert.That(grid.GetCellRowIdentity(1), Is.EqualTo(bIdentity));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("a0"));
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
        }
        Assert.That(() => grid.TrySetKeyedRows(null!), Throws.ArgumentNullException);

        var stale = CreateGrid(["before"]);
        Assert.That(stale.TrySetKeyedRows([new DataGridKeyedRow("a", ["before"])]), Is.True);
        IEnumerable<DataGridKeyedRow> MutatingSource()
        {
            yield return new DataGridKeyedRow("a", ["outer"]);
            stale.SetCellText(0, 0, "inner");
            yield return new DataGridKeyedRow("b", ["not-published"]);
        }
        Assert.That(stale.TrySetKeyedRows(MutatingSource()), Is.False);
        Assert.That(stale.RowCount, Is.EqualTo(1));
        Assert.That(stale.GetCellText(0, 0), Is.EqualTo("inner"));

        var reentered = CreateGrid(["before"]);
        Assert.That(reentered.TrySetKeyedRows([new DataGridKeyedRow("a", ["before"])]), Is.True);
        IEnumerable<DataGridKeyedRow> ReenteringSource()
        {
            yield return new DataGridKeyedRow("a", ["outer"]);
            Assert.That(reentered.TrySetKeyedRows([new DataGridKeyedRow("inner", ["committed"])]), Is.True);
            yield return new DataGridKeyedRow("b", ["not-published"]);
        }
        Assert.That(reentered.TrySetKeyedRows(ReenteringSource()), Is.False);
        Assert.That(reentered.RowCount, Is.EqualTo(1));
        Assert.That(reentered.SelectedRowKey, Is.Null);
        Assert.That(reentered.GetCellText(0, 0), Is.EqualTo("committed"));
    }

    [Test]
    public void StatusBarPanelRejectsInvalidTextAtomicallyAndAcceptsChangedAndEqualValues()
    {
        var panel = new StatusBarPanel("Ready");
        var bar = new StatusBar([panel]);

        Assert.That(() => panel.Text = "two\nlines", Throws.ArgumentException);
        Assert.That(panel.Text, Is.EqualTo("Ready"));
        panel.Text = "Ready";
        Assert.That(panel.Text, Is.EqualTo("Ready"));
        panel.Text = "Saved";
        Assert.That(panel.Text, Is.EqualTo("Saved"));
        Assert.That(bar.Panels, Is.EqualTo(new[] { panel }));
    }

    private static DataGrid CreateGrid(string[] values) =>
        new([new DataGridColumn("Value", 120)], values.Select(value => (IReadOnlyList<string>)new[] { value }));
}
