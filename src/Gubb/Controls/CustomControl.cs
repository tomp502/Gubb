using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public readonly record struct CustomContentMeasurement(double MinContentWidth, double PreferredContentWidth, double Height);

public sealed class CustomControlMeasureInput
{
    internal CustomControlMeasureInput(double availableWidth, CustomControlStyleSnapshot styles) =>
        (AvailableWidth, Styles) = (availableWidth, styles);

    public double AvailableWidth { get; }
    public CustomControlStyleSnapshot Styles { get; }
}

public sealed class CustomControlPaintInput
{
    internal CustomControlPaintInput(LogicalBounds contentBounds, bool isHovered, bool isPressed, bool isFocused,
        bool isEnabled, CustomControlStyleSnapshot styles) =>
        (ContentBounds, IsHovered, IsPressed, IsFocused, IsEnabled, Styles) =
        (contentBounds, isHovered, isPressed, isFocused, isEnabled, styles);

    public LogicalBounds ContentBounds { get; }
    public bool IsHovered { get; }
    public bool IsPressed { get; }
    public bool IsFocused { get; }
    public bool IsEnabled { get; }
    public CustomControlStyleSnapshot Styles { get; }
}

public sealed class CustomControlStyleSnapshot
{
    internal CustomControlStyleSnapshot(string? fontFamily, double fontSize, FontWeight fontWeight,
        RgbColor color, RgbaColor? backgroundColor, double borderRadius,
        LayoutLength width, LayoutLength height, LayoutLength minWidth, LayoutLength maxWidth,
        LayoutLength minHeight, LayoutLength maxHeight, double paddingLeft, double paddingRight,
        double paddingTop, double paddingBottom, LayoutLength borderTopWidth, LayoutLength borderRightWidth,
        LayoutLength borderBottomWidth, LayoutLength borderLeftWidth, RgbColor? borderTopColor,
        RgbColor? borderRightColor, RgbColor? borderBottomColor, RgbColor? borderLeftColor)
    {
        FontFamily = fontFamily;
        FontSize = fontSize;
        FontWeight = fontWeight;
        Color = color;
        BackgroundColor = backgroundColor;
        BorderRadius = borderRadius;
        Width = width;
        Height = height;
        MinWidth = minWidth;
        MaxWidth = maxWidth;
        MinHeight = minHeight;
        MaxHeight = maxHeight;
        PaddingLeft = paddingLeft;
        PaddingRight = paddingRight;
        PaddingTop = paddingTop;
        PaddingBottom = paddingBottom;
        BorderTopWidth = borderTopWidth;
        BorderRightWidth = borderRightWidth;
        BorderBottomWidth = borderBottomWidth;
        BorderLeftWidth = borderLeftWidth;
        BorderTopColor = borderTopColor;
        BorderRightColor = borderRightColor;
        BorderBottomColor = borderBottomColor;
        BorderLeftColor = borderLeftColor;
    }

    public string? FontFamily { get; }
    public double FontSize { get; }
    public FontWeight FontWeight { get; }
    public RgbColor Color { get; }
    public RgbaColor? BackgroundColor { get; }
    public double BorderRadius { get; }
    public LayoutLength Width { get; }
    public LayoutLength Height { get; }
    public LayoutLength MinWidth { get; }
    public LayoutLength MaxWidth { get; }
    public LayoutLength MinHeight { get; }
    public LayoutLength MaxHeight { get; }
    public double PaddingLeft { get; }
    public double PaddingRight { get; }
    public double PaddingTop { get; }
    public double PaddingBottom { get; }
    public LayoutLength BorderTopWidth { get; }
    public LayoutLength BorderRightWidth { get; }
    public LayoutLength BorderBottomWidth { get; }
    public LayoutLength BorderLeftWidth { get; }
    public RgbColor? BorderTopColor { get; }
    public RgbColor? BorderRightColor { get; }
    public RgbColor? BorderBottomColor { get; }
    public RgbColor? BorderLeftColor { get; }
}

