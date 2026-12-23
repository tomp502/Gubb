using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Shortcuts;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class DataGridFormSample
{
    private const int DepartmentColumn = 1;
    private const int NoteColumn = 2;
    private static readonly DataGridColumn[] Columns = [new("Name", 210), new("Department", 210), new("Note", 300)];
    private static readonly DataGridColumn[] BoundColumns =
        [new("Customer", 210), new("Units", 100), new("Price", 140), new("Total", 140)];
    private readonly DataGrid _grid;
    private readonly bool _large;
    private readonly DataGridColumn[] _displayColumns;
    private readonly PreparedUi _prepared;
    private readonly Label _status;
    private readonly Label _selectionStatus;
    private readonly CheckBox _commitOnClick;
    private readonly BoundFormModel? _boundModel;
    private readonly DataGridBinding<BoundRow>? _boundRows;
    private readonly DropDownListBinding<Plan>? _plans;
    private readonly IDisposable? _selectedPlan;
    private (int Row, int Column)? _temporaryLock;
    private int _cellChangeCount;

    internal UiRoot Root { get; } = new();

    internal DataGridFormSample(bool large = false, bool bound = false)
    {
        _large = large;
        _displayColumns = bound ? BoundColumns : large
            ? [new("Name", 210), new("Department", 210), new("Note", 600)]
            : Columns;
        const string resourceName = "Gubb.Playground.DataGridForm.data-grid-form.gubb";
        using var stream = typeof(DataGridFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The compiled DataGrid sample resource '{resourceName}' is missing.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        if (bound || large) description = WithColumns(description, _displayColumns, includeSeedRow: !bound);
        _prepared = CompiledUiLoader.Prepare(description, registry: registry);
        try
        {
            Root.SetStyleSheets([_prepared.StyleSheet]);
            Root.AddChild(_prepared.Instance);
            _grid = _prepared.Instance.Find<DataGrid>("data-grid") ?? throw new InvalidDataException("The compiled DataGrid is missing.");
            _status = _prepared.Instance.Find<Label>("data-grid-status") ?? throw new InvalidDataException("The DataGrid status label is missing.");
            _selectionStatus = _prepared.Instance.Find<Label>("data-grid-selection-status") ?? throw new InvalidDataException("The DataGrid selection label is missing.");
            _commitOnClick = _prepared.Instance.Find<CheckBox>("data-grid-commit-on-click") ?? throw new InvalidDataException("The DataGrid commit checkbox is missing.");
            if (bound)
            {
                var model = new BoundFormModel();
                _boundModel = model;
                _boundRows = UiBinding.BindItems(_grid, model.Rows, CreateBoundColumns(), row => row.Customer);
                Find<Label>("data-grid-instructions").Text =
                    "Select a Price, press Enter, edit, then Tab to commit. Use the Plan list to change the bound model.";
                (_plans, _selectedPlan) = PrepareBoundPlan(model);
                model.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(BoundFormModel.SelectedPlan)) ReportBoundModel();
                };
                _grid.CellChanged += (_, _) => ReportBoundModel();
                Find<Button>("data-grid-commit-pending").Click += (_, _) => _grid.TryCommitEdit();
                ReportBoundModel();
                return;
            }

            int rowCount = large ? 10_000 : 16;
            _grid.SetRows(Enumerable.Range(1, rowCount).Select(index => (IReadOnlyList<string>)[
                $"Person {index:00}", index % 2 == 0 ? "Research" : "Design", "Edit this cell with the keyboard"]));
            var addRow = Find<Button>("data-grid-add-row");
            var removeSelected = Find<Button>("data-grid-remove-selected");
            var replaceRows = Find<Button>("data-grid-replace-rows");
            var setLockedCell = Find<Button>("data-grid-set-locked-department");
            var commitPending = Find<Button>("data-grid-commit-pending");
            var removeDrafted = Find<Button>("data-grid-remove-drafted");
            var removeAboveDraft = Find<Button>("data-grid-remove-above-draft");

            _grid.SetCellReadOnly(0, DepartmentColumn, true);
            _grid.CommitOnCellClick = false;
            _commitOnClick.CheckedChanged += (_, args) => _grid.CommitOnCellClick = args.IsChecked;
            _grid.CellValidating += (_, args) =>
            {
                if (args.Column != NoteColumn || !string.Equals(args.DraftText, "reject", StringComparison.Ordinal)) return;
                args.Reject("The Note 'reject' is reserved to demonstrate rejected edits.");
                ReportAction("Rejected Note 'reject'.", _cellChangeCount);
            };
            _grid.CellChanged += (_, args) =>
            {
                int previousCount = _cellChangeCount++;
                ReportAction($"Changed {DescribeCell((args.Row, args.Column))}.", previousCount);
            };

            addRow.Click += (_, _) =>
            {
                int previousCount = _cellChangeCount;
                if (!CommitPendingEdit()) return;
                ClearTemporaryLock();
                int number = _grid.RowCount + 1;
                _grid.AddRow([$"New person {number:00}", "Operations", "New row"]);
                if (number == 1) _grid.SetCellReadOnly(0, DepartmentColumn, true);
                ReportAction($"Added {DescribeRow(number - 1)}.", previousCount);
            };
            removeSelected.Click += (_, _) =>
            {
                int previousCount = _cellChangeCount;
                if (_grid.SelectedCell is not { } selected)
                {
                    ReportAction("Select a cell in the row to remove.", previousCount);
                    return;
                }
                if (!CommitPendingEdit()) return;
                string removed = DescribeRow(selected.Row);
                RemoveRow(selected.Row);
                if (selected.Row == 0 && _grid.RowCount > 0) _grid.SetCellReadOnly(0, DepartmentColumn, true);
                ReportAction($"Removed {removed}.", previousCount);
            };
            replaceRows.Click += (_, _) =>
            {
                int previousCount = _cellChangeCount;
                ClearTemporaryLock();
                _grid.SetRows([
                    (IReadOnlyList<string>)["New sample", "Research", "Replacement row"],
                    ["Second sample", "Design", "The first Department cell is locked"]
                ]);
                _grid.SetCellReadOnly(0, DepartmentColumn, true);
                ReportAction("Replaced rows.", previousCount);
            };
            setLockedCell.Click += (_, _) =>
            {
                int previousCount = _cellChangeCount;
                if (_grid.RowCount == 0 || !_grid.IsCellReadOnly(0, DepartmentColumn) || _temporaryLock == (0, DepartmentColumn))
                {
                    ReportAction("There is no permanently locked Department cell in the current rows.", previousCount);
                    return;
                }
                _grid.SetCellText(0, DepartmentColumn, "Facilities");
                ReportAction($"Set the locked Department in {DescribeRow(0)} to 'Facilities'.", previousCount);
            };
            commitPending.Click += (_, _) =>
            {
                bool hadPendingEdit = _grid.HasPendingEdit;
                int previousCount = _cellChangeCount;
                if (CommitPendingEdit())
                    ReportAction(hadPendingEdit ? "Pending edit committed." : "There is no pending edit.", previousCount);
            };
            removeDrafted.Click += (_, _) => RemoveWhileEditing(preceding: false);
            removeAboveDraft.Click += (_, _) => RemoveWhileEditing(preceding: true);

            ReportAction("Choose a cell to edit.", _cellChangeCount);
        }
        catch
        {
            _prepared.Dispose();
            throw;
        }
    }

    private static CompiledUiDescription WithColumns(CompiledUiDescription description, DataGridColumn[] columns, bool includeSeedRow = true)
    {
        string model = JsonSerializer.Serialize(new
        {
            columns = columns.Select(column => new { header = column.Header, width = column.Width }).ToArray(),
            rows = includeSeedRow
                ? new[] { new[] { "Person 01", "Design", "Edit this cell with the keyboard" } }
                : Array.Empty<string[]>()
        });
        CompiledNodeDefinition[] nodes = description.Nodes.Select(node =>
        {
            if (node.Id != "data-grid") return node;
            CompiledPropertyValue[] properties = node.Properties.Select(property => property.Key == "model"
                ? new CompiledPropertyValue("model", CompiledValue.From(model))
                : property).ToArray();
            return new CompiledNodeDefinition(node.Kind, node.Id, node.Tag, node.Classes, properties,
                node.InlineStyle, node.Content, node.Events, node.IsInstanceBoundary);
        }).ToArray();
        return new CompiledUiDescription(nodes, description.Rules, description.RootNodeIndex, description.SourceMap);
    }

    private static IReadOnlyList<DataGridColumnBinding<BoundRow>> CreateBoundColumns()
    {
        var customer = new UiSourceProperty<BoundRow, string>(nameof(BoundRow.Customer), row => row.Customer);
        var units = new UiSourceProperty<BoundRow, int>(nameof(BoundRow.Units), row => row.Units);
        var price = new UiWritableSourceProperty<BoundRow, decimal>(nameof(BoundRow.Price), row => row.Price,
            (row, value) => row.Price = value);
        var total = new UiSourceProperty<BoundRow, decimal>(nameof(BoundRow.Total), row => row.Total);
        return
        [
            DataGridColumnBinding<BoundRow>.ReadOnly(customer, value => value),
            DataGridColumnBinding<BoundRow>.ReadOnly(units, value => value.ToString(CultureInfo.InvariantCulture)),
            DataGridColumnBinding<BoundRow>.Editable(price, FormatMoney, ParseMoney),
            DataGridColumnBinding<BoundRow>.ReadOnly(total, FormatMoney)
        ];
    }

    private (DropDownListBinding<Plan> Plans, IDisposable SelectedPlan) PrepareBoundPlan(BoundFormModel model)
    {
        UiElement rowActions = Find<UiElement>("data-grid-row-actions");
        if (_prepared.Instance.RemoveChild(rowActions)) rowActions.Dispose();

        UiElement editActions = Find<UiElement>("data-grid-edit-actions");
        foreach (string id in new[]
        {
            "data-grid-commit-on-click", "data-grid-commit-on-click-label",
            "data-grid-remove-drafted", "data-grid-remove-above-draft"
        })
        {
            UiElement control = Find<UiElement>(id);
            if (editActions.RemoveChild(control)) control.Dispose();
        }

        var selector = new DropDownList([]) { Id = "data-grid-bound-plan" };
        editActions.AddChild(selector);
        DropDownListBinding<Plan> plans = UiBinding.BindItems(selector, model.Plans, plan => new DropDownOption(plan.Name, plan.Id));
        IDisposable selectedPlan = UiBinding.BindSelectedValue(plans, model,
            new UiWritableSourceProperty<BoundFormModel, string?>(nameof(BoundFormModel.SelectedPlan),
                source => source.SelectedPlan, (source, value) => source.SelectedPlan = value));
        return (plans, selectedPlan);
    }

    private static (decimal Value, string? Error) ParseMoney(string text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value)
            ? (value, null)
            : (0, "Enter a price as a decimal number.");

    private static string FormatMoney(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private void ReportBoundModel()
    {
        BoundFormModel? model = _boundModel;
        if (model is null) return;
        _status.Text = "Model: " + string.Join("; ", model.Rows.Select(row =>
            $"{row.Customer} = {row.Units} × {FormatMoney(row.Price)} = {FormatMoney(row.Total)}")) +
            $"; Plan={model.SelectedPlan ?? "none"}";
    }

    private T Find<T>(string id) where T : UiElement =>
        _prepared.Instance.Find<T>(id) ?? throw new InvalidDataException($"The compiled DataGrid control '{id}' is missing.");

    internal void AttachWindow(UiWindow window)
    {
        IDisposable shortcut = Hotkeys.Register(window, new(Hotkey.F6), ToggleDraftLock);
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        window.Closed += (_, _) =>
        {
            try { shortcut.Dispose(); }
            finally
            {
                try { testing?.Dispose(); }
                finally
                {
                    try { DisposeBindings(); }
                    finally { _prepared.Dispose(); }
                }
            }
        };
    }

    private void DisposeBindings()
    {
        try { _selectedPlan?.Dispose(); }
        finally
        {
            try { _plans?.Dispose(); }
            finally { _boundRows?.Dispose(); }
        }
    }

    private void ToggleDraftLock()
    {
        int previousCount = _cellChangeCount;
        if (_temporaryLock is { } locked)
        {
            ClearTemporaryLock();
            ReportAction($"Unlocked {DescribeCell(locked)}.", previousCount);
            return;
        }
        if (DraftCell() is not { } cell || _grid.IsCellReadOnly(cell.Row, cell.Column))
        {
            ReportAction("Begin editing a cell to lock it with F6.", previousCount);
            return;
        }
        _grid.SetCellReadOnly(cell.Row, cell.Column, true);
        _temporaryLock = cell;
        ReportAction($"Locked {DescribeCell(cell)}.", previousCount);
    }

    private void RemoveWhileEditing(bool preceding)
    {
        int previousCount = _cellChangeCount;
        if (DraftCell() is not { } draft)
        {
            ReportAction("Begin editing a cell before using a draft row action.", previousCount);
            return;
        }
        int row = preceding ? draft.Row - 1 : draft.Row;
        if (row < 0)
        {
            ReportAction("The drafted row is already the first row.", previousCount);
            return;
        }
        string action = preceding
            ? $"Removed {DescribeRow(row)} above the draft in {DescribeCell(draft)}."
            : $"Removed drafted {DescribeCell(draft)}, committed text '{_grid.GetCellText(draft.Row, draft.Column)}'.";
        RemoveRow(row);
        ReportAction(action, previousCount);
    }

    private (int Row, int Column)? DraftCell() =>
        _grid.HasPendingEdit && _grid.SelectedCell is { } selected && (uint)selected.Row < (uint)_grid.RowCount
            ? selected : null;

    private void RemoveRow(int row)
    {
        ClearTemporaryLock();
        _grid.RemoveRow(row);
    }

    private void ClearTemporaryLock()
    {
        if (_temporaryLock is not { } locked) return;
        // Retire the coordinate before rows move or are replaced.
        _temporaryLock = null;
        _grid.SetCellReadOnly(locked.Row, locked.Column, false);
    }

    private bool CommitPendingEdit()
    {
        int previousCount = _cellChangeCount;
        if (_grid.TryCommitEdit()) return true;
        if (!_grid.HasPendingEdit) ReportAction("The edit could not be committed.", previousCount);
        return false;
    }

    private void ReportAction(string action, int previousCount)
    {
        _status.Text = _large
            ? $"CellChanged total {_cellChangeCount}. {action}"
            : $"CellChanged +{_cellChangeCount - previousCount}. {action}";
        string pending = _grid.HasPendingEdit ? "yes" : "no";
        _selectionStatus.Text = _grid.SelectedCell is { } selected
            ? $"After action: pending edit {pending}. Selected {DescribeCell(selected)}. Committed text '{_grid.GetCellText(selected.Row, selected.Column)}'."
            : $"After action: pending edit {pending}. No selected cell.";
    }

    private string DescribeCell((int Row, int Column) cell) =>
        $"{DescribeRow(cell.Row)}, {_displayColumns[cell.Column].Header}";

    private string DescribeRow(int row) => $"row {row + 1} ({_grid.GetCellText(row, 0)})";

}

internal sealed class BoundFormModel : INotifyPropertyChanged
{
    private string? _selectedPlan = "basic";

    internal List<BoundRow> Rows { get; } = [new("Acme", 2, 5m), new("Northwind", 3, 4m)];
    internal List<Plan> Plans { get; } = [new("basic", "Basic"), new("priority", "Priority")];
    public event PropertyChangedEventHandler? PropertyChanged;

    internal string? SelectedPlan
    {
        get => _selectedPlan;
        set
        {
            if (StringComparer.Ordinal.Equals(_selectedPlan, value)) return;
            _selectedPlan = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedPlan)));
        }
    }
}

internal sealed class BoundRow(string customer, int units, decimal price) : INotifyPropertyChanged
{
    private decimal _price = price;

    internal string Customer { get; } = customer;
    internal int Units { get; } = units;
    internal decimal Price
    {
        get => _price;
        set
        {
            if (_price == value) return;
            _price = value;
            PropertyChanged?.Invoke(this, new(nameof(Price)));
        }
    }
    internal decimal Total => Units * Price;
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record Plan(string Id, string Name);
