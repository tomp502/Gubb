using System.Collections.ObjectModel;
using System.ComponentModel;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class ListBoxFormSample : IDisposable
{
    private sealed class ListBoxEntry(string name) : INotifyPropertyChanged
    {
        private bool _renamed;

        internal string Name => _renamed ? name + " (updated)" : name;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void ToggleName()
        {
            _renamed = !_renamed;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    private readonly PreparedUi _prepared;
    internal UiRoot Root { get; } = new();

    internal IDisposable AttachWindow(UiWindow window) => TreeListThemeCycler.Attach(window, Find<Label>("list-box-theme"));

    internal ListBoxFormSample()
    {
        var registry = CompiledUiRegistry.CreateDefault();
        using var stream = typeof(ListBoxFormSample).Assembly.GetManifestResourceStream("Gubb.Playground.ListBox.list-box.gubb")
            ?? throw new InvalidOperationException("The compiled ListBox sample shell is missing.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream, registry), registry: registry);
        try
        {
            Root.SetStyleSheets([_prepared.StyleSheet]);
            Root.AddChild(_prepared.Instance);

            string[] names =
            [
                "Alpha", "Alpine", "Amber", "Beta", "Bravo", "Cedar", "Delta", "Echo",
                "Foxtrot", "Garden", "Harbour", "Island", "Juniper", "Kestrel", "Lemon",
                "Maple", "North", "Olive", "Pine", "Quartz", "River", "Silver", "Willow", "Zebra"
            ];
            var source = new ObservableCollection<ListBoxEntry>(names.Select(static name => new ListBoxEntry(name)));
            var list = Find<ListBox>("list-box-control");
            list.CheckBoxes = true;
            var selection = Find<Label>("list-box-selection");
            var checkedSummary = Find<Label>("list-box-checked");
            var processed = Find<Label>("list-box-used");
            var useChecked = Find<Button>("list-box-use-checked");
            var useSelected = Find<Button>("list-box-use-selected");
            var setSelection = Find<Button>("list-box-set-selection");
            var removeSelection = Find<Button>("list-box-remove-selection");
            var moveSelectedUp = Find<Button>("list-box-move-selected-up");
            var selectionMode = Find<Button>("list-box-selection-mode");
            var renameFirst = Find<Button>("list-box-rename-first");
            _ = UiBinding.BindItemText(list, source, nameof(ListBoxEntry.Name), item => item.Name);
            list.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(250));
            list.SelectionChanged += (_, args) => selection.Text = FormatSelectedItems(args.NewItems);
            list.ItemCheckedChanged += (_, _) => checkedSummary.Text = FormatCheckedItems("Checked", list.Items);
            useChecked.Click += (_, _) => processed.Text = FormatCheckedItems("Used", list.Items);
            useSelected.Click += (_, _) =>
            {
                IReadOnlyList<ListItem> selectedSnapshot = list.SelectedItems;
                processed.Text = FormatSelectedItems("Used selected", selectedSnapshot);
            };
            setSelection.Click += (_, _) =>
            {
                IReadOnlyList<ListItem> items = list.Items;
                list.SetSelectedItems(items.Take(list.SelectionMode == ListBoxSelectionMode.Single ? 1 : 3));
                selection.Text = FormatSelectedItems(list.SelectedItems);
            };
            removeSelection.Click += (_, _) =>
            {
                HashSet<ListItem> selected = new(list.SelectedItems, ReferenceEqualityComparer.Instance);
                IReadOnlyList<ListItem> items = list.Items;
                for (int index = items.Count - 1; index >= 0; index--)
                    if (selected.Contains(items[index])) source.RemoveAt(index);
                checkedSummary.Text = FormatCheckedItems("Checked", list.Items);
                selection.Text = FormatSelectedItems(list.SelectedItems);
            };
            moveSelectedUp.Click += (_, _) =>
            {
                HashSet<ListItem> selected = new(list.SelectedItems, ReferenceEqualityComparer.Instance);
                for (int index = 1; index < list.Items.Count; index++)
                {
                    IReadOnlyList<ListItem> items = list.Items;
                    if (selected.Contains(items[index]) && !selected.Contains(items[index - 1]))
                        source.Move(index, index - 1);
                }
                checkedSummary.Text = FormatCheckedItems("Checked", list.Items);
                selection.Text = FormatSelectedItems(list.SelectedItems);
            };
            selectionMode.Click += (_, _) =>
            {
                list.SelectionMode = list.SelectionMode == ListBoxSelectionMode.Single
                    ? ListBoxSelectionMode.Extended
                    : ListBoxSelectionMode.Single;
                selectionMode.Caption = $"Selection mode: {list.SelectionMode}";
                selection.Text = FormatSelectedItems(list.SelectedItems);
            };
            renameFirst.Click += (_, _) =>
            {
                if (source.Count != 0) source[0].ToggleName();
            };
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
        _prepared.Instance.Find<T>(id) ?? throw new InvalidOperationException($"The compiled ListBox sample control '{id}' is missing.");

    private static string FormatSelectedItems(IEnumerable<ListItem> items) => FormatSelectedItems("Selected", items);

    private static string FormatSelectedItems(string prefix, IEnumerable<ListItem> items)
    {
        string[] names = items.Select(item => item.Text).ToArray();
        return names.Length == 0 ? $"{prefix}: none" : $"{prefix} ({names.Length}): {string.Join(", ", names)}";
    }

    private static string FormatCheckedItems(string prefix, IEnumerable<ListItem> items)
    {
        string[] checkedNames = items.Where(item => item.IsChecked).Select(item => item.Text).ToArray();
        return checkedNames.Length == 0 ? $"{prefix}: none" : $"{prefix}: {string.Join(", ", checkedNames)}";
    }
}
