using System.Diagnostics;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
{
    private async Task RunNativeSizingDragAsync(nint targetWindow,
        Win32TestDesktop.PixelPoint startPoint, Win32TestDesktop.PixelPoint destination,
        Action verifyBeforeDown, Action? verifyBeforeMove, Func<Task> verifyMovement,
        ActionAttempt attempt, CancellationToken token, bool allowCaptionCaptureStart)
    {
        bool downInserted = false;
        bool sizingLoopObserved = false;
        Win32TestDesktop.PixelPoint releasePoint = startPoint;
        Exception? failure = null;
        nint ownerWindow = attempt.OwnedWindowScope?.OwnerHandle is long owner ? checked((nint)owner) : 0;

        try
        {
            Update(attempt, step => step with { Phase = "begin exact native sizing drag" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The exact HWND changed before native drag down input.");
                Win32TestDesktop.VerifyNativeSizingDestination(destination);
                verifyBeforeDown();
                Win32TestDesktop.SendLeftButtonDown(targetWindow, processId, startPoint, (sent, inserted) =>
                {
                    downInserted |= inserted > 0;
                    RecordInsertion(attempt, sent, inserted);
                });
            }

            Update(attempt, step => step with { Phase = "wait for native sizing loop or exact caption capture" });
            sizingLoopObserved = await WaitForNativeSizingLoopAsync(targetWindow,
                allowCaptionCaptureStart, token).ConfigureAwait(false);

            Update(attempt, step => step with { Phase = "move pointer under exact native drag ownership" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The exact HWND changed before native drag pointer movement.");
                verifyBeforeMove?.Invoke();
                sizingLoopObserved |= Win32TestDesktop.VerifyNativeSizingPointerMove(targetWindow, processId,
                    startPoint, ownerWindow, allowCaptionCaptureStart);
                Win32TestDesktop.MoveNativeSizingPointer(destination,
                    () => releasePoint = destination);
            }

            Update(attempt, step => step with { Phase = "wait for active native sizing loop after pointer move" });
            sizingLoopObserved |= await WaitForNativeSizingLoopAsync(targetWindow,
                allowCaptionCaptureStart: false, token).ConfigureAwait(false);

            await verifyMovement().ConfigureAwait(false);
            Win32TestDesktop.RequireNativeSizingLoop(targetWindow, processId);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (downInserted)
            {
                if (failure is null)
                {
                    try
                    {
                        Update(attempt, step => step with { Phase = "release owned native sizing drag" });
                    }
                    catch (Exception phaseError)
                    {
                        failure = phaseError;
                    }
                }

                try
                {
                    lock (InputGate)
                    {
                        Win32TestDesktop.ReleaseNativeSizingLeftButton(targetWindow, processId,
                            releasePoint, (sent, inserted) => RecordInsertion(attempt, sent, inserted), ownerWindow);
                    }
                    await WaitForNativeResizeReleaseAsync(targetWindow, sizingLoopObserved, attempt)
                        .ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
                }
            }
        }

        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private async Task<bool> WaitForNativeSizingLoopAsync(nint targetWindow,
        bool allowCaptionCaptureStart, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Win32TestDesktop.NativeSizingState state =
                Win32TestDesktop.ReadNativeSizingState(targetWindow, processId);
            if (Win32TestDesktop.CanMoveNativeSizingPointer(targetWindow, state, allowCaptionCaptureStart))
                return Win32TestDesktop.OwnsNativeSizingLoop(targetWindow, state);

            bool startIsPending = state.MoveSizeWindow == 0 && !state.MoveSizeActive &&
                (state.Capture == 0 || state.Capture == targetWindow);
            if (!startIsPending)
                throw new InvalidOperationException($"Win32 has not bound its native sizing loop to the exact child window (MoveSize={state.MoveSizeWindow}, active={state.MoveSizeActive}, capture={state.Capture}).");
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(1))
                throw new TimeoutException($"The exact HWND did not enter its native sizing loop within one second (MoveSize={state.MoveSizeWindow}, active={state.MoveSizeActive}, capture={state.Capture}).");
            await Task.Delay(10, token).ConfigureAwait(false);
        }
    }
}
