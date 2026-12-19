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
    private int _value;
    private int _maximum = 5;
    private int? _previewValue;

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
            int clamped = Math.Min(_value, value);
            bool valueChanged = clamped != _value;
            _value = clamped;
            if (valueChanged) unchecked { ValuePublicationRevision++; }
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

    /// <inheritdoc />
    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return MeasureRatingContent();
    }

    private CustomContentMeasurement MeasureRatingContent()
    {
        (double slot, double gap) = GetStarMetrics();
        return new CustomContentMeasurement(0, _maximum * slot + (_maximum - 1) * gap, slot);
    }

    /// <inheritdoc />
    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(drawing);
        AppendStarImages(input.ContentBounds.Width, input.ContentBounds.Height, input.Styles.Color, drawing);
    }

    private void AppendStarImages(double width, double height, RgbColor foreground, CustomDrawingBuilder drawing)
    {
        (double slot, double gap) = GetStarMetrics();
        double step = slot + gap;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 ||
            !double.IsFinite(step) || step <= 0) return;

        CapturedIcon? filled = Capture(StyleProperties.RatingFilledImage);
        CapturedIcon? empty = Capture(StyleProperties.RatingEmptyImage);
        int visibleStars = (int)Math.Min(_maximum, Math.Ceiling(width / step));
        double sizeToDraw = Math.Min(slot, height);
        double y = (height - sizeToDraw) / 2;
        for (int index = 0; index < visibleStars; index++)
        {
            CapturedIcon? image = index < (_previewValue ?? _value) ? filled : empty;
            if (image is not { } icon) continue;
            drawing.DrawCapturedImage(icon, new LogicalBounds(index * step, y, sizeToDraw, sizeToDraw));
        }

        CapturedIcon? Capture(StyleProperty<CssArtworkImage?> property) =>
            TryGetEffectiveStyle(property, out EffectiveStyle<CssArtworkImage?> artwork) && artwork.Value is { } source
                ? source.Capture(foreground) : null;
    }

    private (double Slot, double Gap) GetStarMetrics()
    {
        double slot = TryGetEffectiveStyle(StyleProperties.RatingStarSize, out EffectiveStyle<double> size)
            ? size.Value : StyleProperties.RatingStarSize.InitialValue;
        double gap = TryGetEffectiveStyle(StyleProperties.RatingStarGap, out EffectiveStyle<double> spacing)
            ? spacing.Value : StyleProperties.RatingStarGap.InitialValue;
        return (slot, gap);
    }

    internal void UpdateHoverPosition(CustomControlPointerPosition position)
    {
        VerifyOwnerThread();
        SetPreview(IsInputEligible && position.X >= 0 && position.X < position.ContentWidth &&
            position.Y >= 0 && position.Y < position.ContentHeight
            ? StarAt(position.X, position.ContentWidth)
            : null);
    }

    internal void ClearHoverPreview()
    {
        VerifyOwnerThread();
        _previewValue = null;
    }

    /// <inheritdoc />
    protected internal override void ObserveResolvedPointerPosition(CustomControlPointerPosition position) =>
        UpdateHoverPosition(position);

    /// <inheritdoc />
    protected internal override void OnHoverChanged(bool hovered)
    {
        if (!hovered) ClearHoverPreview();
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (!current) ClearHoverPreview();
        base.OnEnabledChanged(previous, current);
    }

    /// <inheritdoc />
    protected override void OnPointerActivated(CustomControlPointerPosition position)
    {
        UpdateHoverPosition(position);
        if (_previewValue is { } selected) SetValue(selected);
        if (!IsDisposed) base.OnPointerActivated(position);
    }

    /// <inheritdoc />
    protected override bool OnNavigationKey(ControlNavigationKeyInput input)
    {
        VerifyOwnerThread();
        if (input.Shift || input.Control || input.Alt || input.Super) return false;

        int next = input.Key switch
        {
            ControlNavigationKey.Left or ControlNavigationKey.Down => Math.Max(0, _value - 1),
            ControlNavigationKey.Right or ControlNavigationKey.Up => (int)Math.Min(_maximum, (long)_value + 1),
            ControlNavigationKey.Home => 0,
            ControlNavigationKey.End => _maximum,
            _ => _value
        };
        if (input.Key is not (ControlNavigationKey.Left or ControlNavigationKey.Right or ControlNavigationKey.Up or
            ControlNavigationKey.Down or ControlNavigationKey.Home or ControlNavigationKey.End)) return false;

        SetValue(next);
        return true;
    }
    internal long ValuePublicationRevision { get; private set; }

    private int? StarAt(double x, double contentWidth)
    {
        if (!double.IsFinite(x) || x < 0 || !double.IsFinite(contentWidth) || contentWidth <= 0) return null;
        (double slot, double gap) = GetStarMetrics();
        double strip = _maximum * slot + (_maximum - 1) * gap;
        if (x >= strip) return null;
        int index = (int)(x / (slot + gap));
        double within = x - index * (slot + gap);
        if (index >= _maximum) return null;
        if (within > slot && within - slot >= gap / 2) index++;
        return Math.Clamp(index + 1, 1, _maximum);
    }

    private void SetValue(int value)
    {
        VerifyOwnerThread();
        int next = Math.Clamp(value, 0, _maximum);
        if (_value == next) return;
        int displayed = _previewValue ?? _value;
        _value = next;
        unchecked { ValuePublicationRevision++; }
        _previewValue = null;
        if (displayed != next) NotifyChanged(UiChangeKind.Paint);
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
        EventHandler<RatingValueChangedEventArgs>? handlers = _valueChanged;
        var args = new RatingValueChangedEventArgs(value);
        DispatchEvent(args, OnValueChanged, () => handlers?.Invoke(this, args));
    }

    /// <summary>Raises <see cref="ValueChanged"/> after the new value has been published.</summary>
    protected virtual void OnValueChanged(RatingValueChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _valueChanged?.Invoke(this, args);
    }

    internal override void ReleaseOwnedResources()
    {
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
