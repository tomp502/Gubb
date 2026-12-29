using Gubb.Styling;
using Gubb.Ui;
using Gubb.Layout;

namespace Gubb.Controls;

/// <summary>Groups direct Button children into one keyboard navigation entry.</summary>
public class ToolBar : UiElement
{
    internal readonly record struct OverflowCommand(Button Button, string Caption, bool Enabled);

    internal override string TestingControlKind => "ToolBar";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.DiscoverLayoutProperties();
        contribution.Add(FrameworkStyleDefaults.ToolBarDisplay);
        contribution.Add(FrameworkStyleDefaults.ToolBarDirection);
        contribution.AddProperty(FrameworkStyleDefaults.ToolBarGap);
        return false;
    }

    private sealed class TabTraversalCapture
    {
        internal required Button[] Eligible { get; init; }
    }

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal const string ThemeClassName = "gubb-toolbar";

    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if (part is Button button && ReferenceEquals(button.Parent, this))
        {
            enabled = IsEnabled;
            return true;
        }
        enabled = false;
        return false;
    }

    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (dependent is Button && ReferenceEquals(dependent.Parent, this)) add(this);
    }

    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (part is not Button button || !ReferenceEquals(button.Parent, this)) return false;
        enabled = !IsDisposed && root.IsInRootForOwner(this) && IsEnabled;
        return true;
    }

    private long _enabledGeneration;
    private long _nextInteractionIdentity;
    private InteractionCapture? _activeInteractionCapture;
    private Button? _overflowButton;
    private bool _isOverflowEnabled;
    private readonly record struct TabTraversalSelection(InteractionCapture Capture, long ButtonDisableRevision);

    /// <summary>Creates a toolbar that groups its direct buttons for keyboard navigation.</summary>
    public ToolBar()
    {
        Tag = "div";
        AddClass(ThemeClassName);
    }

    /// <summary>Gets or sets whether commands that do not fit are offered from a More menu.</summary>
    /// <remarks>The default is false. Overflow is supported for a horizontal, non-wrapping row of direct Buttons.</remarks>
    public bool IsOverflowEnabled
    {
        get { VerifyOwnerThread(); return _isOverflowEnabled; }
        set
        {
            VerifyOwnerThread();
            if (_isOverflowEnabled == value) return;

            if (value)
            {
                if (GetAuthoredButtons().Any(button => button.IsMenuBarHeaderRole))
                    throw new InvalidOperationException("ToolBar overflow cannot contain menu-bar headers.");

                var more = new Button("More");
                _overflowButton = more;
                _isOverflowEnabled = true;
                AddChild(more);
                return;
            }

            Button? previous = _overflowButton;
            _isOverflowEnabled = false;
            _overflowButton = null;
            if (previous is null) return;
            if (ReferenceEquals(previous.Parent, this)) RemoveChild(previous);
            previous.Dispose();
        }
    }

    internal override LogicalBounds? GetOwnedLayoutChildClip(LogicalBounds contentBounds) =>
        _isOverflowEnabled ? contentBounds : null;

    internal Button? OverflowButton => _overflowButton;

    internal bool HasOnlyButtonChildren => InternalChildren.All(child => child is Button);

    internal bool IsOverflowButton(Button button) => ReferenceEquals(button, _overflowButton);

    internal Button[] GetAuthoredButtons() => InternalChildren.OfType<Button>()
        .Where(button => !ReferenceEquals(button, _overflowButton)).ToArray();

    private Button[] GetNavigationButtons()
    {
        Button[] authored = GetAuthoredButtons();
        if (_isOverflowEnabled && _overflowButton is { } more) return [.. authored, more];
        return authored;
    }

    internal OverflowCommand[] GetOverflowCommands(Func<Button, bool> isPlaced, Func<Button, bool> isEnabled,
        bool requireNames = false)
    {
        if (!CanShowOverflowMenu(isPlaced)) return [];

        OverflowCommand[] commands = GetAuthoredButtons()
            .Where(button => IsOverflowCommand(button, isPlaced))
            .Select(button => DescribeOverflowCommand(button, isEnabled))
            .ToArray();

        if (requireNames)
        {
            for (int index = 0; index < commands.Length; index++)
            {
                if (!string.IsNullOrWhiteSpace(commands[index].Caption)) continue;

                throw new InvalidOperationException(
                    $"Overflow command {index + 1} needs a caption or semantic name. Set Button.Caption or call SetSemanticNameOverride before opening More.");
            }
        }

        return commands;
    }

    internal bool HasSameOverflowCommands(OverflowCommand[] expected, Func<Button, bool> isPlaced,
        Func<Button, bool> isEnabled)
    {
        if (!CanShowOverflowMenu(isPlaced)) return expected.Length == 0;

        int index = 0;
        foreach (UiNode child in InternalChildren)
        {
            if (child is not Button button) continue;
            if (IsOverflowButton(button)) continue;
            if (!IsOverflowCommand(button, isPlaced)) continue;
            if (index == expected.Length) return false;
            if (DescribeOverflowCommand(button, isEnabled) != expected[index]) return false;
            index++;
        }

        return index == expected.Length;
    }

    internal bool TryGetOverflowCommand(Button button, Func<Button, bool> isPlaced,
        Func<Button, bool> isEnabled, out OverflowCommand command)
    {
        command = default;
        if (!CanShowOverflowMenu(isPlaced) || !IsOverflowCommand(button, isPlaced)) return false;

        command = DescribeOverflowCommand(button, isEnabled);
        return true;
    }

    private static OverflowCommand DescribeOverflowCommand(Button button, Func<Button, bool> isEnabled) =>
        new(button, string.IsNullOrWhiteSpace(button.Caption) ? button.SemanticName : button.Caption,
            isEnabled(button));

    private bool CanShowOverflowMenu(Func<Button, bool> isPlaced) =>
        _isOverflowEnabled && _overflowButton is { } more && isPlaced(more);

    private bool IsOverflowCommand(Button button, Func<Button, bool> isPlaced) =>
        ReferenceEquals(button.Parent, this) && button.StoredDisplay != LayoutDisplay.None &&
        button.StoredVisibility == VisibilityMode.Visible && !isPlaced(button);

    internal List<int>? SelectOverflowItemIndices(IReadOnlyList<(Button Button, double OuterWidth)> measuredItems,
        double availableWidth, double gap)
    {
        var commandIndices = new List<int>(measuredItems.Count);
        double allCommandsWidth = 0;
        int moreIndex = -1;
        double moreWidth = 0;

        for (int index = 0; index < measuredItems.Count; index++)
        {
            (Button button, double outerWidth) = measuredItems[index];
            if (IsOverflowButton(button))
            {
                moreIndex = index;
                moreWidth = outerWidth;
                continue;
            }

            if (button.StoredDisplay == LayoutDisplay.None || button.StoredVisibility != VisibilityMode.Visible)
                continue;

            if (commandIndices.Count != 0) allCommandsWidth += gap;
            allCommandsWidth += outerWidth;
            commandIndices.Add(index);
        }

        if (commandIndices.Count == 0) return [];
        if (allCommandsWidth <= availableWidth) return commandIndices;
        if (moreIndex < 0) return null;

        double usedWidth = 0;
        int fittingCount = 0;
        foreach (int commandIndex in commandIndices)
        {
            double outerWidth = measuredItems[commandIndex].OuterWidth;
            double prefixGap = fittingCount == 0 ? 0 : gap;
            double withMore = usedWidth + prefixGap + outerWidth + gap + moreWidth;
            if (withMore > availableWidth) break;

            usedWidth += prefixGap + outerWidth;
            fittingCount++;
        }

        commandIndices.RemoveRange(fittingCount, commandIndices.Count - fittingCount);
        commandIndices.Add(moreIndex);
        return commandIndices;
    }

    internal InteractionCapture? CaptureInteraction(ControlCoordinator root, Button button)
    {
        if (button.IsDisposed || button.Parent is not ToolBar owner || !ReferenceEquals(owner, this) || IsDisposed) return null;
        return CaptureInteraction(button, root.FocusedControlForOwner, root.KeyboardFocusRevisionForOwner,
            root.InputRevisionForOwner, root.InteractionGenerationForOwner, root.InputOwnerForOwner);
    }

    internal bool IsTargetCurrent(ControlCoordinator root, InteractionCapture capture) =>
        IsTargetCurrent(capture) && root.IsCurrentUiElementForOwner(this, capture.OwnerAttachment) &&
        root.IsCurrentUiElementForOwner(capture.Button, capture.ButtonAttachment);

    internal bool IsSourceCurrent(ControlCoordinator root, InteractionCapture capture) =>
        IsTargetCurrent(root, capture) && IsSourceCurrent(capture, root.FocusedControlForOwner,
            root.KeyboardFocusRevisionForOwner, root.InputRevisionForOwner, root.InteractionGenerationForOwner,
            root.InputOwnerForOwner);

    internal bool IsSameActiveCapture(ControlCoordinator root, InteractionCapture capture) =>
        IsSameInteractionCapture(capture) && _activeInteractionCapture is { } active &&
        IsTargetCurrent(root, capture) &&
        (root.IsOwnedInputPressRetirementCurrent(active.Button, active.ActiveInteractionGeneration,
             active.ButtonAttachment, (ControlCoordinator.InputOwner)active.ActiveInputOwner) ||
         root.IsCurrentCompositeButtonPress(active.Button, (ControlCoordinator.InputOwner)active.ActiveInputOwner,
             active.ButtonAttachment, active.ActiveInputRevision, active.ActiveFocusRevision,
             active.ActiveInteractionGeneration));

    internal bool IsCurrentCapture(ControlCoordinator root, InteractionCapture capture)
    {
        if (!IsSameActiveCapture(root, capture) || !IsTargetCurrent(root, capture) ||
            _activeInteractionCapture is not { } active) return false;
        bool ownedInputPressCurrent = root.ActiveButtonForOwner is null &&
            root.IsOwnedInputPressRetirementCurrent(active.Button, active.ActiveInteractionGeneration,
                active.ButtonAttachment, (ControlCoordinator.InputOwner)active.ActiveInputOwner);
        return IsCurrentInteractionCapture(capture, root.ActiveButtonForOwner, root.FocusedControlForOwner,
            root.KeyboardFocusRevisionForOwner, root.InputRevisionForOwner, root.InteractionGenerationForOwner,
            root.InputOwnerForOwner, ownedInputPressCurrent);
    }

    internal bool TrySetFocusedControl(ControlCoordinator root, Control? target, InteractionCapture admission,
        ControlCoordinator.NumericFocusDisposition disposition = ControlCoordinator.NumericFocusDisposition.Commit, long menuOperationSerial = 0,
        long menuRegistrationId = 0, Func<bool>? targetAuthority = null) =>
        root.TrySetFocusedControlFromOwner(target,
            () => IsSourceCurrent(root, admission), () => IsTargetCurrent(root, admission),
            disposition, menuOperationSerial, menuRegistrationId, targetAuthority);

    internal bool SetActivePath(ControlCoordinator root, InteractionCapture capture, Control? control)
    {
        bool IsCurrent() => IsCurrentCapture(root, capture);
        return IsCurrent() && root.SetActivePathGuarded(control, IsCurrent);
    }

    internal bool InstallPressCapture(ControlCoordinator root, InteractionCapture capture, Control? focus,
        long focusRevision, long interactionGeneration, ControlCoordinator.InputOwner inputOwner)
    {
        long expectedInputRevision = capture.SourceInputRevision + (ReferenceEquals(capture.SourceFocus, focus) ? 0 : 1);
        if (!ReferenceEquals(capture.Owner, this) || root.InputRevisionForOwner != expectedInputRevision ||
            root.KeyboardFocusRevisionForOwner != focusRevision) return false;
        bool genericPress = root.IsOwnedInputPressRetirementCurrent(capture.Button, interactionGeneration,
            capture.ButtonAttachment, inputOwner);
        if (!genericPress && !root.RegisterCompositeButtonPress(capture.Button, inputOwner)) return false;
        InstallInteractionCapture(capture, focus, focusRevision, expectedInputRevision, interactionGeneration, (int)inputOwner);
        if (IsCurrentCapture(root, capture)) return true;
        RetireInteractionCapture(capture.Identity);
        return false;
    }

    internal override object? CaptureOwnedButtonInputPressAdmission(Button button, ControlCoordinator root,
        bool pointer, double? x, double? y, bool shift, bool control, bool alt, bool super) =>
        CaptureInteraction(root, button) is { } capture ? capture : null;

    internal override bool IsOwnedButtonInputPressAdmissionCurrent(Button button, object admission,
        ControlCoordinator root, bool afterFocus) => admission is InteractionCapture capture &&
        IsInputPressAdmissionCurrent(root, button, capture, afterFocus);

    internal bool IsInputPressAdmissionCurrent(ControlCoordinator root, Button button, InteractionCapture admission,
        bool afterFocus) => ReferenceEquals(admission.Button, button) && ReferenceEquals(admission.Owner, this) &&
        (afterFocus ? IsTargetCurrent(root, admission) : IsSourceCurrent(root, admission));

    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (start.Admission is not InteractionCapture admission || !ReferenceEquals(admission.Button, button) ||
            !ReferenceEquals(admission.Owner, this) || start.Coordinator is not { } root) return null;
        if (!IsInputPressAdmissionCurrent(root, button, admission, afterFocus: true)) return admission;

        if (!InstallPressCapture(root, admission, root.FocusedControlForOwner, root.KeyboardFocusRevisionForOwner,
            identity, (ControlCoordinator.InputOwner)root.InputOwnerForOwner))
        {
            RetireFailedPress(root, admission);
            return admission;
        }
        return _activeInteractionCapture is { } active && active.Identity == admission.Identity ? active : admission;
    }

    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is InteractionCapture original && ReferenceEquals(original.Button, button) &&
        ReferenceEquals(original.Owner, this) && _activeInteractionCapture is { } active &&
        active.Identity == original.Identity && ReferenceEquals(active.Button, button) &&
        active.ActiveInteractionGeneration == identity && active.ButtonAttachment == button.AttachmentVersion &&
        active.OwnerAttachment == AttachmentVersion && active.OwnerEnabledGeneration == _enabledGeneration && IsEnabled &&
        ReferenceEquals(button.Parent, this) && !button.IsDisposed;

    internal override bool TryAdvanceOwnedButtonPressRevision(Button button, long identity, object receipt,
        long previousRevision, long nextRevision) => receipt is InteractionCapture original &&
        ReferenceEquals(original.Button, button) &&
        AdvanceActiveInteractionInputRevision(original.Identity, previousRevision, nextRevision);

    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is InteractionCapture original && ReferenceEquals(original.Button, button) &&
            _activeInteractionCapture is { } active && active.Identity == original.Identity)
            RetireInteractionCapture(original.Identity);
    }

    internal override bool TryCompleteOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, double? x, double? y)
    {
        if (receipt is not InteractionCapture capture || !ReferenceEquals(capture.Button, button) ||
            !ReferenceEquals(capture.Owner, this) || capture.ActiveInteractionGeneration != identity) return false;
        if (!IsCurrentCapture(root, capture) || !root.IsOwnedInputPressRetirementCurrent(button, identity,
            capture.ButtonAttachment, (ControlCoordinator.InputOwner)capture.ActiveInputOwner))
        {
            if (root.IsOwnedInputPressRetirementCurrent(button, identity, capture.ButtonAttachment,
                (ControlCoordinator.InputOwner)capture.ActiveInputOwner)) root.CancelInputForOwner(reconciliation: true);
            return true;
        }
        CompleteRelease(root, button, identity, receipt, capture, x, y);
        return true;
    }

    internal override bool TryCancelOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, bool reconciliation)
    {
        if (receipt is not InteractionCapture capture || !ReferenceEquals(capture.Button, button) ||
            !ReferenceEquals(capture.Owner, this) || capture.ActiveInteractionGeneration != identity ||
            !IsCurrentCapture(root, capture) || !root.IsOwnedInputPressRetirementCurrent(button, identity,
                capture.ButtonAttachment, (ControlCoordinator.InputOwner)capture.ActiveInputOwner)) return false;

        Control? focus = root.FocusedControlForOwner;
        long focusAttachment = focus?.AttachmentVersion ?? 0;
        bool retired = root.TryRetireOwnedInputPress(button, identity, capture.ButtonAttachment,
            (ControlCoordinator.InputOwner)capture.ActiveInputOwner, identity, advanceInputRevision: true,
            out ControlCoordinator.OwnedControlInputRetirement retirement);
        if (!retired) return false;

        try
        {
            RetireInteractionCapture(capture.Identity);
            if (!button.TryRetireOwnedInputPressForOwner(identity, receipt))
            { RetirePressVisual(root, capture); return true; }

            bool CleanupCurrent() => root.IsRetiredOwnedControlInputCurrent(retirement) &&
                ReferenceEquals(root.FocusedControlForOwner, focus) &&
                (focus is null || !focus.IsDisposed && focus.AttachmentVersion == focusAttachment) &&
                !button.IsDisposed && button.AttachmentVersion == retirement.TargetAttachment &&
                root.IsInRootForOwner(button);
            if (!root.SetActivePathGuarded(null, CleanupCurrent))
            { RetirePressVisual(root, capture); return true; }

            if (reconciliation) root.RunInputStateMutation(button.Cancel);
            else button.Cancel();
            return true;
        }
        finally
        {
            RetireInteractionCapture(capture.Identity);
            if (!button.IsDisposed) button.ClearOwnedButtonPress(identity, receipt);
        }
    }

    private void CompleteRelease(ControlCoordinator root, Button button, long identity, object receipt,
        InteractionCapture admission, double? pointerX, double? pointerY)
    {
        if (!root.TryCaptureInputPressReleaseState(button, identity,
            out ControlCoordinator.InputPressReleaseState releaseState))
        {
            if (root.IsOwnedInputPressRetirementCurrent(button, identity, admission.ButtonAttachment,
                (ControlCoordinator.InputOwner)admission.ActiveInputOwner)) root.CancelInputForOwner(reconciliation: true);
            return;
        }

        if (releaseState.Owner == ControlCoordinator.InputOwner.Mouse)
        {
            if (pointerX is not double hoverX || pointerY is not double hoverY ||
                !root.PrepareOwnedInputPressRelease(button, identity, hoverX, hoverY) ||
                !root.TryCaptureInputPressReleaseState(button, identity, out releaseState))
            {
                if (root.IsOwnedInputPressRetirementCurrent(button, identity, releaseState.Attachment, releaseState.Owner))
                    root.CancelInputForOwner(reconciliation: true);
                return;
            }
        }
        else if (!root.TryRefreshInputPressRelease(button, identity, releaseState, out _)) return;

        if (!root.IsInputPressReleaseStateCurrent(button, identity, releaseState, releaseState.RootStamp) ||
            !IsOwnedButtonPressCurrent(button, identity, admission))
        {
            if (root.IsOwnedInputPressRetirementCurrent(button, identity, releaseState.Attachment, releaseState.Owner))
                root.CancelInputForOwner(reconciliation: true);
            return;
        }

        bool releaseHit = root.IsInputPressReleaseHit(button, identity, releaseState, releaseState.RootStamp, pointerX, pointerY);
        bool spaceEligible = root.IsInputPressSpaceReleaseEligible(button, identity, releaseState);
        Control? expectedFocus = admission.ActiveFocus;
        long expectedFocusAttachment = admission.ActiveFocusAttachment;
        long expectedFocusRevision = releaseState.FocusRevision;
        if (!root.TryRetireOwnedInputPress(button, identity, releaseState.Attachment, releaseState.Owner,
            identity, advanceInputRevision: false, out ControlCoordinator.OwnedControlInputRetirement retirement))
        {
            if (root.IsOwnedInputPressRetirementCurrent(button, identity, releaseState.Attachment, releaseState.Owner))
                root.CancelInputForOwner(reconciliation: true);
            return;
        }

        RetireInteractionCapture(admission.Identity);
        if (!button.TryRetireOwnedInputPressForOwner(identity, receipt))
        { RetirePressVisual(root, admission); return; }
        bool CleanupCurrent() => root.IsRetiredOwnedControlInputCurrent(retirement) &&
            ReferenceEquals(root.FocusedControlForOwner, expectedFocus) &&
            (expectedFocus is null || !expectedFocus.IsDisposed && expectedFocus.AttachmentVersion == expectedFocusAttachment) &&
            root.KeyboardFocusRevisionForOwner == expectedFocusRevision && !button.IsDisposed &&
            button.AttachmentVersion == retirement.TargetAttachment && root.IsInRootForOwner(button);

        try
        {
            if (!root.SetActivePathGuarded(null, CleanupCurrent))
            { RetirePressVisual(root, admission); return; }
            button.Release(activate: false);
            if (!CleanupCurrent()) return;
            root.EnsureCurrentForOwner();
            bool ActivationCurrent() => CleanupCurrent() && releaseState.DisableStamp is { IsCurrent: true } &&
                root.IsCurrentKeyboardTargetForOwner(button, retirement.TargetAttachment) &&
                root.IsVisibleForInputForOwner(button) && root.HasPlacementForOwner(button) &&
                (releaseState.Owner == ControlCoordinator.InputOwner.Mouse ? releaseHit && pointerX is double x &&
                    pointerY is double y && root.IsPlacementHitForOwner(button, x, y) : spaceEligible);
            if (ActivationCurrent() && CanDispatchPressClick(admission, true,
                target => ReferenceEquals(target, button) && ActivationCurrent()))
            {
                if (IsOverflowButton(button)) root.DispatchOwnedButtonClick(button, releaseState.Owner);
                else button.DispatchClick();
            }
        }
        finally
        {
            RetireInteractionCapture(admission.Identity);
            if (!button.IsDisposed) button.ClearOwnedButtonPress(identity, receipt);
        }
    }

    private void RetirePressVisual(ControlCoordinator root, InteractionCapture capture)
    {
        Button button = capture.Button;
        bool targetReserved = root.IsButtonReservedByCurrentInput(button) ||
            _activeInteractionCapture is { } active && active.Identity != capture.Identity && ReferenceEquals(active.Button, button);
        if (!targetReserved && root.IsCurrentUiElementForOwner(button, capture.ButtonAttachment) &&
            ReferenceEquals(button.Parent, this)) button.Release(activate: false);
    }

    internal void RetireFailedPress(ControlCoordinator root, InteractionCapture capture)
    {
        RetireInteractionCapture(capture.Identity);
        RetirePressVisual(root, capture);
    }

    private Button? _rememberedButton;
    private long _rememberedButtonAttachment;
    private long _rememberedOwnerAttachment;

    internal bool HasDefaultInteractionStateForCompiledLoading() =>
        IsEnabled && !IsHovered && !IsActive && !IsFocused &&
        _rememberedButton is null && _rememberedButtonAttachment == 0 && _rememberedOwnerAttachment == 0;

    internal void RememberFocus(Button button)
    {
        if (IsOverflowButton(button)) return;
        _rememberedButton = button;
        _rememberedButtonAttachment = button.AttachmentVersion;
        _rememberedOwnerAttachment = AttachmentVersion;
    }

    internal override void NotifyFocusTargetCommitted(Control? target)
    {
        if (target is Button button && OwnsDirectButton(button)) RememberFocus(button);
    }

    internal override bool OwnsFocusReconciliationSource(Control source) =>
        source is Button button && OwnsDirectButton(button) || base.OwnsFocusReconciliationSource(source);

    internal override FocusReconciliationResult ReconcileOrdinaryFocusIntent(ControlCoordinator root,
        Control source, long sourceAttachment, ControlCoordinator.MenuInputState passAuthority,
        bool afterLayout, bool inputCancellationCompleted)
    {
        if (!afterLayout) return FocusReconciliationResult.Continue;
        if (!root.IsCurrentUiElementForOwner(this, AttachmentVersion) ||
            !ReferenceEquals(root.FocusedControlForOwner, source) || root.FocusedAttachmentVersion != sourceAttachment ||
            !root.IsFocusContinuationCurrent(passAuthority)) return FocusReconciliationResult.Superseded;
        if (source is not Button focusedButton || !OwnsDirectButton(focusedButton) ||
            root.HasPlacementForOwner(focusedButton)) return FocusReconciliationResult.Continue;

        Button[] eligible = GetEligibleButtons(element => root.IsCurrentUiElementForOwner(element),
            root.IsEnabledForOwner, root.HasPlacementForOwner);
        Button? target = IsOverflowButton(focusedButton)
            ? GetRememberedButton(eligible) ?? eligible.FirstOrDefault(button => !IsOverflowButton(button))
            : _isOverflowEnabled && focusedButton.StoredDisplay != LayoutDisplay.None
                ? eligible.FirstOrDefault(IsOverflowButton)
                : null;
        if (target is null) return FocusReconciliationResult.Continue;

        bool SourceCurrent() => !IsDisposed && OwnsDirectButton(focusedButton) &&
            focusedButton.AttachmentVersion == sourceAttachment && ReferenceEquals(root.FocusedControlForOwner, source) &&
            root.FocusedAttachmentVersion == sourceAttachment && root.IsFocusContinuationCurrent(passAuthority);
        bool TargetCurrent() => GetEligibleButtons(element => root.IsCurrentUiElementForOwner(element),
            root.IsEnabledForOwner, root.HasPlacementForOwner).Contains(target, ReferenceEqualityComparer.Instance);
        bool transferred = root.TrySetFocusedControlFromOwner(target, SourceCurrent, TargetCurrent,
            ControlCoordinator.NumericFocusDisposition.Preserve);
        return transferred ? FocusReconciliationResult.Continue :
            SourceCurrent() ? FocusReconciliationResult.PreserveExactFocus : FocusReconciliationResult.Superseded;
    }

    internal Button? GetRememberedButton(IReadOnlyList<Button> eligible) =>
        !IsDisposed && _rememberedOwnerAttachment == AttachmentVersion && _rememberedButton is { IsDisposed: false } button &&
        _rememberedButtonAttachment == button.AttachmentVersion && eligible.Contains(button, ReferenceEqualityComparer.Instance)
            ? button : null;

    internal Button? GetTabNavigationEntry(IReadOnlyList<Button> eligible) => eligible.Count == 0
        ? null : GetRememberedButton(eligible) ?? eligible[0];

    internal bool IsFirstEligibleChild(Button button, IReadOnlyList<Button> eligible) => eligible.Count != 0 &&
        ReferenceEquals(eligible[0], button);

    internal override object? CaptureTabTraversalSnapshot(ControlCoordinator root, HashSet<Control> placed) =>
        new TabTraversalCapture
        {
            Eligible = GetEligibleButtons(element => root.IsCurrentUiElementForOwner(element), root.IsEnabledForOwner, placed.Contains)
        };

    internal override bool TryGetTabTraversalEntry(Control candidate, object snapshot, out TabTraversalEntry? entry)
    {
        entry = null;
        if (candidate is not Button button || snapshot is not TabTraversalCapture traversal || !OwnsDirectButton(button)) return false;
        Button[] eligible = traversal.Eligible;
        if (eligible.Length == 0)
        {
            entry = new(button, button);
            return true;
        }
        if (!IsFirstEligibleChild(button, eligible)) return true;
        entry = new(button, GetTabNavigationEntry(eligible));
        return true;
    }

    internal override Control CanonicalizeTabTraversalFocus(Control focused, object snapshot)
    {
        return snapshot is TabTraversalCapture traversal && traversal.Eligible.Length != 0
            ? GetTabNavigationEntry(traversal.Eligible)! : focused;
    }

    internal override bool TrySetFocusedTabTraversalTarget(ControlCoordinator root, Control target, long attachment,
        Func<bool> targetAuthority, long operationSerial, out object? ownerAdmission, out bool focusRequestCompleted)
    {
        ownerAdmission = null;
        focusRequestCompleted = false;
        if (target is not Button button || !OwnsDirectButton(button)) return false;

        InteractionCapture admission = CaptureInteraction(button, root.FocusedControlForOwner,
            root.KeyboardFocusRevisionForOwner, root.InputRevisionForOwner, root.InteractionGenerationForOwner,
            root.InputOwnerForOwner);
        ownerAdmission = new TabTraversalSelection(admission, button.DisableRevision);
        focusRequestCompleted = TrySetFocusedControl(root, button, admission, ControlCoordinator.NumericFocusDisposition.Commit,
            operationSerial, targetAuthority: targetAuthority);
        return true;
    }

    internal override void RevealFocusedTabTraversalTarget(ControlCoordinator root, Control target,
        long attachment, object ownerAdmission)
    {
        if (target is Button button && ownerAdmission is TabTraversalSelection selection &&
            selection.Capture is { } admission &&
            ReferenceEquals(admission.Button, button) && ReferenceEquals(admission.Owner, this) &&
            button.AttachmentVersion == attachment)
            RevealFocusedButton(root, button, admission, selection.ButtonDisableRevision);
    }

    internal bool OwnsDirectButton(Button button) => !IsDisposed && !button.IsDisposed &&
        ReferenceEquals(button.Parent, this);

    internal bool AcceptsKeyboardNavigationModifiers(bool shift, bool control, bool alt, bool super) =>
        !shift && !control && !alt && !super;

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (focusedPart is not Button button || !OwnsDirectButton(button) ||
            key is not (EditorKey.Left or EditorKey.Right or EditorKey.Home or EditorKey.End)) return false;
        root.VerifyOwnerThreadForOwner();
        root.ThrowIfDisposedForOwner();
        root.EnsureCurrentForOwner();
        if (root.InputOwnerForOwner != (int)ControlCoordinator.InputOwner.None ||
            !root.IsKeyboardFocusedForOwner || !ReferenceEquals(root.FocusedControlForOwner, button) ||
            !root.IsCurrentKeyboardTargetForOwner(button, button.AttachmentVersion) ||
            !root.IsCurrentUiElementForOwner(this, AttachmentVersion) || !OwnsDirectButton(button) ||
            !AcceptsKeyboardNavigationModifiers(shift, control, alt, super)) return false;
        Button[] eligible = GetEligibleButtons(element => root.IsCurrentUiElementForOwner(element), root.IsEnabledForOwner,
            root.HasPlacementForOwner);
        if (eligible.Length == 0) return false;
        Button? target = GetKeyboardNavigationTarget(key, button, eligible);
        if (target is null) return false;
        InteractionCapture stamp = CaptureInteraction(target, root.FocusedControlForOwner,
            root.KeyboardFocusRevisionForOwner, root.InputRevisionForOwner, root.InteractionGenerationForOwner,
            root.InputOwnerForOwner);
        long disableRevision = target.DisableRevision;
        if (TrySetFocusedControl(root, target, stamp))
            RevealFocusedButton(root, target, stamp, disableRevision);
        return true;
    }

    internal void RevealFocusedButton(ControlCoordinator root, Button button, InteractionCapture stamp, long buttonDisableRevision)
    {
        long focusRevision = root.KeyboardFocusRevisionForOwner;
        long inputRevision = root.InputRevisionForOwner;
        long interactionGeneration = root.InteractionGenerationForOwner;
        int inputOwner = root.InputOwnerForOwner;
        bool IsCurrent() => !root.IsDisposedForOwner && !button.IsDisposed &&
            button.DisableRevision == buttonDisableRevision && ReferenceEquals(stamp.Owner, this) &&
            IsTargetCurrent(stamp) &&
            IsEligibleButton(button, element => root.IsCurrentUiElementForOwner(element), root.IsEnabledForOwner,
                root.HasPlacementForOwner) && root.IsVisibleForInputForOwner(button) &&
            root.IsKeyboardFocusedForOwner && ReferenceEquals(root.FocusedControlForOwner, button) &&
            root.KeyboardFocusRevisionForOwner == focusRevision && root.InputRevisionForOwner == inputRevision &&
            root.InteractionGenerationForOwner == interactionGeneration && root.InputOwnerForOwner == inputOwner;

        if (!IsCurrent()) return;
        try { root.EnsureCurrentForOwner(); }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return; }
        if (!IsCurrent()) return;
        root.BringControlIntoView(button, IsCurrent);
    }

    internal Button[] GetEligibleButtons(Func<UiElement, bool> isCurrent, Func<Button, bool> isEnabled,
        Func<Button, bool> isPlaced)
    {
        if (IsDisposed || !IsEnabled || !isCurrent(this)) return [];
        return GetNavigationButtons().Where(button => IsEligibleButton(button, isCurrent, isEnabled, isPlaced)).ToArray();
    }

    internal bool IsEligibleButton(Button button, Func<UiElement, bool> isCurrent, Func<Button, bool> isEnabled,
        Func<Button, bool> isPlaced) => !IsDisposed && IsEnabled && isCurrent(this) && OwnsDirectButton(button) &&
        button.IsTabStop && isCurrent(button) && isEnabled(button) && isPlaced(button);

    internal Button? GetKeyboardNavigationTarget(EditorKey key, Button current, IReadOnlyList<Button> eligible)
    {
        if (!OwnsDirectButton(current)) return null;
        int index = -1;
        for (int i = 0; i < eligible.Count; i++)
            if (ReferenceEquals(eligible[i], current)) { index = i; break; }
        if (index < 0 || eligible.Count == 0) return null;
        int next = key switch
        {
            EditorKey.Left => Math.Max(0, index - 1),
            EditorKey.Right => Math.Min(eligible.Count - 1, index + 1),
            EditorKey.Home => 0,
            EditorKey.End => eligible.Count - 1,
            _ => -1
        };
        return next < 0 ? null : eligible[next];
    }

    internal InteractionCapture CaptureInteraction(Button button, Control? sourceFocus, long sourceFocusRevision,
        long sourceInputRevision, long sourceInteractionGeneration, int sourceInputOwner)
    {
        return new InteractionCapture(button, this, button.AttachmentVersion, AttachmentVersion, _enabledGeneration,
            sourceFocus, sourceFocus?.AttachmentVersion ?? 0, sourceFocusRevision, sourceInputRevision,
            sourceInteractionGeneration, sourceInputOwner, unchecked(++_nextInteractionIdentity));
    }

    private void InstallInteractionCapture(InteractionCapture capture, Control? focus, long focusRevision,
        long inputRevision, long interactionGeneration, int owner)
    {
        if (!ReferenceEquals(capture.Owner, this)) return;
        _activeInteractionCapture = capture with
        {
            ActiveFocus = focus,
            ActiveFocusAttachment = focus?.AttachmentVersion ?? 0,
            ActiveFocusRevision = focusRevision,
            ActiveInputRevision = inputRevision,
            ActiveInteractionGeneration = interactionGeneration,
            ActiveInputOwner = owner
        };
    }

    internal bool IsSameInteractionCapture(InteractionCapture capture) => _activeInteractionCapture is { } active &&
        ReferenceEquals(capture.Owner, this) && active.Identity == capture.Identity &&
        ReferenceEquals(active.Button, capture.Button) && active.ButtonAttachment == capture.ButtonAttachment;

    internal bool IsCurrentInteractionCapture(InteractionCapture capture, Control? activeButton,
        Control? focusedControl, long focusRevision, long inputRevision, long interactionGeneration, int inputOwner,
        bool ownedInputPressCurrent = false)
    {
        if (!IsSameInteractionCapture(capture) || !IsTargetCurrent(capture) || _activeInteractionCapture is not { } active ||
            !(ReferenceEquals(activeButton, active.Button) || ownedInputPressCurrent)) return false;
        return ReferenceEquals(focusedControl, active.ActiveFocus) &&
            (active.ActiveFocus is null || !active.ActiveFocus.IsDisposed && active.ActiveFocus.AttachmentVersion == active.ActiveFocusAttachment) &&
            focusRevision == active.ActiveFocusRevision && interactionGeneration == active.ActiveInteractionGeneration &&
            inputRevision == active.ActiveInputRevision && inputOwner == active.ActiveInputOwner;
    }

    internal bool IsTargetCurrent(InteractionCapture capture) => !IsDisposed && !capture.Button.IsDisposed &&
        capture.Button.AttachmentVersion == capture.ButtonAttachment && AttachmentVersion == capture.OwnerAttachment &&
        _enabledGeneration == capture.OwnerEnabledGeneration && IsEnabled &&
        ReferenceEquals(capture.Owner, this) && ReferenceEquals(capture.Button.Parent, this);

    internal bool CanDispatchPressClick(InteractionCapture capture, bool requested, Func<Button, bool> rootCurrent) =>
        requested && IsTargetCurrent(capture) && capture.Button.IsCollectionPartActivatable && rootCurrent(capture.Button);

    internal bool IsSourceCurrent(InteractionCapture capture, Control? focusedControl, long focusRevision,
        long inputRevision, long interactionGeneration, int inputOwner) => IsTargetCurrent(capture) &&
        ReferenceEquals(focusedControl, capture.SourceFocus) &&
        (capture.SourceFocus is null || !capture.SourceFocus.IsDisposed && capture.SourceFocus.AttachmentVersion == capture.SourceFocusAttachment) &&
        focusRevision == capture.SourceFocusRevision && inputRevision == capture.SourceInputRevision &&
        interactionGeneration == capture.SourceInteractionGeneration && inputOwner == capture.SourceInputOwner;

    internal bool AdvanceActiveInteractionInputRevision(long identity, long expectedRevision, long nextRevision)
    {
        if (_activeInteractionCapture is { } active && active.Identity == identity && active.ActiveInputRevision == expectedRevision)
        {
            _activeInteractionCapture = active with { ActiveInputRevision = nextRevision };
            return true;
        }
        return false;
    }

    internal void RetireInteractionCapture(long identity)
    {
        if (_activeInteractionCapture is { } active && active.Identity == identity)
            _activeInteractionCapture = null;
    }

    internal override void OnDetaching()
    {
        _activeInteractionCapture = null;
        base.OnDetaching();
    }

    internal override void ReleaseOwnedResources()
    {
        _activeInteractionCapture = null;
        _overflowButton = null;
        _isOverflowEnabled = false;
        base.ReleaseOwnedResources();
    }

    internal readonly record struct InteractionCapture(Button Button, ToolBar Owner, long ButtonAttachment,
        long OwnerAttachment, long OwnerEnabledGeneration, Control? SourceFocus, long SourceFocusAttachment,
        long SourceFocusRevision, long SourceInputRevision, long SourceInteractionGeneration,
        int SourceInputOwner, long Identity, Control? ActiveFocus = null, long ActiveFocusAttachment = 0,
        long ActiveFocusRevision = 0, long ActiveInputRevision = 0, long ActiveInteractionGeneration = 0,
        int ActiveInputOwner = 0);

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        unchecked { _enabledGeneration++; }
    }
}
