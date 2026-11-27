using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A single-line, application-wired text action.</summary>
public sealed class LinkLabel : Control, IActivationControl
{
    private readonly UiText _text;
    private EventHandler? _click;
    private bool _isPressed;
    private long _inputEligibilityRevision;

    public LinkLabel(string text = "")
    {
        ValidateText(text);
        Tag = "linklabel";
        AddClass("gubb-link");
        _text = new UiText(text);
        Add(_text);
    }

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

    public event EventHandler? Click
    {
        add { VerifyOwnerThread(); _click += value; }
        remove { VerifyOwnerThread(); _click -= value; }
    }

    internal bool IsPressed { get { VerifyOwnerThread(); return _isPressed; } }
    internal long InputEligibilityRevision { get { VerifyOwnerThread(); return _inputEligibilityRevision; } }

    internal UiText? OriginalTextChildForCompiledLoading() =>
        !IsDisposed && OwnerThreadId is null && Parent is null && Id is null && Classes.Count == 1 && HasClass("gubb-link") && Tag == "linklabel" &&
        IsEnabled && IsTabStop && !ForceDrawWhenOffscreen && !IsPressed && _inputEligibilityRevision == 0 && !IsHovered && !IsActive && !IsFocused && _click is null &&
        !_text.IsDisposed && _text.Text.Length == 0 && _text.OwnerThreadId is null && ReferenceEquals(_text.Parent, this) &&
        _text.InternalChildren.Count == 0 && InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _text)
            ? _text : null;

    internal bool CompiledTextAndOriginalChildMatch(UiText originalText, string expectedText) =>
        !IsDisposed && OwnerThreadId is null && ReferenceEquals(_text, originalText) &&
        InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], originalText) &&
        !originalText.IsDisposed && originalText.OwnerThreadId is null && ReferenceEquals(originalText.Parent, this) && originalText.InternalChildren.Count == 0 &&
        originalText.Text == expectedText;

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        TextContentMeasurer measure = context.MeasureText
            ?? throw new NotSupportedException("LinkLabel intrinsic sizing requires a text measurement provider.");
        TextContentMetrics metrics = measure(Text.Length == 0 ? "0" : Text,
            TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            fontSize, wrap: false, TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> measuredWeight) ? measuredWeight.Value : FontWeight.Normal);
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
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> color)
            ? color.Value : FrameworkStyleDefaults.LinkLabelForegroundFor(this);
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        return new LinkLabelDrawing(Text, foreground, fontSize,
            TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) ? background.Value : null,
            TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            _isPressed, context.HasFocus,
            TryGetEffective(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> alignment) ? alignment.Value : TextAlignment.Left,
            TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal,
            FrameworkStyleDefaults.LinkLabelIdleUnderlineThicknessPixels, FrameworkStyleDefaults.LinkLabelPressedUnderlineThicknessPixels,
            FrameworkStyleDefaults.FocusMarkColorFor(this));
    }

    internal void SetPressed(bool pressed)
    {
        VerifyOwnerThread();
        if (_isPressed == pressed) return;
        _isPressed = pressed;
        NotifyChanged(UiChangeKind.State);
    }

    internal void DispatchClick() => _click?.Invoke(this, EventArgs.Empty);

    bool IActivationControl.IsPressed => IsPressed;
    long IActivationControl.InputEligibilityRevision => InputEligibilityRevision;
    void IActivationControl.SetPressed(bool pressed) => SetPressed(pressed);
    void IActivationControl.DispatchActivation() => DispatchClick();

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        unchecked { _inputEligibilityRevision++; }
        SetPressed(false);
    }

    internal override void OnDetaching()
    {
        unchecked { _inputEligibilityRevision++; }
        SetPressed(false);
    }

    protected override void DisposeCore()
    {
        _click = null;
        unchecked { _inputEligibilityRevision++; }
        _isPressed = false;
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
