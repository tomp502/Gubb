using System.Globalization;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A button that opens a drawn calendar for choosing one date.</summary>
public sealed partial class DatePicker : UiElement
{
    private readonly Button _button;
    private DateOnly? _selectedDate;
    private string? _displayFormat;
    private readonly DateOnly _initialDate;
    private DateOnly _minimumDate = DateOnly.MinValue, _maximumDate = DateOnly.MaxValue;
    private long _revision, _selectedDateRevision, _operation, _registration, _enabledTraversal;
    private Action? _cancel;
    private EventHandler<CalendarSelectionChangedEventArgs>? _selectionChanged;

    public DatePicker(DateOnly initialDate)
    {
        _initialDate = initialDate;
        _selectedDate = initialDate;
        Tag = "date-picker";
        _button = new Button(Format(initialDate, null));
        _button.SetFrameworkThemeFace(false);
        Add(_button);
    }

    public DateOnly? SelectedDate
    {
        get { VerifyUsable(); return _selectedDate; }
        set
        {
            VerifyUsable();
            if (value is { } date && (date < _minimumDate || date > _maximumDate)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_selectedDate == value) return;
            long op = unchecked(++_operation), revision = _revision, attachment = AttachmentVersion;
            CancelPicker();
            if (!Current(op, revision, attachment) || HasDetachingSubtree()) return;
            Publish(value, op);
        }
    }

    /// <summary>Gets or sets the invariant DateOnly format used in the button caption. Null uses yyyy-MM-dd.</summary>
    public string? DisplayFormat
    {
        get { VerifyUsable(); return _displayFormat; }
        set
        {
            VerifyUsable();
            if (string.Equals(_displayFormat, value, StringComparison.Ordinal)) return;
            if (value is not null) ValidateDisplayFormat(value);
            _displayFormat = value;
            RefreshCaption();
        }
    }

    public DateOnly MinimumDate { get { VerifyUsable(); return _minimumDate; } }
    public DateOnly MaximumDate { get { VerifyUsable(); return _maximumDate; } }
    public event EventHandler<CalendarSelectionChangedEventArgs> SelectionChanged
    { add { VerifyUsable(); _selectionChanged += value; } remove { VerifyUsable(); _selectionChanged -= value; } }

    public void SetRange(DateOnly minimumDate, DateOnly maximumDate)
    {
        VerifyUsable();
        if (minimumDate > maximumDate) throw new ArgumentException("The minimum date must not exceed the maximum date.");
        if (_minimumDate == minimumDate && _maximumDate == maximumDate) return;
        long op = unchecked(++_operation), revision = _revision, attachment = AttachmentVersion;
        CancelPicker();
        if (!Current(op, revision, attachment) || HasDetachingSubtree()) return;
        DateOnly? old = _selectedDate;
        DateOnly? next = old is { } selected && (selected < minimumDate || selected > maximumDate) ? null : old;
        _minimumDate = minimumDate; _maximumDate = maximumDate; _selectedDate = next;
        unchecked { _revision++; }
        if (old != next) unchecked { _selectedDateRevision++; }
        PublishState(old, next, op);
    }

