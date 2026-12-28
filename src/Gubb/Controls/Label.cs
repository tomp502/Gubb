using Gubb.Drawing;
using Gubb.Assets;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Displays text or an optional image and can associate a press with another control.</summary>
/// <remarks>The label does not edit its text. Set <see cref="Target"/> to focus an associated control or an element that selects a focus part. A directly associated Button, CheckBox, or RadioButton also receives its normal label action.</remarks>
public class Label : Control
{
    internal override string TestingControlKind => "Label";
    internal override bool SupportsFirstTextBaseline => true;
    internal override StyleDeclaration<double> FrameworkFontSizeDeclaration => FrameworkStyleDefaults.LabelFontSize;

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.IconSlotWidth);
        contribution.Discover(StyleProperties.IconSlotHeight);
        contribution.Add(FrameworkStyleDefaults.IconSlotWidth);
        contribution.Add(FrameworkStyleDefaults.IconSlotHeight);
        return false;
    }

    internal override bool IsPrimaryActionHitTarget => Target is not null;

    private object _fontFamilyRequestIdentity = new();
    private UiElement? _target;
    private long _associationGeneration;
    private AssociationPress? _associationPress;
    private long _associationPressIdentity;
    private string? _pendingTargetId;
    private IconImage? _icon;

    // Hidden pages stay attached, so a strong drawing here would retain every page's last glyph layout.
    private WeakReference<PreparedLabelDrawing>? _preparedDrawing;

    /// <summary>Creates an empty label with the framework's default foreground and font size.</summary>
    public Label()
    {
        Tag = "label";
        SetEffectiveStyleUntyped(StyleProperties.Color,
            new EffectiveStyle<RgbaColor>(FrameworkStyleDefaults.Foreground, new StyleSource(StyleOrigin.Framework)));
        SetEffectiveStyleUntyped(StyleProperties.FontSize, new EffectiveStyle<double>(FrameworkFontSizeDeclaration.Value.Value, new StyleSource(StyleOrigin.Framework)));
    }

    /// <summary>Gets or sets the label's text.</summary>
    /// <remarks>Setting text replaces its plain-text content. Label text is display-only, limited to 4096 UTF-16 code units, and cannot contain NUL or malformed UTF-16.</remarks>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The text exceeds 4096 UTF-16 code units, contains NUL, or contains malformed UTF-16.</exception>
    public string Text
    {
        get => GetPlainTextContent();
        set
        {
            VerifyOwnerThread();
            ArgumentNullException.ThrowIfNull(value);
            PlainLabelAdmission.ValidateText(value, nameof(value));
            SetPlainTextContent(value);
        }
    }

    /// <summary>Gets or sets the optional leading image shown beside the label text.</summary>
    public IconImage? Icon
    {
        get { VerifyOwnerThread(); return _icon; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_icon, value)) return;
            bool slotChanged = (_icon is null) != (value is null);
            _icon = value;
            NotifyChanged(slotChanged ? Gubb.Ui.UiChangeKind.Layout : Gubb.Ui.UiChangeKind.Paint);
        }
    }

    /// <summary>Gets or sets the element whose focus target receives focus when this label is pressed.</summary>
    /// <value>An element with a current focus target, or <see langword="null"/> when the label has no associated target.</value>
    /// <exception cref="ArgumentException">The label belongs to a passive ListBox row and the value is not <see langword="null"/>.</exception>
    public UiElement? Target
    {
        get { VerifyOwnerThread(); return _target; }
        set
        {
            VerifyOwnerThread();
            if (UiElement.IsPassiveInputDescendant(this) && value is not null)
                throw new ArgumentException("A label in a passive ListBox row cannot be associated with an input target.", nameof(value));
            if (ReferenceEquals(_target, value)) return;
            _target = value;
            unchecked { _associationGeneration++; }
            NotifyChanged(Gubb.Ui.UiChangeKind.State);
        }
    }

    internal string? PendingTargetId { get { VerifyOwnerThread(); return _pendingTargetId; } }
    internal void StageTargetId(string id) { VerifyOwnerThread(); _pendingTargetId = id; }
    internal void ClearPendingTargetId() { VerifyOwnerThread(); _pendingTargetId = null; }

    private readonly record struct AssociationMapping(UiElement Association, Control FocusTarget,
        long LabelAttachment, long AssociationAttachment, long TargetAttachment, long AssociationGeneration,
        object? RadioActivationAdmission, Func<bool>? FocusPartIsCurrent);

    private sealed class AssociationAdmission(AssociationMapping mapping)
    {
        internal AssociationMapping Mapping { get; } = mapping;
    }

    private sealed class AssociationPress(AssociationAdmission admission,
        ControlCoordinator.PhysicalPointerCaptureState capture)
    {
        internal AssociationAdmission Admission { get; } = admission;
        internal ControlCoordinator.PhysicalPointerCaptureState Capture { get; set; } = capture;
        internal long Identity => Capture.InteractionGeneration;
        internal AssociationMapping Mapping => Admission.Mapping;
        internal bool Consumed { get; set; }
    }

    private sealed record AssociationRelease(AssociationPress Press, bool Current);

    internal override Control? GetOwnedPointerOperationDisableTarget(Control target, object admission) =>
        admission is AssociationAdmission associationAdmission && ReferenceEquals(target, this)
            ? associationAdmission.Mapping.FocusTarget : null;

    internal override UiElement? ResolvePublicHitOwner(Control hit) =>
        ReferenceEquals(hit, this) && _target is not null ? this : null;

    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(target, this) || !root.TryCapturePointerOwnerGeometry(this, null,
            out ControlCoordinator.PointerOwnerGeometry geometry) || geometry.Bounds != bounds ||
            geometry.DrawingBounds != drawingBounds || geometry.Clip != clip) return null;
        AssociationAdmission? admission = PrepareAssociationAdmission(root);
        return admission;
    }

    private AssociationAdmission? PrepareAssociationAdmission(ControlCoordinator root)
    {
        UiElement? association = _target;
        if (association is null) return null;
        Control? focusTarget = ResolveAssociationFocusTarget(association, out Func<bool>? focusPartIsCurrent);
        if (focusTarget is null) return null;
        long labelAttachment = AttachmentVersion;
        long associationAttachment = association.AttachmentVersion;
        long targetAttachment = focusTarget.AttachmentVersion;
        long generation = _associationGeneration;
        if (!IsAssociationMappingCurrent(association, focusTarget, labelAttachment, associationAttachment, targetAttachment,
            generation, focusPartIsCurrent) ||
            !root.IsOwnedPointerOperationTargetCurrent(this, focusTarget, labelAttachment, targetAttachment)) return null;
        object? radioAdmission = null;
        if (ReferenceEquals(association, focusTarget) && focusTarget is RadioButton radio)
        {
            radioAdmission = radio.CaptureLabelAssociationActivationAdmission(root, targetAttachment);
            if (radioAdmission is null) return null;
        }
        var mapping = new AssociationMapping(association, focusTarget, labelAttachment, associationAttachment, targetAttachment,
            generation, radioAdmission, focusPartIsCurrent);
        return new AssociationAdmission(mapping);
    }

    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => admission is AssociationAdmission current && ReferenceEquals(target, this) &&
        IsAssociationCurrent(root, current.Mapping);

    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (admission is not AssociationAdmission current || !ReferenceEquals(target, this) ||
            !IsAssociationCurrent(root, current.Mapping)) return false;
        token = current;
        return true;
    }

    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState capture, ControlCoordinator root)
    {
        if (admission is not AssociationAdmission current || !ReferenceEquals(token, current) ||
            !root.IsCurrentPhysicalPointerCapture(this, token, this, capture) ||
            !IsAssociationCurrent(root, current.Mapping)) return false;
        var press = new AssociationPress(current, capture);
        _associationPress = press;
        _associationPressIdentity = press.Identity;
        if (!root.PublishOwnedPointerOperationActiveState(this, token, this, capture, active: true)) return false;
        if (!press.Mapping.FocusTarget.TryContinueLabelAssociationCapture(root, this, token, press.Capture,
            out ControlCoordinator.PhysicalPointerCaptureState continued)) return false;
        press.Capture = continued;
        if (!IsAssociationOperationCurrent(root, token)) return false;
        return true;
    }

    internal override void AbandonOwnedPointerOperationBegin(object admission, object token, ControlCoordinator root)
    {
        if (admission is AssociationAdmission current && ReferenceEquals(token, current) &&
            _associationPress is { } press && ReferenceEquals(press.Admission, current)) RetireAssociationPress(press);
    }

    internal override bool OwnsPointerOperationToken(object token) =>
        token is AssociationAdmission admission &&
        _associationPress is { } press && ReferenceEquals(press.Admission, admission);

    internal override bool OwnsPointerOperationLifecycleToken(object token) => OwnsPointerOperationToken(token);

    internal override bool LeaveOwnedPointerOperation(object token, ControlCoordinator root) =>
        MoveAssociationPointer(token, double.NegativeInfinity, double.NegativeInfinity, root, advanceRevision: false);

    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true) => IsAssociationOperationCurrent(root, token) &&
            (!requireCurrentGeometry || root.TryCapturePointerOwnerGeometry(this, null, out _));

    private bool IsAssociationOperationCurrent(ControlCoordinator root, object token)
    {
        if (token is not AssociationAdmission admission || _associationPress is not { } press ||
            !ReferenceEquals(press.Admission, admission) || !OwnsAssociationPress(press) || press.Consumed ||
            !IsAssociationCurrent(root, press.Mapping)) return false;
        if (!press.Mapping.FocusTarget.TryContinueLabelAssociationCapture(root, this, token, press.Capture,
            out ControlCoordinator.PhysicalPointerCaptureState continued)) return false;
        press.Capture = continued;
        return true;
    }

    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
        => MoveAssociationPointer(token, x, y, root, advanceRevision: true);

    private bool MoveAssociationPointer(object token, double x, double y, ControlCoordinator root,
        bool advanceRevision)
    {
        VerifyOwnerThread();
        if (!IsAssociationOperationCurrent(root, token)) return false;
        if (!root.EnsureCurrentForInput() || !IsAssociationOperationCurrent(root, token)) return false;
        AssociationPress press = _associationPress!;
        if (advanceRevision)
        {
            if (!root.TryAdvancePhysicalPointerCaptureInputRevision(this, token, this, press.Capture,
                out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) return false;
            press.Capture = nextCapture;
        }
        if (ReferenceEquals(press.Mapping.Association, press.Mapping.FocusTarget) &&
            press.Mapping.FocusTarget is RadioButton radio &&
            !radio.IsLabelAssociationActivationAdmissionCurrent(press.Mapping.RadioActivationAdmission, root,
                press.Mapping.TargetAttachment)) return false;
        root.SetPointer(x, y);
        bool Current() => IsAssociationOperationCurrent(root, token);
        if (!root.SetHoverAtGuarded(x, y, Current) || !Current()) return false;
        return true;
    }

    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is not AssociationAdmission admission || _associationPress is not { } press ||
            !ReferenceEquals(press.Admission, admission) || !OwnsAssociationPress(press)) return false;
        bool current = IsAssociationOperationCurrent(root, token) &&
            root.IsOwnedPointerOperationReleaseCurrent(this, token, this, press.Capture, x, y);
        if (current && root.TryAdvancePhysicalPointerCaptureInputRevision(this, token, this, press.Capture,
            out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) press.Capture = nextCapture;
        else current = false;
        reservation = new AssociationRelease(press, current);
        return true;
    }

    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (reservation is not AssociationRelease release || token is not AssociationAdmission admission ||
            !ReferenceEquals(release.Press.Admission, admission) || !OwnsAssociationPress(release.Press)) return true;
        AssociationPress press = release.Press;
        bool current = release.Current && ReferenceEquals(_associationPress, press) &&
            IsAssociationOperationCurrent(root, token) &&
            root.IsOwnedPointerOperationReleaseCurrent(this, token, this, press.Capture, x, y);
        if (current)
        {
            root.SetPointer(x, y);
            bool HoverCurrent() => IsAssociationOperationCurrent(root, token) &&
                root.IsOwnedPointerOperationReleaseCurrent(this, token, this, press.Capture, x, y);
            current = root.SetHoverAtGuarded(x, y, HoverCurrent);
        }
        RetireAssociationPress(press);
        if (!root.TryRetirePhysicalPointerCapture(this, token, this, press.Capture,
            out ControlCoordinator.MenuInputState retiredState)) return true;
        bool stateCurrent = root.PublishOwnedPointerOperationRetiredState(this, token, this, press.Capture, retiredState);
        bool releaseCallbackCurrent = root.IsRetiredPhysicalPointerGrantCurrent(press.Capture, retiredState) &&
            root.ReleaseRetiredContentPointerCapture(retiredState);
        if (!current || !stateCurrent || !releaseCallbackCurrent) return true;
        CompleteAssociationAction(root, press, retiredState);
        return true;
    }

    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root,
        bool reconciliation)
    {
        if (token is not AssociationAdmission admission || _associationPress is not { } press ||
            !ReferenceEquals(press.Admission, admission) || !OwnsAssociationPress(press)) return false;
        RetireAssociationPress(press);
        if (!root.TryRetirePhysicalPointerCapture(this, token, this, press.Capture,
            out ControlCoordinator.MenuInputState retiredState)) return true;
        bool stateCurrent = root.PublishOwnedPointerOperationRetiredState(this, token, this, press.Capture, retiredState);
        bool releaseCallbackCurrent = root.IsRetiredPhysicalPointerGrantCurrent(press.Capture, retiredState) &&
            root.ReleaseRetiredContentPointerCapture(retiredState);
        return stateCurrent && releaseCallbackCurrent;
    }

    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root)
    {
        if (!IsAssociationOperationCurrent(root, token)) return false;
        if (afterLayout && !root.IsPointerOperationTargetVisibleInCandidate(this)) return false;
        return !validatePointerOwnerGeometry || root.TryCapturePointerOwnerGeometry(this, candidate, out _);
    }

    internal override bool RefreshOwnedPointerOperation(object token, ControlCoordinator root) =>
        _associationPress is { } press && ReferenceEquals(press.Admission, token) &&
        IsAssociationOperationCurrent(root, token) &&
        root.PublishOwnedPointerOperationActiveState(this, token, this, press.Capture, active: true);

    internal override bool IsCurrentInputTargetReservation(Control target)
    {
        VerifyOwnerThread();
        return _associationPress is { } press && !press.Consumed && ReferenceEquals(press.Mapping.FocusTarget, target) &&
            OwnsAssociationPress(press) && IsAssociationMappingCurrent(press.Mapping.Association,
                press.Mapping.FocusTarget, press.Mapping.LabelAttachment, press.Mapping.AssociationAttachment,
                press.Mapping.TargetAttachment, press.Mapping.AssociationGeneration, press.Mapping.FocusPartIsCurrent);
    }

    private bool IsAssociationCurrent(ControlCoordinator root, AssociationMapping mapping) =>
        IsAssociationMappingCurrent(mapping.Association, mapping.FocusTarget, mapping.LabelAttachment,
            mapping.AssociationAttachment, mapping.TargetAttachment, mapping.AssociationGeneration, mapping.FocusPartIsCurrent) &&
        root.IsOwnedPointerOperationTargetCurrent(this, mapping.FocusTarget, mapping.LabelAttachment,
            mapping.TargetAttachment) && root.IsOwnedPointerOperationElementCurrent(mapping.Association,
                mapping.AssociationAttachment) &&
        (!ReferenceEquals(mapping.Association, mapping.FocusTarget) || mapping.FocusTarget is not RadioButton radio ||
            radio.IsLabelAssociationActivationAdmissionCurrent(mapping.RadioActivationAdmission, root,
                mapping.TargetAttachment));

    private bool OwnsAssociationPress(AssociationPress press) =>
        _associationPressIdentity == press.Identity && ReferenceEquals(_associationPress, press);

    private void RetireAssociationPress(AssociationPress press)
    {
        if (!OwnsAssociationPress(press)) return;
        if (!IsDisposed) VerifyOwnerThread();
        if (!OwnsAssociationPress(press)) return;
        _associationPress = null;
    }

    private void CompleteAssociationAction(ControlCoordinator root, AssociationPress press,
        ControlCoordinator.MenuInputState retiredState)
    {
        Control focusTarget = press.Mapping.FocusTarget;
        long continuationGeneration = retiredState.InteractionGeneration;
        bool IsContinuationCurrent() => root.IsCurrentReleasedOwnedPointerOperation(this, focusTarget,
            press.Mapping.TargetAttachment, press.Capture.PressSequence, press.Capture.DisableStamp,
            press.Capture.OwnerDisableStamp, continuationGeneration, press.Mapping.LabelAttachment) &&
            IsAssociationCurrent(root, press.Mapping);
        if (ReferenceEquals(press.Mapping.Association, focusTarget) && focusTarget is RadioButton radio)
        {
            radio.CompleteLabelAssociationActivation(press.Mapping.RadioActivationAdmission!, root,
                retiredState.InputRevision, retiredState.FocusRevision,
                IsContinuationCurrent, () =>
                {
                    if (_associationPressIdentity != press.Identity || _associationPress is not null || press.Consumed ||
                        !IsContinuationCurrent()) return false;
                    press.Consumed = true;
                    return true;
                });
            return;
        }
        if (!IsContinuationCurrent() || !root.EnsureCurrentForInput() || !IsContinuationCurrent()) return;
        root.RequestOwnedOperationFocus(focusTarget);
        if (!IsContinuationCurrent() || !ReferenceEquals(root.CurrentFocusedControl, focusTarget)) return;
        if (!root.EnsureCurrentForInput() || !IsContinuationCurrent() ||
            !ReferenceEquals(root.CurrentFocusedControl, focusTarget)) return;

        long focusAfterTargetFocus = root.KeyboardFocusRevision;
        long interactionAfterTargetFocus = root.InteractionGeneration;
        root.RevealOwnedOperationTarget(focusTarget, press.Mapping.TargetAttachment);
        if (!root.EnsureCurrentForInput() || !IsContinuationCurrent() ||
            !ReferenceEquals(root.CurrentFocusedControl, focusTarget) ||
            root.KeyboardFocusRevision != focusAfterTargetFocus ||
            root.InteractionGeneration != interactionAfterTargetFocus) return;
        if (_associationPressIdentity != press.Identity || _associationPress is not null || press.Consumed) return;
        press.Consumed = true;
        if (!IsContinuationCurrent()) return;
        if (!ReferenceEquals(press.Mapping.Association, focusTarget)) return;
        switch (focusTarget)
        {
            case CheckBox checkBox:
                root.TryToggleFromLabel(checkBox, root.InteractionGeneration, IsContinuationCurrent);
                break;
            case Button button:
                root.TryInvoke(button, root.InteractionGeneration, IsContinuationCurrent);
                break;
        }
    }

    private bool IsAssociationMappingCurrent(UiElement? association, Control focusTarget, long labelAttachment,
        long associationAttachment, long targetAttachment, long generation, Func<bool>? focusPartIsCurrent)
    {
        if (association is null) return false;

        bool IsMappingCurrent()
        {
            if (IsDisposed || AttachmentVersion != labelAttachment || !IsAttached) return false;
            if (_associationGeneration != generation || !ReferenceEquals(_target, association)) return false;
            if (association.AttachmentVersion != associationAttachment || association.IsDisposed) return false;
            return !focusTarget.IsDisposed && focusTarget.AttachmentVersion == targetAttachment && focusTarget.IsAttached;
        }

        if (!IsMappingCurrent()) return false;
        if (!IsAssociationFocusTargetCurrent(association, focusTarget, focusPartIsCurrent)) return false;
        return IsMappingCurrent();
    }

    private static Control? ResolveAssociationFocusTarget(UiElement association, out Func<bool>? focusPartIsCurrent)
    {
        Control? directTarget = association.ResolveLabelAssociationFocusTarget();
        if (directTarget is not null)
        {
            focusPartIsCurrent = null;
            return directTarget;
        }

        Control? focusTarget = null;
        Func<bool>? selectedIsCurrent = null;
        bool selected = association.TryChooseFocusPart(null, (candidate, isCurrent) =>
        {
            if (!isCurrent()) return false;
            focusTarget = candidate;
            selectedIsCurrent = isCurrent;
            return true;
        });
        focusPartIsCurrent = selected ? selectedIsCurrent : null;
        return selected ? focusTarget : null;
    }

    private static bool IsAssociationFocusTargetCurrent(UiElement association, Control focusTarget,
        Func<bool>? focusPartIsCurrent)
    {
        Control? directTarget = association.ResolveLabelAssociationFocusTarget();
        if (directTarget is not null)
            return ReferenceEquals(directTarget, focusTarget) && association.IsCurrentLabelAssociationTarget(focusTarget);

        return focusPartIsCurrent?.Invoke() == true;
    }
    internal override void ReleaseOwnedResources()
    {
        _icon = null;
        _target = null;
        _pendingTargetId = null;
        _associationPress = null;
        unchecked { _associationGeneration++; }
        base.ReleaseOwnedResources();
    }

    /// <summary>Gets or sets a local font-family override for drawing this label.</summary>
    /// <remarks>The getter returns only the local override. Setting <see langword="null"/> clears it so the inherited CSS family, or the backend default, is used.</remarks>
    public string? FontFamily
    {
        get
        {
            VerifyOwnerThread();
            return LocalStyle.TryGet(StyleProperties.FontFamily, out string? family) ? family : null;
        }
        set
        {
            VerifyOwnerThread();
            if (value is null)
            {
                LocalStyle.Clear(StyleProperties.FontFamily);
                return;
            }
            if (LocalStyle.TryGet(StyleProperties.FontFamily, out string? current) && current == value) return;
            LocalStyle.SetLegacyLabelFontFamily(StyleProperties.FontFamily, value);
        }
    }

    internal string? ActiveFontFamily
    {
        get
        {
            VerifyOwnerThread();
            return LocalStyle.TryGet(StyleProperties.FontFamily, out string? localFamily)
                ? localFamily
                : TryGetEffectiveStyle(StyleProperties.FontFamily, out var family) ? family.Value : null;
        }
    }

    internal bool HasLocalFontFamily
    {
        get { VerifyOwnerThread(); return LocalStyle.TryGet(StyleProperties.FontFamily, out _); }
    }

    internal void RotateFontFamilyRequestIdentity() => _fontFamilyRequestIdentity = new object();

    internal override bool AllowsLegacyFontFamilyOverride => true;
    internal override void OnOwnedLocalStyleValueChanged(IStyleProperty property, bool hadOldValue, object? oldValue,
        bool hasNewValue, object? newValue)
    {
        if (ReferenceEquals(property, StyleProperties.FontFamily) &&
            (hadOldValue != hasNewValue || !Equals(oldValue, newValue)))
            RotateFontFamilyRequestIdentity();
    }

    internal bool HasIcon { get { VerifyOwnerThread(); return _icon is not null; } }

    /// <summary>Gets or sets the label font size in logical pixels at 96 DPI.</summary>
    /// <remarks>The getter returns a local override when present, otherwise the effective styled size or framework default. The value must be finite, greater than zero, and no greater than 256 logical pixels at 96 DPI.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite, is not greater than zero, or exceeds 256.</exception>
    public double FontSize
    {
        get
        {
            VerifyOwnerThread();
            if (LocalStyle.TryGet(StyleProperties.FontSize, out var local)) return local;
            return TryGetEffectiveStyle(StyleProperties.FontSize, out var effective) ? effective.Value : FrameworkFontSizeDeclaration.Value.Value;
        }
        set
        {
            VerifyOwnerThread();
            PlainLabelAdmission.ValidateFontSize(value, nameof(value));
            LocalStyle.Set(StyleProperties.FontSize, value);
        }
    }

    /// <summary>Gets or sets the label text colour.</summary>
    /// <remarks>The getter returns a local override when present, otherwise the effective styled colour or framework default.</remarks>
    public RgbaColor Foreground
    {
        get
        {
            VerifyOwnerThread();
            if (LocalStyle.TryGet(StyleProperties.Color, out var local)) return local;
            return TryGetEffectiveStyle(StyleProperties.Color, out var effective) ? effective.Value : FrameworkStyleDefaults.Foreground;
        }
        set
        {
            VerifyOwnerThread();
            if (LocalStyle.TryGet(StyleProperties.Color, out var local) && local == value) return;
            LocalStyle.Set(StyleProperties.Color, value);
        }
    }

    /// <summary>Clears the local foreground override, if present.</summary>
    /// <returns><see langword="true"/> if a local override was removed.</returns>
    public bool ClearForegroundOverride() => LocalStyle.Clear(StyleProperties.Color);
    /// <summary>Clears the local font-size override, if present.</summary>
    /// <returns><see langword="true"/> if a local override was removed.</returns>
    public bool ClearFontSizeOverride() => LocalStyle.Clear(StyleProperties.FontSize);

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode == WhiteSpaceMode.Normal || mode == WhiteSpaceMode.NoWrap && InternalChildren.All(child => child is UiText);
    }

    internal bool SupportsHiddenOverflow
    {
        get
        {
            VerifyOwnerThread();
            return InternalChildren.All(child => child is UiText);
        }
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        string text = GetPlainTextContent();
        double fontSize = EffectiveFontSize;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        WhiteSpaceMode whiteSpace = EffectiveWhiteSpace;
        OverflowWrapMode overflowWrap = EffectiveOverflowWrap;
        bool intrinsicNormalWrap = context.IsIntrinsicWidthRequest &&
            whiteSpace == WhiteSpaceMode.Normal && overflowWrap == OverflowWrapMode.Normal;
        if (intrinsicNormalWrap)
            ValidatePlainLabelAdmission(text, fontSize);
        PreparedTextLayout? prepared = intrinsicNormalWrap
            ? null
            : PrepareLayoutContent(context, availableWidth, text, fontSize, spacing);
        TextContentMetrics metrics;
        if (whiteSpace == WhiteSpaceMode.NoWrap)
        {
            TextContentMeasurer measure = context.MeasureText
                ?? throw new NotSupportedException("Label white-space:nowrap requires a text measurement provider.");
            string collapsed = CollapseWhiteSpace(text);
            metrics = measure(collapsed, ActiveFontFamily, fontSize, wrap: false, EffectiveFontWeight,
                HasLocalFontFamily ? _fontFamilyRequestIdentity : null,
                includeBaseline: context.NeedsFirstBaseline && HasVisibleCaption(text) && prepared is null, spacing: spacing);
            metrics = new TextContentMetrics(metrics.MaxContentWidth, metrics.MaxContentWidth, metrics.LineHeight,
                metrics.Baseline);
        }
        else if (overflowWrap == OverflowWrapMode.Anywhere)
        {
            InlineTextIntrinsicMeasurer measureInline = context.MeasureInlineIntrinsic
                ?? throw new NotSupportedException("Label overflow-wrap:anywhere requires an inline text measurement provider.");
            var run = new InlineTextRun(text, 0, FontFamily: ActiveFontFamily, FontSize: fontSize,
                Weight: EffectiveFontWeight, OverflowWrap: overflowWrap, Spacing: spacing);
            InlineTextIntrinsicWidths widths = measureInline([run], ActiveFontFamily, fontSize,
                WhiteSpaceMode.Normal, EffectiveFontWeight, spacing);
            metrics = new TextContentMetrics(widths.MinContentWidth, widths.MaxContentWidth, prepared!.Height);
        }
        else
        {
            TextContentMeasurer measure = context.MeasureText
                ?? throw new NotSupportedException("Label intrinsic sizing requires a text measurement provider.");
            metrics = measure(text, ActiveFontFamily, fontSize, wrap: true, EffectiveFontWeight,
                HasLocalFontFamily ? _fontFamilyRequestIdentity : null,
                includeBaseline: context.NeedsFirstBaseline && HasVisibleCaption(text) && prepared is null, spacing: spacing);
        }
        double iconSlotHeight = EffectiveIconSlotHeight;
        double widthOffset = _icon is null ? 0 : iconSlotHeight + (HasVisibleCaption(text) ? IconGap : 0);
        ContentBaseline? firstBaseline = !context.NeedsFirstBaseline || !HasVisibleCaption(text) ? null : prepared is { Lines.Count: > 0 }
            ? new ContentBaseline(prepared.Lines[0].Baseline, prepared.Lines[0].LineHeight, ContentBaselineAlignment.Top)
            : metrics.Baseline is { } measuredBaseline
                ? new ContentBaseline(measuredBaseline.Top, measuredBaseline.LineHeight, ContentBaselineAlignment.Top)
                : null;
        return new ContentMeasurement(metrics.MinContentWidth + widthOffset, metrics.MaxContentWidth + widthOffset,
            Math.Max(prepared?.Height ?? metrics.LineHeight, _icon is null ? 0 : iconSlotHeight), prepared, firstBaseline);
    }

    internal override PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth,
        double? fixedContentHeight)
    {
        VerifyOwnerThread();
        string text = GetPlainTextContent();
        double fontSize = EffectiveFontSize;
        return PrepareLayoutContent(context, availableWidth, text, fontSize, GetEffectiveTextSpacing(fontSize));
    }

    private PreparedTextLayout? PrepareLayoutContent(ContentMeasurementContext context, double availableWidth,
        string text, double fontSize, TextSpacing spacing)
    {
        ValidatePlainLabelAdmission(text, fontSize);
        if (EffectiveWhiteSpace == WhiteSpaceMode.NoWrap)
        {
            InlineTextPreparer prepareInline = context.PrepareInline
                ?? throw new NotSupportedException("Label white-space:nowrap requires an inline text preparer.");
            string collapsed = CollapseWhiteSpace(text);
            double textWidth = TextWidth(availableWidth, text);
            FontWeight weight = EffectiveFontWeight;
            var run = new InlineTextRun(collapsed, 0, FontFamily: ActiveFontFamily, FontSize: fontSize, Weight: weight, Spacing: spacing);
            PreparedInlineTextLayout full = prepareInline([run], ActiveFontFamily, fontSize, textWidth,
                TextAlignment.Left, WhiteSpaceMode.NoWrap, weight, spacing);
            if (full.Text.Width != textWidth || full.Text.FontSize != fontSize)
                throw new InvalidOperationException("Prepared text dimensions do not match the requested width and font size.");
            bool clipped = TryGetEffectiveStyle(LayoutProperties.OverflowX, out EffectiveStyle<OverflowMode> overflowX) &&
                    overflowX.Value == OverflowMode.Hidden &&
                TryGetEffectiveStyle(LayoutProperties.OverflowY, out EffectiveStyle<OverflowMode> overflowY) &&
                    overflowY.Value == OverflowMode.Hidden;
            if (!clipped || EffectiveTextOverflow != TextOverflowMode.Ellipsis || collapsed.Length == 0)
                return full.Text;
            return PrepareEndEllipsis(prepareInline, full.Text, collapsed, ActiveFontFamily, fontSize,
                textWidth, weight, spacing);
        }
        OverflowWrapMode overflowWrap = EffectiveOverflowWrap;
        PreparedTextLayout prepared;
        if (overflowWrap == OverflowWrapMode.Anywhere)
        {
            InlineTextPreparer prepareInline = context.PrepareInline
                ?? throw new NotSupportedException("Label overflow-wrap:anywhere requires an inline text preparer.");
            var run = new InlineTextRun(text, 0, FontFamily: ActiveFontFamily, FontSize: fontSize,
                Weight: EffectiveFontWeight, OverflowWrap: overflowWrap, Spacing: spacing);
            prepared = prepareInline([run], ActiveFontFamily, fontSize, TextWidth(availableWidth, text),
                TextAlignment.Left, WhiteSpaceMode.Normal, EffectiveFontWeight, spacing).Text;
        }
        else
        {
            if (context.PrepareText is null) return null;
            prepared = context.PrepareText(text, ActiveFontFamily, fontSize,
                TextWidth(availableWidth, text), EffectiveFontWeight, spacing)
                ?? throw new InvalidOperationException("Plain text preparation returned null.");
        }
        if (prepared.Width != TextWidth(availableWidth, text) || prepared.FontSize != fontSize)
            throw new InvalidOperationException("Prepared text dimensions do not match the requested width and font size.");
        return prepared;
    }

    private double EffectiveFontSize => TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> effectiveFontSize)
        ? effectiveFontSize.Value : FrameworkFontSizeDeclaration.Value.Value;
    private FontWeight EffectiveFontWeight => TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal;
    private OverflowWrapMode EffectiveOverflowWrap => TryGetEffectiveStyle(StyleProperties.OverflowWrap, out EffectiveStyle<OverflowWrapMode> wrap)
        ? wrap.Value : StyleProperties.OverflowWrap.InitialValue;

    internal override bool HasCollapsibleEmptyContent
    {
        get
        {
            VerifyOwnerThread();
            return _icon is null && GetPlainTextContent().All(character => character is ' ' or '\t' or '\r' or '\n' or '\f');
        }
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Any(child => child is not UiText))
            throw new NotSupportedException("Label controls can contain text runs only.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        ValidateCaptureText();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effectiveForeground)
            ? effectiveForeground.Value
            : LocalStyle.TryGet(StyleProperties.Color, out RgbaColor localForeground) ? localForeground : StyleProperties.Color.InitialValue;

        RgbaColor? background = null;
        if (!context.SeparateBlockDecoration &&
            TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground))
            background = effectiveBackground.Value;

        var alignment = TryGetEffectiveStyle(StyleProperties.TextAlign, out var effectiveAlignment)
            ? effectiveAlignment.Value : TextAlignment.Left;

        if (context.PreparedText is { } prepared)
        {
            if (_icon is null)
                return CapturePreparedText(prepared, foreground, background, alignment);

            string text = GetPlainTextContent();
            return new PreparedLabelDrawing(prepared, foreground, background, alignment, _icon.Capture(foreground), TextOffset(text), EffectiveIconSlotHeight);
        }
        if (EffectiveWhiteSpace == WhiteSpaceMode.NoWrap && EffectiveTextOverflow == TextOverflowMode.Ellipsis &&
            TryGetEffectiveStyle(LayoutProperties.OverflowX, out EffectiveStyle<OverflowMode> overflowX) && overflowX.Value == OverflowMode.Hidden &&
            TryGetEffectiveStyle(LayoutProperties.OverflowY, out EffectiveStyle<OverflowMode> overflowY) && overflowY.Value == OverflowMode.Hidden)
            throw new NotSupportedException("Label text-overflow:ellipsis requires prepared single-line text.");
        var fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out var effectiveFontSize)
            ? effectiveFontSize.Value
            : LocalStyle.TryGet(StyleProperties.FontSize, out var localFontSize) ? localFontSize : FrameworkFontSizeDeclaration.Value.Value;
        string? fontFamily = ActiveFontFamily;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        object fontFamilyRequestIdentity = HasLocalFontFamily ? _fontFamilyRequestIdentity : (object?)fontFamily ?? _fontFamilyRequestIdentity;
        string caption = GetPlainTextContent();
        return _icon is null
            ? new LabelDrawing(caption, fontFamily, fontSize, foreground, background, fontFamilyRequestIdentity, alignment, EffectiveFontWeight,
                Spacing: spacing)
            : new LabelDrawing(caption, fontFamily, fontSize, foreground, background,
                fontFamilyRequestIdentity, alignment, EffectiveFontWeight, _icon.Capture(foreground), TextOffset(caption), EffectiveIconSlotHeight,
                spacing);
    }

    private PreparedLabelDrawing CapturePreparedText(PreparedTextLayout layout, RgbaColor foreground,
        RgbaColor? background, TextAlignment alignment)
    {
        if (_preparedDrawing is not null && _preparedDrawing.TryGetTarget(out var previous))
        {
            bool sameColours = previous.Foreground == foreground && previous.BackgroundColor == background;
            if (ReferenceEquals(previous.Layout, layout) && sameColours && previous.Alignment == alignment)
                return previous;
        }

        var drawing = new PreparedLabelDrawing(layout, foreground, background, alignment);
        if (_preparedDrawing is null)
            _preparedDrawing = new WeakReference<PreparedLabelDrawing>(drawing);
        else
            _preparedDrawing.SetTarget(drawing);

        return drawing;
    }

    internal void ValidateCaptureText()
    {
        VerifyOwnerThread();
        ValidatePlainLabelAdmission(GetPlainTextContent(), EffectiveFontSize);
    }

    internal bool CanOmitOffscreenCapture()
    {
        if (GetType() != typeof(Label) || _icon is not null) return false;
        ValidateCaptureText();
        return true;
    }

    private double EffectiveIconSlotWidth => TryGetEffectiveStyle(StyleProperties.IconSlotWidth, out EffectiveStyle<double> width)
        ? width.Value : FrameworkStyleDefaults.IconSlotWidthValue;
    private double EffectiveIconSlotHeight => TryGetEffectiveStyle(StyleProperties.IconSlotHeight, out EffectiveStyle<double> height)
        ? height.Value : FrameworkStyleDefaults.IconSlotHeightValue;
    private double IconGap => Math.Max(0, EffectiveIconSlotWidth - EffectiveIconSlotHeight);
    private double TextOffset(string text) => _icon is null ? 0 : EffectiveIconSlotHeight + (HasVisibleCaption(text) ? IconGap : 0);
    private double TextWidth(double width, string text) => _icon is null ? width : Math.Max(0, width - TextOffset(text));
    private static bool HasVisibleCaption(string text) => !string.IsNullOrWhiteSpace(text);

    private static string CollapseWhiteSpace(string text) => string.Join(' ', text.Split(
        [' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries));

    private static PreparedTextLayout PrepareEndEllipsis(InlineTextPreparer prepareInline, PreparedTextLayout full,
        string text, string? fontFamily, double fontSize, double width, FontWeight weight, TextSpacing spacing)
    {
        if (full.Lines.Count == 0) return full;
        double fullAdvance = full.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance);
        if (fullAdvance <= width) return full;
        var shapedBoundaries = full.Lines[0].Glyphs.Select(glyph => glyph.SourceCluster)
            .Append(text.Length).ToHashSet();
        int[] graphemeStarts = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        int[] boundaries = graphemeStarts.Append(text.Length)
            .Where(shapedBoundaries.Contains).Distinct().Order().ToArray();
        if (boundaries.Length == 0 || boundaries[0] != 0) boundaries = [0, .. boundaries];

        PreparedTextLayout PrepareCandidate(int prefixLength)
        {
            string candidate = text[..prefixLength] + "…";
            return prepareInline([new InlineTextRun(candidate, 0, FontFamily: fontFamily,
                    FontSize: fontSize, Weight: weight, Spacing: spacing)], fontFamily, fontSize, width,
                TextAlignment.Left, WhiteSpaceMode.NoWrap, weight, spacing).Text;
        }

        int best = -1, lower = 0, upper = boundaries.Length - 1;
        while (lower <= upper)
        {
            int middle = lower + (upper - lower) / 2;
            PreparedTextLayout candidate = PrepareCandidate(boundaries[middle]);
            double advance = candidate.Lines.SelectMany(line => line.Glyphs).Sum(glyph => glyph.XAdvance);
            if (advance <= width)
            {
                best = middle;
                lower = middle + 1;
            }
            else upper = middle - 1;
        }
        return PrepareCandidate(best < 0 ? 0 : boundaries[best]);
    }

    private WhiteSpaceMode EffectiveWhiteSpace => TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> whiteSpace)
        ? whiteSpace.Value : StyleProperties.WhiteSpace.InitialValue;

    private TextOverflowMode EffectiveTextOverflow => TryGetEffectiveStyle(StyleProperties.TextOverflow, out EffectiveStyle<TextOverflowMode> overflow)
        ? overflow.Value : StyleProperties.TextOverflow.InitialValue;

    private void ValidatePlainLabelAdmission(string text, double fontSize)
    {
        PlainLabelAdmission.ValidateText(text, nameof(Text));
        if (!PlainLabelAdmission.IsValidFontSize(fontSize))
        {
            string source = "effective font-size";
            if (TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> effective))
                source = effective.Source.Selector is { Length: > 0 } selector
                    ? $"font-size from selector '{selector}'"
                    : $"font-size from {effective.Source.Origin}";
            throw new InvalidOperationException($"Label {source} must be positive, finite and no greater than {PlainLabelAdmission.MaximumFontSize} logical pixels.");
        }
    }

}
