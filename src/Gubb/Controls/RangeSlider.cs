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
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool HandlesDocumentPageNavigation => true;

    private double EffectiveThumbSize => TryGetEffectiveStyle(StyleProperties.SliderThumbSize, out EffectiveStyle<double> value)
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
        if (IsFocused)
        {
            contribution.Add(FrameworkStyleDefaults.SliderFocusOutline);
            contribution.Add(FrameworkStyleDefaults.SliderFocusOutlineOffset);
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
    /// <summary>Gets the current lower end of the selection.</summary>
    public int LowerValue
    {
        get { VerifyOwnerThread(); return _lowerValue; }
        set { VerifyOwnerThread(); SetSelection(Math.Clamp(value, _minimum, _upperValue), _upperValue); }
    }
    /// <summary>Gets the current upper end of the selection.</summary>
    public int UpperValue
    {
        get { VerifyOwnerThread(); return _upperValue; }
        set { VerifyOwnerThread(); SetSelection(_lowerValue, Math.Clamp(value, _lowerValue, _maximum)); }
    }

    /// <summary>Gets or sets the positive step used by arrow-key adjustments.</summary>
    public int SmallChange
    {
        get { VerifyOwnerThread(); return _smallChange; }
        set { VerifyOwnerThread(); if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value)); if (_smallChange == value) return; _smallChange = value; BumpInputRevision(); }
    }
    /// <summary>Gets or sets the positive step used by page-key adjustments.</summary>
    public int LargeChange
    {
        get { VerifyOwnerThread(); return _largeChange; }
        set { VerifyOwnerThread(); if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value)); if (_largeChange == value) return; _largeChange = value; BumpInputRevision(); }
    }

    /// <summary>Sets inclusive bounds and clamps both selection ends before publishing one change event.</summary>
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
    /// <exception cref="ArgumentOutOfRangeException">The lower value exceeds the upper value.</exception>
    public void SetSelection(int lower, int upper)
    {
        VerifyOwnerThread();
        if (lower > upper) throw new ArgumentOutOfRangeException(nameof(lower), "The lower value must not exceed the upper value.");
        lower = Math.Clamp(lower, _minimum, _maximum);
        upper = Math.Clamp(upper, _minimum, _maximum);
        ApplySelectionChange(lower, upper);
    }

    /// <summary>Occurs once after a changed pair has been published.</summary>
    public event EventHandler<RangeSliderSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectionChanged"/> after the new pair is available.</summary>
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
        RgbColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> colour)
            ? colour.Value : FrameworkStyleDefaults.Foreground;
        RgbColor track = TryGetEffectiveStyle(StyleProperties.SliderTrackColor, out EffectiveStyle<RgbColor> trackColour)
            ? trackColour.Value : StyleProperties.SliderTrackColor.InitialValue;
        RgbColor focus = TryGetEffectiveStyle(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> focusColour)
            ? focusColour.Value : FrameworkStyleDefaults.SliderFocusOutlineColorValue;
        (RgbColor? top, RgbColor? bottom) = DrawingStyleCapture.CaptureCompiledSliderTrackEdges(this);
        return new RangeSliderDrawing(_lowerValue, _upperValue, _minimum, _maximum, (int)_activeEnd,
            foreground, track, focus, DrawingStyleCapture.CaptureRangeThumbImage(this, StyleProperties.RangeThumbImage),
            top, bottom, EffectiveThumbSize,
            EffectiveTrackThickness, IsFocused);
    }

    internal override bool BeginPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        LogicalBounds bounds, Func<bool> continuationCurrent, PointerClickInfo? clickInfo = null,
        bool extendSelection = false, LogicalBounds? clip = null)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not null || IsDisposed || !IsAttached || !double.IsFinite(x) || !double.IsFinite(y)) return false;
        _pendingRelease = null;
        double thumb = EffectiveThumbSize;
        double lowerX = bounds.X + SliderTrackGeometry.ThumbCentre(_lowerValue, _minimum, _maximum, bounds.Width, thumb);
        double upperX = bounds.X + SliderTrackGeometry.ThumbCentre(_upperValue, _minimum, _maximum, bounds.Width, thumb);
        double top = bounds.Y + Math.Max(0, (bounds.Height - thumb) / 2);
        bool lowerHit = InsideThumb(x, y, lowerX, top, thumb, bounds.Height);
        bool upperHit = InsideThumb(x, y, upperX, top, thumb, bounds.Height);
        End end = ChooseEnd(x, lowerX, upperX, lowerHit, upperHit);
        double centre = end == End.Lower ? lowerX : upperX;
        double grab = lowerHit || upperHit ? x - (centre - thumb / 2) : thumb / 2;
        _activeEnd = end;
        NotifyChanged(UiChangeKind.Paint);
        bool chooseOnMove = lowerHit && upperHit && _lowerValue == _upperValue;
        var gesture = new PointerGesture(identity, AttachmentVersion, _inputRevision, rootStamp, end, grab, thumb, chooseOnMove);
        _pointerGesture = gesture;
        return (lowerHit || upperHit) || ApplyPointerValue(gesture,
            SliderTrackGeometry.ValueFromPoint(x, bounds, thumb, _minimum, _maximum, end == End.Lower ? _lowerValue : _upperValue), continuationCurrent);
    }

    private static bool InsideThumb(double x, double y, double centre, double top, double size, double height) =>
        x >= centre - size / 2 && x <= centre + size / 2 && y >= top && y <= top + Math.Min(size, height);

    private End ChooseEnd(double x, double lower, double upper, bool lowerHit, bool upperHit)
    {
        if (lowerHit && upperHit) return _activeEnd;
        if (lowerHit) return End.Lower;
        if (upperHit) return End.Upper;
        if (lower == upper) return x < lower ? End.Lower : x > lower ? End.Upper : _activeEnd;
        double lowerDistance = Math.Abs(x - lower), upperDistance = Math.Abs(x - upper);
        return lowerDistance == upperDistance ? _activeEnd : lowerDistance < upperDistance ? End.Lower : End.Upper;
    }

    internal override bool IsPointerGestureCurrent(long identity, InputPressRootStamp rootStamp) =>
        CheckCurrentGesture(identity, rootStamp);
    private bool CheckCurrentGesture(long identity, InputPressRootStamp rootStamp)
    {
        VerifyOwnerThread();
        return _pointerGesture is { } g && g.Identity == identity && g.Stamp == rootStamp && IsCurrent(g);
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
        return BeginPointerGesture(identity, rootStamp, x, y, currentBounds, gestureCurrent,
            clickInfo, extendSelection, clip) && gestureCurrent();
    }

    internal override bool UpdatePointerGesture(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds bounds, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || gesture is null || gesture.Identity != identity ||
            gesture.Stamp != currentRootStamp || !IsCurrent(gesture)) return false;
        int pointValue = SliderTrackGeometry.ValueFromPoint(x - gesture.GrabOffset + gesture.ThumbSize / 2,
            bounds, gesture.ThumbSize, _minimum, _maximum, gesture.ActiveEnd == End.Lower ? _lowerValue : _upperValue);
        if (gesture.ChooseEndOnMove && pointValue != _lowerValue)
        {
            gesture.ActiveEnd = pointValue < _lowerValue ? End.Lower : End.Upper;
            gesture.ChooseEndOnMove = false;
            _activeEnd = gesture.ActiveEnd;
            NotifyChanged(UiChangeKind.Paint);
        }
        return ApplyPointerValue(gesture, pointValue, continuationCurrent);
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
        double x, double y, LogicalBounds bounds)
    {
        VerifyOwnerThread();
        PointerGesture? g = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || g is null || g.Identity != identity || g.Stamp != currentRootStamp || !IsCurrent(g)) return false;
        int value = SliderTrackGeometry.ValueFromPoint(x - g.GrabOffset + g.ThumbSize / 2, bounds, g.ThumbSize, _minimum, _maximum,
            g.ActiveEnd == End.Lower ? _lowerValue : _upperValue);
        if (g.ChooseEndOnMove && value != _lowerValue)
        {
            g.ActiveEnd = value < _lowerValue ? End.Lower : End.Upper;
            g.ChooseEndOnMove = false;
            _activeEnd = g.ActiveEnd;
            NotifyChanged(UiChangeKind.Paint);
        }
        _pendingRelease = new(identity, g.Attachment, g.Revision, g.ActiveEnd, value);
        _pointerGesture = null;
        return true;
    }

    internal override bool PreparePointerInteractionRelease(long identity, long interactionGeneration,
        long sourceInputRevision, InputPressRootStamp rootStamp, double x, double y, LogicalBounds bounds,
        Func<bool> rootAdmission) => double.IsFinite(x) && double.IsFinite(y) && identity == interactionGeneration &&
        rootStamp.InputRevision == unchecked(sourceInputRevision + 1) && rootAdmission() &&
        PreparePointerGestureRelease(identity, rootStamp, x, y, bounds);

    internal override bool CompletePointerInteractionRelease(long identity, double x, double y,
        long pressInteractionGeneration, LogicalBounds? currentWordBounds, Func<bool> completionCurrent) =>
        CompletePointerGesture(identity, () => identity == pressInteractionGeneration && completionCurrent());

    internal override bool CompletePointerGesture(long identity, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PendingRelease? release = _pendingRelease;
        if (release is null || release.Identity != identity) return false;
        _pendingRelease = null;
        if (IsDisposed || !IsAttached || AttachmentVersion != release.Attachment || _inputRevision != release.Revision || !continuationCurrent()) return false;
        int oldValue = release.ActiveEnd == End.Lower ? _lowerValue : _upperValue;
        int peerValue = release.ActiveEnd == End.Lower ? _upperValue : _lowerValue;
        int nextValue = release.ActiveEnd == End.Lower
            ? Math.Clamp(release.Value, _minimum, peerValue)
            : Math.Clamp(release.Value, peerValue, _maximum);
        long expectedRevision = nextValue == oldValue ? release.Revision : unchecked(release.Revision + 1);
        return SetActiveValue(release.ActiveEnd, nextValue) && _inputRevision == expectedRevision;
    }

    internal override void CancelPointerGesture(long identity)
    {
        VerifyOwnerThread();
        if (_pointerGesture?.Identity == identity) _pointerGesture = null;
        if (_pendingRelease?.Identity == identity) _pendingRelease = null;
    }

    private bool ApplyPointerValue(PointerGesture gesture, int value, Func<bool> continuationCurrent)
    {
        if (!IsCurrent(gesture) || !continuationCurrent()) return false;
        int lower = gesture.ActiveEnd == End.Lower ? Math.Clamp(value, _minimum, _upperValue) : _lowerValue;
        int upper = gesture.ActiveEnd == End.Upper ? Math.Clamp(value, _lowerValue, _maximum) : _upperValue;
        if (_lowerValue != lower || _upperValue != upper)
        {
            ApplySelectionChange(lower, upper, gesture);
        }
        return ReferenceEquals(_pointerGesture, gesture) && IsCurrent(gesture) && continuationCurrent();
    }

    private bool SetActiveValue(End end, int value)
    {
        int lower = end == End.Lower ? Math.Clamp(value, _minimum, _upperValue) : _lowerValue;
        int upper = end == End.Upper ? Math.Clamp(value, _lowerValue, _maximum) : _upperValue;
        ApplySelectionChange(lower, upper);
        return true;
    }

    private void ApplySelectionChange(int lower, int upper, PointerGesture? gesture = null)
    {
        if (_lowerValue == lower && _upperValue == upper) return;
        SetCommittedSelection(lower, upper);
        BumpInputRevision();
        if (gesture is not null) gesture.Revision = _inputRevision;
        NotifyChanged(UiChangeKind.Paint);
        PublishSelectionChanged(lower, upper);
    }

    internal override bool HandleFocusedRangeKey(ControlCoordinator root, RangeControlKey key, bool isRepeat,
        bool shift, bool control, bool alt, bool super)
    {
        return ApplyFocusedKeyCommand(root, key, shift, control, alt, super);
    }

    private bool ApplyFocusedKeyCommand(ControlCoordinator root, RangeControlKey key,
        bool shift, bool control, bool alt, bool super)
    {
        VerifyOwnerThread();
        root.VerifyOwnerThreadForOwner();
        if (shift || control || alt || super || key is not (RangeControlKey.Left or RangeControlKey.Right or RangeControlKey.Up or RangeControlKey.Down or RangeControlKey.PageUp or RangeControlKey.PageDown or RangeControlKey.Home or RangeControlKey.End) || !root.IsFocusedControlForOwner(this) || !root.IsCollectionNavigationEntryAvailableForOwner(this)) return false;
        if (key == RangeControlKey.Up) { _activeEnd = End.Upper; NotifyChanged(UiChangeKind.Paint); return true; }
        if (key == RangeControlKey.Down) { _activeEnd = End.Lower; NotifyChanged(UiChangeKind.Paint); return true; }
        long amount = key switch
        {
            RangeControlKey.Left => -(long)_smallChange, RangeControlKey.Right => _smallChange,
            RangeControlKey.PageDown => -(long)_largeChange, RangeControlKey.PageUp => _largeChange, _ => 0
        };
        int current = _activeEnd == End.Lower ? _lowerValue : _upperValue;
        int minimum = _activeEnd == End.Lower ? _minimum : _lowerValue;
        int maximum = _activeEnd == End.Lower ? _upperValue : _maximum;
        int next = key switch { RangeControlKey.Home => minimum, RangeControlKey.End => maximum, _ => (int)Math.Clamp((long)current + amount, minimum, maximum) };
        return SetActiveValue(_activeEnd, next);
    }

    internal override bool HandleDocumentPageNavigation(ControlCoordinator coordinator, EditorKey key,
        bool shift, bool control, bool alt, bool super) => !shift && !control && !alt && !super &&
        (key is EditorKey.PageUp or EditorKey.PageDown) && ApplyFocusedKeyCommand(coordinator,
            key == EditorKey.PageDown ? RangeControlKey.PageDown : RangeControlKey.PageUp, false, false, false, false);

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
