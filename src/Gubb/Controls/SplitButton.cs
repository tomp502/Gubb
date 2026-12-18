using Gubb.Compilation;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal enum SplitButtonMenuInvocation { Pointer, Keyboard }

/// <summary>A button with a primary action and a separate menu arrow.</summary>
/// <remarks>The primary face raises <see cref="Click"/>. A window menu registration supplies the arrow menu.</remarks>
public class SplitButton : UiElement
{
    private readonly Button _primary;
    private readonly Button _arrow;
    private EventHandler? _click;
    private EventHandler<SplitButtonMenuRequestedEventArgs>? _menuRequested;

    /// <summary>Creates a split button with an empty primary caption.</summary>
    public SplitButton()
    {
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
        _arrow.Click += OnArrowClick;

        AddChild(_primary);
        AddChild(_arrow);
    }

    /// <summary>Gets or sets the caption shown on the primary face.</summary>
    public string Text
    {
        get => _primary.Caption;
        set => _primary.Caption = value;
    }

    /// <summary>Gets or sets whether the primary face participates in Tab navigation.</summary>
    public bool IsTabStop
    {
        get => _primary.IsTabStop;
        set => _primary.IsTabStop = value;
    }

    /// <summary>Occurs once when the primary face is activated.</summary>
    public event EventHandler? Click
    {
        add { VerifyOwnerThread(); _click += value; }
        remove { VerifyOwnerThread(); _click -= value; }
    }

    internal Button PrimaryButton => _primary;
    internal Button ArrowButton => _arrow;
    internal override string TestingControlKind => "SplitButton";

    internal event EventHandler<SplitButtonMenuRequestedEventArgs>? MenuRequested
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
        enabled = OwnsInputPart(part) && IsOwnedButtonEnabled((Button)part) && root.IsInRootForOwner(this);
        return true;
    }

    internal override bool TryChooseFocusPart(Control? current, Func<Control, Func<bool>, bool> choose)
    {
        bool Current() => IsCompositeFocusOwnerEnabled() && OwnsInputPart(_primary);
        return Current() && choose(_primary, Current);
    }

    internal override bool OwnsDropDownKeyboardTarget(Control focused) =>
        ReferenceEquals(focused, _primary) && OwnsInputPart(_primary);

    internal override bool HandleClosedDropDownKey(Control focused, ControlCoordinator coordinator, DropDownKey key,
        bool repeat, bool shift, bool control, bool alt, bool super, out bool activationRequested)
    {
        activationRequested = false;
        if (!OwnsDropDownKeyboardTarget(focused) || key != DropDownKey.Down || repeat ||
            shift || control || super || _menuRequested is null) return false;
        coordinator.EnsureCurrentForOwner();
        if (!coordinator.IsKeyboardFocusedForOwner || !ReferenceEquals(coordinator.FocusedControlForOwner, focused) ||
            !coordinator.IsCurrentKeyboardTargetForOwner(focused, focused.AttachmentVersion) ||
            !OwnsDropDownKeyboardTarget(focused) || !coordinator.InputOwnerIsNone || coordinator.SemanticInvocationIsActive)
            return false;
        _menuRequested?.Invoke(this, new(SplitButtonMenuInvocation.Keyboard, _primary, _arrow));
        return true;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        _primary.IsEnabled = current;
        _arrow.IsEnabled = current;
    }

    internal override void ValidateAdmittedLayout()
    {
        if (!PartsAlive) throw new InvalidOperationException("SplitButton requires its original primary and arrow buttons.");
    }

    internal override void ReleaseOwnedResources()
    {
        _click = null;
        _menuRequested = null;
        if (!_primary.IsDisposed)
        {
            _primary.Click -= OnPrimaryClick;
            if (ReferenceEquals(_primary.CollectionOwner, this)) _primary.CollectionOwner = null;
        }
        if (!_arrow.IsDisposed)
        {
            _arrow.Click -= OnArrowClick;
            if (ReferenceEquals(_arrow.CollectionOwner, this)) _arrow.CollectionOwner = null;
        }
        UiElement.DisposeOwnedPart(this, _primary);
        UiElement.DisposeOwnedPart(this, _arrow);
        base.ReleaseOwnedResources();
    }

    private void OnPrimaryClick(object? sender, EventArgs args) => OnClick(args);

    /// <summary>Publishes the primary face's click notification.</summary>
    /// <param name="args">Arguments supplied by the completed button activation.</param>
    protected virtual void OnClick(EventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _click?.Invoke(this, args);
    }

    private void OnArrowClick(object? sender, EventArgs args)
    {
        if (_menuRequested is not null && IsEnabled && OwnsInputPart(_arrow))
            _menuRequested?.Invoke(this, new(SplitButtonMenuInvocation.Pointer, _arrow, _arrow));
    }
}

internal sealed class SplitButtonMenuRequestedEventArgs(SplitButtonMenuInvocation invocation,
    UiElement source, UiElement anchor) : EventArgs
{
    internal SplitButtonMenuInvocation Invocation { get; } = invocation;
    internal UiElement Source { get; } = source;
    internal UiElement Anchor { get; } = anchor;
}
