using Gubb.Styling;
using Gubb.Layout;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Themes;
using System.Text;

namespace Gubb.Ui;

/// <summary>An element can be styled and can contain elements or text runs.</summary>
public class UiElement : UiNode
{
    internal sealed record LocalStyleMutationBatch(UiElement Element, int? StartOwnerThreadId, long StartAttachmentVersion,
        UiElement? StartParent, long StartParentLinkRevision, int? EndOwnerThreadId, long EndAttachmentVersion,
        UiElement? EndParent, long EndParentLinkRevision, long StartRevision, long EndRevision,
        IReadOnlyList<LocalStyleMutation> Mutations, int MutationCount);

    internal sealed class LocalGeometryStyleNotification(UiElement origin, IReadOnlyList<LocalStyleMutationBatch> batches,
        SplitContainer? split = null, int? ownerThreadId = null, long attachmentVersion = 0,
        UiElement? parent = null, long parentLinkRevision = 0, long configurationBefore = 0,
        long configurationAfter = 0, SplitOrientation orientation = default, bool? complete = null,
        IReadOnlyList<LocalStyleMutationBatch>? splitBatches = null)
    {
        internal UiElement Origin { get; } = origin;
        internal IReadOnlyList<LocalStyleMutationBatch> Batches { get; } = batches;
        internal IReadOnlyList<LocalStyleMutationBatch> SplitBatches { get; } = splitBatches ??
            (split is null ? Array.Empty<LocalStyleMutationBatch>() : batches);
        internal SplitContainer? Split { get; } = split;
        internal int? OwnerThreadId { get; } = ownerThreadId;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal UiElement? Parent { get; } = parent;
        internal long ParentLinkRevision { get; } = parentLinkRevision;
        internal long ConfigurationBefore { get; } = configurationBefore;
        internal long ConfigurationAfter { get; } = configurationAfter;
        internal SplitOrientation Orientation { get; } = orientation;
        internal bool IsComplete { get; private set; } = complete ?? split is null;
        internal void Complete() => IsComplete = true;
    }

    private string? _tag;
    private string? _id;
    private int _tableColumnSpan = 1;
    private int _tableRowSpan = 1;
    private readonly HashSet<string> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<object, IEffectiveStyle> _effective = new(ReferenceEqualityComparer.Instance);
    private EffectiveStyle<double>? _radiusPresentation;
    private RadiusTransitionRecord _radiusTransition;
    private double _committedRadiusTarget;
    private StyleSource _committedRadiusSource;
    private bool _hasCommittedRadiusTarget;
    private EffectiveStyle<RgbaColor?>? _backgroundPresentation;
    private BackgroundColorTransitionRecord _backgroundTransition;
    private RgbaColor? _committedBackgroundTarget;
    private StyleSource _committedBackgroundSource;
    private bool _hasCommittedBackgroundTarget;
    private bool _backgroundColorCascadeImportant;
    private bool _committedBackgroundImportant;
    private bool _hovered, _active, _focused, _enabled = true;
    internal string? AuthoredMenuLayoutRole { get; set; }
    private long _disableRevision;
    private long _dragEligibilityRevision;
    private OverflowMode _committedOverflowY;
    private OverflowMode _committedOverflowX;
    private bool _hasCompletedScrollLayout;
    private double _scrollExtentX, _scrollExtentY, _scrollViewportWidth, _scrollViewportHeight, _scrollOffsetX, _scrollOffsetY, _candidateScrollOffsetX, _candidateScrollOffsetY;
    private bool _hasCandidateScrollOffsetX, _hasCandidateScrollOffsetY;
    private List<LocalStyleMutation>? _localStyleMutationCapture;
    private long _localStyleMutationCaptureStart;
    private int? _localStyleCaptureOwnerThreadId;
    private long _localStyleCaptureAttachment;
    private UiElement? _localStyleCaptureParent;
    private long _localStyleCaptureParentLinkRevision;
    private LocalGeometryStyleNotification? _activeLocalGeometryStyleNotification;
    private bool _activeLocalGeometryStyleNotificationPoisoned;
    private LocalStyleMutation? _pendingNotifyingLocalStyleMutation;

    public UiElement()
    {
        InlineStyle.SetOwner(OnStyleChanged, VerifyOwnerThread);
        LocalStyle.SetOwner(OnStyleChanged, VerifyOwnerThread, OnLocalStyleValueChanged, this is Label, OnLocalStyleMutationChanged);
    }

