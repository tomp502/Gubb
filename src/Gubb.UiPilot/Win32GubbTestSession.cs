using Gubb.UiPilot.Protocol;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession(Stream pipe, uint processId, TimeSpan actionTimeout, CancellationToken lifetime,
    Func<string, string> clean, string? ordinaryPointerRouteTraceElementId, bool allowInitialCaptionClick = false)
    : GubbTestSession(actionTimeout, lifetime, clean)
{
    private const int MaximumMenuAdmissionReceiptLength = 1536;
    private const int TextBatchCharacters = 32;
    private static readonly TimeSpan DataGridDoubleClickInterval = TimeSpan.FromMilliseconds(500);
    private TestingWindow? _initialWindow;
    private readonly Dictionary<string, (uint ChildThreadId, uint OwnerThreadId)> _dialogRoutes = new(StringComparer.Ordinal);
    internal nint WindowHandle => (nint)(_initialWindow?.Handle ?? 0);
    protected override bool SupportsOwnedDialogs => true;

    internal async Task<TestingWindow> ActivateMainWindowFromCompanionAsync(string title, CancellationToken token)
    {
        TestingWindow? companion = null;
        await StartActionAsync(new GubbTestStep("return to main window from registered companion", title),
            async (attempt, deadline) =>
            {
                TestingWindow main = await ObserveCompletedMainWindowAsync(attempt, deadline, token)
                    .ConfigureAwait(false);
                TestingWindow registeredCompanion = RequireLiveCompanion(
                    await ReadCompanionAsync(title, null, deadline).ConfigureAwait(false), title, main);
                companion = registeredCompanion;

                nint mainHandle = checked((nint)main.Handle);
                nint companionHandle = checked((nint)registeredCompanion.Handle);
                nint initialForeground = Win32TestDesktop.ReadForegroundForAuthenticatedWindows(mainHandle,
                    companionHandle, processId);
                bool mainForeground = initialForeground == mainHandle;
                bool companionForeground = initialForeground == companionHandle;
                if (!mainForeground && !companionForeground)
                    throw new InvalidOperationException($"Foreground HWND 0x{(nuint)initialForeground:X} is neither pinned main HWND 0x{(nuint)mainHandle:X} nor registered companion HWND 0x{(nuint)companionHandle:X}; activation was skipped.");

                string foregroundBeforeActivation = mainForeground ? "main window" : "registered companion";
                if (!mainForeground)
                {
                    RequireFocusedWindow(registeredCompanion, "registered companion");

                    lock (InputGate)
                    {
                        VerifyCanSendInput(deadline);
                        Win32TestDesktop.VerifyForeground(companionHandle, processId);
                        if (!Win32TestDesktop.TryActivate(mainHandle, processId))
                            throw new InvalidOperationException("Win32 refused activation of the pinned main window from its registered companion.");
                    }

                    while (true)
                    {
                        nint foreground = Win32TestDesktop.ReadForegroundForAuthenticatedWindows(mainHandle,
                            companionHandle, processId);
                        if (foreground == mainHandle) break;
                        // Windows can temporarily report no foreground HWND while activation changes.
                        if (foreground != companionHandle && foreground != 0)
                            throw new InvalidOperationException($"Foreground HWND 0x{(nuint)foreground:X} left pinned main HWND 0x{(nuint)mainHandle:X} and registered companion HWND 0x{(nuint)companionHandle:X} during activation.");

                        await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
                    }
                }

                TestingWindow focusedMain = await ObserveCompletedMainWindowAsync(attempt, deadline, token)
                    .ConfigureAwait(false);
                RequireFocusedWindow(focusedMain, "main window");
                Win32TestDesktop.VerifyForeground(mainHandle, processId);
                Update(attempt, step => step with
                {
                    Phase = "verify pinned main-window foreground",
                    Status = "main-window-foreground",
                    ObservedText = $"initialForeground={foregroundBeforeActivation}; main={main.Id}/{main.Handle:X}; " +
                        $"companion={registeredCompanion.Id}/{registeredCompanion.Handle:X}; foreground={main.Handle:X}"
                });
            }, token).ConfigureAwait(false);

        return companion ?? throw new InvalidOperationException("The registered companion was not pinned before activation.");
    }

    internal Task ConfirmCompanionRetiredAsync(TestingWindow companion, string title, CancellationToken token) =>
        StartActionAsync(new GubbTestStep("confirm registered companion retirement", companion.Id), async (attempt, deadline) =>
        {
            TestingWindow main = await ObserveCompletedMainWindowAsync(attempt, deadline, token).ConfigureAwait(false);
            nint mainHandle = checked((nint)main.Handle);
            Win32TestDesktop.VerifyForeground(mainHandle, processId);
            Update(attempt, step => step with
            {
                Phase = "wait for exact companion retirement after main-window toggle",
                Status = "main-window-toggle-confirmed",
                ObservedText = $"registration={companion.Id}; companion={companion.Handle:X}; main={main.Handle:X}"
            });

            while (true)
            {
                TestingObservation observation = await ReadCompanionAsync(title, companion.Id, deadline).ConfigureAwait(false);
                if (observation.Status == "retired")
                    break;

                _ = RequireLiveCompanion(observation, title, main, companion);
                await Task.Delay(ObservationInterval, deadline).ConfigureAwait(false);
            }

            main = await ObserveCompletedMainWindowAsync(attempt, deadline, token).ConfigureAwait(false);
            RequireFocusedWindow(main, "main window");
            Win32TestDesktop.VerifyForeground(mainHandle, processId);
            Update(attempt, step => step with
            {
                Phase = "confirm companion retirement and main-window foreground",
                Status = "companion-retired",
                ObservedText = $"registration={companion.Id}; companion={companion.Handle:X}; main={main.Id}/{main.Handle:X}; foreground={main.Handle:X}"
            });
        }, token);

    private void RequireFocusedWindow(TestingWindow window, string target)
    {
        if (!window.KeyboardFocused || window.InputBlocked)
            throw new InvalidOperationException($"The {target} did not report unblocked keyboard focus while it was foreground.");
    }

    private static TestingWindow RequireLiveCompanion(TestingObservation observation, string title, TestingWindow main,
        TestingWindow? expected = null)
    {
        if (observation.Status != "ok" || observation.Window is not { Host: "Win32", Handle: > 0 } companion ||
            companion.Title != title || string.IsNullOrEmpty(companion.Id))
            throw new InvalidOperationException($"The registered Win32 companion did not return its exact live window ('{observation.Status}'). {observation.Detail}");

        if (companion.Id == main.Id || companion.Handle == main.Handle)
            throw new InvalidOperationException("The registered Win32 companion is not separate from the pinned main window.");

        if (expected is not null && (expected.Id != companion.Id || expected.Handle != companion.Handle || expected.Title != companion.Title))
            throw new InvalidOperationException("The registered Win32 companion changed identity, HWND or title.");

        if (expected is null && (!Guid.TryParseExact(companion.Id, "N", out Guid registrationId) ||
            registrationId.ToString("N") != companion.Id))
            throw new InvalidOperationException("The Win32 companion registration is not a canonical GUID.");

        return companion;
    }

    protected override Task<GubbTestWindowGeometry> ReadWindowGeometryCoreAsync(TestingWindow window,
        ActionAttempt attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Update(attempt, step => step with { Phase = "verify projected main-window geometry against HWND and PID" });
        return Task.FromResult(ToWindowGeometry(window));
    }

    protected override async Task<GubbTestWindowPlacement> ReadWindowPlacementCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        TestingObservation observation;
        while (true)
        {
            observation = await ObserveAsync(new TestingRequest(), attempt, token,
                recordText: false).ConfigureAwait(false);
            if (observation.Status != "not-ready")
                break;
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(5))
                throw new TimeoutException("The selected window placement did not become ready within five seconds.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        if (observation.Status != "ok" || observation.Window is not { Host: "Win32", Frame: "Gubb-drawn" } window)
            throw new InvalidOperationException($"Native placement requires an exact unblocked Gubb-drawn Win32 window. {CleanNullable(observation.Detail)}");

        nint target = TargetWindow(null, attempt);
        if ((long)target != window.Handle || window.Id.Length == 0 || window.Handle == 0)
            throw new InvalidOperationException("Native placement did not retain the exact selected HWND.");
        if (attempt.OwnedWindowScope is { } scope &&
            (scope.Handle != window.Handle || scope.OwnerHandle != (long)WindowHandle ||
             target != checked((nint)scope.Handle.Value)))
            throw new InvalidOperationException("Native placement did not retain the pinned owned child and exact owner HWNDs.");
        if (attempt.OwnedWindowScope is null &&
            (_initialWindow is not { } initial || initial.Handle != window.Handle || initial.Id != window.Id))
            throw new InvalidOperationException("Native placement did not retain the exact authenticated main HWND.");

        Win32TestDesktop.WindowPlacement placement = Win32TestDesktop.ReadWindowPlacement(target, processId);
        if (placement.Geometry.ClientWidth != window.PixelWidth || placement.Geometry.ClientHeight != window.PixelHeight ||
            placement.Geometry.Dpi / 96d != window.Scale)
            throw new InvalidOperationException("The selected window placement differs from its committed client geometry or DPI.");
        return new GubbTestWindowPlacement(placement.Geometry.Left, placement.Geometry.Top,
            placement.Geometry.Right, placement.Geometry.Bottom, placement.WorkLeft, placement.WorkTop,
            placement.WorkRight, placement.WorkBottom, placement.Geometry.Dpi);
    }

    protected override Task<GubbTestScreenshot> CaptureScreenshotCoreAsync(
        GubbTestWindowGeometry expectedGeometry, ActionAttempt attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Update(attempt, step => step with { Phase = "capture stable foreground main-window pixels" });
        nint target = checked((nint)expectedGeometry.Handle);
        if (target != WindowHandle || expectedGeometry.ProcessId != processId)
            throw new InvalidOperationException("Screenshot capture requires the exact authenticated main HWND and PID.");

        GubbTestScreenshot screenshot = Win32TestDesktop.CaptureScreenshot(target, processId,
            expectedGeometry.PixelWidth, expectedGeometry.PixelHeight, expectedGeometry.Scale);
        token.ThrowIfCancellationRequested();
        return Task.FromResult(screenshot);
    }

    protected override Task ActivateMainWindowForScreenshotCoreAsync(TestingWindow window,
        ActionAttempt attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        nint target = TargetWindow(null, attempt);
        if (window.Host != "Win32" || window.Handle == 0 || (long)target != window.Handle || target != WindowHandle)
            throw new InvalidOperationException("Screenshot activation requires the exact authenticated main HWND.");

        return EnsureForegroundAsync(target, processId, attempt, token);
    }

    protected override Task RequestMainWindowCloseCoreAsync(ActionAttempt attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (WindowInfo is not { Host: "Win32", Frame: "Gubb-drawn" } info || WindowHandle == 0)
            throw new InvalidOperationException("Normal user close requires the exact observed Gubb-drawn Win32 main window.");
        nint targetWindow = TargetWindow(null, attempt);
        if ((long)targetWindow != info.Handle) throw new InvalidOperationException("The main HWND changed before its close request.");
        Update(attempt, step => step with
        {
            Phase = "post WM_CLOSE to the verified main HWND/PID",
            ExpectedWindowHandle = info.Handle,
            ExpectedProcessId = processId
        });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        Win32TestDesktop.RequestClose(targetWindow, processId);
        return Task.CompletedTask;
    }

    protected override Task RequestOwnedWindowCloseCoreAsync(TestingOwnedWindowScope scope,
        ActionAttempt attempt, CancellationToken token) => RequestOwnedWindowCloseAsync(scope, attempt, token);

    private async Task RequestOwnedWindowCloseAsync(TestingOwnedWindowScope scope,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation current = await ObserveAsync(new TestingRequest(), attempt, token,
            recordText: false, allowStale: true, allowBlocked: true).ConfigureAwait(false);
        if (current.Status != "ok")
            throw new InvalidOperationException($"The pinned owned window is {CleanNullable(current.Status)} before close. {CleanNullable(current.Detail)}");

        nint childWindow = TargetWindow(null, attempt);
        if (scope.Handle != (long)childWindow || scope.OwnerHandle != (long)WindowHandle)
            throw new InvalidOperationException("Owned-window close requires the exact pinned child and owner HWNDs.");
        Update(attempt, step => step with
        {
            Phase = "post WM_CLOSE to the verified owned child HWND/PID",
            ExpectedWindowHandle = (long)childWindow,
            ExpectedProcessId = processId
        });
        Win32TestDesktop.VerifyForeground(childWindow, processId, checked((nint)scope.OwnerHandle.Value));
        Win32TestDesktop.RequestClose(childWindow, processId);
    }

    protected override async Task<GubbTestWindowGeometry> ResizeRightEdgeCoreAsync(double targetContentWidth,
        ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "observe exact Gubb-drawn main window before resize" });
        TestingWindow window = await ObserveCompletedMainWindowAsync(attempt, token, token).ConfigureAwait(false);
        if (window.Host != "Win32" || window.Frame != "Gubb-drawn")
            throw new InvalidOperationException("Right-edge resize requires the exact ordinary Win32 Gubb-drawn main window.");
        GubbTestWindowGeometry initial = ToWindowGeometry(window);
        if (!double.IsFinite(targetContentWidth) || targetContentWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth), "The resize target must be a finite positive content width.");
        Update(attempt, step => step with
        {
            ExpectedWindowHandle = initial.Handle,
            ExpectedProcessId = initial.ProcessId,
            TargetWidth = targetContentWidth
        });
        if (Math.Abs(targetContentWidth - initial.ContentWidth) <= 1d / initial.Scale)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth), "The resize target must require at least one physical pixel of movement and no more than 160 logical units per step.");

        GubbTestWindowGeometry current = initial;
        while (Math.Abs(targetContentWidth - current.ContentWidth) > 1d / current.Scale)
        {
            token.ThrowIfCancellationRequested();
            double remaining = targetContentWidth - current.ContentWidth;
            double next = current.ContentWidth + Math.Clamp(remaining, -160d, 160d);
            current = await ResizeRightEdgeStepAsync(current, next, attempt, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with
        {
            Phase = "complete",
            Status = "resized",
            ObservedText = $"content {initial.ContentWidth:R}×{initial.ContentHeight:R} -> {current.ContentWidth:R}×{current.ContentHeight:R}; revision {initial.Revision}->{current.Revision}"
        });
        return current;
    }

    protected override async Task<GubbTestWindowGeometry> ResizeRightEdgeCoreAsync(double targetContentWidth,
        GubbTestOutlineResizeOutcome outcome, ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "observe exact Gubb-drawn main window before outline resize" });
        TestingObservation observation = await ObserveAsync(new TestingRequest(), attempt, token,
            recordText: false).ConfigureAwait(false);
        if (observation.Status != "ok" || observation.Window is not { } window ||
            window.Host != "Win32" || window.Frame != "Gubb-drawn")
            throw new InvalidOperationException("Outline resize requires the exact ordinary Win32 Gubb-drawn main window.");

        GubbTestWindowGeometry initial = ToWindowGeometry(window);
        nint targetWindow = TargetWindow(null, attempt);
        if (targetWindow == 0 || (long)targetWindow != initial.Handle ||
            WindowInfo is not { Host: "Win32", Frame: "Gubb-drawn" } info ||
            info.Handle != initial.Handle)
            throw new InvalidOperationException("Outline resize did not retain the exact observed main HWND and PID.");

        if (!double.IsFinite(targetContentWidth) || targetContentWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth), "The outline target must be a finite positive content width.");
        double logicalDelta = targetContentWidth - initial.ContentWidth;
        if (logicalDelta >= -1d / initial.Scale || Math.Abs(logicalDelta) > 160d)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth),
                "Outline resize supports one inward shrink greater than one physical pixel and no more than 160 logical units.");

        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        Win32TestDesktop.WindowGeometry nativeInitial = Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
        if (nativeInitial.ClientWidth != initial.PixelWidth || nativeInitial.ClientHeight != initial.PixelHeight ||
            nativeInitial.Dpi / 96d != initial.Scale || nativeInitial.Right <= nativeInitial.Left ||
            nativeInitial.Bottom <= nativeInitial.Top)
            throw new InvalidOperationException("The projected client extent does not match the exact HWND/PID geometry before outline resize.");

        int pixelDelta = checked((int)Math.Round(logicalDelta * initial.Scale));
        if (pixelDelta >= 0 || Math.Abs(pixelDelta) > 160 * initial.Scale + 1)
            throw new InvalidOperationException("The projected target does not describe one bounded inward native resize.");
        var edgePoint = new Win32TestDesktop.PixelPoint(nativeInitial.Right - 1,
            nativeInitial.Top + (nativeInitial.Bottom - nativeInitial.Top) / 2);
        var endpoint = new Win32TestDesktop.PixelPoint(checked(edgePoint.X + pixelDelta), edgePoint.Y);
        if (endpoint.X <= nativeInitial.Left)
            throw new InvalidOperationException("The inward outline endpoint is outside the exact window bounds.");

        Update(attempt, step => step with
        {
            ExpectedWindowHandle = initial.Handle,
            ExpectedProcessId = initial.ProcessId,
            TargetWidth = targetContentWidth,
            ScreenHitX = edgePoint.X,
            ScreenHitY = edgePoint.Y,
            Phase = "verify exact right-edge hit before outline resize"
        });

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null) != targetWindow)
                throw new InvalidOperationException("The main HWND changed before outline resize input.");
            Win32TestDesktop.MovePointer(targetWindow, processId, edgePoint);
            _ = Win32TestDesktop.VerifyRightResizeHit(targetWindow, processId, edgePoint);
        }

        bool downInserted = false;
        bool upInserted = false;
        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "begin exact captured outline resize" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The main HWND changed before outline resize down input.");
                Win32TestDesktop.VerifyForeground(targetWindow, processId);
                Win32TestDesktop.VerifyRightResizeHit(targetWindow, processId, edgePoint);
                Win32TestDesktop.SendLeftButtonDown(targetWindow, processId, edgePoint,
                    (attempted, inserted) =>
                    {
                        downInserted |= inserted > 0;
                        RecordInsertion(attempt, attempted, inserted);
                    });
            }

            Update(attempt, step => step with { Phase = "wait for exact outline capture without native sizing" });
            await WaitForWindowCaptureAsync(targetWindow, expected: true, token).ConfigureAwait(false);
            if (TargetWindow(null, attempt) != targetWindow)
                throw new InvalidOperationException("The main HWND changed during outline capture admission.");
            Win32TestDesktop.NativeSizingState capturedState = Win32TestDesktop.ReadNativeSizingState(targetWindow, processId);
            if (capturedState.Capture != targetWindow || capturedState.MoveSizeWindow != 0 || capturedState.MoveSizeActive)
                throw new InvalidOperationException("Outline resize did not retain exact pointer capture outside the native sizing loop.");

            Update(attempt, step => step with { Phase = "move within exact captured outline resize" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The main HWND changed before outline pointer movement.");
                Win32TestDesktop.MoveCapturedPointer(targetWindow, processId, endpoint, token);
            }
            if (Win32TestDesktop.ReadPointerPosition() != endpoint)
                throw new InvalidOperationException("The captured pointer did not reach the requested inward outline endpoint.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            Win32TestDesktop.VerifyWindowCapture(targetWindow);
            Win32TestDesktop.NativeSizingState movedState = Win32TestDesktop.ReadNativeSizingState(targetWindow, processId);
            if (movedState.Capture != targetWindow || movedState.MoveSizeWindow != 0 || movedState.MoveSizeActive ||
                Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != nativeInitial)
                throw new InvalidOperationException("The outline move changed native sizing state or client geometry before release.");

            if (outcome == GubbTestOutlineResizeOutcome.Cancel)
            {
                Update(attempt, step => step with { Phase = "cancel exact captured outline resize" });
                lock (InputGate)
                {
                    VerifyCanSendInput(token);
                    if (TargetWindow(null, attempt) != targetWindow)
                        throw new InvalidOperationException("The main HWND changed before outline resize cancellation.");
                    Win32TestDesktop.PressEscapeDuringCapturedLeftDrag(targetWindow, processId,
                        (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                }
                await WaitForWindowCaptureAsync(targetWindow, expected: false, token).ConfigureAwait(false);
                Update(attempt, step => step with { Phase = "release cancelled outline input at its original edge" });
                lock (InputGate)
                {
                    VerifyCanSendInput(token);
                    if (TargetWindow(null, attempt) != targetWindow)
                        throw new InvalidOperationException("The main HWND changed before cancelled outline release.");
                    Win32TestDesktop.MoveOwnedPointerForRelease(targetWindow, processId, edgePoint);
                    Win32TestDesktop.ReleaseOwnedLeftButton(targetWindow, processId, edgePoint,
                        (attempted, inserted) =>
                        {
                            upInserted |= inserted > 0;
                            RecordInsertion(attempt, attempted, inserted);
                        });
                }
            }
            else
            {
                Update(attempt, step => step with { Phase = "commit captured outline resize at its inward endpoint" });
                lock (InputGate)
                {
                    VerifyCanSendInput(token);
                    if (TargetWindow(null, attempt) != targetWindow)
                        throw new InvalidOperationException("The main HWND changed before outline resize commit.");
                    Win32TestDesktop.VerifyForeground(targetWindow, processId);
                    Win32TestDesktop.VerifyWindowCapture(targetWindow);
                    if (Win32TestDesktop.ReadPointerPosition() != endpoint)
                        throw new InvalidOperationException("The captured pointer left the verified outline endpoint before commit.");
                    Win32TestDesktop.SendLeftButtonUp((attempted, inserted) =>
                    {
                        upInserted |= inserted > 0;
                        RecordInsertion(attempt, attempted, inserted);
                    });
                }
            }

            Update(attempt, step => step with { Phase = "wait for outline capture retirement" });
            await WaitForNativeResizeReleaseAsync(targetWindow, sizingLoopObserved: false).ConfigureAwait(false);
            Win32TestDesktop.VerifyNoNativeCapture();
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (downInserted && !upInserted)
            {
                try
                {
                    Update(attempt, step => step with { Phase = "release outline input owned by this action" });
                    lock (InputGate)
                    {
                        if (TargetWindow(null, attempt) != targetWindow)
                            throw new InvalidOperationException("The main HWND changed before outline input cleanup.");
                        Win32TestDesktop.VerifyForeground(targetWindow, processId);
                        Win32TestDesktop.NativeSizingState state = Win32TestDesktop.ReadNativeSizingState(targetWindow, processId);
                        if (state.Capture == targetWindow)
                            Win32TestDesktop.SendLeftButtonUp((attempted, inserted) =>
                            {
                                upInserted |= inserted > 0;
                                RecordInsertion(attempt, attempted, inserted);
                            });
                        else if (state.Capture == 0)
                        {
                            Win32TestDesktop.MoveOwnedPointerForRelease(targetWindow, processId, edgePoint);
                            Win32TestDesktop.ReleaseOwnedLeftButton(targetWindow, processId, edgePoint,
                                (attempted, inserted) =>
                                {
                                    upInserted |= inserted > 0;
                                    RecordInsertion(attempt, attempted, inserted);
                                });
                        }
                        else
                            throw new InvalidOperationException("Another HWND owns pointer capture; outline cleanup will not send input.");
                    }
                    await WaitForNativeResizeReleaseAsync(targetWindow, sizingLoopObserved: false).ConfigureAwait(false);
                    Win32TestDesktop.VerifyNoNativeCapture();
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
                }
            }
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();

        Update(attempt, step => step with { Phase = "observe completed outline resize geometry" });
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation finalObservation = await ObserveAsync(new TestingRequest(), attempt, token,
                recordText: false).ConfigureAwait(false);
            if (finalObservation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (finalObservation.Status != "ok" || finalObservation.Window is not { } finalWindow)
                throw new InvalidOperationException($"The outline resize returned '{finalObservation.Status}' instead of completed geometry.");
            if (finalWindow.Id != initial.Id || finalWindow.Handle != initial.Handle ||
                finalWindow.Host != initial.Host || finalWindow.Renderer != initial.Renderer ||
                finalWindow.Frame != initial.Frame || finalWindow.Handle == 0 ||
                finalWindow.Scale != initial.Scale || finalWindow.ContentX != window.ContentX ||
                finalWindow.ContentY != window.ContentY || finalWindow.ContentHeight != initial.ContentHeight ||
                finalWindow.PixelHeight != initial.PixelHeight)
                throw new InvalidOperationException("The outline resize changed the main window identity, DPI, origin or height.");

            Win32TestDesktop.WindowGeometry nativeFinal = Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
            if (nativeFinal.Left != nativeInitial.Left || nativeFinal.Top != nativeInitial.Top ||
                nativeFinal.ClientHeight != nativeInitial.ClientHeight || nativeFinal.Dpi != nativeInitial.Dpi)
                throw new InvalidOperationException("The outline resize changed the native window origin, height or DPI.");
            if (outcome == GubbTestOutlineResizeOutcome.Commit)
            {
                int expectedPixelWidth = checked(nativeInitial.ClientWidth + pixelDelta);
                if (nativeFinal.ClientWidth == nativeInitial.ClientWidth ||
                    Math.Abs(nativeFinal.ClientWidth - expectedPixelWidth) > 1 ||
                    finalWindow.PixelWidth != nativeFinal.ClientWidth)
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
            }
            else if (nativeFinal != nativeInitial || finalWindow.PixelWidth != nativeInitial.ClientWidth)
            {
                throw new InvalidOperationException("Cancelling the outline resize did not retain the original native client geometry.");
            }

            GubbTestWindowGeometry final = ToWindowGeometry(finalWindow);
            if (outcome == GubbTestOutlineResizeOutcome.Commit)
            {
                if (nativeFinal.ClientWidth >= nativeInitial.ClientWidth ||
                    Math.Abs(final.ContentWidth - targetContentWidth) > 1d / initial.Scale)
                    throw new InvalidOperationException("The committed outline resize did not match the requested inward client width within one physical pixel.");
            }
            else if (nativeFinal != nativeInitial || final.ContentWidth != initial.ContentWidth ||
                final.PixelWidth != initial.PixelWidth || final.ContentHeight != initial.ContentHeight)
                throw new InvalidOperationException("Cancelling the outline resize did not retain the original native and projected geometry.");

            string status = outcome == GubbTestOutlineResizeOutcome.Commit
                ? "outline-resize-committed" : "outline-resize-cancelled";
            Update(attempt, step => step with
            {
                Phase = "complete",
                Status = status,
                ObservedText = $"{status}: client {initial.PixelWidth}×{initial.PixelHeight} -> {final.PixelWidth}×{final.PixelHeight}; content width {initial.ContentWidth:R} -> {final.ContentWidth:R}"
            });
            return final;
        }
    }

    private async Task<GubbTestWindowGeometry> ResizeRightEdgeStepAsync(GubbTestWindowGeometry initial,
        double targetContentWidth, ActionAttempt attempt, CancellationToken token)
    {
        if (!double.IsFinite(targetContentWidth) || targetContentWidth <= 0 ||
            Math.Abs(targetContentWidth - initial.ContentWidth) <= 1d / initial.Scale ||
            Math.Abs(targetContentWidth - initial.ContentWidth) > 160)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth), "Each native right-edge resize step must move at least one physical pixel and at most 160 logical units.");
        nint targetWindow = TargetWindow(null, attempt);
        Win32TestDesktop.WindowGeometry nativeInitial = Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
        if (nativeInitial.ClientWidth != initial.PixelWidth || nativeInitial.ClientHeight != initial.PixelHeight ||
            nativeInitial.Dpi / 96d != initial.Scale || nativeInitial.Right <= nativeInitial.Left ||
            nativeInitial.Bottom <= nativeInitial.Top)
            throw new InvalidOperationException("The projected client extent does not match the exact HWND/PID geometry before resize.");
        int pixelDelta = checked((int)Math.Round((targetContentWidth - initial.ContentWidth) * initial.Scale));
        if (pixelDelta == 0 || Math.Abs(pixelDelta) > 160 * initial.Scale + 1)
            throw new InvalidOperationException("The projected target does not describe one bounded native resize step.");
        var resizePoint = new Win32TestDesktop.PixelPoint(nativeInitial.Right - 1,
            nativeInitial.Top + (nativeInitial.Bottom - nativeInitial.Top) / 2);
        int targetX = checked(resizePoint.X + pixelDelta);
        var targetPoint = new Win32TestDesktop.PixelPoint(targetX, resizePoint.Y);
        Update(attempt, step => step with { Phase = "move to and verify exact right-edge resize hit" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The main HWND changed before resize input.");
            Win32TestDesktop.MovePointer(targetWindow, processId, resizePoint);
        }
        await RunNativeSizingDragAsync(targetWindow, resizePoint, targetPoint,
            verifyBeforeDown: () =>
            {
                Win32TestDesktop.VerifyRightResizeHit(targetWindow, processId, resizePoint);
            },
            verifyBeforeMove: null,
            verifyMovement: async () =>
            {
                long started = Stopwatch.GetTimestamp();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    Win32TestDesktop.WindowGeometry duringResize =
                        Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
                    if ((pixelDelta > 0 && duringResize.ClientWidth > nativeInitial.ClientWidth) ||
                        (pixelDelta < 0 && duringResize.ClientWidth < nativeInitial.ClientWidth)) break;
                    if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2))
                        throw new TimeoutException("The bounded native right-edge drag did not move the client width in the requested direction.");
                    await Task.Delay(10, token).ConfigureAwait(false);
                }
            }, attempt, token, allowCaptionCaptureStart: false).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "verify resize ended and native capture retired" });
        Win32TestDesktop.VerifyNoNativeCapture();
        long projectionStarted = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation finalObservation = await ObserveAsync(new TestingRequest(), attempt, token, recordText: false).ConfigureAwait(false);
            if (finalObservation.Status == "not-ready")
            {
                if (Stopwatch.GetElapsedTime(projectionStarted) >= TimeSpan.FromSeconds(2))
                    throw new TimeoutException("The Gubb host did not commit geometry matching the resized native client.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (finalObservation.Status != "ok" || finalObservation.Window is not { } finalWindow)
                throw new InvalidOperationException($"The resized window returned '{finalObservation.Status}' instead of a completed geometry observation.");
            if (finalWindow.Host != "Win32" || finalWindow.Frame != "Gubb-drawn" || finalWindow.Handle != initial.Handle ||
                finalWindow.Id != initial.Id || finalWindow.Handle == 0 || !double.IsFinite(finalWindow.Scale) ||
                finalWindow.Scale <= 0 || finalWindow.Scale != initial.Scale || !double.IsFinite(finalWindow.ContentWidth) ||
                !double.IsFinite(finalWindow.ContentHeight) || finalWindow.ContentWidth <= 0 ||
                finalWindow.ContentHeight <= 0 || finalWindow.PixelWidth <= 0 || finalWindow.PixelHeight <= 0 ||
                finalWindow.Revision < 0)
                throw new InvalidOperationException("The resized window changed HWND, PID, identity, host or frame while committing the requested step.");
            Win32TestDesktop.WindowGeometry nativeFinal = Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
            int expectedPixelWidth = checked(nativeInitial.ClientWidth + pixelDelta);
            if (nativeFinal.ClientWidth < 1 || Math.Abs(nativeFinal.ClientWidth - expectedPixelWidth) > 1 ||
                nativeFinal.Left != nativeInitial.Left || nativeFinal.Top != nativeInitial.Top ||
                nativeFinal.ClientHeight != nativeInitial.ClientHeight || nativeFinal.Dpi != nativeInitial.Dpi ||
                (pixelDelta > 0 && nativeFinal.ClientWidth <= nativeInitial.ClientWidth) ||
                (pixelDelta < 0 && nativeFinal.ClientWidth >= nativeInitial.ClientWidth))
                throw new InvalidOperationException("The native resize was clamped or changed the window's position, height or DPI.");
            if (finalWindow.PixelWidth != nativeFinal.ClientWidth || finalWindow.PixelHeight != nativeFinal.ClientHeight ||
                finalWindow.Revision <= initial.Revision)
            {
                if (Stopwatch.GetElapsedTime(projectionStarted) >= TimeSpan.FromSeconds(2))
                    throw new TimeoutException("The Gubb host did not publish geometry matching the completed native resize.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            GubbTestWindowGeometry final = ToWindowGeometry(finalWindow);
            if (final.ContentHeight != initial.ContentHeight || final.PixelHeight != initial.PixelHeight ||
                Math.Abs(final.ContentWidth - targetContentWidth) > 1d / initial.Scale)
                throw new InvalidOperationException("The projected resize did not retain height or match the requested logical width within one physical pixel.");
            return final;
        }
    }

    private async Task WaitForNativeResizeReleaseAsync(nint targetWindow, bool sizingLoopObserved,
        ActionAttempt? attempt = null)
    {
        long started = Stopwatch.GetTimestamp();
        long quiescentSince = 0;
        while (true)
        {
            if (TargetWindow(null, attempt) != targetWindow)
                throw new InvalidOperationException("The exact HWND changed while retiring native resize capture.");
            Win32TestDesktop.NativeSizingState state = Win32TestDesktop.ReadNativeSizingState(targetWindow, processId);
            if (state.MoveSizeWindow != 0 && state.MoveSizeWindow != targetWindow)
                throw new InvalidOperationException("A different HWND owns the native sizing loop during resize cleanup.");
            if (state.Capture != 0 && state.Capture != targetWindow)
                throw new InvalidOperationException("A different HWND owns pointer capture during resize cleanup.");
            if (state.MoveSizeWindow == 0 && !state.MoveSizeActive && state.Capture == 0)
            {
                if (sizingLoopObserved) return;
                // A failed or cancelled start may still have queued down/up messages to drain.
                if (quiescentSince == 0) quiescentSince = Stopwatch.GetTimestamp();
                else if (Stopwatch.GetElapsedTime(quiescentSince) >= TimeSpan.FromMilliseconds(100)) return;
            }
            else quiescentSince = 0;
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2))
                throw new TimeoutException("The bounded native sizing loop did not retire the exact resize capture after mouse-up.");
            await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal override async Task WaitForReadyAsync(CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest(), null, token).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { } window })
            {
                _initialWindow = window;
                return;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    internal async Task PlaceInPrimaryLeftThirdAsync(CancellationToken token)
    {
        TestingWindow initial = _initialWindow ??
            throw new InvalidOperationException("Initial placement requires the authenticated main-window observation.");
        _ = ToWindowGeometry(initial);
        nint target = checked((nint)initial.Handle);

        Win32TestDesktop.WindowGeometry nativeInitial = Win32TestDesktop.ReadWindowGeometry(target, processId);
        token.ThrowIfCancellationRequested();
        Win32TestDesktop.WindowGeometry expected = Win32TestDesktop.PlaceInPrimaryLeftThird(target, processId, nativeInitial);
        int outerWidth = nativeInitial.Right - nativeInitial.Left;
        int outerHeight = nativeInitial.Bottom - nativeInitial.Top;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            Win32TestDesktop.WindowGeometry native = Win32TestDesktop.ReadWindowGeometry(target, processId);
            if (native.Right - native.Left != outerWidth || native.Bottom - native.Top != outerHeight)
                throw new InvalidOperationException("The child window's physical outer size changed during initial placement.");
            if (native.Left != expected.Left || native.Top != expected.Top ||
                native.Right != expected.Right || native.Bottom != expected.Bottom)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            TestingObservation observation = await ObserveAsync(new TestingRequest(), null, token, recordText: false)
                .ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                if (observation.Window is not null || observation.Element is not null)
                    throw new InvalidDataException("A not-ready initial-placement observation included window or element data.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation.Status != "ok" || observation.Window is not { } current)
                throw new InvalidOperationException($"Initial placement returned '{CleanNullable(observation.Status)}'. {CleanNullable(observation.Detail)}");

            _ = ToWindowGeometry(current);

            native = Win32TestDesktop.ReadWindowGeometry(target, processId);
            if (native.Right - native.Left != outerWidth || native.Bottom - native.Top != outerHeight)
                throw new InvalidOperationException("The child window's physical outer size changed during initial placement.");
            if (native.Left == expected.Left && native.Top == expected.Top &&
                native.Right == expected.Right && native.Bottom == expected.Bottom) return;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override async Task OnInitialForegroundActivationFailedAsync(nint window, uint expectedProcessId,
        ActionAttempt attempt, CancellationToken token, nint ownerWindow)
    {
        if (!allowInitialCaptionClick || ownerWindow != 0) return;
        if (window != WindowHandle || expectedProcessId != processId)
            throw new InvalidOperationException("Initial caption activation requires the authenticated main HWND and PID.");
        if (Win32TestDesktop.IsForeground(window, processId)) return;

        TestingObservation observation;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (window != WindowHandle || expectedProcessId != processId)
                throw new InvalidOperationException("Initial caption activation requires the authenticated main HWND and PID.");
            if (Win32TestDesktop.IsForeground(window, processId)) return;

            Update(attempt, step => step with { Phase = "prepare title-bar activation after foreground request refused" });
            observation = await ObserveAsync(new TestingRequest(), attempt, token,
                allowUnsupported: true, recordText: false, allowBlocked: true).ConfigureAwait(false);
            if (!IsInitialLayoutWait(observation, attempt.AnchoredPopupRootIdentity))
                break;

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        if (observation.Status != "ok" || observation.Window is not { } current ||
            current.Id != _initialWindow?.Id || current.Handle != _initialWindow?.Handle || current.Host != "Win32" ||
            current.InputBlocked)
            throw new InvalidOperationException($"Initial caption activation returned '{CleanNullable(observation.Status)}' or no usable exact unblocked Win32 title bar. {CleanNullable(observation.Detail)}");
        _ = ToWindowGeometry(current);

        bool inserted;
        lock (InputGate)
        {
            token.ThrowIfCancellationRequested();
            if (Win32TestDesktop.IsForeground(window, processId)) return;
            inserted = Win32TestDesktop.TryClickCaptionToActivate(window, processId, current,
                () => VerifyCanSendInput(token),
                (attempted, accepted) => RecordInsertion(attempt, attempted, accepted));
        }
        if (!inserted) return;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (Win32TestDesktop.IsCaptionActivationComplete(window, processId)) return;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override Task ClickAsync(string? id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        GubbTestDataGridCellLocator? dataGridCell = null) =>
        ClickCoreAsync(id, dialogToken, dialogPart, dialogLabel, attempt, token, requireMenuHeader,
            expectedMenuRegistrationId, expectedMenuAttachment, dataGridCell, expectedPrompt: null);

    protected override Task ClickListBoxRowCoreAsync(GubbTestListBoxRowLocator locator,
        ActionAttempt attempt, CancellationToken token) =>
        ClickCoreAsync(locator.ListId, null, null, null, attempt, token, listBoxRow: locator);

    protected override Task ClickPromptActionCoreAsync(GubbTestPromptAction action, ActionAttempt attempt,
        CancellationToken token) =>
        ClickCoreAsync("gubb-dialog-prompt-action", null, "PromptAction", action.Label, attempt, token,
            expectedPrompt: action);

    protected override async Task MovePointerToCoreAsync(string id, TimeSpan duration, ActionAttempt attempt,
        CancellationToken token)
    {
        if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        _ = await PrepareClickAdmissionAsync(id, null, null, null, attempt, token,
            explicitMovementDuration: duration).ConfigureAwait(false);
    }

    private async Task ClickCoreAsync(string? id, string? dialogToken, string? dialogPart, string? dialogLabel,
        ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        GubbTestDataGridCellLocator? dataGridCell = null, GubbTestPromptAction? expectedPrompt = null,
        GubbTestListBoxRowLocator? listBoxRow = null)
    {
        ClickAdmission admission = await PrepareClickAdmissionAsync(id, dialogToken, dialogPart, dialogLabel,
            attempt, token, requireMenuHeader, expectedMenuRegistrationId, expectedMenuAttachment, dataGridCell,
            expectedPrompt: expectedPrompt, listBoxRow: listBoxRow, allowOwnedWindowHandoff: true).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "native click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            nint selectedWindow = TargetWindow(dialogToken, attempt);
            if (dialogPart == "PromptAction" && selectedWindow != admission.TargetWindow)
                throw new InvalidOperationException("The observed prompt action's native window changed before input.");
            if (Win32TestDesktop.GetClickPoint(admission.Window, processId, admission.Point.LogicalX,
                admission.Point.LogicalY, admission.OwnerWindow) != admission.Point)
                throw new InvalidOperationException("The native client window moved before the click.");
            if (dialogPart == "PromptAction")
            {
                Win32TestDesktop.VerifyForeground(admission.TargetWindow, processId);
                Win32TestDesktop.VerifyPointerAt(admission.TargetWindow, processId, admission.Point.Screen);
                if (expectedPrompt is null || expectedPrompt.ObservationElement.PromptActionId != expectedPrompt.ActionId)
                    throw new InvalidOperationException("The exact observed prompt action identity is incomplete; no click was sent.");
            }
            Win32TestDesktop.Click(admission.TargetWindow, processId, admission.Point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), admission.OwnerWindow);
        }
    }

    protected override async Task MiddleClickTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token)
    {
        TextEditorPointAdmission admission = await AdmitTextEditorPointAsync(id, x, y, editorRelative,
            attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "recheck TextEditor middle target before native input" });
        TestingObservation exact = await ObserveAsync(TextEditorDriverRequest(id,
            admission.Point.LogicalX, admission.Point.LogicalY), attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactTextEditorPoint(exact, admission);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != admission.TargetWindow ||
                Win32TestDesktop.GetClickPoint(admission.Window, processId,
                    admission.Point.LogicalX, admission.Point.LogicalY) != admission.Point)
                throw new InvalidOperationException("The selected TextEditor or its native hit point changed before middle-click insertion.");
            Win32TestDesktop.MiddleClick(admission.TargetWindow, processId, admission.Point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    protected override async Task DoubleClickTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token)
    {
        TextEditorPointAdmission admission = await AdmitTextEditorPointAsync(id, x, y, editorRelative,
            attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "recheck exact TextEditor point before double click" });
        TestingObservation exact = await ObserveAsync(TextEditorDriverRequest(id,
            admission.Point.LogicalX, admission.Point.LogicalY), attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactTextEditorPoint(exact, admission);
        Update(attempt, step => step with { Phase = "native TextEditor double click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != admission.TargetWindow || Win32TestDesktop.GetClickPoint(admission.Window,
                    processId, admission.Point.LogicalX, admission.Point.LogicalY) != admission.Point)
                throw new InvalidOperationException("The selected TextEditor or its native hit point changed before double-click input.");
            Win32TestDesktop.DoubleClick(admission.TargetWindow, processId, admission.Point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    protected override async Task DragTextEditorSelectionCoreAsync(string id, double startX, double startY,
        double endX, double endY, bool editorRelative, ActionAttempt attempt, CancellationToken token)
    {
        TextEditorPointAdmission admission = await AdmitTextEditorPointAsync(id, startX, startY, editorRelative,
            attempt, token).ConfigureAwait(false);
        if (!double.IsFinite(endX) || !double.IsFinite(endY)) throw new ArgumentOutOfRangeException(nameof(endX));
        double logicalEndX = editorRelative ? endX + admission.Scroll.ViewportLeft : endX;
        double logicalEndY = editorRelative ? endY + admission.Scroll.ViewportTop : endY;
        if (!TextEditorGeometryContains(admission.Scroll, logicalEndX, logicalEndY))
            throw new InvalidOperationException("The requested selection endpoint is outside the current TextEditor viewport.");
        Win32TestDesktop.ClickPoint end = Win32TestDesktop.GetClickPoint(admission.Window, processId, logicalEndX, logicalEndY);
        if (!TextEditorGeometryContains(admission.Scroll, end.LogicalX, end.LogicalY))
            throw new InvalidOperationException("The physical selection endpoint falls outside the TextEditor viewport.");

        Update(attempt, step => step with { Phase = "recheck exact TextEditor selection start" });
        TestingObservation exactStart = await ObserveAsync(TextEditorDriverRequest(id,
            admission.Point.LogicalX, admission.Point.LogicalY), attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactTextEditorPoint(exactStart, admission);
        Update(attempt, step => step with { Phase = "begin native TextEditor selection drag" });
        bool buttonDown = false;
        Exception? failure = null;
        try
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                Win32TestDesktop.VerifyNoNativeCapture();
                if (TargetWindow(null, attempt) != admission.TargetWindow || Win32TestDesktop.GetClickPoint(admission.Window,
                        processId, admission.Point.LogicalX, admission.Point.LogicalY) != admission.Point)
                    throw new InvalidOperationException("The selected TextEditor or its native selection start changed before pointer input.");
                Win32TestDesktop.SendLeftButtonDown(admission.TargetWindow, processId, admission.Point.Screen,
                    (attempted, inserted) =>
                    {
                        buttonDown = inserted == 1;
                        RecordInsertion(attempt, attempted, inserted);
                    });
            }
            await WaitForWindowCaptureAsync(admission.TargetWindow, expected: true, token).ConfigureAwait(false);
            TestingObservation capturedState = await ObserveAsync(TextEditorDriverRequest(id),
                attempt, token, recordText: false).ConfigureAwait(false);
            TestingTextEditorScrollState capturedScroll = RequireTextEditorGestureState(capturedState, admission, null);
            long gestureGeneration = capturedScroll.SelectionGestureGeneration!.Value;
            TestingTextEditorSelectionContinuation continuation = new(capturedScroll.ElementIdentity, gestureGeneration,
                capturedScroll.ElementAttachment, capturedScroll.ContentRevision, capturedScroll.LayoutRevision);
            TestingObservation captured = await ObserveAsync(TextEditorDriverRequest(id,
                admission.Point.LogicalX, admission.Point.LogicalY, selectionContinuation: continuation),
                attempt, token, recordText: false).ConfigureAwait(false);
            RequireTextEditorPointDuringGesture(captured, admission, continuation, admission.Point);
            if (captured.Window?.ContentPointerMoveMessageSerial is not long moveSerialBefore)
                throw new InvalidOperationException("The Win32 host omitted its pointer-move serial while the TextEditor selection capture was active.");

            TestingObservation endpoint = await ObserveAsync(TextEditorDriverRequest(id,
                end.LogicalX, end.LogicalY, selectionContinuation: continuation),
                attempt, token, recordText: false).ConfigureAwait(false);
            RequireTextEditorPointDuringGesture(endpoint, admission, continuation, end);
            Update(attempt, step => step with { Phase = "drag captured TextEditor selection pointer" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != admission.TargetWindow)
                    throw new InvalidOperationException("The selected native window changed before the TextEditor selection move.");
                Win32TestDesktop.ClickPoint currentEnd = Win32TestDesktop.GetClickPoint(admission.Window, processId,
                    logicalEndX, logicalEndY);
                if (currentEnd != end)
                    throw new InvalidOperationException("The physical TextEditor selection endpoint changed before the captured pointer move.");
                Win32TestDesktop.MoveCapturedPointer(admission.TargetWindow, processId, currentEnd.Screen, token);
            }
            TestingTextEditorScrollState movedScroll = await WaitForTextEditorSelectionMoveAsync(id, admission,
                gestureGeneration, end, moveSerialBefore, attempt, token).ConfigureAwait(false);
            continuation = new(movedScroll.ElementIdentity, gestureGeneration, movedScroll.ElementAttachment,
                movedScroll.ContentRevision, movedScroll.LayoutRevision);
            TestingObservation exactEnd = await ObserveAsync(TextEditorDriverRequest(id,
                end.LogicalX, end.LogicalY, selectionContinuation: continuation), attempt, token, recordText: false).ConfigureAwait(false);
            RequireTextEditorPointDuringGesture(exactEnd, admission, continuation, end);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (buttonDown)
            {
                try
                {
                    lock (InputGate)
                        Win32TestDesktop.SendLeftButtonUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                    await WaitForWindowCaptureAsync(admission.TargetWindow, expected: false, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            }
        }
        if (failure is not null) throw failure;
    }

    private static async Task WaitForWindowCaptureAsync(nint window, bool expected, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        while (expected ? !Win32TestDesktop.HasWindowCapture(window) : Win32TestDesktop.HasNativeCapture())
        {
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(start) >= timeout)
                throw new TimeoutException(expected ? "The TextEditor did not acquire native capture for selection." :
                    "The TextEditor retained native capture after selection input ended.");
            await Task.Delay(10, token).ConfigureAwait(false);
        }
    }

    protected override async Task PressComboBoxPopupKeyCoreAsync(string id, long ownerIdentity, long ownerAttachment, long popupGeneration,
        GubbTestKey key, GubbTestDataGridCellLocator? gridCell, ActionAttempt attempt, CancellationToken token)
    {
        ushort virtualKey = key switch
        {
            GubbTestKey.Down => 0x28,
            GubbTestKey.Escape => 0x1B,
            _ => throw new ArgumentOutOfRangeException(nameof(key), "The private ComboBox route supports Down and Escape only.")
        };
        nint targetWindow = TargetWindow(null, attempt);
        TestingComboBoxPopupKeyTarget keyTarget = new(ownerIdentity, ownerAttachment, popupGeneration, key.ToString());
        TestingObservation candidate = await ObserveComboBoxPopupAsync(id, keyTarget, null, null, gridCell, attempt, token).ConfigureAwait(false);
        if (candidate is { Status: "blocked" or "closed" })
            throw new InvalidOperationException($"The current ComboBox popup refused native key input: {candidate.Status}. {PopupRefusalDetail(candidate)}");
        if (!IsAdmittedComboBoxPopup(candidate))
            throw new InvalidOperationException($"The current ComboBox popup refused native key input: {PopupRefusalDetail(candidate)}");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        TestingObservation exact = await ObserveComboBoxPopupAsync(id, keyTarget, null, null, gridCell, attempt, token).ConfigureAwait(false);
        if (exact is { Status: "blocked" or "closed" })
            throw new InvalidOperationException($"The current ComboBox popup refused native key input: {exact.Status}. {PopupRefusalDetail(exact)}");
        if (!IsAdmittedComboBoxPopup(exact))
            throw new InvalidOperationException($"The current ComboBox popup refused native key input: {PopupRefusalDetail(exact)}");
        if (!SameGeometry(candidate.Window!, exact.Window!))
            throw new InvalidOperationException("The ComboBox popup changed before native key input.");
        Update(attempt, step => step with { Phase = "native ComboBox popup key press" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(null, attempt);
            Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
            Win32TestDesktop.Press(targetWindow, processId, virtualKey,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    protected override async Task OpenDataGridChoicePopupCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingRequest request = new(id)
        {
            DataGridProtocol = TestingProtocol.DataGridProtocolName,
            DataGridActionTarget = new TestingDataGridActionTarget(cell.GridIdentity, cell.GridAttachment,
                cell.RowGeneration, cell.RowIdentity, cell.Column, cell.Header)
        };
        bool IsCurrent(TestingObservation observation) => observation is
            { Window: { Host: "Win32", KeyboardFocused: true, InputBlocked: false } } &&
            IsCurrentDataGridChoiceEditor(observation, cell);

        TestingObservation candidate = await ObserveAsync(request, attempt, token, recordText: false,
            allowStale: true).ConfigureAwait(false);
        if (!IsCurrent(candidate))
            throw new InvalidOperationException($"The exact selected DataGrid choice editor is not ready for Space: {candidate.Status}. {candidate.Detail}");
        nint targetWindow = TargetWindow(null, attempt);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        TestingObservation exact = await ObserveAsync(request, attempt, token, recordText: false,
            allowStale: true).ConfigureAwait(false);
        if (!IsCurrent(exact) || !SameGeometry(candidate.Window!, exact.Window!))
            throw new InvalidOperationException("The exact selected DataGrid choice editor changed before popup opening.");

        Update(attempt, step => step with { Phase = "native DataGrid choice popup Space" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(null, attempt);
            Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
            Win32TestDesktop.Press(targetWindow, processId, 0x20,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        TestingObservation opened = await ObserveComboBoxPopupAsync(id, null, null, null, cell, attempt, token)
            .ConfigureAwait(false);
        if (!IsCurrentDataGridChoicePopup(opened, cell, requireKeyAdmission: false))
            throw new InvalidOperationException($"Space did not open a current popup for the selected DataGrid choice editor: {opened.Status}. {opened.Detail}");
    }

    protected override async Task ClickComboBoxDisclosureCoreAsync(string id, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation candidate = await ObserveComboBoxDisclosureAsync(id, null, null, null, attempt, token).ConfigureAwait(false);
        if (candidate is not { Status: "ok", Window: { } initialWindow, ComboBoxDisclosure: { } initialDisclosure })
            throw new InvalidOperationException("The ComboBox disclosure has no current Win32 hit admission.");
        nint targetWindow = TargetWindow(null, attempt);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);

        TestingObservation fresh = await ObserveComboBoxDisclosureAsync(id, null, null, null, attempt, token).ConfigureAwait(false);
        if (fresh is not { Status: "ok", Window: { } freshWindow, ComboBoxDisclosure: { } freshDisclosure } ||
            !SameGeometry(initialWindow, freshWindow) || !SameDisclosure(initialDisclosure, freshDisclosure))
            throw new InvalidOperationException("The ComboBox disclosure changed while foreground was being established.");
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(freshWindow, processId,
            freshDisclosure.HitX, freshDisclosure.HitY);
        Update(attempt, step => step with { Phase = "map and move to ComboBox disclosure button" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(null, attempt);
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }

        TestingComboBoxDisclosureTarget target = ToDisclosureTarget(freshDisclosure, point.LogicalX, point.LogicalY);
        double? previousPointerX = freshWindow.PointerX;
        double? previousPointerY = freshWindow.PointerY;
        Update(attempt, step => step with { Phase = "recheck exact ComboBox disclosure before native click" });
        TestingObservation exact = await ObserveComboBoxDisclosureAsync(id, target, point.LogicalX, point.LogicalY,
            attempt, token).ConfigureAwait(false);
        bool sameGeometry = false;
        bool sameDisclosure = false;
        bool exactPointReturned = false;
        bool hostPointerAcknowledged = false;
        TestingWindow exactWindow = null!;
        int pointerObservationCount = 0;
        while (true)
        {
            if (Win32TestDesktop.GetClickPoint(freshWindow, processId, freshDisclosure.HitX,
                    freshDisclosure.HitY) != point)
                throw new InvalidOperationException("Native ComboBox disclosure projection changed after pointer movement.");
            Win32TestDesktop.VerifyPointerAt(targetWindow, processId, point.Screen);

            if (exact.ComboBoxDisclosureProtocol != TestingProtocol.ComboBoxPopupV1)
                throw new NotSupportedException("The application host did not confirm the private ComboBox disclosure protocol.");
            if (exact is not { Status: "ok", Window: { } currentWindow, ComboBoxDisclosure: { } currentDisclosure })
                throw new InvalidOperationException($"The exact ComboBox disclosure route changed before native click insertion (status={CleanNullable(exact.Status) ?? "unavailable"}). {CleanNullable(exact.ComboBoxDisclosure?.Action?.Detail ?? exact.Detail)}");

            sameGeometry = currentWindow.Id == freshWindow.Id && currentWindow.Handle == targetWindow.ToInt64() &&
                currentWindow.Host == "Win32" && currentWindow.Host == freshWindow.Host && !currentWindow.InputBlocked &&
                SameGeometry(freshWindow, currentWindow) && SameNativeFrame(freshWindow, currentWindow);
            sameDisclosure = SameDisclosureGeometry(freshDisclosure, currentDisclosure);
            exactPointReturned = currentDisclosure.HitX == point.LogicalX && currentDisclosure.HitY == point.LogicalY;
            hostPointerAcknowledged = currentWindow.PointerX == point.LogicalX && currentWindow.PointerY == point.LogicalY;
            if (!sameGeometry || !sameDisclosure || !exactPointReturned)
                throw new InvalidOperationException("The exact ComboBox disclosure, owner, arrow, window or hit geometry changed before native click insertion.");

            exactWindow = currentWindow;
            pointerObservationCount++;
            string? refusal = currentDisclosure.Action?.Detail ?? exact.Detail;
            Update(attempt, step => step with
            {
                Status = CleanNullable(exact.Status),
                Error = hostPointerAcknowledged ? null : CleanNullable(refusal),
                ObservedText = CleanNullable($"pointerObservations={pointerObservationCount}; geometrySame={sameGeometry}; disclosureSame={sameDisclosure}; " +
                    $"exactPointReturned={exactPointReturned}; hostPointerAcknowledged={hostPointerAcknowledged}; " +
                    $"admitted={currentDisclosure.Action?.Admitted}; owner={currentDisclosure.OwnerIdentity}/" +
                    $"{currentDisclosure.OwnerAttachment}; arrow={currentDisclosure.ArrowAttachment}; " +
                    $"hit={currentDisclosure.HitX:R},{currentDisclosure.HitY:R}; " +
                    $"pointer={currentWindow.PointerX?.ToString("R") ?? "unknown"},{currentWindow.PointerY?.ToString("R") ?? "unknown"}; " +
                    $"detail={CleanNullable(refusal) ?? "none"}"),
                TargetLeft = currentDisclosure.Left,
                TargetTop = currentDisclosure.Top,
                TargetWidth = currentDisclosure.Width,
                TargetHeight = currentDisclosure.Height,
                TargetClipLeft = currentDisclosure.ClipLeft,
                TargetClipTop = currentDisclosure.ClipTop,
                TargetClipWidth = currentDisclosure.ClipWidth,
                TargetClipHeight = currentDisclosure.ClipHeight,
                LogicalHitX = point.LogicalX,
                LogicalHitY = point.LogicalY,
                ScreenHitX = point.Screen.X,
                ScreenHitY = point.Screen.Y
            });

            if (hostPointerAcknowledged)
            {
                if (currentDisclosure.Action is not { Admitted: true })
                    throw new InvalidOperationException(currentDisclosure.Action?.Detail ??
                        "The host acknowledged the ComboBox disclosure pointer but refused its exact admission.");
                break;
            }

            if (currentWindow.PointerX != previousPointerX || currentWindow.PointerY != previousPointerY ||
                currentDisclosure.Action is not { Admitted: false })
                throw new InvalidOperationException(currentDisclosure.Action?.Detail ??
                    "The host pointer or ComboBox disclosure admission changed before acknowledging the projected point.");

            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
            exact = await ObserveComboBoxDisclosureAsync(id, target, point.LogicalX, point.LogicalY,
                attempt, token).ConfigureAwait(false);
        }

        Update(attempt, step => step with { Phase = "native ComboBox disclosure click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow)
                throw new InvalidOperationException("The selected Win32 window changed before the ComboBox disclosure click.");
            Win32TestDesktop.VerifyPointerAt(targetWindow, processId, point.Screen);
            if (Win32TestDesktop.GetClickPoint(exactWindow, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The native client window moved before the ComboBox disclosure click.");
            Win32TestDesktop.Click(targetWindow, processId, point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    protected override async Task ClickCalendarDateCoreAsync(GubbTestCalendarDateLocator locator,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation candidate = await ObserveCalendarDateAsync(locator, null, null, attempt, token).ConfigureAwait(false);
        if (candidate is not { Status: "ok", Window: { } initialWindow,
            CalendarDateAdmission: { Admitted: true, Geometry: { } geometry } })
            throw new InvalidOperationException("The exact Calendar date has no current Win32 hit admission.");
        if (initialWindow.InputBlocked && locator.PopupGeneration is null)
            throw new InvalidOperationException("The ordinary Calendar window is blocked from native input.");
        nint targetWindow = TargetWindow(null, attempt);
        if (initialWindow.Host != "Win32" || initialWindow.Handle != targetWindow.ToInt64())
            throw new InvalidOperationException("The Calendar date owner or Win32 viewport changed before input.");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        TestingObservation fresh = await ObserveCalendarDateAsync(locator, null, null, attempt, token).ConfigureAwait(false);
        if (fresh is not { Status: "ok", Window: { } freshWindow,
            CalendarDateAdmission: { Admitted: true, Geometry: { } freshGeometry } } ||
            freshWindow.InputBlocked && locator.PopupGeneration is null ||
            !SameGeometry(initialWindow, freshWindow) || geometry != freshGeometry)
            throw new InvalidOperationException("The exact Calendar date changed while foreground was being established.");
        double? previousPointerX = locator.PopupGeneration is null
            ? freshWindow.PointerX : fresh.CalendarDateAdmission?.PointerX;
        double? previousPointerY = locator.PopupGeneration is null
            ? freshWindow.PointerY : fresh.CalendarDateAdmission?.PointerY;

        double visibleLeft = Math.Max(geometry.Left, geometry.ClipLeft);
        double visibleTop = Math.Max(geometry.Top, geometry.ClipTop);
        double visibleRight = Math.Min(geometry.Left + geometry.Width, geometry.ClipLeft + geometry.ClipWidth);
        double visibleBottom = Math.Min(geometry.Top + geometry.Height, geometry.ClipTop + geometry.ClipHeight);
        if (visibleRight <= visibleLeft || visibleBottom <= visibleTop)
            throw new InvalidOperationException("The exact Calendar date has no committed visible hit area.");
        double x = (visibleLeft + visibleRight) / 2;
        double y = (visibleTop + visibleBottom) / 2;
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(freshWindow, processId, x, y);
        Update(attempt, step => step with { Phase = "move to exact Calendar date" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The selected Win32 window changed before Calendar input.");
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }

        Update(attempt, step => step with { Phase = "recheck exact Calendar date hit" });
        TestingObservation exact;
        TestingWindow current;
        while (true)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow)
                throw new InvalidOperationException("The selected Win32 window changed before Calendar hit acknowledgement.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            Win32TestDesktop.VerifyPointerAt(targetWindow, processId, point.Screen);
            exact = await ObserveCalendarDateAsync(locator, point.LogicalX, point.LogicalY, attempt, token)
                .ConfigureAwait(false);
            if (exact is not { Status: "ok", Window: { } observed,
                CalendarDateAdmission: { Admitted: true, Hit: true, Geometry: { } currentGeometry } admission } ||
                observed.InputBlocked && locator.PopupGeneration is null ||
                observed.Handle != targetWindow.ToInt64() || observed.Host != "Win32" ||
                !SameGeometry(freshWindow, observed) || currentGeometry != geometry)
                throw new InvalidOperationException($"The exact Calendar date hit changed before native click insertion (status={CleanNullable(exact.Status) ?? "unavailable"}). {CleanNullable(exact.CalendarDateAdmission?.Refusal ?? exact.Detail)}");

            current = observed;
            if (admission.PointerX == point.LogicalX && admission.PointerY == point.LogicalY)
                break;
            if (admission.PointerX != previousPointerX || admission.PointerY != previousPointerY)
                throw new InvalidOperationException($"Calendar pointer acknowledgement changed unexpectedly: old={previousPointerX?.ToString("R") ?? "unknown"},{previousPointerY?.ToString("R") ?? "unknown"}; requested={point.LogicalX:R},{point.LogicalY:R}; observed={admission.PointerX?.ToString("R") ?? "unknown"},{admission.PointerY?.ToString("R") ?? "unknown"}.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The selected Win32 window changed before Calendar click.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            Win32TestDesktop.VerifyPointerAt(targetWindow, processId, point.Screen);
            if (Win32TestDesktop.GetClickPoint(current, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The Calendar date viewport moved after exact hit admission.");
            Win32TestDesktop.Click(targetWindow, processId, point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    private async Task<TestingObservation> ObserveCalendarDateAsync(GubbTestCalendarDateLocator locator,
        double? x, double? y, ActionAttempt attempt, CancellationToken token) =>
        await ObserveAsync(new TestingRequest(locator.CalendarId, x, y)
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
            CalendarDateTarget = locator.Target
        }, attempt, token, allowUnsupported: true, allowBlocked: true, allowClosed: true, recordText: false)
        .ConfigureAwait(false);

    protected override async Task PressCalendarDatePopupKeyCoreAsync(GubbTestCalendarDateLocator locator,
        GubbTestKey key, ActionAttempt attempt, CancellationToken token)
    {
        ushort virtualKey = key switch
        {
            GubbTestKey.Down => 0x28,
            GubbTestKey.Escape => 0x1B,
            _ => throw new ArgumentOutOfRangeException(nameof(key), "The DatePicker popup route supports Down and Escape only.")
        };
        if (locator.PopupGeneration is not > 0)
            throw new InvalidOperationException("DatePicker popup key input requires an exact live popup locator.");
        TestingObservation candidate = await ObserveCalendarDateKeyAsync(locator, key, attempt, token).ConfigureAwait(false);
        if (candidate is not { Status: "ok", Window: { } initialWindow, CalendarDateAdmission: { Admitted: true } })
            throw new InvalidOperationException($"The exact DatePicker popup refused native key input: {CleanNullable(candidate.CalendarDateAdmission?.Refusal ?? candidate.Detail)}");
        nint targetWindow = TargetWindow(null, attempt);
        if (initialWindow.Host != "Win32" || initialWindow.Handle != targetWindow.ToInt64())
            throw new InvalidOperationException("The DatePicker popup owner or Win32 window changed before key input.");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        TestingObservation exact = await ObserveCalendarDateKeyAsync(locator, key, attempt, token).ConfigureAwait(false);
        if (exact is not { Status: "ok", Window: { } currentWindow, CalendarDateAdmission: { Admitted: true } } ||
            currentWindow.Handle != targetWindow.ToInt64() || currentWindow.Host != "Win32" ||
            !SameGeometry(initialWindow, currentWindow))
            throw new InvalidOperationException($"The exact DatePicker popup changed before native key input: {CleanNullable(exact.CalendarDateAdmission?.Refusal ?? exact.Detail)}");
        Update(attempt, step => step with { Phase = $"native DatePicker popup {key}" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The selected Win32 window changed before DatePicker key input.");
            Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
            Win32TestDesktop.Press(targetWindow, processId, virtualKey,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    private async Task<TestingObservation> ObserveCalendarDateKeyAsync(GubbTestCalendarDateLocator locator,
        GubbTestKey key, ActionAttempt attempt, CancellationToken token) =>
        await ObserveAsync(new TestingRequest(locator.CalendarId)
        {
            CalendarDateProtocol = TestingProtocol.CalendarDateProtocolName,
            CalendarDateTarget = locator.Target,
            CalendarDateKeyTarget = new TestingCalendarDateKeyTarget(locator.Target, key.ToString())
        }, attempt, token, allowUnsupported: true, allowBlocked: true, allowClosed: true, recordText: false)
        .ConfigureAwait(false);

    protected override async Task<GubbTestComboBoxPopupActionResult> ClickComboBoxPopupRowCoreAsync(
        GubbTestComboBoxPopupRow row, ActionAttempt attempt, CancellationToken token)
    {
        TestingComboBoxPopupActionTarget preflightTarget = ToProtocolTarget(row, row.X, row.Y);
        TestingObservation candidate = await ObserveComboBoxPopupAsync(row.Id, null, null, preflightTarget, null, attempt, token)
            .ConfigureAwait(false);
        if (candidate is not { Status: "ok", Window: { } candidateWindow, ComboBoxPopup.Action: { Admitted: true } })
            return RefusedPopupAction(candidate, row.PopupGeneration);

        nint targetWindow = TargetWindow(null, attempt);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        TestingObservation refreshed = await ObserveComboBoxPopupAsync(row.Id, null, null, preflightTarget, null, attempt, token)
            .ConfigureAwait(false);
        if (refreshed is not { Status: "ok", Window: { } refreshedWindow, ComboBoxPopup.Action: { Admitted: true } })
            return RefusedPopupAction(refreshed, row.PopupGeneration);
        if (!SameGeometry(candidateWindow, refreshedWindow))
            return new(false, "refused-geometry-changed", refreshed.ComboBoxPopup?.PopupGeneration,
                "Window geometry changed between popup candidate and refresh.");
        candidate = refreshed;
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(candidate.Window, processId, row.X, row.Y);
        Update(attempt, step => step with { Phase = "map and move to exact ComboBox popup row" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(null, attempt);
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }

        TestingComboBoxPopupActionTarget actionTarget = ToProtocolTarget(row, point.LogicalX, point.LogicalY);
        Update(attempt, step => step with { Phase = "recheck exact clipped popup row before native click" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation exact = await ObserveComboBoxPopupAsync(row.Id, null, null, actionTarget, null, attempt, token)
            .ConfigureAwait(false);
        if (exact is not { Status: "ok", Window: { } current, ComboBoxPopup.Action: { Admitted: true } })
            return RefusedPopupAction(exact, row.PopupGeneration);
        if (!SameGeometry(candidate.Window, current))
            return new(false, "refused-geometry-changed", exact.ComboBoxPopup?.PopupGeneration,
                "Window geometry changed between popup refresh and exact row admission.");

        Update(attempt, step => step with { Phase = "native ComboBox popup row click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(null, attempt);
            Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
            if (Win32TestDesktop.GetClickPoint(current, processId, point.LogicalX, point.LogicalY) != point)
                return new(false, "refused-geometry-changed", exact.ComboBoxPopup?.PopupGeneration,
                    "Native client geometry changed after exact row admission.");
            Win32TestDesktop.Click(targetWindow, processId, point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        return new(true, "clicked");
    }

    private async Task<TestingObservation> ObserveComboBoxPopupAsync(string id,
        TestingComboBoxPopupKeyTarget? key, string? label, TestingComboBoxPopupActionTarget? action,
        GubbTestDataGridCellLocator? gridCell, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation;
        do
        {
            observation = await ObserveAsync(new TestingRequest(id)
            {
                ComboBoxPopupProtocol = TestingProtocol.ComboBoxPopupV1,
                ComboBoxPopupKeyTarget = key,
                ComboBoxPopupLabel = label,
                ComboBoxPopupActionTarget = action,
                DataGridProtocol = gridCell is null ? null : TestingProtocol.DataGridProtocolName,
                DataGridActionTarget = gridCell is null ? null : new TestingDataGridActionTarget(gridCell.GridIdentity,
                    gridCell.GridAttachment, gridCell.RowGeneration, gridCell.RowIdentity, gridCell.Column, gridCell.Header),
                X = action?.X,
                Y = action?.Y
            }, attempt, token, allowUnsupported: true, recordText: false,
                allowBlocked: true, allowClosed: true).ConfigureAwait(false);
            if (observation.Status != "not-ready") break;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        } while (true);
        if (observation.ComboBoxPopupProtocol != TestingProtocol.ComboBoxPopupV1)
            throw new NotSupportedException("The application host did not confirm the private ComboBox popup protocol.");
        return observation;
    }

    private static GubbTestComboBoxPopupActionResult RefusedPopupAction(TestingObservation observation, long requestedGeneration)
    {
        long? observedGeneration = observation.ComboBoxPopup?.PopupGeneration;
        if (observation.ComboBoxPopup?.Action?.Detail == "popup-generation-mismatch" ||
            observedGeneration is > 0 && observedGeneration != requestedGeneration)
            return new(false, "refused-stale-generation", observedGeneration, PopupRefusalDetail(observation));
        string status = observation.Status switch
        {
            "closed" => "refused-closed",
            "blocked" => "refused-blocked",
            "ok" => observation.ComboBoxPopup?.Action?.Detail switch
            {
                "owner-identity-mismatch" => "refused-owner-changed",
                "popup-row-geometry-mismatch" => "refused-geometry-changed",
                "popup-row-hit-mismatch" => "refused-hit-changed",
                "popup-closed-or-transitioning" or "popup-closed-or-replaced" => "refused-closed",
                "popup-admission-blocked" => "refused-blocked",
                _ => throw new InvalidOperationException($"The ComboBox host refused a row with an unfamiliar admission reason: {observation.ComboBoxPopup?.Action?.Detail ?? "none"}.")
            },
            _ => throw new InvalidOperationException($"The ComboBox host returned an unfamiliar row refusal: {observation.Status}. {observation.Detail}")
        };
        return new(false, status, observedGeneration, PopupRefusalDetail(observation));
    }

    private static string? PopupRefusalDetail(TestingObservation observation) =>
        observation.Detail ?? observation.ComboBoxPopup?.Action?.Detail;

    private async Task<TestingObservation> ObserveComboBoxDisclosureAsync(string id,
        TestingComboBoxDisclosureTarget? target, double? x, double? y, ActionAttempt attempt, CancellationToken token) =>
        await ObserveAsync(new TestingRequest(id, x, y)
        {
            ComboBoxDisclosureProtocol = TestingProtocol.ComboBoxPopupV1,
            ComboBoxDisclosureTarget = target
        }, attempt, token, allowUnsupported: true, recordText: false).ConfigureAwait(false);

    private static bool IsAdmittedComboBoxPopup(TestingObservation observation) =>
        observation is { Status: "ok", ComboBoxPopup.Action.Admitted: true, Window: not null };

    private static TestingComboBoxPopupActionTarget ToProtocolTarget(GubbTestComboBoxPopupRow row, double x, double y) =>
        new(row.OwnerIdentity, row.OwnerAttachment, row.PopupGeneration, row.Index, row.Label, row.RowAttachment,
            row.Left, row.Top, row.Width, row.Height, row.ClipLeft, row.ClipTop,
            row.ClipWidth, row.ClipHeight, row.AncestorClipLeft, row.AncestorClipTop,
            row.AncestorClipWidth, row.AncestorClipHeight, x, y);

    private static bool SameDisclosureGeometry(TestingComboBoxDisclosureState first, TestingComboBoxDisclosureState second) =>
        first.OwnerIdentity == second.OwnerIdentity && first.OwnerAttachment == second.OwnerAttachment && first.ArrowAttachment == second.ArrowAttachment &&
        first.Left == second.Left && first.Top == second.Top && first.Width == second.Width && first.Height == second.Height &&
        first.ClipLeft == second.ClipLeft && first.ClipTop == second.ClipTop &&
        first.ClipWidth == second.ClipWidth && first.ClipHeight == second.ClipHeight &&
        first.AncestorClipLeft == second.AncestorClipLeft && first.AncestorClipTop == second.AncestorClipTop &&
        first.AncestorClipWidth == second.AncestorClipWidth && first.AncestorClipHeight == second.AncestorClipHeight;

    private static bool SameDisclosure(TestingComboBoxDisclosureState first, TestingComboBoxDisclosureState second) =>
        SameDisclosureGeometry(first, second) && first.HitX == second.HitX && first.HitY == second.HitY;

    private static TestingComboBoxDisclosureTarget ToDisclosureTarget(TestingComboBoxDisclosureState state,
        double x, double y) => new(state.OwnerIdentity, state.OwnerAttachment, state.ArrowAttachment,
        state.Left, state.Top, state.Width, state.Height, state.ClipLeft, state.ClipTop,
        state.ClipWidth, state.ClipHeight, state.AncestorClipLeft, state.AncestorClipTop,
        state.AncestorClipWidth, state.AncestorClipHeight, x, y);

    protected override async Task MovePointerWithinTextEditorCoreAsync(string id, double x, double y, bool editorRelative,
        ActionAttempt attempt, CancellationToken token)
    {
        _ = await AdmitTextEditorPointAsync(id, x, y, editorRelative, attempt, token).ConfigureAwait(false);
    }

    protected override async Task ClickTextEditorScrollTrackCoreAsync(string id, GubbTestScrollOrientation orientation,
        double x, double y, ActionAttempt attempt, CancellationToken token)
    {
        ScrollBarPointAdmission admission = await AdmitScrollBarPointAsync(id, orientation, x, y,
            thumb: false, endX: null, endY: null, attempt, token).ConfigureAwait(false);
        TestingObservation exact = await ObserveAsync(TextEditorDriverRequest(id,
            admission.Point.LogicalX, admission.Point.LogicalY), attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactScrollBarPoint(exact, admission);
        Update(attempt, step => step with { Phase = "native TextEditor scrollbar track click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            Win32TestDesktop.VerifyForeground(admission.TargetWindow, processId);
            if (Win32TestDesktop.GetClickPoint(admission.Window, processId,
                    admission.Point.LogicalX, admission.Point.LogicalY) != admission.Point)
                throw new InvalidOperationException("The native TextEditor scrollbar hit moved before the track click.");
            Win32TestDesktop.Click(admission.TargetWindow, processId, admission.Point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    protected override async Task DragTextEditorScrollThumbCoreAsync(string id, GubbTestScrollOrientation orientation,
        double startX, double startY, double endX, double endY, ActionAttempt attempt, CancellationToken token)
    {
        ScrollBarPointAdmission admission = await AdmitScrollBarPointAsync(id, orientation, startX, startY,
            thumb: true, endX, endY, attempt, token).ConfigureAwait(false);
        Win32TestDesktop.ClickPoint end = Win32TestDesktop.GetClickPoint(admission.Window, processId, endX, endY);
        Update(attempt, step => step with { Phase = "native bounded TextEditor scrollbar thumb drag" });
        bool buttonDown = false;
        long gestureId = 0;
        Exception? failure = null;
        try
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                Win32TestDesktop.SendLeftButtonDown(admission.TargetWindow, processId, admission.Point.Screen,
                    (attempted, inserted) =>
                    {
                        buttonDown = inserted == 1;
                        RecordInsertion(attempt, attempted, inserted);
                    });
            }
            TestingObservation captured = await WaitForEditorScrollGestureAsync(id, admission, null,
                admission.Point.LogicalX, admission.Point.LogicalY, attempt, token).ConfigureAwait(false);
            gestureId = captured.TextEditorScroll!.ActiveScrollGestureId!.Value;
            int dx = end.Screen.X - admission.Point.Screen.X, dy = end.Screen.Y - admission.Point.Screen.Y;
            int steps = Math.Clamp(Math.Max(Math.Abs(dx), Math.Abs(dy)) / 8 + 1, 1, 32);
            for (int index = 1; index <= steps; index++)
            {
                token.ThrowIfCancellationRequested();
                double logicalX = startX + (endX - startX) * index / steps;
                double logicalY = startY + (endY - startY) * index / steps;
                Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(admission.Window, processId,
                    logicalX, logicalY);
                if (!GeometryContains(GetBar(admission.Scroll, orientation, thumb: false)!, point.LogicalX, point.LogicalY))
                    throw new InvalidOperationException("A projected thumb movement point fell outside the selected scrollbar track.");
                lock (InputGate)
                {
                    VerifyCanSendInput(token);
                    Win32TestDesktop.MoveCapturedPointer(admission.TargetWindow, processId, point.Screen, token);
                }
                _ = await WaitForEditorScrollGestureAsync(id, admission, gestureId,
                    point.LogicalX, point.LogicalY, attempt, token).ConfigureAwait(false);
            }
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (buttonDown)
            {
                try
                {
                    lock (InputGate)
                        Win32TestDesktop.SendLeftButtonUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                    await WaitForEditorScrollGestureEndAsync(id, gestureId, attempt).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private async Task<TestingObservation> WaitForEditorScrollGestureAsync(string id,
        ScrollBarPointAdmission expected, long? expectedId, double? hitX, double? hitY,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingTextEditorScrollContinuation? continuation = expectedId is { } captureId
                ? new TestingTextEditorScrollContinuation(captureId, expected.Orientation.ToString(),
                    expected.Scroll.ElementAttachment, expected.Scroll.ContentRevision, expected.Scroll.LayoutRevision)
                : null;
            TestingObservation observation = await ObserveAsync(TextEditorDriverRequest(id, hitX, hitY, continuation), attempt, token,
                allowUnsupported: true, recordText: false).ConfigureAwait(false);
            if (observation.Status == "unsupported")
                throw new NotSupportedException(observation.Detail ?? "The target does not support ordinary TextEditor scrollbar input.");
            if (observation.Status == "blocked")
                throw new InvalidOperationException(observation.Detail ?? "An unrelated blocker prevents continuing the TextEditor thumb drag.");
            if (observation is not { Status: "ok", Window: { } window,
                    Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                    TextEditorScroll: { } scroll } || !SameGeometry(expected.Window, window) ||
                element.Id != expected.Element.Id || scroll.ElementAttachment != expected.Scroll.ElementAttachment ||
                scroll.ContentRevision != expected.Scroll.ContentRevision ||
                scroll.LayoutRevision != expected.Scroll.LayoutRevision ||
                continuation is not null && (element.HitX != hitX || element.HitY != hitY) ||
                !TryGetBar(scroll, expected.Orientation, out TestingGeometry? track, out _) || track is null ||
                !SameBar(GetBar(expected.Scroll, expected.Orientation, thumb: false), track))
                throw new InvalidOperationException("The TextEditor scrollbar owner or track changed during thumb movement.");
            if (scroll.ActiveScrollGestureId is { } activeId)
            {
                if (scroll.ActiveScrollGestureOrientation != expected.Orientation.ToString() ||
                    scroll.ActiveScrollGestureDragging != true || expectedId is { } requiredId && activeId != requiredId)
                    throw new InvalidOperationException("A different or successor TextEditor scrollbar gesture replaced the selected thumb drag.");
                if (!scroll.ScrollContinuationAdmitted)
                {
                    if (expectedId.HasValue)
                        throw new InvalidOperationException("The host did not admit this exact TextEditor scrollbar gesture to continue.");
                    TestingTextEditorScrollContinuation candidate = new(activeId, expected.Orientation.ToString(),
                        scroll.ElementAttachment, scroll.ContentRevision, scroll.LayoutRevision);
                    observation = await ObserveAsync(TextEditorDriverRequest(id, hitX, hitY, candidate), attempt, token,
                        allowUnsupported: true, recordText: false).ConfigureAwait(false);
                    if (observation is not { Status: "ok", Window: { } admittedWindow,
                            Element: { Kind: "TextEditor", Enabled: true, Visible: true } admittedElement,
                            TextEditorScroll: { ScrollContinuationAdmitted: true } admittedScroll } ||
                        !SameGeometry(expected.Window, admittedWindow) || admittedElement.Id != expected.Element.Id ||
                        admittedElement.HitX != hitX || admittedElement.HitY != hitY ||
                        admittedScroll.ActiveScrollGestureId != activeId ||
                        admittedScroll.ActiveScrollGestureOrientation != expected.Orientation.ToString() ||
                        admittedScroll.ActiveScrollGestureDragging != true ||
                        admittedScroll.ElementAttachment != expected.Scroll.ElementAttachment ||
                        admittedScroll.ContentRevision != expected.Scroll.ContentRevision ||
                        admittedScroll.LayoutRevision != expected.Scroll.LayoutRevision ||
                        !TryGetBar(admittedScroll, expected.Orientation, out TestingGeometry? admittedTrack, out _) ||
                        !SameBar(GetBar(expected.Scroll, expected.Orientation, thumb: false), admittedTrack))
                        throw new InvalidOperationException("The host refused the exact active TextEditor thumb gesture continuation.");
                    return observation;
                }
                return observation;
            }
            if (expectedId.HasValue)
                throw new InvalidOperationException("The TextEditor scrollbar thumb gesture was cancelled during movement.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task WaitForEditorScrollGestureEndAsync(string id, long gestureId, ActionAttempt attempt)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!timeout.IsCancellationRequested)
        {
            TestingObservation observation = await ObserveAsync(TextEditorDriverRequest(id), attempt,
                timeout.Token, allowUnsupported: true, recordText: false).ConfigureAwait(false);
            long? activeGesture = observation.TextEditorScroll?.ActiveScrollGestureId;
            if (gestureId == 0 ? activeGesture is null : activeGesture != gestureId)
            {
                Win32TestDesktop.VerifyNoNativeCapture();
                return;
            }
            await Task.Delay(ObservationInterval, timeout.Token).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The TextEditor scrollbar gesture remained active after injected mouse-up cleanup.");
    }

    private async Task<ScrollBarPointAdmission> AdmitScrollBarPointAsync(string id, GubbTestScrollOrientation orientation,
        double x, double y, bool thumb, double? endX, double? endY, ActionAttempt attempt, CancellationToken token)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) ||
            (endX.HasValue != endY.HasValue) || endX is { } ex && !double.IsFinite(ex) || endY is { } ey && !double.IsFinite(ey))
            throw new ArgumentOutOfRangeException(nameof(x));
        TestingObservation candidate = await ObserveAsync(TextEditorDriverRequest(id), attempt, token,
            recordText: false).ConfigureAwait(false);
        if (candidate.Status == "unsupported")
            throw new NotSupportedException(candidate.Detail ?? "The target does not support ordinary TextEditor scrollbar input.");
        if (candidate is not { Status: "ok", Window: { Host: "Win32", Handle: not 0, InputBlocked: false } window,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll } || !TryGetBar(scroll, orientation, out TestingGeometry? track,
                    out TestingGeometry? barThumb) || track is null || barThumb is null ||
            scroll.ActiveScrollGestureId is not null)
            throw new InvalidOperationException("The requested TextEditor scrollbar is not currently visible.");
        TestingGeometry target = thumb ? barThumb : track;
        bool Contains(TestingGeometry geometry, double px, double py) =>
            px >= geometry.ClipLeft && px < geometry.ClipLeft + geometry.ClipWidth &&
            py >= geometry.ClipTop && py < geometry.ClipTop + geometry.ClipHeight &&
            px >= geometry.Left && px < geometry.Left + geometry.Width &&
            py >= geometry.Top && py < geometry.Top + geometry.Height;
        if (!Contains(target, x, y) || !thumb && Contains(barThumb, x, y))
            throw new InvalidOperationException(thumb
                ? "The thumb start point is outside the visible scrollbar thumb."
                : "The track click point must be on the visible track outside the thumb.");
        if (endX is { } targetX && endY is { } targetY && !Contains(track, targetX, targetY))
            throw new InvalidOperationException("The scrollbar thumb destination must remain inside the visible track.");
        nint targetWindow = checked((nint)window.Handle);
        if (targetWindow != WindowHandle) throw new InvalidOperationException("The TextEditor belongs to a different native window.");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(window, processId, x, y);
        if (!Contains(target, point.LogicalX, point.LogicalY) ||
            !thumb && Contains(barThumb, point.LogicalX, point.LogicalY))
            throw new InvalidOperationException("The native pointer projection falls outside the scrollbar hit geometry.");
        ScrollBarPointAdmission admission = new(targetWindow, window, element, scroll, orientation, thumb, point);
        TestingObservation preMove = await ObserveAsync(TextEditorDriverRequest(id, point.LogicalX, point.LogicalY),
            attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactScrollBarPoint(preMove, admission);
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation exact = await ObserveAsync(TextEditorDriverRequest(id, point.LogicalX, point.LogicalY),
            attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactScrollBarPoint(exact, admission);
        if (endX is { } finalX && endY is { } finalY)
        {
            TestingGeometry? finalTrack = GetBar(exact.TextEditorScroll!, orientation, thumb: false);
            Win32TestDesktop.ClickPoint finalPoint = Win32TestDesktop.GetClickPoint(window, processId, finalX, finalY);
            if (finalTrack is null || !GeometryContains(finalTrack, finalPoint.LogicalX, finalPoint.LogicalY))
                throw new InvalidOperationException("The scrollbar track changed before the thumb drag.");
        }
        return admission;
    }

    private static bool TryGetBar(TestingTextEditorScrollState state, GubbTestScrollOrientation orientation,
        out TestingGeometry? track, out TestingGeometry? thumb)
    {
        track = GetBar(state, orientation, thumb: false);
        thumb = GetBar(state, orientation, thumb: true);
        return orientation switch
        {
            GubbTestScrollOrientation.Vertical => state.VerticalBarVisible,
            GubbTestScrollOrientation.Horizontal => state.HorizontalBarVisible,
            _ => false
        };
    }

    private static TestingGeometry? GetBar(TestingTextEditorScrollState state, GubbTestScrollOrientation orientation, bool thumb) =>
        (orientation, thumb) switch
        {
            (GubbTestScrollOrientation.Vertical, false) => state.VerticalTrack,
            (GubbTestScrollOrientation.Vertical, true) => state.VerticalThumb,
            (GubbTestScrollOrientation.Horizontal, false) => state.HorizontalTrack,
            (GubbTestScrollOrientation.Horizontal, true) => state.HorizontalThumb,
            _ => null
        };

    private static bool GeometryContains(TestingGeometry geometry, double x, double y) =>
        x >= geometry.ClipLeft && x < geometry.ClipLeft + geometry.ClipWidth &&
        y >= geometry.ClipTop && y < geometry.ClipTop + geometry.ClipHeight &&
        x >= geometry.Left && x < geometry.Left + geometry.Width &&
        y >= geometry.Top && y < geometry.Top + geometry.Height;

    private static void RequireExactScrollBarPoint(TestingObservation observation, ScrollBarPointAdmission expected)
    {
        if (observation is not { Status: "ok", Window: { InputBlocked: false } currentWindow,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll } || !SameGeometry(expected.Window, currentWindow) ||
            element.Id != expected.Element.Id || element.HitX != expected.Point.LogicalX ||
            element.HitY != expected.Point.LogicalY || !SameTextEditorViewport(expected.Scroll, scroll) ||
            !TryGetBar(scroll, expected.Orientation, out TestingGeometry? track, out TestingGeometry? thumb) ||
            track is null || thumb is null ||
            !SameBar(GetBar(expected.Scroll, expected.Orientation, thumb: false), track) ||
            !SameBar(GetBar(expected.Scroll, expected.Orientation, thumb: true), thumb))
            throw new InvalidOperationException("The TextEditor scrollbar owner, clip, layout, or hit changed before native input.");
    }

    private static bool SameBar(TestingGeometry? first, TestingGeometry? second) => first == second;

    private sealed record ScrollBarPointAdmission(nint TargetWindow, TestingWindow Window,
        TestingElement Element, TestingTextEditorScrollState Scroll, GubbTestScrollOrientation Orientation,
        bool Thumb, Win32TestDesktop.ClickPoint Point);

    private async Task<TextEditorPointAdmission> AdmitTextEditorPointAsync(string id, double x, double y,
        bool editorRelative, ActionAttempt attempt, CancellationToken token)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x));
        Update(attempt, step => step with { Phase = "observe private TextEditor viewport" });
        TestingObservation candidate = await ObserveAsync(TextEditorDriverRequest(id), attempt, token,
            recordText: false).ConfigureAwait(false);
        if (candidate.Status == "unsupported")
            throw new NotSupportedException(candidate.Detail ?? "The target does not support ordinary TextEditor pointer input.");
        if (candidate is not { Status: "ok", Window: { Host: "Win32", Handle: not 0, InputBlocked: false } window,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll })
            throw new InvalidOperationException("The private TextEditor target is unavailable, blocked, or no longer an ordinary Win32 editor.");
        if (editorRelative)
        {
            x += scroll.ViewportLeft;
            y += scroll.ViewportTop;
            if (!double.IsFinite(x) || !double.IsFinite(y))
                throw new ArgumentOutOfRangeException(nameof(x), "The translated TextEditor viewport point is not finite.");
        }
        nint targetWindow = checked((nint)window.Handle);
        if (targetWindow != WindowHandle || !TextEditorGeometryContains(scroll, x, y))
            throw new InvalidOperationException("The requested pointer point is outside the current TextEditor viewport or window.");

        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(window, processId, x, y);
        if (!TextEditorGeometryContains(scroll, point.LogicalX, point.LogicalY))
            throw new InvalidOperationException("The physical pointer projection falls outside the TextEditor viewport.");
        var admission = new TextEditorPointAdmission(targetWindow, window, element, scroll, point);

        Update(attempt, step => step with { Phase = "recheck exact TextEditor hit before pointer movement" });
        TestingObservation preMove = await ObserveAsync(TextEditorDriverRequest(id, point.LogicalX, point.LogicalY),
            attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactTextEditorPoint(preMove, admission);

        Update(attempt, step => step with { Phase = "move pointer to exact TextEditor viewport point" });
        Update(attempt, step => step with { LogicalHitX = point.LogicalX, LogicalHitY = point.LogicalY,
            ScreenHitX = point.Screen.X, ScreenHitY = point.Screen.Y,
            TargetLeft = element.Left, TargetTop = element.Top, TargetWidth = element.Width, TargetHeight = element.Height });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow || Win32TestDesktop.GetClickPoint(window, processId,
                    point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The selected TextEditor viewport moved before pointer movement.");
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }

        Update(attempt, step => step with { Phase = "recheck exact TextEditor viewport hit" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation exact = await ObserveAsync(TextEditorDriverRequest(id, point.LogicalX, point.LogicalY),
            attempt, token, recordText: false).ConfigureAwait(false);
        RequireExactTextEditorPoint(exact, admission);
        return admission;
    }

    private static TestingRequest TextEditorDriverRequest(string? id, double? x = null, double? y = null,
        TestingTextEditorScrollContinuation? continuation = null,
        TestingTextEditorSelectionContinuation? selectionContinuation = null) =>
        new(id, x, y)
        {
            TextEditorScrollProtocol = TestingProtocol.TextEditorScrollDriverProtocolName,
            TextEditorScrollContinuation = continuation,
            TextEditorSelectionContinuation = selectionContinuation
        };

    private static void RequireExactTextEditorPoint(TestingObservation observation, TextEditorPointAdmission expected)
    {
        if (observation is not { Status: "ok", Window: { InputBlocked: false } currentWindow,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll } || !SameGeometry(expected.Window, currentWindow) ||
            element.Id != expected.Element.Id || element.HitX != expected.Point.LogicalX ||
            element.HitY != expected.Point.LogicalY || !SameTextEditorViewport(expected.Scroll, scroll))
            throw new InvalidOperationException("The TextEditor target, viewport, window geometry, or pointer hit changed before native input.");
    }

    private static bool SameTextEditorViewport(TestingTextEditorScrollState first, TestingTextEditorScrollState second) =>
        first.ViewportLeft == second.ViewportLeft && first.ViewportTop == second.ViewportTop &&
        first.ViewportWidth == second.ViewportWidth && first.ViewportHeight == second.ViewportHeight &&
        first.ViewportClipLeft == second.ViewportClipLeft && first.ViewportClipTop == second.ViewportClipTop &&
        first.ViewportClipWidth == second.ViewportClipWidth && first.ViewportClipHeight == second.ViewportClipHeight &&
        first.WordWrap == second.WordWrap && first.VerticalBarVisible == second.VerticalBarVisible &&
        first.HorizontalBarVisible == second.HorizontalBarVisible &&
        first.HorizontalUpperBound == second.HorizontalUpperBound &&
        first.VerticalUpperBound == second.VerticalUpperBound &&
        SameBar(first.VerticalTrack, second.VerticalTrack) &&
        SameBar(first.HorizontalTrack, second.HorizontalTrack) &&
        first.ElementAttachment == second.ElementAttachment && first.ContentRevision == second.ContentRevision &&
        first.LayoutRevision == second.LayoutRevision;

    private static void RequireTextEditorPointDuringGesture(TestingObservation observation,
        TextEditorPointAdmission expected, TestingTextEditorSelectionContinuation continuation,
        Win32TestDesktop.ClickPoint point)
    {
        if (observation is not { Status: "ok", Window: { Host: "Win32", InputBlocked: true } window,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { SelectionContinuationAdmitted: true } scroll } || !SameGeometry(expected.Window, window) ||
            element.Id != expected.Element.Id || scroll.ElementIdentity != continuation.ElementIdentity ||
            scroll.SelectionGestureGeneration != continuation.GestureGeneration ||
            element.HitX != point.LogicalX || element.HitY != point.LogicalY ||
            !SameTextEditorViewportGeometry(expected.Scroll, scroll))
            throw new InvalidOperationException("The TextEditor target, viewport, or captured selection point changed during the pointer gesture.");
    }

    private static TestingTextEditorScrollState RequireTextEditorGestureState(TestingObservation observation,
        TextEditorPointAdmission expected, long? expectedGestureGeneration)
    {
        if (observation is not { Status: "ok", Window: { Host: "Win32", InputBlocked: true } window,
                Element: { Kind: "TextEditor", Enabled: true, Visible: true } element,
                TextEditorScroll: { } scroll } || window.Handle != expected.TargetWindow.ToInt64() ||
            !SameGeometry(expected.Window, window) ||
            element.Id != expected.Element.Id || scroll.ElementIdentity != expected.Scroll.ElementIdentity ||
            scroll.ElementAttachment != expected.Scroll.ElementAttachment || scroll.SelectionGestureGeneration is not > 0 ||
            expectedGestureGeneration.HasValue && scroll.SelectionGestureGeneration != expectedGestureGeneration.Value ||
            scroll.LayoutRevision != expected.Scroll.LayoutRevision ||
            !SameTextEditorViewportGeometry(expected.Scroll, scroll))
            throw new InvalidOperationException("The captured TextEditor identity or viewport changed during selection input.");
        return scroll;
    }

    private async Task<TestingTextEditorScrollState> WaitForTextEditorSelectionMoveAsync(string id,
        TextEditorPointAdmission admission, long gestureGeneration, Win32TestDesktop.ClickPoint expectedPoint,
        long moveSerialBefore, ActionAttempt attempt, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(1);
        double? lastX = null, lastY = null;
        long? lastSerial = moveSerialBefore;
        Update(attempt, step => step with { Phase = "await processed TextEditor selection pointer move" });
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (TargetWindow(null, attempt) != admission.TargetWindow)
                throw new InvalidOperationException("The registered TextEditor target HWND changed while awaiting the captured selection move.");
            Win32TestDesktop.VerifyCapturedPointerAt(admission.TargetWindow, processId, expectedPoint.Screen);
            TestingObservation observation = await ObserveAsync(TextEditorDriverRequest(id),
                attempt, token, recordText: false).ConfigureAwait(false);
            TestingTextEditorScrollState scroll = RequireTextEditorGestureState(observation, admission, gestureGeneration);
            if (observation.Window?.ContentPointerMoveMessageSerial is not long moveSerial)
                throw new InvalidOperationException("The Win32 host omitted its pointer-move serial during the TextEditor selection drag.");
            lastX = scroll.PointerX;
            lastY = scroll.PointerY;
            lastSerial = moveSerial;
            bool pointerAtEndpoint = scroll.PointerX == expectedPoint.LogicalX && scroll.PointerY == expectedPoint.LogicalY;
            bool moveAcknowledged = admission.Point.Screen == expectedPoint.Screen || moveSerial > moveSerialBefore;
            if (moveAcknowledged && pointerAtEndpoint)
            {
                Win32TestDesktop.VerifyCapturedPointerAt(admission.TargetWindow, processId, expectedPoint.Screen);
                Update(attempt, step => step with
                {
                    ObservedText = CleanNullable($"TextEditor pointer at {scroll.PointerX:R},{scroll.PointerY:R}; move serial {moveSerialBefore}->{moveSerial}; endpoint {expectedPoint.LogicalX:R},{expectedPoint.LogicalY:R}; same physical point {admission.Point.Screen == expectedPoint.Screen}.")
                });
                return scroll;
            }
            if (Stopwatch.GetElapsedTime(started) >= timeout)
            {
                string moveStatus = moveSerial > moveSerialBefore
                    ? "The host processed pointer move messages but did not acknowledge the exact endpoint"
                    : "No new host pointer move message reached the endpoint";
                throw new TimeoutException($"{moveStatus} within {timeout.TotalMilliseconds:0} ms; expected logical {expectedPoint.LogicalX:R},{expectedPoint.LogicalY:R}; last host position {lastX?.ToString("R") ?? "unknown"},{lastY?.ToString("R") ?? "unknown"}, move serial {lastSerial}.");
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static bool SameTextEditorViewportGeometry(TestingTextEditorScrollState first, TestingTextEditorScrollState second) =>
        first.ViewportLeft == second.ViewportLeft && first.ViewportTop == second.ViewportTop &&
        first.ViewportWidth == second.ViewportWidth && first.ViewportHeight == second.ViewportHeight &&
        first.ViewportClipLeft == second.ViewportClipLeft && first.ViewportClipTop == second.ViewportClipTop &&
        first.ViewportClipWidth == second.ViewportClipWidth && first.ViewportClipHeight == second.ViewportClipHeight &&
        first.WordWrap == second.WordWrap && first.VerticalBarVisible == second.VerticalBarVisible &&
        first.HorizontalBarVisible == second.HorizontalBarVisible &&
        first.HorizontalOffset == second.HorizontalOffset && first.VerticalOffset == second.VerticalOffset &&
        first.HorizontalUpperBound == second.HorizontalUpperBound && first.VerticalUpperBound == second.VerticalUpperBound &&
        first.VerticalTrack == second.VerticalTrack && first.HorizontalTrack == second.HorizontalTrack &&
        first.ElementAttachment == second.ElementAttachment;

    private static bool TextEditorGeometryContains(TestingTextEditorScrollState geometry, double x, double y) =>
        x >= geometry.ViewportClipLeft && x < geometry.ViewportClipLeft + geometry.ViewportClipWidth &&
        y >= geometry.ViewportClipTop && y < geometry.ViewportClipTop + geometry.ViewportClipHeight;

    private sealed record TextEditorPointAdmission(nint TargetWindow, TestingWindow Window,
        TestingElement Element, TestingTextEditorScrollState Scroll, Win32TestDesktop.ClickPoint Point);

    protected override async Task<double> WheelElementCoreAsync(string id, GubbTestWheelAxis axis, int amount,
        ActionAttempt attempt, CancellationToken token)
    {
        ClickAdmission admission = await PrepareClickAdmissionAsync(id, null, null, null, attempt, token)
            .ConfigureAwait(false);
        Update(attempt, step => step with { Phase = $"native {axis.ToString().ToLowerInvariant()} wheel" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != admission.TargetWindow)
                throw new InvalidOperationException("The selected native window changed before wheel insertion.");
            if (Win32TestDesktop.GetClickPoint(admission.Window, processId, admission.Point.LogicalX,
                admission.Point.LogicalY, admission.OwnerWindow) != admission.Point)
                throw new InvalidOperationException("The native client window moved before wheel insertion.");
            Win32TestDesktop.Wheel(admission.TargetWindow, processId, admission.Point.Screen,
                axis == GubbTestWheelAxis.Horizontal, amount,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), admission.OwnerWindow);
        }
        return amount;
    }

    protected override async Task WheelDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        GubbTestDataGridWheelAxis axis, int detents, ActionAttempt attempt, CancellationToken token)
    {
        ClickAdmission admission = await PrepareClickAdmissionAsync(id, null, null, null, attempt, token,
            dataGridCell: cell).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = $"native {axis.ToString().ToLowerInvariant()} wheel" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != admission.TargetWindow)
                throw new InvalidOperationException("The selected native window changed before wheel insertion.");
            if (Win32TestDesktop.GetClickPoint(admission.Window, processId, admission.Point.LogicalX,
                admission.Point.LogicalY, admission.OwnerWindow) != admission.Point)
                throw new InvalidOperationException("The native client window moved before wheel insertion.");
            Win32TestDesktop.Wheel(admission.TargetWindow, processId, admission.Point.Screen,
                axis == GubbTestDataGridWheelAxis.Horizontal, detents,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), admission.OwnerWindow);
        }
    }

    protected override async Task DoubleClickDataGridCellCoreAsync(string id, GubbTestDataGridCellLocator cell,
        ActionAttempt attempt, CancellationToken token)
    {
        ClickAdmission first = await PrepareClickAdmissionAsync(id, null, null, null, attempt, token,
            dataGridCell: cell).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "first native click pair" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != first.TargetWindow ||
                Win32TestDesktop.GetClickPoint(first.Window, processId, first.Point.LogicalX,
                    first.Point.LogicalY, first.OwnerWindow) != first.Point)
                throw new InvalidOperationException("The native DataGrid target moved before the first click pair.");
            Win32TestDesktop.Click(first.TargetWindow, processId, first.Point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), first.OwnerWindow);
        }
        long firstPairTicks = Stopwatch.GetTimestamp();

        Win32TestDesktop.VerifyForeground(first.TargetWindow, processId, first.OwnerWindow);
        TimeSpan remaining = DataGridDoubleClickInterval - Stopwatch.GetElapsedTime(firstPairTicks);
        if (remaining <= TimeSpan.Zero)
            throw new InvalidOperationException("The DataGrid double-click recognition interval expired before second-cell admission.");
        using var admissionDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        admissionDeadline.CancelAfter(remaining);
        ClickAdmission second;
        try
        {
            second = await PrepareClickAdmissionAsync(id, null, null, null, attempt, admissionDeadline.Token,
                ensureForeground: false, dataGridCell: cell, expectedAdmission: first).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested &&
            Stopwatch.GetElapsedTime(firstPairTicks) >= DataGridDoubleClickInterval)
        {
            throw new InvalidOperationException("The DataGrid double-click recognition interval expired during second-cell admission.");
        }
        if (Stopwatch.GetElapsedTime(firstPairTicks) > DataGridDoubleClickInterval)
            throw new InvalidOperationException("The DataGrid double-click recognition interval expired before the second click pair.");
        if (second.TargetWindow != first.TargetWindow || second.Point != first.Point ||
            !SameDoubleClickWindow(first.Window, second.Window) ||
            !SameDoubleClickCell(first.GridAction, second.GridAction))
            throw new InvalidOperationException("The DataGrid cell, editor, physical hit point, window geometry or native projection changed between click pairs.");

        Update(attempt, step => step with { Phase = "second native click pair" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != first.TargetWindow ||
                Win32TestDesktop.GetClickPoint(second.Window, processId, second.Point.LogicalX,
                    second.Point.LogicalY, second.OwnerWindow) != second.Point)
                throw new InvalidOperationException("The native DataGrid target moved before the second click pair.");
            if (Stopwatch.GetElapsedTime(firstPairTicks) > DataGridDoubleClickInterval)
                throw new InvalidOperationException("The DataGrid double-click recognition interval expired at native insertion.");
            Win32TestDesktop.Click(second.TargetWindow, processId, second.Point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), second.OwnerWindow);
        }
    }

    protected override async Task TypeLatinKeysDataGridCoreAsync(string id, GubbTestDataGridCellLocator cell,
        string text, ActionAttempt attempt, CancellationToken token)
    {
        LatinKeyAdmission initial = await ReadLatinKeyAdmissionAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (initial.KeyboardFacts.CapsLockOn || initial.KeyboardFacts.CapsLockDown)
            throw new NotSupportedException("Latin key input requires Caps Lock to be off and not held down.");
        nint targetWindow = TargetWindow(null, attempt);
        nint layout = unchecked((nint)initial.KeyboardFacts.Layout);
        if (Win32TestDesktop.KeyboardLayoutHandle(targetWindow, processId) != layout)
            throw new InvalidOperationException("The target keyboard layout changed during admission.");
        ushort[] virtualKeys = Win32TestDesktop.MapLatinKeys(text, layout);

        LatinKeyAdmission current = await ReadLatinKeyAdmissionAsync(id, cell, attempt, token).ConfigureAwait(false);
        if (!SameLatinKeyAdmission(initial, current))
            throw new InvalidOperationException("The DataGrid draft, keyboard layout, focus or target window changed during key admission.");
        if (current.KeyboardFacts.CapsLockOn || current.KeyboardFacts.CapsLockDown)
            throw new NotSupportedException("Latin key input requires Caps Lock to remain off and not held down.");

        Update(attempt, step => step with { Phase = "native DataGrid Latin key batch" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow)
                throw new InvalidOperationException("The target window changed before Latin key insertion.");
            Win32TestDesktop.TypeMappedLatinKeys(targetWindow, processId, layout, virtualKeys,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    private async Task<LatinKeyAdmission> ReadLatinKeyAdmissionAsync(string id,
        GubbTestDataGridCellLocator target, ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            Update(attempt, step => step with { Phase = "observe focused DataGrid draft" });
            TestingObservation observation = await ObserveAsync(new TestingRequest(id)
            {
                DataGridProtocol = TestingProtocol.DataGridProtocolName,
                DataGridCells = [new TestingDataGridCellRequest(target.Row, target.Column)],
                ReadKeyboardFacts = true
            }, attempt, token, recordText: false).ConfigureAwait(false);
            if (observation.DataGridProtocol != TestingProtocol.DataGridProtocolName)
                throw new NotSupportedException("The application host does not support the DataGrid testing protocol.");
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation.Status != "ok" || observation.Window is not
                { Host: "Win32", Handle: not 0, InputBlocked: false, KeyboardFocused: true } window ||
                observation.Element is not { Kind: "DataGrid", Enabled: true, Visible: true } element ||
                element.Id != id || observation.DataGrid is not { } rawState ||
                observation.KeyboardFacts is not { Layout: not 0 } keyboardFacts)
                throw new InvalidOperationException("Latin key input requires an unblocked, focused Win32 DataGrid observation with target keyboard facts.");

            GubbTestDataGridState state = ToPublicDataGridState(id, window.Id, rawState);
            GubbTestDataGridCell targetCell = RequireEditableDataGridDraft(state, target);

            return new LatinKeyAdmission(window, state, targetCell, keyboardFacts);
        }
    }

    private static bool SameLatinKeyAdmission(LatinKeyAdmission first, LatinKeyAdmission second) =>
        SameDataGridWindow(first.Window, second.Window) &&
        first.State.DraftCell == second.State.DraftCell &&
        first.State.DraftText == second.State.DraftText && first.State.DraftEditorFocused == second.State.DraftEditorFocused &&
        first.State.DraftParked == second.State.DraftParked && first.Cell == second.Cell &&
        first.KeyboardFacts == second.KeyboardFacts;

    private readonly record struct LatinKeyAdmission(TestingWindow Window, GubbTestDataGridState State,
        GubbTestDataGridCell Cell, TestingKeyboardFacts KeyboardFacts);

    private async Task<ClickAdmission> PrepareClickAdmissionAsync(string? id, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token, bool requireMenuHeader = false,
        long? expectedMenuRegistrationId = null, long? expectedMenuAttachment = null,
        GubbTestDataGridCellLocator? dataGridCell = null, bool ensureForeground = true,
        ClickAdmission? expectedAdmission = null, GubbTestPromptAction? expectedPrompt = null,
        TimeSpan? explicitMovementDuration = null, GubbTestListBoxRowLocator? listBoxRow = null,
        bool allowOwnedWindowHandoff = false)
    {
        if (dialogToken is { } retiredToken && IsExactRetiredDialogToken(retiredToken))
        {
            const string detail = "The scoped dialog is stale. The scoped dialog token is stale or belongs to another child.";
            Update(attempt, step => step with
            {
                Phase = "reject exact retired dialog before native input",
                Status = "stale",
                Error = detail
            });
            throw new InvalidOperationException(detail);
        }

        bool traceOrdinaryPointerRouteRequested = dialogToken is null && dialogPart is null && dialogLabel is null &&
            dataGridCell is null && expectedPrompt is null && !requireMenuHeader &&
            id is not null && attempt.ExactTarget is null && ordinaryPointerRouteTraceElementId is not null &&
            string.Equals(ordinaryPointerRouteTraceElementId, id, StringComparison.Ordinal);
        TestingObservation found = await ResolveClickAsync(id, attempt, token, dialogToken, dialogPart, dialogLabel,
            dataGridCell, listBoxRow, armWin32HeaderPointerRouteTrace: requireMenuHeader || traceOrdinaryPointerRouteRequested,
            expectedPrompt: expectedPrompt).ConfigureAwait(false);
        nint targetWindow = TargetWindow(dialogToken, attempt);
        nint ownerWindow = OwnerWindow(dialogToken, attempt);
        TestingWindow window = found.Window!;
        TestingElement target = found.Element!;
        if (listBoxRow is not null && (window.Id != listBoxRow.WindowId ||
            found.ListBox is not { Admitted: true, Row: { } selectedRow } listState ||
            listState.ListIdentity != listBoxRow.ListIdentity || listState.ListAttachment != listBoxRow.ListAttachment ||
            selectedRow.Index != listBoxRow.Index || selectedRow.Identity != listBoxRow.RowIdentity ||
            selectedRow.HitX != listBoxRow.HitX || selectedRow.HitY != listBoxRow.HitY))
            throw new InvalidOperationException("The exact ListBox occurrence or its visible Label hit changed; no native input was sent.");
        bool traceOrdinaryPointerRoute = traceOrdinaryPointerRouteRequested && !target.MenuBarHeader;
        if (dialogPart == "PromptAction" && (expectedPrompt is null ||
            targetWindow != (nint)expectedPrompt.ObservationWindow.Handle ||
            target.PromptActionId != expectedPrompt.ActionId || window.Id != expectedPrompt.ObservationWindow.Id ||
            !SamePromptActionWindow(expectedPrompt.ObservationWindow, window) ||
            !SameTargetBounds(expectedPrompt.ObservationElement, target) ||
            target.HitX != expectedPrompt.ObservationElement.HitX || target.HitY != expectedPrompt.ObservationElement.HitY))
            throw new InvalidOperationException("The exact observed prompt action or its committed placement changed; no click was sent.");
        if (expectedAdmission is { } expected &&
            (targetWindow != expected.TargetWindow || !SameDoubleClickWindow(expected.Window, window)))
            throw new InvalidOperationException("The native window geometry or projection changed before second-cell admission.");
        if (requireMenuHeader && (!target.MenuBarHeader || target.MenuBarRegistrationId != expectedMenuRegistrationId ||
            target.MenuBarAttachment != expectedMenuAttachment))
            throw new InvalidOperationException("The exact click target is no longer a registered menu-bar header.");
        if (ensureForeground)
        {
            nint ownedChild = attempt.OwnedWindowScope?.Handle is long childHandle ? checked((nint)childHandle) : 0;
            nint ownedOwner = attempt.OwnedWindowScope?.OwnerHandle is long ownerHandle ? checked((nint)ownerHandle) : 0;
            await EnsureForegroundAsync(targetWindow, processId, attempt, token, ownerWindow,
                allowOwnedWindowHandoff: allowOwnedWindowHandoff && attempt.OwnedWindowScope is not null,
                ownedWindowChild: ownedChild, ownedWindowOwner: ownedOwner).ConfigureAwait(false);
        }
        else
            Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);

        Update(attempt, step => step with { Phase = "map and move pointer" });
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(window, processId,
            target.HitX!.Value, target.HitY!.Value, ownerWindow);
        if (expectedAdmission is { } sameTarget && point != sameTarget.Point)
            throw new InvalidOperationException("The projected screen or client hit point changed before second-cell admission.");
        Update(attempt, step => step with
        {
            LogicalHitX = point.LogicalX, LogicalHitY = point.LogicalY,
            ScreenHitX = point.Screen.X, ScreenHitY = point.Screen.Y
        });
        Win32TestDesktop.PointerEvidence? pointerBeforeMove = null;
        string? pointerBeforeMoveError = null;
        try { pointerBeforeMove = Win32TestDesktop.ReadPointerEvidence(targetWindow, processId, window); }
        catch (Exception error) { pointerBeforeMoveError = error.Message; }
        bool pointerWasAtTarget = pointerBeforeMove is { } beforeMove && beforeMove.Screen == point.Screen &&
            beforeMove.HitWindow == targetWindow && beforeMove.ForegroundWindow == targetWindow;
        if (explicitMovementDuration is { Ticks: > 0 } duration)
        {
            if (pointerBeforeMove is not { } start || start.Client.X < 0 || start.Client.Y < 0 ||
                start.Client.X >= start.ClientWidth || start.Client.Y >= start.ClientHeight ||
                start.HitWindow != targetWindow || start.ForegroundWindow != targetWindow)
                throw new InvalidOperationException("Visible pointer movement requires the physical pointer to start inside the foreground owned client window.");
            await MovePointerGraduallyAsync(targetWindow, processId, ownerWindow, start.Screen, point.Screen,
                duration, attempt, token).ConfigureAwait(false);
        }
        else
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                _ = TargetWindow(dialogToken, attempt);
                Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen, ownerWindow);
            }
        }

        Update(attempt, step => step with { Phase = "re-observe native hit point" });
        int headerPollCount = 0;
        int ordinaryPollCount = 0;
        while (true)
        {
            Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);
            TestingRequest exactRequest = attempt.ExactTarget is not null
                ? new TestingRequest(id, point.LogicalX, point.LogicalY)
                : ElementRequest(id!, dialogPart, dialogLabel, target.DialogPartIdentity, expectedPrompt?.ActionId) with
                {
                    X = point.LogicalX, Y = point.LogicalY,
                    Win32HeaderPointerRouteTraceProtocol = requireMenuHeader || traceOrdinaryPointerRoute
                        ? TestingProtocol.Win32HeaderPointerRouteTraceProtocolName : null,
                    Win32HeaderPointerRouteTraceAction = requireMenuHeader || traceOrdinaryPointerRoute ? "read" : null
                };
            if (dataGridCell is not null)
                exactRequest = exactRequest with
                {
                    DataGridProtocol = TestingProtocol.DataGridProtocolName,
                    DataGridActionTarget = new TestingDataGridActionTarget(dataGridCell.GridIdentity,
                        dataGridCell.GridAttachment, dataGridCell.RowGeneration, dataGridCell.RowIdentity,
                        dataGridCell.Column, dataGridCell.Header)
                };
            if (listBoxRow is not null)
                exactRequest = exactRequest with
                {
                    X = null,
                    Y = null,
                    ListBoxProtocol = TestingProtocol.ListBoxProtocolName,
                    ListBoxTarget = listBoxRow.Target with { X = point.LogicalX, Y = point.LogicalY }
                };
            TestingObservation exact = await ObserveTargetAsync(exactRequest, attempt, token,
                dialogToken: dialogToken).ConfigureAwait(false);
            bool targetsBlockingPrompt = dialogPart switch
            {
                "PickerOverwriteAction" => exact.Element?.PickerPromptActionAdmitted == true,
                "PromptAction" => exact.Element?.PromptActionCandidate == true,
                _ => false
            };
            bool inputBlocked = exact.Window is { InputBlocked: true } && !targetsBlockingPrompt;

            if (listBoxRow is not null && exact.Status is "stale" or "missing")
                throw new InvalidOperationException($"The exact ListBox occurrence became {exact.Status}; no click was sent.");
            if (listBoxRow is not null && exact.Status != "not-ready" &&
                exact.ListBoxProtocol != TestingProtocol.ListBoxProtocolName)
                throw new InvalidDataException("The host omitted or changed the ListBox occurrence protocol during native hit recheck.");
            if (requireMenuHeader)
            {
                headerPollCount++;
                Win32TestDesktop.PointerEvidence? pointerNow = null;
                string? pointerReadError = null;
                try { pointerNow = Win32TestDesktop.ReadPointerEvidence(targetWindow, processId, window); }
                catch (Exception error) { pointerReadError = error.Message; }
                RecordMenuHeaderClickObservation(attempt, headerPollCount, pointerWasAtTarget,
                    pointerBeforeMove, pointerBeforeMoveError, pointerNow, pointerReadError,
                    targetWindow, point, window, target, exact);
            }
            else
            {
                Win32TestDesktop.PointerEvidence? pointerNow = null;
                string? pointerReadError = null;
                try { pointerNow = Win32TestDesktop.ReadPointerEvidence(targetWindow, processId, window); }
                catch (Exception error) { pointerReadError = error.Message; }
                RecordOrdinaryClickObservation(attempt, ++ordinaryPollCount, pointerWasAtTarget,
                    pointerBeforeMove, pointerBeforeMoveError, pointerNow, pointerReadError,
                    targetWindow, point, window, target, exact, inputBlocked, traceOrdinaryPointerRoute);
            }
            if (exact.Window is { } observedWindow && !SameGeometry(window, observedWindow))
                throw new InvalidOperationException("Window content geometry or DPI changed after the pointer target was selected.");
            if (inputBlocked)
                throw new InvalidOperationException("An active input owner or overlay blocked the ordinary click route.");
            if (exact.Status != "not-ready" && exact.Window is { } current &&
                current.PointerX == point.LogicalX && current.PointerY == point.LogicalY)
            {
                if (exact is not { Status: "ok", Element: { Enabled: true, Visible: true } hit } ||
                    hit.HitX != point.LogicalX || hit.HitY != point.LogicalY || !SameTargetBounds(target, hit))
                    throw new InvalidOperationException("The selected element is no longer the same enabled, visible target at the physical hit point.");
                if (dialogPart == "PickerOverwriteAction" && hit.PickerPromptActionAdmitted != true)
                    throw new InvalidOperationException("The exact current file-picker overwrite action no longer admits input.");
                if (dialogPart == "PromptAction" &&
                    (hit.PromptActionCandidate != true || hit.PromptActionAdmitted != true ||
                     found.Element?.PromptActionId is not { Length: > 0 } actionId || hit.PromptActionId != actionId))
                    throw new InvalidOperationException("The exact current blocking prompt action no longer admits input.");
                if (requireMenuHeader && (!hit.MenuBarHeader || hit.MenuBarRegistrationId != expectedMenuRegistrationId ||
                    hit.MenuBarAttachment != expectedMenuAttachment))
                    throw new InvalidOperationException("The exact click target is no longer a registered menu-bar header.");
                if (dataGridCell is not null &&
                    (exact.DataGrid?.Action is not { } exactGridAction || found.DataGrid?.Action is not { } selectedGridAction ||
                     !SameDataGridAction(selectedGridAction, exactGridAction) || !SameDataGridWindow(window, current)))
                    throw new InvalidOperationException("The DataGrid row, column, layout, or actual hit changed before native insertion; no click was sent.");
                if (listBoxRow is not null &&
                    (exact.ListBox is not { Admitted: true, Row: { } exactRow } exactList ||
                     exactList.ListIdentity != listBoxRow.ListIdentity || exactList.ListAttachment != listBoxRow.ListAttachment ||
                     exactRow.Index != listBoxRow.Index || exactRow.Identity != listBoxRow.RowIdentity ||
                     exactRow.HitX != point.LogicalX || exactRow.HitY != point.LogicalY || !SameGeometry(window, current)))
                    throw new InvalidOperationException("The exact ListBox occurrence or Label hit changed before input; no click was sent.");
                return new ClickAdmission(targetWindow, ownerWindow, current, point, found.DataGrid?.Action);
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task MovePointerGraduallyAsync(nint targetWindow, uint targetProcessId, nint ownerWindow,
        Win32TestDesktop.PixelPoint start, Win32TestDesktop.PixelPoint target, TimeSpan duration,
        ActionAttempt attempt, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        var interval = TimeSpan.FromMilliseconds(16);
        Win32TestDesktop.PixelPoint previous = start;
        Update(attempt, step => step with { Phase = "move pointer gradually inside the owned client" });
        while (true)
        {
            TimeSpan elapsedTime = elapsed.Elapsed;
            if (elapsedTime < duration)
            {
                TimeSpan remaining = duration - elapsedTime;
                await Task.Delay(remaining < interval ? remaining : interval, token).ConfigureAwait(false);
                elapsedTime = elapsed.Elapsed;
            }
            double progress = elapsedTime >= duration ? 1 :
                Math.Clamp(elapsedTime.TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
            Win32TestDesktop.PixelPoint next = progress >= 1
                ? target
                : new Win32TestDesktop.PixelPoint(
                    checked((int)Math.Round(start.X + ((double)target.X - start.X) * progress,
                        MidpointRounding.AwayFromZero)),
                    checked((int)Math.Round(start.Y + ((double)target.Y - start.Y) * progress,
                        MidpointRounding.AwayFromZero)));
            if (next != previous || progress >= 1)
            {
                lock (InputGate)
                {
                    VerifyCanSendInput(token);
                    if (TargetWindow(null, attempt) != targetWindow)
                        throw new InvalidOperationException("The main HWND changed during visible pointer movement.");
                    Win32TestDesktop.MovePointer(targetWindow, targetProcessId, next, ownerWindow);
                }
                previous = next;
            }
            if (progress >= 1) return;
        }
    }

    private void RecordOrdinaryClickObservation(ActionAttempt attempt, int pollCount, bool pointerWasAtTarget,
        Win32TestDesktop.PointerEvidence? pointerBeforeMove, string? pointerBeforeMoveError,
        Win32TestDesktop.PointerEvidence? pointerNow, string? pointerReadError, nint targetWindow,
        Win32TestDesktop.ClickPoint intended, TestingWindow initialWindow, TestingElement initialTarget,
        TestingObservation exact, bool inputBlocked, bool includePointerRouteTrace)
    {
        TestingWindow? observedWindow = exact.Window;
        TestingElement? observedTarget = exact.Element;
        bool geometrySame = observedWindow is not null && SameGeometry(initialWindow, observedWindow);
        bool targetIdentitySame = observedTarget is not null && initialTarget.Id == observedTarget.Id &&
            initialTarget.Kind == observedTarget.Kind && initialTarget.Scope == observedTarget.Scope &&
            initialTarget.DialogPartIdentity == observedTarget.DialogPartIdentity;
        bool targetBoundsSame = observedTarget is not null && SameTargetBounds(initialTarget, observedTarget);
        bool hitPointSame = observedTarget is not null && observedTarget.HitX == intended.LogicalX &&
            observedTarget.HitY == intended.LogicalY;
        bool hitWindowSame = pointerNow is { } pointer && pointer.Screen == intended.Screen && pointer.HitWindow == targetWindow;
        bool foregroundSame = pointerNow is { } foreground && foreground.ForegroundWindow == targetWindow;
        bool coordinatorPointPresent = observedWindow is { PointerX: not null, PointerY: not null };
        bool coordinatorPointSame = coordinatorPointPresent && observedWindow is { } coordinator &&
            coordinator.PointerX == intended.LogicalX && coordinator.PointerY == intended.LogicalY;
        string mismatch = exact.Status == "not-ready" ? "not-ready" :
            exact.Status != "ok" ? $"status-{exact.Status}" :
            observedTarget is null ? "missing-element" :
            !geometrySame ? "window-geometry-or-layout-revision-changed" :
            inputBlocked ? "input-blocked" :
            observedTarget is not null && !targetIdentitySame ? "target-identity-changed" :
            pointerNow is null ? "native-pointer-unavailable" :
            !hitWindowSame ? "native-hit-window-or-point-mismatch" :
            !foregroundSame ? "native-foreground-mismatch" :
            !coordinatorPointPresent ? "coordinator-pointer-unavailable" :
            !coordinatorPointSame ? "coordinator-pointer-mismatch" :
            !targetBoundsSame ? "target-bounds-changed" :
            !hitPointSame ? "target-hit-point-changed" :
            observedTarget is not { Enabled: true, Visible: true } ? "target-not-enabled-visible" : "admitted";
        string FormatPointer(Win32TestDesktop.PointerEvidence? value) => value is { } p
            ? $"screen={p.Screen.X},{p.Screen.Y};client={p.Client.X},{p.Client.Y};hitHwnd=0x{p.HitWindow:X};foregroundHwnd=0x{p.ForegroundWindow:X}"
            : "unavailable";
        string Identity(TestingElement? element) => element is null ? "missing" :
            $"{element.Id}/{element.Kind}/{element.Scope ?? "-"}/{element.DialogPartIdentity ?? "-"}";
        string receipt = $"ordinary-click poll={pollCount};lastMismatch={mismatch};target={Identity(initialTarget)};returnedTarget={Identity(observedTarget)};" +
            $"intendedScreen={intended.Screen.X},{intended.Screen.Y};intendedClient={intended.Client.X},{intended.Client.Y};" +
            $"preMove={FormatPointer(pointerBeforeMove)};preMoveRead={pointerBeforeMoveError ?? "ok"};cursorAlreadyAtDesiredPoint={pointerWasAtTarget};" +
            $"actual={FormatPointer(pointerNow)};actualRead={pointerReadError ?? "ok"};nativeHitMatches={hitWindowSame};foregroundMatches={foregroundSame};" +
            $"coordinatorPointAvailable={coordinatorPointPresent};coordinatorPoint={observedWindow?.PointerX?.ToString("R") ?? "unknown"},{observedWindow?.PointerY?.ToString("R") ?? "unknown"};" +
            $"moveSerial={initialWindow.ContentPointerMoveMessageSerial?.ToString() ?? "unknown"}->{observedWindow?.ContentPointerMoveMessageSerial?.ToString() ?? "unknown"};" +
            $"geometrySame={geometrySame};revision={initialWindow.Revision}->{observedWindow?.Revision.ToString() ?? "unknown"};" +
            $"client={initialWindow.PixelWidth}x{initialWindow.PixelHeight}->{observedWindow?.PixelWidth.ToString() ?? "unknown"}x{observedWindow?.PixelHeight.ToString() ?? "unknown"};" +
            $"content={initialWindow.ContentX:R},{initialWindow.ContentY:R},{initialWindow.ContentWidth:R},{initialWindow.ContentHeight:R};" +
            $"targetBounds={initialTarget.Left:R},{initialTarget.Top:R},{initialTarget.Width:R},{initialTarget.Height:R};" +
            $"returnedBounds={observedTarget?.Left?.ToString("R") ?? "unknown"},{observedTarget?.Top?.ToString("R") ?? "unknown"},{observedTarget?.Width?.ToString("R") ?? "unknown"},{observedTarget?.Height?.ToString("R") ?? "unknown"};" +
            $"targetIdentitySame={targetIdentitySame};targetBoundsSame={targetBoundsSame};targetHitSame={hitPointSame};status={exact.Status}";
        const int maximumReceiptLength = 2048;
        string bounded = CleanNullable(receipt) ?? string.Empty;
        if (includePointerRouteTrace)
        {
            string suffix = $";win32RouteTrace={FormatHeaderPointerRouteTrace(exact.Win32HeaderPointerRouteTrace)}";
            int baseBudget = Math.Max(0, maximumReceiptLength - suffix.Length);
            if (bounded.Length > baseBudget) bounded = bounded[..baseBudget];
            bounded += suffix;
        }
        else if (bounded.Length > maximumReceiptLength)
            bounded = bounded[..maximumReceiptLength];
        Update(attempt, step => step with
        {
            ObservedText = bounded,
            Error = mismatch == "admitted" ? null : CleanNullable(mismatch),
            ExpectedWindowHandle = targetWindow,
            ExpectedProcessId = processId,
            TargetLeft = observedTarget?.Left ?? initialTarget.Left,
            TargetTop = observedTarget?.Top ?? initialTarget.Top,
            TargetWidth = observedTarget?.Width ?? initialTarget.Width,
            TargetHeight = observedTarget?.Height ?? initialTarget.Height,
            LogicalHitX = intended.LogicalX,
            LogicalHitY = intended.LogicalY,
            ScreenHitX = intended.Screen.X,
            ScreenHitY = intended.Screen.Y
        });
    }

    private void RecordMenuHeaderClickObservation(ActionAttempt attempt, int pollCount, bool pointerWasAtTarget,
        Win32TestDesktop.PointerEvidence? pointerBeforeMove, string? pointerBeforeMoveError,
        Win32TestDesktop.PointerEvidence? pointerNow, string? pointerReadError, nint targetWindow,
        Win32TestDesktop.ClickPoint intended, TestingWindow initialWindow, TestingElement initialTarget,
        TestingObservation exact)
    {
        TestingWindow? observedWindow = exact.Window;
        TestingElement? observedTarget = exact.Element;
        bool? hostCoordinatesChanged = observedWindow is null ||
            initialWindow.PointerX is null || initialWindow.PointerY is null ||
            observedWindow.PointerX is null || observedWindow.PointerY is null
                ? null
                : initialWindow.PointerX != observedWindow.PointerX || initialWindow.PointerY != observedWindow.PointerY;
        bool hostAcknowledged = observedWindow?.PointerX == intended.LogicalX &&
            observedWindow.PointerY == intended.LogicalY;
        bool geometryChanged = observedWindow is not null && !SameGeometry(initialWindow, observedWindow);
        bool inputBlocked = observedWindow?.InputBlocked == true;
        bool registrationMatches = observedTarget is not null && observedTarget.MenuBarHeader &&
            observedTarget.MenuBarRegistrationId == initialTarget.MenuBarRegistrationId &&
            observedTarget.MenuBarAttachment == initialTarget.MenuBarAttachment;
        bool returnedBoundsMatch = observedTarget is not null && SameTargetBounds(initialTarget, observedTarget);
        bool returnedHitMatches = observedTarget?.HitX == intended.LogicalX && observedTarget.HitY == intended.LogicalY;
        bool? nativeHitMatches = pointerNow is not { } actualPointer ? null :
            actualPointer.Screen == intended.Screen && actualPointer.HitWindow == targetWindow &&
            actualPointer.ForegroundWindow == targetWindow;
        bool? hostPointerMessageObserved = observedWindow?.ContentPointerMoveMessageSerial is { } observedSerial &&
            initialWindow.ContentPointerMoveMessageSerial is { } candidateSerial ? observedSerial > candidateSerial : null;
        bool? admitted = observedTarget is null ? null : exact.Status == "ok" && !geometryChanged && !inputBlocked &&
            registrationMatches && observedTarget.Enabled && observedTarget.Visible && returnedBoundsMatch &&
            returnedHitMatches && nativeHitMatches == true && hostAcknowledged;
        string mismatch = geometryChanged ? "window-geometry-or-dpi-changed" :
            inputBlocked ? "input-blocked" :
            observedTarget is not null && !registrationMatches ? "stale-header-registration" :
            (nativeHitMatches == false || (observedTarget is not null &&
                (!returnedHitMatches || !returnedBoundsMatch))) ? "nonmatching-native-hit" :
            nativeHitMatches is null ? "native-hit-unavailable" :
            observedWindow is not null && !hostAcknowledged ? "missing-host-pointer-acknowledgement" :
            exact.Status == "not-ready" ? "not-ready" :
            exact.Status != "ok" ? $"status-{exact.Status}" :
            observedTarget is null ? "missing-element" :
            !observedTarget.Enabled || !observedTarget.Visible ? "header-not-enabled-visible" :
            admitted != true ? "header-admission-incomplete" : "admitted";
        string FormatPointer(Win32TestDesktop.PointerEvidence? value) => value is { } p
            ? $"screen={p.Screen.X},{p.Screen.Y};client={p.Client.X},{p.Client.Y};logical={p.LogicalX:R},{p.LogicalY:R};hitHwnd=0x{p.HitWindow:X};foregroundHwnd=0x{p.ForegroundWindow:X};dpi={p.Dpi};clientSize={p.ClientWidth}x{p.ClientHeight}"
            : "unavailable";
        string pointerRouteTrace = FormatHeaderPointerRouteTrace(exact.Win32HeaderPointerRouteTrace);
        string receipt = $"header-click poll={pollCount};lastMismatch={mismatch};alreadyAtTargetBeforeSetCursorPos={pointerWasAtTarget};" +
            $"preMove={FormatPointer(pointerBeforeMove)};preMoveRead={pointerBeforeMoveError ?? "ok"};" +
            $"actual={FormatPointer(pointerNow)};actualRead={pointerReadError ?? "ok"};" +
            $"hostObservedPointer={observedWindow?.PointerX?.ToString("R") ?? "unknown"},{observedWindow?.PointerY?.ToString("R") ?? "unknown"};" +
            $"hostCoordinatesChangedSinceCandidate={hostCoordinatesChanged?.ToString() ?? "unknown"};" +
            $"hostPointerMessageObserved={hostPointerMessageObserved?.ToString() ?? "unknown"};hostPointerMessageSerial={initialWindow.ContentPointerMoveMessageSerial?.ToString() ?? "unknown"}->{observedWindow?.ContentPointerMoveMessageSerial?.ToString() ?? "unknown"};" +
            $"hostPointerAcknowledged={hostAcknowledged};" +
            $"targetHwnd=0x{targetWindow:X};" +
            $"intendedLogical={intended.LogicalX:R},{intended.LogicalY:R};projectedClient={intended.Client.X},{intended.Client.Y};projectedScreen={intended.Screen.X},{intended.Screen.Y};" +
            $"window={observedWindow?.Id ?? initialWindow.Id};revision={observedWindow?.Revision ?? initialWindow.Revision};" +
            $"scale={initialWindow.Scale:R};inset={initialWindow.ContentX:R},{initialWindow.ContentY:R};" +
            $"windowClient={initialWindow.PixelWidth}x{initialWindow.PixelHeight};" +
            $"targetBounds={initialTarget.Left:R},{initialTarget.Top:R},{initialTarget.Width:R},{initialTarget.Height:R};" +
            $"targetRegistration={initialTarget.MenuBarRegistrationId};targetAttachment={initialTarget.MenuBarAttachment};" +
            $"returnedStatus={exact.Status};geometrySame={!geometryChanged};inputBlocked={inputBlocked};returnedAdmission={admitted?.ToString() ?? "unknown"};" +
            $"returnedHeader={observedTarget?.MenuBarHeader.ToString() ?? "unknown"};returnedRegistration={observedTarget?.MenuBarRegistrationId?.ToString() ?? "unknown"};" +
            $"returnedAttachment={observedTarget?.MenuBarAttachment?.ToString() ?? "unknown"};" +
            $"returnedBounds={observedTarget?.Left?.ToString("R") ?? "unknown"},{observedTarget?.Top?.ToString("R") ?? "unknown"},{observedTarget?.Width?.ToString("R") ?? "unknown"},{observedTarget?.Height?.ToString("R") ?? "unknown"};" +
            $"returnedHit={observedTarget?.HitX?.ToString("R") ?? "unknown"},{observedTarget?.HitY?.ToString("R") ?? "unknown"};detail={exact.Detail ?? "none"}";
        string bounded = CleanNullable(receipt) ?? string.Empty;
        if (bounded.Length > MaximumMenuAdmissionReceiptLength)
            bounded = bounded[..MaximumMenuAdmissionReceiptLength];
        string pointerTraceReceipt = $"win32RouteTrace={pointerRouteTrace}";
        const int maximumPointerTraceReceiptLength = 1024;
        if (pointerTraceReceipt.Length > maximumPointerTraceReceiptLength)
            pointerTraceReceipt = pointerTraceReceipt[..maximumPointerTraceReceiptLength];
        bounded += $";{pointerTraceReceipt}";
        Update(attempt, step => step with
        {
            ObservedText = bounded,
            Error = mismatch == "admitted" ? null : CleanNullable(mismatch),
            ExpectedWindowHandle = targetWindow,
            ExpectedProcessId = processId,
            TargetLeft = observedTarget?.Left ?? initialTarget.Left,
            TargetTop = observedTarget?.Top ?? initialTarget.Top,
            TargetWidth = observedTarget?.Width ?? initialTarget.Width,
            TargetHeight = observedTarget?.Height ?? initialTarget.Height,
            LogicalHitX = intended.LogicalX,
            LogicalHitY = intended.LogicalY,
            ScreenHitX = intended.Screen.X,
            ScreenHitY = intended.Screen.Y
        });
    }

    private static string FormatHeaderPointerRouteTrace(TestingWin32HeaderPointerRouteTrace? trace)
    {
        if (trace is null || trace.Events.Count == 0) return "empty";
        static string Number(double? value) => value?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "-";
        static string Point(double? x, double? y) => $"{Number(x)},{Number(y)}";
        static string State(TestingWin32HeaderPointerRouteTraceState state) =>
            $"v{(state.HasViewport ? Point(state.ViewportLeft, state.ViewportTop) + "+" + Point(state.ViewportWidth, state.ViewportHeight) : "-")}" +
            $"p{(state.PointerInside ? "in" : "out")}{(state.PointerCoordinatesFinite ? Point(state.PointerX, state.PointerY) : "nan")}";
        string Event(TestingWin32HeaderPointerRouteEvent item) =>
            $"{item.Sequence}:{item.Message}:{item.RawX?.ToString() ?? "-"},{item.RawY?.ToString() ?? "-"}" +
            $">{(item.Conversion == "content" ? Point(item.ContentX, item.ContentY) : item.Conversion)}" +
            $"/{item.Route}/m{item.ContentPointerMoveMessageSerial}/d{item.CallbackDepth}>{item.CompletionCallbackDepth}" +
            $"[{State(item.Before)}>{State(item.After)}]";
        var recent = trace.Events.TakeLast(6).ToList();
        string formatted = string.Join('|', recent.Select(Event));
        while (formatted.Length > 640 && recent.Count > 4)
        {
            recent.RemoveAt(0);
            formatted = string.Join('|', recent.Select(Event));
        }
        return formatted.Length <= 640 ? formatted : formatted[..640];
    }

    private readonly record struct ClickAdmission(nint TargetWindow, nint OwnerWindow,
        TestingWindow Window, Win32TestDesktop.ClickPoint Point, TestingDataGridActionAdmission? GridAction);

    private static bool SameDoubleClickCell(TestingDataGridActionAdmission? first,
        TestingDataGridActionAdmission? second)
    {
        if (first is not { Status: "ok", Admitted: true } a || second is not { Status: "ok", Admitted: true } b ||
            a.GridIdentity != b.GridIdentity || a.GridAttachment != b.GridAttachment ||
            a.RowGeneration != b.RowGeneration || a.RowIdentity != b.RowIdentity || a.Row != b.Row ||
            a.Column != b.Column || a.Header != b.Header || a.EditorAttachment != b.EditorAttachment ||
            a.Geometry is not { } firstGeometry || b.Geometry is not { } secondGeometry)
            return false;

        // A click can advance selection/focus revisions; the second admission already rechecks its own snapshot.
        return firstGeometry.ElementAttachment == secondGeometry.ElementAttachment &&
            firstGeometry.Left == secondGeometry.Left && firstGeometry.Top == secondGeometry.Top &&
            firstGeometry.Width == secondGeometry.Width && firstGeometry.Height == secondGeometry.Height &&
            firstGeometry.ClipLeft == secondGeometry.ClipLeft && firstGeometry.ClipTop == secondGeometry.ClipTop &&
            firstGeometry.ClipWidth == secondGeometry.ClipWidth && firstGeometry.ClipHeight == secondGeometry.ClipHeight &&
            firstGeometry.HitX == secondGeometry.HitX && firstGeometry.HitY == secondGeometry.HitY;
    }

    private static bool SameDoubleClickWindow(TestingWindow first, TestingWindow second) =>
        first.Id == second.Id && first.Handle == second.Handle && first.Host == second.Host &&
        first.Renderer == second.Renderer && first.Frame == second.Frame && first.Title == second.Title &&
        first.Scale == second.Scale && first.ContentX == second.ContentX && first.ContentY == second.ContentY &&
        first.ContentWidth == second.ContentWidth && first.ContentHeight == second.ContentHeight &&
        first.PixelWidth == second.PixelWidth && first.PixelHeight == second.PixelHeight;

    protected override async Task PressAsync(GubbTestKey testKey, ushort key, string? dialogToken,
        ActionAttempt attempt, CancellationToken token, Action? beforeDelivery = null)
    {
        if (dialogToken is not null)
            _ = await ObserveAsync(new TestingRequest(), attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
        else if (attempt.OwnedWindowScope is not null)
            _ = await ObserveAsync(new TestingRequest(), attempt, token, recordText: false).ConfigureAwait(false);
        nint targetWindow = TargetWindow(dialogToken, attempt);
        nint ownerWindow = OwnerWindow(dialogToken, attempt);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token, ownerWindow).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "observe keyboard focus" });
        while (true)
        {
            Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);
            TestingObservation latest = await ObserveAsync(new TestingRequest(), attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
            if (latest.Window is { InputBlocked: true })
                throw new InvalidOperationException("An active input owner or overlay blocked the ordinary keyboard route.");
            if (latest is { Status: "ok", Window.KeyboardFocused: true }) break;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with { Phase = "native key press" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(dialogToken, attempt);
            beforeDelivery?.Invoke();
            Win32TestDesktop.Press(targetWindow, processId, key,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), ownerWindow);
        }
    }

    protected override async Task PressValueControlKeyCoreAsync(string id, string kind, GubbTestKey key,
        GubbTestControlState expected, ActionAttempt attempt, CancellationToken token)
    {
        ushort virtualKey = key switch
        {
            GubbTestKey.Left => 0x25,
            GubbTestKey.Right => 0x27,
            GubbTestKey.Up => 0x26,
            GubbTestKey.Down => 0x28,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        nint targetWindow = TargetWindow(null, attempt);
        TestingObservation candidate = await ObserveValueControlAsync(id, attempt, token).ConfigureAwait(false);
        RequireCurrentFocusedValueControl(candidate, expected, kind);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);

        Update(attempt, step => step with { Phase = $"recheck exact focused {kind} before native arrow" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation exact = await ObserveValueControlAsync(id, attempt, token).ConfigureAwait(false);
        RequireCurrentFocusedValueControl(exact, expected, kind);
        if (!SameGeometry(candidate.Window!, exact.Window!))
            throw new InvalidOperationException($"The focused {kind} or its window changed before native arrow input; no key was sent.");

        Update(attempt, step => step with { Phase = $"native {kind} arrow key" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException($"The selected Win32 window changed before {kind} arrow input.");
            Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
            Win32TestDesktop.Press(targetWindow, processId, virtualKey,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
    }

    protected override async Task DragSliderToCoreAsync(string id, GubbTestControlState expected,
        TestingSliderActionTarget target, ActionAttempt attempt, CancellationToken token)
    {
        int targetValue = target.TargetValue;
        nint targetWindow = TargetWindow(null, attempt);
        TestingObservation candidate = await ObserveSliderActionAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingSliderActionAdmission admitted = RequireAdmittedSlider(candidate, expected, target);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);

        Win32TestDesktop.ClickPoint admittedStart = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
            admitted.StartX!.Value, admitted.StartY!.Value);
        double nominalStartX = admitted.StartX!.Value;
        Win32TestDesktop.ClickPoint admittedEnd = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
            admitted.EndX!.Value + (admittedStart.LogicalX - nominalStartX), admitted.EndY!.Value);
        TestingSliderActionTarget realisedTarget = target with
        {
            ExpectedStartX = admittedStart.LogicalX,
            ExpectedStartY = admittedStart.LogicalY,
            ExpectedEndX = admittedEnd.LogicalX,
            ExpectedEndY = admittedEnd.LogicalY
        };

        Update(attempt, step => step with { Phase = "recheck realised Slider drag values before pointer movement" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation realised = await ObserveSliderActionAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
        TestingSliderActionAdmission realisedAdmission = RequireAdmittedSlider(realised, expected, target);
        if (!SameGeometry(candidate.Window!, realised.Window!) || realisedAdmission.StartX != admittedStart.LogicalX ||
            realisedAdmission.StartY != admittedStart.LogicalY || realisedAdmission.EndX != admittedEnd.LogicalX ||
            realisedAdmission.EndY != admittedEnd.LogicalY || realisedAdmission.ThumbWidth != admitted.ThumbWidth)
            throw new InvalidOperationException("The physical-pixel Slider points are not reachable; no pointer event was sent.");

        Update(attempt, step => step with { Phase = "move pointer to admitted Slider thumb" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The selected Win32 window changed before Slider pointer movement.");
            Win32TestDesktop.MovePointer(targetWindow, processId, admittedStart.Screen);
        }

        Update(attempt, step => step with { Phase = "recheck admitted Slider thumb and target points" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        TestingObservation exact = await ObserveSliderActionAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
        TestingSliderActionAdmission exactAdmission = RequireAdmittedSlider(exact, expected, target);
        if (!SameGeometry(candidate.Window!, exact.Window!) || exactAdmission.StartX != admittedStart.LogicalX ||
            exactAdmission.StartY != admittedStart.LogicalY || exactAdmission.EndX != admittedEnd.LogicalX ||
            exactAdmission.EndY != admittedEnd.LogicalY || exactAdmission.ThumbWidth != admitted.ThumbWidth)
            throw new InvalidOperationException("The Slider thumb or requested drag point changed before pointer input; no pointer event was sent.");

        Update(attempt, step => step with { Phase = "native admitted Slider thumb drag" });
        bool buttonDown = false;
        Exception? failure = null;
        try
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The selected Win32 window changed before Slider drag input.");
                if (Win32TestDesktop.GetClickPoint(exact.Window!, processId,
                    admittedStart.LogicalX, admittedStart.LogicalY) != admittedStart)
                    throw new InvalidOperationException("The Slider window moved after pointer admission; no button-down was sent.");
                Win32TestDesktop.SendLeftButtonDown(targetWindow, processId, admittedStart.Screen,
                    (attempted, inserted) =>
                    {
                        buttonDown = inserted == 1;
                        RecordInsertion(attempt, attempted, inserted);
                    });
            }
            TestingSliderActionAdmission capture = await WaitForSliderCaptureAsync(id, realisedTarget,
                expected, admittedStart.LogicalX, admittedStart.LogicalY,
                admittedEnd.LogicalX, admittedEnd.LogicalY, exactAdmission.GrabOffset!.Value, exactAdmission.ThumbWidth!.Value,
                captureGeneration: null, previousX: null, previousY: null, attempt, token).ConfigureAwait(false);
            if (!capture.CaptureActive || capture.CaptureX != admittedStart.LogicalX ||
                capture.CaptureY != admittedStart.LogicalY)
                throw new InvalidOperationException("The exact Slider did not acquire the expected pointer capture; no drag movement was sent.");

            Update(attempt, step => step with { Phase = "recheck Slider capture and destination before move" });
            _ = await WaitForSliderCaptureAsync(id, realisedTarget, expected,
                admittedStart.LogicalX, admittedStart.LogicalY, admittedEnd.LogicalX, admittedEnd.LogicalY,
                exactAdmission.GrabOffset!.Value, exactAdmission.ThumbWidth!.Value, capture.CaptureGeneration, admittedStart.LogicalX, admittedStart.LogicalY,
                attempt, token).ConfigureAwait(false);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The selected Win32 window changed during Slider drag input.");
                if (Win32TestDesktop.GetClickPoint(exact.Window!, processId,
                    admittedEnd.LogicalX, admittedEnd.LogicalY) != admittedEnd)
                    throw new InvalidOperationException("The Slider window moved after destination admission; no pointer movement was sent.");
                Win32TestDesktop.MoveCapturedPointer(targetWindow, processId, admittedEnd.Screen, token);
            }
            _ = await WaitForSliderCaptureAsync(id, realisedTarget, expected,
                admittedEnd.LogicalX, admittedEnd.LogicalY, admittedEnd.LogicalX, admittedEnd.LogicalY,
                exactAdmission.GrabOffset!.Value, exactAdmission.ThumbWidth!.Value, capture.CaptureGeneration, admittedStart.LogicalX, admittedStart.LogicalY,
                attempt, token).ConfigureAwait(false);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (buttonDown)
            {
                try
                {
                    lock (InputGate)
                        Win32TestDesktop.SendLeftButtonUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                }
                catch (Exception cleanupError)
                { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            }
        }
        if (failure is not null && buttonDown)
        {
            try { await WaitForSliderCaptureRetirementBestEffortAsync().ConfigureAwait(false); }
            catch (Exception) { }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        await WaitForSliderReleaseAndValueAsync(id, expected, target, attempt, token).ConfigureAwait(false);
    }

    protected override async Task<GubbTestListViewResizeResult> ResizeListViewFirstColumnCoreAsync(string id, GubbTestControlState expected,
        TestingListViewResizeTarget target, ActionAttempt attempt, CancellationToken token)
    {
        double firstWidth = target.StartWidth;
        nint targetWindow = TargetWindow(null, attempt);
        Update(attempt, step => step with { Phase = "admit the committed ListView first-column divider" });
        TestingObservation candidate = await ObserveListViewResizeAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingListViewResizeAdmission admission = RequireListViewResizeCandidate(candidate, expected, target);
        Win32TestDesktop.VerifyForeground(targetWindow, processId);

        Win32TestDesktop.ClickPoint start = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
            admission.StartX!.Value, admission.StartY!.Value);
        Win32TestDesktop.ClickPoint requestedEnd = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
            start.LogicalX + (target.TargetWidth - firstWidth), start.LogicalY);
        double realisedWidth = firstWidth + (requestedEnd.LogicalX - start.LogicalX);
        if (realisedWidth <= firstWidth || realisedWidth > MaximumListViewWidth)
            throw new InvalidOperationException("The requested ListView divider destination is not reachable; no pointer input was sent.");
        var realisedTarget = target with
        {
            TargetWidth = realisedWidth,
            ExpectedStartX = start.LogicalX,
            ExpectedStartY = start.LogicalY,
            ExpectedEndX = requestedEnd.LogicalX,
            ExpectedEndY = requestedEnd.LogicalY
        };

        Update(attempt, step => step with { Phase = "recheck ListView divider geometry before pointer movement" });
        TestingObservation realised = await ObserveListViewResizeAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
        TestingListViewResizeAdmission realisedAdmission = RequireListViewResizeCandidate(realised, expected, realisedTarget);
        if (!SameNativeFrame(candidate.Window!, realised.Window!) ||
            realisedAdmission.HeaderBounds != admission.HeaderBounds || realisedAdmission.HeaderClip != admission.HeaderClip ||
            realisedAdmission.StartX != start.LogicalX || realisedAdmission.StartY != start.LogicalY ||
            realisedAdmission.EndX != requestedEnd.LogicalX || realisedAdmission.EndY != requestedEnd.LogicalY)
            throw new InvalidOperationException("The committed ListView divider, clip or physical-pixel projection changed; no pointer input was sent.");

        Update(attempt, step => step with
        {
            LogicalHitX = start.LogicalX, LogicalHitY = start.LogicalY,
            ScreenHitX = start.Screen.X, ScreenHitY = start.Screen.Y,
            TargetLeft = realisedAdmission.HeaderBounds!.Left, TargetTop = realisedAdmission.HeaderBounds.Top,
            TargetWidth = realisedAdmission.HeaderBounds.Width, TargetHeight = realisedAdmission.HeaderBounds.Height,
            TargetClipLeft = realisedAdmission.HeaderClip!.Left, TargetClipTop = realisedAdmission.HeaderClip.Top,
            TargetClipWidth = realisedAdmission.HeaderClip.Width, TargetClipHeight = realisedAdmission.HeaderClip.Height
        });

        bool buttonDown = false;
        long? resizeOperationIdentity = null;
        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "move to the admitted ListView divider" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The selected Win32 window changed before ListView divider movement.");
                if (Win32TestDesktop.GetClickPoint(realised.Window!, processId, start.LogicalX, start.LogicalY) != start)
                    throw new InvalidOperationException("The ListView window or committed divider moved before input.");
                Win32TestDesktop.MovePointer(targetWindow, processId, start.Screen);
            }

            Update(attempt, step => step with { Phase = "recheck exact ListView divider after pointer movement" });
            TestingObservation hovered = await ObserveListViewResizeAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
            TestingListViewResizeAdmission hoveredAdmission = RequireListViewResizeCandidate(hovered, expected,
                realisedTarget, requireWindowRevision: false);
            if (!SameNativeFrame(realised.Window!, hovered.Window!) ||
                hoveredAdmission.HeaderBounds != realisedAdmission.HeaderBounds ||
                hoveredAdmission.HeaderClip != realisedAdmission.HeaderClip ||
                hoveredAdmission.StartX != start.LogicalX || hoveredAdmission.StartY != start.LogicalY ||
                hoveredAdmission.EndX != requestedEnd.LogicalX || hoveredAdmission.EndY != requestedEnd.LogicalY)
                throw new InvalidOperationException("The ListView divider, owner or committed clip changed after pointer movement; no button input was sent.");

            Update(attempt, step => step with { Phase = "press the admitted ListView divider" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The selected Win32 window changed before ListView divider press.");
                if (Win32TestDesktop.GetClickPoint(hovered.Window!, processId, start.LogicalX, start.LogicalY) != start)
                    throw new InvalidOperationException("The ListView window moved before the divider press.");
                Win32TestDesktop.VerifyPointerAt(targetWindow, processId, start.Screen);
                Win32TestDesktop.SendLeftButtonDown(targetWindow, processId, start.Screen, (attempted, inserted) =>
                {
                    buttonDown = inserted == 1;
                    RecordInsertion(attempt, attempted, inserted);
                });
            }

            Update(attempt, step => step with { Phase = "verify ListView resize capture" });
            TestingListViewResizeAdmission captured = await WaitForListViewResizeCaptureAsync(id, realisedTarget,
                expected, requireTargetWidth: false, operationIdentity: null, attempt, token).ConfigureAwait(false);
            if (captured.OperationIdentity is not { } resizeOperation || !buttonDown)
                throw new InvalidOperationException("The exact ListView did not acquire the expected divider operation; no movement was sent.");
            resizeOperationIdentity = resizeOperation;
            if (!Win32TestDesktop.HasWindowCapture(targetWindow))
                throw new InvalidOperationException("The selected ListView did not acquire native pointer capture.");

            Update(attempt, step => step with { Phase = "recheck ListView resize capture before movement" });
            _ = await WaitForListViewResizeCaptureAsync(id, realisedTarget, expected,
                requireTargetWidth: false, resizeOperation, attempt, token).ConfigureAwait(false);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The selected Win32 window changed during ListView divider drag.");
                if (Win32TestDesktop.GetClickPoint(realised.Window!, processId, requestedEnd.LogicalX, requestedEnd.LogicalY) != requestedEnd)
                    throw new InvalidOperationException("The ListView window moved before the admitted divider destination.");
                Win32TestDesktop.MoveCapturedPointer(targetWindow, processId, requestedEnd.Screen, token);
            }

            Update(attempt, step => step with { Phase = "verify the exact ListView resize operation and widths" });
            TestingListViewResizeAdmission resized = await WaitForListViewResizeCaptureAsync(id, realisedTarget,
                expected, requireTargetWidth: true, resizeOperation, attempt, token).ConfigureAwait(false);
            if (resized.CurrentWidth != realisedWidth || resized.CurrentNeighbourWidth != target.NeighbourWidth)
                throw new InvalidOperationException("The ListView divider changed an unexpected column width.");
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (buttonDown)
            {
                try
                {
                    lock (InputGate)
                        Win32TestDesktop.SendLeftButtonUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                }
                catch (Exception cleanupError)
                { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            }
        }
        if (failure is not null && buttonDown)
        {
            try { await WaitForListViewCaptureRetirementBestEffortAsync().ConfigureAwait(false); }
            catch (Exception) { }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        return await WaitForListViewResizeReleaseAsync(id, realisedTarget,
            expected, resizeOperationIdentity, attempt, token).ConfigureAwait(false);
    }

    protected override async Task<GubbTestSplitContainerState> ResizeSplitContainerDividerCoreAsync(string id,
        GubbTestControlState expected, long identity, long attachment, double targetFirstSize,
        ActionAttempt attempt, CancellationToken token)
    {
        GubbTestSplitContainerState before = expected.SplitContainer ??
            throw new InvalidOperationException("The exact SplitContainer has no committed divider state; no pointer input was sent.");
        var target = new TestingSplitDividerTarget(identity, attachment, before.Orientation,
            before.FirstSize, targetFirstSize)
        {
            DividerIdentity = before.DividerIdentity, DividerAttachment = before.DividerAttachment,
            FirstPaneIdentity = before.FirstPaneIdentity, FirstPaneAttachment = before.FirstPaneAttachment,
            SecondPaneIdentity = before.SecondPaneIdentity, SecondPaneAttachment = before.SecondPaneAttachment
        };
        nint targetWindow = TargetWindow(null, attempt);
        Update(attempt, step => step with { Phase = "admit the committed SplitContainer divider" });
        TestingObservation candidate = await ObserveSplitDividerAsync(id, target, attempt, token).ConfigureAwait(false);
        TestingSplitDividerAdmission admission = RequireSplitDividerCandidate(candidate, expected, target);
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        Win32TestDesktop.ClickPoint start = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
            admission.StartX!.Value, admission.StartY!.Value);
        Win32TestDesktop.ClickPoint requestedEnd = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
            admission.EndX!.Value, admission.EndY!.Value);
        double maximum = before.Orientation == "left-right"
            ? before.Bounds.Width - before.DividerThickness - before.MinimumSecondSize
            : before.Bounds.Height - before.DividerThickness - before.MinimumSecondSize;
        double projectedTarget = before.FirstSize + (before.Orientation == "left-right"
            ? requestedEnd.LogicalX - start.LogicalX : requestedEnd.LogicalY - start.LogicalY);
        double clampedTarget = Math.Clamp(projectedTarget, before.MinimumFirstSize, maximum);
        if (Math.Abs(clampedTarget - projectedTarget) > 1e-6)
        {
            double correction = clampedTarget - projectedTarget;
            requestedEnd = Win32TestDesktop.GetClickPoint(candidate.Window!, processId,
                before.Orientation == "left-right" ? requestedEnd.LogicalX + correction : requestedEnd.LogicalX,
                before.Orientation == "top-bottom" ? requestedEnd.LogicalY + correction : requestedEnd.LogicalY);
            projectedTarget = before.FirstSize + (before.Orientation == "left-right"
                ? requestedEnd.LogicalX - start.LogicalX : requestedEnd.LogicalY - start.LogicalY);
            clampedTarget = Math.Clamp(projectedTarget, before.MinimumFirstSize, maximum);
        }
        if (Math.Abs(clampedTarget - before.FirstSize) < 1e-6 || Math.Abs(clampedTarget - targetFirstSize) > 1)
            throw new InvalidOperationException("The projected SplitContainer divider destination is outside its committed range or differs from the requested size by more than one logical pixel; no pointer input was sent.");
        var realisedTarget = target with
        {
            TargetFirstSize = clampedTarget,
            ExpectedStartX = start.LogicalX, ExpectedStartY = start.LogicalY,
            ExpectedEndX = requestedEnd.LogicalX, ExpectedEndY = requestedEnd.LogicalY
        };
        Update(attempt, step => step with { Phase = "recheck SplitContainer divider geometry before pointer movement" });
        TestingObservation realised = await ObserveSplitDividerAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
        TestingSplitDividerAdmission realisedAdmission = RequireSplitDividerCandidate(realised, expected, realisedTarget);
        if (!SameNativeFrame(candidate.Window!, realised.Window!) ||
            realisedAdmission.Bounds != admission.Bounds || realisedAdmission.ClipBounds != admission.ClipBounds ||
            realisedAdmission.StartX != start.LogicalX || realisedAdmission.StartY != start.LogicalY ||
            realisedAdmission.EndX != requestedEnd.LogicalX || realisedAdmission.EndY != requestedEnd.LogicalY)
            throw new InvalidOperationException("The committed SplitContainer divider, clip or physical-pixel projection changed; no pointer input was sent.");

        Update(attempt, step => step with
        {
            LogicalHitX = start.LogicalX, LogicalHitY = start.LogicalY,
            ScreenHitX = start.Screen.X, ScreenHitY = start.Screen.Y,
            TargetLeft = realisedAdmission.Bounds!.Left, TargetTop = realisedAdmission.Bounds.Top,
            TargetWidth = realisedAdmission.Bounds.Width, TargetHeight = realisedAdmission.Bounds.Height,
            TargetClipLeft = realisedAdmission.ClipBounds!.Left, TargetClipTop = realisedAdmission.ClipBounds.Top,
            TargetClipWidth = realisedAdmission.ClipBounds.Width, TargetClipHeight = realisedAdmission.ClipBounds.Height
        });

        bool buttonDown = false;
        long? operationIdentity = null;
        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "move to the admitted SplitContainer divider" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow ||
                    Win32TestDesktop.GetClickPoint(realised.Window!, processId, start.LogicalX, start.LogicalY) != start)
                    throw new InvalidOperationException("The selected Win32 window or committed divider moved before pointer movement.");
                Win32TestDesktop.MovePointer(targetWindow, processId, start.Screen);
            }
            TestingObservation hovered = await ObserveSplitDividerAsync(id, realisedTarget, attempt, token).ConfigureAwait(false);
            TestingSplitDividerAdmission hoveredAdmission = RequireSplitDividerCandidate(hovered, expected,
                realisedTarget, requireWindowRevision: false);
            if (!SameNativeFrame(realised.Window!, hovered.Window!) || hoveredAdmission.Bounds != realisedAdmission.Bounds ||
                hoveredAdmission.StartX != start.LogicalX || hoveredAdmission.StartY != start.LogicalY)
                throw new InvalidOperationException("The SplitContainer divider or owner changed after pointer movement; no button input was sent.");

            Update(attempt, step => step with { Phase = "press the admitted SplitContainer divider" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow ||
                    Win32TestDesktop.GetClickPoint(hovered.Window!, processId, start.LogicalX, start.LogicalY) != start)
                    throw new InvalidOperationException("The selected Win32 window moved before the divider press.");
                Win32TestDesktop.VerifyPointerAt(targetWindow, processId, start.Screen);
                Win32TestDesktop.SendLeftButtonDown(targetWindow, processId, start.Screen, (attempted, inserted) =>
                {
                    buttonDown = inserted == 1;
                    RecordInsertion(attempt, attempted, inserted);
                });
            }
            TestingSplitDividerAdmission captured = await WaitForSplitDividerCaptureAsync(id, realisedTarget,
                expected, realised.Window!,
                operationIdentity: null, expectTarget: false, attempt, token).ConfigureAwait(false);
            if (captured.OperationIdentity is not { } operation || !buttonDown || !Win32TestDesktop.HasWindowCapture(targetWindow))
                throw new InvalidOperationException("The exact SplitContainer did not acquire the expected divider capture; no movement was sent.");
            operationIdentity = operation;

            _ = await WaitForSplitDividerCaptureAsync(id, realisedTarget, expected, realised.Window!,
                operation,
                expectTarget: false, attempt, token).ConfigureAwait(false);
            Update(attempt, step => step with { Phase = "move the captured SplitContainer divider" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow ||
                    Win32TestDesktop.GetClickPoint(realised.Window!, processId, requestedEnd.LogicalX, requestedEnd.LogicalY) != requestedEnd)
                    throw new InvalidOperationException("The selected Win32 window moved before the admitted divider destination.");
                Win32TestDesktop.MoveCapturedPointer(targetWindow, processId, requestedEnd.Screen, token);
            }
            TestingSplitDividerAdmission moved = await WaitForSplitDividerCaptureAsync(id, realisedTarget,
                expected, realised.Window!, operation, expectTarget: true, attempt, token).ConfigureAwait(false);
            if (Math.Abs(moved.CurrentFirstSize - clampedTarget) > 1e-6)
                throw new InvalidOperationException("The SplitContainer divider did not reach its requested first-pane size.");
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (buttonDown)
            {
                try
                {
                    lock (InputGate)
                        Win32TestDesktop.SendLeftButtonUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                }
                catch (Exception cleanupError)
                { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            }
        }
        if (failure is not null && buttonDown)
        {
            DateTimeOffset retirementDeadline = DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(500);
            while (Win32TestDesktop.HasWindowCapture(targetWindow) && DateTimeOffset.UtcNow < retirementDeadline)
                await Task.Delay(ObservationInterval, CancellationToken.None).ConfigureAwait(false);
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (operationIdentity is not { } releasedOperation)
            throw new InvalidOperationException("The SplitContainer divider operation did not acquire a release identity.");
        TestingSplitDividerAdmission released = await WaitForSplitDividerReleaseAsync(id,
            realisedTarget with { ExpectRelease = true, ExpectedOperationIdentity = releasedOperation },
            expected, realised.Window!, attempt, token).ConfigureAwait(false);
        TestingObservation final = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, attempt, token, recordText: false).ConfigureAwait(false);
        if (final is not { Status: "ok", Window: { } finalWindow, Element: { Kind: "SplitContainer" },
                ControlState: { } finalControl } || !SameNativeFrame(realised.Window!, finalWindow) ||
            finalWindow.Id != expected.WindowId || finalWindow.Handle != WindowHandle ||
            finalControl.Identity != identity || finalControl.Attachment != attachment ||
            finalControl.SplitContainer is not { } finalState ||
            Math.Abs(finalState.FirstSize - clampedTarget) > 1e-6 || finalState.CaptureActive)
            throw new InvalidOperationException("The SplitContainer did not publish the requested size after its verified pointer release.");
        double expectedDividerOrigin = (before.Orientation == "left-right" ? before.Bounds.Left : before.Bounds.Top) + clampedTarget;
        double actualDividerOrigin = before.Orientation == "left-right" ? finalState.DividerBounds.Left : finalState.DividerBounds.Top;
        if (finalState.DividerIdentity != before.DividerIdentity || finalState.DividerAttachment != before.DividerAttachment ||
            finalState.FirstPaneIdentity != before.FirstPaneIdentity || finalState.FirstPaneAttachment != before.FirstPaneAttachment ||
            finalState.SecondPaneIdentity != before.SecondPaneIdentity || finalState.SecondPaneAttachment != before.SecondPaneAttachment ||
            Math.Abs(actualDividerOrigin - expectedDividerOrigin) > 1e-6 || finalState.DividerClipBounds.Width <= 0 || finalState.DividerClipBounds.Height <= 0)
            throw new InvalidOperationException("The SplitContainer divider did not reach the expected committed position or retain its exact pane identity and visible clip.");
        _ = released;
        return ValidateSplitContainerState("SplitContainer", finalControl.SplitContainer)!;
    }

    private async Task<TestingObservation> ObserveSplitDividerAsync(string id,
        TestingSplitDividerTarget target, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            SplitDividerTarget = target
        }, attempt, token, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The host does not support exact SplitContainer divider admission.");
        if (observation.Status == "ambiguous")
            throw new InvalidOperationException($"SplitContainer ID '{id}' is ambiguous; no pointer input was sent. {observation.Detail}");
        return observation;
    }

    private TestingSplitDividerAdmission RequireSplitDividerCandidate(TestingObservation observation,
        GubbTestControlState expected, TestingSplitDividerTarget target, bool requireWindowRevision = true)
    {
        if (observation is not { Status: "ok", Window: { } window, Element: { Kind: "SplitContainer", Enabled: true, Visible: true },
                ControlState: { } state, ControlState.SplitDividerAction: { Status: "ok", Admitted: true } admission } ||
            state.Identity != target.Identity || state.Attachment != target.Attachment ||
            state.WindowId != expected.WindowId || requireWindowRevision && state.WindowRevision != expected.WindowRevision ||
            admission.Identity != target.Identity || admission.Attachment != target.Attachment ||
            admission.Orientation != target.Orientation || admission.StartX is null || admission.StartY is null ||
            admission.EndX is null || admission.EndY is null || window.Id != expected.WindowId || window.Handle != WindowHandle ||
            observation.ControlState.SplitContainer is not { } split || split.Orientation != target.Orientation ||
            split.DividerIdentity != target.DividerIdentity || split.DividerAttachment != target.DividerAttachment ||
            split.FirstPaneIdentity != target.FirstPaneIdentity || split.FirstPaneAttachment != target.FirstPaneAttachment ||
            split.SecondPaneIdentity != target.SecondPaneIdentity || split.SecondPaneAttachment != target.SecondPaneAttachment ||
            split.DividerBounds != admission.Bounds || split.DividerClipBounds != admission.ClipBounds)
            throw new InvalidOperationException($"The SplitContainer divider was not admitted for its current exact owner, attachment and committed geometry. {observation.ControlState?.SplitDividerAction?.Detail ?? observation.Detail ?? "No pointer event was sent."}");
        return admission;
    }

    private async Task<TestingSplitDividerAdmission> WaitForSplitDividerCaptureAsync(string id,
        TestingSplitDividerTarget target, GubbTestControlState expected, TestingWindow expectedWindow,
        long? operationIdentity,
        bool expectTarget, ActionAttempt attempt, CancellationToken token)
    {
        TestingSplitDividerTarget continuation = target with
        {
            ContinueCapture = true,
            ExpectedOperationIdentity = operationIdentity
        };
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTimeOffset.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveSplitDividerAsync(id, continuation, attempt, token).ConfigureAwait(false);
            TestingSplitDividerAdmission? action = observation.ControlState?.SplitDividerAction;
            bool exactOwner = observation is { Status: "ok", Window: { } window, Element: { Kind: "SplitContainer", Enabled: true, Visible: true },
                    ControlState: { } state, ControlState.SplitContainer: { } split } &&
                SameNativeFrame(expectedWindow, window) && window.Id == expected.WindowId &&
                state.Identity == target.Identity && state.Attachment == target.Attachment &&
                split.DividerIdentity == target.DividerIdentity && split.DividerAttachment == target.DividerAttachment &&
                action?.Bounds == split.DividerBounds && action?.ClipBounds == split.DividerClipBounds &&
                split.FirstPaneIdentity == target.FirstPaneIdentity && split.FirstPaneAttachment == target.FirstPaneAttachment &&
                split.SecondPaneIdentity == target.SecondPaneIdentity && split.SecondPaneAttachment == target.SecondPaneAttachment;
            if (action is { Status: "captured", Admitted: true, OperationIdentity: { } operation } &&
                exactOwner && (operationIdentity is null || operation == operationIdentity) &&
                (!expectTarget || Math.Abs(action.CurrentFirstSize - target.TargetFirstSize) <= 1e-6)) return action;
            if (action is { Status: "stale" or "blocked" })
                throw new InvalidOperationException($"The SplitContainer divider capture changed before continuation. {action.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        throw new TimeoutException("The SplitContainer divider capture did not reach the expected bounded state.");
    }

    private async Task<TestingSplitDividerAdmission> WaitForSplitDividerReleaseAsync(string id,
        TestingSplitDividerTarget target, GubbTestControlState expected, TestingWindow expectedWindow,
        ActionAttempt attempt, CancellationToken token)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTimeOffset.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveSplitDividerAsync(id, target, attempt, token).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { } window, ControlState.SplitDividerAction: { Status: "released", Admitted: true } action } &&
                SameNativeFrame(expectedWindow, window) &&
                action.OperationIdentity == target.ExpectedOperationIdentity &&
                observation.ControlState.Identity == target.Identity && observation.ControlState.Attachment == target.Attachment &&
                observation.ControlState.WindowId == expected.WindowId &&
                observation.ControlState.SplitContainer is { } split && split.DividerClipBounds.Width > 0 &&
                split.DividerClipBounds.Height > 0 && split.DividerIdentity == target.DividerIdentity &&
                split.DividerAttachment == target.DividerAttachment && split.FirstPaneIdentity == target.FirstPaneIdentity &&
                split.FirstPaneAttachment == target.FirstPaneAttachment && split.SecondPaneIdentity == target.SecondPaneIdentity &&
                split.SecondPaneAttachment == target.SecondPaneAttachment &&
                Math.Abs(action.CurrentFirstSize - target.TargetFirstSize) <= 1e-6)
                return action;
            if (observation.ControlState?.SplitDividerAction is { Status: "stale" or "blocked" } refused)
                throw new InvalidOperationException($"The SplitContainer divider release was refused. {refused.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        throw new TimeoutException("The exact SplitContainer divider release was not acknowledged.");
    }

    private async Task<TestingObservation> ObserveListViewResizeAsync(string id,
        TestingListViewResizeTarget target, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            ListViewResizeTarget = target
        }, attempt, token, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The host does not support exact ListView divider admission.");
        if (observation.Status == "ambiguous")
            throw new InvalidOperationException($"ListView ID '{id}' is ambiguous; no pointer input was sent. {observation.Detail}");
        return observation;
    }

    private TestingListViewResizeAdmission RequireListViewResizeCandidate(TestingObservation observation,
        GubbTestControlState expected, TestingListViewResizeTarget target, bool requireWindowRevision = true)
    {
        if (observation is not { Status: "ok", Window: { } window, Element: { Kind: "ListView", Enabled: true, Visible: true },
            ControlState: { } state, ControlState.ListViewResizeAction: { Status: "ok", Admitted: true } admission } ||
            state.Identity != expected.Identity || state.Attachment != expected.Attachment ||
            state.WindowId != expected.WindowId || window.Id != expected.WindowId ||
            requireWindowRevision && window.Revision != expected.WindowRevision || window.Handle != WindowHandle ||
            admission.Identity != expected.Identity || admission.Attachment != expected.Attachment ||
            admission.ColumnIndex != target.ColumnIndex || admission.ColumnCaption != target.ColumnCaption ||
            admission.StartWidth != target.StartWidth || admission.NeighbourWidth != target.NeighbourWidth ||
            admission.TargetWidth != target.TargetWidth ||
            admission.HeaderBounds is not { Width: > 0, Height: > 0 } ||
            admission.HeaderClip is not { Width: > 0, Height: > 0 } ||
            admission.StartX is not { } startX || admission.StartY is not { } startY ||
            admission.EndX is not { } endX || admission.EndY is not { } endY ||
            !double.IsFinite(startX) || !double.IsFinite(startY) || !double.IsFinite(endX) || !double.IsFinite(endY))
            throw new InvalidOperationException(observation.ControlState?.ListViewResizeAction?.Detail ??
                "The exact ListView divider, widths or committed clip were not admitted; no pointer input was sent.");
        return admission;
    }

    private async Task<TestingListViewResizeAdmission> WaitForListViewResizeCaptureAsync(string id,
        TestingListViewResizeTarget expectedTarget, GubbTestControlState expectedState, bool requireTargetWidth,
        long? operationIdentity, ActionAttempt attempt, CancellationToken token)
    {
        TestingListViewResizeTarget continuation = expectedTarget with
        {
            ContinueCapture = true,
            ExpectTargetWidth = requireTargetWidth,
            ExpectedOperationIdentity = operationIdentity
        };
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveListViewResizeAsync(id, continuation, attempt, token).ConfigureAwait(false);
            if (observation is { Status: "ok", Window: { }, Element: { Kind: "ListView", Enabled: true, Visible: true },
                ControlState: { } state, ControlState.ListViewResizeAction: { Status: "not-ready" } })
            {
                if (state.Identity != expectedState.Identity || state.Attachment != expectedState.Attachment)
                    throw new InvalidOperationException("The ListView identity changed while divider capture was pending.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Status: "ok", Window: { }, Element: { Kind: "ListView" },
                ControlState: { } capturedState, ControlState.ListViewResizeAction: { Status: "captured", Admitted: true } capture } ||
                capturedState.Identity != expectedState.Identity || capturedState.Attachment != expectedState.Attachment ||
                capture.Identity != expectedState.Identity || capture.Attachment != expectedState.Attachment ||
                capture.ColumnIndex != expectedTarget.ColumnIndex || capture.ColumnCaption != expectedTarget.ColumnCaption ||
                capture.OperationIdentity is not { } activeOperation ||
                operationIdentity is { } expectedOperation && activeOperation != expectedOperation ||
                capture.CurrentNeighbourWidth != expectedTarget.NeighbourWidth ||
                capture.CurrentWidth != (requireTargetWidth ? expectedTarget.TargetWidth : expectedTarget.StartWidth))
                throw new InvalidOperationException(observation.ControlState?.ListViewResizeAction?.Detail ??
                    "The exact ListView resize operation or divider widths changed during input.");
            if (!Win32TestDesktop.HasWindowCapture(WindowHandle))
                throw new InvalidOperationException("The selected ListView did not retain native pointer capture.");
            Update(attempt, step => step with
            {
                ObservedText = CleanNullable(BoundListViewReceipt(
                    $"ListView operation {activeOperation}; first width {capture.CurrentWidth}; neighbour width {capture.CurrentNeighbourWidth}"))
            });
            return capture;
        }
    }

    private async Task<GubbTestListViewResizeResult> WaitForListViewResizeReleaseAsync(string id, TestingListViewResizeTarget expectedTarget,
        GubbTestControlState expectedState, long? resizeOperation, ActionAttempt attempt, CancellationToken token)
    {
        if (resizeOperation is not { } operation)
            throw new InvalidOperationException("The admitted ListView resize operation identity is missing.");
        TestingListViewResizeTarget releaseTarget = expectedTarget with
        {
            ContinueCapture = false,
            ExpectRelease = true,
            ExpectedOperationIdentity = operation
        };
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveListViewResizeAsync(id, releaseTarget, attempt, token).ConfigureAwait(false);
            if (observation is { Status: "ok", ControlState: { } state,
                ControlState.ListViewResizeAction: { Status: "not-ready" } } &&
                state.Identity == expectedState.Identity && state.Attachment == expectedState.Attachment)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Status: "ok", Window: { InputBlocked: false },
                ControlState: { } releasedState, ControlState.ListViewResizeAction: { Status: "released", Admitted: true } released } ||
                releasedState.Identity != expectedState.Identity || releasedState.Attachment != expectedState.Attachment ||
                released.Identity != expectedState.Identity || released.Attachment != expectedState.Attachment ||
                released.OperationIdentity != operation || released.CurrentWidth != expectedTarget.TargetWidth ||
                released.CurrentNeighbourWidth != expectedTarget.NeighbourWidth)
                throw new InvalidOperationException(observation.ControlState?.ListViewResizeAction?.Detail ??
                    "The ListView divider did not release with the intended first-column width.");
            Win32TestDesktop.VerifyNoNativeCapture();
            Update(attempt, step => step with
            {
                ObservedText = CleanNullable(BoundListViewReceipt(
                    $"ListView resize operation {operation} released; first width {released.CurrentWidth}; neighbour width {released.CurrentNeighbourWidth}"))
            });
            return new GubbTestListViewResizeResult(released.CurrentWidth, released.CurrentNeighbourWidth, observation.Window!.Scale);
        }
    }

    private static string BoundListViewReceipt(string value) => value.Length <= 256 ? value : value[..256];

    private static async Task WaitForListViewCaptureRetirementBestEffortAsync()
    {
        long deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.3);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            try { Win32TestDesktop.VerifyNoNativeCapture(); return; }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            await Task.Delay(ObservationInterval, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task WaitForSliderCaptureRetirementBestEffortAsync()
    {
        long deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.3);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            try
            {
                Win32TestDesktop.VerifyNoNativeCapture();
                return;
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            await Task.Delay(ObservationInterval, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task WaitForSliderReleaseAndValueAsync(string id, GubbTestControlState expected,
        TestingSliderActionTarget target, ActionAttempt attempt, CancellationToken token)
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
            if (observation is { Status: "ok", Window: { InputBlocked: false },
                Element: { } element, ControlState: { } state } && element.Kind == expectedKind)
            {
                if (state.Identity != expected.Identity || state.Attachment != expected.Attachment)
                    throw new InvalidOperationException("The exact slider changed before release was verified.");
                if (MatchesSliderValues(state, target, target.TargetValue)) return;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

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
            TestingSliderActionAdmission admission = RequireCurrentSliderCapture(observation,
                expectedState, continuation, endX, endY, thumbWidth);
            return admission;
        }
    }

    private async Task<TestingObservation> ObserveSliderActionAsync(string id, TestingSliderActionTarget target,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName,
            SliderActionTarget = target
        }, attempt, token, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The host does not support admitted Slider drag observation.");
        if (observation.Status == "ambiguous")
            throw new InvalidOperationException($"Slider ID '{id}' is ambiguous; no pointer event was sent. {observation.Detail}");
        return observation;
    }

    private static TestingSliderActionAdmission RequireAdmittedSlider(TestingObservation observation,
        GubbTestControlState expected, TestingSliderActionTarget target)
    {
        string expectedKind = target.OtherValue.HasValue ? "RangeSlider" : "Slider";
        if (observation is not { Status: "ok", Window: { Host: "Win32", InputBlocked: false },
            Element: { Enabled: true, Visible: true }, ControlState: { } state,
            ControlState.SliderAction: { Admitted: true } admission } ||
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

    private static TestingSliderActionAdmission RequireCurrentSliderCapture(TestingObservation observation,
        GubbTestControlState expected, TestingSliderActionTarget target, double endX, double endY, double thumbWidth)
    {
        string expectedKind = target.OtherValue.HasValue ? "RangeSlider" : "Slider";
        if (observation is not { Status: "ok", Window: { Host: "Win32", InputBlocked: true },
            Element: { Enabled: true, Visible: true }, ControlState: { } state,
            ControlState.SliderAction: { Status: "captured", Admitted: true, CaptureActive: true } admission } ||
            observation.Element!.Kind != expectedKind ||
            state.Identity != expected.Identity || state.Attachment != expected.Attachment ||
            state.WindowId != expected.WindowId || state.WindowRevision != observation.Window!.Revision ||
            admission.Identity != expected.Identity || admission.Attachment != expected.Attachment ||
            !MatchesSliderValues(state, target, admission.CurrentValue) ||
            admission.TargetValue != target.TargetValue ||
            admission.CaptureX is not { } captureX || !double.IsFinite(captureX) ||
            admission.CaptureY is not { } captureY || !double.IsFinite(captureY) ||
            admission.CaptureGeneration is not { } generation || generation <= 0 ||
            admission.EndX != endX || admission.EndY != endY)
            throw new InvalidOperationException($"The exact {expectedKind} capture or bounded destination changed. {observation.ControlState?.SliderAction?.Detail ?? observation.Detail ?? "No further pointer movement was sent."}");
        RequireSliderThumbAdmission(admission);
        if (admission.ThumbWidth != thumbWidth)
            throw new InvalidOperationException($"The exact {expectedKind} thumb width changed during capture; the drag cannot continue.");
        return admission;
    }

    private async Task<TestingObservation> ObserveValueControlAsync(string id, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest(id)
        {
            ControlStateProtocol = TestingProtocol.ControlStateProtocolName
        }, attempt, token, allowAmbiguous: true, recordText: false).ConfigureAwait(false);
        if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName)
            throw new NotSupportedException("The host does not support exact value-control state observation.");
        if (observation.Status == "ambiguous")
            throw new InvalidOperationException($"Value-control ID '{id}' is ambiguous; no key was sent. {observation.Detail}");
        return observation;
    }

    private static void RequireCurrentFocusedValueControl(TestingObservation observation, GubbTestControlState expected,
        string kind)
    {
        bool compositeEditor = kind is "NumericUpDown" or "DomainUpDown";
        if (observation is not { Status: "ok", Window: { Host: "Win32", InputBlocked: false, KeyboardFocused: true },
            Element: { Enabled: true } element, ControlState: { } state } || element.Kind != kind ||
            state.Identity != expected.Identity || state.Attachment != expected.Attachment ||
            state.WindowId != expected.WindowId || state.WindowRevision != observation.Window!.Revision ||
            !state.Enabled || !state.Visible ||
            (compositeEditor
                ? state.Value?.EditorFocused != true ||
                  kind == "DomainUpDown" && state.Value?.ContentRevision != expected.Value?.ContentRevision
                : !state.Focused))
            throw new InvalidOperationException($"The exact {kind} is no longer the focused, enabled input target; no key was sent.");
    }

    protected override async Task PressChordAsync(GubbTestChord chord, string? dialogToken, ActionAttempt attempt, CancellationToken token)
    {
        if (dialogToken is not null)
            _ = await ObserveAsync(new TestingRequest(), attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
        nint targetWindow = TargetWindow(dialogToken, attempt);
        nint ownerWindow = OwnerWindow(dialogToken, attempt);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token, ownerWindow).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "observe keyboard focus for chord" });
        while (true)
        {
            Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);
            TestingObservation latest = await ObserveAsync(new TestingRequest(), attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
            if (latest.Window is { InputBlocked: true })
                throw new InvalidOperationException("An active input owner or overlay blocked the ordinary keyboard route.");
            if (latest is { Status: "ok", Window.KeyboardFocused: true }) break;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with { Phase = "native keyboard chord" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(dialogToken, attempt);
            Win32TestDesktop.PressChord(targetWindow, processId, chord,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), ownerWindow);
        }
    }

    protected override async Task TypeTextAsync(string? id, string text, string? dialogToken, string? dialogPart,
        string? dialogLabel, ActionAttempt attempt, CancellationToken token)
    {
        bool allowComboBoxEditorKeyboard = attempt.ExactTarget?.ComboBoxOwner is not null;
        if (dialogToken is not null)
            _ = await ObserveAsync(new TestingRequest(), attempt, token, dialogToken: dialogToken).ConfigureAwait(false);
        else if (attempt.OwnedWindowScope is not null)
            _ = await ObserveAsync(new TestingRequest(), attempt, token, recordText: false).ConfigureAwait(false);
        nint targetWindow = TargetWindow(dialogToken, attempt);
        nint ownerWindow = OwnerWindow(dialogToken, attempt);
        await EnsureForegroundAsync(targetWindow, processId, attempt, token, ownerWindow).ConfigureAwait(false);
        TestingElement? initialTarget = null;
        TestingWindow? initialWindow = null;
        TestingTextEditorInputFocusState? initialEditorFocus = null;
        Win32TestDesktop.WindowGeometry? initialEditorNativeGeometry = null;
        TestingControlState? initialTextBoxState = null;
        Win32TestDesktop.WindowGeometry? initialTextBoxNativeGeometry = null;
        string? partIdentity = null;
        int offset = 0;
        bool validateEmptyText = text.Length == 0;
        while (offset < text.Length || validateEmptyText)
        {
            token.ThrowIfCancellationRequested();
            if (TargetWindow(dialogToken, attempt) != targetWindow)
                throw new InvalidOperationException("The native typing target changed while typing.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);
            Update(attempt, step => step with { Phase = "verify focused text control" });
            bool ordinaryEditorContinuation = dialogToken is null && dialogPart is null &&
                initialTarget?.Kind == "TextEditor" && offset > 0;
            bool discoveringOrdinaryTextBox = dialogToken is null && dialogPart is null &&
                initialTarget is null;
            bool readingOrdinaryTextBoxState = dialogToken is null && dialogPart is null &&
                initialTarget?.Kind == "TextBox";
            TestingRequest request = ordinaryEditorContinuation
                ? TextEditorDriverRequest(id!)
                : readingOrdinaryTextBoxState
                    ? new TestingRequest(id) { ControlStateProtocol = TestingProtocol.ControlStateProtocolName }
                    : attempt.ExactTarget is not null
                        ? new TestingRequest(id)
                        : ElementRequest(id!, dialogPart, dialogLabel, partIdentity);
            TestingObservation observation = await ObserveTargetAsync(request, attempt, token, recordText: false,
                dialogToken: dialogToken,
                allowComboBoxEditorKeyboard: allowComboBoxEditorKeyboard).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                bool layoutWaitAllowed = IsLayoutWait(observation);
                bool ordinaryInitialLayoutTransient = attempt.ExactTarget is null && offset == 0 &&
                    initialTarget is null && dialogToken is null && dialogPart is null && dialogLabel is null &&
                    IsInitialLayoutWait(observation, attempt.AnchoredPopupRootIdentity);
                bool exactInitialLayoutTransient = layoutWaitAllowed && attempt.ExactTarget is { } exactTarget && offset == 0 &&
                    initialTarget is null && dialogToken is null && dialogPart is null && dialogLabel is null &&
                    observation.ExactTargetProtocol == TestingProtocol.ExactTargetProtocolName &&
                    observation.ExactTarget == exactTarget;
                bool exactEditorLayoutTransient = layoutWaitAllowed && ordinaryEditorContinuation;
                if (ordinaryInitialLayoutTransient || exactInitialLayoutTransient)
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                if (exactEditorLayoutTransient)
                {
                    if (observation.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName ||
                        observation.TextEditorInputFocus is not { } transientFocus || initialEditorFocus is not { } expectedFocus ||
                        !SameTextEditorInputFocus(expectedFocus, transientFocus) || !transientFocus.Focused || transientFocus.IsReadOnly)
                        throw new InvalidOperationException($"{observation.Detail} The ordinary TextEditor no longer has the same writable focused editor identity and attachment; remaining text was not sent.");
                    if (TargetWindow(dialogToken, attempt) != targetWindow)
                        throw new InvalidOperationException($"{observation.Detail} The authorised Win32 target window changed; remaining text was not sent.");
                    Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);
                    if (initialEditorNativeGeometry is not { } expectedGeometry ||
                        Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != expectedGeometry)
                        throw new InvalidOperationException($"{observation.Detail} Native window geometry changed; remaining text was not sent.");
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                if (ordinaryEditorContinuation)
                    throw new InvalidOperationException($"The ordinary TextEditor continuation was refused by the host (status={observation.Status}, detail={observation.Detail ?? "none"}); remaining text was not sent.");
                if (readingOrdinaryTextBoxState && CanWaitForOrdinaryTextBoxState(observation, attempt.ExactTarget))
                {
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }
                if (readingOrdinaryTextBoxState)
                    throw new InvalidOperationException($"The ordinary TextBox continuation was refused by the host (status={observation.Status}, detail={observation.Detail ?? "none"}); remaining text was not sent.");
                string? generatedFilePickerTextId = dialogPart switch
                {
                    "FileName" => TestingProtocol.GeneratedDialogPartId("FileName"),
                    "FilePickerLocation" => TestingProtocol.GeneratedDialogPartId("FilePickerLocation"),
                    _ => null
                };
                bool scopedFilePickerTextRetry = offset > 0 && generatedFilePickerTextId is not null &&
                    id == generatedFilePickerTextId && dialogLabel is null && dialogToken is not null &&
                    observation.DialogProtocol == "gubb-dialog-v1" && observation.DialogToken == dialogToken &&
                    observation.DialogRole == GubbTestDialogRole.FilePicker.ToString();
                if (!scopedFilePickerTextRetry)
                    throw new InvalidOperationException("The requested text target was not ready for the next input batch.");
                if (observation.Window is { } transientWindow &&
                    (initialWindow is not { } priorWindow || !MatchesDialogWindow(dialogToken!, transientWindow) ||
                     transientWindow.InputBlocked || !transientWindow.KeyboardFocused ||
                     !SameGeometry(priorWindow, transientWindow)))
                    throw new InvalidOperationException("The scoped file-picker text field window changed while waiting to continue typing.");
                if (observation.Element is { } transientTarget &&
                    (initialTarget is not { } priorTarget || transientTarget.Id != id ||
                     transientTarget.Kind != "TextBox" || !transientTarget.Enabled || !transientTarget.Visible ||
                     !transientTarget.Focused || !SameTextTarget(priorTarget, transientTarget) ||
                     !SameTargetBounds(priorTarget, transientTarget)))
                    throw new InvalidOperationException("The scoped file-picker text field target changed while waiting to continue typing.");
                if (observation.Element is { } observedTarget)
                    partIdentity = CheckPartIdentity(dialogPart, partIdentity, observedTarget);
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            bool comboBoxKeyboardAdmitted = allowComboBoxEditorKeyboard &&
                observation.ComboBoxEditorKeyboardAdmitted == true;
            if (observation is not
                {
                    Status: "ok",
                    Window: { KeyboardFocused: true } observedWindow,
                    Element: { Enabled: true, Visible: true, Focused: true } target
                } || observedWindow.InputBlocked && !comboBoxKeyboardAdmitted)
                throw new InvalidOperationException("Typing requires the requested visible, enabled text control to retain keyboard focus and have an unblocked window route.");
            if (target.Kind is not ("TextBox" or "TextEditor"))
                throw new InvalidOperationException("Typing is supported only for a focused TextBox or TextEditor.");
            partIdentity = CheckPartIdentity(dialogPart, partIdentity, target);
            if (initialTarget is null)
            {
                initialTarget = target;
                initialWindow = observation.Window;
                if (discoveringOrdinaryTextBox && target.Kind == "TextBox")
                    continue;
            }
            else if (!SameTextTarget(initialTarget, target) ||
                (dialogPart is "FileName" or "FilePickerLocation") &&
                (initialWindow is null || !SameGeometry(initialWindow, observation.Window!) ||
                 !SameTargetBounds(initialTarget, target)))
                throw new InvalidOperationException("The requested text control changed while typing; remaining text was not sent.");

            bool ordinaryEditor = dialogToken is null && dialogPart is null && target.Kind == "TextEditor";
            bool ordinaryTextBox = dialogToken is null && dialogPart is null && target.Kind == "TextBox";
            if (ordinaryTextBox)
            {
                if (observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName ||
                    observation is not
                    {
                        Status: "ok",
                        Window: { Host: "Win32", Handle: not 0, KeyboardFocused: true } stateWindow,
                        Element: { Id: var stateId, Kind: "TextBox", Enabled: true, Visible: true, Focused: true } stateElement,
                        ControlState: { } state
                    } || stateWindow.InputBlocked && !(allowComboBoxEditorKeyboard &&
                        observation.ComboBoxEditorKeyboardAdmitted == true) ||
                    stateId != id || state.Identity <= 0 || state.Attachment <= 0 ||
                    !state.Enabled || !state.Visible || !state.Focused || state.TextReadOnly != false ||
                    state.WindowId != stateWindow.Id || state.WindowRevision != stateWindow.Revision ||
                    stateWindow.Handle != targetWindow.ToInt64() || initialWindow is not { } firstWindow ||
                    stateWindow.Id != firstWindow.Id || !SameGeometry(firstWindow, stateWindow) ||
                    initialTarget is null || !SameTextTarget(initialTarget, stateElement))
                    throw new InvalidOperationException($"The ordinary TextBox could not prove the same focused control identity, attachment and window epoch before input (status={observation.Status}, detail={observation.Detail ?? "identity unavailable"}); remaining text was not sent.");
                if (initialTextBoxState is { } previousState &&
                    (previousState.Identity != state.Identity || previousState.Attachment != state.Attachment ||
                     previousState.WindowId != state.WindowId || previousState.WindowRevision != state.WindowRevision))
                    throw new InvalidOperationException("The ordinary TextBox identity, attachment or window epoch changed between input batches; remaining text was not sent.");
                initialTextBoxState ??= state;
                Win32TestDesktop.WindowGeometry nativeGeometry = Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
                if (initialTextBoxNativeGeometry is { } previousGeometry && nativeGeometry != previousGeometry)
                    throw new InvalidOperationException("The ordinary TextBox native window geometry changed between input batches; remaining text was not sent.");
                initialTextBoxNativeGeometry ??= nativeGeometry;
            }
            if (ordinaryEditor)
            {
                TestingObservation editorObservation = ordinaryEditorContinuation
                    ? observation
                    : await ObserveTargetAsync(TextEditorDriverRequest(id), attempt, token, recordText: false).ConfigureAwait(false);
                if (editorObservation is not
                    {
                        Status: "ok",
                        Window: { Host: "Win32", Handle: not 0, InputBlocked: false, KeyboardFocused: true } editorWindow,
                        Element: { Kind: "TextEditor", Enabled: true, Visible: true, Focused: true } liveEditor,
                        TextEditorScroll: { ElementIdentity: > 0, ElementAttachment: > 0 } scroll,
                        TextEditorInputFocus: { ElementIdentity: > 0, ElementAttachment: > 0, Focused: true, IsReadOnly: false } editorFocus
                    } || editorObservation.TextEditorScrollProtocol != TestingProtocol.TextEditorScrollDriverProtocolName ||
                    initialWindow is null || initialTarget is null || editorWindow.Handle != targetWindow.ToInt64() ||
                    editorWindow.Id != initialWindow.Id || !SameGeometry(initialWindow, editorWindow) ||
                    liveEditor.Id != id || !SameTextTarget(initialTarget, liveEditor) || !SameTargetBounds(initialTarget, liveEditor) ||
                    scroll.ElementIdentity != editorFocus.ElementIdentity ||
                    scroll.ElementAttachment != editorFocus.ElementAttachment)
                    throw new InvalidOperationException($"The ordinary TextEditor could not re-admit the same focused editor and HWND before input (status={editorObservation.Status}, detail={editorObservation.Detail ?? "none"}); remaining text was not sent.");
                if (initialEditorFocus is { } previousFocus && !SameTextEditorInputFocus(previousFocus, editorFocus))
                    throw new InvalidOperationException("The ordinary TextEditor focus revision, identity, or attachment changed between input batches; remaining text was not sent.");
                initialEditorFocus ??= editorFocus;
                Win32TestDesktop.WindowGeometry nativeGeometry = Win32TestDesktop.ReadWindowGeometry(targetWindow, processId);
                if (initialEditorNativeGeometry is { } previousGeometry && nativeGeometry != previousGeometry)
                    throw new InvalidOperationException("The ordinary TextEditor native window geometry changed between input batches; remaining text was not sent.");
                initialEditorNativeGeometry ??= nativeGeometry;
            }

            if (offset < text.Length)
            {
                int count = allowComboBoxEditorKeyboard ? 1 : Math.Min(TextBatchCharacters, text.Length - offset);
                Update(attempt, step => step with { Phase = "native text input batch" });
                lock (InputGate)
                {
                    VerifyCanSendInput(token);
                    nint currentTargetWindow = TargetWindow(dialogToken, attempt);
                    if (ordinaryEditor && currentTargetWindow != targetWindow)
                        throw new InvalidOperationException("The authorised Win32 target window changed immediately before TextEditor input; remaining text was not sent.");
                    if (ordinaryTextBox && currentTargetWindow != targetWindow)
                        throw new InvalidOperationException("The authorised Win32 target window changed immediately before TextBox input; remaining text was not sent.");
                    if (ordinaryEditor && initialEditorNativeGeometry is { } expectedGeometry &&
                        Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != expectedGeometry)
                        throw new InvalidOperationException("The ordinary TextEditor native window geometry changed immediately before input; remaining text was not sent.");
                    if (ordinaryTextBox)
                    {
                        Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);
                        if (initialTextBoxNativeGeometry is { } expectedTextBoxGeometry &&
                            Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != expectedTextBoxGeometry)
                            throw new InvalidOperationException("The ordinary TextBox native window geometry changed immediately before input; remaining text was not sent.");
                    }
                    Win32TestDesktop.TypeTextBatch(targetWindow, processId, text, offset, count,
                        (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), ownerWindow);
                }
                offset += count;
            }
            validateEmptyText = false;
        }
    }

    internal static bool CanWaitForOrdinaryTextBoxState(TestingObservation observation,
        TestingExactTargetReference? expectedExactTarget)
    {
        if (observation.Status != "not-ready" ||
            observation.ControlStateProtocol != TestingProtocol.ControlStateProtocolName ||
            !IsLayoutWait(observation))
            return false;

        return expectedExactTarget is null ||
            observation.ExactTargetProtocol == TestingProtocol.ExactTargetProtocolName &&
            observation.ExactTarget == expectedExactTarget;
    }

    protected override async Task WheelFilePickerRowCoreAsync(string id, string dialogToken, string exactLabel,
        int detents, ActionAttempt attempt, CancellationToken token)
    {
        if (!MatchesDialogRole(dialogToken, "FilePicker"))
            throw new InvalidOperationException("The current scoped child is not a file picker.");
        ClickAdmission admission = await PrepareClickAdmissionAsync(id, dialogToken, "FileRow", exactLabel,
            attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "native file-list vertical wheel" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(dialogToken, attempt) != admission.TargetWindow ||
                Win32TestDesktop.GetClickPoint(admission.Window, processId, admission.Point.LogicalX,
                    admission.Point.LogicalY, admission.OwnerWindow) != admission.Point)
                throw new InvalidOperationException("The file-picker row or native hit point changed before wheel insertion.");
            Win32TestDesktop.Wheel(admission.TargetWindow, processId, admission.Point.Screen, horizontal: false,
                detents, (attempted, inserted) => RecordInsertion(attempt, attempted, inserted), admission.OwnerWindow);
        }
    }

    protected override async Task PressMenuEscapeAsync(TestingMenuSnapshot expected, string? dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        nint targetWindow = TargetWindow(dialogToken, attempt);
        nint ownerWindow = OwnerWindow(dialogToken, attempt);
        Update(attempt, step => step with { Phase = "verify native target for menu Escape" });
        Win32TestDesktop.VerifyForeground(targetWindow, processId, ownerWindow);
        TestingObservation current = await ReadMenuObservationAsync(attempt, token, dialogToken).ConfigureAwait(false);
        bool isHeaderlessMenu = expected.HeaderId is null;
        if (!SameMenu(current.Menu, expected) || current.Menu is not { EscapeAdmission: true } currentMenu ||
            current.Window is not { KeyboardFocused: true } currentWindow || currentWindow.Handle != (long)targetWindow ||
            (isHeaderlessMenu && currentMenu.HeaderId is not null))
            throw new InvalidOperationException("The verified menu or native keyboard focus changed before Escape.");
        Update(attempt, step => step with { Phase = "native Escape key press" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            _ = TargetWindow(dialogToken, attempt);
            Action<int, int> recordInsertion =
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted);
            if (isHeaderlessMenu)
                Win32TestDesktop.PressMenuKey(targetWindow, processId, 0x1B, recordInsertion, ownerWindow);
            else
                Win32TestDesktop.Press(targetWindow, processId, 0x1B, recordInsertion, ownerWindow);
        }
    }

    protected override async Task OpenMenuByKeyboardCoreAsync(string headerId, long registrationId, long attachment,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation initial = await ObserveAsync(new TestingRequest(headerId), attempt, token,
            allowBlocked: true, recordText: false).ConfigureAwait(false);
        TestingWindow initialWindow = RequireRegisteredMenuBarHeader(initial, headerId, registrationId, attachment,
            requireModeAdmission: false);
        nint targetWindow = TargetWindow(null, attempt);
        if (targetWindow == 0 || (long)targetWindow != initialWindow.Handle)
            throw new InvalidOperationException("The registered menu header is not in the authenticated Win32 main window.");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);
        TestingObservation exact = await ObserveAsync(new TestingRequest(headerId), attempt, token,
            allowBlocked: true, recordText: false).ConfigureAwait(false);
        TestingWindow exactWindow = RequireRegisteredMenuBarHeader(exact, headerId, registrationId, attachment,
            requireModeAdmission: false);
        if (exactWindow.Handle != initialWindow.Handle)
            throw new InvalidOperationException("The registered menu header or Win32 window changed before F10 input.");

        void SendKey(ushort virtualKey, string phase)
        {
            Update(attempt, step => step with { Phase = phase });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != targetWindow)
                    throw new InvalidOperationException("The authenticated Win32 window changed before menu-bar key input.");
                Win32TestDesktop.VerifyForeground(targetWindow, processId);
                Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
                Win32TestDesktop.Press(targetWindow, processId, virtualKey,
                    (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            }
        }

        SendKey(0x79, "native unmodified menu-bar F10");

        TestingWindow modeWindow;
        while (true)
        {
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
            TestingObservation observation = await ObserveAsync(new TestingRequest(headerId), attempt, token,
                allowBlocked: true, recordText: false).ConfigureAwait(false);
            if ((observation.Status is "ok" or "blocked") && observation.Element is { MenuBarModeKeyAdmitted: true })
            {
                modeWindow = RequireRegisteredMenuBarHeader(observation, headerId, registrationId, attachment,
                    requireModeAdmission: true);
                break;
            }
            if (observation.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"F10 did not enter current menu-bar mode: {observation.Status}. {observation.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        Win32TestDesktop.VerifyKeyboardTarget(targetWindow, processId);
        TestingObservation modeExact = await ObserveAsync(new TestingRequest(headerId), attempt, token,
            allowBlocked: true, recordText: false).ConfigureAwait(false);
        TestingWindow exactModeWindow = RequireRegisteredMenuBarHeader(modeExact, headerId, registrationId, attachment,
            requireModeAdmission: true);
        if (exactModeWindow.Handle != modeWindow.Handle || exactModeWindow.Handle != initialWindow.Handle)
            throw new InvalidOperationException("The authenticated Win32 menu-bar mode changed before Down input.");

        SendKey(0x28, "native registered menu-bar Down");
    }

    protected override async Task PressMenuKeyCoreAsync(TestingMenuSnapshot expected, GubbTestKey key,
        string exactRowLabel, ActionAttempt attempt, CancellationToken token)
    {
        ushort virtualKey = key switch
        {
            GubbTestKey.Down => 0x28,
            GubbTestKey.Enter => 0x0D,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        bool requireSelected = key == GubbTestKey.Enter;
        TestingObservation initial = await ReadMenuObservationAsync(attempt, token).ConfigureAwait(false);
        if (initial is not { Status: "ok", Window: { Handle: not 0, KeyboardFocused: true } window } ||
            !HasHeaderlessMenuAction(initial.Menu, expected, exactRowLabel, requireSelected))
            throw new InvalidOperationException("The expected headerless menu row has no current Win32 keyboard admission.");

        nint targetWindow = TargetWindow(null, attempt);
        if (targetWindow == 0 || targetWindow != WindowHandle || (long)targetWindow != window.Handle)
            throw new InvalidOperationException("The headerless menu is not in the authenticated Win32 window.");
        await EnsureForegroundAsync(targetWindow, processId, attempt, token).ConfigureAwait(false);

        TestingObservation exact = await ReadMenuObservationAsync(attempt, token).ConfigureAwait(false);
        if (exact is not { Status: "ok", Window: { Handle: not 0, KeyboardFocused: true } exactWindow } ||
            exactWindow.Handle != window.Handle ||
            !HasHeaderlessMenuAction(exact.Menu, expected, exactRowLabel, requireSelected))
            throw new InvalidOperationException("The expected menu or selected row changed before Win32 keyboard input.");

        Update(attempt, step => step with { Phase = $"native headerless menu {key}" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow)
                throw new InvalidOperationException("The authenticated Win32 window changed before menu keyboard input.");
            Win32TestDesktop.PressMenuKey(targetWindow, processId, virtualKey,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        while (true)
        {
            TestingObservation after = await ReadMenuObservationAsync(attempt, token).ConfigureAwait(false);
            if (after.Menu is { } current && !SameMenuIdentity(current, expected))
                throw new InvalidOperationException("A different menu replaced the expected headerless menu during keyboard input.");
            if (key == GubbTestKey.Down && HasHeaderlessMenuAction(after.Menu, expected, exactRowLabel, requireSelected: true))
                return;
            if (key == GubbTestKey.Enter && after.Menu is null &&
                after.Window is { Handle: var afterHandle, InputBlocked: false, KeyboardFocused: true } && afterHandle == window.Handle)
                return;
            if (after.Status is not ("ok" or "not-ready"))
                throw new InvalidOperationException($"Win32 menu key confirmation returned '{after.Status}'. {after.Detail}");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override async Task WheelMenuCoreAsync(TestingMenuSnapshot expected, GubbTestMenuRow anchor,
        int detents, ActionAttempt attempt, CancellationToken token)
    {
        TestingMenuActionTarget target = anchor.ActionTarget ??
            throw new InvalidOperationException("The anchor row has no current registered menu identity.");
        if (!string.Equals(expected.HeaderId, target.HeaderId, StringComparison.Ordinal) ||
            expected.SessionVersion != target.SessionVersion || expected.OperationSerial != target.OperationSerial ||
            expected.HeaderRegistrationId != target.RegistrationId || expected.HeaderAttachment != target.Attachment ||
            target.Level is not (0 or 1))
            throw new InvalidOperationException("The wheel anchor does not belong to the supplied registered menu snapshot.");

        Update(attempt, step => step with { Phase = "verify current registered menu pane" });
        TestingObservation initial = await ObserveAsync(new TestingRequest { MenuProtocol = TestingProtocol.MenuV2 },
            attempt, token).ConfigureAwait(false);
        if (initial is not { Status: "ok", Menu: { } menu, Window: { } initialWindow } ||
            !SameMenuIdentity(menu, expected) || !SameMenuPanePath(menu, expected) || !HasAnchor(menu, target))
            throw new InvalidOperationException("The registered menu or expected popup pane changed before wheel admission.");

        var candidateTarget = target with { ExpectedPlacement = null, X = null, Y = null };
        Update(attempt, step => step with { Phase = "admit committed menu viewport hit" });
        TestingObservation candidate = await ObserveAsync(new TestingRequest
        {
            MenuProtocol = TestingProtocol.MenuV2,
            MenuActionTarget = candidateTarget
        }, attempt, token).ConfigureAwait(false);
        if (candidate is not { Status: "ok", Menu: { ActionAdmission: { CandidateReady: true, Placement: { } placement } } candidateMenu,
            Window: { } candidateWindow } || !SameMenuIdentity(candidateMenu, expected) ||
            !SameMenuPanePath(candidateMenu, expected) || !HasAnchor(candidateMenu, target) ||
            !placement.FullyVisible || placement.HitX is not double hitX || placement.HitY is not double hitY ||
            !double.IsFinite(placement.ClipLeft) || !double.IsFinite(placement.ClipTop) ||
            !double.IsFinite(placement.ClipWidth) || placement.ClipWidth <= 0 ||
            !double.IsFinite(placement.ClipHeight) || placement.ClipHeight <= 0 ||
            !SameGeometry(initialWindow, candidateWindow) || candidateWindow.Handle != initialWindow.Handle)
            throw new InvalidOperationException(candidate.Menu?.ActionAdmission?.Detail ??
                "The current menu row has no fully committed hit inside its popup viewport clip.");

        nint targetWindow = TargetWindow(null, attempt);
        if (targetWindow == 0 || targetWindow != WindowHandle || (long)targetWindow != candidateWindow.Handle)
            throw new InvalidOperationException("The selected native window changed before menu wheel input.");
        Win32TestDesktop.VerifyForeground(targetWindow, processId);
        Update(attempt, step => step with { Phase = "map and move to committed menu viewport hit" });
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(candidateWindow, processId, hitX, hitY);
        Update(attempt, step => step with { LogicalHitX = point.LogicalX, LogicalHitY = point.LogicalY,
            ScreenHitX = point.Screen.X, ScreenHitY = point.Screen.Y, TargetLeft = placement.Left,
            TargetTop = placement.Top, TargetWidth = placement.Width, TargetHeight = placement.Height });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow) throw new InvalidOperationException("The selected native window changed before pointer movement.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            if (Win32TestDesktop.GetClickPoint(candidateWindow, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The native menu viewport moved before pointer movement.");
            Win32TestDesktop.MovePointer(targetWindow, processId, point.Screen);
        }

        Update(attempt, step => step with { Phase = "recheck menu pane and native pointer hit" });
        TestingWindow confirmedWindow;
        while (true)
        {
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            TestingObservation exact = await ObserveAsync(new TestingRequest
            {
                MenuProtocol = TestingProtocol.MenuV2,
                MenuActionTarget = target with { ExpectedPlacement = placement, X = point.LogicalX, Y = point.LogicalY }
            }, attempt, token).ConfigureAwait(false);
            if (exact.Menu is { } currentMenu &&
                (!SameMenuIdentity(currentMenu, expected) || !SameMenuPanePath(currentMenu, expected) || !HasAnchor(currentMenu, target)))
                throw new InvalidOperationException("The registered menu pane changed after pointer movement.");
            if (exact.Window is { } observedWindow &&
                (!SameGeometry(candidateWindow, observedWindow) || observedWindow.Handle != candidateWindow.Handle))
                throw new InvalidOperationException("The native window geometry or handle changed after pointer movement.");
            if (exact is { Status: "ok", Menu: { ActionAdmission: { Admitted: true } } current,
                Window: { } currentWindow } && SameMenuIdentity(current, expected) &&
                SameMenuPanePath(current, expected) && HasAnchor(current, target) &&
                currentWindow.PointerX == point.LogicalX && currentWindow.PointerY == point.LogicalY)
            {
                confirmedWindow = currentWindow;
                break;
            }
            if (exact.Status is not ("not-ready" or "ok"))
                throw new InvalidOperationException(exact.Menu?.ActionAdmission?.Detail ??
                    "The native pointer is not admitted by the expected registered menu pane.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        Update(attempt, step => step with { Phase = "insert one native vertical wheel event" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != targetWindow)
                throw new InvalidOperationException("The selected native window changed before wheel insertion.");
            Win32TestDesktop.VerifyForeground(targetWindow, processId);
            if (Win32TestDesktop.GetClickPoint(confirmedWindow, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The native menu viewport moved before wheel insertion.");
            Win32TestDesktop.Wheel(targetWindow, processId, point.Screen, horizontal: false, detents,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        Update(attempt, step => step with { Phase = "verify the same registered menu pane after wheel" });
        while (true)
        {
            TestingObservation after = await ObserveAsync(new TestingRequest { MenuProtocol = TestingProtocol.MenuV2 },
                attempt, token).ConfigureAwait(false);
            if (after.Menu is { } current &&
                (!SameMenuIdentity(current, expected) || !SameMenuPanePath(current, expected)))
                throw new InvalidOperationException("The registered menu or popup pane changed during wheel input.");
            if (after is { Status: "ok", Menu: { } sameMenu, Window: { } afterWindow } &&
                SameMenuIdentity(sameMenu, expected) && SameMenuPanePath(sameMenu, expected) &&
                afterWindow.Handle == confirmedWindow.Handle && SameGeometry(confirmedWindow, afterWindow)) return;
            if (after.Status is not ("not-ready" or "ok"))
                throw new InvalidOperationException("The registered menu pane was not retained after wheel input.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static bool HasAnchor(TestingMenuSnapshot menu, TestingMenuActionTarget target) =>
        menu.Rows.Any(row => row.Level == target.Level && row.Index == target.Index && row.Label == target.Label &&
            row.Kind == target.Kind && row.PaneGeneration == target.PaneGeneration &&
            row.PaneOpenerIndex == target.PaneOpenerIndex);

    private static bool SameMenuPanePath(TestingMenuSnapshot current, TestingMenuSnapshot expected) =>
        current.HasOpenSubmenu == expected.HasOpenSubmenu && current.ChildGeneration == expected.ChildGeneration &&
        current.ChildOpenerIndex == expected.ChildOpenerIndex;

    protected override async Task<GubbTestMenuActionOutcome> ActivateMenuRowCoreAsync(string headerId, string? exactLabel,
        GubbTestMenuRow? requestedRow, ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "read current registered menu rows" });
        TestingObservation initialObservation = await ObserveAsync(new TestingRequest { MenuProtocol = TestingProtocol.MenuV2 },
            attempt, token).ConfigureAwait(false);
        if (initialObservation.MenuProtocol != TestingProtocol.MenuV2)
            return GubbTestMenuActionOutcome.Unsupported;
        if (initialObservation is not { Status: "ok", Menu: { } menu, Window: { } initialWindow } ||
            !string.Equals(menu.HeaderId, headerId, StringComparison.Ordinal) || menu.HeaderRegistrationId is null ||
            menu.HeaderAttachment is null)
            throw new InvalidOperationException("The requested header does not own a stable open menu.");

        TestingMenuRow selected;
        if (requestedRow is null)
        {
            TestingMenuRow[] matches = menu.Rows.Where(item => string.Equals(item.Label, exactLabel, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException(matches.Length == 0
                    ? "No visible menu row has the exact requested label."
                    : "The exact requested label occurs in more than one visible menu row.");
            selected = matches[0];
        }
        else
        {
            selected = menu.Rows.FirstOrDefault(item => item.Level == requestedRow.Level && item.Index == requestedRow.Index)
                ?? throw new InvalidOperationException("The supplied row is not in the current menu snapshot.");
            if (requestedRow.ActionTarget is not { } supplied || supplied.HeaderId != headerId ||
                supplied.SessionVersion != menu.SessionVersion || supplied.OperationSerial != menu.OperationSerial ||
                supplied.RegistrationId != menu.HeaderRegistrationId || supplied.Attachment != menu.HeaderAttachment ||
                supplied.Level != selected.Level || supplied.Index != selected.Index || supplied.Label != selected.Label ||
                supplied.Kind != selected.Kind || supplied.PaneGeneration != selected.PaneGeneration ||
                supplied.PaneOpenerIndex != selected.PaneOpenerIndex || supplied.ChildGeneration != menu.ChildGeneration ||
                supplied.ChildOpenerIndex != menu.ChildOpenerIndex || supplied.HasOpenSubmenu != menu.HasOpenSubmenu)
                throw new InvalidOperationException("The supplied row does not belong to the current menu snapshot.");
        }
        if (!selected.Enabled || selected.Kind == "separator" || selected.PaneGeneration is null || selected.PaneOpenerIndex is null)
            throw new InvalidOperationException("The selected menu row is disabled, a separator or lacks a current pane identity.");

        var target = new TestingMenuActionTarget(headerId, menu.SessionVersion, menu.OperationSerial,
            menu.HeaderRegistrationId.Value, menu.HeaderAttachment.Value, selected.Level, selected.Index,
            selected.Label, selected.Kind, selected.PaneGeneration.Value, selected.PaneOpenerIndex.Value,
            menu.ChildGeneration, menu.ChildOpenerIndex, menu.HasOpenSubmenu, null, null, null);
        Update(attempt, step => step with { Phase = "query selected row geometry" });
        TestingObservation candidate = await ObserveAsync(new TestingRequest { MenuProtocol = TestingProtocol.MenuV2,
            MenuActionTarget = target }, attempt, token).ConfigureAwait(false);
        if (candidate is not { Status: "ok", Menu: { ActionAdmission: { CandidateReady: true, Placement: { } placement } }, Window: { } candidateWindow } ||
            !SameMenuIdentity(candidate.Menu, menu) || !placement.FullyVisible || placement.HitX is not double hitX || placement.HitY is not double hitY)
            throw new InvalidOperationException(candidate.Menu?.ActionAdmission?.Detail ?? "The selected row is clipped, disabled, occluded or no longer current.");
        if (!SameGeometry(initialWindow, candidateWindow))
            throw new InvalidOperationException("The native window geometry changed before row activation.");

        await EnsureForegroundAsync(WindowHandle, processId, attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "map and move to committed row" });
        Win32TestDesktop.ClickPoint point = Win32TestDesktop.GetClickPoint(candidateWindow, processId, hitX, hitY);
        Update(attempt, step => step with { LogicalHitX = point.LogicalX, LogicalHitY = point.LogicalY,
            ScreenHitX = point.Screen.X, ScreenHitY = point.Screen.Y, TargetLeft = placement.Left,
            TargetTop = placement.Top, TargetWidth = placement.Width, TargetHeight = placement.Height });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != WindowHandle)
                throw new InvalidOperationException("The selected native window changed before menu pointer movement.");
            Win32TestDesktop.VerifyForeground(WindowHandle, processId);
            if (Win32TestDesktop.GetClickPoint(candidateWindow, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The native menu row moved before pointer movement.");
            Win32TestDesktop.MovePointer(WindowHandle, processId, point.Screen);
        }

        Update(attempt, step => step with { Phase = "recheck exact row and popup hit after pointer move" });
        TestingWindow confirmedWindow;
        while (true)
        {
            Win32TestDesktop.VerifyPointerAt(WindowHandle, processId, point.Screen);
            var finalTarget = target with { ExpectedPlacement = placement, X = point.LogicalX, Y = point.LogicalY };
            TestingObservation exact = await ObserveAsync(new TestingRequest { MenuProtocol = TestingProtocol.MenuV2,
                MenuActionTarget = finalTarget }, attempt, token).ConfigureAwait(false);
            if (exact.Window is { } observedWindow && (observedWindow.Handle != candidateWindow.Handle ||
                !SameGeometry(candidateWindow, observedWindow)))
                throw new InvalidOperationException("Window content geometry or DPI changed after the menu row was selected.");
            if (selected.Kind == "submenu" && exact is
                { Status: "ok", Menu: { } hoveredMenu, Window: { } hoveredWindow } &&
                SameMenuIdentity(hoveredMenu, menu) && HasAnchor(hoveredMenu, target) &&
                hoveredMenu.HasOpenSubmenu && hoveredMenu.ChildOpenerIndex == selected.Index &&
                hoveredMenu.ChildGeneration > menu.ChildGeneration &&
                hoveredWindow.Handle == candidateWindow.Handle && SameGeometry(candidateWindow, hoveredWindow) &&
                hoveredWindow.PointerX == point.LogicalX && hoveredWindow.PointerY == point.LogicalY)
                return GubbTestMenuActionOutcome.SubmenuOpened;
            string observedPoint = exact.Window is { } pointerWindow
                ? $"{pointerWindow.PointerX?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"},{pointerWindow.PointerY?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}"
                : "unavailable";
            string admissionStatus = exact.Menu?.ActionAdmission switch
            {
                { Admitted: true } => "admitted",
                { AwaitingPointer: true } => "awaiting-pointer",
                { CandidateReady: true } => "candidate",
                null => "missing",
                _ => "refused"
            };
            string receipt = $"menu={headerId}; session={target.SessionVersion}; op={target.OperationSerial}; " +
                $"pane={target.Level}:{target.PaneGeneration}/{target.PaneOpenerIndex}; row={target.Index}:{target.Label}; " +
                $"observedMenu={exact.Menu?.HeaderId ?? "none"}; observedSession={exact.Menu?.SessionVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; " +
                $"observedOp={exact.Menu?.OperationSerial.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; " +
                $"observedChild={exact.Menu?.ChildGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}/{exact.Menu?.ChildOpenerIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; " +
                $"revision={exact.Window?.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; " +
                $"pointer={observedPoint}; status={exact.Status}/{admissionStatus}; " +
                $"detail={exact.Menu?.ActionAdmission?.Detail ?? exact.Detail ?? "none"}";
            if (receipt.Length > MaximumMenuAdmissionReceiptLength)
                receipt = receipt[..MaximumMenuAdmissionReceiptLength];
            Update(attempt, step => step with
            {
                ObservedText = CleanNullable(receipt)
            });
            if (exact is { Status: "ok", Menu: { ActionAdmission: { Admitted: true } } currentMenu,
                Window: { } currentWindow } && SameMenuIdentity(currentMenu, menu) &&
                SameMenuPanePath(currentMenu, menu) && HasAnchor(currentMenu, target) &&
                currentWindow.Handle == candidateWindow.Handle && SameGeometry(candidateWindow, currentWindow) &&
                currentWindow.PointerX == point.LogicalX && currentWindow.PointerY == point.LogicalY)
            {
                confirmedWindow = currentWindow;
                break;
            }
            if (exact.Status == "ok" && exact.Menu is { ActionAdmission.AwaitingPointer: true } pendingMenu &&
                SameMenuIdentity(pendingMenu, menu) && SameMenuPanePath(pendingMenu, menu) && HasAnchor(pendingMenu, target))
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (exact.Status != "not-ready")
                throw new InvalidOperationException(exact.Menu?.ActionAdmission?.Detail ?? "The verified menu row or popup route changed before input.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }

        Update(attempt, step => step with { Phase = "native menu-row click" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            if (TargetWindow(null, attempt) != WindowHandle)
                throw new InvalidOperationException("The selected native window changed before menu-row click.");
            Win32TestDesktop.VerifyPointerAt(WindowHandle, processId, point.Screen);
            if (Win32TestDesktop.GetClickPoint(confirmedWindow, processId, point.LogicalX, point.LogicalY) != point)
                throw new InvalidOperationException("The native client window moved before the menu-row click.");
            Win32TestDesktop.Click(WindowHandle, processId, point.Screen,
                (attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }

        Update(attempt, step => step with { Phase = "observe committed menu outcome" });
        while (true)
        {
            TestingObservation after = await ObserveAsync(new TestingRequest { MenuProtocol = TestingProtocol.MenuV2 }, attempt, token)
                .ConfigureAwait(false);
            if (after.Status == "ok" && after.Menu is null)
                return GubbTestMenuActionOutcome.PopupRetired;
            if (selected.Kind == "submenu")
            {
                if (after.Menu is { } opened && SameMenuIdentity(opened, menu) && opened.HasOpenSubmenu &&
                    opened.ChildOpenerIndex == selected.Index && opened.ChildGeneration > menu.ChildGeneration)
                    return GubbTestMenuActionOutcome.SubmenuOpened;
                if (after.Menu is { } replaced && !SameMenuIdentity(replaced, menu))
                    return GubbTestMenuActionOutcome.PopupReplaced;
                if (after.Menu is { } changedPath && SameMenuIdentity(changedPath, menu) &&
                    (changedPath.HasOpenSubmenu != menu.HasOpenSubmenu || changedPath.ChildGeneration != menu.ChildGeneration ||
                        changedPath.ChildOpenerIndex != menu.ChildOpenerIndex))
                    return GubbTestMenuActionOutcome.PopupReplaced;
            }
            else
            {
                if (after.Menu is { } replaced && !SameMenuIdentity(replaced, menu))
                    return GubbTestMenuActionOutcome.PopupReplaced;
                if (after.Menu is { } changedPath && SameMenuIdentity(changedPath, menu) &&
                    (changedPath.HasOpenSubmenu != menu.HasOpenSubmenu || changedPath.ChildGeneration != menu.ChildGeneration ||
                        changedPath.ChildOpenerIndex != menu.ChildOpenerIndex))
                    return GubbTestMenuActionOutcome.PopupReplaced;
            }
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private static bool SameMenu(TestingMenuSnapshot? current, TestingMenuSnapshot expected) => current is not null &&
        current.HeaderId == expected.HeaderId && current.SessionVersion == expected.SessionVersion &&
        current.OperationSerial == expected.OperationSerial && current.HeaderRegistrationId == expected.HeaderRegistrationId &&
        current.HeaderAttachment == expected.HeaderAttachment && !current.HasOpenSubmenu;

    private static bool SameMenuIdentity(TestingMenuSnapshot? current, TestingMenuSnapshot expected) => current is not null &&
        current.HeaderId == expected.HeaderId && current.SessionVersion == expected.SessionVersion &&
        current.OperationSerial == expected.OperationSerial && current.HeaderRegistrationId == expected.HeaderRegistrationId &&
        current.HeaderAttachment == expected.HeaderAttachment;

    protected override async Task<TestingObservation> ExchangeAsync(TestingRequest request, CancellationToken token)
    {
        await TestingProtocol.WriteAsync(pipe, request, token).ConfigureAwait(false);
        return await TestingProtocol.ReadAsync<TestingObservation>(pipe, token).ConfigureAwait(false);
    }

    protected override void VerifyDialogSelection(string token, TestingObservation observation)
    {
        TestingWindow window = observation.Window ??
            throw new InvalidOperationException("The selected dialog did not include its native window.");
        if (window.Host != "Win32" || window.Handle == 0 || WindowHandle == 0)
            throw new InvalidOperationException("The selected dialog is not a bound Win32 window.");
        _dialogRoutes[token] = Win32TestDesktop.VerifyOwnedChildWindow(
            checked((nint)window.Handle), WindowHandle, processId, null, null);
    }

    protected override async Task<GubbTestOwnedDialogInputFacts> ReadOwnedDialogInputFactsCoreAsync(
        string dialogToken, ActionAttempt attempt, CancellationToken token)
    {
        nint childWindow = DialogHandle(dialogToken);
        nint ownerWindow = OwnerWindowHandle;
        if (!_dialogRoutes.TryGetValue(dialogToken, out var expectedRoute) || TargetWindow(dialogToken, attempt) != childWindow)
            throw new InvalidOperationException("The selected message-box route is stale or unverified.");

        TestingObservation ownerObservation = await ObserveAsync(new TestingRequest(), attempt, token,
            recordText: false, allowBlocked: true).ConfigureAwait(false);
        if (ownerObservation.Window is { } observedOwner)
            Update(attempt, step => step with
            {
                ObservedText = CleanNullable($"ownerStatus={ownerObservation.Status}; ownerInputBlocked={observedOwner.InputBlocked}; " +
                    $"owner={observedOwner.Id}/{observedOwner.Handle:X}; detail={ownerObservation.Detail ?? "none"}"),
                Error = ownerObservation.Status == "blocked" ? CleanNullable(ownerObservation.Detail) : step.Error
            });
        if (ownerObservation is not { Status: "ok" or "blocked", Window: { Host: "Win32", Handle: not 0 } owner } ||
            owner.Handle != ownerWindow || WindowInfo is not { } knownOwner ||
            owner.Id != knownOwner.Id || owner.Handle != knownOwner.Handle)
            throw new InvalidOperationException("The message-box owner observation changed its bound Win32 window.");

        (bool childEnabled, bool ownerEnabled, uint childThreadId, uint ownerThreadId) =
            Win32TestDesktop.ReadOwnedChildEnabledState(childWindow, ownerWindow, processId,
                expectedRoute.ChildThreadId, expectedRoute.OwnerThreadId);
        return new GubbTestOwnedDialogInputFacts(childWindow, ownerWindow, childEnabled, ownerEnabled,
            owner.InputBlocked, childThreadId, ownerThreadId);
    }

    protected override void OnDialogRetired(string token) => _dialogRoutes.Remove(token);
    protected override void OnDialogSuperseded(string token) => _dialogRoutes.Remove(token);

    private nint OwnerWindow(string? dialogToken, ActionAttempt attempt)
    {
        if (dialogToken is not null) return WindowHandle;
        if (attempt.OwnedWindowOwnerTarget) return 0;
        if (attempt.OwnedWindowScope?.OwnerHandle is long ownerHandle && ownerHandle > 0)
            return checked((nint)ownerHandle);
        return 0;
    }

    private nint TargetWindow(string? dialogToken, ActionAttempt? attempt = null)
    {
        if (attempt?.OwnedWindowScope is { } ownedScope)
        {
            if (dialogToken is not null || ownedScope.Handle is not long childWindow || childWindow == 0 ||
                ownedScope.OwnerHandle is not long ownerWindow || ownerWindow != (long)WindowHandle)
                throw new InvalidOperationException("The scoped owned window does not have the pinned Win32 child and owner HWNDs.");
            nint pinnedChild = checked((nint)childWindow);
            nint pinnedOwner = checked((nint)ownerWindow);
            Win32TestDesktop.VerifyOwnedChildWindow(pinnedChild, pinnedOwner, processId);
            return attempt.OwnedWindowOwnerTarget ? pinnedOwner : pinnedChild;
        }
        if (dialogToken is null) return WindowHandle;
        nint child = DialogHandle(dialogToken);
        if (!_dialogRoutes.TryGetValue(dialogToken, out var expected))
            throw new InvalidOperationException("The scoped dialog native route was not verified.");
        _ = Win32TestDesktop.VerifyOwnedChildWindow(child, WindowHandle, processId,
            expected.ChildThreadId, expected.OwnerThreadId);
        return child;
    }

    protected override void ObserveWindow(TestingRequest request, TestingObservation observation)
    {
        if (observation.Window is not { } window) return;
        if (request.OwnedWindow is { } ownedRequest)
        {
            if (ownedRequest.Operation == "scope")
            {
                if (ownedRequest.Handle is not long expectedHandle || ownedRequest.OwnerHandle is not long expectedOwnerHandle ||
                    window.Host != "Win32" || window.Handle != expectedHandle || WindowHandle != expectedOwnerHandle)
                    throw new InvalidOperationException("The owned-window observation changed its pinned Win32 HWND or owner.");
                Win32TestDesktop.VerifyOwnedChildWindow(checked((nint)expectedHandle), checked((nint)expectedOwnerHandle), processId);
            }
            else if (ownedRequest.Operation == "owner")
            {
                if (ownedRequest.Handle is not long expectedChildHandle || ownedRequest.OwnerHandle is not long expectedOwnerHandle ||
                    window.Host != "Win32" || window.Handle != expectedOwnerHandle || WindowHandle != expectedOwnerHandle)
                    throw new InvalidOperationException("The owned-window owner observation changed its pinned owner HWND or child pair.");
                Win32TestDesktop.VerifyOwnedChildWindow(checked((nint)expectedChildHandle), checked((nint)expectedOwnerHandle), processId);
            }
            return;
        }
        if (request.DialogToken is { } dialogToken)
        {
            if (window.Host != "Win32" || window.Handle == 0 || !MatchesDialogWindow(dialogToken, window))
                throw new InvalidOperationException("The scoped dialog observation changed its exact child identity.");
            _ = TargetWindow(dialogToken);
            return;
        }
        if (window.Host != "Win32" || window.Handle == 0 || (_initialWindow is { } initial &&
            (initial.Handle != window.Handle || initial.Id != window.Id)))
            throw new InvalidOperationException("The observation window changed or is not a bound Win32 window.");
        SaveWindowInfo(window, checked((nint)window.Handle), processId);
    }

    private GubbTestWindowGeometry ToWindowGeometry(TestingWindow window)
    {
        if (window.Host != "Win32" || window.Handle == 0 ||
            _initialWindow is not { } initial || window.Id != initial.Id || window.Handle != initial.Handle)
            throw new InvalidOperationException("Window geometry did not retain the exact authenticated main HWND.");
        Win32TestDesktop.WindowGeometry native = Win32TestDesktop.ReadWindowGeometry(checked((nint)window.Handle), processId);
        if (native.ClientWidth != window.PixelWidth || native.ClientHeight != window.PixelHeight ||
            native.Dpi / 96d != window.Scale || !double.IsFinite(window.ContentWidth) ||
            !double.IsFinite(window.ContentHeight) || window.ContentWidth <= 0 || window.ContentHeight <= 0 ||
            window.PixelWidth <= 0 || window.PixelHeight <= 0 || window.Revision < 0)
            throw new InvalidOperationException("The host projection does not match the exact HWND/PID client geometry.");
        return new GubbTestWindowGeometry(window.Id, window.Handle, processId, window.Host, window.Renderer,
            window.Frame, window.Scale, window.ContentWidth, window.ContentHeight, window.PixelWidth,
            window.PixelHeight, window.Revision) { ThemeAppearance = window.ThemeAppearance };
    }

    private static bool SameGeometry(TestingWindow before, TestingWindow after) =>
        before.Revision == after.Revision && before.Scale == after.Scale && before.PixelWidth == after.PixelWidth && before.PixelHeight == after.PixelHeight &&
        before.ContentX == after.ContentX && before.ContentY == after.ContentY &&
        before.ContentWidth == after.ContentWidth && before.ContentHeight == after.ContentHeight;

    private static bool SameNativeFrame(TestingWindow before, TestingWindow after) =>
        before.Handle == after.Handle && before.Scale == after.Scale && before.PixelWidth == after.PixelWidth &&
        before.PixelHeight == after.PixelHeight && before.ContentX == after.ContentX && before.ContentY == after.ContentY &&
        before.ContentWidth == after.ContentWidth && before.ContentHeight == after.ContentHeight;

    private static bool SameTextTarget(TestingElement before, TestingElement after) =>
        before.Id == after.Id && before.Kind == after.Kind && before.Scope == after.Scope &&
        before.DialogPartIdentity == after.DialogPartIdentity;

    private static bool SameTextEditorInputFocus(TestingTextEditorInputFocusState before,
        TestingTextEditorInputFocusState after) =>
        before.ElementIdentity == after.ElementIdentity && before.ElementAttachment == after.ElementAttachment &&
        before.FocusRevision == after.FocusRevision;

}
