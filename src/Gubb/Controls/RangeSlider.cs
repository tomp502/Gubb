using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A horizontal integer control for selecting an inclusive lower and upper value.</summary>
/// <remarks>The default range is 0–100 with both ends initially at their bounds, a small step of 1 and a large step of 10.</remarks>
public class RangeSlider : Control
{
    private enum End { Lower, Upper }

    private sealed class PointerGesture(long identity, long attachment, long revision, InputPressRootStamp stamp,
        End end, double grabOffset, double thumbSize, bool chooseEndOnMove)
    {
        internal long Identity { get; } = identity;
        internal long Attachment { get; } = attachment;
        internal long Revision { get; set; } = revision;
        internal InputPressRootStamp Stamp { get; set; } = stamp;
        internal End ActiveEnd { get; set; } = end;
        internal bool ChooseEndOnMove { get; set; } = chooseEndOnMove;
        internal double GrabOffset { get; } = grabOffset;
        internal double ThumbSize { get; } = thumbSize;
    }

    private sealed record PendingRelease(long Identity, long Attachment, long Revision, End ActiveEnd, int Value);

    private EventHandler<RangeSliderSelectionChangedEventArgs>? _selectionChanged;
    private int _minimum;
    private int _maximum = 100;
    private int _lowerValue;
    private int _upperValue = 100;
    private int _smallChange = 1;
    private int _largeChange = 10;
    private End _activeEnd;
    private long _inputRevision;
    private PointerGesture? _pointerGesture;
    private PendingRelease? _pendingRelease;

    /// <summary>Creates a range slider with bounds 0–100, selection 0–100, small step 1 and large step 10.</summary>
    public RangeSlider()
    {
        AddClass("gubb-slider");
        AddClass("gubb-range-slider");
    }

    internal override string TestingControlKind => "RangeSlider";
    internal override bool CanDrawFocusOutline => true;
    internal override OutlineStyle? ResolveFocusOutline(OutlineStyle? outline, StyleSource source) =>
        Slider.ResolveFocusOutlineColour(this, outline, source);
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override UiElement? ResolveInputFocusTarget() => this;

    internal double EffectiveThumbSize => TryGetEffectiveStyle(StyleProperties.SliderThumbSize, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.SliderThumbSizeValue;
    private double EffectiveTrackThickness => TryGetEffectiveStyle(StyleProperties.SliderTrackThickness, out EffectiveStyle<double> value)
        ? value.Value : FrameworkStyleDefaults.SliderTrackThicknessValue;

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (!ReferenceEquals(element, this)) return false;
        contribution.Discover(StyleProperties.Outline);
        contribution.Discover(StyleProperties.OutlineOffset);
        contribution.Discover(StyleProperties.SliderThumbSize);
        contribution.Discover(StyleProperties.SliderTrackThickness);
        contribution.Add(FrameworkStyleDefaults.SliderThumbSize);
        contribution.Add(FrameworkStyleDefaults.SliderTrackThickness);
        if (IsFocusVisible)
        {
            contribution.Add(FrameworkStyleDefaults.ControlVisualDefaultsOutline);
            contribution.Add(FrameworkStyleDefaults.ControlVisualDefaultsOutlineOffset);
        }
        return false;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread();
        double thumb = EffectiveThumbSize;
        return new ContentMeasurement(thumb, Math.Max(160d, thumb), Math.Max(thumb, EffectiveTrackThickness));
    }

