using Gubb.Styling;
using Gubb.Layout;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Themes;
using System.Text;

namespace Gubb.Ui;

internal readonly record struct InputPressRootStamp(long InputRevision, long FocusRevision);
internal enum MovementRepeatTarget { None, FocusedPart, Owner }
internal interface IScrollBarViewportOperation
{
    bool IsCurrent(long inputRevision, long focusRevision, long interactionGeneration);
    bool TryAdvance(long previousInputRevision, long nextInputRevision, long focusRevision, long interactionGeneration);
    void Retire();
    bool IsRetiredCleanupCurrent(bool rootRetired);
    bool IsRetiredPublishCurrent(bool rootRetired, bool ownerEnabled, bool geometryCurrent);
}
internal readonly record struct TabTraversalEntry(UiElement Position, UiElement? Destination);
internal readonly record struct LayoutPreparationStyles(UiElement Region,
    IReadOnlyList<StyleResolver.StructuralReuseCandidate> StructuralReuseCandidates, bool OwnerReuseEligible);
// Only the first click's native facts are retained; the second release resolves text from current geometry.
internal readonly record struct PointerWordClickCandidate(long Attachment, PointerClickInfo ClickInfo);
internal readonly record struct OwnedButtonPressStart(bool Pointer, double? X, double? Y, bool Shift,
    bool Control, bool Unmodified, object? Admission = null,
    long InputRevision = 0, long FocusRevision = 0, long InteractionGeneration = 0, bool KeyboardFocused = false,
    ControlCoordinator? Coordinator = null, UiElement? Owner = null, bool AdmissionShift = false,
    bool AdmissionControl = false, bool Alt = false, bool Super = false)
{
    internal OwnedButtonStartAdmission CaptureAdmission(Button? button, out UiElement? owner)
    {
        owner = button?.GetOwnedButtonPressOwner();
        if (button is null || owner is null) return OwnedButtonStartAdmission.Accept();
        return owner.CaptureOwnedButtonStartAdmission(button, this with { Owner = owner });
    }
}
internal readonly record struct OwnedButtonInputPressAdmission(UiElement Owner, object Receipt);
internal readonly record struct OwnedButtonStartAdmission(bool Accepted, object? Receipt)
{
    internal static OwnedButtonStartAdmission Accept(object? receipt = null) => new(true, receipt);
    internal static OwnedButtonStartAdmission Refuse() => new(false, null);
    internal object? ContinuingInputPressAdmission =>
        Receipt is OwnedButtonInputPressAdmission ? Receipt : null;

    internal bool IsCurrent(UiElement? owner, Button? button)
    {
        if (owner is null) return true;
        if (!Accepted || button is null) return false;
        if (Receipt is OwnedButtonInputPressAdmission continuing)
            return ReferenceEquals(continuing.Owner, owner);
        if (Receipt is not { } receipt) return true;
        return owner.IsOwnedButtonStartStateCurrent(button, receipt);
    }
}

internal enum DisableRevisionDependencyContext
{
    Direct,
    LabelTarget
}

internal enum FocusReconciliationStage
{
    ReconcileBeforeRetirement,
    PublishAfterPlacement
}

internal enum FocusReconciliationResult
{
    Continue,
    PreserveExactFocus,
    Superseded
}

internal enum FocusInputCancellationResult
{
    NotApplicable,
    Completed,
    Superseded
}

/// <summary>A styled UI-tree node that can contain elements and text runs.</summary>
/// <remarks>Tree attachment assigns an owning thread. Read and change an attached element on that thread.</remarks>
public class UiElement : UiNode
{
    private bool _isTabStop = true;
    private bool _keyboardActivation;
    private StyleSheet[] _componentStyleSheets = [];
    private static readonly StyleProperty<RgbaColor?>[] BorderColorProperties =
    [
        LayoutProperties.BorderLeftColor,
        LayoutProperties.BorderRightColor,
        LayoutProperties.BorderTopColor,
        LayoutProperties.BorderBottomColor
    ];

    internal virtual string TestingControlKind => GetType().Name;

    /// <summary>Sets CSS defaults owned by this control and its descendants.</summary>
    /// <remarks>Applications can override ordinary defaults with their own style sheets.</remarks>
    /// <param name="styleSheets">The shared immutable sheets to apply within this element's subtree.</param>
    /// <exception cref="ArgumentNullException"><paramref name="styleSheets"/> is null.</exception>
    /// <exception cref="ArgumentException">A sheet is null.</exception>
    protected void SetComponentStyleSheets(IReadOnlyList<StyleSheet> styleSheets)
    {
        SetComponentStyleSheetsCore(styleSheets);
    }

    internal IReadOnlyList<StyleSheet> ComponentStyleSheets => _componentStyleSheets;

    internal void SetComponentStyleSheetsCore(IReadOnlyList<StyleSheet> styleSheets)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(styleSheets);
        if (IsDisposed) throw new ObjectDisposedException(GetType().Name);

        var sheets = new List<StyleSheet>(styleSheets.Count);
        for (int index = 0; index < styleSheets.Count; index++)
        {
            StyleSheet sheet = styleSheets[index] ?? throw new ArgumentException(
                "Component style sheets cannot contain null.", nameof(styleSheets));
            if (sheet.Rules.Count != 0) sheets.Add(sheet);
        }
        StyleSheet[] snapshot = sheets.ToArray();

        bool unchanged = _componentStyleSheets.Length == snapshot.Length;
        for (int index = 0; unchanged && index < snapshot.Length; index++)
            unchanged = ReferenceEquals(_componentStyleSheets[index], snapshot[index]);
        if (unchanged) return;

        _componentStyleSheets = snapshot;
        if (!OwnerThreadId.HasValue) return;

