using System.Globalization;
using Gubb.Layout;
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
    internal long WakeGeneration { get; set; }

    internal void StartAttempt() => AttemptStarted = true;
    internal bool TryArmInitialWake()
    {
        if (InitialWakeArmed) return false;
        InitialWakeArmed = true;
        return true;
    }
    internal void CancelForPress() { CancelledForPress = true; Retire(); }
    internal void Retire() => Retired = true;
    internal void RetireFromOwner()
    {
        if (!Retired) Coordinator.RetireNumericRepeatPress(this);
    }
}

public sealed class NumericUpDown : UiElement
{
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
    private EventHandler<NumericCommitRejectedEventArgs>? _commitRejected;
    private readonly Dictionary<string, decimal> _compiledValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _compiledStates = new(StringComparer.Ordinal);
    private bool _pendingCompiled;
    private bool _disposedParts;
    private long _inputGeneration;
    private NumericRepeatPress? _numericRepeatPress;

    public NumericUpDown() : this(CultureInfo.CurrentCulture) { }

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
        StepperPartConfiguration.ConfigureButton(_incrementButton, "Increment");
        StepperPartConfiguration.ConfigureButton(_decrementButton, "Decrement");
        _incrementCaption = (UiText)_incrementButton.InternalChildren[0];
        _decrementCaption = (UiText)_decrementButton.InternalChildren[0];
        Add(_editor); Add(_incrementButton); Add(_decrementButton);
        _incrementButton.Click += OnIncrement;
        _decrementButton.Click += OnDecrement;
        _editor.Text = Display(_value);
    }

    public CultureInfo Culture { get { VerifyPublicAccess(); return _culture; } }
    public decimal Value
    {
        get { VerifyPublicAccess(); return _value; }
        set
        {
            VerifyPublicAccess();
            if (value < _minimum || value > _maximum) throw new ArgumentOutOfRangeException(nameof(value));
            if (!HasPrecision(value, _maxDecimalPlaces)) throw new ArgumentOutOfRangeException(nameof(value), "Value exceeds the configured decimal precision.");
            decimal old = _value;
            _value = value;
            ReplaceDraft(Display(value));
            if (old != value) _valueChanged?.Invoke(this, new NumericValueChangedEventArgs(old, value));
        }
    }
    public decimal Minimum
    {
        get { VerifyPublicAccess(); return _minimum; }
        set { SetRange(value, _maximum); }
    }
    public decimal Maximum
    {
        get { VerifyPublicAccess(); return _maximum; }
        set { SetRange(_minimum, value); }
    }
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
    public bool IsTabStop
    {
        get { VerifyPublicAccess(); return _isTabStop; }
        set { VerifyPublicAccess(); if (_isTabStop == value) return; _isTabStop = value; _editor.IsTabStop = value; NotifyChanged(UiChangeKind.State); }
    }

    public event EventHandler<NumericValueChangedEventArgs> ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }
    public event EventHandler<NumericCommitRejectedEventArgs> CommitRejected
    {
        add { VerifyOwnerThread(); _commitRejected += value; }
        remove { VerifyOwnerThread(); _commitRejected -= value; }
    }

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
        ReplaceDraft(Display(next));
        NotifyChanged(UiChangeKind.State);
        if (old != next) _valueChanged?.Invoke(this, new NumericValueChangedEventArgs(old, next));
    }

    public bool TryCommit()
    {
        VerifyPublicAccess();
        return TryCommitText(_editor.Text);
    }

    internal bool IsEditor(TextBox textBox) => ReferenceEquals(_editor, textBox);
    internal bool IsSpinner(Button button) => ReferenceEquals(_incrementButton, button) || ReferenceEquals(_decrementButton, button);
    internal bool OwnsPart(Control control) => control is TextBox textBox && IsEditor(textBox) ||
        control is Button button && IsSpinner(button);
    internal TextBox Editor => _editor;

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

    internal bool HandleNumericKey(NumericKey key)
    {
        VerifyOwnerThread();
        if (key == NumericKey.Enter) { TryCommit(); return true; }
        if (key == NumericKey.Escape) { CancelDraft(); return true; }
        if (key == NumericKey.Up) { Spin(+1); return true; }
        if (key == NumericKey.Down) { Spin(-1); return true; }
        return false;
    }

    internal void CancelDraft()
    {
        VerifyOwnerThread();
        if (_pendingCompiled) return;
        ReplaceDraft(Display(_value));
    }

    private bool TryCommitText(string attempted)
    {
        if (!TryValidateDraft(attempted, _culture, _minimum, _maximum, _maxDecimalPlaces,
            out decimal parsed, out NumericCommitRejectionReason reason))
        {
            ReplaceDraft(Display(_value));
            _commitRejected?.Invoke(this, new NumericCommitRejectedEventArgs(attempted, reason));
            return false;
        }
        decimal old = _value;
        _value = parsed;
        ReplaceDraft(Display(parsed));
        if (old != parsed) _valueChanged?.Invoke(this, new NumericValueChangedEventArgs(old, parsed));
        return true;
    }

    private void Spin(int direction)
    {
        string attempted = _editor.Text;
        if (!TryValidateDraft(attempted, _culture, _minimum, _maximum, _maxDecimalPlaces,
            out decimal parsed, out NumericCommitRejectionReason reason))
        {
            ReplaceDraft(Display(_value));
            _commitRejected?.Invoke(this, new NumericCommitRejectedEventArgs(attempted, reason)); return;
        }
        decimal result = StepValidatedDraft(parsed, direction, _increment, _minimum, _maximum);
        decimal old = _value;
        _value = result;
        ReplaceDraft(Display(result));
        if (old != result) _valueChanged?.Invoke(this, new NumericValueChangedEventArgs(old, result));
    }

    internal bool TryRepeatSpin(NumericRepeatPress press, long expectedInputGeneration)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_numericRepeatPress, press) || _inputGeneration != expectedInputGeneration ||
            _pendingCompiled || _disposedParts || IsDisposed || !IsEnabled || !PartsAlive || !IsSpinner(press.Spinner)) return false;
        string attempted = _editor.Text;
        if (!TryValidateDraft(attempted, _culture, _minimum, _maximum, _maxDecimalPlaces,
            out decimal parsed, out NumericCommitRejectionReason reason))
        {
            long expected = unchecked(expectedInputGeneration + 1);
            if (!press.Coordinator.PrepareNumericRepeatDraft(press, expected)) return false;
            ReplaceDraft(Display(_value));
            if (_inputGeneration == expected && ReferenceEquals(_numericRepeatPress, press) &&
                press.Coordinator.IsCurrentNumericRepeatPress(press))
                _commitRejected?.Invoke(this, new NumericCommitRejectedEventArgs(attempted, reason));
            return false;
        }
        decimal result = StepValidatedDraft(parsed, press.Direction, _increment, _minimum, _maximum);
        decimal old = _value;
        long expectedGeneration = unchecked(expectedInputGeneration + 1);
        if (!press.Coordinator.PrepareNumericRepeatDraft(press, expectedGeneration)) return false;
        _value = result;
        ReplaceDraft(Display(result));
        if (_inputGeneration != expectedGeneration || !ReferenceEquals(_numericRepeatPress, press) ||
            IsDisposed || !IsEnabled || _disposedParts || !PartsAlive || !press.Coordinator.IsCurrentNumericRepeatPress(press)) return false;
        if (old == result) return false;
        _valueChanged?.Invoke(this, new NumericValueChangedEventArgs(old, result));
        return _inputGeneration == expectedGeneration && ReferenceEquals(_numericRepeatPress, press) &&
            press.Coordinator.IsCurrentNumericRepeatPress(press) &&
            !IsDisposed && IsEnabled && !_disposedParts && PartsAlive;
    }

    internal void AttachNumericRepeatPress(NumericRepeatPress press) => _numericRepeatPress = press;
    internal void RetireNumericRepeatPress(NumericRepeatPress press)
    {
        if (ReferenceEquals(_numericRepeatPress, press)) _numericRepeatPress = null;
        press.Retire();
    }

    private void ReplaceDraft(string text)
    {
        unchecked { _inputGeneration++; }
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
        if (_pendingCompiled) throw new InvalidOperationException("A compiled NumericUpDown is not publicly available until initialisation completes.");
    }

    internal static NumericUpDown CreatePendingCompiled(CultureInfo culture)
    {
        var result = new NumericUpDown(culture) { _pendingCompiled = true };
        result._compiledValues.Clear();
        return result;
    }

    internal bool IsPendingCompiled => _pendingCompiled;
    internal bool HasCompleteCompiledTuple => _compiledValues.Count == 4 &&
        _compiledValues.ContainsKey("value") && _compiledValues.ContainsKey("minimum") &&
        _compiledValues.ContainsKey("maximum") && _compiledValues.ContainsKey("increment");

    internal bool HasCompiledState(bool? isEnabled, bool? isTabStop) =>
        _compiledStates.Count == (isEnabled.HasValue ? 1 : 0) + (isTabStop.HasValue ? 1 : 0) &&
        _compiledStates.TryGetValue("is-enabled", out bool enabled) == isEnabled.HasValue &&
        (!isEnabled.HasValue || enabled == isEnabled.Value) &&
        _compiledStates.TryGetValue("is-tab-stop", out bool tabStop) == isTabStop.HasValue &&
        (!isTabStop.HasValue || tabStop == isTabStop.Value);

    internal void StageCompiledValue(string propertyName, decimal value)
    {
        VerifyOwnerThread();
        if (!_pendingCompiled || propertyName is not ("value" or "minimum" or "maximum" or "increment") || !_compiledValues.TryAdd(propertyName, value))
            throw new InvalidOperationException("Compiled numeric properties must be staged once on a pending NumericUpDown.");
    }

    internal void StageCompiledState(string propertyName, bool value)
    {
        VerifyOwnerThread();
        if (!_pendingCompiled || propertyName is not ("is-enabled" or "is-tab-stop") || !_compiledStates.TryAdd(propertyName, value))
            throw new InvalidOperationException("Compiled NumericUpDown state must be staged once on a pending NumericUpDown.");
    }

    internal bool HasCompiledTuple(decimal value, decimal minimum, decimal maximum, decimal increment) =>
        HasCompleteCompiledTuple && _compiledValues["value"] == value && _compiledValues["minimum"] == minimum &&
        _compiledValues["maximum"] == maximum && _compiledValues["increment"] == increment;

    internal bool HasPristineCompiledScaffold(bool expectedEnabled = true, bool expectedTabStop = true) => PartsAlive && IsEnabled == expectedEnabled && _isTabStop == expectedTabStop && _maxDecimalPlaces == 28 && InternalChildren.Count == 3 &&
        ReferenceEquals(InternalChildren[0], _editor) && ReferenceEquals(InternalChildren[1], _incrementButton) &&
        ReferenceEquals(InternalChildren[2], _decrementButton) && _editor.IsAttached == OwnerThreadId.HasValue &&
        _incrementButton.IsAttached == OwnerThreadId.HasValue && _decrementButton.IsAttached == OwnerThreadId.HasValue &&
        _editor.Parent == this && _incrementButton.Parent == this && _decrementButton.Parent == this &&
        !_editor.IsPassword && !_editor.IsReadOnly && _editor.MaxLength is null && _editor.Placeholder.Length == 0 &&
        _editor.SizeInCharacters == 10 && _editor.IsTabStop == _isTabStop && _editor.IsEnabled &&
        (_pendingCompiled ? _editor.Text == "0" : _editor.Text == Display(_value)) &&
        _editor.InternalChildren.Count == 0 && _incrementButton.IsTabStop == false &&
        _decrementButton.IsTabStop == false && _incrementButton.IsEnabled && _decrementButton.IsEnabled &&
        _incrementButton.Caption == "+" && _decrementButton.Caption == "-" &&
        _incrementButton.SemanticName == "Increment" && _decrementButton.SemanticName == "Decrement" &&
        _incrementButton.InternalChildren.Count == 1 && _decrementButton.InternalChildren.Count == 1 &&
        ReferenceEquals(_incrementButton.InternalChildren[0], _incrementCaption) &&
        ReferenceEquals(_decrementButton.InternalChildren[0], _decrementCaption) &&
        _incrementCaption.Text == "+" && _decrementCaption.Text == "-" &&
        ScaffoldStylesIntact();

    internal void CompleteCompiledInitialisation()
    {
        VerifyOwnerThread();
        if (!_pendingCompiled || !HasCompleteCompiledTuple || !HasPristineCompiledScaffold())
            throw new InvalidOperationException("The pending NumericUpDown is incomplete or its private controls changed.");
        decimal value = _compiledValues["value"], minimum = _compiledValues["minimum"], maximum = _compiledValues["maximum"], increment = _compiledValues["increment"];
        if (minimum > maximum || value < minimum || value > maximum || increment <= 0)
            throw new InvalidOperationException("The compiled NumericUpDown tuple is invalid.");
        _minimum = minimum; _maximum = maximum; _increment = increment; _value = value;
        if (_compiledStates.TryGetValue("is-enabled", out bool enabled)) IsEnabled = enabled;
        if (_compiledStates.TryGetValue("is-tab-stop", out bool tabStop))
        {
            _isTabStop = tabStop;
            _editor.IsTabStop = tabStop;
        }
        _editor.Text = Display(value);
        _pendingCompiled = false;
    }

    internal void VerifyCompiledInitialisation()
    {
        VerifyOwnerThread();
        bool expectedEnabled = _compiledStates.GetValueOrDefault("is-enabled", true);
        bool expectedTabStop = _compiledStates.GetValueOrDefault("is-tab-stop", true);
        if (_pendingCompiled || !HasCompleteCompiledTuple || !HasPristineCompiledScaffold(expectedEnabled, expectedTabStop) ||
            !HasCompiledTuple(_value, _minimum, _maximum, _increment) || _editor.Text != Display(_value))
            throw new InvalidOperationException("The compiled NumericUpDown changed after initialisation.");
    }

    internal void CleanupFailedCompiledInitialisation()
    {
        if (_disposedParts) return;
        DetachSpinnerHandlers();
        _valueChanged = null; _commitRejected = null; _compiledValues.Clear(); _compiledStates.Clear(); _pendingCompiled = false;
        _disposedParts = true;
        UiElement.ReleaseOwnedPart(this, _editor);
        UiElement.ReleaseOwnedPart(this, _incrementButton);
        UiElement.ReleaseOwnedPart(this, _decrementButton);
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (!current) _numericRepeatPress?.RetireFromOwner();
        if (!current && !_pendingCompiled) CancelDraft();
    }

    internal override void OnDetaching()
    {
        _numericRepeatPress?.RetireFromOwner();
        if (!_pendingCompiled) CancelDraft();
    }

    protected override void DisposeCore()
    {
        _numericRepeatPress?.RetireFromOwner();
        DetachSpinnerHandlers();
        _valueChanged = null; _commitRejected = null; _compiledValues.Clear(); _compiledStates.Clear(); _pendingCompiled = false; _disposedParts = true;
        UiElement.ReleaseOwnedPart(this, _editor); UiElement.ReleaseOwnedPart(this, _incrementButton); UiElement.ReleaseOwnedPart(this, _decrementButton);
    }

    private void DetachSpinnerHandlers()
    {
        if (!_incrementButton.IsDisposed) try { _incrementButton.Click -= OnIncrement; } catch { }
        if (!_decrementButton.IsDisposed) try { _decrementButton.Click -= OnDecrement; } catch { }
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
        !button.LocalStyle.TryGet(LayoutProperties.Width, out _) && !button.LocalStyle.TryGet(LayoutProperties.MinWidth, out _) &&
        !button.LocalStyle.TryGet(LayoutProperties.FlexGrow, out _) && !button.LocalStyle.TryGet(LayoutProperties.FlexShrink, out _) &&
        !button.LocalStyle.TryGet(LayoutProperties.FlexBasis, out _) && !button.LocalStyle.TryGet(LayoutProperties.Height, out _);

}

public sealed class NumericValueChangedEventArgs : EventArgs
{
    public NumericValueChangedEventArgs(decimal oldValue, decimal newValue) { OldValue = oldValue; NewValue = newValue; }
    public decimal OldValue { get; }
    public decimal NewValue { get; }
}

public enum NumericCommitRejectionReason { EmptyText, InvalidFormat, UnrepresentableValue, OutOfRange, TooManyDecimalPlaces }
internal enum NumericKey { Enter, Escape, Up, Down }

public sealed class NumericCommitRejectedEventArgs : EventArgs
{
    public NumericCommitRejectedEventArgs(string attemptedText, NumericCommitRejectionReason reason)
    { AttemptedText = attemptedText; Reason = reason; }
    public string AttemptedText { get; }
    public NumericCommitRejectionReason Reason { get; }
}
