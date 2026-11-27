using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn binary option control.</summary>
public sealed class CheckBox : Control
{
    private EventHandler<CheckBoxCheckedChangedEventArgs>? _checkedChanged;
    private bool _isChecked;
    private long _checkedRevision;
    private bool _isPressed;

    public CheckBox()
    {
        Tag = "input";
        AddClass("gubb-choice");
    }

    public bool IsChecked
    {
        get { VerifyOwnerThread(); return _isChecked; }
        set
        {
            VerifyOwnerThread();
            if (_isChecked == value) return;
            _isChecked = value;
            _checkedRevision++;
            bool published = value;
            NotifyChanged(UiChangeKind.State);
            _checkedChanged?.Invoke(this, new CheckBoxCheckedChangedEventArgs(published));
        }
    }

    public event EventHandler<CheckBoxCheckedChangedEventArgs>? CheckedChanged
    {
        add { VerifyOwnerThread(); _checkedChanged += value; }
        remove { VerifyOwnerThread(); _checkedChanged -= value; }
    }

    internal long CheckedRevision => _checkedRevision;
    internal bool IsPressed { get { VerifyOwnerThread(); return _isPressed; } }

    internal void SetPressed(bool pressed)
    {
        VerifyOwnerThread();
        if (_isPressed == pressed) return;
        _isPressed = pressed;
        NotifyChanged(UiChangeKind.State);
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        return new ContentMeasurement(20, 20, 20);
    }

    internal override void ValidateLayoutContent()
    {
        VerifyOwnerThread();
        if (InternalChildren.Count != 0) throw new NotSupportedException("CheckBox controls cannot contain child content.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbColor focusOutline = TryGetEffective(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> outline) &&
            outline.Source.Origin != StyleOrigin.Initial ? outline.Value : new(208, 208, 208);
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill)
            ? fill.Value : FrameworkStyleDefaults.BackgroundFor(this);
        return new CheckBoxDrawing(_isChecked, _isPressed, context.HasFocus, foreground, focusOutline, background,
            context.ChoiceArtwork);
    }

    internal void ToggleFromInput() => IsChecked = !IsChecked;

    internal override void OnDetaching() => SetPressed(false);

    protected override void DisposeCore()
    {
        _isPressed = false;
        _checkedChanged = null;
    }
}

public sealed class CheckBoxCheckedChangedEventArgs(bool isChecked) : EventArgs
{
    public bool IsChecked { get; } = isChecked;
}
