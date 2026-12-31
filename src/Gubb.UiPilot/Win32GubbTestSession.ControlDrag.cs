using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
{
    protected override async Task DragControlCoreAsync(ControlDrag drag, ActionAttempt attempt,
        CancellationToken token)
    {
        TestingObservation initial = await ObserveTargetAsync(new TestingRequest(drag.Target.Id), attempt, token,
            recordText: false).ConfigureAwait(false);
        if (initial is not { Status: "ok", Window: { Host: "Win32", Handle: not 0, InputBlocked: false } initialWindow })
            throw new InvalidOperationException("The exact Win32 drag target is not admitted in an unblocked window.");

        nint window = checked((nint)initialWindow.Handle);
        if (TargetWindow(null, attempt) != window)
            throw new InvalidOperationException("The exact drag target is not in the authenticated main window.");

        Win32TestDesktop.ClickPoint start = Win32TestDesktop.GetClickPoint(initialWindow, processId,
            drag.Start.X, drag.Start.Y);
        await EnsureForegroundAsync(window, processId, attempt, token).ConfigureAwait(false);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != window)
                throw new InvalidOperationException("The authenticated Win32 window changed before drag start movement.");
            Win32TestDesktop.MovePointer(window, processId, start.Screen);
        }

        TestingObservation admitted = await ObserveTargetAsync(
            new TestingRequest(drag.Target.Id, start.LogicalX, start.LogicalY), attempt, token,
            recordText: false).ConfigureAwait(false);
        if (admitted is not { Status: "ok", Window: { Host: "Win32", Handle: not 0, InputBlocked: false } admittedWindow,
                Element: { } admittedElement } ||
            !SameDragWindow(initialWindow, admittedWindow) || admittedElement.HitX != start.LogicalX ||
            admittedElement.HitY != start.LogicalY || Win32TestDesktop.GetClickPoint(admittedWindow,
                processId, start.LogicalX, start.LogicalY) != start)
            throw new InvalidOperationException("The exact drag target or rounded pointer point changed before drag down.");

        bool buttonDown = false;
        bool buttonUp = false;
        bool captured = false;
        nint? captureBeforeCancellation = null;
        Exception? failure = null;
        Win32TestDesktop.PixelPoint ownedPointer = start.Screen;
        Action<int, int> recordRelease = (sent, inserted) =>
        {
            buttonUp |= inserted > 0;
            RecordInsertion(attempt, sent, inserted);
        };

        try
        {
            Update(attempt, step => step with { Phase = "press exact admitted drag target" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != window)
                    throw new InvalidOperationException("The authenticated Win32 window changed before drag down.");
                Win32TestDesktop.VerifyNoNativeCapture();
                Win32TestDesktop.SendLeftButtonDown(window, processId, start.Screen, (sent, inserted) =>
                {
                    buttonDown |= inserted > 0;
                    RecordInsertion(attempt, sent, inserted);
                });
            }

            await WaitForWindowCaptureAsync(window, expected: true, token).ConfigureAwait(false);
            Win32TestDesktop.VerifyForeground(window, processId);
            if (Win32TestDesktop.ReadNativeCaptureWindow() != window || !Win32TestDesktop.IsLeftButtonHeld())
                throw new InvalidOperationException("The exact Win32 window did not acquire capture while the inserted left button remained held.");
            await WaitForDragWindowInputAsync(window, initialWindow, blocked: true, attempt, token).ConfigureAwait(false);
            captured = true;

            for (int index = 0; index <= drag.Moves.Length; index++)
            {
                if (drag.InterruptAfter == index)
                {
                    captureBeforeCancellation = CancelOwnedDrag(window, attempt, token);
                    await WaitForWindowCaptureAsync(window, expected: false, token).ConfigureAwait(false);
                    Win32TestDesktop.VerifyNoNativeCapture();
                    await WaitForDragWindowInputAsync(window, initialWindow, blocked: false, attempt, token)
                        .ConfigureAwait(false);
                    captured = false;
                }

                if (index == drag.Moves.Length) break;

                (double x, double y) = drag.Moves[index];
                Win32TestDesktop.ClickPoint point = await MovePointerAndWaitAsync(window, initialWindow,
                    x, y, captured, null,
                    captured ? "move captured Win32 pointer" : "move pointer after Win32 capture cancellation",
                    attempt, token).ConfigureAwait(false);
                ownedPointer = point.Screen;
                await WaitForDragObservationAsync(drag, index, captured, attempt, token).ConfigureAwait(false);
            }

            if (captureBeforeCancellation is { } originalCapture)
            {
                bool heldAfter;
                nint captureAfter;
                lock (InputGate)
                {
                    if (TargetWindow(null, attempt) != window)
                        throw new InvalidOperationException("The authenticated Win32 window changed after drag cancellation.");
                    Win32TestDesktop.VerifyForeground(window, processId);
                    heldAfter = Win32TestDesktop.IsLeftButtonHeld();
                    captureAfter = Win32TestDesktop.ReadNativeCaptureWindow();
                }
                if (originalCapture != window || !heldAfter || captureAfter != 0)
                    throw new InvalidOperationException("Win32 drag cancellation did not leave the inserted button held without native capture.");
                Update(attempt, step => step with
                {
                    Phase = "verify native drag cancellation before button-up",
                    ObservedText = $"nativeCaptureBefore=0x{(nuint)originalCapture:X}; nativeCaptureAfter=0x{(nuint)captureAfter:X}; leftHeldBefore=true; leftHeldAfter={heldAfter}; inputBlocked=false"
                });
            }

            await ReleaseDragButtonAsync(window, initialWindow, ownedPointer, captured, attempt,
                recordRelease, token).ConfigureAwait(false);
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
                    await ReleaseInsertedLeftButtonAsync(window, attempt, recordRelease).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(
                        "The Win32 drag failed and its inserted left-button input could not be fully retired.",
                        failure, cleanupError);
                }
            }
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        if (!buttonDown || !buttonUp || Win32TestDesktop.HasNativeCapture())
            throw new InvalidOperationException("The Win32 drag did not finish with one owned down/up pair and no native capture.");
    }

    private async Task<Win32TestDesktop.ClickPoint> MovePointerAndWaitAsync(nint window,
        TestingWindow expectedWindow, double x, double y, bool captured, long? expectedRevision,
        string phase, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation before = await ObserveAsync(new TestingRequest(), attempt, token,
            recordText: false).ConfigureAwait(false);
        if (before is not { Status: "ok", Window: { Host: "Win32", Handle: not 0 } beforeWindow } ||
            !SameDragWindow(expectedWindow, beforeWindow) ||
            expectedRevision is { } revision && beforeWindow.Revision != revision ||
            beforeWindow.InputBlocked != captured || beforeWindow.ContentPointerMoveMessageSerial is not { } serial)
            throw new InvalidOperationException("The exact Win32 window or pointer observation changed before drag movement.");

        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(beforeWindow, processId, x, y);
        Update(attempt, step => step with { Phase = phase });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifyDragNativeState(window, captured);
            if (TargetWindow(null, attempt) != window)
                throw new InvalidOperationException("The authenticated window changed before a drag move.");
            if (captured)
                Win32TestDesktop.MoveCapturedPointer(window, processId, point.Screen, token);
            else
                Win32TestDesktop.MoveOwnedPointerForRelease(window, processId, point.Screen);
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifyDragNativeState(window, captured);
                if (TargetWindow(null, attempt) != window)
                    throw new InvalidOperationException("The authenticated Win32 window changed while waiting for drag motion.");
                if (captured)
                    Win32TestDesktop.VerifyCapturedPointerAt(window, processId, point.Screen);
                else
                    Win32TestDesktop.VerifyOwnedPointerForRelease(window, processId, point.Screen);
            }

            TestingObservation moved = await ObserveAsync(new TestingRequest(), attempt, token,
                recordText: false).ConfigureAwait(false);
            if (moved is { Status: "ok", Window: { Host: "Win32", Handle: not 0 } movedWindow })
            {
                if (!SameDragWindow(expectedWindow, movedWindow) || movedWindow.Revision != beforeWindow.Revision)
                    throw new InvalidOperationException("The observed Win32 window changed during drag motion.");
                if (Win32TestDesktop.GetClickPoint(movedWindow, processId, point.LogicalX, point.LogicalY) != point)
                    throw new InvalidOperationException("The native Win32 content geometry changed during drag motion.");
                if (movedWindow.InputBlocked == captured &&
                    (captured || movedWindow.PointerX == point.LogicalX && movedWindow.PointerY == point.LogicalY) &&
                    movedWindow.ContentPointerMoveMessageSerial is { } moveSerial && moveSerial > serial)
                    return point;
            }
            else if (moved.Status is not ("ok" or "not-ready"))
            {
                throw new InvalidOperationException($"The Win32 host did not observe drag motion: {moved.Status}; {moved.Detail}");
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task ReleaseDragButtonAsync(nint window, TestingWindow expectedWindow,
        Win32TestDesktop.PixelPoint point, bool captured, ActionAttempt attempt,
        Action<int, int> recordRelease, CancellationToken token)
    {
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != window)
                throw new InvalidOperationException("The authenticated Win32 window changed before drag release.");
            Win32TestDesktop.VerifyForeground(window, processId);
            VerifyDragNativeState(window, captured);
            if (captured)
            {
                Win32TestDesktop.VerifyCapturedPointerAt(window, processId, point);
                Win32TestDesktop.SendLeftButtonUp(recordRelease);
            }
            else
            {
                Win32TestDesktop.ReleaseOwnedLeftButton(window, processId, point, recordRelease);
            }
        }

        await WaitForWindowCaptureAsync(window, expected: false, token).ConfigureAwait(false);
        Win32TestDesktop.VerifyNoNativeCapture();
        await WaitForDragWindowInputAsync(window, expectedWindow, blocked: false, attempt, token)
            .ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "release inserted Win32 drag button" });
    }

    private async Task WaitForDragWindowInputAsync(nint window, TestingWindow expectedWindow, bool blocked,
        ActionAttempt attempt, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Win32TestDesktop.VerifyForeground(window, processId);
            TestingObservation observation = await ObserveAsync(new TestingRequest(), attempt, token,
                recordText: false).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { Host: "Win32", Handle: not 0 } currentWindow })
            {
                if (!SameDragWindow(expectedWindow, currentWindow))
                    throw new InvalidOperationException("The authenticated Win32 window changed while checking drag capture state.");
                if (currentWindow.InputBlocked == blocked) return;
            }
            else if (observation.Status is not ("ok" or "not-ready"))
            {
                throw new InvalidOperationException($"The Win32 host did not report drag capture state: {observation.Status}; {observation.Detail}");
            }
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(2))
                throw new TimeoutException("The Win32 host did not settle its drag capture state.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private nint CancelOwnedDrag(nint window, ActionAttempt attempt, CancellationToken token)
    {
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != window)
                throw new InvalidOperationException("The authenticated Win32 window changed before drag cancellation.");
            Win32TestDesktop.VerifyForeground(window, processId);
            if (!Win32TestDesktop.IsLeftButtonHeld())
                throw new InvalidOperationException("The inserted Win32 left button is no longer held before cancellation.");
            nint captureBefore = Win32TestDesktop.ReadNativeCaptureWindow();
            if (captureBefore != window)
                throw new InvalidOperationException("The Win32 window no longer owns capture while the inserted left button is held.");
            Win32TestDesktop.CancelCapturedWindowInput(window, processId);
            return captureBefore;
        }
    }

    private void VerifyDragNativeState(nint window, bool captured)
    {
        Win32TestDesktop.VerifyForeground(window, processId);
        if (!Win32TestDesktop.IsLeftButtonHeld())
            throw new InvalidOperationException("The inserted Win32 left button is no longer held during drag movement.");
        nint capture = Win32TestDesktop.ReadNativeCaptureWindow();
        if (captured ? capture != window : capture != 0)
            throw new InvalidOperationException(captured
                ? "The exact Win32 window lost native capture during the held drag."
                : "Native capture appeared after the held drag was cancelled.");
    }

    private static bool SameDragWindow(TestingWindow expected, TestingWindow actual) =>
        expected.Id == actual.Id && expected.Handle == actual.Handle && actual.Host == "Win32" &&
        expected.Scale == actual.Scale && expected.ContentX == actual.ContentX && expected.ContentY == actual.ContentY &&
        expected.ContentWidth == actual.ContentWidth && expected.ContentHeight == actual.ContentHeight;
}
