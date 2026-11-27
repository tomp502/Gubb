using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn button that retains a binary checked state.</summary>
public sealed class ToggleButton : Control
{
    private EventHandler<ToggleButtonCheckedChangedEventArgs>? _checkedChanged;
    private bool _isChecked;
    private bool _isPressed;

    public ToggleButton(string caption = "Toggle")
    {
        ArgumentNullException.ThrowIfNull(caption);
        Tag = "button";
        SetPlainTextContent(caption);
    }

    public string Caption
    {
        get => GetPlainTextContent();
        set { VerifyOwnerThread(); SetPlainTextContent(value); }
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
            _checkedChanged?.Invoke(this, new ToggleButtonCheckedChangedEventArgs(snapshot));
        }
    }

    /// <summary>Raised after a changed checked value is published; event arguments snapshot that value.</summary>
    public event EventHandler<ToggleButtonCheckedChangedEventArgs>? CheckedChanged
    {
        add { VerifyOwnerThread(); _checkedChanged += value; }
        remove { VerifyOwnerThread(); _checkedChanged -= value; }
    }

    internal bool IsPressed { get { VerifyOwnerThread(); return _isPressed; } }

    internal void SetPressed(bool pressed)
    {
        VerifyOwnerThread();
        if (_isPressed == pressed) return;
        _isPressed = pressed;
        NotifyChanged(UiChangeKind.State);
    }

    internal void ToggleFromInput() => IsChecked = !IsChecked;

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        string caption = GetPlainTextContent();
        int newline = caption.IndexOfAny(['\r', '\n']);
        if (newline >= 0) caption = caption[..newline];
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        TextContentMeasurer measure = context.MeasureText
            ?? throw new NotSupportedException("ToggleButton intrinsic sizing requires a text measurement provider.");
        TextContentMetrics metrics = measure(caption.Length == 0 ? "0" : caption,
            TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            fontSize, wrap: false, TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> measuredWeight) ? measuredWeight.Value : FontWeight.Normal);
        double width = caption.Length == 0 ? 0 : metrics.MaxContentWidth;
        return new ContentMeasurement(width, width, metrics.LineHeight);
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
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        double fontSize = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> font)
            ? font.Value : FrameworkStyleDefaults.FontSizeFor(this);
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill)
            ? fill.Value : FrameworkStyleDefaults.BackgroundFor(this);
        string? family = TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> effectiveFamily) ? effectiveFamily.Value : null;
        TextAlignment alignment = TryGetEffective(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> effectiveAlignment)
            ? effectiveAlignment.Value : TextAlignment.Left;
        return new ToggleButtonDrawing(Caption, foreground, fontSize, context.SeparateBlockDecoration ? null : background, family, alignment,
            _isChecked, _isPressed, context.HasFocus,
            TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> drawingWeight) ? drawingWeight.Value : FontWeight.Normal,
            new RgbColor((byte)(foreground.R / 5), (byte)(foreground.G / 5), (byte)(foreground.B / 5)), FrameworkStyleDefaults.FocusMarkColorFor(this),
            FrameworkStyleDefaults.ToggleCheckedDarkMarkInkValue, FrameworkStyleDefaults.ToggleCheckedLightMarkInkValue,
            FrameworkStyleDefaults.ToggleCheckedMarkHeightPixels);
    }

    internal override void OnDetaching() => SetPressed(false);

    protected override void DisposeCore()
    {
        _isPressed = false;
        _checkedChanged = null;
    }
}

public sealed class ToggleButtonCheckedChangedEventArgs(bool isChecked) : EventArgs
{
    public bool IsChecked { get; } = isChecked;
}
