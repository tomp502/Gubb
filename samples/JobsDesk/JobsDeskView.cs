using System.Globalization;
using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.JobsDesk;

internal sealed class JobsDeskView : IDisposable
{
    private const int DescriptionColumn = 0;
    private const int QuantityColumn = 1;
    private const int UnitPriceColumn = 2;
    private const int AmountColumn = 3;
    private const int ColumnCount = 4;
    private const double MinimumViewportHeight = 1;
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly DropDownList _customer;
    private readonly UiElement _lineSlot;
    private readonly Label _total;
    private readonly Label _empty;
    private readonly Label _validationMessage;
    private readonly DataGrid _grid;
    private QuoteDraft _draft;

    internal JobsDeskView(IReadOnlyList<QuoteDraft> drafts)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        if (drafts.Count == 0) throw new ArgumentException("At least one quote draft is required.", nameof(drafts));
        _draft = drafts[0];
        PreparedUi? prepared = null;
        try
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Gubb.JobsDesk.jobs-desk.gubb")
                ?? throw new InvalidOperationException("The embedded compiled Jobs Desk UI resource is missing.");
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            prepared = CompiledUiLoader.PrepareForRoot(_root, description,
                new Dictionary<string, EventHandler>(StringComparer.Ordinal)
                {
                    ["add-line"] = (_, _) => AddLine(),
                    ["remove-line"] = (_, _) => RemoveSelectedLine()
                });
            _prepared = prepared;
            _root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
            _root.SetStyleSheets([prepared.StyleSheet]);
            _root.AddChild(prepared.Instance);

