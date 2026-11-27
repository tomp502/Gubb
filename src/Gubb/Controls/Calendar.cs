using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn, single-date Gregorian calendar.</summary>
public sealed partial class Calendar : UiElement
{
    private readonly Button _previous = new("Prev");
    private readonly Button _next = new("Next");
    private readonly Label _monthLabel = new();
    private readonly Button[] _days = new Button[42];
    private readonly Label[] _weekdays = new Label[7];
    private readonly UiElement[] _weeks = new UiElement[6];
    private readonly UiElement _header = Row();
    private readonly UiElement _weekdayRow = Row();
    private readonly DateOnly?[] _mappedDates = new DateOnly?[42];
    private DateOnly _displayMonth;
    private DateOnly? _selectedDate;
    private DateOnly _candidate;
    private DateOnly _minimumDate = DateOnly.MinValue;
    private DateOnly _maximumDate = DateOnly.MaxValue;
    private long _mappingRevision;
    private long _selectionRevision;
    private DateOnly? _logicalFocusedDate;
    private EventHandler<CalendarSelectionChangedEventArgs>? _selectionChanged;
    internal Action<DateOnly>? DayActivated { get; set; }
    internal readonly record struct FocusSnapshot(object Binding, long OwnerAttachment, long OwnerDisableRevision,
        Button FocusedButton, long ButtonAttachment, DateOnly Date, long KeyboardFocusRevision, long InputRevision, long MappingRevision);
    private object? _focusBinding;
    private Func<FocusSnapshot?>? _captureFocusedDate;
    private Action<FocusSnapshot?, long>? _reconcileFocusedDate;

    internal void BindFocusCoordinator(object binding, Func<FocusSnapshot?> capture, Action<FocusSnapshot?, long> reconcile)
    { _focusBinding = binding; _captureFocusedDate = capture; _reconcileFocusedDate = reconcile; }
    internal void UnbindFocusCoordinator(object binding)
    {
        if (!ReferenceEquals(_focusBinding, binding)) return;
        _focusBinding = null; _captureFocusedDate = null; _reconcileFocusedDate = null; _logicalFocusedDate = null;
    }

    public Calendar(DateOnly displayMonth)
    {
        Tag = "calendar";
        _displayMonth = FirstOfMonth(displayMonth);
        _candidate = _displayMonth;
        _header.AddClass("calendar-layout-row");
        _weekdayRow.AddClass("calendar-layout-row");
        _weekdayRow.AddClass("calendar-weekday-row");
        _header.Add(_previous); _header.Add(_monthLabel); _header.Add(_next);
        _monthLabel.AddClass("calendar-month");
        _previous.IsTabStop = _next.IsTabStop = true;
        _previous.CalendarOwner = _next.CalendarOwner = this;
        _previous.Click += PreviousClick;
        _next.Click += NextClick;
        Add(_header);
        string[] names = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
        for (int i = 0; i < 7; i++) { _weekdays[i] = new Label { Text = names[i] }; _weekdayRow.Add(_weekdays[i]); }
        Add(_weekdayRow);
        for (int row = 0; row < 6; row++)
        {
            var week = _weeks[row] = Row();
            week.AddClass("calendar-layout-row");
            for (int column = 0; column < 7; column++)
            {
                int index = row * 7 + column;
                var day = _days[index] = new Button();
                day.SetFrameworkThemeFace(false);
                day.AddClass("calendar-day");
                day.AddClass("calendar-layout-cell");
                day.CalendarOwner = this;
                SetEqualFlexCell(day);
                day.IsTabStop = index == 0;
                day.Click += DayClick;
                week.Add(day);
            }
            Add(week);
        }
        RefreshParts();
    }

    public DateOnly DisplayMonth
    {
        get { VerifyOwnerThread(); return _displayMonth; }
        set
        {
            VerifyUsable();
            DateOnly month = FirstOfMonth(value);
            if (!MonthIntersects(month, _minimumDate, _maximumDate)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_displayMonth == month) return;
            FocusSnapshot? focusedDate = _captureFocusedDate?.Invoke();
            _displayMonth = month;
            unchecked { _mappingRevision++; }
            long expectedMappingRevision = _mappingRevision;
            ReconcileCandidate(); RefreshParts(); _reconcileFocusedDate?.Invoke(focusedDate, expectedMappingRevision);
        }
    }

