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

    private readonly record struct TransitionCandidatePair(UiElement.RadiusPresentationCandidate BorderRadius,
        UiElement.BackgroundColorPresentationCandidate BackgroundColor);
    internal readonly record struct TransitionBeforeValues(bool HasBorderRadius, double BorderRadius,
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
        var candidates = new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in UiNode.EnumerateAllElements(_root))
        {
            bool hasRadius = element.HasCommittedBorderRadius;
            bool hasBackground = element.HasCommittedBackgroundColor;
            if (!hasRadius && !hasBackground) continue;
            TransitionCandidatePair sampled = SampleCommittedTransitions(element, timestamp, candidates);
            values[element] = new TransitionBeforeValues(hasRadius,
                hasRadius ? sampled.BorderRadius.Presentation?.Value ?? 0 : 0,
                hasBackground, hasBackground ? sampled.BackgroundColor.Presentation?.Value : null);
        }
        return new BeforeSnapshot(values);
    }

    internal void Commit(BeforeSnapshot beforeSnapshot, long timestamp)
    {
        ArgumentNullException.ThrowIfNull(beforeSnapshot);
        var candidates = new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance);
        void Visit(UiNode node)
        {
            if (node is UiElement omitted && omitted.StoredDisplay == LayoutDisplay.None) return;
            if (node is UiElement element)
            {
                TransitionBeforeValues before = beforeSnapshot.Values.TryGetValue(element, out var existing) ? existing : default;
                double beforeRadius = before.HasBorderRadius ? before.BorderRadius :
                    element.TryGetBorderRadiusTarget(out var oldRadiusTarget) ? oldRadiusTarget.Value : 0;
                RgbaColor? beforeBackground = before.HasBackgroundColor ? before.BackgroundColor :
                    element.TryGetBackgroundColorTarget(out var oldBackgroundTarget) ? oldBackgroundTarget.Value : null;
                double? inheritedRadius = null;
                EffectiveStyle<RgbaColor?>? inheritedBackground = null;
                if (element.TryGetBorderRadiusTarget(out var currentRadiusTarget) &&
                    currentRadiusTarget.Source.Origin == StyleOrigin.Inherited &&
                    currentRadiusTarget.Source.InheritedFrom is UiElement radiusParent)
                    inheritedRadius = candidates.TryGetValue(radiusParent, out var radiusParentCandidate)
                        ? radiusParentCandidate.BorderRadius.Presentation?.Value
                        : SampleCommittedTransitions(radiusParent, timestamp,
                            new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance)).BorderRadius.Presentation?.Value;
                if (element.TryGetBackgroundColorTarget(out var currentBackgroundTarget) &&
                    currentBackgroundTarget.Source.Origin == StyleOrigin.Inherited &&
                    currentBackgroundTarget.Source.InheritedFrom is UiElement backgroundParent)
                    inheritedBackground = candidates.TryGetValue(backgroundParent, out var backgroundParentCandidate)
                        ? backgroundParentCandidate.BackgroundColor.Presentation
                        : SampleCommittedTransitions(backgroundParent, timestamp,
                            new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance)).BackgroundColor.Presentation;
                candidates[element] = new TransitionCandidatePair(
                    element.BuildBorderRadiusUpdate(beforeRadius, timestamp, rendered: true, inheritedPresentation: inheritedRadius),
                    element.BuildBackgroundColorUpdate(beforeBackground, timestamp, rendered: true, inheritedPresentation: inheritedBackground));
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
            pair.Key.CommitBorderRadiusUpdate(pair.Value.BorderRadius);
            pair.Key.CommitBackgroundColorUpdate(pair.Value.BackgroundColor);
            hasActiveTransitions |= pair.Key.HasActiveBorderRadiusTransition || pair.Key.HasActiveBackgroundColorTransition;
        }
        foreach (UiElement element in beforeSnapshot.Values.Keys)
            if (!candidates.ContainsKey(element) && IsRootedInThisRoot(element)) element.ClearStyleTransitionState();
        _hasActiveTransitions = hasActiveTransitions;
        _root.ClearPresentationInputsUnsettled();
    }

    internal void Advance(long timestamp)
    {
        if (!_hasActiveTransitions) return;
        var sampled = new Dictionary<UiElement, TransitionCandidatePair>(ReferenceEqualityComparer.Instance);
        foreach (UiElement element in UiNode.EnumerateAllElements(_root))
            if (element.HasCommittedBorderRadius || element.HasCommittedBackgroundColor)
                _ = SampleCommittedTransitions(element, timestamp, sampled);
        bool hasActiveTransitions = false;
        foreach (var pair in sampled)
        {
            pair.Key.CommitBorderRadiusFrame(pair.Value.BorderRadius);
            pair.Key.CommitBackgroundColorFrame(pair.Value.BackgroundColor);
            hasActiveTransitions |= pair.Key.HasActiveBorderRadiusTransition || pair.Key.HasActiveBackgroundColorTransition;
        }
        _hasActiveTransitions = hasActiveTransitions;
    }

    internal void Cancel()
    {
        _root.MarkPresentationInputsUnsettled();
        foreach (UiElement element in UiNode.EnumerateAllElements(_root)) element.ClearStyleTransitionState();
        _hasActiveTransitions = false;
    }

    private static TransitionCandidatePair SampleCommittedTransitions(UiElement element, long timestamp,
        Dictionary<UiElement, TransitionCandidatePair> candidates)
    {
        if (candidates.TryGetValue(element, out var cached)) return cached;
        double? inheritedRadius = null;
        EffectiveStyle<RgbaColor?>? inheritedBackground = null;
        UiElement? radiusParent = element.CommittedBorderRadiusSource.InheritedFrom;
        UiElement? backgroundParent = element.CommittedBackgroundColorSource.InheritedFrom;
        if (radiusParent is not null)
            inheritedRadius = SampleCommittedTransitions(radiusParent, timestamp, candidates).BorderRadius.Presentation?.Value;
        if (backgroundParent is not null)
            inheritedBackground = SampleCommittedTransitions(backgroundParent, timestamp, candidates).BackgroundColor.Presentation;
        var candidate = new TransitionCandidatePair(
            element.BuildBorderRadiusFrame(timestamp, inheritedRadius),
            element.BuildBackgroundColorFrame(timestamp, inheritedBackground));
        candidates[element] = candidate;
        return candidate;
    }
}
