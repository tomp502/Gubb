using Gubb.Controls;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PriorityCoreControlTests
{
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
    public void PropertyGridRetainsEditorSelectionAndFocusWhileCreatingFreshReplacementRow()
    {
        var first = new PropertyGridItem("first", "First", "alpha");
        var last = new PropertyGridItem("last", "Last", "omega");
        var grid = new PropertyGrid([first, last]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var root = new UiRoot();
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { });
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

        Assert.That(grid.TestingCellDisplayCount, Is.EqualTo(grid.TestingRealisedRowCount * 2));
        Assert.That(grid.TestingRealisedRowCount, Is.LessThan(40));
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
    public void DataGrid_realises_only_the_initial_viewport_rows(int rowCount)
    {
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, rowCount).Select(row => (IReadOnlyList<string>)[row.ToString()]));

        Assert.That(grid.RowCount, Is.EqualTo(rowCount));
        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(Math.Min(rowCount, 9)));
        Assert.That(grid.TestingRealisedCellControlCount, Is.EqualTo(grid.TestingCellDisplayCount));
        Assert.That(grid.TestingCellDisplayCount, Is.EqualTo(grid.TestingRealisedRowCount));
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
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
