using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Selection state shared by radio buttons in one UI root.</summary>
/// <remarks>The group tracks one selected live member. Disposing the group clears its selection and event handlers; it does not dispose the buttons. Disposing the owning <see cref="UiRoot"/> also retires the group.</remarks>
public sealed class RadioButtonGroup : IDisposable
{
    internal readonly record struct ArrowNavigation(RadioButton Current, long CurrentAttachment,
        RadioButton Next, long NextAttachment, long Revision);
    internal readonly record struct MemberRevision(RadioButton Button, long Attachment, long Revision);

    internal sealed record TabTraversalSnapshot(RadioButton? Candidate, RadioButton? Anchor,
        MemberRevision? CandidateRevision);

    private readonly UiRoot _owner;
    private readonly IDisposable _beforeDispose;
    private RadioButton? _selectedButton;
    private EventHandler<RadioButtonSelectionChangedEventArgs>? _selectionChanged;
    private long _revision;
    internal string? CompiledKey { get; set; }
    private bool _retired;
    private bool _disposed;

    /// <summary>Creates a selection group owned by <paramref name="owner"/>.</summary>
    /// <param name="owner">The UI root whose owner thread and lifetime govern the group.</param>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    public RadioButtonGroup(UiRoot owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        owner.VerifyOwnerThread();
        _beforeDispose = owner.RegisterBeforeDisposeCallback(RetireSilently);
    }

    /// <summary>Gets or sets the group's live selected member; assigning a value does not move focus.</summary>
    /// <exception cref="ArgumentException">The assigned button is not a live member of this group.</exception>
    public RadioButton? SelectedButton
    {
        get { VerifyOwnerThread(); return _selectedButton; }
        set
        {
            VerifyOwnerThread();
            if (value is not null && !IsLiveMember(value))
                throw new ArgumentException("The selected button must be a live member of this group.", nameof(value));
            SetSelection(value, notify: true);
        }
    }

    /// <summary>Raised after a committed selection change, with immutable old and new references.</summary>
    public event EventHandler<RadioButtonSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    internal UiRoot Owner { get { VerifyOwnerThread(); return _owner; } }
    internal bool IsRetired => _retired || _disposed;

    internal bool IsLiveMember(RadioButton button)
    {
        if (_retired || _disposed || _owner.IsDisposed) return false;
        _owner.VerifyOwnerThread();
        return !_retired && !_disposed && ReferenceEquals(button.Group, this) && !button.IsDisposed && !button.IsRetiring;
    }

    internal bool TryGetRevision(out long revision)
    {
        if (_retired || _disposed || _owner.IsDisposed) { revision = 0; return false; }
        _owner.VerifyOwnerThread();
        if (_retired || _disposed || _owner.IsDisposed) { revision = 0; return false; }
        revision = _revision;
        return true;
    }

    internal RadioButton? FindArrowCandidate(RadioButton current, bool left, Func<RadioButton, bool> isAdmitted)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(isAdmitted);
        RadioButton[] members = EnumerateButtons().Where(button => isAdmitted(button) && IsEligible(button)).ToArray();
        if (members.Length == 0) return null;
        int currentIndex = Array.FindIndex(members, button => ReferenceEquals(button, current));
        if (currentIndex < 0) currentIndex = 0;
        int nextIndex = (currentIndex + (left ? members.Length - 1 : 1)) % members.Length;
        return members[nextIndex];
    }

    internal bool TryCaptureMemberRevision(RadioButton button, long attachment, out MemberRevision capture)
    {
        if (button.AttachmentVersion == attachment && IsLiveMember(button) && TryGetRevision(out long revision))
        {
            capture = new(button, attachment, revision);
            return true;
        }
        capture = default;
        return false;
    }

    internal bool IsCurrentMemberRevision(MemberRevision capture) =>
        ReferenceEquals(capture.Button.Group, this) && !capture.Button.IsDisposed &&
        capture.Button.AttachmentVersion == capture.Attachment && IsLiveMember(capture.Button) &&
        TryGetRevision(out long revision) && revision == capture.Revision;

    internal object CaptureTabTraversalSnapshot(ControlCoordinator root, HashSet<Control> placed)
    {
        RadioButton[] eligible = IsRetired ? [] : EnumerateButtons()
            .Where(button => placed.Contains(button) && root.IsVisibleForInputForOwner(button) && IsEligible(button)).ToArray();
        RadioButton? selected = _selectedButton;
        RadioButton? candidate = selected is not null && eligible.Contains(selected, ReferenceEqualityComparer.Instance) && selected.IsTabStop
            ? selected : eligible.FirstOrDefault(button => button.IsTabStop);
        MemberRevision? candidateRevision = candidate is not null &&
            TryCaptureMemberRevision(candidate, candidate.AttachmentVersion, out MemberRevision revision) ? revision : null;
        RadioButton? anchor = null;
        if (candidate is null && root.FocusedControlForOwner is RadioButton focused &&
            ReferenceEquals(focused.Group, this) && placed.Contains(focused) && root.IsEnabledForOwner(focused) &&
            focused.IsTabTraversalCandidate)
            anchor = focused;
        return new TabTraversalSnapshot(candidate, anchor, candidateRevision);
    }

    internal bool TryGetTabTraversalEntry(Control candidate, object snapshot, out TabTraversalEntry? entry)
    {
        entry = null;
        if (candidate is not RadioButton button || !ReferenceEquals(button.Group, this) ||
            snapshot is not TabTraversalSnapshot traversal) return false;
        if (ReferenceEquals(button, traversal.Candidate)) entry = new(button, button);
        else if (ReferenceEquals(button, traversal.Anchor)) entry = new(button, null);
        return true;
    }

    internal Control CanonicalizeTabTraversalFocus(Control focused, object snapshot) =>
        snapshot is TabTraversalSnapshot traversal && focused is RadioButton button && ReferenceEquals(button.Group, this)
            ? ReferenceEquals(traversal.Anchor, button) ? button : traversal.Candidate ?? focused
            : focused;

    internal bool IsCurrentTabTraversalTarget(Control target, long attachment, object? snapshot,
        ControlCoordinator root) => target is RadioButton button && snapshot is TabTraversalSnapshot traversal &&
        ReferenceEquals(button, traversal.Candidate) && traversal.CandidateRevision is { } revision &&
        button.AttachmentVersion == attachment && IsCurrentMemberRevision(revision) &&
        root.IsCurrentUiElementForOwner(button, attachment) && root.IsVisibleForInputForOwner(button);

    internal bool TrySetFocusedTabTraversalTarget(ControlCoordinator root, Control target, long attachment,
        Func<bool> targetAuthority, long operationSerial, out object? ownerAdmission, out bool focusRequestCompleted)
    {
        ownerAdmission = null;
        focusRequestCompleted = false;
        if (target is not RadioButton button || !ReferenceEquals(button.Group, this)) return false;
        if (button.AttachmentVersion != attachment || !targetAuthority()) return false;
        ownerAdmission = targetAuthority;
        focusRequestCompleted = root.TrySetFocusedControlFromOwner(button, static () => true, targetAuthority,
            ControlCoordinator.NumericFocusDisposition.Commit, operationSerial, targetAuthority: targetAuthority);
        return true;
    }

    internal void RevealFocusedTabTraversalTarget(ControlCoordinator root, Control target, long attachment,
        object ownerAdmission)
    {
        if (target is not RadioButton button || ownerAdmission is not Func<bool> targetAuthority ||
            !ReferenceEquals(button.Group, this) || button.AttachmentVersion != attachment) return;
        ControlCoordinator.MenuInputState beforeEnsure = root.CaptureMenuInputState();
        root.EnsureCurrentForOwner();
        if (!root.IsMenuInputStateCurrent(beforeEnsure) || !ReferenceEquals(root.FocusedControlForOwner, button) ||
            !root.IsKeyboardFocusedForOwner || !targetAuthority()) return;
        root.RevealFocusedControlFromRadio(button, attachment, targetAuthority);
    }

    internal bool TryCaptureArrowNavigation(RadioButton current, RadioButton next, out ArrowNavigation capture)
    {
        long currentAttachment = current.AttachmentVersion;
        long nextAttachment = next.AttachmentVersion;
        if (ReferenceEquals(current.Group, this) && ReferenceEquals(next.Group, this) &&
            TryGetMemberRevision(current, currentAttachment, out long revision) &&
            TryGetMemberRevision(next, nextAttachment, out long nextRevision) && nextRevision == revision)
        {
            capture = new(current, currentAttachment, next, nextAttachment, revision);
            return true;
        }
        capture = default;
        return false;
    }

    internal bool IsCurrentArrowNavigation(ArrowNavigation capture) =>
        ReferenceEquals(capture.Current.Group, this) && ReferenceEquals(capture.Next.Group, this) &&
        TryGetMemberRevision(capture.Current, capture.CurrentAttachment, out long currentRevision) &&
        currentRevision == capture.Revision &&
        TryGetMemberRevision(capture.Next, capture.NextAttachment, out long nextRevision) &&
        nextRevision == capture.Revision;

    internal bool TryGetMemberRevision(RadioButton button, long attachment, out long revision)
    {
        revision = 0;
        return button.AttachmentVersion == attachment && IsLiveMember(button) && TryGetRevision(out revision);
    }

    internal bool IsMemberRevisionCurrent(RadioButton button, long attachment, long revision) =>
        TryGetMemberRevision(button, attachment, out long currentRevision) && currentRevision == revision;

    internal bool HandleArrowKey(ControlCoordinator root, RadioButton current, EditorKey key, bool repeat,
        bool shift, bool shortcut, bool alt)
    {
        root.VerifyOwnerThreadForOwner();
        root.ThrowIfDisposedForOwner();
        root.EnsureCurrentForOwner();
        if (!current.AcceptsArrowNavigation(repeat, shift, shortcut, alt) || !root.IsRadioArrowCurrent(current)) return false;
        bool left = key is EditorKey.Left or EditorKey.Up;
        RadioButton? next = FindArrowCandidate(current, left, root.IsRadioArrowCandidate);
        if (next is null) return true;
        if (!TryCaptureArrowNavigation(current, next, out ArrowNavigation capture)) return true;

        long focusRevision = root.KeyboardFocusRevisionForOwner;
        long inputRevision = root.InputRevisionForOwner;
        long interactionGeneration = root.InteractionGenerationForOwner;
        long expectedFocus = ReferenceEquals(root.FocusedControlForOwner, next) ? focusRevision : unchecked(focusRevision + 1);
        long expectedInput = unchecked(inputRevision + (ReferenceEquals(root.FocusedControlForOwner, next) ? 0 : 1));
        bool IsCurrent() => IsCurrentArrowNavigation(capture) &&
            root.IsRadioArrowFocusCurrent(next, capture.NextAttachment, expectedFocus, expectedInput, interactionGeneration);

        if (!root.TrySetFocusedControlFromRadio(next)) return true;
        if (!IsCurrent()) return true;
        root.RevealFocusedControlFromRadio(next, capture.NextAttachment, IsCurrent);
        root.EnsureCurrentForOwner();
        if (!IsCurrent()) return true;
        next.SelectFromInput();
        return true;
    }

    internal bool IsEligible(RadioButton button) => IsLiveMember(button) && button.IsEnabled &&
        !button.HasDetachingNodeInSubtree() && IsLogicallyVisible(button);

    internal RadioButton[] EnumerateButtons()
    {
        VerifyOwnerThread();
        return UiNode.EnumerateAllElements(_owner).OfType<RadioButton>()
            .Where(button => ReferenceEquals(button.Group, this)).ToArray();
    }

    internal void SetSelection(RadioButton? button, bool notify)
    {
        VerifyOwnerThread();
        if (_retired || _disposed) return;
        if (ReferenceEquals(_selectedButton, button)) return;
        RadioButton? old = _selectedButton;
        _selectedButton = button;
        unchecked { _revision++; }
        _owner.NotifyChanged(UiChangeKind.State);
        if (notify) _selectionChanged?.Invoke(this, new RadioButtonSelectionChangedEventArgs(old, button));
    }

    internal void RetireButton(RadioButton button)
    {
        if (_retired || _disposed || _owner.IsDisposed) return;
        _owner.VerifyOwnerThread();
        if (!ReferenceEquals(_selectedButton, button)) return;
        SetSelection(null, notify: true);
    }

    private static bool IsLogicallyVisible(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            if (current.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display) && display.Value == LayoutDisplay.None)
                return false;
            if (current.TryGetEffectiveStyle(StyleProperties.Visibility, out EffectiveStyle<VisibilityMode> visibility) && visibility.Value == VisibilityMode.Hidden)
                return false;
        }
        return true;
    }

    private void RetireSilently()
    {
        if (_retired || _disposed) return;
        _retired = true;
        _selectedButton = null;
        unchecked { _revision++; }
        _selectionChanged = null;
    }

    internal void VerifyOwnerThread()
    {
        _owner.VerifyOwnerThread();
        if (_disposed) throw new ObjectDisposedException(nameof(RadioButtonGroup));
    }

    /// <summary>Clears the selection and event handlers and stops the group accepting further use.</summary>
    /// <remarks>Buttons are not disposed by this call. The UI root also retires its groups when the root is disposed.</remarks>
    public void Dispose()
    {
        if (_disposed) return;
        if (_owner.IsDisposed)
        {
            _retired = true;
            _selectedButton = null;
            _selectionChanged = null;
            _disposed = true;
            _beforeDispose.Dispose();
            return;
        }
        VerifyOwnerThread();
        bool notifyRoot = !_retired;
        _retired = true;
        _disposed = true;
        _selectedButton = null;
        unchecked { _revision++; }
        _selectionChanged = null;
        _beforeDispose.Dispose();
        if (notifyRoot) _owner.NotifyChanged(UiChangeKind.State);
    }
}

