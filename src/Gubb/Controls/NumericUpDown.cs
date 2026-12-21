using System.Globalization;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed class NumericRepeatPress(ControlCoordinator coordinator, NumericUpDown owner, Button spinner,
    int direction, long ownerAttachment, long spinnerAttachment, long inputGeneration, long inputRevision,
    long interactionGeneration, long focusRevision, bool keyboardFocused)
{
    internal ControlCoordinator Coordinator { get; } = coordinator;
    internal NumericUpDown Owner { get; } = owner;
    internal Button Spinner { get; } = spinner;
    internal int Direction { get; } = direction;
    internal long OwnerAttachment { get; } = ownerAttachment;
    internal long SpinnerAttachment { get; } = spinnerAttachment;
    internal long InputGeneration { get; set; } = inputGeneration;
    internal long InputRevision { get; set; } = inputRevision;
    internal long InteractionGeneration { get; } = interactionGeneration;
    internal long FocusRevision { get; } = focusRevision;
    internal bool KeyboardFocused { get; } = keyboardFocused;
    internal bool AttemptStarted { get; private set; }
    internal bool InitialWakeArmed { get; private set; }
    internal bool CancelledForPress { get; private set; }
    internal bool Retired { get; private set; }
    internal int DelayMilliseconds => Owner.NumericRepeatDelayMilliseconds(this);

    internal void StartAttempt() => AttemptStarted = true;
    internal bool TryArmInitialWake()
    {
        if (InitialWakeArmed) return false;
        InitialWakeArmed = true;
        return true;
    }
    internal void CancelForPress() => CancelledForPress = true;
    internal void Retire() => Retired = true;
    internal void RetireFromOwner()
    {
        if (!Retired) Owner.RetireNumericRepeatPress(this);
    }
}

