using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Describes a single-line <see cref="TextBox"/> submit request.</summary>
/// <param name="shift">Whether Shift was held when the request was made.</param>
public sealed class TextBoxSubmittedEventArgs(bool shift) : EventArgs
{
    /// <summary>Gets whether Shift was held for the Return press.</summary>
    public bool Shift { get; } = shift;
}

internal readonly record struct NativeTextBoxSubmitIntent(
    bool IsRepeat, bool Shift, bool Control, bool Alt, bool Super, bool LevelThree);

/// <summary>A single-line text field with grapheme-aware editing and selection.</summary>
/// <remarks>Public selection indices are UTF-16 offsets aligned to text-element boundaries. Programmatic text assignment is distinct from user-input limits and edit history.</remarks>
public class TextBox : Control
{
    internal override string TestingControlKind => "TextBox";
    internal override bool SupportsFirstTextBaseline => true;
    internal override bool CanDrawFocusOutline => true;
    internal sealed class EditOwnerParticipant(TextBox editor, Func<string, EditTransition?> reserve,
        Action<Action> replayHistory, Func<bool> isCurrent)
    {
        internal TextBox Editor { get; } = editor;
        internal EditTransition? Reserve(string text) => reserve(text);
        internal void ReplayHistory(Action replay) => replayHistory(replay);
        internal bool IsCurrent => isCurrent();
    }

    internal abstract class EditTransition(EditOwnerParticipant participant, TextBox editor)
    {
        internal EditOwnerParticipant Participant { get; } = participant;
        internal TextBox Editor { get; } = editor;
        internal abstract void Commit();
        internal abstract bool IsCurrent();
        internal abstract void Complete();
    }

