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
    private long? _pointerReleaseIdentity;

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

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        CustomContentMeasurement measurement = MeasureRatingContent();
        return new ContentMeasurement(measurement.MinContentWidth, measurement.PreferredContentWidth, measurement.Height);
    }

    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return MeasureRatingContent();
    }

    private CustomContentMeasurement MeasureRatingContent()
    {
        double slot = TryGetEffectiveStyle(StyleProperties.RatingStarSize, out EffectiveStyle<double> size) ? size.Value : 24;
        double gap = TryGetEffectiveStyle(StyleProperties.RatingStarGap, out EffectiveStyle<double> spacing) ? spacing.Value : 4;
        return new CustomContentMeasurement(0, _maximum * slot + (_maximum - 1) * gap, slot);
    }

    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(drawing);
        AppendStarImages(input.ContentBounds.Width, input.ContentBounds.Height, input.Styles.Color,
            (image, bounds) => drawing.DrawCapturedImage(image, bounds));
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        var commands = new List<CustomDrawingCommand>();
        AppendStarImages(context.ContentBounds.Width, context.ContentBounds.Height, foreground,
            (image, bounds) => commands.Add(new CustomDrawImage(image, bounds)));
        return new CustomControlDrawing(Array.AsReadOnly(commands.ToArray()));
    }

    private void AppendStarImages(double width, double height, RgbColor foreground,
        Action<CapturedIcon, LogicalBounds> add)
    {
        double slot = TryGetEffectiveStyle(StyleProperties.RatingStarSize, out EffectiveStyle<double> size) ? size.Value : 24;
        double gap = TryGetEffectiveStyle(StyleProperties.RatingStarGap, out EffectiveStyle<double> spacing) ? spacing.Value : 4;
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
            LogicalBounds bounds = LabelDrawingGeometry.FitIcon(icon, index * step, y, sizeToDraw);
            add(icon, bounds);
        }

        CapturedIcon? Capture(StyleProperty<CssArtworkImage?> property) =>
            TryGetEffectiveStyle(property, out EffectiveStyle<CssArtworkImage?> artwork) && artwork.Value is { } source
                ? source.Capture(foreground) : null;
    }

    internal void UpdateHoverPosition(double localX, double localY, double contentWidth, double contentHeight)
    {
        VerifyOwnerThread();
        SetPreview(IsInputEligible && localX >= 0 && localX < contentWidth &&
            localY >= 0 && localY < contentHeight
            ? StarAt(localX, contentWidth)
            : null);
    }

    internal void ClearHoverPreview()
    {
        VerifyOwnerThread();
        SetPreview(null);
    }

    internal override void ObserveResolvedPointerPosition(double localX, double localY,
        double contentWidth, double contentHeight) => UpdateHoverPosition(localX, localY, contentWidth, contentHeight);

    internal override void OnHoverChanged(bool hovered)
    {
        if (!hovered) ClearHoverPreview();
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (!current) ClearHoverPreview();
        base.OnEnabledChanged(previous, current);
    }

    internal override bool TryCompleteOwnedInputPress(ControlCoordinator root, long identity, double? x, double? y)
    {
        if (x is not null && y is not null) _pointerReleaseIdentity = identity;
        return false;
    }

    internal override bool CompleteInputPress(ControlCoordinator root, long identity, bool activate,
        Func<bool> continuationCurrent)
    {
        bool pointerRelease = _pointerReleaseIdentity == identity;
        _pointerReleaseIdentity = null;
        if (pointerRelease && activate && _previewValue is { } selected)
        {
            SetValue(selected);
            if (IsDisposed) return true;
        }
        return base.CompleteInputPress(root, identity, activate, continuationCurrent);
    }

    protected override void OnActivated() => base.OnActivated();

    internal override bool HandleFocusedRangeKey(ControlCoordinator root, RangeControlKey key, bool isRepeat,
        bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread();
        root.VerifyOwnerThreadForOwner();
        root.ThrowIfDisposedForOwner();
        if (shift || control || alt || super || !ReferenceEquals(root.FocusedControlForOwner, this) ||
            !root.IsCollectionNavigationEntryAvailableForOwner(this)) return false;
        long attachment = AttachmentVersion;
        int currentValue = _value;
        ControlCoordinator.FocusedKeyStamp stamp = root.CaptureFocusedKeyStampForOwner(this, captureDisable: true);
        root.EnsureCurrentForOwner();
        if (!root.IsFocusedKeyStampCurrentForOwner(stamp) || IsDisposed || !IsAttached ||
            AttachmentVersion != attachment || _value != currentValue) return true;
        int next = key switch
        {
            RangeControlKey.Left or RangeControlKey.Down => Math.Max(0, _value - 1),
            RangeControlKey.Right or RangeControlKey.Up => (int)Math.Min(_maximum, (long)_value + 1),
            RangeControlKey.Home => 0,
            RangeControlKey.End => _maximum,
            _ => _value
        };
        if (key is not (RangeControlKey.Left or RangeControlKey.Down or RangeControlKey.Right or RangeControlKey.Up or RangeControlKey.Home or RangeControlKey.End)) return false;
        SetValue(next);
        return true;
    }

    internal long ValuePublicationRevision { get; private set; }

    private int? StarAt(double x, double contentWidth)
    {
        if (!double.IsFinite(x) || x < 0 || !double.IsFinite(contentWidth) || contentWidth <= 0) return null;
        double gap = TryGetEffectiveStyle(StyleProperties.RatingStarGap, out EffectiveStyle<double> spacing) ? spacing.Value : 4;
        double slot = TryGetEffectiveStyle(StyleProperties.RatingStarSize, out EffectiveStyle<double> size) ? size.Value : 24;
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
        _pointerReleaseIdentity = null;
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
