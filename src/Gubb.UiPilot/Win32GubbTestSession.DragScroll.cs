using System.Runtime.ExceptionServices;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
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

        nint window = TargetWindow(null, attempt);
        TestingObservation initial = await ObserveDragTargetAsync(sourceId, source, Centre(sourceBounds), attempt, token)
            .ConfigureAwait(false);
        if (initial.Window is not { Host: "Win32", InputBlocked: false } initialWindow || initial.Element is not { } sourceHit ||
            sourceHit.Id != sourceId || sourceHit.HitX is not { } startX || sourceHit.HitY is not { } startY)
            throw new InvalidOperationException("The exact source control is not an admitted hit in the current Win32 window.");

        Win32TestDesktop.ClickPoint start = Win32TestDesktop.GetClickPoint(initialWindow, processId, startX, startY);
        await EnsureForegroundAsync(window, processId, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "move to exact admitted HTML form drag source" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != window)
                throw new InvalidOperationException("The authenticated Win32 window changed before moving to the drag source.");
            Win32TestDesktop.MovePointer(window, processId, start.Screen);
        }
        TestingObservation atSource = await ObserveDragTargetAsync(sourceId, source,
            (start.LogicalX, start.LogicalY), attempt, token).ConfigureAwait(false);
        GubbTestControlState currentSource = await ReadControlStateWithinActionAsync(sourceId, attempt, token).ConfigureAwait(false);
        if (atSource.Window is not { } atSourceWindow || atSourceWindow.Id != initialWindow.Id ||
            atSourceWindow.Handle != initialWindow.Handle || atSourceWindow.InputBlocked ||
            currentSource.Identity != source.Identity || currentSource.Attachment != source.Attachment ||
            currentSource.WindowRevision != source.WindowRevision || currentSource.Bounds != source.Bounds)
            throw new InvalidOperationException("The exact source identity, geometry or native window changed before drag down.");

        bool buttonDown = false;
        bool buttonUp = false;
        Win32TestDesktop.PixelPoint ownedPointer = start.Screen;
        Exception? failure = null;

        try
        {
            Update(attempt, step => step with { Phase = "press admitted HTML form drag source" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != window)
                    throw new InvalidOperationException("The authenticated Win32 window changed before drag down.");
                Win32TestDesktop.VerifyNoNativeCapture();
                Win32TestDesktop.VerifyPointerAt(window, processId, start.Screen);
                Win32TestDesktop.SendLeftButtonDown(window, processId, start.Screen, (sent, inserted) =>
                {
                    RecordInsertion(attempt, sent, inserted);
                    buttonDown |= inserted > 0;
                });
            }
            await WaitForWindowCaptureAsync(window, expected: true, token).ConfigureAwait(false);

            GubbTestBounds clip = viewport.ClipBounds!;
            double pointerX = clip.Left + clip.Width / 2;
            await MoveCapturedPointerAsync(window, initialWindow, viewportId, viewport, pointerX,
                clip.Top + clip.Height - 4, point => ownedPointer = point, attempt, token).ConfigureAwait(false);
            await WaitForDragDestinationPositionAsync(destinationId, destination,
                viewport, DragScrollPosition.OutsideAboveViewport, attempt, token).ConfigureAwait(false);

            await MoveCapturedPointerAsync(window, initialWindow, viewportId, viewport, pointerX,
                clip.Top + 4, point => ownedPointer = point, attempt, token).ConfigureAwait(false);
            GubbTestControlState currentDestination = await WaitForDragDestinationPositionAsync(destinationId, destination,
                viewport, DragScrollPosition.Restored, attempt, token).ConfigureAwait(false);
            (double destinationX, double destinationY) = Centre(currentDestination.ClipBounds!);
            await MoveCapturedPointerAsync(window, initialWindow, viewportId, viewport,
                destinationX, destinationY, point => ownedPointer = point, attempt, token).ConfigureAwait(false);
            await RequireDragPointInsideDestinationAsync(destinationId, currentDestination, destinationX,
                destinationY, attempt, token).ConfigureAwait(false);
            Win32TestDesktop.VerifyForeground(window, processId);
            if (!Win32TestDesktop.HasWindowCapture(window))
                throw new InvalidOperationException("The authenticated main window lost capture before the in-app drag release.");
            Update(attempt, step => step with { Phase = "release HTML form drag on exact restored target" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != window)
                    throw new InvalidOperationException("The exact Win32 window changed before drag release.");
                Win32TestDesktop.VerifyCapturedPointerAt(window, processId, ownedPointer);
                if (Win32TestDesktop.GetClickPoint(initialWindow, processId, destinationX, destinationY).Screen != ownedPointer)
                    throw new InvalidOperationException("The exact captured Win32 window changed before drag release.");
                Win32TestDesktop.SendLeftButtonUp((sent, inserted) =>
                {
                    RecordInsertion(attempt, sent, inserted);
                    buttonUp |= inserted > 0;
                });
            }
            await WaitForWindowCaptureAsync(window, expected: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (buttonDown && !buttonUp)
            {
                try
                {
                    lock (InputGate)
                    {
                        if (TargetWindow(null, attempt) != window)
                            throw new InvalidOperationException("The authenticated window changed before owned drag cleanup.");
                        nint capture = Win32TestDesktop.ReadNativeCaptureWindow();
                        if (capture != 0 && capture != window)
                            throw new InvalidOperationException("A different HWND owns capture; the drag driver will not release its input.");
                        Win32TestDesktop.VerifyForeground(window, processId);
                        if (!Win32TestDesktop.IsLeftButtonHeld())
                            throw new InvalidOperationException("The test driver no longer owns a held left button to clean up.");
                        Win32TestDesktop.CancelCapturedWindowInput(window, processId, allowNoCapture: true);
                    }
                    await WaitForWindowCaptureAsync(window, expected: false, CancellationToken.None).ConfigureAwait(false);
                    lock (InputGate)
                    {
                        if (TargetWindow(null, attempt) != window)
                            throw new InvalidOperationException("The authenticated window changed after cancelling the failed drag.");
                        Win32TestDesktop.VerifyForeground(window, processId);
                        if (Win32TestDesktop.ReadNativeCaptureWindow() != 0)
                            throw new InvalidOperationException("Native capture remained after cancelling the failed drag.");
                        Action<int, int> recordCleanup = (sent, inserted) =>
                        {
                            RecordInsertion(attempt, sent, inserted);
                            buttonUp |= inserted > 0;
                        };
                        Win32TestDesktop.PixelPoint currentPointer = Win32TestDesktop.ReadPointerPosition();
                        Win32TestDesktop.ReleaseOwnedLeftButton(window, processId, currentPointer, recordCleanup);
                    }
                    await WaitForWindowCaptureAsync(window, expected: false, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(
                        "The HTML form drag failed and owned button cleanup also failed.", failure, cleanupError);
                }
            }
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        if (!buttonDown || !buttonUp || Win32TestDesktop.HasNativeCapture())
            throw new InvalidOperationException("The HTML form drag did not finish with one owned down/up pair and retired capture.");
    }

    private async Task MoveCapturedPointerAsync(nint window, TestingWindow expectedWindow, string viewportId,
        GubbTestControlState expectedViewport, double x, double y,
        Action<Win32TestDesktop.PixelPoint> recordOwnedPointer, ActionAttempt attempt, CancellationToken token)
    {
        await RequireDragPointInsideViewportAsync(viewportId, expectedViewport, x, y, attempt, token)
            .ConfigureAwait(false);
        TestingObservation current = await ObserveAsync(new TestingRequest(), attempt, token, recordText: false)
            .ConfigureAwait(false);
        if (current is not { Status: "ok", Window: { } currentWindow } ||
            currentWindow.Id != expectedWindow.Id || currentWindow.Handle != expectedWindow.Handle ||
            currentWindow.Revision != expectedWindow.Revision || currentWindow.InputBlocked != true ||
            currentWindow.ContentPointerMoveMessageSerial is not { } moveSerialBefore)
            throw new InvalidOperationException("The exact Win32 drag capture or window changed before pointer movement.");
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(currentWindow, processId, x, y);
        Update(attempt, step => step with { Phase = "move captured pointer within opted-in ScrollPanel" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != window || !Win32TestDesktop.HasWindowCapture(window))
                throw new InvalidOperationException("The exact Win32 window lost capture before the edge-scroll pointer move.");
            Win32TestDesktop.MoveCapturedPointer(window, processId, point.Screen, token);
            recordOwnedPointer(point.Screen);
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != window)
                    throw new InvalidOperationException("The exact Win32 drag capture changed while waiting for host pointer movement.");
                Win32TestDesktop.VerifyCapturedPointerAt(window, processId, point.Screen);
            }

            TestingObservation moved = await ObserveAsync(new TestingRequest(), attempt, token, recordText: false)
                .ConfigureAwait(false);
            if (moved is { Status: "ok", Window: { } observedWindow } &&
                Win32TestDesktop.GetClickPoint(observedWindow, processId, x, y) != point)
                throw new InvalidOperationException("The authenticated Win32 window geometry changed during the captured drag move.");
            if (moved is { Status: "ok", Window: { } movedWindow } && movedWindow.Id == expectedWindow.Id &&
                movedWindow.Handle == expectedWindow.Handle && movedWindow.Revision == expectedWindow.Revision &&
                movedWindow.InputBlocked == true && movedWindow.ContentPointerMoveMessageSerial is { } moveSerial &&
                moveSerial > moveSerialBefore)
                return;

            if (moved.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"The Win32 host did not observe captured pointer movement: {moved.Status}; {moved.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> ObserveDragTargetAsync(string id, GubbTestControlState expected,
        (double X, double Y) point, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id, point.X, point.Y), attempt, token,
            recordText: false).ConfigureAwait(false);
        if (observation is not { Status: "ok", Window: { } window, Element: { } element } ||
            element.Id != id || element.HitX != point.X || element.HitY != point.Y ||
            expected.Identity is not { } identity || expected.Attachment is not { } attachment ||
            observation.ControlState is { } state && (state.Identity != identity || state.Attachment != attachment) ||
            !window.KeyboardFocused || window.Id != expected.WindowId)
            throw new InvalidOperationException($"The exact current drag element '{id}' is not an admitted hit in its authenticated Win32 window.");
        return observation;
    }

}
