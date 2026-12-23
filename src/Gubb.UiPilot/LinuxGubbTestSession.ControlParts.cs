using System.Diagnostics;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    protected override async Task ClickTreeViewLeafCoreAsync(GubbTestTreeViewLeafLocator locator,
        ActionAttempt attempt, CancellationToken token)
    {
        if (WindowInfo is not { Host: "Wayland", Handle: 0 } window || window.Id != locator.WindowId ||
            locator.Window.Host != "Wayland" || locator.Window.Handle != 0)
            throw new InvalidOperationException("The TreeView locator does not belong to the current Wayland window.");

        TestingTreeViewActionGeometry expectedGeometry = locator.Geometry;
        var target = new TestingTreeViewActionTarget(locator.TreeIdentity, locator.TreeAttachment, locator.Revision,
            locator.Path, locator.CaptionIdentity, locator.CaptionAttachment, expectedGeometry,
            expectedGeometry.HitX, expectedGeometry.HitY);

        async Task<TestingObservation> ObserveTarget(double? x, double? y)
        {
            TestingTreeViewActionTarget currentTarget = target;
            if (x is double hitX && y is double hitY)
                currentTarget = target with
                {
                    ExpectedGeometry = expectedGeometry with { HitX = hitX, HitY = hitY },
                    X = hitX,
                    Y = hitY
                };
            TestingObservation observation = await ObserveAsync(new TestingRequest(locator.Id)
            {
                TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName,
                TreeViewActionTarget = currentTarget
            }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
            if (observation.TreeViewActionProtocol != TestingProtocol.TreeViewActionProtocolName)
                throw new NotSupportedException("The application host does not support exact TreeView row actions.");
            if (observation.Status is "unsupported" or "ambiguous")
                throw new InvalidOperationException(observation.Detail ?? "The exact TreeView leaf is unavailable.");
            return observation;
        }

        bool IsAdmitted(TestingObservation observation) => observation is
            { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false, Id: var currentId },
                TreeViewAction: { Admitted: true, Geometry: not null } } &&
            currentId == locator.WindowId;

        bool SameTarget(TestingObservation first, TestingObservation second)
        {
            if (first.TreeViewAction is not { } left || second.TreeViewAction is not { } right ||
                left.TreeIdentity != right.TreeIdentity || left.TreeAttachment != right.TreeAttachment ||
                left.Revision != right.Revision || left.CaptionIdentity != right.CaptionIdentity ||
                left.CaptionAttachment != right.CaptionAttachment || !left.Path.SequenceEqual(right.Path))
                return false;
            return left.Geometry is { } leftGeometry && right.Geometry is { } rightGeometry &&
                SameTreeViewGeometry(expectedGeometry, leftGeometry) &&
                SameTreeViewGeometry(expectedGeometry, rightGeometry);
        }

        await ClickTypedPointAsync(attempt, token,
            (x, y, _) => ObserveTarget(x, y),
            observation => observation.TreeViewAction?.Geometry is { } geometry
                ? (geometry.HitX, geometry.HitY) : null,
            IsAdmitted,
            IsAdmitted,
            SameTarget).ConfigureAwait(false);
    }

    protected override async Task ClickTabActionCoreAsync(string id, string? dialogToken,
        TestingTabActionTarget target, string windowId, ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null) throw new NotSupportedException("Typed TabView actions do not support scoped dialogs.");
        if (WindowInfo is not { Host: "Wayland", Handle: 0 } window || window.Id != windowId)
            throw new InvalidOperationException("The TabView locator does not belong to the current Wayland window.");

        async Task<TestingObservation> ObserveAction(double? x, double? y)
        {
            TestingTabActionTarget currentTarget = target;
            if (x is double hitX && y is double hitY)
                currentTarget = target with
                {
                    ExpectedGeometry = target.ExpectedGeometry with { HitX = hitX, HitY = hitY },
                    X = hitX,
                    Y = hitY
                };
            TestingObservation observation = await ObserveAsync(new TestingRequest(id, currentTarget.X, currentTarget.Y)
            {
                TabActionProtocol = TestingProtocol.TabViewActionProtocolName,
                TabActionTarget = currentTarget
            }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
            if (observation.TabActionProtocol != TestingProtocol.TabViewActionProtocolName)
                throw new NotSupportedException("The application host does not support typed TabView actions.");
            if (observation.Status is "unsupported" or "ambiguous")
                throw new InvalidOperationException(observation.Detail ?? "The exact TabView action is unavailable.");
            if (observation is { Status: "ok", TabAction.Action: { Admitted: true } admittedAction })
            {
                if (admittedAction.Geometry is not { } geometry)
                    throw new InvalidOperationException("The admitted TabView action has no current hit geometry.");
                if (geometry.HitX != currentTarget.X || geometry.HitY != currentTarget.Y)
                    throw new InvalidOperationException("The TabView hit geometry changed for the requested point.");
            }
            return observation;
        }

        TestingObservation initial = await ObserveAction(null, null).ConfigureAwait(false);
        if (initial is not { Status: "ok", TabAction.Action: { Admitted: true } })
        {
            string detail = initial.TabAction?.Action?.Detail ?? initial.Detail ??
                "The TabView action target is stale, hidden, disabled, clipped or blocked.";
            throw new InvalidOperationException($"{detail} No native click was inserted.");
        }

        bool IsAdmitted(TestingObservation observation) => observation is
            { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false, Id: var currentId },
                TabAction.Action: { Admitted: true, Geometry: not null } } &&
            currentId == windowId;

        bool SameTarget(TestingObservation first, TestingObservation second)
        {
            if (first.TabAction is not { Action: { Geometry: { } leftGeometry } } left ||
                second.TabAction is not { Action: { Geometry: { } rightGeometry } } right ||
                left.OwnerIdentity != right.OwnerIdentity || left.OwnerAttachment != right.OwnerAttachment ||
                left.StructureRevision != right.StructureRevision || left.Action.Admitted != right.Action.Admitted)
                return false;
            return SameTabActionGeometry(target.ExpectedGeometry, leftGeometry) &&
                SameTabActionGeometry(target.ExpectedGeometry, rightGeometry);
        }

        await ClickTypedPointAsync(attempt, token,
            (x, y, _) => ObserveAction(x, y),
            observation => observation.TabAction?.Action?.Geometry is { } geometry
                ? (geometry.HitX, geometry.HitY) : null,
            IsAdmitted,
            IsAdmitted,
            SameTarget).ConfigureAwait(false);
    }

    protected override async Task TransferTabPageCoreAsync(string sourceId, string destinationId,
        GubbTestTabPageLocator source, GubbTestTabPageLocator destination, bool abortAfterMove,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingTabActionTarget sourceTarget = source.Target is { Action: "select" } sourceCandidate
            ? sourceCandidate : throw new InvalidOperationException("The source locator is not an exact generated page header.");
        TestingTabActionTarget destinationTarget = destination.Target is { Action: "select" } destinationCandidate
            ? destinationCandidate : throw new InvalidOperationException("The destination locator is not an exact generated page header.");
        if (WindowInfo is not { Host: "Wayland", Handle: 0 } currentWindow ||
            source.WindowId != destination.WindowId || source.WindowId != currentWindow.Id ||
            sourceTarget.OwnerIdentity == destinationTarget.OwnerIdentity)
            throw new InvalidOperationException("Linked transfer requires two exact page headers in the current Wayland window; no input was sent.");

        TestingObservation initialSource = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
        TestingObservation initialDestination = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
        ValidateTransferPair(initialSource, initialDestination, sourceTarget, destinationTarget, "Wayland");
        if (initialSource.Window is not { InputBlocked: false } sourceWindow ||
            initialDestination.Window is not { InputBlocked: false } destinationWindow ||
            !SameDataGridWindow(sourceWindow, destinationWindow) || sourceWindow.Id != source.WindowId)
            throw new InvalidOperationException("Native input is blocked or the linked TabViews do not share the current Wayland window; no input was sent.");

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation beforeMoveSource = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
        TestingObservation beforeMoveDestination = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
        ValidateTransferPair(beforeMoveSource, beforeMoveDestination, sourceTarget, destinationTarget, "Wayland");
        if (beforeMoveSource.Window is not { InputBlocked: false } beforeSourceWindow ||
            beforeMoveDestination.Window is not { InputBlocked: false } beforeDestinationWindow ||
            !SameDataGridWindow(sourceWindow, beforeSourceWindow) || !SameDataGridWindow(destinationWindow, beforeDestinationWindow))
            throw new InvalidOperationException("The linked TabViews changed during pointer calibration; no input was sent.");

        TestingWaylandObservation sourceWayland = beforeMoveSource.Wayland ??
            throw new InvalidOperationException("The source TabView lost its authenticated Wayland surface before pointer movement.");
        (int sourceInputX, int sourceInputY) = map.ToInput(sourceTarget.X, sourceTarget.Y, sourceWayland.Geometry);
        if (_lastPointer == (sourceInputX, sourceInputY))
        {
            int awayX = sourceInputX <= 65279 ? sourceInputX + 256 : sourceInputX - 256;
            var away = await MoveAndObserveAsync(awayX, sourceInputY, sourceWayland,
                sourceWayland.InputSequence, requireEntry: false, token).ConfigureAwait(false);
            sourceWayland = away.Observation.Wayland ??
                throw new InvalidOperationException("The source TabView lost its authenticated Wayland surface while moving the pointer away.");
        }

        (TestingObservation atSource, TestingWaylandInputReceipt sourceMotion) = await MoveAndObserveAsync(sourceInputX,
            sourceInputY, sourceWayland, sourceWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (atSource is not { Status: "ok", Window: { } atSourceWindow,
                Wayland: { PointerEntered: true } atSourceWayland } ||
            !SameDataGridWindow(sourceWindow, atSourceWindow) || atSourceWindow.InputBlocked ||
            atSourceWindow.PointerX is not { } sourceX || atSourceWindow.PointerY is not { } sourceY ||
            Math.Abs(sourceX - sourceTarget.X) > 1 || Math.Abs(sourceY - sourceTarget.Y) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the exact source TabView header.");

        TestingTabActionTarget realisedSource = sourceTarget with
        {
            ExpectedGeometry = sourceTarget.ExpectedGeometry with { HitX = sourceX, HitY = sourceY },
            X = sourceX,
            Y = sourceY
        };
        await RequireTabHeaderAdmissionAsync(sourceId, realisedSource, sourceWindow, attempt, token).ConfigureAwait(false);
        await RequireTabHeaderAdmissionAsync(destinationId, destinationTarget, destinationWindow, attempt, token).ConfigureAwait(false);

        var evidence = new GubbTestWaylandInput("unconfirmed", atSourceWayland.InputSequence, 0x110,
            ToEvent(sourceMotion), []);
        bool upInserted = false;
        var confirmedEvents = new List<GubbTestWaylandEvent>();
        bool escapeAttempted = false;
        void RecordDown(int attempted, int inserted)
        {
            RecordInsertion(attempt, attempted, inserted);
        }
        void RecordUp(int attempted, int inserted)
        {
            RecordInsertion(attempt, attempted, inserted);
            upInserted |= inserted > 0;
        }

        bool IsActiveTransfer(TestingObservation observation) => observation is
            { Status: "ok", TabActionProtocol: TestingProtocol.TabViewActionProtocolName,
                Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, Id: var id },
                Wayland: { KeyboardEntered: true }, TabAction: { } state } &&
            id == sourceWindow.Id && state.OwnerIdentity == sourceTarget.OwnerIdentity &&
            state.OwnerAttachment == sourceTarget.OwnerAttachment &&
            state.StructureRevision == sourceTarget.StructureRevision &&
            state.ActiveTransferPeerOwnerIdentity == destinationTarget.OwnerIdentity &&
            state.PeerOwnerIdentity == destinationTarget.OwnerIdentity &&
            state.PeerOwnerAttachment == destinationTarget.OwnerAttachment &&
            state.PeerStructureRevision == destinationTarget.StructureRevision;

        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "local Linux linked TabView drag down" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(atSourceWayland);
                input.PointerDown(RecordDown);
                Update(attempt, step => step with { WaylandInput = evidence });
            }
            await ConfirmInputAsync(atSourceWayland, sourceX, sourceY, evidence, "pointer-button", attempt, token,
                [(0x110, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true).ConfigureAwait(false);

            (TestingObservation movingSource, TestingObservation movingDestination) = await ReadTransferPairAsync(
                sourceId, destinationId, attempt, token).ConfigureAwait(false);
            if (!HasTransferEndpoints(movingSource, movingDestination, sourceTarget, destinationTarget,
                    requireTransferable: false, sourceWindow))
                throw new InvalidOperationException("The linked TabView owners changed after source down.");
            TestingWaylandObservation activeWayland = movingSource.Wayland ??
                throw new InvalidOperationException("The Wayland transfer lost its authenticated input surface.");
            (int destinationInputX, int destinationInputY) = map.ToInput(destinationTarget.X, destinationTarget.Y,
                activeWayland.Geometry);
            (TestingObservation atDestination, TestingWaylandInputReceipt _) = await MoveAndObserveAsync(destinationInputX,
                destinationInputY, activeWayland, activeWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
            if (atDestination is not { Status: "ok", Window: { } destinationPointerWindow,
                    Wayland: { PointerEntered: true } destinationWayland } ||
                !SameDataGridWindow(sourceWindow, destinationPointerWindow) || destinationPointerWindow.InputBlocked != true ||
                destinationPointerWindow.PointerX is not { } destinationX ||
                destinationPointerWindow.PointerY is not { } destinationY ||
                Math.Abs(destinationX - destinationTarget.X) > 1 || Math.Abs(destinationY - destinationTarget.Y) > 1)
                throw new InvalidOperationException("The captured Wayland pointer did not reach the exact destination TabView header.");

            (TestingObservation activeSource, _) = await WaitForTransferPairAsync(
                sourceId, destinationId, sourceTarget, destinationTarget, destinationTarget.OwnerIdentity,
                requireTransferable: false, sourceWindow, attempt, token).ConfigureAwait(false);
            if (activeSource.Window?.PointerX != destinationX || activeSource.Window.PointerY != destinationY ||
                destinationWayland.SurfaceId != activeWayland.SurfaceId)
                throw new InvalidOperationException("The linked transfer or exact destination pointer changed before completion.");

            if (abortAfterMove)
            {
                TestingRequest escapeRequest = new(sourceId)
                {
                    TabActionProtocol = TestingProtocol.TabViewActionProtocolName,
                    WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
                };
                escapeAttempted = true;
                await SendTypedKeyAsync(GubbTestKey.Escape, escapeRequest, IsActiveTransfer,
                    allowBlockedAfterInput: true, verifyAfter: null, attempt, token).ConfigureAwait(false);
                _ = await WaitForTransferPairAsync(sourceId, destinationId,
                    sourceTarget, destinationTarget, expectedActivePeer: 0, requireTransferable: false,
                    sourceWindow, attempt, token).ConfigureAwait(false);
            }

            await ReleaseWaylandTabDragAsync(sourceId, destinationId, sourceTarget, destinationTarget,
                abortAfterMove, destinationX, destinationY, sourceWindow, map,
                evidence with { Events = confirmedEvents.ToArray() },
                confirmedEvents, attempt, token, RecordUp).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (input.IsPointerButtonDown && !upInserted)
            {
                try
                {
                    using CancellationTokenSource cleanupDeadline = new(TimeSpan.FromSeconds(3));
                    CancellationToken cleanupToken = cleanupDeadline.Token;
                    bool linkedGestureActive = await IsExactTransferActiveAsync(sourceId, destinationId,
                        sourceTarget, destinationTarget, sourceWindow, attempt, cleanupToken).ConfigureAwait(false);
                    if (linkedGestureActive)
                    {
                        if (escapeAttempted)
                            throw new InvalidOperationException("Escape was already sent; the exact linked transfer is still active, so cleanup will not send it again.");
                        TestingRequest escapeRequest = new(sourceId)
                        {
                            TabActionProtocol = TestingProtocol.TabViewActionProtocolName,
                            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
                        };
                        escapeAttempted = true;
                        await SendTypedKeyAsync(GubbTestKey.Escape, escapeRequest, IsActiveTransfer,
                            allowBlockedAfterInput: true, verifyAfter: null, attempt, cleanupToken).ConfigureAwait(false);
                    }
                    await ReleaseWaylandTabDragAsync(sourceId, destinationId, sourceTarget, destinationTarget,
                        true, sourceX, sourceY, sourceWindow, map, evidence with { Events = confirmedEvents.ToArray() },
                        confirmedEvents, attempt, cleanupToken, RecordUp)
                        .ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(
                        "The linked TabView transfer failed and its owned cleanup also failed.", failure, cleanupError);
                }
            }
        }

        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        (TestingObservation finalSource, TestingObservation finalDestination) = await ReadTransferPairAsync(sourceId,
            destinationId, attempt, token).ConfigureAwait(false);
        if (!SameLinkedTabViews(finalSource, finalDestination, sourceTarget, destinationTarget, sourceWindow))
            throw new InvalidOperationException("The linked TabView endpoints changed after the pointer release.");
        TestingTabActionState finalSourceState = finalSource.TabAction!;
        TestingTabActionState finalDestinationState = finalDestination.TabAction!;
        bool transferred = finalSourceState.Pages.All(page => page.PageIdentity != sourceTarget.PageIdentity) &&
            finalDestinationState.Pages.Count(page => page.PageIdentity == sourceTarget.PageIdentity) == 1;
        bool retained = finalSourceState.Pages.Count(page => page.PageIdentity == sourceTarget.PageIdentity) == 1 &&
            finalDestinationState.Pages.All(page => page.PageIdentity != sourceTarget.PageIdentity);
        if (abortAfterMove ? !retained : !transferred)
            throw new InvalidOperationException(abortAfterMove
                ? "The cancelled linked drag did not preserve the source page or changed the destination."
                : "The linked drag did not move the exact page once into the destination.");
    }

    private static bool SameLinkedTabViews(TestingObservation sourceObservation,
        TestingObservation destinationObservation, TestingTabActionTarget sourceTarget,
        TestingTabActionTarget destinationTarget, TestingWindow expectedWindow)
    {
        if (sourceObservation.TabAction is not { } source || destinationObservation.TabAction is not { } destination ||
            sourceObservation.Window is not { } sourceWindow || destinationObservation.Window is not { } destinationWindow)
            return false;

        return SameDataGridWindow(expectedWindow, sourceWindow) && SameDataGridWindow(expectedWindow, destinationWindow) &&
            sourceWindow.Id == destinationWindow.Id && source.DockLinkIdentity > 0 &&
            source.DockLinkIdentity == destination.DockLinkIdentity &&
            source.OwnerIdentity == sourceTarget.OwnerIdentity && source.OwnerAttachment == sourceTarget.OwnerAttachment &&
            destination.OwnerIdentity == destinationTarget.OwnerIdentity && destination.OwnerAttachment == destinationTarget.OwnerAttachment &&
            source.PeerOwnerIdentity == destination.OwnerIdentity && destination.PeerOwnerIdentity == source.OwnerIdentity &&
            source.PeerOwnerAttachment == destination.OwnerAttachment && destination.PeerOwnerAttachment == source.OwnerAttachment;
    }

    private async Task<(TestingObservation Source, TestingObservation Destination)> ReadTransferPairAsync(
        string sourceId, string destinationId, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation source = await ObserveTabActionStateAsync(sourceId, attempt, token).ConfigureAwait(false);
        TestingObservation destination = await ObserveTabActionStateAsync(destinationId, attempt, token).ConfigureAwait(false);
        return (source, destination);
    }

    private async Task<(TestingObservation Source, TestingObservation Destination)> WaitForTransferPairAsync(
        string sourceId, string destinationId, TestingTabActionTarget sourceTarget,
        TestingTabActionTarget destinationTarget, long expectedActivePeer, bool requireTransferable,
        TestingWindow expectedWindow, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            (TestingObservation source, TestingObservation destination) = await ReadTransferPairAsync(
                sourceId, destinationId, attempt, token).ConfigureAwait(false);
            if (HasTransferEndpoints(source, destination, sourceTarget, destinationTarget,
                    requireTransferable, expectedWindow) &&
                source.TabAction!.ActiveTransferPeerOwnerIdentity == expectedActivePeer)
                return (source, destination);

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static bool HasTransferEndpoints(TestingObservation sourceObservation,
        TestingObservation destinationObservation, TestingTabActionTarget sourceTarget,
        TestingTabActionTarget destinationTarget, bool requireTransferable, TestingWindow expectedWindow)
    {
        if (sourceObservation.TabAction is not { } source || destinationObservation.TabAction is not { } destination ||
            sourceObservation.Window is not { } sourceWindow || destinationObservation.Window is not { } destinationWindow ||
            !SameDataGridWindow(expectedWindow, sourceWindow) || !SameDataGridWindow(expectedWindow, destinationWindow) ||
            sourceWindow.Id != destinationWindow.Id || source.DockLinkIdentity <= 0 ||
            source.DockLinkIdentity != destination.DockLinkIdentity ||
            source.OwnerIdentity != sourceTarget.OwnerIdentity || source.OwnerAttachment != sourceTarget.OwnerAttachment ||
            destination.OwnerIdentity != destinationTarget.OwnerIdentity ||
            destination.OwnerAttachment != destinationTarget.OwnerAttachment ||
            source.PeerOwnerIdentity != destination.OwnerIdentity || destination.PeerOwnerIdentity != source.OwnerIdentity ||
            source.PeerOwnerAttachment != destination.OwnerAttachment || destination.PeerOwnerAttachment != source.OwnerAttachment ||
            source.PeerStructureRevision != destination.StructureRevision ||
            destination.PeerStructureRevision != source.StructureRevision ||
            requireTransferable && !source.CanTransferPages)
            return false;

        return MatchesTransferPage(source, sourceTarget, requireTransferable) &&
            MatchesTransferPage(destination, destinationTarget, requireTransferable: false);
    }

    private async Task RequireTabHeaderAdmissionAsync(string id, TestingTabActionTarget target,
        TestingWindow expectedWindow, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id, target.X, target.Y)
        {
            TabActionProtocol = TestingProtocol.TabViewActionProtocolName,
            TabActionTarget = target
        }, attempt, token, allowUnsupported: true, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true,
                InputBlocked: false } window, TabAction: { Action: { Admitted: true, Geometry: { } geometry } } state } ||
            !SameDataGridWindow(expectedWindow, window) || state.OwnerIdentity != target.OwnerIdentity ||
            state.OwnerAttachment != target.OwnerAttachment || state.StructureRevision != target.StructureRevision ||
            !SameTabActionGeometry(target.ExpectedGeometry, geometry) || geometry.HitX != target.X || geometry.HitY != target.Y)
            throw new InvalidOperationException($"The exact linked TabView header is no longer admitted. {observation.TabAction?.Action?.Detail ?? observation.Detail}");
    }

    private async Task<bool> IsExactTransferActiveAsync(string sourceId, string destinationId,
        TestingTabActionTarget sourceTarget, TestingTabActionTarget destinationTarget,
        TestingWindow expectedWindow, ActionAttempt attempt, CancellationToken token)
    {
        (TestingObservation source, TestingObservation destination) = await ReadTransferPairAsync(
            sourceId, destinationId, attempt, token).ConfigureAwait(false);
        if (!HasTransferEndpoints(source, destination, sourceTarget, destinationTarget,
                requireTransferable: false, expectedWindow))
            throw new InvalidOperationException("The linked TabView pair changed during drag cleanup.");
        long activePeer = source.TabAction!.ActiveTransferPeerOwnerIdentity;
        if (activePeer != 0 && activePeer != destinationTarget.OwnerIdentity)
            throw new InvalidOperationException("A different linked TabView owns the active transfer; cleanup will not send Escape or release input.");
        return activePeer == destinationTarget.OwnerIdentity;
    }

    private async Task ReleaseWaylandTabDragAsync(string sourceId, string destinationId,
        TestingTabActionTarget sourceTarget, TestingTabActionTarget destinationTarget, bool returnToSource,
        double destinationX, double destinationY, TestingWindow expectedWindow, PointerMap map, GubbTestWaylandInput evidence,
        List<GubbTestWaylandEvent> confirmedEvents, ActionAttempt attempt, CancellationToken token,
        Action<int, int> recordUp)
    {
        long expectedActivePeer = returnToSource ? 0 : destinationTarget.OwnerIdentity;
        (TestingObservation source, TestingObservation destination) = await WaitForTransferPairAsync(
            sourceId, destinationId, sourceTarget, destinationTarget, expectedActivePeer,
            requireTransferable: false, expectedWindow, attempt, token).ConfigureAwait(false);
        TestingWaylandObservation currentWayland = source.Wayland ??
            throw new InvalidOperationException("The linked transfer lost its authenticated Wayland surface before release.");
        double releaseX;
        double releaseY;

        if (returnToSource)
        {
            (int sourceInputX, int sourceInputY) = map.ToInput(sourceTarget.X, sourceTarget.Y, currentWayland.Geometry);
            (TestingObservation returned, _) = await MoveAndObserveAsync(sourceInputX, sourceInputY,
                currentWayland, currentWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
            if (returned is not { Status: "ok", Window: { KeyboardFocused: true } returnedWindow,
                    Wayland: { KeyboardEntered: true } returnedWayland } ||
                !SameDataGridWindow(expectedWindow, returnedWindow) || returnedWindow.InputBlocked ||
                returnedWindow.PointerX is not { } returnedX || returnedWindow.PointerY is not { } returnedY ||
                Math.Abs(returnedX - sourceTarget.X) > 1 || Math.Abs(returnedY - sourceTarget.Y) > 1)
                throw new InvalidOperationException("The cancelled Wayland TabView drag did not return to its exact source header.");
            currentWayland = returnedWayland;
            releaseX = returnedX;
            releaseY = returnedY;
            (source, destination) = await ReadTransferPairAsync(sourceId, destinationId, attempt, token).ConfigureAwait(false);
        }
        else
        {
            releaseX = destinationX;
            releaseY = destinationY;
        }

        if (!HasTransferEndpoints(source, destination, sourceTarget, destinationTarget,
                requireTransferable: false, expectedWindow) ||
            source.TabAction!.ActiveTransferPeerOwnerIdentity != expectedActivePeer)
            throw new InvalidOperationException("The exact linked transfer or owned pointer changed before release; no release was sent.");

        if (source.Window is not { } releaseWindow || !SameDataGridWindow(expectedWindow, releaseWindow))
            throw new InvalidOperationException("The exact linked transfer or owned pointer changed before release; no release was sent.");

        bool expectedInputBlocked = !returnToSource;
        if (releaseWindow.InputBlocked != expectedInputBlocked ||
            releaseWindow.PointerX is not { } currentX || releaseWindow.PointerY is not { } currentY ||
            Math.Abs(currentX - releaseX) > 1 || Math.Abs(currentY - releaseY) > 1)
            throw new InvalidOperationException("The exact linked transfer or owned pointer changed before release; no release was sent.");

        if (returnToSource &&
            (releaseWindow.KeyboardFocused != true || source.Wayland is not { KeyboardEntered: true }))
            throw new InvalidOperationException("The cancelled Wayland TabView drag lost focus before release.");

        if (source.Wayland is not { } releaseWayland || !input.IsPointerButtonDown)
            throw new InvalidOperationException("The exact linked transfer or owned pointer changed before release; no release was sent.");

        currentWayland = releaseWayland;

        evidence = evidence with { AfterSequence = currentWayland.InputSequence };
        Update(attempt, step => step with { Phase = "local Linux linked TabView drag up", WaylandInput = evidence });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(currentWayland);
            input.PointerUp(recordUp);
        }
        await ConfirmInputAsync(currentWayland, null, null, evidence, "pointer-button", attempt, token,
            [(0x110, false)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true,
            allowBlockedAtAdmission: expectedInputBlocked).ConfigureAwait(false);

        (TestingObservation afterReleaseSource, TestingObservation afterReleaseDestination) =
            await ReadTransferPairAsync(sourceId, destinationId, attempt, token).ConfigureAwait(false);
        long started = Stopwatch.GetTimestamp();
        while (afterReleaseSource.Window is not { InputBlocked: false })
        {
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2))
                throw new TimeoutException("The linked TabView input owner did not retire after pointer release.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            (afterReleaseSource, afterReleaseDestination) = await ReadTransferPairAsync(sourceId, destinationId,
                attempt, token).ConfigureAwait(false);
            if (!SameLinkedTabViews(afterReleaseSource, afterReleaseDestination, sourceTarget, destinationTarget,
                    expectedWindow) ||
                afterReleaseSource.TabAction!.ActiveTransferPeerOwnerIdentity != 0)
                throw new InvalidOperationException("The linked TabView owners changed while retiring pointer input.");
        }

        if (!SameLinkedTabViews(afterReleaseSource, afterReleaseDestination, sourceTarget, destinationTarget,
                expectedWindow) || afterReleaseSource.TabAction!.ActiveTransferPeerOwnerIdentity != 0)
            throw new InvalidOperationException("The linked TabView owners changed after pointer release.");
    }

    protected override async Task PressValueControlKeyCoreAsync(string id, string kind, GubbTestKey key,
        GubbTestControlState expected, ActionAttempt attempt, CancellationToken token)
    {
        if (key is not (GubbTestKey.Left or GubbTestKey.Right or GubbTestKey.Up or GubbTestKey.Down))
            throw new ArgumentOutOfRangeException(nameof(key));

        TestingRequest request = new(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            WaylandKeyboardProtocol = TestingProtocol.WaylandKeyboardProtocolName
        };
        bool IsCurrent(TestingObservation observation) => observation is
            { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true, InputBlocked: false,
                    Revision: var windowRevision },
                Element: { Enabled: true, Visible: true, Kind: var elementKind }, ControlState: { } state } &&
            elementKind == kind && state.Identity == expected.Identity && state.Attachment == expected.Attachment &&
            state.WindowId == expected.WindowId && state.WindowRevision == windowRevision && state.Enabled && state.Visible &&
            (kind is "NumericUpDown" or "DomainUpDown" ? state.Value?.EditorFocused == true : state.Focused);

        await SendTypedKeyAsync(key, request, IsCurrent, allowBlockedAfterInput: false,
            verifyAfter: IsCurrent, attempt, token).ConfigureAwait(false);
    }

    protected override async Task DragSliderToCoreAsync(string id, GubbTestControlState expected,
        TestingSliderActionTarget target, ActionAttempt attempt, CancellationToken token)
    {
        int targetValue = target.TargetValue;
        TestingObservation initial = await ObserveSliderActionAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingSliderActionAdmission initialAdmission = RequireSliderAdmission(initial, expected, target);

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation candidate = await ObserveSliderActionAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingSliderActionAdmission admitted = RequireSliderAdmission(candidate, expected, target);
        if (candidate.Window is not { } window || candidate.Wayland is not { } wayland ||
            initial.Window is not { } initialWindow || initial.Wayland is not { } initialWayland ||
            window.Id != initialWindow.Id || wayland.Geometry != initialWayland.Geometry ||
            !SameSliderAdmission(initialAdmission, admitted))
            throw new InvalidOperationException("The Slider or its authenticated window changed during pointer calibration.");

        (int startInputX, int startInputY) = map.ToInput(admitted.StartX!.Value, admitted.StartY!.Value, wayland.Geometry);
        wayland = await MoveAwayIfAlreadyAtAsync(startInputX, startInputY, wayland, attempt, token)
            .ConfigureAwait(false);
        (TestingObservation moved, TestingWaylandInputReceipt motion) = await MoveAndObserveAsync(startInputX, startInputY,
            wayland, wayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } movedWindow, Wayland: { } movedWayland,
                Window.PointerX: { } startX, Window.PointerY: { } startY } || movedWindow.Id != window.Id ||
            Math.Abs(startX - admitted.StartX.Value) > 1 || Math.Abs(startY - admitted.StartY.Value) > 1)
            throw new InvalidOperationException("The Wayland pointer did not reach the admitted Slider thumb.");

        TestingSliderActionTarget realisedTarget = target with
        {
            ExpectedStartX = startX,
            ExpectedStartY = startY,
            ExpectedEndX = admitted.EndX,
            ExpectedEndY = admitted.EndY
        };
        TestingObservation exactInput = await ObserveAsync(new TestingRequest
            { AfterInputSequence = movedWayland.InputSequence }, attempt, token).ConfigureAwait(false);
        if (ReadBatch(exactInput, movedWayland.InputSequence).Length != 0 ||
            exactInput is not { Status: "ok", Window: { } exactWindow, Wayland: { } exactWayland } ||
            exactWindow.Id != window.Id || exactWindow.KeyboardFocused != true || exactWindow.InputBlocked ||
            exactWindow.PointerX != startX || exactWindow.PointerY != startY ||
            exactWayland.Geometry != movedWayland.Geometry)
            throw new InvalidOperationException("The authenticated Wayland surface or pointer changed before the Slider drag.");

        TestingObservation exact = await ObserveSliderActionAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
        TestingSliderActionAdmission exactAdmission = RequireSliderAdmission(exact, expected, target);
        if (exact.Window?.Id != window.Id || exact.Wayland?.Geometry != movedWayland.Geometry ||
            exact.Window?.PointerX != startX || exact.Window?.PointerY != startY ||
            exact.Wayland?.InputSequence != movedWayland.InputSequence || exactAdmission.ThumbWidth != admitted.ThumbWidth ||
            Math.Abs(exactAdmission.StartX!.Value - startX) > 1 || Math.Abs(exactAdmission.StartY!.Value - startY) > 1)
            throw new InvalidOperationException("The exact Slider thumb changed before pointer input.");

        var confirmedEvents = new List<GubbTestWaylandEvent>();
        var evidence = new GubbTestWaylandInput("unconfirmed", movedWayland.InputSequence, 0x110,
            ToEvent(motion), []);
        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "local Linux Slider drag button down" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(movedWayland);
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { WaylandInput = evidence });
            }

            await ConfirmInputAsync(movedWayland, startX, startY, evidence, "pointer-button", attempt, token,
                [(0x110, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true).ConfigureAwait(false);

            TestingSliderActionAdmission captured = await WaitForSliderCaptureAsync(id, realisedTarget, expected,
                startX, startY, exactAdmission.EndX!.Value, exactAdmission.EndY!.Value,
                exactAdmission.GrabOffset!.Value, exactAdmission.ThumbWidth!.Value, null, null, null, attempt, token).ConfigureAwait(false);
            TestingWaylandObservation currentWayland = _wayland ?? movedWayland;
            (int endInputX, int endInputY) = map.ToInput(captured.EndX!.Value, captured.EndY!.Value, currentWayland.Geometry);
            (TestingObservation atEnd, TestingWaylandInputReceipt _) = await MoveAndObserveAsync(endInputX, endInputY,
                currentWayland, currentWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
            if (atEnd is not { Status: "ok", Window: { Id: var endWindowId, PointerX: { } endX, PointerY: { } endY },
                    Wayland: { } endWayland } || endWindowId != window.Id ||
                Math.Abs(endX - captured.EndX.Value) > 1 || Math.Abs(endY - captured.EndY.Value) > 1)
                throw new InvalidOperationException("The Wayland pointer did not reach the admitted Slider destination.");

            _ = await WaitForSliderCaptureAsync(id, realisedTarget, expected,
                endX, endY, endX, endY, captured.GrabOffset!.Value, captured.ThumbWidth!.Value, captured.CaptureGeneration,
                startX, startY, attempt, token).ConfigureAwait(false);

            TestingWaylandObservation beforeUp = _wayland ?? endWayland;
            evidence = evidence with { AfterSequence = beforeUp.InputSequence };
            Update(attempt, step => step with { Phase = "local Linux Slider drag button up" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(beforeUp);
                input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
            await ConfirmInputAsync(beforeUp, null, null, evidence, "pointer-button", attempt, token,
                [(0x110, false)], cumulativeEvents: confirmedEvents, allowBlockedAtAdmission: true).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            failure = ReleasePointerIfHeld(attempt, failure);
        }

        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        await WaitForSliderValueAsync(id, expected, target, attempt, token).ConfigureAwait(false);
    }

    private async Task<TestingObservation> ObserveSliderActionAsync(string id, TestingSliderActionTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            SliderActionTarget = target
        }, attempt, token, allowAmbiguous: true, allowBlocked: true, recordText: false).ConfigureAwait(false);
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The host does not support admitted Slider drag observation.");
        return observation;
    }

    private static TestingSliderActionAdmission RequireSliderAdmission(TestingObservation observation,
        GubbTestControlState expected, TestingSliderActionTarget target)
    {
        string expectedKind = target.OtherValue.HasValue ? "RangeSlider" : "Slider";
        if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, InputBlocked: false },
                Wayland: { KeyboardEntered: true }, Element: { Enabled: true, Visible: true },
                ControlState: { } state, ControlState.SliderAction: { Admitted: true } admission } ||
            observation.Element!.Kind != expectedKind ||
            state.Identity != expected.Identity || state.Attachment != expected.Attachment ||
            state.WindowId != expected.WindowId || state.WindowRevision != observation.Window!.Revision ||
            !MatchesSliderValues(state, target, target.CurrentValue) || admission.Identity != expected.Identity ||
            admission.Attachment != expected.Attachment || admission.CurrentValue != target.CurrentValue ||
            admission.TargetValue != target.TargetValue || admission.StartX is not { } startX || !double.IsFinite(startX) ||
            admission.StartY is not { } startY || !double.IsFinite(startY) ||
            admission.EndX is not { } endX || !double.IsFinite(endX) ||
            admission.EndY is not { } endY || !double.IsFinite(endY))
            throw new InvalidOperationException($"The {expectedKind} thumb drag was not admitted. {observation.ControlState?.SliderAction?.Detail ?? observation.Detail ?? "No pointer event was sent."}");
        RequireSliderThumbAdmission(admission);
        return admission;
    }

    private static bool SameSliderAdmission(TestingSliderActionAdmission first,
        TestingSliderActionAdmission second) => first.Identity == second.Identity &&
        first.Attachment == second.Attachment && first.CurrentValue == second.CurrentValue &&
        first.TargetValue == second.TargetValue && first.StartX == second.StartX && first.StartY == second.StartY &&
        first.EndX == second.EndX && first.EndY == second.EndY && first.GrabOffset == second.GrabOffset &&
        first.ThumbWidth == second.ThumbWidth;

    private async Task<TestingSliderActionAdmission> WaitForSliderCaptureAsync(string id,
        TestingSliderActionTarget expectedTarget, GubbTestControlState expectedState,
        double captureX, double captureY, double endX, double endY, double grabOffset, double thumbWidth,
        long? captureGeneration, double? previousX, double? previousY,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingSliderActionTarget continuation = expectedTarget with
        {
            ContinueCapture = true,
            ExpectedStartX = null,
            ExpectedStartY = null,
            ExpectedEndX = endX,
            ExpectedEndY = endY,
            ExpectedCaptureX = captureX,
            ExpectedCaptureY = captureY,
            ExpectedGrabOffset = grabOffset,
            ExpectedCaptureGeneration = captureGeneration,
            PreviousCaptureX = previousX,
            PreviousCaptureY = previousY
        };
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveSliderActionAsync(id, continuation, attempt, token).ConfigureAwait(false);
            if (observation.Status == "not-ready" || observation.ControlState?.SliderAction?.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            string expectedKind = continuation.OtherValue.HasValue ? "RangeSlider" : "Slider";
            if (observation is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, InputBlocked: true },
                    Element: { Enabled: true, Visible: true }, ControlState: { } state,
                    ControlState.SliderAction: { Status: "captured", Admitted: true, CaptureActive: true } admission } ||
                observation.Element!.Kind != expectedKind ||
                state.Identity != expectedState.Identity || state.Attachment != expectedState.Attachment ||
                admission.Identity != expectedState.Identity || admission.Attachment != expectedState.Attachment ||
                !MatchesSliderValues(state, continuation, admission.CurrentValue) ||
                admission.TargetValue != continuation.TargetValue ||
                admission.CaptureX is not { } actualX || Math.Abs(actualX - captureX) > 1 ||
                admission.CaptureY is not { } actualY || Math.Abs(actualY - captureY) > 1 ||
                admission.EndX != endX || admission.EndY != endY || admission.GrabOffset != grabOffset ||
                admission.CaptureGeneration is not > 0)
                throw new InvalidOperationException($"The exact {expectedKind} did not own the expected native capture. {observation.ControlState?.SliderAction?.Detail ?? observation.Detail}");
            RequireSliderThumbAdmission(admission);
            if (admission.ThumbWidth != thumbWidth)
                throw new InvalidOperationException($"The exact {expectedKind} thumb width changed during capture; the drag cannot continue.");
            return admission;
        }
    }

    private async Task WaitForSliderValueAsync(string id, GubbTestControlState expected, TestingSliderActionTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                ControlStateProtocol = TestingProtocol.ControlStateProtocolName
            }, attempt, token, recordText: false).ConfigureAwait(false);
            if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
                throw new NotSupportedException("The host does not support exact Slider state observation after release.");
            if (observation.Status == "missing")
                throw new InvalidOperationException($"Slider ID '{id}' disappeared before release was verified.");
            if (observation.Status == "ambiguous")
                throw new InvalidOperationException($"Slider ID '{id}' became ambiguous before release was verified.");
            string expectedKind = target.OtherValue.HasValue ? "RangeSlider" : "Slider";
            if (observation is { Status: "ok", Window: { Host: "Wayland", InputBlocked: false },
                    Element: { } element, ControlState: { } state } && element.Kind == expectedKind)
            {
                if (state.Identity != expected.Identity || state.Attachment != expected.Attachment)
                    throw new InvalidOperationException("The exact slider changed before release was verified.");
                if (MatchesSliderValues(state, target, target.TargetValue)) return;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static bool SameTreeViewGeometry(TestingTreeViewActionGeometry expected,
        TestingTreeViewActionGeometry actual) => expected.Left == actual.Left && expected.Top == actual.Top &&
        expected.Width == actual.Width && expected.Height == actual.Height &&
        expected.ClipLeft == actual.ClipLeft && expected.ClipTop == actual.ClipTop &&
        expected.ClipWidth == actual.ClipWidth && expected.ClipHeight == actual.ClipHeight &&
        expected.LayoutRevision == actual.LayoutRevision;

    private static bool SameTabActionGeometry(TestingTabActionGeometry expected,
        TestingTabActionGeometry actual) => expected.Left == actual.Left && expected.Top == actual.Top &&
        expected.Width == actual.Width && expected.Height == actual.Height &&
        expected.ClipLeft == actual.ClipLeft && expected.ClipTop == actual.ClipTop &&
        expected.ClipWidth == actual.ClipWidth && expected.ClipHeight == actual.ClipHeight &&
        expected.LayoutRevision == actual.LayoutRevision;
}
