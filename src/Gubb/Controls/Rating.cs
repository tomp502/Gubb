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
    private (double X, double Y)? _hoverPoint;

    internal override string TestingControlKind => "Rating";

    /// <summary>Creates an unrated control with a maximum of five stars.</summary>
    public Rating() => AddClass("gubb-rating");

    /// <summary>Gets or sets the committed score, clamped to zero through <see cref="Maximum"/>.</summary>
    /// <remarks>Assigning a different clamped value clears the hover preview and raises <see cref="ValueChanged"/>. Assigning the current value does neither.</remarks>
    public int Value
    {
        get { VerifyOwnerThread(); return _value; }
        set => SetValue(value);
    }

    /// <summary>Gets or sets the positive number of selectable stars.</summary>
    /// <remarks>Changing the maximum clears the hover preview. If the committed value is above the new maximum, it is clamped and <see cref="ValueChanged"/> is raised.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public int Maximum
    {
        get { VerifyOwnerThread(); return _maximum; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "Maximum must be positive.");
            if (_maximum == value) return;
            _maximum = value;
            _hoverPoint = null;
            int clamped = Math.Min(_value, value);
            bool valueChanged = clamped != _value;
            _value = clamped;
            if (valueChanged) unchecked { ValuePublicationRevision++; }
            NotifyChanged(UiChangeKind.Layout);
            if (valueChanged) PublishValueChanged(clamped);
        }
    }

    /// <summary>Occurs synchronously after the committed value changes.</summary>
    /// <remarks>Hover previews do not raise this event. Reducing <see cref="Maximum"/> raises it when that clamps the committed value.</remarks>
    public event EventHandler<RatingValueChangedEventArgs>? ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    /// <summary>Measures the full row of stars using the current star size and gap.</summary>
    /// <param name="input">The measurement request, valid for this call.</param>
    /// <returns>A minimum width of zero, the preferred width of all stars and gaps, and the height of one star slot, in logical pixels.</returns>
    /// <remarks>Drawing can shrink the stars and gaps for a narrower row without changing <see cref="Maximum"/>.</remarks>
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

    /// <summary>Draws filled and empty stars for the hover preview or, when there is no preview, the committed <see cref="Value"/>.</summary>
    /// <param name="input">The content bounds and styles for this drawing.</param>
    /// <param name="drawing">The builder to record the stars on. Gubb seals it when the method returns.</param>
    /// <remarks>If either image is missing, the corresponding star positions remain empty.</remarks>
    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(drawing);
        AppendStarImages(input.ContentBounds.Width, input.ContentBounds.Height, input.Styles.Color, drawing);
    }

    private void AppendStarImages(double width, double height, RgbaColor foreground, CustomDrawingBuilder drawing)
    {
        if (!double.IsFinite(height) || height <= 0) return;
        StarLayout layout = GetStarLayout(width);
        if (layout.VisibleStars == 0) return;

        CapturedIcon? filled = Capture(StyleProperties.RatingFilledImage);
        CapturedIcon? empty = Capture(StyleProperties.RatingEmptyImage);
        int displayedValue = GetDisplayedValue(layout, width, height);
        double sizeToDraw = Math.Min(layout.Slot, height);
        double y = (height - sizeToDraw) / 2;
        for (int index = 0; index < layout.VisibleStars; index++)
        {
            CapturedIcon? image = index < displayedValue ? filled : empty;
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

    private int UpdateHoverPosition(CustomControlPointerPosition position)
    {
        VerifyOwnerThread();
        StarLayout layout = GetStarLayout(position.ContentWidth);
        int previousValue = GetDisplayedValue(layout, position.ContentWidth, position.ContentHeight);
        _hoverPoint = IsInputEligible ? (position.X, position.Y) : null;
        int currentValue = GetDisplayedValue(layout, position.ContentWidth, position.ContentHeight);
        if (previousValue != currentValue)
            NotifyChanged(UiChangeKind.Paint);
        return currentValue;
    }

    /// <summary>Previews the score under the pointer without changing <see cref="Value"/> or raising <see cref="ValueChanged"/>.</summary>
    /// <param name="position">The pointer position relative to the content and the current content size, in logical pixels.</param>
    /// <remarks>Moving the row beneath a stationary pointer can also change the preview.</remarks>
    protected internal override void ObserveResolvedPointerPosition(CustomControlPointerPosition position) =>
        UpdateHoverPosition(position);

    /// <inheritdoc />
    /// <remarks>Leaving the control clears its preview. Entering it does not commit a value.</remarks>
    protected internal override void OnHoverChanged(bool hovered)
    {
        if (!hovered) _hoverPoint = null;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (!current) _hoverPoint = null;
        base.OnEnabledChanged(previous, current);
    }

    /// <summary>Commits the score at the pointer release position before invoking the ordinary activation callback.</summary>
    /// <param name="position">The release position relative to the content and the current content size, in logical pixels.</param>
    /// <remarks>A release outside the star strip leaves <see cref="Value"/> unchanged.</remarks>
    protected override void OnPointerActivated(CustomControlPointerPosition position)
    {
        SetValue(UpdateHoverPosition(position));
        if (!IsDisposed) base.OnPointerActivated(position);
    }

    /// <inheritdoc />
    /// <remarks>Left and Down decrement the committed value, Right and Up increment it, Home selects zero and End selects <see cref="Maximum"/>. Modified keys are not handled.</remarks>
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

    private int? StarAt(double x, StarLayout layout)
    {
        if (layout.VisibleStars == 0 || x >= layout.StripWidth) return null;
        int index = (int)(x / layout.Step);
        double within = x - index * layout.Step;
        if (index >= layout.VisibleStars) return null;
        if (within > layout.Slot && within - layout.Slot >= layout.Gap / 2)
            index = Math.Min(index + 1, layout.VisibleStars - 1);
        return Math.Clamp(index + 1, 1, _maximum);
    }

    private int GetDisplayedValue(StarLayout layout, double contentWidth, double contentHeight)
    {
        if (_hoverPoint is not { } point || !IsInputEligible) return _value;
        if (!(point.X >= 0 && point.X < contentWidth)) return _value;
        if (!(point.Y >= 0 && point.Y < contentHeight)) return _value;
        return StarAt(point.X, layout) ?? _value;
    }

    private void SetValue(int value)
    {
        VerifyOwnerThread();
        int next = Math.Clamp(value, 0, _maximum);
        if (_value == next) return;
        _value = next;
        unchecked { ValuePublicationRevision++; }
        _hoverPoint = null;
        NotifyChanged(UiChangeKind.Paint);
        PublishValueChanged(next);
    }

    private void PublishValueChanged(int value)
    {
        EventHandler<RatingValueChangedEventArgs>? handlers = _valueChanged;
        var args = new RatingValueChangedEventArgs(value);
        DispatchEvent(args, OnValueChanged, () => handlers?.Invoke(this, args));
    }

    /// <summary>Raises <see cref="ValueChanged"/> after the new value has been published.</summary>
    /// <param name="args">The new committed rating value.</param>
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