            UiInstance ui = prepared.Instance;
            _customer = ui.Find<DropDownList>("customer")
                ?? throw new InvalidOperationException("The authored Jobs Desk customer picker is missing.");
            if (!_customer.ReplaceOptions(drafts.Select(draft =>
                    new DropDownOption(draft.Customer.Name, draft.Customer.Id)), 0))
                throw new InvalidOperationException("The Jobs Desk customer options changed while being initialised.");
            _lineSlot = ui.Find<UiElement>("line-slot")
                ?? throw new InvalidOperationException("The authored Jobs Desk line viewport slot is missing.");
            _empty = ui.Find<Label>("empty-state")
                ?? throw new InvalidOperationException("The authored Jobs Desk empty-state label is missing.");
            _total = ui.Find<Label>("quote-total")
                ?? throw new InvalidOperationException("The authored Jobs Desk total label is missing.");
            _validationMessage = ui.Find<Label>("validation-message")
                ?? throw new InvalidOperationException("The authored Jobs Desk validation message is missing.");
            _grid = ui.Find<DataGrid>("line-grid")
                ?? throw new InvalidOperationException("The authored Jobs Desk data grid is missing.");
            _grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
            _grid.CommitOnCellClick = true;
            _customer.SelectionChanged += (_, args) =>
            {
                if (args.NewValue is null || args.NewValue == _draft.Customer.Id) return;
                QuoteDraft? selected = drafts.FirstOrDefault(draft => draft.Customer.Id == args.NewValue);
                if (selected is not null) ShowDraft(selected);
            };
            _grid.CellValidating += (_, args) => ValidateCell(args);
            _grid.CellChanged += (_, args) => ApplyCellChange(args);
            PopulateGrid(_draft);
            UpdateEmptyState();
            UpdateSummary();
        }
        catch
        {
            try { _root.Dispose(); }
            finally { prepared?.Dispose(); }
            throw;
        }
    }

    internal UiRoot Root => _root;

    internal void MeasureViewportHeight()
    {
        if (!_root.TryGetLayoutBounds(_lineSlot, out LayoutBox box)) return;
        double height = box.ContentBox.Height;
        if (!double.IsFinite(height)) return;
        _grid.SetAllocatedHeight(Math.Max(MinimumViewportHeight, height));
    }

    private void AddLine()
    {
        if (!_grid.TryCommitEdit()) return;
        QuoteLine line = _draft.AddLine();
        _grid.AddRow(ToCells(line));
        SetAmountReadOnly(_grid.RowCount - 1);
        UpdateEmptyState();
        ClearMessage();
        UpdateSummary();
    }

    private void RemoveSelectedLine()
    {
        if (_grid.SelectedCell is not (int row, _) || (uint)row >= (uint)_draft.Lines.Count)
        {
            ShowSelectionCue();
            return;
        }
        ClearMessage();
        if (!_grid.TryCommitEdit()) return;
        QuoteLine line = _draft.Lines[row];
        _draft.RemoveLine(line);
        _grid.RemoveRow(row);
        UpdateEmptyState();
        ClearMessage();
        UpdateSummary();
    }

    private void ShowDraft(QuoteDraft draft)
    {
        _draft = draft;
        PopulateGrid(draft);
        ClearMessage();
        UpdateSummary();
        UpdateEmptyState();
    }

    private void PopulateGrid(QuoteDraft draft)
    {
        _grid.SetRows(draft.Lines.Select(ToCells));
        for (int row = 0; row < draft.Lines.Count; row++) SetAmountReadOnly(row);
    }

    private void SetAmountReadOnly(int row) => _grid.SetCellReadOnly(row, AmountColumn, true);

    private static IReadOnlyList<string> ToCells(QuoteLine line) =>
    [
        line.Description,
        line.Quantity.ToString(CultureInfo.InvariantCulture),
        NumericTextFormat(line.UnitPrice),
        QuoteDraft.FormatAmount(line.Amount)
    ];

    private static string NumericTextFormat(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private void ValidateCell(DataGridCellValidatingEventArgs args)
    {
        if ((uint)args.Row >= (uint)_draft.Lines.Count || (uint)args.Column >= ColumnCount)
        {
            args.Reject("This quote line is no longer available.");
            return;
        }

        if (args.Column == AmountColumn)
        {
            args.Reject("Line amounts are calculated from quantity and unit price.");
            return;
        }

        if (args.Column == QuantityColumn &&
            (!TryParseQuantity(args.DraftText, out decimal quantity) || quantity < 1 || quantity > 10_000))
        {
            args.Reject("Use a whole quantity from 1 to 10,000.");
            return;
        }

        if (args.Column == UnitPriceColumn &&
            (SignificantFractionDigits(args.DraftText) > 2 || !TryParseDecimal(args.DraftText, out decimal price) || price < 0 || price > 1_000_000))
            args.Reject("Use a price from £0.00 to £1,000,000.00 with up to two decimal places.");
    }

    private void ApplyCellChange(DataGridCellChangedEventArgs args)
    {
        if (args.Column == AmountColumn || (uint)args.Row >= (uint)_draft.Lines.Count) return;
        QuoteLine line = _draft.Lines[args.Row];
        switch (args.Column)
        {
            case DescriptionColumn:
                line.Description = args.NewText;
                break;
            case QuantityColumn:
                if (!TryParseQuantity(args.NewText, out decimal quantity) || quantity < 1 || quantity > 10_000) return;
                line.Quantity = (int)quantity;
                break;
            case UnitPriceColumn:
                if (SignificantFractionDigits(args.NewText) > 2 || !TryParseDecimal(args.NewText, out decimal price) || price < 0 || price > 1_000_000) return;
                line.UnitPrice = price;
                break;
            default:
                return;
        }

        _grid.SetCellText(args.Row, AmountColumn, QuoteDraft.FormatAmount(line.Amount));
        ClearMessage();
        UpdateSummary();
    }

    private static bool TryParseDecimal(string text, out decimal value)
    {
        value = 0;
        if (text.Length == 0) return false;
        int start = text[0] is '+' or '-' ? 1 : 0;
        if (start == text.Length) return false;
        bool decimalSeen = false;
        bool digitSeen = false;
        for (int index = start; index < text.Length; index++)
        {
            char character = text[index];
            if (character is >= '0' and <= '9')
            {
                digitSeen = true;
                continue;
            }
            if (character == '.' && !decimalSeen)
            {
                decimalSeen = true;
                continue;
            }
            return false;
        }
        return digitSeen && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value);
    }

    private static int SignificantFractionDigits(string text)
    {
        int point = text.IndexOf('.');
        if (point < 0) return 0;
        int end = text.Length;
        while (end > point + 1 && text[end - 1] == '0') end--;
        return end - point - 1;
    }

    private static bool TryParseQuantity(string text, out decimal value)
    {
        value = 0;
        return SignificantFractionDigits(text) == 0 && TryParseDecimal(text, out value);
    }

    private void UpdateEmptyState()
    {
        bool empty = _draft.Lines.Count == 0;
        _empty.LocalStyle.Set(LayoutProperties.Display, empty ? LayoutDisplay.Block : LayoutDisplay.None);
        _grid.LocalStyle.Set(LayoutProperties.Display, empty ? LayoutDisplay.None : LayoutDisplay.Block);
    }

    private void ShowSelectionCue()
    {
        _validationMessage.Text = "Select a line to remove.";
        _validationMessage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
    }

    private void ClearMessage()
    {
        _validationMessage.Text = string.Empty;
        _validationMessage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
    }

    private void UpdateSummary() => _total.Text = QuoteDraft.FormatAmount(_draft.Total);

    public void Dispose() => _root.Dispose();
}
