using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A horizontal integer value control with configurable bounds.</summary>
/// <remarks>The default range is 0–100 with a value of 50, a small step of 1 and a large step of 10. Assigning a value clamps it to the current range.</remarks>
public class Slider : Control
{
    internal override string TestingControlKind => "Slider";
    internal override bool CanDrawFocusOutline => true;
    internal override OutlineStyle? ResolveFocusOutline(OutlineStyle? outline, StyleSource source)
    {
        if (outline is not { } resolved || source.Origin != StyleOrigin.Framework ||
            !TryGetEffectiveStyle(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> colour) ||
            colour.Source.Origin == StyleOrigin.Initial)
            return outline;
        return resolved with { Colour = colour.Value };
    }
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.Outline);
        contribution.Discover(StyleProperties.OutlineOffset);
        contribution.Discover(StyleProperties.SliderThumbSize);
        contribution.Discover(StyleProperties.SliderTrackThickness);
        contribution.Add(FrameworkStyleDefaults.SliderThumbSize);
        contribution.Add(FrameworkStyleDefaults.SliderTrackThickness);
        if (IsFocused)
        {
            contribution.Add(FrameworkStyleDefaults.SliderFocusOutline);
            contribution.Add(FrameworkStyleDefaults.SliderFocusOutlineOffset);
        }
        return false;
    }

    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal double EffectiveThumbSize => TryGetEffectiveStyle(StyleProperties.SliderThumbSize, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.SliderThumbSizeValue;
    internal double EffectiveTrackThickness => TryGetEffectiveStyle(StyleProperties.SliderTrackThickness, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.SliderTrackThicknessValue;
    private sealed class PointerGesture(long identity, long attachmentVersion, long inputRevision,
        InputPressRootStamp rootStamp, double grabOffset, double thumbSize)
    {
        internal long Identity { get; } = identity;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal long InputRevision { get; set; } = inputRevision;
        internal InputPressRootStamp RootStamp { get; set; } = rootStamp;
        internal double GrabOffset { get; } = grabOffset;
        internal double ThumbSize { get; } = thumbSize;
    }
    private sealed class PendingPointerRelease(long identity, long attachmentVersion, long inputRevision, int value)
    {
        internal long Identity { get; } = identity;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal long InputRevision { get; set; } = inputRevision;
        internal int Value { get; } = value;
    }

    private EventHandler<SliderValueChangedEventArgs>? _valueChanged;
    internal event EventHandler<SliderValueChangedEventArgs>? OwnerValueChanged;
    private int _value = 50;
    private int _minimum;
    private int _maximum = 100;
    private int _smallChange = 1;
    private int _largeChange = 10;
    private long _inputRevision;
    private long _valuePublicationRevision;
    private PointerGesture? _pointerGesture;
    private PendingPointerRelease? _pendingPointerRelease;

    /// <summary>Creates a slider with range 0–100, value 50, small step 1 and large step 10.</summary>
    public Slider() => AddClass("gubb-slider");

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double thumbSize = EffectiveThumbSize;
        return new ContentMeasurement(thumbSize, Math.Max(160d, thumbSize),
            Math.Max(thumbSize, EffectiveTrackThickness));
    }

    /// <summary>Gets or sets the current value, clamped to <see cref="Minimum"/> through <see cref="Maximum"/>.</summary>
    public int Value
    {
        get { VerifyOwnerThread(); return _value; }
        set
        {
            VerifyOwnerThread();
            SetValue(value, expectedRevision: null, out _);
        }
    }

    /// <summary>Gets the inclusive lower bound set by <see cref="SetRange(int, int)"/>.</summary>
    public int Minimum { get { VerifyOwnerThread(); return _minimum; } }
    /// <summary>Gets the inclusive upper bound set by <see cref="SetRange(int, int)"/>.</summary>
    public int Maximum { get { VerifyOwnerThread(); return _maximum; } }

    /// <summary>Gets or sets the positive step used by arrow-key adjustments.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned step is not positive.</exception>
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

    /// <summary>Gets or sets the positive step used by page-key adjustments.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned step is not positive.</exception>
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

    /// <summary>Sets inclusive bounds and clamps the current value if needed.</summary>
    /// <param name="minimum">The new lower bound.</param>
    /// <param name="maximum">The new upper bound.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimum"/> exceeds <paramref name="maximum"/>.</exception>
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
        if (valueChanged) unchecked { _valuePublicationRevision++; }
        NotifyChanged(UiChangeKind.Paint);
        if (valueChanged) PublishValueChanged(clamped);
    }

    /// <summary>Occurs after the value changes, including when <see cref="SetRange(int, int)"/> clamps it.</summary>
    public event EventHandler<SliderValueChangedEventArgs>? ValueChanged
    {
        add { VerifyOwnerThread(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    /// <summary>Raises <see cref="ValueChanged"/> after the new value has been published.</summary>
    /// <param name="args">The new value captured for this event.</param>
    protected virtual void OnValueChanged(SliderValueChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _valueChanged?.Invoke(this, args);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbColor track = TryGetEffectiveStyle(StyleProperties.SliderTrackColor, out EffectiveStyle<RgbColor> trackColour)
            ? trackColour.Value : StyleProperties.SliderTrackColor.InitialValue;
        CapturedBoxDecoration? face = DrawingStyleCapture.CaptureRangeThumbImage(this, StyleProperties.RangeThumbImage);
        (RgbColor? trackTop, RgbColor? trackBottom) = DrawingStyleCapture.CaptureCompiledSliderTrackEdges(this);
        return new SliderDrawing(_value, _minimum, _maximum, foreground, track,
            face, trackTop, trackBottom, EffectiveThumbSize, EffectiveTrackThickness);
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
        unchecked { _valuePublicationRevision++; }
        NotifyChanged(UiChangeKind.Paint);
        PublishValueChanged(clamped);
        return _inputRevision == resultingRevision;
    }

    private void PublishValueChanged(int value)
    {
        EventHandler<SliderValueChangedEventArgs>? handlers = _valueChanged;
        EventHandler<SliderValueChangedEventArgs>? ownerHandler = OwnerValueChanged;
        var args = new SliderValueChangedEventArgs(value);
        ownerHandler?.Invoke(this, args);
        if (IsDisposed) return;
        DispatchEvent(args, OnValueChanged, () => handlers?.Invoke(this, args));
    }

    internal int ValueFromPoint(double x, LogicalBounds bounds)
    {
        return ValueFromPoint(x, bounds, EffectiveThumbSize);
    }

    private int ValueFromPoint(double x, LogicalBounds bounds, double thumbSize)
    {
        if (_minimum == _maximum) return _minimum;
        double travel = bounds.Width - thumbSize;
        if (!double.IsFinite(x) || !double.IsFinite(travel) || travel <= 0 || bounds.Height <= 0) return Value;
        double normalized = Math.Clamp((x - bounds.X - thumbSize / 2) / travel, 0, 1);
        long span = (long)_maximum - _minimum;
        long offset = (long)Math.Round(normalized * span, MidpointRounding.AwayFromZero);
        if (normalized <= 0) return _minimum;
        if (normalized >= 1) return _maximum;
        return (int)((long)_minimum + offset);
    }

    internal override bool IsPointerGestureCurrent(long identity, InputPressRootStamp rootStamp)
    {
        VerifyOwnerThread();
        return IsCurrentPointerGesture(identity, rootStamp);
    }

    internal override Control? ResolvePointerGestureTarget() => this;
    internal override long PointerInteractionRevision => _inputRevision;
    internal override long GetPointerGestureIdentity(long pressIdentity, long interactionGeneration) => interactionGeneration;

    internal override bool BeginPointerInteraction(long identity, long interactionGeneration,
        InputPressRootStamp rootStamp, double x, double y, LogicalBounds bounds,
        Func<bool> rootAdmission, Func<bool> gestureCurrent, Action publishActivePath,
        Func<LogicalBounds> resolveCurrentBounds,
        PointerClickInfo? clickInfo = null, bool extendSelection = false, LogicalBounds? clip = null,
        bool wordClickSecondClick = false)
    {
        VerifyOwnerThread();
        if (!rootAdmission()) return false;
        publishActivePath();
        if (!rootAdmission()) return false;
        LogicalBounds currentBounds = resolveCurrentBounds();
        return BeginPointerGesture(identity, rootStamp, x, y, currentBounds,
            gestureCurrent, clickInfo, extendSelection, clip) && gestureCurrent();
    }

    internal override bool MovePointerInteraction(long identity, Func<InputPressRootStamp> captureRootStamp,
        double x, double y, LogicalBounds bounds, Action prepareGeometry, Func<bool> preparationCurrent,
        Func<InputPressRootStamp, bool> gestureCurrent, Func<bool> globalLayoutStable, Action refreshRoot)
    {
        VerifyOwnerThread();
        long inputRevision = _inputRevision;
        prepareGeometry();
        if (!IsPointerGeometryPreparationCurrent(inputRevision) || !preparationCurrent()) return false;
        InputPressRootStamp rootStamp = captureRootStamp();
        bool accepted = UpdatePointerGesture(identity, rootStamp, x, y, bounds, () => gestureCurrent(rootStamp));
        if (!accepted || !IsPointerGestureCurrent(identity, rootStamp) || !gestureCurrent(rootStamp)) return false;
        return true;
    }

    internal override bool PreparePointerInteractionRelease(long identity, long interactionGeneration,
        long sourceInputRevision, InputPressRootStamp rootStamp, double x, double y, LogicalBounds bounds,
        Func<bool> rootAdmission) => double.IsFinite(x) && double.IsFinite(y) &&
        identity == interactionGeneration && rootStamp.InputRevision == unchecked(sourceInputRevision + 1) &&
        rootAdmission() && PreparePointerGestureRelease(identity, rootStamp, x, y, bounds);

    internal override bool CompletePointerInteractionRelease(long identity, double x, double y,
        long pressInteractionGeneration, LogicalBounds? currentWordBounds, Func<bool> completionCurrent) =>
        CompletePointerGesture(identity, () => identity == pressInteractionGeneration && completionCurrent());

    internal override bool BeginPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        LogicalBounds bounds, Func<bool> continuationCurrent, PointerClickInfo? clickInfo = null,
        bool extendSelection = false, LogicalBounds? clip = null)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not null || IsDisposed || !IsAttached || !double.IsFinite(x) || !double.IsFinite(y))
            return false;
        _pendingPointerRelease = null;
        double thumbSize = EffectiveThumbSize;
        LogicalBounds thumb = GetPointerThumbBounds(bounds);
        bool onThumb = x >= thumb.X && x <= thumb.Right && y >= thumb.Y && y <= thumb.Bottom;
        double grabOffset = onThumb ? x - thumb.X : thumbSize / 2;
        var gesture = new PointerGesture(identity, AttachmentVersion, _inputRevision, rootStamp, grabOffset, thumbSize);
        _pointerGesture = gesture;
        return onThumb || ApplyPointerGestureValue(gesture, ValueFromPoint(x, bounds, thumbSize), continuationCurrent);
    }

    internal LogicalBounds GetPointerThumbBounds(LogicalBounds bounds)
    {
        double thumbSize = EffectiveThumbSize;
        double travel = Math.Max(0, bounds.Width - thumbSize);
        double range = (long)_maximum - _minimum;
        double normalized = range == 0 ? 0 : ((long)_value - _minimum) / range;
        return new(bounds.X + travel * normalized, bounds.Y + Math.Max(0, (bounds.Height - thumbSize) / 2),
            thumbSize, Math.Min(thumbSize, bounds.Height));
    }

    internal override bool TryAdvancePointerGestureRevisions(long identity, InputPressRootStamp previousRootStamp,
        InputPressRootStamp currentRootStamp)
    {
        VerifyOwnerThread();
        return TryAdvancePointerGesture(identity, previousRootStamp, currentRootStamp, out _);
    }

    internal override bool UpdatePointerGesture(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds bounds, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || gesture is null || gesture.Identity != identity ||
            gesture.RootStamp != currentRootStamp || !IsCurrentPointerGesture(gesture)) return false;
        return ApplyPointerGestureValue(gesture, ValueFromPoint(x - gesture.GrabOffset + gesture.ThumbSize / 2, bounds, gesture.ThumbSize), continuationCurrent);
    }

    internal override bool PreparePointerGestureRelease(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || gesture is null || gesture.Identity != identity ||
            gesture.RootStamp != currentRootStamp || !IsCurrentPointerGesture(gesture)) return false;
        _pendingPointerRelease = new(identity, gesture.AttachmentVersion, gesture.InputRevision,
            ValueFromPoint(x - gesture.GrabOffset + gesture.ThumbSize / 2, bounds, gesture.ThumbSize));
        _pointerGesture = null;
        return true;
    }

    internal override bool CompletePointerGesture(long identity, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PendingPointerRelease? release = _pendingPointerRelease;
        if (release is null || release.Identity != identity) return false;
        bool current = !IsDisposed && IsAttached && AttachmentVersion == release.AttachmentVersion &&
            _inputRevision == release.InputRevision && continuationCurrent();
        if (!current || !ReferenceEquals(_pendingPointerRelease, release))
        {
            if (ReferenceEquals(_pendingPointerRelease, release)) _pendingPointerRelease = null;
            return false;
        }
        long expectedRevision = release.InputRevision;
        long reservedRevision = Math.Clamp(release.Value, _minimum, _maximum) == _value
            ? expectedRevision : unchecked(expectedRevision + 1);
        release.InputRevision = reservedRevision;
        if (ReferenceEquals(_pendingPointerRelease, release)) _pendingPointerRelease = null;
        bool accepted = SetValueFromInput(release.Value, expectedRevision, out long resultingRevision);
        return accepted && resultingRevision == reservedRevision && _inputRevision == reservedRevision;
    }

    internal override void CancelPointerGesture(long identity)
    {
        VerifyOwnerThread();
        if (_pointerGesture?.Identity == identity) _pointerGesture = null;
        if (_pendingPointerRelease?.Identity == identity) _pendingPointerRelease = null;
    }

    private bool KeyPressed(RangeControlKey key, long expectedRevision)
    {
        VerifyOwnerThread();
        long amount = key switch
        {
            RangeControlKey.Left or RangeControlKey.Down => -(long)_smallChange,
            RangeControlKey.Right or RangeControlKey.Up => _smallChange,
            RangeControlKey.PageDown => -(long)_largeChange,
            RangeControlKey.PageUp => _largeChange,
            _ => 0
        };
        int next = key switch
        {
            RangeControlKey.Home => _minimum,
            RangeControlKey.End => _maximum,
            _ => (int)Math.Clamp((long)_value + amount, _minimum, _maximum)
        };
        SetValueFromInput(next, expectedRevision, out _);
        return true;
    }

    internal override bool HandleFocusedRangeKey(ControlCoordinator root, RangeControlKey key, bool isRepeat,
        bool shift, bool control, bool alt, bool super)
    {
        if (!root.HasSliderFocus) return false;
        ApplyFocusedKeyCommand(root, key, isRepeat, shift, control, alt, super);
        return true;
    }

    internal bool ApplyFocusedKeyCommand(ControlCoordinator root, RangeControlKey key, bool isRepeat,
        bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread();
        root.VerifyOwnerThreadForOwner();
        root.ThrowIfDisposedForOwner();
        if (shift || control || alt || super) return false;
        if (key is not (RangeControlKey.Left or RangeControlKey.Right or RangeControlKey.Up or RangeControlKey.Down or
            RangeControlKey.PageUp or RangeControlKey.PageDown or RangeControlKey.Home or RangeControlKey.End)) return false;
        if (!root.HasSliderFocus || !root.IsCollectionNavigationEntryAvailableForOwner(this)) return false;

        long inputRevision = _inputRevision;
        long attachmentVersion = AttachmentVersion;
        ControlCoordinator.FocusedKeyStamp rootStamp = root.CaptureFocusedKeyStampForOwner(this, captureDisable: true);
        root.EnsureCurrentForOwner();
        if (!root.IsFocusedKeyStampCurrentForOwner(rootStamp) || IsDisposed || !IsAttached ||
            AttachmentVersion != attachmentVersion || _inputRevision != inputRevision) return true;

        return KeyPressed(key, inputRevision);
    }

    internal override bool HandlesDocumentPageNavigation => true;

    internal override bool HandleDocumentPageNavigation(ControlCoordinator coordinator, EditorKey key,
        bool shift, bool control, bool alt, bool super)
    {
        if (key is not (EditorKey.PageUp or EditorKey.PageDown) || shift || control || alt || super) return false;
        return ApplyFocusedKeyCommand(coordinator,
            key == EditorKey.PageDown ? RangeControlKey.PageDown : RangeControlKey.PageUp,
            isRepeat: false, shift: false, control: false, alt: false, super: false);
    }

    private bool IsCurrentPointerGesture(long identity, InputPressRootStamp rootStamp) =>
        _pointerGesture is { } gesture && gesture.Identity == identity && gesture.RootStamp == rootStamp &&
        IsCurrentPointerGesture(gesture);

    private bool IsCurrentPointerGesture(PointerGesture gesture) => ReferenceEquals(_pointerGesture, gesture) &&
        !IsDisposed && IsAttached && AttachmentVersion == gesture.AttachmentVersion && _inputRevision == gesture.InputRevision &&
        EffectiveThumbSize == gesture.ThumbSize;

    private bool TryAdvancePointerGesture(long identity, InputPressRootStamp previousRootStamp,
        InputPressRootStamp currentRootStamp, out PointerGesture? gesture)
    {
        gesture = _pointerGesture;
        if (gesture is null || gesture.Identity != identity || gesture.RootStamp != previousRootStamp ||
            currentRootStamp.FocusRevision != previousRootStamp.FocusRevision ||
            currentRootStamp.InputRevision != unchecked(previousRootStamp.InputRevision + 1) || !IsCurrentPointerGesture(gesture))
            return false;
        gesture.RootStamp = currentRootStamp;
        return true;
    }

    private bool ApplyPointerGestureValue(PointerGesture gesture, int value, Func<bool> continuationCurrent)
    {
        if (!IsCurrentPointerGesture(gesture) || !continuationCurrent()) return false;
        long expectedRevision = gesture.InputRevision;
        long reservedRevision = Math.Clamp(value, _minimum, _maximum) == _value ? expectedRevision : unchecked(expectedRevision + 1);
        gesture.InputRevision = reservedRevision;
        bool accepted = SetValueFromInput(value, expectedRevision, out long resultingRevision);
        return accepted && ReferenceEquals(_pointerGesture, gesture) && resultingRevision == reservedRevision &&
            _inputRevision == reservedRevision && IsCurrentPointerGesture(gesture) && continuationCurrent();
    }

    internal override void ReleaseOwnedResources()
    {
        _pointerGesture = null;
        _pendingPointerRelease = null;
        OwnerValueChanged = null;
        _valueChanged = null;
    }
}

/// <summary>Captures the value for a <see cref="Slider.ValueChanged"/> event.</summary>
/// <param name="value">The value published by the event.</param>
public sealed class SliderValueChangedEventArgs(int value) : EventArgs
{
    /// <summary>Gets the value published by the event.</summary>
    public int Value { get; } = value;
}
