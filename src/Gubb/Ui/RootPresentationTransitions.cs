using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

internal sealed class RootPresentationTransitions
{
    private readonly UiRoot _root;
    private bool _hasActiveTransitions;
    private int _participantCountEstimate;

    private readonly record struct TransitionCandidatePair(CornerValues<UiElement.RadiusPresentationCandidate> BorderRadii,
        UiElement.BackgroundColorPresentationCandidate BackgroundColor,
        CornerValues<UiElement.BorderColorPresentationCandidate> BorderColours,
        UiElement.BoxShadowPresentationCandidate BoxShadow, UiElement.OpacityPresentationCandidate Opacity,
        UiElement.TransformPresentationCandidate Transform);
    private readonly record struct CommitCandidatePair(CornerValues<UiElement.RadiusPresentationCandidate> BorderRadii,
        UiElement.BackgroundColorPresentationCandidate BackgroundColor,
        UiElement.AdditionalTransitionState? AdditionalTransitions);

    internal RootPresentationTransitions(UiRoot root) => _root = root ?? throw new ArgumentNullException(nameof(root));

    internal bool HasActiveTransitions => _hasActiveTransitions;

    internal void Commit(long timestamp)
    {
        var candidates = new Dictionary<UiElement, CommitCandidatePair>(_participantCountEstimate,
            ReferenceEqualityComparer.Instance);
        Dictionary<UiElement, CommitCandidatePair>? inheritedSamples = null;
        List<UiElement>? hiddenSubtreeRoots = null;
        CommitCandidatePair SampleCommittedInheritance(UiElement element)
        {
            inheritedSamples ??= new Dictionary<UiElement, CommitCandidatePair>(ReferenceEqualityComparer.Instance);
            if (inheritedSamples.TryGetValue(element, out CommitCandidatePair cached)) return cached;

            CornerValues<UiElement.RadiusPresentationCandidate> borderRadii = default;
            for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
            {
                StyleProperty<double> corner = StyleProperties.BorderRadiusCorners[index];
                borderRadii[index] = SampleCommittedBorderRadius(element, corner, index);
            }

            var sample = new CommitCandidatePair(borderRadii,
                SampleCommittedBackgroundColor(element), null);
            inheritedSamples.Add(element, sample);
            return sample;
        }
        UiElement.RadiusPresentationCandidate SampleCommittedBorderRadius(UiElement element,
            StyleProperty<double> corner, int index)
        {
            UiElement? parent = element.GetCommittedBorderRadiusSource(corner).InheritedFrom;
            double? inheritedPresentation = parent is null
                ? null
                : SampleCommittedInheritance(parent).BorderRadii[index].Presentation?.Value;
            return element.BuildBorderRadiusFrame(corner, timestamp, inheritedPresentation);
        }
        UiElement.BackgroundColorPresentationCandidate SampleCommittedBackgroundColor(UiElement element)
        {
            UiElement? parent = element.CommittedBackgroundColorSource.InheritedFrom;
            EffectiveStyle<RgbaColor?>? inheritedPresentation = parent is null
                ? null
                : SampleCommittedInheritance(parent).BackgroundColor.Presentation;
            return element.BuildBackgroundColorFrame(timestamp, inheritedPresentation);
        }
        void Visit(UiNode node)
        {
            if (node is UiElement omitted && omitted.StoredDisplay == LayoutDisplay.None)
            {
                if (omitted.HasPresentedStyleBaseline)
                {
                    hiddenSubtreeRoots ??= [];
                    hiddenSubtreeRoots.Add(omitted);
                }
                return;
            }

            if (node is UiElement element)
            {
                CornerValues<UiElement.RadiusPresentationCandidate> radiusCandidates = default;
                for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
                {
                    StyleProperty<double> corner = StyleProperties.BorderRadiusCorners[index];
                    bool hasRadiusTarget = element.TryGetBorderRadiusTarget(corner, out EffectiveStyle<double> currentRadiusTarget);
                    double beforeRadius = element.HasCommittedBorderRadiusCorner(index)
                        ? SampleCommittedBorderRadius(element, corner, index).Presentation?.Value ?? 0
                        : hasRadiusTarget ? currentRadiusTarget.Value : 0;
                    double? inheritedRadius = null;
                    if (hasRadiusTarget &&
                        currentRadiusTarget.Source.Origin == StyleOrigin.Inherited &&
                        currentRadiusTarget.Source.InheritedFrom is UiElement radiusParent)
                        inheritedRadius = candidates.TryGetValue(radiusParent, out CommitCandidatePair radiusParentCandidate)
                            ? radiusParentCandidate.BorderRadii[index].Presentation?.Value
                            : SampleCommittedInheritance(radiusParent).BorderRadii[index].Presentation?.Value;
                    radiusCandidates[index] = hasRadiusTarget
                        ? element.BuildBorderRadiusUpdate(corner, currentRadiusTarget, beforeRadius, timestamp,
                            rendered: true, inheritedPresentation: inheritedRadius)
                        : default;
                }
                RgbaColor? beforeBackground = element.HasCommittedBackgroundColor
                    ? SampleCommittedBackgroundColor(element).Presentation?.Value :
                    element.TryGetBackgroundColorTarget(out var oldBackgroundTarget) ? oldBackgroundTarget.Value : null;
                EffectiveStyle<RgbaColor?>? inheritedBackground = null;
                if (element.TryGetBackgroundColorTarget(out var currentBackgroundTarget) &&
                    currentBackgroundTarget.Source.Origin == StyleOrigin.Inherited &&
                    currentBackgroundTarget.Source.InheritedFrom is UiElement backgroundParent)
                    inheritedBackground = candidates.TryGetValue(backgroundParent, out CommitCandidatePair backgroundParentCandidate)
                        ? backgroundParentCandidate.BackgroundColor.Presentation
                        : SampleCommittedInheritance(backgroundParent).BackgroundColor.Presentation;
                candidates[element] = new CommitCandidatePair(radiusCandidates,
                    element.BuildBackgroundColorUpdate(beforeBackground, timestamp, rendered: true, inheritedPresentation: inheritedBackground),
                    element.BuildAdditionalTransitionUpdate(timestamp));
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
        void ClearStyleTransitionSubtree(UiNode node)
        {
            if (node is UiElement element) element.ClearStyleTransitionState();
            foreach (UiNode child in node.InternalChildren) ClearStyleTransitionSubtree(child);
        }
        bool hasActiveTransitions = false;
        foreach (var pair in candidates)
        {
            for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
                pair.Key.CommitBorderRadiusUpdate(StyleProperties.BorderRadiusCorners[index], pair.Value.BorderRadii[index]);
            pair.Key.CommitBackgroundColorUpdate(pair.Value.BackgroundColor);
            pair.Key.CommitAdditionalTransitionUpdate(pair.Value.AdditionalTransitions);
            hasActiveTransitions |= pair.Key.HasActiveStyleTransitions;
            pair.Key.CommitPresentedStyleBaseline();
        }
        if (hiddenSubtreeRoots is not null)
            foreach (UiElement hiddenRoot in hiddenSubtreeRoots)
                if (IsRootedInThisRoot(hiddenRoot)) ClearStyleTransitionSubtree(hiddenRoot);
        _hasActiveTransitions = hasActiveTransitions;
        _participantCountEstimate = candidates.Count;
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
        Dictionary<UiElement, TransitionCandidatePair> candidates)
    {
        if (candidates.TryGetValue(element, out var cached)) return cached;
        TransitionCandidatePair candidate = BuildCommittedTransitions(element, timestamp, candidates);
        candidates[element] = candidate;
        return candidate;
    }

    private static TransitionCandidatePair BuildCommittedTransitions(UiElement element, long timestamp,
        Dictionary<UiElement, TransitionCandidatePair> candidates)
    {
        CornerValues<UiElement.RadiusPresentationCandidate> radiusCandidates = default;
        for (int index = 0; index < StyleProperties.BorderRadiusCorners.Count; index++)
        {
            StyleProperty<double> corner = StyleProperties.BorderRadiusCorners[index];
            UiElement? radiusParent = element.GetCommittedBorderRadiusSource(corner).InheritedFrom;
            double? inheritedRadius = radiusParent is null ? null :
                SampleCommittedTransitions(radiusParent, timestamp, candidates)
                    .BorderRadii[index].Presentation?.Value;
            radiusCandidates[index] = element.BuildBorderRadiusFrame(corner, timestamp, inheritedRadius);
        }
        UiElement? backgroundParent = element.CommittedBackgroundColorSource.InheritedFrom;
        EffectiveStyle<RgbaColor?>? inheritedBackground = backgroundParent is null ? null :
            SampleCommittedTransitions(backgroundParent, timestamp, candidates).BackgroundColor.Presentation;
        var background = element.BuildBackgroundColorFrame(timestamp, inheritedBackground);
        return new TransitionCandidatePair(radiusCandidates, background,
            BuildBorderColourFrames(element, timestamp),
            element.BuildBoxShadowFrame(timestamp), element.BuildOpacityFrame(timestamp), element.BuildTransformFrame(timestamp));
    }

    private static CornerValues<UiElement.BorderColorPresentationCandidate> BuildBorderColourFrames(
        UiElement element, long timestamp)
    {
        CornerValues<UiElement.BorderColorPresentationCandidate> candidates = default;
        for (int index = 0; index < 4; index++)
        {
            StyleProperty<RgbaColor?> property = UiElement.GetBorderColorProperty(index);
            candidates[index] = element.BuildBorderColorFrame(property, timestamp);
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
