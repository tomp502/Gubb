using Gubb.Assets;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A whole-star rating control with a committed integer value.</summary>
/// <remarks>Hover previews a value. Pointer release or keyboard input commits it; the control has one focus stop.</remarks>
public class Rating : CustomControl
{
    private EventHandler<RatingValueChangedEventArgs>? _valueChanged;
    internal event EventHandler<RatingValueChangedEventArgs>? OwnerValueChanged;
    private int _value;
    private int _maximum = 5;
    private int? _previewValue;
    private double _hoverX = double.NaN;

    internal override string TestingControlKind => "Rating";

    /// <summary>Creates an unrated control with a maximum of five stars.</summary>
    public Rating() => AddClass("gubb-rating");

    /// <summary>Gets or sets the committed score, from zero through <see cref="Maximum"/>.</summary>
    public int Value
    {
        get { VerifyOwnerThread(); return _value; }
        set => SetValue(value);
    }

    /// <summary>Gets or sets the positive number of selectable stars.</summary>
    public int Maximum
    {
        get { VerifyOwnerThread(); return _maximum; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "Maximum must be positive.");
            if (_maximum == value) return;
            _maximum = value;
            _previewValue = null;
            _hoverX = double.NaN;
            int clamped = Math.Min(_value, value);
            bool valueChanged = clamped != _value;
            _value = clamped;
            NotifyChanged(UiChangeKind.Layout);
            if (valueChanged) PublishValueChanged(clamped);
        }
    }

    /// <summary>Occurs after the committed value changes.</summary>
    public event EventHandler<RatingValueChangedEventArgs>? ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        const double slot = 24;
        const double gap = 4;
        double preferred = _maximum * slot + (_maximum - 1) * gap;
        return new ContentMeasurement(0, preferred, slot);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        CapturedIcon? filled = Capture(StyleProperties.RatingFilledImage, foreground);
        CapturedIcon? empty = Capture(StyleProperties.RatingEmptyImage, foreground);
        double slot = TryGetEffectiveStyle(StyleProperties.RatingStarSize, out EffectiveStyle<double> size) ? size.Value : 24;
        double gap = TryGetEffectiveStyle(StyleProperties.RatingStarGap, out EffectiveStyle<double> spacing) ? spacing.Value : 4;
        return new RatingDrawing(_previewValue ?? _value, _maximum, slot, gap, foreground, filled, empty);

        CapturedIcon? Capture(StyleProperty<CssArtworkImage?> property, RgbColor ink) =>
            TryGetEffectiveStyle(property, out EffectiveStyle<CssArtworkImage?> artwork) && artwork.Value is { } image
                ? image.Capture(ink) : null;
    }

    internal void UpdateHoverPosition(double localX, double contentWidth)
    {
        VerifyOwnerThread();
        _hoverX = localX;
        SetPreview(StarAt(localX, contentWidth));
    }

    internal void ClearHoverPreview()
    {
        VerifyOwnerThread();
        _hoverX = double.NaN;
        SetPreview(null);
    }

    protected override void OnActivated()
    {
        int selected = _previewValue ?? (_value == 0 ? 1 : _value);
        SetValue(selected);
        base.OnActivated();
    }

    internal override bool HandleFocusedRangeKey(ControlCoordinator root, RangeControlKey key, bool isRepeat,
        bool shift, bool control, bool alt, bool super)
    {
        if (!ReferenceEquals(root.FocusedControlForOwner, this) || shift || control || alt || super) return false;
        int next = key switch
        {
            RangeControlKey.Left or RangeControlKey.Down => Math.Max(0, _value - 1),
            RangeControlKey.Right or RangeControlKey.Up => Math.Min(_maximum, _value + 1),
            RangeControlKey.Home => 0,
            RangeControlKey.End => _maximum,
            _ => _value
        };
        if (key is not (RangeControlKey.Left or RangeControlKey.Down or RangeControlKey.Right or RangeControlKey.Up or RangeControlKey.Home or RangeControlKey.End)) return false;
        SetValue(next);
        return true;
    }

    private int StarAt(double x, double contentWidth)
    {
        if (!double.IsFinite(x) || x < 0 || !double.IsFinite(contentWidth) || contentWidth <= 0) return _value;
        double gap = TryGetEffectiveStyle(StyleProperties.RatingStarGap, out EffectiveStyle<double> spacing) ? spacing.Value : 4;
        double slot = TryGetEffectiveStyle(StyleProperties.RatingStarSize, out EffectiveStyle<double> size) ? size.Value : 24;
        double strip = _maximum * slot + (_maximum - 1) * gap;
        if (x >= strip) return _value;
        int index = (int)(x / (slot + gap));
        double within = x - index * (slot + gap);
        if (index >= _maximum) return _value;
        if (within > slot) index++;
        return Math.Clamp(index + 1, 1, _maximum);
    }

    private void SetValue(int value)
    {
        VerifyOwnerThread();
        int next = Math.Clamp(value, 0, _maximum);
        if (_value == next) return;
        _value = next;
        SetPreview(null);
        NotifyChanged(UiChangeKind.Paint);
        PublishValueChanged(next);
    }

    private void SetPreview(int? value)
    {
        if (value == _previewValue) return;
        int before = _previewValue ?? _value;
        _previewValue = value;
        if (before != (_previewValue ?? _value)) NotifyChanged(UiChangeKind.Paint);
    }

    private void PublishValueChanged(int value)
    {
        var args = new RatingValueChangedEventArgs(value);
        OwnerValueChanged?.Invoke(this, args);
        if (IsDisposed) return;
        DispatchEvent(args, OnValueChanged, () => _valueChanged?.Invoke(this, args));
    }

    /// <summary>Raises <see cref="ValueChanged"/> after the new value has been published.</summary>
    protected virtual void OnValueChanged(RatingValueChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _valueChanged?.Invoke(this, args);
    }

    internal override void ReleaseOwnedResources()
    {
        OwnerValueChanged = null;
        _valueChanged = null;
        base.ReleaseOwnedResources();
    }
}

/// <summary>Captures a Rating value-change notification.</summary>
/// <param name="value">The committed rating.</param>
public sealed class RatingValueChangedEventArgs(int value) : EventArgs
{
    /// <summary>Gets the committed rating.</summary>
    public int Value { get; } = value;
}
