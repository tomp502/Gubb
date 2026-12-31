using Gubb.Compilation;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A button with a primary action and a separate menu arrow.</summary>
/// <remarks>The primary face raises <see cref="UiElement.Click"/>. A window menu registration supplies the arrow menu.</remarks>
public class SplitButton : UiElement
{
    private readonly Button _primary;
    private readonly Button _arrow;
    private EventHandler? _menuRequested;

    /// <summary>Creates a split button with an empty primary caption.</summary>
    public SplitButton()
    {
        IsClickable = true;
        DisablesChildrenWhenDisabled = true;
        Tag = "button";
        AddClass("gubb-split-button");
        _primary = new Button(string.Empty);
        _primary.CollectionOwner = this;
        _primary.AddClass("split-button-primary");
        _primary.Click += OnPrimaryClick;

        _arrow = new Button(string.Empty);
        _arrow.IsTabStop = false;
        _arrow.SetFrameworkThemeFace(false);
        _arrow.SetSemanticNameOverride("Open menu");
        _arrow.UseButtonArtworkSlot = true;
        _arrow.AddClass("split-button-arrow");
        _arrow.AddClass("combo-box-disclosure");
        _arrow.AddClass(Button.ButtonArtworkRoleClassName);
        _arrow.CollectionOwner = this;

        AddChild(_primary);
        AddChild(_arrow);
    }

    /// <summary>Gets or sets the caption shown on the primary face.</summary>
    public string Text
    {
        get => _primary.Caption;
        set => _primary.Caption = value;
    }

    internal override bool GetTabStop() => _primary.IsTabStop;
    internal override void SetTabStop(bool value) => _primary.IsTabStop = value;

    internal Button PrimaryButton => _primary;
    internal Button ArrowButton => _arrow;
    internal override string TestingControlKind => "SplitButton";
    internal override UiElement? ResolvePressTarget() => null;

    internal event EventHandler? MenuRequested
    {
        add
        {
            VerifyOwnerThread();
            bool wasAvailable = _menuRequested is not null;
            _menuRequested += value;
            if (wasAvailable != (_menuRequested is not null)) NotifyChanged(UiChangeKind.State);
        }
        remove
        {
            VerifyOwnerThread();
            bool wasAvailable = _menuRequested is not null;
            _menuRequested -= value;
            if (wasAvailable != (_menuRequested is not null)) NotifyChanged(UiChangeKind.State);
        }
    }

