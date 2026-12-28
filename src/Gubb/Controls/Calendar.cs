using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Globalization;

namespace Gubb.Controls;

/// <summary>A drawn Gregorian calendar that displays and selects one date.</summary>
/// <remarks>The displayed month and selected date are separate: browsing changes the former without changing
/// the latter. The allowed range defaults to all <see cref="DateOnly"/> values.</remarks>
public partial class Calendar : UiElement
{
    private enum ViewLevel : byte { Days, Months, Years }
    internal override string TestingControlKind => "Calendar";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (element is Button day && OwnsPart(day) && ReferenceEquals(FindOwner(day), this) && IsSelectedDay(day))
            contribution.Add(FrameworkStyleDefaults.CalendarDaySelectedBackground);

        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.CalendarRootDisplay);
            contribution.Add(FrameworkStyleDefaults.CalendarRootDirection);
            contribution.AddProperty(FrameworkStyleDefaults.CalendarRootGap);
            contribution.Add(FrameworkStyleDefaults.CalendarRootHeight);
            contribution.Add(FrameworkStyleDefaults.CalendarRootFlexBasis);
            contribution.Add(FrameworkStyleDefaults.CalendarRootMinHeight);
            contribution.Add(FrameworkStyleDefaults.CalendarRootFlexShrink);
            return false;
        }
        if (element.Parent is Calendar rowOwner && ReferenceEquals(rowOwner, this) && OwnsLayoutPart(element) &&
            element.HasClass("calendar-layout-row"))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.CalendarRowDisplay);
            contribution.Add(FrameworkStyleDefaults.CalendarRowDirection);
            contribution.AddProperty(FrameworkStyleDefaults.CalendarRowGap);
            contribution.Add(FrameworkStyleDefaults.CalendarRowHeight);
            contribution.Add(FrameworkStyleDefaults.CalendarRowFlexBasis);
            contribution.Add(FrameworkStyleDefaults.CalendarRowMinHeight);
            contribution.Add(FrameworkStyleDefaults.CalendarRowFlexShrink);
            return false;
        }
        if (element.HasClass("calendar-layout-cell") && element.Parent is UiElement row &&
            row.HasClass("calendar-layout-row") && ReferenceEquals(row.Parent, this) && OwnsLayoutPart(element))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Discover(StyleProperties.TextAlign);
            contribution.Add(IsMonthLabel(element)
                ? FrameworkStyleDefaults.CalendarMonthFlexGrow
                : FrameworkStyleDefaults.CalendarCellFlexGrow);
            contribution.Add(FrameworkStyleDefaults.CalendarCellFlexBasis);
            contribution.Add(FrameworkStyleDefaults.CalendarCellMinWidth);
            contribution.Add(FrameworkStyleDefaults.CalendarPartTextAlignment);
            if (element is Button button && !ReferenceEquals(button, _monthLabel))
            {
                contribution.Add(FrameworkStyleDefaults.CalendarDayPaddingLeft);
                contribution.Add(FrameworkStyleDefaults.CalendarDayPaddingRight);
            }
            return false;
        }
        return false;
    }

    private readonly Button _previous = new("Prev");
    private readonly Button _next = new("Next");
    private readonly Button _monthLabel = new();
    private readonly Button _back = new("Back");
    private readonly Button[] _days = new Button[42];
    private readonly Label[] _weekdays = new Label[7];
    private readonly UiElement[] _weeks = new UiElement[6];
    private readonly UiElement _header = Row();
    private readonly UiElement _weekdayRow = Row();
    private readonly UiElement _backRow = Row();
    private readonly DateOnly?[] _mappedDates = new DateOnly?[42];
    private DateOnly _displayMonth;
    private ViewLevel _viewLevel;
    private DateOnly? _selectedDate;
    private DateOnly _candidate;
    private DateOnly _minimumDate = DateOnly.MinValue;
    private DateOnly _maximumDate = DateOnly.MaxValue;
    private long _mappingRevision;
    private DateOnly? _logicalFocusedDate;
    private EventHandler<CalendarSelectionChangedEventArgs>? _selectionChanged;
    internal Action<DateOnly>? DayActivated { get; set; }
    internal readonly record struct FocusSnapshot(object Binding, long OwnerAttachment, long OwnerDisableRevision,
        Button FocusedButton, long ButtonAttachment, DateOnly Date, long KeyboardFocusRevision, long InputRevision, long MappingRevision);
    internal readonly record struct ButtonSnapshot(Calendar Owner, Button Part, DateOnly Date, long OwnerAttachment,
        long OwnerDisableRevision, long PartAttachment, long MappingRevision, long FocusRevision, long InputRevision, long CaptureId);
    private sealed class ButtonInputReceipt(ButtonSnapshot snapshot, bool pointer, ControlCoordinator coordinator,
        ControlCoordinator.MenuInputState rootState, bool requireKeyboardFocus)
    {
        internal ButtonSnapshot Snapshot { get; set; } = snapshot;
        internal bool Pointer { get; } = pointer;
        internal ControlCoordinator Coordinator { get; } = coordinator;
        internal ControlCoordinator.MenuInputState RootState { get; } = rootState;
        internal bool RequireKeyboardFocus { get; } = requireKeyboardFocus;
        internal long PressIdentity { get; set; }
        internal bool Retired { get; set; }
        internal bool RetiredRootFactsCurrent { get; set; }
    }
    internal readonly record struct FocusIntent(FocusSnapshot Snapshot, long MappingRevision, DateOnly? NavigationDate);
    private ControlCoordinator? _inputCoordinator;
    private long _inputCoordinatorAttachment;
    private FocusIntent? _pendingFocusIntent;
    private ButtonSnapshot? _activeButtonSnapshot;
    private long _nextButtonSnapshotId;

    internal override void BindInputCoordinator(ControlCoordinator root)
    {
        if (ReferenceEquals(_inputCoordinator, root) && _inputCoordinatorAttachment == AttachmentVersion) return;
        if (_inputCoordinator is not null)
            throw new InvalidOperationException("The Calendar is already bound to another control coordinator.");
        _inputCoordinator = root;
        _inputCoordinatorAttachment = AttachmentVersion;
        _pendingFocusIntent = null;
    }
    internal override void UnbindInputCoordinator(ControlCoordinator root, long attachmentVersion)
    {
        if (!ReferenceEquals(_inputCoordinator, root) || _inputCoordinatorAttachment != attachmentVersion) return;
        _inputCoordinator = null;
        _inputCoordinatorAttachment = 0;
        _logicalFocusedDate = null;
        _pendingFocusIntent = null;
    }

    internal override FocusReconciliationResult ReconcileOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority, bool afterLayout,
        bool inputCancellationCompleted)
    {
        if (!ReferenceEquals(_inputCoordinator, root) || !ReferenceEquals(root.FocusedControlForOwner, source) ||
            root.FocusedAttachmentVersion != sourceAttachment || !root.IsFocusContinuationCurrent(passAuthority))
            return FocusReconciliationResult.Superseded;
        if (!TryGetPendingFocusIntent(out FocusIntent intent)) return FocusReconciliationResult.Continue;
        if (!ReferenceEquals(intent.Snapshot.FocusedButton, source) || intent.Snapshot.ButtonAttachment != sourceAttachment)
            return FocusReconciliationResult.Continue;
        if (!afterLayout) return FocusReconciliationResult.PreserveExactFocus;
        if (!TryChoosePendingFocusTarget(intent, out Button? target) || target is null ||
            !IsPendingFocusTargetAvailable(root, target))
        {
            RetirePendingFocusIntent(intent);
            return FocusReconciliationResult.Continue;
        }
        bool alreadyFocused = ReferenceEquals(root.FocusedControlForOwner, target);
        if (alreadyFocused)
        {
            CompletePendingFocusIntent(intent, target, alreadyFocused: true);
            return FocusReconciliationResult.Continue;
        }
        bool IsCurrentIntent() => root.IsFocusContinuationCurrent(passAuthority) &&
            ReferenceEquals(root.FocusedControlForOwner, source) && root.FocusedAttachmentVersion == sourceAttachment &&
            TryGetPendingFocusIntent(out FocusIntent current) && current == intent;
        bool focused = root.TrySetFocusedControlFromOwner(target, IsCurrentIntent,
            () => IsPendingFocusTargetAvailable(root, target), ControlCoordinator.NumericFocusDisposition.Preserve);
        if (!focused) return IsCurrentIntent()
            ? FocusReconciliationResult.PreserveExactFocus : FocusReconciliationResult.Superseded;
        CompletePendingFocusIntent(intent, target, alreadyFocused: false);
        return FocusReconciliationResult.Continue;
    }

    internal override bool OwnsFocusReconciliationSource(Control source) =>
        source is Button button && ReferenceEquals(button.CollectionOwner, this) || base.OwnsFocusReconciliationSource(source);

    /// <summary>Creates a calendar displaying the month containing <paramref name="displayMonth"/>.</summary>
    /// <param name="displayMonth">Any date in the month to display; its day is ignored.</param>
    public Calendar(DateOnly displayMonth)
    {
        Tag = "calendar";
        _displayMonth = FirstOfMonth(displayMonth);
        _candidate = _displayMonth;
        _header.AddClass("calendar-layout-row");
        _weekdayRow.AddClass("calendar-layout-row");
        _backRow.AddClass("calendar-layout-row");
        _weekdayRow.AddClass("calendar-weekday-row");
        _header.AddChild(_previous); _header.AddChild(_monthLabel); _header.AddChild(_next);
        _back.AddClass("calendar-back");
        _back.AddClass("calendar-layout-cell");
        _back.SetFrameworkThemeFace(false);
        _back.IsTabStop = true;
        _back.CollectionOwner = this;
        _back.OwnerClick += BackClick;
        _backRow.AddChild(_back);
        _monthLabel.AddClass("calendar-month");
        _monthLabel.SetFrameworkThemeFace(false);
        _monthLabel.OwnerClick += HeaderClick;
        _previous.IsTabStop = _next.IsTabStop = _monthLabel.IsTabStop = true;
        _previous.CollectionOwner = _next.CollectionOwner = _monthLabel.CollectionOwner = this;
        _previous.OwnerClick += PreviousClick;
        _next.OwnerClick += NextClick;
        AddChild(_header);
        string[] names = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
        for (int i = 0; i < 7; i++) { _weekdays[i] = new Label { Text = names[i] }; _weekdayRow.AddChild(_weekdays[i]); }
        AddChild(_weekdayRow);
        AddChild(_backRow);
        for (int row = 0; row < 6; row++)
        {
            var week = _weeks[row] = Row();
            week.AddClass("calendar-layout-row");
            for (int column = 0; column < 7; column++)
            {
                int index = row * 7 + column;
                var day = _days[index] = new Button();
                day.CollectionOwner = this;
                day.SetFrameworkThemeFace(false);
                day.AddClass("calendar-day");
                SetEqualFlexCell(day);
                day.IsTabStop = index == 0;
                day.OwnerClick += DayClick;
                week.AddChild(day);
            }
            AddChild(week);
        }
        RefreshParts();
    }

    /// <summary>Initialises a derived calendar from the display month in compiled control data.</summary>
    /// <param name="construction">Compiled construction context supplied by the UI loader.</param>
    protected Calendar(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<CalendarCompiledModel>().DisplayMonth) { }

    /// <summary>Gets or sets the first day of the month currently displayed.</summary>
    /// <remarks>Assigning another day selects that day's month. The month must intersect the allowed date range.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The assigned month does not intersect the allowed range.</exception>
    public DateOnly DisplayMonth
    {
        get { VerifyOwnerThread(); return _displayMonth; }
        set
        {
            VerifyUsable();
            DateOnly month = FirstOfMonth(value);
            if (!MonthIntersects(month, _minimumDate, _maximumDate)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_displayMonth == month && _viewLevel == ViewLevel.Days) return;
            FocusSnapshot? focusedDate = CaptureFocusedDate();
            _viewLevel = ViewLevel.Days;
            _displayMonth = month;
            unchecked { _mappingRevision++; }
            long expectedMappingRevision = _mappingRevision;
            ReconcileCandidate(); RefreshParts(); ReconcileFocusedDate(focusedDate, expectedMappingRevision);
        }
    }

    /// <summary>Gets or sets the selected date, or null when no date is selected.</summary>
    /// <remarks>Setting a date outside the allowed range throws. When the selection changes to a date in another month,
    /// that month is displayed. Assigning the already selected date does not change the displayed month.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The assigned date is outside the allowed range.</exception>
    public DateOnly? SelectedDate
    {
        get { VerifyOwnerThread(); return _selectedDate; }
        set { VerifyUsable(); if (value is { } date && !InRange(date)) throw new ArgumentOutOfRangeException(nameof(value)); SetSelection(value); }
    }

    /// <summary>Gets the inclusive first date that can be selected.</summary>
    public DateOnly MinimumDate { get { VerifyOwnerThread(); return _minimumDate; } }
    /// <summary>Gets the inclusive last date that can be selected.</summary>
    public DateOnly MaximumDate { get { VerifyOwnerThread(); return _maximumDate; } }
    /// <summary>Occurs when the selected date changes through a property update or calendar interaction.</summary>
    /// <remarks>Changing the range raises this event if it clears an out-of-range selection.</remarks>
    public event EventHandler<CalendarSelectionChangedEventArgs> SelectionChanged
    { add { VerifyOwnerThread(); _selectionChanged += value; } remove { VerifyOwnerThread(); _selectionChanged -= value; } }

    /// <summary>Sets the inclusive selectable date range.</summary>
    /// <remarks>The displayed month is moved to the nearest range edge when needed. A selection outside the new range is cleared.</remarks>
    /// <param name="minimumDate">First selectable date.</param>
    /// <param name="maximumDate">Last selectable date.</param>
    /// <exception cref="ArgumentException"><paramref name="minimumDate"/> is later than <paramref name="maximumDate"/>.</exception>
    public void SetRange(DateOnly minimumDate, DateOnly maximumDate)
    {
        VerifyUsable();
        if (minimumDate > maximumDate) throw new ArgumentException("The minimum date must not exceed the maximum date.");
        if (_minimumDate == minimumDate && _maximumDate == maximumDate) return;
        FocusSnapshot? focusedDate = CaptureFocusedDate();
        DateOnly? oldSelection = _selectedDate;
        _minimumDate = minimumDate; _maximumDate = maximumDate;
        DateOnly first = FirstOfMonth(minimumDate), last = FirstOfMonth(maximumDate);
        if (_displayMonth < first) _displayMonth = first;
        else if (_displayMonth > last) _displayMonth = last;
        if (_selectedDate is { } value && (value < minimumDate || value > maximumDate)) _selectedDate = null;
        DateOnly? newSelection = _selectedDate;
        ReconcileCandidate(); unchecked { _mappingRevision++; }
        long expectedMappingRevision = _mappingRevision;
        RefreshParts(); ReconcileFocusedDate(focusedDate, expectedMappingRevision);
        PublishSelectionChanged(oldSelection, newSelection);
    }

    private bool InRange(DateOnly date) => date >= _minimumDate && date <= _maximumDate;
    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);
    private static bool MonthIntersects(DateOnly month, DateOnly min, DateOnly max)
    {
        month = FirstOfMonth(month);
        return month.AddDays(DateTime.DaysInMonth(month.Year, month.Month) - 1) >= min && month <= max;
    }

    private void SetSelection(DateOnly? value)
    {
        if (_selectedDate == value) return;
        FocusSnapshot? focusedDate = CaptureFocusedDate();
        DateOnly? old = _selectedDate; _selectedDate = value;
        _viewLevel = ViewLevel.Days;
        if (value is { } date) { _displayMonth = FirstOfMonth(date); _candidate = date; }
        else ReconcileCandidate();
        unchecked { _mappingRevision++; }
        long expectedMappingRevision = _mappingRevision;
        RefreshParts(); ReconcileFocusedDate(focusedDate, expectedMappingRevision);
        PublishSelectionChanged(old, value);
    }

    private void PublishSelectionChanged(DateOnly? oldDate, DateOnly? newDate)
    {
        if (oldDate == newDate) return;
        EventHandler<CalendarSelectionChangedEventArgs>? handlers = _selectionChanged;
        var args = new CalendarSelectionChangedEventArgs(oldDate, newDate);
        DispatchEvent(args, OnSelectionChanged, () => handlers?.Invoke(this, args));
    }

    /// <summary>Raises <see cref="SelectionChanged"/> after the effective selection changes.</summary>
    /// <param name="args">The previous and new selected dates.</param>
    protected virtual void OnSelectionChanged(CalendarSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    internal void Browse(int delta)
    {
        VerifyUsable();
        if (_viewLevel == ViewLevel.Months)
        {
            int targetYear = _displayMonth.Year + delta;
            if (targetYear is < 1 or > 9999 || !YearIntersects(targetYear, _minimumDate, _maximumDate)) return;
            ChangePeriodPage(CandidateForPeriod(new DateOnly(targetYear, _displayMonth.Month, 1)));
            return;
        }
        if (_viewLevel == ViewLevel.Years)
        {
            int firstYear = YearPageStart(_candidate.Year) + delta * 12;
            if (!CanShowYearPage(firstYear)) return;
            ChangePeriodPage(CandidateForPeriod(new DateOnly(firstYear, 1, 1)));
            return;
        }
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

    private void HeaderClick(object? sender, EventArgs e)
    {
        if (_viewLevel == ViewLevel.Days) ChangeFocusedView(ViewLevel.Months, _candidate);
        else if (_viewLevel == ViewLevel.Months) ChangeFocusedView(ViewLevel.Years, _candidate);
    }

    private void BackClick(object? sender, EventArgs e) => TryGoBack();

    internal bool TryGoBack()
    {
        if (_viewLevel == ViewLevel.Days) return false;
        ViewLevel target = _viewLevel == ViewLevel.Years ? ViewLevel.Months : ViewLevel.Days;
        ChangeFocusedView(target, CandidateForPeriod(_candidate), captureNavigationFocus: true);
        return true;
    }

    private void ChangeFocusedView(ViewLevel level, DateOnly candidate, bool captureNavigationFocus = false)
    {
        VerifyUsable();
        if (_viewLevel == level && _candidate == candidate) return;
        FocusSnapshot? focused = CaptureFocusedDate(captureNavigationFocus);
        _viewLevel = level;
        _candidate = Clamp(candidate);
        if (level is ViewLevel.Days or ViewLevel.Months) _displayMonth = FirstOfMonth(_candidate);
        unchecked { _mappingRevision++; }
        long expectedMappingRevision = _mappingRevision;
        RefreshParts();
        ReconcileFocusedDate(focused, expectedMappingRevision);
    }

    private void ChangePeriodPage(DateOnly candidate)
    {
        _candidate = Clamp(candidate);
        if (_viewLevel == ViewLevel.Months) _displayMonth = FirstOfMonth(_candidate);
        _pendingFocusIntent = null;
        unchecked { _mappingRevision++; }
        RefreshParts();
    }

    private static int YearPageStart(int year) => ((year - 1) / 12) * 12 + 1;
    private static bool YearIntersects(int year, DateOnly min, DateOnly max) =>
        year >= min.Year && year <= max.Year;
    private bool CanShowYearPage(int firstYear)
    {
        if (firstYear is < 1 or > 9999) return false;
        int count = Math.Min(12, 10000 - firstYear);
        for (int offset = 0; offset < count; offset++)
            if (YearIntersects(firstYear + offset, _minimumDate, _maximumDate)) return true;
        return false;
    }

    internal bool Navigate(EditorKey key, out Button? focusTarget)
        => Navigate(key, out focusTarget, navigationFocus: null);

    private bool Navigate(EditorKey key, out Button? focusTarget, FocusSnapshot? navigationFocus)
    {
        VerifyUsable(); focusTarget = null;
        if (key is not (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)) return false;
        if (_viewLevel != ViewLevel.Days)
        {
            DateOnly periodKey = PeriodKey(_candidate);
            int current = -1;
            for (int slot = 0; slot < 12; slot++)
                if (_mappedDates[PeriodCellIndex(slot)] == periodKey) { current = slot; break; }
            if (current < 0) return false;
            int targetIndex = key switch
            {
                EditorKey.Left => current % 3 == 0 ? current : current - 1,
                EditorKey.Right => current % 3 == 2 ? current : current + 1,
                EditorKey.Up => current < 3 ? current : current - 3,
                EditorKey.Down => current >= 9 ? current : current + 3,
                EditorKey.Home => FirstAvailablePeriodCell(),
                EditorKey.End => LastAvailablePeriodCell(),
                _ => current
            };
            if (targetIndex == current || targetIndex is < 0 or >= 12 || !IsPartAvailable(PeriodCell(targetIndex))) return true;
            _candidate = CandidateForPeriod(_mappedDates[PeriodCellIndex(targetIndex)]!.Value);
            if (_viewLevel == ViewLevel.Months) _displayMonth = FirstOfMonth(_candidate);
            unchecked { _mappingRevision++; }
            ReconcileFocusedDate(navigationFocus, _mappingRevision, _candidate);
            RefreshParts();
            focusTarget = PeriodCell(targetIndex);
            return true;
        }
        DateOnly requested = key switch
        {
            EditorKey.Left => SafeAdd(_candidate, -1), EditorKey.Right => SafeAdd(_candidate, 1),
            EditorKey.Up => SafeAdd(_candidate, -7), EditorKey.Down => SafeAdd(_candidate, 7),
            EditorKey.Home => FirstPermittedDate(), EditorKey.End => LastPermittedDate(), _ => _candidate
        };
        DateOnly target = Clamp(requested);
        _candidate = target;
        _displayMonth = FirstOfMonth(target);
        unchecked { _mappingRevision++; }
        ReconcileFocusedDate(navigationFocus, _mappingRevision, target);
        RefreshParts();
        focusTarget = _days[Array.IndexOf(_mappedDates, target)];
        return true;
    }

    internal bool OwnsPart(Control control) => ReferenceEquals(control, _previous) || ReferenceEquals(control, _next) ||
        ReferenceEquals(control, _monthLabel) || ReferenceEquals(control, _back) || _days.Contains(control, ReferenceEqualityComparer.Instance);
    internal override UiElement? ResolvePublicHitOwner(Control hit) =>
        ReferenceEquals(hit.Parent, this) && OwnsPart(hit) ? this : null;
    internal static Calendar? FindOwner(UiNode node)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
        {
            if (current.IsDisposed) return null;
            if (current is Calendar calendar) return calendar;
        }
        return null;
    }
    internal override bool OwnsInputPart(Control part) => OwnsPart(part);
    internal override OwnedButtonStartAdmission CaptureOwnedButtonStartAdmission(Button button,
        OwnedButtonPressStart admission)
    {
        object? receipt = null;
        if (admission.Coordinator is { } coordinator)
        {
            ControlCoordinator.MenuInputState rootState = coordinator.CaptureMenuInputState();
            bool rootStateMatches = rootState.InputRevision == admission.InputRevision &&
                rootState.FocusRevision == admission.FocusRevision &&
                rootState.InteractionGeneration == admission.InteractionGeneration &&
                rootState.KeyboardFocused == admission.KeyboardFocused;
            bool requireKeyboardFocus = !admission.Pointer && !coordinator.OwnsRoot;
            if (rootStateMatches && TryCaptureButtonSnapshot(button, requireKeyboardFocus,
                rootState.KeyboardFocused, rootState.Focus, rootState.FocusRevision, rootState.InputRevision,
                out ButtonSnapshot snapshot))
                receipt = new ButtonInputReceipt(snapshot, admission.Pointer, coordinator, rootState, requireKeyboardFocus);
        }
        return !admission.Pointer && IsNavigableCell(button) && receipt is null
            ? OwnedButtonStartAdmission.Refuse()
            : OwnedButtonStartAdmission.Accept(receipt);
    }
    internal override bool IsOwnedButtonStartStateCurrent(Button button, object admission) =>
        admission is ButtonInputReceipt receipt && ReferenceEquals(receipt.Snapshot.Part, button) &&
        IsCurrentButtonSnapshot(receipt.Snapshot) && (receipt.Pointer ||
            receipt.Coordinator.IsMenuInputStateCurrent(receipt.RootState) &&
            (!receipt.RequireKeyboardFocus || receipt.RootState.KeyboardFocused && ReferenceEquals(receipt.RootState.Focus, button)));
    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (start.Admission is not ButtonInputReceipt receipt || receipt.PressIdentity != 0 ||
            receipt.Pointer != start.Pointer || !ReferenceEquals(receipt.Snapshot.Part, button) ||
            !ReferenceEquals(receipt.Coordinator, start.Coordinator)) return null;
        if (receipt.Pointer)
            receipt.Snapshot = receipt.Snapshot with { InputRevision = start.InputRevision, FocusRevision = start.FocusRevision };
        if (!IsCurrentButtonSnapshot(receipt.Snapshot)) return null;
        receipt.PressIdentity = identity;
        BeginButtonSnapshot(receipt.Snapshot);
        return GetActiveButtonSnapshot(receipt.Snapshot.CaptureId) is { } active && Nullable.Equals(active, receipt.Snapshot)
            ? receipt : null;
    }
    internal override object? CaptureOwnedButtonReleaseState(Button button, long identity, object receipt) =>
        receipt is ButtonInputReceipt capture && capture.PressIdentity == identity && ReferenceEquals(capture.Snapshot.Part, button) &&
        IsOwnedButtonPressCurrent(button, identity, capture) ? capture : null;
    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is ButtonInputReceipt capture && capture.PressIdentity == identity && ReferenceEquals(capture.Snapshot.Part, button) &&
        IsCurrentButtonSnapshot(capture.Snapshot) && (capture.Retired
            ? capture.RetiredRootFactsCurrent
            : GetActiveButtonSnapshot(capture.Snapshot.CaptureId) is { } active && Nullable.Equals(active, capture.Snapshot) &&
                (capture.Pointer || IsCurrentSpaceButtonRoot(capture, button, requireActivePress: true)));
    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is ButtonInputReceipt capture && capture.PressIdentity == identity && ReferenceEquals(capture.Snapshot.Part, button))
            RetireButtonSnapshot(capture.Snapshot);
    }
    internal override void EndOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is not ButtonInputReceipt capture || capture.PressIdentity != identity ||
            !ReferenceEquals(capture.Snapshot.Part, button) || capture.Retired) return;
        bool active = GetActiveButtonSnapshot(capture.Snapshot.CaptureId) is { } current && Nullable.Equals(current, capture.Snapshot);
        capture.RetiredRootFactsCurrent = active && IsCurrentButtonSnapshot(capture.Snapshot) &&
            (capture.Pointer || IsCurrentSpaceButtonRoot(capture, button, requireActivePress: true));
        RetireButtonSnapshot(capture.Snapshot);
        capture.Retired = true;
    }
    internal override void CompleteOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object releaseSnapshot, object? releaseEligibility, bool activate, Func<bool> activationCurrent,
        ControlCoordinator.InputOwner owner, long attachment, long focusRevision, long retiredInput,
        long retiredInteraction, ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY, bool checkMarkerReleased)
    {
        if (releaseSnapshot is not ButtonInputReceipt capture || capture.PressIdentity != identity ||
            !ReferenceEquals(capture.Snapshot.Part, button) || !capture.Retired || !capture.RetiredRootFactsCurrent) return;
        bool dispatch = activate && IsCurrentButtonSnapshot(capture.Snapshot) && activationCurrent();
        if (dispatch && !button.IsDisposed) button.DispatchClick();
    }

    private static bool IsCurrentSpaceButtonRoot(ButtonInputReceipt capture, Button button, bool requireActivePress)
    {
        ControlCoordinator.MenuInputState current = capture.Coordinator.CaptureMenuInputState();
        return current.InputRevision == capture.Snapshot.InputRevision && current.FocusRevision == capture.Snapshot.FocusRevision &&
            current.KeyboardFocused && ReferenceEquals(current.Focus, button) && current.FocusAttachment == capture.Snapshot.PartAttachment &&
            current.InteractionGeneration == unchecked(capture.RootState.InteractionGeneration + 1) &&
            (!requireActivePress || current.InputOwnerValue == (int)ControlCoordinator.InputOwner.Space &&
                ReferenceEquals(current.ActiveControl, button) && current.ActiveAttachment == capture.Snapshot.PartAttachment);
    }

    internal static bool AcceptsKeyboardCommandModifiers(bool shift, bool control, bool alt) => !shift && !control && !alt;
    internal bool SuppressKeyboardActivationRepeat(bool repeat) => repeat;

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (key == EditorKey.Escape)
            return !repeat && AcceptsKeyboardCommandModifiers(shift, control || super, alt) && TryGoBack();
        if (focusedPart is not Button button || !OwnsInputPart(button)) return false;
        if (ReferenceEquals(button, _back) && key == EditorKey.Enter)
            return !repeat && AcceptsKeyboardCommandModifiers(shift, control || super, alt) && TryGoBack();
        if (key is EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)
            return IsGridCell(button) && NavigateFocusedDate(root, key, shift, control || super, alt);
        if (key == EditorKey.Enter)
            return ActivateFocusedDate(root, button, repeat, shift, control || super, alt);
        return false;
    }

    private bool NavigateFocusedDate(ControlCoordinator root, EditorKey key, bool shift, bool control, bool alt)
    {
        if (!root.HasKeyboardFocus || !root.InputOwnerIsNone) return false;
        if (!AcceptsKeyboardCommandModifiers(shift, control, alt)) return false;
        root.EnsureCurrentForOwner();
        if (!root.HasKeyboardFocus || !root.InputOwnerIsNone || root.FocusedControlForOwner is not Button focused) return false;
        if (!IsGridCell(focused)) return false;
        if (!IsOwnerEligible || !OwnsPart(focused) || !IsNavigableCell(focused) || !IsPartAvailable(focused)) return false;
        ControlCoordinator.FocusedKeyStamp focusStamp = root.CaptureFocusedKeyStampForOwner(focused, captureDisable: false);

        long ownerAttachment = AttachmentVersion;
        long ownerDisableRevision = DisableRevision;
        long mappingRevision = MappingRevision;
        FocusSnapshot? focusSnapshot = CaptureFocusedDate();
        if (!Navigate(key, out Button? candidate, focusSnapshot) || candidate is null) return false;

        long expectedMappingRevision = unchecked(mappingRevision + 1);
        if (!TryCaptureButtonSnapshot(candidate, requireKeyboardFocus: false, root.HasKeyboardFocus, focused,
                focusStamp.FocusRevision, focusStamp.InputRevision, out ButtonSnapshot targetSnapshot) ||
            targetSnapshot.OwnerAttachment != ownerAttachment ||
            targetSnapshot.OwnerDisableRevision != ownerDisableRevision ||
            targetSnapshot.MappingRevision != expectedMappingRevision) return true;

        Button target = targetSnapshot.Part;
        if (!IsCurrentPartInRoot(root, target) || !IsCurrentButtonSnapshot(targetSnapshot)) return true;
        root.EnsureCurrentForOwner();
        if (!IsCurrentPartInRoot(root, target) || !IsCurrentButtonSnapshot(targetSnapshot)) return true;
        if (root.IsCurrentKeyboardTargetForOwner(target, targetSnapshot.PartAttachment) &&
            ReferenceEquals(root.FocusedControlForOwner, target)) return true;

        if (!root.IsFocusedKeyStampCurrentForOwner(focusStamp)) return true;
        bool hasPendingIntent = TryGetPendingFocusIntent(out FocusIntent pendingIntent);
        bool focusedTarget = root.TrySetFocusedControlFromOwner(target,
            () => root.IsFocusedKeyStampCurrentForOwner(focusStamp) &&
                ReferenceEquals(FindOwner(focused), this),
            () => IsCurrentPartInRoot(root, target) && IsCurrentButtonSnapshot(targetSnapshot) &&
                root.IsCurrentKeyboardTargetForOwner(target, targetSnapshot.PartAttachment),
            ControlCoordinator.NumericFocusDisposition.Preserve);
        if (focusedTarget && hasPendingIntent) CompletePendingFocusIntent(pendingIntent, target, alreadyFocused: false);
        return true;
    }

    private bool IsCurrentPartInRoot(ControlCoordinator root, Control part) =>
        !IsDisposed && !part.IsDisposed && root.IsInRootForOwner(this) &&
        root.IsCurrentUiElementForOwner(this) && root.IsInRootForOwner(part) && root.IsCurrentUiElementForOwner(part);

    private bool IsPendingFocusTargetAvailable(ControlCoordinator root, Button target) =>
        IsCurrentPartInRoot(root, target) &&
        root.IsEnabledForOwner(target) && root.HasPlacementForOwner(target);

    private bool ActivateFocusedDate(ControlCoordinator root, Button button, bool repeat, bool shift, bool control, bool alt)
    {
        if (!root.HasKeyboardFocus || !root.InputOwnerIsNone || !ReferenceEquals(root.FocusedControlForOwner, button) ||
            !OwnsPart(button) || !IsNavigableCell(button) ||
            !AcceptsKeyboardCommandModifiers(shift, control, alt)) return false;
        if (!IsCurrentPartInRoot(root, button) ||
            !TryCaptureButtonSnapshot(button, requireKeyboardFocus: true, root.HasKeyboardFocus, root.FocusedControlForOwner,
                root.KeyboardFocusRevisionForOwner, root.InputRevisionForOwner, out ButtonSnapshot snapshot)) return true;
        if (SuppressKeyboardActivationRepeat(repeat)) return true;
        root.EnsureCurrentForOwner();
        if (root.InputOwnerIsNone && IsCurrentButtonSnapshot(snapshot) &&
            root.IsCurrentKeyboardTargetForOwner(button, snapshot.PartAttachment) &&
            root.IsFocusedControlForOwner(button) && root.KeyboardFocusRevisionForOwner == snapshot.FocusRevision &&
            root.InputRevisionForOwner == snapshot.InputRevision)
            button.DispatchClick();
        return true;
    }
    internal override UiElement? ResolveOwnedButtonInputFocusTarget(Button button) => OwnsPart(button) ? button : null;
    internal override bool IsOwnedButtonEnabled(Button button) => IsInputPartAvailable(button);
    internal bool IsMonthLabel(UiElement element) => ReferenceEquals(element, _monthLabel);
    internal bool OwnsLayoutPart(UiElement element) => ReferenceEquals(element, _header) || ReferenceEquals(element, _weekdayRow) ||
        ReferenceEquals(element, _backRow) ||
        ReferenceEquals(element, _weeks[0]) || ReferenceEquals(element, _weeks[1]) || ReferenceEquals(element, _weeks[2]) ||
        ReferenceEquals(element, _weeks[3]) || ReferenceEquals(element, _weeks[4]) || ReferenceEquals(element, _weeks[5]) ||
        ReferenceEquals(element, _monthLabel) || ReferenceEquals(element, _weekdays[0]) || ReferenceEquals(element, _weekdays[1]) ||
        ReferenceEquals(element, _weekdays[2]) || ReferenceEquals(element, _weekdays[3]) || ReferenceEquals(element, _weekdays[4]) ||
        ReferenceEquals(element, _weekdays[5]) || ReferenceEquals(element, _weekdays[6]) ||
        element is Button button && OwnsPart(button);
    internal bool HasCompiledInitialState(DateOnly compiledDisplayMonth, DateOnly? compiledSelectedDate, bool requireFresh) => !IsDisposed && _viewLevel == ViewLevel.Days &&
        (!requireFresh || !OwnerThreadId.HasValue && Parent is null && InlineStyle.Declarations.Count == 0) &&
        _selectedDate is null && MonthIntersects(_displayMonth, _minimumDate, _maximumDate) &&
        _candidate == Clamp(_displayMonth) && MonthIntersects(compiledDisplayMonth, _minimumDate, _maximumDate) &&
        (compiledSelectedDate is null || InRange(compiledSelectedDate.Value)) && IsEnabled && !IsHovered && !IsFocused && !IsActive &&
        _inputCoordinator is null &&
        _pendingFocusIntent is null && _activeButtonSnapshot is null && IsCompositionValid &&
        _monthLabel.Caption == _displayMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture) &&
        CalendarPartsHaveStyleScaffold() && PartsHaveDefaultInputState();

    internal bool HasCompiledModelState(DateOnly displayMonth, DateOnly? selectedDate) => !IsDisposed && IsCompositionValid &&
        _displayMonth == displayMonth && _selectedDate == selectedDate && MonthIntersects(displayMonth, _minimumDate, _maximumDate) &&
        (selectedDate is null || InRange(selectedDate.Value));

    internal bool HasCompiledScaffold => !IsDisposed && IsCompositionValid;

    private bool PartsHaveDefaultInputState()
    {
        if (!_previous.IsTabStop || !_next.IsTabStop || !_monthLabel.IsTabStop || _back.IsTabStop || _back.IsEnabled ||
            _previous.IsPressed || _next.IsPressed || _monthLabel.IsPressed || _back.IsPressed ||
            _previous.IsHovered || _next.IsHovered || _monthLabel.IsHovered || _back.IsHovered ||
            _previous.IsFocused || _next.IsFocused || _monthLabel.IsFocused || _back.IsFocused ||
            _previous.IsActive || _next.IsActive || _monthLabel.IsActive || _back.IsActive) return false;
        foreach (Button day in _days)
            if (day.IsPressed || day.IsHovered || day.IsFocused || day.IsActive) return false;
        return true;
    }

    private bool CalendarPartsHaveStyleScaffold()
    {
        if (!HasCalendarRowStyle(_header) || !_header.Classes.Contains("calendar-layout-row", StringComparer.Ordinal) ||
            !HasCalendarRowStyle(_weekdayRow) || !_weekdayRow.Classes.Contains("calendar-layout-row", StringComparer.Ordinal) ||
            !_weekdayRow.Classes.Contains("calendar-weekday-row", StringComparer.Ordinal) ||
            !HasCalendarRowStyle(_backRow, LayoutDisplay.None) || !_backRow.Classes.Contains("calendar-layout-row", StringComparer.Ordinal)) return false;
        for (int index = 0; index < _weeks.Length; index++)
            if (!HasCalendarRowStyle(_weeks[index]) || !_weeks[index].Classes.Contains("calendar-layout-row", StringComparer.Ordinal)) return false;
        if (!HasCalendarCellStyle(_previous) || !HasCalendarCellStyle(_next) || !HasCalendarCellStyle(_monthLabel) || !HasCalendarCellStyle(_back) ||
            !_monthLabel.Classes.Contains("calendar-month", StringComparer.Ordinal)) return false;
        foreach (Label weekday in _weekdays) if (!HasCalendarCellStyle(weekday)) return false;
        foreach (Button day in _days)
            if (!HasCalendarCellStyle(day) || !day.Classes.Contains("calendar-day", StringComparer.Ordinal)) return false;
        return true;
    }

    private static bool HasCalendarRowStyle(UiElement row, LayoutDisplay? expectedDisplay = null) =>
        (expectedDisplay is { } display
            ? row.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay actualDisplay) && actualDisplay == display
            : !row.LocalStyle.TryGet(LayoutProperties.Display, out _)) &&
        !row.LocalStyle.TryGet(LayoutProperties.Direction, out _) &&
        !row.LocalStyle.TryGet(LayoutProperties.Gap, out _) && !row.LocalStyle.TryGet(LayoutProperties.Height, out _) &&
        !row.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) && !row.LocalStyle.TryGet(LayoutProperties.MinHeight, out _) &&
        !row.LocalStyle.TryGet(LayoutProperties.FlexShrink, out _);

    private static bool HasCalendarCellStyle(UiElement cell) => cell.Classes.Contains("calendar-layout-cell", StringComparer.Ordinal) &&
        !cell.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) &&
        !cell.LocalStyle.TryGet(LayoutProperties.MinWidth, out _);
    internal bool TryGetPartDate(Control control, out DateOnly date)
    {
        int index = _viewLevel == ViewLevel.Days ? Array.FindIndex(_days, day => ReferenceEquals(day, control)) : -1;
        date = index >= 0 ? _mappedDates[index] ?? default : default;
        return index >= 0 && _mappedDates[index] is not null;
    }
    internal bool TryCaptureButtonSnapshot(Button button, bool requireKeyboardFocus, bool keyboardFocused,
        Control? focusedControl, long focusRevision, long inputRevision, out ButtonSnapshot snapshot)
    {
        snapshot = default;
        if (!IsOwnerEligible || !OwnsPart(button) || !TryGetCellValue(button, out DateOnly date) || !IsPartAvailable(button) ||
            requireKeyboardFocus && (!keyboardFocused || !ReferenceEquals(focusedControl, button))) return false;
        snapshot = new(this, button, date, AttachmentVersion, DisableRevision, button.AttachmentVersion, MappingRevision,
            focusRevision, inputRevision, unchecked(++_nextButtonSnapshotId));
        return true;
    }
    internal bool IsCurrentButtonSnapshot(ButtonSnapshot snapshot) => ReferenceEquals(snapshot.Owner, this) && !IsDisposed && IsOwnerEligible &&
        AttachmentVersion == snapshot.OwnerAttachment && DisableRevision == snapshot.OwnerDisableRevision && IsInOwnedTree(snapshot.Part) &&
        !snapshot.Part.IsDisposed && OwnsPart(snapshot.Part) && snapshot.Part.AttachmentVersion == snapshot.PartAttachment &&
        MappingRevision == snapshot.MappingRevision && TryGetCellValue(snapshot.Part, out DateOnly date) && date == snapshot.Date &&
        IsPartAvailable(snapshot.Part);
    private bool IsInOwnedTree(Control part)
    {
        for (UiNode? node = part; node is not null; node = node.Parent) if (ReferenceEquals(node, this)) return true;
        return false;
    }
    internal void BeginButtonSnapshot(ButtonSnapshot snapshot) { if (IsCurrentButtonSnapshot(snapshot)) _activeButtonSnapshot = snapshot; }
    internal ButtonSnapshot? GetActiveButtonSnapshot(long captureId) => _activeButtonSnapshot is { } snapshot &&
        snapshot.CaptureId == captureId ? snapshot : null;
    internal void RetireButtonSnapshot(ButtonSnapshot snapshot)
    { if (Nullable.Equals(_activeButtonSnapshot, snapshot)) _activeButtonSnapshot = null; }
    internal bool IsSelectedDay(Button button) => button.HasClass("calendar-day-selected") && TryGetPartDate(button, out DateOnly date) && SelectedDate == date;
    private FocusSnapshot? CaptureFocusedDate(bool includeNavigationParts = false)
    {
        ControlCoordinator? root = _inputCoordinator;
        if (root is null || !root.HasKeyboardFocus || root.FocusedControlForOwner is not Button button) return null;
        if (!IsCurrentPartInRoot(root, button) || !IsOwnerEligible || !OwnsPart(button)) return null;
        if (!includeNavigationParts &&
            (ReferenceEquals(button, _previous) || ReferenceEquals(button, _next) || ReferenceEquals(button, _back))) return null;
        bool continuing = TryGetPendingFocusForButton(button, out FocusIntent intent, out bool stale);
        if (stale) return null;
        if (!continuing && (!root.IsCurrentKeyboardTargetForOwner(button, button.AttachmentVersion) || !IsPartAvailable(button))) return null;
        DateOnly mappedDate;
        if (continuing) mappedDate = intent.Snapshot.Date;
        else if (!TryGetCellValue(button, out mappedDate)) return null;
        DateOnly date = _logicalFocusedDate ?? mappedDate;
        if (!continuing) _logicalFocusedDate = date;
        return new FocusSnapshot(root, AttachmentVersion, DisableRevision, button, button.AttachmentVersion,
            _logicalFocusedDate ?? date, root.KeyboardFocusRevisionForOwner, root.InputRevisionForOwner, MappingRevision);
    }

    private bool IsFocusSnapshotCurrent(FocusSnapshot snapshot, bool checkMapping = true)
    {
        if (_inputCoordinator is not { } root || !ReferenceEquals(snapshot.Binding, root) || IsDisposed ||
            !IsOwnerEligible || AttachmentVersion != snapshot.OwnerAttachment || DisableRevision != snapshot.OwnerDisableRevision)
            return false;
        Button button = snapshot.FocusedButton;
        if (!OwnsPart(button) || button.IsDisposed || button.AttachmentVersion != snapshot.ButtonAttachment ||
            !ReferenceEquals(FindOwner(button), this) || _logicalFocusedDate != snapshot.Date) return false;
        if (!root.HasKeyboardFocus || !ReferenceEquals(root.FocusedControlForOwner, button) ||
            root.FocusedAttachmentVersion != snapshot.ButtonAttachment || !IsCurrentPartInRoot(root, button)) return false;
        return root.KeyboardFocusRevisionForOwner == snapshot.KeyboardFocusRevision &&
            root.InputRevisionForOwner == snapshot.InputRevision &&
            (!checkMapping || MappingRevision == snapshot.MappingRevision);
    }

    private void ReconcileFocusedDate(FocusSnapshot? snapshot, long mappingRevision, DateOnly? navigationDate = null)
    {
        if (MappingRevision != mappingRevision) return;
        if (snapshot is not { } captured || !IsFocusSnapshotCurrent(captured, checkMapping: false) ||
            !IsOwnerEligible || navigationDate is null && !TryGetCandidateCell(out _))
        { _pendingFocusIntent = null; return; }
        _pendingFocusIntent = new(captured, mappingRevision, navigationDate);
    }
    internal bool TryGetPendingFocusForButton(Button button, out FocusIntent intent, out bool stale)
    {
        intent = default;
        stale = false;
        if (_pendingFocusIntent is not { } pending || !ReferenceEquals(pending.Snapshot.FocusedButton, button)) return false;
        if (IsFocusSnapshotCurrent(pending.Snapshot, checkMapping: false))
        { intent = pending; return true; }
        stale = true;
        return false;
    }
    internal void SetFocusedPart(Control? part)
    {
        if (part is null) { _logicalFocusedDate = null; return; }
        if (ReferenceEquals(part, _previous) || ReferenceEquals(part, _next) || ReferenceEquals(part, _back))
        { _logicalFocusedDate = null; return; }
        if (TryGetCellValue(part, out DateOnly date) && IsPartAvailable(part)) OnDayFocused(date);
    }
    internal override void NotifyPartFocusChanged(Control part, bool focused)
    {
        if (OwnsPart(part)) SetFocusedPart(focused ? part : null);
    }
    internal bool TryGetPendingFocusIntent(out FocusIntent intent)
    {
        if (_pendingFocusIntent is { } pending && IsFocusSnapshotCurrent(pending.Snapshot, checkMapping: false) &&
            MappingRevision == pending.MappingRevision && TryGetCandidateCell(out _)) { intent = pending; return true; }
        _pendingFocusIntent = null; intent = default; return false;
    }
    internal bool TryChoosePendingFocusTarget(FocusIntent intent, out Button? target)
    {
        target = null;
        if (!Nullable.Equals(_pendingFocusIntent, intent)) return false;
        if (intent.NavigationDate is { } navigationDate)
            return navigationDate == _candidate && TryGetCandidateCell(out target);

        target = TryGetVisibleDay(intent.Snapshot.Date, out Button? preserved) ? preserved : null;
        target ??= TryGetCandidateCell(out Button? candidate) ? candidate : null;
        return target is not null;
    }
    internal void RetirePendingFocusIntent(FocusIntent intent)
    { if (Nullable.Equals(_pendingFocusIntent, intent)) _pendingFocusIntent = null; }
    internal void CompletePendingFocusIntent(FocusIntent intent, Button target, bool alreadyFocused)
    {
        if (!Nullable.Equals(_pendingFocusIntent, intent)) return;
        _pendingFocusIntent = null;
        if (alreadyFocused && TryGetCellValue(target, out DateOnly date)) OnDayFocused(date);
    }
    internal long MappingRevision => _mappingRevision;
    internal DateOnly CandidateDate => _candidate;
    internal bool IsPartAvailable(Control control)
    {
        if (ReferenceEquals(control, _back)) return _viewLevel != ViewLevel.Days;
        if (ReferenceEquals(control, _previous)) return CanBrowse(-1);
        if (ReferenceEquals(control, _next)) return CanBrowse(1);
        if (ReferenceEquals(control, _monthLabel)) return _viewLevel != ViewLevel.Years;
        int index = Array.FindIndex(_days, day => ReferenceEquals(day, control));
        int slot = index >= 0 ? PeriodSlot(index) : -1;
        if (index < 0 || _viewLevel != ViewLevel.Days && slot < 0 || _mappedDates[index] is not { } date) return false;
        return _viewLevel switch
        {
            ViewLevel.Days => InRange(date) && date.Month == _displayMonth.Month && date.Year == _displayMonth.Year,
            ViewLevel.Months => date.Year == _displayMonth.Year && MonthIntersects(date, _minimumDate, _maximumDate),
            ViewLevel.Years => date.Year >= YearPageStart(_candidate.Year) && date.Year < YearPageStart(_candidate.Year) + 12 &&
                YearIntersects(date.Year, _minimumDate, _maximumDate),
            _ => false
        };
    }
    internal bool IsNavigableDay(Control part) => OwnsPart(part) && TryGetPartDate(part, out _) && IsPartAvailable(part);
    internal bool IsNavigableCell(Control part) => OwnsPart(part) && IsPartAvailable(part);
    private bool IsGridCell(Control part) => Array.IndexOf(_days, part) >= 0 && IsNavigableCell(part);
    internal bool IsInputPartAvailable(Button button) => OwnsPart(button) && IsOwnerEligible && IsPartAvailable(button);
    internal bool IsOwnerEligible => !IsDisposed && IsEnabled && IsCompositionValid;
    internal bool TryGetVisibleDay(DateOnly date, out Button? button)
    {
        int index = _viewLevel == ViewLevel.Days ? Array.FindIndex(_mappedDates, mapped => mapped == date) : -1;
        button = index >= 0 && _days[index].IsEnabled ? _days[index] : null;
        return button is not null;
    }

    internal bool TryGetVisibleDayPlacement(DateOnly date, ControlCoordinator coordinator, LogicalBounds viewport,
        double? x, double? y, out Button? button, out LogicalBounds bounds, out LogicalBounds visible, out bool hit)
    {
        button = null;
        bounds = default;
        visible = default;
        hit = false;
        if (x.HasValue != y.HasValue || !IsOwnerEligible || date < _minimumDate || date > _maximumDate ||
            date.Year != _displayMonth.Year || date.Month != _displayMonth.Month ||
            !TryGetVisibleDay(date, out button) || button is null || !button.IsAttached || !IsPartAvailable(button) ||
            !coordinator.TryGetDisplayPlacement(button, out bounds, out LogicalBounds clip, completedLayoutOnly: true))
            return false;
        visible = bounds.Intersect(clip).Intersect(viewport);
        if (visible.Width <= 0 || visible.Height <= 0) return false;
        if (x is null) return true;
        if (x is not { } hitX || y is not { } hitY || !visible.Contains(hitX, hitY) ||
            !coordinator.TryGetActualHitPlacement(hitX, hitY, out Control? actual, out _, out _, out _, completedLayoutOnly: true))
            return false;
        hit = ReferenceEquals(actual, button);
        return hit;
    }

    internal bool TryGetCandidateDay(out Button? button) => TryGetVisibleDay(_candidate, out button);
    internal bool TryGetCandidateCell(out Button? button)
    {
        if (_viewLevel == ViewLevel.Days) return TryGetVisibleDay(_candidate, out button);
        int index = Array.FindIndex(_mappedDates, mapped => mapped == PeriodKey(_candidate));
        button = index >= 0 && PeriodSlot(index) >= 0 && IsPartAvailable(_days[index]) ? _days[index] : null;
        return button is not null;
    }
    internal void OnDayFocused(DateOnly date)
    {
        VerifyUsable();
        if (_viewLevel == ViewLevel.Days)
        {
            if (!InRange(date) || date.Month != _displayMonth.Month || date.Year != _displayMonth.Year) return;
            _candidate = date;
        }
        else
        {
            if (_viewLevel == ViewLevel.Months && !MonthIntersects(date, _minimumDate, _maximumDate) ||
                _viewLevel == ViewLevel.Years && !YearIntersects(date.Year, _minimumDate, _maximumDate)) return;
            _candidate = CandidateForPeriod(date);
            if (_viewLevel == ViewLevel.Months) _displayMonth = FirstOfMonth(_candidate);
        }
        _logicalFocusedDate = _candidate;
        DateOnly focusedCell = PeriodKey(_candidate);
        for (int i = 0; i < _days.Length; i++) _days[i].IsTabStop = _days[i].IsEnabled && _mappedDates[i] == focusedCell;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    { VerifyUsable(); RefreshParts(); base.OnEnabledChanged(previous, current); }
    internal override void OnDetaching()
    {
        if (_inputCoordinator is { } root)
            UnbindInputCoordinator(root, _inputCoordinatorAttachment);
        else
        {
            _pendingFocusIntent = null;
            _logicalFocusedDate = null;
        }
        _activeButtonSnapshot = null;
        base.OnDetaching();
    }
    internal override void ReleaseOwnedResources()
    {
        _pendingFocusIntent = null;
        _activeButtonSnapshot = null;
        if (!_previous.IsDisposed) _previous.OwnerClick -= PreviousClick;
        if (!_next.IsDisposed) _next.OwnerClick -= NextClick;
        if (!_monthLabel.IsDisposed) _monthLabel.OwnerClick -= HeaderClick;
        if (!_back.IsDisposed) _back.OwnerClick -= BackClick;
        _previous.CollectionOwner = _next.CollectionOwner = _monthLabel.CollectionOwner = _back.CollectionOwner = null;
        foreach (var day in _days)
        {
            if (!day.IsDisposed) day.OwnerClick -= DayClick;
            day.CollectionOwner = null;
        }
        _selectionChanged = null;
        DayActivated = null;
        base.ReleaseOwnedResources();
    }
    private void PreviousClick(object? sender, EventArgs e) => Browse(-1);
    private void NextClick(object? sender, EventArgs e) => Browse(1);
    private void DayClick(object? sender, EventArgs e)
    {
        if (sender is not Button button || !IsPartAvailable(button)) return;
        int i = Array.IndexOf(_days, button);
        if (i >= 0 && _mappedDates[i] is { } date)
        {
            if (_viewLevel == ViewLevel.Days)
            {
                SelectDate(date);
                DayActivated?.Invoke(date);
            }
            else if (_viewLevel == ViewLevel.Months)
            {
                ChangeFocusedView(ViewLevel.Days, CandidateForPeriod(date));
            }
            else
            {
                ChangeFocusedView(ViewLevel.Months, CandidateForPeriod(date));
            }
        }
    }
    private void SelectDate(DateOnly date) { VerifyUsable(); if (InRange(date)) SetSelection(date); }
    private bool CanBrowse(int delta)
    {
        if (_viewLevel == ViewLevel.Months)
        {
            int targetYear = _displayMonth.Year + delta;
            return targetYear is >= 1 and <= 9999 && YearIntersects(targetYear, _minimumDate, _maximumDate);
        }
        if (_viewLevel == ViewLevel.Years)
        {
            int firstYear = YearPageStart(_candidate.Year) + delta * 12;
            if (firstYear is < 1 or > 9999) return false;
            int count = Math.Min(12, 10000 - firstYear);
            for (int offset = 0; offset < count; offset++)
                if (YearIntersects(firstYear + offset, _minimumDate, _maximumDate)) return true;
            return false;
        }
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
        if (_viewLevel == ViewLevel.Years)
        {
            _candidate = Clamp(_candidate);
            return;
        }
        int day = Math.Min(_candidate.Day, DateTime.DaysInMonth(_displayMonth.Year, _displayMonth.Month));
        _candidate = Clamp(new DateOnly(_displayMonth.Year, _displayMonth.Month, day));
    }
    private DateOnly PeriodKey(DateOnly candidate) => _viewLevel switch
    {
        ViewLevel.Months => FirstOfMonth(candidate),
        ViewLevel.Years => new DateOnly(candidate.Year, 1, 1),
        _ => candidate
    };
    private DateOnly CandidateForPeriod(DateOnly period)
    {
        DateOnly candidate = _viewLevel == ViewLevel.Months
            ? new DateOnly(period.Year, period.Month, Math.Min(_candidate.Day, DateTime.DaysInMonth(period.Year, period.Month)))
            : _viewLevel == ViewLevel.Years
                ? new DateOnly(period.Year, _candidate.Month, Math.Min(_candidate.Day, DateTime.DaysInMonth(period.Year, _candidate.Month)))
                : period;
        return Clamp(candidate);
    }
    private DateOnly? CellValueForIndex(int index) => _viewLevel switch
    {
        ViewLevel.Days => _mappedDates[index],
        ViewLevel.Months or ViewLevel.Years => PeriodSlot(index) >= 0 ? _mappedDates[index] : null,
        _ => null
    };
    private static int PeriodCellIndex(int slot) => (slot / 3) * 7 + slot % 3;
    private Button PeriodCell(int slot) => _days[PeriodCellIndex(slot)];
    private static int PeriodSlot(int cellIndex)
    {
        int row = cellIndex / 7, column = cellIndex % 7;
        return row < 4 && column < 3 ? row * 3 + column : -1;
    }
    private bool TryGetCellValue(Control control, out DateOnly value)
    {
        if (ReferenceEquals(control, _monthLabel) || ReferenceEquals(control, _previous) || ReferenceEquals(control, _next) ||
            ReferenceEquals(control, _back))
        { value = _candidate; return true; }
        int index = Array.FindIndex(_days, day => ReferenceEquals(day, control));
        DateOnly? mapped = index >= 0 ? CellValueForIndex(index) : null;
        value = mapped ?? default;
        return mapped.HasValue;
    }
    private int FirstAvailablePeriodCell()
    {
        for (int i = 0; i < 12; i++) if (IsPartAvailable(PeriodCell(i))) return i;
        return -1;
    }
    private int LastAvailablePeriodCell()
    {
        for (int i = 11; i >= 0; i--) if (IsPartAvailable(PeriodCell(i))) return i;
        return -1;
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
        CultureInfo invariant = CultureInfo.InvariantCulture;
        int yearPage = YearPageStart(_candidate.Year);
        _monthLabel.Caption = _viewLevel switch
        {
            ViewLevel.Days => _displayMonth.ToString("MMMM yyyy", invariant),
            ViewLevel.Months => _displayMonth.Year.ToString(invariant),
            _ => $"{yearPage}–{Math.Min(9999, yearPage + 11)}"
        };
        _monthLabel.IsEnabled = IsEnabled && _viewLevel != ViewLevel.Years;
        _previous.IsEnabled = IsEnabled && CanBrowse(-1); _next.IsEnabled = IsEnabled && CanBrowse(1);
        SetEqualFlexCell(_previous); SetEqualFlexCell(_next);
        SetEqualFlexCell(_monthLabel);
        SetEqualFlexCell(_back);
        bool showingDays = _viewLevel == ViewLevel.Days;
        SetDisplayed(_weekdayRow, showingDays);
        SetDisplayed(_backRow, !showingDays);
        _back.IsTabStop = !showingDays;
        _back.IsEnabled = IsEnabled && !showingDays;
        for (int row = 0; row < _weeks.Length; row++) SetDisplayed(_weeks[row], showingDays || row < 4);
        foreach (var weekday in _weekdays) SetEqualFlexCell(weekday);
        if (_viewLevel != ViewLevel.Days)
        {
            for (int i = 0; i < 42; i++)
            {
                Button cell = _days[i];
                int slot = PeriodSlot(i);
                bool displayed = slot >= 0;
                SetDisplayed(cell, displayed);
                DateOnly? period = null;
                string caption = string.Empty;
                if (displayed && _viewLevel == ViewLevel.Months)
                {
                    period = new DateOnly(_displayMonth.Year, slot + 1, 1);
                    caption = period.Value.ToString("MMM", invariant);
                }
                else if (displayed && _viewLevel == ViewLevel.Years)
                {
                    int year = yearPage + slot;
                    if (year <= 9999)
                    {
                        period = new DateOnly(year, 1, 1);
                        caption = year.ToString(invariant);
                    }
                }
                _mappedDates[i] = period;
                SetDayCaption(cell, caption);
                cell.IsEnabled = IsEnabled && period.HasValue && IsPartAvailable(cell);
                cell.IsTabStop = cell.IsEnabled && period == PeriodKey(_candidate);
                cell.RemoveClass("calendar-day-today");
                cell.RemoveClass("calendar-day-selected");
            }
            return;
        }
        int offset = ((int)_displayMonth.DayOfWeek + 6) % 7;
        DateOnly first = SafeAdd(_displayMonth, -offset);
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        for (int i = 0; i < 42; i++)
        {
            long dayNumber = (long)first.DayNumber + i;
            DateOnly? date = dayNumber <= DateOnly.MaxValue.DayNumber ? DateOnly.FromDayNumber((int)dayNumber) : null;
            _mappedDates[i] = date;
            Button day = _days[i];
            SetDisplayed(day, true);
            DateOnly shown = date.GetValueOrDefault();
            bool isDisplayedDay = date.HasValue && shown.Year == _displayMonth.Year && shown.Month == _displayMonth.Month;
            string caption = isDisplayedDay
                ? shown.Day.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
            SetDayCaption(day, caption);
            day.IsEnabled = IsEnabled && isDisplayedDay && InRange(shown);
            day.IsTabStop = day.IsEnabled && date == _candidate;
            if (isDisplayedDay && date == today) day.AddClass("calendar-day-today");
            else day.RemoveClass("calendar-day-today");
            if (isDisplayedDay && _selectedDate == date)
            {
                day.AddClass("calendar-day-selected");
            }
            else
            {
                day.RemoveClass("calendar-day-selected");
            }
        }
    }

    private static void SetDisplayed(UiElement element, bool displayed)
    {
        if (displayed) element.LocalStyle.Clear(LayoutProperties.Display);
        else element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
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
            if (InternalChildren.Count != 9 || !ReferenceEquals(InternalChildren[0], _header) || !ReferenceEquals(InternalChildren[1], _weekdayRow) ||
                !ReferenceEquals(InternalChildren[2], _backRow) || _backRow.IsDisposed || _backRow.InternalChildren.Count != 1 ||
                !ReferenceEquals(_backRow.InternalChildren[0], _back) || _back.IsDisposed || _back.CollectionOwner != this ||
                _header.IsDisposed || _weekdayRow.IsDisposed || _header.InternalChildren.Count != 3 || _weekdayRow.InternalChildren.Count != 7 ||
                !ReferenceEquals(_header.InternalChildren[0], _previous) || !ReferenceEquals(_header.InternalChildren[1], _monthLabel) ||
                !ReferenceEquals(_header.InternalChildren[2], _next) || _previous.CollectionOwner != this || _next.CollectionOwner != this ||
                _monthLabel.CollectionOwner != this) return false;
            for (int i = 0; i < 7; i++) if (!ReferenceEquals(_weekdayRow.InternalChildren[i], _weekdays[i]) || _weekdays[i].IsDisposed) return false;
            for (int row = 0; row < 6; row++)
            {
                if (!ReferenceEquals(InternalChildren[row + 3], _weeks[row]) || _weeks[row].IsDisposed || _weeks[row].InternalChildren.Count != 7) return false;
                for (int column = 0; column < 7; column++)
                {
                    int index = row * 7 + column;
                    if (!ReferenceEquals(_weeks[row].InternalChildren[column], _days[index]) || _days[index].IsDisposed || _days[index].CollectionOwner != this) return false;
                }
            }
            return !_previous.IsDisposed && !_next.IsDisposed && !_monthLabel.IsDisposed;
        }
    }

    private void VerifyUsable()
    {
        VerifyOwnerThread();
        if (!IsCompositionValid) throw new InvalidOperationException("Calendar-owned parts were modified; this calendar is no longer usable.");
    }
}