        MarkComponentStylesOnRoot();
        NotifyChanged(UiChangeKind.Style);
    }

    private void MarkComponentStylesOnRoot()
    {
        if (_componentStyleSheets.Length != 0 && FindOwnerRoot(this) is { } root)
            root.MayHaveComponentStyleSheets = true;
    }

    internal sealed record LocalStyleMutationBatch(UiElement Element, int? StartOwnerThreadId, long StartAttachmentVersion,
        UiElement? StartParent, long StartParentLinkRevision, int? EndOwnerThreadId, long EndAttachmentVersion,
        UiElement? EndParent, long EndParentLinkRevision, long StartRevision, long EndRevision,
        IReadOnlyList<LocalStyleMutation> Mutations, int MutationCount);

    internal sealed class LocalGeometryStyleNotification(UiElement origin, IReadOnlyList<LocalStyleMutationBatch> batches,
        bool isComplete = true)
    {
        internal UiElement Origin { get; } = origin;
        internal IReadOnlyList<LocalStyleMutationBatch> Batches { get; } = batches;
        internal bool IsComplete { get; private set; } = isComplete;
        internal void MarkComplete() => IsComplete = true;
    }

    private string? _tag;
    private string? _id;
    private int _tableColumnSpan = 1;
    private int _tableRowSpan = 1;
    private readonly HashSet<string> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<object, IEffectiveStyle> _effective = new(ReferenceEqualityComparer.Instance);
    private List<IStyleProperty>? _cssVariableProperties;
    private readonly HashSet<IStyleProperty> _automaticMargins = new(ReferenceEqualityComparer.Instance);
    private IStyleDeclaration[]? _installedFrameworkStyleDefaults;
    private bool _discoverFrameworkLayoutProperties;
    private CornerValues<EffectiveStyle<double>?> _radiusPresentations;
    private CornerValues<RadiusTransitionRecord?> _radiusTransitions;
    private CornerValues<double> _committedRadiusTargets;
    private CornerValues<StyleSource> _committedRadiusSources;
    private CornerValues<bool> _hasCommittedRadiusTargets;
    private EffectiveStyle<RgbaColor?>? _backgroundPresentation;
    private BackgroundColorTransitionRecord _backgroundTransition;
    private RgbaColor? _committedBackgroundTarget;
    private StyleSource _committedBackgroundSource;
    private bool _hasCommittedBackgroundTarget;
    private bool _backgroundColorCascadeImportant;
    private bool _committedBackgroundImportant;
    private AdditionalTransitionState? _additionalTransitionState;
    private RgbaColor _presentedBorderColor;
    private PresentedStyleValues? _presentedStyleValues;
    private bool _hasPresentedStyleBaseline;
    private bool _hovered, _active, _focused, _focusVisible, _enabled = true;
    private bool _isClickable;
    private EventHandler? _click;
    private object? _bindingVisibilityOwner;
    private bool _disablesChildrenWhenDisabled;
    internal bool ExcludeFromPointerSelfHit { get; set; }
    private long _inputPressIdentity;
    private bool _inputPressActive, _inputPressCompletionConsumed, _inputPressPressed;
    private long _extensionInvalidationRevision;
    private readonly bool _hasCustomContentDrawing;
    private readonly bool _hasCustomContentMeasurement;
    private (EventArgs Args, Action Deliver)? _extensionEventDelivery;
    private EventHandler<UiPointerWheelEventArgs>? _pointerWheel;
    private object? _pendingHorizontalScrollOffsetToken;
    internal virtual bool ParticipatesInLayoutPreparation => false;
    internal virtual object? PrepareLayoutCandidateAdjustment(BlockLayoutResult? previous, BlockLayoutResult candidate,
        Control? focusedControl, UiElement? physicalOwner, object? physicalToken) => null;
    internal virtual void ClearLayoutCandidateAdjustment(object token) { }
    internal virtual bool PrepareLayout() => false;
    internal virtual bool CanReuseSettledScrollLayout(Control? focusedControl, long focusedAttachment) => false;
    internal virtual bool HasPendingLayoutStyleReuse => false;
    internal virtual bool AllowsAllocatedViewportHeight(UiElement child) => false;
    internal virtual bool TryGetAllocatedLength(StyleProperty<LayoutLength> property, out LayoutLength value)
    { value = default; return false; }
    internal virtual bool TryGetAllocatedLength(StyleProperty<LayoutLength> property, bool hasOwnedHeightAssignment, out LayoutLength value) =>
        TryGetAllocatedLength(property, out value);
    internal virtual UiElement? GetLayoutChildHeightOwner(double? definiteContentHeight) => null;
    internal virtual double? GetAllocatedChildParentContentHeight(UiElement parent, UiElement child,
        double availableParentContentHeight) => null;
    internal virtual void ValidateAdmittedLayout() { }
    internal virtual bool TryArrangeLayoutChildren(double contentWidth, double? definiteContentHeight,
        BlockLayout.OwnedChildBuilder children, out double naturalHeight)
    { naturalHeight = 0; return false; }
    internal virtual UiElement? PassiveInputOwner => null;
    internal virtual bool TryGetIntrinsicContentWidths(Func<UiElement, (double Min, double Max)> measureChild,
        out (double Min, double Max) widths)
    { widths = default; return false; }
    internal virtual LogicalBounds? GetOwnedLayoutChildClip(LogicalBounds contentBounds) => null;
    internal static bool IsPassiveInputDescendant(UiElement element)
    {
        for (UiNode? parent = element.Parent; parent is not null; parent = parent.Parent)
            if (parent is UiElement owner && ReferenceEquals(owner.PassiveInputOwner, owner)) return true;
        return false;
    }
    internal virtual void ObserveLayoutPreparationChange(UiNode? origin, UiChangeKind kind,
        bool classifiedReentry, bool rootAllowsPendingReuse) { }
    internal virtual LayoutPreparationStyles GetPreparedLayoutStyles() =>
        new(this, Array.Empty<StyleResolver.StructuralReuseCandidate>(), false);
    internal virtual void AcceptPreparedLayout() { }
    internal virtual void DiscardPreparedLayout() { }
    internal virtual UiElement? ResolvePressTarget() => IsClickable ? this : null;
    internal virtual UiElement? ResolveInputFocusTarget() => HasDirectKeyboardAction ? this : null;
    internal bool HasDirectKeyboardAction => this is not Control && KeyboardActivation && IsClickable &&
        ReferenceEquals(ResolvePressTarget(), this);
    internal virtual bool IsOrdinaryFormActionCandidate => HasDirectKeyboardAction;
    internal virtual bool IsTabTraversalCandidate => HasDirectKeyboardAction;
    internal virtual bool IsTabTraversalStop => IsTabStop;
    internal virtual UiElement ResolveTabFocusCandidate() => this;
    internal virtual UiElement? ResolveLogicalFocusOwner() => null;
    internal virtual UiElement? ResolveFocusedInputOwner() => null;
    internal virtual UiElement? ResolveOwnedButtonLogicalFocusTarget(Button button) => null;
    // Selector and drawing state is reported by owners independently of Root input admission.
    internal virtual bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    { enabled = false; return false; }
    internal virtual void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add) { }
    internal virtual bool TryCollectScrollBarDisableDependencies(ScrollBar bar, Action<UiElement> add) => false;
    internal virtual bool OwnsScrollBarViewport(ScrollViewport viewport) => false;
    internal virtual IScrollBarViewportOperation? BeginScrollBarViewportOperation(ScrollBar bar,
        long inputRevision, long focusRevision, long interactionGeneration) => null;
    internal virtual bool TryGetScrollInputEnabled(UiElement scrollPart, ControlCoordinator coordinator, out bool enabled)
    { enabled = true; return false; }
    internal bool IsScrollInputEnabled(ControlCoordinator coordinator)
    {
        if (this is ScrollViewport viewport && (viewport.IsDisposed || !viewport.IsEnabled)) return false;
        if (!ControlEnabledState.AreParticipatingOwnersEnabled(this)) return false;
        for (UiNode? node = this; node is not null; node = node.Parent)
            if (node is UiElement owner && owner.TryGetScrollInputEnabled(this, coordinator, out bool enabled))
                return enabled;
        return true;
    }
    internal virtual UiElement? ResolveOwnedButtonInputFocusTarget(Button button) => button;
    internal virtual bool OwnsInputPart(Control part) => false;
    internal virtual OwnedButtonStartAdmission CaptureOwnedButtonStartAdmission(Button button,
        OwnedButtonPressStart admission)
    {
        if (admission.Coordinator is { } root && CaptureOwnedButtonInputPressAdmission(button, root,
            admission.Pointer, admission.X, admission.Y, admission.AdmissionShift, admission.AdmissionControl,
            admission.Alt, admission.Super) is { } receipt)
            return OwnedButtonStartAdmission.Accept(new OwnedButtonInputPressAdmission(this, receipt));
        return OwnedButtonStartAdmission.Accept();
    }

    internal virtual bool ShouldPreserveOwnedButtonPointerFocus(Button button, Control? currentFocus) => false;
    internal virtual bool IsOwnedButtonStartStateCurrent(Button button, object admission) => false;
    internal virtual object? CapturePrivateInputState(Control part) => null;
    internal virtual bool IsPrivateInputStateCurrent(Control part, object receipt) => false;
    internal virtual void ClearPrivateInputState(object receipt) { }
    internal virtual bool HandleOwnedPartFocusLeaving(Control part, ControlCoordinator.NumericFocusDisposition disposition,
        Control? nextFocusTarget) => false;
    internal virtual void NotifyFocusChanged() { }
    internal virtual void NotifyOwnedPartFocusChanged(bool focused) { }
    internal virtual bool HasPrivateInputFocusDeparture => false;
    internal virtual void NotifyOwnedInputFocusLeaving(ControlCoordinator.NumericFocusDisposition disposition,
        Control? nextFocusTarget) { }
    internal virtual void NotifyPartFocusChanged(Control part, bool focused) { }
    internal virtual void NotifyFocusTargetChanged(Control? target, bool replace) { }
    internal virtual void NotifyFocusTargetCommitted(Control? target) { }
    internal virtual object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start) => null;
    internal virtual PopupOpenRequest? PrepareOwnedButtonPopupOpen(Button button, long identity, object receipt,
        ControlCoordinator coordinator, long focusRevision) => null;
    internal virtual bool ReleaseOwnedButtonBeforePathCleanup(Button button, long identity, object receipt,
        ControlCoordinator root, ControlCoordinator.OwnedControlInputRetirement retirement) => false;
    internal virtual bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) => true;
    internal virtual bool UpdateOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object receipt, double x, double y) => false;
    internal virtual bool TryUpdateOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, bool pressed) => false;
    internal virtual bool TryAdvanceOwnedButtonPressRevision(Button button, long identity, object receipt,
        long previousRevision, long nextRevision) => true;
    internal virtual void NotifyOwnedButtonPressStarted(Button button, long identity, object receipt) { }
    internal virtual void ClearOwnedButtonPress(Button button, long identity, object receipt) { }
    internal virtual void ActivateOwnedButton(ControlCoordinator root, object receipt,
        ControlCoordinator.OwnedControlInputRetirement retirement,
        ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY) { }
    internal virtual bool TryCompleteOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, double? x, double? y) => false;
    internal virtual bool TryCancelOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, bool reconciliation) => false;
    internal virtual object? CaptureTabTraversalSnapshot(ControlCoordinator root, HashSet<Control> placed) => null;
    internal virtual object ResolveTabTraversalSnapshotIdentity() => this;
    internal virtual bool TryGetTabTraversalEntry(Control candidate, object snapshot, out TabTraversalEntry? entry)
    { entry = null; return false; }
    internal virtual Control CanonicalizeTabTraversalFocus(Control focused, object snapshot) => focused;
    internal virtual bool IsCurrentTabTraversalTarget(ControlCoordinator root, Control target, long attachment, object? snapshot) =>
        !target.IsDisposed && target.AttachmentVersion == attachment && target.IsTabTraversalStop;
    internal virtual bool TrySetFocusedTabTraversalTarget(ControlCoordinator root, Control target, long attachment,
        Func<bool> targetAuthority, long operationSerial, out object? ownerAdmission, out bool focusRequestCompleted)
    {
        ownerAdmission = null;
        focusRequestCompleted = false;
        return false;
    }
    internal virtual void RevealFocusedTabTraversalTarget(ControlCoordinator root, Control target,
        long attachment, object ownerAdmission) { }
    internal virtual bool NeedsTabTraversalTargetPreparation(Control candidate) => false;
    internal virtual Control? PrepareTabTraversalTarget(ControlCoordinator root) => null;
    internal virtual void EndOwnedButtonPress(Button button, long identity, object receipt) { }
    internal virtual bool TryChooseFocusPart(Control? current,
        Func<Control, Func<bool>, bool> choose)
    {
        Control? target = GetFocusTarget();
        if (target is null || !IsFocusTargetDescendant(target)) return false;

        bool IsCurrent()
        {
            if (!IsFocusTargetDescendant(target) || !IsInputEligible) return false;
            if (!ReferenceEquals(GetFocusTarget(), target)) return false;
            return IsFocusTargetDescendant(target);
        }
        return choose(target, IsCurrent);
    }
    internal virtual long FocusModelRevision => 0;
    internal virtual long FocusLifecycleRevision => 0;
    internal virtual bool IsFocusModelCurrent(long modelRevision, long lifecycleRevision) =>
        modelRevision == FocusModelRevision && lifecycleRevision == FocusLifecycleRevision;
    internal virtual bool IsCompositeFocusOwnerEnabled() => IsInputEligible;
    internal virtual bool TryCaptureFocusTarget(Control target, out Func<bool>? ownerCurrent,
        out Func<Control, Control>? prepareTarget)
    { ownerCurrent = null; prepareTarget = null; return false; }
    internal virtual bool IsLogicalFocusOwnerEnabled(bool isCurrentRootMember) => false;
    internal virtual bool TryPrepareCompositeFocusRequest(ControlCoordinator root, Func<bool> hostAuthority,
        out bool requestCompleted)
    { requestCompleted = false; return false; }
    internal virtual bool AreInputPartsEnabled => IsEnabled;
    internal virtual bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    { enabled = false; return false; }
    internal virtual bool IsTypeAheadFocusCandidate(Control focused, bool rootEligible) => false;
    internal virtual bool RequiresPreRefreshClosedTypeAhead => false;
    internal virtual Control? CapturePendingKeyboardNavigationTarget(ControlCoordinator coordinator) => null;
    internal virtual void RouteTypeAheadText(Control focused, string text) { }
    internal virtual void RouteClosedTypeAheadText(Control focused, string text, Func<bool> refreshRoot, Func<bool> rootCurrent)
    { if (refreshRoot() && rootCurrent()) RouteTypeAheadText(focused, text); }
    internal virtual bool OwnsPopupKeyboardTarget(Control focused) => false;
    internal virtual bool HandleClosedPopupKey(Control focused, ControlCoordinator coordinator, PopupKey key,
        bool repeat, bool shift, bool control, bool alt, bool super, out bool activationRequested)
    { activationRequested = false; return false; }
    internal virtual bool TryCreatePopupOpenRequest(Control focused, ControlCoordinator coordinator,
        out PopupOpenRequest? request)
    { request = null; return false; }
    internal virtual bool CompletePopupRequest(Control focused, ControlCoordinator coordinator,
        long expectedFocusRevision, out PopupOpenRequest? request)
    { request = null; return false; }
    internal virtual long PopupOpenRevision => -1;
    internal virtual bool IsCurrentPopupOpenRequest(PopupOpenRequest request) => request.IsPublicPopup;

    internal virtual IPopupSession CreatePopupSession(PopupOpenRequest request,
        PlainTextPreparer? prepareText, TextContentMeasurer? measureText, Action changed) =>
        throw new InvalidOperationException("This element does not own a popup session.");
    internal virtual bool IsCurrentLabelAssociationTarget(Control target) => ReferenceEquals(this, target);
    internal virtual Control? ResolveLabelAssociationFocusTarget() => this as Control;
    internal virtual bool SupportsDropDownTypeAhead => false;
    internal virtual bool IsDropDownPointerPressActive => false;
    internal virtual int DropDownChoiceCount => 0;
    internal virtual string GetDropDownChoiceCaption(int index) =>
        throw new InvalidOperationException("This element does not own dropdown choices.");
    internal virtual int DropDownSelectedIndex => -1;
    internal virtual bool TryCommitDropDownSelection(int index, long expectedRevision, long expectedAttachment,
        Func<bool> disableRevisionCurrent) => false;
    internal virtual IDisposable? RegisterPopupOpenCancellation(Action cancel) => null;
    internal virtual void ResetOwnedTypeAhead() { }
    internal virtual bool HandleCollectionPageNavigation(ControlCoordinator root, Control focused, bool forward,
        bool shift, bool control) => false;
    internal virtual void ObserveInputPointerTarget(Control? target, bool unmodified) { }
    internal virtual void ObserveInputPointerMove(double x, double y) { }
    /// <summary>Receives the current content-local pointer position while this element is the visible hit target.</summary>
    /// <param name="position">The pointer coordinates and current content size, in logical pixels.</param>
    protected internal virtual void ObserveResolvedPointerPosition(CustomControlPointerPosition position) { }
    /// <summary>Receives a change to whether the pointer is over this element.</summary>
    /// <param name="hovered"><see langword="true"/> when the element is under the pointer.</param>
    protected internal virtual void OnHoverChanged(bool hovered) { }
    internal virtual void InvalidatePendingInputActivation() { }
    internal virtual bool AllowsDescendantScrollBarKeyboardFocus => true;
    internal virtual bool HandleFocusedRangeKey(ControlCoordinator root, RangeControlKey key, bool isRepeat,
        bool shift, bool control, bool alt, bool super) => false;
    internal virtual MovementRepeatTarget GetMovementRepeatTarget(Control focusedPart, EditorKey key) =>
        MovementRepeatTarget.None;
    internal virtual MovementRepeatTarget GetMovementRepeatTarget(RangeControlKey key) => MovementRepeatTarget.None;
    internal virtual bool CanFocusOwnedButton(Button button) => true;
    internal virtual Control ResolveOwnedButtonTabTarget(Button button) => button;
    internal virtual bool IsOwnedButtonMenuBarHeaderCandidate(Button button) => true;
    internal virtual bool IsOwnedButtonFormDefaultCandidate(Button button) => true;
    internal virtual bool IsOwnedButtonSemanticallyActivatable(Button button) => false;
    internal virtual bool IsOwnedButtonEnabled(Button button) => true;
    internal virtual void RecordLogicalFocus(Control control) { }
    internal virtual void ClearLogicalFocus() { }
    internal virtual void ResetLogicalFocusTypeAhead() { }
    internal virtual void BindInputCoordinator(ControlCoordinator root) { }
    internal virtual void UnbindInputCoordinator(ControlCoordinator root, long attachmentVersion) { }
    internal virtual bool ParticipatesInPendingInputProcessing => false;
    internal virtual void ApplyPendingInputFocus(ControlCoordinator root) { }
    internal virtual void ReconcilePendingPartState(ControlCoordinator root) { }
    internal virtual FocusReconciliationResult ReconcileFocus(FocusReconciliationStage stage,
        ControlCoordinator root, object operation, bool afterLayout) => FocusReconciliationResult.Continue;
    internal virtual FocusReconciliationResult ReconcileOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority, bool afterLayout,
        bool inputCancellationCompleted) =>
        FocusReconciliationResult.Continue;
    internal virtual FocusReconciliationResult PrepareOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority) => FocusReconciliationResult.Continue;
    internal virtual FocusInputCancellationResult CancelInputForOrdinaryFocusIntent(ControlCoordinator root,
        Control source, long sourceAttachment, Action cancelInput) => FocusInputCancellationResult.NotApplicable;
    internal virtual bool OwnsFocusReconciliationSource(Control source) =>
        ReferenceEquals(source.ResolveLogicalFocusOwner(), this) || OwnsInputPart(source);
    internal virtual FocusInputCancellationResult CancelInputForFocusReconciliation(ControlCoordinator root,
        object operation, Action cancelInput) => FocusInputCancellationResult.NotApplicable;
    internal virtual bool IsFocusReconciliationOperationCurrent(object operation) => false;
    internal virtual void ClearFocusReconciliationOperation(object operation) { }
    internal virtual bool AllowsHorizontalScrollForBringIntoView(UiElement viewport) => true;
    internal virtual void RevealPendingInputTarget(ControlCoordinator root) { }
    internal virtual ControlDrawing? CaptureCompletedLayoutDrawing(BlockLayoutResult layout, LogicalBounds contentBounds,
        out LogicalBounds clip)
    {
        clip = default;
        return null;
    }
    internal virtual bool CanContinueInputPress(Control? proposedFocusTarget) => true;
    internal virtual bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) => true;
    internal virtual bool CanActivateInputPress(long identity, bool hasKeyboardFocus) => true;
    internal virtual void ClearInputPressAppearance(ControlCoordinator root) => SetInputPressAppearance(false);
    internal virtual bool TryBeginInputPressOwnerState(long identity) => true;
    internal virtual void OnInputPressEnding(long identity) { }
    internal bool HasInputPressIdentity(long identity) => _inputPressIdentity == identity;
    internal bool IsInputPressActive(long identity) => _inputPressIdentity == identity && _inputPressActive;
    internal bool IsInputPressEnded(long identity) => _inputPressIdentity == identity && !_inputPressActive;
    internal bool IsInputPressCompletionConsumed(long identity) => _inputPressIdentity == identity && _inputPressCompletionConsumed;
    internal void EndCurrentInputPress()
    {
        EndInputPress(_inputPressIdentity);
    }
    internal bool IsInputPressPressed { get { VerifyOwnerThread(); return _inputPressPressed; } }
    internal bool HasPristineInputPressState => _inputPressIdentity == 0 && !_inputPressActive &&
        !_inputPressCompletionConsumed && !_inputPressPressed;
    internal bool IsCurrentInputPressCompletion(long identity) => _inputPressIdentity == identity &&
        !_inputPressActive && _inputPressCompletionConsumed;
    internal bool TryConsumeInputPress(long identity)
    {
        if (_inputPressIdentity != identity || _inputPressActive || _inputPressCompletionConsumed) return false;
        _inputPressCompletionConsumed = true;
        return true;
    }
    internal bool TryRetireAndConsumeInputPress(long identity)
    {
        if (_inputPressIdentity != identity || !_inputPressActive || _inputPressCompletionConsumed) return false;
        _inputPressActive = false;
        _inputPressCompletionConsumed = true;
        return true;
    }
    internal bool SetInputPressAppearance(bool pressed)
    {
        VerifyOwnerThread();
        if (_inputPressPressed == pressed) return false;
        _inputPressPressed = pressed;
        NotifyChanged(UiChangeKind.State);
        return true;
    }
    internal void ResetInputPressStateForDisposal()
    {
        _inputPressIdentity = 0;
        _inputPressActive = false;
        _inputPressCompletionConsumed = false;
        _inputPressPressed = false;
    }
    internal virtual bool IsCollectionActivationAllowed => true;
    internal virtual bool IsPrimaryActionHitTarget => true;
    internal virtual bool TryGetTextInputRevision(out long revision) { revision = 0; return false; }
    internal virtual bool BlocksPrivateTextRepeat(Control part, EditorKey? action) => false;
    internal virtual object? CapturePrivateTextKeyState(Control part) => null;
    internal virtual bool IsPrivateTextKeyStateCurrent(Control part, object? admission) => admission is null;
    internal virtual object? CapturePrivateTextClipboardState(Control part) => null;
    internal virtual bool IsPrivateTextClipboardStateCurrent(Control part, object? admission) => admission is null;
    internal virtual bool TryCollectPrivateTextDisableDependencies(Control part, ISet<UiElement> dependencies) => false;
    internal virtual bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut) => false;
    internal virtual bool HandleFocusedClipboardCommand(ControlCoordinator root, Control focusedPart, EditorKey key,
        Action<Action<string?, string?>>? readClipboard, Func<string, string?>? writeClipboard,
        Func<bool>? stillAdmissible) => false;
    internal virtual bool HandlePointerWheel(ControlCoordinator root, double x, double y, double horizontal, double vertical,
        bool shift) => false;
    internal virtual bool HandlePointerWheelDistance(ControlCoordinator root, double x, double y,
        double horizontalDistance, double verticalDistance, bool shift) => false;
    internal virtual bool HandlePriorityCommandKey(Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super) => false;
    internal virtual UiElement? ResolvePublicHitOwner(Control hit) => null;
    internal virtual UiElement? ResolveMiddleClickSelfFallback() => null;
    internal virtual bool AcceptsNativeTextModifiers(bool control, bool alt) => false;
    internal virtual bool AcceptsTextRepeat(string? text, EditorKey? action) => false;
    internal virtual bool AcceptsKeymapText(bool shortcut, bool levelThree, bool alt, bool super,
        out bool usesLevelThree) { usesLevelThree = false; return false; }
    internal virtual bool ApplyTextRepeat(string? text, EditorKey? action, bool shift,
        out TextSelectionChangedEventArgs? selectionChange) { selectionChange = null; return false; }
    internal virtual void PublishTextSelectionChange(TextSelectionChangedEventArgs? selectionChange) { }
    internal virtual object? CaptureInputPressAdmission(ControlCoordinator root, bool pointer, double? x, double? y,
        bool shift, bool control, bool alt, bool super) => null;
    internal virtual bool IsInputPressAdmissionCurrent(object? admission, ControlCoordinator root, bool afterFocus) => admission is null;
    internal virtual bool TryHandleInputPressWithoutCapture(object? admission, ControlCoordinator root) => false;
    internal virtual object? CaptureOwnedButtonInputPressAdmission(Button button, ControlCoordinator root,
        bool pointer, double? x, double? y, bool shift, bool control, bool alt, bool super) =>
        CaptureInputPressAdmission(root, pointer, x, y, shift, control, alt, super);
    internal virtual bool IsOwnedButtonInputPressAdmissionCurrent(Button button, object admission,
        ControlCoordinator root, bool afterFocus) => IsInputPressAdmissionCurrent(admission, root, afterFocus);
    internal virtual bool TryHandleOwnedButtonInputPressWithoutCapture(Button button, object admission,
        ControlCoordinator root) => TryHandleInputPressWithoutCapture(admission, root);
    internal virtual void BeginOwnedInputPress(ControlCoordinator root, long identity, ControlCoordinator.InputOwner owner,
        InputPressRootStamp rootStamp, object? admission, OwnedButtonPressStart? buttonStart) =>
        BeginInputPress(identity);
    internal virtual void UpdateOwnedInputPress(ControlCoordinator root, long identity, bool pressed)
    {
        VerifyOwnerThread();
        if (IsInputPressActive(identity)) SetInputPressAppearance(pressed);
    }
    internal virtual bool TryAdvanceInputPressRootStamp(long identity, InputPressRootStamp previous, InputPressRootStamp current) => true;
    internal virtual bool TryCompleteOwnedInputPress(ControlCoordinator root, long identity, double? x, double? y) => false;
    internal virtual bool TryCancelOwnedInputPress(ControlCoordinator root, long identity, bool reconciliation) => false;
    internal void BeginInputPress(long identity)
    {
        VerifyOwnerThread();
        _inputPressIdentity = identity;
        _inputPressActive = true;
        _inputPressCompletionConsumed = false;
        if (!TryBeginInputPressOwnerState(identity)) _inputPressActive = false;
    }
    internal void EndInputPress(long identity)
    {
        VerifyOwnerThread();
        if (!IsInputPressActive(identity)) return;
        OnInputPressEnding(identity);
        if (IsInputPressActive(identity)) _inputPressActive = false;
    }
    internal virtual void EndInputPressForCancellation(long identity) => EndInputPress(identity);
    internal virtual void ActivateInputPress(long identity, CustomControlPointerPosition? pointerPosition) =>
        DispatchDirectClick();

    internal void DispatchDirectClick() => OnClick(EventArgs.Empty);
    internal virtual bool IsPointerGestureCurrent(long identity, InputPressRootStamp rootStamp) => false;
    internal virtual Control? ResolvePointerGestureTarget() => null;
    internal virtual long PointerInteractionRevision => 0;
    internal virtual object? PointerGeometryIdentity => null;
    internal virtual double PointerHorizontalScroll => 0;
    internal virtual double PointerVerticalScroll => 0;
    internal virtual bool IsPointerGeometryPreparationCurrent(long inputRevision) => true;
    internal virtual long GetPointerGestureIdentity(long pressIdentity, long interactionGeneration) => pressIdentity;
    internal virtual bool IsPointerGestureAdmissionCurrent(long revision) => PointerInteractionRevision == revision;
    internal virtual bool IsPointerGestureBeginCurrent(long revision) => true;
    internal virtual object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root) => null;
    internal virtual bool TryGetOwnedPointerOperationFocusTarget(Control target, object admission,
        ControlCoordinator root, out Control? focusTarget)
    { focusTarget = null; return false; }
    internal virtual Control? GetOwnedPointerOperationDisableTarget(Control target, object admission) => null;
    internal virtual bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => false;
    internal virtual bool IsOwnedPointerOperationAdmissionCurrentAfterFocus(Control target, object admission,
        ControlCoordinator root) => IsOwnedPointerOperationAdmissionCurrent(target, admission, root);
    internal virtual bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    { token = null; return false; }
    internal virtual bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState capture, ControlCoordinator root) => false;
    internal virtual void AbandonOwnedPointerOperationBegin(object admission, object token,
        ControlCoordinator root) { }
    internal virtual bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true) => false;
    internal virtual bool OwnsPointerOperationToken(object token) => false;
    internal virtual bool LeaveOwnedPointerOperation(object token, ControlCoordinator root) => false;
    internal virtual bool SuppressFocusTraversalAndPointerWheel(object token) => false;
    internal virtual bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root) => false;
    internal virtual bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    { reservation = null; return false; }
    internal virtual bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root) => false;
    internal virtual bool OwnsPointerOperationLifecycleToken(object token) => false;
    internal virtual bool CancelPointerOperationOnFocusDeparture(object token, UiElement? nextFocus) => false;
    internal virtual bool CancelPointerOperationForEscape(object token) => false;
    internal virtual bool CancelPointerOperationDuringPreparation(object token) => false;
    internal virtual bool CancelPointerOperationForCompetingInput(object token) => false;
    internal virtual bool OwnsPointerOperationButtonState(object token) => false;
    internal virtual bool CancelOwnedPointerOperation(object token, ControlCoordinator root,
        bool reconciliation) => false;
    internal virtual bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root) => false;
    internal virtual bool IsOwnedPointerOperationCandidateCurrent(object token, BlockLayoutResult candidate,
        ControlCoordinator root) => true;
    internal virtual bool RefreshOwnedPointerOperation(object token, ControlCoordinator root) => false;
    internal virtual bool CanUseTextPointerAutoScroll() => false;
    internal virtual bool AllowsDescendantTextPointerAutoScroll(Control part) => true;
    internal virtual bool IsPointerWithinContent(double x, double y, LogicalBounds bounds) => false;
    internal virtual PointerClickInfo? PreparePointerClickInfo(PointerClickInfo? clickInfo, double x, double y,
        LogicalBounds bounds, LogicalBounds clip, bool unmodified) => null;
    internal virtual void ClearWordClickHistory() { }
    internal virtual PointerWordClickCandidate? TakePointerWordClickCandidate() => null;
    internal virtual bool HasPointerWordClickCandidate => false;
    internal virtual void BeginPointerSelectionGesture(long identity) { }
    internal virtual void ClearPointerSelectionGesture(long identity) { }
    internal virtual bool RefreshAfterPointerInteractionRelease => false;
    internal virtual bool CompletePointerInteractionRelease(long identity, double x, double y,
        LogicalBounds? currentWordBounds, bool primaryReleaseHit, Func<bool> completionCurrent,
        Func<bool>? releaseContentCaptureBeforeClick = null) =>
        CompletePointerGesture(identity, completionCurrent);
    internal virtual bool BeginPointerInteraction(long identity,
        InputPressRootStamp rootStamp, double x, double y, LogicalBounds bounds,
        Func<bool> rootAdmission, Func<bool> gestureCurrent, Action publishActivePath,
        Func<LogicalBounds> resolveCurrentBounds,
        PointerClickInfo? clickInfo = null, bool extendSelection = false, LogicalBounds? clip = null,
        bool wordClickSecondClick = false)
    {
        VerifyOwnerThread();
        if (!rootAdmission()) return false;

        publishActivePath();
        if (!rootAdmission()) return false;

        LogicalBounds currentBounds = resolveCurrentBounds();
        return BeginPointerGesture(identity, rootStamp, x, y, currentBounds,
            gestureCurrent, clickInfo, extendSelection, clip) && gestureCurrent();
    }
    internal virtual bool MovePointerInteraction(long identity, Func<InputPressRootStamp> captureRootStamp,
        double x, double y, double windowX, double windowY, LogicalBounds bounds, Action prepareGeometry, Func<bool> preparationCurrent,
        Func<InputPressRootStamp, bool> gestureCurrent, Func<bool> globalLayoutStable, Action refreshRoot)
    {
        object? geometry = PointerGeometryIdentity;
        double horizontalScroll = PointerHorizontalScroll, verticalScroll = PointerVerticalScroll;
        long inputRevision = PointerInteractionRevision;
        prepareGeometry();
        if (!IsPointerGeometryPreparationCurrent(inputRevision) || !preparationCurrent()) return false;
        InputPressRootStamp rootStamp = captureRootStamp();
        bool stable = ReferenceEquals(geometry, PointerGeometryIdentity) &&
            horizontalScroll == PointerHorizontalScroll && verticalScroll == PointerVerticalScroll && globalLayoutStable();
        bool changed = UpdatePointerGesture(identity, rootStamp, x, y, windowX, windowY, bounds,
            () => gestureCurrent(rootStamp));
        if (!IsPointerGestureCurrent(identity, rootStamp) || !gestureCurrent(rootStamp)) return false;
        if (changed || !stable) refreshRoot();
        return true;
    }
    internal virtual void PreparePointerGeometry(LogicalBounds bounds, TextBoxGeometryPreparer? prepareTextBox,
        TextEditorGeometryPreparer? prepareEditor, Func<bool> rootCurrent) { }
    internal virtual bool BeginPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        LogicalBounds bounds, Func<bool> continuationCurrent, PointerClickInfo? clickInfo = null,
        bool extendSelection = false, LogicalBounds? clip = null) => false;
    internal virtual bool HasPointerWordClickPress(long identity) => false;
    internal virtual bool TryAdvancePointerGestureRevisions(long identity, InputPressRootStamp previousRootStamp,
        InputPressRootStamp currentRootStamp) => false;
    internal virtual bool UpdatePointerGesture(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, double windowX, double windowY, LogicalBounds bounds,
        Func<bool> continuationCurrent) => false;
    internal virtual bool PreparePointerGestureRelease(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, double windowX, double windowY, LogicalBounds bounds) => false;
    internal virtual bool CompletePointerGesture(long identity, Func<bool> continuationCurrent) => false;
    internal virtual void CancelPointerGesture(long identity) { }
    internal string? AuthoredMenuLayoutRole { get; set; }
    private long _disableRevision;
    private long _dragEligibilityRevision;
    private OverflowMode _committedOverflowY;
    private OverflowMode _committedOverflowX;
    private double _scrollExtentX, _scrollExtentY, _scrollViewportWidth, _scrollViewportHeight, _scrollOffsetX, _scrollOffsetY, _candidateScrollOffsetX, _candidateScrollOffsetY;
    private bool _hasCandidateScrollOffsetX;
    private List<LocalStyleMutation>? _localStyleMutationCapture;
    private long _localStyleMutationCaptureStart;
    private int? _localStyleCaptureOwnerThreadId;
    private long _localStyleCaptureAttachment;
    private UiElement? _localStyleCaptureParent;
    private long _localStyleCaptureParentLinkRevision;
    private LocalGeometryStyleNotification? _activeLocalGeometryStyleNotification;
    private bool _activeLocalGeometryStyleNotificationPoisoned;
    private LocalStyleMutation? _pendingNotifyingLocalStyleMutation;

    /// <summary>Creates a detached element with empty inline and local styles.</summary>
    public UiElement()
    {
        Type elementType = GetType();
        _hasCustomContentDrawing = OverridesUiElementSlot(elementType, nameof(BuildContentDrawing),
            typeof(CustomControlPaintInput), typeof(CustomDrawingBuilder));
        _hasCustomContentMeasurement = OverridesUiElementSlot(elementType, nameof(MeasureIntrinsicContent),
            typeof(CustomControlMeasureInput));
        InlineStyle.SetOwner(OnStyleChanged, VerifyOwnerThread);
        LocalStyle.SetOwner(OnStyleChanged, VerifyOwnerThread, OnLocalStyleValueChanged, AllowsLegacyFontFamilyOverride, OnLocalStyleMutation);
    }

    private static bool OverridesUiElementSlot(Type elementType, string name, params Type[] parameterTypes)
    {
        var method = elementType.GetMethod(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null, parameterTypes, modifiers: null);
        return method is { IsVirtual: true } && method.DeclaringType != typeof(UiElement) &&
            method.GetBaseDefinition().DeclaringType == typeof(UiElement);
    }

    /// <summary>Gets or sets the element's optional tag used by style selectors.</summary>
    public string? Tag { get { VerifyOwnerThread(); return _tag; } set { VerifyOwnerThread(); if (_tag == value) return; _tag = value; NotifyChanged(UiChangeKind.Style); } }
    private bool IsClickableCore => _isClickable || _click is not null;

    /// <summary>Gets or sets whether this element completes a direct keyboard action.</summary>
    /// <remarks>This setting does not create an action. A direct action also needs <see cref="IsClickable"/>.</remarks>
    protected internal bool KeyboardActivation
    {
        get
        {
            VerifyOwnerThread();
            return _keyboardActivation;
        }
        protected set
        {
            VerifyOwnerThread();
            if (_keyboardActivation == value) return;
            _keyboardActivation = value;
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets whether this element participates in sequential Tab navigation.</summary>
    /// <remarks>The default is <see langword="true"/>. This setting does not by itself make an element focusable.</remarks>
    public bool IsTabStop
    {
        get
        {
            VerifyOwnerThread();
            return GetTabStop();
        }
        set
        {
            VerifyOwnerThread();
            SetTabStop(value);
        }
    }

    internal virtual bool GetTabStop() => _isTabStop;

    internal virtual void SetTabStop(bool value)
    {
        if (_isTabStop == value) return;
        _isTabStop = value;
        OnTabStopChanged();
    }

    internal virtual void OnTabStopChanged() => NotifyChanged(UiChangeKind.State);

    /// <summary>Gets whether this element has an action for a completed click.</summary>
    /// <remarks>A <see cref="Click"/> subscription contributes to the element's action state while at least one handler remains. Derived elements can retain their own action choice; this does not replace a specialised control's input or focus route.</remarks>
    /// <exception cref="NotSupportedException">The element is inside passive ListBox content and the value is <see langword="true"/>.</exception>
    protected internal bool IsClickable
    {
        get
        {
            VerifyOwnerThread();
            return IsClickableCore;
        }
        protected set
        {
            VerifyOwnerThread();
            if (_isClickable == value) return;
            if (value && IsPassiveInputDescendant(this))
                throw new NotSupportedException("Passive ListBox content cannot become clickable.");

            bool wasClickable = IsClickableCore;
            _isClickable = value;
            NotifyClickabilityChanged(wasClickable, IsClickableCore);
        }
    }

    /// <summary>Occurs after this element completes an accepted click action.</summary>
    /// <remarks>Subscribe and remove handlers on the owning UI thread. The event is raised by the element that owns the completed action; child actions do not bubble to their parents.</remarks>
    /// <exception cref="NotSupportedException">The element is inside passive ListBox content.</exception>
    public event EventHandler? Click
    {
        add
        {
            VerifyOwnerThread();
            if (value is null) return;
            if (IsPassiveInputDescendant(this))
                throw new NotSupportedException("Passive ListBox content cannot become clickable.");

            bool wasClickable = IsClickableCore;
            _click += value;
            NotifyClickabilityChanged(wasClickable, IsClickableCore);
        }
        remove
        {
            VerifyOwnerThread();
            if (value is null) return;

            bool wasClickable = IsClickableCore;
            _click -= value;
            NotifyClickabilityChanged(wasClickable, IsClickableCore);
        }
    }

    /// <summary>Raises <see cref="Click"/> after an accepted click action.</summary>
    /// <param name="args">The activation event arguments.</param>
    protected virtual void OnClick(EventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _click?.Invoke(this, args);
    }

    private void NotifyClickabilityChanged(bool wasClickable, bool isClickable)
    {
        if (wasClickable == isClickable) return;
        if (!isClickable)
        {
            long retiringIdentity = _inputPressIdentity;
            if (IsInputPressActive(retiringIdentity))
            {
                EndInputPressForCancellation(retiringIdentity);
                if (IsInputPressEnded(retiringIdentity)) _inputPressPressed = false;
            }
        }
        NotifyChanged(UiChangeKind.State);
    }

    internal void ClearClickSubscribers() => _click = null;

    /// <summary>Gets or sets the element's optional identifier used by selectors and lookups.</summary>
    /// <exception cref="InvalidOperationException">The identifier is already used within this element's root or UI-instance scope.</exception>
    public string? Id
    {
        get { VerifyOwnerThread(); return _id; }
        set
        {
            VerifyOwnerThread();
            if (_id == value) return;
            UiNode.ValidateIdChange(this, value);
            _id = value;
            NotifyChanged(UiChangeKind.Style);
        }
    }
    /// <summary>Gets a read-only snapshot of the element's class names.</summary>
    public IReadOnlyCollection<string> Classes { get { VerifyOwnerThread(); return Array.AsReadOnly(_classes.ToArray()); } }
    internal bool HasClass(string className) { VerifyOwnerThread(); return _classes.Contains(className); }
    internal bool HasClassIgnoringAsciiCase(string className)
    {
        VerifyOwnerThread();
        foreach (var candidate in _classes)
            if (EqualsIgnoringAsciiCase(candidate.AsSpan(), className.AsSpan())) return true;
        return false;
    }
    private static bool EqualsIgnoringAsciiCase(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
        {
            var a = left[i]; var b = right[i];
            if (a is >= 'A' and <= 'Z') a = (char)(a + ('a' - 'A'));
            if (b is >= 'A' and <= 'Z') b = (char)(b + ('a' - 'A'));
            if (a != b) return false;
        }
        return true;
    }
    /// <summary>Gets declarations authored directly on this element through inline-style operations.</summary>
    public InlineStyle InlineStyle { get; } = new();
    /// <summary>Gets local style overrides used by imperative properties on controls.</summary>
    public LocalStyle LocalStyle { get; } = new();
    internal bool HasBindingVisibilityHide => _bindingVisibilityOwner is not null;
    internal void SetBindingVisibility(object owner, bool visible)
    {
        VerifyOwnerThread();
        if (visible)
        {
            if (!ReferenceEquals(_bindingVisibilityOwner, owner)) return;
            _bindingVisibilityOwner = null;
            NotifyChanged(UiChangeKind.Style);
            return;
        }

        bool wasHidden = _bindingVisibilityOwner is not null;
        if (ReferenceEquals(_bindingVisibilityOwner, owner)) return;
        _bindingVisibilityOwner = owner;
        if (!wasHidden) NotifyChanged(UiChangeKind.Style);
    }
    internal void ReleaseBindingVisibility(object owner)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_bindingVisibilityOwner, owner)) return;
        _bindingVisibilityOwner = null;
        NotifyChanged(UiChangeKind.Style);
    }
    /// <summary>Gets whether the element is currently under the pointer.</summary>
    public bool IsHovered { get { VerifyOwnerThread(); return _hovered; } }
    /// <summary>Gets whether the element is in its active input state.</summary>
    public bool IsActive { get { VerifyOwnerThread(); return _active; } }
    /// <summary>Gets whether the element currently owns input focus.</summary>
    public bool IsFocused { get { VerifyOwnerThread(); return _focused; } }
    internal bool IsFocusVisible { get { VerifyOwnerThread(); return _focusVisible; } }
    internal virtual bool IsPressedForContentDrawing => IsActive;
    /// <summary>Gets or sets this element's own enabled state.</summary>
    /// <remarks>A disabled composite that sets <see cref="DisablesChildrenWhenDisabled"/> blocks input to its descendants even when their local <see cref="IsEnabled"/> is <see langword="true"/>. Enabling the composite preserves each child's own setting.</remarks>
    public bool IsEnabled
    {
        get { VerifyOwnerThread(); return _enabled; }
        set
        {
            VerifyOwnerThread();
            if (_enabled == value) return;
            bool previous = _enabled;
            _enabled = value;
            // Record retirement before enable-change callbacks can re-enter input.
            if (previous && !value) unchecked { _disableRevision++; }
            OnEnabledChanged(previous, value);
            NotifyChanged(UiChangeKind.State);
        }
    }
    /// <summary>Gets or initialises whether disabling this composite also disables input to its children.</summary>
    /// <remarks>Set this in the derived element's constructor. The setting affects child styling and input eligibility, not each child's local <see cref="IsEnabled"/> value.</remarks>
    protected bool DisablesChildrenWhenDisabled
    {
        get => _disablesChildrenWhenDisabled;
        init => _disablesChildrenWhenDisabled = value;
    }
    internal bool HasDisabledChildrenPolicy => _disablesChildrenWhenDisabled;
    internal virtual bool? EnabledSelectorState => null;
    internal virtual bool CheckedSelectorState => false;
    internal virtual bool IndeterminateSelectorState => false;
    internal virtual bool ReadWriteSelectorState => false;
    internal virtual bool IsReadOnlyTextOwner => false;
    internal virtual bool PlaceholderShownSelectorState => false;
    internal virtual bool HasFrameworkSelectorClass(string name) => false;
    internal virtual FrameworkStateDefaults GetFrameworkStateDefaults() =>
        Tag is string tag && tag.Equals("input", StringComparison.OrdinalIgnoreCase)
            ? new FrameworkStateDefaults(FrameworkStyleDefaults.TextBoxBackground)
            : default;
    // True means this owner supplied the element's state answer, even when that answer only adds geometry.
    internal virtual bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this) || element is Control ||
            !element.HasDirectKeyboardAction || !element.IsFocusVisible) return false;

        contribution.Add(FrameworkStyleDefaults.ControlVisualDefaultsOutline);
        contribution.Add(FrameworkStyleDefaults.ControlVisualDefaultsOutlineOffset);
        return false;
    }

    internal void InstallFrameworkStyleDefaults(IReadOnlyList<IStyleDeclaration> declarations, bool discoverLayoutProperties)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        if (_installedFrameworkStyleDefaults is not null)
            throw new InvalidOperationException("Framework style defaults have already been installed on this element.");
        IStyleDeclaration[] copy = declarations.ToArray();
        if (copy.Any(static declaration => declaration is null))
            throw new ArgumentException("Framework style defaults cannot contain a null declaration.", nameof(declarations));
        _installedFrameworkStyleDefaults = copy;
        _discoverFrameworkLayoutProperties = discoverLayoutProperties;
    }

    internal void AddInstalledFrameworkStyleContribution(StyleResolver.FrameworkStyleContribution contribution)
    {
        if (_installedFrameworkStyleDefaults is not { } declarations) return;
        if (_discoverFrameworkLayoutProperties) contribution.DiscoverLayoutProperties();
        foreach (IStyleDeclaration declaration in declarations) contribution.AddProperty(declaration);
    }

    internal virtual bool CanDrawFocusOutline => HasDirectKeyboardAction;
    internal virtual OutlineStyle? ResolveFocusOutline(OutlineStyle? outline, StyleSource source) => outline;
    internal virtual RgbaColor? CaptureFocusOutlineFarEdge() => null;
    internal CapturedFocusOutline? CaptureInsetFocusOutline(LogicalBounds bounds)
    {
        if (!CanDrawFocusOutline ||
            !TryGetEffectiveStyle(StyleProperties.Outline, out EffectiveStyle<OutlineStyle?> outlineStyle) ||
            ResolveFocusOutline(outlineStyle.Value, outlineStyle.Source) is not { Width: > 0 } outline)
            return null;

        double offset = TryGetEffectiveStyle(StyleProperties.OutlineOffset, out EffectiveStyle<double> offsetStyle)
            ? offsetStyle.Value : StyleProperties.OutlineOffset.InitialValue;
        if (offset >= 0) return null;

        if (outline.Colour is null)
            outline = outline with { Colour = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> foreground)
                ? foreground.Value : FrameworkStyleDefaults.Foreground };
        return new CapturedFocusOutline(bounds, outline, offset, DrawingStyleCapture.GetBorderRadii(this), CaptureFocusOutlineFarEdge());
    }
    internal virtual CapturedBoxDecoration AdjustChildBoxDecoration(UiElement child,
        CapturedBoxDecoration decoration, BlockLayoutResult? layoutSnapshot, LogicalBounds? borderBounds) => decoration;
    internal virtual CapturedFocusOutline? AdjustChildFocusOutline(UiElement child, BlockLayoutResult layoutSnapshot,
        CapturedFocusOutline? outline,
        out CapturedFocusOutline? additionalOutline)
    {
        additionalOutline = null;
        return outline;
    }
    internal virtual bool HasGeneratedTabChromeArtwork => false;
    internal virtual bool IsEnabledForSelector => ControlEnabledState.IsEnabledByDefault(this);
    internal virtual bool IsInputEligible => IsEnabled && ControlEnabledState.AreParticipatingOwnersEnabled(this);
    internal long DisableRevision => _disableRevision;
    internal long DragEligibilityRevision => _dragEligibilityRevision;
    /// <summary>Gets or sets the number of consecutive fixed table columns occupied by a cell, column or column group.</summary>
    /// <value>A value from 1 through 1000; the default is 1.</value>
    public int TableColumnSpan
    {
        get { VerifyOwnerThread(); return _tableColumnSpan; }
        set
        {
            VerifyOwnerThread();
            if (value is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(value), "A table cell, column or column group span must be between 1 and 1000.");
            if (_tableColumnSpan == value) return;
            _tableColumnSpan = value;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    /// <summary>Gets or sets the requested number of consecutive table rows occupied by a cell.</summary>
    /// <value>A value from 1 through 65534; the default is 1.</value>
    public int TableRowSpan
    {
        get { VerifyOwnerThread(); return _tableRowSpan; }
        set
        {
            VerifyOwnerThread();
            if (value is < 1 or > 65534) throw new ArgumentOutOfRangeException(nameof(value), "A table cell row span must be between 1 and 65534.");
            if (_tableRowSpan == value) return;
            _tableRowSpan = value;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    /// <summary>Gets the vertical scroll offset from the most recently completed layout.</summary>
    public double ScrollOffsetY { get { VerifyOwnerThread(); return _scrollOffsetY; } }
    /// <summary>Gets the horizontal scroll offset from the most recently completed layout.</summary>
    public double ScrollOffsetX { get { VerifyOwnerThread(); return _scrollOffsetX; } }

    /// <summary>Requests a vertical scroll by a signed logical-pixel distance when vertical overflow is automatic.</summary>
    /// <param name="distance">The distance to add to the current requested offset; non-finite values are ignored.</param>
    public void ScrollBy(double distance)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(distance) || _committedOverflowY != OverflowMode.Auto) return;
        SetVerticalScrollOffset(_candidateScrollOffsetY + distance);
    }

    /// <summary>Requests horizontal and vertical scrolling by signed logical-pixel distances where automatic overflow is enabled.</summary>
    /// <param name="dx">The horizontal distance. If either coordinate is non-finite, the request is ignored.</param>
    /// <param name="dy">The vertical distance. If either coordinate is non-finite, the request is ignored.</param>
    public void ScrollBy(double dx, double dy)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return;
        bool scrollX = _committedOverflowX == OverflowMode.Auto;
        bool scrollY = _committedOverflowY == OverflowMode.Auto;
        if (!scrollX && !scrollY) return;

        double nextX = ScrollOffsetXForLayout + dx;
        double nextY = ScrollOffsetForLayout + dy;
        SetTwoAxisScrollOffsets(scrollX, nextX, scrollY, nextY);
    }

    /// <summary>Sets the requested vertical scroll offset in logical pixels when vertical overflow is automatic.</summary>
    /// <param name="offset">The requested offset, clamped to the last completed scroll range; non-finite values are ignored.</param>
    public void ScrollTo(double offset)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(offset) || _committedOverflowY != OverflowMode.Auto) return;
        SetVerticalScrollOffset(offset);
    }

    /// <summary>Requests horizontal and vertical offsets in logical pixels for axes with automatic overflow.</summary>
    /// <param name="x">The requested horizontal offset. If either coordinate is non-finite, the request is ignored.</param>
    /// <param name="y">The requested vertical offset. If either coordinate is non-finite, the request is ignored.</param>
    public void ScrollTo(double x, double y)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        bool hasX = _committedOverflowX == OverflowMode.Auto, hasY = _committedOverflowY == OverflowMode.Auto;
        if (!hasX && !hasY) return;
        SetTwoAxisScrollOffsets(hasX, x, hasY, y);
    }

    private void SetVerticalScrollOffset(double next)
    {
        next = Math.Clamp(next, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight));
        if (next == _candidateScrollOffsetY) return;
        _candidateScrollOffsetY = next;
        NotifyChanged(UiChangeKind.Layout | UiChangeKind.ScrollOffsetRequest);
    }

    private void SetTwoAxisScrollOffsets(bool hasX, double nextX, bool hasY, double nextY)
    {
        if (hasX) nextX = Math.Clamp(nextX, 0, Math.Max(0, _scrollExtentX - _scrollViewportWidth));
        if (hasY) nextY = Math.Clamp(nextY, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight));
        bool changedX = hasX && (nextX != ScrollOffsetXForLayout || _pendingHorizontalScrollOffsetToken is not null);
        bool changedY = hasY && nextY != ScrollOffsetForLayout;
        if (!changedX && !changedY) return;
        if (changedX)
        {
            _candidateScrollOffsetX = nextX;
            _hasCandidateScrollOffsetX = true;
            _pendingHorizontalScrollOffsetToken = null;
        }
        if (changedY) _candidateScrollOffsetY = nextY;
        NotifyChanged(UiChangeKind.Layout | UiChangeKind.ScrollOffsetRequest);
    }

    internal bool HasCommittedAutoOverflow => _committedOverflowX == OverflowMode.Auto || _committedOverflowY == OverflowMode.Auto;
    internal double ScrollOffsetForLayout => _candidateScrollOffsetY;
    internal double ScrollOffsetXForLayout => _hasCandidateScrollOffsetX ? _candidateScrollOffsetX : _scrollOffsetX;
    internal bool HasScrollOffsetXCandidate => _hasCandidateScrollOffsetX;
    internal void SetScrollOffsetYCandidateForLayout(double offset)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(offset)) return;
        _candidateScrollOffsetY = Math.Max(0, offset);
    }
    internal void SetPendingHorizontalScrollOffset(double offset, object token)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(offset)) return;
        _candidateScrollOffsetX = Math.Max(0, offset);
        _hasCandidateScrollOffsetX = true;
        _pendingHorizontalScrollOffsetToken = token;
    }
    internal void ClearPendingHorizontalScrollOffset(object token)
    {
        VerifyOwnerThread();
        if (ReferenceEquals(_pendingHorizontalScrollOffsetToken, token))
        {
            _candidateScrollOffsetX = 0;
            _hasCandidateScrollOffsetX = false;
            _pendingHorizontalScrollOffsetToken = null;
        }
    }
    internal double CommittedScrollExtent => _scrollExtentY;
    internal double CommittedScrollExtentX => _scrollExtentX;
    internal double CommittedScrollViewportWidth => _scrollViewportWidth;
    internal double CommittedScrollViewportHeight => _scrollViewportHeight;
    internal bool CanScroll(double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;
        return CanScrollAxis(dx, _committedOverflowX, _hasCandidateScrollOffsetX ? _candidateScrollOffsetX : _scrollOffsetX, _scrollExtentX, _scrollViewportWidth) ||
            CanScrollAxis(dy, _committedOverflowY, _candidateScrollOffsetY, _scrollExtentY, _scrollViewportHeight);
    }
    private static bool CanScrollAxis(double delta, OverflowMode mode, double current, double extent, double view) =>
        mode == OverflowMode.Auto && delta != 0 && (delta < 0 ? current > 0 : current < Math.Max(0, extent - view));

    internal void CommitScrollState(OverflowMode modeX, double extentX, double width, double offsetX, OverflowMode modeY, double extentY, double height, double offsetY)
    {
        VerifyOwnerThread();
        _committedOverflowX = modeX; _committedOverflowY = modeY;
        _scrollExtentX = modeX == OverflowMode.Auto ? Math.Max(0, extentX) : 0;
        _scrollViewportWidth = Math.Max(0, width);
        _scrollExtentY = modeY == OverflowMode.Auto ? Math.Max(0, extentY) : 0; _scrollViewportHeight = modeY == OverflowMode.Auto ? Math.Max(0, height) : 0;
        _scrollOffsetX = modeX == OverflowMode.Auto ? Math.Clamp(offsetX, 0, Math.Max(0, _scrollExtentX - _scrollViewportWidth)) : 0;
        _scrollOffsetY = modeY == OverflowMode.Auto ? Math.Clamp(offsetY, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight)) : 0;
        _candidateScrollOffsetX = _scrollOffsetX; _candidateScrollOffsetY = _scrollOffsetY;
        _hasCandidateScrollOffsetX = false;
        _pendingHorizontalScrollOffsetToken = null;
    }

    internal void DiscardPendingScrollOffsets()
    {
        _candidateScrollOffsetX = _scrollOffsetX; _candidateScrollOffsetY = _scrollOffsetY;
        _hasCandidateScrollOffsetX = false;
        _pendingHorizontalScrollOffsetToken = null;
    }

    /// <summary>Adds a selector class to the element.</summary>
    /// <param name="className">A single non-empty token containing no whitespace.</param>
    /// <returns><see langword="true"/> if the class was added; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="className"/> is empty, whitespace, or contains whitespace.</exception>
    public bool AddClass(string className)
    {
        VerifyOwnerThread();
        ValidateClassToken(className);

        if (!_classes.Add(className)) return false;

        NotifyChanged(UiChangeKind.Style);
        return true;
    }
    /// <summary>Removes a selector class from the element.</summary>
    /// <param name="className">A single non-empty token containing no whitespace.</param>
    /// <returns><see langword="true"/> if the class was present; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="className"/> is empty, whitespace, or contains whitespace.</exception>
    public bool RemoveClass(string className)
    {
        VerifyOwnerThread();
        ValidateClassToken(className);

        if (!_classes.Remove(className)) return false;

        NotifyChanged(UiChangeKind.Style);
        return true;
    }

    internal void SetInteractionClass(string className, bool enabled)
    {
        VerifyOwnerThread();
        ValidateClassToken(className);

        bool changed = enabled ? _classes.Add(className) : _classes.Remove(className);
        if (changed) NotifyChanged(UiChangeKind.State | UiChangeKind.Style);
    }
    /// <summary>Replaces the element's selector classes with the supplied set.</summary>
    /// <param name="classNames">Class tokens to copy. Each token must be non-empty and contain no whitespace.</param>
    /// <exception cref="ArgumentNullException"><paramref name="classNames"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A class token is invalid.</exception>
    public void SetClasses(IEnumerable<string> classNames)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(classNames);

        var next = new HashSet<string>(classNames, StringComparer.Ordinal);
        foreach (var className in next) ValidateClassToken(className);
        if (_classes.SetEquals(next)) return;

        _classes.Clear();
        _classes.UnionWith(next);
        NotifyChanged(UiChangeKind.Style);
    }

    internal void SetInteractionState(bool? hovered = null, bool? active = null, bool? focused = null,
        bool? focusVisible = null)
    {
        VerifyOwnerThread();
        if (!(focused ?? _focused)) focusVisible = false;
        var changed = false;
        bool hoverChanged = hovered is bool h && _hovered != h;
        if (hoverChanged) { _hovered = hovered!.Value; changed = true; }
        if (active is bool a && _active != a) { _active = a; changed = true; }
        if (focused is bool f && _focused != f) { _focused = f; changed = true; }
        if (focusVisible is bool visible && _focusVisible != visible) { _focusVisible = visible; changed = true; }
        if (changed) NotifyChanged(UiChangeKind.InteractionState);
        if (hoverChanged) OnHoverChanged(_hovered);
    }

    /// <summary>Looks up the effective value and source of a resolved style property.</summary>
    /// <typeparam name="T">The value type of the property.</typeparam>
    /// <param name="property">The style property to look up.</param>
    /// <param name="style">Receives the resolved value and source when found.</param>
    /// <returns><see langword="true"/> when an effective value is available.</returns>
    /// <remarks>A host that defers hidden branches may resolve a missing value from the current cascade. That read does not publish styles or layout. The scalar border-radius read succeeds only when all four effective corner values match; its source is the top-left corner's source.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is <see langword="null"/>.</exception>
    public bool TryGetEffectiveStyle<T>(StyleProperty<T> property, out EffectiveStyle<T> style)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(property);
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            if (TryGetUniformBorderRadius(animated: true, out EffectiveStyle<double> radius))
            { style = new EffectiveStyle<T>((T)(object)radius.Value, radius.Source); return true; }
            style = default;
            return false;
        }
        int radiusIndex = GetBorderRadiusCornerIndex(property);
        if (radiusIndex >= 0 && LocalStyle.TryGet((StyleProperty<double>)(object)property, out double localRadius))
        { style = new EffectiveStyle<T>((T)(object)localRadius, new StyleSource(StyleOrigin.Local)); return true; }
        if (radiusIndex >= 0 && _effective.ContainsKey(LayoutProperties.Display) && _radiusPresentations[radiusIndex] is { } radiusPresentation)
        { style = new EffectiveStyle<T>((T)(object)radiusPresentation.Value, radiusPresentation.Source); return true; }
        int borderColorIndex = property is IStyleProperty styleProperty ? GetBorderColorIndex(styleProperty) : -1;
        if (borderColorIndex >= 0 && LocalStyle.TryGet((StyleProperty<RgbaColor?>)(object)property, out RgbaColor? localBorderColor))
        { style = new EffectiveStyle<T>((T)(object?)localBorderColor!, new StyleSource(StyleOrigin.Local)); return true; }
        if (borderColorIndex >= 0 && _effective.ContainsKey(LayoutProperties.Display) &&
            _additionalTransitionState?.BorderColorPresentations[borderColorIndex] is { } borderColorPresentation)
        { style = new EffectiveStyle<T>((T)(object?)borderColorPresentation.Value!, borderColorPresentation.Source); return true; }
        if (ReferenceEquals(property, StyleProperties.BackgroundColor) && LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? localBackground))
        { style = new EffectiveStyle<T>((T)(object?)localBackground!, new StyleSource(StyleOrigin.Local)); return true; }
        if (ReferenceEquals(property, StyleProperties.BackgroundColor) && _effective.ContainsKey(LayoutProperties.Display) &&
            _backgroundPresentation is { } background)
        { style = new EffectiveStyle<T>((T)(object?)background.Value!, background.Source); return true; }
        if (ReferenceEquals(property, StyleProperties.BoxShadow) && LocalStyle.TryGet(StyleProperties.BoxShadow, out BoxShadowList? localShadow))
        { style = new EffectiveStyle<T>((T)(object?)localShadow!, new StyleSource(StyleOrigin.Local)); return true; }
        if (ReferenceEquals(property, StyleProperties.BoxShadow) && _effective.ContainsKey(LayoutProperties.Display) &&
            _additionalTransitionState?.BoxShadowPresentation is { } shadowPresentation)
        { style = new EffectiveStyle<T>((T)(object?)shadowPresentation.Value!, shadowPresentation.Source); return true; }
        if (ReferenceEquals(property, StyleProperties.Opacity) && LocalStyle.TryGet(StyleProperties.Opacity, out double localOpacity))
        { style = new EffectiveStyle<T>((T)(object)localOpacity, new StyleSource(StyleOrigin.Local)); return true; }
        if (ReferenceEquals(property, StyleProperties.Opacity) && _effective.ContainsKey(LayoutProperties.Display) &&
            _additionalTransitionState?.OpacityPresentation is { } opacityPresentation)
        { style = new EffectiveStyle<T>((T)(object)opacityPresentation.Value, opacityPresentation.Source); return true; }
        if (ReferenceEquals(property, StyleProperties.Transform) && LocalStyle.TryGet(StyleProperties.Transform, out TransformList localTransform))
        {
            style = new EffectiveStyle<T>((T)(object)localTransform, new StyleSource(StyleOrigin.Local));
            return true;
        }
        if (ReferenceEquals(property, StyleProperties.Transform) && _effective.ContainsKey(LayoutProperties.Display) &&
            _additionalTransitionState?.TransformPresentation is { } transformPresentation)
        {
            style = new EffectiveStyle<T>((T)(object)transformPresentation.Value, transformPresentation.Source);
            return true;
        }
        if (_effective.TryGetValue(property, out var value))
        {
            if (value is EffectiveStyle<T> typedStyle)
            {
                if (typedStyle.Source.Origin == StyleOrigin.Inherited &&
                    TryGetInheritedPresentation(property, typedStyle, borderColorIndex,
                    out EffectiveStyle<T> presented))
                {
                    style = presented;
                    return true;
                }

                style = typedStyle;
                return true;
            }
            style = new EffectiveStyle<T>((T)value.ValueUntyped!, value.Source);
            return true;
        }
        if (UiNode.FindOwnerRoot(this) is { } root && root.TryResolveHiddenStyle(this, property, out IEffectiveStyle hidden))
        {
            style = hidden is EffectiveStyle<T> typedHidden ? typedHidden :
                new EffectiveStyle<T>((T)hidden.ValueUntyped!, hidden.Source);
            return true;
        }
        if (_effective.ContainsKey(LayoutProperties.Display))
        {
            if (property.Inherited && Parent is { } parent)
            {
                T inheritedValue = parent.TryGetNearestStoredStyle(property, out IEffectiveStyle stored)
                    ? (T)stored.ValueUntyped!
                    : property.InitialValue;
                style = new EffectiveStyle<T>(inheritedValue, new StyleSource(StyleOrigin.Inherited, InheritedFrom: parent));
                return true;
            }
            style = new EffectiveStyle<T>(property.InitialValue, new StyleSource(StyleOrigin.Initial));
            return true;
        }
        style = default; return false;
    }

    private bool TryGetInheritedPresentation<T>(StyleProperty<T> property, EffectiveStyle<T> stored,
        int borderColorIndex, out EffectiveStyle<T> presented)
    {
        presented = default;
        if (stored.Source.InheritedFrom is not UiElement parent ||
            !ReferenceEquals(Parent, parent)) return false;

        bool isPresentationProperty = borderColorIndex >= 0 ||
            ReferenceEquals(property, StyleProperties.BoxShadow) ||
            ReferenceEquals(property, StyleProperties.Opacity) ||
            ReferenceEquals(property, StyleProperties.Transform);
        if (!isPresentationProperty || !parent._effective.ContainsKey(property)) return false;

        if (!parent.TryGetEffectiveStyle(property, out EffectiveStyle<T> parentPresentation)) return false;
        presented = new EffectiveStyle<T>(parentPresentation.Value, stored.Source);
        return true;
    }

    internal bool TryGetUnanimatedStyleBoxed(object property, out IEffectiveStyle value)
    {
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            if (TryGetUniformBorderRadius(animated: false, out EffectiveStyle<double> radius))
            { value = radius; return true; }
            value = default!;
            return false;
        }
        if (_effective.TryGetValue(property, out var boxed)) { value = boxed; return true; }
        value = default!; return false;
    }

    private bool TryGetUniformBorderRadius(bool animated, out EffectiveStyle<double> uniform)
    {
        uniform = default;
        bool hasFirst = false;
        double value = 0;
        StyleSource source = default;
        foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
        {
            EffectiveStyle<double> effective;
            if (animated)
            {
                if (!TryGetEffectiveStyle(corner, out effective)) return false;
            }
            else if (_effective.TryGetValue(corner, out IEffectiveStyle? boxed))
                effective = new EffectiveStyle<double>((double)boxed.ValueUntyped!, boxed.Source);
            else
                return false;

            if (!hasFirst)
            {
                value = effective.Value;
                source = effective.Source;
                hasFirst = true;
                continue;
            }
            if (effective.Value != value) return false;
        }
        uniform = new EffectiveStyle<double>(value, source);
        return hasFirst;
    }

    private static int GetBorderRadiusCornerIndex(object property) => property is IStyleProperty styleProperty
        ? StyleProperties.GetBorderRadiusCornerIndex(styleProperty)
        : -1;

    internal bool TryGetNearestStoredStyle(object property, out IEffectiveStyle value)
    {
        for (UiElement? current = this; current is not null; current = current.Parent)
            if (current.TryGetUnanimatedStyleBoxed(property, out value)) return true;
        value = default!;
        return false;
    }
    internal LayoutDisplay StoredDisplay => TryGetUnanimatedStyleBoxed(LayoutProperties.Display, out IEffectiveStyle display) &&
        display is EffectiveStyle<LayoutDisplay> typedDisplay
            ? typedDisplay.Value
            : LayoutProperties.Display.InitialValue;
    internal VisibilityMode StoredVisibility => TryGetUnanimatedStyleBoxed(StyleProperties.Visibility, out IEffectiveStyle visibility) &&
        visibility is EffectiveStyle<VisibilityMode> typedVisibility
            ? typedVisibility.Value
            : StyleProperties.Visibility.InitialValue;
    internal void SetEffectiveStyleUntyped(IStyleProperty property, IEffectiveStyle value)
    {
        bool hadPrevious = _effective.TryGetValue(property, out IEffectiveStyle? previous);
        bool changed = !hadPrevious || previous is null || !Equals(previous.ValueUntyped, value.ValueUntyped);
        if (changed && (ReferenceEquals(property, StyleProperties.Visibility) && Equals(value.ValueUntyped, VisibilityMode.Hidden) ||
            ReferenceEquals(property, LayoutProperties.Display) && Equals(value.ValueUntyped, LayoutDisplay.None)))
            unchecked { _dragEligibilityRevision++; }
        _effective[property] = value;
    }

    internal bool IsMarginAuto(StyleProperty<double> property) => _automaticMargins.Contains(property);

    internal bool SetMarginAuto(StyleProperty<double> property, bool isAuto)
    {
        if (!LayoutProperties.IsMarginProperty(property))
            throw new ArgumentException("Only margin properties can be automatic.", nameof(property));
        return isAuto ? _automaticMargins.Add(property) : _automaticMargins.Remove(property);
    }

    internal override void ClearStoredStyleOutput()
    {
        _effective.Clear();
        _automaticMargins.Clear();
    }

    internal bool TryGetBorderRadiusTarget(StyleProperty<double> corner, out EffectiveStyle<double> value)
    {
        if (_effective.TryGetValue(corner, out IEffectiveStyle? boxed))
        { value = new EffectiveStyle<double>((double)boxed.ValueUntyped!, boxed.Source); return true; }
        value = default;
        return false;
    }

    internal readonly record struct RadiusPresentationCandidate(bool HasTarget, double Target, StyleSource Source,
        RadiusTransitionRecord? Transition, EffectiveStyle<double>? Presentation);

    internal sealed record RadiusTransitionRecord(bool Active, double StartValue, double EndValue, double ReverseTarget,
        double ReversingFactor, long StartTimestamp, double DurationSeconds, TransitionEasing Easing, bool Completed);

    internal readonly record struct BorderColorPresentationCandidate(BorderColorTransitionRecord Transition,
        EffectiveStyle<RgbaColor?>? Presentation);

    internal readonly record struct BorderColorTransitionRecord(bool Active, RgbaColor StartValue, RgbaColor EndValue,
        RgbaColor ReverseTarget, double ReversingFactor, long StartTimestamp, double DurationSeconds,
        TransitionEasing Easing);

    internal readonly record struct BoxShadowPresentationCandidate(BoxShadowTransitionRecord Transition,
        EffectiveStyle<BoxShadowList?>? Presentation);

    internal readonly record struct BoxShadowTransitionRecord(bool Active, BoxShadowList StartValue, BoxShadowList EndValue,
        BoxShadowList ReverseTarget, double ReversingFactor, long StartTimestamp, double DurationSeconds,
        TransitionEasing Easing);

    internal readonly record struct OpacityPresentationCandidate(OpacityTransitionRecord Transition,
        EffectiveStyle<double>? Presentation);

    internal readonly record struct OpacityTransitionRecord(bool Active, double StartValue, double EndValue,
        double ReverseTarget, double ReversingFactor, long StartTimestamp, double DurationSeconds,
        TransitionEasing Easing);

    internal readonly record struct TransformPresentationCandidate(TransformTransitionRecord Transition,
        EffectiveStyle<TransformList>? Presentation);

    internal readonly record struct TransformTransitionRecord(bool Active, TransformList StartValue, TransformList EndValue,
        TransformList ReverseTarget, double ReversingFactor, long StartTimestamp, double DurationSeconds,
        TransitionEasing Easing);

    internal sealed class AdditionalTransitionState
    {
        internal CornerValues<EffectiveStyle<RgbaColor?>?> BorderColorPresentations;
        internal CornerValues<BorderColorTransitionRecord> BorderColorTransitions;
        internal EffectiveStyle<BoxShadowList?>? BoxShadowPresentation { get; set; }
        internal BoxShadowTransitionRecord BoxShadowTransition { get; set; }
        internal EffectiveStyle<double>? OpacityPresentation { get; set; }
        internal OpacityTransitionRecord OpacityTransition { get; set; }
        internal EffectiveStyle<TransformList>? TransformPresentation { get; set; }
        internal TransformTransitionRecord TransformTransition { get; set; }
        internal bool HasActiveTransitions => BorderColorTransitions[0].Active || BorderColorTransitions[1].Active ||
            BorderColorTransitions[2].Active || BorderColorTransitions[3].Active ||
            BoxShadowTransition.Active || OpacityTransition.Active || TransformTransition.Active;
    }

    private sealed class PresentedStyleValues
    {
        internal CornerValues<RgbaColor> BorderColours;
        internal CornerValues<bool> BorderColoursInherited;
        internal BoxShadowList? BoxShadow;
        internal bool BoxShadowInherited;
        internal double Opacity;
        internal bool OpacityInherited;
        internal TransformList Transform = TransformList.None;
        internal bool TransformInherited;
    }

    internal static int GetBorderColorIndex(IStyleProperty property)
    {
        for (int index = 0; index < BorderColorProperties.Length; index++)
            if (ReferenceEquals(BorderColorProperties[index], property)) return index;
        return -1;
    }

    internal static StyleProperty<RgbaColor?> GetBorderColorProperty(int index) => BorderColorProperties[index];

    internal StyleSource GetCommittedBorderRadiusSource(StyleProperty<double> corner) => _committedRadiusSources[GetBorderRadiusCornerIndex(corner)];
    internal bool HasCommittedBorderRadius
    {
        get
        {
            return _hasCommittedRadiusTargets[0] || _hasCommittedRadiusTargets[1] ||
                _hasCommittedRadiusTargets[2] || _hasCommittedRadiusTargets[3];
        }
    }
    internal bool HasCommittedBorderRadiusCorner(int index) => _hasCommittedRadiusTargets[index];
    internal bool HasActiveAdditionalTransitions => _additionalTransitionState?.HasActiveTransitions == true;
    internal bool HasActiveStyleTransitions => HasActiveBorderRadiusTransition ||
        HasActiveBackgroundColorTransition || HasActiveAdditionalTransitions;
    internal bool HasPresentedStyleBaseline => _hasPresentedStyleBaseline;
    internal bool HasActiveBoxShadowTransition => _additionalTransitionState?.BoxShadowTransition.Active == true;
    internal bool HasActiveOpacityTransition => _additionalTransitionState?.OpacityTransition.Active == true;
    private bool TryGetPresentedBorderColor(int index, out RgbaColor value)
    {
        value = _presentedStyleValues is { } values ? values.BorderColours[index] : _presentedBorderColor;
        return _hasPresentedStyleBaseline;
    }

    private BoxShadowList? PresentedBoxShadow => _presentedStyleValues?.BoxShadow;
    private double PresentedOpacity => _presentedStyleValues?.Opacity ?? 1;
    private TransformList PresentedTransform => _presentedStyleValues?.Transform ?? TransformList.None;

    private bool InheritsFromParent(StyleSource source) =>
        source.Origin == StyleOrigin.Inherited && ReferenceEquals(source.InheritedFrom, Parent);

    // A child follows its prior inherited owner only while an ancestor transition still moves that value.
    private RgbaColor SamplePriorInheritedBorderColour(int index, long timestamp, RgbaColor fallback)
    {
        UiElement element = this;
        while (element._presentedStyleValues is { } values && values.BorderColoursInherited[index] &&
            element.Parent is UiElement parent)
        {
            BorderColorTransitionRecord transition = parent._additionalTransitionState?.BorderColorTransitions[index] ?? default;
            if (transition.Active && !IsExpired(transition, timestamp))
                return SampleColour(transition, timestamp);

            element = parent;
        }

        return fallback;
    }

    private BoxShadowList? SamplePriorInheritedBoxShadow(long timestamp, BoxShadowList? fallback)
    {
        UiElement element = this;
        while (element._presentedStyleValues is { BoxShadowInherited: true } && element.Parent is UiElement parent)
        {
            BoxShadowTransitionRecord transition = parent._additionalTransitionState?.BoxShadowTransition ?? default;
            if (transition.Active && !IsExpired(transition, timestamp))
                return SampleShadow(transition, timestamp);

            element = parent;
        }

        return fallback;
    }

    private double SamplePriorInheritedOpacity(long timestamp, double fallback)
    {
        UiElement element = this;
        while (element._presentedStyleValues is { OpacityInherited: true } && element.Parent is UiElement parent)
        {
            OpacityTransitionRecord transition = parent._additionalTransitionState?.OpacityTransition ?? default;
            if (transition.Active && !IsExpired(transition, timestamp))
                return SampleOpacity(transition, timestamp);

            element = parent;
        }

        return fallback;
    }

    private TransformList SamplePriorInheritedTransform(long timestamp, TransformList fallback)
    {
        UiElement element = this;
        while (element._presentedStyleValues is { TransformInherited: true } && element.Parent is UiElement parent)
        {
            TransformTransitionRecord transition = parent._additionalTransitionState?.TransformTransition ?? default;
            if (transition.Active && !IsExpired(transition, timestamp))
                return SampleTransform(transition, timestamp);

            element = parent;
        }

        return fallback;
    }

    internal void CommitPresentedStyleBaseline()
    {
        RgbaColor foreground = EffectiveForegroundColor();
        CornerValues<RgbaColor> borderColours = default;
        CornerValues<bool> borderColoursInherited = default;
        bool hasInheritedPresentationSource = false;
        for (int index = 0; index < 4; index++)
        {
            StyleProperty<RgbaColor?> property = GetBorderColorProperty(index);
            RgbaColor? target = TryGetBorderColorTarget(property, out EffectiveStyle<RgbaColor?> border)
                ? border.Value : null;
            borderColours[index] = target ?? foreground;
            borderColoursInherited[index] = InheritsFromParent(border.Source);
            hasInheritedPresentationSource |= borderColoursInherited[index];
        }

        bool hasShadow = TryGetBoxShadowTarget(out EffectiveStyle<BoxShadowList?> shadow);
        BoxShadowList? boxShadow = hasShadow ? shadow.Value : null;
        bool boxShadowInherited = hasShadow && InheritsFromParent(shadow.Source);
        hasInheritedPresentationSource |= boxShadowInherited;

        bool hasOpacity = TryGetOpacityTarget(out EffectiveStyle<double> opacityStyle);
        double opacity = hasOpacity ? opacityStyle.Value : 1;
        bool opacityInherited = hasOpacity && InheritsFromParent(opacityStyle.Source);
        hasInheritedPresentationSource |= opacityInherited;

        bool hasTransform = TryGetTransformTarget(out EffectiveStyle<TransformList> transformStyle);
        TransformList transform = hasTransform ? transformStyle.Value : TransformList.None;
        bool transformInherited = hasTransform && InheritsFromParent(transformStyle.Source);
        hasInheritedPresentationSource |= transformInherited;
        bool uniformBorderColour = borderColours[0] == borderColours[1] &&
            borderColours[0] == borderColours[2] && borderColours[0] == borderColours[3];
        bool hasNonDefaultValues = hasInheritedPresentationSource || !uniformBorderColour || boxShadow is not null ||
            opacity != 1 || !transform.IsNone;

        _presentedBorderColor = borderColours[0];
        if (!hasNonDefaultValues)
        {
            _presentedStyleValues = null;
        }
        else
        {
            PresentedStyleValues values = _presentedStyleValues ??= new PresentedStyleValues();
            values.BorderColours = borderColours;
            values.BorderColoursInherited = borderColoursInherited;
            values.BoxShadow = boxShadow;
            values.BoxShadowInherited = boxShadowInherited;
            values.Opacity = opacity;
            values.OpacityInherited = opacityInherited;
            values.Transform = transform;
            values.TransformInherited = transformInherited;
        }

        _hasPresentedStyleBaseline = true;
    }
    internal bool HasActiveTransformTransition => _additionalTransitionState?.TransformTransition.Active == true;

    internal RadiusPresentationCandidate BuildBorderRadiusUpdate(StyleProperty<double> corner,
        EffectiveStyle<double> rawTarget, double beforeValue, long timestamp, bool rendered,
        double? inheritedPresentation)
    {
        int index = GetBorderRadiusCornerIndex(corner);
        double to = rawTarget.Value;
        StyleSource source = rawTarget.Source;
        if (!rendered) return new(false, to, source, default, null);
        if (LocalStyle.TryGet(corner, out double localValue))
            return new(true, localValue, new StyleSource(StyleOrigin.Local), default,
                new EffectiveStyle<double>(localValue, new StyleSource(StyleOrigin.Local)));

        TransitionEntry? matchedTransition = GetTransitionList().For(TransitionProperty.BorderRadius);
        if (matchedTransition is not { } declaration)
            return CreateUnanimatedRadiusUpdate(to, source, default, inheritedPresentation);

        double duration = declaration.DurationSeconds;
        bool targetChanged = !_hasCommittedRadiusTargets[index] || _committedRadiusTargets[index] != to;
        RadiusTransitionRecord? state = _radiusTransitions[index];
        if (state is { Active: true } && IsExpired(state, timestamp))
            state = new(false, 0, 0, 0, 1, timestamp, 0, declaration.Easing, true);
        if (!targetChanged)
        {
            if (state is { Active: true })
            {
                return new(true, to, source, state, new EffectiveStyle<double>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
            }
            if (state?.Completed == true)
                return CreateUnanimatedRadiusUpdate(to, source, state, inheritedPresentation);
            if (_hasCommittedRadiusTargets[index] && beforeValue != to && duration > 0)
                return CreateRadiusTransitionUpdate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
            return CreateUnanimatedRadiusUpdate(to, source, state, inheritedPresentation);
        }

        if (state is { Active: true })
        {
            double current = Sample(state, timestamp);
            if (current == to) return CreateUnanimatedRadiusUpdate(to, source, default, inheritedPresentation);
            if (duration <= 0) return CreateUnanimatedRadiusUpdate(to, source, default, inheritedPresentation);
            if (to == state.ReverseTarget)
            {
                double progress = EasedProgress(state, timestamp);
                double factor = Math.Clamp(Math.Abs(progress * state.ReversingFactor + 1 - state.ReversingFactor), 0, 1);
                if (factor == 0 || duration == 0) return CreateUnanimatedRadiusUpdate(to, source, default, inheritedPresentation);
                return CreateRadiusTransitionUpdate(current, to, state.EndValue, factor, duration * factor, timestamp, declaration.Easing, source);
            }
            return CreateRadiusTransitionUpdate(current, to, current, 1, duration, timestamp, declaration.Easing, source);
        }
        if (beforeValue == to || duration <= 0)
            return CreateUnanimatedRadiusUpdate(to, source, default, inheritedPresentation);
        return CreateRadiusTransitionUpdate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
    }

    private TransitionList GetTransitionList() => _effective.TryGetValue(StyleProperties.Transition, out var transitionValue)
        ? (TransitionList)transitionValue.ValueUntyped! : TransitionList.Default;

    private bool TryGetUnanimatedStyle<T>(StyleProperty<T> property, out EffectiveStyle<T> style)
    {
        if (_effective.TryGetValue(property, out IEffectiveStyle? value))
        {
            style = value is EffectiveStyle<T> typed
                ? typed
                : new EffectiveStyle<T>((T)value.ValueUntyped!, value.Source);
            return true;
        }

        if (_effective.ContainsKey(LayoutProperties.Display))
        {
            style = new EffectiveStyle<T>(property.InitialValue, new StyleSource(StyleOrigin.Initial));
            return true;
        }

        style = default;
        return false;
    }

    private AdditionalTransitionState GetOrCreateAdditionalTransitionState() =>
        _additionalTransitionState ??= new AdditionalTransitionState();

    private void ReleaseAdditionalTransitionStateWhenIdle()
    {
        if (_additionalTransitionState is { HasActiveTransitions: false })
            _additionalTransitionState = null;
    }

    private static double ElapsedProgress(long startTimestamp, double durationSeconds, long timestamp)
    {
        if (durationSeconds <= 0) return 1;
        double elapsed = ((double)timestamp - startTimestamp) / System.Diagnostics.Stopwatch.Frequency;
        return Math.Clamp(elapsed / durationSeconds, 0, 1);
    }

    private RgbaColor EffectiveForegroundColor() =>
        TryGetUnanimatedStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> foreground)
            ? foreground.Value : StyleProperties.Color.InitialValue;

    internal bool TryGetBorderColorTarget(StyleProperty<RgbaColor?> property, out EffectiveStyle<RgbaColor?> value) =>
        TryGetUnanimatedStyle(property, out value);

    internal bool TryGetBoxShadowTarget(out EffectiveStyle<BoxShadowList?> value) =>
        TryGetUnanimatedStyle(StyleProperties.BoxShadow, out value);

    internal bool TryGetOpacityTarget(out EffectiveStyle<double> value) =>
        TryGetUnanimatedStyle(StyleProperties.Opacity, out value);

    internal RadiusPresentationCandidate BuildBorderRadiusFrame(StyleProperty<double> corner, long timestamp,
        double? inheritedPresentation)
    {
        int index = GetBorderRadiusCornerIndex(corner);
        if (!_hasCommittedRadiusTargets[index]) return default;
        RadiusTransitionRecord? transition = _radiusTransitions[index];
        if (transition is { Active: true })
        {
            if (IsExpired(transition, timestamp))
            {
                var completed = new RadiusTransitionRecord(false, 0, 0, 0, 1, timestamp, 0, transition.Easing, true);
                return CreateUnanimatedRadiusUpdate(_committedRadiusTargets[index], _committedRadiusSources[index], completed, inheritedPresentation);
            }
            return new(true, _committedRadiusTargets[index], _committedRadiusSources[index], transition,
                new EffectiveStyle<double>(Sample(transition, timestamp), new StyleSource(StyleOrigin.Transition)));
        }
        return CreateUnanimatedRadiusUpdate(_committedRadiusTargets[index], _committedRadiusSources[index], transition, inheritedPresentation);
    }

    internal void CommitBorderRadiusUpdate(StyleProperty<double> corner, RadiusPresentationCandidate candidate)
    {
        int index = GetBorderRadiusCornerIndex(corner);
        if (!candidate.HasTarget)
        {
            _radiusTransitions[index] = default;
            _hasCommittedRadiusTargets[index] = false;
            _radiusPresentations[index] = null;
            return;
        }
        _committedRadiusTargets[index] = candidate.Target;
        _committedRadiusSources[index] = candidate.Source;
        _radiusTransitions[index] = candidate.Transition;
        _hasCommittedRadiusTargets[index] = true;
        _radiusPresentations[index] = candidate.Presentation;
    }

    internal void CommitBorderRadiusFrame(StyleProperty<double> corner, RadiusPresentationCandidate candidate)
    {
        if (!candidate.HasTarget) return;
        int index = GetBorderRadiusCornerIndex(corner);
        _radiusTransitions[index] = candidate.Transition;
        _radiusPresentations[index] = candidate.Presentation;
    }

    internal bool HasActiveBorderRadiusTransition
    {
        get
        {
            return _radiusTransitions[0]?.Active == true || _radiusTransitions[1]?.Active == true ||
                _radiusTransitions[2]?.Active == true || _radiusTransitions[3]?.Active == true;
        }
    }

    internal BorderColorPresentationCandidate BuildBorderColorUpdate(StyleProperty<RgbaColor?> property,
        long timestamp)
    {
        int index = GetBorderColorIndex(property);
        if (!TryGetBorderColorTarget(property, out EffectiveStyle<RgbaColor?> rawTarget)) return default;

        RgbaColor? target = rawTarget.Value;
        StyleSource source = rawTarget.Source;

        if (LocalStyle.TryGet(property, out RgbaColor? localValue))
        {
            StyleSource localSource = new(StyleOrigin.Local);
            return CreateUnanimatedBorderColorUpdate(localValue, localSource);
        }

        TransitionEntry? matchedTransition = GetTransitionList().For(TransitionProperty.BorderColor);
        if (matchedTransition is not { } declaration)
            return CreateUnanimatedBorderColorUpdate(target, source);
        if (!TryGetPresentedBorderColor(index, out RgbaColor beforeValue))
            return CreateUnanimatedBorderColorUpdate(target, source);

        RgbaColor resolvedTarget = target ?? EffectiveForegroundColor();

        BorderColorTransitionRecord previous = _additionalTransitionState?.BorderColorTransitions[index] ?? default;
        bool wasActive = previous.Active && !IsExpired(previous, timestamp);
        if (wasActive && resolvedTarget == previous.EndValue)
            return new(previous,
                new EffectiveStyle<RgbaColor?>(SampleColour(previous, timestamp), new StyleSource(StyleOrigin.Transition)));
        if (!wasActive && resolvedTarget == beforeValue)
            return CreateUnanimatedBorderColorUpdate(target, source);

        RgbaColor current = wasActive
            ? SampleColour(previous, timestamp)
            : SamplePriorInheritedBorderColour(index, timestamp, beforeValue);

        if (!TryCreateColourTransition(current, resolvedTarget, declaration.DurationSeconds, declaration.Easing,
            timestamp, wasActive ? previous : default, out RgbaColor reverseTarget,
            out double reversingFactor, out double duration))
            return CreateUnanimatedBorderColorUpdate(target, source);

        var state = new BorderColorTransitionRecord(true, current, resolvedTarget, reverseTarget,
            reversingFactor, timestamp, duration, declaration.Easing);
        return new(state,
            new EffectiveStyle<RgbaColor?>(SampleColour(state, timestamp), new StyleSource(StyleOrigin.Transition)));
    }

    internal BorderColorPresentationCandidate BuildBorderColorFrame(StyleProperty<RgbaColor?> property, long timestamp)
    {
        if (!TryGetBorderColorTarget(property, out EffectiveStyle<RgbaColor?> rawTarget)) return default;
        RgbaColor? target = rawTarget.Value;
        if (LocalStyle.TryGet(property, out RgbaColor? localValue))
        {
            StyleSource localSource = new(StyleOrigin.Local);
            return CreateUnanimatedBorderColorUpdate(localValue, localSource);
        }
        int index = GetBorderColorIndex(property);
        BorderColorTransitionRecord state = _additionalTransitionState?.BorderColorTransitions[index] ?? default;
        if (!state.Active || IsExpired(state, timestamp))
            return CreateUnanimatedBorderColorUpdate(target, rawTarget.Source);

        return new(state,
            new EffectiveStyle<RgbaColor?>(SampleColour(state, timestamp), new StyleSource(StyleOrigin.Transition)));
    }

    internal void CommitBorderColor(StyleProperty<RgbaColor?> property, BorderColorPresentationCandidate candidate)
    {
        int index = GetBorderColorIndex(property);
        if (candidate.Transition.Active)
        {
            AdditionalTransitionState state = GetOrCreateAdditionalTransitionState();
            state.BorderColorTransitions[index] = candidate.Transition;
            state.BorderColorPresentations[index] = candidate.Presentation;
            return;
        }

        if (_additionalTransitionState is { } existing)
        {
            existing.BorderColorTransitions[index] = default;
            existing.BorderColorPresentations[index] = null;
            ReleaseAdditionalTransitionStateWhenIdle();
        }
    }

    internal bool HasActiveBorderColorTransition => _additionalTransitionState is { } state &&
        (state.BorderColorTransitions[0].Active || state.BorderColorTransitions[1].Active ||
         state.BorderColorTransitions[2].Active || state.BorderColorTransitions[3].Active);

    private static BorderColorPresentationCandidate CreateUnanimatedBorderColorUpdate(RgbaColor? target,
        StyleSource source) =>
        new(default, new EffectiveStyle<RgbaColor?>(target, source));

    private static bool TryCreateColourTransition(RgbaColor start, RgbaColor target, double requestedDuration,
        TransitionEasing easing, long timestamp, BorderColorTransitionRecord previous,
        out RgbaColor reverseTarget, out double reversingFactor, out double duration)
    {
        reverseTarget = start;
        bool isReversal = previous.Active && target == previous.ReverseTarget;
        if (!TryGetTransitionTiming(start != target, requestedDuration, previous.Active, isReversal,
            previous.ReversingFactor, previous.StartTimestamp, previous.DurationSeconds,
            previous.Easing, timestamp, out reversingFactor, out duration)) return false;
        reverseTarget = isReversal ? previous.EndValue : start;
        return true;
    }

    private static bool TryGetTransitionTiming(bool hasChange, double requestedDuration, bool wasActive,
        bool isReversal, double previousFactor, long previousStart, double previousDuration,
        TransitionEasing previousEasing, long timestamp, out double factor, out double duration)
    {
        factor = 1;
        duration = requestedDuration;
        if (!hasChange || requestedDuration <= 0) return false;
        if (!wasActive || !isReversal) return true;
        double progress = Ease(ElapsedProgress(previousStart, previousDuration, timestamp), previousEasing);
        factor = Math.Clamp(Math.Abs(progress * previousFactor + 1 - previousFactor), 0, 1);
        duration = requestedDuration * factor;
        return factor > 0;
    }

    private static bool TryNormaliseShadowPair(BoxShadowList? from, BoxShadowList? to,
        out BoxShadowList normalisedFrom, out BoxShadowList normalisedTo)
    {
        int count = Math.Max(from?.Count ?? 0, to?.Count ?? 0);
        if (count == 0)
        {
            normalisedFrom = null!;
            normalisedTo = null!;
            return false;
        }

        if (from is not null && to is not null && from.Count == to.Count)
        {
            for (int index = 0; index < count; index++)
            {
                if (from[index].Inset == to[index].Inset) continue;
                normalisedFrom = null!;
                normalisedTo = null!;
                return false;
            }
            normalisedFrom = from;
            normalisedTo = to;
            return true;
        }

        var fromLayers = new BoxShadow[count];
        var toLayers = new BoxShadow[count];
        for (int index = 0; index < count; index++)
        {
            BoxShadow? fromLayer = from is not null && index < from.Count ? from[index] : null;
            BoxShadow? toLayer = to is not null && index < to.Count ? to[index] : null;
            bool inset = fromLayer?.Inset ?? toLayer?.Inset ?? false;
            if (fromLayer is { } source && toLayer is { } target && source.Inset != target.Inset)
            {
                normalisedFrom = null!;
                normalisedTo = null!;
                return false;
            }

            fromLayers[index] = fromLayer ?? TransparentShadow(inset);
            toLayers[index] = toLayer ?? TransparentShadow(inset);
        }

        normalisedFrom = BoxShadowList.CreateOwned(fromLayers);
        normalisedTo = BoxShadowList.CreateOwned(toLayers);
        return true;

        static BoxShadow TransparentShadow(bool inset) =>
            new(0, 0, 0, 0, new RgbaColor(0, 0, 0, 0), inset);
    }

    private static BoxShadowPresentationCandidate CreateUnanimatedBoxShadowUpdate(BoxShadowList? target, StyleSource source) =>
        new(default, new EffectiveStyle<BoxShadowList?>(target, source));

    private static BoxShadowPresentationCandidate CreateShadowPresentation(BoxShadowTransitionRecord state,
        BoxShadowList sample) =>
        new(state, new EffectiveStyle<BoxShadowList?>(sample, new StyleSource(StyleOrigin.Transition)));

    private static bool IsExpired(BoxShadowTransitionRecord state, long timestamp) =>
        ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp) >= 1;

    private static BoxShadowList SampleShadow(BoxShadowTransitionRecord state, long timestamp)
    {
        double progress = Ease(ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp), state.Easing);
        if (progress <= 0) return state.StartValue;
        if (progress >= 1) return state.EndValue;
        var layers = new BoxShadow[state.StartValue.Count];
        for (int index = 0; index < layers.Length; index++)
        {
            BoxShadow from = state.StartValue[index];
            BoxShadow to = state.EndValue[index];
            RgbaColor colour = ColourInterpolation.InterpolatePremultipliedSrgb(from.Colour, to.Colour, progress)!;
            layers[index] = new BoxShadow(Lerp(from.OffsetX, to.OffsetX, progress),
                Lerp(from.OffsetY, to.OffsetY, progress), Lerp(from.Blur, to.Blur, progress),
                Lerp(from.Spread, to.Spread, progress), colour, from.Inset);
        }
        return BoxShadowList.CreateOwned(layers);
    }

    private static OpacityPresentationCandidate CreateUnanimatedOpacityUpdate(double target, StyleSource source) =>
        new(default, new EffectiveStyle<double>(target, source));

    private static OpacityPresentationCandidate CreateOpacityPresentation(OpacityTransitionRecord state,
        double sample) =>
        new(state, new EffectiveStyle<double>(sample, new StyleSource(StyleOrigin.Transition)));

    private static bool IsExpired(OpacityTransitionRecord state, long timestamp) =>
        ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp) >= 1;

    private static double SampleOpacity(OpacityTransitionRecord state, long timestamp) =>
        Lerp(state.StartValue, state.EndValue,
            Ease(ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp), state.Easing));

    private static double Lerp(double from, double to, double progress) => (1 - progress) * from + progress * to;

    private static bool IsExpired(BorderColorTransitionRecord state, long timestamp) =>
        ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp) >= 1;

    private static RgbaColor SampleColour(BorderColorTransitionRecord state, long timestamp)
    {
        double progress = Ease(ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp), state.Easing);
        return progress <= 0 ? state.StartValue : progress >= 1 ? state.EndValue :
            ColourInterpolation.InterpolatePremultipliedSrgb(state.StartValue, state.EndValue, progress);
    }

    internal BoxShadowPresentationCandidate BuildBoxShadowUpdate(long timestamp)
    {
        if (!TryGetBoxShadowTarget(out EffectiveStyle<BoxShadowList?> rawTarget)) return default;
        BoxShadowList? target = rawTarget.Value;
        StyleSource source = rawTarget.Source;
        if (LocalStyle.TryGet(StyleProperties.BoxShadow, out BoxShadowList? localValue))
            return CreateUnanimatedBoxShadowUpdate(localValue, new StyleSource(StyleOrigin.Local));

        TransitionEntry? matchedTransition = GetTransitionList().For(TransitionProperty.BoxShadow);
        if (matchedTransition is not { } declaration || !_hasPresentedStyleBaseline)
            return CreateUnanimatedBoxShadowUpdate(target, source);

        BoxShadowTransitionRecord previous = _additionalTransitionState?.BoxShadowTransition ?? default;
        bool wasActive = previous.Active && !IsExpired(previous, timestamp);
        BoxShadowList? currentPresentation = wasActive ? SampleShadow(previous, timestamp) : null;
        if (!wasActive && target == PresentedBoxShadow)
            return CreateUnanimatedBoxShadowUpdate(target, source);

        BoxShadowList? beforeValue = currentPresentation ??
            SamplePriorInheritedBoxShadow(timestamp, PresentedBoxShadow);
        if (!TryNormaliseShadowPair(beforeValue, target, out BoxShadowList from, out BoxShadowList to))
            return CreateUnanimatedBoxShadowUpdate(target, source);

        BoxShadowList current = from;
        if (wasActive && to == previous.EndValue)
            return CreateShadowPresentation(previous, current);
        if (!TryGetTransitionTiming(current != to, declaration.DurationSeconds, wasActive,
            wasActive && to == previous.ReverseTarget, previous.ReversingFactor, previous.StartTimestamp,
            previous.DurationSeconds, previous.Easing, timestamp, out double factor, out double duration))
            return CreateUnanimatedBoxShadowUpdate(target, source);

        BoxShadowList reverseTarget = wasActive && to == previous.ReverseTarget ? previous.EndValue : current;
        var state = new BoxShadowTransitionRecord(true, current, to, reverseTarget, factor, timestamp,
            duration, declaration.Easing);
        return CreateShadowPresentation(state, SampleShadow(state, timestamp));
    }

    internal BoxShadowPresentationCandidate BuildBoxShadowFrame(long timestamp)
    {
        if (!TryGetBoxShadowTarget(out EffectiveStyle<BoxShadowList?> rawTarget)) return default;
        if (LocalStyle.TryGet(StyleProperties.BoxShadow, out BoxShadowList? localValue))
            return CreateUnanimatedBoxShadowUpdate(localValue, new StyleSource(StyleOrigin.Local));
        BoxShadowTransitionRecord state = _additionalTransitionState?.BoxShadowTransition ?? default;
        if (!state.Active || IsExpired(state, timestamp))
            return CreateUnanimatedBoxShadowUpdate(rawTarget.Value, rawTarget.Source);
        return CreateShadowPresentation(state, SampleShadow(state, timestamp));
    }

    internal void CommitBoxShadow(BoxShadowPresentationCandidate candidate)
    {
        if (candidate.Transition.Active)
        {
            AdditionalTransitionState state = GetOrCreateAdditionalTransitionState();
            state.BoxShadowTransition = candidate.Transition;
            state.BoxShadowPresentation = candidate.Presentation;
            return;
        }
        if (_additionalTransitionState is { } existing)
        {
            existing.BoxShadowTransition = default;
            existing.BoxShadowPresentation = null;
            ReleaseAdditionalTransitionStateWhenIdle();
        }
    }

    internal OpacityPresentationCandidate BuildOpacityUpdate(long timestamp)
    {
        if (!TryGetOpacityTarget(out EffectiveStyle<double> rawTarget)) return default;
        double target = rawTarget.Value;
        StyleSource source = rawTarget.Source;
        if (LocalStyle.TryGet(StyleProperties.Opacity, out double localValue))
            return CreateUnanimatedOpacityUpdate(localValue, new StyleSource(StyleOrigin.Local));

        TransitionEntry? matchedTransition = GetTransitionList().For(TransitionProperty.Opacity);
        if (matchedTransition is not { } declaration || !_hasPresentedStyleBaseline)
            return CreateUnanimatedOpacityUpdate(target, source);

        OpacityTransitionRecord previous = _additionalTransitionState?.OpacityTransition ?? default;
        bool wasActive = previous.Active && !IsExpired(previous, timestamp);
        if (wasActive && target == previous.EndValue)
            return CreateOpacityPresentation(previous, SampleOpacity(previous, timestamp));
        if (!wasActive && target == PresentedOpacity)
            return CreateUnanimatedOpacityUpdate(target, source);
        double current = wasActive
            ? SampleOpacity(previous, timestamp)
            : SamplePriorInheritedOpacity(timestamp, PresentedOpacity);
        if (!TryGetTransitionTiming(current != target, declaration.DurationSeconds, wasActive,
            wasActive && target == previous.ReverseTarget, previous.ReversingFactor,
            previous.StartTimestamp, previous.DurationSeconds, previous.Easing, timestamp,
            out double factor, out double duration))
            return CreateUnanimatedOpacityUpdate(target, source);

        double reverseTarget = wasActive && target == previous.ReverseTarget ? previous.EndValue : current;
        var state = new OpacityTransitionRecord(true, current, target, reverseTarget, factor, timestamp,
            duration, declaration.Easing);
        return CreateOpacityPresentation(state, SampleOpacity(state, timestamp));
    }

    internal OpacityPresentationCandidate BuildOpacityFrame(long timestamp)
    {
        if (!TryGetOpacityTarget(out EffectiveStyle<double> rawTarget)) return default;
        if (LocalStyle.TryGet(StyleProperties.Opacity, out double localValue))
            return CreateUnanimatedOpacityUpdate(localValue, new StyleSource(StyleOrigin.Local));
        OpacityTransitionRecord state = _additionalTransitionState?.OpacityTransition ?? default;
        if (!state.Active || IsExpired(state, timestamp) || rawTarget.Value != state.EndValue)
            return CreateUnanimatedOpacityUpdate(rawTarget.Value, rawTarget.Source);
        return CreateOpacityPresentation(state, SampleOpacity(state, timestamp));
    }

    internal void CommitOpacity(OpacityPresentationCandidate candidate)
    {
        if (candidate.Transition.Active)
        {
            AdditionalTransitionState state = GetOrCreateAdditionalTransitionState();
            state.OpacityTransition = candidate.Transition;
            state.OpacityPresentation = candidate.Presentation;
            return;
        }
        if (_additionalTransitionState is { } existing)
        {
            existing.OpacityTransition = default;
            existing.OpacityPresentation = null;
            ReleaseAdditionalTransitionStateWhenIdle();
        }
    }

    private static TransformPresentationCandidate CreateUnanimatedTransformUpdate(TransformList target, StyleSource source) =>
        new(default, new EffectiveStyle<TransformList>(target, source));

    private static TransformPresentationCandidate CreateTransformPresentation(TransformTransitionRecord state, TransformList sample) =>
        new(state, new EffectiveStyle<TransformList>(sample, new StyleSource(StyleOrigin.Transition)));

    private static bool IsExpired(TransformTransitionRecord state, long timestamp) =>
        ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp) >= 1;

    private static TransformList SampleTransform(TransformTransitionRecord state, long timestamp) =>
        TransformList.Interpolate(state.StartValue, state.EndValue,
            Ease(ElapsedProgress(state.StartTimestamp, state.DurationSeconds, timestamp), state.Easing));

    internal bool TryGetTransformTarget(out EffectiveStyle<TransformList> value) =>
        TryGetUnanimatedStyle(StyleProperties.Transform, out value);

    internal TransformPresentationCandidate BuildTransformUpdate(long timestamp)
    {
        if (!TryGetTransformTarget(out EffectiveStyle<TransformList> rawTarget)) return default;
        TransformList target = rawTarget.Value;
        StyleSource source = rawTarget.Source;
        if (LocalStyle.TryGet(StyleProperties.Transform, out TransformList localValue))
            return CreateUnanimatedTransformUpdate(localValue, new StyleSource(StyleOrigin.Local));

        TransitionEntry? matchedTransition = GetTransitionList().For(TransitionProperty.Transform);
        if (matchedTransition is not { } declaration || !_hasPresentedStyleBaseline)
            return CreateUnanimatedTransformUpdate(target, source);

        TransformTransitionRecord previous = _additionalTransitionState?.TransformTransition ?? default;
        bool wasActive = previous.Active && !IsExpired(previous, timestamp);
        if (wasActive && target.Equals(previous.EndValue))
            return CreateTransformPresentation(previous, SampleTransform(previous, timestamp));
        if (!wasActive && target.Equals(PresentedTransform))
            return CreateUnanimatedTransformUpdate(target, source);
        TransformList current = wasActive
            ? SampleTransform(previous, timestamp)
            : SamplePriorInheritedTransform(timestamp, PresentedTransform);
        if (!TryGetTransitionTiming(!current.Equals(target), declaration.DurationSeconds, wasActive,
            wasActive && target.Equals(previous.ReverseTarget), previous.ReversingFactor,
            previous.StartTimestamp, previous.DurationSeconds, previous.Easing, timestamp,
            out double factor, out double duration))
            return CreateUnanimatedTransformUpdate(target, source);

        TransformList reverseTarget = wasActive && target.Equals(previous.ReverseTarget) ? previous.EndValue : current;
        var state = new TransformTransitionRecord(true, current, target, reverseTarget, factor, timestamp,
            duration, declaration.Easing);
        return CreateTransformPresentation(state, SampleTransform(state, timestamp));
    }

    internal TransformPresentationCandidate BuildTransformFrame(long timestamp)
    {
        if (!TryGetTransformTarget(out EffectiveStyle<TransformList> rawTarget)) return default;
        if (LocalStyle.TryGet(StyleProperties.Transform, out TransformList localValue))
            return CreateUnanimatedTransformUpdate(localValue, new StyleSource(StyleOrigin.Local));
        TransformTransitionRecord state = _additionalTransitionState?.TransformTransition ?? default;
        if (!state.Active || IsExpired(state, timestamp) || !rawTarget.Value.Equals(state.EndValue))
            return CreateUnanimatedTransformUpdate(rawTarget.Value, rawTarget.Source);
        return CreateTransformPresentation(state, SampleTransform(state, timestamp));
    }

    internal bool CommitTransform(TransformPresentationCandidate candidate)
    {
        EffectiveStyle<TransformList>? previousPresentation = _additionalTransitionState?.TransformPresentation;
        bool changed = !Equals(previousPresentation?.Value, candidate.Presentation?.Value);
        if (candidate.Transition.Active)
        {
            AdditionalTransitionState state = GetOrCreateAdditionalTransitionState();
            state.TransformTransition = candidate.Transition;
            state.TransformPresentation = candidate.Presentation;
            return changed;
        }
        if (_additionalTransitionState is { } existing)
        {
            existing.TransformTransition = default;
            existing.TransformPresentation = null;
            ReleaseAdditionalTransitionStateWhenIdle();
        }
        return changed;
    }

    internal AdditionalTransitionState? BuildAdditionalTransitionUpdate(long timestamp)
    {
        AdditionalTransitionState? state = null;
        for (int index = 0; index < BorderColorProperties.Length; index++)
        {
            StyleProperty<RgbaColor?> property = BorderColorProperties[index];
            BorderColorPresentationCandidate borderColour = BuildBorderColorUpdate(property, timestamp);
            if (!borderColour.Transition.Active) continue;
            state ??= new AdditionalTransitionState();
            state.BorderColorTransitions[index] = borderColour.Transition;
            state.BorderColorPresentations[index] = borderColour.Presentation;
        }

        BoxShadowPresentationCandidate boxShadow = BuildBoxShadowUpdate(timestamp);
        if (boxShadow.Transition.Active)
        {
            state ??= new AdditionalTransitionState();
            state.BoxShadowTransition = boxShadow.Transition;
            state.BoxShadowPresentation = boxShadow.Presentation;
        }

        OpacityPresentationCandidate opacity = BuildOpacityUpdate(timestamp);
        if (opacity.Transition.Active)
        {
            state ??= new AdditionalTransitionState();
            state.OpacityTransition = opacity.Transition;
            state.OpacityPresentation = opacity.Presentation;
        }

        TransformPresentationCandidate transform = BuildTransformUpdate(timestamp);
        if (transform.Transition.Active)
        {
            state ??= new AdditionalTransitionState();
            state.TransformTransition = transform.Transition;
            state.TransformPresentation = transform.Presentation;
        }
        return state;
    }

    internal void CommitAdditionalTransitionUpdate(AdditionalTransitionState? state) =>
        _additionalTransitionState = state;

    internal bool TryGetBackgroundColorTarget(out EffectiveStyle<RgbaColor?> value)
    {
        if (_effective.TryGetValue(StyleProperties.BackgroundColor, out var boxed))
        { value = new EffectiveStyle<RgbaColor?>((RgbaColor?)boxed.ValueUntyped, boxed.Source); return true; }
        value = default;
        return false;
    }

    internal bool HasCommittedBackgroundColor => _hasCommittedBackgroundTarget;
    internal StyleSource CommittedBackgroundColorSource => _committedBackgroundSource;
    internal void SetBackgroundColorCascadeImportant(bool important) => _backgroundColorCascadeImportant = important;

    internal readonly record struct BackgroundColorPresentationCandidate(bool HasTarget, RgbaColor? Target, StyleSource Source,
        BackgroundColorTransitionRecord Transition, EffectiveStyle<RgbaColor?>? Presentation, bool BackgroundImportant = false);

    internal readonly record struct BackgroundColorTransitionRecord(bool Active, RgbaColor? StartValue, RgbaColor? EndValue,
        RgbaColor? ReverseTarget, double ReversingFactor, long StartTimestamp, double DurationSeconds, TransitionEasing Easing, bool Completed,
        BackgroundColorKeyframeAnimation? Animation);

    internal BackgroundColorPresentationCandidate BuildBackgroundColorUpdate(RgbaColor? beforeValue, long timestamp,
        bool rendered, EffectiveStyle<RgbaColor?>? inheritedPresentation)
        => BuildBackgroundColorUpdateCore(beforeValue, timestamp, rendered, inheritedPresentation) with
        { BackgroundImportant = _backgroundColorCascadeImportant };

    private BackgroundColorPresentationCandidate BuildBackgroundColorUpdateCore(RgbaColor? beforeValue, long timestamp,
        bool rendered, EffectiveStyle<RgbaColor?>? inheritedPresentation)
    {
        if (!TryGetBackgroundColorTarget(out var rawTarget)) return default;
        RgbaColor? to = rawTarget.Value;
        StyleSource source = rawTarget.Source;
        if (!rendered) return new(false, to, source, default, null);
        if (LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? localValue))
        {
            var localSource = new StyleSource(StyleOrigin.Local);
            return new(true, localValue, localSource, default, new EffectiveStyle<RgbaColor?>(localValue, localSource));
        }

        BackgroundColorKeyframeAnimation? animation = _effective.TryGetValue(StyleProperties.BackgroundAnimation, out var animationValue)
            ? (BackgroundColorKeyframeAnimation?)animationValue.ValueUntyped : null;
        if (animation is { } keyframes)
        {
            BackgroundColorPresentationCandidate CreateKeyframeUpdate(BackgroundColorTransitionRecord state) =>
                _backgroundColorCascadeImportant
                    ? CreateUnanimatedBackgroundUpdate(to, source, state, inheritedPresentation)
                    : new(true, to, source, state,
                        new EffectiveStyle<RgbaColor?>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));

            BackgroundColorTransitionRecord animationState = _backgroundTransition;
            if (Equals(animationState.Animation, keyframes) && animationState.Active)
            {
                if (IsExpired(animationState, timestamp))
                {
                    var completed = new BackgroundColorTransitionRecord(false, null, null, null, 1, timestamp, 0,
                        keyframes.Easing, true, keyframes);
                    return CreateUnanimatedBackgroundUpdate(to, source, completed, inheritedPresentation);
                }
                return CreateKeyframeUpdate(animationState);
            }
            if (Equals(animationState.Animation, keyframes) && animationState.Completed)
                return CreateUnanimatedBackgroundUpdate(to, source, animationState, inheritedPresentation);
            var started = new BackgroundColorTransitionRecord(true, keyframes.From, keyframes.To, null, 1, timestamp,
                keyframes.DurationSeconds, keyframes.Easing, false, keyframes);
            return CreateKeyframeUpdate(started);
        }
        TransitionEntry? matchedTransition = GetTransitionList().For(TransitionProperty.BackgroundColor);
        if (matchedTransition is not { } declaration)
            return CreateUnanimatedBackgroundUpdate(to, source, default, inheritedPresentation);
        double duration = declaration.DurationSeconds;
        bool targetChanged = !_hasCommittedBackgroundTarget || _committedBackgroundTarget != to;
        BackgroundColorTransitionRecord state = _backgroundTransition;
        if (state.Animation is not null) state = default;
        if (state.Active && IsExpired(state, timestamp))
            state = new(false, null, null, null, 1, timestamp, 0, declaration.Easing, true, state.Animation);
        if (!targetChanged)
        {
            if (state.Active)
                return new(true, to, source, state, new EffectiveStyle<RgbaColor?>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
            if (state.Completed)
                return CreateUnanimatedBackgroundUpdate(to, source, state, inheritedPresentation);
            if (_hasCommittedBackgroundTarget && beforeValue != to && duration > 0)
                return CreateBackgroundTransitionUpdate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
            return CreateUnanimatedBackgroundUpdate(to, source, state, inheritedPresentation);
        }

        if (state.Active)
        {
            RgbaColor? current = Sample(state, timestamp);
            if (current == to || duration <= 0) return CreateUnanimatedBackgroundUpdate(to, source, default, inheritedPresentation);
            if (to == state.ReverseTarget)
            {
                double progress = EasedProgress(state, timestamp);
                double factor = Math.Clamp(Math.Abs(progress * state.ReversingFactor + 1 - state.ReversingFactor), 0, 1);
                if (factor == 0) return CreateUnanimatedBackgroundUpdate(to, source, default, inheritedPresentation);
                return CreateBackgroundTransitionUpdate(current, to, state.EndValue, factor, duration * factor, timestamp, declaration.Easing, source);
            }
            return CreateBackgroundTransitionUpdate(current, to, current, 1, duration, timestamp, declaration.Easing, source);
        }
        if (beforeValue == to || duration <= 0)
            return CreateUnanimatedBackgroundUpdate(to, source, default, inheritedPresentation);
        return CreateBackgroundTransitionUpdate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
    }

    internal BackgroundColorPresentationCandidate BuildBackgroundColorFrame(long timestamp, EffectiveStyle<RgbaColor?>? inheritedPresentation)
        => BuildBackgroundColorFrameCore(timestamp, inheritedPresentation) with
        { BackgroundImportant = _committedBackgroundImportant };

    private BackgroundColorPresentationCandidate BuildBackgroundColorFrameCore(long timestamp, EffectiveStyle<RgbaColor?>? inheritedPresentation)
    {
        if (!_hasCommittedBackgroundTarget) return default;
        if (_backgroundTransition.Active)
        {
            if (IsExpired(_backgroundTransition, timestamp))
            {
                var completed = new BackgroundColorTransitionRecord(false, null, null, null, 1, timestamp, 0,
                    _backgroundTransition.Easing, true, _backgroundTransition.Animation);
                return CreateUnanimatedBackgroundUpdate(_committedBackgroundTarget, _committedBackgroundSource, completed, inheritedPresentation);
            }
            if (_committedBackgroundImportant && _backgroundTransition.Animation is not null)
                return CreateUnanimatedBackgroundUpdate(_committedBackgroundTarget, _committedBackgroundSource, _backgroundTransition, inheritedPresentation);
            EffectiveStyle<RgbaColor?> presentation = new(Sample(_backgroundTransition, timestamp), new StyleSource(StyleOrigin.Transition));
            return new(true, _committedBackgroundTarget, _committedBackgroundSource, _backgroundTransition, presentation);
        }
        return CreateUnanimatedBackgroundUpdate(_committedBackgroundTarget, _committedBackgroundSource, _backgroundTransition, inheritedPresentation);
    }

    internal void CommitBackgroundColorUpdate(BackgroundColorPresentationCandidate candidate)
    {
        if (!candidate.HasTarget)
        {
            _backgroundTransition = default;
            _hasCommittedBackgroundTarget = false;
            _committedBackgroundTarget = null;
            _committedBackgroundSource = default;
            _backgroundPresentation = null;
            _committedBackgroundImportant = false;
            return;
        }
        _committedBackgroundTarget = candidate.Target;
        _committedBackgroundSource = candidate.Source;
        _backgroundTransition = candidate.Transition;
        _hasCommittedBackgroundTarget = true;
        _backgroundPresentation = candidate.Presentation;
        _committedBackgroundImportant = candidate.BackgroundImportant;
    }

    internal void CommitBackgroundColorFrame(BackgroundColorPresentationCandidate candidate)
    {
        if (!candidate.HasTarget) return;
        _backgroundTransition = candidate.Transition;
        _backgroundPresentation = candidate.Presentation;
        _committedBackgroundImportant = candidate.BackgroundImportant;
    }

    internal bool HasActiveBackgroundColorTransition => _backgroundTransition.Active;

    internal void ClearStyleTransitionState()
    {
        _radiusTransitions = default;
        _hasCommittedRadiusTargets = default;
        _committedRadiusTargets = default;
        _committedRadiusSources = default;
        _radiusPresentations = default;
        _backgroundTransition = default;
        _hasCommittedBackgroundTarget = false;
        _committedBackgroundTarget = null;
        _committedBackgroundSource = default;
        _backgroundPresentation = null;
        _committedBackgroundImportant = false;
        _additionalTransitionState = null;
        _presentedStyleValues = null;
        _presentedBorderColor = default;
        _hasPresentedStyleBaseline = false;
    }

    private void OnLocalStyleValueChanged(IStyleProperty property, bool hadOldValue, object? oldValue,
        bool hasNewValue, object? newValue)
    {
        int radiusIndex = GetBorderRadiusCornerIndex(property);
        bool hasCommittedRadius = radiusIndex >= 0 && _hasCommittedRadiusTargets[radiusIndex];
        bool hasCommittedBackground = ReferenceEquals(property, StyleProperties.BackgroundColor) &&
            _hasCommittedBackgroundTarget;
        bool hasElementChild = (hasCommittedRadius || hasCommittedBackground) &&
            InternalChildren.Any(child => child is UiElement);
        OnOwnedLocalStyleValueChanged(property, hadOldValue, oldValue, hasNewValue, newValue);

        if (hasNewValue && (hasCommittedRadius || hasCommittedBackground) &&
            (UiNode.FindOwnerRoot(this)?.IsPreparingPresentation == true || hasElementChild))
        {
            // Local values already win reads, but children need the old parent clock until publication.
            return;
        }

        if (hasNewValue && newValue is double localCornerRadius && radiusIndex >= 0)
        {
            SetLocalBorderRadiusPresentation(radiusIndex, localCornerRadius);
        }
        else if (hasNewValue && ReferenceEquals(property, StyleProperties.BackgroundColor) &&
            _hasCommittedBackgroundTarget &&
            LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? localBackground))
        {
            _backgroundColorCascadeImportant = false;
            _backgroundTransition = default;
            _committedBackgroundTarget = localBackground;
            _committedBackgroundSource = new StyleSource(StyleOrigin.Local);
            _backgroundPresentation = new EffectiveStyle<RgbaColor?>(localBackground, _committedBackgroundSource);
            _committedBackgroundImportant = false;
        }
    }

    private void SetLocalBorderRadiusPresentation(int index, double radius)
    {
        if (!_hasCommittedRadiusTargets[index]) return;
        StyleSource source = new(StyleOrigin.Local);
        _radiusTransitions[index] = default;
        _committedRadiusTargets[index] = radius;
        _committedRadiusSources[index] = source;
        _radiusPresentations[index] = new EffectiveStyle<double>(radius, source);
    }

    internal virtual bool AllowsLegacyFontFamilyOverride => false;
    internal virtual void OnOwnedLocalStyleValueChanged(IStyleProperty property, bool hadOldValue, object? oldValue,
        bool hasNewValue, object? newValue) { }

    private void OnLocalStyleMutation(LocalStyleMutation mutation, bool notifies)
    {
        _localStyleMutationCapture?.Add(mutation);
        _pendingNotifyingLocalStyleMutation = notifies &&
            (IsLocalGeometryReplacement(mutation) || IsLocalBackgroundColorAssignment(mutation)) ? mutation : null;
    }

    private static bool IsLocalGeometryReplacement(LocalStyleMutation mutation) =>
        StyleResolver.IsRawLocalGeometryWrite(mutation) && !Equals(mutation.OldValue, mutation.NewValue);

    private static bool IsLocalBackgroundColorAssignment(LocalStyleMutation mutation) =>
        mutation.HasNewValue &&
        ReferenceEquals(mutation.Property, StyleProperties.BackgroundColor) &&
        mutation.AfterRevision == unchecked(mutation.BeforeRevision + 1);

    internal void BeginRecordingLocalStyleChanges()
    {
        VerifyOwnerThread();
        if (_localStyleMutationCapture is not null) throw new InvalidOperationException("A local style mutation capture is already active.");
        _localStyleMutationCaptureStart = LocalStyle.Revision;
        _localStyleCaptureOwnerThreadId = OwnerThreadId;
        _localStyleCaptureAttachment = AttachmentVersion;
        _localStyleCaptureParent = Parent;
        _localStyleCaptureParentLinkRevision = ParentLinkRevision;
        _localStyleMutationCapture = new List<LocalStyleMutation>(5);
    }

    internal LocalStyleMutationBatch EndRecordingLocalStyleChanges()
    {
        VerifyOwnerThread();
        List<LocalStyleMutation> mutations = _localStyleMutationCapture ??
            throw new InvalidOperationException("No local style mutation capture is active.");
        _localStyleMutationCapture = null;
        return new(this, _localStyleCaptureOwnerThreadId, _localStyleCaptureAttachment, _localStyleCaptureParent,
            _localStyleCaptureParentLinkRevision, OwnerThreadId, AttachmentVersion, Parent, ParentLinkRevision,
            _localStyleMutationCaptureStart, LocalStyle.Revision, Array.AsReadOnly(mutations.ToArray()), mutations.Count);
    }

    internal void CancelRecordingLocalStyleChanges() => _localStyleMutationCapture = null;

    internal LocalGeometryStyleNotification? TakeLocalGeometryStyleNotification()
    {
        LocalGeometryStyleNotification? result = _activeLocalGeometryStyleNotificationPoisoned
            ? null : _activeLocalGeometryStyleNotification;
        _activeLocalGeometryStyleNotification = null;
        _activeLocalGeometryStyleNotificationPoisoned = false;
        return result;
    }

    internal LocalStyleMutation? TakeNotifyingBackgroundColorAssignment()
    {
        LocalStyleMutation? mutation = _pendingNotifyingLocalStyleMutation;
        if (mutation is not { } value || !ReferenceEquals(value.Property, StyleProperties.BackgroundColor)) return null;
        _pendingNotifyingLocalStyleMutation = null;
        return mutation;
    }

    internal void NotifyChangedWithLocalGeometryDetails(UiChangeKind kind, LocalGeometryStyleNotification notification)
    {
        VerifyOwnerThread();
        if (_activeLocalGeometryStyleNotification is not null)
        {
            _activeLocalGeometryStyleNotificationPoisoned = true;
            NotifyChanged(kind);
            return;
        }
        _activeLocalGeometryStyleNotification = notification;
        _activeLocalGeometryStyleNotificationPoisoned = false;
        try { NotifyChanged(kind); }
        finally { _activeLocalGeometryStyleNotification = null; _activeLocalGeometryStyleNotificationPoisoned = false; }
    }

    private static RadiusPresentationCandidate CreateUnanimatedRadiusUpdate(double target, StyleSource source,
        RadiusTransitionRecord? state, double? inherited) =>
        new(true, target, source, state,
            source.Origin == StyleOrigin.Inherited && inherited is double parentValue
                ? new EffectiveStyle<double>(parentValue, source)
                : new EffectiveStyle<double>(target, source));

    private static RadiusPresentationCandidate CreateRadiusTransitionUpdate(double start, double end, double reverseTarget, double factor,
        double duration, long timestamp, TransitionEasing easing, StyleSource source)
    {
        if (start == end || duration <= 0)
            return CreateUnanimatedRadiusUpdate(end, source, default, null);
        var state = new RadiusTransitionRecord(true, start, end, reverseTarget, factor, timestamp, duration, easing, false);
        return new(true, end, source, state,
            new EffectiveStyle<double>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
    }

    private static BackgroundColorPresentationCandidate CreateUnanimatedBackgroundUpdate(RgbaColor? target, StyleSource source,
        BackgroundColorTransitionRecord state, EffectiveStyle<RgbaColor?>? inherited) =>
        new(true, target, source, state, new EffectiveStyle<RgbaColor?>(
            source.Origin == StyleOrigin.Inherited && inherited is { } parentSample ? parentSample.Value : target, source));

    private static BackgroundColorPresentationCandidate CreateBackgroundTransitionUpdate(RgbaColor? start, RgbaColor? end,
        RgbaColor? reverseTarget, double factor, double duration, long timestamp, TransitionEasing easing, StyleSource source)
    {
        if (start == end || duration <= 0) return CreateUnanimatedBackgroundUpdate(end, source, default, null);
        var state = new BackgroundColorTransitionRecord(true, start, end, reverseTarget, factor, timestamp, duration, easing, false, null);
        return new(true, end, source, state, new EffectiveStyle<RgbaColor?>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
    }

    private static bool IsExpired(RadiusTransitionRecord state, long timestamp) => Progress(state, timestamp) >= 1;
    private static double Progress(RadiusTransitionRecord state, long timestamp)
    {
        if (!state.Active || state.DurationSeconds <= 0) return 1;
        double elapsedSeconds = (double)timestamp / System.Diagnostics.Stopwatch.Frequency -
            (double)state.StartTimestamp / System.Diagnostics.Stopwatch.Frequency;
        return Math.Clamp(elapsedSeconds / state.DurationSeconds, 0, 1);
    }
    private static double Sample(RadiusTransitionRecord record, long timestamp)
    {
        double progress = EasedProgress(record, timestamp);
        return (1 - progress) * record.StartValue + progress * record.EndValue;
    }
    private static bool IsExpired(BackgroundColorTransitionRecord state, long timestamp) => Progress(state, timestamp) >= 1;
    private static double Progress(BackgroundColorTransitionRecord state, long timestamp)
    {
        if (!state.Active || state.DurationSeconds <= 0) return 1;
        double elapsedSeconds = (double)timestamp / System.Diagnostics.Stopwatch.Frequency -
            (double)state.StartTimestamp / System.Diagnostics.Stopwatch.Frequency;
        return Math.Clamp(elapsedSeconds / state.DurationSeconds, 0, 1);
    }
    private static RgbaColor? Sample(BackgroundColorTransitionRecord record, long timestamp)
    {
        double progress = EasedProgress(record, timestamp);
        if (progress <= 0) return record.StartValue;
        if (progress >= 1) return record.EndValue;
        return ColourInterpolation.InterpolatePremultipliedSrgb(record.StartValue, record.EndValue, progress);
    }

    private static double EasedProgress(RadiusTransitionRecord state, long timestamp) => Ease(Progress(state, timestamp), state.Easing);
    private static double EasedProgress(BackgroundColorTransitionRecord state, long timestamp) => Ease(Progress(state, timestamp), state.Easing);

    private static double Ease(double progress, TransitionEasing easing)
    {
        if (easing == TransitionEasing.Linear || progress is <= 0 or >= 1) return progress;
        (double x1, double y1, double x2, double y2) = easing == TransitionEasing.Ease
            ? (0.25, 0.1, 0.25, 1d)
            : (0d, 0d, 0.58, 1d);
        static double Bezier(double a, double b, double t)
        {
            double inverse = 1 - t;
            return 3 * inverse * inverse * t * a + 3 * inverse * t * t * b + t * t * t;
        }
        static double BezierDerivative(double a, double b, double t)
        {
            double inverse = 1 - t;
            return 3 * inverse * inverse * a + 6 * inverse * t * (b - a) + 3 * t * t * (1 - b);
        }

        // Solve x(t) = elapsed progress; the bounded bisection keeps flat cubic tangents stable.
        double low = 0, high = 1, t = progress;
        for (int i = 0; i < 5; i++)
        {
            double error = Bezier(x1, x2, t) - progress;
            double slope = BezierDerivative(x1, x2, t);
            if (Math.Abs(error) < 1e-7 || slope < 1e-7) break;
            double next = t - error / slope;
            if (next <= low || next >= high) break;
            t = next;
        }
        for (int i = 0; i < 20; i++)
        {
            double x = Bezier(x1, x2, t);
            if (Math.Abs(x - progress) < 1e-7) break;
            if (x < progress) low = t; else high = t;
            t = (low + high) / 2;
        }
        return Bezier(y1, y2, t);
    }

    internal IEnumerable<IStyleProperty> EffectivePropertyKeys
    {
        get
        {
            VerifyOwnerThread();
            foreach (var property in _effective.Keys) yield return (IStyleProperty)property;
        }
    }
    internal void OnOwnerAttached()
    {
        MarkComponentStylesOnRoot();
        ClearStyleTransitionState();
        OnAttached();
        OnTreeAttached();
    }
    internal void OnOwnerDetaching()
    {
        Exception? failure = null;
        ClearStyleTransitionState();
        _hasPresentedStyleBaseline = false;
        try { SetInteractionState(hovered: false, active: false, focused: false); }
        catch (Exception error) { failure = error; }
        try { OnDetaching(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        try { OnTreeDetaching(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    internal virtual void OnAttached() { }
    internal virtual void OnDetaching() { }
    /// <summary>Chooses the focusable control used when this composite receives a focus request.</summary>
    /// <returns>A live descendant control, or <see langword="null"/> when the composite has no focus target.</returns>
    /// <remarks>Override this for composites such as a search field whose editor is the useful focus target.</remarks>
    protected virtual Control? GetFocusTarget() => null;

    private bool IsFocusTargetDescendant(Control target)
    {
        if (IsDisposed || target.IsDisposed || !target.IsAttached) return false;
        int? ownerThread = OwnerThreadId;
        if (ownerThread is null || target.OwnerThreadId != ownerThread)
            return false;

        for (UiNode? current = target.Parent; current is not null; current = current.Parent)
            if (ReferenceEquals(current, this)) return true;
        return false;
    }

    /// <summary>Runs after this element receives its tree owner during attachment.</summary>
    /// <remarks>Override to initialise state that requires attachment. The owner thread is assigned before this hook, but child attachment runs after it; do not assume resolved styles or completed layout.</remarks>
    protected virtual void OnTreeAttached() { }
    /// <summary>Runs while this element is still associated with its UI tree, before detachment completes.</summary>
    /// <remarks>Override to release attachment-specific state. Do not assume the element remains attached after this callback returns.</remarks>
    protected virtual void OnTreeDetaching() { }
    internal virtual void OnEnabledChanged(bool previous, bool current) { }
    internal virtual void ValidateForAttachment(int ownerThreadId) { }
    internal virtual void OnThemeAppearanceResolved(ThemeAppearance appearance) { }
    internal virtual UiChangeKind ChildContentChangeKind => UiChangeKind.InlineContent;
    internal virtual bool TryCaptureTextAutoScroll(LogicalBounds bounds, out TextAutoScrollReceipt receipt,
        out LogicalBounds textViewport, out bool hasScrollRange)
    {
        receipt = default;
        textViewport = default;
        hasScrollRange = false;
        return false;
    }
    internal virtual bool TryCalculateTextAutoScrollMotion(TextAutoScrollReceipt receipt, LogicalBounds bounds,
        double displacementX, double displacementY, out TextAutoScrollMotion motion)
    {
        motion = default;
        return false;
    }
    internal virtual bool ApplyTextAutoScroll(TextAutoScrollReceipt receipt, LogicalBounds bounds,
        TextAutoScrollMotion motion, double elapsedSeconds) => false;
    internal virtual CapturedControl? CaptureTextAutoScrollMarker(double anchorX, double anchorY) => null;

    internal static void DisposeOwnedPart(UiElement owner, UiNode part)
    {
        if (part.IsDisposed) return;
        if (ReferenceEquals(part.Parent, owner) && !owner.IsDisposed)
        {
            try { owner.RemoveChild(part); } catch { return; }
        }
        if (part.Parent is null)
        {
            try { part.Dispose(); } catch { }
        }
    }

    /// <summary>Checks that this element is not disposed and that access is on its attached tree's owning thread.</summary>
    /// <exception cref="ObjectDisposedException">This element has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The attached tree is owned by another thread.</exception>
    protected void VerifyOwnerThreadAccess() => VerifyOwnerThread();

    /// <summary>Raised for an admitted wheel operation over this element.</summary>
    /// <remarks>Set <see cref="UiPointerWheelEventArgs.Handled"/> to prevent the host's unhandled wheel action.</remarks>
    public event EventHandler<UiPointerWheelEventArgs>? PointerWheel
    {
        add
        {
            VerifyOwnerThreadAccess();
            _pointerWheel += value;
        }
        remove { VerifyOwnerThreadAccess(); _pointerWheel -= value; }
    }

    /// <summary>Handles an admitted wheel operation. Call base to raise <see cref="PointerWheel"/>.</summary>
    /// <param name="args">The immutable wheel facts and mutable handled result.</param>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnPointerWheel(UiPointerWheelEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _pointerWheel?.Invoke(this, args);
    }

    /// <summary>Reports whether the exact hit is a current private part whose wheel input this element owns.</summary>
    /// <param name="hit">The original frontmost hit element.</param>
    /// <returns><see langword="true"/> when this element owns wheel input for <paramref name="hit"/>.</returns>
    /// <remarks>This synchronous query must only inspect current membership. Handle input in <see cref="OnPointerWheel"/>.</remarks>
    protected internal virtual bool OwnsPointerWheelPart(UiElement hit) => false;

    internal bool RaisePointerWheel(UiPointerWheelEventArgs args)
    {
        VerifyOwnerThread();
        if (IsDisposed) return false;
        OnPointerWheel(args);
        return args.Handled;
    }

    internal void ClearPointerWheelSubscribers() => _pointerWheel = null;

    /// <summary>Requests another paint after changing subclass-owned visual state.</summary>
    protected void InvalidatePaint()
    {
        VerifyOwnerThread();
        unchecked { _extensionInvalidationRevision++; }
        NotifyChanged(UiChangeKind.Paint);
    }

    /// <summary>Requests layout and paint after changing subclass-owned measured state.</summary>
    protected void InvalidateMeasure()
    {
        VerifyOwnerThread();
        unchecked { _extensionInvalidationRevision++; }
        NotifyChanged(UiChangeKind.Layout);
    }

    /// <summary>Measures content owned by a derived element outside its child arrangement.</summary>
    /// <param name="input">The available layout constraints and base measurement.</param>
    /// <returns>The desired content measurement. The default returns <see cref="CustomControlMeasureInput.BaseMeasurement"/>.</returns>
    /// <remarks>The returned measurement is consumed by the shared layout engine. Use the input only during this callback; call <see cref="InvalidateMeasure"/> when subclass-owned measured state changes.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
    protected virtual CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.BaseMeasurement;
    }

    /// <summary>Declares that this element consumes the CSS custom property with the same name as a typed colour property.</summary>
    /// <param name="property">The non-inherited style property that supplies the colour default and paint effect.</param>
    /// <remarks>Register the property in the constructor before attachment. The CSS variable can be set on this element or inherited from an ancestor. If it is absent, the typed property supplies its initial colour.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The property name is not a CSS custom-property name, the property inherits, or it does not use the paint effect.</exception>
    /// <exception cref="InvalidOperationException">The element is attached, disposed or already declares a different property with the same name.</exception>
    protected void UseCssVariable(StyleProperty<RgbColor> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        RegisterCssVariable(property, StyleEffect.Paint);
    }

    /// <summary>Declares that this element consumes the CSS custom property with the same name as a typed length property.</summary>
    /// <param name="property">The non-inherited style property that supplies the non-negative length default and layout effect.</param>
    /// <remarks>Register the property in the constructor before attachment. The CSS variable can come from this element or an ancestor. Gubb resolves px, em and rem to logical pixels for this element. A missing variable uses the property's initial length.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The property name is not a CSS custom-property name, the property inherits, or its default or effect is unsuitable.</exception>
    /// <exception cref="InvalidOperationException">The element is attached, disposed or already declares a different property with the same name.</exception>
    protected void UseCssVariable(StyleProperty<double> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        RegisterCssVariable(property, StyleEffect.Layout);
    }

    private void RegisterCssVariable(IStyleProperty property, StyleEffect requiredEffect)
    {
        VerifyOwnerThread();
        if (OwnerThreadId is not null || IsDetaching)
            throw new InvalidOperationException("CSS variable inputs must be declared before the element is attached.");
        string name = GetCssVariableName(property);
        if (!CssAuthoredTokens.IsCustomPropertyName(name) || property.Inherited || property.Effect != requiredEffect)
            throw new ArgumentException("A CSS variable input requires a non-inherited custom-property name and its matching paint or layout effect.", nameof(property));
        if (property is StyleProperty<double> length && (!double.IsFinite(length.InitialValue) || length.InitialValue < 0))
            throw new ArgumentException("A CSS variable length input requires a finite, non-negative initial value.", nameof(property));

        if (_cssVariableProperties is not null)
        {
            foreach (IStyleProperty existing in _cssVariableProperties)
            {
                if (ReferenceEquals(existing, property)) return;
                if (string.Equals(GetCssVariableName(existing), name, StringComparison.Ordinal))
                    throw new InvalidOperationException($"CSS variable '{name}' already has a different typed input on this element.");
            }
        }

        (_cssVariableProperties ??= []).Add(property);
    }

    internal static string GetCssVariableName(IStyleProperty property) => property switch
    {
        StyleProperty<RgbColor> colour => colour.Name,
        StyleProperty<double> length => length.Name,
        _ => throw new ArgumentException("Only RGB colour and numeric length properties can consume CSS variables.", nameof(property))
    };

    internal bool IsCssVariableProperty(IStyleProperty property)
    {
        if (_cssVariableProperties is null) return false;
        foreach (IStyleProperty declared in _cssVariableProperties)
            if (ReferenceEquals(declared, property)) return true;
        return false;
    }

    internal IReadOnlyList<IStyleProperty> CssVariableProperties => _cssVariableProperties is { } properties
        ? properties : Array.Empty<IStyleProperty>();

    /// <summary>Records content drawing for this element.</summary>
    /// <param name="input">The captured content bounds and visual state.</param>
    /// <param name="drawing">The builder that records drawing commands.</param>
    /// <remarks>The default calls <see cref="CustomDrawingBuilder.DrawBaseContent"/>. Call base to keep ordinary content in its position, or omit it when replacing that content. The builder is sealed when this callback returns, and the captured commands are used for that paint rather than rereading live element state.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> or <paramref name="drawing"/> is <see langword="null"/>.</exception>
    protected virtual void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(drawing);
        drawing.DrawBaseContent();
    }

    internal void DispatchEvent<T>(T args, Action<T> hook, Action deliver) where T : EventArgs
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(hook);
        ArgumentNullException.ThrowIfNull(deliver);
        var previous = _extensionEventDelivery;
        _extensionEventDelivery = (args, deliver);
        try { hook(args); }
        finally { _extensionEventDelivery = previous; }
    }

    internal bool TryDeliverEvent(EventArgs args)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(args);
        if (_extensionEventDelivery is not { } delivery || !ReferenceEquals(delivery.Args, args)) return false;
        delivery.Deliver();
        return true;
    }

    internal bool HasCustomContentDrawing => _hasCustomContentDrawing;

    internal bool HasCustomContentMeasurement => _hasCustomContentMeasurement;

    internal TextSpacing GetEffectiveTextSpacing(double fontSize)
    {
        LineHeight lineHeight = TryGetEffectiveStyle(StyleProperties.LineHeight, out EffectiveStyle<LineHeight> effectiveLineHeight)
            ? effectiveLineHeight.Value : StyleProperties.LineHeight.InitialValue;
        double? letterSpacing = TryGetEffectiveStyle(StyleProperties.LetterSpacing, out EffectiveStyle<double?> effectiveLetterSpacing)
            ? effectiveLetterSpacing.Value : StyleProperties.LetterSpacing.InitialValue;

        return new TextSpacing(lineHeight.Resolve(fontSize), letterSpacing ?? 0);
    }

    internal CustomControlStyleSnapshot CaptureExtensionStyles() =>
        CaptureExtensionStyles(CaptureExtensionPadding());

    private CustomControlStyleSnapshot CaptureExtensionStyles(CustomContentPadding padding)
    {
        double fontSize = GetExtensionStyle(StyleProperties.FontSize);

        bool hasAllCorners = true;
        var radii = new BorderRadii(
            CaptureRadius(StyleProperties.BorderTopLeftRadius),
            CaptureRadius(StyleProperties.BorderTopRightRadius),
            CaptureRadius(StyleProperties.BorderBottomRightRadius),
            CaptureRadius(StyleProperties.BorderBottomLeftRadius));
        bool hasUniformRadius = hasAllCorners && radii.IsUniform;

        return new CustomControlStyleSnapshot(
            TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            fontSize,
            TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : StyleProperties.FontWeight.InitialValue,
            GetEffectiveTextSpacing(fontSize),
            TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour) ? colour.Value : StyleProperties.Color.InitialValue,
            TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) ? background.Value : null,
            hasUniformRadius ? radii.TopLeft : 0, hasUniformRadius,
            radii.TopLeft, radii.TopRight, radii.BottomRight, radii.BottomLeft,
            GetExtensionStyle(LayoutProperties.Width), GetExtensionStyle(LayoutProperties.Height),
            GetExtensionStyle(LayoutProperties.MinWidth), GetExtensionStyle(LayoutProperties.MaxWidth),
            GetExtensionStyle(LayoutProperties.MinHeight), GetExtensionStyle(LayoutProperties.MaxHeight),
            padding.Left, padding.Right, padding.Top, padding.Bottom,
            GetExtensionStyle(LayoutProperties.BorderTopWidth), GetExtensionStyle(LayoutProperties.BorderRightWidth),
            GetExtensionStyle(LayoutProperties.BorderBottomWidth), GetExtensionStyle(LayoutProperties.BorderLeftWidth),
            GetExtensionStyle(LayoutProperties.BorderTopColor), GetExtensionStyle(LayoutProperties.BorderRightColor),
            GetExtensionStyle(LayoutProperties.BorderBottomColor), GetExtensionStyle(LayoutProperties.BorderLeftColor));

        double CaptureRadius(StyleProperty<double> property)
        {
            if (TryGetEffectiveStyle(property, out EffectiveStyle<double> radius))
                return radius.Value;

            // Missing corners fall back to zero but do not establish a uniform radius.
            hasAllCorners = false;
            return property.InitialValue;
        }
    }

    internal CustomContentPadding CaptureExtensionPadding() => new(GetExtensionStyle(LayoutProperties.PaddingLeft),
        GetExtensionStyle(LayoutProperties.PaddingRight), GetExtensionStyle(LayoutProperties.PaddingTop),
        GetExtensionStyle(LayoutProperties.PaddingBottom));

    internal static LogicalBounds PaddingBounds(LogicalBounds contentBounds, CustomContentPadding padding) =>
        new(-padding.Left, -padding.Top, contentBounds.Width + padding.Left + padding.Right,
            contentBounds.Height + padding.Top + padding.Bottom);

    private T GetExtensionStyle<T>(StyleProperty<T> property) =>
        TryGetEffectiveStyle(property, out EffectiveStyle<T> style) ? style.Value : property.InitialValue;

    internal long ExtensionInvalidationRevision => _extensionInvalidationRevision;

    internal virtual void VerifyExtensionLeaf() { }

    internal CustomContentMeasurement MeasureExtensionContent(CustomControlMeasureInput input)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(input);
        long attachment = AttachmentVersion, parentRevision = ParentLinkRevision;
        long childRevision = ChildStructureRevision, invalidationRevision = _extensionInvalidationRevision;
        UiElement? parent = Parent;
        try
        {
            CustomContentMeasurement result = MeasureIntrinsicContent(input);
            VerifyExtensionCallbackCurrent(attachment, parentRevision, childRevision, invalidationRevision, parent);
            if (!double.IsFinite(result.MinContentWidth) || !double.IsFinite(result.PreferredContentWidth) ||
                !double.IsFinite(result.Height) || result.MinContentWidth < 0 ||
                result.PreferredContentWidth < result.MinContentWidth || result.Height < 0)
                throw new InvalidOperationException("Custom intrinsic measurement must return finite, non-negative, ordered dimensions.");
            return result;
        }
        finally { input.ClearCallbacks(); }
    }

    internal CustomContentDrawingCapture CaptureContentDrawing(LogicalBounds contentBounds,
        TextBoxGeometryPreparer? prepareTextBox, bool hasFocus, bool isPressed, bool isEnabled,
        long? paintTimestamp = null, CustomContentPadding? capturedPadding = null)
    {
        VerifyOwnerThread();
        VerifyExtensionLeaf();
        CustomContentPadding padding = capturedPadding ?? CaptureExtensionPadding();
        CustomControlStyleSnapshot styles = CaptureExtensionStyles(padding);
        var builder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId, prepareTextBox, styles);
        var input = new CustomControlPaintInput(contentBounds, PaddingBounds(contentBounds, padding),
            padding.Left, padding.Top, IsHovered, isPressed, hasFocus, isEnabled, styles,
            paintTimestamp ?? System.Diagnostics.Stopwatch.GetTimestamp());
        long attachment = AttachmentVersion, parentRevision = ParentLinkRevision;
        long childRevision = ChildStructureRevision, invalidationRevision = _extensionInvalidationRevision;
        UiElement? parent = Parent;
        try
        {
            BuildContentDrawing(input, builder);
            VerifyExtensionCallbackCurrent(attachment, parentRevision, childRevision, invalidationRevision, parent);
            VerifyExtensionLeaf();
            bool requestsNextFrame = builder.RequestedNextFrame;
            return new CustomContentDrawingCapture(padding, builder.Freeze(), requestsNextFrame);
        }
        finally { builder.Seal(); }
    }

    private void VerifyExtensionCallbackCurrent(long attachment, long parentRevision, long childRevision,
        long invalidationRevision, UiElement? parent)
    {
        if (IsDisposed || AttachmentVersion != attachment || ParentLinkRevision != parentRevision ||
            ChildStructureRevision != childRevision || _extensionInvalidationRevision != invalidationRevision ||
            !ReferenceEquals(Parent, parent))
            throw new InvalidOperationException("The UI element changed during an extension callback; retry the operation.");
    }

    /// <summary>Reads text recursively from this element's text runs and descendants.</summary>
    /// <returns>The concatenated text in child order.</returns>
    protected string GetPlainTextContent()
    {
        VerifyOwnerThread();
        IReadOnlyList<UiNode> children = InternalChildren;
        if (children.Count == 0) return string.Empty;
        if (children.Count == 1 && children[0] is UiText run) return run.Text;

        var text = new StringBuilder();
        foreach (UiNode child in children) AppendPlainText(child, text);
        return text.ToString();
    }

    /// <summary>Sets plain text, retaining one existing non-empty text child when possible.</summary>
    /// <param name="value">The replacement text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    protected void SetPlainTextContent(string value)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(value);
        IReadOnlyList<UiNode> children = InternalChildren;
        if (value.Length == 0 && children.Count == 0) return;
        if (value.Length != 0 && children.Count == 1 && children[0] is UiText text && text.Text.Length != 0)
        {
            text.Text = value;
            return;
        }
        foreach (var child in InternalChildren.ToArray()) RemoveChild(child);
        if (value.Length > 0) AddChild(new UiText(value));
    }

    private static void AppendPlainText(UiNode node, StringBuilder text)
    {
        if (node is UiText run) text.Append(run.Text);
        foreach (var child in node.InternalChildren) AppendPlainText(child, text);
    }

    private void OnStyleChanged()
    {
        VerifyOwnerThread();
        if (_pendingNotifyingLocalStyleMutation is { } mutation)
        {
            if (IsLocalGeometryReplacement(mutation))
            {
                _pendingNotifyingLocalStyleMutation = null;
                var batch = new LocalStyleMutationBatch(this, OwnerThreadId, AttachmentVersion, Parent, ParentLinkRevision,
                    OwnerThreadId, AttachmentVersion, Parent, ParentLinkRevision, mutation.BeforeRevision, mutation.AfterRevision,
                    Array.AsReadOnly(new[] { mutation }), 1);
                NotifyChangedWithLocalGeometryDetails(UiChangeKind.Style,
                    new LocalGeometryStyleNotification(this, Array.AsReadOnly(new[] { batch })));
            }
            else
            {
                try { NotifyChanged(UiChangeKind.Style); }
                finally
                {
                    if (_pendingNotifyingLocalStyleMutation == mutation) _pendingNotifyingLocalStyleMutation = null;
                }
            }
            return;
        }
        NotifyChanged(UiChangeKind.Style);
    }

    private static void ValidateClassToken(string className)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        if (className.Any(char.IsWhiteSpace)) throw new ArgumentException("A class name must be one non-whitespace token.", nameof(className));
    }

}

