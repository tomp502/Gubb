using System.Globalization;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A button that opens a drawn calendar for choosing one date.</summary>
/// <remarks>The selected value is optional and the inclusive range defaults to all <see cref="DateOnly"/> values.
/// Programmatic selection is available through <see cref="SelectedDate"/>; <see cref="SelectionChanged"/> reports
/// effective changes from either route.</remarks>
public partial class DatePicker : UiElement
{
    internal override string TestingControlKind => "DatePicker";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.DiscoverLayoutProperties();
        contribution.Add(FrameworkStyleDefaults.DatePickerDisplay);
        contribution.Add(FrameworkStyleDefaults.DatePickerDirection);
        return false;
    }

    private readonly Button? _button;
    private readonly TextBox? _maskedEditor;
    private readonly FixedDigitMask? _mask;
    private DateOnly? _selectedDate;
    private string? _displayFormat;
    private readonly DateOnly _initialDate;
    private DateOnly _minimumDate = DateOnly.MinValue, _maximumDate = DateOnly.MaxValue;
    private long _revision, _selectedDateRevision, _operation, _registration, _enabledTraversal;
    private PointerPress? _pointerPress;
    private long _pointerPressIdentity;
    private Action? _cancel;
    private EventHandler<CalendarSelectionChangedEventArgs>? _selectionChanged;

    /// <summary>Creates a date picker with the supplied initially selected date.</summary>
    /// <param name="initialDate">Initial selection; the initial range includes every <see cref="DateOnly"/> value.</param>
    public DatePicker(DateOnly initialDate)
        : this(initialDate, masked: false) { }

    /// <summary>Creates a date picker with an explicitly selected input presentation.</summary>
    /// <param name="initialDate">Initial selected date.</param>
    /// <param name="mode">Calendar button or fixed yyyy-MM-dd text input.</param>
    public DatePicker(DateOnly initialDate, PickerInputMode mode)
        : this(initialDate, mode switch
        {
            PickerInputMode.Standard => false,
            PickerInputMode.Masked => true,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        }) { }

    internal DatePicker(DateOnly initialDate, bool masked)
    {
        _initialDate = initialDate;
        _selectedDate = initialDate;
        Tag = "date-picker";
        if (masked)
        {
            _mask = new FixedDigitMask("0000-00-00");
            _maskedEditor = new TextBox();
            _maskedEditor.SetFixedDigitMask(_mask, Format(initialDate, null));
            AddChild(_maskedEditor);
        }
        else
        {
            Button button = _button = new Button(Format(initialDate, null));
            button.CollectionOwner = this;
            button.SetFrameworkThemeFace(false);
            AddChild(button);
        }
    }

    /// <summary>Initialises a derived date picker from its selected date in compiled control data.</summary>
    /// <param name="construction">Compiled construction context supplied by the UI loader.</param>
    protected DatePicker(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<Gubb.Compilation.CompiledControlConstructionData.DatePicker>().SelectedDate,
            construction.GetData<Gubb.Compilation.CompiledControlConstructionData.DatePicker>().Masked) { }

    /// <summary>Gets or sets the selected date, or null when no date is selected.</summary>
    /// <remarks>Assigning a date outside the current range throws. An effective programmatic change closes the open picker before publishing.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The assigned date is outside the current range.</exception>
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
            if (!Current(op, revision, attachment) || HasDetachingNodeInSubtree()) return;
            Publish(value, op);
        }
    }

    /// <summary>Gets or sets the invariant <see cref="DateOnly"/> format used in the button caption. Null uses yyyy-MM-dd.</summary>
    /// <remarks>The format is checked by formatting <see cref="DateOnly.MinValue"/> before it is stored.</remarks>
    /// <exception cref="ArgumentException">The assigned format is empty or whitespace.</exception>
    /// <exception cref="FormatException">The assigned format is not accepted by <see cref="DateOnly.ToString(string, IFormatProvider)"/>.</exception>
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

    /// <summary>Gets the inclusive first selectable date.</summary>
    public DateOnly MinimumDate { get { VerifyUsable(); return _minimumDate; } }
    /// <summary>Gets the inclusive last selectable date.</summary>
    public DateOnly MaximumDate { get { VerifyUsable(); return _maximumDate; } }
    /// <summary>Occurs when the selected date changes through a property update or calendar interaction.</summary>
    /// <remarks>Changing the range raises this event if it clears an out-of-range selection.</remarks>
    public event EventHandler<CalendarSelectionChangedEventArgs> SelectionChanged
    { add { VerifyUsable(); _selectionChanged += value; } remove { VerifyUsable(); _selectionChanged -= value; } }

    /// <summary>Raises <see cref="SelectionChanged"/> after the effective selection changes.</summary>
    /// <param name="args">The previous and new selected dates.</param>
    protected virtual void OnSelectionChanged(CalendarSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    /// <summary>Sets the inclusive selectable range.</summary>
    /// <remarks>If the current selection falls outside the new range it is cleared.</remarks>
    /// <param name="minimumDate">First selectable date.</param>
    /// <param name="maximumDate">Last selectable date.</param>
    /// <exception cref="ArgumentException"><paramref name="minimumDate"/> is later than <paramref name="maximumDate"/>.</exception>
    public void SetRange(DateOnly minimumDate, DateOnly maximumDate)
    {
        VerifyUsable();
        if (minimumDate > maximumDate) throw new ArgumentException("The minimum date must not exceed the maximum date.");
        if (_minimumDate == minimumDate && _maximumDate == maximumDate) return;
        long op = unchecked(++_operation), revision = _revision, attachment = AttachmentVersion;
        CancelPicker();
        if (!Current(op, revision, attachment) || HasDetachingNodeInSubtree()) return;
        DateOnly? old = _selectedDate;
        DateOnly? next = old is { } selected && (selected < minimumDate || selected > maximumDate) ? null : old;
        _minimumDate = minimumDate; _maximumDate = maximumDate; _selectedDate = next;
        unchecked { _revision++; }
        if (old != next) unchecked { _selectedDateRevision++; }
        PublishState(old, next, op);
    }

    internal Button Part => _button ?? throw new InvalidOperationException("A masked DatePicker has no calendar button.");
    internal Button? CalendarButtonPart => _button;
    internal bool IsMasked => _maskedEditor is not null;
    internal void VerifyCompiledMode(bool masked)
    {
        if (IsMasked != masked) throw new InvalidDataException("The DatePicker factory did not preserve its compiled picker mode.");
    }
    internal override long DropDownOpenRevision => _revision;
    internal override bool OwnsDropDownKeyboardTarget(Control focused) => ReferenceEquals(focused, _button) && OwnsInputPart(focused);
    internal override bool HandleClosedDropDownKey(Control focused, ControlCoordinator coordinator, DropDownKey key,
        bool repeat, bool shift, bool control, bool alt, bool super, out bool activationRequested)
    {
        activationRequested = false;
        if (_maskedEditor is not null) return false;
        if (!OwnsDropDownKeyboardTarget(focused) || shift || control || alt || super) return false;
        if (key is DropDownKey.Space or DropDownKey.Enter)
        {
            bool Current() => coordinator.IsKeyboardFocusedForOwner &&
                ReferenceEquals(coordinator.FocusedControlForOwner, focused) &&
                coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) &&
                OwnsDropDownKeyboardTarget(focused);
            coordinator.EnsureCurrentForOwner();
            if (!Current()) return false;
            if (!repeat) ResetOwnedTypeAhead();
            coordinator.EnsureCurrentForOwner();
            if (!Current()) return false;
            if (repeat) { activationRequested = true; return true; }
            if (!coordinator.InputOwnerIsNone || coordinator.SemanticInvocationIsActive)
            { activationRequested = true; return true; }
            bool handled = TryCreateDropDownActivationRequest(focused, coordinator, repeat,
                coordinator.KeyboardFocusRevision, coordinator.InteractionGeneration,
                out DropDownOpenRequest? request);
            if (!handled) return false;
            if (request is not null) coordinator.QueueKeyboardDropDownRequest(request);
            activationRequested = true;
            return true;
        }
        if (repeat || key != DropDownKey.Delete) return false;
        coordinator.EnsureCurrentForOwner();
        if (!coordinator.IsKeyboardFocusedForOwner || !ReferenceEquals(coordinator.FocusedControlForOwner, focused) ||
            !coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) ||
            !OwnsDropDownKeyboardTarget(focused)) return false;
        if (!coordinator.InputOwnerIsNone || coordinator.SemanticInvocationIsActive) return true;
        return OwnsDropDownKeyboardTarget(focused) && ClearSelectionFromKeyboard(repeat: false);
    }
    internal override bool IsCurrentDropDownOpenRequest(DropDownOpenRequest request) =>
        ReferenceEquals(request.Owner, this) && IsCurrentOpeningRequest(request.AttachmentVersion,
            request.SelectionRevision, request.FocusTarget);
    internal override IDisposable RegisterDropDownOpenCancellation(Action cancel) => RegisterPickerCancellation(cancel);
    private bool TryCreateDropDownActivationRequest(Control focused, ControlCoordinator coordinator,
        bool repeat, long focusRevision, long interactionGeneration, out DropDownOpenRequest? request)
    {
        if (!OwnsDropDownKeyboardTarget(focused)) { request = null; return false; }
        return TryCreateKeyboardOpenRequest(coordinator, repeat, focusRevision, interactionGeneration, out request);
    }
    internal override bool OwnsInputPart(Control part) => !IsDisposed && PartsAlive &&
        (_button is not null && ReferenceEquals(part, _button) && ReferenceEquals(_button.Parent, this) && ReferenceEquals(_button.CollectionOwner, this) ||
         _maskedEditor is not null && ReferenceEquals(part, _maskedEditor) && ReferenceEquals(_maskedEditor.Parent, this));
    internal override UiElement? ResolveOwnedButtonInputFocusTarget(Button button) => OwnsInputPart(button) ? button : null;

    internal override bool HandleOwnedPartFocusLeaving(Control part, ControlCoordinator.NumericFocusDisposition disposition, Control? nextFocusTarget)
    {
        if (!ReferenceEquals(part, _maskedEditor) || _maskedEditor is null || !OwnsInputPart(part)) return false;
        if (ReferenceEquals(nextFocusTarget, _maskedEditor)) return true;
        if (disposition == ControlCoordinator.NumericFocusDisposition.Preserve) return true;
        if (disposition == ControlCoordinator.NumericFocusDisposition.Cancel) RestoreMaskedDraft();
        else if (!CommitMaskedDraft()) RestoreMaskedDraft();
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
    internal override bool IsOwnedButtonEnabled(Button button) => OwnsInputPart(button) && IsEnabled;
    internal override bool IsOwnedButtonSemanticallyActivatable(Button button) => OwnsInputPart(button);

    internal sealed record PointerPress(long Identity, DatePicker Owner, Button Part, long OwnerAttachment,
        long OwnerDisableRevision, long PartAttachment, long ValueRevision, long FocusRevision, long InteractionGeneration,
        ControlCoordinator? Coordinator = null)
    {
        internal bool RetiredRootFactsCurrent { get; set; }
    }

    internal PointerPress? CapturePointerAdmission(Button part)
    {
        if (!OwnsInputPart(part) || !IsEnabled || !part.IsEnabled) return null;
        return new PointerPress(0, this, part, AttachmentVersion, DisableRevision,
            part.AttachmentVersion, _revision, 0, 0);
    }

    internal bool IsCurrentPointerAdmission(PointerPress press) =>
        ReferenceEquals(press.Owner, this) && press.Identity == 0 && !IsDisposed && IsEnabled && PartsAlive &&
        AttachmentVersion == press.OwnerAttachment && DisableRevision == press.OwnerDisableRevision && _revision == press.ValueRevision &&
        OwnsInputPart(press.Part) && press.Part.AttachmentVersion == press.PartAttachment && press.Part.IsEnabled;

    internal override object? CaptureOwnedButtonStartState(Button button, OwnedButtonPressStart admission)
    {
        if (!admission.Pointer || admission.Coordinator is null) return null;
        return CapturePointerAdmission(button) is { } capture ? capture with { Coordinator = admission.Coordinator } : null;
    }

    internal override bool IsOwnedButtonStartStateCurrent(Button button, object admission) =>
        admission is PointerPress capture && ReferenceEquals(capture.Part, button) && IsCurrentPointerAdmission(capture);

    internal PointerPress? BeginPointerPress(PointerPress admission, long focusRevision, long interactionGeneration)
    {
        if (!IsCurrentPointerAdmission(admission)) return null;
        long identity = unchecked(++_pointerPressIdentity);
        if (identity == 0) identity = unchecked(++_pointerPressIdentity);
        return _pointerPress = admission with { Identity = identity, FocusRevision = focusRevision, InteractionGeneration = interactionGeneration };
    }

    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (!start.Pointer || start.Admission is not PointerPress admission || !ReferenceEquals(admission.Part, button) ||
            !ReferenceEquals(admission.Coordinator, start.Coordinator) || start.Coordinator is not { } coordinator ||
            start.InteractionGeneration != identity) return null;
        ControlCoordinator.MenuInputState rootState = coordinator.CaptureMenuInputState();
        if (rootState.InputRevision != start.InputRevision || rootState.FocusRevision != start.FocusRevision ||
            rootState.InteractionGeneration != start.InteractionGeneration || rootState.KeyboardFocused != start.KeyboardFocused) return null;
        PointerPress? press = BeginPointerPress(admission, start.FocusRevision, start.InteractionGeneration);
        if (press is null) return null;
        press = press with { Coordinator = coordinator };
        _pointerPress = press;
        return press;
    }

    internal override object? CaptureOwnedButtonReleaseState(Button button, long identity, object receipt) =>
        receipt is PointerPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Part, button) &&
        IsOwnedButtonPressCurrent(button, identity, press) ? press : null;

    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is PointerPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Part, button) &&
        (press.RetiredRootFactsCurrent
            ? IsCurrentPointerPressFactsCurrent(press)
            : IsCurrentPointerRoot(press, active: true) && IsCurrentPointerPress(press, rootCurrent: true));

    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is PointerPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Part, button))
            RetirePointerPress(press);
    }

    internal override void EndOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is not PointerPress press || press.InteractionGeneration != identity || !ReferenceEquals(press.Part, button) ||
            !ReferenceEquals(_pointerPress, press)) return;
        press.RetiredRootFactsCurrent = IsCurrentPointerRoot(press, active: true) &&
            IsCurrentPointerPress(press, rootCurrent: true) && IsCurrentPointerPressFactsCurrent(press);
        RetirePointerPress(press);
    }

    private bool IsCurrentPointerPressFactsCurrent(PointerPress press) =>
        ReferenceEquals(press.Owner, this) && !IsDisposed && IsEnabled && PartsAlive &&
        AttachmentVersion == press.OwnerAttachment && DisableRevision == press.OwnerDisableRevision &&
        _revision == press.ValueRevision && CanReleasePointerPart(press);

    private static bool IsCurrentPointerRoot(PointerPress press, bool active)
    {
        if (press.Coordinator is not { } coordinator) return false;
        ControlCoordinator.MenuInputState state = coordinator.CaptureMenuInputState();
        return state.KeyboardFocused && ReferenceEquals(state.Focus, press.Part) &&
            state.FocusAttachment == press.PartAttachment && state.FocusRevision == press.FocusRevision &&
            state.InteractionGeneration == press.InteractionGeneration &&
            (!active || state.InputOwnerValue == (int)ControlCoordinator.InputOwner.Mouse &&
                ReferenceEquals(state.ActiveControl, press.Part) && state.ActiveAttachment == press.PartAttachment);
    }

    internal bool IsCurrentPointerPress(PointerPress press, bool rootCurrent) => rootCurrent &&
        ReferenceEquals(press.Owner, this) && ReferenceEquals(_pointerPress, press) && !IsDisposed && IsEnabled && PartsAlive &&
        AttachmentVersion == press.OwnerAttachment && DisableRevision == press.OwnerDisableRevision && _revision == press.ValueRevision &&
        OwnsInputPart(press.Part) && press.Part.AttachmentVersion == press.PartAttachment && press.Part.IsEnabled;

    internal bool RetirePointerPress(PointerPress press)
    {
        if (!ReferenceEquals(_pointerPress, press)) return false;
        _pointerPress = null;
        return true;
    }

    internal bool IsCurrentOpeningRequest(long attachment, long valueRevision, Control focusTarget) =>
        !IsDisposed && IsEnabled && PartsAlive && AttachmentVersion == attachment && _revision == valueRevision &&
        _button is not null && ReferenceEquals(focusTarget, _button) && OwnsInputPart(_button);

    internal bool CanActivatePointerPress(PointerPress press) => IsCurrentPointerPress(press, rootCurrent: true);

    internal DropDownOpenRequest? PreparePointerOpenRequest(PointerPress press, ControlCoordinator coordinator,
        LogicalBounds bounds, LogicalBounds clip, long focusRevision)
    {
        if (!IsCurrentPointerPress(press, rootCurrent: true)) return null;
        DropDownOpenRequest request = new(this, _button!, coordinator, DropDownInvocation.Pointer, bounds, clip, focusRevision);
        bool transferred = false;
        try
        {
            if (request.SelectionRevision == press.ValueRevision && request.AttachmentVersion == press.OwnerAttachment &&
                request.IsAnchorCurrent())
            {
                transferred = true;
                return request;
            }
            return null;
        }
        finally
        {
            if (!transferred)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    internal override DropDownOpenRequest? PrepareOwnedButtonDropDownOpen(Button button, long identity, object receipt,
        ControlCoordinator coordinator, LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision) =>
        receipt is PointerPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Part, button) &&
        ReferenceEquals(press.Coordinator, coordinator) && IsOwnedButtonPressCurrent(button, identity, press)
            ? PreparePointerOpenRequest(press, coordinator, anchorBounds, anchorClip, focusRevision) : null;

    internal override bool ReleaseOwnedButtonBeforePathCleanup(Button button, long identity, object receipt,
        ControlCoordinator root, ControlCoordinator.OwnedControlInputRetirement retirement) => false;

    internal override void CompleteOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object releaseSnapshot, object? releaseEligibility, bool activate, Func<bool> activationCurrent,
        ControlCoordinator.InputOwner owner, long attachment, long focusRevision, long retiredInput,
        long retiredInteraction, ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY, bool checkMarkerReleased)
    {
        // Pointer dropdown activation is transferred after Button release; DatePicker does not dispatch Click.
    }

    internal bool CanReleasePointerPart(PointerPress press) => ReferenceEquals(press.Owner, this) &&
        !press.Part.IsDisposed && ReferenceEquals(press.Part, _button) && press.Part.AttachmentVersion == press.PartAttachment &&
        ReferenceEquals(press.Part.Parent, this);

    internal bool TryCreateKeyboardOpenRequest(ControlCoordinator coordinator, bool repeat, long focusRevision,
        long interactionGeneration, out DropDownOpenRequest? request)
    {
        if (_maskedEditor is not null) { request = null; return false; }
        request = null;
        if (repeat) return true;
        long attachment = AttachmentVersion, revision = _revision;
        if (!PartsAlive || !IsEnabled || !coordinator.TryGetDropDownOwnerPlacement(this, out LogicalBounds bounds, out LogicalBounds clip)) return true;
        DropDownOpenRequest candidate = new(this, _button!, coordinator, DropDownInvocation.Keyboard, bounds, clip, focusRevision);
        bool transferred = false;
        try
        {
            if (candidate.AttachmentVersion == attachment && candidate.SelectionRevision == revision &&
                coordinator.KeyboardFocusRevision == focusRevision && coordinator.InteractionGeneration == interactionGeneration &&
                candidate.IsAnchorCurrent())
            {
                request = candidate;
                transferred = true;
            }
            return true;
        }
        finally
        {
            if (!transferred)
            {
                try { candidate.Cancel(); }
                finally { candidate.Dispose(); }
            }
        }
    }

    internal bool ClearSelectionFromKeyboard(bool repeat)
    {
        VerifyUsable();
        if (repeat) return true;
        SelectedDate = null;
        return true;
    }
    internal bool PartsAlive => !IsDisposed && InternalChildren.Count == 1 &&
        (_button is not null && !_button.IsDisposed && _button.Parent == this && ReferenceEquals(InternalChildren[0], _button) ||
         _maskedEditor is not null && !_maskedEditor.IsDisposed && _maskedEditor.Parent == this && ReferenceEquals(InternalChildren[0], _maskedEditor));
    internal bool HasOwnedFactoryStructure()
    {
        if (!PartsAlive || ChildStructureRevision != 1) return false;
        if (_button is { } button)
            return button.ChildStructureRevision == 1 && button.InternalChildren.Count == 1 && button.InternalChildren[0] is UiText;
        return _maskedEditor is { } editor && editor.InternalChildren.Count == 0;
    }
    internal bool HasCompiledInitialDateState(DateOnly expected, bool requireFresh) => !IsDisposed && !OwnerThreadId.HasValue &&
        (!requireFresh || Parent is null && Tag == "date-picker" && Id is null && Classes.Count == 0 && InlineStyle.Declarations.Count == 0) &&
        _displayFormat is null && _initialDate == expected && _selectedDate == expected && _minimumDate == DateOnly.MinValue && _maximumDate == DateOnly.MaxValue &&
        _revision == 0 && _operation == 0 && _registration == 0 && _enabledTraversal == 0 && _cancel is null && PartsAlive &&
        IsEnabled && !IsHovered && !IsFocused && !IsActive &&
        (_button is { } button && button.Caption == Format(expected, null) && button.IsEnabled && button.IsTabStop &&
            !button.IsPressed && !button.IsHovered && !button.IsFocused && !button.IsActive &&
            (!requireFresh || button.Id is null && button.Classes.Count == 0 && button.InlineStyle.Declarations.Count == 0) ||
         _maskedEditor is { } editor && editor.Text == Format(expected, null) && editor.IsEnabled &&
            editor.IsTabStop && !editor.IsFocused && !editor.IsActive && !editor.IsHovered &&
            (!requireFresh || editor.Id is null && editor.Classes.Count == 0 && editor.InlineStyle.Declarations.Count == 0));
    internal long ValueRevision => _revision;
    internal long SelectedDateRevision => _selectedDateRevision;
    internal DateOnly OpeningDate => _selectedDate is { } selected ? Clamp(selected) : Clamp(_initialDate);
    internal bool TryCommit(DateOnly date, long expectedRevision)
    {
        VerifyUsable();
        if (date < _minimumDate || date > _maximumDate) return false;
        if (_revision != expectedRevision || !PartsAlive || HasDetachingNodeInSubtree()) return false;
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
        if (previous && !current)
        {
            if (_pointerPress is { } press) RetirePointerPress(press);
            CancelPicker();
        }
        if (enabledTraversal == _enabledTraversal && !IsDisposed && attachment == AttachmentVersion &&
            PartsAlive && !HasDetachingNodeInSubtree())
        {
            if (_button is not null) _button.IsEnabled = current;
            if (_maskedEditor is not null) _maskedEditor.IsEnabled = current;
        }
    }
    internal override void OnDetaching()
    {
        if (_pointerPress is { } press) RetirePointerPress(press);
        CancelPicker(); base.OnDetaching();
    }
    internal override void ReleaseOwnedResources()
    {
        if (_pointerPress is { } press) RetirePointerPress(press);
        try { CancelPicker(); }
        finally
        {
            if (_button is not null && ReferenceEquals(_button.CollectionOwner, this)) _button.CollectionOwner = null;
        }
        _selectionChanged = null;
        if (_button is not null) UiElement.DisposeOwnedPart(this, _button);
        if (_maskedEditor is not null) UiElement.DisposeOwnedPart(this, _maskedEditor);
        base.ReleaseOwnedResources();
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
        if (!PartsAlive || op != _operation || HasDetachingNodeInSubtree()) return;
        RefreshCaption();
        if (!Current(op, revision, attachment)) return;
        NotifyChanged(UiChangeKind.State | UiChangeKind.Layout);
        if (!Current(op, revision, attachment)) return;
        if (old == value) return;
        EventHandler<CalendarSelectionChangedEventArgs>? handlers = _selectionChanged;
        var args = new CalendarSelectionChangedEventArgs(old, value);
        DispatchEvent(args, OnSelectionChanged, () => handlers?.Invoke(this, args));
    }
    private void CancelPicker() { Action? cancel = _cancel; _cancel = null; cancel?.Invoke(); }
    private bool Current(long op, long revision, long attachment) => !IsDisposed && op == _operation && revision == _revision && attachment == AttachmentVersion && _cancel is null && PartsAlive && !HasDetachingNodeInSubtree();
    private DateOnly Clamp(DateOnly date) => date < _minimumDate ? _minimumDate : date > _maximumDate ? _maximumDate : date;
    private void RefreshCaption()
    {
        string caption = _selectedDate is { } date ? Format(date, _mask is null ? _displayFormat : null) : _mask?.Empty ?? "Choose date";
        if (_maskedEditor is not null) { _maskedEditor.Text = caption; return; }
        IReadOnlyList<UiNode> children = _button!.InternalChildren;
        if (children.Count == 1 && children[0] is UiText text) text.Text = caption;
        else _button!.Caption = caption;
    }

    private bool CommitMaskedDraft()
    {
        if (_maskedEditor is null || _mask is null) return false;
        string text = _maskedEditor.Text;
        if (_mask.Digits(text).All(character => character == '_')) { SelectedDate = null; return true; }
        if (!_mask.IsComplete(text) || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateOnly value) || value < _minimumDate || value > _maximumDate) return false;
        SelectedDate = value;
        return true;
    }

    private void RestoreMaskedDraft() => RefreshCaption();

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