    /// <summary>Gets the inclusive lower bound.</summary>
    public int Minimum { get { VerifyOwnerThread(); return _minimum; } }
    /// <summary>Gets the inclusive upper bound.</summary>
    public int Maximum { get { VerifyOwnerThread(); return _maximum; } }
    /// <summary>Gets or sets the current lower end of the selection.</summary>
    /// <remarks>The assigned value is clamped between <see cref="Minimum"/> and <see cref="UpperValue"/>. It cannot move past the upper end.</remarks>
    public int LowerValue
    {
        get { VerifyOwnerThread(); return _lowerValue; }
        set { VerifyOwnerThread(); SetSelection(Math.Clamp(value, _minimum, _upperValue), _upperValue); }
    }
    /// <summary>Gets or sets the current upper end of the selection.</summary>
    /// <remarks>The assigned value is clamped between <see cref="LowerValue"/> and <see cref="Maximum"/>. It cannot move below the lower end.</remarks>
    public int UpperValue
    {
        get { VerifyOwnerThread(); return _upperValue; }
        set { VerifyOwnerThread(); SetSelection(_lowerValue, Math.Clamp(value, _lowerValue, _maximum)); }
    }

    /// <summary>Gets or sets the positive step used by arrow-key adjustments.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned step is zero or negative.</exception>
    public int SmallChange
    {
        get { VerifyOwnerThread(); return _smallChange; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_smallChange == value) return;
            _smallChange = value;
        }
    }
    /// <summary>Gets or sets the positive step used by page-key adjustments.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned step is zero or negative.</exception>
    public int LargeChange
    {
        get { VerifyOwnerThread(); return _largeChange; }
        set
        {
            VerifyOwnerThread();
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_largeChange == value) return;
            _largeChange = value;
        }
    }

    /// <summary>Sets inclusive bounds and clamps both selection ends.</summary>
    /// <param name="minimum">The new inclusive lower bound.</param>
    /// <param name="maximum">The new inclusive upper bound.</param>
    /// <remarks>Raises <see cref="SelectionChanged"/> once only when clamping changes either selected end.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimum"/> exceeds <paramref name="maximum"/>.</exception>
    public void SetRange(int minimum, int maximum)
    {
        VerifyOwnerThread();
        if (minimum > maximum) throw new ArgumentOutOfRangeException(nameof(minimum), "Minimum must not exceed maximum.");
        if (_minimum == minimum && _maximum == maximum) return;
        int oldLower = _lowerValue, oldUpper = _upperValue;
        _minimum = minimum;
        _maximum = maximum;
        int lower = Math.Clamp(_lowerValue, minimum, maximum);
        int upper = Math.Clamp(_upperValue, minimum, maximum);
        SetCommittedSelection(lower, upper);
        BumpInputRevision();
        NotifyChanged(UiChangeKind.Paint);
        if (lower != oldLower || upper != oldUpper) PublishSelectionChanged(lower, upper);
    }

    /// <summary>Sets both ends together. The pair must be ordered and is clamped to the current bounds.</summary>
    /// <param name="lower">The requested lower end.</param>
    /// <param name="upper">The requested upper end.</param>
    /// <remarks>Raises <see cref="SelectionChanged"/> once when the resulting pair differs from the current pair.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The lower value exceeds the upper value.</exception>
    public void SetSelection(int lower, int upper)
    {
        VerifyOwnerThread();
        if (lower > upper) throw new ArgumentOutOfRangeException(nameof(lower), "The lower value must not exceed the upper value.");
        lower = Math.Clamp(lower, _minimum, _maximum);
        upper = Math.Clamp(upper, _minimum, _maximum);
        ApplySelectionChange(lower, upper);
    }

    /// <summary>Occurs synchronously once after either selected end changes.</summary>
    public event EventHandler<RangeSliderSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectionChanged"/> after the new pair is available.</summary>
    /// <param name="args">The new committed lower and upper values.</param>
    protected virtual void OnSelectionChanged(RangeSliderSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    private void SetCommittedSelection(int lower, int upper) { _lowerValue = lower; _upperValue = upper; }
    private void BumpInputRevision() => _inputRevision = unchecked(_inputRevision + 1);

    private void PublishSelectionChanged(int lower, int upper)
    {
        var args = new RangeSliderSelectionChangedEventArgs(lower, upper);
        DispatchEvent(args, OnSelectionChanged, () => _selectionChanged?.Invoke(this, args));
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbColor track = TryGetEffectiveStyle(StyleProperties.SliderTrackColor, out EffectiveStyle<RgbColor> trackColour)
            ? trackColour.Value : StyleProperties.SliderTrackColor.InitialValue;
        RgbColor focus = TryGetEffectiveStyle(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> focusColour)
            ? focusColour.Value : FrameworkStyleDefaults.SliderFocusOutlineColorValue;
        (RgbColor? top, RgbColor? bottom) = DrawingStyleCapture.CaptureCompiledSliderTrackEdges(this);
        return new RangeSliderDrawing(_lowerValue, _upperValue, _minimum, _maximum, (int)_activeEnd,
            foreground, track, focus, DrawingStyleCapture.CaptureRangeThumbImage(this, StyleProperties.RangeThumbImage),
            top, bottom, EffectiveThumbSize,
            EffectiveTrackThickness, IsFocusVisible);
    }

    internal override bool BeginPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        LogicalBounds bounds, Func<bool> continuationCurrent, PointerClickInfo? clickInfo = null,
        bool extendSelection = false, LogicalBounds? clip = null)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not null || IsDisposed || !IsAttached || !double.IsFinite(x) || !double.IsFinite(y)) return false;
        _pendingRelease = null;
        double thumb = EffectiveThumbSize;
        LogicalBounds lowerBounds = GetPointerThumbBounds(bounds, lower: true, thumb);
        LogicalBounds upperBounds = GetPointerThumbBounds(bounds, lower: false, thumb);
        double lowerX = lowerBounds.X + lowerBounds.Width / 2;
        double upperX = upperBounds.X + upperBounds.Width / 2;
        bool lowerHit = SliderTrackGeometry.ContainsPoint(lowerBounds, x, y);
        bool upperHit = SliderTrackGeometry.ContainsPoint(upperBounds, x, y);
        End end = ChooseEnd(x, lowerX, upperX, lowerHit, upperHit);
        double centre = end == End.Lower ? lowerX : upperX;
        double grab = lowerHit || upperHit ? x - (centre - thumb / 2) : thumb / 2;
        _activeEnd = end;
        NotifyChanged(UiChangeKind.Paint);
        bool chooseOnMove = lowerHit && upperHit && _lowerValue == _upperValue;
        var gesture = new PointerGesture(identity, AttachmentVersion, _inputRevision, rootStamp, end, grab, thumb, chooseOnMove);
        _pointerGesture = gesture;
        if (lowerHit || upperHit) return true;
        int value = ResolvePointerValue(gesture, x, bounds);
        return ApplyPointerValue(gesture, value, continuationCurrent);
    }

    internal LogicalBounds GetPointerThumbBounds(LogicalBounds bounds, bool lower, double thumbSize) =>
        SliderTrackGeometry.ThumbBounds(bounds, lower ? _lowerValue : _upperValue,
            _minimum, _maximum, thumbSize);

    private End ChooseEnd(double x, double lower, double upper, bool lowerHit, bool upperHit)
    {
        if (lowerHit && upperHit) return _activeEnd;
        if (lowerHit) return End.Lower;
        if (upperHit) return End.Upper;
        if (lower == upper) return x < lower ? End.Lower : x > lower ? End.Upper : _activeEnd;
        double lowerDistance = Math.Abs(x - lower), upperDistance = Math.Abs(x - upper);
        return lowerDistance == upperDistance ? _activeEnd : lowerDistance < upperDistance ? End.Lower : End.Upper;
    }

    internal override bool IsPointerGestureCurrent(long identity, InputPressRootStamp rootStamp)
    {
        VerifyOwnerThread();
        return _pointerGesture is { } gesture && gesture.Identity == identity &&
            gesture.Stamp == rootStamp && IsCurrent(gesture);
    }
    internal override Control? ResolvePointerGestureTarget() => this;
    internal override long PointerInteractionRevision => _inputRevision;
    internal override long GetPointerGestureIdentity(long pressIdentity, long interactionGeneration) => interactionGeneration;

    internal override bool UpdatePointerGesture(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, double windowX, double windowY, LogicalBounds bounds, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || gesture is null || gesture.Identity != identity ||
            gesture.Stamp != currentRootStamp || !IsCurrent(gesture)) return false;
        int pointValue = ResolvePointerValue(gesture, x, bounds);
        if (!IsCurrent(gesture) || !continuationCurrent()) return false;
        SetActiveValue(gesture.ActiveEnd, pointValue, gesture);
        // Paint notifications from endpoint and value changes request their own redraw.
        return false;
    }

    internal override bool TryAdvancePointerGestureRevisions(long identity, InputPressRootStamp previousRootStamp,
        InputPressRootStamp currentRootStamp)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (gesture is null || gesture.Identity != identity || gesture.Stamp != previousRootStamp ||
            currentRootStamp.FocusRevision != previousRootStamp.FocusRevision ||
            currentRootStamp.InputRevision != unchecked(previousRootStamp.InputRevision + 1) || !IsCurrent(gesture)) return false;
        gesture.Stamp = currentRootStamp;
        return true;
    }

    internal override bool PreparePointerGestureRelease(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, double windowX, double windowY, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        PointerGesture? g = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || g is null || g.Identity != identity || g.Stamp != currentRootStamp || !IsCurrent(g)) return false;
        int value = ResolvePointerValue(g, x, bounds);
        _pendingRelease = new(identity, g.Attachment, g.Revision, g.ActiveEnd, value);
        _pointerGesture = null;
        return true;
    }

    internal override bool CompletePointerGesture(long identity, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PendingRelease? release = _pendingRelease;
        if (release is null || release.Identity != identity) return false;
        _pendingRelease = null;
        if (IsDisposed || !IsAttached || AttachmentVersion != release.Attachment || _inputRevision != release.Revision || !continuationCurrent()) return false;
        SetActiveValue(release.ActiveEnd, release.Value);
        return true;
    }

    internal override void CancelPointerGesture(long identity)
    {
        VerifyOwnerThread();
        if (_pointerGesture?.Identity == identity) _pointerGesture = null;
        if (_pendingRelease?.Identity == identity) _pendingRelease = null;
    }

    private int ResolvePointerValue(PointerGesture gesture, double x, LogicalBounds bounds)
    {
        int value = SliderTrackGeometry.ValueFromPoint(x - gesture.GrabOffset + gesture.ThumbSize / 2,
            bounds, gesture.ThumbSize, _minimum, _maximum,
            gesture.ActiveEnd == End.Lower ? _lowerValue : _upperValue);
        if (gesture.ChooseEndOnMove && value != _lowerValue)
        {
            gesture.ActiveEnd = value < _lowerValue ? End.Lower : End.Upper;
            gesture.ChooseEndOnMove = false;
            _activeEnd = gesture.ActiveEnd;
            NotifyChanged(UiChangeKind.Paint);
        }
        return value;
    }

    private bool ApplyPointerValue(PointerGesture gesture, int value, Func<bool> continuationCurrent)
    {
        if (!IsCurrent(gesture) || !continuationCurrent()) return false;
        SetActiveValue(gesture.ActiveEnd, value, gesture);
        return ReferenceEquals(_pointerGesture, gesture) && IsCurrent(gesture) && continuationCurrent();
    }

    private bool SetActiveValue(End end, int value, PointerGesture? gesture = null)
    {
        int lower = end == End.Lower ? Math.Clamp(value, _minimum, _upperValue) : _lowerValue;
        int upper = end == End.Upper ? Math.Clamp(value, _lowerValue, _maximum) : _upperValue;
        return ApplySelectionChange(lower, upper, gesture);
    }

    private bool ApplySelectionChange(int lower, int upper, PointerGesture? gesture = null)
    {
        if (_lowerValue == lower && _upperValue == upper) return false;
        SetCommittedSelection(lower, upper);
        BumpInputRevision();
        if (gesture is not null) gesture.Revision = _inputRevision;
        NotifyChanged(UiChangeKind.Paint);
        PublishSelectionChanged(lower, upper);
        return true;
    }

    /// <summary>Handles keyboard input for the active range end.</summary>
    /// <param name="input">The key and modifier state routed to the focused slider.</param>
    /// <returns><see langword="true"/> for a recognised unmodified key, including at a limit. Otherwise <see langword="false"/>.</returns>
    /// <remarks>Up selects the upper end for subsequent value keys. Down selects the lower end. Left and Right adjust the active end by <see cref="SmallChange"/>, Page Down and Page Up by <see cref="LargeChange"/>, and Home and End move it to its current legal limit. The lower end cannot pass the upper end.</remarks>
    protected override bool OnNavigationKey(ControlNavigationKeyInput input)
    {
        VerifyOwnerThread();
        if (input.Shift || input.Control || input.Alt || input.Super) return false;
        if (input.Key is not (ControlNavigationKey.Left or ControlNavigationKey.Right or ControlNavigationKey.Up or
            ControlNavigationKey.Down or ControlNavigationKey.PageUp or ControlNavigationKey.PageDown or
            ControlNavigationKey.Home or ControlNavigationKey.End)) return false;

        if (input.Key == ControlNavigationKey.Up)
        {
            _activeEnd = End.Upper;
            NotifyChanged(UiChangeKind.Paint);
            return true;
        }
        if (input.Key == ControlNavigationKey.Down)
        {
            _activeEnd = End.Lower;
            NotifyChanged(UiChangeKind.Paint);
            return true;
        }

        long amount = input.Key switch
        {
            ControlNavigationKey.Left => -(long)_smallChange,
            ControlNavigationKey.Right => _smallChange,
            ControlNavigationKey.PageDown => -(long)_largeChange,
            ControlNavigationKey.PageUp => _largeChange,
            _ => 0
        };
        int current = _activeEnd == End.Lower ? _lowerValue : _upperValue;
        int minimum = _activeEnd == End.Lower ? _minimum : _lowerValue;
        int maximum = _activeEnd == End.Lower ? _upperValue : _maximum;
        int next = input.Key switch
        {
            ControlNavigationKey.Home => minimum,
            ControlNavigationKey.End => maximum,
            _ => (int)Math.Clamp((long)current + amount, minimum, maximum)
        };
        SetActiveValue(_activeEnd, next);
        return true;
    }

    internal override MovementRepeatTarget GetMovementRepeatTarget(Control focusedPart, EditorKey key) =>
        key is EditorKey.Left or EditorKey.Right or EditorKey.PageUp or EditorKey.PageDown
            ? MovementRepeatTarget.FocusedPart : MovementRepeatTarget.None;
    private bool IsCurrent(PointerGesture gesture) => ReferenceEquals(_pointerGesture, gesture) && !IsDisposed && IsAttached &&
        AttachmentVersion == gesture.Attachment && _inputRevision == gesture.Revision && EffectiveThumbSize == gesture.ThumbSize;

    internal override void ReleaseOwnedResources() { _pointerGesture = null; _pendingRelease = null; _selectionChanged = null; }
}

/// <summary>Captures both values published by a <see cref="RangeSlider.SelectionChanged"/> event.</summary>
public sealed class RangeSliderSelectionChangedEventArgs(int lowerValue, int upperValue) : EventArgs
{
    /// <summary>Gets the lower value published by the event.</summary>
    public int LowerValue { get; } = lowerValue;
    /// <summary>Gets the upper value published by the event.</summary>
    public int UpperValue { get; } = upperValue;
}