    internal Button Part => _button;
    internal bool PartsAlive => !IsDisposed && !_button.IsDisposed && _button.Parent == this && InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _button);
    internal bool HasCompiledInitialDateState(DateOnly expected, bool requireFresh) => !IsDisposed && !OwnerThreadId.HasValue &&
        (!requireFresh || Parent is null && Tag == "date-picker" && Id is null && Classes.Count == 0 && InlineStyle.Declarations.Count == 0) &&
        _displayFormat is null && _initialDate == expected && _selectedDate == expected && _minimumDate == DateOnly.MinValue && _maximumDate == DateOnly.MaxValue &&
        _revision == 0 && _operation == 0 && _registration == 0 && _enabledTraversal == 0 && _cancel is null && PartsAlive &&
        IsEnabled && !IsHovered && !IsFocused && !IsActive && _button.Caption == Format(expected, null) && _button.IsEnabled &&
        _button.IsTabStop && !_button.IsPressed && !_button.IsHovered && !_button.IsFocused && !_button.IsActive &&
        (!requireFresh || _button.Id is null && _button.Classes.Count == 0 && _button.InlineStyle.Declarations.Count == 0);
    internal long ValueRevision => _revision;
    internal long SelectedDateRevision => _selectedDateRevision;
    internal DateOnly OpeningDate => _selectedDate is { } selected ? Clamp(selected) : Clamp(_initialDate);
    internal bool TryCommit(DateOnly date, long expectedRevision)
    {
        VerifyUsable();
        if (date < _minimumDate || date > _maximumDate) return false;
        if (_revision != expectedRevision || !PartsAlive || HasDetachingSubtree()) return false;
        if (_selectedDate == date) return true;
        long op = unchecked(++_operation);
        long attachment = AttachmentVersion;
        Publish(date, op);
        return Current(op, _revision, attachment) && _selectedDate == date;
    }
    internal IDisposable RegisterPickerCancellation(Action cancel)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(cancel);
        long registration = unchecked(++_registration);
        CancelPicker();
        if (registration != _registration || _cancel is not null) return NoopLease.Instance;
        _cancel = cancel;
        return new Lease(this, cancel, registration);
    }
    internal override void OnEnabledChanged(bool previous, bool current)
    {
        long enabledTraversal = unchecked(++_enabledTraversal);
        unchecked { _operation++; }
        long attachment = AttachmentVersion;
        if (previous && !current) CancelPicker();
        if (enabledTraversal == _enabledTraversal && !IsDisposed && attachment == AttachmentVersion &&
            PartsAlive && !HasDetachingSubtree()) _button.IsEnabled = current;
    }
    internal override void OnDetaching() { CancelPicker(); base.OnDetaching(); }
    protected override void DisposeCore()
    {
        CancelPicker(); _selectionChanged = null;
        UiElement.ReleaseOwnedPart(this, _button);
        base.DisposeCore();
    }

    private void Publish(DateOnly? value, long op)
    {
        DateOnly? old = _selectedDate;
        _selectedDate = value;
        unchecked { _revision++; _selectedDateRevision++; }
        PublishState(old, value, op);
    }
    private void PublishState(DateOnly? old, DateOnly? value, long op)
    {
        long revision = _revision, attachment = AttachmentVersion;
        if (!PartsAlive || op != _operation || HasDetachingSubtree()) return;
        RefreshCaption();
        if (!Current(op, revision, attachment)) return;
        NotifyChanged(UiChangeKind.State | UiChangeKind.Layout);
        if (!Current(op, revision, attachment)) return;
        if (old == value || _selectionChanged is not { } handlers) return;
        var args = new CalendarSelectionChangedEventArgs(old, value);
        foreach (EventHandler<CalendarSelectionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (!Current(op, revision, attachment)) return;
            handler(this, args);
            if (!Current(op, revision, attachment)) return;
        }
    }
    private void CancelPicker() { Action? cancel = _cancel; _cancel = null; cancel?.Invoke(); }
    private bool Current(long op, long revision, long attachment) => !IsDisposed && op == _operation && revision == _revision && attachment == AttachmentVersion && _cancel is null && PartsAlive && !HasDetachingSubtree();
    private DateOnly Clamp(DateOnly date) => date < _minimumDate ? _minimumDate : date > _maximumDate ? _maximumDate : date;
    private void RefreshCaption()
    {
        string caption = _selectedDate is { } date ? Format(date, _displayFormat) : "Choose date";
        IReadOnlyList<UiNode> children = _button.InternalChildren;
        if (children.Count == 1 && children[0] is UiText text) text.Text = caption;
        else _button.Caption = caption;
    }

    private static void ValidateDisplayFormat(string format)
    {
        if (string.IsNullOrWhiteSpace(format))
            throw new ArgumentException("DisplayFormat must not be empty or whitespace.", nameof(DisplayFormat));
        _ = DateOnly.MinValue.ToString(format, CultureInfo.InvariantCulture);
    }

    private static string Format(DateOnly value, string? format) =>
        value.ToString(format ?? "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private void VerifyUsable()
    {
        VerifyOwnerThread();
        if (IsDisposed) throw new ObjectDisposedException(nameof(DatePicker));
        if (!PartsAlive) throw new InvalidOperationException("DatePicker-owned parts were modified; this date picker is no longer usable.");
    }
    private sealed class Lease(DatePicker owner, Action callback, long registration) : IDisposable
    {
        public void Dispose() { if (owner._registration == registration && ReferenceEquals(owner._cancel, callback)) owner._cancel = null; }
    }
    private sealed class NoopLease : IDisposable { internal static readonly NoopLease Instance = new(); public void Dispose() { } }
}
