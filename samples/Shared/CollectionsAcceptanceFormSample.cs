using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class CollectionsAcceptanceFormSample : IDisposable
{
    private readonly PreparedUi _authoredList;
    internal UiRoot Root { get; } = new();

    internal CollectionsAcceptanceFormSample()
    {
        Root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        Root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        Root.LocalStyle.Set(LayoutProperties.Gap, 5d);
        Root.LocalStyle.Set(LayoutProperties.PaddingTop, 8d);
        Root.LocalStyle.Set(LayoutProperties.PaddingRight, 8d);
        Root.LocalStyle.Set(LayoutProperties.PaddingBottom, 8d);
        Root.LocalStyle.Set(LayoutProperties.PaddingLeft, 8d);

        var treeReadout = Readout("tree-readout", "Tree: ready");
        var tree = new TreeView { Id = "acceptance-tree", LabelEdit = true };
        tree.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(96));
        tree.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(96));
        tree.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(340));
        tree.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(340));
        tree.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(340));
        tree.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        tree.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(96));
        var branch = new TreeNode("Branch", "branch") { IsExpanded = true };
        TreeNode childA = new("Child A", "child-a");
        branch.AddNode(childA);
        tree.AddNode(branch);
        tree.Caption(childA)!.Id = "tree-child-a";
        tree.SelectionChanged += (_, e) => treeReadout.Text = e.NewNode is null ? "Tree: no selection" : $"Tree selected: {e.NewNode.Text}";
        tree.LabelEditRequested += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.ProposedText)) return;
            e.Node.Text = e.ProposedText;
            treeReadout.Text = $"Tree renamed: {e.OriginalText} → {e.ProposedText}";
        };
        var appendTree = new Button("Append tree child") { Id = "append-tree-child" };
        appendTree.Click += (_, _) =>
        {
            branch.IsExpanded = true;
            TreeNode child = new("Child B", "child-b");
            branch.AddNode(child);
            tree.Caption(child)!.Id = "tree-child-b";
            treeReadout.Text = $"Tree order: {string.Join(", ", branch.Nodes.Select(n => n.Text))}; expanded: {branch.IsExpanded}";
        };

        var gridRow = new UiElement { Id = "acceptance-grid-row" };
        gridRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        gridRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        gridRow.LocalStyle.Set(LayoutProperties.Gap, 8d);
        gridRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(96));
        gridRow.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(96));
        gridRow.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(96));
        gridRow.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var dataGrid = new DataGrid(
            [new DataGridColumn("Name", 130), DataGridColumn.CheckBox("Enabled", 90),
                DataGridColumn.FixedChoice("Status", 120, ["New", "Sent"])],
            [ (IReadOnlyList<string>)["Ada", "false", "New"] ])
        { Id = "acceptance-grid" };
        dataGrid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        dataGrid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(360));
        dataGrid.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(360));
        dataGrid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(88));
        dataGrid.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(88));
        dataGrid.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(360));
        dataGrid.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        gridRow.AddChild(tree);
        gridRow.AddChild(dataGrid);

        var status = new StatusBar([new StatusBarPanel("Ready", 150), new StatusBarPanel("Line 1", 150), new StatusBarPanel("Three-panel stretch")]);
        status.Id = "acceptance-status";
        status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        status.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(28));
        status.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(28));
        for (int i = 0; i < status.InternalChildren.Count; i++)
            ((Label)status.InternalChildren[i]).Id = $"status-panel-{i}";
        var statusReadout = Readout("status-readout", "Status: Ready | Line 1 | Three-panel stretch");
        var changeStatus = new Button("Change status") { Id = "change-status" };
        var clearStatus = new Button("Clear status") { Id = "clear-status" };
        var reuseStatus = new Button("Reuse status") { Id = "reuse-status" };
        changeStatus.Click += (_, _) => { status.Panels[0].Text = "Saved"; status.Panels[1].Text = "Line 2"; status.Panels[2].Text = "Updated"; UpdateStatus(); };
        clearStatus.Click += (_, _) => { foreach (StatusBarPanel panel in status.Panels) panel.Text = ""; UpdateStatus(); };
        reuseStatus.Click += (_, _) => { status.Panels[0].Text = "Ready"; status.Panels[1].Text = "Line 1"; status.Panels[2].Text = "Three-panel stretch"; UpdateStatus(); };
        void UpdateStatus() => statusReadout.Text = $"Status: {string.Join(" | ", status.Panels.Select(panel => panel.Text))}";

        var listReadout = Readout("listbox-readout", "ListBox: none");
        string itemsMarkup = string.Concat(Enumerable.Range(1, 18).Select(i => $"<li>Entry {i:00}</li>"));
        _authoredList = CompiledUiLoader.Prepare(HtmlUiCompiler.Compile($"<div id=\"acceptance-listbox-host\"><ul id=\"acceptance-listbox\" data-gubb-listbox=\"true\" data-gubb-selected-index=\"0\">{itemsMarkup}</ul></div>"));
        var list = _authoredList.Instance.Find<ListBox>("acceptance-listbox")!;
        list.Tag = "list-box";
        list.SelectionMode = ListBoxSelectionMode.Single;
        _authoredList.Instance.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _authoredList.Instance.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _authoredList.Instance.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        _authoredList.Instance.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(100));
        _authoredList.Instance.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(100));
        _authoredList.Instance.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        list.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(80));
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        list.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        list.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(80));
        list.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        foreach (ListItem item in list.Items)
            list.Row(item)!.Id = $"acceptance-listbox-row-{item.Text[^2..]}";
        listReadout.Text = $"ListBox selected: {list.SelectedItem?.Text ?? "none"}";
        list.SelectionChanged += (_, e) => listReadout.Text = e.NewItem is null ? "ListBox: none" : $"ListBox selected: {e.NewItem.Text}";
        var appendList = new Button("Append ListBox item") { Id = "append-listbox-item" };
        appendList.Click += (_, _) => { list.AddItem(new ListItem("Entry 19")); listReadout.Text = $"ListBox appended once: {list.Items.Count} rows"; };
        var renameList = new Button("Rename selected row") { Id = "rename-listbox-item" };
        renameList.Click += (_, _) => { if (list.SelectedItem is { } selected) selected.Text = "Selected row renamed"; listReadout.Text = $"ListBox renamed: {list.SelectedItem?.Text ?? "none"}"; };

        var listViewReadout = Readout("listview-readout", "ListView: none");
        var listView = new ListView([new ListViewColumn("Name", 190), new ListViewColumn("Kind", 150)]) { Id = "acceptance-listview" };
        listView.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(110));
        listView.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(110));
        listView.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(110));
        listView.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(88));
        for (int i = 1; i <= 18; i++)
        {
            var item = new ListViewItem([$"Row {i:00}", i % 2 == 0 ? "Even" : "Odd"]);
            listView.AddItem(item);
            if (i is 1 or 18) listView.Row(item)!.Id = $"acceptance-listview-row-{i:00}";
        }
        listView.SelectionChanged += (_, e) => listViewReadout.Text = e.NewItem is null ? "ListView: none" : $"ListView selected: {e.NewItem.Cells[0]}";
        var renameListView = new Button("Rename selected ListView row") { Id = "rename-listview-item" };
        renameListView.Click += (_, _) => { listView.SelectedItem?.SetCellText(0, "Selected row renamed"); listViewReadout.Text = $"ListView renamed: {listView.SelectedItem?.Cells[0] ?? "none"}"; };

        Root.AddChild(treeReadout); Root.AddChild(gridRow); Root.AddChild(appendTree);
        Root.AddChild(statusReadout); Root.AddChild(status); Root.AddChild(changeStatus); Root.AddChild(clearStatus); Root.AddChild(reuseStatus);
        Root.AddChild(listReadout); Root.AddChild(_authoredList.Instance); Root.AddChild(appendList); Root.AddChild(renameList);
        Root.AddChild(listViewReadout); Root.AddChild(listView); Root.AddChild(renameListView);
    }

    public void Dispose() => _authoredList.Dispose();

    private static Label Readout(string id, string text)
    {
        var label = new Label { Id = id, Text = text };
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(22));
        label.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(22));
        label.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        return label;
    }
}