/// <summary>The root styling boundary for a UI tree.</summary>
/// <remarks>A root has no parent. A host attaches it as the top-level element for layout and input.</remarks>
public sealed class UiRoot : UiElement
{
    private bool _presentationInputsUnsettled;
    internal bool IsPreparingPresentation { get; set; }
    private StyleSheet[] _styleSheets = [];
    private StyleSheet[] _themeStyleSheets = [SuppliedThemes.GubbLight];
    private long _themeStyleSheetWriteVersion;
    private bool _themeStyleSheetsPinned;
    private bool _themeStyleSheetsInheritOwner;
    internal Action? ThemeStyleSheetsAssigned { get; set; }
    private BlockLayoutResult? _completedLayout;
    private Action? _updateLayout;
    private StyleResolver? _styleResolver;
    private LogicalBounds? _styleViewport;
    private IReadOnlyList<StyleResolutionDiagnostic> _ordinaryStyleDiagnostics = Array.Empty<StyleResolutionDiagnostic>();
    private bool _ordinaryStyleDiagnosticsTruncated;
    private IReadOnlyList<StyleResolutionDiagnostic> _styleDiagnostics = Array.Empty<StyleResolutionDiagnostic>();
    private bool _styleDiagnosticsTruncated;
    internal bool ResolveAllStyles { get; set; }
    internal bool HasParticipatingStyles { get; set; }