    internal override bool AddFrameworkStyleContribution(UiElement element,
        StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.StepperDisplay);
            contribution.Add(FrameworkStyleDefaults.StepperDirection);
        }
        else if (ReferenceEquals(element, _arrow) && OwnsPart(_arrow))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Discover(StyleProperties.ButtonArtworkImage);
            contribution.Discover(StyleProperties.IconSlotWidth);
            contribution.Discover(StyleProperties.IconSlotHeight);
            contribution.Add(FrameworkStyleDefaults.ComboBoxDisclosureArtwork);
            contribution.Add(FrameworkStyleDefaults.ComboBoxDisclosureSlotWidth);
            contribution.Add(FrameworkStyleDefaults.ComboBoxDisclosureSlotHeight);
        }
        return false;
    }

    internal bool OwnsPart(Control part) => ReferenceEquals(part, _primary) || ReferenceEquals(part, _arrow);
    internal bool PartsAlive => !IsDisposed && !_primary.IsDisposed && !_arrow.IsDisposed &&
        ReferenceEquals(_primary.Parent, this) && ReferenceEquals(_arrow.Parent, this) &&
        InternalChildren.Count == 2 && ReferenceEquals(InternalChildren[0], _primary) && ReferenceEquals(InternalChildren[1], _arrow);

    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if (part is Control control && ReferenceEquals(control.Parent, this) && OwnsPart(control))
        {
            enabled = IsOwnedButtonEnabled((Button)control);
            return true;
        }
        enabled = false;
        return false;
    }

    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (dependent is Control control && ReferenceEquals(control.Parent, this) && OwnsPart(control))
        {
            add(this);
            add(control);
        }
    }

    internal override bool OwnsInputPart(Control part) => !IsDisposed && PartsAlive && part is Button ownedButton &&
        ReferenceEquals(ownedButton.Parent, this) && OwnsPart(ownedButton) && ReferenceEquals(ownedButton.CollectionOwner, this);

    internal override bool IsLogicalFocusOwnerEnabled(bool isCurrentRootMember) =>
        isCurrentRootMember && IsEnabled && PartsAlive;

    internal override bool IsCompositeFocusOwnerEnabled() => IsEnabled && PartsAlive;

    internal override bool CanFocusOwnedButton(Button button) =>
        OwnsInputPart(button) && ReferenceEquals(button, _primary);

    internal override UiElement? ResolveOwnedButtonLogicalFocusTarget(Button button) =>
        OwnsInputPart(button) ? this : null;

    internal override UiElement? ResolveOwnedButtonInputFocusTarget(Button button) =>
        OwnsInputPart(button) ? _primary : button;

    internal override Control ResolveOwnedButtonTabTarget(Button button) => _primary;

    internal override bool IsOwnedButtonSemanticallyActivatable(Button button) =>
        OwnsInputPart(button) && (ReferenceEquals(button, _primary) || _menuRequested is not null);

    internal override bool IsOwnedButtonFormDefaultCandidate(Button button) =>
        ReferenceEquals(button, _primary);

    internal override bool IsOwnedButtonEnabled(Button button) => IsEnabled && OwnsInputPart(button) &&
        (!ReferenceEquals(button, _arrow) || _menuRequested is not null);

    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = part is Button button && IsOwnedButtonEnabled(button) &&
            root.IsInRootForOwner(this);
        return true;
    }

    internal override bool TryChooseFocusPart(Control? current, Func<Control, Func<bool>, bool> choose)
    {
        bool Current() => IsCompositeFocusOwnerEnabled() && OwnsInputPart(_primary);
        return Current() && choose(_primary, Current);
    }

    internal override bool OwnsPopupKeyboardTarget(Control focused) =>
        ReferenceEquals(focused, _primary) && OwnsInputPart(_primary);

    internal override bool HandleClosedPopupKey(Control focused, ControlCoordinator coordinator, PopupKey key,
        bool repeat, bool shift, bool control, bool alt, bool super, out bool activationRequested)
    {
        activationRequested = false;
        if (!OwnsPopupKeyboardTarget(focused) || key != PopupKey.Down || repeat ||
            shift || control || super || _menuRequested is null) return false;
        coordinator.EnsureCurrent();
        if (!coordinator.HasKeyboardFocus || !ReferenceEquals(coordinator.FocusedControl, focused) ||
            !coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) ||
            !OwnsPopupKeyboardTarget(focused) || coordinator.CurrentInputOwner != ControlCoordinator.InputOwner.None ||
            coordinator.SemanticInvocationIsActive)
            return false;
        _menuRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal override void ValidateAdmittedLayout()
    {
        if (!PartsAlive) throw new InvalidOperationException("SplitButton requires its original primary and arrow buttons.");
    }

    internal override void ReleaseOwnedResources()
    {
        _menuRequested = null;
        if (!_primary.IsDisposed)
        {
            _primary.Click -= OnPrimaryClick;
            if (ReferenceEquals(_primary.CollectionOwner, this)) _primary.CollectionOwner = null;
        }
        if (!_arrow.IsDisposed)
        {
            if (ReferenceEquals(_arrow.CollectionOwner, this)) _arrow.CollectionOwner = null;
        }
        UiElement.DisposeOwnedPart(this, _primary);
        UiElement.DisposeOwnedPart(this, _arrow);
        base.ReleaseOwnedResources();
    }

    private void OnPrimaryClick(object? sender, EventArgs args)
    {
        if (IsClickable) OnClick(args);
    }

}
