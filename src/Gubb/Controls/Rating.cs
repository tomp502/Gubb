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
    private readonly record struct StarLayout(double Slot, double Gap, double Step, double StripWidth, int VisibleStars);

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
        StarLayout layout = GetStarLayout();
        return new CustomContentMeasurement(0, layout.StripWidth, layout.Slot);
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
        if (!double.IsFinite(height) || height <= 0) return;
        StarLayout layout = GetStarLayout(width);
        if (layout.VisibleStars == 0) return;

        CapturedIcon? filled = Capture(StyleProperties.RatingFilledImage);
        CapturedIcon? empty = Capture(StyleProperties.RatingEmptyImage);
        double sizeToDraw = Math.Min(layout.Slot, height);
        double y = (height - sizeToDraw) / 2;
        for (int index = 0; index < layout.VisibleStars; index++)
        {
            CapturedIcon? image = index < (_previewValue ?? _value) ? filled : empty;
            if (image is not { } icon) continue;
            drawing.DrawCapturedImage(icon, new LogicalBounds(index * layout.Step, y, sizeToDraw, sizeToDraw));
        }

        CapturedIcon? Capture(StyleProperty<CssArtworkImage?> property) =>
            TryGetEffectiveStyle(property, out EffectiveStyle<CssArtworkImage?> artwork) && artwork.Value is { } source
                ? source.Capture(foreground) : null;
    }

    private StarLayout GetStarLayout(double? availableWidth = null)
    {
        double slot = TryGetEffectiveStyle(StyleProperties.RatingStarSize, out EffectiveStyle<double> size)
            ? size.Value : StyleProperties.RatingStarSize.InitialValue;
        double gap = TryGetEffectiveStyle(StyleProperties.RatingStarGap, out EffectiveStyle<double> spacing)
            ? spacing.Value : StyleProperties.RatingStarGap.InitialValue;

        if (!double.IsFinite(slot) || slot <= 0 || !double.IsFinite(gap) || gap < 0)
            return new StarLayout(0, 0, 0, 0, 0);

        if (_maximum == 1) gap = 0;
        double stripWidth = _maximum * slot + (_maximum - 1) * gap;
        if (!double.IsFinite(stripWidth) || stripWidth <= 0)
            return new StarLayout(0, 0, 0, 0, 0);

        double step = slot + gap;
        if (!double.IsFinite(step) || step <= 0)
            return new StarLayout(0, 0, 0, 0, 0);

        if (availableWidth is not { } width || !double.IsFinite(width) || width <= 0)
            return new StarLayout(slot, gap, step, stripWidth, 0);

        if (stripWidth > width)
        {
            double scale = width / stripWidth;
            double originalStep = step;
            double minimumStep = Math.Min(1, originalStep);
            double fittedStep = originalStep * scale;
            if (fittedStep < minimumStep)
                scale = minimumStep / originalStep;

            slot *= scale;
            gap *= scale;
            stripWidth = _maximum * slot + (_maximum - 1) * gap;
        }

        step = slot + gap;
        if (!double.IsFinite(step) || step <= 0)
            return new StarLayout(0, 0, 0, 0, 0);
        int visibleStars = (int)Math.Min(_maximum, Math.Ceiling(width / step));
        return new StarLayout(slot, gap, step, stripWidth, visibleStars);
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

        int next;
        switch (input.Key)
        {
            case ControlNavigationKey.Left:
            case ControlNavigationKey.Down:
                next = Math.Max(0, _value - 1);
                break;
            case ControlNavigationKey.Right:
            case ControlNavigationKey.Up:
                next = (int)Math.Min(_maximum, (long)_value + 1);
                break;
            case ControlNavigationKey.Home:
                next = 0;
                break;
            case ControlNavigationKey.End:
                next = _maximum;
                break;
            default:
                return false;
        }

        SetValue(next);
        return true;
    }
    internal long ValuePublicationRevision { get; private set; }

    private int? StarAt(double x, double contentWidth)
    {
        if (!double.IsFinite(x) || x < 0 || !double.IsFinite(contentWidth) || contentWidth <= 0) return null;
        StarLayout layout = GetStarLayout(contentWidth);
        if (layout.VisibleStars == 0 || x >= layout.StripWidth) return null;
        int index = (int)(x / layout.Step);
        double within = x - index * layout.Step;
        if (index >= layout.VisibleStars) return null;
        if (within > layout.Slot && within - layout.Slot >= layout.Gap / 2)
            index = Math.Min(index + 1, layout.VisibleStars - 1);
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
