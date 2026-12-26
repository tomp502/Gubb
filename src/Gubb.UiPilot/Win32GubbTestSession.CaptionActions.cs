using System.Diagnostics;
using Gubb.UiPilot.Protocol;
using Gubb.Hosting;

namespace Gubb.UiPilot;

internal sealed partial class Win32GubbTestSession
{
    protected override async Task<GubbTestCaptionThemeSwitchProofReceipt> RunCaptionThemeSwitchProofCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        CaptionButtonAdmission admission = await PrepareCaptionButtonAsync(GubbTestCaptionButton.Maximise,
            attempt, token, requireThemeSwitchProofArmed: true).ConfigureAwait(false);
        if (admission.Caption.ThemeTreatment != (int)FrameThemeTreatment.WindowsXpBlue ||
            admission.Caption.CaptionLayout != CaptionLayout.Ordinary || admission.Caption.Maximised)
            throw new InvalidOperationException("The held-caption proof requires the unmaximised XP Blue ordinary Maximise slot.");

        nint window = checked((nint)admission.Info.Handle);
        Win32TestDesktop.CaptionButtonTarget interior = Win32TestDesktop.GetXpMaximiseInteriorTarget(
            admission.Window, processId, admission.Caption);
        Win32TestDesktop.CaptionButtonTarget safeTarget = Win32TestDesktop.GetCaptionClientTarget(
            admission.Window, processId, admission.Caption);
        int attempted = 0, inserted = 0, downInserted = 0, upInserted = 0;
        bool ownsLeftButton = false;
        void Record(int sent, int accepted)
        {
            attempted = checked(attempted + sent);
            inserted = checked(inserted + accepted);
            RecordInsertion(attempt, sent, accepted);
        }

        void RecordDown(int sent, int accepted)
        {
            downInserted += accepted;
            if (accepted > 0) ownsLeftButton = true;
            Record(sent, accepted);
        }

        void RecordUp(int sent, int accepted)
        {
            upInserted += accepted;
            if (accepted > 0) ownsLeftButton = false;
            Record(sent, accepted);
        }
        Exception? failure = null;
        TestingWin32CaptionButtonState? releasedCaption = null;
        int xpRightEdgeHit = 0, maximiseAtHeldPointerHit = 0;
        try
        {
            Update(attempt, step => step with { Phase = "verify shared XP Blue and Windows 7 Maximise pixel" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != window || Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry)
                    throw new InvalidOperationException("The exact main HWND geometry changed before the caption theme press.");
                Win32TestDesktop.MovePointer(window, processId, interior.Screen);
                Win32TestDesktop.VerifyCaptionButtonHit(window, processId, interior.Screen, admission.ExpectedHitCode);
                Win32TestDesktop.SendLeftButtonDown(window, processId, interior.Screen, RecordDown);
            }

            Update(attempt, step => step with { Phase = "await exact caption capture and held XP-to-Windows-7 frame change" });
            await WaitForWindowCaptureAsync(window, expected: true, token).ConfigureAwait(false);
            Update(attempt, step => step with { Phase = "read-only verify XP Maximise edge now maps to Windows 7 Close" });
            long hitWaitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            TimeSpan hitWaitTimeout = TimeSpan.FromSeconds(1);
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    TimeSpan remaining = hitWaitTimeout - System.Diagnostics.Stopwatch.GetElapsedTime(hitWaitStarted);
                    if (remaining <= TimeSpan.Zero)
                        throw new TimeoutException("The held caption theme change did not publish a newer window layout within one second.");
                    if (TargetWindow(null) != window ||
                        Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry ||
                        Win32TestDesktop.ReadPointerPosition() != interior.Screen || !Win32TestDesktop.HasWindowCapture(window))
                        throw new InvalidOperationException("The held caption layout wait changed or outlived the exact target.");

                    using CancellationTokenSource layoutWait = CancellationTokenSource.CreateLinkedTokenSource(token);
                    layoutWait.CancelAfter(remaining);
                    TestingObservation layout = await ObserveAsync(new TestingRequest(), attempt, layoutWait.Token,
                        recordText: false).ConfigureAwait(false);

                    token.ThrowIfCancellationRequested();
                    if (TargetWindow(null) != window ||
                        Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry ||
                        Win32TestDesktop.ReadPointerPosition() != interior.Screen || !Win32TestDesktop.HasWindowCapture(window))
                        throw new InvalidOperationException("The held caption layout observation changed or outlived the exact target.");

                    if (layout.Window is { } observedWindow && !SameCaptionWindow(admission.Window, observedWindow))
                        throw new InvalidOperationException("The held caption layout observation returned a different window.");
                    if (layout.Window is { } revisionWindow && revisionWindow.Revision < admission.Caption.LayoutRevision)
                        throw new InvalidOperationException("The held caption layout observation returned an older revision.");

                    if (System.Diagnostics.Stopwatch.GetElapsedTime(hitWaitStarted) >= hitWaitTimeout)
                        throw new TimeoutException("The held caption theme change did not publish a newer window layout within one second.");

                    if (layout.Status != "not-ready")
                    {
                        if (layout.Status != "ok" || layout.Window is not { } readyWindow)
                            throw new InvalidOperationException("The held caption layout observation returned a different window.");
                        if (readyWindow.Revision > admission.Caption.LayoutRevision) break;
                    }

                    remaining = hitWaitTimeout - System.Diagnostics.Stopwatch.GetElapsedTime(hitWaitStarted);
                    if (remaining <= TimeSpan.Zero)
                        throw new TimeoutException("The held caption theme change did not publish a newer window layout within one second.");
                    await Task.Delay(remaining < TimeSpan.FromMilliseconds(10) ? remaining : TimeSpan.FromMilliseconds(10),
                        layoutWait.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new TimeoutException("The held caption theme change did not publish a newer window layout within one second."); }

            if (System.Diagnostics.Stopwatch.GetElapsedTime(hitWaitStarted) >= hitWaitTimeout)
                throw new TimeoutException("The held caption theme change did not publish a newer window layout within one second.");

            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (TargetWindow(null) != window ||
                    Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry ||
                    Win32TestDesktop.ReadPointerPosition() != interior.Screen || !Win32TestDesktop.HasWindowCapture(window))
                    throw new InvalidOperationException("The held caption hit check changed or outlived the exact target.");
                xpRightEdgeHit = Win32TestDesktop.ReadCapturedCaptionHitCode(window, processId, admission.Target.Screen);
                if (xpRightEdgeHit == Win32TestDesktop.HitClose) break;
                if (xpRightEdgeHit != admission.ExpectedHitCode)
                    throw new InvalidOperationException($"The old XP Maximise edge returned unexpected held hit code {xpRightEdgeHit}.");
                if (System.Diagnostics.Stopwatch.GetElapsedTime(hitWaitStarted) >= hitWaitTimeout)
                    throw new TimeoutException("The XP Maximise right edge did not map to Windows 7 Close during the held press.");
                await Task.Delay(10, token).ConfigureAwait(false);
            }
            Update(attempt, step => step with { Phase = "read-only recheck the still-Maximise hit at the held pointer" });
            maximiseAtHeldPointerHit = Win32TestDesktop.ReadCapturedCaptionHitCode(window, processId, interior.Screen);
            if (maximiseAtHeldPointerHit != admission.ExpectedHitCode)
                throw new InvalidOperationException($"The unchanged held pointer returned hit code {maximiseAtHeldPointerHit}, not Maximise.");
            if (Win32TestDesktop.ReadPointerPosition() != interior.Screen || TargetWindow(null) != window ||
                Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry)
                throw new InvalidOperationException("The held caption hit checks moved or outlived the original pointer and HWND geometry.");

