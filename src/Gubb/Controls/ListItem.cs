namespace Gubb.Controls;

/// <summary>A single-line item owned by at most one <see cref="ListBox"/>.</summary>
/// <remarks>While inserted, read and change the item on its list's UI thread. Removing it, clearing the list or disposing the list detaches it.</remarks>
public sealed class ListItem
{
    private string _text;
    private ListBox? _listBox;
    private bool _isChecked;

    /// <summary>Creates a detached list item.</summary>
    /// <param name="text">The item's single-line display text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The text contains control characters, line separators, or malformed UTF-16.</exception>
    public ListItem(string text) => _text = ValidateText(text);

    /// <summary>Gets or sets the single-line text used for type-ahead and row semantics, and optionally displayed by an item's primary template label.</summary>
    /// <remarks>Changing the text of an inserted item updates its row immediately. Assigning the existing value does nothing. A template with no primary label leaves visible content under application control.</remarks>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The text contains control characters, line separators, or malformed UTF-16.</exception>
    public string Text
    {
        get { VerifyOwner(); return _text; }
        set
        {
            VerifyOwner();
            string valid = ValidateText(value);
            if (_text == valid) return;
            _listBox?.ValidateItemTextChange(this, valid);
            _text = valid;
            _listBox?.OnItemTextChanged(this);
        }
    }

    /// <summary>Gets the list that currently owns this item, or <see langword="null"/> while it is detached.</summary>
    public ListBox? ListBox { get { VerifyOwner(); return _listBox; } }

    /// <summary>Gets or sets the item's check state.</summary>
    /// <remarks>The value is retained even when the owning list hides check boxes. Changing it while attached raises <see cref="ListBox.ItemCheckedChanged"/>; assigning the current value does not.</remarks>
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
    internal void VerifyOwner() => _listBox?.VerifyOwnerThread();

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

/// <summary>Immutable old and new selections for a <see cref="ListBox"/>.</summary>
/// <remarks>The item lists are read-only copies in display order and do not change when the list changes later.</remarks>
public sealed class ListBoxSelectionChangedEventArgs : EventArgs
{
    /// <summary>Creates event data for a single-item selection change.</summary>
    /// <param name="oldItem">The formerly selected item, or <see langword="null"/>.</param>
    /// <param name="newItem">The newly selected item, or <see langword="null"/>.</param>
    public ListBoxSelectionChangedEventArgs(ListItem? oldItem, ListItem? newItem)
        : this(oldItem is null ? [] : [oldItem], newItem is null ? [] : [newItem]) { }
    internal ListBoxSelectionChangedEventArgs(IEnumerable<ListItem> oldItems, IEnumerable<ListItem> newItems)
    {
        OldItems = Array.AsReadOnly(oldItems.ToArray());
        NewItems = Array.AsReadOnly(newItems.ToArray());
    }
    /// <summary>Gets the selected items before the change, in display order.</summary>
    public IReadOnlyList<ListItem> OldItems { get; }
    /// <summary>Gets the selected items after the change, in display order.</summary>
    public IReadOnlyList<ListItem> NewItems { get; }
    /// <summary>Gets the first previously selected item, or <see langword="null"/> if the old selection was empty.</summary>
    public ListItem? OldItem => OldItems.FirstOrDefault();
    /// <summary>Gets the first newly selected item, or <see langword="null"/> if the new selection is empty.</summary>
    public ListItem? NewItem => NewItems.FirstOrDefault();
}

/// <summary>Describes a list item's check-state change.</summary>
/// <param name="item">The item whose check state changed.</param>
/// <param name="oldValue">The check state before the change.</param>
/// <param name="newValue">The check state after the change.</param>
public sealed class ListItemCheckedChangedEventArgs(ListItem item, bool oldValue, bool newValue) : EventArgs
{
    /// <summary>Gets the affected item.</summary>
    public ListItem Item { get; } = item;
    /// <summary>Gets the previous check state.</summary>
    public bool OldValue { get; } = oldValue;
    /// <summary>Gets the new check state.</summary>
    public bool NewValue { get; } = newValue;
}
