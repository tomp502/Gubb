using System.Globalization;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn time editor with separate hour, minute and optional second fields.</summary>
/// <remarks>Committing a field value that changes the time raises one selection event; editing uncommitted field text does not. Assigning a different <see cref="SelectedTime"/> updates all fields as one change.</remarks>
public class TimePicker : UiElement
{
    internal override string TestingControlKind => "TimePicker";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.TimePickerDisplay);
            contribution.Add(FrameworkStyleDefaults.TimePickerDirection);
            if (!IsMasked)
            {
                contribution.Add(_precision == TimePickerPrecision.Minutes
                    ? FrameworkStyleDefaults.TimePickerMinutesWidth : FrameworkStyleDefaults.TimePickerWidth);
                contribution.Add(FrameworkStyleDefaults.TimePickerHeight);
                contribution.Add(_precision == TimePickerPrecision.Minutes
                    ? FrameworkStyleDefaults.TimePickerMinutesMinWidth : FrameworkStyleDefaults.TimePickerMinWidth);
                contribution.Add(FrameworkStyleDefaults.TimePickerMinHeight);
            }
        }
        else if (OwnsStyleColumn(element))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.TimePickerColumnDisplay);
            contribution.Add(FrameworkStyleDefaults.TimePickerColumnDirection);
            contribution.Add(FrameworkStyleDefaults.TimePickerColumnWidth);
            contribution.Add(FrameworkStyleDefaults.TimePickerColumnHeight);
            contribution.Add(FrameworkStyleDefaults.TimePickerColumnMinWidth);
            contribution.Add(FrameworkStyleDefaults.TimePickerColumnMinHeight);
        }
        else if (element is Label label && OwnsStyleLabel(label))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.TimePickerLabelWidth);
            contribution.Add(FrameworkStyleDefaults.TimePickerLabelHeight);
            contribution.Add(FrameworkStyleDefaults.TimePickerLabelMinHeight);
        }
        else if (element is NumericUpDown field && OwnsStyleField(field))
        {
            contribution.Add(FrameworkStyleDefaults.TimePickerFieldWidth);
            contribution.Add(FrameworkStyleDefaults.TimePickerFieldHeight);
            contribution.Add(FrameworkStyleDefaults.TimePickerFieldMinWidth);
            contribution.Add(FrameworkStyleDefaults.TimePickerFieldMinHeight);
        }
        else if (element is TextBox editor && OwnsStyleEditor(editor))
            contribution.Add(FrameworkStyleDefaults.TimePickerEditorHeight);
        else if (element is Button spinner && spinner.Parent is NumericUpDown numericField && OwnsStyleField(numericField) && numericField.IsSpinner(spinner))
            contribution.Add(FrameworkStyleDefaults.TimePickerFieldHeight);
        return false;
    }

    private readonly UiElement[] _columns;
    private readonly Label[] _labels;
    private readonly NumericUpDown[] _fields;
    private readonly TextBox? _maskedEditor;
    private FixedDigitMask? _mask;
    private EventHandler<TimePickerSelectionChangedEventArgs>? _selectionChanged;
    private TimeOnly _selectedTime;
    private TimePickerPrecision _precision;
    private long _operation;
    private int _syncDepth;

    /// <summary>Creates a time editor with the specified initial time.</summary>
    /// <param name="initialTime">The initial time, which must have whole-second precision.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialTime"/> contains fractional seconds.</exception>
    public TimePicker(TimeOnly initialTime)
        : this(initialTime, masked: false) { }

    /// <summary>Creates a time picker with an explicitly selected input presentation.</summary>
    /// <param name="initialTime">Initial time at whole-second precision.</param>
    /// <param name="mode">Three numeric fields or fixed HH:mm:ss text input.</param>
    public TimePicker(TimeOnly initialTime, PickerInputMode mode)
        : this(initialTime, mode switch
        {
            PickerInputMode.Standard => false,
            PickerInputMode.Masked => true,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        }) { }

    internal TimePicker(TimeOnly initialTime, bool masked)
        : this(initialTime, masked, TimePickerPrecision.Seconds) { }

    internal TimePicker(TimeOnly initialTime, bool masked, TimePickerPrecision precision)
    {
        ValidateTime(initialTime, precision, nameof(initialTime));
        _selectedTime = initialTime;
        _precision = precision;
        Tag = "time-picker";
        if (masked)
        {
            _columns = [];
            _labels = [];
            _fields = [];
            _mask = CreateMask(precision);
            _maskedEditor = new TextBox();
            _maskedEditor.AddClass("time-picker-editor");
            _maskedEditor.SetFixedDigitMask(_mask, Format(initialTime, precision));
            AddChild(_maskedEditor);
            return;
        }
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
            column.AddChild(label);
            column.AddChild(field);
            AddChild(column);
            _columns[index] = column;
            _labels[index] = label;
            field.OwnerValueChanged += OnFieldValueChanged;
        }
        UpdateSecondsVisibility();
    }

    /// <summary>Initialises a derived time picker from typed compiled time and input-mode data.</summary>
    /// <param name="construction">Compiled construction context supplied by the UI loader.</param>
    protected TimePicker(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<Gubb.Compilation.CompiledControlConstructionData.TimePicker>().SelectedTime,
            construction.GetData<Gubb.Compilation.CompiledControlConstructionData.TimePicker>().Masked,
            construction.GetData<Gubb.Compilation.CompiledControlConstructionData.TimePicker>().Precision) { }

    /// <summary>Gets or sets the selected time. Minutes precision requires zero seconds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value contains fractional seconds or non-zero seconds in minutes precision.</exception>
    public TimeOnly SelectedTime
    {
        get { VerifyUsable(); return _selectedTime; }
        set
        {
            VerifyUsable();
            ValidateTime(value, _precision, nameof(value));
            TimeOnly old = _selectedTime;
            if (old == value) return;
            long operation = unchecked(++_operation);
            _selectedTime = value;
            if (_maskedEditor is not null)
            {
                _maskedEditor.Text = Format(value, _precision);
                if (Current(operation)) PublishSelection(old, value, operation);
                return;
            }
            if (SynchroniseFields(value, operation) && Current(operation)) PublishSelection(old, value, operation);
        }
    }

    /// <summary>Gets or sets whether this picker includes seconds.</summary>
    /// <remarks>Switching to minutes sets seconds to zero. A precision change also clears unfinished input.</remarks>
    public TimePickerPrecision Precision
    {
        get { VerifyUsable(); return _precision; }
        set
        {
            VerifyUsable();
            if (value is not (TimePickerPrecision.Seconds or TimePickerPrecision.Minutes))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_precision == value) return;

            TimeOnly old = _selectedTime;
            TimeOnly next = value == TimePickerPrecision.Minutes
                ? new TimeOnly(old.Hour, old.Minute, 0)
                : old;
            long operation = unchecked(++_operation);
            _precision = value;
            _selectedTime = next;

            if (_maskedEditor is not null)
            {
                _mask = CreateMask(value);
                _maskedEditor.SetFixedDigitMask(_mask, Format(next, value), replaceExisting: true);
            }
            else if (!SynchroniseFields(next, operation)) return;

            NotifyChanged(UiChangeKind.Layout | UiChangeKind.Style);
            if (Current(operation) && old != next) PublishSelection(old, next, operation);
        }
    }

    /// <summary>Occurs after a committed field value or assignment changes the selected time.</summary>
    public event EventHandler<TimePickerSelectionChangedEventArgs> SelectionChanged
    {
        add { VerifyUsable(); _selectionChanged += value; }
        remove { VerifyUsable(); _selectionChanged -= value; }
    }

    internal bool IsMasked => _maskedEditor is not null;

    internal override bool HandleOwnedPartFocusLeaving(Control part, ControlCoordinator.NumericFocusDisposition disposition,
        Control? nextFocusTarget)
    {
        if (_maskedEditor is null || !ReferenceEquals(part, _maskedEditor) || !OwnsInputPart(part)) return false;
        if (ReferenceEquals(nextFocusTarget, _maskedEditor) || disposition == ControlCoordinator.NumericFocusDisposition.Preserve) return true;
        if (disposition == ControlCoordinator.NumericFocusDisposition.Cancel || !CommitMaskedDraft()) RestoreMaskedDraft();
        return true;
    }

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (_maskedEditor is null || !ReferenceEquals(focusedPart, _maskedEditor) || !OwnsInputPart(focusedPart) ||
            repeat || shift || control || alt || super || shortcut) return false;
        if (key == EditorKey.Enter) { CommitMaskedDraft(); return true; }
        if (key == EditorKey.Escape) { RestoreMaskedDraft(); return true; }
        return false;
    }

    /// <summary>Raises <see cref="SelectionChanged"/> after the selected time changes.</summary>
    /// <param name="args">The previous and new selected times.</param>
    protected virtual void OnSelectionChanged(TimePickerSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    internal NumericUpDown TestingMinuteField
    {
        get
        {
            VerifyUsable();
            if (_maskedEditor is not null) throw new NotSupportedException("A masked TimePicker has no numeric minute field.");
            return _fields[1];
        }
    }

    internal Button TestingMinuteIncrementButton
    {
        get
        {
            VerifyUsable();
            if (_maskedEditor is not null) throw new NotSupportedException("A masked TimePicker has no numeric minute spinner.");
            return _fields[1].TestingIncrementButton;
        }
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (_maskedEditor is not null)
        {
            if (PartsAlive) _maskedEditor.IsEnabled = current;
            base.OnEnabledChanged(previous, current);
            return;
        }
        for (int index = 0; index < _fields.Length; index++)
        {
            bool fieldEnabled = current && (index != 2 || _precision == TimePickerPrecision.Seconds);
            if (CanSetFieldEnabled(index, current) && _fields[index].IsEnabled != fieldEnabled)
                _fields[index].IsEnabled = fieldEnabled;
        }
        base.OnEnabledChanged(previous, current);
    }

    internal override void ReleaseOwnedResources()
    {
        unchecked { _operation++; }
        _selectionChanged = null;
        if (_maskedEditor is not null) UiElement.DisposeOwnedPart(this, _maskedEditor);
        foreach (UiElement column in _columns) UiElement.DisposeOwnedPart(this, column);
        base.ReleaseOwnedResources();
    }

    private void OnFieldValueChanged(object? sender, NumericValueChangedEventArgs args)
    {
        if (_syncDepth != 0 || sender is not NumericUpDown field) return;
        VerifyUsable();
        if (field.Value != args.NewValue) return;
        int component = Array.IndexOf(_fields, field);
        if (component < 0) return;
        if (component == 2 && _precision == TimePickerPrecision.Minutes) return;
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
        if (!Current(operation)) return;
        EventHandler<TimePickerSelectionChangedEventArgs>? handlers = _selectionChanged;
        var args = new TimePickerSelectionChangedEventArgs(old, next);
        DispatchEvent(args, OnSelectionChanged, () => handlers?.Invoke(this, args));
    }

    private bool Current(long operation) => !IsDisposed && operation == _operation && PartsAlive && !HasDetachingNodeInSubtree();

    private bool SynchroniseFields(TimeOnly value, long operation)
    {
        unchecked { _syncDepth++; }
        try
        {
            SetFieldValue(0, value.Hour);
            if (!Current(operation)) return false;
            SetFieldValue(1, value.Minute);
            if (!Current(operation)) return false;
            SetFieldValue(2, value.Second);
        }
        finally { _syncDepth--; }

        if (!Current(operation)) return false;
        UpdateSecondsVisibility();
        return Current(operation);
    }

    private void SetFieldValue(int index, int value)
    {
        if (_fields[index].Value == value) _fields[index].CancelDraft();
        else _fields[index].Value = value;
    }

    private void UpdateSecondsVisibility()
    {
        if (_maskedEditor is not null || !PartsAlive) return;
        bool secondsVisible = _precision == TimePickerPrecision.Seconds;
        SetDisplayed(_columns[2], secondsVisible);
        if (!secondsVisible) _fields[2].CancelDraft();
        bool enabled = IsEnabled && secondsVisible;
        if (_fields[2].IsEnabled != enabled) _fields[2].IsEnabled = enabled;
    }

    private static void SetDisplayed(UiElement element, bool displayed)
    {
        if (displayed) element.LocalStyle.Clear(LayoutProperties.Display);
        else element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
    }

    private static FixedDigitMask CreateMask(TimePickerPrecision precision) => new(
        precision == TimePickerPrecision.Minutes ? "00:00" : "00:00:00");

    private static string Format(TimeOnly value, TimePickerPrecision precision) =>
        value.ToString(precision == TimePickerPrecision.Minutes ? "HH:mm" : "HH:mm:ss", CultureInfo.InvariantCulture);
    internal bool OwnsStylePart(UiElement part) => _maskedEditor is not null
        ? ReferenceEquals(part, _maskedEditor)
        :
        ReferenceEquals(part, _columns[0]) || ReferenceEquals(part, _columns[1]) || ReferenceEquals(part, _columns[2]) ||
        ReferenceEquals(part, _labels[0]) || ReferenceEquals(part, _labels[1]) || ReferenceEquals(part, _labels[2]) ||
        ReferenceEquals(part, _fields[0]) || ReferenceEquals(part, _fields[1]) || ReferenceEquals(part, _fields[2]) ||
        part is TextBox editor && (_fields[0].IsEditor(editor) || _fields[1].IsEditor(editor) || _fields[2].IsEditor(editor));

    internal bool OwnsStyleColumn(UiElement part) =>
        part.HasClass("time-picker-column") && ReferenceEquals(part.Parent, this) && OwnsStylePart(part);

    internal bool OwnsStyleLabel(Label part) =>
        part.HasClass("time-picker-label") && IsStyleColumn(part.Parent) && OwnsStylePart(part);

    internal bool OwnsStyleField(NumericUpDown part) =>
        part.HasClass("time-picker-field") && IsStyleColumn(part.Parent) && OwnsStylePart(part);

    internal bool OwnsStyleEditor(TextBox editor) => editor.HasClass("time-picker-editor") &&
        (_maskedEditor is not null && ReferenceEquals(editor, _maskedEditor) && ReferenceEquals(editor.Parent, this) ||
         editor.Parent is NumericUpDown field && field.IsEditor(editor) && IsStyleColumn(field.Parent)) && OwnsStylePart(editor);

    private bool IsStyleColumn(UiNode? column) => column is UiElement element && element.HasClass("time-picker-column") &&
        ReferenceEquals(element.Parent, this);
    private bool CanSetFieldEnabled(int index, bool ownerEnabled) =>
        !IsDisposed && IsEnabled == ownerEnabled && PartsAlive && !_labels[index].IsDisposed &&
        ReferenceEquals(_labels[index].Parent, _columns[index]) && !_fields[index].IsDisposed &&
        ReferenceEquals(_fields[index].Parent, _columns[index]);
    internal bool PartsAlive => _maskedEditor is not null
        ? InternalChildren.Count == 1 && _maskedEditor is { IsDisposed: false } && ReferenceEquals(_maskedEditor.Parent, this) &&
            ReferenceEquals(InternalChildren[0], _maskedEditor)
        : InternalChildren.Count == 3 && Enumerable.Range(0, _columns.Length).All(index =>
        ReferenceEquals(InternalChildren[index], _columns[index]) && !_columns[index].IsDisposed && _columns[index].Parent == this &&
        _fields[index].PartsAlive && _fields[index].Parent == _columns[index] &&
            _columns[index].InternalChildren.Count == 2 && ReferenceEquals(_columns[index].InternalChildren[0], _labels[index]) &&
            ReferenceEquals(_columns[index].InternalChildren[1], _fields[index]) && _labels[index].Parent == _columns[index]);

    internal bool HasCompiledInitialState(TimeOnly expected, bool masked, TimePickerPrecision precision) =>
        !IsDisposed && !OwnerThreadId.HasValue && IsEnabled && _selectedTime == expected && IsMasked == masked &&
        _precision == precision && PartsAlive &&
        Parent is null && Tag == "time-picker" && Id is null && InlineStyle.Declarations.Count == 0 &&
        (masked ? HasFreshMaskedEditor(expected, precision) : HasFreshStandardFields(expected, precision));

    private bool HasFreshMaskedEditor(TimeOnly expected, TimePickerPrecision precision) =>
        _maskedEditor is { } editor && editor.Text == Format(expected, precision) &&
        editor.IsEnabled && editor.IsTabStop && !editor.IsFocused && !editor.IsActive && !editor.IsHovered &&
        editor.Id is null && editor.Classes.Count == 1 && editor.HasClass("time-picker-editor") &&
        editor.InlineStyle.Declarations.Count == 0;

    private bool HasFreshStandardFields(TimeOnly expected, TimePickerPrecision precision)
    {
        for (int index = 0; index < _fields.Length; index++)
        {
            NumericUpDown field = _fields[index];
            int expectedValue = index switch { 0 => expected.Hour, 1 => expected.Minute, _ => expected.Second };
            bool hidden = _columns[index].LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) &&
                display == LayoutDisplay.None;
            if (field.IsDisposed || field.Value != expectedValue ||
                field.IsEnabled != (index != 2 || precision == TimePickerPrecision.Seconds) ||
                index == 2 && hidden != (precision == TimePickerPrecision.Minutes)) return false;
        }
        return true;
    }

    internal override bool OwnsInputPart(Control part) => !IsDisposed && PartsAlive && ReferenceEquals(part, _maskedEditor) &&
        ReferenceEquals(part.Parent, this);

    private bool CommitMaskedDraft()
    {
        if (_maskedEditor is null || _mask is null) return false;
        string text = _maskedEditor.Text;
        string format = _precision == TimePickerPrecision.Minutes ? "HH:mm" : "HH:mm:ss";
        if (!_mask.IsComplete(text) || !TimeOnly.TryParseExact(text, format, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out TimeOnly value)) return false;
        SelectedTime = value;
        return true;
    }

    private void RestoreMaskedDraft()
    {
        if (_maskedEditor is not null) _maskedEditor.Text = Format(_selectedTime, _precision);
    }

    private void VerifyUsable()
    {
        VerifyOwnerThread();
        if (!PartsAlive) throw new InvalidOperationException("TimePicker-owned parts were modified; this time picker is no longer usable.");
    }

    private static void ValidateTime(TimeOnly value, TimePickerPrecision precision, string parameterName)
    {
        if (precision is not (TimePickerPrecision.Seconds or TimePickerPrecision.Minutes))
            throw new ArgumentOutOfRangeException(nameof(precision));
        if (value.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new ArgumentOutOfRangeException(parameterName, "TimePicker supports whole seconds only.");
        if (precision == TimePickerPrecision.Minutes && value.Second != 0)
            throw new ArgumentOutOfRangeException(parameterName, "Minutes precision requires zero seconds.");
    }
}

/// <summary>Immutable values for one effective time selection change.</summary>
/// <param name="oldTime">The selected time before the change.</param>
/// <param name="newTime">The selected time after the change.</param>
public sealed class TimePickerSelectionChangedEventArgs(TimeOnly oldTime, TimeOnly newTime) : EventArgs
{
    /// <summary>Gets the selected time before the change.</summary>
    public TimeOnly OldTime { get; } = oldTime;
    /// <summary>Gets the selected time after the change.</summary>
    public TimeOnly NewTime { get; } = newTime;
}
