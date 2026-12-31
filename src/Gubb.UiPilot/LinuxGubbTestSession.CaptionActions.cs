using Gubb.Controls;
using Gubb.UiPilot.Protocol;

namespace Gubb.UiPilot;

internal sealed partial class LinuxGubbTestSession
{
    // The shared receipt carries Win32 hit codes when present; Wayland has no such code.
    private const int NoWin32HitCode = -1;

    protected override async Task<GubbTestCaptionButtonReceipt> ReadCaptionButtonHitCoreAsync(
        GubbTestCaptionButton button, ActionAttempt attempt, CancellationToken token)
    {
        WaylandFrameButtonAdmission admission = await PrepareFrameButtonAsync(button, attempt, token).ConfigureAwait(false);
        TestingWaylandFrameButtonBounds bounds = admission.Bounds;
        GubbTestWindowGeometry geometry = await ReadWindowGeometryCoreAsync(admission.Window, attempt, token)
            .ConfigureAwait(false);
        double pointerX = admission.Chrome.PointerX ?? throw new InvalidDataException("The Wayland caption hit omitted its surface-local X coordinate.");
        double pointerY = admission.Chrome.PointerY ?? throw new InvalidDataException("The Wayland caption hit omitted its surface-local Y coordinate.");
        return new GubbTestCaptionButtonReceipt(geometry.Id, 0, button,
            bounds.Left, bounds.Top, bounds.Width, bounds.Height, geometry.Scale,
            checked((int)Math.Round(pointerX * geometry.Scale)), checked((int)Math.Round(pointerY * geometry.Scale)),
            0, 0, 0, geometry.PixelWidth, geometry.PixelHeight,
            NoWin32HitCode, NoWin32HitCode, 0, 0);
    }