/// <summary>A decimal editor with increment and decrement buttons.</summary>
/// <remarks>The default value and minimum are 0, the maximum is 100, the increment is 1 and precision is 28 decimal places. The editor uses a read-only copy of its culture. Assigning <see cref="Value"/> is validated immediately; text typed into the editor is a draft until <see cref="TryCommit"/> succeeds.</remarks>
public class NumericUpDown : UiElement
{
    internal override string TestingControlKind => "NumericUpDown";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.StepperDisplay);
            contribution.Add(FrameworkStyleDefaults.StepperDirection);
        }
        else if (element is TextBox editor && editor.HasClass("stepper-editor") && ReferenceEquals(editor.Parent, this) && IsEditor(editor))
            StepperPartConfiguration.AddEditorStyles(contribution);
        else if (element is Button spinner && spinner.HasClass("stepper-button") && ReferenceEquals(spinner.Parent, this) && IsSpinner(spinner))
            StepperPartConfiguration.AddButtonStyles(contribution,
                spinner.SemanticName == "Increment" ? FrameworkStyleDefaults.StepperIncrementArtwork : FrameworkStyleDefaults.StepperDecrementArtwork);
        return false;
    }

    internal override bool AllowsDescendantTextPointerAutoScroll(Control part) =>
        part is not TextBox textBox || textBox.IsDisposed || !ReferenceEquals(textBox.Parent, this) || !OwnsPart(textBox);
    internal readonly record struct InputCapture(Control Part, long OwnerAttachment, long PartAttachment, long InputGeneration);
    private sealed record PrivateInputPartCapture(InputCapture Admission);
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    private readonly TextBox _editor;
    private readonly Button _incrementButton;
    private readonly Button _decrementButton;
    private readonly UiText _incrementCaption;
    private readonly UiText _decrementCaption;
    private readonly CultureInfo _culture;
    private decimal _value;
    private decimal _minimum;
    private decimal _maximum = 100m;
    private decimal _increment = 1m;
    private int _maxDecimalPlaces = 28;
    private bool _isTabStop = true;
    private EventHandler<NumericValueChangedEventArgs>? _valueChanged;
    internal event EventHandler<NumericValueChangedEventArgs>? OwnerValueChanged;
    private EventHandler<NumericCommitRejectedEventArgs>? _commitRejected;
    private CompiledPreparation? _compiledPreparation;
    private bool _disposedParts;
    private long _inputGeneration;
    private InputCapture? _activeInputCapture;
    private PrivateInputPartCapture? _privateInputPartCapture;
    private NumericRepeatPress? _numericRepeatPress;
    private NumericRepeatPress? _retiredNumericRepeatPress;

    private sealed class CompiledPreparation
    {
        internal readonly Dictionary<string, decimal> Values = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, bool> States = new(StringComparer.Ordinal);
        internal bool Applied;
    }

    /// <summary>Creates a numeric editor using a read-only copy of the current culture.</summary>
    public NumericUpDown() : this(CultureInfo.CurrentCulture) { }

    /// <summary>Creates a numeric editor using a read-only copy of <paramref name="culture"/>.</summary>
    /// <param name="culture">The culture used to format and parse values.</param>
    /// <exception cref="ArgumentNullException"><paramref name="culture"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The culture uses number formatting that the editor cannot support.</exception>
    public NumericUpDown(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        _culture = CultureInfo.ReadOnly((CultureInfo)culture.Clone());
        NumericText.ValidateCulture(_culture);
        Tag = "input";
        _editor = new TextBox { SizeInCharacters = 10 };
        StepperPartConfiguration.ConfigureEditor(_editor);
        _incrementButton = new Button("+");
        _decrementButton = new Button("-");
        _incrementButton.CollectionOwner = this;
        _decrementButton.CollectionOwner = this;
        StepperPartConfiguration.ConfigureButton(_incrementButton, "Increment");
        StepperPartConfiguration.ConfigureButton(_decrementButton, "Decrement");
        _incrementCaption = (UiText)_incrementButton.InternalChildren[0];
        _decrementCaption = (UiText)_decrementButton.InternalChildren[0];
        AddChild(_editor); AddChild(_incrementButton); AddChild(_decrementButton);
        _incrementButton.OwnerClick += OnIncrement;
        _decrementButton.OwnerClick += OnDecrement;
        _editor.Text = Display(_value);
    }

    /// <summary>Creates a numeric editor from its compiled control data.</summary>
    /// <param name="construction">The construction context containing the editor's culture.</param>
    /// <remarks>Application control factories call this constructor when creating a derived control from compiled markup.</remarks>
    protected NumericUpDown(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<CultureInfo>())
    {
        _compiledPreparation = new CompiledPreparation();
    }

    /// <summary>Gets the read-only culture copy used to format and parse the editor's value.</summary>
    public CultureInfo Culture { get { VerifyPublicAccess(); return _culture; } }
    /// <summary>Gets or sets the committed value. Assigning a different value replaces uncommitted editor text; assigning the current value leaves the draft and Undo history alone.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the current range or exceeds <see cref="MaxDecimalPlaces"/>.</exception>
    public decimal Value
    {
        get { VerifyPublicAccess(); return _value; }
        set
        {
            VerifyPublicAccess();
            if (value < _minimum || value > _maximum) throw new ArgumentOutOfRangeException(nameof(value));
            if (!HasPrecision(value, _maxDecimalPlaces)) throw new ArgumentOutOfRangeException(nameof(value), "Value exceeds the configured decimal precision.");
            decimal old = _value;
            if (old == value) return;
            _value = value;
            ReplaceDraft(Display(value));
            RaiseValueChanged(old, value);
        }
    }
    /// <summary>Gets or sets the inclusive lower bound. Setting it uses <see cref="SetRange(decimal, decimal)"/> and may clamp <see cref="Value"/>.</summary>
    public decimal Minimum
    {
        get { VerifyPublicAccess(); return _minimum; }
        set { SetRange(value, _maximum); }
    }
    /// <summary>Gets or sets the inclusive upper bound. Setting it uses <see cref="SetRange(decimal, decimal)"/> and may clamp <see cref="Value"/>.</summary>
    public decimal Maximum
    {
        get { VerifyPublicAccess(); return _maximum; }
        set { SetRange(_minimum, value); }
    }
    /// <summary>Gets or sets the positive amount applied by the increment and decrement buttons.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive or exceeds <see cref="MaxDecimalPlaces"/>.</exception>
    public decimal Increment
    {
        get { VerifyPublicAccess(); return _increment; }
        set
        {
            VerifyPublicAccess();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "Increment must be positive.");
            if (!HasPrecision(value, _maxDecimalPlaces)) throw new ArgumentOutOfRangeException(nameof(value), "Increment exceeds the configured decimal precision.");
            _increment = value;
        }
    }
    /// <summary>Gets or sets the maximum decimal precision accepted for values, bounds and increments.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the inclusive range 0–28.</exception>
    /// <exception cref="InvalidOperationException">The current value, bounds or increment would exceed the requested precision.</exception>
    public int MaxDecimalPlaces
    {
        get { VerifyPublicAccess(); return _maxDecimalPlaces; }
        set
        {
            VerifyPublicAccess();
            if (value is < 0 or > 28) throw new ArgumentOutOfRangeException(nameof(value));
            if (!HasPrecision(_value, value) || !HasPrecision(_minimum, value) || !HasPrecision(_maximum, value) || !HasPrecision(_increment, value))
                throw new InvalidOperationException("The current numeric tuple exceeds the configured decimal precision.");
            _maxDecimalPlaces = value;
        }
    }
    /// <summary>Gets or sets whether the editor participates in keyboard tab navigation.</summary>
    public bool IsTabStop
    {
        get { VerifyPublicAccess(); return _isTabStop; }
        set { VerifyPublicAccess(); if (_isTabStop == value) return; _isTabStop = value; _editor.IsTabStop = value; NotifyChanged(UiChangeKind.State); }
    }

    /// <summary>Occurs after the committed value changes through assignment, range clamping, a successful commit or a step button.</summary>
    public event EventHandler<NumericValueChangedEventArgs> ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }
    /// <summary>Occurs when editor text cannot be committed; the editor is restored to the committed value before this event.</summary>
    public event EventHandler<NumericCommitRejectedEventArgs> CommitRejected
    {
        add { VerifyOwnerThread(); _commitRejected += value; }
        remove { VerifyOwnerThread(); _commitRejected -= value; }
    }

    /// <summary>Raises <see cref="ValueChanged"/> for a committed value change.</summary>
    /// <param name="args">The old and new committed values.</param>
    protected virtual void OnValueChanged(NumericValueChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _valueChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="CommitRejected"/> after rejected text has been replaced with the committed value.</summary>
    /// <param name="args">The attempted text and reason for rejection.</param>
    protected virtual void OnCommitRejected(NumericCommitRejectedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _commitRejected?.Invoke(this, args);
    }

    private void RaiseValueChanged(decimal oldValue, decimal newValue)
    {
        var args = new NumericValueChangedEventArgs(oldValue, newValue);
        EventHandler<NumericValueChangedEventArgs>? ownerHandler = OwnerValueChanged;
        ownerHandler?.Invoke(this, args);
        OnValueChanged(args);
    }

    private void RaiseCommitRejected(string attempted, NumericCommitRejectionReason reason)
    {
        OnCommitRejected(new NumericCommitRejectedEventArgs(attempted, reason));
    }

    /// <summary>Sets both inclusive bounds and clamps the committed value when it falls outside them.</summary>
    /// <param name="minimum">The new lower bound.</param>
    /// <param name="maximum">The new upper bound.</param>
    /// <exception cref="ArgumentException"><paramref name="minimum"/> exceeds <paramref name="maximum"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A bound exceeds the configured decimal precision.</exception>
    public void SetRange(decimal minimum, decimal maximum)
    {
        VerifyPublicAccess();
        if (minimum > maximum) throw new ArgumentException("Minimum cannot exceed Maximum.");
        if (!HasPrecision(minimum, _maxDecimalPlaces)) throw new ArgumentOutOfRangeException(nameof(minimum), "Minimum exceeds the configured decimal precision.");
        if (!HasPrecision(maximum, _maxDecimalPlaces)) throw new ArgumentOutOfRangeException(nameof(maximum), "Maximum exceeds the configured decimal precision.");
        if (_minimum == minimum && _maximum == maximum) return;
        decimal old = _value;
        _minimum = minimum; _maximum = maximum;
        decimal next = Math.Clamp(_value, minimum, maximum);
        _value = next;
        if (old != next) ReplaceDraft(Display(next));
        else unchecked { _inputGeneration++; }
        NotifyChanged(UiChangeKind.State);
        if (old != next) RaiseValueChanged(old, next);
    }

    /// <summary>Attempts to parse and commit the current editor text.</summary>
    /// <returns><see langword="true"/> when the text is valid and committed; otherwise <see langword="false"/>, with the editor restored and <see cref="CommitRejected"/> raised.</returns>
    public bool TryCommit()
    {
        VerifyPublicAccess();
        return TryCommitText(_editor.Text);
    }

    internal bool IsEditor(TextBox textBox) => ReferenceEquals(_editor, textBox);

    internal override Control? ResolveLabelAssociationFocusTarget() => _editor;

    internal override bool IsCurrentLabelAssociationTarget(Control target)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        return OwnerThreadId.HasValue && IsEnabled && target is TextBox editor && !editor.IsDisposed &&
            IsEditor(editor) && editor.IsAttached && editor.IsEnabled &&
            editor.OwnerThreadId == OwnerThreadId && ReferenceEquals(editor.Parent, this);
    }
    internal bool IsSpinner(Button button) => ReferenceEquals(_incrementButton, button) || ReferenceEquals(_decrementButton, button);
    internal bool OwnsPart(Control control) => control is TextBox textBox && IsEditor(textBox) ||
        control is Button button && IsSpinner(button);
    internal override UiElement? ResolvePublicHitOwner(Control hit) =>
        hit is Button button && ReferenceEquals(button.Parent, this) && IsSpinner(button) ? this : null;
    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if (part is Control control && ReferenceEquals(control.Parent, this))
        {
            enabled = IsEnabled;
            return true;
        }
        enabled = false;
        return false;
    }
    internal TextBox Editor => _editor;
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (!ReferenceEquals(dependent.Parent, this)) return;
        add(this);
        add(_editor);
    }
    private bool TryCaptureInputPart(Control part)
    {
        if (!OwnsInputPart(part)) return false;
        _activeInputCapture = new(part, AttachmentVersion, part.AttachmentVersion, _inputGeneration);
        return true;
    }
    private void ClearInputPartCapture() { _activeInputCapture = null; _privateInputPartCapture = null; }
    private InputCapture? CaptureInputAdmission(Control part) => OwnsInputPart(part)
        ? new InputCapture(part, AttachmentVersion, part.AttachmentVersion, _inputGeneration) : null;
    private bool IsCurrentInputAdmission(InputCapture capture, Control part) =>
        ReferenceEquals(capture.Part, part) && OwnsInputPart(part) && AttachmentVersion == capture.OwnerAttachment &&
        part.AttachmentVersion == capture.PartAttachment && _inputGeneration == capture.InputGeneration;
    private bool IsCurrentInputKeyCompletion(InputCapture admission, long inputGeneration, long editorRevision) =>
        ReferenceEquals(admission.Part, _editor) && !IsDisposed && !_disposedParts && PartsAlive &&
        AttachmentVersion == admission.OwnerAttachment && _editor.AttachmentVersion == admission.PartAttachment &&
        ReferenceEquals(_editor.Parent, this) && OwnsPart(_editor) && _inputGeneration == inputGeneration &&
        _editor.TryGetTextInputRevision(out long currentEditorRevision) && currentEditorRevision == editorRevision;
    private bool BeginInputCapture(InputCapture capture)
    {
        if (!IsCurrentInputAdmission(capture, capture.Part)) return false;
        _privateInputPartCapture = null;
        _activeInputCapture = capture;
        return true;
    }
    private bool TryArmInitialRepeatWake(NumericRepeatPress press) =>
        ReferenceEquals(_numericRepeatPress, press) && press.TryArmInitialWake();
    internal int NumericRepeatDelayMilliseconds(NumericRepeatPress press) =>
        ReferenceEquals(_numericRepeatPress, press) && press.AttemptStarted ? 75 : 400;
    internal bool IsCurrentRepeatCapture(NumericRepeatPress press) =>
        ReferenceEquals(_numericRepeatPress, press) && !press.Retired && !IsDisposed && IsEnabled && PartsAlive &&
        press.OwnerAttachment == AttachmentVersion && press.SpinnerAttachment == press.Spinner.AttachmentVersion &&
        OwnsPart(press.Spinner) && ReferenceEquals(press.Spinner.Parent, this) && _activeInputCapture is { } capture &&
        ReferenceEquals(capture.Part, press.Spinner) && capture.OwnerAttachment == press.OwnerAttachment &&
        capture.PartAttachment == press.SpinnerAttachment && capture.InputGeneration == press.InputGeneration &&
        _inputGeneration == press.InputGeneration;

    private bool IsCurrentRepeat(NumericRepeatPress press) => IsCurrentRepeatCapture(press) &&
        press.Coordinator.IsCurrentOwnedPointerPress(press.Spinner, press.InteractionGeneration,
            press.SpinnerAttachment, press.InputRevision, press.FocusRevision, press.KeyboardFocused, _editor);

    private void NotifyNumericRepeatChanged(NumericRepeatPress press, bool schedule) =>
        press.Coordinator.NotifyNumericRepeatChanged(press, schedule);

    internal bool IsOriginalRepeatCapture(NumericRepeatPress press) =>
        !IsDisposed && press.OwnerAttachment == AttachmentVersion && press.SpinnerAttachment == press.Spinner.AttachmentVersion &&
        _activeInputCapture is { } capture && ReferenceEquals(capture.Part, press.Spinner) &&
        capture.OwnerAttachment == press.OwnerAttachment && capture.PartAttachment == press.SpinnerAttachment;

    internal override bool OwnsInputPart(Control part) => !IsDisposed && !_disposedParts && PartsAlive &&
        !part.IsDisposed && ReferenceEquals(part.Parent, this) && OwnsPart(part);
    internal override bool BlocksPrivateTextRepeat(Control part, EditorKey? action) =>
        !part.IsDisposed && ReferenceEquals(part.Parent, this) && OwnsPart(part);
    internal override object? CapturePrivateTextKeyState(Control part) =>
        ReferenceEquals(part, _editor) ? CaptureInputAdmission(part) : null;
    internal override bool IsPrivateTextKeyStateCurrent(Control part, object? admission) =>
        admission is InputCapture capture && IsCurrentInputAdmission(capture, part);
    internal override object? CapturePrivateTextClipboardState(Control part) =>
        ReferenceEquals(part, _editor) ? CaptureInputAdmission(part) : null;
    internal override bool IsPrivateTextClipboardStateCurrent(Control part, object? admission) =>
        admission is InputCapture capture && IsCurrentInputAdmission(capture, part);
    internal override object? CapturePrivateInputState(Control part)
    {
        if (!ReferenceEquals(part, _editor) || !TryCaptureInputPart(part)) return null;
        return _privateInputPartCapture = new(_activeInputCapture!.Value);
    }
    internal override bool IsPrivateInputStateCurrent(Control part, object receipt) =>
        receipt is PrivateInputPartCapture capture && ReferenceEquals(_privateInputPartCapture, capture) &&
        ReferenceEquals(capture.Admission.Part, part) && _activeInputCapture is { } current && current == capture.Admission &&
        !IsDisposed && !_disposedParts && PartsAlive && !part.IsDisposed && AttachmentVersion == capture.Admission.OwnerAttachment &&
        part.AttachmentVersion == capture.Admission.PartAttachment && _inputGeneration == capture.Admission.InputGeneration &&
        ReferenceEquals(part.Parent, this) && OwnsPart(part);
    internal override void ClearPrivateInputState(object receipt)
    {
        if (receipt is PrivateInputPartCapture capture && ReferenceEquals(_privateInputPartCapture, capture))
        {
            _privateInputPartCapture = null;
            if (_activeInputCapture is { } current && current == capture.Admission) _activeInputCapture = null;
        }
    }

    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (!start.Pointer || start.Coordinator is not { } coordinator) return null;
        InputCapture? captured = start.Admission is InputCapture priorAdmission ? priorAdmission : CaptureInputAdmission(button);
        if (captured is not { } admission || !ReferenceEquals(admission.Part, button) ||
            !IsCurrentInputAdmission(admission, button) || !BeginInputCapture(admission)) return null;
        NumericRepeatPress press = new(coordinator, this, button,
            button.SemanticName == "Increment" ? 1 : -1, admission.OwnerAttachment, admission.PartAttachment,
            admission.InputGeneration, start.InputRevision, start.InteractionGeneration, start.FocusRevision,
            start.KeyboardFocused);
        AttachNumericRepeatPress(press);
        return press;
    }

    internal override void NotifyOwnedButtonPressStarted(Button button, long identity, object receipt)
    {
        if (receipt is NumericRepeatPress press && press.InteractionGeneration == identity &&
            ReferenceEquals(press.Spinner, button) && ReferenceEquals(_numericRepeatPress, press) &&
            IsCurrentRepeat(press) &&
            TryArmInitialRepeatWake(press))
            NotifyNumericRepeatChanged(press, schedule: true);
    }

    internal override object? CaptureOwnedButtonReleaseState(Button button, long identity, object receipt) =>
        receipt is NumericRepeatPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Spinner, button) &&
        (ReferenceEquals(_numericRepeatPress, press) || ReferenceEquals(_retiredNumericRepeatPress, press))
            ? press : null;

    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is NumericRepeatPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Spinner, button) &&
        IsCurrentRepeatCapture(press);

    internal override bool UpdateOwnedButtonPress(ControlCoordinator root, Button button, long identity, object receipt, double x, double y)
    {
        if (receipt is not NumericRepeatPress press || press.InteractionGeneration != identity || !ReferenceEquals(press.Spinner, button) ||
            !ReferenceEquals(_numericRepeatPress, press) || press.Retired || !IsOriginalRepeatCapture(press)) return false;
        if (!press.Coordinator.IsOwnedPointerPressHit(press.Spinner, press.InteractionGeneration,
                press.SpinnerAttachment, x, y))
        {
            press.CancelForPress();
            RetireNumericRepeatPress(press);
        }
        return false;
    }

    internal override bool TryAdvanceOwnedButtonPressRevision(Button button, long identity, object receipt,
        long previousRevision, long nextRevision)
    {
        if (receipt is not NumericRepeatPress press || press.InteractionGeneration != identity || !ReferenceEquals(press.Spinner, button) ||
            !ReferenceEquals(_numericRepeatPress, press) || press.Retired) return false;
        if (press.InputRevision != previousRevision || nextRevision != unchecked(previousRevision + 1) ||
            !IsOriginalRepeatCapture(press)) return false;
        press.InputRevision = nextRevision;
        return true;
    }

    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is NumericRepeatPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Spinner, button))
        {
            try
            {
                if (!press.Retired)
                {
                    press.CancelForPress();
                    RetireNumericRepeatPress(press);
                }
            }
            finally { ConsumeRetiredNumericRepeatPress(press); }
        }
    }

    internal override void CompleteOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object releaseSnapshot, object? releaseEligibility, bool activate, Func<bool> activationCurrent,
        ControlCoordinator.InputOwner owner, long attachment, long focusRevision, long retiredInput,
        long retiredInteraction, ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY, bool checkMarkerReleased)
    {
        if (releaseSnapshot is not NumericRepeatPress press || press.InteractionGeneration != identity || !ReferenceEquals(press.Spinner, button) ||
            !ReferenceEquals(_numericRepeatPress, press) && !ReferenceEquals(_retiredNumericRepeatPress, press)) return;
        bool dispatch = ReferenceEquals(_numericRepeatPress, press) && activate && !press.AttemptStarted && !press.CancelledForPress &&
            IsCurrentRepeatCapture(press) && activationCurrent() && releaseX is double x && releaseY is double y &&
            root.IsOwnedButtonReleaseHitCurrent(button, x, y, owner, attachment, retiredInteraction, retiredInput,
                focusRevision, disableStamp) && IsCurrentRepeatCapture(press) && activationCurrent();
        RetireNumericRepeatPress(press);
        if (ReferenceEquals(_activeInputCapture?.Part, button)) _activeInputCapture = null;
        if (dispatch) button.DispatchClick();
    }
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (!ReferenceEquals(part.Parent, this) || !OwnsInputPart(part)) return false;
        enabled = IsEnabled && !IsDisposed && PartsAlive && root.IsInRootForOwner(this);
        return true;
    }
    internal override bool IsOwnedButtonMenuBarHeaderCandidate(Button button) => !IsSpinner(button);
    internal override bool IsOwnedButtonFormDefaultCandidate(Button button) => !IsSpinner(button);
    internal override bool HandleOwnedPartFocusLeaving(Control part, ControlCoordinator.NumericFocusDisposition disposition,
        Control? nextFocusTarget)
    {
        if (!ReferenceEquals(part, _editor) || !OwnsInputPart(part)) return false;
        if (ReferenceEquals(nextFocusTarget, _editor) && OwnsInputPart(_editor)) return true;
        if (disposition == ControlCoordinator.NumericFocusDisposition.Commit && !IsEnabled) return true;
        return HandleFocusDeparture(disposition);
    }
    internal override UiElement? ResolveOwnedButtonInputFocusTarget(Button button) =>
        OwnsInputPart(button) && IsSpinner(button) ? _editor : button;

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        root.VerifyOwnerThreadForOwner();
        if (!ReferenceEquals(focusedPart, _editor) || !OwnsInputPart(_editor)) return false;
        NumericKey? action = key == EditorKey.Enter ? NumericKey.Enter : key == EditorKey.Escape ? NumericKey.Escape :
            key == EditorKey.Up ? NumericKey.Up : key == EditorKey.Down ? NumericKey.Down : null;
        if (action is not NumericKey value || shift || control || alt || super ||
            CaptureInputAdmission(_editor) is not { } admission ||
            !_editor.TryGetTextInputRevision(out long originalEditorRevision)) return false;

        ControlCoordinator.FocusedKeyStamp rootStamp =
            root.CaptureFocusedKeyStampForOwner(_editor, captureDisable: true);
        if (!IsCurrentInputAdmission(admission, _editor) ||
            !_editor.TryGetTextInputRevision(out long currentEditorRevision) || currentEditorRevision != originalEditorRevision ||
            !root.IsOwnedEditorKeyStampCurrentForOwner(rootStamp, this, admission.OwnerAttachment)) return false;

        root.EnsureCurrentForOwner();
        if (!IsCurrentInputAdmission(admission, _editor) ||
            !_editor.TryGetTextInputRevision(out currentEditorRevision) || currentEditorRevision != originalEditorRevision ||
            !root.IsOwnedEditorKeyStampCurrentForOwner(rootStamp, this, admission.OwnerAttachment)) return true;
        if (!root.TryReserveOwnedEditorKeyInputForOwner(rootStamp, this, admission.OwnerAttachment,
                out var reservedStamp)) return true;

        bool handled = HandleNumericKey(value, out long completionGeneration, out long completionEditorRevision);
        if (handled && IsCurrentInputKeyCompletion(admission, completionGeneration, completionEditorRevision) &&
            root.IsOwnedEditorKeyStampCurrentForOwner(reservedStamp, this, admission.OwnerAttachment))
            root.MarkOwnedEditorKeyChanged();
        return true;
    }

    internal Button TestingIncrementButton
    {
        get
        {
            VerifyPublicAccess();
            if (!PartsAlive) throw new InvalidOperationException("NumericUpDown parts are unavailable.");
            return _incrementButton;
        }
    }
    internal bool PartsAlive => !_disposedParts && !_editor.IsDisposed && !_incrementButton.IsDisposed && !_decrementButton.IsDisposed;
    internal long InputGeneration => _inputGeneration;

    internal bool HandleNumericKey(NumericKey key) => HandleNumericKey(key, out _, out _);

    private bool HandleNumericKey(NumericKey key, out long completionGeneration, out long completionEditorRevision)
    {
        VerifyOwnerThread();
        if (key == NumericKey.Enter) { TryCommitText(_editor.Text, out completionGeneration, out completionEditorRevision); return true; }
        if (key == NumericKey.Escape)
        {
            CancelDraft(out completionGeneration, out completionEditorRevision);
            return true;
        }
        if (key == NumericKey.Up) { Spin(+1, out completionGeneration, out completionEditorRevision); return true; }
        if (key == NumericKey.Down) { Spin(-1, out completionGeneration, out completionEditorRevision); return true; }
        CaptureNumericKeyCompletion(out completionGeneration, out completionEditorRevision);
        return false;
    }

    private void CaptureNumericKeyCompletion(out long inputGeneration, out long editorRevision)
    {
        inputGeneration = _inputGeneration;
        _editor.TryGetTextInputRevision(out editorRevision);
    }

    internal void CancelDraft()
        => CancelDraft(out _, out _);

    private void CancelDraft(out long completionGeneration, out long completionEditorRevision)
    {
        VerifyOwnerThread();
        if (IsPendingCompiled)
        {
            CaptureNumericKeyCompletion(out completionGeneration, out completionEditorRevision);
            return;
        }
        ReplaceDraft(Display(_value), out completionGeneration, out completionEditorRevision);
    }

    internal bool HandleFocusDeparture(ControlCoordinator.NumericFocusDisposition disposition)
    {
        if (disposition == ControlCoordinator.NumericFocusDisposition.Commit) TryCommit();
        else if (disposition == ControlCoordinator.NumericFocusDisposition.Cancel) CancelDraft();
        return true;
    }

    private bool TryCommitText(string attempted) => TryCommitText(attempted, out _, out _);

    private bool TryCommitText(string attempted, out long completionGeneration, out long completionEditorRevision)
    {
        if (!TryValidateDraft(attempted, _culture, _minimum, _maximum, _maxDecimalPlaces,
            out decimal parsed, out NumericCommitRejectionReason reason))
        {
            ReplaceDraft(Display(_value), out completionGeneration, out completionEditorRevision);
            RaiseCommitRejected(attempted, reason);
            return false;
        }
        decimal old = _value;
        _value = parsed;
        ReplaceDraft(Display(parsed), out completionGeneration, out completionEditorRevision);
        if (old != parsed) RaiseValueChanged(old, parsed);
        return true;
    }

    private void Spin(int direction) => Spin(direction, out _, out _);

    private void Spin(int direction, out long completionGeneration, out long completionEditorRevision)
    {
        string attempted = _editor.Text;
        if (!TryValidateDraft(attempted, _culture, _minimum, _maximum, _maxDecimalPlaces,
            out decimal parsed, out NumericCommitRejectionReason reason))
        {
            ReplaceDraft(Display(_value), out completionGeneration, out completionEditorRevision);
            RaiseCommitRejected(attempted, reason); return;
        }
        decimal result = StepValidatedDraft(parsed, direction, _increment, _minimum, _maximum);
        decimal old = _value;
        _value = result;
        ReplaceDraft(Display(result), out completionGeneration, out completionEditorRevision);
        if (old != result) RaiseValueChanged(old, result);
    }

    internal bool TryRepeatSpin(NumericRepeatPress press, long expectedInputGeneration)
    {
        VerifyOwnerThread();
        if (!IsCurrentRepeatCapture(press) || _inputGeneration != expectedInputGeneration ||
            IsPendingCompiled || _disposedParts || IsDisposed || !IsEnabled || !PartsAlive || !IsSpinner(press.Spinner)) return false;
        string attempted = _editor.Text;
        if (!TryValidateDraft(attempted, _culture, _minimum, _maximum, _maxDecimalPlaces,
            out decimal parsed, out NumericCommitRejectionReason reason))
        {
            long expected = unchecked(expectedInputGeneration + 1);
            if (!PrepareNumericRepeatDraft(press, expected)) return false;
            ReplaceDraft(Display(_value));
            if (_inputGeneration == expected && IsCurrentRepeat(press))
                RaiseCommitRejected(attempted, reason);
            return false;
        }
        decimal result = StepValidatedDraft(parsed, press.Direction, _increment, _minimum, _maximum);
        decimal old = _value;
        long expectedGeneration = unchecked(expectedInputGeneration + 1);
        if (!PrepareNumericRepeatDraft(press, expectedGeneration)) return false;
        _value = result;
        ReplaceDraft(Display(result));
        if (_inputGeneration != expectedGeneration || !IsCurrentRepeat(press) ||
            IsDisposed || !IsEnabled || _disposedParts || !PartsAlive) return false;
        if (old == result) return false;
        RaiseValueChanged(old, result);
        return _inputGeneration == expectedGeneration && IsCurrentRepeat(press) &&
            !IsDisposed && IsEnabled && !_disposedParts && PartsAlive;
    }

    internal void BeginRepeatAttempt(NumericRepeatPress press)
    {
        if (ReferenceEquals(_numericRepeatPress, press) && !press.AttemptStarted) press.StartAttempt();
    }

    internal bool RunNumericRepeatTick(NumericRepeatPress press)
    {
        // Mark the first wake before checking root admission: an invalidated first
        // attempt must not fall back to a release click.
        BeginRepeatAttempt(press);
        if (!ReferenceEquals(_numericRepeatPress, press) || !IsCurrentRepeatCapture(press) ||
            !press.Coordinator.EnsureCurrentOwnedPointerPress(press.Spinner, press.InteractionGeneration,
                press.SpinnerAttachment, press.InputRevision, press.FocusRevision, press.KeyboardFocused, _editor))
        { press.RetireFromOwner(); return false; }
        bool advanced = TryRepeatSpin(press, press.InputGeneration);
        if (!advanced || !IsCurrentRepeat(press))
        { press.RetireFromOwner(); return false; }
        NotifyNumericRepeatChanged(press, schedule: true);
        return true;
    }

    private bool PrepareNumericRepeatDraft(NumericRepeatPress press, long expectedGeneration)
    {
        if (!IsCurrentRepeat(press) ||
            expectedGeneration != unchecked(press.InputGeneration + 1) ||
            _activeInputCapture is not { } capture || !ReferenceEquals(capture.Part, press.Spinner) ||
            capture.InputGeneration != press.InputGeneration) return false;
        press.InputGeneration = expectedGeneration;
        _activeInputCapture = capture with { InputGeneration = expectedGeneration };
        return true;
    }

    internal void AttachNumericRepeatPress(NumericRepeatPress press)
    { _retiredNumericRepeatPress = null; _numericRepeatPress = press; }
    internal void RetireNumericRepeatPress(NumericRepeatPress press)
    {
        if (press.Retired) return;
        if (ReferenceEquals(_numericRepeatPress, press))
        { _numericRepeatPress = null; _retiredNumericRepeatPress = press; }
        press.Retire();
        NotifyNumericRepeatChanged(press, schedule: false);
    }

    internal void ConsumeRetiredNumericRepeatPress(NumericRepeatPress press)
    {
        if (!ReferenceEquals(_retiredNumericRepeatPress, press) || !press.Retired) return;
        if (_activeInputCapture is { } capture && ReferenceEquals(capture.Part, press.Spinner) &&
            capture.OwnerAttachment == press.OwnerAttachment && capture.PartAttachment == press.SpinnerAttachment)
            _activeInputCapture = null;
        _retiredNumericRepeatPress = null;
    }

    private void ReplaceDraft(string text) => ReplaceDraft(text, out _, out _);

    private void ReplaceDraft(string text, out long completionGeneration, out long completionEditorRevision)
    {
        completionGeneration = unchecked(_inputGeneration + 1);
        completionEditorRevision = unchecked(_editor.InputRevision + 1 +
            (string.Equals(_editor.Text, text, StringComparison.Ordinal) ? 0 : 1));
        _inputGeneration = completionGeneration;
        _editor.AdvanceInputRevisionAndBreakGrouping();
        _editor.Text = text;
    }

    private string Display(decimal value) => NumericText.Format(value, _culture);
    private static bool TryValidateDraft(string attempted, CultureInfo culture, decimal minimum, decimal maximum,
        int maxDecimalPlaces, out decimal parsed, out NumericCommitRejectionReason reason)
    {
        if (!NumericText.TryParse(attempted, culture, out parsed, out reason)) return false;
        if (parsed < minimum || parsed > maximum)
        {
            reason = NumericCommitRejectionReason.OutOfRange;
            return false;
        }
        if (!HasPrecision(parsed, maxDecimalPlaces))
        {
            reason = NumericCommitRejectionReason.TooManyDecimalPlaces;
            return false;
        }
        return true;
    }

    private static decimal StepValidatedDraft(decimal parsed, int direction, decimal increment, decimal minimum, decimal maximum)
    {
        decimal result;
        try { result = direction > 0 ? parsed + increment : parsed - increment; }
        catch (OverflowException) { result = direction > 0 ? maximum : minimum; }
        return Math.Clamp(result, minimum, maximum);
    }

    private static bool HasPrecision(decimal value, int decimalPlaces) => decimal.Round(value, decimalPlaces) == value;
    private void OnIncrement(object? sender, EventArgs e) => Spin(+1);
    private void OnDecrement(object? sender, EventArgs e) => Spin(-1);

    private void VerifyPublicAccess()
    {
        VerifyOwnerThread();
        if (IsPendingCompiled) throw new InvalidOperationException("A compiled NumericUpDown is not publicly available until initialisation completes.");
    }

    internal static NumericUpDown CreatePendingCompiled(CultureInfo culture)
        => new(culture) { _compiledPreparation = new CompiledPreparation() };

    internal bool IsPendingCompiled => _compiledPreparation is { Applied: false };

    internal void StageCompiledValue(string propertyName, decimal value)
    {
        VerifyOwnerThread();
        if (_compiledPreparation is not { Applied: false } preparation ||
            propertyName is not ("value" or "minimum" or "maximum" or "increment") ||
            !preparation.Values.TryAdd(propertyName, value))
            throw new InvalidOperationException("Compiled numeric properties must be staged once on a pending NumericUpDown.");
    }

    internal void StageCompiledState(string propertyName, bool value)
    {
        VerifyOwnerThread();
        if (_compiledPreparation is not { Applied: false } preparation ||
            propertyName is not ("is-enabled" or "is-tab-stop") ||
            !preparation.States.TryAdd(propertyName, value))
            throw new InvalidOperationException("Compiled NumericUpDown state must be staged once on a pending NumericUpDown.");
    }

    private static bool HasCompleteCompiledTuple(CompiledPreparation preparation) => preparation.Values.Count == 4 &&
        preparation.Values.ContainsKey("value") && preparation.Values.ContainsKey("minimum") &&
        preparation.Values.ContainsKey("maximum") && preparation.Values.ContainsKey("increment");

    internal bool HasOwnedPartStructure() => PartsAlive && InternalChildren.Count == 3 &&
        ReferenceEquals(InternalChildren[0], _editor) && ReferenceEquals(InternalChildren[1], _incrementButton) &&
        ReferenceEquals(InternalChildren[2], _decrementButton) && _editor.IsAttached == OwnerThreadId.HasValue &&
        _incrementButton.IsAttached == OwnerThreadId.HasValue && _decrementButton.IsAttached == OwnerThreadId.HasValue &&
        _editor.Parent == this && _incrementButton.Parent == this && _decrementButton.Parent == this &&
        _editor.InternalChildren.Count == 0 && _incrementButton.InternalChildren.Count == 1 && _decrementButton.InternalChildren.Count == 1 &&
        ReferenceEquals(_incrementButton.InternalChildren[0], _incrementCaption) && ReferenceEquals(_decrementButton.InternalChildren[0], _decrementCaption);

    internal bool HasPristineCompiledScaffold(bool expectedEnabled = true, bool expectedTabStop = true) => HasOwnedPartStructure() &&
        IsEnabled == expectedEnabled && _isTabStop == expectedTabStop && _maxDecimalPlaces == 28 &&
        !_editor.IsPassword && !_editor.IsReadOnly && _editor.MaxLength is null && _editor.Placeholder.Length == 0 &&
        _editor.SizeInCharacters == 10 && _editor.IsTabStop == _isTabStop && _editor.IsEnabled &&
        (IsPendingCompiled ? _editor.Text == "0" : _editor.Text == Display(_value)) &&
        _incrementButton.IsTabStop == false &&
        _decrementButton.IsTabStop == false && _incrementButton.IsEnabled && _decrementButton.IsEnabled &&
        _incrementButton.Caption == "+" && _decrementButton.Caption == "-" &&
        _incrementButton.SemanticName == "Increment" && _decrementButton.SemanticName == "Decrement" &&
        _incrementCaption.Text == "+" && _decrementCaption.Text == "-" &&
        ScaffoldStylesIntact();

    internal void CompleteCompiledInitialisation(decimal value, decimal minimum, decimal maximum, decimal increment,
        bool? isEnabled, bool? isTabStop)
    {
        VerifyOwnerThread();
        if (_compiledPreparation is not { Applied: false } preparation ||
            !HasCompleteCompiledTuple(preparation) || !HasPristineCompiledScaffold())
            throw new InvalidDataException("The registered NumericUpDown factory or property setters did not preserve the pending descriptor and scaffold.");

        bool valuesMatch = preparation.Values["value"] == value && preparation.Values["minimum"] == minimum &&
            preparation.Values["maximum"] == maximum && preparation.Values["increment"] == increment;
        bool stagedEnabledPresent = preparation.States.TryGetValue("is-enabled", out bool stagedEnabled);
        bool stagedTabStopPresent = preparation.States.TryGetValue("is-tab-stop", out bool stagedTabStop);
        bool statesMatch = preparation.States.Count == (isEnabled.HasValue ? 1 : 0) + (isTabStop.HasValue ? 1 : 0) &&
            stagedEnabledPresent == isEnabled.HasValue && (!isEnabled.HasValue || stagedEnabled == isEnabled.Value) &&
            stagedTabStopPresent == isTabStop.HasValue && (!isTabStop.HasValue || stagedTabStop == isTabStop.Value);
        if (!valuesMatch || !statesMatch)
            throw new InvalidDataException("The registered NumericUpDown factory or property setters did not preserve the pending descriptor and scaffold.");

        if (minimum > maximum || value < minimum || value > maximum || increment <= 0)
            throw new InvalidOperationException("The compiled NumericUpDown tuple is invalid.");
        _minimum = minimum;
        _maximum = maximum;
        _increment = increment;
        _value = value;
        if (isEnabled.HasValue) IsEnabled = isEnabled.Value;
        if (isTabStop.HasValue)
        {
            _isTabStop = isTabStop.Value;
            _editor.IsTabStop = isTabStop.Value;
        }
        _editor.Text = Display(value);
        preparation.Applied = true;
    }

    internal void VerifyCompiledInitialisation()
    {
        VerifyOwnerThread();
        if (_compiledPreparation is not { Applied: true } preparation ||
            !HasPristineCompiledScaffold(preparation.States.GetValueOrDefault("is-enabled", true),
                preparation.States.GetValueOrDefault("is-tab-stop", true)) ||
            preparation.Values["value"] != _value || preparation.Values["minimum"] != _minimum ||
            preparation.Values["maximum"] != _maximum || preparation.Values["increment"] != _increment ||
            _editor.Text != Display(_value))
            throw new InvalidOperationException("The compiled NumericUpDown changed after initialisation.");

        _compiledPreparation = null;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (!current) _numericRepeatPress?.RetireFromOwner();
        if (!current && !IsPendingCompiled) CancelDraft();
    }

    internal override void OnDetaching()
    {
        _numericRepeatPress?.RetireFromOwner();
        ClearInputPartCapture();
        if (!IsPendingCompiled) CancelDraft();
    }

    internal override void ReleaseOwnedResources()
    {
        _numericRepeatPress?.RetireFromOwner();
        ClearInputPartCapture();
        DetachSpinnerHandlers();
        OwnerValueChanged = null;
        _valueChanged = null;
        _commitRejected = null;
        _compiledPreparation = null;
        _disposedParts = true;
        if (ReferenceEquals(_incrementButton.CollectionOwner, this)) _incrementButton.CollectionOwner = null;
        if (ReferenceEquals(_decrementButton.CollectionOwner, this)) _decrementButton.CollectionOwner = null;
        UiElement.DisposeOwnedPart(this, _editor); UiElement.DisposeOwnedPart(this, _incrementButton); UiElement.DisposeOwnedPart(this, _decrementButton);
    }

    private void DetachSpinnerHandlers()
    {
        if (!_incrementButton.IsDisposed) try { _incrementButton.OwnerClick -= OnIncrement; } catch { }
        if (!_decrementButton.IsDisposed) try { _decrementButton.OwnerClick -= OnDecrement; } catch { }
    }

    private bool ScaffoldStylesIntact()
    {
        bool ownerRole = !LocalStyle.TryGet(LayoutProperties.Display, out _) && !LocalStyle.TryGet(LayoutProperties.Direction, out _);
        bool editorRole = _editor.Classes.Contains("stepper-editor", StringComparer.Ordinal);
        bool editorGrow = !_editor.LocalStyle.TryGet(LayoutProperties.FlexGrow, out _);
        bool editorShrink = !_editor.LocalStyle.TryGet(LayoutProperties.FlexShrink, out _);
        bool editorMin = !_editor.LocalStyle.TryGet(LayoutProperties.MinWidth, out _);
        bool editorBasis = !_editor.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _);
        bool editorWidthHeight = !_editor.LocalStyle.TryGet(LayoutProperties.Width, out _) && !_editor.LocalStyle.TryGet(LayoutProperties.Height, out _);
        return ownerRole && editorRole && editorGrow && editorShrink && editorMin && editorBasis && editorWidthHeight &&
            ButtonStylesIntact(_incrementButton) && ButtonStylesIntact(_decrementButton);
    }

    private static bool ButtonStylesIntact(Button button) =>
        button.Classes.Contains("stepper-button", StringComparer.Ordinal) &&
        button.Classes.Contains(Button.ButtonArtworkRoleClassName, StringComparer.Ordinal) && button.UseButtonArtworkSlot &&
        !button.LocalStyle.TryGet(LayoutProperties.Width, out _) && !button.LocalStyle.TryGet(LayoutProperties.MinWidth, out _) &&
        !button.LocalStyle.TryGet(LayoutProperties.FlexGrow, out _) && !button.LocalStyle.TryGet(LayoutProperties.FlexShrink, out _) &&
        !button.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) && !button.LocalStyle.TryGet(LayoutProperties.Height, out _);

}