    private sealed record TextInputOwnerAdmission(UiElement Owner, object Receipt);
    private sealed record TextInputAdmission(long InputRevision, int Anchor, int Caret, string Text,
        long AttachmentVersion, bool Clipboard, TextInputOwnerAdmission? OwnerAdmission);
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool ReadWriteSelectorState => IsEnabled && !IsReadOnly;
    internal override bool IsReadOnlyTextOwner => IsReadOnly;
    internal override bool PlaceholderShownSelectorState => IsPlaceholderShown;
    private readonly UiElement? _focusedInputOwner;
    internal override UiElement? ResolveFocusedInputOwner() => _focusedInputOwner;
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Add(FrameworkStyleDefaults.TextBoxPlaceholderColor);
        contribution.Add(FrameworkStyleDefaults.TextBoxPlaceholderItalic);
        return false;
    }
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() => new(FrameworkStyleDefaults.TextBoxBackground);
    private string _text = string.Empty;
    private string? _passwordMask;
    private string _placeholder = string.Empty;
    private bool _isReadOnly;
    private bool _isPassword;
    private int? _maxLength;
    private int _sizeInCharacters = 20;
    private int _anchor, _caret;
    private int? _caretDamageOldCaret;
    private int _dragAnchor;
    private double _horizontalScroll;
    private TextEditorGeometry? _geometry;
    private bool _geometryDirty = true, _ensureCaretVisible = true;
    private long _geometryAttachmentVersion = -1;
    private double _lastWidth = -1, _lastHeight = -1;
    private string? _geometryFontFamily;
    private FontWeight _geometryFontWeight;
    private TextSpacing _geometrySpacing;
    private bool _geometryPassword;
    private FixedDigitMask? _fixedDigitMask;
    private long _inputRevision;
    private long _textRevision;
    private UndoHistory? _history;
    private EditOwnerParticipant? _editOwner;
    private EventHandler? _textChanged;
    private EventHandler<TextSelectionChangedEventArgs>? _selectionChanged;
    internal event EventHandler? OwnerTextChanged;
    private EventHandler<TextBoxOperationFailedEventArgs>? _operationFailed;
    private EventHandler<TextBoxSubmittedEventArgs>? _submitted;
    private sealed record WordClickPress(long Identity, long Attachment, PointerClickInfo ClickInfo,
        double X, double Y, double LastX, double LastY, bool IsSecondClick);
    private sealed record PointerGesture(long Identity, long Attachment, InputPressRootStamp RootStamp, long ControlInputRevision,
        int ReleaseAnchor, int ReleaseCaret,
        int ReleasePreviousAnchor, int ReleasePreviousCaret,
        TextSelectionChangedEventArgs? BeginSelectionChange = null,
        UiElement? PartOwner = null, object? PartReceipt = null);
    private PointerWordClickCandidate? _wordClickCandidate;
    private PointerGesture? _pointerGesture, _pendingPointerRelease;
    private WordClickPress? _wordClickPress;

    /// <summary>Creates an empty single-line text field with an intrinsic width hint of 20 characters.</summary>
    public TextBox() => Tag = "input";

    internal TextBox(UiElement focusedInputOwner) : this() =>
        _focusedInputOwner = focusedInputOwner ?? throw new ArgumentNullException(nameof(focusedInputOwner));

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (!ReferenceEquals(focusedPart, this)) return false;

        return Parent is UiElement parent &&
            !ReferenceEquals(parent, _focusedInputOwner) &&
            parent.OwnsInputPart(this) &&
            parent.HandleFocusedKey(root, this, key, repeat, shift, control, alt, super, shortcut);
    }

    internal override bool HandlePriorityCommandKey(Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super)
    {
        if (!ReferenceEquals(focusedPart, this)) return false;

        UiElement? owner = PrivateInputOwner ?? Parent as UiElement;
        return owner?.HandlePriorityCommandKey(this, key, repeat, shift, control, alt, super) == true;
    }

    internal override object? CapturePrivateInputState(Control part) => ReferenceEquals(part, this) &&
        PrivateInputOwner is { } owner ? owner.CapturePrivateInputState(this) : null;

    private TextInputOwnerAdmission? CaptureTextInputOwnerAdmission(bool clipboard)
    {
        if (PrivateInputOwner is not { } owner) return null;
        object? receipt = clipboard ? owner.CapturePrivateTextClipboardState(this) : owner.CapturePrivateTextKeyState(this);
        return receipt is null ? null : new TextInputOwnerAdmission(owner, receipt);
    }

    private bool IsCurrentTextInputOwnerAdmission(TextInputOwnerAdmission? admission, bool clipboard)
    {
        VerifyOwnerThread();
        if (admission is null) return true;
        return ReferenceEquals(PrivateInputOwner, admission.Owner) && (clipboard
            ? admission.Owner.IsPrivateTextClipboardStateCurrent(this, admission.Receipt)
            : admission.Owner.IsPrivateTextKeyStateCurrent(this, admission.Receipt));
    }

    private TextInputAdmission CaptureTextInputAdmission(bool clipboard) =>
        new(_inputRevision, _anchor, _caret, _text, AttachmentVersion, clipboard,
            CaptureTextInputOwnerAdmission(clipboard));

    private bool IsCurrentTextInputAdmission(TextInputAdmission admission) =>
        !IsDisposed && AttachmentVersion == admission.AttachmentVersion &&
        _inputRevision == admission.InputRevision && _anchor == admission.Anchor && _caret == admission.Caret &&
        string.Equals(_text, admission.Text, StringComparison.Ordinal) &&
        IsCurrentTextInputOwnerAdmission(admission.OwnerAdmission, admission.Clipboard);

    internal override bool HandleTextKeyCommand(ControlCoordinator coordinator, EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard, Action<string>? writeClipboard, NativeTextBoxSubmitIntent? submitIntent,
        bool allowSelectAllFallback, TextCommandRoute route)
        => HandleTextKeyCommand(coordinator, key, shift, control, readClipboard, writeClipboard, submitIntent,
            allowSelectAllFallback, route, out _);

    internal bool HandleTextKeyCommand(ControlCoordinator coordinator, EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard, Action<string>? writeClipboard, NativeTextBoxSubmitIntent? submitIntent,
        bool allowSelectAllFallback, TextCommandRoute route, out bool submitted)
        => HandleTextKeyCommand(coordinator, key, shift, control, readClipboard, writeClipboard, submitIntent,
            allowSelectAllFallback, route, out submitted, out _);

    internal bool HandleTextKeyCommand(ControlCoordinator coordinator, EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard, Action<string>? writeClipboard, NativeTextBoxSubmitIntent? submitIntent,
        bool allowSelectAllFallback, TextCommandRoute route, out bool submitted, out bool defaultActionEligible)
    {
        submitted = false;
        defaultActionEligible = false;
        if (key == EditorKey.SelectAll && !allowSelectAllFallback ||
            route == TextCommandRoute.FocusedFallback &&
                key is (EditorKey.Tab or EditorKey.Copy or EditorKey.Cut or EditorKey.Paste) ||
            key is not (EditorKey.Left or EditorKey.Right or EditorKey.Home or EditorKey.End or EditorKey.SelectAll or
                EditorKey.Backspace or EditorKey.Delete or EditorKey.Enter or EditorKey.Tab or EditorKey.Copy or
                EditorKey.Cut or EditorKey.Paste or EditorKey.Undo or EditorKey.Redo)) return false;
        TextInputAdmission admission = CaptureTextInputAdmission(clipboard: false);
        if (!coordinator.TryCaptureTextCommandAdmission(this, key, false, null, null,
                out ControlCoordinator.TextCommandRootAdmission rootAdmission) ||
            !coordinator.IsTextCommandAdmissionCurrent(rootAdmission, rootAdmission.InputRevision, null) ||
            !IsCurrentTextInputAdmission(admission) ||
            !coordinator.TryReserveTextCommand(rootAdmission, out long reservedInputRevision)) return false;

        bool Current() => coordinator.IsTextCommandAdmissionCurrent(rootAdmission, reservedInputRevision, null) &&
            IsCurrentTextInputAdmission(admission);
        if (!Current()) return false;
        coordinator.PrepareTextCommandGeometry(this, Current);
        if (!Current()) return false;
        bool submitIntentIsEligible = IsSubmitIntent(key, shift, control, submitIntent);
        if (submitIntentIsEligible && Current() && RaiseSubmitted(shift))
        {
            submitted = true;
            return true;
        }
        if (!Current()) return false;
        KeyApplicationResult result = ApplyKey(key, shift, control, readClipboard, writeClipboard, Current,
            deferSelectionPublication: true);
        if (!result.Handled) return false;
        if (result.CaretOnly && coordinator.IsTextCommandFocusCurrent(rootAdmission, reservedInputRevision))
            NotifyCaretMoved(result.PreviousCaret);
        else coordinator.PublishTextCommandChanged(rootAdmission, reservedInputRevision);
        PublishSelectionChanged(result.SelectionChange);
        defaultActionEligible = result.Handled && submitIntentIsEligible && !shift && !submitted;
        return true;
    }

    internal override bool HandleTextClipboardCommand(ControlCoordinator coordinator, EditorKey key,
        Action<Action<string?, string?>>? readClipboard, Func<string, string?>? writeClipboard,
        Control? expectedEditor, Func<bool>? stillAdmissible, Action? afterAcceptedEdit)
    {
        if (key is not (EditorKey.Copy or EditorKey.Cut or EditorKey.Paste)) return false;
        TextInputAdmission admission = CaptureTextInputAdmission(clipboard: true);
        if (!coordinator.TryCaptureTextCommandAdmission(this, key, true, expectedEditor, stillAdmissible,
                out ControlCoordinator.TextCommandRootAdmission rootAdmission) ||
            !coordinator.IsTextCommandAdmissionCurrent(rootAdmission, rootAdmission.InputRevision, stillAdmissible) ||
            !IsCurrentTextInputAdmission(admission) ||
            !coordinator.TryReserveTextCommand(rootAdmission, out long reservedInputRevision)) return false;

        bool Current() => coordinator.IsTextCommandAdmissionCurrent(rootAdmission, reservedInputRevision, stillAdmissible) &&
            IsCurrentTextInputAdmission(admission);
        if (!Current()) return false;
        coordinator.PrepareTextCommandGeometry(this, Current);
        if (!Current()) return false;
        Action<Action<string?, string?, Action<bool>>>? admittedRead = coordinator.CreateTextClipboardRead(
            rootAdmission, reservedInputRevision, readClipboard, stillAdmissible);
        ClipboardKeyPressed(key, admittedRead, writeClipboard, Current,
            key == EditorKey.Paste ? afterAcceptedEdit : null);
        if (key != EditorKey.Paste) coordinator.PublishTextCommandChanged(rootAdmission, reservedInputRevision);
        return true;
    }

    private UiElement? PrivateInputOwner => _focusedInputOwner is { IsDisposed: false } owner && owner.OwnsInputPart(this)
        ? owner
        : Parent is UiElement { IsDisposed: false } parent && parent.OwnsInputPart(this) ? parent : null;

    internal bool HandleInputFocusDeparture(ControlCoordinator.NumericFocusDisposition disposition, Control? nextFocusTarget) =>
        PrivateInputOwner is { } owner && owner.HandleOwnedPartFocusLeaving(this, disposition, nextFocusTarget);

    internal override bool HasPrivateInputFocusDeparture => !IsDisposed && PrivateInputOwner is not null;
    internal override void NotifyOwnedInputFocusLeaving(ControlCoordinator.NumericFocusDisposition disposition,
        Control? nextFocusTarget) => HandleInputFocusDeparture(disposition, nextFocusTarget);

    /// <summary>Gets or sets display-only text shown while <see cref="Text"/> is empty.</summary>
    /// <remarks>The placeholder is not part of <see cref="Text"/> and is not selected or edited as user text.</remarks>
    public string Placeholder
    {
        get { VerifyOwnerThread(); return _placeholder; }
        set
        {
            VerifyOwnerThread();
            ValidateSingleLineText(value);
            if (string.Equals(_placeholder, value, StringComparison.Ordinal)) return;
            bool wasPlaceholderShown = IsPlaceholderShown;
            _placeholder = value;
            NotifyPlaceholderAwareChange(UiChangeKind.Paint, wasPlaceholderShown);
        }
    }

    /// <summary>Gets or sets whether user input is prevented from editing the text.</summary>
    /// <remarks>This does not prevent application code from assigning <see cref="Text"/> or calling <see cref="ReplaceSelection"/>.</remarks>
    public bool IsReadOnly
    {
        get { VerifyOwnerThread(); return _isReadOnly; }
        set
        {
            VerifyOwnerThread();
            if (_isReadOnly == value) return;
            _isReadOnly = value;
            _inputRevision++;
            BreakGrouping();
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets whether displayed text is masked; this does not change <see cref="Text"/>.</summary>
    public bool IsPassword
    {
        get { VerifyOwnerThread(); return _isPassword; }
        set
        {
            VerifyOwnerThread();
            if (_isPassword == value) return;
            _isPassword = value;
            _passwordMask = null;
            _inputRevision++;
            BreakGrouping();
            _geometryDirty = _ensureCaretVisible = true;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    /// <summary>Gets or sets the maximum number of UTF-16 code units accepted from user input.</summary>
    /// <value>A non-negative limit, or <see langword="null"/> for no user-input limit.</value>
    /// <remarks>This limit does not truncate programmatic assignments or <see cref="ReplaceSelection"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? MaxLength
    {
        get { VerifyOwnerThread(); return _maxLength; }
        set
        {
            VerifyOwnerThread();
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_maxLength == value) return;
            _maxLength = value;
            _inputRevision++;
            BreakGrouping();
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets the intrinsic width hint as a count of current glyph metrics.</summary>
    /// <remarks>The default is 20. Layout uses the count for both minimum and maximum content width, based on the zero glyph's advance and horizontal text insets. It does not limit input length.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public int SizeInCharacters
    {
        get { VerifyOwnerThread(); return _sizeInCharacters; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_sizeInCharacters == value) return;
            _sizeInCharacters = value;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    /// <summary>Gets or replaces the field's text.</summary>
    /// <remarks>Assigning a different value moves the caret to the end and clears edit history. It raises <see cref="TextChanged"/> before the corresponding <see cref="SelectionChanged"/> event. The assigned value must be well-formed single-line UTF-16 text.</remarks>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The value contains malformed UTF-16, control characters, or line separators.</exception>
    public string Text
    {
        get { VerifyOwnerThread(); return _text; }
        set
        {
            VerifyOwnerThread();
            ValidateSingleLineText(value);
            if (_fixedDigitMask is { } mask)
            {
                if (value.Length == 0) value = mask.Empty;
                if (!mask.IsValidValue(value)) throw new ArgumentException("The assigned text does not match this field's fixed mask.", nameof(value));
            }
            if (string.Equals(_text, value, StringComparison.Ordinal)) return;
            SetTextCore(value, _editOwner?.Reserve(value));
        }
    }

    internal void SetFixedDigitMask(FixedDigitMask mask, string initialText, bool replaceExisting = false)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(initialText);
        if (_fixedDigitMask is not null && !replaceExisting) throw new InvalidOperationException("A fixed digit mask is already installed.");
        if (!mask.IsValidValue(initialText)) throw new ArgumentException("The initial text does not match the fixed mask.", nameof(initialText));
        _fixedDigitMask = mask;
        Text = initialText;
    }

    internal void InstallEditOwner(EditOwnerParticipant participant)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(participant);
        if (!ReferenceEquals(participant.Editor, this) || _editOwner is not null)
            throw new InvalidOperationException("The TextBox edit owner is already set or targets a different editor.");
        _editOwner = participant;
    }

    internal void ClearEditOwner(EditOwnerParticipant participant)
    {
        VerifyOwnerThread();
        if (ReferenceEquals(_editOwner, participant)) _editOwner = null;
    }

    /// <summary>Gets the lower endpoint of the selected UTF-16 range, or the caret position when no text is selected.</summary>
    public int SelectionStart { get { VerifyOwnerThread(); return Math.Min(_anchor, _caret); } }

    /// <summary>Gets the number of UTF-16 code units in the selected range.</summary>
    public int SelectionLength { get { VerifyOwnerThread(); return Math.Abs(_caret - _anchor); } }

    /// <summary>Gets the grapheme-aligned UTF-16 anchor of the current selection.</summary>
    /// <remarks>The anchor is the endpoint that stays fixed when extending the selection.</remarks>
    public int SelectionAnchor { get { VerifyOwnerThread(); return _anchor; } }

    /// <summary>Gets the grapheme-aligned UTF-16 active caret of the current selection.</summary>
    /// <remarks>The active caret is the endpoint moved by keyboard or pointer navigation; it may be before or after <see cref="SelectionAnchor"/>.</remarks>
    public int CaretIndex { get { VerifyOwnerThread(); return _caret; } }

    /// <summary>Selects a grapheme-aligned UTF-16 range.</summary>
    /// <param name="start">The UTF-16 start offset.</param>
    /// <param name="length">The number of UTF-16 code units to select.</param>
    /// <exception cref="ArgumentOutOfRangeException">The range lies outside <see cref="Text"/>.</exception>
    /// <exception cref="ArgumentException">Either endpoint splits a text element.</exception>
    public void Select(int start, int length)
    {
        VerifyOwnerThread();
        if (start < 0 || length < 0 || start > _text.Length || length > _text.Length - start)
            throw new ArgumentOutOfRangeException(start < 0 || start > _text.Length ? nameof(start) : nameof(length));
        int end = start + length;
        if (!TextBoundary.AreTextElementBoundaries(_text, start, end))
            throw new ArgumentException("Selection endpoints must be text element boundaries.");
        SetSelection(start, end, publishSelection: true);
    }

    private TextSelectionChangedEventArgs? SetSelection(int anchor, int caret, bool publishSelection,
        int? notificationOldAnchor = null, int? notificationOldCaret = null)
    {
        int oldAnchor = _anchor, oldCaret = _caret;
        _anchor = anchor; _caret = caret; _dragAnchor = anchor;
        TextSelectionChangedEventArgs? selectionChange = CreateSelectionChanged(
            notificationOldAnchor ?? oldAnchor, notificationOldCaret ?? oldCaret, _anchor, _caret);
        _inputRevision++; BreakGrouping(); _ensureCaretVisible = true;
        NotifyChanged(UiChangeKind.Paint);
        if (publishSelection) PublishSelectionChanged(selectionChange);
        return selectionChange;
    }

    internal void NotifyCaretMoved(int oldCaret)
    {
        _caretDamageOldCaret = oldCaret;
        try { NotifyChanged(UiChangeKind.Caret); }
        finally { _caretDamageOldCaret = null; }
    }

    /// <summary>Replaces the current selection with application-supplied text.</summary>
    /// <param name="text">The replacement, which may be empty.</param>
    /// <remarks>This atomic application edit is allowed when <see cref="IsReadOnly"/> is true and is not restricted by <see cref="MaxLength"/>. If the replacement exceeds the edit-history capacity, it is refused before text or selection changes, and <see cref="OperationFailed"/> reports the reason. Otherwise it updates text and selection through the normal change notifications.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains malformed UTF-16, control characters, or line separators.</exception>
    public void ReplaceSelection(string text)
    {
        VerifyOwnerThread();
        ReplaceRange(Math.Min(_anchor, _caret), Math.Max(_anchor, _caret), text, EditKind.Atomic, applicationEdit: true);
    }

    /// <summary>Occurs after the text value changes.</summary>
    /// <remarks>When a text operation also changes the selection, this event is raised before <see cref="SelectionChanged"/>.</remarks>
    public event EventHandler? TextChanged { add { VerifyOwnerThread(); _textChanged += value; } remove { VerifyOwnerThread(); _textChanged -= value; } }
    /// <summary>Raised after the current anchor or active caret changes.</summary>
    public event EventHandler<TextSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }
    /// <summary>Occurs when a text or clipboard operation is refused or cannot be completed.</summary>
    /// <remarks>Subscriber exceptions follow the ordinary synchronous event-callback path.</remarks>
    public event EventHandler<TextBoxOperationFailedEventArgs>? OperationFailed { add { VerifyOwnerThread(); _operationFailed += value; } remove { VerifyOwnerThread(); _operationFailed -= value; } }
    /// <summary>Raised synchronously for the first Return press with no modifiers or Shift alone, after window, popup and composite handlers. Win32 main and keypad Return submit; Wayland keypad Return keeps its existing route.</summary>
    public event EventHandler<TextBoxSubmittedEventArgs>? Submitted { add { VerifyOwnerThread(); _submitted += value; } remove { VerifyOwnerThread(); _submitted -= value; } }

    /// <summary>Publishes a completed text change.</summary>
    /// <param name="args">The event arguments for the change.</param>
    /// <remarks>Override to add behaviour around notification. Call base to invoke <see cref="TextChanged"/> subscribers.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnTextChanged(EventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _textChanged?.Invoke(this, args);
    }

    /// <summary>Publishes a completed selection change.</summary>
    /// <param name="args">The old and new anchor and active-caret positions.</param>
    /// <remarks>Override to add behaviour around notification. Call base to invoke <see cref="SelectionChanged"/> subscribers.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnSelectionChanged(TextSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _selectionChanged?.Invoke(this, args);
    }

    private TextSelectionChangedEventArgs? CaptureSelectionChanged(int oldAnchor, int oldCaret) =>
        oldAnchor == _anchor && oldCaret == _caret ? null : new(oldAnchor, oldCaret, _anchor, _caret);

    private static TextSelectionChangedEventArgs? CreateSelectionChanged(int oldAnchor, int oldCaret, int newAnchor, int newCaret) =>
        oldAnchor == newAnchor && oldCaret == newCaret ? null : new(oldAnchor, oldCaret, newAnchor, newCaret);

    internal void PublishSelectionChanged(TextSelectionChangedEventArgs? args)
    {
        if (args is not null) OnSelectionChanged(args);
    }

    /// <summary>Publishes a failure reported by a text or clipboard operation.</summary>
    /// <param name="args">The failure detail.</param>
    /// <remarks>Override to add behaviour around notification. Call base to invoke <see cref="OperationFailed"/> subscribers.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnOperationFailed(TextBoxOperationFailedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _operationFailed?.Invoke(this, args);
    }

    /// <summary>Handles a submitted Return request and publishes the <see cref="Submitted"/> event.</summary>
    /// <param name="args">Whether Shift was held for the request.</param>
    /// <returns><see langword="true"/> when at least one <see cref="Submitted"/> subscriber was present.</returns>
    /// <remarks>Override to handle submission. Call base to invoke subscribers and retain its return value.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual bool OnSubmitted(TextBoxSubmittedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        bool hasSubscriber = _submitted is not null;
        _submitted?.Invoke(this, args);
        return hasSubscriber;
    }

    internal bool RaiseSubmitted(bool shift)
    {
        VerifyOwnerThread();
        return OnSubmitted(new TextBoxSubmittedEventArgs(shift));
    }

    internal static bool IsSubmitIntent(EditorKey key, bool shift, bool control, NativeTextBoxSubmitIntent? intent) =>
        key == EditorKey.Enter && intent is { } submitIntent && !submitIntent.IsRepeat &&
        submitIntent.Shift == shift && submitIntent.Control == control && !submitIntent.Control &&
        !submitIntent.Alt && !submitIntent.Super && !submitIntent.LevelThree;

    internal readonly record struct KeyApplicationResult(bool Handled, bool CaretOnly, int PreviousCaret,
        TextSelectionChangedEventArgs? SelectionChange);

    internal KeyApplicationResult ApplyKey(EditorKey key, bool shift, bool control,
        Func<string?>? readClipboard = null, Action<string>? writeClipboard = null, Func<bool>? stillCurrent = null,
        bool deferSelectionPublication = false)
    {
        VerifyOwnerThread();
        int previousAnchor = _anchor, previousCaret = _caret;
        double previousScroll = _horizontalScroll;
        string previousText = _text;
        bool handled = HandleKey(key, shift, control, readClipboard, writeClipboard, stillCurrent,
            deferSelectionPublication);
        TextSelectionChangedEventArgs? selectionChange = deferSelectionPublication &&
            key is EditorKey.Left or EditorKey.Right or EditorKey.Home or EditorKey.End
            ? CaptureSelectionChanged(previousAnchor, previousCaret) : null;
        bool caretOnly = (key is EditorKey.Left or EditorKey.Right) && !shift && !control &&
            previousAnchor == previousCaret && _anchor == _caret && _caret != previousCaret &&
            _text == previousText && _horizontalScroll == previousScroll;
        return new(handled, caretOnly, previousCaret, selectionChange);
    }

    internal void PrepareGeometry(LogicalBounds bounds, TextBoxGeometryPreparer? prepare, Func<bool> rootCurrent)
    {
        VerifyOwnerThread();
        if (prepare is null) return;
        long attachment = AttachmentVersion, inputRevision = _inputRevision;
        string text = _text;
        double fontSize = FontSize;
        string? family = FontFamily;
        FontWeight weight = FontWeight;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        bool password = _isPassword;
        if (NeedsGeometryFor(fontSize, family, password, weight, spacing))
        {
            TextEditorGeometry geometry = prepare(text, family, fontSize, password, weight, spacing);
            if (!rootCurrent() || IsDisposed || AttachmentVersion != attachment || _inputRevision != inputRevision ||
                _text != text || FontSize != fontSize || FontFamily != family || FontWeight != weight ||
                GetEffectiveTextSpacing(FontSize) != spacing || _isPassword != password) return;
            SetGeometry(geometry, bounds, family, password, weight, spacing);
        }
        else SetGeometry(Geometry, bounds, family, password, weight, spacing);
    }

    internal int Anchor => _anchor;
    internal int Caret => _caret;
    internal int? CaretDamageOldCaret => _caretDamageOldCaret;
    internal long InputRevision => _inputRevision;
    internal long TextRevision => _textRevision;
    internal bool IsCurrentCaretDamageOwner(TextBoxCaretDamageState state) =>
        ReferenceEquals(state.Owner, this) && !IsDisposed && IsAttached &&
        AttachmentVersion == state.AttachmentVersion && _inputRevision == state.InputRevision &&
        _textRevision == state.TextRevision && _anchor == state.Drawing.Anchor &&
        _caret == state.Drawing.Caret && _anchor == _caret &&
        ReferenceEquals(Geometry, state.Drawing.Geometry) && DisplayText == state.Drawing.Text &&
        _placeholder == state.Drawing.Placeholder;
    internal bool CanSetAccessibilityValue(long expectedInputRevision) =>
        !_isPassword && !_isReadOnly && _inputRevision == expectedInputRevision;
    internal override bool TryGetTextInputRevision(out long revision) { revision = _inputRevision; return true; }
    internal override bool IsCurrentCommittedTextInputRevision(long revision) => _inputRevision == revision;
    internal override bool AcceptsNativeTextModifiers(bool control, bool alt) => !(control && !alt) && !(alt && !control);
    internal override bool AcceptsTextRepeat(string? text, EditorKey? action)
    {
        if ((text is null) == (action is null) ||
            action is not null && action is not (EditorKey.Left or EditorKey.Right or EditorKey.Home or EditorKey.End or
                EditorKey.Backspace or EditorKey.Delete) ||
            IsReadOnly && !(text is null && action is not (EditorKey.Backspace or EditorKey.Delete)))
            return false;
        return true;
    }
    internal override bool AcceptsKeymapText(bool shortcut, bool levelThree, bool alt, bool super,
        out bool usesLevelThree)
    {
        usesLevelThree = false;
        return !shortcut;
    }
    internal override bool ApplyTextRepeat(string? text, EditorKey? action, bool shift,
        out TextSelectionChangedEventArgs? selectionChange)
    {
        selectionChange = null;
        if (text is not null) return InputCommittedText(text);
        if (action is not EditorKey key) return false;
        KeyApplicationResult result = ApplyKey(key, shift, false, deferSelectionPublication: true);
        if (key is EditorKey.Left or EditorKey.Right or EditorKey.Home or EditorKey.End)
            selectionChange = result.SelectionChange;
        return result.Handled;
    }
    internal override void PublishTextSelectionChange(TextSelectionChangedEventArgs? selectionChange) =>
        PublishSelectionChanged(selectionChange);
    internal override bool CanExecuteClipboardCommand(EditorKey key) => key switch
    {
        EditorKey.Copy => !_isPassword && SelectionLength > 0,
        EditorKey.Cut => !_isPassword && !_isReadOnly && SelectionLength > 0,
        EditorKey.Paste => !_isReadOnly,
        _ => false
    };
    internal override void ClipboardKeyPressed(EditorKey key,
        Action<Action<string?, string?, Action<bool>>>? readClipboard,
        Func<string, string?>? writeClipboard, Func<bool> stillCurrent, Action? afterAcceptedEdit)
    {
        VerifyOwnerThread();
        if (key == EditorKey.Copy || key == EditorKey.Cut)
        {
            if (_isPassword || _anchor == _caret || key == EditorKey.Cut && _isReadOnly) return;
            int anchor = _anchor, caret = _caret;
            string text = _text;
            long attachment = AttachmentVersion, inputRevision = _inputRevision;
            string selected = text[Math.Min(anchor, caret)..Math.Max(anchor, caret)];
            if (key == EditorKey.Cut)
            {
                UndoHistory history = _history ?? new UndoHistory(this);
                if (!history.CanAccept(selected, string.Empty))
                { Fail("This edit is too large to retain in the text history."); return; }
            }
            if (writeClipboard is null) { Fail("Clipboard access is not available in this window."); return; }
            string? failure;
            try { failure = writeClipboard(selected); }
            catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
            if (failure is not null) { Fail(failure); return; }
            bool Current() => !IsDisposed && IsAttached && AttachmentVersion == attachment && _text == text &&
                _anchor == anchor && _caret == caret && _inputRevision == inputRevision;
            if (key == EditorKey.Cut && Current() && stillCurrent() && Current())
                ReplaceRange(Math.Min(anchor, caret), Math.Max(anchor, caret), string.Empty, EditKind.Atomic);
            return;
        }
        if (key != EditorKey.Paste || _isReadOnly) return;
        if (readClipboard is null) { Fail("Clipboard access is not available in this window."); return; }
        int pasteAnchor = _anchor, pasteCaret = _caret;
        string pasteText = _text;
        long pasteAttachment = AttachmentVersion, pasteRevision = _inputRevision;
        Exception? completionException = null;
        bool CurrentPaste() => !IsDisposed && IsAttached && AttachmentVersion == pasteAttachment &&
            _text == pasteText && _anchor == pasteAnchor && _caret == pasteCaret && _inputRevision == pasteRevision && !_isReadOnly;
        try
        {
            readClipboard((value, failure, reportCompletion) =>
            {
                try
                {
                    VerifyOwnerThread();
                    if (!CurrentPaste() || !stillCurrent() || !CurrentPaste()) { reportCompletion(false); return; }
                    if (failure is not null) { Fail(failure); reportCompletion(true); return; }
                    if (value is null) { reportCompletion(true); return; }
                    bool hasContent = value.Length != 0;
                    value = value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
                    if (hasContent && value.Length == 0) { reportCompletion(true); return; }
                    try { ValidateSingleLineText(value); } catch (ArgumentException error) { Fail(error.Message); reportCompletion(true); return; }
                    if (ReplaceRange(Math.Min(pasteAnchor, pasteCaret), Math.Max(pasteAnchor, pasteCaret), value,
                            EditKind.Atomic, preflightHistory: true))
                        afterAcceptedEdit?.Invoke();
                    reportCompletion(true);
                }
                catch (Exception error) { completionException = error; throw; }
            });
        }
        catch (Exception error)
        {
            if (ReferenceEquals(error, completionException)) throw;
            if (CurrentPaste() && stillCurrent()) Fail($"Clipboard operation failed: {error.Message}");
        }
    }
    internal void AdvanceInputRevisionAndBreakGrouping()
    {
        VerifyOwnerThread();
        _inputRevision++;
        BreakGrouping();
    }
    internal void BreakUndoGrouping() => BreakGrouping();
    internal double HorizontalScroll => _horizontalScroll;
    internal LogicalBounds GetVisibleTextRowBounds(LogicalBounds bounds)
    {
        if (_geometry is not { Lines.Count: > 0 } geometry) return default;
        double edge = DrawFrame ? Math.Min(FrameWidth, Math.Min(bounds.Width, bounds.Height)) : 0;
        double inset = TextInsetFor(bounds.Width);
        double drawableHeight = Math.Max(0, bounds.Height - 2 * edge);
        double rowTop = geometry.Lines.Count == 1
            ? bounds.Y + TextBoxDrawing.GetSingleLineContentTop(bounds.Height, edge, geometry.VisualLineHeight)
            : bounds.Y + edge;
        return new LogicalBounds(bounds.X + inset, rowTop,
            Math.Max(0, bounds.Width - 2 * inset), Math.Min(geometry.VisualLineHeight, drawableHeight));
    }

    internal bool TryGetWordRangeAtPointer(double x, double y, LogicalBounds bounds, out int start, out int length)
    {
        start = length = 0;
        if (_isPassword || _geometry is not { Lines.Count: > 0 } geometry || string.IsNullOrEmpty(_text)) return false;
        if (!GetVisibleTextRowBounds(bounds).Contains(x, y)) return false;
        double inset = TextInsetFor(bounds.Width);
        double visibleWidth = Math.Max(0, bounds.Width - inset * 2);
        double hitX = x - bounds.X - inset - TextOriginOffset(visibleWidth) + _horizontalScroll;
        TextEditorLineGeometry line = geometry.Lines[0];
        for (int cell = 0; cell + 1 < line.Positions.Count; cell++)
        {
            double left = Math.Min(line.Positions[cell], line.Positions[cell + 1]);
            double right = Math.Max(line.Positions[cell], line.Positions[cell + 1]);
            if (hitX < left || hitX >= right || line.Boundaries[cell] >= _text.Length) continue;
            (start, length) = TextBoundary.WordRangeAt(_text, line.Boundaries[cell]);
            return length > 0;
        }
        return false;
    }

    internal override bool IsPointerGestureCurrent(long identity, InputPressRootStamp rootStamp)
    {
        VerifyOwnerThread();
        return _pointerGesture is { } gesture && gesture.Identity == identity &&
            gesture.RootStamp == rootStamp && IsCurrentPointerGesture(gesture);
    }

    internal override Control? ResolvePointerGestureTarget() => this;
    internal override long PointerInteractionRevision => _inputRevision;
    internal override bool CanUseTextPointerAutoScroll()
    {
        for (UiNode? ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor is UiElement element && !element.AllowsDescendantTextPointerAutoScroll(this)) return false;
        return true;
    }
    internal override object? PointerGeometryIdentity => _geometry;
    internal override double PointerHorizontalScroll => _horizontalScroll;
    internal override bool IsPointerGeometryPreparationCurrent(long inputRevision) => _inputRevision == inputRevision;
    internal override bool IsPointerGestureBeginCurrent(long revision) => _inputRevision == unchecked(revision + 1);
    internal override bool IsPointerWithinContent(double x, double y, LogicalBounds bounds) =>
        GetVisibleTextRowBounds(bounds).Contains(x, y);
    internal override PointerClickInfo? PreparePointerClickInfo(PointerClickInfo? clickInfo, double x, double y,
        LogicalBounds bounds, LogicalBounds clip, bool unmodified) =>
        clickInfo is not null && unmodified && !_isPassword && clip.Contains(x, y) &&
        GetVisibleTextRowBounds(bounds).Contains(x, y) ? clickInfo : null;


    internal override void PreparePointerGeometry(LogicalBounds bounds, TextBoxGeometryPreparer? prepareTextBox,
        TextEditorGeometryPreparer? prepareEditor, Func<bool> rootCurrent) =>
        PrepareGeometry(bounds, prepareTextBox, rootCurrent);

    internal override bool BeginPointerInteraction(long identity,
        InputPressRootStamp rootStamp, double x, double y, LogicalBounds bounds,
        Func<bool> rootAdmission, Func<bool> gestureCurrent, Action publishActivePath,
        Func<LogicalBounds> resolveCurrentBounds,
        PointerClickInfo? clickInfo = null, bool extendSelection = false, LogicalBounds? clip = null,
        bool wordClickSecondClick = false)
    {
        VerifyOwnerThread();
        if (!rootAdmission() || !BeginTextPointerGesture(identity, rootStamp, x, y, bounds,
            gestureCurrent, clickInfo, extendSelection, clip, wordClickSecondClick)) return false;
        TextSelectionChangedEventArgs? selectionChange = _pointerGesture is { Identity: var activeIdentity } active && activeIdentity == identity
            ? active.BeginSelectionChange : null;
        publishActivePath();
        PublishSelectionChanged(selectionChange);
        return gestureCurrent();
    }

    private bool BeginTextPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        LogicalBounds bounds, Func<bool> continuationCurrent, PointerClickInfo? clickInfo,
        bool extendSelection, LogicalBounds? clip, bool wordClickSecondClick)
    {
        VerifyOwnerThread();
        if (_pendingPointerRelease is { } abandonedRelease && abandonedRelease.Identity != identity)
        {
            ClearPrivatePartCapture(abandonedRelease);
            _pendingPointerRelease = null;
            if (_wordClickPress?.Identity == abandonedRelease.Identity) _wordClickPress = null;
        }
        if (_pointerGesture is not null || _pendingPointerRelease is not null || IsDisposed || !IsAttached ||
            !double.IsFinite(x) || !double.IsFinite(y)) return false;

        (UiElement? partOwner, object? partReceipt) = CapturePrivatePartReceipt();
        if (partReceipt is not null && partOwner?.IsPrivateInputStateCurrent(this, partReceipt) != true)
        { partOwner?.ClearPrivateInputState(partReceipt); return false; }
        int beforeAnchor = _anchor, beforeCaret = _caret;
        try { PointerDown(x, bounds, extendSelection); }
        catch
        {
            if (partReceipt is not null) partOwner!.ClearPrivateInputState(partReceipt);
            throw;
        }
        var gesture = new PointerGesture(identity, AttachmentVersion, rootStamp, _inputRevision,
            _anchor, _caret, beforeAnchor, beforeCaret,
            CaptureSelectionChanged(beforeAnchor, beforeCaret), partOwner, partReceipt);
        _pointerGesture = gesture;
        _wordClickPress = clickInfo is { } pressClick && !_isPassword
            ? new(identity, AttachmentVersion, pressClick, x, y, x, y, wordClickSecondClick)
            : null;
        if (continuationCurrent() && IsCurrentPointerGesture(gesture)) return true;
        if (ReferenceEquals(_pointerGesture, gesture)) _pointerGesture = null;
        if (_wordClickPress?.Identity == identity) _wordClickPress = null;
        ClearPrivatePartCapture(gesture);
        return false;
    }

    internal override bool TryAdvancePointerGestureRevisions(long identity, InputPressRootStamp previousRootStamp,
        InputPressRootStamp currentRootStamp)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not { } gesture || gesture.Identity != identity || gesture.RootStamp != previousRootStamp ||
            !IsCurrentPointerGesture(gesture)) return false;
        _pointerGesture = gesture with { RootStamp = currentRootStamp };
        return true;
    }

    internal override bool UpdatePointerGesture(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds bounds, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not { } gesture ||
            gesture.Identity != identity || gesture.RootStamp != currentRootStamp || !IsCurrentPointerGesture(gesture)) return false;
        int previousAnchor = _anchor, previousCaret = _caret;
        bool changed = PointerMove(x, bounds);
        UpdateWordClickPress(identity, x, y, previousAnchor != _anchor || previousCaret != _caret);
        _pointerGesture = gesture with { ControlInputRevision = _inputRevision };
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(previousAnchor, previousCaret);
        PublishSelectionChanged(selectionChange);
        if (!continuationCurrent())
        {
            if (_pointerGesture?.Identity == identity) _pointerGesture = null;
            if (_wordClickPress?.Identity == identity) _wordClickPress = null;
            return false;
        }
        return changed;
    }

    internal override bool PreparePointerGestureRelease(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not { } gesture || gesture.Identity != identity || gesture.RootStamp != currentRootStamp ||
            !IsCurrentPointerGesture(gesture)) return false;
        int previousAnchor = _anchor, previousCaret = _caret;
        PointerMove(x, bounds);
        UpdateWordClickPress(identity, x, y, previousAnchor != _anchor || previousCaret != _caret);
        gesture = gesture with
        {
            ControlInputRevision = _inputRevision,
            ReleaseAnchor = _anchor,
            ReleaseCaret = _caret,
            ReleasePreviousAnchor = previousAnchor,
            ReleasePreviousCaret = previousCaret
        };
        _pendingPointerRelease = gesture;
        _pointerGesture = null;
        PointerUp();
        return true;
    }

    private void UpdateWordClickPress(long identity, double x, double y, bool selectionChanged)
    {
        if (_wordClickPress is not { } press || press.Identity != identity) return;
        bool moved = x != press.LastX || y != press.LastY;
        bool recognised = Math.Abs(x - press.X) <= press.ClickInfo.RadiusX &&
            Math.Abs(y - press.Y) <= press.ClickInfo.RadiusY && !(moved && selectionChanged);
        _wordClickPress = recognised ? press with { LastX = x, LastY = y } : null;
    }

    internal bool CompleteTextPointerGesture(long identity, Func<bool> continuationCurrent,
        double releaseX, double releaseY, LogicalBounds? currentWordBounds)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pendingPointerRelease;
        if (gesture is null || gesture.Identity != identity) return false;
        if (!IsCurrentPointerGesture(gesture) || !continuationCurrent() || !ReferenceEquals(_pendingPointerRelease, gesture))
        {
            if (ReferenceEquals(_pendingPointerRelease, gesture)) _pendingPointerRelease = null;
            if (_wordClickPress?.Identity == identity) _wordClickPress = null;
            ClearPrivatePartCapture(gesture);
            return false;
        }
        _pendingPointerRelease = null;
        TextSelectionChangedEventArgs? selectionChange = CreateSelectionChanged(
            gesture.ReleasePreviousAnchor, gesture.ReleasePreviousCaret, gesture.ReleaseAnchor, gesture.ReleaseCaret);
        bool completed = false;
        try
        {
            WordClickPress? press = _wordClickPress?.Identity == identity ? _wordClickPress : null;
            if (_wordClickPress?.Identity == identity) _wordClickPress = null;
            bool recognised = currentWordBounds is not null && press is not null &&
                press.Attachment == AttachmentVersion &&
                Math.Abs(releaseX - press.X) <= press.ClickInfo.RadiusX && Math.Abs(releaseY - press.Y) <= press.ClickInfo.RadiusY;
            if (recognised && press is { IsSecondClick: true } &&
                TryGetWordRangeAtPointer(releaseX, releaseY, currentWordBounds!.Value, out int wordStart, out int wordLength))
            {
                selectionChange = SetSelection(wordStart, wordStart + wordLength, publishSelection: false,
                    notificationOldAnchor: gesture.ReleasePreviousAnchor, notificationOldCaret: gesture.ReleasePreviousCaret);
            }
            else if (recognised && press is { IsSecondClick: false } && continuationCurrent())
                _wordClickCandidate = new(press.Attachment, press.ClickInfo, press.X, press.Y);
            completed = true;
        }
        finally { ClearPrivatePartCapture(gesture); }
        if (completed)
            PublishSelectionChanged(selectionChange);
        return completed;
    }

    internal bool HasWordClickCandidate => _wordClickCandidate is not null;
    internal override bool HasPointerWordClickCandidate => HasWordClickCandidate;
    internal override bool HasPointerWordClickPress(long identity) => _wordClickPress?.Identity == identity;
    internal override void ClearWordClickHistory() => InvalidateWordClickCandidate();
    internal override PointerWordClickCandidate? TakePointerWordClickCandidate()
    {
        VerifyOwnerThread();
        PointerWordClickCandidate? candidate = _wordClickCandidate;
        _wordClickCandidate = null;
        return candidate;
    }
    internal override bool CompletePointerInteractionRelease(long identity, double x, double y,
        LogicalBounds? currentWordBounds, Func<bool> completionCurrent) =>
        CompleteTextPointerGesture(identity, completionCurrent, x, y, currentWordBounds);
    internal void InvalidateWordClickCandidate()
    {
        VerifyOwnerThread();
        _wordClickCandidate = null;
        _wordClickPress = null;
    }

    internal override void CancelPointerGesture(long identity)
    {
        VerifyOwnerThread();
        if (_pointerGesture is { } active && active.Identity == identity)
        { _pointerGesture = null; ClearPrivatePartCapture(active); }
        if (_pendingPointerRelease is { } pending && pending.Identity == identity)
        { _pendingPointerRelease = null; ClearPrivatePartCapture(pending); }
        if (_wordClickPress?.Identity == identity) _wordClickPress = null;
    }

    private void ClearPointerGestureState()
    {
        if (_pointerGesture is { } active) ClearPrivatePartCapture(active);
        if (_pendingPointerRelease is { } pending) ClearPrivatePartCapture(pending);
        _wordClickCandidate = null;
        _wordClickPress = null;
        _pointerGesture = null;
        _pendingPointerRelease = null;
    }

    private (UiElement? Owner, object? Receipt) CapturePrivatePartReceipt()
    {
        if (PrivateInputOwner is not { } owner) return (null, null);
        object? receipt = CapturePrivateInputState(this);
        return receipt is null ? (null, null) : (owner, receipt);
    }

    private bool IsCurrentPointerGesture(PointerGesture gesture) => !IsDisposed && IsAttached &&
        AttachmentVersion == gesture.Attachment && _inputRevision == gesture.ControlInputRevision &&
        (gesture.PartReceipt is null || gesture.PartOwner?.IsPrivateInputStateCurrent(this, gesture.PartReceipt) == true);

    private void ClearPrivatePartCapture(PointerGesture gesture)
    {
        if (gesture.PartOwner is { } owner && gesture.PartReceipt is { } receipt) owner.ClearPrivateInputState(receipt);
    }
    internal TextAlignment Alignment => TryGetEffectiveStyle(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> alignment)
        ? alignment.Value : TextAlignment.Left;
    internal bool NeedsGeometryFor(double fontSize) => NeedsGeometryFor(fontSize, EffectiveFontFamily, _isPassword, EffectiveFontWeight);
    internal bool NeedsGeometryFor(double fontSize, string? family, bool password, FontWeight weight = default) =>
        NeedsGeometryFor(fontSize, family, password, weight, GetEffectiveTextSpacing(fontSize));
    private bool NeedsGeometryFor(double fontSize, string? family, bool password, FontWeight weight, TextSpacing spacing) => _geometryDirty || _geometry is null ||
        _geometryAttachmentVersion != AttachmentVersion || _geometry.FontSize != fontSize || _geometryFontFamily != family ||
        _geometryPassword != password || _geometryFontWeight != weight || _geometrySpacing != spacing;
    internal TextEditorGeometry Geometry => _geometry ?? TextEditorGeometry.Empty;
    internal string DisplayText => _isPassword
        ? _passwordMask ??= new string('*', System.Globalization.StringInfo.ParseCombiningCharacters(_text).Length)
        : _text;
    internal bool DrawFrame => !TryGetEffectiveStyle(StyleProperties.Appearance, out var appearance) || appearance.Value != ControlAppearance.None;
    internal double FrameWidth => TryGetEffectiveStyle(StyleProperties.TextBoxFrameWidth, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.TextBoxFrameWidthValue;
    internal double TextInsetFor(double width) => DrawFrame
        ? Math.Min(TryGetEffectiveStyle(StyleProperties.TextBoxTextInset, out EffectiveStyle<double> value)
            ? value.Value : FrameworkStyleDefaults.TextBoxTextInsetValue, Math.Max(0, width) / 2)
        : 0;
    internal double CaretWidth => TryGetEffectiveStyle(StyleProperties.TextEditorCaretWidth, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.TextEditorCaretWidthValue;
    internal double AutoScrollMaximumHorizontalOffset(LogicalBounds bounds)
    {
        VerifyOwnerThread();
        double inset = TextInsetFor(bounds.Width);
        double visibleWidth = Math.Max(0, bounds.Width - inset * 2);
        return MaximumHorizontalScrollOffset(Geometry.ContentWidth, visibleWidth, CaretWidth);
    }

    internal bool AutoScrollHorizontalBy(double distance, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(distance) || distance == 0) return false;
        double next = Math.Clamp(_horizontalScroll + distance, 0, AutoScrollMaximumHorizontalOffset(bounds));
        _ensureCaretVisible = false;
        if (next == _horizontalScroll) return false;
        _horizontalScroll = next;
        return true;
    }

    internal override bool TryCaptureTextAutoScroll(LogicalBounds bounds, out TextAutoScrollReceipt receipt,
        out LogicalBounds textViewport, out bool hasScrollRange)
    {
        VerifyOwnerThread();
        receipt = default;
        textViewport = default;
        hasScrollRange = false;
        if (_text.Length == 0) return false;
        TextEditorGeometry geometry = Geometry;
        double inset = TextInsetFor(bounds.Width);
        double edge = DrawFrame ? Math.Min(FrameWidth, Math.Min(bounds.Width, bounds.Height)) : 0;
        textViewport = new LogicalBounds(bounds.X + inset, bounds.Y + edge,
            Math.Max(0, bounds.Width - inset * 2), Math.Max(0, bounds.Height - edge * 2));
        hasScrollRange = AutoScrollMaximumHorizontalOffset(bounds) > 0;
        receipt = new(geometry, _inputRevision, _anchor, _caret);
        return true;
    }

    internal override bool TryCalculateTextAutoScrollMotion(TextAutoScrollReceipt receipt, LogicalBounds bounds,
        double displacementX, double displacementY, out TextAutoScrollMotion motion)
    {
        VerifyOwnerThread();
        motion = default;
        if (_text.Length == 0 || !ReferenceEquals(receipt.Geometry, Geometry) ||
            receipt.InputRevision != _inputRevision || receipt.Anchor != _anchor || receipt.Caret != _caret) return false;
        if (!TryCaptureTextAutoScroll(bounds, out _, out LogicalBounds textViewport, out _)) return false;
        double speedX = TextAutoScrollMath.Speed(displacementX);
        double speedY = 0;
        double maximumX = AutoScrollMaximumHorizontalOffset(bounds);
        bool canMove = TextAutoScrollMath.CanScroll(_horizontalScroll, maximumX, speedX);
        motion = new(textViewport, speedX, speedY, canMove);
        return true;
    }

    internal override bool ApplyTextAutoScroll(TextAutoScrollReceipt receipt, LogicalBounds bounds,
        TextAutoScrollMotion motion, double elapsedSeconds)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0 ||
            !ReferenceEquals(receipt.Geometry, Geometry) || receipt.InputRevision != _inputRevision ||
            receipt.Anchor != _anchor || receipt.Caret != _caret) return false;
        return AutoScrollHorizontalBy(motion.SpeedX * elapsedSeconds, bounds);
    }

    internal override CapturedControl? CaptureTextAutoScrollMarker(double anchorX, double anchorY)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
            ? colour.Value : StyleProperties.Color.InitialValue;
        RgbColor accent = TryGetEffectiveStyle(StyleProperties.TextEditorSelectionBackgroundColor,
            out EffectiveStyle<RgbColor> selection) ? selection.Value : StyleProperties.TextEditorSelectionBackgroundColor.InitialValue;
        return TextAutoScrollMath.CaptureMarker(anchorX, anchorY, foreground, accent);
    }
    internal double FontSize => TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> value)
        ? value.Value : FrameworkFontSizeDeclaration.Value.Value;
    internal string? FontFamily => EffectiveFontFamily;
    internal FontWeight FontWeight => EffectiveFontWeight;

    internal void SetGeometry(TextEditorGeometry geometry, LogicalBounds bounds, string? family = null, bool password = false,
        FontWeight weight = default, TextSpacing spacing = default)
    {
        VerifyOwnerThread();
        if (_geometry is null || _geometryAttachmentVersion != AttachmentVersion || _geometry.FontSize != geometry.FontSize ||
            _geometryFontFamily != family || _geometryPassword != password || _geometryFontWeight != weight || _geometrySpacing != spacing)
            _ensureCaretVisible = true;
        _geometry = geometry; _geometryDirty = false;
        _geometryAttachmentVersion = AttachmentVersion;
        _geometryFontFamily = family; _geometryPassword = password; _geometryFontWeight = weight;
        _geometrySpacing = spacing;
        double inset = TextInsetFor(bounds.Width);
        double visibleWidth = Math.Max(0, bounds.Width - inset * 2);
        if (_lastWidth != visibleWidth || _lastHeight != bounds.Height) _ensureCaretVisible = true;
        _lastWidth = visibleWidth; _lastHeight = bounds.Height;
        double caretWidth = Math.Min(CaretWidth, visibleWidth);
        if (_ensureCaretVisible && geometry.TryLocate(_caret, out _, out double caretX, out _, out _))
        {
            if (caretX < _horizontalScroll) _horizontalScroll = caretX;
            else if (caretX + caretWidth > _horizontalScroll + visibleWidth) _horizontalScroll = caretX + caretWidth - visibleWidth;
        }
        _horizontalScroll = Math.Clamp(_horizontalScroll, 0, MaximumHorizontalScrollOffset(geometry.ContentWidth, visibleWidth, CaretWidth));
        _ensureCaretVisible = false;
    }

    private static double MaximumHorizontalScrollOffset(double contentWidth, double visibleWidth, double caretWidth) =>
        Math.Max(0, contentWidth + Math.Min(caretWidth, visibleWidth) - visibleWidth);

    internal void InvalidateTextGeometry()
    {
        _geometry = null;
        _geometryDirty = _ensureCaretVisible = true;
        _geometryAttachmentVersion = -1;
    }

    private double TextOriginOffset(double visibleWidth)
        => TextBoxDrawing.GetTextOriginOffset(_geometry?.ContentWidth ?? 0, visibleWidth, Alignment, CaretWidth);

    internal void PointerDown(double x, LogicalBounds bounds, bool extend)
    {
        int position = HitPosition(x - bounds.X - TextInsetFor(bounds.Width) - TextOriginOffset(Math.Max(0, bounds.Width - 2 * TextInsetFor(bounds.Width))) + _horizontalScroll);
        if (!extend) _anchor = position;
        _caret = position; _dragAnchor = _anchor; _inputRevision++; _ensureCaretVisible = true; BreakGrouping();
    }
    internal bool PointerMove(double x, LogicalBounds bounds)
    {
        bool canSkipChange = !_ensureCaretVisible && !_geometryDirty && _geometry is not null;
        int previousAnchor = _anchor, previousCaret = _caret;
        double previousScroll = _horizontalScroll;
        object? previousGeometry = _geometry;
        _caret = HitPosition(x - bounds.X - TextInsetFor(bounds.Width) - TextOriginOffset(Math.Max(0, bounds.Width - 2 * TextInsetFor(bounds.Width))) + _horizontalScroll);
        _anchor = _dragAnchor;
        _inputRevision++;
        _ensureCaretVisible = true;
        if (canSkipChange && previousAnchor == _anchor && previousCaret == _caret &&
            ReferenceEquals(previousGeometry, _geometry) && previousScroll == _horizontalScroll && !CaretRevealMovesScroll(bounds))
        {
            return false;
        }
        return true;
    }

    private bool CaretRevealMovesScroll(LogicalBounds bounds)
    {
        if (_geometry is not { } geometry || !geometry.TryLocate(_caret, out _, out double caretX, out _, out _)) return true;
        double visibleWidth = Math.Max(0, bounds.Width - TextInsetFor(bounds.Width) * 2);
        double caretWidth = Math.Min(CaretWidth, visibleWidth);
        double scroll = _horizontalScroll;
        if (caretX < scroll) scroll = caretX;
        else if (caretX + caretWidth > scroll + visibleWidth) scroll = caretX + caretWidth - visibleWidth;
        scroll = Math.Clamp(scroll, 0, MaximumHorizontalScrollOffset(geometry.ContentWidth, visibleWidth, CaretWidth));
        return scroll != _horizontalScroll;
    }
    internal void PointerUp() { }

    internal bool HandleKey(EditorKey key, bool shift, bool control, Func<string?>? readClipboard = null,
        Action<string>? writeClipboard = null, Func<bool>? stillCurrent = null, bool deferSelectionPublication = false)
    {
        VerifyOwnerThread();
        switch (key)
        {
            case EditorKey.Left: MoveSelection(() => { if (control) MoveWord(-1, shift); else Move(-1, shift); }, !deferSelectionPublication); return true;
            case EditorKey.Right: MoveSelection(() => { if (control) MoveWord(1, shift); else Move(1, shift); }, !deferSelectionPublication); return true;
            case EditorKey.Home: MoveSelection(() => MoveTo(0, shift), !deferSelectionPublication); return true;
            case EditorKey.End: MoveSelection(() => MoveTo(_text.Length, shift), !deferSelectionPublication); return true;
            case EditorKey.SelectAll:
                MoveSelection(() => { _anchor = 0; _caret = _text.Length; _dragAnchor = _anchor; _inputRevision++; BreakGrouping(); _ensureCaretVisible = true; }, !deferSelectionPublication);
                return true;
            case EditorKey.Backspace: if (!_isReadOnly) { if (control) DeleteWord(true); else Delete(true); } return true;
            case EditorKey.Delete: if (!_isReadOnly) { if (control) DeleteWord(false); else Delete(false); } return true;
            case EditorKey.Enter: case EditorKey.Tab: return true;
            case EditorKey.Copy: Clipboard(writeClipboard, false, stillCurrent); return true;
            case EditorKey.Cut: if (!_isReadOnly) Clipboard(writeClipboard, true, stillCurrent); return true;
            case EditorKey.Paste: if (!_isReadOnly) Paste(readClipboard, stillCurrent); return true;
            case EditorKey.Undo: if (!_isReadOnly) ReplayHistoryForKeyboard(undo: true); return true;
            case EditorKey.Redo: if (!_isReadOnly) ReplayHistoryForKeyboard(undo: false); return true;
            default: return false;
        }
    }

    internal override bool ApplyCommittedTextInput(string text, Func<bool> ordinaryInputIsCurrent,
        Func<bool> fixedInputTargetIsCurrent, Func<bool>? nativeEditorInputIsCurrent, Action changed)
    {
        if (!ordinaryInputIsCurrent()) return false;
        if (_isReadOnly) return false;
        try { ValidateSingleLineText(text); } catch (ArgumentException error) { Fail(error.Message); return false; }
        if (text.Length == 0) return false;
        int oldAnchor = _anchor, oldCaret = _caret;
        string oldText = _text;
        if (!Replace(text, EditKind.Typing) &&
            (_fixedDigitMask is null || _text == oldText && _anchor == oldAnchor && _caret == oldCaret)) return false;
        changed();
        return true;
    }

    internal bool InputCommittedText(string text) => ApplyCommittedTextInput(text, static () => true, static () => true, null, static () => { });

    internal TextSelectionChangedEventArgs? ApplyHistory(EditGroup group, bool undo)
    {
        VerifyOwnerThread(); bool wasPlaceholderShown = IsPlaceholderShown;
        int oldAnchor = _anchor, oldCaret = _caret;
        string historyText = group.ApplyToText(_text, undo);
        EditTransition? transition = _editOwner?.Reserve(historyText);
        if (group.Deltas.Count != 0) AssignText(historyText, group.Deltas.Count);
        if (undo)
        {
            _anchor = group.BeforeAnchor; _caret = group.BeforeCaret;
        }
        else
        {
            _anchor = group.AfterAnchor; _caret = group.AfterCaret;
        }
        _inputRevision++;
        _dragAnchor = _anchor;
        BreakGrouping(); _geometryDirty = _ensureCaretVisible = true;
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
        PublishEdit(transition, history: null, publishHistory: false, historyChanged: false,
            wasPlaceholderShown: wasPlaceholderShown);
        return selectionChange;
    }

    internal void SetTextFromOwner(string value, EditTransition transition)
    {
        VerifyOwnerThread();
        ValidateSingleLineText(value);
        if (!ReferenceEquals(_editOwner, transition.Participant) || !ReferenceEquals(transition.Editor, this) ||
            !ReferenceEquals(transition.Participant.Editor, this) || !transition.Participant.IsCurrent)
            throw new InvalidOperationException("The current owner no longer owns this editor.");
        SetTextCore(value, transition);
    }

    private void SetTextCore(string value, EditTransition? transition)
    {
        if (_fixedDigitMask is { } mask)
        {
            if (value.Length == 0) value = mask.Empty;
            if (!mask.IsValidValue(value)) throw new ArgumentException("The assigned text does not match this field's fixed mask.", nameof(value));
        }
        if (string.Equals(_text, value, StringComparison.Ordinal)) return;
        int oldAnchor = _anchor, oldCaret = _caret;
        bool wasPlaceholderShown = IsPlaceholderShown;
        AssignText(value);
        int nextCaret = _fixedDigitMask is null ? value.Length : 0;
        _anchor = _caret = nextCaret;
        _dragAnchor = nextCaret;
        _inputRevision++;
        UndoHistory? history = _history;
        bool historyChanged = history?.ClearSilently() == true;
        BreakGrouping();
        _geometryDirty = _ensureCaretVisible = true;
        _horizontalScroll = 0;
        TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
        PublishEdit(transition, history, publishHistory: true, historyChanged: historyChanged,
            wasPlaceholderShown: wasPlaceholderShown);
        PublishSelectionChanged(selectionChange);
    }

    private void PublishEdit(EditTransition? transition, UndoHistory? history, bool publishHistory,
        bool historyChanged, bool wasPlaceholderShown)
    {
        transition?.Commit();
        bool Current() => transition is null || transition.IsCurrent();
        if (!Current()) return;
        if (publishHistory && historyChanged)
        {
            history!.PublishChanged();
            if (!Current()) return;
        }
        NotifyPlaceholderAwareChange(UiChangeKind.Content, wasPlaceholderShown);
        if (!Current()) return;
        OwnerTextChanged?.Invoke(this, EventArgs.Empty);
        if (!Current()) return;
        OnTextChanged(EventArgs.Empty);
        if (!Current()) return;
        transition?.Complete();
    }

    private void ReplayHistoryForKeyboard(bool undo)
    {
        void Replay()
        {
            if (undo) _history?.UndoForKeyboard();
            else _history?.RedoForKeyboard();
        }
        if (_editOwner is { IsCurrent: true } owner) owner.ReplayHistory(Replay);
        else
        {
            Replay();
            BreakGrouping();
        }
    }

    private void AssignText(string value, int revisionIncrement = 1)
    {
        _text = value;
        _textRevision += revisionIncrement;
        if (revisionIncrement != 0) InvalidateWordClickCandidate();
        _passwordMask = null;
    }

    private string? EffectiveFontFamily => TryGetEffectiveStyle(StyleProperties.FontFamily, out var family) ? family.Value : null;
    private FontWeight EffectiveFontWeight => TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode is WhiteSpaceMode.Normal or WhiteSpaceMode.NoWrap;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextContentMeasurer measure = context.MeasureText
            ?? throw new NotSupportedException("TextBox intrinsic sizing requires a text measurement provider.");
        bool hasCurrentGeometry = context.NeedsFirstBaseline && !NeedsGeometryFor(fontSize,
            EffectiveFontFamily, _isPassword, EffectiveFontWeight) && Geometry.Lines.Count > 0;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        TextContentMetrics metrics = measure("0", EffectiveFontFamily, fontSize, wrap: false, EffectiveFontWeight,
            includeBaseline: context.NeedsFirstBaseline && !hasCurrentGeometry, spacing: spacing with { LineHeight = null });
        bool drawFrame = DrawFrame;
        double inset = drawFrame ? Math.Max(0, TryGetEffectiveStyle(StyleProperties.TextBoxTextInset, out EffectiveStyle<double> effectiveInset)
            ? effectiveInset.Value : FrameworkStyleDefaults.TextBoxTextInsetValue) : 0;
        double frameWidth = drawFrame ? FrameWidth : 0;
        double characterStep = Math.Max(0, metrics.MaxContentWidth + spacing.LetterSpacing);
        double width = metrics.MaxContentWidth + (_sizeInCharacters - 1) * characterStep + inset * 2;
        double visualLineHeight = Math.Max(metrics.LineHeight, spacing.LineHeight ?? 0);
        double height = visualLineHeight + frameWidth * 2;
        if (!double.IsFinite(width) || !double.IsFinite(height))
            throw new NotSupportedException("TextBox intrinsic dimensions exceed the supported logical range.");
        TextBaselineMetrics? baselineMetrics = context.NeedsFirstBaseline
            ? metrics.Baseline is { } naturalBaseline
                ? naturalBaseline with { Centered = naturalBaseline.Centered + (visualLineHeight - metrics.LineHeight) / 2,
                    LineHeight = visualLineHeight }
                : null
            : null;
        if (hasCurrentGeometry)
        {
            TextEditorLineGeometry line = Geometry.Lines[0];
            baselineMetrics = new TextBaselineMetrics(line.Baseline, line.Baseline, Geometry.VisualLineHeight);
        }
        ContentBaseline? firstBaseline = baselineMetrics is { } textBaseline
            ? new ContentBaseline(textBaseline.Centered, textBaseline.LineHeight, ContentBaselineAlignment.TextBox,
                drawFrame ? FrameWidth : 0)
            : null;
        return new ContentMeasurement(width, width, height, FirstBaseline: firstBaseline);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> color) ? color.Value : FrameworkStyleDefaults.Foreground;
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font) ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : GetUnresolvedFrameworkBackground();
        bool drawFrame = DrawFrame;
        RgbColor selectionBackground = TryGetEffectiveStyle(StyleProperties.TextEditorSelectionBackgroundColor,
            out EffectiveStyle<RgbColor> effectiveSelectionBackground)
            ? effectiveSelectionBackground.Value : FrameworkStyleDefaults.TextEditorSelectionBackgroundColorValue;
        RgbColor frameColor = TryGetEffectiveStyle(context.HasFocus ? StyleProperties.TextBoxFocusFrameColor : StyleProperties.TextBoxFrameColor,
            out EffectiveStyle<RgbColor> effectiveFrame) ? effectiveFrame.Value : context.HasFocus
                ? FrameworkStyleDefaults.TextBoxFocusFrameColorValue : FrameworkStyleDefaults.TextBoxFrameColorValue;
        RgbaColor caretColor = TryGetEffectiveStyle(StyleProperties.TextEditorCaretColor, out EffectiveStyle<RgbColor?> effectiveCaret) &&
            effectiveCaret.Value is { } explicitCaret
                ? new RgbaColor(explicitCaret.R, explicitCaret.G, explicitCaret.B, byte.MaxValue) : foreground;
        RgbaColor placeholderColor = TryGetEffectiveStyle(StyleProperties.TextEditorPlaceholderColor, out EffectiveStyle<RgbColor?> effectivePlaceholder) &&
            effectivePlaceholder.Value is { } explicitPlaceholder
                ? new RgbaColor(explicitPlaceholder.R, explicitPlaceholder.G, explicitPlaceholder.B, byte.MaxValue) : foreground;
        RgbColor? selectionColor = TryGetEffectiveStyle(StyleProperties.TextEditorSelectionColor, out EffectiveStyle<RgbColor?> effectiveSelection)
            ? effectiveSelection.Value : FrameworkStyleDefaults.TextEditorSelectionColorValue;
        bool placeholderItalic = TryGetEffectiveStyle(StyleProperties.TextBoxPlaceholderItalic, out EffectiveStyle<bool> effectivePlaceholderItalic) &&
            effectivePlaceholderItalic.Value;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        double textInset = drawFrame ? Math.Max(0, TryGetEffectiveStyle(StyleProperties.TextBoxTextInset, out EffectiveStyle<double> effectiveInset)
            ? effectiveInset.Value : FrameworkStyleDefaults.TextBoxTextInsetValue) : 0;
        string displayedText = DisplayText;
        return new TextBoxDrawing(displayedText, _placeholder, context.HasFocus, foreground, fontSize,
            context.SeparateBlockDecoration ? null : background, selectionBackground, EffectiveFontFamily, EffectiveFontWeight,
            drawFrame, _anchor, _caret, _horizontalScroll, _geometry ?? TextEditorGeometry.Empty, Alignment,
            context.RoundedEditorContour, frameColor, FrameWidth, textInset, caretColor, CaretWidth, placeholderColor,
            selectionColor, context.RoundedEditorTextClip, placeholderItalic, spacing);
    }

    internal override DrawingSurfaceCapture? CaptureDrawingSurface(in LayoutBox layoutBox)
    {
        DrawingSurfaceCapture capture = DrawingStyleCapture.CaptureDrawingSurface(this, layoutBox);
        return capture with { EditorTextClip = DrawingStyleCapture.CaptureEditorTextClip(
            capture.ContentContour, DrawFrame ? FrameWidth : 0) };
    }

    internal override (ControlDrawing Drawing, CapturedBoxDecoration? Decoration, RoundedBoxContour? RoundedClip)
        CaptureDragRepresentation(LogicalBounds bounds, TextContentMeasurer? measureText)
    {
        RoundedBoxContour? roundedClip = DrawingStyleCapture.CaptureEditorDragClip(this, bounds);
        RoundedBoxContour? textClip = DrawingStyleCapture.CaptureEditorTextClip(roundedClip, DrawFrame ? FrameWidth : 0);
        var context = new ControlDrawingCaptureContext(MeasureText: measureText,
            RoundedEditorContour: roundedClip, RoundedEditorTextClip: textClip);
        return (CaptureDrawing(context), DrawingStyleCapture.CaptureBoxDecoration(this), roundedClip);
    }

    internal void Append(string text) => InputCommittedText(text);

    internal void FocusChanged() => BreakGrouping();
    internal override void NotifyFocusChanged() => FocusChanged();

    internal override void OnDetaching() { ClearPointerGestureState(); BreakGrouping(); }

    internal override void ReleaseOwnedResources()
    {
        try
        {
            ClearPointerGestureState();
            _passwordMask = null;
            _editOwner = null;
            OwnerTextChanged = null;
            _history?.Clear(); _history = null;
        }
        finally
        {
            _textChanged = null;
            _selectionChanged = null;
            _operationFailed = null;
            _submitted = null;
        }
    }

    private int HitPosition(double x) => _geometry is null || _geometry.Lines.Count == 0 ? 0 : _geometry.HitTest(0, x);
    private void Move(int direction, bool shift)
    {
        if (!shift && _anchor != _caret) _caret = direction < 0 ? Math.Min(_anchor, _caret) : Math.Max(_anchor, _caret);
        else _caret = direction < 0 ? TextBoundary.PreviousBoundary(_text, _caret) : TextBoundary.NextBoundary(_text, _caret);
        if (!shift) _anchor = _caret;
        _dragAnchor = _anchor;
        _inputRevision++;
        BreakGrouping(); _ensureCaretVisible = true;
    }
    private void MoveWord(int direction, bool shift)
    {
        int target = !shift && _anchor != _caret
            ? (direction < 0 ? Math.Min(_anchor, _caret) : Math.Max(_anchor, _caret))
            : TextBoundary.WordBoundary(_text, _caret, direction);
        MoveTo(target, shift);
    }
    private void MoveSelection(Action move, bool publishSelection = true)
    {
        int oldAnchor = _anchor, oldCaret = _caret;
        move();
        if (publishSelection) PublishSelectionChanged(CaptureSelectionChanged(oldAnchor, oldCaret));
    }
    private void MoveTo(int position, bool shift) { _caret = position; if (!shift) _anchor = position; _dragAnchor = _anchor; _inputRevision++; BreakGrouping(); _ensureCaretVisible = true; }
    private void Delete(bool backward)
    {
        (int start, int end) = TextBoundary.DeleteRange(_text, _anchor, _caret, backward, byWord: false);
        if (start != end) ReplaceRange(start, end, string.Empty, backward ? EditKind.Backspace : EditKind.Delete);
    }
    private void DeleteWord(bool backward)
    {
        (int start, int end) = TextBoundary.DeleteRange(_text, _anchor, _caret, backward, byWord: true);
        if (start != end) ReplaceRange(start, end, string.Empty, EditKind.Atomic);
    }
    private bool Replace(string inserted, EditKind kind) => ReplaceRange(Math.Min(_anchor, _caret), Math.Max(_anchor, _caret), inserted, kind);
    private bool ReplaceRange(int start, int end, string inserted, EditKind kind, bool applicationEdit = false, bool preflightHistory = false)
    {
        VerifyOwnerThread();
        int oldAnchor = _anchor, oldCaret = _caret;
        if (!applicationEdit && _isReadOnly) return false;
        ValidateSingleLineText(inserted);
        int? maskedCaret = null;
        if (_fixedDigitMask is { } mask)
        {
            if (!mask.TryReplace(_text, start, end, inserted, _caret, kind, _anchor != _caret,
                    out string masked, out int maskedCaretPosition)) return false;
            int prefix = 0;
            while (prefix < _text.Length && prefix < masked.Length && _text[prefix] == masked[prefix]) prefix++;
            int suffix = 0;
            while (suffix < _text.Length - prefix && suffix < masked.Length - prefix &&
                _text[_text.Length - 1 - suffix] == masked[masked.Length - 1 - suffix]) suffix++;
            start = prefix;
            end = _text.Length - suffix;
            inserted = masked[prefix..(masked.Length - suffix)];
            maskedCaret = maskedCaretPosition;
        }
        string removed = _text[start..end];
        if (_anchor != _caret) kind = EditKind.Atomic;
        if (removed.Length == 0 && inserted.Length == 0 && !applicationEdit && maskedCaret is null) return false;
        if (!applicationEdit && _maxLength is int maxLength)
        {
            int ceiling = Math.Max(maxLength, _text.Length);
            int capacity = Math.Max(0, ceiling - (_text.Length - removed.Length));
            int accepted = 0;
            foreach (var element in TextElements(inserted)) { if (accepted + element.Length > capacity) break; accepted += element.Length; }
            if (accepted == 0 && inserted.Length != 0) return false;
            inserted = inserted[..accepted];
        }
        if (string.Equals(removed, inserted, StringComparison.Ordinal))
        {
            _anchor = _caret = TextBoundary.SnapBoundary(_text, maskedCaret ?? start + inserted.Length); _inputRevision++; BreakGrouping(); _ensureCaretVisible = true;
            _dragAnchor = _anchor;
            TextSelectionChangedEventArgs? selectionChange = CaptureSelectionChanged(oldAnchor, oldCaret);
            NotifyChanged(UiChangeKind.Paint);
            PublishSelectionChanged(selectionChange);
            return false;
        }
        bool canGroup = !applicationEdit && CanGroup(kind, start, end);
        UndoHistory? admittedHistory = null;
        if (applicationEdit || preflightHistory)
        {
            admittedHistory = _history ?? new UndoHistory(this);
            if (!admittedHistory.CanAccept(removed, inserted))
            { Fail("This edit is too large to retain in the text history."); return false; }
        }
        bool wasPlaceholderShown = IsPlaceholderShown;
        string next = _text.Remove(start, end - start).Insert(start, inserted);
        EditTransition? transition = _editOwner?.Reserve(next);
        int beforeAnchor = _anchor, beforeCaret = _caret;
        int nextCaret = TextBoundary.SnapBoundary(next, maskedCaret ?? start + inserted.Length);
        var delta = new TextEditDelta(start, removed, inserted, beforeAnchor, beforeCaret, nextCaret, nextCaret);
        UndoHistory history = _history ??= admittedHistory ?? new UndoHistory(this);
        history.RecordSilently(this, delta, canGroup);
        AssignText(next);
        _anchor = _caret = nextCaret; _dragAnchor = nextCaret; _inputRevision++; _geometryDirty = _ensureCaretVisible = true;
        _lastEdit = kind; _lastEditAt = Environment.TickCount64; _groupCaret = _caret;
        TextSelectionChangedEventArgs? changedSelection = CaptureSelectionChanged(oldAnchor, oldCaret);
        PublishEdit(transition, history, publishHistory: true, historyChanged: true, wasPlaceholderShown);
        PublishSelectionChanged(changedSelection);
        return true;
    }

    private void Clipboard(Action<string>? write, bool cut, Func<bool>? stillCurrent)
    {
        if (_isPassword || _anchor == _caret) return;
        if (write is null) { Fail("Clipboard access is not available in this window."); return; }
        int a = _anchor, c = _caret; string text = _text; long attachment = AttachmentVersion, inputRevision = _inputRevision;
        string selected = text[Math.Min(a,c)..Math.Max(a,c)];
        if (cut)
        {
            UndoHistory history = _history ?? new UndoHistory(this);
            if (!history.CanAccept(selected, string.Empty))
            { Fail("This edit is too large to retain in the text history."); return; }
        }
        try { write(selected); } catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
        bool Current() => !IsDisposed && AttachmentVersion == attachment && _text == text && _anchor == a && _caret == c &&
            _inputRevision == inputRevision && IsAttached;
        if (cut && Current() && (stillCurrent?.Invoke() ?? true) && Current())
            ReplaceRange(Math.Min(a,c), Math.Max(a,c), string.Empty, EditKind.Atomic);
    }

    private void Paste(Func<string?>? read, Func<bool>? stillCurrent)
    {
        if (read is null) { Fail("Clipboard access is not available in this window."); return; }
        int a = _anchor, c = _caret; string text = _text; long attachment = AttachmentVersion, inputRevision = _inputRevision;
        string? value;
        try { value = read(); } catch (Exception error) { Fail($"Clipboard operation failed: {error.Message}"); return; }
        bool Current() => !IsDisposed && IsAttached && AttachmentVersion == attachment && _text == text && _anchor == a && _caret == c &&
            _inputRevision == inputRevision;
        if (value is null || value.Length == 0 || !Current() || !(stillCurrent?.Invoke() ?? true) || !Current()) return;
        value = value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
        try { ValidateSingleLineText(value); } catch (ArgumentException error) { Fail(error.Message); return; }
        if (value.Length != 0) Replace(value, EditKind.Atomic);
    }

    private bool CanGroup(EditKind kind, int start, int end) => kind != EditKind.Atomic && _anchor == _caret &&
        Environment.TickCount64 - _lastEditAt <= 1000 && _lastEdit == kind && _groupCaret == (kind == EditKind.Backspace ? end : start);
    private long _lastEditAt; private int _groupCaret; private EditKind _lastEdit;
    private void BreakGrouping() { _lastEdit = EditKind.None; _lastEditAt = 0; }
    private void Fail(string message) => OnOperationFailed(new TextBoxOperationFailedEventArgs(message));
    private static IEnumerable<string> TextElements(string value)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(value);
        while (e.MoveNext()) yield return e.GetTextElement();
    }
    internal enum EditKind { None, Atomic, Typing, Backspace, Delete }

    private bool IsPlaceholderShown => _text.Length == 0 && _placeholder.Length != 0;

    private void NotifyPlaceholderAwareChange(UiChangeKind kind, bool wasPlaceholderShown)
    {
        if (wasPlaceholderShown != IsPlaceholderShown) kind |= UiChangeKind.Style;
        NotifyChanged(kind);
    }

    /// <summary>Checks whether text is well-formed single-line UTF-16 accepted by a <see cref="TextBox"/>.</summary>
    /// <remarks>This checks text shape only. It does not apply a particular control's <see cref="MaxLength"/> or fixed mask. Empty text is valid.</remarks>
    /// <param name="value">The text to check.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains malformed UTF-16, a control character or a Unicode line separator.</exception>
    public static void ValidateSingleLineText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c))
            {
                bool hasFollowingCodeUnit = i + 1 < value.Length;
                if (!hasFollowingCodeUnit || !char.IsLowSurrogate(value[i + 1]))
                    throw new ArgumentException("Text must contain well-formed UTF-16.", nameof(value));

                i++;
                continue;
            }

            if (char.IsLowSurrogate(c))
                throw new ArgumentException("Text must contain well-formed UTF-16.", nameof(value));

            if (char.IsControl(c) || c is '\u2028' or '\u2029')
                throw new ArgumentException("TextBox does not accept control characters or Unicode line separators.", nameof(value));
        }
    }
}

