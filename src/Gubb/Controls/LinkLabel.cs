using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A single-line, application-wired text action.</summary>
/// <remarks>Activation raises <see cref="Click"/>; the control does not navigate to a URL or launch a process.</remarks>
public class LinkLabel : Control
{
    internal override string TestingControlKind => "LinkLabel";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.IconSlotWidth);
        contribution.Discover(StyleProperties.IconSlotHeight);
        contribution.Add(FrameworkStyleDefaults.IconSlotWidth);
        contribution.Add(FrameworkStyleDefaults.IconSlotHeight);
        contribution.Discover(StyleProperties.ControlFocusMarkColor);
        contribution.Discover(StyleProperties.LinkLabelIdleUnderlineThickness);
        contribution.Discover(StyleProperties.LinkLabelPressedUnderlineThickness);
        contribution.Discover(StyleProperties.LinkFocusInset);
        contribution.Discover(StyleProperties.LinkFocusEdge);
        contribution.Add(FrameworkStyleDefaults.LinkLabelIdleUnderlineThickness);
        contribution.Add(FrameworkStyleDefaults.LinkLabelPressedUnderlineThickness);
        contribution.Add(FrameworkStyleDefaults.LinkFocusInset);
        contribution.Add(FrameworkStyleDefaults.LinkFocusEdge);
        return false;
    }

    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() => new(
        !ControlEnabledState.IsEnabled(this) ? FrameworkStyleDefaults.LinkLabelDisabledForeground :
        IsPressed ? FrameworkStyleDefaults.LinkLabelPressedForeground : FrameworkStyleDefaults.LinkLabelNormalForeground);

    private readonly UiText _text;
    private EventHandler? _click;
    private IconImage? _icon;

    internal IconImage? Icon
    {
        get { VerifyOwnerThread(); return _icon; }
        set
        {
            VerifyOwnerThread();
            if (ReferenceEquals(_icon, value)) return;
            bool slotChanged = (_icon is null) != (value is null);
            _icon = value;
            NotifyChanged(slotChanged ? UiChangeKind.Layout : UiChangeKind.Paint);
        }
    }

    /// <summary>Creates a link-style action with the specified text.</summary>
    /// <param name="text">Single-line text with well-formed UTF-16 and no control characters.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains a line separator, control character or malformed UTF-16.</exception>
    public LinkLabel(string text = "")
    {
        ValidateText(text);
        Tag = "linklabel";
        AddClass("gubb-link");
        _text = new UiText(text);
        AddChild(_text);
    }

    /// <summary>Gets or sets the single-line action text.</summary>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The assigned value contains a line separator, control character or malformed UTF-16.</exception>
    public string Text
    {
        get { VerifyOwnerThread(); return _text.Text; }
        set
        {
            VerifyOwnerThread();
            ValidateText(value);
            if (_text.Text == value) return;
            _text.Text = value;
        }
    }

    /// <summary>Occurs when the action is activated by pointer or keyboard input.</summary>
    public event EventHandler? Click
    {
        add { VerifyOwnerThread(); _click += value; }
        remove { VerifyOwnerThread(); _click -= value; }
    }

    internal bool IsPressed => IsInputPressPressed;
    /// <summary>Raises <see cref="Click"/> when this action is activated.</summary>
    /// <param name="args">The activation event arguments.</param>
    protected virtual void OnClick(EventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _click?.Invoke(this, args);
    }

    internal override bool IsPressedForContentDrawing => IsPressed;

    internal override UiElement? ResolvePressTarget() => this;
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool ContinuePointerPressAfterFocus(bool focusRequestSucceeded) => focusRequestSucceeded;
    internal override bool CanContinueInputPress(Control? proposedFocusTarget) => ReferenceEquals(proposedFocusTarget, this);
    internal override bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) =>
        HasInputPressIdentity(identity) && expected == current;
    internal override bool CanActivateInputPress(long identity, bool hasKeyboardFocus) =>
        HasInputPressIdentity(identity) && hasKeyboardFocus;
    internal override bool ActivateInputPress(long identity)
    {
        DispatchClick();
        return true;
    }

    private bool HasOriginalTextChildStructureForCompiledLoading() =>
        !_text.IsDisposed && _text.OwnerThreadId is null && ReferenceEquals(_text.Parent, this) &&
        _text.InternalChildren.Count == 0 && InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _text);

    internal UiText? OriginalTextChildForCompiledLoading() =>
        !IsDisposed && OwnerThreadId is null && Parent is null && Id is null && HasClass("gubb-link") && Tag == "linklabel" &&
        IsEnabled && IsTabStop && !ForceDrawWhenOffscreen && !IsPressed && HasPristineInputPressState &&
        !IsHovered && !IsActive && !IsFocused &&
        HasOriginalTextChildStructureForCompiledLoading() && _text.Text.Length == 0
            ? _text : null;

    internal bool CompiledTextAndOriginalChildMatch(UiText originalText, string expectedText) =>
        !IsDisposed && OwnerThreadId is null && ReferenceEquals(_text, originalText) &&
        InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], originalText) &&
        !originalText.IsDisposed && originalText.OwnerThreadId is null && ReferenceEquals(originalText.Parent, this) && originalText.InternalChildren.Count == 0 &&
        originalText.Text == expectedText;

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode is WhiteSpaceMode.Normal or WhiteSpaceMode.NoWrap;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        TextContentMeasurer measure = context.MeasureText
            ?? throw new NotSupportedException("LinkLabel intrinsic sizing requires a text measurement provider.");
        TextContentMetrics metrics = measure(Text.Length == 0 ? "0" : Text,
            TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            fontSize, wrap: false, TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> measuredWeight) ? measuredWeight.Value : FontWeight.Normal,
            spacing: spacing);
        var (iconSlotHeight, textOffset) = GetIconLayout();
        double width = (Text.Length == 0 ? 0 : metrics.MaxContentWidth) + textOffset;
        return new ContentMeasurement(width, width, Math.Max(metrics.LineHeight, iconSlotHeight));
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _text) || _text.InternalChildren.Count != 0)
            throw new NotSupportedException("LinkLabel owns exactly one text node and cannot contain other child content.");
        ValidateText(_text.Text);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> color)
            ? color.Value : GetUnresolvedFrameworkForeground();
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextSpacing spacing = GetEffectiveTextSpacing(fontSize);
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : null;
        var (iconSlotHeight, textOffset) = GetIconLayout();
        return new LinkLabelDrawing(Text, foreground, fontSize,
            context.SeparateBlockDecoration ? null : background,
            TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            IsInputPressPressed, IsFocusVisible,
            TryGetEffectiveStyle(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> alignment) ? alignment.Value : TextAlignment.Left,
            TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal,
            TryGetEffectiveStyle(StyleProperties.LinkLabelIdleUnderlineThickness, out EffectiveStyle<double> idleUnderline)
                ? idleUnderline.Value : FrameworkStyleDefaults.LinkLabelIdleUnderlineThicknessPixels,
            TryGetEffectiveStyle(StyleProperties.LinkLabelPressedUnderlineThickness, out EffectiveStyle<double> pressedUnderline)
                ? pressedUnderline.Value : FrameworkStyleDefaults.LinkLabelPressedUnderlineThicknessPixels,
            FrameworkStyleDefaults.FocusMarkColorFor(this),
            TryGetEffectiveStyle(StyleProperties.LinkFocusInset, out EffectiveStyle<double> focusInset) ? focusInset.Value : FrameworkStyleDefaults.LinkFocusInsetValue,
            TryGetEffectiveStyle(StyleProperties.LinkFocusEdge, out EffectiveStyle<double> focusEdge) ? focusEdge.Value : FrameworkStyleDefaults.LinkFocusEdgeValue,
            spacing, _icon?.Capture(foreground), textOffset, iconSlotHeight);
    }

    private (double Size, double TextOffset) GetIconLayout()
    {
        if (_icon is null)
            return default;

        double size = TryGetEffectiveStyle(StyleProperties.IconSlotHeight, out EffectiveStyle<double> height)
            ? height.Value : FrameworkStyleDefaults.IconSlotHeightValue;
        double slot = TryGetEffectiveStyle(StyleProperties.IconSlotWidth, out EffectiveStyle<double> width)
            ? width.Value : FrameworkStyleDefaults.IconSlotWidthValue;
        return (size, Text.Length == 0 ? size : Math.Max(size, slot));
    }

    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (Tag != "a" || key != EditorKey.Enter || repeat || shift || control || alt || super || shortcut)
            return false;
        if (root.HasInputOwner || !root.IsFocusedControlForOwner(this)) return false;

        DispatchClick();
        return true;
    }

    internal void DispatchClick() => OnClick(EventArgs.Empty);

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        EndCurrentInputPress();
        SetInputPressAppearance(false);
    }

    internal override void OnDetaching()
    {
        EndCurrentInputPress();
        SetInputPressAppearance(false);
    }

    internal override void ReleaseOwnedResources()
    {
        _click = null;
        _icon = null;
        ResetInputPressStateForDisposal();
    }

    internal static bool IsValidText(string? text)
    {
        if (text is null) return false;
        try { ValidateText(text); return true; }
        catch (ArgumentException) { return false; }
    }

    private static void ValidateText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (char.IsControl(value) || value is '\u2028' or '\u2029')
                throw new ArgumentException("LinkLabel text must be a single line without control characters.", nameof(text));
            if (char.IsHighSurrogate(value))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[++i]))
                    throw new ArgumentException("LinkLabel text must contain well-formed UTF-16.", nameof(text));
            }
            else if (char.IsLowSurrogate(value))
                throw new ArgumentException("LinkLabel text must contain well-formed UTF-16.", nameof(text));
        }
    }
}