    protected override async Task<GubbTestCaptionButtonActionReceipt> ToggleCaptionMaximiseCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        WaylandFrameButtonAdmission admission = await PrepareFrameButtonAsync(GubbTestCaptionButton.Maximise,
            attempt, token).ConfigureAwait(false);
        RequirePointerReleased();
        try
        {
            bool expectedMaximised = !admission.Chrome.Maximised;
            await SendFrameButtonPressAsync(admission, attempt, token).ConfigureAwait(false);
            await SendFrameButtonReleaseAsync(admission, attempt, token).ConfigureAwait(false);

            TestingObservation afterObservation = await WaitForFrameStateAsync(admission.Window, admission.Wayland, frame =>
                frame.Maximised == expectedMaximised && frame.PressedButton == 0 && !frame.ResizeGestureActive,
                attempt, token).ConfigureAwait(false);
            TestingWaylandFrameChrome after = afterObservation.Wayland!.FrameChrome!;
            _map = null;
            _mapSurfaceId = null;
            Update(attempt, step => step with { Phase = "complete", Status = "caption-maximise-toggle-verified" });
            return new GubbTestCaptionButtonActionReceipt(admission.Window.Id, 0,
                GubbTestCaptionButton.Maximise, admission.Chrome.Maximised, after.Maximised, false,
                NoWin32HitCode, NoWin32HitCode, attempt.Step.AttemptedInputEvents, attempt.Step.InsertedInputEvents);
        }
        catch (Exception failure)
        {
            RethrowAfterPointerCleanup(failure, attempt);
            throw;
        }
    }

    protected override async Task<GubbTestWaylandCaptionThemeSwitchProofReceipt> RunWaylandCaptionThemeSwitchProofCoreAsync(
        ActionAttempt attempt, CancellationToken token)
    {
        WaylandFrameButtonAdmission admission = await PrepareFrameButtonAsync(GubbTestCaptionButton.Maximise,
            attempt, token).ConfigureAwait(false);
        if (admission.Chrome.Maximised || admission.Chrome.FrameButton != (int)GubbTestCaptionButton.Maximise)
            throw new InvalidOperationException("The held Wayland caption proof requires an unmaximised current Maximise button.");
        RequirePointerReleased();
        try
        {
        TestingObservation beforePress = await ObserveFrameAsync(attempt, token).ConfigureAwait(false);
        RequireButtonInputPoint(beforePress, admission, GubbTestCaptionButton.Maximise, requirePressed: false);
        var evidence = new GubbTestWaylandInput("unconfirmed", admission.Wayland.InputSequence, 0x110, null, []);
        Update(attempt, step => step with { Phase = "press Wayland Maximise in the XP Blue layout" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurface(admission.Wayland);
            input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
            Update(attempt, step => step with { WaylandInput = evidence });
        }
        await ConfirmInputAsync(admission.Wayland, null, null, evidence, "pointer-button", attempt, token,
            [(0x110u, true)], allowBlockedAfterInput: true).ConfigureAwait(false);

        TestingObservation switched = await WaitForFrameStateAsync(admission.Window, admission.Wayland,
            frame => frame.LayoutRevision > admission.Chrome.LayoutRevision, attempt, token,
            allowBlocked: true).ConfigureAwait(false);
        if (switched.Wayland is not { } switchedWayland || switched.Window is not { } switchedWindow ||
            switchedWindow.InputBlocked != true || switchedWindow.KeyboardFocused != true ||
            switchedWayland.SurfaceId != admission.Wayland.SurfaceId)
            throw new InvalidOperationException("The current Wayland frame did not switch themes during its held Maximise press.");
        TestingWaylandFrameChrome switchedChrome = RequireCurrentFrame(switchedWayland, switchedWindow.Id);
        if (switchedChrome.Maximised || switchedChrome.PressedButton != (int)GubbTestCaptionButton.Maximise ||
            switchedChrome.PressedLayoutCurrent || switchedChrome.PointerX != admission.Chrome.PointerX ||
            switchedChrome.PointerY != admission.Chrome.PointerY || switchedWayland.InputSequence != admission.Wayland.InputSequence + 1)
            throw new InvalidOperationException("The held Wayland Maximise press moved, changed owner, or retained the old layout generation.");

        RequireButtonInputPoint(switched, admission, GubbTestCaptionButton.Maximise, requirePressed: true,
            requireCurrentLayout: false);
        evidence = evidence with { AfterSequence = switchedWayland.InputSequence };
        Update(attempt, step => step with { Phase = "release held Wayland Maximise after the frame layout changed" });
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurfaceIdentity(switchedWayland);
            input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        await ConfirmInputAsync(switchedWayland, null, null, evidence, "pointer-button", attempt, token,
            [(0x110u, false)], allowBlockedAfterInput: true, allowBlockedAtAdmission: true).ConfigureAwait(false);

        TestingObservation released = await WaitForFrameStateAsync(switchedWindow, switchedWayland,
            frame => frame.PressedButton == 0 && !frame.ResizeGestureActive && !frame.Maximised,
            attempt, token).ConfigureAwait(false);
        TestingWaylandFrameChrome finalChrome = released.Wayland!.FrameChrome!;
        Update(attempt, step => step with { Phase = "complete", Status = "wayland-held-caption-theme-switch-verified" });
        return new GubbTestWaylandCaptionThemeSwitchProofReceipt(admission.Window.Id,
            admission.Wayland.SurfaceId, admission.Chrome.PointerX!.Value, admission.Chrome.PointerY!.Value,
            admission.Chrome.FrameButton, finalChrome.FrameButton, admission.Chrome.LayoutRevision,
            switchedChrome.LayoutRevision, finalChrome.Maximised, PressRetired: true,
            attempt.Step.AttemptedInputEvents, attempt.Step.InsertedInputEvents);
        }
        catch (Exception failure)
        {
            RethrowAfterPointerCleanup(failure, attempt);
            throw;
        }
    }

    protected override async Task<GubbTestCaptionButtonActionReceipt> CancelCaptionButtonDragCoreAsync(
        GubbTestCaptionButton button, ActionAttempt attempt, CancellationToken token)
    {
        if (button is not (GubbTestCaptionButton.Maximise or GubbTestCaptionButton.Close))
            throw new ArgumentOutOfRangeException(nameof(button));

        WaylandFrameButtonAdmission admission = await PrepareFrameButtonAsync(button, attempt, token).ConfigureAwait(false);
        RequirePointerReleased();
        try
        {
        await SendFrameButtonPressAsync(admission, attempt, token).ConfigureAwait(false);
        TestingWaylandObservation pressed = _wayland ?? admission.Wayland;
        TestingWaylandFrameChrome pressedChrome = RequireCurrentFrame(pressed, admission.Window.Id);
        if (pressedChrome.PressedButton != (int)button || !pressedChrome.PressedLayoutCurrent ||
            pressedChrome.FrameButton != (int)button)
            throw new InvalidOperationException("The Wayland frame did not retain the current caption-button press.");

        TestingWaylandFrameButtonBounds leftmostButton = pressedChrome.Buttons
            .Where(item => item.Width > 0 && item.Height > 0)
            .MinBy(item => item.Left);
        double titleX = leftmostButton.Left - Math.Max(4, pressedChrome.Border + 2);
        double titleY = admission.Bounds.Top + admission.Bounds.Height / 2;
        if (leftmostButton.Width <= 0 || titleX <= 0 || titleX >= pressedChrome.SurfaceWidth ||
            titleY < 0 || titleY >= pressedChrome.SurfaceHeight)
            throw new InvalidOperationException("The current caption button has no safe title-area cancellation point.");
        (int inputX, int inputY) = ToSurfaceInput(titleX, titleY, pressed.Geometry, admission.PointerMap);
        pressed = await MoveAwayIfAlreadyAtAsync(inputX, inputY, pressed, attempt, token)
            .ConfigureAwait(false);
        (TestingObservation moved, _) = await MoveAndObserveAsync(inputX, inputY, pressed,
            pressed.InputSequence, requireEntry: false, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } movedWindow } || movedWindow.Id != admission.Window.Id ||
            movedWindow.InputBlocked != true || movedWindow.KeyboardFocused != true || moved.Wayland is not { } movedWayland)
            throw new InvalidOperationException("The exact focused Wayland window changed during caption-button cancellation.");
        TestingWaylandFrameChrome movedChrome = RequireCurrentFrame(movedWayland, admission.Window.Id);
        if (movedChrome.FrameButton != 0 || movedChrome.ResizeEdge != 0 || !movedChrome.IsTitleArea ||
            movedChrome.PressedButton != (int)button || !movedChrome.PressedLayoutCurrent ||
            Math.Abs(movedChrome.PointerX.GetValueOrDefault(double.NaN) - titleX) > 1 ||
            Math.Abs(movedChrome.PointerY.GetValueOrDefault(double.NaN) - titleY) > 1)
            throw new InvalidOperationException("The held Wayland caption press did not reach the same frame's safe title area.");

        WaylandFrameButtonAdmission releaseAdmission = admission with { Wayland = movedWayland, Chrome = movedChrome };
        await SendFrameButtonReleaseAsync(releaseAdmission, attempt, token, releaseOnButton: false).ConfigureAwait(false);
        TestingObservation releasedObservation = await WaitForFrameStateAsync(releaseAdmission.Window, releaseAdmission.Wayland, frame =>
            frame.PressedButton == 0 && !frame.ResizeGestureActive && frame.Maximised == admission.Chrome.Maximised,
            attempt, token).ConfigureAwait(false);
        _ = releasedObservation;
        Update(attempt, step => step with { Phase = "complete", Status = "caption-button-drag-cancelled" });
        return new GubbTestCaptionButtonActionReceipt(admission.Window.Id, 0, button,
            admission.Chrome.Maximised, admission.Chrome.Maximised, true, NoWin32HitCode, NoWin32HitCode,
            attempt.Step.AttemptedInputEvents, attempt.Step.InsertedInputEvents);
        }
        catch (Exception failure)
        {
            RethrowAfterPointerCleanup(failure, attempt);
            throw;
        }
    }

    protected override async Task ActivateCaptionCloseCoreAsync(ActionAttempt attempt, CancellationToken token)
    {
        WaylandFrameButtonAdmission admission = await PrepareFrameButtonAsync(GubbTestCaptionButton.Close,
            attempt, token).ConfigureAwait(false);
        RequirePointerReleased();
        try
        {
        await SendFrameButtonPressAsync(admission, attempt, token).ConfigureAwait(false);
        TestingObservation beforeRelease = await ObserveFrameAsync(attempt, token, allowBlocked: true).ConfigureAwait(false);
        RequireButtonInputPoint(beforeRelease, admission, GubbTestCaptionButton.Close, requirePressed: true);
        TestingWaylandObservation pressed = beforeRelease.Wayland!;
        TestingWaylandFrameChrome pressedChrome = pressed.FrameChrome!;
        if (!pressedChrome.PressedLayoutCurrent)
            throw new InvalidOperationException("The Wayland Close press no longer belongs to the current caption layout.");
        lock (InputGate)
        {
            VerifyCanSendInput(token);
            VerifySameSurfaceIdentity(pressed);
            input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
        }
        Update(attempt, step => step with { Phase = "release Wayland Close on the exact frame button" });
        Update(attempt, step => step with { Phase = "complete", Status = "physical-user-close-requested" });
        }
        catch (Exception failure)
        {
            RethrowAfterPointerCleanup(failure, attempt);
            throw;
        }
    }

    protected override async Task<GubbTestWindowGeometry> ResizeRightEdgeCoreAsync(double targetContentWidth,
        ActionAttempt attempt, CancellationToken token)
    {
        if (!double.IsFinite(targetContentWidth) || targetContentWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth));
        TestingObservation initialObservation = await ObserveFrameAsync(attempt, token).ConfigureAwait(false);
        if (initialObservation.Window is not { } initialWindow || initialObservation.Wayland is not { } initialWayland)
            throw new InvalidOperationException("Wayland right-edge resize requires the exact authenticated main surface.");
        GubbTestWindowGeometry initial = await ReadWindowGeometryCoreAsync(initialWindow, attempt, token)
            .ConfigureAwait(false);
        if (initialWindow.InputBlocked || !initialWindow.KeyboardFocused || !initialWayland.KeyboardEntered ||
            !initial.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) || initial.Handle != 0 || initial.ProcessId != processId)
            throw new InvalidOperationException("Wayland right-edge resize requires a focused ordinary Gubb-drawn main surface with no input owner.");
        if (Math.Abs(targetContentWidth - initial.ContentWidth) <= 1d / initial.Scale)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth), "The resize target must require at least one physical pixel of movement.");

        Update(attempt, step => step with { ExpectedProcessId = processId, TargetWidth = targetContentWidth });
        GubbTestWindowGeometry current = initial;
        while (Math.Abs(targetContentWidth - current.ContentWidth) > 1d / current.Scale)
        {
            token.ThrowIfCancellationRequested();
            double delta = Math.Clamp(targetContentWidth - current.ContentWidth, -160d, 160d);
            double nextWidth = current.ContentWidth + delta;
            PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
            current = await ResizeWaylandRightEdgeStepAsync(current, nextWidth, map, attempt, token).ConfigureAwait(false);
        }

        Update(attempt, step => step with
        {
            Phase = "complete",
            Status = "resized",
            ObservedText = $"content {initial.ContentWidth:R}×{initial.ContentHeight:R} -> {current.ContentWidth:R}×{current.ContentHeight:R}; configure {initial.Revision}->{current.Revision}"
        });
        return current;
    }

    private async Task<GubbTestWindowGeometry> ResizeWaylandRightEdgeStepAsync(GubbTestWindowGeometry initial,
        double targetContentWidth, PointerMap map, ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation initialObservation = await ObserveFrameAsync(attempt, token).ConfigureAwait(false);
        if (initialObservation.Window is not { } initialWindow || initialObservation.Wayland is not { } initialWayland)
            throw new InvalidOperationException("The authenticated Wayland surface disappeared before resize.");
        TestingWaylandFrameChrome initialChrome = RequireCurrentFrame(initialWayland, initialWindow.Id);
        if (initialWindow.Id != initial.Id || initialWindow.InputBlocked || !initialWindow.KeyboardFocused ||
            initialWayland.Geometry.ConfigureGeneration <= 0 || initialChrome.Maximised || initialChrome.ResizeEdge != 0 ||
            !initialWayland.PointerEntered || !initialWayland.KeyboardEntered)
            throw new InvalidOperationException("The exact restored Gubb-drawn Wayland surface is not ready for a right-edge gesture.");
        double delta = targetContentWidth - initial.ContentWidth;
        if (Math.Abs(delta) <= 1d / initial.Scale || Math.Abs(delta) > 160)
            throw new ArgumentOutOfRangeException(nameof(targetContentWidth));

        double edgeX = initialChrome.SurfaceWidth - Math.Max(1, initialChrome.Border / 2);
        double edgeY = initialChrome.SurfaceHeight / 2;
        (int startX, int startY) = ToSurfaceInput(edgeX, edgeY, initialWayland.Geometry, map);
        initialWayland = await MoveAwayIfAlreadyAtAsync(startX, startY, initialWayland, attempt, token)
            .ConfigureAwait(false);
        (TestingObservation atEdge, _) = await MoveAndObserveAsync(startX, startY, initialWayland,
            initialWayland.InputSequence, requireEntry: false, token).ConfigureAwait(false);
        if (atEdge is not { Status: "ok", Window: { } edgeWindow, Wayland: { } edgeWayland } ||
            edgeWindow.Id != initial.Id || edgeWindow.InputBlocked || edgeWindow.KeyboardFocused != true ||
            edgeWayland.Geometry != initialWayland.Geometry)
            throw new InvalidOperationException("The Wayland surface changed while moving to its exact right edge.");
        TestingWaylandFrameChrome edgeChrome = RequireCurrentFrame(edgeWayland, initial.Id);
        if (edgeChrome.ResizeEdge != 8 || edgeChrome.FrameButton != 0 || edgeChrome.IsTitleArea ||
            Math.Abs(edgeChrome.PointerX.GetValueOrDefault(double.NaN) - edgeX) > 1 ||
            Math.Abs(edgeChrome.PointerY.GetValueOrDefault(double.NaN) - edgeY) > 1)
            throw new InvalidOperationException("The actual Wayland pointer did not hit only the current right resize edge.");

        int downInserted = 0;
        int upInserted = 0;
        TestingWindow resizedWindow = edgeWindow;
        TestingWaylandObservation resizedWayland = edgeWayland;
        Exception? failure = null;
        var downEvidence = new GubbTestWaylandInput("unconfirmed", edgeWayland.InputSequence, 0x110, null, []);
        try
        {
            Update(attempt, step => step with { Phase = "press the Wayland resize edge" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(edgeWayland);
                input.PointerDown((attempted, inserted) =>
                {
                    downInserted += inserted;
                    RecordInsertion(attempt, attempted, inserted);
                });
            }
            TestingObservation admitted = await ConfirmResizePressAsync(edgeWindow, edgeWayland,
                downEvidence, attempt, token).ConfigureAwait(false);
            TestingWaylandObservation activeWayland = admitted.Wayland!;
            TestingWindow activeWindow = admitted.Window!;

            double targetSurfaceWidth = edgeWayland.Geometry.SurfaceWidth + delta;
            double endpointX = targetSurfaceWidth - Math.Max(1, edgeChrome.Border / 2);
            double endpointY = edgeWayland.Geometry.SurfaceHeight / 2;
            (int endX, int endY) = ToSurfaceInput(endpointX, endpointY, edgeWayland.Geometry, map);
            Update(attempt, step => step with { Phase = "request the resized width" });
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurfaceIdentity(activeWayland);
                input.Move(endX, endY);
                _lastPointer = (endX, endY);
            }

            Update(attempt, step => step with { Phase = "wait for the requested Wayland size" });
            TestingObservation resized = await WaitForResizedWaylandSurfaceAsync(activeWindow, activeWayland,
                targetSurfaceWidth, edgeWayland.Geometry.SurfaceHeight, attempt, token).ConfigureAwait(false);
            resizedWayland = resized.Wayland!;
            resizedWindow = resized.Window!;
            if (resizedWindow.Id != initial.Id || resizedWayland.SurfaceId != activeWayland.SurfaceId)
                throw new InvalidOperationException("The compositor changed the authenticated Wayland surface during the resize.");
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (input.IsPointerButtonDown)
            {
                try
                {
                    TestingWaylandObservation releaseTarget = resizedWayland;
                    if (releaseTarget.SurfaceId != edgeWayland.SurfaceId)
                        throw new InvalidOperationException("The Wayland resize release no longer belongs to the admitted surface.");
                    if (failure is null)
                        Update(attempt, step => step with { Phase = "release the Wayland resize" });
                    lock (InputGate)
                    {
                        VerifySameSurfaceIdentity(releaseTarget);
                        input.PointerUp((attempted, inserted) =>
                        {
                            upInserted += inserted;
                            RecordInsertion(attempt, attempted, inserted);
                        });
                    }
                }
                catch (Exception cleanupError)
                {
                    failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
                }
            }
        }
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (downInserted != 1 || upInserted != 1)
            throw new InvalidOperationException("The Wayland resize did not insert one owned pointer down and release.");

        Update(attempt, step => step with { Phase = "check Wayland resize release" });
        TestingObservation afterRelease = await ObserveFrameAsync(attempt, token, allowBlocked: true)
            .ConfigureAwait(false);
        if (afterRelease.Wayland is not { } postReleaseWayland || afterRelease.Window is not { } postReleaseWindow ||
            postReleaseWindow.Id != resizedWindow.Id || postReleaseWayland.SurfaceId != resizedWayland.SurfaceId)
            throw new InvalidOperationException("The resized Wayland surface changed before input retirement could be checked.");
        if (!postReleaseWayland.PointerEntered || afterRelease.Window.InputBlocked ||
            postReleaseWayland.FrameChrome?.ResizeGestureActive == true)
        {
            Update(attempt, step => step with { Phase = "re-enter the resized Wayland surface" });
            TestingWaylandFrameChrome chrome = RequireCurrentFrame(postReleaseWayland, postReleaseWindow.Id);
            // A non-modal child can cover the surface centre.
            double reentryX = chrome.SurfaceWidth / 2;
            double reentryY = chrome.SurfaceHeight / 2;
            LogicalBounds viewport = new(postReleaseWindow.ContentX, postReleaseWindow.ContentY,
                postReleaseWindow.ContentWidth, postReleaseWindow.ContentHeight);
            if (initialChrome.PointerX is double pointerX && initialChrome.PointerY is double pointerY)
            {
                if (viewport.Contains(pointerX, pointerY))
                {
                    reentryX = pointerX;
                    reentryY = pointerY;
                }
            }
            (int reentryInputX, int reentryInputY) = ToSurfaceInput(reentryX, reentryY,
                postReleaseWayland.Geometry, map);
            (TestingObservation reentered, _) = await MoveAndObserveAsync(reentryInputX, reentryInputY,
                postReleaseWayland, postReleaseWayland.InputSequence, requireEntry: true, token,
                attempt: attempt, allowResizeConfigureAdvance: true)
                .ConfigureAwait(false);
            if (reentered is not { Status: "ok", Window: { } enteredWindow, Wayland: { PointerEntered: true, KeyboardEntered: true } enteredWayland } ||
                enteredWindow.Id != resizedWindow.Id || enteredWindow.InputBlocked || !enteredWindow.KeyboardFocused ||
                enteredWayland.SurfaceId != resizedWayland.SurfaceId ||
                enteredWayland.FrameChrome is not { PointerX: double actualX, PointerY: double actualY, ResizeGestureActive: false } ||
                Math.Abs(actualX - reentryX) > 1 || Math.Abs(actualY - reentryY) > 1)
                throw new InvalidOperationException("The pointer did not re-enter the resized Wayland surface and retire its native resize gesture.");
            if (!HasSameGeometryAfterConfigureAdvance(postReleaseWayland.Geometry, enteredWayland.Geometry) ||
                enteredWindow.Scale != resizedWindow.Scale)
                throw new InvalidOperationException("The Wayland surface size or scale changed during resize pointer re-entry.");
            resizedWindow = enteredWindow;
            resizedWayland = enteredWayland;
        }
        Update(attempt, step => step with { Phase = "wait for the Wayland resize to finish" });
        TestingObservation releasedObservation = await WaitForFrameStateAsync(resizedWindow, resizedWayland,
            frame => !frame.ResizeGestureActive, attempt, token, allowBlocked: true).ConfigureAwait(false);
        if (releasedObservation.Window is not { } releasedWindow)
            throw new InvalidOperationException("The resized Wayland window was not available after the compositor released the pointer.");
        _map = null;
        _mapSurfaceId = null;
        GubbTestWindowGeometry final = await ReadWindowGeometryCoreAsync(releasedWindow, attempt, token)
            .ConfigureAwait(false);
        if (final.Id != initial.Id || final.Handle != 0 || final.ProcessId != processId || final.Host != "Wayland" ||
            !final.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) ||
            Math.Abs(final.ContentWidth - targetContentWidth) > 1d / final.Scale ||
            Math.Abs(final.ContentHeight - initial.ContentHeight) > 1d / final.Scale ||
            final.Scale != initial.Scale || final.Revision <= initial.Revision)
            throw new InvalidOperationException("The compositor resize did not publish the requested content width on the same Wayland window.");
        return final;
    }

    private async Task<WaylandFrameButtonAdmission> PrepareFrameButtonAsync(GubbTestCaptionButton button,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation initial = await ObserveFrameAsync(attempt, token).ConfigureAwait(false);
        if (initial.Window is not { } window || initial.Wayland is not { } wayland)
            throw new InvalidOperationException("The Gubb-drawn Wayland frame is unavailable.");
        TestingWaylandFrameChrome chrome = RequireCurrentFrame(wayland, window.Id);
        if (window.InputBlocked || !window.KeyboardFocused || !wayland.KeyboardEntered || chrome.ResizeGestureActive)
            throw new InvalidOperationException("The authenticated Wayland frame is blocked or not focused.");
        TestingWaylandFrameButtonBounds bounds = chrome.Buttons.SingleOrDefault(item => item.Button == (int)button);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new NotSupportedException($"The current Wayland caption policy does not include {button}.");

        PointerMap map = await CalibrateAsync(attempt, token).ConfigureAwait(false);
        initial = await ObserveFrameAsync(attempt, token).ConfigureAwait(false);
        if (initial.Window is not { } currentWindow || initial.Wayland is not { } currentWayland ||
            currentWindow.Id != window.Id || currentWayland.SurfaceId != wayland.SurfaceId ||
            currentWayland.Geometry != wayland.Geometry || currentWindow.InputBlocked || !currentWindow.KeyboardFocused)
            throw new InvalidOperationException("The Wayland window or caption changed during pointer calibration.");
        chrome = RequireCurrentFrame(currentWayland, window.Id);
        bounds = chrome.Buttons.SingleOrDefault(item => item.Button == (int)button);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("The requested Wayland caption button disappeared during pointer calibration.");
        double x = bounds.Left + bounds.Width / 2;
        double y = bounds.Top + bounds.Height / 2;
        (int inputX, int inputY) = ToSurfaceInput(x, y, currentWayland.Geometry, map);
        currentWayland = await MoveAwayIfAlreadyAtAsync(inputX, inputY, currentWayland, attempt, token)
            .ConfigureAwait(false);
        (TestingObservation moved, _) = await MoveAndObserveAsync(inputX, inputY, currentWayland,
            currentWayland.InputSequence, requireEntry: false, token).ConfigureAwait(false);
        if (moved is not { Status: "ok", Window: { } movedWindow, Wayland: { } movedWayland } ||
            movedWindow.Id != window.Id || movedWindow.InputBlocked || !movedWindow.KeyboardFocused ||
            movedWayland.Geometry != currentWayland.Geometry || movedWayland.SurfaceId != currentWayland.SurfaceId)
            throw new InvalidOperationException("The exact Wayland window changed while moving to the caption button.");
        chrome = RequireCurrentFrame(movedWayland, window.Id);
        if (chrome.FrameButton != (int)button || chrome.ResizeEdge != 0 ||
            Math.Abs(chrome.PointerX.GetValueOrDefault(double.NaN) - x) > 1 ||
            Math.Abs(chrome.PointerY.GetValueOrDefault(double.NaN) - y) > 1)
            throw new InvalidOperationException("The actual Wayland frame hit does not match the selected caption button.");
        Update(attempt, step => step with { LogicalHitX = x, LogicalHitY = y });
        return new WaylandFrameButtonAdmission(movedWindow, movedWayland, chrome, bounds, inputX, inputY, map);
    }

    private async Task SendFrameButtonPressAsync(WaylandFrameButtonAdmission admission,
        ActionAttempt attempt, CancellationToken token)
    {
        TestingObservation beforePress = await ObserveFrameAsync(attempt, token).ConfigureAwait(false);
        RequireButtonInputPoint(beforePress, admission, (GubbTestCaptionButton)admission.Button, requirePressed: false);
        TestingWaylandObservation current = beforePress.Wayland!;
        var evidence = new GubbTestWaylandInput("unconfirmed", current.InputSequence, 0x110, null, []);
        try
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurface(current);
                input.PointerDown((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { Phase = "local Linux caption-button down", WaylandInput = evidence });
            }
            await ConfirmInputAsync(current, null, null, evidence, "pointer-button", attempt, token,
                [(0x110u, true)], allowBlockedAfterInput: true).ConfigureAwait(false);
            TestingObservation pressed = await ObserveFrameAsync(attempt, token, allowBlocked: true).ConfigureAwait(false);
            RequireButtonInputPoint(pressed, admission, (GubbTestCaptionButton)admission.Button, requirePressed: true);
        }
        catch (Exception failure)
        {
            RethrowAfterPointerCleanup(failure, attempt);
            throw;
        }
    }

    private async Task SendFrameButtonReleaseAsync(WaylandFrameButtonAdmission admission,
        ActionAttempt attempt, CancellationToken token, bool releaseOnButton = true)
    {
        TestingObservation beforeRelease = await ObserveFrameAsync(attempt, token, allowBlocked: true).ConfigureAwait(false);
        if (releaseOnButton)
        {
            RequireButtonInputPoint(beforeRelease, admission, (GubbTestCaptionButton)admission.Button,
                requirePressed: true);
        }
        else
        {
            if (beforeRelease.Window is not { } window || beforeRelease.Wayland is not { } wayland ||
                window.Id != admission.Window.Id || window.InputBlocked != true || !window.KeyboardFocused ||
                wayland.SurfaceId != admission.Wayland.SurfaceId || wayland.Geometry != admission.Wayland.Geometry ||
                wayland.FrameChrome is not { } movedChrome || movedChrome.FrameButton != 0 ||
                movedChrome.ResizeEdge != 0 || !movedChrome.IsTitleArea ||
                movedChrome.PressedButton != admission.Button || !movedChrome.PressedLayoutCurrent)
                throw new InvalidOperationException("The cancelled Wayland caption press no longer belongs to the same focused surface and title area.");
        }
        TestingWaylandObservation current = beforeRelease.Wayland!;
        TestingWaylandFrameChrome chrome = current.FrameChrome!;
        if (!chrome.PressedLayoutCurrent || chrome.ResizeGestureActive)
            throw new InvalidOperationException("The Wayland caption-button release no longer matches its pressed frame layout.");
        var evidence = new GubbTestWaylandInput("unconfirmed", current.InputSequence, 0x110, null, []);
        try
        {
            lock (InputGate)
            {
                VerifyCanSendInput(token);
                VerifySameSurfaceIdentity(current);
                input.PointerUp((attempted, inserted) => RecordInsertion(attempt, attempted, inserted));
                Update(attempt, step => step with { Phase = "local Linux caption-button up", WaylandInput = evidence });
            }
        await ConfirmInputAsync(current, null, null, evidence, "pointer-button", attempt, token,
            [(0x110u, false)], allowBlockedAfterInput: true, allowBlockedAtAdmission: true).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            RethrowAfterPointerCleanup(failure, attempt);
            throw;
        }
    }

    private static void RequireButtonInputPoint(TestingObservation observation,
        WaylandFrameButtonAdmission admission, GubbTestCaptionButton button, bool requirePressed,
        bool requireCurrentLayout = true)
    {
        if (observation.Window is not { } window || observation.Wayland is not { } wayland ||
            window.Id != admission.Window.Id || window.Host != "Wayland" || window.Handle != 0 ||
            window.InputBlocked != requirePressed || !window.KeyboardFocused ||
            wayland.SurfaceId != admission.Wayland.SurfaceId || wayland.Geometry != admission.Wayland.Geometry)
            throw new InvalidOperationException("The Wayland frame window, focus or input owner changed before caption input.");

        TestingWaylandFrameChrome chrome = RequireCurrentFrame(wayland, window.Id);
        if (chrome.FrameButton != (int)button || chrome.ResizeEdge != 0 ||
            chrome.PressedButton != (requirePressed ? (int)button : 0) ||
            requirePressed && requireCurrentLayout && !chrome.PressedLayoutCurrent || chrome.ResizeGestureActive ||
            Math.Abs(chrome.PointerX.GetValueOrDefault(double.NaN) - admission.Chrome.PointerX.GetValueOrDefault(double.NaN)) > 1 ||
            Math.Abs(chrome.PointerY.GetValueOrDefault(double.NaN) - admission.Chrome.PointerY.GetValueOrDefault(double.NaN)) > 1)
            throw new InvalidOperationException("The current Wayland pointer no longer hits the admitted caption button.");
    }

    private async Task<TestingObservation> ObserveFrameAsync(ActionAttempt attempt, CancellationToken token,
        bool allowBlocked = false)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TestingObservation observation = await ObserveAsync(new TestingRequest(), attempt, token,
                recordText: false, allowBlocked: allowBlocked).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Window: { Host: "Wayland", Handle: 0 } window, Wayland: { } wayland } ||
                observation.Status != "ok" && !(allowBlocked && observation.Status == "blocked") ||
                window.Id != _ownerWindowId || wayland.SurfaceId != _ownerSurfaceId)
                throw new InvalidOperationException($"The current Wayland frame observation returned '{observation.Status}'. {observation.Detail}");
            _ = RequireCurrentFrame(wayland, window.Id);
            return observation;
        }
    }

    private static TestingWaylandFrameChrome RequireCurrentFrame(TestingWaylandObservation wayland, string windowId)
    {
        if (wayland.SurfaceId == 0 || wayland.Marker.Length != 32 || wayland.TitleRevision != 0 ||
            wayland.FrameChrome is not { } chrome || chrome.LayoutRevision < 0 ||
            !double.IsFinite(chrome.SurfaceWidth) || chrome.SurfaceWidth <= 0 ||
            !double.IsFinite(chrome.SurfaceHeight) || chrome.SurfaceHeight <= 0 ||
            !double.IsFinite(chrome.Border) || chrome.Border < 0 ||
            !double.IsFinite(chrome.TitleHeight) || chrome.TitleHeight < 0 ||
            chrome.PointerX is { } pointerX && !double.IsFinite(pointerX) ||
            chrome.PointerY is { } pointerY && !double.IsFinite(pointerY))
            throw new InvalidDataException($"Window {windowId} returned incomplete authenticated Wayland frame geometry.");
        return chrome;
    }

    private async Task<TestingObservation> WaitForFrameStateAsync(TestingWindow expectedWindow,
        TestingWaylandObservation expectedWayland,
        Func<TestingWaylandFrameChrome, bool> ready, ActionAttempt attempt, CancellationToken token,
        bool allowBlocked = false)
    {
        while (true)
        {
            TestingObservation observation = await ObserveFrameAsync(attempt, token, allowBlocked).ConfigureAwait(false);
            if (observation.Window?.Id != expectedWindow.Id || observation.Wayland?.SurfaceId != expectedWayland.SurfaceId)
                throw new InvalidOperationException("The authenticated Wayland frame changed identity during the action.");
            TestingWaylandFrameChrome chrome = RequireCurrentFrame(observation.Wayland!, expectedWindow.Id);
            if (ready(chrome)) return observation;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> WaitForResizedWaylandSurfaceAsync(TestingWindow expectedWindow,
        TestingWaylandObservation before, double expectedWidth, double expectedHeight,
        ActionAttempt attempt, CancellationToken token)
    {
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
                { AfterInputSequence = before.InputSequence }, attempt, token, allowBlocked: true,
                recordText: false).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Window: { } window, Wayland: { } wayland } ||
                observation.Status is not ("ok" or "blocked") ||
                window.Id != expectedWindow.Id || window.Scale != expectedWindow.Scale ||
                wayland.SurfaceId != before.SurfaceId || wayland.Geometry.BufferScale != before.Geometry.BufferScale ||
                wayland.Marker != before.Marker || wayland.TitleRevision != before.TitleRevision ||
                wayland.Input is not { Status: "ok" } ||
                ReadBatch(observation, before.InputSequence, validateGeometry: false).Any(receipt =>
                    receipt.Kind is not ("pointer-motion" or "pointer-enter" or "pointer-leave" or "keyboard-enter" or "keyboard-leave")))
                throw new InvalidOperationException("Wayland surface identity or input changed unexpectedly during the compositor resize.");

            if (wayland.Geometry.ConfigureGeneration > before.Geometry.ConfigureGeneration &&
                Math.Abs(wayland.Geometry.SurfaceWidth - expectedWidth) <= 2 &&
                Math.Abs(wayland.Geometry.SurfaceHeight - expectedHeight) <= 2)
                return observation;
            await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
        }
    }

    private async Task<TestingObservation> ConfirmResizePressAsync(TestingWindow expectedWindow,
        TestingWaylandObservation before, GubbTestWaylandInput evidence, ActionAttempt attempt,
        CancellationToken token)
    {
        Update(attempt, step => step with { Phase = "wait for compositor resize takeover" });
        while (true)
        {
            TestingObservation observation = await ObserveAsync(new TestingRequest
                { AfterInputSequence = before.InputSequence }, attempt, token, allowBlocked: true,
                recordText: false).ConfigureAwait(false);
            if (observation.Status == "not-ready")
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }
            if (observation is not { Window: { } window, Wayland: { Input: { Status: "ok" } } wayland } ||
                observation.Status is not ("ok" or "blocked"))
                throw new InvalidOperationException("The Wayland resize press no longer belongs to the authenticated surface.");
            if (window.Id != expectedWindow.Id || window.Scale != expectedWindow.Scale)
                throw new InvalidOperationException("The Wayland window or scale changed before the compositor took the resize.");
            if (wayland.SurfaceId != before.SurfaceId || wayland.Marker != before.Marker ||
                wayland.TitleRevision != before.TitleRevision)
                throw new InvalidOperationException("The authenticated Wayland surface changed before the compositor took the resize.");
            if (!HasSameGeometryAfterConfigureAdvance(before.Geometry, wayland.Geometry))
                throw new InvalidOperationException("The Wayland surface size changed before the compositor took the resize.");

            TestingWaylandInputReceipt[] batch = ReadBatch(observation, before.InputSequence,
                validateGeometry: false);
            if (batch.Length == 0)
            {
                if (!window.KeyboardFocused || !wayland.KeyboardEntered)
                    throw new InvalidOperationException("Wayland keyboard focus changed before the authenticated resize press arrived.");
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            bool downSeen = false;
            bool pointerLeftAfterDown = false;
            foreach (TestingWaylandInputReceipt receipt in batch)
            {
                if (!downSeen)
                {
                    if (receipt.Kind != "pointer-button" || receipt.Code != 0x110 || receipt.Down != true ||
                        receipt.Serial is null || receipt.Time is null || receipt.Geometry != before.Geometry)
                        throw new InvalidOperationException("The Wayland resize did not begin with the exact left-button press on the admitted edge geometry.");
                    downSeen = true;
                    continue;
                }

                if (receipt.Kind == "pointer-leave")
                    pointerLeftAfterDown = true;
                else if (receipt.Kind is not ("pointer-motion" or "pointer-enter" or "keyboard-enter" or "keyboard-leave"))
                    throw new InvalidOperationException("Unexpected input arrived while the compositor owned the Wayland resize.");
            }

            if (!downSeen)
                throw new InvalidOperationException("The Wayland resize press was not present in its authenticated input receipt.");

            bool configureAdvancedAtStartingSize = wayland.Geometry.ConfigureGeneration > before.Geometry.ConfigureGeneration;
            if (!pointerLeftAfterDown && !configureAdvancedAtStartingSize)
            {
                await Task.Delay(ObservationInterval, token).ConfigureAwait(false);
                continue;
            }

            Update(attempt, step => step with
            {
                WaylandInput = evidence with { Status = "confirmed", Events = batch.Select(ToEvent).ToArray() }
            });
            return observation;
        }
    }

    private static (int X, int Y) ToSurfaceInput(double x, double y, TestingWaylandGeometry geometry,
        PointerMap? map = null)
    {
        if (map is null)
            throw new InvalidOperationException("A calibrated Wayland pointer map is required for frame input.");
        double viewportX = x - geometry.ContentX - geometry.ViewportX;
        double viewportY = y - geometry.ContentY - geometry.ViewportY;
        return map.ToInput(viewportX, viewportY, geometry);
    }

    private void RequirePointerReleased()
    {
        if (input.IsPointerButtonDown)
            throw new InvalidOperationException("A previous Linux pointer button is still held.");
    }

    private void RethrowAfterPointerCleanup(Exception primary, ActionAttempt attempt)
    {
        Exception? failure = ReleasePointerIfHeld(attempt, primary);
        if (!ReferenceEquals(failure, primary))
            throw failure!;

        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private sealed record WaylandFrameButtonAdmission(TestingWindow Window, TestingWaylandObservation Wayland,
        TestingWaylandFrameChrome Chrome, TestingWaylandFrameButtonBounds Bounds, int InputX, int InputY,
        PointerMap PointerMap)
    {
        internal int Button => Bounds.Button;
    }
}