    public DateOnly? SelectedDate
    {
        get { VerifyOwnerThread(); return _selectedDate; }
        set { VerifyUsable(); if (value is { } date && !InRange(date)) throw new ArgumentOutOfRangeException(nameof(value)); SetSelection(value); }
    }

    public DateOnly MinimumDate { get { VerifyOwnerThread(); return _minimumDate; } }
    public DateOnly MaximumDate { get { VerifyOwnerThread(); return _maximumDate; } }
    public event EventHandler<CalendarSelectionChangedEventArgs> SelectionChanged
    { add { VerifyOwnerThread(); _selectionChanged += value; } remove { VerifyOwnerThread(); _selectionChanged -= value; } }

    public void SetRange(DateOnly minimumDate, DateOnly maximumDate)
    {
        VerifyUsable();
        if (minimumDate > maximumDate) throw new ArgumentException("The minimum date must not exceed the maximum date.");
        if (_minimumDate == minimumDate && _maximumDate == maximumDate) return;
        FocusSnapshot? focusedDate = _captureFocusedDate?.Invoke();
        DateOnly? oldSelection = _selectedDate;
        _minimumDate = minimumDate; _maximumDate = maximumDate;
        DateOnly first = FirstOfMonth(minimumDate), last = FirstOfMonth(maximumDate);
        if (_displayMonth < first) _displayMonth = first;
        else if (_displayMonth > last) _displayMonth = last;
        if (_selectedDate is { } value && (value < minimumDate || value > maximumDate)) _selectedDate = null;
        CalendarSelectionChangedEventArgs? change = oldSelection == _selectedDate ? null : new(oldSelection, _selectedDate);
        if (change is not null) unchecked { _selectionRevision++; }
        long expectedSelectionRevision = _selectionRevision;
        ReconcileCandidate(); unchecked { _mappingRevision++; }
        long expectedMappingRevision = _mappingRevision;
        long expectedAttachment = AttachmentVersion;
        int? expectedOwnerThread = OwnerThreadId;
        UiNode? expectedParent = Parent;
        object? expectedFocusBinding = _focusBinding;
        RefreshParts(); _reconcileFocusedDate?.Invoke(focusedDate, expectedMappingRevision);
        if (change is not null)
            PublishSelectionChanged(change.OldDate, change.NewDate, expectedSelectionRevision, expectedAttachment,
                expectedOwnerThread, expectedParent, expectedFocusBinding);
    }

