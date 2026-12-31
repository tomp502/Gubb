using System.Runtime.ExceptionServices;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    protected override async Task DragControlCoreAsync(ControlDrag drag, ActionAttempt attempt,
        CancellationToken token)
    {
        if (drag.Target.Id is not { Length: > 0 } targetId ||
            attempt.ExactTarget != drag.Target.Reference)
            throw new InvalidOperationException("The control drag does not belong to this exact UiPilot session target.");
        if (!double.IsFinite(drag.Start.X) || !double.IsFinite(drag.Start.Y) ||
            drag.Moves.Any(static point => !double.IsFinite(point.X) || !double.IsFinite(point.Y)))
            throw new ArgumentOutOfRangeException(nameof(drag), "Drag points must be finite logical content coordinates.");

        async Task<TestingObservation> ObserveControlAsync()
        {
            while (true)
            {
                TestingObservation observation = await ObserveTargetAsync(new TestingRequest(targetId), attempt, token,
                    recordText: false).ConfigureAwait(false);
                if (!IsLayoutWait(observation)) return observation;
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            }
        }

        TestingObservation initial = await ObserveControlAsync().ConfigureAwait(false);
        if (initial is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true,
                InputBlocked: false } initialWindow, Wayland: { SurfaceId: > 0 } initialWayland,
                Element: { Id: var initialId, Enabled: true, Visible: true } } || initialId != targetId)
            throw new InvalidOperationException("The exact control is not an eligible target in the authenticated Wayland window.");

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        TestingObservation selected = await ObserveControlAsync().ConfigureAwait(false);
        if (selected is not { Status: "ok", Window: { Host: "Wayland", Handle: 0, KeyboardFocused: true,
                InputBlocked: false } window, Wayland: { SurfaceId: > 0 } wayland,
                Element: { Id: var selectedId, Enabled: true, Visible: true } element } ||
            selectedId != targetId || window.Id != initialWindow.Id || wayland.SurfaceId != initialWayland.SurfaceId)
            throw new InvalidOperationException("The exact control or authenticated Wayland surface changed during pointer calibration.");

        (int startInputX, int startInputY) = map.ToInput(drag.Start.X, drag.Start.Y, wayland.Geometry);

        (TestingObservation atStart, double actualStartX, double actualStartY, TestingWaylandInputReceipt startMotion) =
            await ConfirmPointerTargetAsync(targetId, element, drag.Start.X, drag.Start.Y, window, wayland, attempt, token,
                startInputX, startInputY, null, null, null).ConfigureAwait(false);
        TestingWaylandObservation currentWayland = atStart.Wayland!;
        TestingWaylandGeometry originalGeometry = currentWayland.Geometry;
        string? interruptionEvidence = null;
        bool captureInterrupted = false;

        await RunHeldPointerAsync(currentWayland, actualStartX, actualStartY, startMotion,
            window.Id, window.KeyboardFocused, "local Linux held control drag down",
            "local Linux held control drag up", attempt, token, async heldWayland =>
        {
            double finalX = actualStartX;
            double finalY = actualStartY;
            TestingWaylandGeometry expectedGeometry = originalGeometry;
            for (int index = 0; index <= drag.Moves.Length; index++)
            {
                if (drag.InterruptAfter == index)
                {
                    (heldWayland, interruptionEvidence) = await InterruptHeldDragAsync(window.Id, heldWayland,
                        heldWayland.InputSequence, attempt, token)
                        .ConfigureAwait(false);
                    captureInterrupted = true;
                    expectedGeometry = heldWayland.Geometry;
                }

                if (index == drag.Moves.Length)
                    break;

                (double moveX, double moveY) = drag.Moves[index];
                (heldWayland, finalX, finalY) = await MoveHeldPointerAsync(window.Id, map, moveX, moveY,
                    heldWayland, expectedGeometry,
                    window.KeyboardFocused, captured: !captureInterrupted,
                    attempt, token).ConfigureAwait(false);
                await WaitForDragObservationAsync(drag, index, captured: !captureInterrupted, attempt, token)
                    .ConfigureAwait(false);
            }
            return (heldWayland, finalX, finalY);
        }, expectedCaptureAtRelease: drag.InterruptAfter is null).ConfigureAwait(false);

        if (interruptionEvidence is { } evidence)
            Update(attempt, step => step with { ObservedText = evidence });
    }

    private async Task<(TestingWaylandObservation Wayland, string Evidence)> InterruptHeldDragAsync(
        string ownerWindowId, TestingWaylandObservation original, long cursor, ActionAttempt attempt,
        CancellationToken token)
    {
        const string title = TestingProtocol.DragCompanionTitle;
        TestingWindow? companionWindow = null;
        TestingWaylandObservation? companionWayland = null;
        TestingWaylandInputReceipt keyboardLeave = default;
        TestingWaylandInputReceipt companionKeyboardEnter = default;
        TestingWaylandInputReceipt ownerKeyboardEnter = default;
        Exception? failure = null;
        TestingObservation? restoredOwner = null;

        try
        {
            TestingObservation owner = await ObserveAsync(new TestingRequest { AfterInputSequence = cursor },
                attempt, token, allowBlocked: true, recordText: false).ConfigureAwait(false);
            if (ReadBatch(owner, cursor).Length != 0 ||
                owner is not { Status: "ok", Window: { Id: var ownerId, InputBlocked: true,
                    KeyboardFocused: true } } || ownerId != ownerWindowId ||
                owner.Wayland is not { } ownerWayland || ownerWayland.SurfaceId != original.SurfaceId ||
                !HasSameGeometryAfterConfigureAdvance(original.Geometry, ownerWayland.Geometry))
                throw new InvalidOperationException("The held Wayland drag did not retain its authenticated capture before interruption.");

            TestingObservation opened = await ExchangeAsync(new TestingRequest
            {
                Companion = new TestingCompanionRequest(title, ownerWindowId) { DragAction = "open" }
            }, token).ConfigureAwait(false);
            if (opened.Status != "opened")
                throw new InvalidOperationException($"Opening the authenticated Wayland drag companion returned '{opened.Status}'. {opened.Detail}");

            TestingObservation registered = await ReadCompanionAsync(title, null, token).ConfigureAwait(false);
            TestingWaylandObservation registeredWayland = RequireWaylandCompanion(registered, title);
            TestingWindow registeredWindow = registered.Window!;
            if (registeredWindow.Id == ownerWindowId || registeredWindow.Id == marker ||
                registeredWayland.SurfaceId == original.SurfaceId)
                throw new InvalidOperationException("The Wayland drag companion did not register a distinct authenticated surface.");
            companionWindow = registeredWindow;
            companionWayland = registeredWayland;

            companionKeyboardEnter = await WaitForCompanionKeyboardEnterAsync(title, registeredWindow,
                registeredWayland, token).ConfigureAwait(false);
            (_, keyboardLeave) = await WaitForOwnerKeyboardTransitionAsync(ownerWindowId, original, cursor,
                entered: false, attempt, token).ConfigureAwait(false);

            lock (InputGate)
                if (!input.IsPointerButtonDown)
                    throw new InvalidOperationException("The inserted Wayland pointer button was released before companion retirement.");
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (companionWindow is not null && companionWayland is not null &&
                PipeSynchronized && !token.IsCancellationRequested)
            {
                try
                {
                    TestingObservation closing = await ExchangeAsync(new TestingRequest
                    {
                        Companion = new TestingCompanionRequest(title, companionWindow.Id) { DragAction = "close" }
                    }, token).ConfigureAwait(false);
                    if (closing.Status != "closing")
                        throw new InvalidOperationException($"Closing the interrupted-drag companion during cleanup returned '{closing.Status}'. {closing.Detail}");

                    while (true)
                    {
                        TestingObservation retired = await ReadCompanionAsync(title, companionWindow.Id, token)
                            .ConfigureAwait(false);
                        if (retired.Status == "retired")
                            break;
                        _ = RequireWaylandCompanion(retired, title, companionWindow.Id, companionWayland.SurfaceId);
                        await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    }
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(
                        "The interrupted Wayland drag failed and its companion could not be retired.", failure, cleanupError);
                }
            }
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        (restoredOwner, ownerKeyboardEnter) = await WaitForOwnerKeyboardTransitionAsync(ownerWindowId,
            original, keyboardLeave.Sequence, entered: true, attempt, token).ConfigureAwait(false);
        lock (InputGate)
            if (!input.IsPointerButtonDown)
                throw new InvalidOperationException("The inserted Wayland pointer button was released before post-cancel movement.");

        return (restoredOwner!.Wayland!, $"owner={ownerWindowId}/{original.SurfaceId}; " +
            $"keyboard-leave={keyboardLeave.Sequence}/{keyboardLeave.Serial}; " +
            $"companion={companionWindow!.Id}/{companionWayland!.SurfaceId}; " +
            $"keyboard-enter={companionKeyboardEnter.Sequence}/{companionKeyboardEnter.Serial}; " +
            $"owner-return={ownerKeyboardEnter.Sequence}/{ownerKeyboardEnter.Serial}; inputBlocked=false before up");
    }

    private async Task<TestingWaylandInputReceipt> WaitForCompanionKeyboardEnterAsync(
        string title, TestingWindow expectedWindow, TestingWaylandObservation expectedWayland,
        CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ReadCompanionAsync(title, expectedWindow.Id, token)
                .ConfigureAwait(false);
            TestingWaylandObservation wayland = RequireWaylandCompanion(observation, title, expectedWindow.Id,
                expectedWayland.SurfaceId);
            TestingWaylandInputReceipt? enter = ReadCompanionKeyboardEnter(wayland);
            if (observation.Window is not { KeyboardFocused: var focused, InputBlocked: var inputBlocked } window ||
                window.Id != expectedWindow.Id)
                throw new InvalidOperationException("The authenticated Wayland companion window identity changed.");
            if (enter is { } receipt)
            {
                if (!focused || inputBlocked || !wayland.KeyboardEntered)
                    throw new InvalidOperationException("The Wayland companion focus state did not match its keyboard-enter receipt.");
                return receipt;
            }

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static TestingWaylandInputReceipt? ReadCompanionKeyboardEnter(TestingWaylandObservation wayland)
    {
        if (wayland.Input is not { Status: "ok", OldestRetainedSequence: 1 } batch ||
            wayland.InputSequence != batch.Receipts.Length)
            throw new InvalidOperationException("The Wayland companion did not provide its initial real input receipts from sequence zero.");

        TestingWaylandInputReceipt? enter = null;
        long sequence = 0;
        foreach (TestingWaylandInputReceipt receipt in batch.Receipts)
        {
            if (receipt.Sequence != ++sequence || receipt.SurfaceId != wayland.SurfaceId ||
                receipt.TitleRevision != wayland.TitleRevision)
                throw new InvalidOperationException("The Wayland companion receipt did not belong to its authenticated surface.");
            if (receipt.Kind == "keyboard-enter")
            {
                if (enter is not null || receipt.Serial is not > 0)
                    throw new InvalidOperationException("The Wayland companion did not provide one serial-backed keyboard-enter receipt.");
                enter = receipt;
            }
            else if (receipt.Kind != "pointer-enter")
            {
                throw new InvalidOperationException("Unexpected input arrived on the new Wayland drag companion.");
            }
        }

        return enter;
    }

    private async Task<(TestingObservation Observation, TestingWaylandInputReceipt Receipt)> WaitForOwnerKeyboardTransitionAsync(
        string windowId, TestingWaylandObservation original, long cursor, bool entered,
        ActionAttempt attempt, CancellationToken token)
    {
        string expectedKind = entered ? "keyboard-enter" : "keyboard-leave";
        TestingWaylandInputReceipt? transition = null;
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
                { AfterInputSequence = cursor }, attempt, token, allowBlocked: true, recordText: false)
                .ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            if (observation is not { Status: "ok", Window: { Id: var ownerId } window,
                    Wayland: { } wayland } ||
                ownerId != windowId || wayland.SurfaceId != original.SurfaceId ||
                !HasSameGeometryAfterConfigureAdvance(original.Geometry, wayland.Geometry))
                throw new InvalidOperationException("The authenticated Wayland owner changed during native keyboard transition.");

            foreach (TestingWaylandInputReceipt receipt in ReadBatch(observation, cursor, validateGeometry: false))
            {
                if (!HasSameGeometryAfterConfigureAdvance(original.Geometry, receipt.Geometry) ||
                    receipt.Kind != expectedKind || receipt.Serial is not > 0 || transition is not null)
                    throw new InvalidOperationException($"The authenticated Wayland owner did not report one matching serial-backed {expectedKind} receipt.");
                transition = receipt;
                cursor = receipt.Sequence;
            }

            if (transition is { } confirmed && window.InputBlocked == false &&
                window.KeyboardFocused == entered && wayland.KeyboardEntered == entered)
                return (observation, confirmed);

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override async Task DragToScrollEdgeAndBackCoreAsync(string sourceId, string viewportId,
        string destinationId, ActionAttempt attempt, CancellationToken token)
    {
        GubbTestControlState source = await ReadControlStateWithinActionAsync(sourceId, attempt, token).ConfigureAwait(false);
        GubbTestControlState viewport = await ReadControlStateWithinActionAsync(viewportId, attempt, token).ConfigureAwait(false);
        GubbTestControlState destination = await ReadControlStateWithinActionAsync(destinationId, attempt, token).ConfigureAwait(false);
        RequireDragElement(source, sourceId);
        RequireDragElement(viewport, viewportId);
        RequireDragElement(destination, destinationId);
        if (viewport.ClipBounds is not { Width: > 20, Height: > 60 } viewportClip ||
            destination.Bounds is null || destination.ClipBounds is not { Width: > 0, Height: > 0 } ||
            source.Bounds is not { } sourceBounds)
            throw new InvalidOperationException("The ScrollPanel or initial drop target has no usable committed viewport geometry.");

        (double sourceHitX, double sourceHitY) = Centre(sourceBounds);
        TestingObservation initial = await ObserveAsync(new TestingRequest(sourceId, sourceHitX, sourceHitY), attempt, token, recordText: false)
            .ConfigureAwait(false);
        if (initial is not { Status: "ok", Window: { Host: "Wayland", KeyboardFocused: true, InputBlocked: false } initialWindow,
                Wayland: { } initialWayland, Element: { Id: var initialSourceId, HitX: { } sourceX, HitY: { } sourceY } } ||
            initialSourceId != sourceId || sourceX != sourceHitX || sourceY != sourceHitY)
            throw new InvalidOperationException("The exact source control is not an admitted hit in the authenticated Wayland window.");

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        (int sourceInputX, int sourceInputY) = map.ToInput(sourceX, sourceY, initialWayland.Geometry);
        (TestingObservation atSource, TestingWaylandInputReceipt sourceMotion) = await MoveAndObserveAsync(sourceInputX,
            sourceInputY, initialWayland, initialWayland.InputSequence, requireEntry: true, token).ConfigureAwait(false);
        if (atSource is not { Status: "ok", Window: { } sourceWindow, Wayland: { } sourceWayland,
                Window.PointerX: { } actualSourceX, Window.PointerY: { } actualSourceY } ||
            sourceWindow.Id != initialWindow.Id || sourceWindow.InputBlocked ||
            Math.Abs(actualSourceX - sourceX) > 1 || Math.Abs(actualSourceY - sourceY) > 1)
            throw new InvalidOperationException("The authenticated Wayland pointer did not reach the exact source control.");

        TestingObservation exactSource = await ObserveAsync(new TestingRequest(sourceId, actualSourceX, actualSourceY)
            { AfterInputSequence = sourceWayland.InputSequence }, attempt, token, recordText: false).ConfigureAwait(false);
        if (ReadBatch(exactSource, sourceWayland.InputSequence).Length != 0 ||
            exactSource is not { Status: "ok", Window: { } exactSourceWindow, Wayland: { } exactSourceWayland,
                Element: { Id: var exactSourceId, Enabled: true, Visible: true, HitX: { } exactX, HitY: { } exactY } } ||
            exactSourceWindow.Id != sourceWindow.Id || exactSourceWindow.InputBlocked ||
            exactSourceWayland.Geometry != sourceWayland.Geometry || exactX != actualSourceX || exactY != actualSourceY ||
            exactSourceWindow.Revision != source.WindowRevision)
            throw new InvalidOperationException("The exact source hit or authenticated Wayland surface changed before drag down.");
        GubbTestControlState currentSource = await ReadControlStateWithinActionAsync(sourceId, attempt, token).ConfigureAwait(false);
        if (currentSource.Identity != source.Identity || currentSource.Attachment != source.Attachment ||
            currentSource.WindowRevision != source.WindowRevision || currentSource.Bounds != source.Bounds)
            throw new InvalidOperationException("The exact source identity or committed geometry changed before drag down.");

        double pointerX = viewportClip.Left + viewportClip.Width / 2;
        GubbTestControlState currentDestination = destination;
        await RunHeldPointerAsync(sourceWayland, actualSourceX, actualSourceY, sourceMotion,
            initialWindow.Id, initialWindow.KeyboardFocused, "local Linux HTML form drag down",
            "local Linux HTML form drag up", attempt, token, async heldWayland =>
        {
            TestingWaylandObservation currentWayland = await MoveCapturedPointerAsync(initialWindow.Id, map,
                sourceWayland.Geometry, initialWindow.KeyboardFocused, viewportId, viewport, pointerX,
                viewportClip.Top + viewportClip.Height - 4, heldWayland, attempt, token).ConfigureAwait(false);
            await WaitForDragDestinationPositionAsync(destinationId, destination,
                viewport, DragScrollPosition.OutsideAboveViewport, attempt, token).ConfigureAwait(false);

            currentWayland = _wayland ?? currentWayland;
            currentWayland = await MoveCapturedPointerAsync(initialWindow.Id, map, sourceWayland.Geometry,
                initialWindow.KeyboardFocused, viewportId, viewport, pointerX,
                viewportClip.Top + 4, currentWayland, attempt, token).ConfigureAwait(false);
            currentDestination = await WaitForDragDestinationPositionAsync(destinationId, destination,
                viewport, DragScrollPosition.Restored, attempt, token).ConfigureAwait(false);
            (double destinationX, double destinationY) = Centre(currentDestination.ClipBounds!);
            await RequireDragPointInsideDestinationAsync(destinationId, currentDestination, destinationX,
                destinationY, attempt, token).ConfigureAwait(false);

            currentWayland = await MoveCapturedPointerAsync(initialWindow.Id, map, sourceWayland.Geometry,
                initialWindow.KeyboardFocused, viewportId, viewport,
                destinationX, destinationY,
                currentWayland, attempt, token).ConfigureAwait(false);
            await RequireDragPointInsideDestinationAsync(destinationId, currentDestination, destinationX,
                destinationY, attempt, token).ConfigureAwait(false);
            return (currentWayland, destinationX, destinationY);
        }, (x, y) => RequireDragPointInsideDestinationAsync(destinationId, currentDestination,
            x, y, attempt, token)).ConfigureAwait(false);
    }

    private async Task<TestingWaylandObservation> MoveCapturedPointerAsync(string windowId, PointerMap map,
        TestingWaylandGeometry originalGeometry, bool keyboardFocused, string viewportId,
        GubbTestControlState expectedViewport, double x, double y,
        TestingWaylandObservation expected, ActionAttempt attempt, CancellationToken token)
    {
        await RequireDragPointInsideViewportAsync(viewportId, expectedViewport, x, y, attempt, token)
            .ConfigureAwait(false);
        var moved = await MoveHeldPointerAsync(windowId, map, x, y, expected, originalGeometry,
            keyboardFocused, captured: true, attempt, token)
            .ConfigureAwait(false);
        return moved.Wayland;
    }

    private async Task RunHeldPointerAsync(TestingWaylandObservation startWayland, double startX, double startY,
        TestingWaylandInputReceipt startMotion, string windowId, bool keyboardFocused, string downPhase, string upPhase,
        ActionAttempt attempt, CancellationToken token,
        Func<TestingWaylandObservation, Task<(TestingWaylandObservation Wayland, double X, double Y)>> moveWhileHeld,
        Func<double, double, Task>? validateFinalPoint = null, bool expectedCaptureAtRelease = true)
    {
        var evidence = new GubbTestWaylandInput("unconfirmed", startWayland.InputSequence, 0x110,
            ToEvent(startMotion), []);
        var confirmedEvents = new List<GubbTestWaylandEvent>();
        bool pointerDownAttempted = false;
        bool buttonUpInserted = false;
        Exception? failure = null;

        void RecordUp(int attempted, int inserted)
        {
            RecordInsertion(attempt, attempted, inserted);
            buttonUpInserted |= inserted > 0;
        }

        try
        {
            Update(attempt, step => step with { Phase = downPhase });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(startWayland);
                if (input.IsPointerButtonDown)
                    throw new InvalidOperationException("The Linux test driver already owns a held pointer button.");
                pointerDownAttempted = true;
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { WaylandInput = evidence });
            }
            await ConfirmInputAsync(startWayland, startX, startY, evidence, "pointer-button", attempt,
                token, [(0x110, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true)
                .ConfigureAwait(false);
            TestingWaylandObservation currentWayland = _wayland ?? startWayland;

            var finalPosition = await moveWhileHeld(currentWayland).ConfigureAwait(false);
            currentWayland = finalPosition.Wayland;
            double finalX = finalPosition.X;
            double finalY = finalPosition.Y;
            TestingObservation beforeUp = await ObserveAsync(new TestingRequest
                { AfterInputSequence = currentWayland.InputSequence }, attempt, token, recordText: false)
                .ConfigureAwait(false);
            if (ReadBatch(beforeUp, currentWayland.InputSequence, validateGeometry: false).Length != 0 ||
                beforeUp is not { Status: "ok", Window: { Id: var beforeUpWindowId,
                    InputBlocked: var beforeUpInputBlocked,
                    KeyboardFocused: var beforeUpKeyboardFocused, PointerX: { } beforeUpX,
                    PointerY: { } beforeUpY }, Wayland: { } beforeUpWayland } ||
                beforeUpWindowId != windowId || beforeUpKeyboardFocused != keyboardFocused ||
                beforeUpInputBlocked != expectedCaptureAtRelease ||
                beforeUpWayland.SurfaceId != startWayland.SurfaceId ||
                (expectedCaptureAtRelease
                    ? beforeUpWayland.Geometry != startWayland.Geometry
                    : !HasSameGeometryAfterConfigureAdvance(startWayland.Geometry, beforeUpWayland.Geometry)) ||
                Math.Abs(beforeUpX - finalX) > 1 || Math.Abs(beforeUpY - finalY) > 1)
                throw new InvalidOperationException("The authenticated Wayland capture or final pointer position changed before releasing the drag.");
            if (validateFinalPoint is not null)
                await validateFinalPoint(beforeUpX, beforeUpY).ConfigureAwait(false);

            evidence = evidence with { AfterSequence = beforeUpWayland.InputSequence };
            Update(attempt, step => step with { Phase = upPhase });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(beforeUpWayland);
                input.PointerUp(RecordUp);
            }
            await ConfirmInputAsync(beforeUpWayland, null, null, evidence, "pointer-button", attempt, token,
                [(0x110, false)], cumulativeEvents: confirmedEvents, allowBlockedAtAdmission: true)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (pointerDownAttempted)
                failure = ReleasePointerIfHeld(attempt, failure);
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        if (!buttonUpInserted || confirmedEvents.Count != 2 ||
            confirmedEvents[0] is not { Code: 0x110, Down: true } ||
            confirmedEvents[1] is not { Code: 0x110, Down: false })
            throw new InvalidOperationException("The Wayland held pointer action did not finish with one confirmed owned down/up pair.");
    }

    private async Task<(TestingWaylandObservation Wayland, double X, double Y)> MoveHeldPointerAsync(
        string windowId, PointerMap map, double x, double y, TestingWaylandObservation expected,
        TestingWaylandGeometry expectedGeometry, bool keyboardFocused, bool captured, ActionAttempt attempt,
        CancellationToken token)
    {
        TestingObservation before = await ObserveAsync(new TestingRequest
            { AfterInputSequence = expected.InputSequence }, attempt, token, recordText: false).ConfigureAwait(false);
        if (ReadBatch(before, expected.InputSequence).Length != 0 ||
            before is not { Status: "ok", Window: { Id: var beforeWindowId,
                InputBlocked: var beforeInputBlocked,
                KeyboardFocused: var beforeKeyboardFocused, PointerX: { } beforeX, PointerY: { } beforeY },
                Wayland: { PointerEntered: true } beforeWayland } ||
            beforeWindowId != windowId || beforeKeyboardFocused != keyboardFocused ||
            beforeInputBlocked != captured || expected.Geometry != expectedGeometry ||
            beforeWayland.SurfaceId != expected.SurfaceId ||
            (captured
                ? beforeWayland.Geometry != expectedGeometry
                : !HasSameGeometryAfterConfigureAdvance(expectedGeometry, beforeWayland.Geometry)))
            throw new InvalidOperationException("The held Wayland drag lost capture, focus or its original surface before movement.");

        if (Math.Abs(beforeX - x) <= 1 && Math.Abs(beforeY - y) <= 1)
            return (beforeWayland, beforeX, beforeY);

        (int inputX, int inputY) = map.ToInput(x, y, expected.Geometry);
        var (moved, _) = await MoveAndObserveAsync(inputX, inputY, beforeWayland,
            expected.InputSequence, requireEntry: true, token, attempt: attempt,
            allowResizeConfigureAdvance: !captured).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { Id: var movedWindowId,
                KeyboardFocused: var movedKeyboardFocused, PointerX: { } movedX, PointerY: { } movedY } movedWindow,
                Wayland: { PointerEntered: true } movedWayland } ||
            movedWindowId != windowId || movedKeyboardFocused != keyboardFocused ||
            movedWindow.InputBlocked != captured || movedWayland.SurfaceId != expected.SurfaceId ||
            (captured
                ? movedWayland.Geometry != expectedGeometry
                : !HasSameGeometryAfterConfigureAdvance(beforeWayland.Geometry, movedWayland.Geometry)) ||
            Math.Abs(movedX - x) > 1 || Math.Abs(movedY - y) > 1)
            throw new InvalidOperationException("The held Wayland drag did not reach the requested point on its authenticated surface.");

        return (movedWayland, movedX, movedY);
    }

}
