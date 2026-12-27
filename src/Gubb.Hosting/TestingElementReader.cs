using System.Runtime.CompilerServices;
using System.Text.Json;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

internal static class TestingElementReader
{
    internal sealed record ControlInspectionRead(ControlInspectionSnapshot Snapshot, string? FailureDetail,
        bool DuplicateRegionName, bool IsStale, bool IsInsideTextEditor);

    private sealed class ElementIdentity(long value) { internal long Value { get; } = value; }
    private static readonly ConditionalWeakTable<UiElement, ElementIdentity> ElementIdentities = new();
    private static long _nextElementIdentity;
    internal const int MaximumObservedElements = 16_384;

    internal static long TestingIdentity(UiElement element) => ElementIdentities.GetValue(element,
        _ => new ElementIdentity(Interlocked.Increment(ref _nextElementIdentity))).Value;

    internal static bool HasTestingIdentity(UiElement element, long identity) =>
        ElementIdentities.TryGetValue(element, out ElementIdentity? existing) && existing.Value == identity;

    internal static string? GetTestingScope(UiElement element)
    {
        var scopes = new Stack<string>();
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance scope) scopes.Push(scope.Id ?? "(unnamed instance)");
        return scopes.Count == 0 ? null : string.Join("/", scopes);
    }

    internal static string DescribeTestingScope(UiElement element) => GetTestingScope(element) ?? "the window root";

    internal static (string Status, string? Text) GetLiveCaption(UiElement element, bool visible)
    {
        if (!visible) return ("hidden", null);

        for (UiNode? current = element; current is UiElement ancestor; current = current.Parent)
            if (ancestor is TextBox or TextEditor or ComboBox)
                return ("omitted", null);

        string? caption;
        int maximumLength;
        if (element is Label label)
        {
            caption = label.Text;
            maximumLength = TestingProtocol.MaximumTextStateLength;
        }
        else if (element is Button button)
        {
            if (button.SuppressCaptionDrawing) return ("suppressed", null);
            caption = Button.DisplayCaption(button.Caption);
            maximumLength = TestingProtocol.MaximumControlValueTextLength;
        }
        else
        {
            return ("omitted", null);
        }

        if (caption.Length > maximumLength) return ("over-limit", null);
        return caption.Length == 0 ? ("empty", string.Empty) : ("exact", caption);
    }

    internal static UiInstance? FindNearestInstance(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        return null;
    }

    internal static long? FindNearestInstanceIdentity(UiElement element) => FindNearestInstance(element) is { } instance
        ? TestingIdentity(instance) : null;

    internal static TestingExactTargetReference CreateExactTargetReference(string windowId, UiRoot root,
        UiElement element) => new(windowId, TestingProtocol.LiveInspectionWindowScopeName,
        TestingIdentity(root), root.AttachmentVersion, TestingIdentity(element), element.AttachmentVersion,
        element.Parent is { } parent ? TestingIdentity(parent) : null, FindNearestInstanceIdentity(element));

    internal static UiElement? GetCurrentAssociatedTarget(UiElement root, UiElement? target)
    {
        if (target is null || target.IsDisposed || target.IsDetaching || target.OwnerThreadId is null ||
            !IsStoredVisibleForInspection(target))
            return null;

        for (UiElement? current = target; current is not null; current = current.Parent)
            if (ReferenceEquals(current, root)) return target;

        return null;
    }

    internal static bool TryGetObservationPlacement(UiElement element, ControlCoordinator coordinator,
        LogicalBounds viewport, out LogicalBounds placed, out LogicalBounds ancestorClip,
        out LogicalBounds clipped)
    {
        clipped = default;
        if (!coordinator.TryGetObservationPlacement(element, out placed, out ancestorClip)) return false;
        clipped = placed.Intersect(ancestorClip).Intersect(viewport);
        return true;
    }

    internal static bool TryGetInspectionRegionGeometry(Control control, ControlInspectionRegion region,
        ControlCoordinator coordinator, LogicalBounds viewport, out LogicalBounds clippedRegion)
    {
        clippedRegion = default;
        if (!TryGetObservationPlacement(control, coordinator, viewport,
            out _, out LogicalBounds ancestorClip, out _))
            return false;

        LogicalBounds sourceContent = coordinator.GetContentBounds(control);
        DisplayTransform transform = coordinator.GetDisplayTransform(control);
        LogicalBounds displayedContent = transform.Map(sourceContent);
        if (displayedContent.Width <= 0 || displayedContent.Height <= 0) return false;
        LogicalBounds sourceRegion = new(sourceContent.X + region.Bounds.X, sourceContent.Y + region.Bounds.Y,
            region.Bounds.Width, region.Bounds.Height);
        LogicalBounds displayedRegion = transform.Map(sourceRegion);
        clippedRegion = displayedRegion.Intersect(displayedContent).Intersect(ancestorClip).Intersect(viewport);
        return true;
    }

    internal static bool IsTestingElementFocused(UiElement element, ControlCoordinator coordinator) =>
        element is SplitButton split
            ? split.OwnsInputPart(split.PrimaryButton) && coordinator.IsFocusedControlForOwner(split.PrimaryButton)
            : element.IsFocused;

    internal static TestingBounds ToTestingBounds(LogicalBounds bounds) =>
        new(bounds.X, bounds.Y, bounds.Width, bounds.Height);

    internal static ControlInspectionRead CaptureControlInspection(UiRoot root, UiElement target,
        TestingExactTargetReference exact, string? requestedId, int ownerThreadId, ControlCoordinator coordinator,
        CancellationToken token)
    {
        if (!IsCurrentInspectionTarget(root, target, exact, requestedId, ownerThreadId, token,
            checkMarker: false))
            return new(EmptyInspection(), null, false, true, false);

        if (IsInsideTextEditor(target))
            return new(EmptyInspection(), null, false, false, true);

        LogicalBounds? localContentBounds = null;
        if (target is Control control && coordinator.TryGetObservationPlacement(target, out _, out _))
        {
            LogicalBounds placedContent = coordinator.GetContentBounds(control);
            localContentBounds = new LogicalBounds(0, 0, placedContent.Width, placedContent.Height);
        }

        ControlInspectionSnapshot snapshot;
        string? failureDetail = null;
        bool duplicateRegionName = false;
        try
        {
            snapshot = target is Control targetControl
                ? targetControl.CaptureInspection(localContentBounds)
                : new ControlInspectionSnapshot(Array.Empty<ControlInspectionValue>(), Array.Empty<ControlInspectionRegion>());
        }
        catch (ControlInspectionDeclarationException error)
        {
            snapshot = EmptyInspection();
            failureDetail = error.Message;
            duplicateRegionName = error.DuplicateRegionName;
        }
        catch (Exception)
        {
            snapshot = EmptyInspection();
            failureDetail = "The selected control's inspection contribution failed.";
        }

        bool isStale = !IsCurrentInspectionTarget(root, target, exact, requestedId, ownerThreadId, token,
            checkMarker: true) ||
            !coordinator.HasCompletedObservationLayout;
        return new(snapshot, failureDetail, duplicateRegionName, isStale, false);
    }

    internal static bool IsInsideTextEditor(UiElement target)
    {
        for (UiElement? current = target; current is not null; current = current.Parent)
            if (current is TextBox or TextEditor or ComboBox) return true;
        return false;
    }

    private static bool IsCurrentInspectionTarget(UiRoot root, UiElement target,
        TestingExactTargetReference exact, string? requestedId, int ownerThreadId, CancellationToken token,
        bool checkMarker)
    {
        if (root.IsDisposed || root.IsDetaching || target.IsDisposed || target.IsDetaching ||
            target.OwnerThreadId != ownerThreadId || requestedId is not null &&
            !string.Equals(requestedId, target.Id, StringComparison.Ordinal) ||
            TestingIdentity(target) != exact.Identity || target.AttachmentVersion != exact.Attachment)
            return false;

        if (checkMarker && exact.Marker is not null)
            return ResolveExactTarget(root, exact.WindowId, exact, token, out UiElement? currentTarget, out _) is null &&
                ReferenceEquals(currentTarget, target);

        UiElement? scopeRoot = null;
        bool isWithinWindow = false;
        for (UiElement? current = target; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, root)) isWithinWindow = true;
            if (HasTestingIdentity(current, exact.RootIdentity) && current.AttachmentVersion == exact.RootAttachment)
                scopeRoot = current;
        }
        if (!isWithinWindow || scopeRoot is null ||
            exact.Scope == TestingProtocol.LiveInspectionWindowScopeName && !ReferenceEquals(scopeRoot, root))
            return false;

        long? parentIdentity = target.Parent is { } parent ? TestingIdentity(parent) : null;
        if (parentIdentity != exact.ParentIdentity || FindNearestInstanceIdentity(target) != exact.NearestInstanceIdentity)
            return false;

        return true;
    }

    private static ControlInspectionSnapshot EmptyInspection() =>
        new(Array.Empty<ControlInspectionValue>(), Array.Empty<ControlInspectionRegion>());

    internal static TestingLiveInspectionPage? ReadLiveInspectionPage(UiElement root, string pageScope,
        long rootIdentity, long rootAttachment, ControlCoordinator coordinator, LogicalBounds viewport,
        TestingLiveInspectionRequest request, CancellationToken token, int maximumRowsBytes,
        out string status, out string? detail)
    {
        status = "ok";
        detail = null;
        if (root.IsDisposed || root.IsDetaching || TestingIdentity(root) != rootIdentity ||
            root.AttachmentVersion != rootAttachment)
        {
            status = "stale";
            detail = "The live inspection root changed before the page could be read.";
            return null;
        }

        bool startAfterContinuation = request.ContinuationIdentity is null;
        int visited = 0;
        var rows = new List<TestingLiveInspectionElement>();
        int serializedRowsLength = 0;
        foreach (var candidate in EnumerateLiveInspectionElements(root, token))
        {
            if (++visited > MaximumObservedElements)
            {
                status = "overflow";
                detail = "The live inspection subtree exceeds the element limit.";
                return null;
            }

            UiElement element = candidate.Element;
            long identity = TestingIdentity(element);
            if (!startAfterContinuation)
            {
                if (identity == request.ContinuationIdentity &&
                    element.AttachmentVersion == request.ContinuationAttachment)
                    startAfterContinuation = true;
                continue;
            }

            (string captionStatus, string? captionText) = GetLiveCaption(element, candidate.Visible);
            TestingBounds? logicalBounds = null;
            TestingBounds? clippedBounds = null;
            if (TryGetObservationPlacement(element, coordinator, viewport,
                out LogicalBounds placed, out _, out LogicalBounds clipped))
            {
                logicalBounds = ToTestingBounds(placed);
                clippedBounds = ToTestingBounds(clipped);
            }

            UiElement? parent = element.Parent;
            UiInstance? nearestInstance = FindNearestInstance(element);
            UiElement? associatedTarget = element is Label label
                ? GetCurrentAssociatedTarget(root, label.Target)
                : null;
            var row = new TestingLiveInspectionElement(identity, element.AttachmentVersion,
                parent is null ? null : TestingIdentity(parent),
                nearestInstance is null ? null : TestingIdentity(nearestInstance), element.Id,
                element.TestingControlKind, ControlEnabledState.IsEnabled(element), candidate.Visible,
                IsTestingElementFocused(element, coordinator), captionStatus, captionText,
                logicalBounds, clippedBounds)
            {
                AssociatedTargetIdentity = associatedTarget is null ? null : TestingIdentity(associatedTarget),
                AssociatedTargetAttachment = associatedTarget?.AttachmentVersion
            };
            rows.Add(row);

            int rowLength = JsonSerializer.SerializeToUtf8Bytes(row).Length;
            int separatorLength = rows.Count == 1 ? 0 : 1;
            int candidateRowsLength = serializedRowsLength + separatorLength + rowLength;
            if (candidateRowsLength <= maximumRowsBytes)
            {
                serializedRowsLength = candidateRowsLength;
                continue;
            }

            rows.RemoveAt(rows.Count - 1);
            if (rows.Count == 0)
            {
                status = "overflow";
                detail = "One live inspection record cannot fit in the protocol message limit.";
                return null;
            }

            TestingLiveInspectionElement last = rows[^1];
            return new TestingLiveInspectionPage(pageScope, rootIdentity, rootAttachment,
                rows, HasMore: true, last.Identity, last.Attachment);
        }

        if (!startAfterContinuation)
        {
            status = "stale";
            detail = "The live inspection continuation element is no longer in this subtree.";
            return null;
        }

        return new TestingLiveInspectionPage(pageScope, rootIdentity, rootAttachment, rows, HasMore: false);
    }

    internal static string? ResolveExactTarget(UiRoot windowRoot, string windowId,
        TestingExactTargetReference exact, CancellationToken token, out UiElement? target, out string? detail)
    {
        target = null;
        detail = null;
        if (exact.WindowId != windowId)
        {
            detail = "The exact target belongs to a different window.";
            return "stale";
        }

        UiElement? scopeRoot = exact.Scope == TestingProtocol.LiveInspectionWindowScopeName
            ? windowRoot : null;
        if (scopeRoot is not null &&
            (TestingIdentity(scopeRoot) != exact.RootIdentity || scopeRoot.AttachmentVersion != exact.RootAttachment))
        {
            detail = "The inspected window root has changed.";
            return "stale";
        }

        UiElement? markerElement = null;
        int visited = 0;
        foreach ((UiElement element, _) in EnumerateLiveInspectionElements(windowRoot, token))
        {
            if (++visited > MaximumObservedElements)
            {
                detail = "The exact target search exceeds the element limit.";
                return "overflow";
            }

            if (scopeRoot is null && HasTestingIdentity(element, exact.RootIdentity) &&
                element.AttachmentVersion == exact.RootAttachment)
                scopeRoot = element;
            if (scopeRoot is null || !IsWithinInspectionScope(element, scopeRoot)) continue;

            if (HasTestingIdentity(element, exact.Identity) && element.AttachmentVersion == exact.Attachment)
                target = element;
            if (exact.Marker is { } marker && HasTestingIdentity(element, marker.Identity) &&
                element.AttachmentVersion == marker.Attachment)
                markerElement = element;
            if (target is not null && (exact.Marker is null || markerElement is not null)) break;
        }

        if (scopeRoot is null || target is null)
        {
            detail = "The exact inspected target is no longer present in its recorded scope.";
            return "stale";
        }

        long? parentIdentity = target.Parent is { } parent ? TestingIdentity(parent) : null;
        long? nearestInstanceIdentity = FindNearestInstanceIdentity(target);
        if (parentIdentity != exact.ParentIdentity || nearestInstanceIdentity != exact.NearestInstanceIdentity)
        {
            detail = "The exact inspected target has moved to a different parent or instance.";
            return "stale";
        }

        if (exact.Marker is { } requestedMarker)
        {
            if (markerElement is not Label label || !IsStoredVisibleForInspection(label) ||
                GetLiveCaption(label, visible: true) is not ("exact", { } caption) ||
                !string.Equals(caption, requestedMarker.Caption, StringComparison.Ordinal))
            {
                detail = "The identifying label has changed, become hidden or left the inspected scope.";
                return "stale";
            }

            bool relationMatches = requestedMarker.Relation switch
            {
                TestingProtocol.ExactTargetSameRowRelation => ReferenceEquals(label.Parent, target.Parent),
                TestingProtocol.ExactTargetFollowingTextBoxRelation => IsFollowingTextBoxBeforeNextLabel(label, target),
                TestingProtocol.ExactTargetLabelTargetRelation => ReferenceEquals(label.Target, target),
                _ => false
            };
            if (!relationMatches)
            {
                detail = "The identifying label no longer has the recorded relationship to the target.";
                return "stale";
            }
        }

        return null;
    }

    private static bool IsWithinInspectionScope(UiElement element, UiElement scopeRoot)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, scopeRoot)) return true;
        return false;
    }

    private static bool IsFollowingTextBoxBeforeNextLabel(Label label, UiElement target)
    {
        if (target is not TextBox || label.Parent is not UiElement parent || !ReferenceEquals(parent, target.Parent))
            return false;

        bool labelSeen = false;
        TextBox? followingTextBox = null;
        foreach (UiNode child in parent.InternalChildren)
        {
            if (ReferenceEquals(child, label))
            {
                labelSeen = true;
                continue;
            }
            if (!labelSeen) continue;
            if (child is Label) break;
            if (child is TextBox textBox)
            {
                if (followingTextBox is not null) return false;
                followingTextBox = textBox;
            }
        }

        return ReferenceEquals(followingTextBox, target);
    }

    internal static bool TryFindLiveInspectionRoot(UiRoot windowRoot, long identity, long attachment,
        CancellationToken token, out UiElement? root, out bool exceededLimit)
    {
        int visited = 0;
        foreach ((UiElement candidate, _) in EnumerateLiveInspectionElements(windowRoot, token))
        {
            if (++visited > MaximumObservedElements)
            {
                root = null;
                exceededLimit = true;
                return false;
            }

            if (candidate.IsDisposed || candidate.IsDetaching || !HasTestingIdentity(candidate, identity) ||
                candidate.AttachmentVersion != attachment)
                continue;
            root = candidate;
            exceededLimit = false;
            return true;
        }

        root = null;
        exceededLimit = false;
        return false;
    }

    internal static IEnumerable<(UiElement Element, bool Visible)> EnumerateLiveInspectionElements(
        UiElement root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (root.IsDisposed || root.IsDetaching) yield break;

        bool rootDisplayParticipates = IsInDisplayedBranch(root);
        var pending = new Stack<UiElement>();
        pending.Push(root);
        while (pending.TryPop(out UiElement? element))
        {
            token.ThrowIfCancellationRequested();
            if (element.IsDisposed || element.IsDetaching) continue;

            bool displayParticipates = ReferenceEquals(element, root)
                ? rootDisplayParticipates
                : element.StoredDisplay != LayoutDisplay.None;
            bool visible = displayParticipates && element.StoredVisibility == VisibilityMode.Visible;
            yield return (element, visible);
            if (!displayParticipates) continue;

            IReadOnlyList<UiNode> children = element.InternalChildren;
            for (int index = children.Count - 1; index >= 0; index--)
                if (children[index] is UiElement child)
                    pending.Push(child);
        }
    }

    internal static bool IsStoredVisibleForInspection(UiElement element) =>
        element.StoredVisibility == VisibilityMode.Visible && IsInDisplayedBranch(element);

    private static bool IsInDisplayedBranch(UiElement element)
    {
        for (UiNode? current = element; current is UiElement ancestor; current = current.Parent)
            if (ancestor.StoredDisplay == LayoutDisplay.None) return false;
        return true;
    }

    internal static string? FindTestingTarget(UiElement root, UiElement? resolvedDialogControl, string id,
        CancellationToken token, out UiElement? found, out string? detail)
    {
        found = resolvedDialogControl;
        detail = null;
        if (resolvedDialogControl is not null)
            return null;

        int count = 0;
        foreach (UiElement candidate in UiNode.EnumerateAllElements(root))
        {
            if (++count > MaximumObservedElements)
            {
                detail = "The live tree exceeds the observation limit.";
                return "error";
            }
            token.ThrowIfCancellationRequested();
            if (candidate.IsDisposed || candidate.IsDetaching || !string.Equals(candidate.Id, id, StringComparison.Ordinal))
                continue;
            if (found is not null)
            {
                detail = $"The ID occurs in both {DescribeTestingScope(found)} and {DescribeTestingScope(candidate)}.";
                return "ambiguous";
            }
            found = candidate;
        }
        if (found is null) return "missing";
        return null;
    }
}