    public string? Tag { get { VerifyOwnerThread(); return _tag; } set { VerifyOwnerThread(); if (_tag == value) return; _tag = value; NotifyChanged(UiChangeKind.Style); } }
    public string? Id
    {
        get { VerifyOwnerThread(); return _id; }
        set
        {
            VerifyOwnerThread();
            if (_id == value) return;
            UiNode.ValidateIdChange(this, value);
            _id = value;
            NotifyChanged(UiChangeKind.Style);
        }
    }
    public IReadOnlyCollection<string> Classes { get { VerifyOwnerThread(); return Array.AsReadOnly(_classes.ToArray()); } }
    internal bool HasClass(string className) { VerifyOwnerThread(); return _classes.Contains(className); }
    internal bool HasClassAsciiIgnoreCase(string className)
    {
        VerifyOwnerThread();
        foreach (var candidate in _classes)
            if (AsciiEquals(candidate.AsSpan(), className.AsSpan())) return true;
        return false;
    }
    private static bool AsciiEquals(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
        {
            var a = left[i]; var b = right[i];
            if (a is >= 'A' and <= 'Z') a = (char)(a + ('a' - 'A'));
            if (b is >= 'A' and <= 'Z') b = (char)(b + ('a' - 'A'));
            if (a != b) return false;
        }
        return true;
    }
    public InlineStyle InlineStyle { get; } = new();
    public LocalStyle LocalStyle { get; } = new();
    public bool IsHovered { get { VerifyOwnerThread(); return _hovered; } }
    public bool IsActive { get { VerifyOwnerThread(); return _active; } }
    public bool IsFocused { get { VerifyOwnerThread(); return _focused; } }
    public bool IsEnabled
    {
        get { VerifyOwnerThread(); return _enabled; }
        set
        {
            VerifyOwnerThread();
            if (_enabled == value) return;
            bool previous = _enabled;
            _enabled = value;
            // Record retirement before enable-change callbacks can re-enter input.
            if (previous && !value) unchecked { _disableRevision++; }
            OnEnabledChanged(previous, value);
            NotifyChanged(UiChangeKind.State);
        }
    }
    internal long DisableRevision => _disableRevision;
    internal long DragEligibilityRevision => _dragEligibilityRevision;
    /// <summary>Gets or sets the number of consecutive fixed table columns occupied by a cell, column or column group.</summary>
    public int TableColumnSpan
    {
        get { VerifyOwnerThread(); return _tableColumnSpan; }
        set
        {
            VerifyOwnerThread();
            if (value is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(value), "A table cell, column or column group span must be between 1 and 1000.");
            if (_tableColumnSpan == value) return;
            _tableColumnSpan = value;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    /// <summary>Gets or sets the requested number of consecutive table rows occupied by a cell.</summary>
    public int TableRowSpan
    {
        get { VerifyOwnerThread(); return _tableRowSpan; }
        set
        {
            VerifyOwnerThread();
            if (value is < 1 or > 65534) throw new ArgumentOutOfRangeException(nameof(value), "A table cell row span must be between 1 and 65534.");
            if (_tableRowSpan == value) return;
            _tableRowSpan = value;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    /// <summary>Gets the vertical scroll offset from the most recently completed layout.</summary>
    public double ScrollOffsetY { get { VerifyOwnerThread(); return _scrollOffsetY; } }
    /// <summary>Gets the horizontal scroll offset from the most recently completed layout.</summary>
    public double ScrollOffsetX { get { VerifyOwnerThread(); return _scrollOffsetX; } }

    /// <summary>Moves this element's supported vertical overflow area by logical pixels.</summary>
    public void ScrollBy(double distance)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(distance) || !_hasCompletedScrollLayout || _committedOverflowY != OverflowMode.Auto) return;
        double current = _hasCandidateScrollOffsetY ? _candidateScrollOffsetY : _scrollOffsetY;
        _candidateScrollOffsetY = Math.Clamp(current + distance, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight));
        _hasCandidateScrollOffsetY = true;
        NotifyChanged(UiChangeKind.Layout);
    }

    /// <summary>Moves this element's supported overflow area by logical pixels.</summary>
    public void ScrollBy(double dx, double dy)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !_hasCompletedScrollLayout) return;
        bool x = _committedOverflowX == OverflowMode.Auto, y = _committedOverflowY == OverflowMode.Auto;
        if (!x && !y) return;
        double nextX = x ? Math.Clamp((_hasCandidateScrollOffsetX ? _candidateScrollOffsetX : _scrollOffsetX) + dx, 0, Math.Max(0, _scrollExtentX - _scrollViewportWidth)) : 0;
        double nextY = y ? Math.Clamp((_hasCandidateScrollOffsetY ? _candidateScrollOffsetY : _scrollOffsetY) + dy, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight)) : 0;
        if (x) { _candidateScrollOffsetX = nextX; _hasCandidateScrollOffsetX = true; }
        if (y) { _candidateScrollOffsetY = nextY; _hasCandidateScrollOffsetY = true; }
        NotifyChanged(UiChangeKind.Layout);
    }

    /// <summary>Sets the vertical scroll offset in logical pixels.</summary>
    public void ScrollTo(double offset)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(offset) || !_hasCompletedScrollLayout || _committedOverflowY != OverflowMode.Auto) return;
        _candidateScrollOffsetY = Math.Clamp(offset, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight));
        _hasCandidateScrollOffsetY = true;
        NotifyChanged(UiChangeKind.Layout);
    }

    /// <summary>Sets this element's supported overflow offsets in logical pixels.</summary>
    public void ScrollTo(double x, double y)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(x) || !double.IsFinite(y) || !_hasCompletedScrollLayout) return;
        bool hasX = _committedOverflowX == OverflowMode.Auto, hasY = _committedOverflowY == OverflowMode.Auto;
        if (!hasX && !hasY) return;
        if (hasX) { _candidateScrollOffsetX = Math.Clamp(x, 0, Math.Max(0, _scrollExtentX - _scrollViewportWidth)); _hasCandidateScrollOffsetX = true; }
        if (hasY) { _candidateScrollOffsetY = Math.Clamp(y, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight)); _hasCandidateScrollOffsetY = true; }
        NotifyChanged(UiChangeKind.Layout);
    }

    internal bool HasCommittedAutoOverflow => _committedOverflowX == OverflowMode.Auto || _committedOverflowY == OverflowMode.Auto;
    internal double ScrollOffsetForLayout => _hasCandidateScrollOffsetY ? _candidateScrollOffsetY : _scrollOffsetY;
    internal double ScrollOffsetXForLayout => _hasCandidateScrollOffsetX ? _candidateScrollOffsetX : _scrollOffsetX;
    internal bool HasScrollOffsetXCandidate => _hasCandidateScrollOffsetX;
    internal void SetScrollOffsetXCandidateForLayout(double offset)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(offset)) return;
        _candidateScrollOffsetX = Math.Max(0, offset);
        _hasCandidateScrollOffsetX = true;
    }
    internal void ClearScrollOffsetXCandidateForLayout(double expectedOffset)
    {
        VerifyOwnerThread();
        if (_hasCandidateScrollOffsetX && _candidateScrollOffsetX == expectedOffset)
        {
            _candidateScrollOffsetX = 0;
            _hasCandidateScrollOffsetX = false;
        }
    }
    internal double CommittedScrollExtent => _scrollExtentY;
    internal double CommittedScrollExtentX => _scrollExtentX;
    internal double CommittedScrollViewportWidth => _scrollViewportWidth;
    internal double CommittedScrollViewportHeight => _scrollViewportHeight;
    internal bool CanScroll(double distance)
    {
        if (!double.IsFinite(distance) || distance == 0 || !_hasCompletedScrollLayout || _committedOverflowY != OverflowMode.Auto) return false;
        double current = _hasCandidateScrollOffsetY ? _candidateScrollOffsetY : _scrollOffsetY;
        double maximum = Math.Max(0, _scrollExtentY - _scrollViewportHeight);
        return distance < 0 ? current > 0 : current < maximum;
    }

    internal bool CanScroll(double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !_hasCompletedScrollLayout) return false;
        return CanScrollAxis(dx, _committedOverflowX, _hasCandidateScrollOffsetX ? _candidateScrollOffsetX : _scrollOffsetX, _scrollExtentX, _scrollViewportWidth) ||
            CanScrollAxis(dy, _committedOverflowY, _hasCandidateScrollOffsetY ? _candidateScrollOffsetY : _scrollOffsetY, _scrollExtentY, _scrollViewportHeight);
    }
    private static bool CanScrollAxis(double delta, OverflowMode mode, double current, double extent, double view) =>
        mode == OverflowMode.Auto && delta != 0 && (delta < 0 ? current > 0 : current < Math.Max(0, extent - view));

    internal void CommitScrollState(OverflowMode modeX, double extentX, double width, double offsetX, OverflowMode modeY, double extentY, double height, double offsetY)
    {
        VerifyOwnerThread();
        _committedOverflowX = modeX; _committedOverflowY = modeY;
        _hasCompletedScrollLayout = true;
        _scrollExtentX = modeX == OverflowMode.Auto ? Math.Max(0, extentX) : 0; _scrollViewportWidth = modeX == OverflowMode.Auto ? Math.Max(0, width) : 0;
        _scrollExtentY = modeY == OverflowMode.Auto ? Math.Max(0, extentY) : 0; _scrollViewportHeight = modeY == OverflowMode.Auto ? Math.Max(0, height) : 0;
        _scrollOffsetX = modeX == OverflowMode.Auto ? Math.Clamp(offsetX, 0, Math.Max(0, _scrollExtentX - _scrollViewportWidth)) : 0;
        _scrollOffsetY = modeY == OverflowMode.Auto ? Math.Clamp(offsetY, 0, Math.Max(0, _scrollExtentY - _scrollViewportHeight)) : 0;
        _candidateScrollOffsetX = _scrollOffsetX; _candidateScrollOffsetY = _scrollOffsetY;
        _hasCandidateScrollOffsetX = _hasCandidateScrollOffsetY = false;
    }

    internal void RollbackScrollCandidate()
    {
        _candidateScrollOffsetX = _scrollOffsetX; _candidateScrollOffsetY = _scrollOffsetY;
        _hasCandidateScrollOffsetX = _hasCandidateScrollOffsetY = false;
    }

    public bool AddClass(string className)
    {
        VerifyOwnerThread(); ValidateClassToken(className);
        if (!_classes.Add(className)) return false; NotifyChanged(UiChangeKind.Style); return true;
    }
    public bool RemoveClass(string className)
    {
        VerifyOwnerThread(); ValidateClassToken(className);
        if (!_classes.Remove(className)) return false; NotifyChanged(UiChangeKind.Style); return true;
    }
    public void SetClasses(IEnumerable<string> classNames)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(classNames);
        var next = new HashSet<string>(classNames, StringComparer.Ordinal);
        foreach (var className in next) ValidateClassToken(className);
        if (_classes.SetEquals(next)) return; _classes.Clear(); _classes.UnionWith(next); NotifyChanged(UiChangeKind.Style);
    }

    internal void SetState(bool? hovered = null, bool? active = null, bool? focused = null, bool? enabled = null)
    {
        VerifyOwnerThread();
        var changed = false;
        if (hovered is bool h && _hovered != h) { _hovered = h; changed = true; }
        if (active is bool a && _active != a) { _active = a; changed = true; }
        if (focused is bool f && _focused != f) { _focused = f; changed = true; }
        if (enabled is bool e && _enabled != e)
        {
            bool previous = _enabled;
            _enabled = e;
            if (previous && !e) unchecked { _disableRevision++; }
            changed = true;
        }
        if (changed) NotifyChanged(UiChangeKind.State);
    }

    public bool TryGetEffective<T>(StyleProperty<T> property, out EffectiveStyle<T> style)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(property);
        if (ReferenceEquals(property, StyleProperties.BorderRadius) && LocalStyle.TryGet(StyleProperties.BorderRadius, out double localRadius))
        { style = new EffectiveStyle<T>((T)(object)localRadius, new StyleSource(StyleOrigin.Local)); return true; }
        if (ReferenceEquals(property, StyleProperties.BorderRadius) && _radiusPresentation is { } radius)
        { style = new EffectiveStyle<T>((T)(object)radius.Value, radius.Source); return true; }
        if (ReferenceEquals(property, StyleProperties.BackgroundColor) && LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? localBackground))
        { style = new EffectiveStyle<T>((T)(object?)localBackground!, new StyleSource(StyleOrigin.Local)); return true; }
        if (ReferenceEquals(property, StyleProperties.BackgroundColor) && _backgroundPresentation is { } background)
        { style = new EffectiveStyle<T>((T)(object?)background.Value!, background.Source); return true; }
        if (_effective.TryGetValue(property, out var value))
        {
            if (ReferenceEquals(property, StyleProperties.Transition))
            {
                BorderRadiusTransition transition = value is EffectiveStyle<BorderRadiusTransition> typedTransition
                    ? typedTransition.Value
                    : (BorderRadiusTransition)value.ValueUntyped!;
                if (transition.TransitionsBackgroundColor)
                {
                    style = new EffectiveStyle<T>((T)(object)BorderRadiusTransition.None, value.Source);
                    return true;
                }
            }
            if (value is EffectiveStyle<T> typedStyle) { style = typedStyle; return true; }
            style = new EffectiveStyle<T>((T)value.ValueUntyped!, value.Source);
            return true;
        }
        style = default; return false;
    }

    internal bool TryGetEffectiveBoxed(object property, out IEffectiveStyle value)
    {
        if (ReferenceEquals(property, StyleProperties.BorderRadius) && LocalStyle.TryGet(StyleProperties.BorderRadius, out double localRadius))
        { value = new EffectiveStyle<double>(localRadius, new StyleSource(StyleOrigin.Local)); return true; }
        if (ReferenceEquals(property, StyleProperties.BorderRadius) && _radiusPresentation is { } radius)
        { value = radius; return true; }
        if (ReferenceEquals(property, StyleProperties.BackgroundColor) && LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? localBackground))
        { value = new EffectiveStyle<RgbaColor?>(localBackground, new StyleSource(StyleOrigin.Local)); return true; }
        if (ReferenceEquals(property, StyleProperties.BackgroundColor) && _backgroundPresentation is { } background)
        { value = background; return true; }
        if (ReferenceEquals(property, StyleProperties.Transition) && _effective.TryGetValue(property, out var rawTransition) &&
            ((BorderRadiusTransition)rawTransition.ValueUntyped!).TransitionsBackgroundColor)
        { value = new EffectiveStyle<BorderRadiusTransition>(BorderRadiusTransition.None, rawTransition.Source); return true; }
        return TryGetUnderlyingEffectiveBoxed(property, out value);
    }
    internal bool TryGetUnderlyingEffectiveBoxed(object property, out IEffectiveStyle value)
    {
        if (_effective.TryGetValue(property, out var boxed)) { value = boxed; return true; }
        value = default!; return false;
    }
    internal void SetEffectiveUntyped(IStyleProperty property, IEffectiveStyle value)
    {
        bool hadPrevious = _effective.TryGetValue(property, out IEffectiveStyle? previous);
        bool changed = !hadPrevious || previous is null || !Equals(previous.ValueUntyped, value.ValueUntyped);
        if (changed && (ReferenceEquals(property, StyleProperties.Visibility) && Equals(value.ValueUntyped, VisibilityMode.Hidden) ||
            ReferenceEquals(property, LayoutProperties.Display) && Equals(value.ValueUntyped, LayoutDisplay.None)))
            unchecked { _dragEligibilityRevision++; }
        _effective[property] = value;
    }
    internal bool TryGetEffectiveUntyped(object property, out IEffectiveStyle result)
    {
        return TryGetEffectiveBoxed(property, out result);
    }

    internal bool TryGetBorderRadiusTarget(out EffectiveStyle<double> value)
    {
        if (_effective.TryGetValue(StyleProperties.BorderRadius, out var boxed))
        { value = new EffectiveStyle<double>((double)boxed.ValueUntyped!, boxed.Source); return true; }
        value = default; return false;
    }

    internal readonly record struct RadiusPresentationCandidate(bool HasTarget, double Target, StyleSource Source,
        RadiusTransitionRecord Transition, EffectiveStyle<double>? Presentation);

    internal readonly record struct RadiusTransitionRecord(bool Active, double StartValue, double EndValue, double ReverseTarget,
        double ReversingFactor, long StartTimestamp, double DurationSeconds, TransitionEasing Easing, bool Completed, double CompletedTarget);

    internal StyleSource CommittedBorderRadiusSource => _committedRadiusSource;
    internal bool HasCommittedBorderRadius => _hasCommittedRadiusTarget;

    internal RadiusPresentationCandidate BuildBorderRadiusCandidate(double beforeValue, long timestamp, bool rendered,
        double? inheritedPresentation)
    {
        if (!TryGetBorderRadiusTarget(out var rawTarget)) return default;
        double to = rawTarget.Value;
        StyleSource source = rawTarget.Source;
        if (!rendered) return new(false, to, source, default, null);
        if (LocalStyle.TryGet(StyleProperties.BorderRadius, out double localValue))
            return new(true, localValue, new StyleSource(StyleOrigin.Local), default,
                new EffectiveStyle<double>(localValue, new StyleSource(StyleOrigin.Local)));

        BorderRadiusTransition declaration = _effective.TryGetValue(StyleProperties.Transition, out var transitionValue)
            ? (BorderRadiusTransition)transitionValue.ValueUntyped! : BorderRadiusTransition.Default;
        if (declaration.Kind == BorderRadiusTransitionKind.None || declaration.TransitionsBackgroundColor)
            return BaseCandidate(to, source, default, inheritedPresentation);

        double duration = declaration.IsTimed ? declaration.DurationSeconds : 0;
        bool targetChanged = !_hasCommittedRadiusTarget || _committedRadiusTarget != to;
        RadiusTransitionRecord state = _radiusTransition;
        if (state.Active && IsExpired(state, timestamp))
            state = new(false, 0, 0, 0, 1, timestamp, 0, declaration.Easing, true, _committedRadiusTarget);
        if (!targetChanged)
        {
            if (state.Active)
            {
                return new(true, to, source, state, new EffectiveStyle<double>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
            }
            if (state.Completed && state.CompletedTarget == to)
                return BaseCandidate(to, source, state, inheritedPresentation);
            if (_hasCommittedRadiusTarget && beforeValue != to && duration > 0)
                return StartCandidate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
            return BaseCandidate(to, source, state, inheritedPresentation);
        }

        if (state.Active)
        {
            double current = Sample(state, timestamp);
            if (current == to) return BaseCandidate(to, source, default, inheritedPresentation);
            if (duration <= 0) return BaseCandidate(to, source, default, inheritedPresentation);
            if (to == state.ReverseTarget)
            {
                double progress = EasedProgress(state, timestamp);
                double factor = Math.Clamp(Math.Abs(progress * state.ReversingFactor + 1 - state.ReversingFactor), 0, 1);
                if (factor == 0 || duration == 0) return BaseCandidate(to, source, default, inheritedPresentation);
                return StartCandidate(current, to, state.EndValue, factor, duration * factor, timestamp, declaration.Easing, source);
            }
            return StartCandidate(current, to, current, 1, duration, timestamp, declaration.Easing, source);
        }
        if (state.Completed && state.CompletedTarget == to)
            return BaseCandidate(to, source, state, inheritedPresentation);
        if (beforeValue == to || duration <= 0)
            return BaseCandidate(to, source, default, inheritedPresentation);
        return StartCandidate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
    }

    internal RadiusPresentationCandidate BuildBorderRadiusAdvance(long timestamp, double? inheritedPresentation)
    {
        if (!_hasCommittedRadiusTarget) return default;
        if (_radiusTransition.Active)
        {
            if (IsExpired(_radiusTransition, timestamp))
            {
                var completed = new RadiusTransitionRecord(false, 0, 0, 0, 1, timestamp, 0, _radiusTransition.Easing, true, _committedRadiusTarget);
                return BaseCandidate(_committedRadiusTarget, _committedRadiusSource, completed, inheritedPresentation);
            }
            return new(true, _committedRadiusTarget, _committedRadiusSource, _radiusTransition,
                new EffectiveStyle<double>(Sample(_radiusTransition, timestamp), new StyleSource(StyleOrigin.Transition)));
        }
        return BaseCandidate(_committedRadiusTarget, _committedRadiusSource, _radiusTransition, inheritedPresentation);
    }

    internal void CommitBorderRadiusCandidate(RadiusPresentationCandidate candidate)
    {
        if (!candidate.HasTarget)
        {
            _radiusTransition = default;
            _hasCommittedRadiusTarget = false;
            _radiusPresentation = null;
            return;
        }
        _committedRadiusTarget = candidate.Target;
        _committedRadiusSource = candidate.Source;
        _radiusTransition = candidate.Transition;
        _hasCommittedRadiusTarget = true;
        _radiusPresentation = candidate.Presentation;
    }

    internal void CommitBorderRadiusAdvance(RadiusPresentationCandidate candidate)
    {
        if (!candidate.HasTarget) return;
        _radiusTransition = candidate.Transition;
        _radiusPresentation = candidate.Presentation;
    }

    internal bool HasActiveBorderRadiusTransition => _radiusTransition.Active;

    internal bool TryGetBackgroundColorTarget(out EffectiveStyle<RgbaColor?> value)
    {
        if (_effective.TryGetValue(StyleProperties.BackgroundColor, out var boxed))
        { value = new EffectiveStyle<RgbaColor?>((RgbaColor?)boxed.ValueUntyped, boxed.Source); return true; }
        value = default;
        return false;
    }

    internal bool HasCommittedBackgroundColor => _hasCommittedBackgroundTarget;
    internal StyleSource CommittedBackgroundColorSource => _committedBackgroundSource;
    internal void SetBackgroundColorCascadeImportant(bool important) => _backgroundColorCascadeImportant = important;

    internal readonly record struct BackgroundColorPresentationCandidate(bool HasTarget, RgbaColor? Target, StyleSource Source,
        BackgroundColorTransitionRecord Transition, EffectiveStyle<RgbaColor?>? Presentation, bool BackgroundImportant = false);

    internal readonly record struct BackgroundColorTransitionRecord(bool Active, RgbaColor? StartValue, RgbaColor? EndValue,
        RgbaColor? ReverseTarget, double ReversingFactor, long StartTimestamp, double DurationSeconds, TransitionEasing Easing, bool Completed,
        RgbaColor? CompletedTarget, BackgroundColorKeyframeAnimation? Animation);

    internal BackgroundColorPresentationCandidate BuildBackgroundColorCandidate(RgbaColor? beforeValue, long timestamp,
        bool rendered, EffectiveStyle<RgbaColor?>? inheritedPresentation)
        => BuildBackgroundColorCandidateCore(beforeValue, timestamp, rendered, inheritedPresentation) with
        { BackgroundImportant = _backgroundColorCascadeImportant };

    private BackgroundColorPresentationCandidate BuildBackgroundColorCandidateCore(RgbaColor? beforeValue, long timestamp,
        bool rendered, EffectiveStyle<RgbaColor?>? inheritedPresentation)
    {
        if (!TryGetBackgroundColorTarget(out var rawTarget)) return default;
        RgbaColor? to = rawTarget.Value;
        StyleSource source = rawTarget.Source;
        if (!rendered) return new(false, to, source, default, null);
        if (LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? localValue))
        {
            var localSource = new StyleSource(StyleOrigin.Local);
            return new(true, localValue, localSource, default, new EffectiveStyle<RgbaColor?>(localValue, localSource));
        }

        BackgroundColorKeyframeAnimation? animation = _effective.TryGetValue(StyleProperties.BackgroundAnimation, out var animationValue)
            ? (BackgroundColorKeyframeAnimation?)animationValue.ValueUntyped : null;
        if (animation is { } keyframes)
        {
            BackgroundColorPresentationCandidate KeyframeCandidate(BackgroundColorTransitionRecord state) =>
                _backgroundColorCascadeImportant
                    ? BaseBackgroundCandidate(to, source, state, inheritedPresentation)
                    : new(true, to, source, state,
                        new EffectiveStyle<RgbaColor?>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));

            BackgroundColorTransitionRecord animationState = _backgroundTransition;
            if (Equals(animationState.Animation, keyframes) && animationState.Active)
            {
                if (IsExpired(animationState, timestamp))
                {
                    var completed = new BackgroundColorTransitionRecord(false, null, null, null, 1, timestamp, 0,
                        keyframes.Easing, true, to, keyframes);
                    return BaseBackgroundCandidate(to, source, completed, inheritedPresentation);
                }
                return KeyframeCandidate(animationState);
            }
            if (Equals(animationState.Animation, keyframes) && animationState.Completed)
                return BaseBackgroundCandidate(to, source, animationState, inheritedPresentation);
            var started = new BackgroundColorTransitionRecord(true, keyframes.From, keyframes.To, null, 1, timestamp,
                keyframes.DurationSeconds, keyframes.Easing, false, null, keyframes);
            return KeyframeCandidate(started);
        }
        BorderRadiusTransition declaration = _effective.TryGetValue(StyleProperties.Transition, out var transitionValue)
            ? (BorderRadiusTransition)transitionValue.ValueUntyped! : BorderRadiusTransition.Default;
        if (declaration.Kind == BorderRadiusTransitionKind.None ||
            declaration.IsTimed && !declaration.TransitionsBackgroundColor)
            return BaseBackgroundCandidate(to, source, default, inheritedPresentation);
        double duration = declaration.TransitionsBackgroundColor && declaration.IsTimed
            ? declaration.DurationSeconds : 0;
        bool targetChanged = !_hasCommittedBackgroundTarget || _committedBackgroundTarget != to;
        BackgroundColorTransitionRecord state = _backgroundTransition;
        if (state.Animation is not null) state = default;
        if (state.Active && IsExpired(state, timestamp))
            state = new(false, null, null, null, 1, timestamp, 0, declaration.Easing, true, _committedBackgroundTarget, state.Animation);
        if (!targetChanged)
        {
            if (state.Active)
                return new(true, to, source, state, new EffectiveStyle<RgbaColor?>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
            if (state.Completed && state.CompletedTarget == to)
                return BaseBackgroundCandidate(to, source, state, inheritedPresentation);
            if (_hasCommittedBackgroundTarget && beforeValue != to && duration > 0)
                return StartBackgroundCandidate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
            return BaseBackgroundCandidate(to, source, state, inheritedPresentation);
        }

        if (state.Active)
        {
            RgbaColor? current = Sample(state, timestamp);
            if (current == to || duration <= 0) return BaseBackgroundCandidate(to, source, default, inheritedPresentation);
            if (to == state.ReverseTarget)
            {
                double progress = EasedProgress(state, timestamp);
                double factor = Math.Clamp(Math.Abs(progress * state.ReversingFactor + 1 - state.ReversingFactor), 0, 1);
                if (factor == 0) return BaseBackgroundCandidate(to, source, default, inheritedPresentation);
                return StartBackgroundCandidate(current, to, state.EndValue, factor, duration * factor, timestamp, declaration.Easing, source);
            }
            return StartBackgroundCandidate(current, to, current, 1, duration, timestamp, declaration.Easing, source);
        }
        if (state.Completed && state.CompletedTarget == to)
            return BaseBackgroundCandidate(to, source, state, inheritedPresentation);
        if (beforeValue == to || duration <= 0)
            return BaseBackgroundCandidate(to, source, default, inheritedPresentation);
        return StartBackgroundCandidate(beforeValue, to, beforeValue, 1, duration, timestamp, declaration.Easing, source);
    }

    internal BackgroundColorPresentationCandidate BuildBackgroundColorAdvance(long timestamp, EffectiveStyle<RgbaColor?>? inheritedPresentation)
        => BuildBackgroundColorAdvanceCore(timestamp, inheritedPresentation) with
        { BackgroundImportant = _committedBackgroundImportant };

    private BackgroundColorPresentationCandidate BuildBackgroundColorAdvanceCore(long timestamp, EffectiveStyle<RgbaColor?>? inheritedPresentation)
    {
        if (!_hasCommittedBackgroundTarget) return default;
        if (_backgroundTransition.Active)
        {
            if (IsExpired(_backgroundTransition, timestamp))
            {
                var completed = new BackgroundColorTransitionRecord(false, null, null, null, 1, timestamp, 0,
                    _backgroundTransition.Easing, true, _committedBackgroundTarget, _backgroundTransition.Animation);
                return BaseBackgroundCandidate(_committedBackgroundTarget, _committedBackgroundSource, completed, inheritedPresentation);
            }
            if (_committedBackgroundImportant && _backgroundTransition.Animation is not null)
                return BaseBackgroundCandidate(_committedBackgroundTarget, _committedBackgroundSource, _backgroundTransition, inheritedPresentation);
            EffectiveStyle<RgbaColor?> presentation = new(Sample(_backgroundTransition, timestamp), new StyleSource(StyleOrigin.Transition));
            return new(true, _committedBackgroundTarget, _committedBackgroundSource, _backgroundTransition, presentation);
        }
        return BaseBackgroundCandidate(_committedBackgroundTarget, _committedBackgroundSource, _backgroundTransition, inheritedPresentation);
    }

    internal void CommitBackgroundColorCandidate(BackgroundColorPresentationCandidate candidate)
    {
        if (!candidate.HasTarget)
        {
            _backgroundTransition = default;
            _hasCommittedBackgroundTarget = false;
            _committedBackgroundTarget = null;
            _committedBackgroundSource = default;
            _backgroundPresentation = null;
            _committedBackgroundImportant = false;
            return;
        }
        _committedBackgroundTarget = candidate.Target;
        _committedBackgroundSource = candidate.Source;
        _backgroundTransition = candidate.Transition;
        _hasCommittedBackgroundTarget = true;
        _backgroundPresentation = candidate.Presentation;
        _committedBackgroundImportant = candidate.BackgroundImportant;
    }

    internal void CommitBackgroundColorAdvance(BackgroundColorPresentationCandidate candidate)
    {
        if (!candidate.HasTarget) return;
        _backgroundTransition = candidate.Transition;
        _backgroundPresentation = candidate.Presentation;
        _committedBackgroundImportant = candidate.BackgroundImportant;
    }

    internal bool HasActiveBackgroundColorTransition => _backgroundTransition.Active;

    internal void CancelPresentationTransitions()
    {
        _radiusTransition = default;
        _hasCommittedRadiusTarget = false;
        _committedRadiusTarget = 0;
        _committedRadiusSource = default;
        _radiusPresentation = null;
        _backgroundTransition = default;
        _hasCommittedBackgroundTarget = false;
        _committedBackgroundTarget = null;
        _committedBackgroundSource = default;
        _backgroundPresentation = null;
        _committedBackgroundImportant = false;
    }

    private void OnLocalStyleValueChanged(IStyleProperty property, bool hadOldValue, object? oldValue,
        bool hasNewValue, object? newValue)
    {
        if (this is Label label && ReferenceEquals(property, StyleProperties.FontFamily) &&
            (hadOldValue != hasNewValue || !Equals(oldValue, newValue)))
            label.RotateFontFamilyRequestIdentity();

        if (ReferenceEquals(property, StyleProperties.BorderRadius) && newValue is double radius)
        {
            _radiusTransition = default;
            _committedRadiusTarget = radius;
            _committedRadiusSource = new StyleSource(StyleOrigin.Local);
            _hasCommittedRadiusTarget = true;
            _radiusPresentation = new(radius, _committedRadiusSource);
        }
        else if (ReferenceEquals(property, StyleProperties.BackgroundColor) &&
            LocalStyle.TryGet(StyleProperties.BackgroundColor, out RgbaColor? localBackground))
        {
            _backgroundColorCascadeImportant = false;
            _backgroundTransition = default;
            _committedBackgroundTarget = localBackground;
            _committedBackgroundSource = new StyleSource(StyleOrigin.Local);
            _hasCommittedBackgroundTarget = true;
            _backgroundPresentation = new EffectiveStyle<RgbaColor?>(localBackground, _committedBackgroundSource);
            _committedBackgroundImportant = false;
        }
    }

    private void OnLocalStyleMutationChanged(LocalStyleMutation mutation, bool notifies)
    {
        _localStyleMutationCapture?.Add(mutation);
        _pendingNotifyingLocalStyleMutation = notifies && IsLocalGeometryReplacement(mutation) &&
            !Equals(mutation.OldValue, mutation.NewValue) ? mutation : null;
    }

    private static bool IsLocalGeometryReplacement(LocalStyleMutation mutation) => mutation.HadOldValue && mutation.HasNewValue &&
        mutation.AfterRevision == unchecked(mutation.BeforeRevision + 1) &&
        (ReferenceEquals(mutation.Property, LayoutProperties.Left) || ReferenceEquals(mutation.Property, LayoutProperties.Top) ||
         ReferenceEquals(mutation.Property, LayoutProperties.Width) || ReferenceEquals(mutation.Property, LayoutProperties.Height) ||
         ReferenceEquals(mutation.Property, LayoutProperties.MinHeight) || ReferenceEquals(mutation.Property, LayoutProperties.FlexBasis) ||
         ReferenceEquals(mutation.Property, LayoutProperties.MinWidth));

    internal void BeginLocalStyleMutationCapture()
    {
        VerifyOwnerThread();
        if (_localStyleMutationCapture is not null) throw new InvalidOperationException("A local style mutation capture is already active.");
        _localStyleMutationCaptureStart = LocalStyle.Revision;
        _localStyleCaptureOwnerThreadId = OwnerThreadId;
        _localStyleCaptureAttachment = AttachmentVersion;
        _localStyleCaptureParent = Parent;
        _localStyleCaptureParentLinkRevision = ParentLinkRevision;
        _localStyleMutationCapture = new List<LocalStyleMutation>(5);
    }

    internal LocalStyleMutationBatch EndLocalStyleMutationCapture()
    {
        VerifyOwnerThread();
        List<LocalStyleMutation> mutations = _localStyleMutationCapture ??
            throw new InvalidOperationException("No local style mutation capture is active.");
        _localStyleMutationCapture = null;
        return new(this, _localStyleCaptureOwnerThreadId, _localStyleCaptureAttachment, _localStyleCaptureParent,
            _localStyleCaptureParentLinkRevision, OwnerThreadId, AttachmentVersion, Parent, ParentLinkRevision,
            _localStyleMutationCaptureStart, LocalStyle.Revision, Array.AsReadOnly(mutations.ToArray()), mutations.Count);
    }

    internal void CancelLocalStyleMutationCapture() => _localStyleMutationCapture = null;

    internal LocalGeometryStyleNotification? TakeLocalGeometryStyleNotification()
    {
        LocalGeometryStyleNotification? result = _activeLocalGeometryStyleNotificationPoisoned
            ? null : _activeLocalGeometryStyleNotification;
        _activeLocalGeometryStyleNotification = null;
        _activeLocalGeometryStyleNotificationPoisoned = false;
        return result;
    }

    internal void NotifyChangedWithLocalGeometryStyle(UiChangeKind kind, LocalGeometryStyleNotification notification)
    {
        VerifyOwnerThread();
        if (_activeLocalGeometryStyleNotification is not null)
        {
            _activeLocalGeometryStyleNotificationPoisoned = true;
            NotifyChanged(kind);
            return;
        }
        _activeLocalGeometryStyleNotification = notification;
        _activeLocalGeometryStyleNotificationPoisoned = false;
        try { NotifyChanged(kind); }
        finally { _activeLocalGeometryStyleNotification = null; _activeLocalGeometryStyleNotificationPoisoned = false; }
    }

    private static RadiusPresentationCandidate BaseCandidate(double target, StyleSource source, RadiusTransitionRecord state, double? inherited) =>
        new(true, target, source, state,
            source.Origin == StyleOrigin.Inherited && inherited is double parentValue
                ? new EffectiveStyle<double>(parentValue, source)
                : new EffectiveStyle<double>(target, source));

    private static RadiusPresentationCandidate StartCandidate(double start, double end, double reverseTarget, double factor,
        double duration, long timestamp, TransitionEasing easing, StyleSource source)
    {
        if (start == end || duration <= 0)
            return BaseCandidate(end, source, default, null);
        var state = new RadiusTransitionRecord(true, start, end, reverseTarget, factor, timestamp, duration, easing, false, 0);
        return new(true, end, source, state,
            new EffectiveStyle<double>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
    }

    private static BackgroundColorPresentationCandidate BaseBackgroundCandidate(RgbaColor? target, StyleSource source,
        BackgroundColorTransitionRecord state, EffectiveStyle<RgbaColor?>? inherited) =>
        new(true, target, source, state, new EffectiveStyle<RgbaColor?>(
            source.Origin == StyleOrigin.Inherited && inherited is { } parentSample ? parentSample.Value : target, source));

    private static BackgroundColorPresentationCandidate StartBackgroundCandidate(RgbaColor? start, RgbaColor? end,
        RgbaColor? reverseTarget, double factor, double duration, long timestamp, TransitionEasing easing, StyleSource source)
    {
        if (start == end || duration <= 0) return BaseBackgroundCandidate(end, source, default, null);
        var state = new BackgroundColorTransitionRecord(true, start, end, reverseTarget, factor, timestamp, duration, easing, false, null, null);
        return new(true, end, source, state, new EffectiveStyle<RgbaColor?>(Sample(state, timestamp), new StyleSource(StyleOrigin.Transition)));
    }

    private static bool IsExpired(RadiusTransitionRecord state, long timestamp) => Progress(state, timestamp) >= 1;
    private static double Progress(RadiusTransitionRecord state, long timestamp)
    {
        if (!state.Active || state.DurationSeconds <= 0) return 1;
        double elapsedSeconds = (double)timestamp / System.Diagnostics.Stopwatch.Frequency -
            (double)state.StartTimestamp / System.Diagnostics.Stopwatch.Frequency;
        return Math.Clamp(elapsedSeconds / state.DurationSeconds, 0, 1);
    }
    private static double Sample(RadiusTransitionRecord record, long timestamp)
    {
        double progress = EasedProgress(record, timestamp);
        return (1 - progress) * record.StartValue + progress * record.EndValue;
    }
    private static bool IsExpired(BackgroundColorTransitionRecord state, long timestamp) => Progress(state, timestamp) >= 1;
    private static double Progress(BackgroundColorTransitionRecord state, long timestamp)
    {
        if (!state.Active || state.DurationSeconds <= 0) return 1;
        double elapsedSeconds = (double)timestamp / System.Diagnostics.Stopwatch.Frequency -
            (double)state.StartTimestamp / System.Diagnostics.Stopwatch.Frequency;
        return Math.Clamp(elapsedSeconds / state.DurationSeconds, 0, 1);
    }
    private static RgbaColor? Sample(BackgroundColorTransitionRecord record, long timestamp)
    {
        double progress = EasedProgress(record, timestamp);
        if (progress <= 0) return record.StartValue;
        if (progress >= 1) return record.EndValue;
        return InterpolatePremultipliedSrgb(record.StartValue, record.EndValue, progress);
    }

    private static double EasedProgress(RadiusTransitionRecord state, long timestamp) => Ease(Progress(state, timestamp), state.Easing);
    private static double EasedProgress(BackgroundColorTransitionRecord state, long timestamp) => Ease(Progress(state, timestamp), state.Easing);

    private static double Ease(double progress, TransitionEasing easing)
    {
        if (easing == TransitionEasing.Linear || progress is <= 0 or >= 1) return progress;
        (double x1, double y1, double x2, double y2) = easing == TransitionEasing.Ease
            ? (0.25, 0.1, 0.25, 1d)
            : (0d, 0d, 0.58, 1d);
        static double Bezier(double a, double b, double t)
        {
            double inverse = 1 - t;
            return 3 * inverse * inverse * t * a + 3 * inverse * t * t * b + t * t * t;
        }
        static double Derivative(double a, double b, double t)
        {
            double inverse = 1 - t;
            return 3 * inverse * inverse * a + 6 * inverse * t * (b - a) + 3 * t * t * (1 - b);
        }

        // Solve x(t) = elapsed progress; the bounded bisection keeps flat cubic tangents stable.
        double low = 0, high = 1, t = progress;
        for (int i = 0; i < 5; i++)
        {
            double error = Bezier(x1, x2, t) - progress;
            double slope = Derivative(x1, x2, t);
            if (Math.Abs(error) < 1e-7 || slope < 1e-7) break;
            double next = t - error / slope;
            if (next <= low || next >= high) break;
            t = next;
        }
        for (int i = 0; i < 20; i++)
        {
            double x = Bezier(x1, x2, t);
            if (Math.Abs(x - progress) < 1e-7) break;
            if (x < progress) low = t; else high = t;
            t = (low + high) / 2;
        }
        return Bezier(y1, y2, t);
    }

    private static RgbaColor InterpolatePremultipliedSrgb(RgbaColor? from, RgbaColor? to, double progress)
    {
        RgbaColor left = from ?? new RgbaColor(0, 0, 0, 0);
        RgbaColor right = to ?? new RgbaColor(0, 0, 0, 0);
        double leftAlpha = left.A / 255d, rightAlpha = right.A / 255d;
        double alpha = leftAlpha + (rightAlpha - leftAlpha) * progress;
        static double Channel(byte first, double firstAlpha, byte second, double secondAlpha, double amount, double outputAlpha)
        {
            double firstPremultiplied = first / 255d * firstAlpha;
            double secondPremultiplied = second / 255d * secondAlpha;
            return outputAlpha <= 0 ? 0 : (firstPremultiplied + (secondPremultiplied - firstPremultiplied) * amount) / outputAlpha;
        }
        static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value * 255d, MidpointRounding.AwayFromZero), 0, 255);
        return new RgbaColor(ToByte(Channel(left.R, leftAlpha, right.R, rightAlpha, progress, alpha)),
            ToByte(Channel(left.G, leftAlpha, right.G, rightAlpha, progress, alpha)),
            ToByte(Channel(left.B, leftAlpha, right.B, rightAlpha, progress, alpha)), ToByte(alpha));
    }
    internal IEnumerable<IStyleProperty> EffectivePropertyKeys
    {
        get
        {
            VerifyOwnerThread();
            foreach (var property in _effective.Keys) yield return (IStyleProperty)property;
        }
    }
    internal void OnOwnerAttached(Action? changed)
    {
        CancelPresentationTransitions();
        InlineStyle.SetOwner(OnStyleChanged, VerifyOwnerThread);
        LocalStyle.SetOwner(OnStyleChanged, VerifyOwnerThread, OnLocalStyleValueChanged, this is Label, OnLocalStyleMutationChanged);
        OnAttached();
    }
    internal void OnOwnerDetaching()
    {
        Exception? failure = null;
        CancelPresentationTransitions();
        try { SetState(hovered: false, active: false, focused: false); }
        catch (Exception error) { failure = error; }
        try { OnDetaching(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    internal virtual void OnAttached() { }
    internal virtual void OnDetaching() { }
    internal virtual void OnEnabledChanged(bool previous, bool current) { }

    internal static void ReleaseOwnedPart(UiElement owner, UiNode part)
    {
        if (part.IsDisposed) return;
        if (ReferenceEquals(part.Parent, owner) && !owner.IsDisposed)
        {
            try { owner.Remove(part); } catch { return; }
        }
        if (part.Parent is null)
        {
            try { part.Dispose(); } catch { }
        }
    }

    protected string GetPlainTextContent()
    {
        VerifyOwnerThread();
        IReadOnlyList<UiNode> children = InternalChildren;
        if (children.Count == 0) return string.Empty;
        if (children.Count == 1 && children[0] is UiText run) return run.Text;

        var text = new StringBuilder();
        foreach (UiNode child in children) AppendText(child, text);
        return text.ToString();
    }

    protected void SetPlainTextContent(string value)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(value);
        foreach (var child in InternalChildren.ToArray()) Remove(child);
        if (value.Length > 0) Add(new UiText(value));
    }

    private static void AppendText(UiNode node, StringBuilder text)
    {
        if (node is UiText run) text.Append(run.Text);
        foreach (var child in node.InternalChildren) AppendText(child, text);
    }

    private void OnStyleChanged()
    {
        VerifyOwnerThread();
        if (_pendingNotifyingLocalStyleMutation is { } mutation)
        {
            _pendingNotifyingLocalStyleMutation = null;
            var batch = new LocalStyleMutationBatch(this, OwnerThreadId, AttachmentVersion, Parent, ParentLinkRevision,
                OwnerThreadId, AttachmentVersion, Parent, ParentLinkRevision, mutation.BeforeRevision, mutation.AfterRevision,
                Array.AsReadOnly(new[] { mutation }), 1);
            NotifyChangedWithLocalGeometryStyle(UiChangeKind.Style,
                new LocalGeometryStyleNotification(this, Array.AsReadOnly(new[] { batch })));
            return;
        }
        NotifyChanged(UiChangeKind.Style);
    }

    private static void ValidateClassToken(string className)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        if (className.Any(char.IsWhiteSpace)) throw new ArgumentException("A class name must be one non-whitespace token.", nameof(className));
    }

}