/// <summary>Provides the detail for a failed <see cref="TextBox"/> text or clipboard operation.</summary>
/// <param name="message">The failure detail.</param>
public sealed class TextBoxOperationFailedEventArgs(string message) : EventArgs
{
    /// <summary>Gets the failure detail.</summary>
    public string Message { get; } = message ?? throw new ArgumentNullException(nameof(message));
}

internal sealed record TextBoxDrawing(string Text, string Placeholder, bool HasFocus, RgbaColor Foreground, double FontSize, RgbaColor? BackgroundColor,
    RgbColor SelectionBackgroundColor, string? FontFamily = null, FontWeight FontWeight = default, bool DrawFrame = true, int Anchor = 0, int Caret = 0, double ScrollX = 0, TextEditorGeometry? Geometry = null,
    TextAlignment Alignment = TextAlignment.Left, RoundedBoxContour? RoundedFrameContour = null,
    RgbColor? FrameColor = null, double FrameWidth = 0, double TextInset = 0, RgbaColor? CaretColor = null,
    double CaretWidth = 0, RgbaColor? PlaceholderColor = null, RgbColor? SelectionForegroundColor = null,
    RoundedBoxContour? RoundedContentClip = null, bool PlaceholderItalic = false, TextSpacing Spacing = default) : ControlDrawing
{
    internal TextBoxDrawing(string Text, string Placeholder, bool HasFocus, RgbaColor Foreground, double FontSize, RgbaColor? BackgroundColor)
        : this(Text, Placeholder, HasFocus, Foreground, FontSize, BackgroundColor,
            FrameworkStyleDefaults.TextEditorSelectionBackgroundColorValue,
            FrameColor: HasFocus ? FrameworkStyleDefaults.TextBoxFocusFrameColorValue : FrameworkStyleDefaults.TextBoxFrameColorValue,
            FrameWidth: FrameworkStyleDefaults.TextBoxFrameWidthValue,
            TextInset: FrameworkStyleDefaults.TextBoxTextInsetValue,
            CaretColor: Foreground,
            CaretWidth: FrameworkStyleDefaults.TextEditorCaretWidthValue,
            PlaceholderColor: Foreground) { }

    internal static double GetTextOriginOffset(double textWidth, double contentWidth, TextAlignment alignment) =>
        GetTextOriginOffset(textWidth, contentWidth, alignment, FrameworkStyleDefaults.TextEditorCaretWidthValue);

    internal static double GetTextOriginOffset(double textWidth, double contentWidth, TextAlignment alignment, double caretWidth)
    {
        if (textWidth > contentWidth) return 0;
        double spare = Math.Max(0, contentWidth - textWidth - Math.Min(caretWidth, contentWidth));
        return alignment switch
        {
            TextAlignment.Center => spare / 2,
            TextAlignment.Right => spare,
            _ => 0
        };
    }

    internal LogicalBounds GetTextContentBounds(double width, double height)
    {
        double edge = DrawFrame ? Math.Min(FrameWidth, Math.Min(width, height)) : 0;
        double inset = DrawFrame ? Math.Min(TextInset, width / 2) : 0;
        double availableHeight = Math.Max(0, height - 2 * edge);
        if (Geometry is { Lines.Count: 1 } geometry)
        {
            double lineHeight = Math.Min(availableHeight, geometry.VisualLineHeight);
            return new LogicalBounds(inset, GetSingleLineContentTop(height, edge, geometry.VisualLineHeight),
                Math.Max(0, width - 2 * inset), lineHeight);
        }
        return new LogicalBounds(inset, edge, Math.Max(0, width - 2 * inset), availableHeight);
    }

    internal static double GetSingleLineContentTop(double height, double edge, double lineHeight)
        => ContentBaseline.TextBoxTop(height, edge, lineHeight);

    internal double GetTextOriginOffset(double contentWidth) =>
        GetTextOriginOffset(Geometry?.ContentWidth ?? 0, contentWidth, Alignment, CaretWidth);

    internal bool TryGetCaretInk(double width, double height, double caretX, double deviceScale,
        out LogicalBounds ink)
    {
        ink = default;
        if (!double.IsFinite(caretX) || !double.IsFinite(deviceScale) || deviceScale <= 0 ||
            CaretWidth <= 0 || Geometry is not { } geometry)
            return false;
        LogicalBounds content = GetTextContentBounds(width, height);
        double textOffset = GetTextOriginOffset(content.Width);
        double caretWidth = Math.Min(AlignedCaretWidth(CaretWidth, deviceScale), content.Width);
        double localX = Math.Clamp(caretX - (ScrollX - textOffset), 0, Math.Max(0, content.Width - caretWidth));
        ink = new LogicalBounds(content.X + localX, content.Y, caretWidth, Math.Min(geometry.VisualLineHeight, content.Height));
        return ink.Width > 0 && ink.Height > 0;
    }

    internal bool TryCaptureCaretDamageState(TextBox owner, CapturedControl captured, long visualSerial,
        CaretDamageCandidate? candidate, out TextBoxCaretDamageState state)
    {
        state = default;
        if (captured.Transform is { } transform && !transform.IsIdentity) return false;
        if (owner.IsDisposed || !owner.IsAttached || !ReferenceEquals(captured.Origin, owner) ||
            !ReferenceEquals(captured.Drawing, this) ||
            !HasFocus || Text.Length == 0 || Anchor != Caret || Geometry is not { Lines.Count: 1 } geometry ||
            !geometry.TryLocate(Caret, out int caretLine, out double caretX, out _, out _) ||
            caretLine != 0 || !double.IsFinite(caretX))
            return false;

        long attachmentVersion = owner.AttachmentVersion;
        long inputRevision = owner.InputRevision;
        long textRevision = owner.TextRevision;
        if (candidate is { } requested &&
            (requested.VisualSerial != visualSerial || !ReferenceEquals(requested.Control, owner) ||
             requested.AttachmentVersion != attachmentVersion || requested.NewCaret != Caret ||
             requested.OldCaret == requested.NewCaret || !requested.Owner.IsCurrentCaretDamageCandidate(requested)))
            return false;

        var capturedState = new TextBoxCaretDamageState(owner, attachmentVersion, inputRevision, textRevision,
            visualSerial, candidate, this, captured.Bounds, captured.ContentBounds, captured.Clip,
            captured.RoundedClip, captured.Decoration, captured.ForceDrawWhenOffscreen, caretX);
        if (!owner.IsCurrentCaretDamageOwner(capturedState)) return false;
        state = capturedState;
        return true;
    }

    internal bool HasSameNonCaretAppearance(TextBoxDrawing other) =>
        Text == other.Text && Placeholder == other.Placeholder && HasFocus == other.HasFocus &&
        Foreground == other.Foreground && FontSize == other.FontSize && BackgroundColor == other.BackgroundColor &&
        SelectionBackgroundColor == other.SelectionBackgroundColor && FontFamily == other.FontFamily &&
        FontWeight == other.FontWeight && DrawFrame == other.DrawFrame && ScrollX == other.ScrollX &&
        ReferenceEquals(Geometry, other.Geometry) && Alignment == other.Alignment &&
        RoundedFrameContour == other.RoundedFrameContour && FrameColor == other.FrameColor &&
        FrameWidth == other.FrameWidth && TextInset == other.TextInset && CaretColor == other.CaretColor &&
        CaretWidth == other.CaretWidth && PlaceholderColor == other.PlaceholderColor &&
        SelectionForegroundColor == other.SelectionForegroundColor && RoundedContentClip == other.RoundedContentClip &&
        PlaceholderItalic == other.PlaceholderItalic && Spacing == other.Spacing;

    internal static double AlignedCaretWidth(double width, double deviceScale)
    {
        int pixels = AlignedCaretPixels(width, deviceScale);
        return pixels == 0 ? 0 : pixels / deviceScale;
    }

    internal static int AlignedCaretPixels(double width, double deviceScale)
    {
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(deviceScale) || deviceScale <= 0) return 0;
        double pixels = Math.Round(width * deviceScale, MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(pixels, 1, int.MaxValue);
    }

    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (BackgroundColor is { } background) context.FillRectangle(new LogicalBounds(0, 0, width, height), background);
        RgbColor border = FrameColor ?? (HasFocus ? FrameworkStyleDefaults.TextBoxFocusFrameColorValue : FrameworkStyleDefaults.TextBoxFrameColorValue);
        double edge = DrawFrame ? Math.Min(FrameWidth, Math.Min(width, height)) : 0;
        if (edge > 0 && RoundedFrameContour is { } roundedFrame)
        {
            RgbaColor rgbaBorder = ControlDrawing.ToOpaque(border);
            RoundedBoxPainter.DrawEditorFrame(context, roundedFrame, edge, rgbaBorder, rgbaBorder, rgbaBorder, rgbaBorder);
        }
        else if (edge > 0)
        {
            context.FillRectangle(new LogicalBounds(0, 0, width, edge), border);
            if (height > edge) context.FillRectangle(new LogicalBounds(0, height - edge, width, edge), border);
            if (width > edge && height > 2 * edge)
            {
                context.FillRectangle(new LogicalBounds(0, edge, edge, height - 2 * edge), border);
                context.FillRectangle(new LogicalBounds(width - edge, edge, edge, height - 2 * edge), border);
            }
        }

        LogicalBounds contentBounds = GetTextContentBounds(width, height);
        using IDisposable? textClip = RoundedContentClip is { } rounded ? context.BeginRoundedClip(rounded) : null;
        if (Text.Length == 0 && Placeholder.Length != 0)
        {
            if (PlaceholderItalic)
                context.DrawItalicText(Placeholder, FontFamily, FontSize, PlaceholderColor ?? Foreground, contentBounds,
                    alignment: Alignment, fontWeight: FontWeight, verticalCenter: true, spacing: Spacing);
            else
                context.DrawText(Placeholder, FontFamily, FontSize, PlaceholderColor ?? Foreground, contentBounds,
                    alignment: Alignment, fontWeight: FontWeight, verticalCenter: true, spacing: Spacing);
        }
        double offset = GetTextOriginOffset(contentBounds.Width);
        if (Geometry is { } geometry) context.DrawTextEditor(geometry, Text, Anchor, Caret, ScrollX - offset, 0, Foreground,
            SelectionBackgroundColor, contentBounds, HasFocus, highlightingSnapshot: null, caretVisualLine: -1,
            selectedForeground: SelectionForegroundColor,
            caretColour: CaretColor ?? Foreground, caretWidth: CaretWidth);
        else context.DrawEditableTextLine(Text, FontSize, Foreground, contentBounds, HasFocus, FontFamily, FontWeight,
            CaretColor ?? Foreground, CaretWidth, Spacing);
    }
}