    // A hosted state change can skip whole branches. Only search for component sheets
    // after an owner supplies one, then clear the hint when the last sheet has gone.
    internal bool MayHaveComponentStyleSheets { get; set; }
    internal bool PresentationInputsUnsettled => _presentationInputsUnsettled;
    internal void ClearPresentationInputsUnsettled()
    {
        VerifyOwnerThread();
        _presentationInputsUnsettled = false;
    }
    internal void MarkPresentationInputsUnsettled()
    {
        VerifyOwnerThread();
        _presentationInputsUnsettled = true;
    }
    /// <summary>Gets a read-only snapshot of application style sheets assigned to this root.</summary>
    public IReadOnlyList<StyleSheet> StyleSheets { get { VerifyOwnerThread(); return Array.AsReadOnly(_styleSheets); } }
    /// <summary>Gets a read-only snapshot of framework theme style sheets assigned to this root.</summary>
    public IReadOnlyList<StyleSheet> ThemeStyleSheets { get { VerifyOwnerThread(); return Array.AsReadOnly(_themeStyleSheets); } }
    internal bool HasStyleSheetReferences(StyleSheet[] authorSheets, StyleSheet[] themeSheets)
    {
        VerifyOwnerThread();
        return SameReferences(_styleSheets, authorSheets) && SameReferences(_themeStyleSheets, themeSheets);
    }

