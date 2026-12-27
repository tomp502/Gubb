using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

internal sealed class RootPresentationTransitions
{
    private readonly UiRoot _root;
    private bool _hasActiveTransitions;
    private bool _deferredCaptureActive;
    private long _deferredCaptureTimestamp;
    private BeforeSnapshot? _deferredBeforeSnapshot;

    private readonly record struct TransitionCandidatePair(CornerValues<UiElement.RadiusPresentationCandidate> BorderRadii,
        UiElement.BackgroundColorPresentationCandidate BackgroundColor,
        CornerValues<UiElement.BorderColorPresentationCandidate> BorderColours,
        UiElement.BoxShadowPresentationCandidate BoxShadow, UiElement.OpacityPresentationCandidate Opacity,
        UiElement.TransformPresentationCandidate Transform);
    internal readonly record struct TransitionBeforeValues(CornerValues<double?> BorderRadii,
        bool HasBackgroundColor, RgbaColor? BackgroundColor);

    internal sealed class BeforeSnapshot(Dictionary<UiElement, TransitionBeforeValues> values)
    {
        internal Dictionary<UiElement, TransitionBeforeValues> Values { get; } = values;
    }

    internal RootPresentationTransitions(UiRoot root) => _root = root ?? throw new ArgumentNullException(nameof(root));

    internal bool HasActiveTransitions => _hasActiveTransitions;
    internal bool HasDeferredCapture => _deferredCaptureActive;
    internal bool HasMaterializedDeferredCapture => _deferredBeforeSnapshot is not null;

    internal void BeginDeferredCapture(long timestamp)
    {
        _root.VerifyOwnerThread();
        if (_deferredCaptureActive) throw new InvalidOperationException("A transition snapshot is already deferred.");
        _root.BeginDeferredPresentationSample(this);
        _deferredCaptureActive = true;
        _deferredCaptureTimestamp = timestamp;
        _deferredBeforeSnapshot = null;
    }

    internal BeforeSnapshot? GetOrMaterializeDeferredCapture()
    {
        _root.VerifyOwnerThread();
        if (!_deferredCaptureActive) return null;
        if (_deferredBeforeSnapshot is null)
        {
            _deferredBeforeSnapshot = CaptureBefore(_deferredCaptureTimestamp);
            _root.EndDeferredPresentationSample(this);
        }
        return _deferredBeforeSnapshot;
    }

    internal BeforeSnapshot? EndDeferredCapture()
    {
        if (!_deferredCaptureActive) return null;
        BeforeSnapshot? snapshot = _deferredBeforeSnapshot;
        ClearDeferredCapture();
        _root.EndDeferredPresentationSample(this);
        return snapshot;
    }

    internal void ProtectDeferredSampleBeforeChange()
    {
        _root.VerifyOwnerThread();
        if (!_deferredCaptureActive) return;
        _ = GetOrMaterializeDeferredCapture();
    }

    private void ClearDeferredCapture()
    {
        _deferredCaptureActive = false;
        _deferredCaptureTimestamp = 0;
        _deferredBeforeSnapshot = null;
    }

    internal BeforeSnapshot CaptureBefore(long timestamp)
    {
        var values = new Dictionary<UiElement, TransitionBeforeValues>(ReferenceEqualityComparer.Instance);
        var inheritedSamples = new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance);

