using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn button that retains a binary checked state.</summary>
/// <remarks>User activation toggles the state; assigning <see cref="IsChecked"/> sets it directly. The initial caption is “Toggle” and the initial state is unchecked.</remarks>
public class ToggleButton : Control
{
    internal override bool SupportsFirstTextBaseline => true;
    internal const string ThemeToggleClassName = "gubb-toggle-button";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.BoxShadow);
        if (!IsEnabledForSelector && IsChecked)
            contribution.Add(FrameworkStyleDefaults.DisabledCheckedToggleInset);
        else if (IsEnabledForSelector && (IsChecked || IsInputPressPressed || IsActive))
            contribution.Add(FrameworkStyleDefaults.PressedButtonInset);
        contribution.Discover(StyleProperties.ControlFocusMarkColor);
        contribution.Discover(StyleProperties.ToggleCheckedDarkMarkInk);
        contribution.Discover(StyleProperties.ToggleCheckedLightMarkInk);
        contribution.Discover(StyleProperties.ToggleCheckedMarkHeight);
        contribution.Discover(StyleProperties.TogglePressedMarkFactor);
        contribution.Discover(StyleProperties.TogglePressedStripThickness);
        contribution.Discover(StyleProperties.ToggleFocusInset);
        contribution.Discover(StyleProperties.ToggleFocusEdge);
        contribution.Add(FrameworkStyleDefaults.ToggleCheckedDarkMarkInk);
        contribution.Add(FrameworkStyleDefaults.ToggleCheckedLightMarkInk);
        contribution.Add(FrameworkStyleDefaults.ToggleCheckedMarkHeight);
        contribution.Add(FrameworkStyleDefaults.TogglePressedMarkFactor);
        contribution.Add(FrameworkStyleDefaults.TogglePressedStripThickness);
        contribution.Add(FrameworkStyleDefaults.ToggleFocusInset);
        contribution.Add(FrameworkStyleDefaults.ToggleFocusEdge);
        return false;
    }

    private EventHandler<ToggleButtonCheckedChangedEventArgs>? _checkedChanged;
    private bool _isChecked;

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool CheckedSelectorState => IsChecked;
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() =>
        new(IsInputPressPressed ? FrameworkStyleDefaults.ButtonPressedBackground : FrameworkStyleDefaults.ButtonNormalBackground);
    internal override bool HasFrameworkSelectorClass(string name) =>
        name is Button.ThemeFaceClassName or ThemeToggleClassName;

    /// <summary>Creates a toggle button with the specified caption.</summary>
    /// <param name="caption">The initial text content.</param>
    /// <exception cref="ArgumentNullException"><paramref name="caption"/> is <see langword="null"/>.</exception>
    public ToggleButton(string caption = "Toggle")
    {
        ArgumentNullException.ThrowIfNull(caption);
        IsClickable = true;
        Tag = "button";
        SetPlainTextContent(caption);
    }

    /// <summary>Gets or replaces the button's plain-text caption.</summary>
    public string Caption
    {
        get => GetPlainTextContent();
        set => SetPlainTextContent(value);
    }

    /// <summary>Gets or sets the checked state, independently of enabled state.</summary>
    public bool IsChecked
    {
        get { VerifyOwnerThread(); return _isChecked; }
        set
        {
            VerifyOwnerThread();
            if (_isChecked == value) return;
            _isChecked = value;
            bool snapshot = value;
            NotifyChanged(UiChangeKind.State);
            OnCheckedChanged(new ToggleButtonCheckedChangedEventArgs(snapshot));
        }
    }

    /// <summary>Raised after a changed checked value is published; event arguments snapshot that value.</summary>
    public event EventHandler<ToggleButtonCheckedChangedEventArgs>? CheckedChanged
    {
        add { VerifyOwnerThread(); _checkedChanged += value; }
        remove { VerifyOwnerThread(); _checkedChanged -= value; }
    }

    /// <summary>Raises <see cref="CheckedChanged"/> after the new state has been published.</summary>
    /// <param name="args">The checked state captured for this event.</param>
    protected virtual void OnCheckedChanged(ToggleButtonCheckedChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _checkedChanged?.Invoke(this, args);
    }

    internal override bool IsPressedForContentDrawing => IsInputPressPressed;

    internal bool HasDefaultInteractionStateForCompiledLoading() =>
        !IsInputPressPressed && !IsHovered && !IsActive && !IsFocused && !ForceDrawWhenOffscreen;

    internal override UiElement? ResolvePressTarget() => IsClickable ? this : null;
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool CanContinueInputPress(Control? proposedFocusTarget) => ReferenceEquals(proposedFocusTarget, this);
    internal override bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) =>
        HasInputPressIdentity(identity) && expected == current;

    internal override void ActivateInputPress(long identity, CustomControlPointerPosition? pointerPosition)
    {
        ToggleFromInput();
        OnClick(EventArgs.Empty);
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current) EndCurrentInputPress();
    }

    internal void ToggleFromInput() => IsChecked = !IsChecked;

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode is WhiteSpaceMode.Normal or WhiteSpaceMode.NoWrap;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        string caption = Button.DisplayCaption(GetPlainTextContent());
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        TextContentMeasurer measure = context.MeasureText
            ?? throw new NotSupportedException("ToggleButton intrinsic sizing requires a text measurement provider.");
        TextContentMetrics metrics = measure(caption.Length == 0 ? "0" : caption,
            TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            fontSize, wrap: false, TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> measuredWeight) ? measuredWeight.Value : FontWeight.Normal,
            includeBaseline: context.NeedsFirstBaseline && caption.Length != 0, spacing: spacing);
        double width = caption.Length == 0 ? 0 : metrics.MaxContentWidth;
        ContentBaseline? firstBaseline = caption.Length == 0 || metrics.Baseline is not { } textBaseline
            ? null
            : new ContentBaseline(textBaseline.Centered, textBaseline.LineHeight, ContentBaselineAlignment.Center);
        return new ContentMeasurement(width, width, metrics.LineHeight, FirstBaseline: firstBaseline);
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Any(child => child is not UiText))
            throw new NotSupportedException("ToggleButton controls can contain text runs only.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill)
            ? fill.Value : GetUnresolvedFrameworkBackground();
        string? family = TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> effectiveFamily) ? effectiveFamily.Value : null;
        TextAlignment alignment = TryGetEffectiveStyle(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> effectiveAlignment)
            ? effectiveAlignment.Value : TextAlignment.Left;
        double pressedMarkFactor = TryGetEffectiveStyle(StyleProperties.TogglePressedMarkFactor, out EffectiveStyle<double> pressedFactor)
            ? pressedFactor.Value : FrameworkStyleDefaults.TogglePressedMarkFactorValue;
        static byte Shade(byte component, double factor) => (byte)Math.Clamp(Math.Floor(component * factor), 0, 255);
        RgbaColor pressedMark = new(Shade(foreground.R, pressedMarkFactor), Shade(foreground.G, pressedMarkFactor),
            Shade(foreground.B, pressedMarkFactor), foreground.A);
        return new ToggleButtonDrawing(Button.DisplayCaption(Caption), foreground, fontSize, context.SeparateBlockDecoration ? null : background, family, alignment,
            _isChecked, IsInputPressPressed, IsFocusVisible,
            TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> drawingWeight) ? drawingWeight.Value : FontWeight.Normal,
            pressedMark, FrameworkStyleDefaults.FocusMarkColorFor(this),
            TryGetEffectiveStyle(StyleProperties.ToggleCheckedDarkMarkInk, out EffectiveStyle<RgbColor> darkInk) ? darkInk.Value : FrameworkStyleDefaults.ToggleCheckedDarkMarkInkValue,
            TryGetEffectiveStyle(StyleProperties.ToggleCheckedLightMarkInk, out EffectiveStyle<RgbColor> lightInk) ? lightInk.Value : FrameworkStyleDefaults.ToggleCheckedLightMarkInkValue,
            TryGetEffectiveStyle(StyleProperties.ToggleCheckedMarkHeight, out EffectiveStyle<double> markHeight) ? markHeight.Value : FrameworkStyleDefaults.ToggleCheckedMarkHeightPixels,
            TryGetEffectiveStyle(StyleProperties.TogglePressedStripThickness, out EffectiveStyle<double> strip) ? strip.Value : FrameworkStyleDefaults.TogglePressedStripThicknessValue,
            TryGetEffectiveStyle(StyleProperties.ToggleFocusInset, out EffectiveStyle<double> focusInset) ? focusInset.Value : FrameworkStyleDefaults.ToggleFocusInsetValue,
            TryGetEffectiveStyle(StyleProperties.ToggleFocusEdge, out EffectiveStyle<double> focusEdge) ? focusEdge.Value : FrameworkStyleDefaults.ToggleFocusEdgeValue,
            spacing);
    }

    internal override void OnDetaching()
    {
        EndCurrentInputPress();
        SetInputPressAppearance(false);
    }

    internal override void ReleaseOwnedResources()
    {
        ResetInputPressStateForDisposal();
        _checkedChanged = null;
    }
}

/// <summary>Captures the checked state for a <see cref="ToggleButton.CheckedChanged"/> event.</summary>
/// <param name="isChecked">Whether the button was checked when the event was raised.</param>
public sealed class ToggleButtonCheckedChangedEventArgs(bool isChecked) : EventArgs
{
    /// <summary>Gets whether the button was checked when the event was raised.</summary>
    public bool IsChecked { get; } = isChecked;
}