    private static bool SameReferences(StyleSheet[] current, StyleSheet[] expected)
    {
        if (current.Length != expected.Length) return false;
        for (int index = 0; index < current.Length; index++)
            if (!ReferenceEquals(current[index], expected[index])) return false;
        return true;
    }
    /// <summary>Failed effective deferred CSS declarations from the last completed style update or eligible hidden-style read.</summary>
    public IReadOnlyList<StyleResolutionDiagnostic> StyleDiagnostics { get { VerifyOwnerThread(); return _styleDiagnostics; } }
    /// <summary>Whether the last style update contained more than 256 failed effective declarations.</summary>
    public bool StyleDiagnosticsTruncated { get { VerifyOwnerThread(); return _styleDiagnosticsTruncated; } }

    internal void PublishStyleDiagnostics(IReadOnlyList<StyleResolutionDiagnostic> diagnostics, bool truncated)
    {
        _ordinaryStyleDiagnostics = Array.AsReadOnly(diagnostics.ToArray());
        _ordinaryStyleDiagnosticsTruncated = truncated;
        _styleDiagnostics = _ordinaryStyleDiagnostics;
        _styleDiagnosticsTruncated = truncated;
    }

    internal bool HasOrdinaryStyleDiagnostics => _ordinaryStyleDiagnostics.Count != 0 || _ordinaryStyleDiagnosticsTruncated;