        foreach (UiElement element in UiNode.EnumerateAllElements(_root))
        {
            bool hasRadius = element.HasCommittedBorderRadius;
            bool hasBackground = element.HasCommittedBackgroundColor;
            if (!hasRadius && !hasBackground && !element.HasPresentedStyleBaseline) continue;
            TransitionCandidatePair sampled = BuildCommittedTransitions(element, timestamp, inheritedSamples, captureOnly: true);
            CornerValues<double?> radii = default;
            for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
            {
                if (element.HasCommittedBorderRadiusCorner(index))
                    radii[index] = sampled.BorderRadii[index].Presentation?.Value ?? 0;
            }
            values[element] = new TransitionBeforeValues(radii, hasBackground,
                hasBackground ? sampled.BackgroundColor.Presentation?.Value : null);
        }
        return new BeforeSnapshot(values);
    }

    internal void Commit(BeforeSnapshot beforeSnapshot, long timestamp)
    {
        ArgumentNullException.ThrowIfNull(beforeSnapshot);
        var candidates = new Dictionary<UiElement, TransitionCandidatePair>(beforeSnapshot.Values.Count, ReferenceEqualityComparer.Instance);
        Dictionary<UiElement, TransitionCandidatePair>? inheritedSamples = null;
        TransitionCandidatePair SampleInherited(UiElement parent)
        {
            inheritedSamples ??= new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance);
            return SampleCommittedTransitions(parent, timestamp, inheritedSamples, captureOnly: true);
        }
        void Visit(UiNode node)
        {
            if (node is UiElement omitted && omitted.StoredDisplay == LayoutDisplay.None) return;
            if (node is UiElement element)
            {
                TransitionBeforeValues before = beforeSnapshot.Values.TryGetValue(element, out var existing) ? existing : default;
                CornerValues<UiElement.RadiusPresentationCandidate> radiusCandidates = default;
                for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
                {
                    StyleProperty<double> corner = StyleProperties.BorderRadiusCorners[index];
                    bool hasRadiusTarget = element.TryGetBorderRadiusTarget(corner, out EffectiveStyle<double> currentRadiusTarget);
                    double beforeRadius = before.BorderRadii[index] is double previousRadius
                        ? previousRadius
                        : hasRadiusTarget ? currentRadiusTarget.Value : 0;
                    double? inheritedRadius = null;
                    if (hasRadiusTarget &&
                        currentRadiusTarget.Source.Origin == StyleOrigin.Inherited &&
                        currentRadiusTarget.Source.InheritedFrom is UiElement radiusParent)
                        inheritedRadius = candidates.TryGetValue(radiusParent, out TransitionCandidatePair radiusParentCandidate)
                            ? radiusParentCandidate.BorderRadii[index].Presentation?.Value
                            : SampleInherited(radiusParent).BorderRadii[index].Presentation?.Value;
                    radiusCandidates[index] = hasRadiusTarget
                        ? element.BuildBorderRadiusUpdate(corner, currentRadiusTarget, beforeRadius, timestamp,
                            rendered: true, inheritedPresentation: inheritedRadius)
                        : default;
                }
                RgbaColor? beforeBackground = before.HasBackgroundColor ? before.BackgroundColor :
                    element.TryGetBackgroundColorTarget(out var oldBackgroundTarget) ? oldBackgroundTarget.Value : null;
                EffectiveStyle<RgbaColor?>? inheritedBackground = null;
                if (element.TryGetBackgroundColorTarget(out var currentBackgroundTarget) &&
                    currentBackgroundTarget.Source.Origin == StyleOrigin.Inherited &&
                    currentBackgroundTarget.Source.InheritedFrom is UiElement backgroundParent)
                    inheritedBackground = candidates.TryGetValue(backgroundParent, out TransitionCandidatePair backgroundParentCandidate)
                        ? backgroundParentCandidate.BackgroundColor.Presentation
                        : SampleInherited(backgroundParent).BackgroundColor.Presentation;
                candidates[element] = new TransitionCandidatePair(radiusCandidates,
                    element.BuildBackgroundColorUpdate(beforeBackground, timestamp, rendered: true, inheritedPresentation: inheritedBackground),
                    BuildBorderColourCandidates(element, timestamp, frame: false),
                    element.BuildBoxShadowUpdate(timestamp), element.BuildOpacityUpdate(timestamp),
                    element.BuildTransformUpdate(timestamp));
            }
            foreach (UiNode child in node.InternalChildren) Visit(child);
        }
        Visit(_root);
        bool IsRootedInThisRoot(UiElement element)
        {
            int? ownerThreadId = _root.OwnerThreadId;
            if (!ownerThreadId.HasValue) return false;
            for (UiNode? current = element; current is not null;)
            {
                if (current.IsDisposed || current.IsDetaching || current.OwnerThreadId != ownerThreadId) return false;
                if (ReferenceEquals(current, _root)) return true;
                current = current.Parent;
            }
            return false;
        }
        bool hasActiveTransitions = false;
        foreach (var pair in candidates)
        {
            for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
                pair.Key.CommitBorderRadiusUpdate(StyleProperties.BorderRadiusCorners[index], pair.Value.BorderRadii[index]);
            pair.Key.CommitBackgroundColorUpdate(pair.Value.BackgroundColor);
            CommitBorderColours(pair.Key, pair.Value.BorderColours);
            pair.Key.CommitBoxShadow(pair.Value.BoxShadow);
            pair.Key.CommitOpacity(pair.Value.Opacity);
            pair.Key.CommitTransform(pair.Value.Transform);
            hasActiveTransitions |= pair.Key.HasActiveStyleTransitions;
            pair.Key.CommitPresentedStyleBaseline();
        }
        foreach (UiElement element in beforeSnapshot.Values.Keys)
            if (!candidates.ContainsKey(element) && IsRootedInThisRoot(element)) element.ClearStyleTransitionState();
        _hasActiveTransitions = hasActiveTransitions;
        _root.ClearPresentationInputsUnsettled();
    }

    internal bool Advance(long timestamp) => Advance(timestamp, out _);

    internal bool Advance(long timestamp, out bool transformChanged)
    {
        transformChanged = false;
        if (!_hasActiveTransitions) return false;
        var sampled = new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in UiNode.EnumerateAllElements(_root))
            if (element.HasCommittedBorderRadius || element.HasCommittedBackgroundColor || element.HasActiveAdditionalTransitions)
                _ = SampleCommittedTransitions(element, timestamp, sampled);
        bool hasActiveTransitions = false;
        bool transformSettled = false;
        foreach (var pair in sampled)
        {
            bool transformWasActive = pair.Key.HasActiveTransformTransition;
            for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
                pair.Key.CommitBorderRadiusFrame(StyleProperties.BorderRadiusCorners[index], pair.Value.BorderRadii[index]);
            pair.Key.CommitBackgroundColorFrame(pair.Value.BackgroundColor);
            CommitBorderColours(pair.Key, pair.Value.BorderColours);
            pair.Key.CommitBoxShadow(pair.Value.BoxShadow);
            pair.Key.CommitOpacity(pair.Value.Opacity);
            bool frameTransformChanged = pair.Key.CommitTransform(pair.Value.Transform);
            transformChanged |= transformWasActive && frameTransformChanged;
            transformSettled |= transformWasActive && !pair.Key.HasActiveTransformTransition;
            hasActiveTransitions |= pair.Key.HasActiveStyleTransitions;
        }
        _hasActiveTransitions = hasActiveTransitions;
        return transformSettled;
    }

    internal void Cancel()
    {
        _root.MarkPresentationInputsUnsettled();
        foreach (UiElement element in UiNode.EnumerateAllElements(_root)) element.ClearStyleTransitionState();
        _hasActiveTransitions = false;
    }

    private static TransitionCandidatePair SampleCommittedTransitions(UiElement element, long timestamp,
        Dictionary<UiElement, TransitionCandidatePair> candidates, bool captureOnly = false)
    {
        if (candidates.TryGetValue(element, out var cached)) return cached;
        TransitionCandidatePair candidate = BuildCommittedTransitions(element, timestamp, candidates, captureOnly);
        candidates[element] = candidate;
        return candidate;
    }

    private static TransitionCandidatePair BuildCommittedTransitions(UiElement element, long timestamp,
        Dictionary<UiElement, TransitionCandidatePair> candidates, bool captureOnly)
    {
        CornerValues<UiElement.RadiusPresentationCandidate> radiusCandidates = default;
        for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
        {
            StyleProperty<double> corner = StyleProperties.BorderRadiusCorners[index];
            UiElement? radiusParent = element.GetCommittedBorderRadiusSource(corner).InheritedFrom;
            double? inheritedRadius = radiusParent is null ? null :
                SampleCommittedTransitions(radiusParent, timestamp, candidates, captureOnly)
                    .BorderRadii[index].Presentation?.Value;
            radiusCandidates[index] = element.BuildBorderRadiusFrame(corner, timestamp, inheritedRadius);
        }
        UiElement? backgroundParent = element.CommittedBackgroundColorSource.InheritedFrom;
        EffectiveStyle<RgbaColor?>? inheritedBackground = backgroundParent is null ? null :
            SampleCommittedTransitions(backgroundParent, timestamp, candidates, captureOnly).BackgroundColor.Presentation;
        var background = element.BuildBackgroundColorFrame(timestamp, inheritedBackground);
        return captureOnly
            ? new TransitionCandidatePair(radiusCandidates, background, default, default, default, default)
            : new TransitionCandidatePair(radiusCandidates, background,
                BuildBorderColourCandidates(element, timestamp, frame: true),
                element.BuildBoxShadowFrame(timestamp), element.BuildOpacityFrame(timestamp), element.BuildTransformFrame(timestamp));
    }

    private static CornerValues<UiElement.BorderColorPresentationCandidate> BuildBorderColourCandidates(
        UiElement element, long timestamp, bool frame)
    {
        CornerValues<UiElement.BorderColorPresentationCandidate> candidates = default;
        for (int index = 0; index < 4; index++)
        {
            StyleProperty<RgbaColor?> property = UiElement.GetBorderColorProperty(index);
            if (!element.TryGetBorderColorTarget(property, out _)) continue;
            candidates[index] = frame
                ? element.BuildBorderColorFrame(property, timestamp)
                : element.BuildBorderColorUpdate(property, timestamp, rendered: true);
        }
        return candidates;
    }

    private static void CommitBorderColours(UiElement element,
        CornerValues<UiElement.BorderColorPresentationCandidate> candidates)
    {
        for (int index = 0; index < 4; index++)
            element.CommitBorderColor(UiElement.GetBorderColorProperty(index), candidates[index]);
    }
}
