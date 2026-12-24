using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Gubb.Controls;
using Gubb.Notifications;

namespace Gubb.JobsDesk;

[NotifyChanges]
internal sealed partial class QuoteLine(string description, int quantity, decimal unitPrice)
{
    [Notify]
    public partial string Description { get; set; } = description;

    [Notify]
    public partial int Quantity { get; set; } = quantity;

    [Notify]
    public partial decimal UnitPrice { get; set; } = unitPrice;

    [DependsOn(nameof(Quantity), nameof(UnitPrice))]
    public decimal Amount => Quantity * UnitPrice;
}

[NotifyChanges]
internal sealed partial class QuoteDraft : IDisposable
{
    internal const int MaximumLineCount = 10_000;

    private ObservableCollection<QuoteLine> _lines;

    internal QuoteCustomer Customer { get; }
    public string CustomerId => Customer.Id;
    public string CustomerName => Customer.Name;
    internal IReadOnlyList<QuoteLine> Lines => _lines;

    [Notify]
    public partial string TotalText { get; set; }

    [Notify]
    public partial bool IsEmpty { get; set; }

    [Notify]
    public partial bool IsDirty { get; set; }

    internal decimal Total => _lines.Sum(line => line.Amount);
    internal bool CanAddLine => _lines.Count < MaximumLineCount;

    private QuoteDraft(QuoteCustomer customer, IEnumerable<QuoteLine> lines)
    {
        Customer = customer;
        _lines = new ObservableCollection<QuoteLine>(lines);
        foreach (QuoteLine line in _lines) line.PropertyChanged += OnLineChanged;
        _lines.CollectionChanged += OnLinesChanged;
        TotalText = FormatAmount(Total);
        IsEmpty = _lines.Count == 0;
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
        _lines.Add(new QuoteLine(string.Empty, 1, 0m));
    }

    internal bool RemoveLine(QuoteLine line) => _lines.Remove(line);

    internal void MarkSaved() => IsDirty = false;

    public void Dispose()
    {
        _lines.CollectionChanged -= OnLinesChanged;
        foreach (QuoteLine line in _lines) line.PropertyChanged -= OnLineChanged;
    }

    internal void ReplaceLines(IEnumerable<QuoteLine> lines)
    {
        var replacement = new ObservableCollection<QuoteLine>(lines);
        _lines.CollectionChanged -= OnLinesChanged;
        foreach (QuoteLine line in _lines) line.PropertyChanged -= OnLineChanged;
        _lines = replacement;
        foreach (QuoteLine line in _lines) line.PropertyChanged += OnLineChanged;
        _lines.CollectionChanged += OnLinesChanged;
        IsEmpty = _lines.Count == 0;
        TotalText = FormatAmount(Total);
        IsDirty = false;
        RaisePropertyChanged(nameof(Lines));
    }

    internal static string FormatAmount(decimal amount) =>
        amount.ToString("C2", CultureInfo.GetCultureInfo("en-GB"));

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.OldItems is not null)
            foreach (QuoteLine line in args.OldItems.Cast<QuoteLine>()) line.PropertyChanged -= OnLineChanged;
        if (args.NewItems is not null)
            foreach (QuoteLine line in args.NewItems.Cast<QuoteLine>()) line.PropertyChanged += OnLineChanged;

        IsEmpty = _lines.Count == 0;
        TotalText = FormatAmount(Total);
        IsDirty = true;
        RaisePropertyChanged(nameof(CanAddLine));
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(QuoteLine.Amount))
            TotalText = FormatAmount(Total);

        IsDirty = true;
    }

    private void RaisePropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed class QuoteCustomer(string id, string name)
{
    internal string Id { get; } = id;
    internal string Name { get; } = name;
}

[NotifyChanges]
internal sealed partial class JobsDeskModel : IDisposable
{
    private readonly IReadOnlyList<QuoteDraft> _drafts;
    private readonly Func<bool> _commitEdit;
    private readonly Action _save;
    private readonly Action _open;
    private QuoteDraft _current;

    public JobsDeskModel(IReadOnlyList<QuoteDraft> drafts, Func<bool> commitEdit, Action save, Action open)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        if (drafts.Count == 0) throw new ArgumentException("At least one quote draft is required.", nameof(drafts));
        ArgumentNullException.ThrowIfNull(commitEdit);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(open);

        _drafts = drafts;
        _current = drafts[0];
        _commitEdit = commitEdit;
        _save = save;
        _open = open;
        _current.PropertyChanged += OnCurrentDraftChanged;
    }

    public IReadOnlyList<QuoteDraft> Customers => _drafts;
    public IReadOnlyList<DataGridColumnBinding<QuoteLine>> Columns { get; } = CreateColumns();
    public IReadOnlyList<QuoteLine> Lines => _current.Lines;
    public string TotalText => _current.TotalText;
    public bool IsEmpty => _current.IsEmpty;
    public bool HasLines => !_current.IsEmpty;
    internal QuoteDraft CurrentDraft => _current;

    public void Dispose()
    {
        _current.PropertyChanged -= OnCurrentDraftChanged;
        foreach (QuoteDraft draft in _drafts) draft.Dispose();
    }

    public string? CustomerId
    {
        get => _current.Customer.Id;
        set
        {
            if (IsFileActionPending) return;
            if (value is null) return;
            if (string.Equals(value, _current.Customer.Id, StringComparison.Ordinal)) return;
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

    [DependsOn(nameof(IsFileActionPending))]
    public bool CanAddLine => !IsFileActionPending && _current.CanAddLine;

    [DependsOn(nameof(IsFileActionPending))]
    public bool CanChangeLines => !IsFileActionPending;

    [Command(CanExecute = nameof(CanAddLine))]
    private void AddLine()
    {
        if (!CommitPendingEdit()) return;
        _current.AddLine();
    }

    [Command(CanExecute = nameof(CanRemoveLine))]
    private void RemoveLine()
    {
        if (!CommitPendingEdit()) return;
        QuoteLine? line = SelectedLine;
        if (line is null || !_current.Lines.Contains(line)) return;
        _current.RemoveLine(line);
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
        if (ReferenceEquals(draft, _current))
            return;

        _current.PropertyChanged -= OnCurrentDraftChanged;
        _current = draft;
        _current.PropertyChanged += OnCurrentDraftChanged;
        RaisePropertyChanged(nameof(CustomerId));
        RaisePropertyChanged(nameof(Lines));
        RaisePropertyChanged(nameof(TotalText));
        RaisePropertyChanged(nameof(IsEmpty));
        RaisePropertyChanged(nameof(HasLines));
        RaisePropertyChanged(nameof(CanAddLine));
    }

    private void OnCurrentDraftChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(QuoteDraft.Lines))
        {
            RaisePropertyChanged(nameof(Lines));
            RaisePropertyChanged(nameof(CanAddLine));
        }
        if (args.PropertyName == nameof(QuoteDraft.CanAddLine)) RaisePropertyChanged(nameof(CanAddLine));
        if (args.PropertyName == nameof(QuoteDraft.IsEmpty))
        {
            RaisePropertyChanged(nameof(IsEmpty));
            RaisePropertyChanged(nameof(HasLines));
        }
        if (args.PropertyName == nameof(QuoteDraft.TotalText))
            RaisePropertyChanged(args.PropertyName);
    }

    private void RaisePropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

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
