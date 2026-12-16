using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Globalization;

namespace Gubb.Playground;

internal sealed class ListViewFormSample : IDisposable
{
    private readonly PreparedUi _prepared;
    private bool _nameAscending;
    private bool _categoryAscending;
    internal UiRoot Root { get; } = new();

    internal ListViewFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        using var stream = typeof(ListViewFormSample).Assembly.GetManifestResourceStream("Gubb.Playground.ListView.list-view.gubb")
            ?? throw new InvalidOperationException("The compiled ListView sample shell is missing.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream, registry), registry: registry);
        try
        {
            Root.SetStyleSheets([_prepared.StyleSheet]);
            Root.AddChild(_prepared.Instance);
            var list = Find<ListView>("listview");
            list.LocalStyle.Clear(LayoutProperties.Width);
            list.CheckBoxes = true;
            list.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(210));
            var selection = Find<Label>("list-view-selection");
            var columnWidths = Find<Label>("listview-column-widths");
            var sortOrder = Find<Label>("listview-sort-order");
            var checkedSummary = Find<Label>("list-view-checked");
            var processed = Find<Label>("list-view-used");
            var readWidths = Find<Button>("listview-read-widths");
            var toggleCheckMode = Find<Button>("list-view-toggle-check-mode");
            var useChecked = Find<Button>("list-view-use-checked");
            var toggleSelectionMode = Find<Button>("list-view-toggle-selection-mode");
            var selectBatch = Find<Button>("list-view-select-batch");
            var removeSelected = Find<Button>("list-view-remove-selected");
            var useSelected = Find<Button>("list-view-use-selected");

            void RefreshSelectionSummary() => selection.Text = FormatSelectedItems("Selected", list.SelectedItems);

            list.SelectionChanged += (_, args) =>
            {
                selection.Text = FormatSelectedItems("Selected", args.NewItems);
            };
            list.ColumnClicked += (_, args) =>
            {
                bool ascending = args.ColumnIndex switch
                {
                    0 => _nameAscending = !_nameAscending,
                    1 => _categoryAscending = !_categoryAscending,
                    _ => true
                };
                int columnIndex = args.ColumnIndex;
                list.SortItems((left, right) =>
                {
                    string leftValue = left.Cells[columnIndex];
                    string rightValue = right.Cells[columnIndex];
                    return ascending
                        ? StringComparer.Ordinal.Compare(leftValue, rightValue)
                        : StringComparer.Ordinal.Compare(rightValue, leftValue);
                });
                string columnName = columnIndex == 0 ? "Name" : "Category";
                sortOrder.Text = $"Sorted by {columnName} ({(ascending ? "ascending" : "descending")})";
                RefreshSelectionSummary();
            };
            list.ItemCheckedChanged += (_, _) =>
                checkedSummary.Text = FormatCheckedItems("Checked", list.Items);
            readWidths.Click += (_, _) => columnWidths.Text =
                $"Column widths: {string.Join(", ", list.CurrentColumnWidths.Select(width => width.ToString("G", CultureInfo.InvariantCulture)))}";
            toggleCheckMode.Click += (_, _) =>
            {
                list.CheckBoxes = !list.CheckBoxes;
                toggleCheckMode.Caption = list.CheckBoxes ? "Hide check markers" : "Show check markers";
            };
            useChecked.Click += (_, _) => processed.Text = FormatCheckedRows("Used checked", list.Items);
            toggleSelectionMode.Click += (_, _) =>
            {
                list.SelectionMode = list.SelectionMode == ListViewSelectionMode.Single
                    ? ListViewSelectionMode.Extended
                    : ListViewSelectionMode.Single;
                toggleSelectionMode.Caption = list.SelectionMode == ListViewSelectionMode.Single
                    ? "Use extended selection"
                    : "Use single selection";
                RefreshSelectionSummary();
            };
            selectBatch.Click += (_, _) =>
            {
                if (list.SelectionMode == ListViewSelectionMode.Single)
                {
                    list.SelectionMode = ListViewSelectionMode.Extended;
                    toggleSelectionMode.Caption = "Use single selection";
                }
                list.SetSelectedItems(list.Items.Where((_, index) => index % 5 is 1 or 3).ToArray());
                RefreshSelectionSummary();
            };
            removeSelected.Click += (_, _) =>
            {
                ListViewItem[] selected = list.SelectedItems.ToArray();
                foreach (ListViewItem item in selected)
                    list.RemoveItem(item);
                checkedSummary.Text = FormatCheckedItems("Checked", list.Items);
            };
            useSelected.Click += (_, _) => processed.Text = FormatSelectedItems("Used selected", list.SelectedItems);

            (string Name, string Category)[] rows =
            [
                ("Alpha", "Fruit"), ("Alpine", "Region"), ("Amber", "Colour"), ("Beta", "Letter"),
                ("Bravo", "Code word"), ("Cedar", "Tree"), ("Delta", "Letter"), ("Echo", "Code word"),
                ("Foxtrot", "Code word"), ("Garden", "Place"), ("Harbour", "Place"), ("Island", "Landform"),
                ("Juniper", "Tree"), ("Kestrel", "Bird"), ("Lemon", "Fruit"), ("Maple", "Tree"),
                ("North", "Direction"), ("Olive", "Fruit"), ("Pine", "Tree"), ("Quartz", "Mineral"),
                ("River", "Landform"), ("Silver", "Colour"), ("Willow", "Tree"), ("Zebra", "Animal")
            ];
            foreach ((string name, string category) in rows)
                list.AddItem(new ListViewItem([name, category]));

            checkedSummary.Text = FormatCheckedItems("Checked", list.Items);
            selection.Text = FormatSelectedItems("Selected", list.SelectedItems);
        }
        catch
        {
            _prepared.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Root.Dispose();
        _prepared.Dispose();
    }

    private T Find<T>(string id) where T : UiElement =>
        _prepared.Instance.Find<T>(id) ?? throw new InvalidOperationException($"The compiled ListView sample control '{id}' is missing.");

    private static string FormatCheckedItems(string prefix, IEnumerable<ListViewItem> items)
    {
        string[] checkedNames = items.Where(item => item.IsChecked).Select(item => item.Cells[0]).ToArray();
        return checkedNames.Length == 0 ? $"{prefix}: none" : $"{prefix}: {string.Join(", ", checkedNames)}";
    }

    private static string FormatCheckedRows(string prefix, IEnumerable<ListViewItem> items)
    {
        string[] checkedRows = items.Where(item => item.IsChecked)
            .Select(item => $"{item.Cells[0]} ({item.Cells[1]})")
            .ToArray();
        return checkedRows.Length == 0 ? $"{prefix}: none" : $"{prefix}: {string.Join(", ", checkedRows)}";
    }

    private static string FormatSelectedItems(string prefix, IEnumerable<ListViewItem> items)
    {
        string[] selectedNames = items.Select(item => item.Cells[0]).ToArray();
        if (selectedNames.Length == 0) return $"{prefix} (0): none";
        string preview = string.Join(", ", selectedNames.Take(3));
        if (selectedNames.Length > 3) preview += ", …";
        return $"{prefix} ({selectedNames.Length}): {preview}";
    }

}
