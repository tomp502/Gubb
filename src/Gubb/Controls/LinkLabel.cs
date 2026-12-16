using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A single-line, application-wired text action.</summary>
/// <remarks>Activation raises <see cref="Click"/>; the control does not navigate to a URL or launch a process.</remarks>
public class LinkLabel : Control, IActivationControl
{
    internal override string TestingControlKind => "LinkLabel";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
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
    internal override UiChangeKind ChildContentChangeKind => UiChangeKind.LabelContent;

    private readonly UiText _text;
    private EventHandler? _click;
    private long _inputEligibilityRevision;
    private long _inputPressEligibilityRevision;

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
    internal long InputEligibilityRevision { get { VerifyOwnerThread(); return _inputEligibilityRevision; } }

    internal override UiElement? ResolvePressTarget() => this;
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool ContinuePointerPressAfterFocus(bool focusRequestSucceeded) => focusRequestSucceeded;
    internal override bool CanContinueInputPress(Control? proposedFocusTarget) => ReferenceEquals(proposedFocusTarget, this);
    internal override bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) =>
        HasInputPressIdentity(identity) && _inputPressEligibilityRevision == _inputEligibilityRevision && expected == current;
    internal override bool CanActivateInputPress(long identity, bool hasKeyboardFocus) =>
        HasInputPressIdentity(identity) && _inputPressEligibilityRevision == _inputEligibilityRevision && hasKeyboardFocus;

    internal override bool TryBeginInputPressOwnerState(long identity)
    {
        _inputPressEligibilityRevision = _inputEligibilityRevision;
        return true;
    }

    internal override bool CanUpdateInputPress(long identity) =>
        _inputPressEligibilityRevision == _inputEligibilityRevision;
    internal override bool CanCompleteInputPress(long identity) =>
        _inputPressEligibilityRevision == _inputEligibilityRevision;
    internal override bool ActivateInputPress(long identity)
    {
        DispatchClick();
        return true;
    }

    internal UiText? OriginalTextChildForCompiledLoading() =>
        !IsDisposed && OwnerThreadId is null && Parent is null && Id is null && Classes.Count == 1 && HasClass("gubb-link") && Tag == "linklabel" &&
        IsEnabled && IsTabStop && !ForceDrawWhenOffscreen && !IsPressed && _inputEligibilityRevision == 0 &&
        HasPristineInputPressState && _inputPressEligibilityRevision == 0 &&
        !IsHovered && !IsActive && !IsFocused && _click is null &&
        !_text.IsDisposed && _text.Text.Length == 0 && _text.OwnerThreadId is null && ReferenceEquals(_text.Parent, this) &&
        _text.InternalChildren.Count == 0 && InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _text)
            ? _text : null;

    internal bool CompiledTextAndOriginalChildMatch(UiText originalText, string expectedText) =>
        !IsDisposed && OwnerThreadId is null && ReferenceEquals(_text, originalText) &&
        InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], originalText) &&
        !originalText.IsDisposed && originalText.OwnerThreadId is null && ReferenceEquals(originalText.Parent, this) && originalText.InternalChildren.Count == 0 &&
        originalText.Text == expectedText;

    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode == WhiteSpaceMode.Normal;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextContentMeasurer measure = context.MeasureText
            ?? throw new NotSupportedException("LinkLabel intrinsic sizing requires a text measurement provider.");
        TextContentMetrics metrics = measure(Text.Length == 0 ? "0" : Text,
            TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            fontSize, wrap: false, TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> measuredWeight) ? measuredWeight.Value : FontWeight.Normal);
        double width = Text.Length == 0 ? 0 : metrics.MaxContentWidth;
        return new ContentMeasurement(width, width, metrics.LineHeight);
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
        RgbColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> color)
            ? color.Value : GetUnresolvedFrameworkForeground();
        double fontSize = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkFontSizeDeclaration.Value.Value;
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground)
            ? effectiveBackground.Value : null;
        return new LinkLabelDrawing(Text, foreground, fontSize,
            context.SeparateBlockDecoration ? null : background,
            TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            IsInputPressPressed, context.HasFocus,
            TryGetEffectiveStyle(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> alignment) ? alignment.Value : TextAlignment.Left,
            TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal,
            TryGetEffectiveStyle(StyleProperties.LinkLabelIdleUnderlineThickness, out EffectiveStyle<double> idleUnderline)
                ? idleUnderline.Value : FrameworkStyleDefaults.LinkLabelIdleUnderlineThicknessPixels,
            TryGetEffectiveStyle(StyleProperties.LinkLabelPressedUnderlineThickness, out EffectiveStyle<double> pressedUnderline)
                ? pressedUnderline.Value : FrameworkStyleDefaults.LinkLabelPressedUnderlineThicknessPixels,
            FrameworkStyleDefaults.FocusMarkColorFor(this),
            TryGetEffectiveStyle(StyleProperties.LinkFocusInset, out EffectiveStyle<double> focusInset) ? focusInset.Value : FrameworkStyleDefaults.LinkFocusInsetValue,
            TryGetEffectiveStyle(StyleProperties.LinkFocusEdge, out EffectiveStyle<double> focusEdge) ? focusEdge.Value : FrameworkStyleDefaults.LinkFocusEdgeValue);
    }

    internal void SetPressed(bool pressed)
    {
        VerifyOwnerThread();
        SetInputPressAppearance(pressed);
    }

    internal void DispatchClick() => OnClick(EventArgs.Empty);

    bool IActivationControl.IsPressed => IsPressed;
    long IActivationControl.InputEligibilityRevision => InputEligibilityRevision;
    void IActivationControl.SetPressed(bool pressed) => SetPressed(pressed);
    void IActivationControl.DispatchActivation() => DispatchClick();

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        unchecked { _inputEligibilityRevision++; }
        EndCurrentInputPress();
        SetPressed(false);
    }

    internal override void OnDetaching()
    {
        unchecked { _inputEligibilityRevision++; }
        EndCurrentInputPress();
        SetPressed(false);
    }

    internal override void ReleaseOwnedResources()
    {
        _click = null;
        unchecked { _inputEligibilityRevision++; }
        ResetInputPressStateForDisposal();
        _inputPressEligibilityRevision = 0;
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
