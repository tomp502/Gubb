using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Gubb.Controls;
using Gubb.Notifications;

namespace Gubb.JobsDesk;

[NotifyChanges]
internal sealed partial class QuoteLine
{
    private bool _isDirty;

    internal QuoteLine(string description, int quantity, decimal unitPrice)
    {
        Description = description;
        Quantity = quantity;
        UnitPrice = unitPrice;
        PropertyChanged += MarkChanged;
    }

    [Notify]
    public partial string Description { get; set; }

    [Notify]
    public partial int Quantity { get; set; }

    [Notify]
    public partial decimal UnitPrice { get; set; }

    [DependsOn(nameof(Quantity), nameof(UnitPrice))]
    public decimal Amount => Quantity * UnitPrice;

    internal bool IsDirty => _isDirty;

    internal void MarkSaved() => _isDirty = false;

    private void MarkChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Description) or nameof(Quantity) or nameof(UnitPrice))
            _isDirty = true;
    }
}

[NotifyChanges]
internal sealed partial class QuoteDraft
{
    internal const int MaximumLineCount = 10_000;

    private bool _hasCollectionChanges;

    internal QuoteCustomer Customer { get; }
    public string CustomerId => Customer.Id;
    public string CustomerName => Customer.Name;
    [Notify]
    private partial ObservableCollection<QuoteLine> EditableLines { get; set; } = [];

    [DependsOn(nameof(EditableLines))]
    internal IReadOnlyList<QuoteLine> Lines => EditableLines;

    [DependsOnItems(nameof(EditableLines), nameof(QuoteLine.Amount))]
    internal decimal Total => EditableLines.Sum(line => line.Amount);

    [DependsOn(nameof(Total))]
    public string TotalText => FormatAmount(Total);

    [DependsOnItems(nameof(EditableLines))]
    public bool IsEmpty => EditableLines.Count == 0;

    [DependsOnItems(nameof(EditableLines))]
    internal bool CanAddLine => EditableLines.Count < MaximumLineCount;

    internal bool IsDirty => _hasCollectionChanges || EditableLines.Any(line => line.IsDirty);

    private QuoteDraft(QuoteCustomer customer, IEnumerable<QuoteLine> lines)
    {
        Customer = customer;
        EditableLines = new ObservableCollection<QuoteLine>(lines);
    }

    internal static IReadOnlyList<QuoteDraft> CreateSamples() => Array.AsReadOnly(new[]
    {
        new QuoteDraft(new QuoteCustomer("customer-001", "Alder & Finch"),
        [
            new QuoteLine("Call-out", 2, 12.50m),
            new QuoteLine("Inner tubes", 2, 5.95m),
            new QuoteLine("Stainless brake cables", 2, 3.25m),
            new QuoteLine("Cable housing (m)", 2, 2.10m),
            new QuoteLine("Brake pads (pair)", 1, 8.50m),
            new QuoteLine("Rim tape", 2, 2.75m),
            new QuoteLine("Cable ferrules", 4, 0.30m),
            new QuoteLine("Cable ends", 2, 0.25m),
            new QuoteLine("Frame clips", 3, 0.55m)
        ]),
        new QuoteDraft(new QuoteCustomer("customer-002", "Northstar Studio"),
        [new QuoteLine("Site visit", 1, 45m), new QuoteLine("Materials", 2, 8.50m)]),
        new QuoteDraft(new QuoteCustomer("customer-003", "Morrow & Co"),
        [new QuoteLine("Survey", 1, 32m)])
    });

    internal void AddLine()
    {
        if (!CanAddLine) return;
        EditableLines.Add(new QuoteLine(string.Empty, 1, 0m));
        _hasCollectionChanges = true;
    }

    internal bool RemoveLine(QuoteLine line)
    {
        bool removed = EditableLines.Remove(line);
        if (removed) _hasCollectionChanges = true;
        return removed;
    }

    internal void MarkSaved()
    {
        _hasCollectionChanges = false;
        foreach (QuoteLine line in EditableLines) line.MarkSaved();
    }

    internal void ReplaceLines(IEnumerable<QuoteLine> lines)
    {
        EditableLines = new ObservableCollection<QuoteLine>(lines);
        MarkSaved();
    }

    internal static string FormatAmount(decimal amount) =>
        amount.ToString("C2", CultureInfo.GetCultureInfo("en-GB"));

}

internal sealed class QuoteCustomer(string id, string name)
{
    internal string Id { get; } = id;
    internal string Name { get; } = name;
}

[NotifyChanges]
internal sealed partial class JobsDeskModel
{
    private readonly IReadOnlyList<QuoteDraft> _drafts;
    private readonly Func<bool> _commitEdit;
    private readonly Action _save;
    private readonly Action _open;


    public JobsDeskModel(IReadOnlyList<QuoteDraft> drafts, Func<bool> commitEdit, Action save, Action open)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        if (drafts.Count == 0) throw new ArgumentException("At least one quote draft is required.", nameof(drafts));
        ArgumentNullException.ThrowIfNull(commitEdit);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(open);