public sealed class CustomDrawingBuilder
{
    private readonly int _ownerThreadId;
    private List<CustomDrawingCommand>? _commands = [];

    internal CustomDrawingBuilder(int ownerThreadId) => _ownerThreadId = ownerThreadId;

    public void FillRectangle(LogicalBounds bounds, RgbColor colour) => Add(new CustomFillRectangle(bounds, new RgbaColor(colour.R, colour.G, colour.B, 255)));

    public void FillRectangle(LogicalBounds bounds, RgbaColor colour) => Add(new CustomFillRectangle(bounds, colour));

    public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
        RgbColor? borderColour, RgbColor? bottomBorderColour)
    {
        VerifyOpen();
        if (!double.IsFinite(radius) || radius < 0 || !double.IsFinite(borderWidth) || borderWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(radius), "Rounded-box radius and border width must be finite and non-negative.");
        _commands!.Add(new CustomRoundedBox(bounds, radius, background, borderWidth, borderColour, bottomBorderColour));
    }

    internal IReadOnlyList<CustomDrawingCommand> Freeze()
    {
        VerifyOpen();
        CustomDrawingCommand[] frozen = _commands!.ToArray();
        _commands = null;
        return Array.AsReadOnly(frozen);
    }

    internal void Seal() => _commands = null;

    private void Add(CustomDrawingCommand command)
    {
        VerifyOpen();
        _commands!.Add(command);
    }

    private void VerifyOpen()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
            throw new InvalidOperationException("Custom drawing commands must be recorded on the owning UI thread.");
        if (_commands is null) throw new InvalidOperationException("The custom drawing capture has ended.");
    }
}

internal abstract record CustomDrawingCommand;
internal sealed record CustomFillRectangle(LogicalBounds Bounds, RgbaColor Colour) : CustomDrawingCommand;
internal sealed record CustomRoundedBox(LogicalBounds Bounds, double Radius, RgbaColor? Background,
    double BorderWidth, RgbColor? BorderColour, RgbColor? BottomBorderColour) : CustomDrawingCommand;

public abstract class CustomControl : Control, IActivationControl
{
    private EventHandler? _activated;
    private bool _isPressed;
    private long _inputEligibilityRevision;
    private long _customInvalidationRevision;

    protected CustomControl() { }

    public event EventHandler? Activated
    {
        add { VerifyOwnerThread(); _activated += value; }
        remove { VerifyOwnerThread(); _activated -= value; }
    }

    public bool IsPressed { get { VerifyOwnerThread(); return _isPressed; } }

    public void InvalidatePaint()
    {
        VerifyOwnerThread();
        unchecked { _customInvalidationRevision++; }
        NotifyChanged(UiChangeKind.Paint);
    }

    public void InvalidateMeasure()
    {
        VerifyOwnerThread();
        unchecked { _customInvalidationRevision++; }
        NotifyChanged(UiChangeKind.Layout);
    }

    protected void VerifyOwnerThreadAccess() => VerifyOwnerThread();

