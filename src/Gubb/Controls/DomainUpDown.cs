using System.Collections.ObjectModel;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A single-selection control for stepping through a list of strings.</summary>
/// <remarks>The owned child controls are implementation details; application code should not mutate them through <see cref="UiElement.Children"/>.</remarks>
public sealed class DomainUpDown : UiElement
{
    private readonly TextBox _editor;
    private readonly Button _previousButton;
    private readonly Button _nextButton;
    private ReadOnlyCollection<string> _items;
    private int _selectedIndex;
    private long _revision;
    private bool _partsReleased;
    private EventHandler<DomainUpDownSelectionChangedEventArgs>? _selectionChanged;

    public DomainUpDown(IEnumerable<string> items, int selectedIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = Array.AsReadOnly(Array.Empty<string>());
        _selectedIndex = -1;
        string[] snapshot = EnumerateItems(items, () => _revision);
        ValidateIndex(selectedIndex, snapshot.Length, nameof(selectedIndex));
        _items = Array.AsReadOnly(snapshot);
        _selectedIndex = selectedIndex;

        Tag = "input";

        _editor = new TextBox { IsReadOnly = true, SizeInCharacters = 10 };
        StepperPartConfiguration.ConfigureEditor(_editor);
        _previousButton = CreateButton("Previous");
        _nextButton = CreateButton("Next");
        Add(_editor);
        Add(_previousButton);
        Add(_nextButton);
        _previousButton.Click += OnPrevious;
        _nextButton.Click += OnNext;
        RegisterBeforeDispose(ReleaseParts);
        _editor.Text = SelectedText ?? string.Empty;
    }

    public IReadOnlyList<string> Items { get { VerifyPublicAccess(); return _items; } }
    public int SelectedIndex
    {
        get { VerifyPublicAccess(); return _selectedIndex; }
        set
        {
            VerifyPublicAccess();
            ValidateIndex(value, _items.Count, nameof(value));
            Commit(_items, value);
        }
    }
    public string? SelectedItem { get { VerifyPublicAccess(); return SelectedText; } }

