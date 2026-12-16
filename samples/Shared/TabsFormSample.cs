using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class TabsFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    private readonly UiRoot _root = new();
    private readonly TabView _tabs;
    private readonly UiInstance _listDetailPage;
    private readonly SplitContainer _listDetailSplit;
    private readonly ListView _recordsList;
    private readonly List<(UiElement Page, int Index)> _detachedPages = [];
    private UiWindow? _window;
    private bool _closeHandlerAttached;

    internal UiRoot Root => _root;

    internal TabsFormSample()
    {
        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Gap, 12d);
        const string resourceName = "Gubb.Playground.AuthoredTabs.authored-tabs.gubb";
        using var stream = typeof(TabsFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The authored tabs resource '{resourceName}' is missing.");
        var registry = CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        _prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["update-page"] = (sender, _) =>
            {
                UiInstance scope = FindScope(sender as UiElement
                    ?? throw new InvalidOperationException("The page update requires its sender."));
                var field = scope.Find<TextBox>("field")
                    ?? throw new InvalidOperationException("The page field is missing from its scope.");
                var status = scope.Find<Label>("status")
                    ?? throw new InvalidOperationException("The page status is missing from its scope.");
                var slider = scope.Find<Slider>("slider")
                    ?? throw new InvalidOperationException("The page slider is missing from its scope.");
                status.Text = $"{field.Text}; slider {slider.Value}";
            }
        }, registry);

        try
        {
            _root.SetStyleSheets([_prepared.StyleSheet]);
            _root.AddChild(_prepared.Instance);
            _tabs = _prepared.Instance.Find<TabView>("settings")
                ?? throw new InvalidOperationException("The authored TabView is missing.");
            IReadOnlyList<UiInstance> treePages = _prepared.Instance.FindAll<UiInstance>("tree-page");
            if (treePages.Count != 1)
                throw new InvalidOperationException("The authored Tree page is missing or duplicated.");
            PopulateTreePage(treePages[0]);

            IReadOnlyList<UiInstance> listDetailPages = _prepared.Instance.FindAll<UiInstance>("list-detail-page");
            if (listDetailPages.Count != 1)
                throw new InvalidOperationException("The authored List + detail page is missing or duplicated.");
            _listDetailPage = listDetailPages[0];
            (_listDetailSplit, _recordsList) = PopulateListDetailPage(_listDetailPage);

            var externalActions = new UiElement();
            externalActions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            externalActions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            externalActions.LocalStyle.Set(LayoutProperties.Gap, 8d);
            externalActions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            externalActions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(40));
            externalActions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(40));
            externalActions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            var selectOtherPage = new Button("Next page (external focus)");
            selectOtherPage.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(280));
            selectOtherPage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            selectOtherPage.Click += (_, _) => SelectOtherPage();
            var removePage = new Button("Remove current page");
            removePage.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            removePage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            removePage.Click += (_, _) => RemoveCurrentPage();
            var reinsertPage = new Button("Reinsert page");
            reinsertPage.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
            reinsertPage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            reinsertPage.Click += (_, _) => ReinsertPage();
            var toggleCloseButtons = new Button("Show close buttons");
            toggleCloseButtons.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(170));
            toggleCloseButtons.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            toggleCloseButtons.Click += (_, _) =>
            {
                _tabs.ShowCloseButtons = !_tabs.ShowCloseButtons;
                toggleCloseButtons.Caption = _tabs.ShowCloseButtons ? "Hide close buttons" : "Show close buttons";
            };
            var toggleCloseHandler = new Button("Attach close handler");
            toggleCloseHandler.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            toggleCloseHandler.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            toggleCloseHandler.Click += (_, _) =>
            {
                if (_closeHandlerAttached)
                {
                    _tabs.PageCloseRequested -= OnPageCloseRequested;
                    _closeHandlerAttached = false;
                    toggleCloseHandler.Caption = "Attach close handler";
                }
                else
                {
                    _tabs.PageCloseRequested += OnPageCloseRequested;
                    _closeHandlerAttached = true;
                    toggleCloseHandler.Caption = "Detach close handler";
                }
            };
            var toggleReordering = new Button("Allow tab reordering");
            toggleReordering.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(190));
            toggleReordering.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            toggleReordering.Click += (_, _) =>
            {
                _tabs.AllowReordering = !_tabs.AllowReordering;
                toggleReordering.Caption = _tabs.AllowReordering ? "Disable tab reordering" : "Allow tab reordering";
            };
            externalActions.AddChild(selectOtherPage);
            externalActions.AddChild(removePage);
            externalActions.AddChild(reinsertPage);
            _root.AddChild(externalActions);
            var closeActions = new UiElement();
            closeActions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            closeActions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            closeActions.LocalStyle.Set(LayoutProperties.Gap, 8d);
            closeActions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            closeActions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(40));
            closeActions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(40));
            closeActions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            closeActions.AddChild(toggleCloseButtons);
            closeActions.AddChild(toggleCloseHandler);
            closeActions.AddChild(toggleReordering);
            _root.AddChild(closeActions);
        }
        catch
        {
            try { _root.Dispose(); }
            finally { _prepared.Dispose(); }
            throw;
        }
    }

    internal void SelectOtherPage()
    {
        if (_tabs.PageCount == 0) return;
        _tabs.SelectedIndex = (_tabs.SelectedIndex + 1) % _tabs.PageCount;
        RefreshListDetailLayout();
    }

    internal void AttachWindow(UiWindow window)
    {
        _window = window;
        window.GeometryChanged += OnWindowGeometryChanged;
        window.Closed += OnWindowClosed;
        ApplyCompletedListDetailLayout();
    }

    // The host completes layout before publishing its new geometry.
    private void OnWindowGeometryChanged(object? sender, EventArgs args) => ApplyCompletedListDetailLayout();

    private void OnWindowClosed(object? sender, EventArgs args) => DetachWindow();

    private void DetachWindow()
    {
        if (_window is not { } window) return;
        window.GeometryChanged -= OnWindowGeometryChanged;
        window.Closed -= OnWindowClosed;
        _window = null;
    }

    private bool IsListDetailPageActive()
    {
        if (_root.IsDisposed) return false;
        int index = _tabs.SelectedIndex;
        return index >= 0 && ReferenceEquals(_tabs.GetPage(index), _listDetailPage);
    }

    private void RefreshListDetailLayout()
    {
        if (_window is not { State: UiWindowState.Open, Geometry: not null } || !IsListDetailPageActive()) return;
        // Finish sizing before a header switch can hide the page and retain the slot.
        _root.UpdateLayout();
        ApplyCompletedListDetailLayout();
    }

    private void ApplyCompletedListDetailLayout()
    {
        if (_window is { State: UiWindowState.Open, Geometry: not null } && IsListDetailPageActive() &&
            _root.TryGetLayoutBounds(_listDetailSplit.FirstPane, out LayoutBox paneBox))
            SetListDetailHeight(_recordsList, paneBox.ContentBox.Height);
    }

    private void RemoveCurrentPage()
    {
        if (_tabs.PageCount == 0) return;
        int index = _tabs.SelectedIndex;
        UiElement page = _tabs.GetPage(index);
        DetachPage(page, index);
    }

    private void ReinsertPage()
    {
        if (_detachedPages.Count == 0) return;
        (UiElement page, int originalIndex) = _detachedPages[0];
        try
        {
            _tabs.InsertPage(Math.Min(originalIndex, _tabs.PageCount), "Restored page", page);
        }
        catch
        {
            ReconcileDetachedPage(page, originalIndex);
            throw;
        }
        ReconcileDetachedPage(page, originalIndex);
        RefreshListDetailLayout();
    }

    private void OnPageCloseRequested(object? sender, TabPageCloseRequestedEventArgs args) =>
        DetachPage(args.Page, args.PageIndex);

    private void DetachPage(UiElement page, int index)
    {
        try
        {
            _tabs.RemovePage(page);
        }
        catch
        {
            ReconcileDetachedPage(page, index);
            throw;
        }
        ReconcileDetachedPage(page, index);
        RefreshListDetailLayout();
    }

    private void ReconcileDetachedPage(UiElement page, int index)
    {
        int existing = _detachedPages.FindIndex(entry => ReferenceEquals(entry.Page, page));
        if (page.IsDisposed || page.Parent is not null)
        {
            if (existing >= 0) _detachedPages.RemoveAt(existing);
            return;
        }

        if (existing < 0) _detachedPages.Add((page, index));
    }

    public void Dispose()
    {
        DetachWindow();
        try { _root.Dispose(); }
        finally
        {
            try { foreach ((UiElement page, _) in _detachedPages) if (!page.IsDisposed) page.Dispose(); }
            finally { _prepared.Dispose(); }
        }
    }

    private static UiInstance FindScope(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        throw new InvalidOperationException("The page control is not inside a compiled instance.");
    }

    private static void PopulateTreePage(UiInstance scope)
    {
        var tree = scope.Find<TreeView>("navigation")
            ?? throw new InvalidOperationException("The authored TreeView is missing from its page.");
        var slot = scope.Find<UiElement>("tree-slot")
            ?? throw new InvalidOperationException("The authored Tree slot is missing.");
        if (!ReferenceEquals(tree.Parent, slot))
            throw new InvalidOperationException("The authored TreeView is not inside its slot.");

        var status = new Label { Text = "Choose an item" };
        status.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        tree.SelectionChanged += (_, args) =>
            status.Text = args.NewNode is null
                ? "No item selected"
                : $"Selected: {args.NewNode.Text} ({args.NewNode.Key})";
        tree.ExpansionChanged += (_, args) =>
            status.Text = $"{args.Node.Text} ({args.Node.Key}) {(args.IsExpanded ? "expanded" : "collapsed")}";
        status.Text = tree.SelectedNode is { } selected
            ? $"Selected: {selected.Text} ({selected.Key})"
            : "No item selected";

        var actions = new UiElement();
        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(34));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        actions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        var selectDeep = CreateTreeAction("Select Desktop", 200);
        selectDeep.Click += (_, _) =>
        {
            var desktop = tree.FindNode("desktop");
            if (desktop is null)
            {
                status.Text = "Desktop item is not in this tree";
                return;
            }
            tree.SelectedNode = desktop;
            tree.RevealSelectedNode();
        };
        var removeSelected = CreateTreeAction("Remove selected branch", 200);
        removeSelected.Click += (_, _) =>
        {
            if (tree.SelectedNode is { } selected && selected.Parent is { } parent)
                parent.RemoveNode(selected);
            else if (tree.SelectedNode is { } root)
                tree.RemoveNode(root);
        };
        actions.AddChild(selectDeep);
        actions.AddChild(removeSelected);

        var resetActions = new UiElement();
        resetActions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        resetActions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        resetActions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        resetActions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(34));
        resetActions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        resetActions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        var clear = CreateTreeAction("Clear tree", 200);
        clear.Click += (_, _) => tree.ClearNodes();
        var add = CreateTreeAction("Add item", 200);
        var nextRuntimeItem = 0;
        add.Click += (_, _) =>
        {
            string key;
            do
            {
                nextRuntimeItem++;
                key = $"runtime-item-{nextRuntimeItem}";
            }
            while (tree.FindNode(key) is not null);
            tree.AddNode(new TreeNode($"Runtime item {nextRuntimeItem}", key));
        };
        resetActions.AddChild(clear);
        resetActions.AddChild(add);

        slot.AddChild(status);
        slot.AddChild(actions);
        slot.AddChild(resetActions);
    }

    private (SplitContainer Split, ListView List) PopulateListDetailPage(UiInstance scope)
    {
        const double fullSplitHeight = 240;
        var slot = scope.Find<UiElement>("list-detail-slot")
            ?? throw new InvalidOperationException("The authored List + detail slot is missing.");
        var list = scope.Find<ListView>("records-list")
            ?? throw new InvalidOperationException("The authored records ListView is missing from its page.");
        if (!ReferenceEquals(list.Parent, slot))
            throw new InvalidOperationException("The authored records ListView is not inside its slot.");

        ListViewItem[] listItems = list.Items.ToArray();
        if (listItems.Length != 16)
            throw new InvalidOperationException("The authored records ListView must contain exactly 16 initial items.");
        var records = new List<ListDetailRecord>(listItems.Length);
        foreach (ListViewItem item in listItems)
        {
            IReadOnlyList<string> cells = item.Cells;
            if (cells.Count != 2)
                throw new InvalidOperationException("Each authored records ListView item must contain exactly two cells.");
            records.Add(new(cells[0], cells[1]));
        }

        slot.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        slot.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        slot.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(640));
        slot.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(356));
        slot.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(356));
        slot.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        slot.LocalStyle.Set(LayoutProperties.Gap, 8d);

        var split = new SplitContainer
        {
            Orientation = SplitOrientation.LeftRight,
            PreferredFirstSize = 220,
            FirstPaneMinimum = 120,
            SecondPaneMinimum = 200,
            DividerThickness = 8
        };
        try
        {
            split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(fullSplitHeight));
            split.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(fullSplitHeight));
            split.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            split.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            slot.AddChild(split);
        }
        catch
        {
            if (!split.IsDisposed && split.Parent is null) split.Dispose();
            throw;
        }

        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        list.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        list.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        // The initial LeftRight split has a definite cross-axis height before the page is laid out.
        SetListDetailHeight(list, fullSplitHeight);
        list.ViewportStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        list.ViewportStyle.Set(LayoutProperties.PaddingTop, 0d);
        list.ViewportStyle.Set(LayoutProperties.PaddingRight, 0d);
        list.ViewportStyle.Set(LayoutProperties.PaddingBottom, 0d);
        list.ViewportStyle.Set(LayoutProperties.PaddingLeft, 0d);
        try
        {
            if (!slot.RemoveChild(list))
                throw new InvalidOperationException("The authored records ListView could not be removed from its slot.");
            split.FirstPane.AddChild(list);
        }
        catch
        {
            if (!list.IsDisposed && list.Parent is null) list.Dispose();
            throw;
        }

        var details = new UiElement();
        details.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        details.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        details.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        details.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        details.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(240));
        details.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        details.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        details.LocalStyle.Set(LayoutProperties.Gap, 4d);

        var nameLabel = CreateListDetailLabel("Name");
        var nameField = CreateListDetailField();
        var descriptionLabel = CreateListDetailLabel("Description");
        var descriptionField = CreateListDetailField();
        descriptionField.IsReadOnly = true;
        var apply = CreateListDetailAction("Apply name", 120);
        var status = new Label { Text = "Select an item to view its details." };
        status.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        status.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        details.AddChild(nameLabel);
        details.AddChild(nameField);
        details.AddChild(descriptionLabel);
        details.AddChild(descriptionField);
        details.AddChild(apply);
        split.SecondPane.AddChild(details);

        foreach (UiElement pane in new[] { split.FirstPane, split.SecondPane })
        {
            pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            pane.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
            pane.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            pane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
            pane.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            pane.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        }

        var actions = new UiElement();
        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(640));
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(34));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        actions.LocalStyle.Set(LayoutProperties.Gap, 6d);
        var add = CreateListDetailAction("Add", 112);
        var remove = CreateListDetailAction("Remove selected", 128);
        var clear = CreateListDetailAction("Clear", 104);
        var selectLast = CreateListDetailAction("Select last", 112);
        var reveal = CreateListDetailAction("Reveal", 104);
        actions.AddChild(add);
        actions.AddChild(remove);
        actions.AddChild(clear);
        actions.AddChild(selectLast);
        actions.AddChild(reveal);

        var splitActions = new UiElement();
        splitActions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        splitActions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        splitActions.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        splitActions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        splitActions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(34));
        splitActions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        splitActions.LocalStyle.Set(LayoutProperties.Gap, 6d);
        bool splitIsNarrow = false;
        split.PreferredFirstSizeChanged += (_, _) => RefreshListDetailLayout();
        var rotate = CreateListDetailAction("Rotate split", 128);
        rotate.Click += (_, _) =>
        {
            splitIsNarrow = false;
            split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(fullSplitHeight));
            split.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(fullSplitHeight));
            bool leftRight = split.Orientation == SplitOrientation.TopBottom;
            split.Orientation = leftRight ? SplitOrientation.LeftRight : SplitOrientation.TopBottom;
            split.FirstPaneMinimum = leftRight ? 120 : 48;
            split.SecondPaneMinimum = leftRight ? 200 : 160;
            LayoutLength detailsHeight = LayoutLength.Pixels(leftRight ? fullSplitHeight : 158);
            details.LocalStyle.Set(LayoutProperties.Height, detailsHeight);
            details.LocalStyle.Set(LayoutProperties.FlexBasis, detailsHeight);
            double preference = leftRight ? 220 : 64;
            if (split.PreferredFirstSize != preference)
                split.PreferredFirstSize = preference;
            else
                RefreshListDetailLayout();
        };
        var resetSplit = CreateListDetailAction("Reset split size", 144);
        resetSplit.Click += (_, _) =>
        {
            split.PreferredFirstSize = split.Orientation == SplitOrientation.LeftRight ? 220 : 64;
        };
        var narrowSplit = CreateListDetailAction("Narrow / restore", 160);
        narrowSplit.Click += (_, _) =>
        {
            splitIsNarrow = !splitIsNarrow;
            if (split.Orientation == SplitOrientation.LeftRight)
            {
                split.LocalStyle.Set(LayoutProperties.Width, splitIsNarrow
                    ? LayoutLength.Pixels(400)
                    : LayoutLength.Percentage(100));
                split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(fullSplitHeight));
                split.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(fullSplitHeight));
            }
            else
            {
                split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
                split.LocalStyle.Set(LayoutProperties.Height,
                    LayoutLength.Pixels(splitIsNarrow ? 224 : fullSplitHeight));
                split.LocalStyle.Set(LayoutProperties.FlexBasis,
                    LayoutLength.Pixels(splitIsNarrow ? 224 : fullSplitHeight));
            }
            RefreshListDetailLayout();
        };
        splitActions.AddChild(rotate);
        splitActions.AddChild(resetSplit);
        splitActions.AddChild(narrowSplit);

        var recordsByItem = new Dictionary<ListViewItem, ListDetailRecord>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < listItems.Length; index++)
            recordsByItem.Add(listItems[index], records[index]);
        int nextRecordNumber = records.Count + 1;

        void RefreshDetails()
        {
            ListViewItem? selected = list.SelectedItem;
            if (selected is null || !recordsByItem.TryGetValue(selected, out ListDetailRecord? record))
            {
                nameField.Text = string.Empty;
                descriptionField.Text = string.Empty;
                nameField.IsEnabled = false;
                descriptionField.IsEnabled = false;
                apply.IsEnabled = false;
                status.Text = "Select an item to view its details.";
            }
            else
            {
                nameField.Text = record.Name;
                descriptionField.Text = record.Description;
                nameField.IsEnabled = true;
                descriptionField.IsEnabled = true;
                apply.IsEnabled = true;
                status.Text = $"Selected: {record.Name}";
            }
            remove.IsEnabled = selected is not null;
            clear.IsEnabled = list.Items.Count != 0;
            selectLast.IsEnabled = list.Items.Count != 0;
            reveal.IsEnabled = selected is not null;
            add.IsEnabled = list.Items.Count < 24;
        }

        list.SelectionChanged += (_, _) => RefreshDetails();
        apply.Click += (_, _) =>
        {
            if (list.SelectedItem is not { } selected || !recordsByItem.TryGetValue(selected, out ListDetailRecord? record))
                return;
            string newName = nameField.Text;
            try
            {
                selected.SetCellText(0, newName);
            }
            catch (ArgumentException)
            {
                status.Text = "Name was not applied. Use valid single-line text without control characters.";
                return;
            }
            record.Name = newName;
            status.Text = $"Applied: {record.Name}";
        };
        add.Click += (_, _) =>
        {
            if (list.Items.Count >= 24) return;
            var record = new ListDetailRecord($"Record {nextRecordNumber}", $"Details for record {nextRecordNumber}.");
            var item = new ListViewItem(new[] { record.Name, record.Description });
            recordsByItem.Add(item, record);
            list.AddItem(item);
            nextRecordNumber++;
            RefreshDetails();
        };
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is not { } selected) return;
            recordsByItem.Remove(selected);
            list.RemoveItem(selected);
            RefreshDetails();
        };
        clear.Click += (_, _) =>
        {
            recordsByItem.Clear();
            list.ClearItems();
            RefreshDetails();
        };
        selectLast.Click += (_, _) =>
        {
            IReadOnlyList<ListViewItem> items = list.Items;
            if (items.Count != 0) list.SelectedItem = items[^1];
        };
        reveal.Click += (_, _) => list.RevealSelectedItem();

        slot.AddChild(actions);
        slot.AddChild(splitActions);
        slot.AddChild(status);
        RefreshDetails();
        return (split, list);
    }

    private static void SetListDetailHeight(ListView list, double slotHeight)
    {
        const double horizontalScrollbarHeight = 14;
        LayoutLength height = LayoutLength.Pixels(slotHeight);
        LayoutLength viewportHeight = LayoutLength.Pixels(Math.Max(0, slotHeight - horizontalScrollbarHeight));
        SetIfChanged(list.LocalStyle, LayoutProperties.Height, height);
        SetIfChanged(list.LocalStyle, LayoutProperties.FlexBasis, height);
        SetIfChanged(list.ViewportStyle, LayoutProperties.Height, viewportHeight);

        static void SetIfChanged(LocalStyle style, StyleProperty<LayoutLength> property, LayoutLength value)
        {
            if (!style.TryGet(property, out LayoutLength current) || current != value)
                style.Set(property, value);
        }
    }

    private static Label CreateListDetailLabel(string text)
    {
        var label = new Label { Text = text };
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        return label;
    }

    private static TextBox CreateListDetailField()
    {
        var field = new TextBox();
        field.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        field.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        return field;
    }

    private static Button CreateListDetailAction(string text, double width)
    {
        var button = new Button(text);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        return button;
    }

    private sealed class ListDetailRecord(string name, string description)
    {
        internal string Description { get; } = description;
        internal string Name { get; set; } = name;
    }

    private static Button CreateTreeAction(string text, double width)
    {
        var button = new Button(text);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        return button;
    }
}