/// <summary>A styling and ownership boundary. Removing a child detaches it while preserving its state.</summary>
public sealed class UiRoot : UiElement
{
    private StyleSheet[] _styleSheets = [];
    private StyleSheet[] _themeStyleSheets = [SuppliedThemes.WinFormsLight];
    private long _themeStyleSheetWriteVersion;
    private bool _themeStyleSheetsPinned;
    private bool _themeStyleSheetsInheritOwner;
    internal Action? ThemeStyleSheetsAssigned { get; set; }
    private BlockLayoutResult? _completedLayout;
    private Action? _updateLayout;
    private IReadOnlyList<StyleResolutionDiagnostic> _styleDiagnostics = Array.Empty<StyleResolutionDiagnostic>();
    private bool _styleDiagnosticsTruncated;
    public IReadOnlyList<StyleSheet> StyleSheets { get { VerifyOwnerThread(); return Array.AsReadOnly(_styleSheets); } }
    public IReadOnlyList<StyleSheet> ThemeStyleSheets { get { VerifyOwnerThread(); return Array.AsReadOnly(_themeStyleSheets); } }
    /// <summary>Failed effective deferred CSS declarations from the last completed style update.</summary>
    public IReadOnlyList<StyleResolutionDiagnostic> StyleDiagnostics { get { VerifyOwnerThread(); return _styleDiagnostics; } }
    /// <summary>Whether the last style update had more than 256 failed effective declarations.</summary>
    public bool StyleDiagnosticsTruncated { get { VerifyOwnerThread(); return _styleDiagnosticsTruncated; } }

