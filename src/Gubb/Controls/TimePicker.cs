using System.Globalization;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn time editor with separate hour, minute and second fields.</summary>
public sealed class TimePicker : UiElement
{
    private readonly UiElement[] _columns;
    private readonly Label[] _labels;
    private readonly NumericUpDown[] _fields;
    private EventHandler<TimePickerSelectionChangedEventArgs>? _selectionChanged;
    private TimeOnly _selectedTime;
    private long _operation;
    private int _syncDepth;

    public TimePicker(TimeOnly initialTime)
    {
        ValidateWholeSeconds(initialTime, nameof(initialTime));
        _selectedTime = initialTime;
        Tag = "time-picker";

        string[] names = ["Hours", "Minutes", "Seconds"];
        int[] maxima = [23, 59, 59];
        int[] values = [initialTime.Hour, initialTime.Minute, initialTime.Second];
        _columns = new UiElement[3];
        _labels = new Label[3];
        _fields = new NumericUpDown[3];
        for (int index = 0; index < 3; index++)
        {
            var column = new UiElement();
            column.AddClass("time-picker-column");

            var label = new Label { Text = names[index] };
            label.IsTabStop = false;
            label.AddClass("time-picker-label");
            label.Target = _fields[index] = new NumericUpDown(CultureInfo.InvariantCulture)
            {
                Minimum = 0,
                Maximum = maxima[index],
                Increment = 1,
                MaxDecimalPlaces = 0,
                Value = values[index]
            };
            NumericUpDown field = _fields[index];
            field.AddClass("time-picker-field");
            field.Editor.AddClass("time-picker-editor");
            column.Add(label);
            column.Add(field);
            Add(column);
            _columns[index] = column;
            _labels[index] = label;
            field.ValueChanged += OnFieldValueChanged;
        }
    }

    public TimeOnly SelectedTime
    {
        get { VerifyUsable(); return _selectedTime; }
        set
        {
            VerifyUsable();
            ValidateWholeSeconds(value, nameof(value));
            long operation = unchecked(++_operation);
            TimeOnly old = _selectedTime;
            _selectedTime = value;
            unchecked { _syncDepth++; }
            try
            {
                _fields[0].Value = value.Hour;
                if (!Current(operation)) return;
                _fields[1].Value = value.Minute;
                if (!Current(operation)) return;
                _fields[2].Value = value.Second;
            }
            finally { _syncDepth--; }
            if (Current(operation) && old != value) PublishSelection(old, value, operation);
        }
    }

    public event EventHandler<TimePickerSelectionChangedEventArgs> SelectionChanged
    {
        add { VerifyUsable(); _selectionChanged += value; }
        remove { VerifyUsable(); _selectionChanged -= value; }
    }

    internal NumericUpDown TestingMinuteField
    {
        get
        {
            VerifyUsable();
            return _fields[1];
        }
    }

    internal Button TestingMinuteIncrementButton
    {
        get
        {
            VerifyUsable();
            return _fields[1].TestingIncrementButton;
        }
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (CanSetFieldEnabled(0, current) && _fields[0].IsEnabled != current)
            _fields[0].IsEnabled = current;
        if (CanSetFieldEnabled(1, current) && _fields[1].IsEnabled != current)
            _fields[1].IsEnabled = current;
        if (CanSetFieldEnabled(2, current) && _fields[2].IsEnabled != current)
            _fields[2].IsEnabled = current;
        base.OnEnabledChanged(previous, current);
    }

    protected override void DisposeCore()
    {
        unchecked { _operation++; }
        _selectionChanged = null;
        foreach (UiElement column in _columns) UiElement.ReleaseOwnedPart(this, column);
        base.DisposeCore();
    }

    private void OnFieldValueChanged(object? sender, NumericValueChangedEventArgs args)
    {
        if (_syncDepth != 0 || sender is not NumericUpDown field) return;
        VerifyUsable();
        if (field.Value != args.NewValue) return;
        int component = Array.IndexOf(_fields, field);
        if (component < 0) return;
        TimeOnly old = _selectedTime;
        TimeOnly next = component switch
        {
            0 => new TimeOnly((int)args.NewValue, old.Minute, old.Second),
            1 => new TimeOnly(old.Hour, (int)args.NewValue, old.Second),
            _ => new TimeOnly(old.Hour, old.Minute, (int)args.NewValue)
        };
        if (old == next) return;
        long operation = unchecked(++_operation);
        _selectedTime = next;
        if (Current(operation)) PublishSelection(old, next, operation);
    }

    private void PublishSelection(TimeOnly old, TimeOnly next, long operation)
    {
        NotifyChanged(UiChangeKind.State);
        if (!Current(operation) || _selectionChanged is not { } handlers) return;
        var args = new TimePickerSelectionChangedEventArgs(old, next);
        foreach (EventHandler<TimePickerSelectionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (!Current(operation)) return;
            handler(this, args);
            if (!Current(operation)) return;
        }
    }

    private bool Current(long operation) => !IsDisposed && operation == _operation && PartsAlive && !HasDetachingSubtree();
    internal bool OwnsStylePart(UiElement part) =>
        ReferenceEquals(part, _columns[0]) || ReferenceEquals(part, _columns[1]) || ReferenceEquals(part, _columns[2]) ||
        ReferenceEquals(part, _labels[0]) || ReferenceEquals(part, _labels[1]) || ReferenceEquals(part, _labels[2]) ||
        ReferenceEquals(part, _fields[0]) || ReferenceEquals(part, _fields[1]) || ReferenceEquals(part, _fields[2]) ||
        part is TextBox editor && (_fields[0].IsEditor(editor) || _fields[1].IsEditor(editor) || _fields[2].IsEditor(editor));
    private bool CanSetFieldEnabled(int index, bool enabled) =>
        !IsDisposed && IsEnabled == enabled && PartsAlive && !_labels[index].IsDisposed &&
        ReferenceEquals(_labels[index].Parent, _columns[index]) && !_fields[index].IsDisposed &&
        ReferenceEquals(_fields[index].Parent, _columns[index]);
    private bool PartsAlive => InternalChildren.Count == 3 && Enumerable.Range(0, _columns.Length).All(index =>
        ReferenceEquals(InternalChildren[index], _columns[index]) && !_columns[index].IsDisposed && _columns[index].Parent == this &&
        _fields[index].PartsAlive && _fields[index].Parent == _columns[index] &&
            _columns[index].InternalChildren.Count == 2 && ReferenceEquals(_columns[index].InternalChildren[0], _labels[index]) &&
            ReferenceEquals(_columns[index].InternalChildren[1], _fields[index]) && _labels[index].Parent == _columns[index]);

    private void VerifyUsable()
    {
        VerifyOwnerThread();
        if (IsDisposed) throw new ObjectDisposedException(nameof(TimePicker));
        if (!PartsAlive) throw new InvalidOperationException("TimePicker-owned parts were modified; this time picker is no longer usable.");
    }

    private static void ValidateWholeSeconds(TimeOnly value, string parameterName)
    {
        if (value.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new ArgumentOutOfRangeException(parameterName, "TimePicker supports whole seconds only.");
    }
}

/// <summary>Immutable values for one effective time selection change.</summary>
public sealed class TimePickerSelectionChangedEventArgs(TimeOnly oldTime, TimeOnly newTime) : EventArgs
{
    public TimeOnly OldTime { get; } = oldTime;
    public TimeOnly NewTime { get; } = newTime;
}
