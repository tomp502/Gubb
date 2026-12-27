using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>The current state of a <see cref="CheckBox"/>.</summary>
public enum CheckBoxCheckState
{
    /// <summary>The option is off.</summary>
    Unchecked = 0,
    /// <summary>The option is on.</summary>
    Checked = 1,
    /// <summary>The option has no single on/off value.</summary>
    Indeterminate = 2
}

/// <summary>The marker appearance used by a <see cref="CheckBox"/>.</summary>
public enum CheckBoxAppearance
{
    /// <summary>Draws a square check marker.</summary>
    Normal,
    /// <summary>Draws a switch track and thumb; its state count follows <see cref="CheckBox.ThreeState"/>.</summary>
    Switch
}

/// <summary>A drawn option control with binary state by default.</summary>
/// <remarks>Enable <see cref="ThreeState"/> for an indeterminate state with either appearance. State changes are published before their events. The initial state is unchecked.</remarks>
public class CheckBox : Control
{
    internal const string ThemeSwitchClassName = "gubb-choice-switch";
    internal override string TestingControlKind => "CheckBox";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.ChoiceMarkImage);
        contribution.Discover(StyleProperties.ChoiceMarkerSize);
        contribution.Discover(StyleProperties.ChoiceMarkerInset);
        contribution.Discover(StyleProperties.ChoiceMarkerEdge);
        contribution.Discover(StyleProperties.CheckBoxMarkExtent);
        contribution.Discover(StyleProperties.CheckBoxFocusEdge);
        contribution.Discover(StyleProperties.CheckBoxFocusFallbackColor);
        contribution.Add(FrameworkStyleDefaults.CheckBoxCheckedMarkImage);
        contribution.Add(FrameworkStyleDefaults.ChoiceMarkerSize);
        contribution.Add(FrameworkStyleDefaults.ChoiceMarkerInset);
        contribution.Add(FrameworkStyleDefaults.ChoiceMarkerEdge);
        contribution.Add(FrameworkStyleDefaults.CheckBoxMarkExtent);
        contribution.Add(FrameworkStyleDefaults.CheckBoxFocusEdge);
        contribution.Add(FrameworkStyleDefaults.CheckBoxFocusFallbackColor);
        return false;
    }

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool CheckedSelectorState => _checkState != CheckBoxCheckState.Unchecked;
    internal override bool IndeterminateSelectorState => _checkState == CheckBoxCheckState.Indeterminate;
    internal override bool HasFrameworkSelectorClass(string name) =>
        name == ThemeSwitchClassName && _appearance == CheckBoxAppearance.Switch;
    private EventHandler<CheckBoxCheckedChangedEventArgs>? _checkedChanged;
    private EventHandler<CheckBoxCheckStateChangedEventArgs>? _checkStateChanged;
    internal event EventHandler<CheckBoxCheckedChangedEventArgs>? OwnerCheckedChanged;
    private readonly UiElement? _focusedInputOwner;
    private CheckBoxCheckState _checkState;
    private bool _threeState;
    private CheckBoxAppearance _appearance;
    private long _checkedRevision;

    /// <summary>Creates an unchecked option.</summary>
    public CheckBox()
    {
        Tag = "input";
        AddClass("gubb-choice");
    }

    internal CheckBox(UiElement focusedInputOwner) : this() =>
        _focusedInputOwner = focusedInputOwner ?? throw new ArgumentNullException(nameof(focusedInputOwner));

    internal override UiElement? ResolveFocusedInputOwner() => _focusedInputOwner;

    internal override bool OwnsPopupKeyboardTarget(Control focused) => _focusedInputOwner is not null && ReferenceEquals(focused, this);

    /// <summary>Gets or sets whether the option is checked.</summary>
    /// <remarks>Indeterminate is reported as <see langword="true"/>, like checked. Use <see cref="CheckState"/> to distinguish them.</remarks>
    public bool IsChecked
    {
        get { VerifyOwnerThread(); return _checkState != CheckBoxCheckState.Unchecked; }
        set => CheckState = value ? CheckBoxCheckState.Checked : CheckBoxCheckState.Unchecked;
    }

    /// <summary>Gets or sets the three-valued check state.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined state.</exception>
    /// <exception cref="InvalidOperationException">The state is indeterminate while <see cref="ThreeState"/> is disabled.</exception>
    public CheckBoxCheckState CheckState
    {
        get { VerifyOwnerThread(); return _checkState; }
        set
        {
            VerifyOwnerThread();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == CheckBoxCheckState.Indeterminate && !_threeState)
                throw new InvalidOperationException("Indeterminate state requires ThreeState to be enabled.");
            SetCheckState(value);
        }
    }

    /// <summary>Gets or sets whether the control accepts an indeterminate state.</summary>
    /// <remarks>Disabling three-state mode while the value is indeterminate is refused without changing either property.</remarks>
    public bool ThreeState
    {
        get { VerifyOwnerThread(); return _threeState; }
        set
        {
            VerifyOwnerThread();
            if (_threeState == value) return;
            if (!value && _checkState == CheckBoxCheckState.Indeterminate)
                throw new InvalidOperationException("ThreeState cannot be disabled while the check state is indeterminate.");
            _threeState = value;
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Gets or sets whether the option is drawn as a box or a switch.</summary>
    public CheckBoxAppearance Appearance
    {
        get { VerifyOwnerThread(); return _appearance; }
        set
        {
            VerifyOwnerThread();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_appearance == value) return;
            _appearance = value;
            NotifyChanged(UiChangeKind.Layout | UiChangeKind.Paint | UiChangeKind.Style);
        }
    }

    /// <summary>Occurs after the checked state changes through assignment or user activation.</summary>
    public event EventHandler<CheckBoxCheckedChangedEventArgs>? CheckedChanged
    {
        add { VerifyOwnerThread(); _checkedChanged += value; }
        remove { VerifyOwnerThread(); _checkedChanged -= value; }
    }

    /// <summary>Occurs after the check state changes through assignment or user activation.</summary>
    public event EventHandler<CheckBoxCheckStateChangedEventArgs>? CheckStateChanged
    {
        add { VerifyOwnerThread(); _checkStateChanged += value; }
        remove { VerifyOwnerThread(); _checkStateChanged -= value; }
    }

    /// <summary>Raises <see cref="CheckStateChanged"/> after the new state has been published.</summary>
    /// <param name="args">The state values captured for this event.</param>
    protected virtual void OnCheckStateChanged(CheckBoxCheckStateChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _checkStateChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="CheckedChanged"/> after the new state has been published.</summary>
    /// <param name="args">The checked state captured for this event.</param>
    protected virtual void OnCheckedChanged(CheckBoxCheckedChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _checkedChanged?.Invoke(this, args);
    }

    internal long CheckedRevision => _checkedRevision;
    internal bool IsPressed => IsInputPressPressed;

    internal override UiElement? ResolvePressTarget() => this;
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool CanContinueInputPress(Control? proposedFocusTarget) => ReferenceEquals(proposedFocusTarget, this);

    internal override bool ActivateInputPress(long identity)
    {
        ToggleFromInput();
        return true;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current) EndCurrentInputPress();
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double size = TryGetEffectiveStyle(StyleProperties.ChoiceMarkerSize, out EffectiveStyle<double> marker)
            ? marker.Value : FrameworkStyleDefaults.ChoiceMarkerSizeValue;
        double width = _appearance == CheckBoxAppearance.Switch ? size * 2 : size;
        return new ContentMeasurement(width, width, size);
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Count != 0) throw new NotSupportedException("CheckBox controls cannot contain child content.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbColor opaqueFocusOutline = TryGetEffectiveStyle(StyleProperties.CheckBoxFocusFallbackColor, out EffectiveStyle<RgbColor> fallback)
                ? fallback.Value : FrameworkStyleDefaults.CheckBoxFocusFallbackColorValue;
        RgbaColor focusOutline = ControlDrawing.ToOpaque(opaqueFocusOutline);
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill)
            ? fill.Value : null;
        return new CheckBoxDrawing(IsChecked, IsInputPressPressed, context.HasFocus, foreground, focusOutline,
            context.SeparateBlockDecoration ? null : background,
            DrawingStyleCapture.CaptureChoiceArtwork(this, explicitChoiceGeometry: true),
            TryGetEffectiveStyle(StyleProperties.ChoiceMarkerSize, out EffectiveStyle<double> markerSize) ? markerSize.Value : FrameworkStyleDefaults.ChoiceMarkerSizeValue,
            TryGetEffectiveStyle(StyleProperties.ChoiceMarkerInset, out EffectiveStyle<double> markerInset) ? markerInset.Value : FrameworkStyleDefaults.ChoiceMarkerInsetValue,
            TryGetEffectiveStyle(StyleProperties.ChoiceMarkerEdge, out EffectiveStyle<double> markerEdge) ? markerEdge.Value : FrameworkStyleDefaults.ChoiceMarkerEdgeValue,
            TryGetEffectiveStyle(StyleProperties.CheckBoxMarkExtent, out EffectiveStyle<double> markExtent) ? markExtent.Value : FrameworkStyleDefaults.CheckBoxMarkExtentValue,
            TryGetEffectiveStyle(StyleProperties.CheckBoxFocusEdge, out EffectiveStyle<double> focusEdge) ? focusEdge.Value : FrameworkStyleDefaults.CheckBoxFocusEdgeValue,
            _checkState == CheckBoxCheckState.Indeterminate, _appearance == CheckBoxAppearance.Switch);
    }

    internal void ToggleFromInput() => CheckState = _threeState
        ? _checkState switch
        {
            CheckBoxCheckState.Unchecked => CheckBoxCheckState.Checked,
            CheckBoxCheckState.Checked => CheckBoxCheckState.Indeterminate,
            _ => CheckBoxCheckState.Unchecked
        }
        : _checkState == CheckBoxCheckState.Checked ? CheckBoxCheckState.Unchecked : CheckBoxCheckState.Checked;

    private void SetCheckState(CheckBoxCheckState value)
    {
        if (_checkState == value) return;
        CheckBoxCheckState previous = _checkState;
        _checkState = value;
        _checkedRevision++;
        NotifyChanged(UiChangeKind.State);
        if ((previous != CheckBoxCheckState.Unchecked) != (value != CheckBoxCheckState.Unchecked))
        {
            var checkedArgs = new CheckBoxCheckedChangedEventArgs(value != CheckBoxCheckState.Unchecked);
            EventHandler<CheckBoxCheckedChangedEventArgs>? ownerHandlers = OwnerCheckedChanged;
            ownerHandlers?.Invoke(this, checkedArgs);
            OnCheckedChanged(checkedArgs);
        }
        OnCheckStateChanged(new CheckBoxCheckStateChangedEventArgs(previous, value));
    }

    internal override void OnDetaching()
    {
        EndCurrentInputPress();
        SetInputPressAppearance(false);
    }

    internal override void ReleaseOwnedResources()
    {
        ResetInputPressStateForDisposal();
        OwnerCheckedChanged = null;
        _checkedChanged = null;
        _checkStateChanged = null;
    }
}

/// <summary>Captures the checked state for a <see cref="CheckBox.CheckedChanged"/> event.</summary>
/// <param name="isChecked">Whether the option was checked when the event was raised.</param>
public sealed class CheckBoxCheckedChangedEventArgs(bool isChecked) : EventArgs
{
    /// <summary>Gets whether the option was checked when the event was raised.</summary>
    public bool IsChecked { get; } = isChecked;
}

/// <summary>Captures the previous and current state for a <see cref="CheckBox.CheckStateChanged"/> event.</summary>
/// <param name="previousState">The state before the change.</param>
/// <param name="checkState">The state after the change.</param>
public sealed class CheckBoxCheckStateChangedEventArgs(CheckBoxCheckState previousState, CheckBoxCheckState checkState) : EventArgs
{
    /// <summary>Gets the state before the change.</summary>
    public CheckBoxCheckState PreviousState { get; } = previousState;
    /// <summary>Gets the state after the change.</summary>
    public CheckBoxCheckState CheckState { get; } = checkState;
}
