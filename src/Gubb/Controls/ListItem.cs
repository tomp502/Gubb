namespace Gubb.Controls;

/// <summary>A single-line item owned by at most one <see cref="ListBox"/>.</summary>
public sealed class ListItem
{
    private string _text;
    private ListBox? _listBox;
    private bool _isChecked;

    public ListItem(string text) => _text = ValidateText(text);

    public string Text
    {
        get { VerifyOwner(); return _text; }
        set
        {
            VerifyOwner();
            string valid = ValidateText(value);
            if (_text == valid) return;
            _text = valid;
            _listBox?.OnItemTextChanged(this);
        }
    }

    public ListBox? ListBox { get { VerifyOwner(); return _listBox; } }

    public bool IsChecked
    {
        get { VerifyOwner(); return _isChecked; }
        set
        {
            VerifyOwner();
            if (_isChecked == value) return;
            bool oldValue = _isChecked;
            _isChecked = value;
            _listBox?.OnItemCheckedChanged(this, oldValue, value);
        }
    }

    internal ListBox? RawListBox { get => _listBox; set => _listBox = value; }
    internal string RawText { get => _text; set => _text = value; }
    internal bool RawIsChecked => _isChecked;
    internal void VerifyOwner() => _listBox?.VerifyListThread();

    private static string ValidateText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (char.IsControl(value) || value is '\u2028' or '\u2029')
                throw new ArgumentException("List item text must be a single line without control characters.", nameof(text));
            if (char.IsHighSurrogate(value))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[++i]))
                    throw new ArgumentException("List item text must contain well-formed UTF-16.", nameof(text));
            }
            else if (char.IsLowSurrogate(value))
                throw new ArgumentException("List item text must contain well-formed UTF-16.", nameof(text));
        }
        return text;
    }
}

public sealed class ListBoxSelectionChangedEventArgs : EventArgs
{
    public ListBoxSelectionChangedEventArgs(ListItem? oldItem, ListItem? newItem)
        : this(oldItem is null ? [] : [oldItem], newItem is null ? [] : [newItem]) { }
    internal ListBoxSelectionChangedEventArgs(IEnumerable<ListItem> oldItems, IEnumerable<ListItem> newItems)
    {
        OldItems = Array.AsReadOnly(oldItems.ToArray());
        NewItems = Array.AsReadOnly(newItems.ToArray());
    }
    public IReadOnlyList<ListItem> OldItems { get; }
    public IReadOnlyList<ListItem> NewItems { get; }
    public ListItem? OldItem => OldItems.FirstOrDefault();
    public ListItem? NewItem => NewItems.FirstOrDefault();
}

public sealed class ListItemCheckedChangedEventArgs(ListItem item, bool oldValue, bool newValue) : EventArgs
{
    public ListItem Item { get; } = item;
    public bool OldValue { get; } = oldValue;
    public bool NewValue { get; } = newValue;
}