    private bool InRange(DateOnly date) => date >= _minimumDate && date <= _maximumDate;
    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);
    private static bool MonthIntersects(DateOnly month, DateOnly min, DateOnly max) =>
        month.AddDays(DateTime.DaysInMonth(month.Year, month.Month) - 1) >= min && month <= max;

    private void SetSelection(DateOnly? value)
    {
        if (_selectedDate == value) return;
        FocusSnapshot? focusedDate = _captureFocusedDate?.Invoke();
        DateOnly? old = _selectedDate; _selectedDate = value;
        if (value is { } date) { _displayMonth = FirstOfMonth(date); _candidate = date; }
        unchecked { _selectionRevision++; }
        long expectedSelectionRevision = _selectionRevision;
        unchecked { _mappingRevision++; }
        long expectedMappingRevision = _mappingRevision;
        long expectedAttachment = AttachmentVersion;
        int? expectedOwnerThread = OwnerThreadId;
        UiNode? expectedParent = Parent;
        object? expectedFocusBinding = _focusBinding;
        RefreshParts(); _reconcileFocusedDate?.Invoke(focusedDate, expectedMappingRevision);
        PublishSelectionChanged(old, value, expectedSelectionRevision, expectedAttachment, expectedOwnerThread,
            expectedParent, expectedFocusBinding);
    }

    private void PublishSelectionChanged(DateOnly? oldDate, DateOnly? newDate, long selectionRevision,
        long attachment, int? ownerThread, UiNode? parent, object? focusBinding)
    {
        if (oldDate == newDate || _selectionChanged is not { } handlers) return;
        var args = new CalendarSelectionChangedEventArgs(oldDate, newDate);
        foreach (EventHandler<CalendarSelectionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (!IsCurrentSelectionPublication(newDate, selectionRevision, attachment, ownerThread, parent, focusBinding)) return;
            handler(this, args);
        }
    }

    private bool IsCurrentSelectionPublication(DateOnly? date, long selectionRevision, long attachment,
        int? ownerThread, UiNode? parent, object? focusBinding) => !IsDisposed && !HasDetachingSubtree() &&
        _selectionRevision == selectionRevision && _selectedDate == date && AttachmentVersion == attachment &&
        OwnerThreadId == ownerThread && ReferenceEquals(Parent, parent) && ReferenceEquals(_focusBinding, focusBinding);

    internal void Browse(int delta)
    {
        VerifyUsable();
        int monthIndex = _displayMonth.Month - 1 + delta;
        int year = _displayMonth.Year + Math.DivRem(monthIndex, 12, out int remainder);
        if (remainder < 0) { year--; remainder += 12; }
        if (year is < 1 or > 9999) return;
        DateOnly target = new(year, remainder + 1, 1);
        if (!MonthIntersects(target, _minimumDate, _maximumDate)) return;
        int day = Math.Min(_candidate.Day, DateTime.DaysInMonth(year, remainder + 1));
        DateOnly candidate = Clamp(new DateOnly(year, remainder + 1, day));
        _displayMonth = target; _candidate = candidate;
        unchecked { _mappingRevision++; } RefreshParts();
    }

    internal bool Navigate(EditorKey key, out Button? focusTarget)
    {
        VerifyUsable(); focusTarget = null;
        if (key is not (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)) return false;
        DateOnly requested = key switch
        {
            EditorKey.Left => SafeAdd(_candidate, -1), EditorKey.Right => SafeAdd(_candidate, 1),
            EditorKey.Up => SafeAdd(_candidate, -7), EditorKey.Down => SafeAdd(_candidate, 7),
            EditorKey.Home => FirstPermittedDate(), EditorKey.End => LastPermittedDate(), _ => _candidate
        };
        DateOnly target = Clamp(requested);
        if (key is EditorKey.Home or EditorKey.End) target = Clamp(requested);
        _candidate = target;
        _displayMonth = FirstOfMonth(target);
        unchecked { _mappingRevision++; } RefreshParts();
        focusTarget = _days[Array.IndexOf(_mappedDates, target)];
        return true;
    }

    internal bool OwnsPart(Control control) => ReferenceEquals(control, _previous) || ReferenceEquals(control, _next) || _days.Contains(control, ReferenceEqualityComparer.Instance);
    internal bool IsMonthLabel(UiElement element) => ReferenceEquals(element, _monthLabel);
    internal bool OwnsLayoutPart(UiElement element) => ReferenceEquals(element, _header) || ReferenceEquals(element, _weekdayRow) ||
        ReferenceEquals(element, _weeks[0]) || ReferenceEquals(element, _weeks[1]) || ReferenceEquals(element, _weeks[2]) ||
        ReferenceEquals(element, _weeks[3]) || ReferenceEquals(element, _weeks[4]) || ReferenceEquals(element, _weeks[5]) ||
        ReferenceEquals(element, _monthLabel) || ReferenceEquals(element, _weekdays[0]) || ReferenceEquals(element, _weekdays[1]) ||
        ReferenceEquals(element, _weekdays[2]) || ReferenceEquals(element, _weekdays[3]) || ReferenceEquals(element, _weekdays[4]) ||
        ReferenceEquals(element, _weekdays[5]) || ReferenceEquals(element, _weekdays[6]) ||
        element is Button button && ReferenceEquals(button.CalendarOwner, this);
    internal bool HasCompiledInitialState(bool requireFresh) => !IsDisposed &&
        (!requireFresh || !OwnerThreadId.HasValue && Parent is null && Tag == "calendar" && Id is null && Classes.Count == 0 && InlineStyle.Declarations.Count == 0) &&
        _selectedDate is null && _minimumDate == DateOnly.MinValue && _maximumDate == DateOnly.MaxValue && _mappingRevision == 0 &&
        _candidate == _displayMonth && IsEnabled && !IsHovered && !IsFocused && !IsActive && _selectionChanged is null &&
        _focusBinding is null && _captureFocusedDate is null && _reconcileFocusedDate is null && DayActivated is null && IsCompositionValid &&
        _previous.Caption == "Prev" && _next.Caption == "Next" && _monthLabel.Text == _displayMonth.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture) &&
        !LocalStyle.TryGet(LayoutProperties.Display, out _) &&
        !LocalStyle.TryGet(LayoutProperties.Direction, out _) && !LocalStyle.TryGet(LayoutProperties.Gap, out _) &&
        !LocalStyle.TryGet(LayoutProperties.Height, out _) && !LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) &&
        !LocalStyle.TryGet(LayoutProperties.MinHeight, out _) && !LocalStyle.TryGet(LayoutProperties.FlexShrink, out _) &&
        CalendarPartsHaveStyleScaffold() && PartsHaveDefaultInputState();

    internal bool HasCompiledModelState(DateOnly displayMonth, DateOnly? selectedDate) => !IsDisposed && IsCompositionValid &&
        _displayMonth == displayMonth && _selectedDate == selectedDate && _minimumDate == DateOnly.MinValue && _maximumDate == DateOnly.MaxValue;

    internal bool HasCompiledScaffold => !IsDisposed && IsCompositionValid;

    private bool PartsHaveDefaultInputState()
    {
        if (!_previous.IsTabStop || !_next.IsTabStop || _previous.IsPressed || _next.IsPressed ||
            _previous.IsHovered || _next.IsHovered || _previous.IsFocused || _next.IsFocused || _previous.IsActive || _next.IsActive) return false;
        foreach (Button day in _days)
            if (day.IsPressed || day.IsHovered || day.IsFocused || day.IsActive) return false;
        return true;
    }

    private bool CalendarPartsHaveStyleScaffold()
    {
        if (!HasCalendarRowStyle(_header) || !_header.Classes.Contains("calendar-layout-row", StringComparer.Ordinal) ||
            !HasCalendarRowStyle(_weekdayRow) || !_weekdayRow.Classes.Contains("calendar-layout-row", StringComparer.Ordinal) ||
            !_weekdayRow.Classes.Contains("calendar-weekday-row", StringComparer.Ordinal)) return false;
        for (int index = 0; index < _weeks.Length; index++)
            if (!HasCalendarRowStyle(_weeks[index]) || !_weeks[index].Classes.Contains("calendar-layout-row", StringComparer.Ordinal)) return false;
        if (!HasCalendarCellStyle(_previous) || !HasCalendarCellStyle(_next) || !HasCalendarCellStyle(_monthLabel)) return false;
        foreach (Label weekday in _weekdays) if (!HasCalendarCellStyle(weekday)) return false;
        foreach (Button day in _days)
            if (!HasCalendarCellStyle(day) || !day.Classes.Contains("calendar-day", StringComparer.Ordinal)) return false;
        return true;
    }

    private static bool HasCalendarRowStyle(UiElement row) =>
        !row.LocalStyle.TryGet(LayoutProperties.Display, out _) && !row.LocalStyle.TryGet(LayoutProperties.Direction, out _) &&
        !row.LocalStyle.TryGet(LayoutProperties.Gap, out _) && !row.LocalStyle.TryGet(LayoutProperties.Height, out _) &&
        !row.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) && !row.LocalStyle.TryGet(LayoutProperties.MinHeight, out _) &&
        !row.LocalStyle.TryGet(LayoutProperties.FlexShrink, out _);

    private static bool HasCalendarCellStyle(UiElement cell) => cell.Classes.Contains("calendar-layout-cell", StringComparer.Ordinal) &&
        !cell.LocalStyle.TryGet(LayoutProperties.FlexGrow, out _) && !cell.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) &&
        !cell.LocalStyle.TryGet(LayoutProperties.MinWidth, out _);
    internal bool TryGetPartDate(Control control, out DateOnly date)
    { int index = Array.FindIndex(_days, day => ReferenceEquals(day, control)); date = index >= 0 ? _mappedDates[index] ?? default : default; return index >= 0 && _mappedDates[index] is not null; }
    internal long MappingRevision => _mappingRevision;
    internal DateOnly CandidateDate => _candidate;
    internal bool IsPartAvailable(Control control) => ReferenceEquals(control, _previous) ? CanBrowse(-1) : ReferenceEquals(control, _next) ? CanBrowse(1) :
        Array.FindIndex(_days, day => ReferenceEquals(day, control)) is int i && i >= 0 && _mappedDates[i] is { } date && InRange(date) && date.Month == _displayMonth.Month && date.Year == _displayMonth.Year;
    internal bool IsOwnerEligible => !IsDisposed && IsEnabled && IsCompositionValid;
    internal bool TryGetVisibleDay(DateOnly date, out Button? button)
    {
        int index = Array.FindIndex(_mappedDates, mapped => mapped == date);
        button = index >= 0 && _days[index].IsEnabled ? _days[index] : null;
        return button is not null;
    }
    internal bool TryGetCandidateDay(out Button? button) => TryGetVisibleDay(_candidate, out button);
    internal DateOnly? LogicalFocusedDate => _logicalFocusedDate;
    internal void SetLogicalFocusedDate(DateOnly? date) => _logicalFocusedDate = date;
    internal void OnDayFocused(DateOnly date)
    {
        VerifyUsable();
        if (!InRange(date) || date.Month != _displayMonth.Month || date.Year != _displayMonth.Year) return;
        _candidate = date;
        _logicalFocusedDate = date;
        for (int i = 0; i < _days.Length; i++) _days[i].IsTabStop = _days[i].IsEnabled && _mappedDates[i] == date;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    { VerifyUsable(); RefreshParts(); base.OnEnabledChanged(previous, current); }
    internal override void OnDetaching() { _focusBinding = null; _captureFocusedDate = null; _reconcileFocusedDate = null; _logicalFocusedDate = null; base.OnDetaching(); }
    protected override void DisposeCore()
    {
        if (!_previous.IsDisposed) _previous.Click -= PreviousClick;
        if (!_next.IsDisposed) _next.Click -= NextClick;
        _previous.CalendarOwner = _next.CalendarOwner = null;
        foreach (var day in _days)
        {
            if (!day.IsDisposed) day.Click -= DayClick;
            day.CalendarOwner = null;
        }
        _selectionChanged = null;
        DayActivated = null;
        base.DisposeCore();
    }
    private void PreviousClick(object? sender, EventArgs e) => Browse(-1);
    private void NextClick(object? sender, EventArgs e) => Browse(1);
    private void DayClick(object? sender, EventArgs e)
    {
        if (sender is Button button && Array.IndexOf(_days, button) is int i && i >= 0 && _mappedDates[i] is { } date && InRange(date))
        {
            SelectDate(date);
            DayActivated?.Invoke(date);
        }
    }
    private void SelectDate(DateOnly date) { VerifyUsable(); if (InRange(date)) SetSelection(date); }
    private bool CanBrowse(int delta)
    {
        int index = _displayMonth.Month - 1 + delta;
        int year = _displayMonth.Year + Math.DivRem(index, 12, out int rem);
        if (rem < 0) { year--; rem += 12; }
        return year is >= 1 and <= 9999 && MonthIntersects(new(year, rem + 1, 1), _minimumDate, _maximumDate);
    }
    private DateOnly Clamp(DateOnly date) => date < _minimumDate ? _minimumDate : date > _maximumDate ? _maximumDate : date;
    private DateOnly FirstPermittedDate() => Clamp(_displayMonth);
    private DateOnly LastPermittedDate() => Clamp(_displayMonth.AddDays(DateTime.DaysInMonth(_displayMonth.Year, _displayMonth.Month) - 1));
    private static DateOnly SafeAdd(DateOnly date, int days) { try { return date.AddDays(days); } catch (ArgumentOutOfRangeException) { return days < 0 ? DateOnly.MinValue : DateOnly.MaxValue; } }
    private void ReconcileCandidate()
    {
        int day = Math.Min(_candidate.Day, DateTime.DaysInMonth(_displayMonth.Year, _displayMonth.Month));
        _candidate = Clamp(new DateOnly(_displayMonth.Year, _displayMonth.Month, day));
    }
    private static UiElement Row()
    {
        return new UiElement();
    }
    private static void SetEqualFlexCell(UiElement cell)
    {
        cell.AddClass("calendar-layout-cell");
    }
    private void RefreshParts()
    {
        _monthLabel.Text = _displayMonth.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        _previous.IsEnabled = IsEnabled && CanBrowse(-1); _next.IsEnabled = IsEnabled && CanBrowse(1);
        SetEqualFlexCell(_previous); SetEqualFlexCell(_next);
        SetEqualFlexCell(_monthLabel);
        foreach (var weekday in _weekdays) SetEqualFlexCell(weekday);
        int offset = ((int)_displayMonth.DayOfWeek + 6) % 7;
        DateOnly first = SafeAdd(_displayMonth, -offset);
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        for (int i = 0; i < 42; i++)
        {
            long dayNumber = (long)first.DayNumber + i;
            DateOnly? date = dayNumber <= DateOnly.MaxValue.DayNumber ? DateOnly.FromDayNumber((int)dayNumber) : null;
            _mappedDates[i] = date;
            Button day = _days[i];
            string caption = date is { } shown && shown.Month == _displayMonth.Month
                ? shown.Day.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
            SetDayCaption(day, caption);
            day.IsEnabled = IsEnabled && date is { } valid && InRange(valid) && valid.Month == _displayMonth.Month && valid.Year == _displayMonth.Year;
            day.IsTabStop = day.IsEnabled && date == _candidate;
            if (date == today) day.AddClass("calendar-day-today");
            else day.RemoveClass("calendar-day-today");
            if (date is not null && _selectedDate == date)
            {
                day.AddClass("calendar-day-selected");
            }
            else
            {
                day.RemoveClass("calendar-day-selected");
            }
        }
    }

    private static void SetDayCaption(Button day, string caption)
    {
        IReadOnlyList<UiNode> children = day.InternalChildren;
        bool matches = caption.Length == 0
            ? children.Count == 0
            : children.Count == 1 && children[0] is UiText { IsDisposed: false, IsDetaching: false } run && run.Text == caption;
        if (!matches) day.Caption = caption;
    }

    private bool IsCompositionValid
    {
        get
        {
            if (InternalChildren.Count != 8 || !ReferenceEquals(InternalChildren[0], _header) || !ReferenceEquals(InternalChildren[1], _weekdayRow) ||
                _header.IsDisposed || _weekdayRow.IsDisposed || _header.InternalChildren.Count != 3 || _weekdayRow.InternalChildren.Count != 7 ||
                !ReferenceEquals(_header.InternalChildren[0], _previous) || !ReferenceEquals(_header.InternalChildren[1], _monthLabel) ||
                !ReferenceEquals(_header.InternalChildren[2], _next) || _previous.CalendarOwner != this || _next.CalendarOwner != this) return false;
            for (int i = 0; i < 7; i++) if (!ReferenceEquals(_weekdayRow.InternalChildren[i], _weekdays[i]) || _weekdays[i].IsDisposed) return false;
            for (int row = 0; row < 6; row++)
            {
                if (!ReferenceEquals(InternalChildren[row + 2], _weeks[row]) || _weeks[row].IsDisposed || _weeks[row].InternalChildren.Count != 7) return false;
                for (int column = 0; column < 7; column++)
                {
                    int index = row * 7 + column;
                    if (!ReferenceEquals(_weeks[row].InternalChildren[column], _days[index]) || _days[index].IsDisposed || _days[index].CalendarOwner != this) return false;
                }
            }
            return !_previous.IsDisposed && !_next.IsDisposed && !_monthLabel.IsDisposed;
        }
    }

    private void VerifyUsable()
    {
        VerifyOwnerThread();
        if (IsDisposed) throw new ObjectDisposedException(nameof(Calendar));
        if (!IsCompositionValid) throw new InvalidOperationException("Calendar-owned parts were modified; this calendar is no longer usable.");
    }
}