    internal void PublishStyleDiagnostics(IReadOnlyList<StyleResolutionDiagnostic> diagnostics, bool truncated)
    {
        _styleDiagnostics = Array.AsReadOnly(diagnostics.ToArray());
        _styleDiagnosticsTruncated = truncated;
    }

    /// <summary>Gets bounds from the most recently completed shared layout pass.</summary>
    public bool TryGetLayout(UiElement element, out LayoutBox box)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element);
        element.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetBounds(element, out box);
        box = default;
        return false;
    }

    internal bool TryGetDisplayBounds(UiElement element, out LayoutBox box)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element);
        element.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetDisplayBounds(element, out box);
        box = default;
        return false;
    }

    /// <summary>Gets immutable occupied fragments from the most recently completed shared layout pass.</summary>
    public bool TryGetLayoutFragments(UiElement element, out IReadOnlyList<LogicalBounds> fragments)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element);
        element.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetLayoutFragments(element, out fragments);
        fragments = Array.Empty<LogicalBounds>();
        return false;
    }

    /// <summary>Gets completed box regions relative to another captured border-box origin.</summary>
    public bool TryGetLayout(UiElement element, UiElement relativeTo, out LayoutBox box)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element); ArgumentNullException.ThrowIfNull(relativeTo);
        element.VerifyOwnerThread(); relativeTo.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetBounds(element, relativeTo, out box);
        box = default; return false;
    }

    /// <summary>Gets immutable completed fragments relative to another captured border-box origin.</summary>
    public bool TryGetLayoutFragments(UiElement element, UiElement relativeTo, out IReadOnlyList<LogicalBounds> fragments)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(element); ArgumentNullException.ThrowIfNull(relativeTo);
        element.VerifyOwnerThread(); relativeTo.VerifyOwnerThread();
        if (_completedLayout is { } layout) return layout.TryGetLayoutFragments(element, relativeTo, out fragments);
        fragments = Array.Empty<LogicalBounds>(); return false;
    }
    /// <summary>Runs a fresh shared layout pass using the host's current viewport.</summary>
    public void UpdateLayout()
    {
        VerifyOwnerThread();
        (_updateLayout ?? throw new InvalidOperationException("The UI root is not attached to a shared-layout host."))();
    }

    public void SetStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(styleSheets);
        var sheets = styleSheets.ToArray();
        if (sheets.Any(x => x is null)) throw new ArgumentException("Style sheets cannot contain null.", nameof(styleSheets));
        _styleSheets = sheets; NotifyChanged(UiChangeKind.Style);
    }

    /// <summary>Replaces the root's framework theme style sheets.</summary>
    public void SetThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        VerifyOwnerThread();
        var sheets = ValidateThemeStyleSheets(styleSheets);
        _themeStyleSheets = sheets;
        _themeStyleSheetsPinned = true;
        _themeStyleSheetsInheritOwner = false;
        _themeStyleSheetWriteVersion++;
        Exception? failure = null;
        try { NotifyChanged(UiChangeKind.Style); }
        catch (Exception error) { failure = error; }
        try { ThemeStyleSheetsAssigned?.Invoke(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal bool ThemeStyleSheetsPinned => _themeStyleSheetsPinned;
    internal bool ThemeStyleSheetsInheritOwner => _themeStyleSheetsInheritOwner;
    internal long ThemeStyleSheetWriteVersion => _themeStyleSheetWriteVersion;

    internal long SetInheritedThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        VerifyOwnerThread();
        var sheets = ValidateThemeStyleSheets(styleSheets);
        bool changed = !ThemeSheetsEqual(_themeStyleSheets, sheets);
        _themeStyleSheets = sheets;
        _themeStyleSheetsPinned = false;
        _themeStyleSheetsInheritOwner = false;
        long version = ++_themeStyleSheetWriteVersion;
        if (changed) NotifyChanged(UiChangeKind.Style);
        return version;
    }

    internal long SetOwnerInheritedThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        VerifyOwnerThread();
        var sheets = ValidateThemeStyleSheets(styleSheets);
        bool changed = !ThemeSheetsEqual(_themeStyleSheets, sheets);
        _themeStyleSheets = sheets;
        _themeStyleSheetsPinned = false;
        _themeStyleSheetsInheritOwner = true;
        long version = ++_themeStyleSheetWriteVersion;
        if (changed) NotifyChanged(UiChangeKind.Style);
        return version;
    }

    internal long RestoreThemeStyleSheetsFromHost(IEnumerable<StyleSheet> styleSheets, bool pinned, bool inheritOwner)
    {
        VerifyOwnerThread();
        _themeStyleSheets = ValidateThemeStyleSheets(styleSheets);
        _themeStyleSheetsPinned = pinned;
        _themeStyleSheetsInheritOwner = inheritOwner;
        long version = ++_themeStyleSheetWriteVersion;
        NotifyChanged(UiChangeKind.Style);
        return version;
    }

    private static bool ThemeSheetsEqual(IReadOnlyList<StyleSheet> left, IReadOnlyList<StyleSheet> right) =>
        left.Count == right.Count && left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

    internal static StyleSheet[] ValidateThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        ArgumentNullException.ThrowIfNull(styleSheets);
        var sheets = styleSheets.ToArray();
        if (sheets.Any(x => x is null)) throw new ArgumentException("Theme style sheets cannot contain null.", nameof(styleSheets));
        foreach (var declaration in sheets.SelectMany(sheet => sheet.Rules).SelectMany(rule => rule.Declarations))
        {
            bool important = declaration switch
            {
                IStyleDeclaration typed => typed.Important,
                AuthoredCssDeclaration authored => authored.Important,
                _ => false
            };
            if (important) throw new ArgumentException("Theme style declarations cannot be important.", nameof(styleSheets));
        }
        return sheets;
    }

    internal void Attach(Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (OwnerThreadId.HasValue) throw new InvalidOperationException("The UI root is already attached.");
        AttachTree(Environment.CurrentManagedThreadId, changed);
    }

    internal void AttachClassified(Action<UiChangeKind> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (OwnerThreadId.HasValue) throw new InvalidOperationException("The UI root is already attached.");
        AttachTreeClassified(Environment.CurrentManagedThreadId, changed);
    }

    internal void AttachClassified(Action<UiNode, UiChangeKind> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (OwnerThreadId.HasValue) throw new InvalidOperationException("The UI root is already attached.");
        AttachTreeClassified(changed);
    }

    internal void Detach()
    {
        VerifyOwnerThread();
        DetachTree();
    }

    internal void BindSharedLayout(Action update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (_updateLayout is not null) throw new InvalidOperationException("The UI root already has a shared-layout host.");
        _updateLayout = update;
    }

    internal void UnbindSharedLayout(Action update)
    {
        if (ReferenceEquals(_updateLayout, update)) _updateLayout = null;
    }

    internal void PublishSharedLayout(BlockLayoutResult result)
    {
        _completedLayout = result;
    }
}
