using Gubb.Drawing;
using Gubb.Assets;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A control that invokes its click notification when an accepted activation completes.</summary>
/// <remarks>The default caption is <c>Button</c>. The control's appearance is resolved through Gubb styles.</remarks>
public class Button : Control
{
    internal override string TestingControlKind => "Button";
    internal override bool CanDrawFocusOutline => true;
    private readonly record struct ListBoxRowMetrics(double IconLeading, double IconSize, double TextOffset);
    private readonly record struct OwnedInputPressAdmission(UiElement Owner, object Receipt);

    internal const string ButtonArtworkRoleClassName = "gubb-button-artwork-role";
    internal const string DefaultActionClassName = "gubb-default-action";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        if (_frameworkThemeFace && !_menuBarHeaderRole)
        {
            contribution.Add(FrameworkStyleDefaults.ButtonTextAlignment);
            contribution.Discover(StyleProperties.BoxShadow);
            if (IsEnabledForSelector && (IsPressed || IsActive))
                contribution.Add(FrameworkStyleDefaults.PressedButtonInset);
        }
        contribution.Discover(StyleProperties.IconSlotWidth);
        contribution.Discover(StyleProperties.IconSlotHeight);
        contribution.Discover(StyleProperties.ChoiceMarkImage);
        if (!UseButtonArtworkSlot)
        {
            contribution.Add(FrameworkStyleDefaults.IconSlotWidth);
            contribution.Add(FrameworkStyleDefaults.IconSlotHeight);
        }
        if (ListRowDecoration is { } rowDecoration)
        {
            contribution.Discover(StyleProperties.ListBoxFileImage);
            contribution.Discover(StyleProperties.ListBoxFolderImage);
            contribution.Discover(StyleProperties.ListBoxRowIconLeading);
            contribution.Discover(StyleProperties.ListBoxRowIconSize);
            contribution.Discover(StyleProperties.ListBoxRowTextOffset);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowIconLeading);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowIconSize);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowTextOffset);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowTextAlignment);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowAppearance);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowBorderRadius);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationPaddingTop);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationPaddingBottom);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationMarginTop);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationMarginBottom);
            contribution.Add(rowDecoration == ListBoxRowDecorationKind.File
                ? FrameworkStyleDefaults.ListBoxFileImage : FrameworkStyleDefaults.ListBoxFolderImage);
        }
        if (CheckState is not null) contribution.Add(FrameworkStyleDefaults.CheckBoxCheckedMarkImage);
        return false;
    }

    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        base.CollectDisableDependencies(dependent, context, add);
        if (!ReferenceEquals(this, dependent)) return;
        if (ResolveLogicalFocusOwner() is { } focusOwner) add(focusOwner);
        if (CollectionOwner is { } collectionOwner && collectionOwner.OwnsInputPart(this)) add(collectionOwner);
    }

    internal override UiChangeKind ChildContentChangeKind => UiChangeKind.LabelContent;

    internal const string ThemeFaceClassName = "gubb-button-face";
    internal const string MenuBarHeaderClassName = "gubb-menu-bar-header";
    internal const string MenuBarHeaderOpenClassName = "gubb-menu-bar-header-open";
    internal const string FileChooserRowClassName = "gubb-file-chooser-row";
    internal bool? CheckState { get; set; }
    internal bool IsTreeDisclosure { get; set; }
    internal bool UseButtonArtworkSlot { get; set; }
    private bool _menuBarHeaderRole;
    private bool _menuBarHeaderOpen;
    private MenuBarPressReceipt? _menuBarPressReceipt;
    private object? _menuBarToolBarAdmission;
    private bool _frameworkThemeFace = true;
    private bool _frameworkDefaultActionCue;
    internal string? AuthoredMenuJson { get; set; }
    private EventHandler? _click;
    internal event EventHandler? OwnerClick;
    internal Func<Button, long>? ClickDispatching { get; set; }
    internal Action<Button, long, bool>? ClickDispatched { get; set; }

    internal readonly record struct MenuBarPressReceipt(long RegistrationId, long OperationSerial,
        ControlCoordinator.MenuInputState Origin, ControlCoordinator.MenuInputState Current,
        long FocusRevision, long InputRevision, long InteractionGeneration);
    internal enum MenuBarCancellationResult { NotRegisteredMenuPress, Retired, Superseded }
    private sealed record MenuBarCancellationContinuation(long OperationSerial, long RegistrationId,
        MenuBarPressReceipt Press, ControlCoordinator.MenuInputState CancellationAuthority);
    private MenuBarCancellationContinuation? _menuBarCancellationContinuation;
    internal readonly record struct MenuBarPressAdmission(long RegistrationId, long OperationSerial,
        ControlCoordinator.MenuInputState Origin);
    private readonly record struct MenuBarPointerReturnFocusReceipt(long RegistrationId, long OperationSerial,
        long HeaderAttachment, Control? Focus, long FocusAttachment);
    private MenuBarPointerReturnFocusReceipt? _menuBarPointerReturnFocusReceipt;
    internal readonly record struct MenuBarSpaceActivation(long Identity, long RegistrationId, long OperationSerial);
    private MenuBarSpaceActivation? _menuBarSpaceActivation;
    private long _menuBarSpaceActivationIdentity;

    internal MenuBarPressReceipt? CurrentMenuBarPressReceipt
    {
        get
        {
            if (IsDisposed) return null;
            VerifyOwnerThread();
            return _menuBarPressReceipt;
        }
    }

    internal bool BeginMenuBarPointerPress(ControlCoordinator coordinator, long registrationId,
        out MenuBarPressAdmission admission)
    {
        VerifyOwnerThread();
        long operationSerial = coordinator.ReserveMenuOperation();
        ControlCoordinator.MenuInputState origin = coordinator.CaptureMenuInputState();
        admission = new(registrationId, operationSerial, origin);
        return registrationId > 0 && operationSerial > 0;
    }

    internal bool BeginMenuBarSpacePress(ControlCoordinator coordinator, long registrationId,
        out MenuBarPressAdmission admission)
    {
        VerifyOwnerThread();
        ControlCoordinator.MenuInputState origin = coordinator.CaptureMenuInputState();
        long operationSerial = coordinator.ReserveMenuOperation();
        admission = new(registrationId, operationSerial, origin);
        return registrationId > 0 && operationSerial > 0;
    }

    internal bool ActivateMenuBarPress(ControlCoordinator coordinator, MenuBarPressAdmission admission,
        ControlCoordinator.MenuInputState current, out MenuBarPressReceipt activated)
    {
        VerifyOwnerThread();
        if (_menuBarPressReceipt is not null || admission.RegistrationId <= 0 || admission.OperationSerial <= 0 ||
            !coordinator.IsMenuInputStateCurrent(current) || current.OperationSerial != admission.OperationSerial ||
            current.OperationSerial != coordinator.MenuOperationSerial)
        {
            activated = default;
            return false;
        }
        activated = new(admission.RegistrationId, admission.OperationSerial, admission.Origin, current, 0, 0, 0);
        _menuBarPressReceipt = activated;
        return true;
    }

    internal bool BeginMenuBarButtonPress(ControlCoordinator coordinator, MenuBarPressAdmission admission,
        object? toolbarOwnerAdmission, Control? focus, long focusRevision,
        long interactionGeneration, ControlCoordinator.InputOwner inputOwner,
        ControlCoordinator.MenuInputState activeState)
    {
        ToolBar.InteractionCapture? toolbarCapture = toolbarOwnerAdmission is ToolBar.InteractionCapture capturedAdmission
            ? capturedAdmission : null;
        if (toolbarCapture is { } toolbar)
        {
            if (!toolbar.Owner.InstallPressCapture(coordinator, toolbar, focus, focusRevision,
                interactionGeneration, inputOwner))
            {
                toolbar.Owner.RetireFailedPress(coordinator, toolbar);
                return false;
            }
            _menuBarToolBarAdmission = toolbarOwnerAdmission;
        }
        else if (!coordinator.RegisterCompositeButtonPress(this, inputOwner)) return false;

        bool Fail()
        {
            if (toolbarCapture is { } original)
            {
                ClearMenuBarHeaderToolBarStamp(toolbarOwnerAdmission);
                original.Owner.RetireFailedPress(coordinator, original);
            }
            return false;
        }
        if (!ActivateMenuBarPress(coordinator, admission, activeState, out MenuBarPressReceipt receipt)) return Fail();
        bool Current() => coordinator.IsMenuInputStateCurrent(activeState) &&
            ReferenceEquals(coordinator.ActiveButtonForOwner, this) &&
            IsCurrentMenuBarPress(receipt, activeState) && coordinator.IsMenuBarHeaderEligible(this) &&
            (toolbarCapture is not { } captured || captured.Owner.IsCurrentCapture(coordinator, captured));
        bool activePathCurrent = toolbarCapture is { } tool
            ? tool.Owner.SetActivePath(coordinator, tool, this) && Current()
            : coordinator.SetActivePathGuarded(this, () => coordinator.IsMenuInputStateCurrent(activeState)) && Current();
        if (!activePathCurrent) return Fail();
        Press();
        if (!Current() || !RecordMenuBarPressRevisions(receipt, coordinator.KeyboardFocusRevisionForOwner,
            coordinator.InputRevisionForOwner, coordinator.InteractionGenerationForOwner, out MenuBarPressReceipt recorded)) return Fail();
        if (!coordinator.IsMenuInputStateCurrent(activeState) || !IsCurrentMenuBarPress(recorded, activeState) ||
            !coordinator.IsMenuBarHeaderEligible(this) ||
            (toolbarCapture is { } activeToolbar && !activeToolbar.Owner.IsCurrentCapture(coordinator, activeToolbar))) return Fail();
        return true;
    }

    internal bool UpdateMenuBarPointerPress(ControlCoordinator coordinator, MenuBarPressReceipt receipt,
        ControlCoordinator.MenuInputState state, bool pressed, Func<bool>? headerEligibility = null)
    {
        bool HeaderEligible() => headerEligibility?.Invoke() ?? coordinator.IsMenuBarHeaderEligible(this);
        if (!coordinator.IsMenuInputStateCurrent(state) || !IsCurrentMenuBarPress(receipt, state) ||
            !HeaderEligible()) return false;
        if (pressed) Press();
        else Release(activate: false);
        return coordinator.IsMenuInputStateCurrent(state) && IsCurrentMenuBarPress(receipt, state) &&
            HeaderEligible();
    }

    internal bool RecordMenuBarPressRevisions(MenuBarPressReceipt expected, long focusRevision,
        long inputRevision, long interactionGeneration, out MenuBarPressReceipt recorded)
    {
        VerifyOwnerThread();
        if (_menuBarPressReceipt != expected)
        {
            recorded = default;
            return false;
        }
        recorded = expected with { FocusRevision = focusRevision, InputRevision = inputRevision,
            InteractionGeneration = interactionGeneration };
        _menuBarPressReceipt = recorded;
        return true;
    }

    internal long BeginMenuBarSpaceActivation(long registrationId, long operationSerial)
    {
        VerifyOwnerThread();
        long identity = unchecked(++_menuBarSpaceActivationIdentity);
        _menuBarSpaceActivation = new(identity, registrationId, operationSerial);
        return identity;
    }

    internal bool IsMenuBarSpaceActivation(long registrationId, long operationSerial) =>
        _menuBarSpaceActivation is { } activation && activation.RegistrationId == registrationId &&
        activation.OperationSerial == operationSerial;

    internal void EndMenuBarSpaceActivation(long identity)
    {
        if (IsDisposed) return;
        VerifyOwnerThread();
        if (_menuBarSpaceActivation is { } activation && activation.Identity == identity)
            _menuBarSpaceActivation = null;
    }

    internal bool AdvanceMenuBarPress(MenuBarPressReceipt expected,
        ControlCoordinator.MenuInputState next, out MenuBarPressReceipt advanced)
    {
        VerifyOwnerThread();
        if (_menuBarPressReceipt != expected || expected.Current.OperationSerial != next.OperationSerial)
        {
            advanced = default;
            return false;
        }
        advanced = expected with { Current = next };
        _menuBarPressReceipt = advanced;
        return true;
    }

    internal bool RetireMenuBarPress(MenuBarPressReceipt expected)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        if (_menuBarPressReceipt != expected) return false;
        _menuBarPressReceipt = null;
        ClearMenuBarPointerReturnFocus(expected);
        return true;
    }

    internal bool CaptureMenuBarCancellationContinuation(ControlCoordinator coordinator, long registrationId)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        ControlCoordinator.MenuInputState state = coordinator.CaptureMenuInputState();
        if (_menuBarCancellationContinuation is { } existing)
        {
            if (existing.OperationSerial == state.OperationSerial) return true;
            _menuBarCancellationContinuation = null;
        }
        if (!ReferenceEquals(state.ActiveControl, this) || state.OperationSerial <= 0 || registrationId <= 0 ||
            !coordinator.IsRegisteredMenuBarHeader(this, registrationId) || _menuBarPressReceipt is not { } press ||
            press.RegistrationId != registrationId) return false;
        _menuBarCancellationContinuation = new(state.OperationSerial, registrationId, press, state);
        return true;
    }

    internal MenuBarCancellationResult RetireMenuBarCancellationContinuation(ControlCoordinator coordinator,
        long operationSerial)
    {
        if (IsDisposed) return MenuBarCancellationResult.NotRegisteredMenuPress;
        VerifyOwnerThread();
        MenuBarCancellationContinuation? continuation = _menuBarCancellationContinuation;
        if (continuation is null) return MenuBarCancellationResult.NotRegisteredMenuPress;
        if (continuation.OperationSerial != operationSerial) return MenuBarCancellationResult.Superseded;
        ControlCoordinator.MenuInputState state = coordinator.CaptureMenuInputState();
        if (state.OperationSerial != operationSerial || !ReferenceEquals(state.ActiveControl, this) ||
            !coordinator.IsMenuInputStateCurrent(continuation.CancellationAuthority) ||
            !coordinator.IsRegisteredMenuBarHeader(this, continuation.RegistrationId) &&
            !coordinator.IsMenuBarRegistrationCleared(continuation.RegistrationId)) return MenuBarCancellationResult.Superseded;
        if (_menuBarPressReceipt is { } current && current != continuation.Press) return MenuBarCancellationResult.Superseded;
        ClearMenuBarHeaderToolBarStamp();
        if (_menuBarPressReceipt == continuation.Press) RetireMenuBarPress(continuation.Press);
        if (ReferenceEquals(_menuBarCancellationContinuation, continuation)) _menuBarCancellationContinuation = null;
        return MenuBarCancellationResult.Retired;
    }

    internal bool RetireAndReleaseMenuBarPress(ControlCoordinator coordinator, MenuBarPressReceipt expected,
        out MenuBarPressReceipt retired)
    {
        VerifyOwnerThread();
        if (_menuBarPressReceipt != expected || !coordinator.IsCurrentMenuBarPressRetirement(this, expected))
        {
            retired = default;
            return false;
        }
        retired = expected;
        _menuBarPressReceipt = null;
        ClearMenuBarPointerReturnFocus(expected);
        Release(activate: false);
        return coordinator.IsCurrentMenuBarPressRetirement(this, expected);
    }

    internal void CompleteMenuBarPointerRelease(ControlCoordinator coordinator, MenuBarPressReceipt press,
        double x, double y, ControlCoordinator.DisableRevisionStamp? disableStamp, long attachmentVersion)
    {
        ControlCoordinator.MenuInputState pressedState = press.Current;
        if (!IsCurrentMenuBarPress(press, pressedState) ||
            !coordinator.IsCurrentMenuBarPressRetirement(this, press)) return;
        ClearMenuBarHeaderToolBarStamp();
        bool activate = coordinator.IsMenuBarPointerReleaseEligible(this, press, attachmentVersion,
            x, y, disableStamp);
        if (!coordinator.IsMenuInputStateCurrent(pressedState) || !IsCurrentMenuBarPress(press, pressedState) ||
            !RetireAndReleaseMenuBarPress(coordinator, press, out MenuBarPressReceipt retiredPress) ||
            !coordinator.RetireMenuBarPhysicalCapture(this, retiredPress)) return;

        ControlCoordinator.MenuInputState releasedState = coordinator.CaptureMenuInputState();
        if (!coordinator.SetActivePathGuarded(null, () => coordinator.IsMenuInputStateCurrent(releasedState)) ||
            !coordinator.IsMenuInputStateCurrent(releasedState)) return;
        bool dispatch = activate && disableStamp?.IsCurrent == true &&
            coordinator.IsCurrentMenuBarPressDispatch(this, retiredPress, attachmentVersion);
        if (dispatch && retiredPress.Origin.OperationSerial == pressedState.OperationSerial)
            ArmMenuBarPointerReturnFocus(retiredPress);
        if (dispatch)
        {
            try { DispatchClick(); }
            finally { EndMenuBarPointerReturnFocus(retiredPress); }
        }
    }

    internal void CompleteMenuBarSpaceRelease(ControlCoordinator coordinator, MenuBarPressReceipt press,
        ControlCoordinator.DisableRevisionStamp? disableStamp, long attachmentVersion)
    {
        ControlCoordinator.MenuInputState pressedState = press.Current;
        if (!IsCurrentMenuBarPress(press, pressedState) ||
            !coordinator.IsCurrentMenuBarPressRetirement(this, press)) return;
        ClearMenuBarHeaderToolBarStamp();
        bool activate = coordinator.IsMenuBarSpaceReleaseEligible(this, press, attachmentVersion, disableStamp);
        if (!coordinator.IsMenuInputStateCurrent(pressedState) || !IsCurrentMenuBarPress(press, pressedState) ||
            !RetireAndReleaseMenuBarPress(coordinator, press, out MenuBarPressReceipt retiredPress) ||
            !coordinator.RetireMenuBarPhysicalCapture(this, retiredPress)) return;

        ControlCoordinator.MenuInputState releasedState = coordinator.CaptureMenuInputState();
        if (!coordinator.SetActivePathGuarded(null, () => coordinator.IsMenuInputStateCurrent(releasedState)) ||
            !coordinator.IsMenuInputStateCurrent(releasedState)) return;
        if (activate && disableStamp?.IsCurrent == true &&
            coordinator.IsCurrentMenuBarPressDispatch(this, retiredPress, attachmentVersion))
        {
            long dispatch = BeginMenuBarSpaceActivation(retiredPress.RegistrationId, retiredPress.OperationSerial);
            try { DispatchClick(); }
            finally { EndMenuBarSpaceActivation(dispatch); }
        }
    }

    internal void ArmMenuBarPointerReturnFocus(MenuBarPressReceipt retired)
    {
        VerifyOwnerThread();
        if (_menuBarPressReceipt is not null || retired.RegistrationId <= 0 || retired.OperationSerial <= 0) return;
        _menuBarPointerReturnFocusReceipt = new(retired.RegistrationId, retired.OperationSerial,
            AttachmentVersion, retired.Origin.Focus, retired.Origin.FocusAttachment);
    }

    internal bool TryTakeMenuBarPointerReturnFocus(long registrationId, long currentOperationSerial,
        out (Control? Control, long AttachmentVersion) focus)
    {
        VerifyOwnerThread();
        MenuBarPointerReturnFocusReceipt? pending = _menuBarPointerReturnFocusReceipt;
        _menuBarPointerReturnFocusReceipt = null;
        if (pending is not { } receipt || receipt.RegistrationId != registrationId ||
            receipt.OperationSerial != currentOperationSerial || receipt.HeaderAttachment != AttachmentVersion)
        {
            focus = default;
            return false;
        }
        focus = (receipt.Focus, receipt.FocusAttachment);
        return true;
    }

    internal void EndMenuBarPointerReturnFocus(MenuBarPressReceipt retired)
    {
        if (IsDisposed) return;
        VerifyOwnerThread();
        if (_menuBarPointerReturnFocusReceipt is { } pending &&
            pending.RegistrationId == retired.RegistrationId && pending.OperationSerial == retired.OperationSerial)
            _menuBarPointerReturnFocusReceipt = null;
    }

    internal bool IsOwnedMenuBarSpaceCapture(MenuBarPressReceipt expected, long registrationId, long originOperationSerial,
        long originFocusRevision, long originInputRevision, long originInteractionGeneration)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        if (_menuBarPressReceipt != expected || expected.RegistrationId != registrationId) return false;
        MenuBarPressReceipt receipt = expected;
        ControlCoordinator.MenuInputState origin = receipt.Origin;
        ControlCoordinator.MenuInputState capture = receipt.Current;
        return receipt.OperationSerial == capture.OperationSerial && origin.OperationSerial == originOperationSerial &&
            origin.FocusRevision == originFocusRevision && origin.InputRevision == originInputRevision &&
            origin.InteractionGeneration == originInteractionGeneration && origin.KeyboardFocused &&
            ReferenceEquals(origin.Focus, this) && origin.FocusAttachment == AttachmentVersion &&
            origin.InputOwnerValue == (int)ControlCoordinator.InputOwner.None && origin.ActiveControl is null &&
            capture.InputOwnerValue == (int)ControlCoordinator.InputOwner.Space &&
            ReferenceEquals(capture.ActiveControl, this) && capture.ActiveAttachment == AttachmentVersion;
    }

    internal bool IsCurrentMenuBarPress(MenuBarPressReceipt expected,
        ControlCoordinator.MenuInputState state)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        return _menuBarPressReceipt == expected && expected.Current == state &&
            ReferenceEquals(state.ActiveControl, this) && state.ActiveAttachment == AttachmentVersion;
    }

    internal void ClearMenuBarPress()
    {
        if (IsDisposed) return;
        ClearMenuBarHeaderToolBarStamp();
        _menuBarPressReceipt = null;
        _menuBarPointerReturnFocusReceipt = null;
        _menuBarSpaceActivation = null;
        _menuBarCancellationContinuation = null;
    }

    internal void ClearMenuBarHeaderToolBarStamp()
    {
        ClearMenuBarHeaderToolBarStamp(_menuBarToolBarAdmission);
    }

    private void ClearMenuBarHeaderToolBarStamp(object? expectedAdmission)
    {
        if (!ReferenceEquals(_menuBarToolBarAdmission, expectedAdmission)) return;
        if (expectedAdmission is ToolBar.InteractionCapture capture)
            capture.Owner.RetireInteractionCapture(capture.Identity);
        _menuBarToolBarAdmission = null;
    }

    private void ClearMenuBarPointerReturnFocus(MenuBarPressReceipt press)
    {
        if (_menuBarPointerReturnFocusReceipt is { } pending &&
            pending.RegistrationId == press.RegistrationId && pending.OperationSerial == press.OperationSerial)
            _menuBarPointerReturnFocusReceipt = null;
    }
    private IconImage? _icon;
    private bool _reserveIconSlot;
    private string? _semanticNameOverride;
    private UiElement? _ownedButtonPressOwner;
    private object? _ownedButtonPressReceipt;
    private long _ownedButtonPressIdentity;
    internal UiElement? CollectionOwner { get; set; }
    internal override void NotifyOwnedPartFocusChanged(bool focused)
    {
        if (CollectionOwner is { IsDisposed: false } owner && owner.OwnsInputPart(this))
            owner.NotifyPartFocusChanged(this, focused);
    }
    internal DecodedRasterImage? ListRowImage { get; private set; }
    internal ListBoxRowDecorationKind? ListRowDecoration { get; private set; }
    private bool UsesPublicIcon => _icon is not null && ListRowDecoration is null && !IsTreeDisclosure;

    internal void SetListRowDecoration(DecodedRasterImage? image, ListBoxRowDecorationKind kind)
    {
        VerifyOwnerThread();
        bool firstRoleAssignment = ListRowDecoration is null;
        if (ReferenceEquals(ListRowImage, image) && ListRowDecoration == kind) return;
        ListRowImage = image;
        ListRowDecoration = kind;
        NotifyChanged(firstRoleAssignment ? UiChangeKind.Style | UiChangeKind.Layout : UiChangeKind.Paint);
    }

    internal bool IsMenuBarHeaderRole { get { VerifyOwnerThread(); return _menuBarHeaderRole; } }
    internal bool IsMenuBarHeaderOpen { get { VerifyOwnerThread(); return _menuBarHeaderOpen; } }
    internal bool IsMenuBarHeaderPreRegistered { get { VerifyOwnerThread(); return _menuBarHeaderRole; } }

    internal override bool HasFrameworkSelectorClass(string className)
    {
        VerifyOwnerThread();
        return className == ThemeFaceClassName ? _frameworkThemeFace && !_menuBarHeaderRole :
            className == DefaultActionClassName ? _frameworkDefaultActionCue :
            className == MenuBarHeaderClassName ? _menuBarHeaderRole :
            className == MenuBarHeaderOpenClassName ? _menuBarHeaderRole && _menuBarHeaderOpen :
            className == FileChooserRowClassName && ListRowDecoration is not null;
    }

    internal override RgbColor? CaptureFocusOutlineFarEdge()
    {
        if (ListRowDecoration is null || Effective(StyleProperties.Appearance) != ControlAppearance.None ||
            Effective(StyleProperties.Outline) is not { Width: > 0 } || Effective(StyleProperties.OutlineOffset) >= 0 ||
            !TryGetEffectiveStyle(StyleProperties.FileChooserRowFarEdgeColor, out EffectiveStyle<RgbColor?> farEdge) ||
            farEdge.Value is not { } colour ||
            DrawingStyleCapture.IsAuthored(this, StyleProperties.Outline) &&
            !DrawingStyleCapture.IsAuthored(this, StyleProperties.FileChooserRowFarEdgeColor)) return null;
        return colour;

        T Effective<T>(StyleProperty<T> property) =>
            TryGetEffectiveStyle(property, out EffectiveStyle<T> value) ? value.Value : property.InitialValue;
    }

    internal override UiElement? ResolveLogicalFocusOwner()
    {
        return CollectionOwner?.ResolveOwnedButtonLogicalFocusTarget(this);
    }

    internal bool IsKeyboardFocusCandidate => CollectionOwner is not { } owner ||
        owner.ResolveOwnedButtonLogicalFocusTarget(this) is null || owner.CanFocusOwnedButton(this);
    internal override bool IsTabTraversalCandidate => base.IsTabTraversalCandidate &&
        (!TabView.TryGetOwnedHeaderIndex(this, out TabView tabs, out int index) || tabs.IsTabTraversalCandidate(index));
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (!ReferenceEquals(part, this) || CollectionOwner is not { } owner || !owner.OwnsInputPart(this)) return false;
        if (owner.IsOwnedButtonEnabled(this)) return false;
        return true;
    }
    internal override Control ResolveTabFocusCandidate() => CollectionOwner is { } owner &&
        owner.ResolveOwnedButtonLogicalFocusTarget(this) is not null
            ? owner.ResolveOwnedButtonTabTarget(this)
            : this;
    internal bool IsMenuBarHeaderCandidate =>
        !TabView.TryGetOwnedHeaderIndex(this, out _, out _) &&
        (CollectionOwner is not { } owner || !owner.OwnsInputPart(this) || owner.IsOwnedButtonMenuBarHeaderCandidate(this));

    internal bool IsCollectionPartActivatable => CollectionOwner is not { } owner ||
        owner.ResolveOwnedButtonLogicalFocusTarget(this) is null || owner.IsOwnedButtonSemanticallyActivatable(this);
    internal override bool IsCollectionActivationAllowed => IsCollectionPartActivatable;

    internal override bool HasGeneratedTabChromeArtwork =>
        (Parent?.HasClass("gubb-tab-header-row") == true &&
         (HasClass("tab-header") || HasClass("tab-close-button"))) ||
        (Parent?.HasClass("gubb-tab-header-strip") == true && HasClass("gubb-tab-overflow-button"));

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool IsEnabledForSelector
    {
        get
        {
            if (!base.IsEnabledForSelector) return false;
            return CollectionOwner is not { } owner || owner.ResolveOwnedButtonLogicalFocusTarget(this) is null ||
                owner.IsOwnedButtonEnabled(this);
        }
    }
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() =>
        new(IsPressed ? FrameworkStyleDefaults.ButtonPressedBackground : FrameworkStyleDefaults.ButtonNormalBackground);

    internal bool SetMenuBarHeaderStyleState(bool role, bool open)
    {
        VerifyOwnerThread();
        open &= role;
        if (_menuBarHeaderRole == role && _menuBarHeaderOpen == open) return false;
        _menuBarHeaderRole = role;
        _menuBarHeaderOpen = open;
        NotifyChanged(UiChangeKind.Style);
        return true;
    }

    /// <summary>Creates a button with the supplied caption.</summary>
    /// <param name="caption">Initial text shown by the button; defaults to <c>Button</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="caption"/> is <see langword="null"/>.</exception>
    public Button(string caption = "Button")
    {
        ArgumentNullException.ThrowIfNull(caption);
        Tag = "button";
        SetPlainTextContent(caption);
    }

    internal override UiElement? ResolvePressTarget() => this;
    internal override UiElement? ResolveInputFocusTarget() => CollectionOwner is { } owner && owner.OwnsInputPart(this)
            ? owner.ResolveOwnedButtonInputFocusTarget(this)
            : this;

    internal bool UpdateOwnedButtonPress(ControlCoordinator root, long identity, double x, double y)
    {
        VerifyOwnerThread();
        if (_ownedButtonPressIdentity == identity && _ownedButtonPressOwner is { } owner &&
            _ownedButtonPressReceipt is { } receipt)
            return owner.UpdateOwnedButtonPress(root, this, identity, receipt, x, y);
        return false;
    }

    internal override void UpdateOwnedInputPress(ControlCoordinator root, long identity, bool pressed)
    {
        if (_ownedButtonPressIdentity == identity && _ownedButtonPressOwner is { } owner &&
            _ownedButtonPressReceipt is { } receipt &&
            owner.TryUpdateOwnedButtonInputPress(root, this, identity, receipt, pressed)) return;
        UpdateInputPressCore(identity, pressed, root);
    }

    internal bool TryAdvanceOwnedButtonPressRevision(long identity, long previousRevision, long nextRevision) =>
        _ownedButtonPressIdentity != identity || _ownedButtonPressOwner is { } owner &&
        _ownedButtonPressReceipt is { } receipt &&
        owner.TryAdvanceOwnedButtonPressRevision(this, identity, receipt, previousRevision, nextRevision);

    internal bool IsOwnedButtonPressCurrent(long identity) => _ownedButtonPressIdentity != identity ||
        _ownedButtonPressOwner is { } owner && _ownedButtonPressReceipt is { } receipt &&
        owner.IsOwnedButtonPressCurrent(this, identity, receipt);
    internal bool IsOwnedButtonPressCurrent(long identity, object expectedReceipt) =>
        _ownedButtonPressIdentity == identity && _ownedButtonPressOwner is { } owner &&
        _ownedButtonPressReceipt is { } receipt && ReferenceEquals(receipt, expectedReceipt) &&
        owner.IsOwnedButtonPressCurrent(this, identity, receipt);
    internal void ClearOwnedButtonPress(long identity)
    {
        VerifyOwnerThread();
        if (_ownedButtonPressIdentity != identity) return;
        ClearOwnedButtonPressBinding(identity, clearOwnerState: true);
    }

    internal void ClearOwnedButtonPress(long identity, object expectedReceipt)
    {
        VerifyOwnerThread();
        if (_ownedButtonPressIdentity != identity || !ReferenceEquals(_ownedButtonPressReceipt, expectedReceipt)) return;
        ClearOwnedButtonPressBinding(identity, clearOwnerState: true);
    }

    internal override bool TryCompleteOwnedInputPress(ControlCoordinator root, long identity, double? x, double? y)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(root);
        if (_ownedButtonPressIdentity == identity && _ownedButtonPressOwner is { } pressOwner &&
            _ownedButtonPressReceipt is { } pressReceipt &&
            pressOwner.TryCompleteOwnedButtonInputPress(root, this, identity, pressReceipt, x, y)) return true;
        if (_ownedButtonPressIdentity != identity || _ownedButtonPressOwner is not { } owner ||
            _ownedButtonPressReceipt is not { } receipt) return false;

        DropDownOpenRequest? preparedRequest = null;
        bool requestOwnershipTransferred = false;
        try
        {
            if (!IsInputPressActive(identity) || IsInputPressCompletionConsumed(identity) ||
                !owner.IsOwnedButtonPressCurrent(this, identity, receipt)) return true;

            object? releaseSnapshot = owner.CaptureOwnedButtonReleaseState(this, identity, receipt);
            if (releaseSnapshot is null || !root.TryCaptureInputPressReleaseState(this, identity, out var releaseState)) return true;
            if (!root.TryRefreshInputPressRelease(this, identity, releaseState, out _)) return true;
            if (!root.IsInputPressReleaseStateCurrent(this, identity, releaseState, releaseState.RootStamp) ||
                !owner.IsOwnedButtonPressCurrent(this, identity, receipt))
            {
                root.CancelInputForOwner(reconciliation: true);
                return true;
            }

            object? releaseEligibility = owner.CaptureOwnedButtonInputEligibility(this, identity, releaseSnapshot);
            if (!root.IsInputPressReleaseStateCurrent(this, identity, releaseState, releaseState.RootStamp) ||
                !owner.IsOwnedButtonPressCurrent(this, identity, receipt))
            {
                root.CancelInputForOwner(reconciliation: true);
                return true;
            }
            InputPressRootStamp completionRootStamp = releaseState.RootStamp;
            if (releaseState.Owner == ControlCoordinator.InputOwner.Mouse && x is double hoverX && y is double hoverY &&
                !root.TryUpdateInputPressReleaseHover(this, identity, releaseState, hoverX, hoverY,
                    out completionRootStamp, out _)) return true;
            if (!root.IsInputPressReleaseStateCurrent(this, identity, releaseState, completionRootStamp) ||
                !owner.IsOwnedButtonPressCurrent(this, identity, receipt))
            {
                root.CancelInputForOwner(reconciliation: true);
                return true;
            }

            bool releaseHit = root.IsInputPressReleaseHit(this, identity, releaseState, completionRootStamp, x, y);
            bool spaceEligible = root.IsInputPressSpaceReleaseEligible(this, identity, releaseState);
            bool ActivePressCurrent() => IsInputPressActive(identity) &&
                !IsInputPressCompletionConsumed(identity) && _ownedButtonPressIdentity == identity &&
                ReferenceEquals(_ownedButtonPressOwner, owner) && ReferenceEquals(_ownedButtonPressReceipt, receipt) &&
                root.IsInputPressReleaseStateCurrent(this, identity, releaseState, completionRootStamp) &&
                owner.IsOwnedButtonPressCurrent(this, identity, receipt);
            if (!ActivePressCurrent()) return true;

            if (releaseState.Owner == ControlCoordinator.InputOwner.Mouse &&
                root.TryGetDropDownOwnerPlacement(owner, out LogicalBounds requestAnchor, out LogicalBounds requestClip) &&
                ActivePressCurrent())
            {
                preparedRequest = owner.PrepareOwnedButtonDropDownOpen(this, identity, receipt, root,
                    requestAnchor, requestClip, releaseState.FocusRevision);
                if (preparedRequest is not null && (!ActivePressCurrent() ||
                    !root.IsDropDownRequestCurrent(preparedRequest) || !ActivePressCurrent()))
                    CancelPreparedRequest();
            }
            if (!ActivePressCurrent()) return true;

            EndInputPress(identity);
            if (!IsInputPressEnded(identity) || IsInputPressCompletionConsumed(identity) ||
                !root.IsInputPressReleaseStateCurrent(this, identity, releaseState, completionRootStamp) ||
                !owner.IsOwnedButtonPressCurrent(this, identity, receipt)) return true;
            if (!root.TryRetireOwnedInputPress(this, identity, releaseState.Attachment, releaseState.Owner,
                identity, advanceInputRevision: releaseState.Owner != ControlCoordinator.InputOwner.Mouse,
                out ControlCoordinator.OwnedControlInputRetirement retirement)) return true;

            if (!TryConsumeInputPress(identity)) return true;
            if (_ownedButtonPressIdentity == identity && ReferenceEquals(_ownedButtonPressReceipt, receipt))
                ClearOwnedButtonPressBinding(identity, clearOwnerState: false);

            InputPressRootStamp retiredRootStamp = completionRootStamp with { InputRevision = retirement.InputRevision };
            bool ButtonReleaseCleanupCurrent() => IsCurrentInputPressCompletion(identity) &&
                !IsDisposed && AttachmentVersion == retirement.TargetAttachment &&
                !root.IsDisposedForOwner && root.IsInRootForOwner(this);
            bool RetiredPressCurrent() => IsCurrentInputPressCompletion(identity) &&
                !IsDisposed && AttachmentVersion == retirement.TargetAttachment &&
                root.IsInRootForOwner(this) && root.IsRetiredOwnedControlInputCurrent(retirement);
            bool OriginalOwnerCurrent() => owner.IsOwnedButtonPressCurrent(this, identity, receipt);

            bool releasedBeforePath = false;
            if (RetiredPressCurrent() && OriginalOwnerCurrent())
                releasedBeforePath = owner.ReleaseOwnedButtonBeforePathCleanup(this, identity, receipt, root, retirement);
            if (!root.IsDisposedForOwner)
            {
                try { root.EnsureCurrentForOwner(); }
                catch (ObjectDisposedException) when (root.IsDisposedForOwner) { }
            }

            bool ReleaseHitCurrent() => releaseHit && x is double releaseX && y is double releaseY &&
                root.IsCurrentKeyboardTargetForOwner(this, retirement.TargetAttachment) &&
                root.IsPlacementHitForOwner(this, releaseX, releaseY);
            bool SpaceFocusCurrent() => spaceEligible && releaseState.Owner == ControlCoordinator.InputOwner.Space &&
                root.IsCurrentKeyboardTargetForOwner(this, retirement.TargetAttachment) &&
                (root.OwnsRootForOwner ? ReferenceEquals(root.SpaceTargetForOwner, this) :
                    root.IsKeyboardFocusedForOwner && ReferenceEquals(root.FocusedControlForOwner, this));
            bool ActivationEligible() => RetiredPressCurrent() && OriginalOwnerCurrent() &&
                releaseState.DisableStamp is { IsCurrent: true } &&
                (releaseState.Owner == ControlCoordinator.InputOwner.Mouse
                    ? ReleaseHitCurrent() && CanActivateInputPress(identity,
                        root.IsKeyboardFocusedForOwner && ReferenceEquals(root.FocusedControlForOwner, this))
                    : SpaceFocusCurrent()) && IsCollectionActivationAllowed;
            bool activate = ActivationEligible();
            bool RetiredPathCurrent() => RetiredPressCurrent();
            bool pathCurrent = !root.IsDisposedForOwner && root.SetActivePathGuarded(null, RetiredPathCurrent) &&
                RetiredPathCurrent();
            bool ActivationCurrent() => pathCurrent && ActivationEligible() &&
                CanContinueInputPress(identity, retiredRootStamp,
                    new(root.InputRevisionForOwner, root.KeyboardFocusRevisionForOwner));
            activate &= ActivationCurrent();

            bool checkMarkerReleased = false;
            bool originalButtonAttached = RetiredPressCurrent();
            if (originalButtonAttached && releaseHit && x is double markerX && y is double markerY && OriginalOwnerCurrent())
                checkMarkerReleased = owner.IsOwnedButtonCheckMarkerHit(this, identity, receipt,
                    root.GetContentBounds(this), markerX, markerY);

            bool QueuePreparedRequest()
            {
                if (preparedRequest is null || !activate || !ActivationCurrent() || !OriginalOwnerCurrent() ||
                    !ReferenceEquals(root.FocusedControlForOwner, preparedRequest.FocusTarget) ||
                    root.KeyboardFocusRevisionForOwner != preparedRequest.FocusRevision) return false;
                bool requestCurrent = root.IsDropDownRequestCurrent(preparedRequest);
                if (!RetiredPressCurrent() || !OriginalOwnerCurrent() || !ActivationCurrent() ||
                    !ReferenceEquals(root.FocusedControlForOwner, preparedRequest.FocusTarget) ||
                    root.KeyboardFocusRevisionForOwner != preparedRequest.FocusRevision || !requestCurrent) return false;
                root.QueueValidatedDropDownRequest(preparedRequest, ref requestOwnershipTransferred);
                return requestOwnershipTransferred;
            }

            if (originalButtonAttached && preparedRequest is not null && releasedBeforePath)
                QueuePreparedRequest();

            if (!ButtonReleaseCleanupCurrent()) return true;
            if (!releasedBeforePath) Release(activate: false);
            if (!ButtonReleaseCleanupCurrent()) return true;
            if (!RetiredPressCurrent() || !OriginalOwnerCurrent()) return true;
            if (originalButtonAttached && preparedRequest is not null && !releasedBeforePath)
                QueuePreparedRequest();
            if (!IsCurrentInputPressCompletion(identity) ||
                !RetiredPressCurrent() || !OriginalOwnerCurrent()) return true;
            if (originalButtonAttached)
                owner.CompleteOwnedButtonPress(root, this, identity, releaseSnapshot, releaseEligibility, activate,
                    ActivationCurrent, releaseState.Owner, releaseState.Attachment, retirement.FocusRevision,
                    retirement.InputRevision, retirement.InteractionGeneration, releaseState.DisableStamp,
                    x, y, checkMarkerReleased);
        }
        finally
        {
            try
            {
                if (preparedRequest is not null && !requestOwnershipTransferred)
                    CancelPreparedRequest();
            }
            finally
            {
                if (_ownedButtonPressIdentity == identity && ReferenceEquals(_ownedButtonPressReceipt, receipt))
                    ClearOwnedButtonPressBinding(identity, clearOwnerState: false);
                owner.ClearOwnedButtonPress(this, identity, receipt);
            }
        }

        void CancelPreparedRequest()
        {
            if (preparedRequest is null) return;
            DropDownOpenRequest request = preparedRequest;
            preparedRequest = null;
            try { request.Cancel(); }
            finally { request.Dispose(); }
        }

        return true;
    }

    internal override bool TryCancelOwnedInputPress(ControlCoordinator root, long identity, bool reconciliation)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(root);
        return _ownedButtonPressIdentity == identity && _ownedButtonPressOwner is { } owner &&
            _ownedButtonPressReceipt is { } receipt &&
            owner.TryCancelOwnedButtonInputPress(root, this, identity, receipt, reconciliation);
    }

    internal bool TryRetireOwnedInputPressForOwner(long identity, object expectedReceipt)
    {
        VerifyOwnerThread();
        if (!IsInputPressActive(identity) || IsInputPressCompletionConsumed(identity) ||
            _ownedButtonPressIdentity != identity || !ReferenceEquals(_ownedButtonPressReceipt, expectedReceipt)) return false;
        if (!TryRetireAndConsumeInputPress(identity)) return false;
        ClearOwnedButtonPressBinding(identity, clearOwnerState: false);
        return true;
    }
    private void ClearOwnedButtonPressBinding(long identity, bool clearOwnerState)
    {
        if (_ownedButtonPressIdentity != identity) return;
        UiElement? owner = _ownedButtonPressOwner;
        object? receipt = _ownedButtonPressReceipt;
        _ownedButtonPressOwner = null;
        _ownedButtonPressReceipt = null;
        _ownedButtonPressIdentity = 0;
        if (clearOwnerState && owner is not null && receipt is not null)
            owner.ClearOwnedButtonPress(this, identity, receipt);
    }

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (CollectionOwner is { } owner && owner.OwnsInputPart(this))
            return owner.HandleFocusedKey(root, this, key, repeat, shift, control, alt, super, shortcut);
        if (TabView.TryGetHeaderGestureOwner(this, out TabView tabs))
            return tabs.HandleFocusedKey(root, this, key, repeat, shift, control, alt, super, shortcut);
        if (Parent is ToolBar toolbar && toolbar.OwnsDirectButton(this))
            return toolbar.HandleFocusedKey(root, this, key, repeat, shift, control, alt, super, shortcut);
        return false;
    }

    internal override object? CaptureInputPressAdmission(ControlCoordinator root, bool pointer, double? x, double? y,
        bool shift, bool control, bool alt, bool super) =>
        !pointer && CollectionOwner is { } owner && owner.OwnsInputPart(this) &&
            owner.CaptureOwnedButtonInputPressAdmission(this, root, pointer, x, y, shift, control, alt, super) is { } receipt
            ? new OwnedInputPressAdmission(owner, receipt)
            : Parent is ToolBar toolbar && toolbar.OwnsDirectButton(this)
                ? toolbar.CaptureInteraction(root, this)
                : TabView.TryGetHeaderGestureOwner(this, out TabView tabs)
                    ? tabs.TryCaptureHeaderGesture(this, x, y, out TabView.HeaderGesture? gesture) ? gesture : null
                    : null;

    internal override bool IsInputPressAdmissionCurrent(object? admission, ControlCoordinator root, bool afterFocus) =>
        admission is null || admission is OwnedInputPressAdmission ownedAdmission &&
        ownedAdmission.Owner.IsOwnedButtonInputPressAdmissionCurrent(this, ownedAdmission.Receipt, root, afterFocus) ||
        admission is ToolBar.InteractionCapture toolbarAdmission && ReferenceEquals(toolbarAdmission.Button, this) &&
        toolbarAdmission.Owner.IsInputPressAdmissionCurrent(root, this, toolbarAdmission, afterFocus) ||
        admission is TabView.HeaderGesture gesture && ReferenceEquals(gesture.Header, this) &&
        TabView.TryGetHeaderGestureOwner(this, out TabView tabs) && ReferenceEquals(tabs, gesture.Owner) &&
        tabs.IsHeaderGestureAdmissionCurrent(gesture);

    internal UiElement? GetOwnedButtonPressOwner() =>
        CollectionOwner is { } collectionOwner && collectionOwner.OwnsInputPart(this)
            ? collectionOwner
            : Parent is ToolBar toolbar && toolbar.OwnsDirectButton(this) ? toolbar
            : TabView.TryGetHeaderGestureOwner(this, out TabView tabs) ? tabs : null;

    internal override UiElement? ResolveTabTraversalGroupOwner() =>
        Parent is ToolBar toolbar && toolbar.OwnsDirectButton(this) ? toolbar : null;

    internal override UiElement? ResolveMiddleClickSelfFallback() =>
        ResolveLogicalFocusOwner() is { } logicalOwner ? logicalOwner :
        CollectionOwner is { } collectionOwner && collectionOwner.OwnsInputPart(this) ? collectionOwner : null;

    internal override bool TryHandleInputPressWithoutCapture(object? admission, ControlCoordinator root) =>
        admission is OwnedInputPressAdmission ownedAdmission &&
        ownedAdmission.Owner.TryHandleOwnedButtonInputPressWithoutCapture(this, ownedAdmission.Receipt, root);

    internal override void BeginOwnedInputPress(ControlCoordinator root, long identity,
        ControlCoordinator.InputOwner owner, InputPressRootStamp rootStamp, object? admission,
        OwnedButtonPressStart? buttonStart)
    {
        VerifyOwnerThread();
        base.BeginInputPress(identity);
        if (buttonStart is { } start && start.Owner is { } buttonOwner)
        {
            _ownedButtonPressOwner = buttonOwner;
            _ownedButtonPressIdentity = identity;
            _ownedButtonPressReceipt = buttonOwner.BeginOwnedButtonPress(this, identity, start);
            if (_ownedButtonPressReceipt is null)
            {
                _ownedButtonPressOwner = null;
                _ownedButtonPressIdentity = 0;
            }
        }
    }

    private void UpdateInputPressCore(long identity, bool pressed, ControlCoordinator? root)
    {
        VerifyOwnerThread();
        if (!IsInputPressActive(identity) || !CanUpdateInputPress(identity)) return;
        if (pressed)
        {
            if (root is null) Press();
            else root.RunInputStateMutation(Press);
            if (IsInputPressActive(identity) && _ownedButtonPressIdentity == identity &&
                _ownedButtonPressOwner is { } owner && _ownedButtonPressReceipt is { } receipt)
            {
                if (owner.IsOwnedButtonPressCurrent(this, identity, receipt) && IsInputPressActive(identity) &&
                    _ownedButtonPressIdentity == identity && ReferenceEquals(_ownedButtonPressReceipt, receipt))
                    owner.NotifyOwnedButtonPressStarted(this, identity, receipt);
            }
        }
        else if (root is null) Release(activate: false);
        else root.RunInputStateMutation(() => Release(activate: false));
    }

    internal override void OnInputPressEnding(long identity)
    {
        if (_ownedButtonPressIdentity == identity && _ownedButtonPressOwner is { } owner &&
            _ownedButtonPressReceipt is { } receipt)
            owner.EndOwnedButtonPress(this, identity, receipt);
    }

    internal override void EndInputPressForCancellation(long identity)
    {
        VerifyOwnerThread();
        if (!HasInputPressIdentity(identity)) return;
        ClearOwnedButtonPressBinding(identity, clearOwnerState: true);
        // The owner callback may have replaced this press on the same Button.
        if (HasInputPressIdentity(identity)) EndInputPress(identity);
    }

    internal override bool CanUpdateInputPress(long identity) =>
        _ownedButtonPressIdentity != identity || _ownedButtonPressOwner is { } owner &&
        _ownedButtonPressReceipt is { } receipt && owner.IsOwnedButtonPressCurrent(this, identity, receipt);

    internal override void ClearInputPressAppearance(ControlCoordinator? root)
    {
        if (root is null) SetInputPressAppearance(false);
        else root.RunInputStateMutation(() => SetInputPressAppearance(false));
    }

    internal override bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) =>
        _ownedButtonPressIdentity != identity || IsOwnedButtonPressCurrent(identity);

    internal override bool ActivateInputPress(long identity)
    {
        DispatchClick();
        return true;
    }

    internal override bool TryAdvanceInputPressRootStamp(long identity, InputPressRootStamp previous,
        InputPressRootStamp current) => TryAdvanceOwnedButtonPressRevision(identity,
        previous.InputRevision, current.InputRevision);

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current)
        {
            EndCurrentInputPress();
            ClearOwnedButtonPress(_ownedButtonPressIdentity);
        }
    }

    internal void SetFrameworkThemeFace(bool enabled)
    {
        VerifyOwnerThread();
        if (_frameworkThemeFace == enabled) return;
        _frameworkThemeFace = enabled;
        NotifyChanged(UiChangeKind.Style);
    }

    internal void SetFrameworkDefaultActionCue(bool enabled)
    {
        VerifyOwnerThread();
        if (_frameworkDefaultActionCue == enabled) return;
        _frameworkDefaultActionCue = enabled;
        NotifyChanged(UiChangeKind.Style);
    }

    /// <summary>Gets or sets the button's displayed text.</summary>
    /// <remarks>Assigning a value replaces the button's plain-text content.</remarks>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    public string Caption
    {
        get => GetPlainTextContent();
        set
        {
            VerifyOwnerThread();
            SetPlainTextContent(value);
        }
    }

    /// <summary>Gets or sets the optional image shown before the button caption.</summary>
    /// <remarks>Changing between an image and no image can affect layout when the slot is not already reserved; replacing one non-null image with another repaints.</remarks>
    public IconImage? Icon
    {
        get { VerifyOwnerThread(); return _icon; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_icon, value)) return;
            bool reservesSlot = (_icon is null) != (value is null) && !_reserveIconSlot;
            _icon = value;
            NotifyChanged(reservesSlot ? UiChangeKind.Layout : UiChangeKind.Paint);
        }
    }

    internal bool ReserveIconSlot
    {
        get { VerifyOwnerThread(); return _reserveIconSlot; }
        set
        {
            VerifyOwnerThread();
            if (_reserveIconSlot == value) return;
            bool oldReserved = _reserveIconSlot || _icon is not null;
            _reserveIconSlot = value;
            bool newReserved = _reserveIconSlot || _icon is not null;
            if (oldReserved != newReserved) NotifyChanged(UiChangeKind.Layout);
        }
    }

    internal string SemanticName
    {
        get { VerifyOwnerThread(); return _semanticNameOverride ?? Caption; }
    }

    /// <summary>Sets an optional name used for this button's semantic representation.</summary>
    /// <param name="name">The replacement name, or <see langword="null"/> to use the caption.</param>
    /// <remarks>This changes the name exposed for semantic inspection; it does not change the visible caption.</remarks>
    public void SetSemanticNameOverride(string? name)
    {
        VerifyOwnerThread();
        _semanticNameOverride = name;
    }

    /// <summary>Gets whether an admitted pointer or keyboard press currently holds this button pressed.</summary>
    public bool IsPressed
    {
        get { return IsInputPressPressed; }
    }

    internal override bool IsPressedForContentDrawing => IsPressed;

    /// <summary>Occurs when an accepted button activation raises its click notification.</summary>
    /// <remarks>Subscribe on the UI thread. This event reports activation; <see cref="IsPressed"/> reports the current press state.</remarks>
    public event EventHandler? Click
    {
        add { VerifyOwnerThread(); _click += value; }
        remove { VerifyOwnerThread(); _click -= value; }
    }

    private string? EffectiveFontFamily => TryGetEffectiveStyle(StyleProperties.FontFamily, out var family) ? family.Value : null;
    private FontWeight EffectiveFontWeight => TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode == WhiteSpaceMode.Normal;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        string caption = DisplayCaption(GetPlainTextContent());
        bool usesIcon = UsesPublicIcon || _reserveIconSlot;
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        double iconSlotWidth = EffectiveIconSlotWidth;
        double iconSlotHeight = EffectiveIconSlotHeight;
        (double captionAdvance, double lineHeight) = MeasureFirstLine(context.MeasureText, caption,
            EffectiveFontFamily, fontSize, EffectiveFontWeight, "Button intrinsic sizing requires a text measurement provider.");
        ListBoxRowMetrics? rowMetrics = ListRowDecoration is null ? null : EffectiveListBoxRowMetrics();
        double contentWidth = rowMetrics is { } row
            ? Math.Max(row.TextOffset + captionAdvance, row.IconLeading + row.IconSize)
            : captionAdvance + (usesIcon ? iconSlotWidth : 0);
        double width = contentWidth;
        if (CheckState.HasValue)
        {
            width += 24;
            return new ContentMeasurement(width, width, Math.Max(24, Math.Max(lineHeight,
                rowMetrics is { } checkedRow ? checkedRow.IconSize : usesIcon ? iconSlotHeight : 0)));
        }
        return new ContentMeasurement(width, width, Math.Max(lineHeight,
            rowMetrics is { } measuredRow ? measuredRow.IconSize : usesIcon ? iconSlotHeight : 0));
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Any(child => child is not UiText))
            throw new NotSupportedException("Button controls can contain text runs only.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) =>
        CaptureDrawingCore(context, captureChoiceArtwork: true);

    private ControlDrawing CaptureDrawingCore(ControlDrawingCaptureContext context, bool captureChoiceArtwork)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> color) ? color.Value : FrameworkStyleDefaults.Foreground;
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font) ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : GetUnresolvedFrameworkBackground();
        string caption = DisplayCaption(GetPlainTextContent());
        CapturedIcon? icon = UsesPublicIcon ? _icon!.Capture(foreground) : null;
        bool reserveIconSlot = _reserveIconSlot || icon is not null;
        double iconSlotWidth = EffectiveIconSlotWidth;
        double iconSlotHeight = EffectiveIconSlotHeight;
        TextAlignment alignment = TryGetEffectiveStyle(StyleProperties.TextAlign, out var effectiveAlignment)
            ? effectiveAlignment.Value : TextAlignment.Left;
        double? captionAdvance = !reserveIconSlot || alignment == TextAlignment.Left ? null : MeasureFirstLine(context.MeasureText, caption,
            EffectiveFontFamily, fontSize, EffectiveFontWeight, "Button icon drawing requires a text measurement provider.").Advance;
        CapturedIcon? rowFallbackImage = null;
        double rowIconLeading = 0, rowIconSize = 0, rowTextOffset = 0;
        CapturedIcon? buttonArtworkImage = null;
        bool hasButtonArtworkStyle = TryGetEffectiveStyle(StyleProperties.ButtonArtworkImage,
            out EffectiveStyle<CssArtworkImage?> buttonArtworkStyle);
        bool usesButtonArtwork = HasClass(ButtonArtworkRoleClassName) ||
            hasButtonArtworkStyle && buttonArtworkStyle.Source.Origin != StyleOrigin.Initial;
        if (usesButtonArtwork && hasButtonArtworkStyle && buttonArtworkStyle.Value is { } artwork)
            buttonArtworkImage = artwork.Capture(foreground);
        if (ListRowDecoration is { } rowDecoration)
        {
            StyleProperty<IconImage?> imageProperty = rowDecoration == ListBoxRowDecorationKind.File
                ? StyleProperties.ListBoxFileImage : StyleProperties.ListBoxFolderImage;
            if (TryGetEffectiveStyle(imageProperty, out EffectiveStyle<IconImage?> imageStyle) && imageStyle.Value is { } rowIcon)
                rowFallbackImage = rowIcon.Capture(foreground);
            ListBoxRowMetrics rowMetrics = EffectiveListBoxRowMetrics();
            rowIconLeading = rowMetrics.IconLeading;
            rowIconSize = rowMetrics.IconSize;
            rowTextOffset = rowMetrics.TextOffset;
        }
        return new ButtonDrawing(caption, foreground, fontSize,
            context.SeparateBlockDecoration ? null : background, EffectiveFontFamily,
            alignment, CheckState,
            EffectiveFontWeight,
            ListRowImage, ListRowDecoration, icon, captionAdvance, reserveIconSlot,
            captureChoiceArtwork && CheckState.HasValue
                ? DrawingStyleCapture.CaptureChoiceArtwork(this, explicitChoiceGeometry: false) : null,
            iconSlotWidth, iconSlotHeight,
            rowFallbackImage, rowIconLeading, rowIconSize, rowTextOffset, buttonArtworkImage, usesButtonArtwork,
            UseButtonArtworkSlot ? (iconSlotWidth, iconSlotHeight) : null);
    }

    private ListBoxRowMetrics EffectiveListBoxRowMetrics() => new(
        TryGetEffectiveStyle(StyleProperties.ListBoxRowIconLeading, out EffectiveStyle<double> leadingStyle)
            ? leadingStyle.Value : FrameworkStyleDefaults.ListBoxRowIconLeading.Value.Value,
        TryGetEffectiveStyle(StyleProperties.ListBoxRowIconSize, out EffectiveStyle<double> sizeStyle)
            ? sizeStyle.Value : FrameworkStyleDefaults.ListBoxRowIconSize.Value.Value,
        TryGetEffectiveStyle(StyleProperties.ListBoxRowTextOffset, out EffectiveStyle<double> textOffsetStyle)
            ? textOffsetStyle.Value : FrameworkStyleDefaults.ListBoxRowTextOffset.Value.Value);

    internal override (ControlDrawing Drawing, CapturedBoxDecoration? Decoration, RoundedBoxContour? RoundedClip)
        CaptureDragRepresentation(LogicalBounds bounds, TextContentMeasurer? measureText)
    {
        CapturedBoxDecoration? decoration = DrawingStyleCapture.CaptureBoxDecoration(this);
        ControlDrawing drawing = CaptureDrawingCore(new ControlDrawingCaptureContext(MeasureText: measureText),
            captureChoiceArtwork: false);
        RoundedBoxContour? roundedClip = null;
        if (drawing is ButtonDrawing button && decoration is not null)
        {
            if (decoration.Background is null && button.BackgroundColor is { } background)
                decoration = decoration with { Background = background };
            drawing = button with { BackgroundColor = null };
        }
        return (drawing, decoration, roundedClip);
    }

    internal void Press()
    {
        VerifyOwnerThread();
        SetInputPressAppearance(true);
    }

    internal void Release(bool activate, Func<bool>? activationCurrent = null)
    {
        VerifyOwnerThread();
        SetInputPressAppearance(false);
        if (activate && (activationCurrent?.Invoke() ?? true)) DispatchClick();
    }

    internal void DispatchClick()
    {
        long dispatchId = ClickDispatching?.Invoke(this) ?? 0;
        bool completed = false;
        try
        {
            OwnerClick?.Invoke(this, EventArgs.Empty);
            OnClick(EventArgs.Empty);
            completed = true;
        }
        finally { ClickDispatched?.Invoke(this, dispatchId, completed); }
    }

    /// <summary>Publishes the button's click notification.</summary>
    /// <param name="args">Event arguments supplied by the activation.</param>
    /// <remarks>Override to add behaviour around notification. Call base to invoke <see cref="Click"/> subscribers.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnClick(EventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _click?.Invoke(this, args);
    }

    internal void Cancel() => Release(activate: false);

    internal override void OnDetaching()
    {
        ClearOwnedButtonPress(_ownedButtonPressIdentity);
        EndCurrentInputPress();
        ClearMenuBarPress();
        SetMenuBarHeaderStyleState(role: false, open: false);
        Cancel();
        base.OnDetaching();
    }

    internal override void ReleaseOwnedResources()
    {
        try
        {
            ClearOwnedButtonPressBinding(_ownedButtonPressIdentity, clearOwnerState: true);
        }
        finally
        {
            _click = null;
            OwnerClick = null;
            ClickDispatching = null;
            ClickDispatched = null;
            ResetInputPressStateForDisposal();
            _menuBarPressReceipt = null;
            _menuBarPointerReturnFocusReceipt = null;
            _menuBarSpaceActivation = null;
            _semanticNameOverride = null;
            _icon = null;
            _reserveIconSlot = false;
            ListRowImage = null;
            ListRowDecoration = null;
            CollectionOwner = null;
        }
    }

    private double EffectiveIconSlotWidth => TryGetEffectiveStyle(StyleProperties.IconSlotWidth, out EffectiveStyle<double> width)
        ? Math.Max(width.Value, EffectiveIconSlotHeight) : Math.Max(FrameworkStyleDefaults.IconSlotWidthValue, EffectiveIconSlotHeight);
    private double EffectiveIconSlotHeight => TryGetEffectiveStyle(StyleProperties.IconSlotHeight, out EffectiveStyle<double> height)
        ? height.Value : FrameworkStyleDefaults.IconSlotHeightValue;

    internal static string DisplayCaption(string caption)
    {
        int newline = caption.IndexOfAny(['\r', '\n']);
        ReadOnlySpan<char> line = newline >= 0 ? caption.AsSpan(0, newline) : caption.AsSpan();
        if (line.IndexOfAny('\t', '\f') < 0)
            return newline < 0 ? caption : caption[..newline];

        return string.Create(line.Length, caption, static (destination, source) =>
        {
            for (int i = 0; i < destination.Length; i++)
                destination[i] = source[i] is '\t' or '\f' ? ' ' : source[i];
        });
    }

    private static (double Advance, double LineHeight) MeasureFirstLine(TextContentMeasurer? measure, string caption,
        string? fontFamily, double fontSize, FontWeight weight, string missingProviderMessage)
    {
        TextContentMeasurer provider = measure
            ?? throw new NotSupportedException(missingProviderMessage);
        TextContentMetrics metrics = provider(caption.Length == 0 ? "0" : caption, fontFamily,
            fontSize, wrap: false, weight);
        return (caption.Length == 0 ? 0 : metrics.MaxContentWidth, metrics.LineHeight);
    }
}
