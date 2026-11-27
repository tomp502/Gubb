using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A horizontal integer value control with configurable bounds.</summary>
public sealed class Slider : Control
{
    internal const double ThumbSize = 16;
    private EventHandler<SliderValueChangedEventArgs>? _valueChanged;
    private int _value = 50;
    private int _minimum;
    private int _maximum = 100;
    private int _smallChange = 1;
    private int _largeChange = 10;
    private long _inputRevision;
    private long _valuePublicationRevision;

    public Slider() => AddClass("gubb-slider");

    public int Value
    {
        get { VerifyOwnerThread(); return _value; }
        set
        {
            VerifyOwnerThread();
            SetValue(value, expectedRevision: null, out _);
        }
    }

    public int Minimum { get { VerifyOwnerThread(); return _minimum; } }
    public int Maximum { get { VerifyOwnerThread(); return _maximum; } }

    public int SmallChange
    {
        get { VerifyOwnerThread(); return _smallChange; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "The step must be positive.");
            if (_smallChange == value) return;
            _smallChange = value;
            _inputRevision = unchecked(_inputRevision + 1);
        }
    }

    public int LargeChange
    {
        get { VerifyOwnerThread(); return _largeChange; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "The step must be positive.");
            if (_largeChange == value) return;
            _largeChange = value;
            _inputRevision = unchecked(_inputRevision + 1);
        }
    }

    public void SetRange(int minimum, int maximum)
    {
        VerifyOwnerThread();
        if (minimum > maximum) throw new ArgumentOutOfRangeException(nameof(minimum), "Minimum must not exceed maximum.");
        if (_minimum == minimum && _maximum == maximum) return;
        _minimum = minimum;
        _maximum = maximum;
        _inputRevision = unchecked(_inputRevision + 1);
        int clamped = Math.Clamp(_value, minimum, maximum);
        bool valueChanged = clamped != _value;
        _value = clamped;
        long publicationRevision = valueChanged ? unchecked(++_valuePublicationRevision) : _valuePublicationRevision;
        NotifyChanged(UiChangeKind.Paint);
        if (valueChanged) PublishValueChanged(clamped, publicationRevision);
    }

    public event EventHandler<SliderValueChangedEventArgs>? ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbColor track = TryGetEffective(StyleProperties.SliderTrackColor, out EffectiveStyle<RgbColor> trackColour)
            ? trackColour.Value : StyleProperties.SliderTrackColor.InitialValue;
        RgbColor focusOutline = TryGetEffective(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> focusColour)
            ? focusColour.Value : StyleProperties.SliderFocusOutlineColor.InitialValue;
        bool focused = context.HasFocus;
        return new SliderDrawing(_value, _minimum, _maximum, foreground, track, focusOutline, focused,
            context.CompiledFace, context.SliderTrackTopEdgeColor, context.SliderTrackBottomEdgeColor);
    }

    internal long InputRevision { get { VerifyOwnerThread(); return _inputRevision; } }
    internal long ValuePublicationRevision { get { VerifyOwnerThread(); return _valuePublicationRevision; } }
    internal bool SetValueFromInput(int value, long expectedRevision, out long resultingRevision)
    {
        VerifyOwnerThread();
        return SetValue(value, expectedRevision, out resultingRevision);
    }

    private bool SetValue(int value, long? expectedRevision, out long resultingRevision)
    {
        resultingRevision = _inputRevision;
        if (expectedRevision is { } expected && _inputRevision != expected) return false;
        int clamped = Math.Clamp(value, _minimum, _maximum);
        if (_value == clamped) return true;
        _value = clamped;
        _inputRevision = unchecked(_inputRevision + 1);
        resultingRevision = _inputRevision;
        long publicationRevision = unchecked(++_valuePublicationRevision);
        NotifyChanged(UiChangeKind.Paint);
        PublishValueChanged(clamped, publicationRevision);
        return _inputRevision == resultingRevision;
    }

    private void PublishValueChanged(int value, long publicationRevision)
    {
        EventHandler<SliderValueChangedEventArgs>? handlers = _valueChanged;
        if (handlers is null) return;
        var args = new SliderValueChangedEventArgs(value);
        foreach (EventHandler<SliderValueChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (IsDisposed || _valuePublicationRevision != publicationRevision) return;
            handler(this, args);
        }
    }

    internal int ValueFromPoint(double x, LogicalBounds bounds)
    {
        if (_minimum == _maximum) return _minimum;
        double travel = bounds.Width - ThumbSize;
        if (!double.IsFinite(x) || !double.IsFinite(travel) || travel <= 0 || bounds.Height <= 0) return Value;
        double normalized = Math.Clamp((x - bounds.X - ThumbSize / 2) / travel, 0, 1);
        long span = (long)_maximum - _minimum;
        long offset = (long)Math.Round(normalized * span, MidpointRounding.AwayFromZero);
        if (normalized <= 0) return _minimum;
        if (normalized >= 1) return _maximum;
        return (int)((long)_minimum + offset);
    }

    protected override void DisposeCore() => _valueChanged = null;
}

public sealed class SliderValueChangedEventArgs(int value) : EventArgs
{
    public int Value { get; } = value;
}