/// <summary>A drawn radio option belonging to one explicit selection group.</summary>
/// <remarks>User activation selects this option in its group. The group raises one selection event after its selected member changes.</remarks>
public class RadioButton : Control
{
    internal override string TestingControlKind => "RadioButton";
    private sealed record LabelAssociationAdmission(long Attachment, long GroupRevision);
    private sealed record LabelAssociationActivation(LabelAssociationAdmission Admission,
        ControlCoordinator.MenuInputState OriginalReleaseState);

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.ChoiceMarkImage);
        contribution.Discover(StyleProperties.ChoiceMarkerSize);
        contribution.Discover(StyleProperties.ChoiceMarkerInset);
        contribution.Discover(StyleProperties.ChoiceMarkerEdge);
        contribution.Discover(StyleProperties.RadioButtonMarkExtent);
        contribution.Discover(StyleProperties.RadioButtonFocusInset);
        contribution.Discover(StyleProperties.RadioButtonFocusEdge);
        contribution.Discover(StyleProperties.RadioButtonFocusFallbackColor);
        contribution.Add(FrameworkStyleDefaults.RadioButtonCheckedMarkImage);
        contribution.Add(FrameworkStyleDefaults.ChoiceMarkerSize);
        contribution.Add(FrameworkStyleDefaults.ChoiceMarkerInset);
        contribution.Add(FrameworkStyleDefaults.ChoiceMarkerEdge);
        contribution.Add(FrameworkStyleDefaults.RadioButtonMarkExtent);
        contribution.Add(FrameworkStyleDefaults.RadioButtonFocusInset);
        contribution.Add(FrameworkStyleDefaults.RadioButtonFocusEdge);
        contribution.Add(FrameworkStyleDefaults.RadioButtonFocusFallbackColor);
        return false;
    }

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool CheckedSelectorState => IsChecked;
    private readonly IDisposable _beforeDispose;
    private bool _isRetiring;
    private long _inputPressGroupRevision;
    internal bool CompiledInitialChecked { get; private set; }
    private readonly string? _compiledGroupKey;

    /// <summary>Creates a drawn option with a fixed association to <paramref name="group"/>.</summary>
    /// <param name="group">The live group that owns this option.</param>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="group"/> has been disposed or retired.</exception>
    public RadioButton(RadioButtonGroup group)
        : this(group, null) { }

    /// <summary>Creates a radio button for the group currently being loaded from a compiled form.</summary>
    /// <param name="construction">The compiled construction context containing the owning group.</param>
    protected RadioButton(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<Gubb.Compilation.CompiledControlConstructionData.RadioButton>().Group,
            construction.GetData<Gubb.Compilation.CompiledControlConstructionData.RadioButton>().Key) { }

    internal RadioButton(RadioButtonGroup group, string? compiledGroupKey)
    {
        Group = group ?? throw new ArgumentNullException(nameof(group));
        group.VerifyOwnerThread();
        if (group.IsRetired) throw new ObjectDisposedException(nameof(group));
        _compiledGroupKey = compiledGroupKey;
        Tag = "input";
        AddClass("gubb-choice");
        _beforeDispose = RegisterBeforeDisposeCallback(BeginRetirement);
    }

    /// <summary>Gets the fixed group that owns this option.</summary>
    public RadioButtonGroup Group { get; }
    internal void VerifyCompiledGroupKey(string key)
    {
        if (!string.Equals(_compiledGroupKey, key, StringComparison.Ordinal) ||
            !string.Equals(Group.CompiledKey, key, StringComparison.Ordinal))
            throw new InvalidDataException("The RadioButton factory group does not match its compiled group-key.");
    }
    internal void StageCompiledInitialChecked(bool value) => CompiledInitialChecked = value;
    /// <summary>Gets whether this live option is the selected member of its group.</summary>
    public bool IsChecked { get { VerifyOwnerThread(); return Group.IsLiveMember(this) && ReferenceEquals(Group.SelectedButton, this); } }

    internal bool IsPressed => IsInputPressPressed;
    internal bool IsRetiring { get { VerifyOwnerThread(); return _isRetiring; } }
    internal override bool IsEnabledForSelector => Group.IsLiveMember(this) && IsEnabled;
    internal bool TryGetGroupRevision(out long revision) => Group.TryGetRevision(out revision);
    internal override bool IsInputEligible => Group.IsEligible(this);

    internal override bool TryContinueLabelAssociationCapture(ControlCoordinator root, Label label, object token,
        ControlCoordinator.PhysicalPointerCaptureState capture,
        out ControlCoordinator.PhysicalPointerCaptureState continued)
    {
        continued = capture;
        return root.IsCurrentPhysicalPointerCapture(label, token, label, capture);
    }

    internal object? CaptureLabelAssociationActivationAdmission(ControlCoordinator root, long attachment)
    {
        VerifyOwnerThread();
        return !IsDisposed && AttachmentVersion == attachment &&
            root.IsCurrentRadioButtonAttachmentInRoot(this, attachment) &&
            Group.TryGetMemberRevision(this, attachment, out long revision)
                ? new LabelAssociationAdmission(attachment, revision) : null;
    }

    internal bool IsLabelAssociationActivationAdmissionCurrent(object? admission, ControlCoordinator root,
        long attachment)
    {
        VerifyOwnerThread();
        return admission is LabelAssociationAdmission current && current.Attachment == attachment &&
            !IsDisposed && AttachmentVersion == attachment && root.IsCurrentRadioButtonAttachmentInRoot(this, attachment) &&
            Group.IsMemberRevisionCurrent(this, attachment, current.GroupRevision);
    }

    internal void CompleteLabelAssociationActivation(object admission, ControlCoordinator root,
        ControlCoordinator.MenuInputState originalReleaseState, Func<bool> associationCurrent, Func<bool> consumeAssociation)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(associationCurrent);
        ArgumentNullException.ThrowIfNull(consumeAssociation);
        if (admission is not LabelAssociationAdmission captured) return;
        var activation = new LabelAssociationActivation(captured, originalReleaseState);
        bool IsCurrent() => IsLabelAssociationActivationAdmissionCurrent(activation.Admission, root,
            activation.Admission.Attachment) && associationCurrent();
        bool IsOriginalReleaseStateCurrent() => root.InputRevision == activation.OriginalReleaseState.InputRevision &&
            root.KeyboardFocusRevision == activation.OriginalReleaseState.FocusRevision;
        if (!IsCurrent() || !IsOriginalReleaseStateCurrent() ||
            !root.EnsureCurrentForInput() || !IsCurrent() || !IsOriginalReleaseStateCurrent()) return;

        long focusBeforeRequest = activation.OriginalReleaseState.FocusRevision;
        long interactionBeforeRequest = root.InteractionGeneration;
        long inputBeforeRequest = activation.OriginalReleaseState.InputRevision;
        bool focusWasAlreadyTarget = ReferenceEquals(root.CurrentFocusedControl, this);
        long expectedFocusRevision = focusWasAlreadyTarget ? focusBeforeRequest : unchecked(focusBeforeRequest + 1);
        long expectedInputRevision = unchecked(inputBeforeRequest + (focusWasAlreadyTarget ? 0 : 1));
        if (!root.RequestOwnedOperationFocus(this)) return;
        if (!IsCurrent() || !ReferenceEquals(root.CurrentFocusedControl, this) ||
            root.KeyboardFocusRevision != expectedFocusRevision || root.InputRevision != expectedInputRevision ||
            root.InteractionGeneration != interactionBeforeRequest) return;
        if (!root.EnsureCurrentForInput() || !IsCurrent() ||
            !ReferenceEquals(root.CurrentFocusedControl, this) ||
            root.KeyboardFocusRevision != expectedFocusRevision || root.InputRevision != expectedInputRevision ||
            root.InteractionGeneration != interactionBeforeRequest) return;

        long focusAfterTargetFocus = root.KeyboardFocusRevision;
        long interactionAfterTargetFocus = root.InteractionGeneration;
        root.RevealOwnedOperationTarget(this, activation.Admission.Attachment);
        if (!root.EnsureCurrentForInput() || !IsCurrent() ||
            !ReferenceEquals(root.CurrentFocusedControl, this) ||
            root.KeyboardFocusRevision != focusAfterTargetFocus ||
            root.InteractionGeneration != interactionAfterTargetFocus ||
            root.InputRevision != expectedInputRevision) return;
        if (!consumeAssociation() || !IsCurrent()) return;
        SelectFromInput();
    }

    internal bool AcceptsArrowNavigation(bool repeat, bool shift, bool shortcut, bool alt) =>
        !repeat && !shift && !shortcut && !alt;

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (!ReferenceEquals(focusedPart, this) || key is not (EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down)) return false;
        return Group.HandleArrowKey(root, this, key, repeat, shift, shortcut, alt);
    }

    internal override UiElement? ResolvePressTarget() => this;
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override UiElement? ResolveTabTraversalGroupOwner() => this;
    internal override object ResolveTabTraversalSnapshotIdentity() => Group;
    internal override object? CaptureTabTraversalSnapshot(ControlCoordinator root, HashSet<Control> placed) =>
        Group.CaptureTabTraversalSnapshot(root, placed);
    internal override bool TryGetTabTraversalEntry(Control candidate, object snapshot, out TabTraversalEntry? entry) =>
        Group.TryGetTabTraversalEntry(candidate, snapshot, out entry);
    internal override Control CanonicalizeTabTraversalFocus(Control focused, object snapshot) =>
        Group.CanonicalizeTabTraversalFocus(focused, snapshot);
    internal override bool IsCurrentTabTraversalTarget(ControlCoordinator root, Control target, long attachment, object? snapshot) =>
        Group.IsCurrentTabTraversalTarget(target, attachment, snapshot, root);
    internal override bool TrySetFocusedTabTraversalTarget(ControlCoordinator root, Control target, long attachment,
        Func<bool> targetAuthority, long operationSerial, out object? ownerAdmission, out bool focusRequestCompleted) =>
        Group.TrySetFocusedTabTraversalTarget(root, target, attachment, targetAuthority, operationSerial,
            out ownerAdmission, out focusRequestCompleted);
    internal override void RevealFocusedTabTraversalTarget(ControlCoordinator root, Control target,
        long attachment, object ownerAdmission)
    {
        Group.RevealFocusedTabTraversalTarget(root, target, attachment, ownerAdmission);
    }
    internal override bool ContinuePointerPressAfterFocus(bool focusRequestSucceeded) => focusRequestSucceeded;
    internal override bool CanContinueInputPress(Control? proposedFocusTarget) => ReferenceEquals(proposedFocusTarget, this);
    internal override bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) =>
        HasInputPressIdentity(identity) && expected == current &&
        Group.TryGetRevision(out long revision) && revision == _inputPressGroupRevision;

    internal override bool TryBeginInputPressOwnerState(long identity)
    {
        return Group.TryGetRevision(out _inputPressGroupRevision);
    }

    internal override bool ActivateInputPress(long identity)
    {
        if (Group.TryGetRevision(out long revision) && revision == _inputPressGroupRevision && Group.IsEligible(this))
            SelectFromInput();
        return true;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current) EndCurrentInputPress();
    }

    internal void SetPressed(bool pressed)
    {
        VerifyOwnerThread();
        SetInputPressAppearance(pressed);
    }

    internal void SelectFromInput()
    {
        VerifyOwnerThread();
        if (Group.IsEligible(this)) Group.SetSelection(this, notify: true);
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double size = TryGetEffectiveStyle(StyleProperties.ChoiceMarkerSize, out EffectiveStyle<double> marker)
            ? marker.Value : FrameworkStyleDefaults.ChoiceMarkerSizeValue;
        return new ContentMeasurement(size, size, size);
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Count != 0) throw new NotSupportedException("RadioButton controls cannot contain child content.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill)
            ? fill.Value : null;
        RgbColor? focusOutline = TryGetEffectiveStyle(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> outline) &&
            outline.Source.Origin != StyleOrigin.Initial ? outline.Value : null;
        return new RadioButtonDrawing(IsChecked, IsInputPressPressed, context.HasFocus, foreground,
            context.SeparateBlockDecoration ? null : background,
            focusOutline, DrawingStyleCapture.CaptureChoiceArtwork(this,
                explicitChoiceGeometry: true, radioMarkUsesFaceSlot: true),
            TryGetEffectiveStyle(StyleProperties.ChoiceMarkerSize, out EffectiveStyle<double> markerSize) ? markerSize.Value : FrameworkStyleDefaults.ChoiceMarkerSizeValue,
            TryGetEffectiveStyle(StyleProperties.ChoiceMarkerInset, out EffectiveStyle<double> markerInset) ? markerInset.Value : FrameworkStyleDefaults.ChoiceMarkerInsetValue,
            TryGetEffectiveStyle(StyleProperties.ChoiceMarkerEdge, out EffectiveStyle<double> markerEdge) ? markerEdge.Value : FrameworkStyleDefaults.ChoiceMarkerEdgeValue,
            TryGetEffectiveStyle(StyleProperties.RadioButtonMarkExtent, out EffectiveStyle<double> markExtent) ? markExtent.Value : FrameworkStyleDefaults.RadioButtonMarkExtentValue,
            TryGetEffectiveStyle(StyleProperties.RadioButtonFocusInset, out EffectiveStyle<double> focusInset) ? focusInset.Value : FrameworkStyleDefaults.RadioButtonFocusInsetValue,
            TryGetEffectiveStyle(StyleProperties.RadioButtonFocusEdge, out EffectiveStyle<double> focusEdge) ? focusEdge.Value : FrameworkStyleDefaults.RadioButtonFocusEdgeValue,
            TryGetEffectiveStyle(StyleProperties.RadioButtonFocusFallbackColor, out EffectiveStyle<RgbColor> fallback) ? fallback.Value : FrameworkStyleDefaults.RadioButtonFocusFallbackColorValue);
    }

    internal override void OnDetaching()
    {
        EndCurrentInputPress();
        SetPressed(false);
    }

    private void BeginRetirement()
    {
        _isRetiring = true;
        EndCurrentInputPress();
        Group.RetireButton(this);
    }

    internal override void ReleaseOwnedResources()
    {
        _isRetiring = true;
        ResetInputPressStateForDisposal();
        _inputPressGroupRevision = 0;
        _beforeDispose.Dispose();
        Group.RetireButton(this);
        base.ReleaseOwnedResources();
    }
}

/// <summary>Captures the old and new selected buttons for a <see cref="RadioButtonGroup.SelectionChanged"/> event.</summary>
/// <param name="oldButton">The previously selected button, or <see langword="null"/>.</param>
/// <param name="newButton">The newly selected button, or <see langword="null"/>.</param>
public sealed class RadioButtonSelectionChangedEventArgs(RadioButton? oldButton, RadioButton? newButton) : EventArgs
{
    /// <summary>Gets the previously selected button, or <see langword="null"/> if none was selected.</summary>
    public RadioButton? OldButton { get; } = oldButton;
    /// <summary>Gets the newly selected button, or <see langword="null"/> if the group was cleared.</summary>
    public RadioButton? NewButton { get; } = newButton;
}