            Update(attempt, step => step with { Phase = "normally release the captured Maximise press" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != window || Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry ||
                    !Win32TestDesktop.HasWindowCapture(window) || Win32TestDesktop.ReadPointerPosition() != interior.Screen)
                    throw new InvalidOperationException("The exact captured caption target changed before normal release.");
                Win32TestDesktop.SendCapturedLeftButtonUp(window, processId, interior.Screen, RecordUp);
            }
            await WaitForOwnedCaptionCaptureRetiredAsync(window, token).ConfigureAwait(false);

            TestingObservation released = await ObserveReleasedCaptionButtonAsync(attempt, window, admission.NativeGeometry,
                token).ConfigureAwait(false);
            if (released.Window is not { } releasedWindow || !SameCaptionWindow(admission.Window, releasedWindow) ||
                releasedWindow.InputBlocked || TargetWindow(null) != window ||
                Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry)
                throw new InvalidOperationException("The exact unmaximised HWND did not remain open after ordinary caption release.");
            releasedCaption = RequireCaptionState(released, GubbTestCaptionButton.Maximise);
            if (releasedCaption.ThemeTreatment != (int)FrameThemeTreatment.Windows7 ||
                releasedCaption.CaptionLayout != CaptionLayout.Grouped || releasedCaption.Maximised ||
                releasedCaption.LayoutRevision <= admission.Caption.LayoutRevision || attempted != 2 || inserted != 2)
                throw new InvalidOperationException("The held-caption proof did not retire cleanly with exactly one inserted press and release pair.");
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (ownsLeftButton)
            {
                try { await CancelAndReleaseCaptionInputAsync(window, safeTarget, attempt, RecordUp).ConfigureAwait(false); }
                catch (Exception cleanupError)
                {
                    if (ownsLeftButton) RecordUnresolvedCaptionPress(attempt, window, downInserted, upInserted);
                    failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
                }
            }
        }
        if (failure is not null) throw failure;
        return new GubbTestCaptionThemeSwitchProofReceipt(admission.Info.Id, admission.Info.Handle,
            interior.Client.X, interior.Client.Y, interior.Screen.X, interior.Screen.Y, xpRightEdgeHit,
            maximiseAtHeldPointerHit, admission.Caption.LayoutRevision, releasedCaption!.LayoutRevision,
            MaximisedAfterRelease: false, CaptureRetired: true, attempted, inserted);
    }

    private static bool SameCaptionWindow(TestingWindow first, TestingWindow second) =>
        first.Id == second.Id && first.Handle == second.Handle && first.Host == second.Host &&
        first.Renderer == second.Renderer && first.Frame == second.Frame && first.Title == second.Title &&
        first.Scale == second.Scale && first.ContentX == second.ContentX && first.ContentY == second.ContentY &&
        first.ContentWidth == second.ContentWidth && first.ContentHeight == second.ContentHeight &&
        first.PixelWidth == second.PixelWidth && first.PixelHeight == second.PixelHeight;

    private static bool SameCaptionLayout(TestingWin32CaptionButtonState first,
        TestingWin32CaptionButtonState second) =>
        first.ThemeTreatment == second.ThemeTreatment && first.Maximised == second.Maximised &&
        first.Scale == second.Scale && first.SurfaceWidth == second.SurfaceWidth &&
        first.SurfaceHeight == second.SurfaceHeight && first.Border == second.Border &&
        first.TitleHeight == second.TitleHeight && first.Top == second.Top && first.Height == second.Height &&
        first.LayoutRevision == second.LayoutRevision && first.CaptionLayout == second.CaptionLayout;

    private async Task<TestingObservation> ObserveReleasedCaptionButtonAsync(ActionAttempt attempt, nint window,
        Win32TestDesktop.WindowGeometry geometry, CancellationToken token)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(5);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (TargetWindow(null, attempt) != window || Win32TestDesktop.ReadWindowGeometry(window, processId) != geometry)
                throw new InvalidOperationException("The exact caption HWND or geometry changed while waiting for the committed frame layout.");
            TestingObservation observation = await ObserveAsync(new TestingRequest
            {
                Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
                Win32CaptionButton = (int)GubbTestCaptionButton.Maximise
            }, attempt, token, allowUnsupported: true, allowAmbiguous: true, allowStale: true,
                recordText: false).ConfigureAwait(false);
            if (observation.Status == "ok")
            {
                if (observation.Win32CaptionButtonProtocol != TestingProtocol.Win32CaptionButtonProtocolName)
                    throw new NotSupportedException("The application host does not support the private Win32 caption hit protocol.");
                return observation;
            }
            if (observation.Status == "stale" &&
                observation.Win32CaptionButtonProtocol != TestingProtocol.Win32CaptionButtonProtocolName)
                throw new InvalidOperationException("The pinned owned-window scope became stale while waiting for caption layout.");
            if (observation.Status is not ("stale" or "not-ready"))
                throw new InvalidOperationException($"The exact caption button observation returned '{CleanNullable(observation.Status)}'. {CleanNullable(observation.Detail)}");
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeout)
                throw new TimeoutException("The committed caption layout observation did not become ready after the native move or release.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    protected override async Task<GubbTestCaptionMinimiseReceipt> MinimiseCaptionCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        CaptionButtonAdmission admission = await PrepareCaptionButtonAsync(GubbTestCaptionButton.Minimise,
            attempt, token).ConfigureAwait(false);
        if (admission.Caption.Maximised)
            throw new InvalidOperationException("The Minimise action requires the ordinary unmaximised caption geometry.");
        Update(attempt, step => step with { Phase = "physically activate exact Minimise button" });
        await ActivateCaptionButtonAsync(admission, attempt, token).ConfigureAwait(false);
        nint window = checked((nint)admission.Info.Handle);
        Update(attempt, step => step with { Phase = "wait for exact HWND iconic state" });
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (TargetWindow(null) != window)
                throw new InvalidOperationException("The exact main HWND changed while waiting for Minimise acknowledgement.");
            if (Win32TestDesktop.IsWindowIconic(window, processId)) break;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeout)
                throw new TimeoutException("The exact caption HWND did not become iconic within two seconds of the Minimise press.");
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
        Update(attempt, step => step with { Phase = "complete", Status = "caption-minimise-verified" });
        return new(admission.Info.Id, admission.Info.Handle, true, admission.ExpectedHitCode, admission.ActualHitCode,
            attempt.Step.AttemptedInputEvents, attempt.Step.InsertedInputEvents);
    }

    protected override async Task<GubbTestCaptionMoveReceipt> MoveGroupedCaptionWindowCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        return await MoveCaptionWindowAsync(null, attempt, token).ConfigureAwait(false);
    }

    protected override Task MoveOwnedWindowCoreAsync(int targetLeft, int targetTop,
        ActionAttempt attempt, CancellationToken token) =>
        MoveCaptionWindowAsync((targetLeft, targetTop), attempt, token);

    private async Task<GubbTestCaptionMoveReceipt> MoveCaptionWindowAsync(
        (int Left, int Top)? requestedDestination, ActionAttempt attempt, CancellationToken token)
    {
        if (WindowInfo is not { Host: "Win32", Frame: "Gubb-drawn" } || _initialWindow is not { } initial ||
            WindowHandle != (nint)initial.Handle)
            throw new InvalidOperationException("Caption movement requires the exact authenticated Win32 Gubb-drawn owner window.");
        TestingOwnedWindowScope? scope = attempt.OwnedWindowScope;
        if (scope is null && (WindowInfo.Id != initial.Id || WindowInfo.Handle != initial.Handle) ||
            scope is { Handle: null } || scope is { OwnerHandle: null })
            throw new InvalidOperationException("Caption movement requires an exact main window or pinned owned-window scope.");
        long targetHandle = scope?.Handle ?? initial.Handle;
        string targetId = scope?.WindowId ?? initial.Id;

        async Task<(TestingWindow Window, TestingWin32CaptionButtonState State)> Read(GubbTestCaptionButton button)
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            while (true)
            {
                TestingObservation observation = await ObserveCaptionButtonAsync(button, attempt, token,
                    allowNotReady: true).ConfigureAwait(false);
                if (observation.Status == "not-ready")
                {
                    if (elapsed.Elapsed >= TimeSpan.FromSeconds(5))
                        throw new TimeoutException("The selected window caption layout did not become ready within five seconds.");
                    await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                    continue;
                }

                TestingWin32CaptionButtonState state = RequireCaptionState(observation, button);
                if (observation.Window is not { } window || window.Id != targetId || window.Handle != targetHandle ||
                    window.Host != "Win32" || window.Frame != "Gubb-drawn" || window.InputBlocked)
                    throw new InvalidOperationException("Caption movement requires an unblocked observation from the exact selected window.");
                return (window, state);
            }
        }

        Update(attempt, step => step with { Phase = "observe committed grouped safe-title point" });
        var firstMinimise = await Read(GubbTestCaptionButton.Minimise).ConfigureAwait(false);
        var firstMaximise = await Read(GubbTestCaptionButton.Maximise).ConfigureAwait(false);
        var firstClose = await Read(GubbTestCaptionButton.Close).ConfigureAwait(false);
        if (!SameDataGridWindow(firstMinimise.Window, firstMaximise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, firstClose.Window) ||
            firstMinimise.State.Maximised || firstMaximise.State.Maximised || firstClose.State.Maximised ||
            !SameCaptionLayout(firstMinimise.State, firstMaximise.State) ||
            !SameCaptionLayout(firstMinimise.State, firstClose.State))
            throw new InvalidOperationException("Caption movement requires one unmaximised committed caption layout.");

        nint windowHandle = checked((nint)targetHandle);
        Win32TestDesktop.WindowGeometry nativeInitial = Win32TestDesktop.ReadWindowGeometry(windowHandle, processId);
        if (nativeInitial.ClientWidth != firstMinimise.Window.PixelWidth ||
            nativeInitial.ClientHeight != firstMinimise.Window.PixelHeight ||
            nativeInitial.Dpi / 96d != firstMinimise.Window.Scale)
            throw new InvalidOperationException("The committed grouped caption geometry differs from the exact HWND client extent or DPI.");
        Win32TestDesktop.CaptionBoundaryTarget[] targets = firstMinimise.State.CaptionLayout == CaptionLayout.Grouped
            ? Win32TestDesktop.GetGroupedCaptionBoundaryTargets(firstMinimise.Window, processId,
                firstMinimise.State, firstMaximise.State, firstClose.State).ToArray()
            : [];
        Win32TestDesktop.CaptionBoundaryTarget title = firstMinimise.State.CaptionLayout == CaptionLayout.Grouped
            ? targets.Single(point => point.Point.Name == "safe-title-left-of-buttons" && point.Point.ExpectedHitCode == 2)
            : Win32TestDesktop.GetCaptionTitleTarget(firstMinimise.Window, processId, firstMinimise.State);

        Update(attempt, step => step with { Phase = "recheck safe-title point and exact HWND before native input" });
        var currentMinimise = await Read(GubbTestCaptionButton.Minimise).ConfigureAwait(false);
        var currentMaximise = await Read(GubbTestCaptionButton.Maximise).ConfigureAwait(false);
        var currentClose = await Read(GubbTestCaptionButton.Close).ConfigureAwait(false);
        Win32TestDesktop.CaptionBoundaryTarget[] currentTargets = currentMinimise.State.CaptionLayout == CaptionLayout.Grouped
            ? Win32TestDesktop.GetGroupedCaptionBoundaryTargets(currentMinimise.Window, processId,
                currentMinimise.State, currentMaximise.State, currentClose.State).ToArray()
            : [];
        Win32TestDesktop.CaptionBoundaryTarget currentTitle = currentMinimise.State.CaptionLayout == CaptionLayout.Grouped
            ? currentTargets.Single(point => point.Point.Name == "safe-title-left-of-buttons" && point.Point.ExpectedHitCode == 2)
            : Win32TestDesktop.GetCaptionTitleTarget(currentMinimise.Window, processId, currentMinimise.State);
        if (!SameDataGridWindow(firstMinimise.Window, currentMinimise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, currentMaximise.Window) ||
            !SameDataGridWindow(firstMinimise.Window, currentClose.Window) ||
            !SameCaptionLayout(currentMinimise.State, firstMinimise.State) ||
            !SameCaptionLayout(currentMaximise.State, firstMaximise.State) ||
            !SameCaptionLayout(currentClose.State, firstClose.State) || !currentTargets.SequenceEqual(targets) ||
            currentTitle != title ||
            Win32TestDesktop.ReadWindowGeometry(windowHandle, processId) != nativeInitial ||
            TargetWindow(null, attempt) != windowHandle)
            throw new InvalidOperationException("The committed safe-title point or exact HWND geometry changed before movement.");

        int targetLeft = requestedDestination?.Left ?? checked(nativeInitial.Left + 24);
        int targetTop = requestedDestination?.Top ?? checked(nativeInitial.Top + 16);
        int moveX = checked(targetLeft - nativeInitial.Left);
        int moveY = checked(targetTop - nativeInitial.Top);
        if (moveX == 0 && moveY == 0)
            throw new InvalidOperationException("The requested caption destination must move the exact window.");
        var destination = new Win32TestDesktop.PixelPoint(checked(title.Screen.X + moveX),
            checked(title.Screen.Y + moveY));
        nint targetMonitor = Win32TestDesktop.VerifyCaptionMoveWorkArea(windowHandle, processId,
            nativeInitial, title.Screen, destination, moveX, moveY);
        Update(attempt, step => step with { Phase = "verify exact safe-title hit and position pointer" });
        lock (InputGate)
        {
            token.ThrowIfCancellationRequested();
            if (TargetWindow(null, attempt) != windowHandle || Win32TestDesktop.ReadWindowGeometry(windowHandle, processId) != nativeInitial ||
                !Win32TestDesktop.IsWindowOnMonitor(windowHandle, processId, targetMonitor))
                throw new InvalidOperationException("The exact main HWND changed before caption movement.");
            Win32TestDesktop.MovePointer(windowHandle, processId, title.Screen);
            Win32TestDesktop.VerifyCaptionRegionHit(windowHandle, processId, title.Screen, title.Point.ExpectedHitCode);
        }

        bool downInserted = false;
        bool moveLoopObserved = false;
        Win32TestDesktop.PixelPoint releasePoint = title.Screen;
        Exception? moveFailure = null;
        try
        {
            Update(attempt, step => step with { Phase = "begin exact native caption MoveSize loop" });
            lock (InputGate)
            {
                token.ThrowIfCancellationRequested();
                if (TargetWindow(null, attempt) != windowHandle || Win32TestDesktop.ReadWindowGeometry(windowHandle, processId) != nativeInitial ||
                    !Win32TestDesktop.IsWindowOnMonitor(windowHandle, processId, targetMonitor))
                    throw new InvalidOperationException("The exact main HWND changed before caption down input.");
                _ = Win32TestDesktop.VerifyCaptionMoveWorkArea(windowHandle, processId,
                    nativeInitial, title.Screen, destination, moveX, moveY);
                Win32TestDesktop.VerifyCaptionRegionHit(windowHandle, processId, title.Screen, title.Point.ExpectedHitCode);
                Win32TestDesktop.SendLeftButtonDown(windowHandle, processId, title.Screen, (sent, inserted) =>
                {
                    RecordInsertion(attempt, sent, inserted);
                    downInserted |= inserted > 0;
                });
            }

            Update(attempt, step => step with { Phase = "wait for native MoveSize ownership" });
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    Win32TestDesktop.RequireNativeSizingLoop(windowHandle, processId);
                    moveLoopObserved = true;
                    break;
                }
                catch (InvalidOperationException) when (System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1))
                {
                    await Task.Delay(10, token).ConfigureAwait(false);
                }
            }

            Update(attempt, step => step with { Phase = "move pointer only while exact HWND owns MoveSize" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null, attempt) != windowHandle || Win32TestDesktop.ReadWindowGeometry(windowHandle, processId) != nativeInitial ||
                    !Win32TestDesktop.IsWindowOnMonitor(windowHandle, processId, targetMonitor) ||
                    Win32TestDesktop.VerifyCaptionMoveWorkArea(windowHandle, processId,
                        nativeInitial, title.Screen, destination, moveX, moveY) != targetMonitor)
                    throw new InvalidOperationException("The foreground window or monitor changed before caption pointer movement.");
                if (scope?.OwnerHandle is long ownerHandle)
                    Win32TestDesktop.VerifyForeground(windowHandle, processId, checked((nint)ownerHandle));
                else
                    Win32TestDesktop.VerifyForeground(windowHandle, processId);
                Win32TestDesktop.MoveNativeSizingPointer(windowHandle, processId, destination,
                    () => releasePoint = destination);
            }

            started = System.Diagnostics.Stopwatch.GetTimestamp();
            Win32TestDesktop.WindowGeometry moved;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                moved = Win32TestDesktop.ReadWindowGeometry(windowHandle, processId);
                if (moved.ClientWidth != nativeInitial.ClientWidth || moved.ClientHeight != nativeInitial.ClientHeight ||
                    moved.Dpi != nativeInitial.Dpi || moved.Right - moved.Left != nativeInitial.Right - nativeInitial.Left ||
                    moved.Bottom - moved.Top != nativeInitial.Bottom - nativeInitial.Top)
                    throw new InvalidOperationException("Caption movement changed the exact window dimensions or DPI.");
                if (moved.Left != nativeInitial.Left || moved.Top != nativeInitial.Top) break;
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2))
                    throw new TimeoutException("The bounded safe-title drag did not move the exact HWND origin.");
                await Task.Delay(10, token).ConfigureAwait(false);
            }
            if (moved.Left != nativeInitial.Left + moveX || moved.Top != nativeInitial.Top + moveY)
                throw new InvalidOperationException("The safe-title drag did not move the HWND by the fixed admitted offset.");
            Win32TestDesktop.RequireNativeSizingLoop(windowHandle, processId);
        }
        catch (Exception error) { moveFailure = error; }
        finally
        {
            if (downInserted)
            {
                try
                {
                    Update(attempt, step => step with { Phase = "release owned caption-move button" });
                    lock (InputGate)
                    {
                        if (TargetWindow(null, attempt) != windowHandle)
                            throw new InvalidOperationException("The exact selected HWND changed before caption release.");
                        Win32TestDesktop.NativeSizingState state = Win32TestDesktop.ReadNativeSizingState(windowHandle, processId);
                        if (state.MoveSizeWindow == 0 && !state.MoveSizeActive && state.Capture == 0)
                        {
                            Win32TestDesktop.WindowGeometry current = Win32TestDesktop.ReadWindowGeometry(windowHandle, processId);
                            releasePoint = new Win32TestDesktop.PixelPoint(
                                checked(title.Screen.X + current.Left - nativeInitial.Left),
                                checked(title.Screen.Y + current.Top - nativeInitial.Top));
                            Win32TestDesktop.MoveOwnedPointerForRelease(windowHandle, processId, releasePoint);
                        }
                        Win32TestDesktop.ReleaseNativeSizingLeftButton(windowHandle, processId, releasePoint,
                            (sent, inserted) => RecordInsertion(attempt, sent, inserted));
                    }
                    await WaitForNativeResizeReleaseAsync(windowHandle, moveLoopObserved, attempt).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    moveFailure = moveFailure is null ? cleanupError : new AggregateException(moveFailure, cleanupError);
                }
            }
        }
        if (moveFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(moveFailure).Throw();

        Update(attempt, step => step with { Phase = "verify native MoveSize and capture retired" });
        Win32TestDesktop.VerifyNoNativeCapture();
        Win32TestDesktop.WindowGeometry nativeFinal = Win32TestDesktop.ReadWindowGeometry(windowHandle, processId);
        if (TargetWindow(null, attempt) != windowHandle || !Win32TestDesktop.IsWindowOnMonitor(windowHandle, processId, targetMonitor) ||
            nativeFinal.Left != nativeInitial.Left + moveX ||
            nativeFinal.Top != nativeInitial.Top + moveY || nativeFinal.Right - nativeFinal.Left != nativeInitial.Right - nativeInitial.Left ||
            nativeFinal.Bottom - nativeFinal.Top != nativeInitial.Bottom - nativeInitial.Top ||
            nativeFinal.ClientWidth != nativeInitial.ClientWidth || nativeFinal.ClientHeight != nativeInitial.ClientHeight ||
            nativeFinal.Dpi != nativeInitial.Dpi)
            throw new InvalidOperationException("The completed caption movement did not preserve exact HWND size, DPI and identity.");

        TestingObservation finalObservation = await ObserveReleasedCaptionButtonAsync(attempt,
            windowHandle, nativeFinal, token).ConfigureAwait(false);
        if (finalObservation.Status != "ok" || finalObservation.Window is not { } finalWindow ||
            finalWindow.Id != firstMinimise.Window.Id || finalWindow.Handle != firstMinimise.Window.Handle ||
            finalWindow.Host != "Win32" || finalWindow.Frame != "Gubb-drawn" || finalWindow.InputBlocked ||
            finalWindow.PixelWidth != nativeFinal.ClientWidth || finalWindow.PixelHeight != nativeFinal.ClientHeight ||
            finalWindow.Scale != nativeFinal.Dpi / 96d)
            throw new InvalidOperationException("The final committed window observation does not match the moved exact HWND.");

        Update(attempt, step => step with
        {
            Phase = "complete",
            Status = requestedDestination is null
                ? "grouped-caption-move-verified"
                : "owned-caption-move-verified",
            ObservedText = $"outer origin ({nativeInitial.Left},{nativeInitial.Top}) -> ({nativeFinal.Left},{nativeFinal.Top}); size and DPI unchanged"
        });
        return new GubbTestCaptionMoveReceipt(targetId, targetHandle, title.Point.ClientX, title.Point.ClientY,
            moveX, moveY, nativeInitial.Left, nativeInitial.Top, nativeFinal.Left, nativeFinal.Top,
            nativeInitial.ClientWidth, nativeInitial.ClientHeight, nativeInitial.Dpi,
            attempt.Step.AttemptedInputEvents, attempt.Step.InsertedInputEvents);
    }

    protected override async Task<GubbTestCaptionButtonActionReceipt> ToggleCaptionMaximiseCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        CaptionButtonAdmission admission = await PrepareCaptionButtonAsync(GubbTestCaptionButton.Maximise,
            attempt, token).ConfigureAwait(false);
        bool expectedMaximised = !admission.Caption.Maximised;
        Update(attempt, step => step with { Phase = "physically activate exact Maximise/Restore button" });
        await ActivateCaptionButtonAsync(admission, attempt, token).ConfigureAwait(false);
        TestingWin32CaptionButtonState after = await WaitForCaptionMaximisedAsync(admission, expectedMaximised,
            attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "complete", Status = "caption-maximise-toggle-verified" });
        return new GubbTestCaptionButtonActionReceipt(admission.Info.Id, admission.Info.Handle,
            GubbTestCaptionButton.Maximise, admission.Caption.Maximised, after.Maximised, false,
            admission.ExpectedHitCode, admission.ActualHitCode, attempt.Step.AttemptedInputEvents,
            attempt.Step.InsertedInputEvents);
    }

    protected override async Task<GubbTestCaptionButtonActionReceipt> CancelCaptionButtonDragCoreAsync(
        GubbTestCaptionButton button, ActionAttempt attempt, CancellationToken token)
    {
        if (button is not (GubbTestCaptionButton.Maximise or GubbTestCaptionButton.Close))
            throw new ArgumentOutOfRangeException(nameof(button), "Caption cancellation currently covers Maximise/Restore and Close.");
        CaptionButtonAdmission admission = await PrepareCaptionButtonAsync(button, attempt, token).ConfigureAwait(false);
        Win32TestDesktop.CaptionButtonTarget clientTarget = Win32TestDesktop.GetCaptionClientTarget(
            admission.Window, processId, admission.Caption);
        if (clientTarget.Screen == admission.Target.Screen)
            throw new InvalidOperationException("The non-button cancellation hit must differ from the caption-button edge.");
        if (Win32TestDesktop.VerifyCaptionClientHit(checked((nint)admission.Info.Handle), processId,
                clientTarget.Screen, leftButtonHeld: false) != 1)
            throw new InvalidOperationException("The selected cancellation target is not the exact same-window client area.");

        int attempted = 0;
        int inserted = 0, downInserted = 0, upInserted = 0;
        bool ownsLeftButton = false;
        void Record(int sent, int accepted)
        {
            attempted += sent;
            inserted += accepted;
            RecordInsertion(attempt, sent, accepted);
        }

        void RecordDown(int sent, int accepted)
        {
            downInserted += accepted;
            if (accepted > 0) ownsLeftButton = true;
            Record(sent, accepted);
        }

        void RecordUp(int sent, int accepted)
        {
            upInserted += accepted;
            if (accepted > 0) ownsLeftButton = false;
            Record(sent, accepted);
        }

        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "move to and recheck exact caption-button edge" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                nint window = checked((nint)admission.Info.Handle);
                if (TargetWindow(null) != window)
                    throw new InvalidOperationException("The exact main HWND changed before caption cancellation input.");
                Win32TestDesktop.MovePointer(window, processId, admission.Target.Screen);
                if (Win32TestDesktop.VerifyCaptionButtonHit(window, processId, admission.Target.Screen,
                        admission.ExpectedHitCode) != admission.ExpectedHitCode)
                    throw new InvalidOperationException("The exact caption button edge changed before its down event.");
                Win32TestDesktop.SendLeftButtonDown(window, processId, admission.Target.Screen, RecordDown);
            }

            nint targetWindow = checked((nint)admission.Info.Handle);
            Update(attempt, step => step with { Phase = "await exact caption capture" });
            await WaitForWindowCaptureAsync(targetWindow, expected: true, token).ConfigureAwait(false);
            Update(attempt, step => step with { Phase = "drag captured caption press to exact non-button client hit" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != targetWindow)
                    throw new InvalidOperationException("The exact main HWND changed during caption cancellation.");
                Win32TestDesktop.MoveCapturedPointer(targetWindow, processId, clientTarget.Screen, token);
                if (Win32TestDesktop.VerifyCaptionClientHit(targetWindow, processId, clientTarget.Screen,
                        leftButtonHeld: true) != 1)
                    throw new InvalidOperationException("The captured pointer no longer hits the exact non-button client area.");
            }

            Update(attempt, step => step with { Phase = "release captured caption press outside the button" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != targetWindow)
                    throw new InvalidOperationException("The exact main HWND changed before caption cancellation release.");
                if (Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != admission.NativeGeometry)
                    throw new InvalidOperationException("The exact client size, DPI or placement changed before cancellation release.");
                _ = Win32TestDesktop.VerifyCaptionClientHit(targetWindow, processId, clientTarget.Screen,
                    leftButtonHeld: true);
                Win32TestDesktop.SendCapturedLeftButtonUp(targetWindow, processId, clientTarget.Screen, RecordUp);
            }
            await WaitForWindowCaptureAsync(targetWindow, expected: false, token).ConfigureAwait(false);

            TestingObservation after = await ObserveCaptionButtonAsync(button, attempt, token).ConfigureAwait(false);
            TestingWin32CaptionButtonState afterCaption = RequireCaptionState(after, button);
            if (after.Window is not { } afterWindow || afterWindow.Id != admission.Info.Id ||
                afterWindow.Handle != admission.Info.Handle || afterWindow.Host != "Win32" ||
                afterWindow.Frame != "Gubb-drawn" || afterWindow.InputBlocked ||
                afterCaption.Maximised != admission.Caption.Maximised ||
                afterCaption.Left != admission.Caption.Left || afterCaption.Top != admission.Caption.Top ||
                afterCaption.Width != admission.Caption.Width || afterCaption.Height != admission.Caption.Height ||
                Win32TestDesktop.ReadWindowGeometry(targetWindow, processId) != admission.NativeGeometry ||
                TargetWindow(null) != targetWindow)
                throw new InvalidOperationException("The off-button caption release changed the exact window or its maximised state.");
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (ownsLeftButton)
            {
                try
                {
                    await CancelAndReleaseCaptionInputAsync(checked((nint)admission.Info.Handle), clientTarget,
                        attempt, RecordUp).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    if (ownsLeftButton) RecordUnresolvedCaptionPress(attempt,
                        checked((nint)admission.Info.Handle), downInserted, upInserted);
                    failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
                }
            }
        }
        if (failure is not null) throw failure;

        Update(attempt, step => step with { Phase = "complete", Status = "caption-button-drag-cancelled" });
        return new GubbTestCaptionButtonActionReceipt(admission.Info.Id, admission.Info.Handle, button,
            admission.Caption.Maximised, admission.Caption.Maximised, true,
            admission.ExpectedHitCode, admission.ActualHitCode, attempted, inserted);
    }

    protected override async Task ActivateCaptionCloseCoreAsync(ActionAttempt attempt, CancellationToken token)
    {
        CaptionButtonAdmission admission = await PrepareCaptionButtonAsync(GubbTestCaptionButton.Close,
            attempt, token).ConfigureAwait(false);
        Update(attempt, step => step with { Phase = "physically activate exact Close button" });
        await ActivateCaptionButtonAsync(admission, attempt, token).ConfigureAwait(false);
    }

    protected override async Task ActivateOwnedMessageBoxCaptionCloseCoreAsync(string dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        const GubbTestDialogRole role = GubbTestDialogRole.MessageBox;
        if (IsExactRetiredDialogToken(dialogToken) || !MatchesDialogRole(dialogToken, role.ToString()))
            throw new InvalidOperationException("The scoped MessageBox token is stale or replaced.");

        nint childWindow = TargetWindow(dialogToken);
        nint ownerWindow = OwnerWindowHandle;
        Update(attempt, step => step with { Phase = "observe exact owned MessageBox Close caption" });
        TestingObservation first = await ObserveOwnedMessageBoxCloseAsync(dialogToken, attempt, token).ConfigureAwait(false);
        TestingWin32CaptionButtonState caption = RequireCaptionState(first, GubbTestCaptionButton.Close);
        if (first.Window is not { Host: "Win32", Frame: "Gubb-drawn" } firstWindow ||
            first.DialogToken != dialogToken || first.DialogRole != role.ToString() ||
            firstWindow.Handle != childWindow || firstWindow.InputBlocked || caption.ExpectedHitCode != 20)
            throw new InvalidOperationException("The exact owned MessageBox Close caption is not active in its bound Gubb-drawn window.");

        Win32TestDesktop.WindowGeometry nativeBefore = Win32TestDesktop.ReadWindowGeometry(childWindow, processId);
        (uint childThreadId, uint ownerThreadId) = Win32TestDesktop.VerifyOwnedChildWindow(
            childWindow, ownerWindow, processId, null, null);
        GubbTestOwnedDialogInputFacts facts = await ReadOwnedDialogInputFactsCoreAsync(dialogToken,
            attempt, token).ConfigureAwait(false);
        if (nativeBefore.ClientWidth != firstWindow.PixelWidth || nativeBefore.ClientHeight != firstWindow.PixelHeight ||
            nativeBefore.Dpi / 96d != firstWindow.Scale || facts.ChildHandle != childWindow ||
            facts.OwnerHandle != ownerWindow || !facts.ChildEnabled || !facts.OwnerEnabled || !facts.OwnerInputBlocked ||
            facts.ChildThreadId != childThreadId || facts.OwnerThreadId != ownerThreadId)
            throw new InvalidOperationException("The owned MessageBox caption geometry, DPI or direct owner route is invalid.");
        Win32TestDesktop.CaptionButtonTarget target = Win32TestDesktop.GetCaptionButtonEdgeTarget(firstWindow,
            processId, caption);

        TestingObservation current = await ObserveOwnedMessageBoxCloseAsync(dialogToken, attempt, token).ConfigureAwait(false);
        TestingWin32CaptionButtonState currentCaption = RequireCaptionState(current, GubbTestCaptionButton.Close);
        if (current.Window is not { } currentWindow || !SameDataGridWindow(firstWindow, currentWindow) ||
            currentWindow.InputBlocked || current.DialogToken != dialogToken || current.DialogRole != role.ToString() ||
            currentCaption != caption || Win32TestDesktop.ReadWindowGeometry(childWindow, processId) != nativeBefore ||
            TargetWindow(dialogToken) != childWindow ||
            Win32TestDesktop.VerifyOwnedChildWindow(childWindow, ownerWindow, processId,
                childThreadId, ownerThreadId) != (childThreadId, ownerThreadId) ||
            Win32TestDesktop.GetCaptionButtonEdgeTarget(currentWindow, processId, currentCaption) != target)
            throw new InvalidOperationException("The exact owned MessageBox Close target changed before native hit testing.");

        Update(attempt, step => step with { Phase = "verify owned MessageBox Close edge and foreground child" });
        await EnsureForegroundAsync(childWindow, processId, attempt, token, ownerWindow).ConfigureAwait(false);
        int actualHit = Win32TestDesktop.VerifyCaptionButtonHit(childWindow, processId, target.Screen, 20);
        if (actualHit != 20 || TargetWindow(dialogToken) != childWindow ||
            Win32TestDesktop.ReadWindowGeometry(childWindow, processId) != nativeBefore)
            throw new InvalidOperationException("The owned MessageBox Close edge or native geometry changed before input.");

        int inserted = 0;
        void Record(int sent, int accepted)
        {
            inserted += accepted;
            RecordInsertion(attempt, sent, accepted);
        }
        bool ownsLeftButton = false;
        Exception? failure = null;
        try
        {
            Update(attempt, step => step with { Phase = "press exact owned MessageBox Close edge" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(dialogToken) != childWindow ||
                    Win32TestDesktop.ReadWindowGeometry(childWindow, processId) != nativeBefore)
                    throw new InvalidOperationException("The scoped MessageBox changed before Close input.");
                Win32TestDesktop.MovePointer(childWindow, processId, target.Screen);
                Win32TestDesktop.VerifyCaptionButtonHit(childWindow, processId, target.Screen, 20);
                Win32TestDesktop.SendLeftButtonDown(childWindow, processId, target.Screen, Record);
                ownsLeftButton = inserted > 0;
            }

            Update(attempt, step => step with { Phase = "verify captured owned MessageBox Close target" });
            await WaitForWindowCaptureAsync(childWindow, expected: true, token).ConfigureAwait(false);
            TestingObservation pressed = await ObserveAsync(new TestingRequest(), attempt, token,
                recordText: false, dialogToken: dialogToken, allowBlocked: true).ConfigureAwait(false);
            if (pressed.Status is not ("ok" or "blocked") || pressed.Window is not { Host: "Win32", Frame: "Gubb-drawn" } pressedWindow ||
                !MatchesDialogWindow(dialogToken, pressedWindow) || pressedWindow.Handle != childWindow ||
                pressed.DialogToken != dialogToken || pressed.DialogRole != role.ToString() ||
                TargetWindow(dialogToken) != childWindow ||
                Win32TestDesktop.ReadWindowGeometry(childWindow, processId) != nativeBefore)
                throw new InvalidOperationException("The owned MessageBox binding changed while its exact Close button held capture.");
            Win32TestDesktop.VerifyCapturedCaptionButtonHit(childWindow, processId, target.Screen, 20);

            Update(attempt, step => step with { Phase = "release exact owned MessageBox Close edge" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(dialogToken) != childWindow)
                    throw new InvalidOperationException("The scoped MessageBox changed before releasing Close input.");
                Win32TestDesktop.VerifyCapturedCaptionButtonHit(childWindow, processId, target.Screen, 20);
                Win32TestDesktop.SendCapturedLeftButtonUp(childWindow, processId, target.Screen, Record);
                ownsLeftButton = false;
            }

            Update(attempt, step => step with { Phase = "wait for owned MessageBox capture retirement" });
            await WaitForOwnedDialogCaptionCaptureRetiredAsync(childWindow, token).ConfigureAwait(false);
            Win32TestDesktop.VerifyUnheldInputState();
            Update(attempt, step => step with { Phase = "wait for exact owned MessageBox retirement" });
            await WaitForDialogRetirementCoreAsync(dialogToken, role, attempt, token,
                TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            if (WindowInfo is not { Host: "Win32" } knownOwner || knownOwner.Handle != ownerWindow)
                throw new InvalidOperationException("The bound owner window changed after MessageBox retirement.");
            Update(attempt, step => step with { Phase = "wait for surviving owner foreground and keyboard focus" });
            await WaitForOwnedMessageBoxOwnerFocusAsync(ownerWindow, knownOwner.Id, attempt, token).ConfigureAwait(false);
            Update(attempt, step => step with { ObservedText = CleanNullable(
                $"dialog={firstWindow.Id}/{childWindow:X}; role=MessageBox; hit={actualHit}; dpi={target.Dpi}; " +
                $"client={target.ClientWidth}x{target.ClientHeight}; capture=retired; token-retirement=acknowledged") });
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (ownsLeftButton)
            {
                try
                {
                    Update(attempt, step => step with { Phase = "cancel and release partial owned MessageBox caption input" });
                    await CancelAndReleaseOwnedMessageBoxCaptionInputAsync(dialogToken, childWindow,
                        Win32TestDesktop.GetCaptionClientTarget(firstWindow, processId, caption), attempt, Record)
                        .ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private async Task<TestingObservation> ObserveOwnedMessageBoxCloseAsync(string dialogToken,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation observation = await ObserveAsync(new TestingRequest
        {
            Win32CaptionButtonProtocol = TestingProtocol.Win32CaptionButtonProtocolName,
            Win32CaptionButton = (int)GubbTestCaptionButton.Close
        }, attempt, token, allowUnsupported: true, recordText: false,
            dialogToken: dialogToken).ConfigureAwait(false);
        if (observation.Win32CaptionButtonProtocol != TestingProtocol.Win32CaptionButtonProtocolName)
            throw new NotSupportedException("The application host does not support owned MessageBox caption Close protocol.");
        if (observation.Status != "ok")
            throw new InvalidOperationException($"The owned MessageBox caption observation returned '{CleanNullable(observation.Status)}'. {CleanNullable(observation.Detail)}");
        return observation;
    }

    private static async Task WaitForOwnedDialogCaptionCaptureRetiredAsync(nint window, CancellationToken token)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            nint captureWindow = Win32TestDesktop.ReadNativeCaptureWindow();
            if (captureWindow == 0) return;
            if (captureWindow != window)
                throw new InvalidOperationException("A different HWND owns capture during owned MessageBox caption release.");
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeout)
                throw new TimeoutException("Owned MessageBox caption capture did not retire within two seconds.");
            await Task.Delay(10, token).ConfigureAwait(false);
        }
    }

    private async Task WaitForOwnedMessageBoxOwnerFocusAsync(nint ownerWindow, string ownerId,
        ActionAttempt attempt, CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        using var boundedWait = CancellationTokenSource.CreateLinkedTokenSource(token);
        boundedWait.CancelAfter(timeout);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                TestingObservation owner = await ObserveAsync(new TestingRequest(), attempt, boundedWait.Token,
                    recordText: false, allowBlocked: true).ConfigureAwait(false);
                if (owner is { Status: "ok", Window: { Host: "Win32", Handle: not 0, InputBlocked: false } observed } &&
                    observed.Handle == ownerWindow && observed.Id == ownerId &&
                    Win32TestDesktop.HasForegroundKeyboardFocus(ownerWindow, processId))
                    return;
                if (owner.Status is "closed" or "error" or "invalid" or "stale")
                    throw new InvalidOperationException($"The exact owner did not survive MessageBox retirement: {CleanNullable(owner.Status)}. {CleanNullable(owner.Detail)}");
                await Task.Delay(ObservationInterval, boundedWait.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("The exact surviving owner did not regain native foreground and keyboard focus within two seconds.");
        }
    }

    private async Task CancelAndReleaseOwnedMessageBoxCaptionInputAsync(string dialogToken, nint window,
        Win32TestDesktop.CaptionButtonTarget safeTarget, ActionAttempt attempt, Action<int, int> record)
    {
        Exception? cancelFailure = null;
        lock (InputGate)
        {
            if (TargetWindow(dialogToken) != window)
                throw new InvalidOperationException("The exact owned MessageBox changed before caption input cleanup.");
            if (Win32TestDesktop.HasNativeCapture() && !Win32TestDesktop.HasWindowCapture(window))
                throw new InvalidOperationException("A different HWND owns capture; owned MessageBox cleanup will not release its input.");
            if (Win32TestDesktop.HasWindowCapture(window))
            {
                try { Win32TestDesktop.CancelCapturedWindowInput(window, processId); }
                catch (Exception error) { cancelFailure = error; }
            }
        }
        try
        {
            await WaitForOwnedDialogCaptionCaptureRetiredAsync(window, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception retirementError) when (cancelFailure is not null)
        {
            throw new AggregateException("Caption cancellation failed and exact capture retirement did not complete.",
                cancelFailure, retirementError);
        }
        lock (InputGate)
        {
            if (TargetWindow(dialogToken) != window)
                throw new InvalidOperationException("The exact owned MessageBox changed before releasing partial caption input.");
            Win32TestDesktop.MoveOwnedPointerForRelease(window, processId, safeTarget.Screen);
            _ = Win32TestDesktop.VerifyOwnedReleaseCaptionClientHit(window, processId, safeTarget.Screen);
            Win32TestDesktop.ReleaseOwnedLeftButton(window, processId, safeTarget.Screen, record);
        }
        await WaitForOwnedDialogCaptionCaptureRetiredAsync(window, CancellationToken.None).ConfigureAwait(false);
        Win32TestDesktop.VerifyUnheldInputState();
        if (cancelFailure is not null)
            throw new InvalidOperationException("WM_CANCELMODE reported an error; capture retired and the owned button was safely released.", cancelFailure);
    }

    private async Task ActivateCaptionButtonAsync(CaptionButtonAdmission admission, ActionAttempt attempt,
        CancellationToken token)
    {
        Win32TestDesktop.CaptionButtonTarget safeTarget = Win32TestDesktop.GetCaptionClientTarget(
            admission.Window, processId, admission.Caption);
        _ = Win32TestDesktop.VerifyCaptionClientHit(checked((nint)admission.Info.Handle), processId,
            safeTarget.Screen, leftButtonHeld: false);
        int inserted = 0, downInserted = 0, upInserted = 0;
        bool ownsLeftButton = false;
        void Record(int sent, int accepted)
        {
            inserted += accepted;
            RecordInsertion(attempt, sent, accepted);
        }

        void RecordDown(int sent, int accepted)
        {
            downInserted += accepted;
            if (accepted > 0) ownsLeftButton = true;
            Record(sent, accepted);
        }

        void RecordUp(int sent, int accepted)
        {
            upInserted += accepted;
            if (accepted > 0) ownsLeftButton = false;
            Record(sent, accepted);
        }

        Exception? failure = null;
        try
        {
            nint window = checked((nint)admission.Info.Handle);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != window)
                    throw new InvalidOperationException("The exact main HWND changed before caption activation.");
                if (Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry)
                    throw new InvalidOperationException("The client size, DPI or outer placement changed before caption activation.");
                Win32TestDesktop.MovePointer(window, processId, admission.Target.Screen);
                Win32TestDesktop.VerifyCaptionButtonHit(window, processId, admission.Target.Screen,
                    admission.ExpectedHitCode);
                Win32TestDesktop.SendLeftButtonDown(window, processId, admission.Target.Screen, RecordDown);
            }
            Update(attempt, step => step with { Phase = "await exact caption capture" });
            await WaitForWindowCaptureAsync(window, expected: true, token).ConfigureAwait(false);
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                if (TargetWindow(null) != window ||
                    Win32TestDesktop.ReadWindowGeometry(window, processId) != admission.NativeGeometry)
                    throw new InvalidOperationException("The exact main HWND geometry changed while the caption press was captured.");
                Win32TestDesktop.VerifyCapturedCaptionButtonHit(window, processId, admission.Target.Screen,
                    admission.ExpectedHitCode);
                Win32TestDesktop.SendCapturedLeftButtonUp(window, processId, admission.Target.Screen, RecordUp);
            }
            await WaitForOwnedCaptionCaptureRetiredAsync(window, token).ConfigureAwait(false);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (ownsLeftButton)
            {
                try { await CancelAndReleaseCaptionInputAsync(checked((nint)admission.Info.Handle), safeTarget,
                    attempt, RecordUp).ConfigureAwait(false); }
                catch (Exception cleanupError)
                {
                    if (ownsLeftButton) RecordUnresolvedCaptionPress(attempt,
                        checked((nint)admission.Info.Handle), downInserted, upInserted);
                    failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
                }
            }
        }
        if (failure is not null) throw failure;
    }

    private async Task CancelAndReleaseCaptionInputAsync(nint window,
        Win32TestDesktop.CaptionButtonTarget safeTarget, ActionAttempt attempt, Action<int, int> record)
    {
        Update(attempt, step => step with { Phase = "cancel and safely release owned caption input" });
        Exception? cancelFailure = null;
        lock (InputGate)
        {
            if (TargetWindow(null) != window)
                throw new InvalidOperationException("The exact main HWND changed before caption input cleanup.");
            if (Win32TestDesktop.HasNativeCapture() && !Win32TestDesktop.HasWindowCapture(window))
                throw new InvalidOperationException("A different HWND owns capture; caption cleanup will not release input there.");
            if (Win32TestDesktop.HasWindowCapture(window))
            {
                try { Win32TestDesktop.CancelCapturedWindowInput(window, processId); }
                catch (Exception error) { cancelFailure = error; }
            }
        }
        try { await WaitForCaptionCaptureRetiredAsync(window).ConfigureAwait(false); }
        catch (Exception error)
        {
            if (cancelFailure is not null)
                throw new AggregateException("Caption cancellation and exact capture retirement both failed.", cancelFailure, error);
            throw;
        }
        lock (InputGate)
        {
            if (TargetWindow(null) != window)
                throw new InvalidOperationException("The exact main HWND changed before releasing the owned caption button.");
            Win32TestDesktop.MoveOwnedPointerForRelease(window, processId, safeTarget.Screen);
            _ = Win32TestDesktop.VerifyOwnedReleaseCaptionClientHit(window, processId, safeTarget.Screen);
            Win32TestDesktop.ReleaseOwnedLeftButton(window, processId, safeTarget.Screen, record);
        }
        await WaitForCaptionCaptureRetiredAsync(window).ConfigureAwait(false);
        if (cancelFailure is not null)
            throw new InvalidOperationException("WM_CANCELMODE reported an error; capture retired and the owned button was safely released.", cancelFailure);
    }

    private void RecordUnresolvedCaptionPress(ActionAttempt attempt, nint window, int downInserted, int upInserted)
    {
        bool leftButtonHeld = Win32TestDesktop.IsLeftButtonHeld();
        string exactTarget = "unknown";
        string capture = "unknown";
        try { exactTarget = TargetWindow(null) == window ? "true" : "false"; }
        catch { }
        try { capture = $"0x{Win32TestDesktop.ReadNativeCaptureWindow().ToInt64():X}"; }
        catch { }

        string status = leftButtonHeld && downInserted > upInserted
            ? "caption-press-unresolved"
            : "caption-press-not-held";
        string receipt = $"caption-input-retirement:v1 window=0x{window.ToInt64():X} downInserted={downInserted} " +
            $"upInserted={upInserted} leftButtonHeld={leftButtonHeld.ToString().ToLowerInvariant()} " +
            $"exactTarget={exactTarget} capture={capture}";
        Update(attempt, step => step with
        {
            Phase = "caption-input-retirement",
            Status = status,
            ObservedText = receipt
        });
    }

    private static async Task WaitForCaptionCaptureRetiredAsync(nint window)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        while (Win32TestDesktop.HasNativeCapture())
        {
            if (!Win32TestDesktop.HasWindowCapture(window))
                throw new InvalidOperationException("A different HWND owns capture during caption release.");
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeout)
                throw new TimeoutException("Caption capture did not retire within two seconds.");
            await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task WaitForOwnedCaptionCaptureRetiredAsync(nint window, CancellationToken token)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        while (Win32TestDesktop.HasWindowCapture(window))
        {
            token.ThrowIfCancellationRequested();
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeout)
                throw new TimeoutException("The exact caption HWND retained capture after the physical button release.");
            await Task.Delay(10, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingWin32CaptionButtonState> WaitForCaptionMaximisedAsync(
        CaptionButtonAdmission admission, bool expected, ActionAttempt attempt, CancellationToken token)
    {
        Update(attempt, step => step with { Phase = expected ? "wait for exact maximised state" : "wait for exact restored state" });
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveCaptionButtonAsync(GubbTestCaptionButton.Maximise,
                attempt, token, allowNotReady: true).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                if (TargetWindow(null) != checked((nint)admission.Info.Handle))
                    throw new InvalidOperationException("The exact main HWND changed while waiting for Maximise/Restore.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            TestingWin32CaptionButtonState caption = RequireCaptionState(observation, GubbTestCaptionButton.Maximise);
            if (observation.Window is not { } window || window.Id != admission.Info.Id ||
                window.Handle != admission.Info.Handle || window.Host != "Win32" || window.Frame != "Gubb-drawn")
                throw new InvalidOperationException("The exact main window changed while waiting for Maximise/Restore.");
            Win32TestDesktop.WindowGeometry native = Win32TestDesktop.ReadWindowGeometry(checked((nint)window.Handle), processId);
            if (native.ClientWidth != window.PixelWidth || native.ClientHeight != window.PixelHeight ||
                native.Dpi / 96d != window.Scale)
                throw new InvalidOperationException("The maximised observation does not match the exact native HWND client geometry.");
            if (caption.Maximised == expected) return caption;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }
}