    public event EventHandler<DomainUpDownSelectionChangedEventArgs> SelectionChanged
    {
        add { VerifyPublicAccess(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    public void SetItems(IEnumerable<string> items, int selectedIndex = -1)
    {
        VerifyPublicAccess();
        ArgumentNullException.ThrowIfNull(items);
        long revision = _revision;
        long attachmentVersion = AttachmentVersion;
        string[] snapshot = EnumerateItems(items, () => _revision);
        if (_revision != revision) throw new InvalidOperationException("The DomainUpDown changed while its items were being enumerated.");
        VerifyPublicAccess();
        if (AttachmentVersion != attachmentVersion) throw new InvalidOperationException("The DomainUpDown moved while its items were being enumerated.");
        ValidateIndex(selectedIndex, snapshot.Length, nameof(selectedIndex));
        Commit(Array.AsReadOnly(snapshot), selectedIndex);
    }

    internal bool IsEditor(TextBox editor) => ReferenceEquals(_editor, editor);
    internal bool IsSpinner(Button button) => ReferenceEquals(_previousButton, button) || ReferenceEquals(_nextButton, button);
    internal long Revision => _revision;
    internal bool OwnsPart(Control control) => control is TextBox textBox && IsEditor(textBox) ||
        control is Button button && IsSpinner(button);
    internal TextBox Editor => _editor;
    internal bool PartsAlive => !_partsReleased && !_editor.IsDisposed && !_previousButton.IsDisposed && !_nextButton.IsDisposed;

    internal bool HandleDomainKey(NumericKey key)
    {
        VerifyOwnerThread();
        if (key == NumericKey.Up) { Move(-1); return true; }
        if (key == NumericKey.Down) { Move(+1); return true; }
        return false;
    }

    private string? SelectedText => _selectedIndex < 0 ? null : _items[_selectedIndex];

    private void Commit(ReadOnlyCollection<string> items, int index)
    {
        string? oldText = SelectedText;
        int oldIndex = _selectedIndex;
        string? newText = index < 0 ? null : items[index];
        bool selectionChanged = oldIndex != index || !string.Equals(oldText, newText, StringComparison.Ordinal);
        if (!selectionChanged && ReferenceEquals(items, _items)) return;

        _items = items;
        _selectedIndex = index;
        long revision = unchecked(++_revision);
        DomainUpDownSelectionChangedEventArgs? args = selectionChanged
            ? new DomainUpDownSelectionChangedEventArgs(oldIndex, oldText, index, newText) : null;
        EventHandler<DomainUpDownSelectionChangedEventArgs>? handler = selectionChanged ? _selectionChanged : null;
        if (!PartsAlive || IsDisposed) return;
        _editor.Text = newText ?? string.Empty;
        if (!selectionChanged || handler is null) return;
        foreach (EventHandler<DomainUpDownSelectionChangedEventArgs> callback in handler.GetInvocationList())
        {
            if (revision != _revision || IsDisposed || !PartsAlive) return;
            callback(this, args!);
        }
    }

    private void Move(int direction)
    {
        if (IsDisposed || _partsReleased || !PartsAlive || !IsEnabled) return;
        if (_items.Count == 0) return;
        int next = _selectedIndex < 0 ? (direction > 0 ? 0 : _items.Count - 1) : _selectedIndex + direction;
        if (next < 0 || next >= _items.Count) return;
        SelectedIndex = next;
    }

    private void OnPrevious(object? sender, EventArgs e) => Move(-1);
    private void OnNext(object? sender, EventArgs e) => Move(+1);

    private void VerifyPublicAccess()
    {
        VerifyOwnerThread();
        if (IsDisposed || _partsReleased || !PartsAlive) throw new ObjectDisposedException(nameof(DomainUpDown));
    }

    private static Button CreateButton(string name)
    {
        var button = new Button(name == "Previous" ? "<" : ">");
        StepperPartConfiguration.ConfigureButton(button, name);
        return button;
    }

    private static string[] EnumerateItems(IEnumerable<string> items, Func<long> currentRevision)
    {
        long revision = currentRevision();
        var result = new List<string>();
        foreach (string? item in items)
        {
            if (currentRevision() != revision)
                throw new InvalidOperationException("The DomainUpDown changed while its items were being enumerated.");
            if (item is null) throw new ArgumentException("Items cannot contain null.", nameof(items));
            ValidateText(item, nameof(items));
            result.Add(item);
        }
        if (currentRevision() != revision)
            throw new InvalidOperationException("The DomainUpDown changed while its items were being enumerated.");
        return result.ToArray();
    }

    internal static void ValidateText(string text, string parameterName)
    {
        DropDownOption.ValidateUtf16(text, parameterName);
        if (text.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new ArgumentException("An item must be single-line and contain no control characters.", parameterName);
    }

    private static void ValidateIndex(int index, int count, string parameterName)
    {
        if (index < -1 || index >= count) throw new ArgumentOutOfRangeException(parameterName);
    }

    private void ReleaseParts()
    {
        if (_partsReleased) return;
        _partsReleased = true;
        _selectionChanged = null;
        if (!_previousButton.IsDisposed) _previousButton.Click -= OnPrevious;
        if (!_nextButton.IsDisposed) _nextButton.Click -= OnNext;
        UiElement.ReleaseOwnedPart(this, _editor);
        UiElement.ReleaseOwnedPart(this, _previousButton);
        UiElement.ReleaseOwnedPart(this, _nextButton);
    }

    protected override void DisposeCore() => ReleaseParts();
}

public sealed class DomainUpDownSelectionChangedEventArgs(int oldIndex, string? oldItem, int newIndex, string? newItem) : EventArgs
{
    public int OldIndex { get; } = oldIndex;
    public string? OldItem { get; } = oldItem;
    public int NewIndex { get; } = newIndex;
    public string? NewItem { get; } = newItem;
}