        _drafts = drafts;
        CurrentDraft = drafts[0];
        _commitEdit = commitEdit;
        _save = save;
        _open = open;
    }

    public IReadOnlyList<QuoteDraft> Customers => _drafts;
    public IReadOnlyList<DataGridColumnBinding<QuoteLine>> Columns { get; } = CreateColumns();
    [Notify]
    internal partial QuoteDraft CurrentDraft { get; private set; }

    [DependsOnChild(nameof(CurrentDraft), nameof(QuoteDraft.Lines))]
    public IReadOnlyList<QuoteLine> Lines => CurrentDraft.Lines;

    [DependsOnChild(nameof(CurrentDraft), nameof(QuoteDraft.TotalText))]
    public string TotalText => CurrentDraft.TotalText;

    [DependsOnChild(nameof(CurrentDraft), nameof(QuoteDraft.IsEmpty))]
    public bool IsEmpty => CurrentDraft.IsEmpty;

    [DependsOn(nameof(IsEmpty))]
    public bool HasLines => !IsEmpty;

    public string? CustomerId
    {
        get => CurrentDraft.Customer.Id;
        set
        {
            if (IsFileActionPending) return;
            if (value is null) return;
            if (string.Equals(value, CurrentDraft.Customer.Id, StringComparison.Ordinal)) return;
            QuoteDraft? next = FindDraft(value);
            if (next is null || !_commitEdit()) return;
            ShowDraft(next);
        }
    }

    [Notify]
    public partial QuoteLine? SelectedLine { get; set; }

    [Notify]
    public partial bool IsFileActionPending { get; set; }

    [DependsOn(nameof(SelectedLine), nameof(IsFileActionPending))]
    public bool CanRemoveLine => SelectedLine is not null && !IsFileActionPending;

    [DependsOnChild(nameof(CurrentDraft), nameof(QuoteDraft.CanAddLine))]
    [DependsOn(nameof(IsFileActionPending))]
    public bool CanAddLine => !IsFileActionPending && CurrentDraft.CanAddLine;

    [DependsOn(nameof(IsFileActionPending))]
    public bool CanChangeLines => !IsFileActionPending;

    [Command(CanExecute = nameof(CanAddLine))]
    private void AddLine()
    {
        if (!CommitPendingEdit()) return;
        CurrentDraft.AddLine();
    }

    [Command(CanExecute = nameof(CanRemoveLine))]
    private void RemoveLine()
    {
        if (!CommitPendingEdit()) return;
        QuoteLine? line = SelectedLine;
        if (line is null || !CurrentDraft.Lines.Contains(line)) return;
        CurrentDraft.RemoveLine(line);
        SelectedLine = null;
    }

    [Command(CanExecute = nameof(CanChangeLines))]
    private void Save() => _save();

    [Command(CanExecute = nameof(CanChangeLines))]
    private void Open() => _open();

    internal void SetFileActionPending(bool pending) => IsFileActionPending = pending;

    internal bool CommitPendingEdit() => _commitEdit();

    internal QuoteDraft? FindDraft(string customerId) =>
        _drafts.FirstOrDefault(draft => string.Equals(draft.Customer.Id, customerId, StringComparison.Ordinal));

    internal void ShowDraft(QuoteDraft draft, IEnumerable<QuoteLine>? replacementLines = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        SelectedLine = null;
        if (replacementLines is not null) draft.ReplaceLines(replacementLines);
        if (ReferenceEquals(draft, CurrentDraft))
            return;

        CurrentDraft = draft;
        __RaisePropertyChanged(nameof(CustomerId));
    }

    private static IReadOnlyList<DataGridColumnBinding<QuoteLine>> CreateColumns()
    {
        static (T Value, string? Error) Accept<T>(T value) => (value, null);
        static (T Value, string? Error) Reject<T>(string message) => (default!, message);

        return Array.AsReadOnly<DataGridColumnBinding<QuoteLine>>
        ([
            DataGridColumnBinding<QuoteLine>.Editable(
                new UiWritableSourceProperty<QuoteLine, string>(nameof(QuoteLine.Description), line => line.Description,
                    (line, value) => line.Description = value), static value => value,
                text => Accept(text)),
            DataGridColumnBinding<QuoteLine>.Editable(
                new UiWritableSourceProperty<QuoteLine, int>(nameof(QuoteLine.Quantity), line => line.Quantity,
                    (line, value) => line.Quantity = value), static value => value.ToString(CultureInfo.InvariantCulture),
                text => TryParseQuantity(text, out int value) ? Accept(value) : Reject<int>("Use a whole quantity from 1 to 10,000.")),
            DataGridColumnBinding<QuoteLine>.Editable(
                new UiWritableSourceProperty<QuoteLine, decimal>(nameof(QuoteLine.UnitPrice), line => line.UnitPrice,
                    (line, value) => line.UnitPrice = value), static value => value.ToString("0.##", CultureInfo.InvariantCulture),
                text => TryParsePrice(text, out decimal value) ? Accept(value) :
                    Reject<decimal>("Use a price from £0.00 to £1,000,000.00 with up to two decimal places.")),
            DataGridColumnBinding<QuoteLine>.ReadOnly(
                new UiSourceProperty<QuoteLine, decimal>(nameof(QuoteLine.Amount), line => line.Amount), QuoteDraft.FormatAmount)
        ]);
    }

    internal static bool TryParseQuantity(string text, out int value)
    {
        value = 0;
        if (!TryParseDecimal(text, out decimal parsed) || parsed < 1 || parsed > 10_000 ||
            SignificantFractionDigits(text) != 0) return false;
        value = (int)parsed;
        return true;
    }

    internal static bool TryParsePrice(string text, out decimal value)
    {
        value = 0;
        if (!TryParseDecimal(text, out decimal parsed) || parsed < 0 || parsed > 1_000_000 ||
            SignificantFractionDigits(text) > 2) return false;
        value = parsed;
        return true;
    }

    private static bool TryParseDecimal(string text, out decimal value)
    {
        value = 0;
        if (text.Length == 0) return false;
        foreach (char character in text)
            if (!char.IsAsciiDigit(character) && character is not ('.' or '+' or '-')) return false;

        return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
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
}