internal readonly record struct TextBoxCaretDamageState(TextBox Owner, long AttachmentVersion, long InputRevision,
    long TextRevision, long VisualSerial, CaretDamageCandidate? Candidate, TextBoxDrawing Drawing,
    LogicalBounds Bounds, LogicalBounds ContentBounds, LogicalBounds Clip, RoundedBoxContour? RoundedClip,
    CapturedBoxDecoration? Decoration, bool ForceDrawWhenOffscreen, double CaretX)
{
    internal bool IsCurrent => Owner.IsCurrentCaretDamageOwner(this) &&
        (Candidate is not { } candidate || candidate.Owner.IsCurrentCaretDamageCandidate(candidate));

    internal bool HasSameNonCaretAppearance(TextBoxCaretDamageState other) =>
        ReferenceEquals(Owner, other.Owner) && AttachmentVersion == other.AttachmentVersion &&
        TextRevision == other.TextRevision && Drawing.HasSameNonCaretAppearance(other.Drawing) &&
        Bounds == other.Bounds && ContentBounds == other.ContentBounds && Clip == other.Clip &&
        RoundedClip == other.RoundedClip && Decoration == other.Decoration &&
        ForceDrawWhenOffscreen == other.ForceDrawWhenOffscreen &&
        (Candidate is not { } oldCandidate || other.Candidate is not { } newCandidate ||
            ReferenceEquals(oldCandidate.Owner, newCandidate.Owner));

    internal bool TryGetDamage(TextBoxCaretDamageState next, double deviceScale, out LogicalBounds damage)
    {
        damage = default;
        if (!next.IsCurrent || !HasSameNonCaretAppearance(next) || next.Candidate is not { } candidate ||
            next.VisualSerial != unchecked(VisualSerial + 1) || candidate.VisualSerial != next.VisualSerial ||
            !ReferenceEquals(candidate.Control, next.Owner) || candidate.AttachmentVersion != next.AttachmentVersion ||
            candidate.OldCaret != Drawing.Caret || candidate.NewCaret != next.Drawing.Caret ||
            Drawing.Caret == next.Drawing.Caret ||
            !Drawing.TryGetCaretInk(ContentBounds.Width, ContentBounds.Height, CaretX, deviceScale, out LogicalBounds oldCaret) ||
            !next.Drawing.TryGetCaretInk(next.ContentBounds.Width, next.ContentBounds.Height, next.CaretX, deviceScale, out LogicalBounds newCaret))
            return false;

        double left = Math.Min(Bounds.X + ContentBounds.X + oldCaret.X,
            next.Bounds.X + next.ContentBounds.X + newCaret.X);
        double top = Math.Min(Bounds.Y + ContentBounds.Y + oldCaret.Y,
            next.Bounds.Y + next.ContentBounds.Y + newCaret.Y);
        double right = Math.Max(Bounds.X + ContentBounds.X + oldCaret.Right,
            next.Bounds.X + next.ContentBounds.X + newCaret.Right);
        double bottom = Math.Max(Bounds.Y + ContentBounds.Y + oldCaret.Bottom,
            next.Bounds.Y + next.ContentBounds.Y + newCaret.Bottom);
        LogicalBounds union = new LogicalBounds(left, top, right - left, bottom - top)
            .Intersect(new LogicalBounds(next.Bounds.X + next.ContentBounds.X, next.Bounds.Y + next.ContentBounds.Y,
                next.ContentBounds.Width, next.ContentBounds.Height)).Intersect(next.Clip);
        if (!double.IsFinite(union.X) || union.Width <= 0 || union.Height <= 0) return false;
        damage = union;
        return true;
    }
}
