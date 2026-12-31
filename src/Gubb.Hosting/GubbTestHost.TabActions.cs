using Gubb.Controls;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

public static partial class GubbTestHost
{
    internal static TestingObservation ObserveTestingTabAction(TestingWindow window, TestingElement element,
        UiElement found, TestingRequest request, ControlCoordinator coordinator, LogicalBounds viewport,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked, TestingWaylandObservation? wayland)
    {
        if (window.Host != "Win32" && !IsAuthenticatedWaylandWindow(window, wayland))
            return new TestingObservation("unsupported", window, element,
                Detail: "Typed TabView input actions require an authenticated Win32 or Wayland window.")
                { TabActionProtocol = TestingProtocol.TabViewActionProtocolName, Wayland = wayland };
        if (found is not TabView tabs)
            return new TestingObservation("unsupported", window, element,
                Detail: "Typed TabView actions require a TabView element.")
                { TabActionProtocol = TestingProtocol.TabViewActionProtocolName, Wayland = wayland };
        if (tabs.IsPendingCompiledLoad || tabs.IsPageMutationInProgress)
            return new TestingObservation("not-ready", window, element,
                Detail: "The TabView has no committed page structure yet.")
                { TabActionProtocol = TestingProtocol.TabViewActionProtocolName, Wayland = wayland };

        int pageCount = tabs.PageCount;
        if (pageCount > TestingProtocol.MaximumTabStatePageCount)
            return new TestingObservation("overflow", window, element,
                Detail: $"The TabView page count exceeds the {TestingProtocol.MaximumTabStatePageCount}-page action limit.")
                { TabActionProtocol = TestingProtocol.TabViewActionProtocolName, Wayland = wayland };
        int selected = tabs.SelectedIndex;
        if (pageCount == 0 ? selected != -1 : selected < 0 || selected >= pageCount)
            return new TestingObservation("error", window, element,
                Detail: "The committed TabView selected index is outside its page range.")
                { TabActionProtocol = TestingProtocol.TabViewActionProtocolName, Wayland = wayland };
        TabView? transferPeer = tabs.LinkedTransferPeer;
        var pages = request.TabActionTarget is null ? new TestingTabActionPage[pageCount] : [];
        int textLength = 0;
        for (int index = 0; index < pages.Length; index++)
        {
            UiElement page = tabs.GetPage(index);
            Button header = tabs.TestingHeader(index);
            Button close = tabs.TestingCloseButton(index);
            string title = header.Caption;
            string? runtimeId = page.Id;
            int idLength = runtimeId?.Length ?? 0;
            if (title.Length > TestingProtocol.MaximumTabStateTextLength - textLength ||
                idLength > TestingProtocol.MaximumTabStateTextLength - textLength - title.Length)
                return new TestingObservation("overflow", window, element,
                    Detail: $"The TabView titles and page IDs exceed the {TestingProtocol.MaximumTabStateTextLength}-UTF-16-unit action limit.")
                    { TabActionProtocol = TestingProtocol.TabViewActionProtocolName, Wayland = wayland };
            textLength += title.Length + idLength;
            pages[index] = new TestingTabActionPage(index, title, runtimeId,
                TabView.GetTestingIdentity(page), page.AttachmentVersion,
                TabView.GetTestingIdentity(header), header.AttachmentVersion,
                ControlEnabledState.IsEnabled(header), IsVisibleForTesting(header),
                GetTabActionGeometry(coordinator, header, viewport, request.X, request.Y, window.Revision),
                TabView.GetTestingIdentity(close), close.AttachmentVersion,
                ControlEnabledState.IsEnabled(close), IsVisibleForTesting(close),
                GetTabActionGeometry(coordinator, close, viewport, request.X, request.Y, window.Revision),
                tabs.DockLink is not null && transferPeer is not null &&
                    tabs.IsLinkedTransferPairAttached(transferPeer) && coordinator.AreTabViewDockEndpointsEligible(tabs, transferPeer) &&
                    tabs.CanTransferPageTo(transferPeer, page, out _));
        }
        TestingTabActionButton? newTab = null;
        if (tabs.TestingNewTabButton is { } addButton)
            newTab = new TestingTabActionButton(TabView.GetTestingIdentity(addButton), addButton.AttachmentVersion,
                ControlEnabledState.IsEnabled(addButton), IsVisibleForTesting(addButton),
                GetTabActionGeometry(coordinator, addButton, viewport, request.X, request.Y, window.Revision));

        var state = new TestingTabActionState(tabs.TestingIdentity, tabs.AttachmentVersion,
            tabs.StructureRevision, selected < 0 ? null : selected,
            Array.AsReadOnly(pages), newTab, DockLinkIdentity: tabs.DockLink?.TestingIdentity ?? 0,
            PeerOwnerIdentity: tabs.LinkedTransferPeer?.TestingIdentity ?? 0,
            PeerOwnerAttachment: tabs.LinkedTransferPeer?.AttachmentVersion ?? 0,
            PeerStructureRevision: tabs.LinkedTransferPeer?.StructureRevision ?? 0,
            CanTransferPages: tabs.LinkedTransferPeer is { } peer && tabs.DockLink is not null &&
                tabs.IsLinkedTransferPairAttached(peer) && coordinator.AreTabViewDockEndpointsEligible(tabs, peer),
            ActiveTransferPeerOwnerIdentity: GetActiveTransferPeerIdentity(tabs, coordinator));
        if (request.TabActionTarget is not { } target)
            return new TestingObservation("ok", window, element) { TabAction = state, Wayland = wayland };

        string? refusal = !CanAdmitTabAction(tabs, coordinator, facts, surfaceVisible, inputBlocked)
            ? "input-or-window-blocked" : target.OwnerIdentity != tabs.TestingIdentity ||
                target.OwnerAttachment != tabs.AttachmentVersion ? "owner-replaced" :
            target.StructureRevision != tabs.StructureRevision ? "structure-changed" : null;
        Control? button = null;
        TestingTabActionGeometry? geometry = null;
        UiElement? pageTarget = null;
        if (refusal is null && target.Action == "add")
        {
            if (target.Index != -1 || target.PageIdentity != 0 || target.PageAttachment != 0 ||
                tabs.TestingNewTabButton is not { } currentAdd ||
                TabView.GetTestingIdentity(currentAdd) != target.ButtonIdentity || currentAdd.AttachmentVersion != target.ButtonAttachment)
                refusal = "add-button-replaced";
            else
            {
                button = currentAdd;
                geometry = GetTabActionGeometry(coordinator, currentAdd, viewport, target.X, target.Y, window.Revision);
            }
        }
        else if (refusal is null && (uint)target.Index < (uint)pageCount)
        {
            pageTarget = tabs.GetPage(target.Index);
            Button currentButton = target.Action switch
            {
                "select" => tabs.TestingHeader(target.Index),
                "close" => tabs.TestingCloseButton(target.Index),
                _ => null!
            };
            bool allowedAction = target.Action == "select" || target.Action == "close" && tabs.ShowCloseButtons;
            if (!allowedAction || TabView.GetTestingIdentity(pageTarget) != target.PageIdentity ||
                pageTarget.AttachmentVersion != target.PageAttachment ||
                TabView.GetTestingIdentity(currentButton) != target.ButtonIdentity ||
                currentButton.AttachmentVersion != target.ButtonAttachment)
                refusal = "page-or-button-replaced";
            else
            {
                button = currentButton;
                geometry = GetTabActionGeometry(coordinator, currentButton, viewport, target.X, target.Y, window.Revision);
            }
        }
        else if (refusal is null) refusal = "page-ordinal-out-of-range";

        if (refusal is null && (button is null || !ControlEnabledState.IsEnabled(button) || !IsVisibleForTesting(button)))
            refusal = "button-disabled-or-hidden";
        double roundingTolerance = 0.5 / window.Scale;
        if (refusal is null && (geometry is null || !SameTabActionGeometry(target.ExpectedGeometry, geometry) ||
            Math.Abs(target.X - target.ExpectedGeometry.HitX) > roundingTolerance ||
            Math.Abs(target.Y - target.ExpectedGeometry.HitY) > roundingTolerance))
            refusal = "button-layout-or-hit-changed";
        if (refusal is null && (target.X != geometry!.HitX || target.Y != geometry.HitY))
            refusal = "hit-point-changed";
        return new TestingObservation("ok", window, element)
        {
            TabAction = state with { Action = new TestingTabActionAdmission(refusal is null, refusal, geometry) },
            Wayland = wayland
        };
    }