    protected abstract CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input);

    protected abstract void CaptureContent(CustomControlPaintInput input, CustomDrawingBuilder drawing);

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        VerifyLeaf();
        var input = new CustomControlMeasureInput(availableWidth, CaptureStyles());
        long attachment = AttachmentVersion, parentLinkRevision = ParentLinkRevision, mutation = _customInvalidationRevision;
        UiElement? parent = Parent;
        CustomContentMeasurement result = MeasureIntrinsicContent(input);
        VerifyCallbackCurrent(attachment, parentLinkRevision, mutation, parent);
        VerifyLeaf();
        if (!double.IsFinite(result.MinContentWidth) || !double.IsFinite(result.PreferredContentWidth) ||
            !double.IsFinite(result.Height) || result.MinContentWidth < 0 ||
            result.PreferredContentWidth < result.MinContentWidth || result.Height < 0)
            throw new InvalidOperationException("Custom intrinsic measurement must return finite, non-negative, ordered dimensions.");
        return new ContentMeasurement(result.MinContentWidth, result.PreferredContentWidth, result.Height);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        VerifyLeaf();
        var builder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        long attachment = AttachmentVersion, parentLinkRevision = ParentLinkRevision, mutation = _customInvalidationRevision;
        UiElement? parent = Parent;
        try
        {
            CaptureContent(new CustomControlPaintInput(context.ContentBounds, IsHovered, _isPressed, context.HasFocus,
                ControlEnabledState.IsEnabled(this), CaptureStyles()), builder);
            VerifyCallbackCurrent(attachment, parentLinkRevision, mutation, parent);
            VerifyLeaf();
            return new CustomControlDrawing(builder.Freeze());
        }
        finally { builder.Seal(); }
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        unchecked { _inputEligibilityRevision++; }
        if (!current) SetActivationPressed(false);
        base.OnEnabledChanged(previous, current);
    }

    internal override void OnDetaching()
    {
        unchecked { _inputEligibilityRevision++; }
        SetActivationPressed(false);
        base.OnDetaching();
    }

    protected override void DisposeCore()
    {
        _activated = null;
        _isPressed = false;
        unchecked { _inputEligibilityRevision++; }
        base.DisposeCore();
    }

    bool IActivationControl.IsPressed => IsPressed;
    long IActivationControl.InputEligibilityRevision => _inputEligibilityRevision;
    void IActivationControl.SetPressed(bool pressed) => SetActivationPressed(pressed);
    void IActivationControl.DispatchActivation() => _activated?.Invoke(this, EventArgs.Empty);

    private void SetActivationPressed(bool pressed)
    {
        VerifyOwnerThread();
        if (_isPressed == pressed) return;
        _isPressed = pressed;
        NotifyChanged(UiChangeKind.State);
    }

    private CustomControlStyleSnapshot CaptureStyles() => new(
        TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
        TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> size) ? size.Value : 16,
        TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal,
        TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour) ? colour.Value : new RgbColor(0, 0, 0),
        TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) ? background.Value : null,
        TryGetEffective(StyleProperties.BorderRadius, out EffectiveStyle<double> radius) ? radius.Value : 0,
        Get(LayoutProperties.Width), Get(LayoutProperties.Height), Get(LayoutProperties.MinWidth), Get(LayoutProperties.MaxWidth),
        Get(LayoutProperties.MinHeight), Get(LayoutProperties.MaxHeight), Get(LayoutProperties.PaddingLeft),
        Get(LayoutProperties.PaddingRight), Get(LayoutProperties.PaddingTop), Get(LayoutProperties.PaddingBottom),
        Get(LayoutProperties.BorderTopWidth), Get(LayoutProperties.BorderRightWidth), Get(LayoutProperties.BorderBottomWidth),
        Get(LayoutProperties.BorderLeftWidth), Get(LayoutProperties.BorderTopColor), Get(LayoutProperties.BorderRightColor),
        Get(LayoutProperties.BorderBottomColor), Get(LayoutProperties.BorderLeftColor));

    private T Get<T>(StyleProperty<T> property) => TryGetEffective(property, out EffectiveStyle<T> style) ? style.Value : property.InitialValue;

    private void VerifyCallbackCurrent(long attachment, long parentLinkRevision, long mutation, UiElement? parent)
    {
        if (IsDisposed || AttachmentVersion != attachment || ParentLinkRevision != parentLinkRevision ||
            _customInvalidationRevision != mutation || !ReferenceEquals(Parent, parent))
            throw new InvalidOperationException("The custom control changed during a measure or drawing callback; retry the operation.");
    }

    private void VerifyLeaf()
    {
        if (InternalChildren.Count != 0)
            throw new NotSupportedException("CustomControl is a leaf; use the compiled component path for composites.");
    }
}

internal interface IActivationControl
{
    bool IsPressed { get; }
    long InputEligibilityRevision { get; }
    void SetPressed(bool pressed);
    void DispatchActivation();
}
