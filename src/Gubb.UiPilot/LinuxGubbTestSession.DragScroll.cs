using System.Runtime.ExceptionServices;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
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
        Exception? failure = null;
        bool buttonUpInserted = false;
        var confirmedEvents = new List<GubbTestWaylandEvent>();
        var evidence = new GubbTestWaylandInput("unconfirmed", sourceWayland.InputSequence, 0x110,
            ToEvent(sourceMotion), []);
        void RecordUp(int attempted, int inserted)
        {
            RecordInsertion(attempt, attempted, inserted);
            buttonUpInserted |= inserted > 0;
        }

        try
        {
            Update(attempt, step => step with { Phase = "local Linux HTML form drag down" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(sourceWayland);
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { WaylandInput = evidence });
            }
            await ConfirmInputAsync(sourceWayland, actualSourceX, actualSourceY, evidence, "pointer-button", attempt,
                token, [(0x110, true)], cumulativeEvents: confirmedEvents, allowBlockedAfterInput: true)
                .ConfigureAwait(false);

            TestingWaylandObservation currentWayland = _wayland ?? sourceWayland;
            currentWayland = await MoveCapturedPointerAsync(initialWindow.Id, map, viewportId, viewport, pointerX,
                viewportClip.Top + viewportClip.Height - 4, currentWayland, attempt, token).ConfigureAwait(false);
            await WaitForDragDestinationPositionAsync(destinationId, destination,
                viewport, DragScrollPosition.OutsideAboveViewport, attempt, token).ConfigureAwait(false);

            currentWayland = _wayland ?? currentWayland;
            currentWayland = await MoveCapturedPointerAsync(initialWindow.Id, map, viewportId, viewport, pointerX,
                viewportClip.Top + 4, currentWayland, attempt, token).ConfigureAwait(false);
            GubbTestControlState currentDestination = await WaitForDragDestinationPositionAsync(destinationId, destination,
                viewport, DragScrollPosition.Restored, attempt, token).ConfigureAwait(false);
            (double destinationX, double destinationY) = Centre(currentDestination.ClipBounds!);
            await RequireDragPointInsideDestinationAsync(destinationId, currentDestination, destinationX,
                destinationY, attempt, token).ConfigureAwait(false);

            currentWayland = await MoveCapturedPointerAsync(initialWindow.Id, map, viewportId, viewport,
                destinationX, destinationY,
                currentWayland, attempt, token).ConfigureAwait(false);
            await RequireDragPointInsideDestinationAsync(destinationId, currentDestination, destinationX,
                destinationY, attempt, token).ConfigureAwait(false);
            TestingObservation beforeUp = await ObserveAsync(new TestingRequest()
                { AfterInputSequence = currentWayland.InputSequence }, attempt, token, recordText: false).ConfigureAwait(false);
            if (ReadBatch(beforeUp, currentWayland.InputSequence).Length != 0 ||
                beforeUp is not { Status: "ok", Window: { Id: var beforeUpWindowId, InputBlocked: true,
                        PointerX: { } beforeUpX, PointerY: { } beforeUpY }, Wayland: { } beforeUpWayland } ||
                beforeUpWindowId != initialWindow.Id || beforeUpWayland.Geometry != currentWayland.Geometry ||
                Math.Abs(beforeUpX - destinationX) > 1 || Math.Abs(beforeUpY - destinationY) > 1)
                throw new InvalidOperationException("The authenticated Wayland capture or restored drop position changed before release.");
            await RequireDragPointInsideDestinationAsync(destinationId, currentDestination, beforeUpX, beforeUpY,
                attempt, token).ConfigureAwait(false);

            evidence = evidence with { AfterSequence = beforeUpWayland.InputSequence };
            Update(attempt, step => step with { Phase = "local Linux HTML form drag up" });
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
            failure = ReleasePointerIfHeld(attempt, failure);
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        if (!buttonUpInserted || confirmedEvents.Count != 2 || confirmedEvents[0] is not { Code: 0x110, Down: true } ||
            confirmedEvents[1] is not { Code: 0x110, Down: false })
            throw new InvalidOperationException("The HTML form drag did not finish with one confirmed owned down/up pair.");
    }

    private async Task<TestingWaylandObservation> MoveCapturedPointerAsync(string windowId, PointerMap map,
        string viewportId, GubbTestControlState expectedViewport, double x, double y,
        TestingWaylandObservation expected, ActionAttempt attempt, CancellationToken token)
    {
        await RequireDragPointInsideViewportAsync(viewportId, expectedViewport, x, y, attempt, token)
            .ConfigureAwait(false);
        (int inputX, int inputY) = map.ToInput(x, y, expected.Geometry);
        var (moved, _) = await MoveAndObserveAsync(inputX, inputY, expected, expected.InputSequence,
            requireEntry: true, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } window, Wayland: { PointerEntered: true } wayland,
                Window.PointerX: { } actualX, Window.PointerY: { } actualY } ||
            window.Id != windowId || window.InputBlocked != true ||
            Math.Abs(actualX - x) > 1 || Math.Abs(actualY - y) > 1 || wayland.Geometry != expected.Geometry)
            throw new InvalidOperationException("The captured Wayland pointer did not reach the requested edge or drop point on the authenticated surface.");
        return wayland;
    }

}