    private static bool CanAdmitTabAction(TabView tabs, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked) =>
        tabs.IsEnabled && !tabs.IsDisposed && !tabs.IsDetaching && !tabs.IsPageMutationInProgress &&
        surfaceVisible && !inputBlocked && facts.HostAlive && facts.Active && !facts.NativeGestureActive &&
        !facts.NativeInputBlocked && !coordinator.HasInputOwner;

    private static TestingTabActionGeometry? GetTabActionGeometry(ControlCoordinator coordinator, Button button,
        LogicalBounds viewport, double? requestedX, double? requestedY, long layoutRevision)
    {
        if (button.IsDisposed || !IsVisibleForTesting(button) ||
            !coordinator.TryGetDisplayPlacement(button, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true)) return null;
        static bool Encloses(LogicalBounds outer, LogicalBounds inner) =>
            inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

        if (bounds.Width <= 0 || bounds.Height <= 0 || !Encloses(clip, bounds) || !Encloses(viewport, bounds))
            return null;
        // Intersecting then subtracting fractional edges can change an otherwise identical width by a floating-point unit.
        LogicalBounds visible = bounds;
        TestingRequest request = new(X: requestedX, Y: requestedY);
        (double X, double Y)? hit = FindTestHit(coordinator, button, visible, request);
        if (hit is null) return null;
        return new TestingTabActionGeometry(bounds.X, bounds.Y, bounds.Width, bounds.Height,
            visible.X, visible.Y, visible.Width, visible.Height, hit.Value.X, hit.Value.Y,
            layoutRevision);
    }

    private static bool SameTabActionGeometry(TestingTabActionGeometry expected, TestingTabActionGeometry? actual) =>
        actual is not null && expected.Left == actual.Left && expected.Top == actual.Top &&
        expected.Width == actual.Width && expected.Height == actual.Height &&
        expected.ClipLeft == actual.ClipLeft && expected.ClipTop == actual.ClipTop &&
        expected.ClipWidth == actual.ClipWidth && expected.ClipHeight == actual.ClipHeight &&
        expected.LayoutRevision == actual.LayoutRevision;

    private static long GetActiveTransferPeerIdentity(TabView tabs, ControlCoordinator coordinator)
    {
        TabView? peer = tabs.LinkedTransferPeer;
        if (peer is null || !tabs.IsLinkedTransferPairAttached(peer)) return 0;

        for (int index = 0; index < tabs.PageCount; index++)
        {
            TabView? transferTarget = tabs.GetTransferTargetForDrawing(tabs.TestingHeader(index));
            if (ReferenceEquals(transferTarget, peer) && coordinator.HasActiveTabPageTransferGesture(tabs, peer))
                return peer.TestingIdentity;
        }

        return 0;
    }
}
