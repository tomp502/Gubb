using System.Reflection;
using System.Collections.ObjectModel;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ListBoxAcceptanceTests
{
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

        Assert.That(list.CompiledModelMatches("{\"items\":[\"same\",\"same\"],\"selectedIndex\":null}"), Is.False);
        list.CleanupFailedCompiledLoad();

        Assert.That(item.ListBox, Is.Null);
        Assert.That(row.IsDisposed, Is.True);
        Assert.That(list.Items, Is.Empty);
        list.Dispose();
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
        Assert.That(changes, Is.EqualTo(new[] { UiChangeKind.LabelContent }));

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
        FontWeight weight = FontWeight.Normal, object? identity = null) => new(text.Length * 7, 7, 14);

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