/// <summary>Values captured when a <see cref="NumericUpDown.ValueChanged"/> event is raised.</summary>
public sealed class NumericValueChangedEventArgs : EventArgs
{
    /// <summary>Initialises a value-change event snapshot.</summary>
    /// <param name="oldValue">The committed value before the change.</param>
    /// <param name="newValue">The committed value after the change.</param>
    public NumericValueChangedEventArgs(decimal oldValue, decimal newValue) { OldValue = oldValue; NewValue = newValue; }
    /// <summary>Gets the committed value before the change.</summary>
    public decimal OldValue { get; }
    /// <summary>Gets the committed value after the change.</summary>
    public decimal NewValue { get; }
}

/// <summary>Identifies why <see cref="NumericUpDown.TryCommit"/> rejected editor text.</summary>
public enum NumericCommitRejectionReason
{
    /// <summary>The editor contained no text.</summary>
    EmptyText,
    /// <summary>The text did not match the configured culture's numeric format.</summary>
    InvalidFormat,
    /// <summary>The text denotes a value that cannot be represented as a <see cref="Decimal"/>.</summary>
    UnrepresentableValue,
    /// <summary>The parsed value falls outside the configured inclusive range.</summary>
    OutOfRange,
    /// <summary>The parsed value has more decimal places than <see cref="NumericUpDown.MaxDecimalPlaces"/> allows.</summary>
    TooManyDecimalPlaces
}
internal enum NumericKey { Enter, Escape, Up, Down }

/// <summary>Captures editor text and its rejection reason for a <see cref="NumericUpDown.CommitRejected"/> event.</summary>
public sealed class NumericCommitRejectedEventArgs : EventArgs
{
    /// <summary>Initialises a rejected-commit event snapshot.</summary>
    /// <param name="attemptedText">The editor text that failed validation.</param>
    /// <param name="reason">The validation failure.</param>
    public NumericCommitRejectedEventArgs(string attemptedText, NumericCommitRejectionReason reason)
    { AttemptedText = attemptedText; Reason = reason; }
    /// <summary>Gets the text that was rejected.</summary>
    public string AttemptedText { get; }
    /// <summary>Gets the validation failure that rejected the text.</summary>
    public NumericCommitRejectionReason Reason { get; }
}