    internal void PublishHiddenStyleDiagnostics(IReadOnlyList<StyleResolutionDiagnostic> diagnostics, bool truncated)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        VerifyOwnerThread();
        const int maximum = 256;
        var combined = new List<StyleResolutionDiagnostic>(Math.Min(maximum, _ordinaryStyleDiagnostics.Count + diagnostics.Count));
        var seen = new HashSet<StyleResolutionDiagnostic>();
        bool wasTruncated = _ordinaryStyleDiagnosticsTruncated || truncated;
        foreach (StyleResolutionDiagnostic diagnostic in _ordinaryStyleDiagnostics)
        {
            if (!seen.Add(diagnostic)) continue;
            if (combined.Count == maximum) { wasTruncated = true; break; }
            combined.Add(diagnostic);
        }
        foreach (StyleResolutionDiagnostic diagnostic in diagnostics)
        {
            if (!seen.Add(diagnostic)) continue;
            if (combined.Count == maximum) { wasTruncated = true; break; }
            combined.Add(diagnostic);
        }
        _styleDiagnostics = Array.AsReadOnly(combined.ToArray());
        _styleDiagnosticsTruncated = wasTruncated;
    }

    internal bool TryResolveHiddenStyle(UiNode node, IStyleProperty property, out IEffectiveStyle value)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(property);
        value = default!;
        if (ResolveAllStyles || !HasParticipatingStyles || _styleResolver is null ||
            OwnerThreadId != Environment.CurrentManagedThreadId || node.IsDisposed || node.IsDetaching ||
            node.OwnerThreadId != OwnerThreadId)
            return false;

        UiElement? parent = node.Parent;
        bool beneathStoredNone = false;
        bool belongsToThisRoot = false;
        for (UiElement? current = parent; current is not null; current = current.Parent)
        {
            if (current.IsDisposed || current.IsDetaching || current.OwnerThreadId != OwnerThreadId) return false;
            if (current.StoredDisplay == LayoutDisplay.None) beneathStoredNone = true;
            if (ReferenceEquals(current, this)) { belongsToThisRoot = true; break; }
        }
        if (!belongsToThisRoot || !beneathStoredNone ||
            _styleViewport is null && StyleResolver.HasViewportConditions(this)) return false;
        value = _styleResolver.ResolveHiddenStyle(this, node, property, _styleViewport);
        return true;
    }

    /// <summary>Gets the element's bounds from the most recently completed shared layout.</summary>
    /// <param name="element">The element to look up.</param>
    /// <param name="box">Receives the completed bounds when the element was included in that layout.</param>
    /// <returns><see langword="true"/> when the completed layout contains <paramref name="element"/>.</returns>
    public bool TryGetLayoutBounds(UiElement element, out LayoutBox box)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element);
        element.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetBounds(element, out box);
        box = default;
        return false;
    }

    internal bool TryGetDisplayBounds(UiElement element, out LayoutBox box)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element);
        element.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetDisplayBounds(element, out box);
        box = default;
        return false;
    }

    /// <summary>Gets the immutable occupied fragments from the most recently completed shared layout.</summary>
    /// <param name="element">The element to look up.</param>
    /// <param name="fragments">Receives the occupied fragments, or an empty list when no completed fragments exist.</param>
    /// <returns><see langword="true"/> when the completed layout contains fragments for <paramref name="element"/>.</returns>
    public bool TryGetLayoutFragments(UiElement element, out IReadOnlyList<LogicalBounds> fragments)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element);
        element.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetLayoutFragments(element, out fragments);
        fragments = Array.Empty<LogicalBounds>();
        return false;
    }

    /// <summary>Gets completed bounds relative to another element's border-box origin.</summary>
    /// <param name="element">The element whose bounds are requested.</param>
    /// <param name="relativeTo">The element whose completed border-box origin is the coordinate origin.</param>
    /// <param name="box">Receives the relative bounds when both elements are in the completed layout.</param>
    /// <returns><see langword="true"/> when relative bounds are available.</returns>
    public bool TryGetLayoutBounds(UiElement element, UiElement relativeTo, out LayoutBox box)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element); ArgumentNullException.ThrowIfNull(relativeTo);
        element.VerifyOwnerThread(); relativeTo.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetBounds(element, relativeTo, out box);
        box = default; return false;
    }

    /// <summary>Gets immutable completed fragments relative to another element's border-box origin.</summary>
    /// <param name="element">The element whose fragments are requested.</param>
    /// <param name="relativeTo">The element whose completed border-box origin is the coordinate origin.</param>
    /// <param name="fragments">Receives the relative fragments, or an empty list when none are available.</param>
    /// <returns><see langword="true"/> when relative fragments are available.</returns>
    public bool TryGetLayoutFragments(UiElement element, UiElement relativeTo, out IReadOnlyList<LogicalBounds> fragments)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element); ArgumentNullException.ThrowIfNull(relativeTo);
        element.VerifyOwnerThread(); relativeTo.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetLayoutFragments(element, relativeTo, out fragments);
        fragments = Array.Empty<LogicalBounds>(); return false;
    }
    /// <summary>Runs a fresh shared layout pass using the host's current viewport.</summary>
    /// <exception cref="InvalidOperationException">The root is not attached to a shared-layout host.</exception>
    public void UpdateLayout()
    {
        VerifyOwnerThread();
        (_updateLayout ?? throw new InvalidOperationException("The UI root is not attached to a shared-layout host."))();
    }

    /// <summary>Replaces the application style sheets applied to this root.</summary>
    /// <param name="styleSheets">The sheets to copy in cascade order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="styleSheets"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence contains a <see langword="null"/> sheet.</exception>
    public void SetStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(styleSheets);
        var sheets = styleSheets.ToArray();
        if (sheets.Any(x => x is null)) throw new ArgumentException("Style sheets cannot contain null.", nameof(styleSheets));
        _styleSheets = sheets; NotifyChanged(UiChangeKind.Style);
    }

    /// <summary>Replaces the root's framework theme style sheets.</summary>
    /// <param name="styleSheets">The theme sheets to copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="styleSheets"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence contains a <see langword="null"/> sheet or a declaration marked <c>!important</c>.</exception>
    public void SetThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        VerifyOwnerThread();
        var sheets = ValidateThemeStyleSheets(styleSheets);
        _themeStyleSheets = sheets;
        _themeStyleSheetsPinned = true;
        _themeStyleSheetsInheritOwner = false;
        _themeStyleSheetWriteVersion++;
        Exception? failure = null;
        try { NotifyChanged(UiChangeKind.Style); }
        catch (Exception error) { failure = error; }
        try { ThemeStyleSheetsAssigned?.Invoke(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal bool ThemeStyleSheetsPinned => _themeStyleSheetsPinned;
    internal bool ThemeStyleSheetsInheritOwner => _themeStyleSheetsInheritOwner;
    internal long ThemeStyleSheetWriteVersion => _themeStyleSheetWriteVersion;

    internal long SetInheritedThemeStyleSheets(IEnumerable<StyleSheet> styleSheets, bool inheritOwner)
    {
        VerifyOwnerThread();
        var sheets = ValidateThemeStyleSheets(styleSheets);
        bool changed = !HaveSameThemeStyleSheetReferences(_themeStyleSheets, sheets);
        _themeStyleSheets = sheets;
        _themeStyleSheetsPinned = false;
        _themeStyleSheetsInheritOwner = inheritOwner;
        long version = ++_themeStyleSheetWriteVersion;
        if (changed) NotifyChanged(UiChangeKind.Style);
        return version;
    }

    internal long RestoreThemeStyleSheetsFromHost(IEnumerable<StyleSheet> styleSheets, bool pinned, bool inheritOwner)
    {
        VerifyOwnerThread();
        _themeStyleSheets = ValidateThemeStyleSheets(styleSheets);
        _themeStyleSheetsPinned = pinned;
        _themeStyleSheetsInheritOwner = inheritOwner;
        long version = ++_themeStyleSheetWriteVersion;
        NotifyChanged(UiChangeKind.Style);
        return version;
    }

    private static bool HaveSameThemeStyleSheetReferences(IReadOnlyList<StyleSheet> left, IReadOnlyList<StyleSheet> right) =>
        left.Count == right.Count && left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

    internal static StyleSheet[] ValidateThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        ArgumentNullException.ThrowIfNull(styleSheets);
        var sheets = styleSheets.ToArray();
        if (sheets.Any(x => x is null)) throw new ArgumentException("Theme style sheets cannot contain null.", nameof(styleSheets));
        foreach (var declaration in sheets.SelectMany(sheet => sheet.Rules).SelectMany(rule => rule.Declarations))
        {
            bool important = declaration switch
            {
                IStyleDeclaration typed => typed.Important,
                AuthoredCssDeclaration authored => authored.Important,
                _ => false
            };
            if (important) throw new ArgumentException("Theme style declarations cannot be important.", nameof(styleSheets));
        }
        return sheets;
    }

    internal void AttachWithChangeDetails(Action<UiNode, UiChangeKind> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (OwnerThreadId.HasValue) throw new InvalidOperationException("The UI root is already attached.");
        AttachTreeWithChangeDetails(changed);
    }

    internal void Detach()
    {
        VerifyOwnerThread();
        DetachTree();
    }

    internal void BindSharedLayout(Action update, StyleResolver resolver, LogicalBounds? styleViewport)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(resolver);
        if (_updateLayout is not null) throw new InvalidOperationException("The UI root already has a shared-layout host.");
        _updateLayout = update;
        _styleResolver = resolver;
        _styleViewport = styleViewport;
        HasParticipatingStyles = false;
    }

    internal void UnbindSharedLayout(Action update, StyleResolver resolver)
    {
        if (ReferenceEquals(_updateLayout, update) && ReferenceEquals(_styleResolver, resolver))
        {
            _updateLayout = null;
            _styleResolver = null;
            _styleViewport = null;
            HasParticipatingStyles = false;
        }
    }

    internal void PublishSharedLayout(BlockLayoutResult result, LogicalBounds styleViewport)
    {
        _completedLayout = result;
        _styleViewport = styleViewport;
    }
}
