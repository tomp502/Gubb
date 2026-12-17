using System.Collections.ObjectModel;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A single-selection control for stepping through a snapshot of strings.</summary>
/// <remarks>The owned child controls are implementation details; application code should not mutate them through <see cref="Gubb.Ui.UiNode.Children"/>. <see cref="SelectionChanged"/> is raised when the selected index or its ordinal item text changes. Replacing the list with the same selected index and text does not raise it; the displayed text is updated before an event.</remarks>
public class DomainUpDown : UiElement
{
    internal override string TestingControlKind => "DomainUpDown";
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
            StepperPartConfiguration.AddButtonStyles(contribution, spinner.SemanticName == "Previous"
                ? FrameworkStyleDefaults.StepperPreviousArtwork : FrameworkStyleDefaults.StepperNextArtwork);
        return false;
    }

    internal override bool AllowsDescendantTextPointerAutoScroll(Control part) =>
        part is not TextBox textBox || textBox.IsDisposed || !ReferenceEquals(textBox.Parent, this) || !OwnsPart(textBox);
    internal readonly record struct SpinnerAdmission(DomainUpDown Owner, Button Spinner, long Revision);
    private readonly record struct DomainKeyAdmission(TextBox Editor, long OwnerAttachment,
        long EditorAttachment, long Revision);

    internal sealed class SpinnerPress(DomainUpDown owner, Button spinner, long ownerAttachment,
        long spinnerAttachment, long revision, long focusRevision, long interactionGeneration)
    {
        internal DomainUpDown Owner { get; } = owner;
        internal Button Spinner { get; } = spinner;
        internal long OwnerAttachment { get; } = ownerAttachment;
        internal long SpinnerAttachment { get; } = spinnerAttachment;
        internal long Revision { get; } = revision;
        internal long FocusRevision { get; } = focusRevision;
        internal long InteractionGeneration { get; } = interactionGeneration;
        internal bool Retired { get; set; }
    }

    private readonly TextBox _editor;
    private readonly Button _previousButton;
    private readonly Button _nextButton;
    private ReadOnlyCollection<string> _items;
    private int _selectedIndex;
    private long _revision;
    private bool _partsReleased;
    private SpinnerPress? _activeSpinnerPress;
    private SpinnerPress? _retiredSpinnerPress;
    private EventHandler<DomainUpDownSelectionChangedEventArgs>? _selectionChanged;

    /// <summary>Creates a control from a copied item sequence and optional selected index.</summary>
    /// <param name="items">The non-null sequence of single-line, non-null items to copy.</param>
    /// <param name="selectedIndex">The initial index, or -1 for no selection.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence contains a null item or an item is not valid single-line text.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="selectedIndex"/> is outside -1 through the last item index.</exception>
    /// <exception cref="InvalidOperationException">The sequence changes this control while it is being enumerated.</exception>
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
        _previousButton.CollectionOwner = this;
        _nextButton.CollectionOwner = this;
        AddChild(_editor);
        AddChild(_previousButton);
        AddChild(_nextButton);
        _previousButton.OwnerClick += OnPrevious;
        _nextButton.OwnerClick += OnNext;
        RegisterBeforeDisposeCallback(ReleaseParts);
        _editor.Text = SelectedText ?? string.Empty;
    }

    /// <summary>Gets the read-only snapshot of items currently used by the control.</summary>
    public IReadOnlyList<string> Items { get { VerifyPublicAccess(); return _items; } }
    /// <summary>Gets or selects the item index; -1 means there is no selection. Changing the index raises <see cref="SelectionChanged"/>, even when the old and new items have equal text.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside -1 through the last item index.</exception>
    public int SelectedIndex
    {
        get { VerifyPublicAccess(); return _selectedIndex; }
        set => SetSelectedIndex(value, out _, out _);
    }
    /// <summary>Gets the selected item, or <see langword="null"/> when <see cref="SelectedIndex"/> is -1. Equal text at different indices can still represent a selection change.</summary>
    public string? SelectedItem { get { VerifyPublicAccess(); return SelectedText; } }

    /// <summary>Occurs when the selected index or its ordinal item text changes. Equal text at different indices can raise the event with identical old and new item values.</summary>
    public event EventHandler<DomainUpDownSelectionChangedEventArgs> SelectionChanged
    {
        add { VerifyPublicAccess(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectionChanged"/> after the selected index or ordinal item text changes.</summary>
    /// <param name="args">The old and new item snapshots and indices.</param>
    protected virtual void OnSelectionChanged(DomainUpDownSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    /// <summary>Copies a new item sequence and selects its requested index. It does not raise <see cref="SelectionChanged"/> when the selected index and ordinal item text remain the same.</summary>
    /// <param name="items">The non-null sequence of single-line, non-null items to copy.</param>
    /// <param name="selectedIndex">The selected index in the new sequence, or -1 for no selection.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence contains a null item or an item is not valid single-line text.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="selectedIndex"/> is outside -1 through the last item index.</exception>
    /// <exception cref="InvalidOperationException">The control changes or moves while the sequence is being enumerated.</exception>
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
    internal override UiElement? ResolvePublicHitOwner(Control hit) =>
        hit is Button button && ReferenceEquals(button.Parent, this) && IsSpinner(button) ? this : null;
    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if (part is Control control && ReferenceEquals(control.Parent, this) && OwnsPart(control))
        {
            enabled = IsEnabled && !IsDisposed;
            return true;
        }
        enabled = false;
        return false;
    }
    internal TextBox Editor => _editor;
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (dependent is Control control && ReferenceEquals(control.Parent, this) && OwnsPart(control))
        {
            add(this);
            add(_editor);
        }
    }
    internal bool PartsAlive => !_partsReleased && !_editor.IsDisposed && !_previousButton.IsDisposed && !_nextButton.IsDisposed;

    internal override bool OwnsInputPart(Control part) => !IsDisposed && !_partsReleased && PartsAlive &&
        !part.IsDisposed && ReferenceEquals(part.Parent, this) && OwnsPart(part) &&
        (part is not Button button || ReferenceEquals(button.CollectionOwner, this));
    private DomainKeyAdmission? CaptureDomainKeyAdmission(Control editor) =>
        ReferenceEquals(editor, _editor) && OwnsInputPart(_editor)
            ? new DomainKeyAdmission(_editor, AttachmentVersion, _editor.AttachmentVersion, _revision)
            : null;
    private bool IsCurrentDomainKeyAdmission(DomainKeyAdmission admission) =>
        ReferenceEquals(admission.Editor, _editor) && !IsDisposed && !_partsReleased && PartsAlive &&
        AttachmentVersion == admission.OwnerAttachment && _editor.AttachmentVersion == admission.EditorAttachment &&
        ReferenceEquals(_editor.Parent, this) && OwnsInputPart(_editor) && _revision == admission.Revision;
    private bool IsCurrentDomainKeyCompletion(DomainKeyAdmission admission, long revision, long editorRevision) =>
        ReferenceEquals(admission.Editor, _editor) && !IsDisposed && !_partsReleased && PartsAlive &&
        AttachmentVersion == admission.OwnerAttachment && _editor.AttachmentVersion == admission.EditorAttachment &&
        ReferenceEquals(_editor.Parent, this) && OwnsInputPart(_editor) && _revision == revision &&
        _editor.TryGetTextInputRevision(out long currentEditorRevision) && currentEditorRevision == editorRevision;
    internal override bool BlocksPrivateTextRepeat(Control part) =>
        !part.IsDisposed && ReferenceEquals(part.Parent, this) && OwnsPart(part);
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = IsEnabled && !IsDisposed && PartsAlive && OwnsPart(part) && root.IsInRootForOwner(this);
        return true;
    }
    internal override UiElement? ResolveOwnedButtonInputFocusTarget(Button button) =>
        OwnsInputPart(button) && IsSpinner(button) ? _editor : button;
    internal override OwnedButtonStartAdmission CaptureOwnedButtonStartAdmission(Button button,
        OwnedButtonPressStart admission) => OwnedButtonStartAdmission.Accept(
            admission.Pointer ? CaptureSpinnerAdmission(button) : null);
    internal override bool IsOwnedButtonStartStateCurrent(Button button, object admission) =>
        admission is SpinnerAdmission captured && ReferenceEquals(captured.Spinner, button) && IsCurrentSpinnerAdmission(captured);
    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (!start.Pointer || start.Admission is not SpinnerAdmission admission || !ReferenceEquals(admission.Spinner, button) ||
            !IsCurrentSpinnerAdmission(admission) || !BeginSpinnerPress(admission, start.FocusRevision, start.InteractionGeneration)) return null;
        return _activeSpinnerPress;
    }

    internal override object? CaptureOwnedButtonReleaseState(Button button, long identity, object receipt) =>
        receipt is SpinnerPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Spinner, button) &&
        (ReferenceEquals(_activeSpinnerPress, press) || ReferenceEquals(_retiredSpinnerPress, press)) ? press : null;

    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is SpinnerPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Spinner, button) &&
        ReferenceEquals(_activeSpinnerPress, press) && IsCurrentSpinnerPress(press, button);

    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is SpinnerPress press && press.InteractionGeneration == identity && ReferenceEquals(press.Spinner, button)) RetireSpinnerPress(press);
    }

    internal override void CompleteOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object releaseSnapshot, object? releaseEligibility, bool activate, Func<bool> activationCurrent,
        ControlCoordinator.InputOwner owner, long attachment, long focusRevision, long retiredInput,
        long retiredInteraction, ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY, bool checkMarkerReleased)
    {
        if (releaseSnapshot is not SpinnerPress press || press.InteractionGeneration != identity || !ReferenceEquals(press.Spinner, button) ||
            !ReferenceEquals(_activeSpinnerPress, press) && !ReferenceEquals(_retiredSpinnerPress, press)) return;
        bool dispatch = ReferenceEquals(_activeSpinnerPress, press) && activate && !press.Retired &&
            IsCurrentSpinnerPress(press, button) && activationCurrent() && releaseX is double x && releaseY is double y &&
            root.IsOwnedButtonReleaseHitCurrent(button, x, y, owner, attachment, retiredInteraction, retiredInput,
                focusRevision, disableStamp) && IsCurrentSpinnerPress(press, button) && activationCurrent();
        RetireSpinnerPress(press);
        if (dispatch) button.DispatchClick();
    }

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        root.VerifyOwnerThreadForOwner();
        if (!ReferenceEquals(focusedPart, _editor) || !OwnsInputPart(_editor)) return false;
        NumericKey? action = key == EditorKey.Up ? NumericKey.Up : key == EditorKey.Down ? NumericKey.Down : null;
        if (action is not NumericKey value || shift || control || alt || super ||
            CaptureDomainKeyAdmission(_editor) is not { } admission ||
            !_editor.TryGetTextInputRevision(out long originalEditorRevision)) return false;

        ControlCoordinator.FocusedKeyStamp rootStamp =
            root.CaptureFocusedKeyStampForOwner(_editor, captureDisable: true);
        if (!IsCurrentDomainKeyAdmission(admission) ||
            !_editor.TryGetTextInputRevision(out long currentEditorRevision) || currentEditorRevision != originalEditorRevision ||
            !root.IsOwnedEditorKeyStampCurrentForOwner(rootStamp, this, admission.OwnerAttachment)) return false;

        root.EnsureCurrentForOwner();
        if (!IsCurrentDomainKeyAdmission(admission) ||
            !_editor.TryGetTextInputRevision(out currentEditorRevision) || currentEditorRevision != originalEditorRevision ||
            !root.IsOwnedEditorKeyStampCurrentForOwner(rootStamp, this, admission.OwnerAttachment)) return true;
        if (!root.TryReserveOwnedEditorKeyInputForOwner(rootStamp, this, admission.OwnerAttachment,
                out var reservedStamp)) return true;

        bool handled = HandleDomainKey(value, out long completionRevision, out long completionEditorRevision);
        if (handled && IsCurrentDomainKeyCompletion(admission, completionRevision, completionEditorRevision) &&
            root.IsOwnedEditorKeyStampCurrentForOwner(reservedStamp, this, admission.OwnerAttachment))
            root.MarkOwnedEditorKeyChanged();
        return true;
    }

    internal SpinnerAdmission? CaptureSpinnerAdmission(Button spinner) =>
        OwnsInputPart(spinner) && IsSpinner(spinner) ? new SpinnerAdmission(this, spinner, _revision) : null;
    internal bool IsCurrentSpinnerAdmission(SpinnerAdmission admission) =>
        ReferenceEquals(admission.Owner, this) && !IsDisposed && !_partsReleased && PartsAlive &&
        _revision == admission.Revision && !admission.Spinner.IsDisposed && IsSpinner(admission.Spinner) &&
        ReferenceEquals(admission.Spinner.Parent, this);

    internal bool BeginSpinnerPress(SpinnerAdmission admission, long focusRevision, long interactionGeneration)
    {
        if (!ReferenceEquals(admission.Owner, this) || !OwnsInputPart(admission.Spinner) || !IsSpinner(admission.Spinner)) return false;
        if (_activeSpinnerPress is { } previous) RetireSpinnerPress(previous);
        _retiredSpinnerPress = null;
        _activeSpinnerPress = new(this, admission.Spinner, AttachmentVersion, admission.Spinner.AttachmentVersion,
            admission.Revision, focusRevision, interactionGeneration);
        return true;
    }
    internal bool IsCurrentSpinnerPress(SpinnerPress press, Button spinner) =>
        !press.Retired && ReferenceEquals(press.Owner, this) &&
        ReferenceEquals(press.Spinner, spinner) && !IsDisposed && !_partsReleased && PartsAlive &&
        AttachmentVersion == press.OwnerAttachment && spinner.AttachmentVersion == press.SpinnerAttachment &&
        _revision == press.Revision && IsSpinner(spinner) && ReferenceEquals(spinner.Parent, this);
    internal void RetireSpinnerPress(SpinnerPress press)
    {
        if (ReferenceEquals(_activeSpinnerPress, press))
        {
            _activeSpinnerPress = null;
            _retiredSpinnerPress = press;
        }
        press.Retired = true;
    }
    internal bool HandleDomainKey(NumericKey key) => HandleDomainKey(key, out _, out _);

    private bool HandleDomainKey(NumericKey key, out long completionRevision, out long completionEditorRevision)
    {
        VerifyOwnerThread();
        if (key == NumericKey.Up) { Move(-1, out completionRevision, out completionEditorRevision); return true; }
        if (key == NumericKey.Down) { Move(+1, out completionRevision, out completionEditorRevision); return true; }
        completionRevision = _revision;
        completionEditorRevision = PartsAlive && _editor.TryGetTextInputRevision(out long currentEditorRevision)
            ? currentEditorRevision : 0;
        return false;
    }

    private string? SelectedText => _selectedIndex < 0 ? null : _items[_selectedIndex];

    private void SetSelectedIndex(int value, out long completionRevision, out long completionEditorRevision)
    {
        VerifyPublicAccess();
        ValidateIndex(value, _items.Count, nameof(value));
        Commit(_items, value, out completionRevision, out completionEditorRevision);
    }

    private void Commit(ReadOnlyCollection<string> items, int index) => Commit(items, index, out _, out _);

    private void Commit(ReadOnlyCollection<string> items, int index, out long completionRevision,
        out long completionEditorRevision)
    {
        string? oldText = SelectedText;
        int oldIndex = _selectedIndex;
        string? newText = index < 0 ? null : items[index];
        bool selectionChanged = oldIndex != index || !string.Equals(oldText, newText, StringComparison.Ordinal);
        if (!selectionChanged && ReferenceEquals(items, _items))
        {
            completionRevision = _revision;
            _editor.TryGetTextInputRevision(out completionEditorRevision);
            return;
        }

        _items = items;
        _selectedIndex = index;
        completionRevision = unchecked(++_revision);
        _revision = completionRevision;
        DomainUpDownSelectionChangedEventArgs? args = selectionChanged
            ? new DomainUpDownSelectionChangedEventArgs(oldIndex, oldText, index, newText) : null;
        if (!PartsAlive || IsDisposed)
        {
            completionEditorRevision = 0;
            return;
        }
        completionEditorRevision = unchecked(_editor.InputRevision +
            (string.Equals(_editor.Text, newText, StringComparison.Ordinal) ? 0 : 1));
        _editor.Text = newText ?? string.Empty;
        if (!selectionChanged) return;
        EventHandler<DomainUpDownSelectionChangedEventArgs>? handler = _selectionChanged;
        DispatchEvent(args!, OnSelectionChanged, () => handler?.Invoke(this, args!));
    }

    private void Move(int direction) => Move(direction, out _, out _);

    private void Move(int direction, out long completionRevision, out long completionEditorRevision)
    {
        completionRevision = _revision;
        completionEditorRevision = 0;
        if (IsDisposed || _partsReleased || !PartsAlive || !IsEnabled) return;
        _editor.TryGetTextInputRevision(out completionEditorRevision);
        if (_items.Count == 0) return;
        int next = _selectedIndex < 0 ? (direction > 0 ? 0 : _items.Count - 1) : _selectedIndex + direction;
        if (next < 0 || next >= _items.Count) return;
        SetSelectedIndex(next, out completionRevision, out completionEditorRevision);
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
        Gubb.Utf16Text.Validate(text, parameterName);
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
        if (_activeSpinnerPress is { } press) RetireSpinnerPress(press);
        _partsReleased = true;
        _selectionChanged = null;
        if (!_previousButton.IsDisposed) _previousButton.OwnerClick -= OnPrevious;
        if (!_nextButton.IsDisposed) _nextButton.OwnerClick -= OnNext;
        if (ReferenceEquals(_previousButton.CollectionOwner, this)) _previousButton.CollectionOwner = null;
        if (ReferenceEquals(_nextButton.CollectionOwner, this)) _nextButton.CollectionOwner = null;
        UiElement.DisposeOwnedPart(this, _editor);
        UiElement.DisposeOwnedPart(this, _previousButton);
        UiElement.DisposeOwnedPart(this, _nextButton);
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (!current && _activeSpinnerPress is { } press) RetireSpinnerPress(press);
    }

    internal override void OnDetaching()
    {
        if (_activeSpinnerPress is { } press) RetireSpinnerPress(press);
        base.OnDetaching();
    }

    internal override void ReleaseOwnedResources() => ReleaseParts();
}

/// <summary>Captures the indices and item values for a <see cref="DomainUpDown.SelectionChanged"/> event.</summary>
/// <param name="oldIndex">The previous selected index, or -1.</param>
/// <param name="oldItem">The previous selected item, or <see langword="null"/>.</param>
/// <param name="newIndex">The new selected index, or -1.</param>
/// <param name="newItem">The new selected item, or <see langword="null"/>.</param>
public sealed class DomainUpDownSelectionChangedEventArgs(int oldIndex, string? oldItem, int newIndex, string? newItem) : EventArgs
{
    /// <summary>Gets the previously selected index, or -1 if there was no selection.</summary>
    public int OldIndex { get; } = oldIndex;
    /// <summary>Gets the previously selected item, or <see langword="null"/> if there was no selection.</summary>
    public string? OldItem { get; } = oldItem;
    /// <summary>Gets the new selected index, or -1 if there is no selection.</summary>
    public int NewIndex { get; } = newIndex;
    /// <summary>Gets the new selected item, or <see langword="null"/> if there is no selection.</summary>
    public string? NewItem { get; } = newItem;
}
