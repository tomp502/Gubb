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

    private Button? _overflowButton;
    private bool _isOverflowEnabled;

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

    internal InteractionAdmission CaptureInteraction(ControlCoordinator root, Button button)
    {
        Control? sourceFocus = root.FocusedControlForOwner;
        bool initiallyEligible = !IsDisposed && IsEnabled && !button.IsDisposed &&
            ReferenceEquals(button.Parent, this) && root.IsEnabledForOwner(button);

        return new InteractionAdmission(button, button.AttachmentVersion, AttachmentVersion, initiallyEligible,
            DisableRevision, button.DisableRevision, sourceFocus, sourceFocus?.AttachmentVersion ?? 0,
            root.KeyboardFocusRevisionForOwner,
            root.InputRevisionForOwner, root.InteractionGenerationForOwner, root.InputOwnerForOwner);
    }

    internal bool IsTargetCurrent(ControlCoordinator root, InteractionAdmission admission) =>
        admission.InitiallyEligible &&
        root.IsCurrentUiElementForOwner(this, admission.OwnerAttachment) &&
        root.IsCurrentUiElementForOwner(admission.Button, admission.ButtonAttachment) &&
        !IsDisposed && IsEnabled && DisableRevision == admission.OwnerDisableRevision &&
        admission.Button.DisableRevision == admission.ButtonDisableRevision &&
        ReferenceEquals(admission.Button.Parent, this) &&
        root.IsEnabledForOwner(admission.Button);

    internal bool IsSourceCurrent(ControlCoordinator root, InteractionAdmission admission) =>
        ReferenceEquals(root.FocusedControlForOwner, admission.SourceFocus) &&
        (admission.SourceFocus is null || !admission.SourceFocus.IsDisposed &&
            admission.SourceFocus.AttachmentVersion == admission.SourceFocusAttachment) &&
        root.KeyboardFocusRevisionForOwner == admission.SourceFocusRevision &&
        root.InputRevisionForOwner == admission.SourceInputRevision &&
        root.InteractionGenerationForOwner == admission.SourceInteractionGeneration &&
        root.InputOwnerForOwner == admission.SourceInputOwner;

    internal bool TrySetFocusedControl(ControlCoordinator root, Control? target, InteractionAdmission admission,
        ControlCoordinator.NumericFocusDisposition disposition = ControlCoordinator.NumericFocusDisposition.Commit, long menuOperationSerial = 0,
        long menuRegistrationId = 0, Func<bool>? targetAuthority = null) =>
        root.TrySetFocusedControlFromOwner(target,
            () => IsSourceCurrent(root, admission), () => IsTargetCurrent(root, admission),
            disposition, menuOperationSerial, menuRegistrationId, targetAuthority);

    internal override object? CaptureOwnedButtonInputPressAdmission(Button button, ControlCoordinator root,
        bool pointer, double? x, double? y, bool shift, bool control, bool alt, bool super) =>
        CaptureInteraction(root, button);

    internal override bool IsOwnedButtonInputPressAdmissionCurrent(Button button, object admission,
        ControlCoordinator root, bool afterFocus) => admission is InteractionAdmission capture &&
        IsInputPressAdmissionCurrent(root, button, capture, afterFocus);

    internal bool IsInputPressAdmissionCurrent(ControlCoordinator root, Button button, InteractionAdmission admission,
        bool afterFocus) => ReferenceEquals(admission.Button, button) &&
        IsTargetCurrent(root, admission) && (afterFocus || IsSourceCurrent(root, admission));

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

        InteractionAdmission admission = CaptureInteraction(root, button);
        ownerAdmission = admission;
        focusRequestCompleted = TrySetFocusedControl(root, button, admission, ControlCoordinator.NumericFocusDisposition.Commit,
            operationSerial, targetAuthority: targetAuthority);
        return true;
    }

    internal override void RevealFocusedTabTraversalTarget(ControlCoordinator root, Control target,
        long attachment, object ownerAdmission)
    {
        if (target is Button button && ownerAdmission is InteractionAdmission admission &&
            ReferenceEquals(admission.Button, button) && button.AttachmentVersion == attachment)
            RevealFocusedButton(root, button, admission);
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
        InteractionAdmission stamp = CaptureInteraction(root, target);
        if (TrySetFocusedControl(root, target, stamp))
            RevealFocusedButton(root, target, stamp);
        return true;
    }

    internal void RevealFocusedButton(ControlCoordinator root, Button button, InteractionAdmission admission)
    {
        long focusRevision = root.KeyboardFocusRevisionForOwner;
        long inputRevision = root.InputRevisionForOwner;
        long interactionGeneration = root.InteractionGenerationForOwner;
        int inputOwner = root.InputOwnerForOwner;
        bool IsCurrent() => !root.IsDisposedForOwner && !button.IsDisposed &&
            ReferenceEquals(admission.Button, button) && IsTargetCurrent(root, admission) &&
            button.IsTabStop && root.HasPlacementForOwner(button) && root.IsVisibleForInputForOwner(button) &&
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

    internal override void ReleaseOwnedResources()
    {
        _overflowButton = null;
        _isOverflowEnabled = false;
        base.ReleaseOwnedResources();
    }

    internal readonly record struct InteractionAdmission(Button Button, long ButtonAttachment,
        long OwnerAttachment, bool InitiallyEligible, long OwnerDisableRevision, long ButtonDisableRevision,
        Control? SourceFocus, long SourceFocusAttachment,
        long SourceFocusRevision, long SourceInputRevision, long SourceInteractionGeneration,
        int SourceInputOwner);
}
